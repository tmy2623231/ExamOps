using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using ExamOps.Infra.Auth;
using ExamOps.Model.Common;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace ExamOps.Infra;

/// <summary>
/// R7：本机零配置自动引导。快路径用最小权限连接串探测 schema 版本（绝不触碰超管账号）；
/// 探测失败且未关闭开关时，才通过管理账号同步角色、按需建库并执行 SQL-first 权威脚本。
/// </summary>
public sealed class DatabaseBootstrapper(
    string appConnectionString,
    IHostEnvironment environment,
    ILogger<DatabaseBootstrapper> logger)
{
    private const string AppRoleName = "examops_app";

    /// <summary>仅允许非空、长度 1..63、首字符 ASCII 字母或下划线、其余 ASCII 字母/数字/下划线。</summary>
    public static bool IsValidIdentifier(string? identifier)
    {
        if (string.IsNullOrEmpty(identifier) || identifier.Length > 63) return false;
        if (!char.IsAsciiLetter(identifier[0]) && identifier[0] != '_') return false;
        for (var i = 1; i < identifier.Length; i++)
        {
            if (!char.IsAsciiLetter(identifier[i]) && !char.IsAsciiDigit(identifier[i]) && identifier[i] != '_')
                return false;
        }
        return true;
    }

    public async Task EnsureInitializedAsync(CancellationToken ct = default)
    {
        if (await TryFastPathAsync(ct)) return;

        // 退出开关：显式关闭自动引导时交由随后的 StartupValidator 报错退出。
        if (string.Equals(Environment.GetEnvironmentVariable("EXAMOPS_AUTO_BOOTSTRAP"), "false", StringComparison.OrdinalIgnoreCase))
            return;

        var appCsb = new NpgsqlConnectionStringBuilder(appConnectionString);

        // 作用域守卫：仅 examops_app（与 sql/security.sql 匹配）允许自动建库；其余交由 StartupValidator。
        if (!string.Equals(appCsb.Username, AppRoleName, StringComparison.OrdinalIgnoreCase))
            return;

        var databaseName = appCsb.Database ?? string.Empty;
        if (!IsValidIdentifier(databaseName))
            throw new InvalidOperationException(
                $"目标数据库名 \"{databaseName}\" 不是合法标识符（仅允许 ASCII 字母或下划线开头，字母/数字/下划线组成，长度 1-63），拒绝自动建库。");

        var adminUser = FirstNonBlank(
            Environment.GetEnvironmentVariable("EXAMOPS_PG_ADMIN_USER"),
            Environment.GetEnvironmentVariable("POSTGRES_USER")) ?? "postgres";
        var adminPassword = FirstNonBlank(
            Environment.GetEnvironmentVariable("EXAMOPS_PG_ADMIN_PASSWORD"),
            Environment.GetEnvironmentVariable("POSTGRES_PASSWORD")) ?? SecretConfigValidator.DefaultBootstrapPassword;

        var adminCsb = new NpgsqlConnectionStringBuilder
        {
            Host = appCsb.Host ?? "localhost",
            Port = appCsb.Port,
            Database = "postgres",
            Username = adminUser,
            Password = adminPassword,
            SslMode = appCsb.SslMode,
            // TrustServerCertificate 在 Npgsql 10+ 已废弃为 no-op，不再传递。
            Pooling = false
        };

        try
        {
            await using var adminConn = new NpgsqlConnection(adminCsb.ConnectionString);
            try
            {
                await adminConn.OpenAsync(ct);
            }
            catch (Exception ex)
            {
                // 严禁把任何密码写入日志或异常信息。
                logger.LogWarning(ex, "数据库自动引导：管理账号连接失败（Host={Host} Port={Port} AdminUser={AdminUser}）", adminCsb.Host, adminCsb.Port, adminUser);
                throw CreateBootstrapFailureException(adminCsb.Host, adminCsb.Port, adminUser, databaseName, ex);
            }

            await SyncAppRoleAsync(adminConn, appCsb, ct);
            await EnsureDatabaseAsync(adminConn, databaseName, ct);
            await ExecuteAuthoritativeScriptsAsync(adminCsb, databaseName, ct);
        }
        catch (InvalidOperationException)
        {
            throw;
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "数据库自动引导执行 SQL 权威脚本失败（Host={Host} Port={Port} Database={Database}）", adminCsb.Host, adminCsb.Port, databaseName);
            throw CreateBootstrapFailureException(adminCsb.Host, adminCsb.Port, adminUser, databaseName, ex);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
        }
    }

    private static InvalidOperationException CreateBootstrapFailureException(string host, int port, string adminUser, string database, Exception inner)
        => new(
            $"数据库自动引导失败：无法以管理账号 \"{adminUser}\" 连接 {host}:{port} 并初始化数据库 \"{database}\"。" +
            "请确认 PostgreSQL 正在运行，且可通过环境变量 EXAMOPS_PG_ADMIN_USER / EXAMOPS_PG_ADMIN_PASSWORD（或 POSTGRES_USER / POSTGRES_PASSWORD）提供超级管理员凭据；" +
            "也可通过 EXAMOPS_DB_CONNECTION 指向已初始化的数据库，或设置 EXAMOPS_AUTO_BOOTSTRAP=false 关闭自动引导后手工执行 sql 脚本。",
            inner);

    /// <summary>快路径：直接用应用连接串探测 schema 版本与 department 表，命中即返回（绝不触碰 postgres 超管账号）。</summary>
    private async Task<bool> TryFastPathAsync(CancellationToken ct)
    {
        try
        {
            await using var conn = new NpgsqlConnection(appConnectionString);
            await conn.OpenAsync(ct);
            await using var cmd = conn.CreateCommand();
            cmd.CommandText = "SELECT CASE WHEN to_regclass('public.schema_meta') IS NULL THEN '' ELSE COALESCE((SELECT schema_version FROM schema_meta WHERE id = 1), '') END, (to_regclass('public.department') IS NOT NULL)";
            await using var reader = await cmd.ExecuteReaderAsync(ct);
            if (!await reader.ReadAsync(ct)) return false;
            var schemaVersion = reader.IsDBNull(0) ? string.Empty : reader.GetString(0);
            var departmentExists = reader.GetBoolean(1);
            return schemaVersion == SchemaVersion.Expected && departmentExists;
        }
        catch (Exception ex)
        {
            logger.LogDebug(ex, "数据库快路径探测未命中，转入自动引导流程。");
            return false;
        }
    }

    /// <summary>Step A：同一会话分两条独立命令，同步最小权限角色 examops_app（口令经会话变量传递，不落日志）。</summary>
    private async Task SyncAppRoleAsync(NpgsqlConnection adminConn, NpgsqlConnectionStringBuilder appCsb, CancellationToken ct)
    {
        var appPassword = appCsb.Password ?? SecretConfigValidator.DefaultBootstrapPassword;

        await using (var setCmd = adminConn.CreateCommand())
        {
            setCmd.CommandText = "SELECT set_config('examops.app_pass', @app_pass, false)";
            setCmd.Parameters.AddWithValue("app_pass", appPassword);
            await setCmd.ExecuteNonQueryAsync(ct);
        }

        await using (var roleCmd = adminConn.CreateCommand())
        {
            roleCmd.CommandText = """
                DO $role_sync$
                DECLARE
                    v_pass text := current_setting('examops.app_pass');
                BEGIN
                    IF NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = 'examops_app') THEN
                        EXECUTE format('CREATE ROLE examops_app LOGIN PASSWORD %L', v_pass);
                    ELSE
                        EXECUTE format('ALTER ROLE examops_app WITH LOGIN PASSWORD %L', v_pass);
                    END IF;
                END
                $role_sync$;
                """;
            await roleCmd.ExecuteNonQueryAsync(ct);
        }
    }

    /// <summary>Step B：按需创建目标数据库（竞态 42P04 忽略）。</summary>
    private async Task EnsureDatabaseAsync(NpgsqlConnection adminConn, string database, CancellationToken ct)
    {
        bool exists;
        await using (var checkCmd = adminConn.CreateCommand())
        {
            checkCmd.CommandText = "SELECT 1 FROM pg_database WHERE datname = @dbname";
            checkCmd.Parameters.AddWithValue("dbname", database);
            exists = await checkCmd.ExecuteScalarAsync(ct) is not null;
        }

        if (exists) return;

        try
        {
            await using var createCmd = adminConn.CreateCommand();
            createCmd.CommandText = $"CREATE DATABASE \"{database}\"";
            await createCmd.ExecuteNonQueryAsync(ct);
        }
        catch (PostgresException ex) when (ex.SqlState == "42P04")
        {
            // 并发竞态：数据库已被其他进程创建。
        }
    }

    /// <summary>Step C：以管理账号对目标库执行 SQL-first 权威脚本（schema 缺失/版本不符时全量三连，否则仅补跑 security.sql）。</summary>
    private async Task ExecuteAuthoritativeScriptsAsync(NpgsqlConnectionStringBuilder adminCsb, string databaseName, CancellationToken ct)
    {
        var sqlDir = Path.Combine(environment.ContentRootPath, "sql");
        if (!Directory.Exists(sqlDir))
            sqlDir = Path.Combine(AppContext.BaseDirectory, "sql");
        if (!Directory.Exists(sqlDir))
            throw new InvalidOperationException($"未找到 sql 脚本目录（已尝试 {Path.Combine(environment.ContentRootPath, "sql")} 与 {Path.Combine(AppContext.BaseDirectory, "sql")}），无法初始化数据库结构。");

        var targetCsb = new NpgsqlConnectionStringBuilder(adminCsb.ConnectionString)
        {
            Database = databaseName
        };

        await using var conn = new NpgsqlConnection(targetCsb.ConnectionString);
        await conn.OpenAsync(ct);

        var currentVersion = await QuerySchemaVersionAsync(conn, ct);
        if (currentVersion == SchemaVersion.Expected)
        {
            await ExecuteSqlFileAsync(conn, Path.Combine(sqlDir, "security.sql"), ct);
            return;
        }

        await ExecuteSqlFileAsync(conn, Path.Combine(sqlDir, "schema.sql"), ct);
        await ExecuteSqlFileAsync(conn, Path.Combine(sqlDir, "seed.sql"), ct);
        await ExecuteSqlFileAsync(conn, Path.Combine(sqlDir, "security.sql"), ct);
    }

    private static async Task<string> QuerySchemaVersionAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        // 注意：PostgreSQL 在解析期即解析全部表引用，CASE 分支不会延迟加载；
        // 空库上直接内联查询 schema_meta 会 42P01，故先用 to_regclass 探测。
        await using (var existsCmd = conn.CreateCommand())
        {
            existsCmd.CommandText = "SELECT to_regclass('public.schema_meta')::text";
            var registered = await existsCmd.ExecuteScalarAsync(ct);
            if (registered is null or DBNull) return string.Empty;
        }

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT COALESCE((SELECT schema_version FROM schema_meta WHERE id = 1), '')";
        var result = await cmd.ExecuteScalarAsync(ct);
        return result as string ?? string.Empty;
    }

    private static async Task ExecuteSqlFileAsync(NpgsqlConnection conn, string path, CancellationToken ct)
    {
        var sql = await File.ReadAllTextAsync(path, ct);
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        cmd.CommandTimeout = 120;
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string? FirstNonBlank(params string?[] values)
        => Array.Find(values, v => !string.IsNullOrWhiteSpace(v));
}
