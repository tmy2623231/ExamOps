using ExamOps.DAL;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using ExamOps.Model.Entities;
using ExamOps.Model.Enums;
using Microsoft.EntityFrameworkCore;

namespace ExamOps.DAL.Repositories;

public sealed class AssignmentRepository(IClock clock)
{
    public async Task<PagedResult<ExamAssignmentRow>> GetPagedAsync(ExamDbContext db, AssignmentQuery query,
        IReadOnlyList<long>? accessibleDepartmentIds, IReadOnlyList<long>? assignedTaskIds = null)
    {
        var assignments = ScopedAssignments(db, accessibleDepartmentIds, assignedTaskIds).Where(x => x.TaskId == query.TaskId);
        if (!string.IsNullOrWhiteSpace(query.Status)) assignments = assignments.Where(x => x.Status == query.Status);
        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var pattern = $"%{EscapeLike(query.Keyword.Trim())}%";
            assignments = assignments.Where(x => db.Users.AsNoTracking().Any(u => u.Id == x.UserId
                && (EF.Functions.ILike(u.DisplayName, pattern) || EF.Functions.ILike(u.Username, pattern))));
        }

        var total = await assignments.CountAsync();
        var page = assignments.OrderByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Skip((query.PageIndex - 1) * query.PageSize).Take(query.PageSize);
        var rows = await ProjectAssignments(db, page, clock.UtcNow).ToListAsync();
        return new PagedResult<ExamAssignmentRow>(rows, total, query.PageIndex, query.PageSize);
    }

    /// <summary>考中进度全量统计 + 未考全员名单；弹窗明细限 200 行，但不影响计数与催考名单的完整性。</summary>
    public async Task<TaskProgressSummaryDto?> GetTaskProgressSummaryAsync(ExamDbContext db, long taskId,
        IReadOnlyList<long>? accessibleDepartmentIds, IReadOnlyList<long>? assignedTaskIds)
    {
        var task = await db.ExamTasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == taskId);
        if (task is null) return null;
        var allowed = accessibleDepartmentIds?.ToArray();
        var assigned = assignedTaskIds?.ToArray();
        if (allowed is not null && !allowed.Contains(task.DepartmentId)
            && !(assigned is not null && assigned.Contains(taskId))) return null;

        var scoped = ScopedAssignments(db, accessibleDepartmentIds, assignedTaskIds)
            .Where(x => x.TaskId == taskId && x.Status != AssignmentStatus.Revoked);

        IQueryable<string?> CurrentStatus(IQueryable<ExamAssignment> source)
            => from assignment in source
               let status = db.ExamAttempts.AsNoTracking()
                   .Where(a => a.AssignmentId == assignment.Id && a.Status != AttemptStatus.Voided)
                   .OrderByDescending(a => a.Status == AttemptStatus.InProgress).ThenByDescending(a => a.AttemptNo)
                   .ThenByDescending(a => a.Id).Select(a => (string?)a.Status).FirstOrDefault()
               select status;

        var statuses = CurrentStatus(scoped);
        var totalCount = await scoped.CountAsync();
        var notStartedCount = await statuses.CountAsync(x => x == null || x == "");
        var inProgressCount = await statuses.CountAsync(x => x == AttemptStatus.InProgress);
        var submittedCount = await statuses.CountAsync(x => x == "Submitted" || x == "AutoSubmitted" || x == "Graded");

        // 排序直接用连接表的原始列，避免 EF 对含相关子查询的 DTO 投影再做 OrderBy 时无法翻译。
        var notStartedItems = await (from assignment in scoped.Where(x => !db.ExamAttempts.AsNoTracking()
                                         .Any(a => a.AssignmentId == x.Id && a.Status != AttemptStatus.Voided))
                                     join user in db.Users.AsNoTracking() on assignment.UserId equals user.Id
                                     join department in db.Departments.AsNoTracking() on assignment.DepartmentIdSnapshot equals department.Id
                                     let status = db.ExamAttempts.AsNoTracking()
                                         .Where(a => a.AssignmentId == assignment.Id && a.Status != AttemptStatus.Voided)
                                         .OrderByDescending(a => a.Status == AttemptStatus.InProgress).ThenByDescending(a => a.AttemptNo)
                                         .ThenByDescending(a => a.Id).Select(a => (string?)a.Status).FirstOrDefault()
                                     orderby department.Name, user.DisplayName, assignment.Id
                                     select new TaskProgressItemDto(assignment.Id, user.DisplayName, department.Name, assignment.Status, status))
            .Take(5000).ToListAsync();
        var displayRows = await (from assignment in scoped
                                 join user in db.Users.AsNoTracking() on assignment.UserId equals user.Id
                                 join department in db.Departments.AsNoTracking() on assignment.DepartmentIdSnapshot equals department.Id
                                 let status = db.ExamAttempts.AsNoTracking()
                                     .Where(a => a.AssignmentId == assignment.Id && a.Status != AttemptStatus.Voided)
                                     .OrderByDescending(a => a.Status == AttemptStatus.InProgress).ThenByDescending(a => a.AttemptNo)
                                     .ThenByDescending(a => a.Id).Select(a => (string?)a.Status).FirstOrDefault()
                                 orderby department.Name, user.DisplayName, assignment.Id
                                 select new TaskProgressItemDto(assignment.Id, user.DisplayName, department.Name, assignment.Status, status))
            .Take(200).ToListAsync();

        return new TaskProgressSummaryDto(task.Id, task.Title, task.AvailableTo, totalCount,
            notStartedCount, inProgressCount, submittedCount, notStartedItems, displayRows, totalCount > 200);
    }

    public Task<ExamAssignmentRow?> GetRowAsync(ExamDbContext db, long assignmentId,
        IReadOnlyList<long>? accessibleDepartmentIds, IReadOnlyList<long>? assignedTaskIds = null)
        => ProjectAssignments(db, ScopedAssignments(db, accessibleDepartmentIds, assignedTaskIds).Where(x => x.Id == assignmentId),
            clock.UtcNow).FirstOrDefaultAsync();

    public Task<ExamAssignment?> GetTrackedAsync(ExamDbContext db, long assignmentId)
        => db.ExamAssignments.FirstOrDefaultAsync(x => x.Id == assignmentId);

    public async Task<IReadOnlyList<ExamAssignment>> GetTaskAssignmentsAsync(ExamDbContext db, long taskId, bool tracked)
    {
        var query = tracked ? db.ExamAssignments : db.ExamAssignments.AsNoTracking();
        return await query.Where(x => x.TaskId == taskId).ToListAsync();
    }

    public Task<AssignmentBatch?> GetBatchTrackedAsync(ExamDbContext db, long batchId)
        => db.AssignmentBatches.FirstOrDefaultAsync(x => x.Id == batchId);

    public async Task<AssignmentBatchDetail?> GetBatchDetailAsync(ExamDbContext db, long batchId, int pageIndex,
        int pageSize, IReadOnlyList<long>? accessibleDepartmentIds, IReadOnlyList<long>? assignedTaskIds = null)
    {
        var batches = db.AssignmentBatches.AsNoTracking();
        if (accessibleDepartmentIds is not null)
        {
            var allowed = accessibleDepartmentIds.ToArray();
            var assigned = assignedTaskIds?.ToArray();
            batches = batches.Where(x => db.ExamTasks.AsNoTracking().Any(t => t.Id == x.TaskId
                && ((allowed.Length > 0 && allowed.Contains(t.DepartmentId))
                    || (assigned != null && assigned.Contains(x.TaskId)))));
        }

        var batch = await batches.Where(x => x.Id == batchId)
            .Select(x => new
            {
                Batch = x,
                TaskTitle = db.ExamTasks.AsNoTracking().Where(t => t.Id == x.TaskId).Select(t => t.Title).First()
            }).FirstOrDefaultAsync();
        if (batch is null) return null;

        var rowsQuery = db.AssignmentBatchRows.AsNoTracking().Where(x => x.BatchId == batchId);
        var total = await rowsQuery.CountAsync();
        var rows = await rowsQuery.OrderBy(x => x.RowNo).ThenBy(x => x.Id)
            .Skip((pageIndex - 1) * pageSize).Take(pageSize)
            .Select(x => new AssignmentBatchRowDto(x.Id, x.BatchId, x.RowNo, x.UserId,
                x.UserId == null ? null : db.Users.AsNoTracking().Where(u => u.Id == x.UserId)
                    .Select(u => u.DisplayName).FirstOrDefault(),
                x.Status, x.AssignmentId, x.ErrorJson, x.RowVersion)).ToListAsync();
        var detail = batch.Batch;
        return new AssignmentBatchDetail(detail.Id, detail.TaskId, batch.TaskTitle, detail.Status,
            detail.TotalCount, detail.SuccessCount, detail.FailedCount, detail.SkippedCount,
            detail.StartedAt, detail.FinishedAt, detail.CreatedAt, detail.RowVersion,
            new PagedResult<AssignmentBatchRowDto>(rows, total, pageIndex, pageSize));
    }

    public async Task<IReadOnlyList<AssignmentBatchRow>> GetBatchRowsTrackedAsync(ExamDbContext db, long batchId)
        => await db.AssignmentBatchRows.Where(x => x.BatchId == batchId)
            .OrderBy(x => x.RowNo).ThenBy(x => x.Id).ToListAsync();

    public Task AddBatchAsync(ExamDbContext db, AssignmentBatch batch, IReadOnlyList<AssignmentBatchRow> rows)
    {
        // 批次与明细共用调用方的 DbContext/事务；这里只登记新增，提交由 UnitOfWork 负责。
        db.AssignmentBatches.Add(batch);
        db.AssignmentBatchRows.AddRange(rows);
        return Task.CompletedTask;
    }

    public Task AddAssignmentAsync(ExamDbContext db, ExamAssignment assignment)
    {
        db.ExamAssignments.Add(assignment);
        return Task.CompletedTask;
    }

    public async Task<int> SumGrantedAttemptsAsync(ExamDbContext db, long assignmentId, DateTime nowUtc)
        => await db.RetakeGrants.AsNoTracking().Where(x => x.AssignmentId == assignmentId
                && (x.ExpiresAt == null || x.ExpiresAt > nowUtc))
            .SumAsync(x => (int?)x.ExtraAttempts) ?? 0;

    public Task<ExamAssignment?> FindActiveAsync(ExamDbContext db, long taskId, long userId)
        => db.ExamAssignments.AsNoTracking().FirstOrDefaultAsync(x => x.TaskId == taskId
            && x.UserId == userId && x.Status != "Revoked");

    public Task<ExamAssignment?> FindReissuedAsync(ExamDbContext db, long taskId, long userId, long reissuedFromId)
        => db.ExamAssignments.AsNoTracking().FirstOrDefaultAsync(x => x.TaskId == taskId
            && x.UserId == userId && x.ReissuedFromId == reissuedFromId);

    public Task<ExamAssignment?> GetNoTrackingAsync(ExamDbContext db, long assignmentId)
        => db.ExamAssignments.AsNoTracking().FirstOrDefaultAsync(x => x.Id == assignmentId);

    public Task<long?> GetTaskIdByAssignmentAsync(ExamDbContext db, long assignmentId)
        => db.ExamAssignments.AsNoTracking().Where(x => x.Id == assignmentId)
            .Select(x => (long?)x.TaskId).SingleOrDefaultAsync();

    public Task<long?> GetTaskIdForUserAsync(ExamDbContext db, long assignmentId, long userId)
        => db.ExamAssignments.AsNoTracking().Where(x => x.Id == assignmentId && x.UserId == userId)
            .Select(x => (long?)x.TaskId).FirstOrDefaultAsync();

    public Task<string?> GetDepartmentPathAsync(ExamDbContext db, long departmentId)
        => db.Departments.AsNoTracking().Where(x => x.Id == departmentId).Select(x => x.Path).FirstOrDefaultAsync();

    /// <summary>
    /// 批量补考候选：只读投影，含最新已交卷作答与进行中作答标记；可补考判断由 BLL 依模式完成，避免在 BLL 直接查库。
    /// </summary>
    public async Task<IReadOnlyList<BatchRetakeCandidate>> GetBatchRetakeCandidatesAsync(
        ExamDbContext db, long taskId, IReadOnlyCollection<long>? allowedDeptIds, DateTime nowUtc, CancellationToken ct = default)
    {
        var task = await db.ExamTasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == taskId, ct);
        if (task is null) return [];

        var query = from a in db.ExamAssignments.AsNoTracking()
                    where a.TaskId == taskId && a.Status != AssignmentStatus.Revoked
                    join u in db.Users.AsNoTracking() on a.UserId equals u.Id
                    join d in db.Departments.AsNoTracking() on a.DepartmentIdSnapshot equals d.Id
                    let latest = db.ExamAttempts.AsNoTracking()
                        .Where(x => x.AssignmentId == a.Id && x.VoidedAt == null && x.SubmittedAt != null)
                        .OrderByDescending(x => x.AttemptNo).ThenByDescending(x => x.Id)
                        .Select(x => new { x.Status, x.Score, x.MaxScore }).FirstOrDefault()
                    let inProgress = db.ExamAttempts.AsNoTracking()
                        .Any(x => x.AssignmentId == a.Id && x.Status == AttemptStatus.InProgress && x.VoidedAt == null)
                    let granted = db.RetakeGrants.AsNoTracking()
                        .Where(x => x.AssignmentId == a.Id && (x.ExpiresAt == null || x.ExpiresAt > nowUtc))
                        .Sum(x => (int?)x.ExtraAttempts) ?? 0
                    select new { a, u, d, latest, inProgress, granted };

        var allowed = allowedDeptIds?.ToArray();
        if (allowed is not null) query = query.Where(x => allowed.Contains(x.a.DepartmentIdSnapshot));

        var rows = await query.OrderBy(x => x.d.Name).ThenBy(x => x.u.DisplayName).ThenBy(x => x.a.Id)
            .ToListAsync(ct);
        return rows.Select(x => new BatchRetakeCandidate(
            x.a.Id, x.a.UserId, x.u.DisplayName, x.d.Name, x.a.Status, x.a.AvailableTo,
            x.a.AttemptsUsed, x.a.InheritedAttemptsUsed, x.granted, task.AttemptLimit,
            x.latest == null ? null : x.latest.Status, x.latest?.Score, x.latest?.MaxScore, x.inProgress)).ToArray();
    }

    public Task<List<ExamAssignment>> GetTrackedByIdsAsync(ExamDbContext db, IReadOnlyCollection<long> ids, CancellationToken ct = default)
        => db.ExamAssignments.Where(x => ids.Contains(x.Id)).ToListAsync(ct);

    /// <summary>补发新成员候选：目标部门子树内、尚无该任务有效分配记录的 Active 用户。</summary>
    public async Task<IReadOnlyList<SupplementCandidate>> GetSupplementCandidatesAsync(
        ExamDbContext db, long taskId, string taskDepartmentPath, IReadOnlyCollection<long>? allowedDeptIds, CancellationToken ct = default)
    {
        var query = from membership in db.UserDepartments.AsNoTracking()
                    join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
                    join department in db.Departments.AsNoTracking() on membership.DepartmentId equals department.Id
                    where user.Status == "Active" && department.Path.StartsWith(taskDepartmentPath)
                        && !db.ExamAssignments.AsNoTracking().Any(a => a.TaskId == taskId
                            && a.UserId == user.Id && a.Status != AssignmentStatus.Revoked)
                    select new { user.Id, user.DisplayName, user.Username, DepartmentId = department.Id, DepartmentName = department.Name, membership.IsPrimary };

        var allowed = allowedDeptIds?.ToArray();
        if (allowed is not null) query = query.Where(x => allowed.Contains(x.DepartmentId));

        var rows = await query.OrderBy(x => x.DepartmentName).ThenByDescending(x => x.IsPrimary)
            .ThenBy(x => x.DisplayName).ThenBy(x => x.Id).ToListAsync(ct);
        var seen = new HashSet<long>();
        return rows.Where(x => seen.Add(x.Id))
            .Select(x => new SupplementCandidate(x.Id, x.DisplayName, x.Username, x.DepartmentId, x.DepartmentName)).ToArray();
    }

    /// <summary>窗口同步扫描候选；状态迁移判断与落库由 BLL 完成。</summary>
    public async Task<IReadOnlyList<AssignmentSyncCandidate>> GetSyncCandidatesAsync(ExamDbContext db, int limit)
        => await db.ExamAssignments.AsNoTracking()
            .Where(x => x.Status == AssignmentStatus.Pending || x.Status == AssignmentStatus.Available
                || x.Status == AssignmentStatus.Graded)
            .OrderBy(x => x.Id).Take(limit)
            .Select(x => new AssignmentSyncCandidate(x.Id, x.RowVersion, x.Status, x.AvailableFrom, x.AvailableTo, x.TaskId,
                db.ExamTasks.Where(t => t.Id == x.TaskId).Select(t => t.Status).FirstOrDefault()!))
            .ToListAsync();

    public async Task<IReadOnlyList<AssignmentTargetUser>> ResolveTargetsAsync(ExamDbContext db, long taskId,
        string taskDepartmentPath, AssignmentTargetInput target)
    {
        var userIds = target.UserIds.Distinct().ToArray();
        var departmentIds = target.DepartmentIds.Distinct().ToArray();
        if (userIds.Length == 0 && departmentIds.Length == 0) return [];

        var candidates = from membership in db.UserDepartments.AsNoTracking()
                         join user in db.Users.AsNoTracking() on membership.UserId equals user.Id
                         join department in db.Departments.AsNoTracking() on membership.DepartmentId equals department.Id
                         where department.Path.StartsWith(taskDepartmentPath)
                         select new
                         {
                             UserId = user.Id, user.DisplayName, user.Status, membership.IsPrimary,
                             DepartmentId = department.Id, department.Name, department.Path
                         };
        if (target.IncludeDescendants)
        {
            candidates = candidates.Where(x => userIds.Contains(x.UserId) || db.Departments.AsNoTracking()
                .Any(root => departmentIds.Contains(root.Id) && x.Path.StartsWith(root.Path)));
        }
        else
        {
            candidates = candidates.Where(x => userIds.Contains(x.UserId) || departmentIds.Contains(x.DepartmentId));
        }

        var memberships = await candidates.OrderBy(x => x.UserId).ThenByDescending(x => x.IsPrimary)
            .ThenBy(x => x.DepartmentId).ToListAsync();
        var seen = new HashSet<long>();
        var targets = new List<AssignmentTargetUser>();
        foreach (var membership in memberships)
        {
            if (!seen.Add(membership.UserId)) continue;
            targets.Add(new AssignmentTargetUser(membership.UserId, membership.DisplayName, membership.DepartmentId,
                membership.Name, membership.Path, membership.Status, null, null));
        }
        if (targets.Count == 0) return targets;

        var targetIds = targets.Select(x => x.UserId).ToArray();
        var existing = await db.ExamAssignments.AsNoTracking()
            .Where(x => x.TaskId == taskId && targetIds.Contains(x.UserId))
            .OrderBy(x => x.Status == "Revoked").ThenByDescending(x => x.CreatedAt).ThenByDescending(x => x.Id)
            .Select(x => new { x.UserId, x.Id, x.Status }).ToListAsync();
        var existingByUser = new Dictionary<long, (long? Id, string? Status)>();
        foreach (var assignment in existing)
        {
            existingByUser.TryAdd(assignment.UserId, (assignment.Id, assignment.Status));
        }

        return targets.Select(x =>
        {
            existingByUser.TryGetValue(x.UserId, out var assignment);
            return x with { ExistingAssignmentId = assignment.Id, ExistingStatus = assignment.Status };
        }).ToList();
    }

    private static IQueryable<ExamAssignment> ScopedAssignments(ExamDbContext db,
        IReadOnlyList<long>? accessibleDepartmentIds, IReadOnlyList<long>? assignedTaskIds)
    {
        var assignments = db.ExamAssignments.AsNoTracking();
        if (accessibleDepartmentIds is null) return assignments;
        var allowed = accessibleDepartmentIds.ToArray();
        var assigned = assignedTaskIds?.ToArray();
        return assignments.Where(x => db.ExamTasks.AsNoTracking().Any(t => t.Id == x.TaskId
            && ((allowed.Length > 0 && allowed.Contains(t.DepartmentId))
                || (assigned != null && assigned.Contains(x.TaskId)))));
    }

    private static IQueryable<ExamAssignmentRow> ProjectAssignments(ExamDbContext db,
        IQueryable<ExamAssignment> assignments, DateTime nowUtc)
    {
        var rows = from assignment in assignments
                   join task in db.ExamTasks.AsNoTracking() on assignment.TaskId equals task.Id
                   join user in db.Users.AsNoTracking() on assignment.UserId equals user.Id
                   join department in db.Departments.AsNoTracking() on assignment.DepartmentIdSnapshot equals department.Id
                   let currentAttemptId = db.ExamAttempts.AsNoTracking()
                       .Where(x => x.AssignmentId == assignment.Id && x.Status != "Voided")
                       .OrderByDescending(x => x.Status == "InProgress").ThenByDescending(x => x.AttemptNo)
                       .ThenByDescending(x => x.Id).Select(x => (long?)x.Id).FirstOrDefault()
                   let currentAttemptStatus = db.ExamAttempts.AsNoTracking()
                       .Where(x => x.AssignmentId == assignment.Id && x.Status != "Voided")
                       .OrderByDescending(x => x.Status == "InProgress").ThenByDescending(x => x.AttemptNo)
                       .ThenByDescending(x => x.Id).Select(x => x.Status).FirstOrDefault()
                   select new ExamAssignmentRow(assignment.Id, assignment.TaskId, task.Title, assignment.UserId,
                       user.DisplayName, assignment.DepartmentIdSnapshot, department.Name, assignment.Status,
                       assignment.AvailableFrom, assignment.AvailableTo,
                       assignment.AttemptLimitOverride ?? task.AttemptLimit, assignment.AttemptsUsed,
                       assignment.InheritedAttemptsUsed,
                       db.RetakeGrants.AsNoTracking().Where(x => x.AssignmentId == assignment.Id
                           && (x.ExpiresAt == null || x.ExpiresAt > nowUtc))
                           .Sum(x => (int?)x.ExtraAttempts) ?? 0,
                       currentAttemptId, currentAttemptStatus, assignment.CreatedAt, assignment.RowVersion);
        return rows;
    }

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}

public sealed record AssignmentTargetUser(long UserId, string DisplayName, long DepartmentId,
    string DepartmentName, string DepartmentPath, string UserStatus, long? ExistingAssignmentId,
    string? ExistingStatus);

public sealed record AssignmentSyncCandidate(long Id, long RowVersion, string Status,
    DateTime AvailableFrom, DateTime AvailableTo, long TaskId, string TaskStatus);

public sealed record BatchRetakeCandidate(
    long AssignmentId, long UserId, string DisplayName, string DepartmentName, string Status,
    DateTime AvailableTo, int AttemptsUsed, int InheritedAttemptsUsed, int GrantedAttempts,
    int TaskAttemptLimit, string? LatestAttemptStatus, decimal? LatestScore, decimal? LatestMaxScore,
    bool HasInProgressAttempt);

public sealed record SupplementCandidate(long UserId, string DisplayName, string Username, long DepartmentId, string DepartmentName);
