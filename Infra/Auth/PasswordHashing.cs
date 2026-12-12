using ExamOps.Model.Entities;
using Microsoft.AspNetCore.Identity;

namespace ExamOps.Infra.Auth;

/// <summary>
/// 密码哈希门面：Identity 的 PasswordHasher 只留在 Infra，BLL 通过本接口使用（红线 1，BLL 禁 Web 类型）。
/// </summary>
public interface IPasswordHasher
{
    string HashPassword(AppUser user, string password);

    /// <summary>仅当哈希有效且无需重算（Success）时为 true；沿用既有登录语义，SuccessRehashNeeded 视为不匹配。</summary>
    bool VerifyHashedPassword(AppUser user, string? storedHash, string providedPassword);
}

public sealed class AppPasswordHasher : IPasswordHasher
{
    private readonly PasswordHasher<AppUser> _hasher = new();

    public string HashPassword(AppUser user, string password) => _hasher.HashPassword(user, password);

    public bool VerifyHashedPassword(AppUser user, string? storedHash, string providedPassword)
        => !string.IsNullOrEmpty(storedHash)
            && _hasher.VerifyHashedPassword(user, storedHash, providedPassword) == PasswordVerificationResult.Success;
}
