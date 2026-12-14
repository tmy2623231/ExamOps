using ExamOps.Model.Common;

namespace ExamOps.Model.Dtos;

public enum WorkflowStepState { Completed, Current, Upcoming }

public sealed record WorkflowStepItem(
    string Number,
    string Title,
    string Count,
    string Href,
    WorkflowStepState State);

/// <summary>看板「考务闭环」步骤轨：状态完全由实时指标推导，绝不硬编码完成/当前/待推进。</summary>
public static class DashboardWorkflow
{
    public static IReadOnlyList<WorkflowStepItem> BuildSteps(
        DashboardQuestionMetrics? questions,
        DashboardExamMetrics? exam)
    {
        var publishedQuestions = questions?.PublishedQuestionCount ?? 0;
        var published = exam?.PublishedTaskCount ?? 0;
        var draft = exam?.DraftTaskCount ?? 0;
        var closedUnpublished = exam?.ClosedUnpublishedCount ?? 0;
        var released = exam?.ReleasedTaskCount ?? 0;
        var pendingReview = exam?.PendingReviewCount ?? 0;
        var taskTotal = published + draft + closedUnpublished + released;

        WorkflowStepState[] states;
        if (taskTotal == 0 && publishedQuestions == 0)
            states = [WorkflowStepState.Current, WorkflowStepState.Upcoming, WorkflowStepState.Upcoming, WorkflowStepState.Upcoming];
        else if (published == 0 && released == 0 && closedUnpublished == 0)
            states = [WorkflowStepState.Completed, WorkflowStepState.Current, WorkflowStepState.Upcoming, WorkflowStepState.Upcoming];
        else if (pendingReview > 0 || (published > 0 && closedUnpublished == 0))
            states = [WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Current, WorkflowStepState.Upcoming];
        else if (pendingReview == 0 && closedUnpublished > 0)
            states = [WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Current];
        else
            states = [WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Completed];

        return
        [
            new WorkflowStepItem("01", "题库与组卷",
                questions is { } q ? $"{q.BankCount} 题库 · {q.PublishedQuestionCount} 题" : "题库与随机抽题",
                "/content/banks", states[0]),
            new WorkflowStepItem("02", "极速发考",
                exam is { } e ? $"{e.PublishedTaskCount} 进行中 · {e.DraftTaskCount} 草稿" : "创建考试",
                "/exams/quick-publish", states[1]),
            new WorkflowStepItem("03", "监考与复核",
                exam is { } e2 ? $"{e2.PendingReviewCount} 份待复核" : "答卷复核",
                "/exams/reviews", states[2]),
            new WorkflowStepItem("04", "公布与归档",
                exam is { } e3 ? $"{e3.ClosedUnpublishedCount} 场待公布" : "成绩公布",
                "/exams/publication", states[3])
        ];
    }
}

public sealed record DashboardExamMetrics(
    int PublishedTaskCount,
    int DraftTaskCount,
    int ClosedUnpublishedCount,
    int ReleasedTaskCount,
    int TotalAssignmentCount,
    int CompletedAssignmentCount,
    int PendingReviewCount,
    decimal? AveragePassRate);

public sealed record DashboardQuestionMetrics(
    int BankCount,
    int PublishedQuestionCount,
    int DraftQuestionCount,
    int SingleChoiceCount,
    int MultipleChoiceCount,
    int TrueFalseCount);

public sealed record DashboardTaskItem(
    long Id,
    string Code,
    string Title,
    string DepartmentName,
    string Status,
    string ResultStatus,
    DateTime AvailableFrom,
    DateTime AvailableTo,
    int AssignmentCount,
    int CompletedCount);

public sealed record DashboardChartPoint(string ShortLabel, string FullLabel, int Value);

public sealed record DashboardSubmissionBucket(DateTime BucketUtc, int Count);

public sealed record DashboardSeriesDto(
    string Key,
    string Label,
    string Title,
    string Unit,
    IReadOnlyList<DashboardChartPoint> Points);

public sealed record DashboardRadarItem(
    string Key,
    string Title,
    string Subtitle,
    int Count,
    string Tone,
    string Href);

public sealed record DashboardDeptRailItem(
    long DepartmentId,
    string DepartmentName,
    int MemberCount,
    int AssignedCount,
    int CompletedCount,
    int CompletionPct,
    int CoveragePct);

public sealed record DashboardAuditTimelineItem(
    long Id,
    string Action,
    string Label,
    string ActorName,
    string EntityLabel,
    DateTime CreatedAtUtc,
    string Tone);

public sealed record DashboardMeterSegment(
    string Key,
    string Label,
    int Count,
    string ShareText,
    string CssKey);

public sealed record DashboardSystemPulseDto(
    string SchemaVersion,
    bool DbHealthy,
    int OutboxPendingCount,
    int OutboxDeliveredCount,
    int TodayAuditCount,
    int ActiveDepartmentCount);

public sealed record DashboardOverviewDto(
    string DisplayName,
    IReadOnlyList<string> RoleNames,
    bool IsCandidate,
    OrganizationSummary? OrgSummary,
    DashboardExamMetrics? ExamMetrics,
    DashboardQuestionMetrics? QuestionMetrics,
    IReadOnlyList<DashboardTaskItem> RecentTasks,
    IReadOnlyList<MyExamRow> MyExams,
    IReadOnlyList<DashboardSeriesDto> LineSeries,
    IReadOnlyList<DashboardSeriesDto> BarSeries,
    IReadOnlyList<DashboardRadarItem> RadarItems,
    IReadOnlyList<DashboardDeptRailItem> DepartmentRails,
    IReadOnlyList<DashboardAuditTimelineItem> AuditTimeline,
    IReadOnlyList<DashboardMeterSegment> QuestionMeterSegments,
    DashboardSystemPulseDto? SystemPulse,
    bool CanQuickPublish,
    bool CanManageDepartments,
    bool CanImportQuestions,
    bool CanReviewAttempts,
    bool CanPublishResults,
    bool CanViewReports);

/// <summary>考中进度单行：名单明细与统计共用，绝不因弹窗展示上限而漏人。</summary>
public sealed record TaskProgressItemDto(
    long AssignmentId,
    string DisplayName,
    string DepartmentName,
    string Status,
    string? CurrentAttemptStatus);

public sealed record TaskProgressSummaryDto(
    long TaskId,
    string TaskTitle,
    DateTime AvailableTo,
    int TotalCount,
    int NotStartedCount,
    int InProgressCount,
    int SubmittedCount,
    IReadOnlyList<TaskProgressItemDto> NotStartedItems,
    IReadOnlyList<TaskProgressItemDto> DisplayRows,
    bool RowsTruncated);

/// <summary>一键复制的催考话术：自带考试名称、截止时间、直达链接与未考全员名单。</summary>
public static class UrgeMessageFormatter
{
    public static string Build(string taskTitle, DateTime availableTo, string shareUrl,
        IReadOnlyList<TaskProgressItemDto> notStarted)
    {
        var names = string.Join("、", notStarted.Select(x => $"{x.DisplayName}({x.DepartmentName})"));
        return $"【催考提醒】考试《{taskTitle}》将于 {TimeFormat.Display(availableTo)} 截止，尚有 {notStarted.Count} 人未开始参考：{names}。请点击链接直达开考：{shareUrl}";
    }
}
