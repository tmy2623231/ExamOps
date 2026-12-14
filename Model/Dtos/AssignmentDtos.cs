using ExamOps.Model.Common;

namespace ExamOps.Model.Dtos;

public sealed record AssignmentTargetInput(
    IReadOnlyList<long> UserIds, IReadOnlyList<long> DepartmentIds, bool IncludeDescendants,
    bool ReissueRevoked, bool InheritAttempts);

public sealed record AssignmentPreviewRow(
    long UserId, string DisplayName, string DepartmentName, string Outcome, string? Message, long? ExistingAssignmentId);

public sealed record AssignmentPreview(
    long TaskId, long TaskRowVersion, int TotalCount, IReadOnlyList<AssignmentPreviewRow> Rows,
    int EligibleCount, int SkippedCount, int FailedCount);

public sealed record AssignExamInput(AssignmentTargetInput Target, long TaskRowVersion);
public sealed record AssignmentMutationResult(long BatchId, long TaskId);
public sealed record AssignmentBatchRowDto(
    long Id, long BatchId, int RowNo, long? UserId, string? DisplayName, string Status,
    long? AssignmentId, string ErrorJson, long RowVersion);
public sealed record AssignmentBatchDetail(
    long Id, long TaskId, string TaskTitle, string Status, int TotalCount, int SuccessCount,
    int FailedCount, int SkippedCount, DateTime? StartedAt, DateTime? FinishedAt, DateTime CreatedAt,
    long RowVersion, PagedResult<AssignmentBatchRowDto> Rows);
public sealed record ExamAssignmentRow(
    long Id, long TaskId, string TaskTitle, long UserId, string DisplayName, long DepartmentIdSnapshot,
    string DepartmentName, string Status, DateTime AvailableFrom, DateTime AvailableTo,
    int AttemptLimit, int AttemptsUsed, int InheritedAttemptsUsed, int GrantedAttempts,
    long? CurrentAttemptId, string? CurrentAttemptStatus, DateTime CreatedAt, long RowVersion);
public sealed record AssignmentQuery(long TaskId, string? Status, string? Keyword, int PageIndex, int PageSize);
public sealed record RevokeAssignmentInput(long RowVersion, string Reason, string InProgressPolicy);
public sealed record GrantRetakeInput(long RowVersion, int ExtraAttempts, string Reason, DateTime? ExpiresAt);

/// <summary>批量补考范围常量（零 Schema 变更，复用 RetakeGrant 与 Assignment 状态机）。</summary>
public static class BatchRetakeModes
{
    public const string ExpiredOrFailed = "ExpiredOrFailed";
    public const string ExpiredOnly = "ExpiredOnly";
    public const string FailedOnly = "FailedOnly";
    public static readonly string[] All = [ExpiredOrFailed, ExpiredOnly, FailedOnly];
}

public sealed record PreviewBatchRetakeInput(long TaskId, string Mode);

/// <summary>AvailableTo 采用 Unspecified 业务挂钟时间，与 ExamTask/ExamAssignment 的时间约定一致。</summary>
public sealed record BatchRetakePreview(
    long TaskId,
    string TaskTitle,
    string Mode,
    int EligibleCount,
    int SkippedCount,
    IReadOnlyList<string> SampleUsers,
    IReadOnlyList<string> SkipReasons);

public sealed record GrantBatchRetakeInput(
    long TaskId,
    string Mode,
    int ExtraAttempts,
    DateTime? AvailableTo,
    string Reason);

public sealed record BatchRetakeResult(long TaskId, string Mode, int GrantedCount, int SkippedCount);

public sealed record SupplementNewMembersPreview(
    long TaskId,
    string TaskTitle,
    long? DepartmentId,
    string DepartmentName,
    int CandidateCount,
    IReadOnlyList<string> SampleUsers,
    string? Message);

public sealed record SupplementNewMembersResult(long TaskId, int GrantedCount, int SkippedCount);
