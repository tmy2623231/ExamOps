using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExamOps.BLL;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using Microsoft.AspNetCore.Mvc;

namespace ExamOps.Api;

/// <summary>
/// API 控制器统一基类：鉴权、幂等重放、分页契约与 problem+json（RFC 9457）错误体。
/// </summary>
public abstract class ExamApiControllerBase(
    IApiIdempotencyAudit idempotencyAudit,
    ICurrentUser currentUser) : ControllerBase
{
    protected ICurrentUser CurrentUser => currentUser;

    protected async Task<IActionResult?> EnsurePermissionAsync(string permission, string? additionalPermission = null)
    {
        await currentUser.LoadAsync();
        var granted = currentUser.IsAuthenticated
            && currentUser.HasPermission(permission)
            && (additionalPermission is null || currentUser.HasPermission(additionalPermission));
        return granted
            ? null
            : ApiProblem(StatusCodes.Status403Forbidden, "PERMISSION_DENIED", "权限不足");
    }

    protected async Task<IActionResult?> EnsureAuthenticatedAsync()
    {
        await currentUser.LoadAsync();
        return currentUser.IsAuthenticated
            ? null
            : ApiProblem(StatusCodes.Status401Unauthorized, "UNAUTHENTICATED", "请先登录");
    }

    protected async Task<(ApiAuditMetadata? Value, IActionResult? Error)> MetadataAsync(
        string? permission, bool keyRequired, string routeTemplate, object? payload,
        string? additionalPermission = null)
    {
        var accessError = permission is null
            ? await EnsureAuthenticatedAsync()
            : await EnsurePermissionAsync(permission, additionalPermission);
        if (accessError is not null) return (null, accessError);

        var key = Request.Headers["Idempotency-Key"].ToString().Trim();
        if (string.IsNullOrEmpty(key))
            return keyRequired
                ? (null, ApiProblem(StatusCodes.Status400BadRequest, "IDEMPOTENCY_KEY_REQUIRED", "缺少 Idempotency-Key"))
                : (new ApiAuditMetadata(null, null, Request.Method, routeTemplate), null);
        if (key.Length > 128 || key.Any(char.IsWhiteSpace))
            return (null, ApiProblem(StatusCodes.Status400BadRequest, "IDEMPOTENCY_KEY_INVALID", "Idempotency-Key 格式无效"));

        var canonical = JsonSerializer.Serialize(new
        {
            path = Request.Path.Value,
            query = Request.QueryString.Value,
            payload
        }, JsonOptions);
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical))).ToLowerInvariant();
        return (new ApiAuditMetadata(key, hash, Request.Method, routeTemplate), null);
    }

    protected async Task<IActionResult?> ReplayAsync<T>(ApiAuditMetadata? api, Func<T, T>? transform = null)
        where T : class
    {
        var (value, error) = await FindReplayAsync<T>(api);
        if (error is not null) return error;
        if (value is null) return null;
        MarkReplayed();
        return Ok(transform?.Invoke(value) ?? value);
    }

    protected async Task<(T? Value, IActionResult? Error)> FindReplayAsync<T>(ApiAuditMetadata? api)
        where T : class
    {
        if (api is null || string.IsNullOrWhiteSpace(api.IdempotencyKey) || currentUser.Id is not { } actorId)
            return (null, null);
        var existing = await idempotencyAudit.FindAsync(actorId, api);
        if (existing is null) return (null, null);
        if (!string.Equals(existing.RequestHash, api.RequestHash, StringComparison.Ordinal))
            return (null, ApiProblem(StatusCodes.Status409Conflict, "IDEMPOTENCY_CONFLICT", "同一幂等键不能用于不同请求"));
        var value = JsonSerializer.Deserialize<T>(existing.ResultRefJson, JsonOptions)
            ?? throw new InvalidOperationException("幂等审计结果格式无效");
        return (value, null);
    }

    protected async Task<IActionResult?> ReplaySuccessAsync(ApiAuditMetadata? api)
    {
        var (value, error) = await FindReplayAsync<object>(api);
        if (error is not null) return error;
        if (value is null) return null;
        MarkReplayed();
        return Ok(new { success = true });
    }

    protected static async Task<T?> ExecuteReadAsync<T>(Func<Task<T?>> action) where T : class
    {
        try
        {
            var result = await action();
            return result;
        }
        catch (UnauthorizedAccessException) { return null; }
    }

    protected static async Task<T> ExecuteReadNonNullAsync<T>(Func<Task<T>> action) where T : class
    {
        try
        {
            var result = await action();
            return result;
        }
        catch (UnauthorizedAccessException)
        {
            throw new InvalidOperationException("读取结果不应为空。");
        }
    }

    /// <summary>分页参数归一：page 从 1 起，pageSize 默认 20、上限 100。</summary>
    protected static (int Page, int PageSize) NormalizePaging(int page, int pageSize)
        => (page < 1 ? 1 : page,
            pageSize switch { < 1 => 20, > 100 => 100, _ => pageSize });

    protected IActionResult Paged<T>(PagedResult<T> result) => Ok(new
    {
        items = result.Items,
        page = result.PageIndex,
        pageSize = result.PageSize,
        total = result.TotalCount
    });

    protected IActionResult ToActionResult<T>(Result<T> result)
        => result.IsSuccess ? Ok(result.Value!) : ProblemForCode(result.Code, result.Error);

    protected IActionResult ToActionResult(Result result)
        => result.IsSuccess ? Ok(new { success = true }) : ProblemForCode(result.Code, result.Error);

    protected IActionResult NotFoundResource(string code)
        => ApiProblem(StatusCodes.Status404NotFound, code, "资源不存在或无权访问");

    protected IActionResult ApiProblem(int statusCode, string? code, string? detail = null)
    {
        var problem = new ProblemDetails
        {
            Status = statusCode,
            Title = TitleFor(statusCode),
            Detail = detail,
            Instance = HttpContext.Request.Path.Value,
            Extensions =
            {
                ["code"] = code ?? "UNKNOWN",
                ["traceId"] = RequestTraceId
            }
        };
        return new ObjectResult(problem) { StatusCode = statusCode, ContentTypes = { "application/problem+json" } };
    }

    protected IActionResult ProblemForCode(string? code, string? detail)
        => ApiProblem(StatusForCode(code), code, detail);

    protected void MarkReplayed() => Response.Headers[ApiConstants.ReplayedHeader] = "true";

    protected string RequestTraceId =>
        HttpContext.Items[ApiConstants.RequestIdItemKey] as string
        ?? Activity.Current?.Id
        ?? string.Empty;

    private static int StatusForCode(string? code) => code switch
    {
        "UNAUTHENTICATED" => StatusCodes.Status401Unauthorized,
        "PERMISSION_DENIED" => StatusCodes.Status403Forbidden,
        "NOT_FOUND" or "OUT_OF_SCOPE" => StatusCodes.Status404NotFound,
        "EXPORT_TOO_LARGE" => StatusCodes.Status413PayloadTooLarge,
        "CONCURRENCY_CONFLICT" or "ROW_VERSION_CONFLICT" or "IDEMPOTENCY_CONFLICT" or "IDEMPOTENCY_REPLAY"
            or "DUPLICATE_EXAM_TASK_CODE" or "EXAM_TASK_CODE_EXISTS" or "DUPLICATE_TASK_STAFF"
            or "ASSIGNMENT_ALREADY_EXISTS" or "EXAM_TASK_NOT_DRAFT" or "EXAM_TASK_NOT_PUBLISHED"
            or "EXAM_TASK_NOT_CLOSED" or "EXAM_TASK_REVOKED" or "EXAM_WINDOW_INVALID" or "INVALID_STATE"
            or "INVALID_STATE_TRANSITION" or "ATTEMPT_STILL_IN_PROGRESS" or "EXAM_TASK_HAS_ASSIGNMENTS"
            or "PAPER_VERSION_NOT_PUBLISHED" or "USER_DISABLED" or "BATCH_NOT_RETRYABLE"
            or "ASSIGNMENT_WINDOW_NOT_OPEN" or "ASSIGNMENT_WINDOW_CLOSED" or "ATTEMPT_LIMIT_REACHED"
            or "ATTEMPT_ALREADY_SUBMITTED" or "RETAKE_COOLDOWN_ACTIVE" or "RETAKE_APPROVAL_REQUIRED"
            or "PAPER_SELECTION_FAILED" or "ATTEMPT_NOT_IN_PROGRESS" or "ATTEMPT_NOT_SUBMITTED"
            or "ATTEMPT_ALREADY_GRADED" or "ATTEMPT_NOT_GRADED" or "ATTEMPT_VOIDED" or "ANSWER_FROZEN"
            or "RESULT_ALREADY_PUBLISHED" or "RESULT_NOT_READY" or "RESULT_POLICY_BLOCKED"
            or "RESULT_NOT_PUBLISHED" or "OLD_SCORE_MISMATCH" or "NO_SCORE_CHANGE"
            or "DUPLICATE_EXTERNAL_CODE" or "DRAFT_REQUIRED" or "PAPER_ARCHIVED" or "DUPLICATE_QUESTION"
            or "PAPER_NOT_READY" or "BANK_REQUIRED" or "INVALID_CATEGORY" or "INVALID_QUESTION_VERSION"
            or "CANDIDATE_POOL_TOO_LARGE" or "DUPLICATE_PAPER_MEMBER" or "PAPER_VERSION_IMMUTABLE"
            or "IMPORT_CONFLICT" => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status400BadRequest
    };

    private static string TitleFor(int status) => status switch
    {
        StatusCodes.Status400BadRequest => "请求无效",
        StatusCodes.Status401Unauthorized => "未认证",
        StatusCodes.Status403Forbidden => "权限不足",
        StatusCodes.Status404NotFound => "资源不存在",
        StatusCodes.Status409Conflict => "状态冲突",
        StatusCodes.Status413PayloadTooLarge => "请求体过大",
        StatusCodes.Status422UnprocessableEntity => "业务校验失败",
        StatusCodes.Status500InternalServerError => "服务端错误",
        _ => "请求处理失败"
    };

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
}
