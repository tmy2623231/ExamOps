using System.Collections.Concurrent;

namespace ExamOps.Infra.Auth;

/// <summary>
/// 记录每个用户最近一次 HTTP 请求的来源信息（Cookie 验证通过时写入）。
/// Blazor 电路内没有 HttpContext，审计写入时由此回填 IP/UA（P1-18）。
/// </summary>
public sealed class LastRequestInfoStore
{
    private readonly ConcurrentDictionary<long, (string? Ip, string? UserAgent)> _last = new();

    public void Record(long userId, string? ip, string? userAgent) => _last[userId] = (ip, userAgent);

    public bool TryGet(long userId, out (string? Ip, string? UserAgent) info) => _last.TryGetValue(userId, out info);
}
