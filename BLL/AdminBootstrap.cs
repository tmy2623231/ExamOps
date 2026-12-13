using ExamOps.DAL;
using ExamOps.DAL.Repositories;
using ExamOps.Infra.Auth;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using ExamOps.Model.Entities;

namespace ExamOps.BLL;

public sealed class AdminBootstrap(
    IUnitOfWork uow,
    UserRepository users,
    AuditRepository audit,
    IClock clock,
    IPasswordHasher passwordHasher,
    IHostEnvironment environment)
{
    public const string DefaultAdminPassword = "P@ssw0rd";

    public async Task<Result> InitializeAsync()
    {
        var envPassword = Environment.GetEnvironmentVariable("EXAMOPS_ADMIN_PASSWORD");
        var password = string.IsNullOrWhiteSpace(envPassword) ? DefaultAdminPassword : envPassword;
        if (password.Length is < 8 or > 128) return Result.Fail("管理员密码需为 8–128 个字符", "INVALID_PASSWORD");
        var user = await users.GetByUsernameTrackedAsync(uow.Db, "admin");
        if (user is null) return Result.Fail("尚未执行 seed.sql", "ADMIN_NOT_FOUND");
        var changed = !string.IsNullOrEmpty(user.PasswordHash) && !user.MustChangePassword;
        user.PasswordHash = passwordHasher.HashPassword(user, password);
        user.MustChangePassword = false;
        user.Status = "Active";
        user.UpdatedAt = clock.UtcNow;
        user.RowVersion++;
        await audit.WriteAsync(uow.Db, clock, new AuditContext(user.Id, "PlatformAdmin", "bootstrap", "local", environment.EnvironmentName),
            "system.init_admin", "AppUser", user.Id, after: new { Initialized = true, Changed = changed });
        await uow.SaveChangesAsync();
        return Result.Ok();
    }

    public async Task<Result<bool>> InitializeIfEmptyAsync()
    {
        var user = await users.GetByUsernameTrackedAsync(uow.Db, "admin");
        if (user is null) return Result<bool>.Fail("尚未执行 seed.sql", "ADMIN_NOT_FOUND");
        if (!string.IsNullOrEmpty(user.PasswordHash)) return Result<bool>.Ok(false);
        var result = await InitializeAsync();
        return result.IsSuccess
            ? Result<bool>.Ok(true)
            : Result<bool>.Fail(result.Error ?? "管理员初始化失败", result.Code);
    }
}
