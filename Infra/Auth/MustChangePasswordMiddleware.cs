using ExamOps.BLL;
using Microsoft.AspNetCore.Mvc;

namespace ExamOps.Infra.Auth;

public static class MustChangePasswordMiddleware
{
    public static IApplicationBuilder UseMustChangePasswordRedirect(this IApplicationBuilder app)
        => app.Use(async (context, next) =>
        {
            if (context.User.Identity?.IsAuthenticated == true
                && context.Request.Path is { } path
                && !IsAllowedPath(path))
            {
                var currentUser = context.RequestServices.GetRequiredService<ICurrentUser>();
                await currentUser.LoadAsync();
                if (currentUser.MustChangePassword)
                {
                    var isApiLike = IsApiLikePath(path);
                    if (isApiLike)
                    {
                        context.Response.StatusCode = StatusCodes.Status403Forbidden;
                        var problem = new ProblemDetails
                        {
                            Title = "首次登录请先修改密码",
                            Status = StatusCodes.Status403Forbidden,
                            Detail = "首次登录请先修改密码后再调用接口",
                            Instance = context.Request.Path
                        };
                        problem.Extensions["code"] = "MUST_CHANGE_PASSWORD";
                        problem.Extensions["traceId"] = context.TraceIdentifier;
                        await context.Response.WriteAsJsonAsync(problem);
                        return;
                    }
                    // 保留用户原本要去的完整目标（含查询串），改密成功后由服务端 302 直达，避免强制改密打断深层链接。
                    var target = path.Value + context.Request.QueryString.Value;
                    context.Response.Redirect(BuildPasswordChangeUrl(IsSafePostLoginTarget(target) ? target : null));
                    return;
                }
            }
            await next();
        });

    /// <summary>改密后的安全跳转目标：仅限本地相对地址，且不得回跳登录/认证/改密页造成循环。</summary>
    public static bool IsSafePostLoginTarget(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !url.StartsWith('/') || url.StartsWith("//") || url.Contains('\\'))
            return false;
        var path = url.Split(['?', '#'], 2)[0];
        if (path.StartsWith("/login", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/auth/", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/account/password", StringComparison.OrdinalIgnoreCase))
            return false;
        return true;
    }

    public static string BuildPasswordChangeUrl(string? returnUrl)
        => IsSafePostLoginTarget(returnUrl)
            ? $"/account/password?returnUrl={Uri.EscapeDataString(returnUrl!)}"
            : "/account/password";

    internal static bool IsApiLikePath(PathString path)
        => path.StartsWithSegments("/api")
        || path.StartsWithSegments("/files");

    // 放行前缀必须覆盖 /Components 与 /_content：colocated .razor.js 静态模块否则会被 302，首次登录强制改密页白屏。
    // /auth/change-password 必须放行，否则改密 SSR 表单会被中间件再次重定向形成死循环。
    internal static bool IsAllowedPath(PathString path)
        => path.StartsWithSegments("/account/password")
        || path.StartsWithSegments("/auth/login")
        || path.StartsWithSegments("/auth/change-password")
        || path.StartsWithSegments("/login")
        || path.StartsWithSegments("/logout")
        || path.StartsWithSegments("/health")
        || path.StartsWithSegments("/Error")
        || path.StartsWithSegments("/_blazor")
        || path.StartsWithSegments("/_framework")
        || path.StartsWithSegments("/Components")
        || path.StartsWithSegments("/_content")
        || path.StartsWithSegments("/css")
        || path.StartsWithSegments("/js")
        || path.StartsWithSegments("/img")
        || path.StartsWithSegments("/fonts")
        || path.StartsWithSegments("/app.css")
        || path.StartsWithSegments("/examops.styles.css")
        || path.StartsWithSegments("/favicon.svg")
        || path.StartsWithSegments("/favicon.ico");
}
