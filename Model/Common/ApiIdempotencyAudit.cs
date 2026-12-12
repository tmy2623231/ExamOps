namespace ExamOps.Model.Common;

using ExamOps.Model.Dtos;

/// <summary>
/// 幂等审计只读查询接口：API 层经此接口查询历史幂等记录，不直接依赖 DAL。
/// 实现由 BLL 提供（T3b），过渡期由 Api 层适配器承接。
/// </summary>
public interface IApiIdempotencyAudit
{
    Task<ApiAuditSnapshot?> FindAsync(long actorId, ApiAuditMetadata api, CancellationToken cancellationToken = default);
}

/// <summary>历史幂等审计记录的只读快照。</summary>
public sealed record ApiAuditSnapshot(string RequestHash, string ResultRefJson);
