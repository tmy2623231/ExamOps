using ExamOps.DAL.Repositories;

namespace ExamOps.BLL;

public sealed record SessionProbeStamp(long Id, string Status, long RowVersion);

/// <summary>
/// 只读会话探针：供 SessionGuard 轮询账号状态与行版本（C7），解除 UI→DAL 直接依赖。
/// </summary>
public sealed class SessionProbeService(AccessRepository access)
{
    public async Task<SessionProbeStamp?> GetStampAsync(long userId)
    {
        var stamp = await access.GetStampAsync(userId);
        return stamp is null ? null : new SessionProbeStamp(stamp.Id, stamp.Status, stamp.RowVersion);
    }
}
