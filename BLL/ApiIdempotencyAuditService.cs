using ExamOps.DAL;
using ExamOps.DAL.Repositories;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;

namespace ExamOps.BLL;

/// <summary>
/// API 幂等审计只读查询的 BLL 实现：控制器与基类不再直接注入 IUnitOfWork/AuditRepository（P0-5）。
/// Api 层过渡适配器（ApiIdempotencyAuditAdapter）在本实现注册后由 T3a 删除。
/// </summary>
public sealed class ApiIdempotencyAuditService(IUnitOfWork uow, AuditRepository audit) : IApiIdempotencyAudit
{
    public async Task<ApiAuditSnapshot?> FindAsync(long actorId, ApiAuditMetadata api, CancellationToken cancellationToken = default)
    {
        var existing = await audit.FindApiAuditAsync(uow.Db, actorId, api);
        // RequestHash 在库中可为 null（无请求哈希的历史记录）；重放比对按 Ordinal 判等，保留原 null 语义。
        return existing is null ? null : new ApiAuditSnapshot(existing.RequestHash!, existing.ResultRefJson);
    }
}
