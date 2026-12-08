using ExamOps.BLL;
using ExamOps.Components;
using ExamOps.Infra;
using ExamOps.Infra.Auth;
using ExamOps.Infra.Import;
using ExamOps.Infra.Storage;
using ExamOps.Infra.Verification;
using ExamOps.Model.Common;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Http.Features;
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
builder.Services.AddInfrastructure(builder);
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

await app.Services.GetRequiredService<StartupValidator>().ValidateAsync();
var roots = ServiceCollectionExtensions.ResolveDataRoots(builder);
app.Logger.LogInformation("ExamOps schema {SchemaVersion} 校验通过", SchemaVersion.Expected);
app.Logger.LogInformation("日志根目录 {LogRoot}", roots.LogRoot);
app.Logger.LogInformation("上传根目录 {UploadRoot}", roots.UploadRoot);
app.Logger.LogInformation("导出根目录 {ExportRoot}", roots.ExportRoot);
app.Logger.LogInformation("临时根目录 {TmpRoot}", roots.TmpRoot);
app.Logger.LogInformation("密钥根目录 {KeyRoot}", roots.KeyRoot);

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

app.UseForwardedHeaders();
if (!app.Environment.IsDevelopment())
{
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

app.Run();
