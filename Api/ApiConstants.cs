namespace ExamOps.Api;

/// <summary>API 公共常量：请求追踪与幂等重放标记。</summary>
public static class ApiConstants
{
    public const string RequestIdHeader = "X-Request-Id";
    public const string RequestIdItemKey = "ExamOps.RequestId";
    public const string ReplayedHeader = "X-Idempotent-Replayed";
}
