using ExamOps.DAL;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using ExamOps.Model.Entities;
using ExamOps.Model.Enums;
using Microsoft.EntityFrameworkCore;

namespace ExamOps.DAL.Repositories;

public sealed class ExamTaskRepository
{
    public async Task<PagedResult<ExamTaskRow>> GetPagedAsync(
        ExamDbContext db, IReadOnlyList<long>? accessibleDepartmentIds, ExamTaskQuery query,
        IReadOnlyList<long>? assignedTaskIds = null)
    {
        var allowed = accessibleDepartmentIds?.ToArray();
        var assigned = assignedTaskIds?.ToArray();
        var tasks = db.ExamTasks.AsNoTracking().Where(x => allowed == null
            || (allowed.Length > 0 && allowed.Contains(x.DepartmentId))
            || (assigned != null && assigned.Contains(x.Id)));
        if (!string.IsNullOrWhiteSpace(query.Keyword))
        {
            var pattern = $"%{EscapeLike(query.Keyword.Trim())}%";
            tasks = tasks.Where(x => EF.Functions.ILike(x.Code, pattern) || EF.Functions.ILike(x.Title, pattern));
        }
        if (query.DepartmentId.HasValue) tasks = tasks.Where(x => x.DepartmentId == query.DepartmentId.Value);
        if (!string.IsNullOrWhiteSpace(query.Status)) tasks = tasks.Where(x => x.Status == query.Status);

        var totalCount = await tasks.CountAsync();
        var rows = await (from task in tasks
                          join department in db.Departments.AsNoTracking() on task.DepartmentId equals department.Id
                          join version in db.PaperVersions.AsNoTracking() on task.PaperVersionId equals version.Id into versions
                          from version in versions.DefaultIfEmpty()
                          orderby (task.UpdatedAt ?? task.CreatedAt) descending, task.Id descending
                          select new ExamTaskRow(
                              task.Id, task.Code, task.Title, task.DepartmentId, department.Name, task.Status,
                              task.ExamDate, task.AvailableFrom, task.AvailableTo, task.DurationMinutes,
                              task.AttemptLimit, task.LateScorePolicy, task.PaperVersionId, version.Title,
                              db.ExamAssignments.AsNoTracking().Count(x => x.TaskId == task.Id),
                              (from assignment in db.ExamAssignments.AsNoTracking()
                               join attempt in db.ExamAttempts.AsNoTracking() on assignment.Id equals attempt.AssignmentId
                               where assignment.TaskId == task.Id && attempt.Status == "InProgress"
                               select assignment.Id).Count(),
                              task.UpdatedAt, task.RowVersion))
            .Skip((query.PageIndex - 1) * query.PageSize).Take(query.PageSize).ToListAsync();
        return new PagedResult<ExamTaskRow>(rows, totalCount, query.PageIndex, query.PageSize);
    }

    public Task<ExamTaskDetail?> GetDetailAsync(
        ExamDbContext db, long taskId, IReadOnlyList<long>? accessibleDepartmentIds,
        IReadOnlyList<long>? assignedTaskIds = null)
    {
        var allowed = accessibleDepartmentIds?.ToArray();
        var assigned = assignedTaskIds?.ToArray();
        return (from task in db.ExamTasks.AsNoTracking()
                join department in db.Departments.AsNoTracking() on task.DepartmentId equals department.Id
                join version in db.PaperVersions.AsNoTracking() on task.PaperVersionId equals version.Id into versions
                from version in versions.DefaultIfEmpty()
                where task.Id == taskId && (allowed == null
                    || (allowed.Length > 0 && allowed.Contains(task.DepartmentId))
                    || (assigned != null && assigned.Contains(task.Id)))
                select new ExamTaskDetail(
                    task.Id, task.Code, task.Title, task.Description, task.DepartmentId, department.Name,
                    task.Status, task.ExamDate, task.PaperVersionId, version.Title,
                    task.AvailableFrom, task.AvailableTo, task.DurationMinutes, task.AttemptLimit,
                    task.ScorePolicy, task.RetakeApproval, task.RetakeCooldownMinutes, task.PassScore,
                    task.ResultReleasePolicy, task.ResultStatus, task.LateScorePolicy,
                    db.ExamAssignments.AsNoTracking().Count(x => x.TaskId == task.Id),
                    (from assignment in db.ExamAssignments.AsNoTracking()
                     join attempt in db.ExamAttempts.AsNoTracking() on assignment.Id equals attempt.AssignmentId
                     where assignment.TaskId == task.Id && attempt.Status == "InProgress"
                     select assignment.Id).Count(),
                    task.PublishedAt, task.ClosedAt, task.RevokedAt, task.ArchivedAt,
                    task.CreatedAt, task.RowVersion, task.AnswerReviewPolicy)).FirstOrDefaultAsync();
    }

    public Task<ExamTask?> GetTrackedAsync(ExamDbContext db, long taskId)
        => db.ExamTasks.FirstOrDefaultAsync(x => x.Id == taskId);

