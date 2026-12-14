using System.Diagnostics;
using System.Security.Claims;
using ExamOps.Api;
using ExamOps.BLL;
using ExamOps.Components;
using ExamOps.Infra;
using ExamOps.Infra.Auth;
using ExamOps.Infra.Import;
using ExamOps.Infra.Logging;
using ExamOps.Infra.Storage;
using ExamOps.Infra.Ui;
using ExamOps.Infra.Verification;
using ExamOps.Model.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.Extensions.Logging.Console;
using Npgsql;

var builder = WebApplication.CreateBuilder(args);
var extraConfig = Environment.GetEnvironmentVariable("EXAMOPS_CONFIG_FILE");
if (!string.IsNullOrWhiteSpace(extraConfig))
{
    builder.Configuration.AddJsonFile(extraConfig, optional: true, reloadOnChange: false);
}
if (File.Exists(Path.Combine(AppContext.BaseDirectory, $"{builder.Environment.ApplicationName}.staticwebassets.runtime.json")))
{
    builder.WebHost.UseStaticWebAssets();
}
if (string.IsNullOrWhiteSpace(builder.Configuration["urls"])
    && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ASPNETCORE_URLS"))
    && !builder.Configuration.GetSection("Kestrel:Endpoints").Exists())
{
    var port = Environment.GetEnvironmentVariable("EXAMOPS_PORT");
    var listenPort = int.TryParse(port, out var p) && p is >= 1 and <= 65535 ? p : 5080;
    builder.WebHost.UseUrls($"http://0.0.0.0:{listenPort}");
}
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = 12 * 1024 * 1024);
builder.Services.Configure<FormOptions>(options => options.MultipartBodyLengthLimit = 12 * 1024 * 1024);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(30));
builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    var trustAll = string.Equals(Environment.GetEnvironmentVariable("EXAMOPS_TRUST_ALL_PROXIES"), "true", StringComparison.OrdinalIgnoreCase);
    var rawTrusted = Environment.GetEnvironmentVariable("EXAMOPS_TRUST_PROXY_NETWORKS");
    if (string.IsNullOrWhiteSpace(rawTrusted))
        rawTrusted = builder.Configuration["Network:KnownProxies"];

    if (trustAll)
    {
        options.KnownIPNetworks.Clear();
        options.KnownProxies.Clear();
        options.ForwardLimit = 2;
    }
    else if (!string.IsNullOrWhiteSpace(rawTrusted))
    {
        foreach (var entry in rawTrusted.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            if (System.Net.IPNetwork.TryParse(entry, out var network))
                options.KnownIPNetworks.Add(network);
            else if (System.Net.IPAddress.TryParse(entry, out var ip))
                options.KnownProxies.Add(ip);
        }
        options.ForwardLimit = 2;
    }
});
// 终端日志降噪：仅保留 SimpleConsole 单行输出；业务排错可通过 Logging__LogLevel__* 环境变量临时调回 Information。
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(options =>
{
    options.SingleLine = true;
    options.TimestampFormat = "HH:mm:ss ";
    options.IncludeScopes = false;
});
foreach (var noisyCategory in (string[])["Microsoft.EntityFrameworkCore", "Microsoft.AspNetCore", "Microsoft.Hosting.Lifetime"])
{
    var explicitlyConfigured = builder.Configuration.GetSection("Logging:LogLevel").GetChildren()
        .Any(child => string.Equals(child.Key, noisyCategory, StringComparison.OrdinalIgnoreCase));
    if (!explicitlyConfigured)
        builder.Logging.AddFilter(noisyCategory, LogLevel.Warning);
}
// 审计全量 JSON 只走 Data/logs/audit 文件，禁止在终端刷屏。
builder.Logging.AddFilter<ConsoleLoggerProvider>("Audit", LogLevel.Warning);
// 局域网可点击地址只在终端展示，严禁落盘进 Data/logs/app（内网地址禁入日志）。
builder.Logging.AddFilter<DailyFileLoggerProvider>("ExamOps.Startup", LogLevel.Warning);
builder.Services.AddInfrastructure(builder);
builder.Services.Configure<ApiBehaviorOptions>(options =>
{
    options.InvalidModelStateResponseFactory = context =>
    {
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status400BadRequest,
            Title = "请求无效",
            Detail = "请求参数无效",
            Instance = context.HttpContext.Request.Path.Value,
            Extensions =
            {
                ["code"] = "VALIDATION_ERROR",
                ["traceId"] = context.HttpContext.Items[ApiConstants.RequestIdItemKey] as string
                    ?? Activity.Current?.Id ?? string.Empty
            }
        };
        return new ObjectResult(problem)
        {
            StatusCode = StatusCodes.Status400BadRequest,
            ContentTypes = { "application/problem+json" }
        };
    };
});
var app = builder.Build();

