using ExamOps.BLL;
using ExamOps.Model.Common;
using ExamOps.Infra.Import;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace ExamOps.Api;

[ApiController]
[Route("api/v1/user-imports")]
[Authorize(Policy = Permissions.UserCreate)]
public sealed class UserImportController(IApiIdempotencyAudit idempotencyAudit, ICurrentUser currentUser)
    : ExamApiControllerBase(idempotencyAudit, currentUser)
{
    [HttpGet("template")]
    [HttpGet("~/api/user-imports/template")]
    public IActionResult DownloadTemplate()
    {
        var bytes = UserExcelImportHelper.BuildTemplateXlsx();
        Response.Headers.XContentTypeOptions = "nosniff";
        Response.Headers.CacheControl = "no-store";
        return File(bytes,
            "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet",
            "ExamOps-员工导入模板.xlsx");
    }
}
