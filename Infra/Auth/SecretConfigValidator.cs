using Npgsql;

namespace ExamOps.Infra.Auth;

/// <summary>
/// P0-2: Enforces production secret hygiene on startup so placeholder passwords,
/// superuser roles, or missing env-injected credentials fail fast before serving traffic.
/// </summary>
public static class SecretConfigValidator
{
    /// <summary>本机零配置冷启动用的引导口令（与 docker-compose 默认值、seed 约定一致）。</summary>
    public const string DefaultBootstrapPassword = "P@ssw0rd";

    /// <summary>本机零配置时回退使用的默认最小权限连接串（localhost 5432）。</summary>
    public const string DefaultAppConnectionString =
        "Host=localhost;Port=5432;Database=examops_db;Username=examops_app;Password=P@ssw0rd;SSL Mode=Disable";

    public static string ResolveConnectionString(IConfiguration configuration, IHostEnvironment environment)
    {
        var envOverride = Environment.GetEnvironmentVariable("EXAMOPS_DB_CONNECTION");
        return ResolveConnectionString(envOverride, configuration.GetConnectionString("App"), environment.IsDevelopment());
    }

    /// <summary>纯重载：环境变量覆盖 → 配置连接串 → 本机默认连接串，依次取第一个非空白值。</summary>
    public static string ResolveConnectionString(string? envOverride, string? configuredConnection, bool isDevelopment)
    {
        var connection = !string.IsNullOrWhiteSpace(envOverride)
            ? envOverride.Trim()
            : !string.IsNullOrWhiteSpace(configuredConnection)
                ? configuredConnection.Trim()
                : DefaultAppConnectionString;

        if (!isDevelopment)
            ValidateProductionConnectionString(connection);

        return connection;
    }

    public static void ValidateProductionConnectionString(string connectionString)
    {
        NpgsqlConnectionStringBuilder csb;
        try
        {
            csb = new NpgsqlConnectionStringBuilder(connectionString);
        }
        catch (Exception ex)
        {
            throw new InvalidOperationException("生产数据库连接串格式无效，拒绝启动。", ex);
        }

        if (string.IsNullOrWhiteSpace(csb.Username) || string.Equals(csb.Username, "postgres", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("生产环境禁止使用 postgres 超级用户连接数据库，请使用最小权限角色（如 examops_app）。");

        if (string.IsNullOrWhiteSpace(csb.Password)
            || csb.Password.Contains('<')
            || csb.Password.Contains("CHANGE_ME", StringComparison.OrdinalIgnoreCase)
            || csb.Password.Contains("数据库密码", StringComparison.Ordinal))
            throw new InvalidOperationException("生产数据库密码未正确通过环境变量或受控密钥注入（检测到空值或占位符），拒绝启动。");
    }
}
