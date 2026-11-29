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
        if (currentUser.HasAnyPermission(Permissions.DepartmentRead, Permissions.UserRead, Permissions.RoleAssign))
            orgSummary = await organization.GetSummaryAsync();

        var isCandidate = currentUser.HasRole(RoleCodes.Candidate);
        var isCandidateOnly = currentUser.Roles.Count > 0 && currentUser.Roles.All(r => r.Code == RoleCodes.Candidate);

        DashboardExamMetrics? examMetrics = null;
        IReadOnlyList<DashboardTaskItem> recentTasks = [];
        IReadOnlyList<DateTime> submissionDates = [];
        if (!isCandidateOnly && currentUser.HasPermission(Permissions.ExamTaskRead))
        {
            var deptIds = await scope.GetAccessibleDepartmentIdsAsync(Permissions.ExamTaskRead);
            var assigned = await scope.GetAssignedTaskIdsAsync(Permissions.ExamTaskRead);
            var examData = await dashboard.GetExamOverviewAsync(uow.Db, deptIds, assigned);
            examMetrics = examData.Metrics;
            recentTasks = examData.RecentTasks;
            submissionDates = await dashboard.GetRecentSubmissionDatesAsync(uow.Db, deptIds, assigned, clock.UtcNow.AddMonths(-11));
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
        var localDates = submissionDates.Select(d => TimeFormat.ToLocal(d).Date).ToList();
        var (lineSeries, barSeries) = BuildChartSeries(localToday, localDates, recentTasks, questionMetrics, examMetrics);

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
            currentUser.HasPermission(Permissions.ExamTaskCreate),
            currentUser.HasPermission(Permissions.DepartmentCreate),
            currentUser.HasPermission(Permissions.QuestionImport),
            currentUser.HasPermission(Permissions.ExamAttemptRead),
            currentUser.HasPermission(Permissions.ExamResultPublish),
            currentUser.HasPermission(Permissions.ReportRead));
    }

    private static (IReadOnlyList<DashboardSeriesDto> Line, IReadOnlyList<DashboardSeriesDto> Bar) BuildChartSeries(
        DateTime localToday,
        IReadOnlyList<DateTime> submissionDates,
        IReadOnlyList<DashboardTaskItem> recentTasks,
        DashboardQuestionMetrics? questions,
        DashboardExamMetrics? exams)
    {
        var day7 = Enumerable.Range(0, 7).Select(i =>
        {
            var d = localToday.AddDays(i - 6);
            var cnt = submissionDates.Count(x => x == d);
            return new DashboardChartPoint(d.ToString("MM/dd"), d.ToString("yyyy-MM-dd"), cnt);
        }).ToArray();

        var day14 = Enumerable.Range(0, 14).Select(i =>
        {
            var d = localToday.AddDays(i - 13);
            var cnt = submissionDates.Count(x => x == d);
            return new DashboardChartPoint(d.ToString("M/d"), d.ToString("yyyy-MM-dd"), cnt);
        }).ToArray();

        var month6 = Enumerable.Range(0, 6).Select(i =>
        {
            var m = new DateTime(localToday.Year, localToday.Month, 1).AddMonths(i - 5);
            var cnt = submissionDates.Count(x => x.Year == m.Year && x.Month == m.Month);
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
