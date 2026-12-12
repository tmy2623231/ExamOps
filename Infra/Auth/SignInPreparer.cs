using System.Security.Claims;
using ExamOps.BLL;
using ExamOps.Model.Common;
using Microsoft.AspNetCore.Authentication;

namespace ExamOps.Infra.Auth;

/// <summary>
/// 登录 Cookie 的主体与认证属性组装（自 BLL/AuthService 迁出；BLL 禁止引用 Web 类型）。
/// </summary>
public sealed class SignInPreparer(IClock clock)
{
    public ClaimsPrincipal CreatePrincipal(AuthenticatedUser user)
    {
        var claims = new[]
        {
            new Claim("examops_user_id", user.Id.ToString()),
            new Claim(ClaimTypes.NameIdentifier, user.Username),
            new Claim(ClaimTypes.Name, user.DisplayName),
            new Claim("examops_row_version", user.RowVersion.ToString())
        };
        return new ClaimsPrincipal(new ClaimsIdentity(claims, "ExamOps.Cookie"));
    }

    public AuthenticationProperties CreateAuthProperties(bool isPersistent, string? returnUrl = null)
    {
        var props = new AuthenticationProperties
        {
            IsPersistent = isPersistent,
            AllowRefresh = true
        };
        if (isPersistent)
        {
            props.ExpiresUtc = new DateTimeOffset(clock.UtcNow, TimeSpan.Zero).AddDays(30);
        }
        if (!string.IsNullOrWhiteSpace(returnUrl))
            props.RedirectUri = returnUrl;
        return props;
    }
}