if (args.Contains("--import-parser-check"))
{
    ImportParserCheck.Run();
    return;
}

if (args.Contains("--self-check"))
{
    var selfCheck = app.Services.GetRequiredService<SelfCheck>();
    selfCheck.Run();
    return;
}

await app.Services.GetRequiredService<DatabaseBootstrapper>().EnsureInitializedAsync();
await app.Services.GetRequiredService<StartupValidator>().ValidateAsync();
var roots = ServiceCollectionExtensions.ResolveDataRoots(builder);
app.Logger.LogInformation(
    "ExamOps schema {SchemaVersion} 就绪 ({Environment}) | 数据目录: logs={LogRoot} uploads={UploadRoot} export={ExportRoot} tmp={TmpRoot} keys={KeyRoot}",
    SchemaVersion.Expected, app.Environment.EnvironmentName,
    roots.LogRoot, roots.UploadRoot, roots.ExportRoot, roots.TmpRoot, roots.KeyRoot);

if (args.Contains("--phase1-check"))
{
    await app.Services.GetRequiredService<Phase1Check>().RunAsync();
    return;
}

if (args.Contains("--phase2-check"))
{
    await app.Services.GetRequiredService<Phase2Check>().RunAsync();
    return;
}

if (args.Contains("--phase3-check"))
{
    await app.Services.GetRequiredService<Phase3Check>().RunAsync();
    return;
}

if (args.Contains("--phase4-concurrency-check"))
{
    await app.Services.GetRequiredService<Phase4Check>().RunConcurrencyAsync();
    return;
}

if (args.Contains("--phase4-check"))
{
    await app.Services.GetRequiredService<Phase4Check>().RunAsync();
    return;
}

if (args.Contains("--phase5-check"))
{
    await app.Services.GetRequiredService<Phase5Check>().RunAsync();
    return;
}

if (args.Contains("--init-admin"))
{
    using var scope = app.Services.CreateScope();
    var result = await scope.ServiceProvider.GetRequiredService<AdminBootstrap>().InitializeAsync();
    Console.WriteLine(result.IsSuccess ? "管理员初始化完成。" : result.Error);
    Environment.ExitCode = result.IsSuccess ? 0 : 1;
    return;
}

if (args.Contains("--init-admin-if-empty"))
{
    using var scope = app.Services.CreateScope();
    var result = await scope.ServiceProvider.GetRequiredService<AdminBootstrap>().InitializeIfEmptyAsync();
    Console.WriteLine(result.IsSuccess
        ? (result.Value ? "管理员初始化完成。" : "管理员密码已存在，已跳过自动初始化（保留原密码）。")
        : result.Error);
    Environment.ExitCode = result.IsSuccess ? 0 : 1;
    return;
}

if (!string.Equals(Environment.GetEnvironmentVariable("EXAMOPS_AUTO_BOOTSTRAP"), "false", StringComparison.OrdinalIgnoreCase))
{
    using (var adminBootstrapScope = app.Services.CreateScope())
    {
        var initResult = await adminBootstrapScope.ServiceProvider.GetRequiredService<AdminBootstrap>().InitializeIfEmptyAsync();
        if (!initResult.IsSuccess)
            throw new InvalidOperationException(initResult.Error ?? "管理员自动初始化失败。");
        if (initResult.Value == true)
            app.Logger.LogInformation("已自动初始化默认管理员账号 admin（请登录后及时修改密码）");
    }
}