    public Task<ExamTask?> GetNoTrackingAsync(ExamDbContext db, long taskId)
        => db.ExamTasks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == taskId);

    public async Task<IReadOnlyList<ExamTaskStaffRow>> GetStaffAsync(ExamDbContext db, long taskId)
        => await (from staff in db.ExamTaskStaffs.AsNoTracking()
                  join user in db.Users.AsNoTracking() on staff.UserId equals user.Id
                  where staff.TaskId == taskId
                  orderby user.DisplayName, staff.StaffRole, staff.Id
                  select new ExamTaskStaffRow(staff.Id, staff.TaskId, staff.UserId,
                      user.DisplayName, staff.StaffRole, staff.CreatedAt)).ToListAsync();

    public Task AddStaffAsync(ExamDbContext db, ExamTaskStaff staff)
    {
        db.ExamTaskStaffs.Add(staff);
        return Task.CompletedTask;
    }

    public Task RemoveStaffAsync(ExamDbContext db, long taskId, long staffId)
    {
        db.ExamTaskStaffs.RemoveRange(db.ExamTaskStaffs.Where(x => x.Id == staffId && x.TaskId == taskId));
        return Task.CompletedTask;
    }

    public Task<bool> HasAssignmentsAsync(ExamDbContext db, long taskId)
        => db.ExamAssignments.AsNoTracking().AnyAsync(x => x.TaskId == taskId);

    public Task<bool> HasInProgressAttemptsAsync(ExamDbContext db, long taskId)
        => (from assignment in db.ExamAssignments.AsNoTracking()
            join attempt in db.ExamAttempts.AsNoTracking() on assignment.Id equals attempt.AssignmentId
            where assignment.TaskId == taskId && attempt.Status == "InProgress"
            select attempt.Id).AnyAsync();

    /// <summary>指定考务角色的用户被派驻的任务 ID（数据范围 Assigned 用）。</summary>
    public async Task<IReadOnlyList<long>> GetStaffTaskIdsAsync(ExamDbContext db, long userId, IReadOnlyList<string> staffRoles)
        => await db.ExamTaskStaffs.AsNoTracking()
            .Where(x => x.UserId == userId && staffRoles.Contains(x.StaffRole))
            .Select(x => x.TaskId).Distinct().ToListAsync();

    /// <summary>到期且无进行中作答的已发布任务 ID（到期自动关考扫描候选，判定细节由 BLL 复核）。</summary>
    public async Task<IReadOnlyList<long>> GetExpiredPublishedTaskIdsAsync(ExamDbContext db, DateTime localCutoff, int limit)
    {
        // available_to 为 timestamp without time zone（本地墙上时间），参数统一为 Unspecified 才能正确比较。
        var cutoff = DateTime.SpecifyKind(localCutoff, DateTimeKind.Unspecified);
        return await db.ExamTasks.AsNoTracking()
            .Where(x => x.Status == ExamTaskStatus.Published && x.AvailableTo <= cutoff
                && !db.ExamAssignments.AsNoTracking().Any(a => a.TaskId == x.Id
                    && db.ExamAttempts.AsNoTracking().Any(t => t.AssignmentId == a.Id && t.Status == AttemptStatus.InProgress)))
            .OrderBy(x => x.Id).Take(limit).Select(x => x.Id).ToListAsync();
    }

    /// <summary>成绩未发布且发布策略已满足的任务 ID（自动发布扫描候选，判定细节由 BLL 复核）。</summary>
    public async Task<IReadOnlyList<long>> GetAutoPublishCandidateIdsAsync(ExamDbContext db, int limit)
        => await db.ExamTasks.AsNoTracking()
            .Where(x => x.ResultStatus == "Unpublished"
                && (x.ResultReleasePolicy == "Immediate" || (x.ResultReleasePolicy == "AfterClose" && x.Status == "Closed")))
            .OrderBy(x => x.Id).Take(limit).Select(x => x.Id).ToListAsync();

    /// <summary>成绩发布页的任务行（按部门/派驻范围过滤由 BLL 决定后传入）。</summary>
    public async Task<IReadOnlyList<ResultPublicationTaskRow>> GetPublicationRowsAsync(ExamDbContext db,
        IReadOnlyList<long>? accessibleDepartmentIds, IReadOnlyList<long> assignedTaskIds)
    {
        var allowed = accessibleDepartmentIds?.ToArray();
        return await db.ExamTasks.AsNoTracking()
            .Where(x => allowed == null || allowed.Contains(x.DepartmentId) || assignedTaskIds.Contains(x.Id))
            .OrderBy(x => x.Id)
            .Select(x => new ResultPublicationTaskRow(x.Id, x.Title, x.DepartmentId,
                x.Status, x.ResultStatus, x.ScorePolicy, x.ResultReleasePolicy, x.RowVersion, x.ResultReleaseId,
                x.ResultPublishedAt, x.ResultWithdrawnAt, x.ResultWithdrawReason))
            .ToListAsync();
    }

    private static string EscapeLike(string value)
        => value.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
