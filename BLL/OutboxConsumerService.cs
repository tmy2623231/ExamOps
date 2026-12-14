using System.Text.Json;
using ExamOps.DAL;
using ExamOps.DAL.Repositories;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using ExamOps.Model.Entities;
using ExamOps.Model.Enums;
using Microsoft.EntityFrameworkCore;

namespace ExamOps.BLL;

public sealed class OutboxConsumerService(IUnitOfWork uow, AuditRepository audit, IClock clock,
    IOutboxNotifier notifier, ILogger<OutboxConsumerService> logger)
{
    // 保留四参数构造供既有离线验证脚本使用；该路径不接外部通知，生产 DI 走五参数构造。
    public OutboxConsumerService(IUnitOfWork uow, AuditRepository audit, IClock clock, ILogger<OutboxConsumerService> logger)
        : this(uow, audit, clock, NoOpNotifier.Instance, logger) { }

    private sealed class NoOpNotifier : IOutboxNotifier
    {
        public static readonly NoOpNotifier Instance = new();
        public Task NotifyAsync(OutboxMessage message, CancellationToken cancellationToken = default)
            => Task.CompletedTask;
    }

    private static readonly TimeSpan Lease = TimeSpan.FromMinutes(2);
    private const int MaxAttempts = 5;
    private static readonly HashSet<string> KnownTypes = new(StringComparer.Ordinal)
    {
        "exam_task.published", "exam_task.closed", "exam_task.reopened", "exam_task.revoked", "exam_task.archived",
        "exam_assignment.created", "exam_assignment.batch_completed", "exam_assignment.revoked", "exam_assignment.reissued", "exam_assignment.retake_granted",
        "exam_attempt.started", "exam_attempt.submitted", "exam_attempt.graded", "exam_attempt.voided",
        "exam_attempt.review_recorded", "exam_attempt.score_adjusted",
        "exam_result.published", "exam_result.withdrawn", "report.exported"
    };

    public async Task<int> ProcessDueAsync(int limit = 100, CancellationToken cancellationToken = default)
    {
        var now = clock.UtcNow;
        var due = await ExamLockService.GetDueOutboxAsync(uow.Db, now, Lease, Math.Clamp(limit, 1, 500));
        var processed = 0;
        foreach (var item in due)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                OutboxMessage? snapshot = null;
                var alreadyConsumed = false;
                // 短事务 1：领取 + 去重判定 + 独立快照；外部 HTTP 绝不放进 DB 事务锁内。
                await uow.ExecuteInTransactionAsync(async db =>
                {
                    await ExamLockService.LockOutboxAsync(db, item.Id);
                    var message = await db.OutboxMessages.SingleAsync(x => x.Id == item.Id, cancellationToken);
                    if (message.Status is OutboxStatus.Sent or OutboxStatus.Dead) return;
                    message.Status = OutboxStatus.Processing;
                    message.LockedAt = now;
                    message.RowVersion++;
                    alreadyConsumed = await db.AuditEvents.AsNoTracking()
                        .AnyAsync(x => x.EventKey == "consume:" + message.EventKey, cancellationToken);
                    await db.SaveChangesAsync(cancellationToken);
                    snapshot = new OutboxMessage
                    {
                        Id = message.Id, EventKey = message.EventKey, Type = message.Type,
                        AggregateType = message.AggregateType, AggregateId = message.AggregateId,
                        PayloadJson = message.PayloadJson, Status = message.Status,
                        RetryCount = message.RetryCount, NextAttemptAt = message.NextAttemptAt,
                        LockedAt = message.LockedAt, LastError = message.LastError,
                        CreatedAt = message.CreatedAt, SentAt = message.SentAt, RowVersion = message.RowVersion
                    };
                });
                if (snapshot is null) continue;
                if (!alreadyConsumed)
                {
                    if (!KnownTypes.Contains(snapshot.Type))
                        throw new InvalidOperationException($"未知 outbox 事件类型：{snapshot.Type}");
                    await notifier.NotifyAsync(snapshot, cancellationToken);
                }

                // 短事务 2：外部副作用完成后确认消费，二次确认状态避免并发重复推送。
                await uow.ExecuteInTransactionAsync(async db =>
                {
                    await ExamLockService.LockOutboxAsync(db, item.Id);
                    var message = await db.OutboxMessages.SingleAsync(x => x.Id == item.Id, cancellationToken);
                    if (message.Status is OutboxStatus.Sent or OutboxStatus.Dead) return;
                    if (!alreadyConsumed)
                        await audit.WriteAsync(db, clock, new AuditContext(null, "System", null, null, null),
                            "outbox.consume", snapshot.AggregateType, snapshot.AggregateId,
                            after: JsonSerializer.Deserialize<JsonElement>(snapshot.PayloadJson),
                            eventKey: "consume:" + snapshot.EventKey);
                    message.Status = OutboxStatus.Sent;
                    message.SentAt = clock.UtcNow;
                    message.LockedAt = null;
                    message.LastError = null;
                    message.RowVersion++;
                    await db.SaveChangesAsync(cancellationToken);
                    processed++;
                });
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Outbox 消费失败，事件 {EventKey}，将按重试策略处理", item.EventKey);
                await RecordFailureAsync(item.Id, ex);
            }
        }
        return processed;
    }

    private async Task RecordFailureAsync(long messageId, Exception exception)
    {
        try
        {
            await uow.ExecuteInTransactionAsync(async db =>
            {
                await ExamLockService.LockOutboxAsync(db, messageId);
                var message = await db.OutboxMessages.SingleAsync(x => x.Id == messageId);
                if (message.Status is OutboxStatus.Sent or OutboxStatus.Dead) return;
                var now = clock.UtcNow;
                message.RetryCount++;
                // 只保留精简原因：超长堆栈无排障价值，且可能夹带外部地址/凭据。
                var reason = exception.Message.ReplaceLineEndings(" ");
                message.LastError = reason[..Math.Min(reason.Length, 300)];
                message.LockedAt = null;
                if (message.RetryCount >= MaxAttempts)
                {
                    message.Status = OutboxStatus.Dead;
                }
                else
                {
                    message.Status = OutboxStatus.Pending;
                    message.NextAttemptAt = now.AddSeconds(Math.Min(300, 15 * (1 << (message.RetryCount - 1))));
                }
                message.RowVersion++;
                await db.SaveChangesAsync();
            });
        }
        catch (Exception ex)
        {
            // 失败记录本身失败时保留原始错误，等待处理租约到期后由下一轮恢复。
            logger.LogError(ex, "无法记录 Outbox 失败状态，事件 ID {MessageId}", messageId);
        }
    }
}