app.UseForwardedHeaders();
app.Use((context, next) =>
{
    var requestId = context.Request.Headers[ApiConstants.RequestIdHeader].ToString().Trim();
    if (requestId.Length is 0 or > 128 || requestId.Any(char.IsControl))
        requestId = context.TraceIdentifier;
    context.Items[ApiConstants.RequestIdItemKey] = requestId;
    context.Response.OnStarting(() =>
    {
        context.Response.Headers[ApiConstants.RequestIdHeader] = requestId;
        return Task.CompletedTask;
    });
    return next();
});
// 精简 HTTP 访问日志：静态资源与健康检查不记录；严禁记录查询字符串、Cookie、Token 与请求体。
var accessLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ExamOps.Access");
app.Use(async (context, next) =>
{
    if (!RequestLogging.ShouldLogAccessPath(context.Request.Path))
    {
        await next();
        return;
    }
    var start = Stopwatch.GetTimestamp();
    await next();
    var elapsedMs = (long)Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    var client = RequestLogging.FormatClientAddress(context.Connection.RemoteIpAddress, context.Connection.RemotePort);
    var requestId = context.Items[ApiConstants.RequestIdItemKey] as string ?? context.TraceIdentifier;
    accessLogger.LogInformation(
        "HTTP {Method} {Path} -> {StatusCode} ({ElapsedMs}ms) client={Client} reqId={RequestId}",
        context.Request.Method, context.Request.Path.Value ?? "/",
        context.Response.StatusCode, elapsedMs, client, requestId);
});
if (!app.Environment.IsDevelopment())
{
    app.Use(async (context, next) =>
    {
        try
        {
            await next();
        }
        catch (Exception ex) when (context.Request.Path.StartsWithSegments("/api"))
        {
            app.Logger.LogError(ex, "API 未处理异常 {Method} {Path}", context.Request.Method, context.Request.Path);
            if (context.Response.HasStarted) return;
            var traceId = context.Items[ApiConstants.RequestIdItemKey] as string ?? context.TraceIdentifier;
            context.Response.StatusCode = StatusCodes.Status500InternalServerError;
            context.Response.Headers[ApiConstants.RequestIdHeader] = traceId;
            var problem = new ProblemDetails
            {
                Status = StatusCodes.Status500InternalServerError,
                Title = "服务端错误",
                Detail = "请求处理失败，请稍后重试。",
                Instance = context.Request.Path.Value,
                Extensions = { ["code"] = "INTERNAL_ERROR", ["traceId"] = traceId }
            };
            await context.Response.WriteAsJsonAsync(problem, (System.Text.Json.JsonSerializerOptions?)null, "application/problem+json");
        }
    });
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseAuthentication();
app.UseAuthorization();
app.UseMustChangePasswordRedirect();
app.UseStaticFiles();
app.UseAntiforgery();
app.UseRateLimiter();

app.MapStaticAssets();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.MapControllers();

// 静态 SSR 登录：用最小 API 返回纯净 302，绝不在渲染期抛 NavigationException。
static bool IsLocalReturnUrl(string? url)
    => !string.IsNullOrWhiteSpace(url) && url.StartsWith('/') && !url.StartsWith("//") && !url.Contains('\\');

static string BuildLoginErrorUrl(string code, string? returnUrl)
{
    var safeCode = code switch
    {
        "empty" or "invalid" or "disabled" or "throttled" => code,
        _ => "invalid"
    };
    var query = $"error={safeCode}";
    if (IsLocalReturnUrl(returnUrl))
        query += $"&returnUrl={Uri.EscapeDataString(returnUrl!)}";
    return $"/login?{query}";
}

app.MapPost("/auth/login", async (HttpContext httpContext, [FromForm] string? username,
    [FromForm] string? password, [FromForm] string? rememberMe, [FromForm] string? returnUrl,
    [FromForm] string? __RequestVerificationToken) =>
{
    if (string.IsNullOrWhiteSpace(username) || username.Length > 64 || string.IsNullOrEmpty(password))
        return Results.LocalRedirect(BuildLoginErrorUrl("empty", returnUrl));

    var services = httpContext.RequestServices;
    var result = await services.GetRequiredService<AuthService>().LoginAsync(
        username, password,
        httpContext.Connection.RemoteIpAddress?.ToString(),
        httpContext.Request.Headers.UserAgent.ToString());
    if (!result.IsSuccess || result.Value is null)
    {
        var code = result.Code switch
        {
            "LOGIN_THROTTLED" => "throttled",
            "ACCOUNT_DISABLED" => "disabled",
            _ => "invalid"
        };
        return Results.LocalRedirect(BuildLoginErrorUrl(code, returnUrl));
    }

    var persistent = string.Equals(rememberMe, "true", StringComparison.OrdinalIgnoreCase)
        || string.Equals(rememberMe, "on", StringComparison.OrdinalIgnoreCase);
    var preparer = services.GetRequiredService<SignInPreparer>();
    var principal = preparer.CreatePrincipal(result.Value);
    var authProps = preparer.CreateAuthProperties(persistent);
    await httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, authProps);
    // 首次强制改密时保留原始目标，改密成功后由 /auth/change-password 直接 302 回去，无需二次登录。
    var destination = result.Value.MustChangePassword
        ? MustChangePasswordMiddleware.BuildPasswordChangeUrl(returnUrl)
        : (IsLocalReturnUrl(returnUrl) ? returnUrl! : "/");
    return Results.LocalRedirect(destination);
}).AllowAnonymous().RequireRateLimiting("login");

static string BuildPasswordChangeErrorUrl(string code, string? returnUrl)
{
    var safeCode = code switch
    {
        "empty" or "mismatch" or "length" or "invalid_current" or "unchanged" or "failed" => code,
        _ => "failed"
    };
    var query = $"error={safeCode}";
    if (MustChangePasswordMiddleware.IsSafePostLoginTarget(returnUrl))
        query += $"&returnUrl={Uri.EscapeDataString(returnUrl!)}";
    return $"/account/password?{query}";
}

