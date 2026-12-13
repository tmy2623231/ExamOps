using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using Microsoft.EntityFrameworkCore;

namespace ExamOps.DAL.Repositories;

public sealed class DashboardRepository
{
    public async Task<IReadOnlyList<string>> GetRoleNamesAsync(ExamDbContext db, long userId)
        => await (from ur in db.UserRoles.AsNoTracking()
                  join r in db.Roles.AsNoTracking() on ur.RoleId equals r.Id
                  where ur.UserId == userId && r.IsActive
                  select r.Name)
            .Distinct()
            .OrderBy(x => x)
            .ToListAsync();

    public async Task<(DashboardExamMetrics Metrics, IReadOnlyList<DashboardTaskItem> RecentTasks)> GetExamOverviewAsync(
        ExamDbContext db, IReadOnlyList<long>? departmentIds, IReadOnlyList<long> assignedTaskIds)
    {
        var taskQuery = db.ExamTasks.AsNoTracking()
            .Where(t => departmentIds == null || departmentIds.Contains(t.DepartmentId) || assignedTaskIds.Contains(t.Id));

        var statusCounts = await taskQuery
            .GroupBy(t => new { t.Status, t.ResultStatus })
            .Select(g => new { g.Key.Status, g.Key.ResultStatus, Count = g.Count() })
            .ToListAsync();

        var publishedCount = statusCounts.Where(x => x.Status == "Published").Sum(x => x.Count);
        var draftCount = statusCounts.Where(x => x.Status == "Draft").Sum(x => x.Count);
        var closedUnpublished = statusCounts.Where(x => x.Status == "Closed" && x.ResultStatus != "Published").Sum(x => x.Count);
        var releasedCount = statusCounts.Where(x => x.ResultStatus == "Published").Sum(x => x.Count);

        var scopedTaskIds = await taskQuery.Select(t => t.Id).ToListAsync();

        int totalAssignments = 0;
        int completedAssignments = 0;
        int pendingReviews = 0;
        decimal? avgPassRate = null;

        if (scopedTaskIds.Count > 0)
        {
            totalAssignments = await db.ExamAssignments.AsNoTracking()
                .CountAsync(a => scopedTaskIds.Contains(a.TaskId) && a.RevokedAt == null);

            completedAssignments = await (from a in db.ExamAssignments.AsNoTracking()
                                          join att in db.ExamAttempts.AsNoTracking() on a.Id equals att.AssignmentId
                                          where scopedTaskIds.Contains(a.TaskId) && a.RevokedAt == null
                                                && att.SubmittedAt != null && att.Status != "Voided"
                                          select a.Id)
                .Distinct()
                .CountAsync();

            var reviewTypes = new[] { ReviewTypes.FormatAnomaly, ReviewTypes.Dispute, ReviewTypes.VoidRequest };
            pendingReviews = await (from att in db.ExamAttempts.AsNoTracking()
                                    join a in db.ExamAssignments.AsNoTracking() on att.AssignmentId equals a.Id
                                    where scopedTaskIds.Contains(a.TaskId)
                                          && att.SubmittedAt != null && att.Status != "Voided"
                                          && (db.AttemptAnswers.AsNoTracking().Any(ans => ans.AttemptId == att.Id && ans.GradingStatus == "Invalid")
                                              || db.AttemptEvents.AsNoTracking().Any(ev => ev.AttemptId == att.Id && reviewTypes.Contains(ev.EventType)))
                                    select att.Id)
                .CountAsync();

            var releaseAgg = await (from t in db.ExamTasks.AsNoTracking()
                                    join r in db.ResultReleases.AsNoTracking() on t.ResultReleaseId equals r.Id
                                    join item in db.ResultReleaseItems.AsNoTracking() on r.Id equals item.ReleaseId
                                    where scopedTaskIds.Contains(t.Id) && t.ResultStatus == "Published" && item.Passed != null
                                    group item by 1 into g
                                    select new { Total = g.Count(), Passed = g.Count(x => x.Passed == true) })
                .FirstOrDefaultAsync();

            if (releaseAgg is not null && releaseAgg.Total > 0)
            {
                avgPassRate = Math.Round(releaseAgg.Passed * 100m / releaseAgg.Total, 1);
            }
        }

        var recentRaw = await (from t in taskQuery
                               join d in db.Departments.AsNoTracking() on t.DepartmentId equals d.Id
                               orderby t.UpdatedAt descending, t.Id descending
                               select new
                               {
                                   t.Id,
                                   t.Code,
                                   t.Title,
                                   DepartmentName = d.Name,
                                   t.Status,
                                   t.ResultStatus,
                                   t.AvailableFrom,
                                   t.AvailableTo
                               })
            .Take(6)
            .ToListAsync();

        var recentIds = recentRaw.Select(x => x.Id).ToArray();
        var assignCountMap = recentIds.Length == 0
            ? new Dictionary<long, int>()
            : await db.ExamAssignments.AsNoTracking()
                .Where(a => recentIds.Contains(a.TaskId) && a.RevokedAt == null)
                .GroupBy(a => a.TaskId)
                .Select(g => new { TaskId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.TaskId, x => x.Count);

        var completedCountMap = recentIds.Length == 0
            ? new Dictionary<long, int>()
            : await (from a in db.ExamAssignments.AsNoTracking()
                     join att in db.ExamAttempts.AsNoTracking() on a.Id equals att.AssignmentId
                     where recentIds.Contains(a.TaskId) && a.RevokedAt == null && att.SubmittedAt != null && att.Status != "Voided"
                     select new { a.TaskId, a.Id })
                .Distinct()
                .GroupBy(x => x.TaskId)
                .Select(g => new { TaskId = g.Key, Count = g.Count() })
                .ToDictionaryAsync(x => x.TaskId, x => x.Count);

        var recentTasks = recentRaw.Select(x => new DashboardTaskItem(
            x.Id, x.Code, x.Title, x.DepartmentName, x.Status, x.ResultStatus,
            x.AvailableFrom, x.AvailableTo,
            assignCountMap.GetValueOrDefault(x.Id),
            completedCountMap.GetValueOrDefault(x.Id))).ToList();

        var metrics = new DashboardExamMetrics(
            publishedCount, draftCount, closedUnpublished, releasedCount,
            totalAssignments, completedAssignments, pendingReviews, avgPassRate);

        return (metrics, recentTasks);
    }

    public async Task<DashboardQuestionMetrics> GetQuestionOverviewAsync(ExamDbContext db, IReadOnlyList<long>? departmentIds)
    {
        // 与 QuestionRepository.VisibleBanks 同口径：共享题库仅对祖先部门子树可见，禁止无条件 || b.IsShared。
        var bankQuery = departmentIds is null
            ? db.QuestionBanks.AsNoTracking()
            : db.QuestionBanks.AsNoTracking().Where(b =>
                departmentIds.Contains(b.DepartmentId)
                || (b.IsShared && db.Departments.Any(target =>
                    departmentIds.Contains(target.Id)
                    && db.Departments.Any(owner => owner.Id == b.DepartmentId && target.Path.StartsWith(owner.Path)))));
        var bankIds = await bankQuery.Select(b => b.Id).ToListAsync();
        if (bankIds.Count == 0)
            return new DashboardQuestionMetrics(0, 0, 0, 0, 0, 0);

        var qStats = await db.Questions.AsNoTracking()
            .Where(q => bankIds.Contains(q.BankId) && q.Status != "Archived")
            .GroupBy(q => new { q.Status, q.Type })
            .Select(g => new { g.Key.Status, g.Key.Type, Count = g.Count() })
            .ToListAsync();

        return new DashboardQuestionMetrics(
            bankIds.Count,
            qStats.Where(x => x.Status == "Published").Sum(x => x.Count),
            qStats.Where(x => x.Status == "Draft").Sum(x => x.Count),
            qStats.Where(x => x.Type == "SingleChoice").Sum(x => x.Count),
            qStats.Where(x => x.Type == "MultipleChoice").Sum(x => x.Count),
            qStats.Where(x => x.Type == "TrueFalse").Sum(x => x.Count));
    }

    public async Task<IReadOnlyList<DashboardSubmissionBucket>> GetRecentSubmissionBucketsAsync(
        ExamDbContext db, IReadOnlyList<long>? departmentIds, IReadOnlyList<long> assignedTaskIds, DateTime sinceUtc)
    {
        var taskIds = await db.ExamTasks.AsNoTracking()
            .Where(t => departmentIds == null || departmentIds.Contains(t.DepartmentId) || assignedTaskIds.Contains(t.Id))
            .Select(t => t.Id)
            .ToListAsync();
        if (taskIds.Count == 0) return [];

        // 按 (Year, Month, Day, Hour) 在 PostgreSQL 侧分组计数，绝不把交卷明细拉进内存。
        var rows = await (from att in db.ExamAttempts.AsNoTracking()
                          join a in db.ExamAssignments.AsNoTracking() on att.AssignmentId equals a.Id
                          where taskIds.Contains(a.TaskId)
                                && a.RevokedAt == null
                                && att.SubmittedAt != null
                                && att.Status != "Voided"
                                && att.SubmittedAt >= sinceUtc
                          group att by new
                          {
                              att.SubmittedAt!.Value.Year,
                              att.SubmittedAt!.Value.Month,
                              att.SubmittedAt!.Value.Day,
                              att.SubmittedAt!.Value.Hour
                          } into g
                          select new { g.Key.Year, g.Key.Month, g.Key.Day, g.Key.Hour, Count = g.Count() })
            .ToListAsync();

        return rows.Select(r => new DashboardSubmissionBucket(
            new DateTime(r.Year, r.Month, r.Day, r.Hour, 0, 0, DateTimeKind.Utc), r.Count)).ToList();
    }

    public async Task<IReadOnlyList<DashboardDeptRailItem>> GetDepartmentRailsAsync(
        ExamDbContext db, IReadOnlyList<long>? departmentIds, int limit = 5)
    {
        var depts = await db.Departments.AsNoTracking()
            .Where(d => d.IsActive && (departmentIds == null || departmentIds.Contains(d.Id)))
            .OrderBy(d => d.SortOrder).ThenBy(d => d.Id)
            .Select(d => new { d.Id, d.Name })
            .Take(limit)
            .ToListAsync();
        if (depts.Count == 0) return [];

        var deptIdList = depts.Select(d => d.Id).ToArray();
        var memberCounts = await db.Users.AsNoTracking()
            .Where(u => u.Status == "Active" && u.PrimaryDepartmentId != null && deptIdList.Contains(u.PrimaryDepartmentId.Value))
            .GroupBy(u => u.PrimaryDepartmentId!.Value)
            .Select(g => new { DeptId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.DeptId, x => x.Count);

        var assignCounts = await db.ExamAssignments.AsNoTracking()
            .Where(a => a.RevokedAt == null && deptIdList.Contains(a.DepartmentIdSnapshot))
            .GroupBy(a => a.DepartmentIdSnapshot)
            .Select(g => new { DeptId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.DeptId, x => x.Count);

        var completedCounts = await (from a in db.ExamAssignments.AsNoTracking()
                                     join att in db.ExamAttempts.AsNoTracking() on a.Id equals att.AssignmentId
                                     where a.RevokedAt == null && deptIdList.Contains(a.DepartmentIdSnapshot)
                                           && att.SubmittedAt != null && att.Status != "Voided"
                                     select new { a.DepartmentIdSnapshot, a.Id })
            .Distinct()
            .GroupBy(x => x.DepartmentIdSnapshot)
            .Select(g => new { DeptId = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.DeptId, x => x.Count);

        return depts.Select(d =>
        {
            var members = memberCounts.GetValueOrDefault(d.Id);
            var assigned = assignCounts.GetValueOrDefault(d.Id);
            var completed = completedCounts.GetValueOrDefault(d.Id);
            var completionPct = assigned > 0 ? Math.Min(100, (int)Math.Round(completed * 100.0 / assigned)) : 0;
            var coveragePct = members > 0 ? Math.Min(100, (int)Math.Round(assigned * 100.0 / members)) : 0;
            return new DashboardDeptRailItem(d.Id, d.Name, members, assigned, completed, completionPct, coveragePct);
        }).ToList();
    }

    public async Task<IReadOnlyList<(long Id, string Action, string ActorRole, string? ActorName, string EntityType, long? EntityId, DateTime CreatedAt)>> GetRecentAuditEventsAsync(
        ExamDbContext db, long? actorId = null, int limit = 6)
        => await (from ev in db.AuditEvents.AsNoTracking()
                  where actorId == null || ev.ActorId == actorId
                  join u in db.Users.AsNoTracking() on ev.ActorId equals u.Id into users
                  from u in users.DefaultIfEmpty()
                  orderby ev.CreatedAt descending, ev.Id descending
                  select new ValueTuple<long, string, string, string?, string, long?, DateTime>(
                      ev.Id, ev.Action, ev.ActorRole ?? "User", u != null ? u.DisplayName : null, ev.EntityType, ev.EntityId, ev.CreatedAt))
            .Take(limit)
            .ToListAsync();

    public async Task<DashboardSystemPulseDto> GetSystemPulseAsync(ExamDbContext db, DateTime todayStartUtc)
    {
        var schemaVersion = await db.Database
            .SqlQueryRaw<string>("SELECT schema_version AS \"Value\" FROM schema_meta WHERE id = 1")
            .FirstOrDefaultAsync() ?? SchemaVersion.Expected;

        var outboxPending = await db.OutboxMessages.AsNoTracking()
            .CountAsync(x => x.Status == "Pending" || x.Status == "Processing");
        var outboxSent = await db.OutboxMessages.AsNoTracking()
            .CountAsync(x => x.Status == "Sent");
        var todayAudits = await db.AuditEvents.AsNoTracking()
            .CountAsync(x => x.CreatedAt >= todayStartUtc);
        var activeDepts = await db.Departments.AsNoTracking()
            .CountAsync(x => x.IsActive);

        return new DashboardSystemPulseDto(schemaVersion, true, outboxPending, outboxSent, todayAudits, activeDepts);
    }
}
