namespace ExamOps.Model.Dtos;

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
    DashboardSystemPulseDto SystemPulse,
    bool CanQuickPublish,
    bool CanManageDepartments,
    bool CanImportQuestions,
    bool CanReviewAttempts,
    bool CanPublishResults,
    bool CanViewReports);
