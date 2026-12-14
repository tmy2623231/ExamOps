using ExamOps.DAL;
using ExamOps.DAL.Repositories;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using ExamOps.Model.Enums;
using Microsoft.EntityFrameworkCore;

namespace ExamOps.BLL;

public sealed class ExamMaintenanceService(IUnitOfWork uow, AssignmentRepository assignments, ExamTaskRepository tasks,
    OutboxRepository outbox, AuditRepository audit, IClock clock, ILogger<ExamMaintenanceService> logger)
{
    public async Task<int> SynchronizeAssignmentsAsync(int limit = 500)
    {
        var now = clock.UtcNow;
        var localNow = TimeFormat.ToLocal(now);
        var candidates = await assignments.GetSyncCandidatesAsync(uow.Db, Math.Clamp(limit, 1, 2000));
        var changed = 0;
        foreach (var item in candidates)
        {
            var target = item.Status switch
            {
                AssignmentStatus.Pending when item.TaskStatus == ExamTaskStatus.Published && localNow >= item.AvailableFrom && localNow < item.AvailableTo => AssignmentStatus.Available,
                AssignmentStatus.Pending when item.TaskStatus != ExamTaskStatus.Published || localNow >= item.AvailableTo => AssignmentStatus.Expired,
                AssignmentStatus.Available when item.TaskStatus != ExamTaskStatus.Published || localNow >= item.AvailableTo => AssignmentStatus.Expired,
                AssignmentStatus.Graded when item.TaskStatus == ExamTaskStatus.Published && localNow >= item.AvailableTo => AssignmentStatus.Expired,
                _ => null
            };
            if (target is null) continue;
            try
            {
                await uow.ExecuteInTransactionAsync(async db =>
                {
                    await ExamLockService.LockAssignmentAsync(db, item.Id);
                    var assignment = await db.ExamAssignments.SingleAsync(x => x.Id == item.Id);
                    if (assignment.RowVersion != item.RowVersion || assignment.Status != item.Status) return;
                    if (await db.ExamAttempts.AnyAsync(x => x.AssignmentId == assignment.Id && x.Status == AttemptStatus.InProgress)) return;
                    assignment.Status = target;
                    assignment.RowVersion++;
                    await db.SaveChangesAsync();
                    await audit.WriteAsync(db, clock, new AuditContext(null, "System", null, null, null),
                        "exam_assignment.synchronize", "ExamAssignment", assignment.Id,
                        after: new { assignment.Status }, reason: "window-or-task-state");
                    await db.SaveChangesAsync();
                    changed++;
                });
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // 与开始考试/撤回竞争时由下一轮重新读取，不把一次跳过误报为系统故障。
                logger.LogDebug(ex, "考试安排同步遇到并发修改，安排 {AssignmentId} 留待下轮处理", item.Id);
            }
        }
        return changed;
    }

    /// <summary>到期自动关考：超时交卷完成后，把到期且无进行中作答的已发布任务关闭并结束其未考安排。</summary>
    public async Task<int> AutoCloseExpiredTasksAsync(int limit = 100)
    {
        var now = clock.UtcNow;
        // 留 30 秒宽限，等服务器自动交卷彻底落库后再关考。
        var localCutoff = TimeFormat.ToLocal(now.AddSeconds(-30));
        var candidates = await tasks.GetExpiredPublishedTaskIdsAsync(uow.Db, localCutoff, Math.Clamp(limit, 1, 500));
        var closed = 0;
        foreach (var taskId in candidates)
        {
            try
            {
                await uow.ExecuteInTransactionAsync(async db =>
                {
                    await ExamLockService.LockTaskAsync(db, taskId);
                    var task = await tasks.GetTrackedAsync(db, taskId);
                    if (task is null || task.Status != ExamTaskStatus.Published || task.AvailableTo > localCutoff) return;
                    if (await tasks.HasInProgressAttemptsAsync(db, taskId)) return;
                    task.Status = ExamTaskStatus.Closed; task.ClosedAt = now; task.UpdatedAt = now; task.RowVersion++;
                    var pending = await db.ExamAssignments.Where(x => x.TaskId == taskId
                        && (x.Status == AssignmentStatus.Pending || x.Status == AssignmentStatus.Available)).ToListAsync();
                    foreach (var assignment in pending) { assignment.Status = AssignmentStatus.Expired; assignment.RowVersion++; }
                    await db.SaveChangesAsync();
                    await audit.WriteAsync(db, clock, new AuditContext(null, "System", null, null, null),
                        "exam_task.auto_close", "ExamTask", taskId, after: new { EndAssignmentCount = pending.Count });
                    outbox.Add(db, "exam_task.closed", "ExamTask", taskId,
                        new { taskId, endedAssignmentCount = pending.Count, autoClosed = true },
                        $"task-auto-close:{taskId}:{task.RowVersion}", now);
                    await db.SaveChangesAsync();
                    closed++;
                });
            }
            catch (DbUpdateConcurrencyException ex)
            {
                // 与发考/关考/作答竞争时留待下一轮，不把一次跳过误报为系统故障。
                logger.LogDebug(ex, "到期自动关考遇到并发修改，任务 {TaskId} 留待下轮处理", taskId);
            }
        }
        return closed;
    }
}
