using ExamOps.DAL;
using ExamOps.DAL.Repositories;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;

namespace ExamOps.BLL;

public sealed class DashboardService(
    IUnitOfWork uow,
    DashboardRepository dashboard,
    AttemptRepository attempts,
    OrganizationService organization,
    DataScopeService scope,
    ICurrentUser currentUser,
    IClock clock)
{
    public async Task<DashboardOverviewDto> GetOverviewAsync()
    {
        await currentUser.LoadAsync();
        if (!currentUser.IsAuthenticated || currentUser.Id is not { } userId)
            throw new UnauthorizedAccessException("需要登录");

        var roles = await dashboard.GetRoleNamesAsync(uow.Db, userId);

        OrganizationSummary? orgSummary = null;

        var isCandidate = currentUser.HasRole(RoleCodes.Candidate);
        var isCandidateOnly = currentUser.Roles.Count > 0 && currentUser.Roles.All(r => r.Code == RoleCodes.Candidate);

        DashboardExamMetrics? examMetrics = null;
        IReadOnlyList<DashboardTaskItem> recentTasks = [];
        IReadOnlyList<DashboardSubmissionBucket> submissionBuckets = [];
        if (!isCandidateOnly && currentUser.HasPermission(Permissions.ExamTaskRead))
        {
            var deptIds = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamTaskRead);
            var assigned = await scope.GetAssignedTaskIdsAsync(Permissions.ExamTaskRead);
            var examData = await dashboard.GetExamOverviewAsync(uow.Db, deptIds, assigned);
            examMetrics = examData.Metrics;
            recentTasks = examData.RecentTasks;
            submissionBuckets = await dashboard.GetRecentSubmissionBucketsAsync(uow.Db, deptIds, assigned, clock.UtcNow.AddMonths(-11));
        }
        // 组织概览按权限条件化加载：含 org.* 的系统角色（考生等）无需此卡片，避免每次进首页都白跑 3 次冗余查询。
        else if (currentUser.HasAnyPermission(Permissions.DepartmentRead, Permissions.UserRead, Permissions.RoleAssign))
        {
            orgSummary = await organization.GetSummaryAsync();
        }

        DashboardQuestionMetrics? questionMetrics = null;
        if (currentUser.HasPermission(Permissions.QuestionRead))
        {
            var qDeptIds = await scope.GetAccessibleDepartmentIdsAsync(Permissions.QuestionRead);
            questionMetrics = await dashboard.GetQuestionOverviewAsync(uow.Db, qDeptIds);
        }

        IReadOnlyList<MyExamRow> myExams = [];
        if (isCandidate)
        {
            var myExamsPage = await attempts.GetMyPagedAsync(uow.Db, userId, 1, 5);
            myExams = myExamsPage.Items;
        }

        var localToday = TimeFormat.ToLocal(clock.UtcNow).Date;
        var todayStartUtc = clock.UtcNow.Date;
        var (lineSeries, barSeries) = BuildChartSeries(localToday, submissionBuckets, recentTasks, questionMetrics, examMetrics);

        IReadOnlyList<DashboardDeptRailItem> deptRails = [];
        if (!isCandidateOnly && currentUser.HasAnyPermission(Permissions.DepartmentRead, Permissions.ExamTaskRead))
        {
            var deptScope = await scope.GetAccessibleDepartmentIdsAsync(Permissions.DepartmentRead);
            deptRails = await dashboard.GetDepartmentRailsAsync(uow.Db, deptScope);
        }

        var canReadAudit = currentUser.HasPermission(Permissions.AuditRead);
        IReadOnlyList<DashboardAuditTimelineItem> auditTimeline = [];
        if (!isCandidateOnly && canReadAudit)
        {
            // 非全局视野只取本人审计，杜绝向部门用户泄漏他人或平台级日志。
            var rawAudits = scope.HasGlobalAccess(Permissions.AuditRead)
                ? await dashboard.GetRecentAuditEventsAsync(uow.Db)
                : await dashboard.GetRecentAuditEventsAsync(uow.Db, userId);
            auditTimeline = rawAudits.Select(MapAuditTimeline).ToList();
        }

        var radarItems = BuildRadarItems(examMetrics, questionMetrics, recentTasks);
        var questionMeterSegments = BuildQuestionMeterSegments(questionMetrics);
        DashboardSystemPulseDto? systemPulse = null;
        if (!isCandidateOnly && (canReadAudit || currentUser.Roles.Any(r => RoleCodes.IsAdmin(r.Code))))
            systemPulse = await dashboard.GetSystemPulseAsync(uow.Db, todayStartUtc);

        return new DashboardOverviewDto(
            currentUser.DisplayName ?? currentUser.Username ?? "用户",
            roles,
            isCandidate,
            orgSummary,
            examMetrics,
            questionMetrics,
            recentTasks,
            myExams,
            lineSeries,
            barSeries,
            radarItems,
            deptRails,
            auditTimeline,
            questionMeterSegments,
            systemPulse,
            currentUser.HasPermission(Permissions.ExamTaskCreate),
            currentUser.HasPermission(Permissions.DepartmentCreate),
            currentUser.HasPermission(Permissions.QuestionImport),
            currentUser.HasPermission(Permissions.ExamAttemptRead),
            currentUser.HasPermission(Permissions.ExamResultPublish),
            currentUser.HasPermission(Permissions.ReportRead));
    }

    private static IReadOnlyList<DashboardRadarItem> BuildRadarItems(
        DashboardExamMetrics? exam,
        DashboardQuestionMetrics? questions,
        IReadOnlyList<DashboardTaskItem> recentTasks)
    {
        var items = new List<DashboardRadarItem>();
        if (exam is not null)
        {
            if (exam.PendingReviewCount > 0)
                items.Add(new("review", "待复核异常答卷", "存在判分异议或格式异常需人工确认", exam.PendingReviewCount, "warning", "/exams/reviews"));
            if (exam.ClosedUnpublishedCount > 0)
                items.Add(new("release", "已关考待公布成绩", "考试已结束，等待生成正式成绩快照", exam.ClosedUnpublishedCount, "info", "/exams/publication"));
            var activeUnfinished = recentTasks.Count(t => t.Status == "Published" && t.AssignmentCount > t.CompletedCount);
            if (activeUnfinished > 0)
                items.Add(new("urge", "进行中考试待催考", "仍有考生未完成作答，可查看未考名单", activeUnfinished, "info", "/exams/assignments"));
        }
        if (questions is not null && questions.DraftQuestionCount > 0)
        {
            items.Add(new("draft-q", "题库待发布草稿题", "发布后即可用于快速组卷与随机抽题", questions.DraftQuestionCount, "warning", "/content/questions"));
        }
        return items;
    }

    private static IReadOnlyList<DashboardMeterSegment> BuildQuestionMeterSegments(DashboardQuestionMetrics? q)
    {
        if (q is null) return [];
        var total = q.SingleChoiceCount + q.MultipleChoiceCount + q.TrueFalseCount + q.DraftQuestionCount;
        var targetPool = Math.Max(total, 50);
        var gap = Math.Max(0, targetPool - total);
        static string Pct(int part, int whole) => whole <= 0 ? "0%" : $"{Math.Round(part * 100.0 / whole)}%";
        return
        [
            new("single", "单选题", q.SingleChoiceCount, Pct(q.SingleChoiceCount, targetPool), "p"),
            new("multi", "多选题", q.MultipleChoiceCount, Pct(q.MultipleChoiceCount, targetPool), "a"),
            new("tf", "判断题", q.TrueFalseCount, Pct(q.TrueFalseCount, targetPool), "d"),
            new("draft", "草稿题", q.DraftQuestionCount, Pct(q.DraftQuestionCount, targetPool), "o"),
            new("gap", "目标余量", gap, Pct(gap, targetPool), "f")
        ];
    }

    private static DashboardAuditTimelineItem MapAuditTimeline(
        (long Id, string Action, string ActorRole, string? ActorName, string EntityType, long? EntityId, DateTime CreatedAt) row)
    {
        var (label, tone) = row.Action switch
        {
            "exam.quick_publish" => ("极速发布考试", "success"),
            "exam_task.publish" => ("发布考试任务", "info"),
            "exam_task.revoke" or "exam_assignment.revoke" => ("撤回考务安排", "warning"),
            "exam_assignment.batch_create" => ("批量下发考生", "info"),
            "exam_result.publish" => ("公布正式成绩", "success"),
            "org.user.create" or "org.user.import" => ("新增/导入用户", "info"),
            "auth.login_failed" => ("登录鉴权拦截", "warning"),
            "auth.login" => ("登录考试平台", "neutral"),
            _ => (row.Action, "neutral")
        };
        var actor = !string.IsNullOrWhiteSpace(row.ActorName)
            ? row.ActorName!
            : row.ActorRole == "System" ? "系统调度" : "匿名访客";
        var entity = row.EntityId is > 0 ? $"{row.EntityType} #{row.EntityId}" : row.EntityType;
        return new DashboardAuditTimelineItem(row.Id, row.Action, label, actor, entity, row.CreatedAt, tone);
    }

    private static (IReadOnlyList<DashboardSeriesDto> Line, IReadOnlyList<DashboardSeriesDto> Bar) BuildChartSeries(
        DateTime localToday,
        IReadOnlyList<DashboardSubmissionBucket> submissionBuckets,
        IReadOnlyList<DashboardTaskItem> recentTasks,
        DashboardQuestionMetrics? questions,
        DashboardExamMetrics? exams)
    {
        // 小时桶按本地日期聚合为按天计数，桶内 Count 累加而非重复计 1。
        var dailyCounts = new Dictionary<DateTime, int>();
        foreach (var bucket in submissionBuckets)
        {
            var day = TimeFormat.ToLocal(bucket.BucketUtc).Date;
            dailyCounts.TryGetValue(day, out var current);
            dailyCounts[day] = current + bucket.Count;
        }

        var day7 = Enumerable.Range(0, 7).Select(i =>
        {
            var d = localToday.AddDays(i - 6);
            var cnt = dailyCounts.GetValueOrDefault(d);
            return new DashboardChartPoint(d.ToString("MM/dd"), d.ToString("yyyy-MM-dd"), cnt);
        }).ToArray();

        var day14 = Enumerable.Range(0, 14).Select(i =>
        {
            var d = localToday.AddDays(i - 13);
            var cnt = dailyCounts.GetValueOrDefault(d);
            return new DashboardChartPoint(d.ToString("M/d"), d.ToString("yyyy-MM-dd"), cnt);
        }).ToArray();

        var month6 = Enumerable.Range(0, 6).Select(i =>
        {
            var m = new DateTime(localToday.Year, localToday.Month, 1).AddMonths(i - 5);
            var cnt = dailyCounts.Where(x => x.Key.Year == m.Year && x.Key.Month == m.Month).Sum(x => x.Value);
            return new DashboardChartPoint($"{m.Month}月", m.ToString("yyyy年MM月"), cnt);
        }).ToArray();

        var line = new List<DashboardSeriesDto>
        {
            new("7d", "7天", "近 7 日交卷趋势", "人次", day7),
            new("14d", "14天", "近 14 日交卷趋势", "人次", day14),
            new("6m", "半年", "近 6 个月交卷趋势", "人次", month6)
        };

        var taskPoints = recentTasks.Count > 0
            ? recentTasks.Take(6).Select((t, idx) => new DashboardChartPoint(
                $"T{idx + 1}",
                t.Title.Length > 14 ? t.Title[..14] + "…" : t.Title,
                t.CompletedCount)).ToArray()
            : [new DashboardChartPoint("暂无", "暂无考试任务", 0)];

        var qPoints = questions is not null
            ? new[]
            {
                new DashboardChartPoint("单选", "单选题", questions.SingleChoiceCount),
                new DashboardChartPoint("多选", "多选题", questions.MultipleChoiceCount),
                new DashboardChartPoint("判断", "判断题", questions.TrueFalseCount),
                new DashboardChartPoint("已发", "已发布题目", questions.PublishedQuestionCount),
                new DashboardChartPoint("草稿", "草稿题目", questions.DraftQuestionCount)
            }
            : new[]
            {
                new DashboardChartPoint("发布", "已发布任务", exams?.PublishedTaskCount ?? 0),
                new DashboardChartPoint("草稿", "草稿任务", exams?.DraftTaskCount ?? 0),
                new DashboardChartPoint("已公布", "已公布成绩", exams?.ReleasedTaskCount ?? 0),
                new DashboardChartPoint("复核", "待复核答卷", exams?.PendingReviewCount ?? 0)
            };

        var bar = new List<DashboardSeriesDto>
        {
            new("week", "周", "近 7 日参考人次", "人次", day7),
            new("tasks", "任务", "近期任务完成人次", "人次", taskPoints),
            new("bank", "题库", questions is not null ? "题库与题型规模" : "任务状态分布", "项", qPoints)
        };

        return (line, bar);
    }
}
