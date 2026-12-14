namespace ExamOps.Model.Dtos;

public sealed record QuickBankSummary(
    long BankId,
    string BankName,
    long DepartmentId,
    string DepartmentName,
    int SingleCount,
    int MultipleCount,
    int TrueFalseCount,
    int DraftCount);

public sealed record QuickPublishRequest(
    long DepartmentId,
    long BankId,
    string ExamTitle,
    string? Description,
    string SelectionMode, // "AllFixed" or "RandomByType"
    bool IncludeSingle,
    int SingleCount,
    decimal SingleScore,
    bool IncludeMultiple,
    int MultipleCount,
    decimal MultipleScore,
    bool IncludeTrueFalse,
    int TrueFalseCount,
    decimal TrueFalseScore,
    DateTime AvailableFrom,
    DateTime AvailableTo,
    int DurationMinutes,
    int AttemptLimit,
    decimal? PassScore,
    string ResultReleasePolicy,
    bool AssignWholeDepartment,
    bool IncludeDescendants,
    string? IdempotencyKey = null,
    string AnswerReviewPolicy = "WrongOnlyAfterRelease");

public sealed record QuickPublishResult(
    long PaperId,
    long PaperVersionId,
    long TaskId,
    string TaskCode,
    long? BatchId,
    int TotalQuestionCount,
    decimal TotalScore);

public sealed record QuickPublishPreviewOption(string Label, string Text, bool IsCorrect);

public sealed record QuickPublishPreviewQuestion(
    string Type,
    string TypeLabel,
    string Stem,
    IReadOnlyList<QuickPublishPreviewOption> Options,
    string ReferenceAnswer,
    string? Analysis,
    decimal Score);

public sealed record QuickPublishDryRunPreview(
    long DepartmentId,
    string DepartmentName,
    long BankId,
    string BankName,
    string ExamTitle,
    int TotalQuestionCount,
    decimal TotalScore,
    int AudienceCount,
    IReadOnlyList<string> TypeBreakdown,
    IReadOnlyList<QuickPublishPreviewQuestion> Questions,
    string? Note);
