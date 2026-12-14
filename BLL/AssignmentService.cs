using System.Text.Json;
using ExamOps.BLL.Validators;
using ExamOps.DAL;
using ExamOps.DAL.Repositories;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using ExamOps.Model.Entities;
using ExamOps.Model.Enums;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace ExamOps.BLL;

public sealed class AssignmentService(
    IUnitOfWork uow,
    AssignmentRepository assignments,
    ExamTaskRepository tasks,
    ExamAttemptService attemptService,
    DataScopeService scope,
    AuditRepository audit,
    OutboxRepository outbox,
    ExamIdempotencyService idempotency,
    ICurrentUser currentUser,
    IClock clock)
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public async Task<PagedResult<ExamAssignmentRow>> GetPagedAsync(AssignmentQuery query)
    {
        await currentUser.LoadAsync();
        Require(Permissions.ExamAssignmentRead);
        var allowed = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamAssignmentRead);
        var assigned = await scope.GetAssignedTaskIdsAsync(Permissions.ExamAssignmentRead);
        return await assignments.GetPagedAsync(uow.Db, query with { PageIndex = Math.Max(1, query.PageIndex), PageSize = Math.Clamp(query.PageSize, 1, 100) }, allowed, assigned);
    }

    public async Task<TaskProgressSummaryDto?> GetTaskProgressSummaryAsync(long taskId)
    {
        await currentUser.LoadAsync();
        Require(Permissions.ExamAssignmentRead);
        var allowed = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamAssignmentRead);
        var assigned = await scope.GetAssignedTaskIdsAsync(Permissions.ExamAssignmentRead);
        return await assignments.GetTaskProgressSummaryAsync(uow.Db, taskId, allowed, assigned);
    }

    public async Task<ExamAssignmentRow?> GetRowAsync(long assignmentId)
    {
        await currentUser.LoadAsync();
        Require(Permissions.ExamAssignmentRead);
        var allowed = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamAssignmentRead);
        var assigned = await scope.GetAssignedTaskIdsAsync(Permissions.ExamAssignmentRead);
        return await assignments.GetRowAsync(uow.Db, assignmentId, allowed, assigned);
    }

    public async Task<AssignmentBatchDetail?> GetBatchDetailAsync(long batchId, int pageIndex, int pageSize)
    {
        await currentUser.LoadAsync();
        Require(Permissions.ExamAssignmentRead);
        var allowed = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamAssignmentRead);
        var assigned = await scope.GetAssignedTaskIdsAsync(Permissions.ExamAssignmentRead);
        return await assignments.GetBatchDetailAsync(uow.Db, batchId, Math.Max(1, pageIndex), Math.Clamp(pageSize, 1, 100), allowed, assigned);
    }

    public async Task<Result<AssignmentPreview>> PreviewAsync(long taskId, AssignmentTargetInput target)
    {
        await currentUser.LoadAsync();
        if (!Can(Permissions.ExamAssignmentCreate)) return Result<AssignmentPreview>.Fail("权限不足", "PERMISSION_DENIED");
        var task = await tasks.GetNoTrackingAsync(uow.Db, taskId);
        if (task is null) return Result<AssignmentPreview>.Fail("考试任务不存在", "NOT_FOUND");
        if (!await scope.CanAccessTaskAsync(task.Id, task.DepartmentId, Permissions.ExamAssignmentCreate)) return Result<AssignmentPreview>.Fail("无权操作该考试任务", "OUT_OF_SCOPE");
        if (task.Status != ExamTaskStatus.Published) return Result<AssignmentPreview>.Fail("只能下发已发布任务", "EXAM_TASK_NOT_PUBLISHED");
        var departmentPath = await assignments.GetDepartmentPathAsync(uow.Db, task.DepartmentId);
        if (departmentPath is null) return Result<AssignmentPreview>.Fail("部门不存在", "NOT_FOUND");
        var resolved = await assignments.ResolveTargetsAsync(uow.Db, taskId, departmentPath, target);
        var rows = resolved.Select(user =>
        {
            if (user.ExistingAssignmentId is not null && user.ExistingStatus != "Revoked")
                return new AssignmentPreviewRow(user.UserId, user.DisplayName, user.DepartmentName, "Skipped", "已有有效安排", user.ExistingAssignmentId);
            if (user.UserStatus != "Active")
                return new AssignmentPreviewRow(user.UserId, user.DisplayName, user.DepartmentName, "Failed", "用户已停用", user.ExistingAssignmentId);
            if (user.ExistingStatus == "Revoked" && !target.ReissueRevoked)
                return new AssignmentPreviewRow(user.UserId, user.DisplayName, user.DepartmentName, "Skipped", "旧安排已撤回；如需重发请显式选择重新下发", user.ExistingAssignmentId);
            return new AssignmentPreviewRow(user.UserId, user.DisplayName, user.DepartmentName, "Eligible",
                user.ExistingStatus == "Revoked" ? "将创建重新下发安排" : null, user.ExistingAssignmentId);
        }).ToArray();
        return Result<AssignmentPreview>.Ok(new AssignmentPreview(taskId, task.RowVersion, rows.Length, rows,
            rows.Count(x => x.Outcome == "Eligible"), rows.Count(x => x.Outcome == "Skipped"), rows.Count(x => x.Outcome == "Failed")));
    }

    public async Task<Result<AssignmentMutationResult>> AssignAsync(long taskId, AssignExamInput input, ApiAuditMetadata? api = null)
    {
        await currentUser.LoadAsync();
        if (!Can(Permissions.ExamAssignmentCreate)) return Failure<AssignmentMutationResult>();
        if (input.Target.UserIds.Count == 0 && input.Target.DepartmentIds.Count == 0)
            return Result<AssignmentMutationResult>.Fail("请至少选择一个用户或部门", "VALIDATION_ERROR");
        var task = await tasks.GetNoTrackingAsync(uow.Db, taskId);
        if (task is null) return Result<AssignmentMutationResult>.Fail("考试任务不存在", "NOT_FOUND");
        if (!await scope.CanAccessTaskAsync(task.Id, task.DepartmentId, Permissions.ExamAssignmentCreate)) return Result<AssignmentMutationResult>.Fail("无权操作该考试任务", "OUT_OF_SCOPE");
        AssignmentMutationResult? replay = null;
        try
        {
            await uow.ExecuteInTransactionAsync(async db =>
            {
                replay = await idempotency.FindReplayAsync<AssignmentMutationResult>(db, api);
                if (replay is not null) return;
                await ExamLockService.LockTaskAsync(db, taskId);
                var tracked = await tasks.GetTrackedAsync(db, taskId);
                if (tracked is null) throw new InvalidOperationException("NOT_FOUND");
                if (tracked.RowVersion != input.TaskRowVersion) throw new InvalidOperationException("CONCURRENCY_CONFLICT");
                if (tracked.Status != ExamTaskStatus.Published) throw new InvalidOperationException("EXAM_TASK_NOT_PUBLISHED");
                var department = await db.Departments.AsNoTracking().FirstAsync(x => x.Id == tracked.DepartmentId);
                var targets = await assignments.ResolveTargetsAsync(db, taskId, department.Path, input.Target);
                if (targets.Count == 0) throw new InvalidOperationException("NO_TARGETS");
                var now = clock.UtcNow;
                AssignmentBatchRow[] rows;
                var batch = new AssignmentBatch
                {
                    TaskId = taskId, IdempotencyKey = RequiredKey(api), TargetJson = Serialize(input.Target), Status = "Pending",
                    TotalCount = targets.Count, CreatedBy = ActorId(), CreatedAt = now, RowVersion = 1
                };
                await assignments.AddBatchAsync(db, batch, []);
                await db.SaveChangesAsync();
                batch.Status = "Running"; batch.StartedAt = now; batch.RowVersion++;
                rows = targets.Select((x, index) => new AssignmentBatchRow
                {
                    BatchId = batch.Id, RowNo = index + 1, UserId = x.UserId,
                    TargetJson = Serialize(new { x.UserId, x.DepartmentId, x.DepartmentPath }), Status = "Pending",
                    ErrorJson = "[]", CreatedAt = now, RowVersion = 1
                }).ToArray();
                await db.AssignmentBatchRows.AddRangeAsync(rows);
                await db.SaveChangesAsync();
                await ProcessBatchAsync(db, batch, rows, tracked, input.Target, now);
                await audit.WriteAsync(db, clock, idempotency.BuildAuditContext(api, new { batchId = batch.Id, taskId }), "exam_assignment.batch_create", "AssignmentBatch", batch.Id,
                    after: new { batch.Status, batch.TotalCount, batch.SuccessCount, batch.FailedCount, batch.SkippedCount });
                await db.SaveChangesAsync();
                replay = new(batch.Id, taskId);
            });
            return Result<AssignmentMutationResult>.Ok(replay!);
        }
        catch (ExamIdempotencyConflictException) { return Conflict<AssignmentMutationResult>(); }
        catch (InvalidOperationException ex) { return Result<AssignmentMutationResult>.Fail(MessageFor(ex.Message), ex.Message); }
        catch (DbUpdateConcurrencyException) { return Concurrency<AssignmentMutationResult>(); }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Result<AssignmentMutationResult>.Fail("批次或安排已存在，请刷新后重试", "ASSIGNMENT_ALREADY_EXISTS"); }
    }

    public async Task<Result<AssignmentMutationResult>> RetryBatchAsync(long batchId, long rowVersion, ApiAuditMetadata? api = null)
    {
        await currentUser.LoadAsync();
        if (!Can(Permissions.ExamAssignmentCreate)) return Failure<AssignmentMutationResult>();
        var batchRow = await assignments.GetBatchTrackedAsync(uow.Db, batchId);
        if (batchRow is null) return Result<AssignmentMutationResult>.Fail("批次不存在", "NOT_FOUND");
        var detailTask = await tasks.GetNoTrackingAsync(uow.Db, batchRow.TaskId);
        if (detailTask is null) return Result<AssignmentMutationResult>.Fail("批次不存在", "NOT_FOUND");
        if (!await scope.CanAccessTaskAsync(detailTask.Id, detailTask.DepartmentId, Permissions.ExamAssignmentCreate))
            return OutOfScope<AssignmentMutationResult>();
        AssignmentMutationResult? replay = null;
        try
        {
            await uow.ExecuteInTransactionAsync(async db =>
            {
                replay = await idempotency.FindReplayAsync<AssignmentMutationResult>(db, api);
                if (replay is not null) return;
                await ExamLockService.LockTaskAsync(db, batchRow.TaskId);
                var batch = await assignments.GetBatchTrackedAsync(db, batchId);
                if (batch is null) throw new InvalidOperationException("NOT_FOUND");
                if (batch.RowVersion != rowVersion) throw new InvalidOperationException("CONCURRENCY_CONFLICT");
                if (batch.Status is not ("Failed" or "PartiallyFailed")) throw new InvalidOperationException("BATCH_NOT_RETRYABLE");
                var task = await tasks.GetTrackedAsync(db, batch.TaskId) ?? throw new InvalidOperationException("NOT_FOUND");
                if (task.Status != ExamTaskStatus.Published) throw new InvalidOperationException("EXAM_TASK_NOT_PUBLISHED");
                var rows = (await assignments.GetBatchRowsTrackedAsync(db, batchId)).ToArray();
                batch.Status = "Running"; batch.FinishedAt = null; batch.RowVersion++;
                batch.SuccessCount = 0; batch.FailedCount = 0; batch.SkippedCount = 0;
                // Failed 行按 SQL 状态机直接进入 Processing，不绕过审计语义回退为 Pending。
                await db.SaveChangesAsync();
                var target = JsonSerializer.Deserialize<AssignmentTargetInput>(batch.TargetJson, JsonOptions) ?? new([], [], false, false, false);
                await ProcessBatchAsync(db, batch, rows, task, target, clock.UtcNow);
                await audit.WriteAsync(db, clock, idempotency.BuildAuditContext(api, new { batchId }), "exam_assignment.batch_retry", "AssignmentBatch", batchId,
                    after: new { batch.Status, batch.SuccessCount, batch.FailedCount, batch.SkippedCount });
                await db.SaveChangesAsync(); replay = new(batchId, batch.TaskId);
            });
            return Result<AssignmentMutationResult>.Ok(replay!);
        }
        catch (ExamIdempotencyConflictException) { return Conflict<AssignmentMutationResult>(); }
        catch (InvalidOperationException ex) { return Result<AssignmentMutationResult>.Fail(MessageFor(ex.Message), ex.Message); }
        catch (DbUpdateConcurrencyException) { return Concurrency<AssignmentMutationResult>(); }
    }

    public async Task<Result> RevokeAsync(long assignmentId, RevokeAssignmentInput input, ApiAuditMetadata? api = null)
    {
        await currentUser.LoadAsync();
        if (!Can(Permissions.ExamAssignmentRevoke)) return Failure();
        var reason = ExamTaskValidator.ValidateReason(input.Reason);
        if (!reason.IsSuccess) return reason;
        if (input.InProgressPolicy is not (RevocationScope.KeepScore or RevocationScope.VoidScore or RevocationScope.ForceSubmit or RevocationScope.VoidAttempt))
            return Result.Fail("答卷处理策略无效", "VALIDATION_ERROR");
        if (!await CanAccessAssignmentAsync(assignmentId, Permissions.ExamAssignmentRevoke)) return Result.Fail("安排不存在", "NOT_FOUND");
        var taskId = await assignments.GetTaskIdByAssignmentAsync(uow.Db, assignmentId);
        if (!taskId.HasValue) return Result.Fail("安排不存在", "NOT_FOUND");
        Result? outcome = null;
        try
        {
            await uow.ExecuteInTransactionAsync(async db =>
            {
                if (await idempotency.FindReplayAsync<ExamTaskMutationResult>(db, api) is not null) { outcome = Result.Ok(); return; }
                await ExamLockService.LockTaskAsync(db, taskId.Value);
                await ExamLockService.LockAssignmentAsync(db, assignmentId);
                var assignment = await assignments.GetTrackedAsync(db, assignmentId);
                if (assignment is null) { outcome = Result.Fail("安排不存在", "NOT_FOUND"); return; }
                if (assignment.RowVersion != input.RowVersion) { outcome = Concurrency(); return; }
                if (assignment.Status == AssignmentStatus.Revoked) { outcome = Result.Fail("安排已撤回", "INVALID_STATE_TRANSITION"); return; }
                var task = await tasks.GetTrackedAsync(db, assignment.TaskId) ?? throw new InvalidOperationException("任务不存在");
                await RevokeAssignmentInternalAsync(db, assignment, task, input.Reason.Trim(), input.InProgressPolicy, api, false);
                await audit.WriteAsync(db, clock, idempotency.BuildAuditContext(api, new { assignmentId }), "exam_assignment.revoke", "ExamAssignment", assignmentId,
                    after: new { assignment.Status, input.InProgressPolicy }, reason: input.Reason.Trim());
                await db.SaveChangesAsync(); outcome = Result.Ok();
            });
            return outcome!;
        }
        catch (ExamIdempotencyConflictException) { return Conflict(); }
        catch (DbUpdateConcurrencyException) { return Concurrency(); }
    }

    public async Task<Result> GrantRetakeAsync(long assignmentId, GrantRetakeInput input, ApiAuditMetadata? api = null)
    {
        await currentUser.LoadAsync();
        if (!Can(Permissions.ExamAssignmentGrantRetake)) return Failure();
        if (input.ExtraAttempts is < 1 or > 100) return Result.Fail("追加次数需为 1–100", "VALIDATION_ERROR");
        if (string.IsNullOrWhiteSpace(input.Reason)) return Result.Fail("请填写加次原因", "REASON_REQUIRED");
        if (input.ExpiresAt <= clock.UtcNow) return Result.Fail("加次有效期必须晚于当前时间", "VALIDATION_ERROR");
        if (!await CanAccessAssignmentAsync(assignmentId, Permissions.ExamAssignmentGrantRetake)) return Result.Fail("安排不存在", "NOT_FOUND");
        var currentAssignment = await assignments.GetNoTrackingAsync(uow.Db, assignmentId);
        if (currentAssignment is null) return Result.Fail("安排不存在", "NOT_FOUND");
        if (currentAssignment.Status is AssignmentStatus.Revoked or AssignmentStatus.Closed)
            return Result.Fail("终态安排不能追加次数", "INVALID_STATE_TRANSITION");
        var retakeTask = await tasks.GetNoTrackingAsync(uow.Db, currentAssignment.TaskId);
        if (retakeTask is null) return Result.Fail("考试任务不存在", "NOT_FOUND");
        if (retakeTask.Status != ExamTaskStatus.Published) return Result.Fail("只能对已发布任务追加补考", "EXAM_TASK_NOT_PUBLISHED");
        var nowLocal = TimeFormat.ToLocal(clock.UtcNow);
        var needsReopen = currentAssignment.Status is AssignmentStatus.Expired or AssignmentStatus.Submitted or AssignmentStatus.Graded;
        var needsExtend = currentAssignment.Status == AssignmentStatus.Expired || currentAssignment.AvailableTo <= nowLocal;
        if (needsExtend && !input.ExpiresAt.HasValue)
            return Result.Fail("重开已过期安排必须设置晚于当前时间的新截止时间", "VALIDATION_ERROR");
        try
        {
            await uow.ExecuteInTransactionAsync(async db =>
            {
                if (await idempotency.FindReplayAsync<ExamTaskMutationResult>(db, api) is not null) return;
                await ExamLockService.LockAssignmentAsync(db, assignmentId);
                var assignment = await assignments.GetTrackedAsync(db, assignmentId);
                if (assignment is null) throw new InvalidOperationException("NOT_FOUND");
                if (assignment.RowVersion != input.RowVersion) throw new InvalidOperationException("CONCURRENCY_CONFLICT");
                var grant = new RetakeGrant { AssignmentId = assignmentId, ExtraAttempts = input.ExtraAttempts, Reason = input.Reason.Trim(),
                    GrantedBy = ActorId(), ExpiresAt = input.ExpiresAt, IdempotencyKey = $"retake:{RequiredKey(api)}", CreatedAt = clock.UtcNow };
                // 必须先落 retake_grant：数据库守卫要求存在补考授权才允许 Expired -> Available。
                db.RetakeGrants.Add(grant);
                await db.SaveChangesAsync();
                var reopened = false;
                if (needsReopen)
                {
                    assignment.Status = AssignmentStatus.Available;
                    assignment.RowVersion++;
                    reopened = true;
                }
                if (needsExtend && input.ExpiresAt.HasValue)
                {
                    var next = DateTime.SpecifyKind(TimeFormat.ToLocal(input.ExpiresAt.Value), DateTimeKind.Unspecified);
                    if (next <= nowLocal) throw new InvalidOperationException("EXPIRED_REOPEN_REQUIRES_DEADLINE");
                    if (next <= assignment.AvailableFrom) next = DateTime.SpecifyKind(assignment.AvailableFrom.AddMinutes(1), DateTimeKind.Unspecified);
                    if (next > assignment.AvailableTo) assignment.AvailableTo = next;
                    if (!reopened) assignment.RowVersion++;
                }
                await db.SaveChangesAsync();
                await audit.WriteAsync(db, clock, idempotency.BuildAuditContext(api, new { assignmentId, grantId = grant.Id }), "exam_assignment.grant_retake", "ExamAssignment", assignmentId,
                    after: new { input.ExtraAttempts, input.ExpiresAt, input.Reason, Reopened = reopened, assignment.AvailableTo });
                await db.SaveChangesAsync();
                outbox.Add(db, "exam_assignment.retake_granted", "ExamAssignment", assignmentId, new { assignmentId, grantId = grant.Id, input.ExtraAttempts, reopened }, $"retake-grant:{grant.Id}", clock.UtcNow);
                await db.SaveChangesAsync();
            });
            return Result.Ok();
        }
        catch (ExamIdempotencyConflictException) { return Conflict(); }
        catch (InvalidOperationException ex) { return Result.Fail(MessageFor(ex.Message), ex.Message); }
        catch (DbUpdateConcurrencyException) { return Concurrency(); }
        catch (DbUpdateException ex) when (IsUniqueViolation(ex)) { return Result.Fail("加次请求已处理", "IDEMPOTENCY_REPLAY"); }
    }

    public async Task<Result<BatchRetakePreview>> PreviewBatchRetakeAsync(PreviewBatchRetakeInput input, CancellationToken ct = default)
    {
        await currentUser.LoadAsync();
        if (!Can(Permissions.ExamAssignmentGrantRetake)) return Result<BatchRetakePreview>.Fail("权限不足", "PERMISSION_DENIED");
        if (!BatchRetakeModes.All.Contains(input.Mode)) return Result<BatchRetakePreview>.Fail("补考范围无效", "VALIDATION_ERROR");
        var task = await tasks.GetNoTrackingAsync(uow.Db, input.TaskId);
        if (task is null) return Result<BatchRetakePreview>.Fail("考试任务不存在", "NOT_FOUND");
        if (!await scope.CanAccessTaskAsync(task.Id, task.DepartmentId, Permissions.ExamAssignmentGrantRetake))
            return OutOfScope<BatchRetakePreview>();
        if (task.Status != ExamTaskStatus.Published)
            return Result<BatchRetakePreview>.Fail("只能对已发布任务批量发放补考", "EXAM_TASK_NOT_PUBLISHED");

        var allowed = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamAssignmentGrantRetake);
        var candidates = await assignments.GetBatchRetakeCandidatesAsync(uow.Db, task.Id, allowed, clock.UtcNow, ct);
        var nowLocal = TimeFormat.ToLocal(clock.UtcNow);
        var eligible = candidates.Where(x => EvaluateBatchRetake(x, input.Mode, task, nowLocal).Eligible).ToArray();
        var skipReasons = candidates
            .Select(x => EvaluateBatchRetake(x, input.Mode, task, nowLocal).Reason)
            .Where(x => x is not null).GroupBy(x => x!, StringComparer.Ordinal)
            .OrderByDescending(x => x.Count()).ThenBy(x => x.Key, StringComparer.Ordinal)
            .Select(x => x.Count() > 1 ? $"{x.Key} ×{x.Count()}" : x.Key).Take(8).ToArray();
        var sampleUsers = eligible.Take(8).Select(x => $"{x.DisplayName}（{x.DepartmentName}）").ToArray();
        var expiredHint = candidates.Any(x => x.Status == AssignmentStatus.Expired || x.AvailableTo < nowLocal)
            ? "含已过期安排：确认发放时请填写晚于当前时间的新截止时间" : null;
        var finalSkipReasons = expiredHint is null ? skipReasons : new[] { expiredHint }.Concat(skipReasons.Take(7)).ToArray();
        return Result<BatchRetakePreview>.Ok(new BatchRetakePreview(task.Id, task.Title, input.Mode,
            eligible.Length, candidates.Count - eligible.Length, sampleUsers, finalSkipReasons));
    }

    public async Task<Result<BatchRetakeResult>> BatchGrantRetakeAsync(GrantBatchRetakeInput input, CancellationToken ct = default)
    {
        await currentUser.LoadAsync();
        if (!Can(Permissions.ExamAssignmentGrantRetake)) return Result<BatchRetakeResult>.Fail("权限不足", "PERMISSION_DENIED");
        if (!BatchRetakeModes.All.Contains(input.Mode)) return Result<BatchRetakeResult>.Fail("补考范围无效", "VALIDATION_ERROR");
        if (input.ExtraAttempts is < 1 or > 5) return Result<BatchRetakeResult>.Fail("追加次数需为 1–5", "VALIDATION_ERROR");
        var reason = input.Reason?.Trim() ?? "";
        if (reason.Length < 10) return Result<BatchRetakeResult>.Fail("批量补考原因至少需要 10 个字符", "REASON_REQUIRED");
        var task = await tasks.GetNoTrackingAsync(uow.Db, input.TaskId);
        if (task is null) return Result<BatchRetakeResult>.Fail("考试任务不存在", "NOT_FOUND");
        if (!await scope.CanAccessTaskAsync(task.Id, task.DepartmentId, Permissions.ExamAssignmentGrantRetake))
            return OutOfScope<BatchRetakeResult>();
        if (task.Status != ExamTaskStatus.Published)
            return Result<BatchRetakeResult>.Fail("只能对已发布任务批量发放补考", "EXAM_TASK_NOT_PUBLISHED");
        if (input.AvailableTo.HasValue && DateTime.SpecifyKind(input.AvailableTo.Value, DateTimeKind.Unspecified) <= task.AvailableFrom)
            return Result<BatchRetakeResult>.Fail("新截止时间必须晚于任务开放时间", "VALIDATION_ERROR");

        var allowed = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamAssignmentGrantRetake);
        var candidates = await assignments.GetBatchRetakeCandidatesAsync(uow.Db, task.Id, allowed, clock.UtcNow, ct);
        var nowLocal = TimeFormat.ToLocal(clock.UtcNow);
        var nowUtc = clock.UtcNow;
        var eligible = candidates.Where(x => EvaluateBatchRetake(x, input.Mode, task, nowLocal).Eligible).ToArray();
        // 含已过期安排（或原截止时间已过）时，必须由调用方给出晚于当前时间的新截止时间，否则考生仍无法开考。
        var hasExpiredCandidate = eligible.Any(x => x.Status == AssignmentStatus.Expired || x.AvailableTo <= nowLocal);
        if (hasExpiredCandidate)
        {
            if (!input.AvailableTo.HasValue)
                return Result<BatchRetakeResult>.Fail("批量重开已过期安排时必须设置晚于当前时间的新截止时间", "VALIDATION_ERROR");
            var newLocal = DateTime.SpecifyKind(TimeFormat.ToLocal(input.AvailableTo.Value), DateTimeKind.Unspecified);
            if (newLocal <= nowLocal)
                return Result<BatchRetakeResult>.Fail("批量重开已过期安排时必须设置晚于当前时间的新截止时间", "VALIDATION_ERROR");
        }
        var granted = 0;
        var skipped = candidates.Count - eligible.Length;
        if (eligible.Length > 0)
        {
            await uow.ExecuteInTransactionAsync(async db =>
            {
                var tracked = await assignments.GetTrackedByIdsAsync(db, eligible.Select(x => x.AssignmentId).ToArray(), ct);
                var reopenable = new List<ExamAssignment>();
                foreach (var assignment in tracked.OrderBy(x => x.Id))
                {
                    // 事务内复核：避免并发下出现进行中作答或状态漂移。Revoked/Closed 保持不可变；Expired 允许凭补考授权重开。
                    if (assignment.Status is AssignmentStatus.Revoked or AssignmentStatus.Closed
                        || await db.ExamAttempts.AnyAsync(x => x.AssignmentId == assignment.Id && x.Status == AttemptStatus.InProgress && x.VoidedAt == null, ct))
                    { skipped++; continue; }
                    db.RetakeGrants.Add(new RetakeGrant
                    {
                        AssignmentId = assignment.Id, ExtraAttempts = input.ExtraAttempts, Reason = reason,
                        GrantedBy = ActorId(), ExpiresAt = null,
                        IdempotencyKey = $"batch-retake:{Guid.NewGuid():N}:{assignment.Id}", CreatedAt = nowUtc
                    });
                    reopenable.Add(assignment);
                    granted++;
                }
                // 必须先把 retake_grant 落库，数据库守卫的 EXISTS 子查询才能看到授权并放行 Expired -> Available。
                await db.SaveChangesAsync();
                foreach (var assignment in reopenable)
                {
                    if (assignment.Status is AssignmentStatus.Expired or AssignmentStatus.Submitted or AssignmentStatus.Graded)
                        assignment.Status = AssignmentStatus.Available;
                    if (input.AvailableTo.HasValue)
                    {
                        var next = DateTime.SpecifyKind(TimeFormat.ToLocal(input.AvailableTo.Value), DateTimeKind.Unspecified);
                        if (next <= assignment.AvailableFrom) next = DateTime.SpecifyKind(assignment.AvailableFrom.AddMinutes(1), DateTimeKind.Unspecified);
                        if (next > assignment.AvailableTo) assignment.AvailableTo = next;
                    }
                    assignment.RowVersion++;
                    outbox.Add(db, "exam_assignment.retake_granted", "ExamAssignment", assignment.Id,
                        new { assignmentId = assignment.Id, taskId = task.Id, extraAttempts = input.ExtraAttempts, batch = true },
                        $"batch-retake-grant:{assignment.Id}:{Guid.NewGuid():N}", nowUtc);
                }
                await db.SaveChangesAsync();
                await audit.WriteAsync(db, clock, currentUser.GetAuditContext(), "assignment.batch_grant_retake", "ExamTask", task.Id,
                    after: new { taskId = task.Id, mode = input.Mode, grantedCount = granted, skippedCount = skipped, reason }, reason: reason);
                await db.SaveChangesAsync();
            });
        }
        return Result<BatchRetakeResult>.Ok(new BatchRetakeResult(task.Id, input.Mode, granted, skipped));
    }

    private static (bool Eligible, string? Reason) EvaluateBatchRetake(
        BatchRetakeCandidate c, string mode, ExamTask task, DateTime nowLocal)
    {
        if (c.Status is AssignmentStatus.Revoked or AssignmentStatus.Closed)
            return (false, "安排已结束或撤回，需重新下发");
        if (c.HasInProgressAttempt)
            return (false, "存在进行中作答");
        var hasSubmitted = c.LatestAttemptStatus is not null;
        var passed = task.PassScore.HasValue
            ? (c.LatestScore ?? 0m) >= task.PassScore.Value
            : c.LatestMaxScore is > 0 && (c.LatestScore ?? 0m) >= c.LatestMaxScore.Value;
        // 已过期的安排与窗口已过但未作答的安排都进入补考候选（ExpiredOnly / ExpiredOrFailed）。
        var expired = c.Status == AssignmentStatus.Expired
            || (!hasSubmitted && c.AvailableTo < nowLocal && c.Status is AssignmentStatus.Pending or AssignmentStatus.Available);
        var failed = hasSubmitted && !passed && c.Status is AssignmentStatus.Submitted or AssignmentStatus.Graded;
        var eligible = mode switch
        {
            BatchRetakeModes.ExpiredOnly => expired,
            BatchRetakeModes.FailedOnly => failed,
            BatchRetakeModes.ExpiredOrFailed => expired || failed,
            _ => false
        };
        if (eligible) return (true, null);
        return (false, hasSubmitted && passed ? "已及格，无需补考" : "尚未满足补考条件");
    }

    public async Task<Result<SupplementNewMembersPreview>> PreviewSupplementNewMembersAsync(long taskId, CancellationToken ct = default)
    {
        await currentUser.LoadAsync();
        if (!Can(Permissions.ExamAssignmentCreate)) return Result<SupplementNewMembersPreview>.Fail("权限不足", "PERMISSION_DENIED");
        var task = await tasks.GetNoTrackingAsync(uow.Db, taskId);
        if (task is null) return Result<SupplementNewMembersPreview>.Fail("考试任务不存在", "NOT_FOUND");
        if (!await scope.CanAccessTaskAsync(task.Id, task.DepartmentId, Permissions.ExamAssignmentCreate))
            return OutOfScope<SupplementNewMembersPreview>();
        if (task.Status != ExamTaskStatus.Published)
            return Result<SupplementNewMembersPreview>.Fail("只能对已发布任务补发新成员", "EXAM_TASK_NOT_PUBLISHED");
        var departmentPath = await assignments.GetDepartmentPathAsync(uow.Db, task.DepartmentId);
        if (departmentPath is null)
            return Result<SupplementNewMembersPreview>.Fail("任务所属部门不存在，请进入分配管理使用“下发考试”选择部门。", "NOT_FOUND");
        var allowed = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamAssignmentCreate);
        var candidates = await assignments.GetSupplementCandidatesAsync(uow.Db, taskId, departmentPath, allowed, ct);
        var departmentName = await uow.Db.Departments.AsNoTracking()
            .Where(x => x.Id == task.DepartmentId).Select(x => x.Name).FirstOrDefaultAsync(ct) ?? "";
        var message = candidates.Count == 0
            ? "目标部门内没有尚未安排且处于启用状态的新成员；如需指定其他部门，请进入分配管理使用“下发考试”选择部门。"
            : null;
        return Result<SupplementNewMembersPreview>.Ok(new SupplementNewMembersPreview(task.Id, task.Title,
            task.DepartmentId, departmentName, candidates.Count, candidates.Take(8).Select(x => $"{x.DisplayName}（{x.DepartmentName}）").ToArray(), message));
    }

    public async Task<Result<SupplementNewMembersResult>> SupplementNewMembersAsync(long taskId, CancellationToken ct = default)
    {
        await currentUser.LoadAsync();
        if (!Can(Permissions.ExamAssignmentCreate)) return Result<SupplementNewMembersResult>.Fail("权限不足", "PERMISSION_DENIED");
        var task = await tasks.GetNoTrackingAsync(uow.Db, taskId);
        if (task is null) return Result<SupplementNewMembersResult>.Fail("考试任务不存在", "NOT_FOUND");
        if (!await scope.CanAccessTaskAsync(task.Id, task.DepartmentId, Permissions.ExamAssignmentCreate))
            return OutOfScope<SupplementNewMembersResult>();
        if (task.Status != ExamTaskStatus.Published)
            return Result<SupplementNewMembersResult>.Fail("只能对已发布任务补发新成员", "EXAM_TASK_NOT_PUBLISHED");
        var departmentPath = await assignments.GetDepartmentPathAsync(uow.Db, task.DepartmentId);
        if (departmentPath is null)
            return Result<SupplementNewMembersResult>.Fail("任务所属部门不存在，请进入分配管理使用“下发考试”选择部门。", "NOT_FOUND");
        var allowed = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamAssignmentCreate);
        var candidates = await assignments.GetSupplementCandidatesAsync(uow.Db, taskId, departmentPath, allowed, ct);
        if (candidates.Count == 0)
            return Result<SupplementNewMembersResult>.Fail("目标部门内没有需要补发的新成员。", "NO_TARGETS");

        var now = clock.UtcNow;
        var granted = 0;
        await uow.ExecuteInTransactionAsync(async db =>
        {
            await ExamLockService.LockTaskAsync(db, taskId);
            foreach (var candidate in candidates.OrderBy(x => x.UserId))
            {
                if (await assignments.FindActiveAsync(db, taskId, candidate.UserId) is not null) continue;
                var assignment = new ExamAssignment
                {
                    TaskId = taskId, UserId = candidate.UserId, DepartmentIdSnapshot = candidate.DepartmentId,
                    Status = AssignmentStatus.Pending, AvailableFrom = task.AvailableFrom, AvailableTo = task.AvailableTo,
                    CreatedAt = now, RowVersion = 1
                };
                await assignments.AddAssignmentAsync(db, assignment);
                await db.SaveChangesAsync();
                granted++;
                outbox.Add(db, "exam_assignment.created", "ExamAssignment", assignment.Id,
                    new { assignmentId = assignment.Id, taskId, userId = candidate.UserId, supplement = true },
                    $"assignment-supplement-created:{assignment.Id}", now);
            }
            await db.SaveChangesAsync();
            await audit.WriteAsync(db, clock, currentUser.GetAuditContext(), "assignment.supplement_new_members", "ExamTask", taskId,
                after: new { taskId, grantedCount = granted, departmentId = task.DepartmentId });
            await db.SaveChangesAsync();
        });
        return Result<SupplementNewMembersResult>.Ok(new SupplementNewMembersResult(taskId, granted, candidates.Count - granted));
    }

    public async Task<Result> RevokeTaskInternalAsync(ExamDbContext db, ExamTask task, string reason, string policy, ApiAuditMetadata? api)
    {
        var items = await assignments.GetTaskAssignmentsAsync(db, task.Id, true);
        var affected = 0;
        foreach (var assignment in items.OrderBy(x => x.Id))
        {
            if (assignment.Status is "Revoked" or "Closed" or "Expired") continue;
            await ExamLockService.LockAssignmentAsync(db, assignment.Id);
            await RevokeAssignmentInternalAsync(db, assignment, task, reason, policy, api, false);
            affected++;
        }
        return Result.Ok();
    }

    private async Task<bool> CanAccessAssignmentAsync(long assignmentId, string permission)
    {
        var taskId = await assignments.GetTaskIdByAssignmentAsync(uow.Db, assignmentId);
        if (taskId is not { } id) return false;
        var task = await tasks.GetNoTrackingAsync(uow.Db, id);
        return task is not null && await scope.CanAccessTaskAsync(task.Id, task.DepartmentId, permission);
    }

    private async Task ProcessBatchAsync(ExamDbContext db, AssignmentBatch batch, IReadOnlyList<AssignmentBatchRow> rows,
        ExamTask task, AssignmentTargetInput target, DateTime now)
    {
        foreach (var row in rows.Where(x => x.Status is "Pending" or "Failed").OrderBy(x => x.RowNo))
        {
            var startStatus = row.Status;
            await FinishRowAsync(db, row, "Processing", null, "处理中", now);
            if (row.UserId is null) { await FinishRowAsync(db, row, "Failed", null, "用户不存在", now); continue; }
            var user = await db.Users.AsNoTracking().FirstOrDefaultAsync(x => x.Id == row.UserId.Value);
            if (user is null || user.Status != "Active") { await FinishRowAsync(db, row, "Failed", null, "用户不存在或已停用", now); continue; }
            var active = await assignments.FindActiveAsync(db, task.Id, user.Id);
            if (active is not null) { await FinishRowAsync(db, row, startStatus == "Pending" ? "Skipped" : "Failed", null, "已有有效安排", now); continue; }
            ExamAssignment? old = null;
            if (target.ReissueRevoked)
                old = await db.ExamAssignments.AsNoTracking().Where(x => x.TaskId == task.Id && x.UserId == user.Id && x.Status == "Revoked")
                    .OrderByDescending(x => x.Id).FirstOrDefaultAsync();
            var membership = await (from item in db.UserDepartments.AsNoTracking()
                                    join department in db.Departments.AsNoTracking() on item.DepartmentId equals department.Id
                                    where item.UserId == user.Id && department.Path.StartsWith(
                                        db.Departments.AsNoTracking().Where(d => d.Id == task.DepartmentId).Select(d => d.Path).First())
                                    orderby item.IsPrimary descending, item.DepartmentId
                                    select new { item.DepartmentId, department.Path }).FirstOrDefaultAsync();
            if (membership is null) { await FinishRowAsync(db, row, "Failed", null, "用户不在任务部门范围", now); continue; }
            var assignment = new ExamAssignment
            {
                BatchId = batch.Id, TaskId = task.Id, UserId = user.Id, DepartmentIdSnapshot = membership.DepartmentId,
                Status = AssignmentStatus.Pending, AvailableFrom = task.AvailableFrom, AvailableTo = task.AvailableTo,
                InheritedAttemptsUsed = old is not null && target.InheritAttempts ? old.AttemptsUsed + old.InheritedAttemptsUsed : 0,
                ReissuedFromId = old?.Id, CreatedAt = now, RowVersion = 1
            };
            await assignments.AddAssignmentAsync(db, assignment); await db.SaveChangesAsync();
            row.Status = "Success"; row.AssignmentId = assignment.Id; row.ErrorJson = "[]"; row.RowVersion++; row.UpdatedAt = now;
            outbox.Add(db, "exam_assignment.created", "ExamAssignment", assignment.Id, new { assignmentId = assignment.Id, taskId = task.Id, userId = user.Id }, $"assignment-created:{assignment.Id}", now);
            await db.SaveChangesAsync();
        }
        var successCount = rows.Count(x => x.Status == "Success");
        var failedCount = rows.Count(x => x.Status == "Failed");
        var skippedCount = rows.Count(x => x.Status == "Skipped");
        batch.Status = failedCount == 0 ? "Completed" : successCount == 0 ? "Failed" : "PartiallyFailed";
        batch.SuccessCount = successCount; batch.FailedCount = failedCount; batch.SkippedCount = skippedCount; batch.TotalCount = rows.Count;
        batch.FinishedAt = now; batch.RowVersion++; await db.SaveChangesAsync();
    }

    private async Task FinishRowAsync(ExamDbContext db, AssignmentBatchRow row, string status, long? assignmentId, string message, DateTime now)
    {
        row.Status = status; row.AssignmentId = assignmentId; row.ErrorJson = Serialize(new[] { new { code = status == "Failed" ? "ASSIGNMENT_FAILED" : "ASSIGNMENT_SKIPPED", message } });
        row.UpdatedAt = now; row.RowVersion++; await db.SaveChangesAsync();
    }

    private async Task RevokeAssignmentInternalAsync(ExamDbContext db, ExamAssignment assignment, ExamTask task,
        string reason, string policy, ApiAuditMetadata? api, bool writeAudit)
    {
        var now = clock.UtcNow;
        var inProgress = await db.ExamAttempts.FirstOrDefaultAsync(x => x.AssignmentId == assignment.Id && x.Status == AttemptStatus.InProgress);
        if (inProgress is not null)
        {
            await ExamLockService.LockAttemptAsync(db, inProgress.Id);
            await db.Entry(inProgress).ReloadAsync();
        }
        if (inProgress is not null && inProgress.Status == AttemptStatus.InProgress)
        {
            if (policy == RevocationScope.ForceSubmit) await attemptService.ForceSubmitInternalAsync(db, inProgress, assignment, task, ActorId(), reason, now);
            else if (policy == RevocationScope.VoidScore) await attemptService.ForceSubmitInternalAsync(db, inProgress, assignment, task, ActorId(), reason, now, zeroScore: true);
            else if (policy is RevocationScope.VoidAttempt or RevocationScope.KeepScore)
            {
                // KeepScore 保留已提交/已判分的历史成绩；未交卷的进行中答卷必须终止作废，避免在 Revoked 安排下残留可继续作答或触发超时扫描异常的 InProgress 答卷。
                inProgress.Status = AttemptStatus.Voided; inProgress.VoidedAt = now;
                inProgress.VoidReason = policy == RevocationScope.KeepScore ? $"{reason}（保留已有成绩，终止未交卷作答）" : reason;
                inProgress.RowVersion++;
                assignmentsEvent(db, inProgress.Id, ActorId(), "Voided", new { reason, policy }, $"attempt-void:{inProgress.Id}:{inProgress.RowVersion}", now);
                await db.SaveChangesAsync();
            }
        }
        assignment.Status = AssignmentStatus.Revoked; assignment.RevokedAt = now; assignment.RevokeReason = reason; assignment.RowVersion++;
        await db.SaveChangesAsync();
        db.RevocationRecords.Add(new RevocationRecord { TargetType = "ExamAssignment", TargetId = assignment.Id, Scope = policy,
            Reason = reason, ImpactJson = Serialize(new { inProgressAttemptId = inProgress?.Id }), ActorId = ActorId(), ActorRole = "User",
            IdempotencyKey = $"assignment-revoke:{RequiredKey(api)}:{assignment.Id}", CreatedAt = now });
        var batchRow = await db.AssignmentBatchRows.FirstOrDefaultAsync(x => x.AssignmentId == assignment.Id && x.Status == "Success");
        if (batchRow is not null && await db.AssignmentBatches.AsNoTracking().AnyAsync(x => x.Id == batchRow.BatchId && x.Status != "Completed" && x.Status != "Revoked"))
        { batchRow.Status = "Revoked"; batchRow.RowVersion++; batchRow.UpdatedAt = now; }
        await db.SaveChangesAsync();
        outbox.Add(db, "exam_assignment.revoked", "ExamAssignment", assignment.Id, new { assignmentId = assignment.Id, taskId = assignment.TaskId, policy }, $"assignment-revoked:{assignment.Id}:{assignment.RowVersion}", now);
        await db.SaveChangesAsync();
        if (writeAudit) await audit.WriteAsync(db, clock, idempotency.BuildAuditContext(api, new { assignmentId = assignment.Id }), "exam_assignment.revoke", "ExamAssignment", assignment.Id,
            after: new { assignment.Status, policy }, reason: reason);
    }

    private void assignmentsEvent(ExamDbContext db, long attemptId, long actorId, string type, object payload, string key, DateTime now)
        => db.AttemptEvents.Add(new AttemptEvent { AttemptId = attemptId, ActorId = actorId, EventType = type, PayloadJson = Serialize(payload), EventKey = key, OccurredAt = now });

    private void Require(string permission)
    { if (!currentUser.IsAuthenticated || !currentUser.HasPermission(permission)) throw new UnauthorizedAccessException("权限不足"); }
    private bool Can(string permission) => currentUser.IsAuthenticated && currentUser.HasPermission(permission);
    private long ActorId() => currentUser.Id ?? throw new InvalidOperationException("认证用户缺少 ID");
    private static string RequiredKey(ApiAuditMetadata? api) => api?.IdempotencyKey ?? throw new InvalidOperationException("操作必须提供幂等键");
    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);
    private static Result Failure() => Result.Fail("权限不足", "PERMISSION_DENIED");
    private static Result<T> Failure<T>() => Result<T>.Fail("权限不足", "PERMISSION_DENIED");
    private static Result OutOfScope() => Result.Fail("无权操作该资源", "OUT_OF_SCOPE");
    private static Result<T> OutOfScope<T>() => Result<T>.Fail("无权操作该资源", "OUT_OF_SCOPE");
    private static Result Conflict() => Result.Fail("同一幂等键不能用于不同请求", "IDEMPOTENCY_CONFLICT");
    private static Result<T> Conflict<T>() => Result<T>.Fail("同一幂等键不能用于不同请求", "IDEMPOTENCY_CONFLICT");
    private static Result Concurrency() => Result.Fail("数据已被其他操作修改，请刷新后重试", "CONCURRENCY_CONFLICT");
    private static Result<T> Concurrency<T>() => Result<T>.Fail("数据已被其他操作修改，请刷新后重试", "CONCURRENCY_CONFLICT");
    private static bool IsUniqueViolation(DbUpdateException exception) => exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation };
    private static string MessageFor(string code) => code switch
    {
        "NOT_FOUND" => "资源不存在", "CONCURRENCY_CONFLICT" => "数据已被其他操作修改，请刷新后重试",
        "EXAM_TASK_NOT_PUBLISHED" => "只能操作已发布任务", "NO_TARGETS" => "没有匹配的下发对象",
        "BATCH_NOT_RETRYABLE" => "当前批次不能重试",
        "EXPIRED_REOPEN_REQUIRES_DEADLINE" => "重开已过期安排必须设置晚于当前时间的新截止时间",
        _ => "操作失败，请刷新后重试"
    };
}
