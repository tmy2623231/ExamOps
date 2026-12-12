using System.Security.Claims;
using ExamOps.BLL;
using Microsoft.AspNetCore.Components.Authorization;

namespace ExamOps.Infra.Auth;

/// <summary>
/// Resolves the authenticated principal across both HTTP requests and Blazor Interactive Server circuits,
/// falling back to <see cref="AuthenticationStateProvider"/> when <see cref="IHttpContextAccessor.HttpContext"/> is null.
/// </summary>
public sealed class UserPrincipalAccessor(
    IHttpContextAccessor httpContextAccessor,
    IServiceProvider serviceProvider,
    LastRequestInfoStore lastRequestInfo) : IUserPrincipalAccessor
{
    private ClaimsPrincipal? _cachedPrincipal;
    private AuditRequestInfo? _requestInfo;

    public ClaimsPrincipal? CurrentPrincipal
    {
        get
        {
            var httpUser = httpContextAccessor.HttpContext?.User;
            if (httpUser?.Identity?.IsAuthenticated == true)
                return httpUser;
            return _cachedPrincipal ?? httpUser;
        }
    }

    public async Task<ClaimsPrincipal?> ResolvePrincipalAsync()
    {
        if (httpContextAccessor.HttpContext is { } http)
        {
            _requestInfo = new AuditRequestInfo(
                http.TraceIdentifier,
                http.Connection.RemoteIpAddress?.ToString(),
                http.Request.Headers.UserAgent.ToString());
            if (http.User.Identity?.IsAuthenticated == true)
            {
                _cachedPrincipal = http.User;
                return _cachedPrincipal;
            }
        }

        var authProvider = serviceProvider.GetService<AuthenticationStateProvider>();
        if (authProvider is not null)
        {
            try
            {
                var state = await authProvider.GetAuthenticationStateAsync();
                if (state.User.Identity?.IsAuthenticated == true)
                {
                    _cachedPrincipal = state.User;
                    return _cachedPrincipal;
                }
            }
            catch (InvalidOperationException)
            {
                // 非 Blazor 电路上下文（如独立后台或控制器作用域）未初始化电路认证状态，安全忽略。
            }
        }

        if (httpContextAccessor.HttpContext is { } currentHttp)
            return currentHttp.User;

        return _cachedPrincipal;
    }

    public AuditRequestInfo GetRequestInfo()
    {
        if (httpContextAccessor.HttpContext is { } http)
        {
            _requestInfo = new AuditRequestInfo(
                http.TraceIdentifier,
                http.Connection.RemoteIpAddress?.ToString(),
                http.Request.Headers.UserAgent.ToString());
            return _requestInfo;
        }
        if (_requestInfo is not null) return _requestInfo;
        // 电路内没有 HttpContext：回填该用户最近一次 HTTP 请求的来源信息（P1-18）。
        if (CurrentPrincipal is { } principal && long.TryParse(principal.FindFirstValue("examops_user_id"), out var userId)
            && lastRequestInfo.TryGet(userId, out var info))
            return new AuditRequestInfo(null, info.Ip, info.UserAgent);
        return new AuditRequestInfo(null, null, null);
    }
}
