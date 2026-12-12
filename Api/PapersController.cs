using ExamOps.BLL;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExamOps.Api;

[ApiController]
[Route("api/v1")]
[Authorize]
public sealed class PapersController(
    PaperService papers,
    IApiIdempotencyAudit idempotencyAudit,
    ICurrentUser currentUser) : ExamApiControllerBase(idempotencyAudit, currentUser)
{
    [HttpGet("papers")]
    public async Task<IActionResult> List([FromQuery] string? keyword, [FromQuery] long? departmentId,
        [FromQuery] string? status, [FromQuery] int page = 1, [FromQuery] int pageSize = 20)
    {
        if (await EnsurePermissionAsync(Permissions.PaperRead) is { } denied) return denied;
        var (normalizedPage, normalizedPageSize) = NormalizePaging(page, pageSize);
        var result = await ExecuteReadAsync(async () => await papers.GetPagedAsync(
            new PaperQuery(keyword, departmentId, status, normalizedPage, normalizedPageSize)));
        return result is null ? ApiProblem(StatusCodes.Status404NotFound, "PAPER_NOT_FOUND", "无权查看试卷") : Paged(result);
    }

    [HttpGet("papers/{paperId:long}")]
    public async Task<IActionResult> Detail(long paperId, [FromQuery] long? versionId)
    {
        if (await EnsurePermissionAsync(Permissions.PaperRead) is { } denied) return denied;
        var result = await ExecuteReadAsync(async () => await papers.GetDetailAsync(paperId, versionId));
        return result is null ? ApiProblem(StatusCodes.Status404NotFound, "PAPER_NOT_FOUND", "试卷不存在") : Ok(result);
    }

    [HttpPost("papers")]
    public async Task<IActionResult> Create([FromBody] CreatePaperInput input)
    {
        var api = await MetadataAsync(Permissions.PaperCreate, false, "/api/v1/papers", input);
        if (api.Error is not null) return api.Error;
        if (await ReplayAsync<PaperMutationResult>(api.Value) is { } replay) return replay;
        return ToActionResult(await papers.CreateAsync(input, api.Value));
    }

    [HttpPut("papers/{paperId:long}/versions/{versionId:long}")]
    public async Task<IActionResult> Update(long paperId, long versionId, [FromBody] PaperUpdateApiInput input)
    {
        var api = await MetadataAsync(Permissions.PaperUpdate, false,
            "/api/v1/papers/{paperId}/versions/{versionId}", input, Permissions.QuestionRead);
        if (api.Error is not null) return api.Error;
        if (await ReplaySuccessAsync(api.Value) is { } replay) return replay;
        return ToActionResult(await papers.UpdateDraftAsync(paperId, versionId, input.RowVersion, input.VersionRowVersion,
            new(input.Title, input.DurationMinutes, input.Sections), api.Value));
    }

    [HttpPost("papers/{paperId:long}/versions")]
    public async Task<IActionResult> Copy(long paperId, [FromBody] PaperCopyApiInput input)
    {
        var api = await MetadataAsync(Permissions.PaperUpdate, true, "/api/v1/papers/{paperId}/versions", input);
        if (api.Error is not null) return api.Error;
        if (await ReplayAsync<PaperMutationResult>(api.Value) is { } replay) return replay;
        return ToActionResult(await papers.CopyDraftAsync(paperId, input.RowVersion, api.Value));
    }

    [HttpPut("papers/{paperId:long}/sections")]
    public async Task<IActionResult> ReplaceSections(long paperId, [FromBody] PaperSectionReplaceApiInput input)
    {
        var api = await MetadataAsync(Permissions.PaperUpdate, false,
            "/api/v1/papers/{paperId}/sections", input, Permissions.QuestionRead);
        if (api.Error is not null) return api.Error;
        if (await ReplaySuccessAsync(api.Value) is { } replay) return replay;
        return ToActionResult(await papers.ReplaceSectionsAsync(paperId, input.VersionId, input.RowVersion,
            input.VersionRowVersion, input.Sections, api.Value));
    }

    [HttpPost("papers/{paperId:long}/questions")]
    public async Task<IActionResult> AddQuestion(long paperId, [FromBody] PaperAddQuestionApiInput input)
    {
        var api = await MetadataAsync(Permissions.PaperUpdate, false,
            "/api/v1/papers/{paperId}/questions", input, Permissions.QuestionRead);
        if (api.Error is not null) return api.Error;
        if (await ReplaySuccessAsync(api.Value) is { } replay) return replay;
        return ToActionResult(await papers.AddQuestionAsync(paperId, input.VersionId, input.SectionId,
            input.QuestionVersionId, input.RowVersion, input.VersionRowVersion, api.Value));
    }

    [HttpDelete("papers/{paperId:long}/questions/{paperQuestionId:long}")]
    public async Task<IActionResult> DeleteQuestion(long paperId, long paperQuestionId, [FromBody] PaperDeleteQuestionApiInput input)
    {
        var api = await MetadataAsync(Permissions.PaperUpdate, false,
            "/api/v1/papers/{paperId}/questions/{paperQuestionId}", input);
        if (api.Error is not null) return api.Error;
        if (await ReplaySuccessAsync(api.Value) is { } replay) return replay;
        return ToActionResult(await papers.DeleteQuestionAsync(paperId, input.VersionId, paperQuestionId,
            input.RowVersion, input.VersionRowVersion, api.Value));
    }

    [HttpPost("papers/{paperId:long}:publish")]
    public async Task<IActionResult> Publish(long paperId, [FromBody] PaperPublishApiInput input)
    {
        var api = await MetadataAsync(Permissions.PaperPublish, true, "/api/v1/papers/{paperId}:publish", input);
        if (api.Error is not null) return api.Error;
        if (await ReplaySuccessAsync(api.Value) is { } replay) return replay;
        return ToActionResult(await papers.PublishAsync(paperId, new(input.VersionId, input.VersionRowVersion), input.RowVersion, api.Value));
    }

    [HttpPost("papers/{paperId:long}:archive")]
    public async Task<IActionResult> Archive(long paperId, [FromBody] PaperActionInput input)
    {
        var api = await MetadataAsync(Permissions.PaperArchive, true, "/api/v1/papers/{paperId}:archive", input);
        if (api.Error is not null) return api.Error;
        if (await ReplaySuccessAsync(api.Value) is { } replay) return replay;
        return ToActionResult(await papers.ArchiveAsync(paperId, input.RowVersion, api.Value));
    }
}
