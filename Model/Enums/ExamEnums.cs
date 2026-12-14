namespace ExamOps.Model.Enums;

public static class ExamTaskStatus
{
    public const string Draft = "Draft";
    public const string Published = "Published";
    public const string Closed = "Closed";
    public const string Revoked = "Revoked";
    public const string Archived = "Archived";
}

public static class AssignmentStatus
{
    public const string Pending = "Pending";
    public const string Available = "Available";
    public const string InProgress = "InProgress";
    public const string Submitted = "Submitted";
    public const string Graded = "Graded";
    public const string Closed = "Closed";
    public const string Expired = "Expired";
    public const string Revoked = "Revoked";
}

public static class AttemptStatus
{
    public const string InProgress = "InProgress";
    public const string Submitted = "Submitted";
    public const string AutoSubmitted = "AutoSubmitted";
    public const string Graded = "Graded";
    public const string Voided = "Voided";
}

public static class RevocationScope
{
    public const string KeepScore = "KeepScore";
    public const string VoidScore = "VoidScore";
    public const string ForceSubmit = "ForceSubmit";
    public const string VoidAttempt = "VoidAttempt";
}

public static class OutboxStatus
{
    public const string Pending = "Pending";
    public const string Processing = "Processing";
    public const string Sent = "Sent";
    public const string Dead = "Dead";
}

/// <summary>成绩公布后错题与解析的开放策略；默认仅开放错题，严格由服务端防泄密门控执行。</summary>
public static class AnswerReviewPolicy
{
    public const string Disabled = "Disabled";
    public const string WrongOnlyAfterRelease = "WrongOnlyAfterRelease";
    public const string FullAfterRelease = "FullAfterRelease";
    public const string Default = WrongOnlyAfterRelease;

    public static readonly string[] All = [Disabled, WrongOnlyAfterRelease, FullAfterRelease];

    public static bool IsValid(string? policy)
        => policy is not null && Array.Exists(All, value => string.Equals(value, policy, StringComparison.Ordinal));
}
