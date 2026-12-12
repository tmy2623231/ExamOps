using ExamOps.BLL;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExamOps.Api;

[ApiController]
[Route("api/v1")]
[Authorize]
public sealed class ExamReviewsController(
    ExamReviewService reviews,
    IApiIdempotencyAudit idempotencyAudit,
    ICurrentUser currentUser) : ExamApiControllerBase(idempotencyAudit, currentUser)
{
    [HttpGet("reviews/queue")]
    public async Task<IActionResult> Queue([FromQuery] long? taskId, [FromQuery] long? attemptId,
        [FromQuery] string? reviewType, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        if (await EnsurePermissionAsync(Permissions.ExamAttemptRead) is { } denied) return denied;
        if (reviewType is not (null or ReviewTypes.FormatAnomaly or ReviewTypes.Dispute or ReviewTypes.VoidRequest))
            return ApiProblem(StatusCodes.Status400BadRequest, "VALIDATION_ERROR", "复核类型无效");
        var (normalizedPage, normalizedPageSize) = NormalizePaging(page, pageSize);
        var result = await ExecuteReadNonNullAsync(() => reviews.GetQueueAsync(new ExamReviewQuery
        {
            TaskId = taskId,
            AttemptId = attemptId,
            ReviewType = reviewType,
            PageIndex = normalizedPage,
            PageSize = normalizedPageSize
        }));
        return Paged(result);
    }

    [HttpPost("attempts/{attemptId:long}/review-events")]
    public async Task<IActionResult> AddReviewEvent(long attemptId, [FromBody] ReviewEventInput input)
    {
        var api = await MetadataAsync(Permissions.ExamAttemptGrade, true,
            "/api/v1/attempts/{attemptId}/review-events", input);
        if (api.Error is not null) return api.Error;
        if (await ReplayAsync<ReviewEventResult>(api.Value) is { } replay) return replay;
        return ToActionResult(await reviews.AddReviewEventAsync(attemptId, input, api.Value));
    }

    [HttpPost("attempts/{attemptId:long}/score-adjustments")]
    public async Task<IActionResult> AdjustScore(long attemptId, [FromBody] AdjustScoreInput input)
    {
        var api = await MetadataAsync(Permissions.ExamAttemptAdjustScore, true,
            "/api/v1/attempts/{attemptId}/score-adjustments", input);
        if (api.Error is not null) return api.Error;
        if (await ReplayAsync<AdjustScoreResult>(api.Value, value => value with { Replayed = true }) is { } replay)
            return replay;
        return ToActionResult(await reviews.AdjustScoreAsync(attemptId, input, api.Value));
    }

    [HttpGet("attempts/{attemptId:long}/score-adjustments")]
    public async Task<IActionResult> Adjustments(long attemptId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        if (await EnsurePermissionAsync(Permissions.ExamAttemptAdjustScore) is { } denied) return denied;
        var (normalizedPage, normalizedPageSize) = NormalizePaging(page, pageSize);
        var result = await ExecuteReadNonNullAsync(() => reviews.GetAdjustmentsAsync(attemptId, normalizedPage, normalizedPageSize)!);
        return result is null ? NotFoundResource("ATTEMPT_NOT_FOUND") : Paged(result);
    }
}
