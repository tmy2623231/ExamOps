using ExamOps.BLL;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamOps.Api;

[ApiController]
[Route("api/v1")]
[Authorize]
[RequestSizeLimit(12 * 1024 * 1024)]
public sealed class QuestionImportController(
    QuestionImportService imports,
    IWebHostEnvironment environment,
    IApiIdempotencyAudit idempotencyAudit,
    ICurrentUser currentUser) : ExamApiControllerBase(idempotencyAudit, currentUser)
{
    [HttpGet("question-banks/template")]
    [HttpGet("~/api/question-banks/template")]
    public async Task<IActionResult> Template(CancellationToken cancellationToken)
    {
        await CurrentUser.LoadAsync();
        if (!CurrentUser.IsAuthenticated
            || (!CurrentUser.HasPermission(Permissions.QuestionImport) && !CurrentUser.HasPermission(Permissions.QuestionRead)))
        {
            return ApiProblem(StatusCodes.Status403Forbidden, "PERMISSION_DENIED", "权限不足");
        }
        var path = Path.Combine(environment.WebRootPath, "files", "question-import-template.xlsx");
        if (!System.IO.File.Exists(path)) return NotFound();
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        return PhysicalFile(path, "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet", "题目导入模板.xlsx");
    }

    [HttpPost("question-banks/{bankId:long}/import-previews")]
    [EnableRateLimiting("import")]
    public async Task<IActionResult> Preview(long bankId, IFormFile file, [FromForm] string mode, CancellationToken cancellationToken)
    {
        if (file is null || file.Length == 0)
            return ApiProblem(StatusCodes.Status400BadRequest, "FILE_REQUIRED", "请选择要上传的 .xlsx 文件。");
        await using var stream = file.OpenReadStream();
        var result = await imports.PreviewAsync(bankId, stream, file.FileName, mode, cancellationToken);
        return ToActionResult(result);
    }

    [HttpPost("question-banks/{bankId:long}/imports")]
    [EnableRateLimiting("import")]
    public async Task<IActionResult> Confirm(long bankId, [FromBody] ImportConfirmInput input, CancellationToken cancellationToken)
    {
        var result = await imports.ConfirmAsync(bankId, input, cancellationToken);
        return ToActionResult(result);
    }

    [HttpGet("imports/{batchId:long}")]
    public async Task<IActionResult> Detail(long batchId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default)
    {
        var (normalizedPage, normalizedPageSize) = NormalizePaging(page, pageSize);
        var result = await imports.GetDetailAsync(batchId, normalizedPage, normalizedPageSize, cancellationToken);
        return ToActionResult(result);
    }

    [HttpGet("imports/{batchId:long}/rows")]
    public async Task<IActionResult> Rows(long batchId, [FromQuery] int page = 1, [FromQuery] int pageSize = 20, CancellationToken cancellationToken = default)
    {
        var (normalizedPage, normalizedPageSize) = NormalizePaging(page, pageSize);
        var result = await imports.GetDetailAsync(batchId, normalizedPage, normalizedPageSize, cancellationToken);
        if (!result.IsSuccess) return ToActionResult(result);
        return Ok(new
        {
            items = result.Value!.Rows,
            page = normalizedPage,
            pageSize = normalizedPageSize,
            total = result.Value.TotalCount
        });
    }

    [HttpGet("imports/{batchId:long}/errors")]
    public async Task<IActionResult> Errors(long batchId, CancellationToken cancellationToken = default)
    {
        var result = await imports.GetErrorsAsync(batchId, cancellationToken);
        return ToActionResult(result);
    }

    [HttpGet("imports/{batchId:long}/error-report")]
    public async Task<IActionResult> ErrorReport(long batchId, CancellationToken cancellationToken = default)
    {
        var result = await imports.GetErrorReportAsync(batchId, cancellationToken);
        if (!result.IsSuccess) return ToActionResult(result);
        Response.Headers["X-Content-Type-Options"] = "nosniff";
        Response.Headers["Cache-Control"] = "no-store";
        return File(result.Value!, "text/csv; charset=utf-8", $"题目导入错误-{batchId}.csv");
    }
}
