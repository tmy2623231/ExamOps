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
                    context.Response.Redirect("/account/password");
                    return;
                }
            }
            await next();
        });

    internal static bool IsApiLikePath(PathString path)
        => path.StartsWithSegments("/api")
        || path.StartsWithSegments("/files");

    // 放行前缀必须覆盖 /Components 与 /_content：colocated .razor.js 静态模块否则会被 302，首次登录强制改密页白屏。
    internal static bool IsAllowedPath(PathString path)
        => path.StartsWithSegments("/account/password")
        || path.StartsWithSegments("/auth/login")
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