// 静态 SSR 改密端点：成功即覆盖续签加密 Cookie（新 RowVersion + MustChangePassword=false）并直达 returnUrl。
// 全程服务端 302，不在 Blazor 渲染期抛 NavigationException，也不需要用户手工重新登录。
app.MapPost("/auth/change-password", async (HttpContext httpContext, [FromForm] string? currentPassword,
    [FromForm] string? newPassword, [FromForm] string? confirmPassword, [FromForm] string? returnUrl,
    [FromForm] string? __RequestVerificationToken) =>
{
    if (!long.TryParse(httpContext.User.FindFirstValue("examops_user_id"), out var userId))
        return Results.LocalRedirect("/login");
    if (string.IsNullOrEmpty(currentPassword) || string.IsNullOrEmpty(newPassword) || string.IsNullOrEmpty(confirmPassword))
        return Results.LocalRedirect(BuildPasswordChangeErrorUrl("empty", returnUrl));
    if (!string.Equals(newPassword, confirmPassword, StringComparison.Ordinal))
        return Results.LocalRedirect(BuildPasswordChangeErrorUrl("mismatch", returnUrl));
    if (newPassword.Length is < 8 or > 128)
        return Results.LocalRedirect(BuildPasswordChangeErrorUrl("length", returnUrl));

    var services = httpContext.RequestServices;
    var result = await services.GetRequiredService<AuthService>().ChangePasswordAndLoadUserAsync(userId, currentPassword, newPassword);
    if (!result.IsSuccess || result.Value is null)
    {
        var code = result.Code switch
        {
            "INVALID_CURRENT_PASSWORD" => "invalid_current",
            "PASSWORD_UNCHANGED" => "unchanged",
            _ => "failed"
        };
        return Results.LocalRedirect(BuildPasswordChangeErrorUrl(code, returnUrl));
    }

    var auth = await httpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    var persistent = auth?.Properties?.IsPersistent ?? false;
    var preparer = services.GetRequiredService<SignInPreparer>();
    var principal = preparer.CreatePrincipal(result.Value);
    var authProps = preparer.CreateAuthProperties(persistent);
    await httpContext.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, principal, authProps);
    return Results.LocalRedirect(MustChangePasswordMiddleware.IsSafePostLoginTarget(returnUrl) ? returnUrl! : "/");
}).RequireAuthorization();

app.MapPost("/logout", async (HttpContext httpContext, [FromForm] string? __RequestVerificationToken) =>
{
    await httpContext.RequestServices.GetRequiredService<AuthService>().LogoutAsync();
    await httpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
    return Results.Redirect("/login");
}).RequireAuthorization();

app.MapGet("/health/live", () => Results.Ok(new { status = "live" }));

async Task<IResult> CheckReadinessAsync(IFileStorage storage, StartupValidator validator)
{
    bool db;
    try
    {
        await validator.ValidateAsync();
        db = true;
    }
    catch (Exception ex) when (ex is InvalidOperationException or NpgsqlException or TimeoutException)
    {
        db = false;
    }
    var writable = storage.TryProbeWritable();
    var ready = db && writable;
    var payload = new { status = ready ? "ok" : "unhealthy", db, writable };
    return ready ? Results.Ok(payload) : Results.Json(payload, statusCode: StatusCodes.Status503ServiceUnavailable);
}

app.MapGet("/health/ready", CheckReadinessAsync);
app.MapGet("/health", CheckReadinessAsync);

// 启动就绪后输出可点击访问地址：摘要（终端+文件）不含局域网 IP，局域网地址只经 ExamOps.Startup 走终端。
app.Lifetime.ApplicationStarted.Register(() =>
{
    var serverAddresses = app.Services.GetRequiredService<IServer>()
        .Features.Get<IServerAddressesFeature>()?.Addresses;
    var boundAddresses = serverAddresses is { Count: > 0 }
        ? serverAddresses.ToArray()
        : app.Urls.ToArray();
    var publicBaseUrl = Environment.GetEnvironmentVariable("EXAMOPS_PUBLIC_URL")
        ?? app.Configuration["App:PublicBaseUrl"];
    var endpoints = RequestLogging.BuildAccessEndpoints(boundAddresses, LanAddressProbe.TryGetPrimaryLanIPv4(), publicBaseUrl);

    app.Logger.LogInformation(
        "ExamOps 服务已就绪 | 环境={Environment} | 监听={BoundAddresses}",
        app.Environment.EnvironmentName, string.Join(", ", boundAddresses));

    var startupLogger = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("ExamOps.Startup");
    var accessLine = $"本机访问: {endpoints.LocalUrl}";
    if (endpoints.LanUrl is not null) accessLine += $" | 局域网访问: {endpoints.LanUrl}";
    if (endpoints.PublicUrl is not null) accessLine += $" | 公开访问: {endpoints.PublicUrl}";
    accessLine += $" | 健康检查: {endpoints.HealthUrl}";
    startupLogger.LogInformation("{AccessLine}", accessLine);
});

app.Run();
