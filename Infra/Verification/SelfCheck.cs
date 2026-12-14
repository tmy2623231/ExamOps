using System.IO.Compression;
using System.Net;
using System.Security.Claims;
using ExamOps.BLL;
using ExamOps.BLL.Validators;
using ExamOps.Components.Shared;
using ExamOps.Infra;
using ExamOps.Infra.Export;
using ExamOps.Infra.Import;
using ExamOps.Infra.Auth;
using ExamOps.Infra.Background;
using ExamOps.Infra.Logging;
using ExamOps.Infra.Notifications;
using ExamOps.Infra.Ui;
using ExamOps.Model.Common;
using ExamOps.Model.Dtos;
using ExamOps.Model.Enums;
using ExamOps.Model.Entities;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace ExamOps.Infra.Verification;

public sealed class SelfCheck(IHostEnvironment environment, IClock clock)
{
    private int _checks;

    public void Run()
    {
        Check(DepartmentPath.BuildChildPath("", []) == "001.", "root department path");
        Check(DepartmentPath.BuildChildPath("001.", []) == "001.001.", "first child path");
        Check(DepartmentPath.BuildChildPath("001.001.", [1, 3]) == "001.001.004.", "next sibling path");
        Check(AnswerValidator.Grade("SingleChoice", ["A"], ["A"]).IsCorrect, "single choice correct");
        Check(!AnswerValidator.Grade("SingleChoice", ["B"], ["A"]).IsCorrect, "single choice wrong");
        Check(!AnswerValidator.Grade("MultipleChoice", ["A"], ["A", "B"]).IsCorrect, "multiple choice has no partial credit");
        Check(AnswerValidator.Grade("MultipleChoice", ["B", "A", "A"], ["A", "B"]).IsCorrect, "multiple choice exact set");
        Check(AnswerValidator.Grade("TrueFalse", ["正确"], ["A"]).IsCorrect, "judgment maps 正确 to A");
        Check(!AnswerValidator.Grade("FillBlank", ["x"], ["x"]).IsValid, "unsupported type rejected");
        Check(DataScopeRules.IsValidScopeType("All") && DataScopeRules.IsValidScopeType("Self"), "valid role scopes");
        Check(DataScopeRules.RequiresDepartmentAnchor("DepartmentSubtree"), "department scope requires anchor");
        Check(!DataScopeRules.RequiresDepartmentAnchor("Assigned"), "assigned scope has no department anchor");
        Check(DataScopeRules.MatchesDepartment("Department", 2, "001.002.", 2, "001.002.")
            && !DataScopeRules.MatchesDepartment("Department", 3, "001.002.001.", 2, "001.002."),
            "department scope excludes children");
        Check(DataScopeRules.MatchesDepartment("DepartmentSubtree", 3, "001.002.001.", 2, "001.002."),
            "department subtree scope includes children");
        CheckCircuitUserFallback();
        CheckPasswordHasherAndSignIn();
        CheckCircuitAuditRequestInfo();
        CheckCleanup();
        CheckQrCapacity();
        CheckLanProbe();
        CheckRequestLogging();
        CheckStaticVersion();
        CheckSchemaVersion();
        CheckPeriodicBase();
        CheckMustChangePasswordPaths();
        CheckR9Guards();
        CheckDefaultCredentialsAndSecretValidator();
        CheckDashboardWorkflow();
        CheckR10Features();
        CheckR10LazyAdminFeatures();
        CheckR10Stage3();
        Console.WriteLine($"Self-check passed: {_checks} assertions.");
    }

    private void CheckCircuitUserFallback()
    {
        var accessor = new CircuitFallbackPrincipalAccessor(42, "circuit-user", "电路用户");
        var currentUser = new CurrentUserService(
            userId => Task.FromResult<CurrentUserData?>(new CurrentUserData(
                userId, "circuit-user", "电路用户", "Active", 1,
                [Permissions.DepartmentRead], [], [], false)),
            accessor);
        currentUser.LoadAsync().GetAwaiter().GetResult();
        Check(currentUser.IsAuthenticated && currentUser.HasPermission(Permissions.DepartmentRead),
            "current user resolves authenticated Blazor circuit principal when HttpContext is null");
    }

    private void CheckPasswordHasherAndSignIn()
    {
        IPasswordHasher hasher = new AppPasswordHasher();
        var user = new AppUser { Username = "self-check" };
        var hash = hasher.HashPassword(user, "correct-horse-123");
        Check(hasher.VerifyHashedPassword(user, hash, "correct-horse-123"),
            "password hasher verifies the correct password");
        Check(!hasher.VerifyHashedPassword(user, hash, "wrong-password-123"),
            "password hasher rejects a wrong password");
        Check(!hasher.VerifyHashedPassword(user, null, "correct-horse-123"),
            "password hasher rejects an empty stored hash");

        var preparer = new SignInPreparer(clock);
        var authUser = new AuthenticatedUser(7, "self-check", "自检用户", 3, false);
        var principal = preparer.CreatePrincipal(authUser);
        Check(principal.FindFirstValue("examops_user_id") == "7"
            && principal.FindFirstValue("examops_row_version") == "3"
            && principal.Identity?.AuthenticationType == "ExamOps.Cookie",
            "sign-in principal carries ExamOps claims");
        var persistent = preparer.CreateAuthProperties(true, "/next");
        Check(persistent.IsPersistent && persistent.ExpiresUtc is not null && persistent.RedirectUri == "/next",
            "persistent sign-in properties carry expiry and redirect");
        var session = preparer.CreateAuthProperties(false);
        Check(!session.IsPersistent && session.ExpiresUtc is null && session.RedirectUri is null,
            "session sign-in properties carry no expiry or redirect");
    }

    private void CheckCircuitAuditRequestInfo()
    {
        var store = new LastRequestInfoStore();
        store.Record(42, "192.168.1.20", "self-check-agent");
        var services = new ServiceCollection();
        services.AddSingleton<AuthenticationStateProvider>(new StubAuthenticationStateProvider(42));
        var accessor = new UserPrincipalAccessor(new HttpContextAccessor(), services.BuildServiceProvider(), store);
        accessor.ResolvePrincipalAsync().GetAwaiter().GetResult();
        var info = accessor.GetRequestInfo();
        Check(info.IpAddress == "192.168.1.20" && info.UserAgent == "self-check-agent",
            "circuit audit request info falls back to last recorded http source");
    }

    private sealed class StubAuthenticationStateProvider(long userId) : AuthenticationStateProvider
    {
        public override Task<AuthenticationState> GetAuthenticationStateAsync()
            => Task.FromResult(new AuthenticationState(new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("examops_user_id", userId.ToString()),
                new Claim(ClaimTypes.NameIdentifier, "circuit-user"),
                new Claim(ClaimTypes.Name, "电路用户")
            ], "ExamOps.Circuit"))));
    }

    private void CheckCleanup()
    {
        var root = Path.Combine(environment.ContentRootPath, "Data", "tmp", "cleanup-self-check");
        var tmp = Path.Combine(root, "tmp");
        var export = Path.Combine(root, "export");
        Directory.CreateDirectory(tmp);
        Directory.CreateDirectory(export);
        var oldFile = Path.Combine(tmp, "old.tmp");
        var currentFile = Path.Combine(export, "current.tmp");
        File.WriteAllText(oldFile, "old");
        File.WriteAllText(currentFile, "current");
        File.SetLastWriteTimeUtc(oldFile, clock.UtcNow.AddHours(-3));
        try
        {
            using var cleanup = new DataCleanupService(Path.Combine(root, "logs"), export, tmp,
                30, 24, 1, clock, NullLogger<DataCleanupService>.Instance);
            cleanup.CleanupAsync(CancellationToken.None).GetAwaiter().GetResult();
            Check(!File.Exists(oldFile) && File.Exists(currentFile), "retention removes only expired files");
        }
        finally { Directory.Delete(root, true); }
    }

    private void CheckQrCapacity()
    {
        var ascii134 = new string('A', 134);
        Check(QrSvgGenerator.GenerateSvg(ascii134).Contains("</svg>"), "qr accepts 134-byte ASCII payload");
        Check(ThrowsInvalidOperation(() => QrSvgGenerator.GenerateSvg(new string('A', 135))),
            "qr rejects 135-byte ASCII payload");
        Check(ThrowsInvalidOperation(() => QrSvgGenerator.GenerateSvg(new string('中', 60))),
            "qr rejects 60 Chinese chars (180 UTF-8 bytes)");
    }

    private void CheckLanProbe()
    {
        var lan = LanAddressProbe.TryGetPrimaryLanIPv4();
        Check(lan is null || (IPAddress.TryParse(lan, out var ip) && !IPAddress.IsLoopback(ip)),
            "lan probe returns null or valid non-loopback IPv4");

        var candidates = new List<LanAddressProbe.LanCandidate>
        {
            new(IPAddress.Parse("192.168.1.20"), "Ethernet Realtek Gaming 2.5GbE", true),
            new(IPAddress.Parse("10.8.0.2"), "wsl virtual switch", true),
            new(IPAddress.Parse("172.20.0.1"), "Hyper-V Virtual Ethernet Adapter", true),
            new(IPAddress.Parse("100.64.0.5"), "Ethernet Intel I211", false),
            new(IPAddress.Parse("192.168.56.10"), "VirtualBox Host-Only Network", false)
        };
        var ranked = LanAddressProbe.Rank(candidates).ToArray();
        Check(ranked[0].Address.ToString() == "192.168.1.20", "lan rank prefers gateway + 192.168/16 candidate");
        Check(ranked.Select(c => c.Address.ToString()).SequenceEqual(
                ["192.168.1.20", "10.8.0.2", "172.20.0.1", "100.64.0.5", "192.168.56.10"]),
            "lan rank orders by gateway, RFC1918 range and virtual nic penalty");
        Check(ranked.Select(c => c.Score).SequenceEqual([1300, 700, 600, 0, -200]),
            "lan rank scores match gateway/private/virtual rules");
        Check(LanAddressProbe.Rank(
                [new LanAddressProbe.LanCandidate(IPAddress.Parse("203.0.113.9"), "Ethernet Dock", false)])
            .Single().Address.ToString() == "203.0.113.9",
            "lan rank keeps gateway-less non-private fallback candidate");
        Check(!LanAddressProbe.Rank([]).Any(), "lan rank yields no candidates for empty input");
    }

    private void CheckRequestLogging()
    {
        Check(RequestLogging.ShouldLogAccessPath("/"), "access log keeps the home page");
        Check(RequestLogging.ShouldLogAccessPath("/login"), "access log keeps login page");
        Check(RequestLogging.ShouldLogAccessPath("/exams/tasks"), "access log keeps exam pages");
        Check(RequestLogging.ShouldLogAccessPath("/api/v1/exam-tasks"), "access log keeps api endpoints");
        Check(RequestLogging.ShouldLogAccessPath("/files/1"), "access log keeps file endpoints");

        Check(!RequestLogging.ShouldLogAccessPath("/_blazor"), "access log suppresses _blazor root");
        Check(!RequestLogging.ShouldLogAccessPath("/_blazor/negotiate"), "access log suppresses _blazor negotiate");
        Check(!RequestLogging.ShouldLogAccessPath("/_framework/blazor.web.js"), "access log suppresses framework assets");
        Check(!RequestLogging.ShouldLogAccessPath("/css/app.css"), "access log suppresses css assets");
        Check(!RequestLogging.ShouldLogAccessPath("/js/theme.js"), "access log suppresses js assets");
        Check(!RequestLogging.ShouldLogAccessPath("/Components/Layout/FluidSidebar.razor.js"),
            "access log suppresses colocated razor.js modules");
        Check(!RequestLogging.ShouldLogAccessPath("/favicon.svg"), "access log suppresses favicon.svg");
        Check(!RequestLogging.ShouldLogAccessPath("/health"), "access log suppresses health root");
        Check(!RequestLogging.ShouldLogAccessPath("/health/ready"), "access log suppresses health readiness");

        Check(RequestLogging.FormatClientAddress(IPAddress.Parse("::ffff:192.168.1.50"), 52341) == "192.168.1.50:52341",
            "client address normalizes IPv4-mapped IPv6 with port");
        Check(RequestLogging.FormatClientAddress(IPAddress.Parse("::1"), 8080) == "127.0.0.1:8080",
            "client address normalizes IPv6 loopback to 127.0.0.1 with port");
        Check(RequestLogging.FormatClientAddress(null, 1234) == "unknown",
            "client address falls back to unknown when remote ip is null");

        var wildcard = RequestLogging.BuildAccessEndpoints(["http://0.0.0.0:5080"], "192.168.1.20", null);
        Check(wildcard.LocalUrl == "http://localhost:5080", "wildcard binding maps local url to localhost");
        Check(wildcard.LanUrl == "http://192.168.1.20:5080", "wildcard binding exposes lan url when probed");
        Check(wildcard.HealthUrl == "http://localhost:5080/health/ready", "health url derives from local url");
        var loopbackOnly = RequestLogging.BuildAccessEndpoints(["http://127.0.0.1:8080"], "192.168.1.20", null);
        Check(loopbackOnly.LocalUrl == "http://127.0.0.1:8080", "loopback binding keeps its local url");
        Check(loopbackOnly.LanUrl is null, "loopback binding never claims lan reachability");
        var withPublic = RequestLogging.BuildAccessEndpoints(["http://0.0.0.0:5080"], null, "https://exam.example.com/");
        Check(withPublic.PublicUrl == "https://exam.example.com", "public base url trims trailing slash");
        Check(withPublic.LanUrl is null, "public url without lan probe leaves lan url null");
    }

    private void CheckStaticVersion()
    {
        var version = StaticAssets.Version;
        Check(!string.IsNullOrWhiteSpace(version) && version.All(c => c is >= '0' and <= '9' || c == '.'),
            "static assets version is digits and dots only");

        // 固定 UTC 时间戳的临时探针文件，验证 ResolveVersion 三层回落；finally 删除不留残留。
        var probe = Path.Combine(environment.ContentRootPath, "Data", "tmp", "static-version-self-check.txt");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(probe)!);
            File.WriteAllText(probe, "probe");
            File.SetLastWriteTimeUtc(probe, new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc));
            Check(StaticAssets.ResolveVersion(probe, null, new Version(9, 9)) == "20260102030405",
                "static version prefers existing assembly location timestamp");
            Check(StaticAssets.ResolveVersion(null, probe, new Version(9, 9)) == "20260102030405",
                "static version falls back to process path timestamp when assembly location is empty");
            Check(StaticAssets.ResolveVersion(null, null, new Version(1, 2, 3)) == "1.2.3",
                "static version falls back to assembly version when both paths are empty");
            Check(StaticAssets.ResolveVersion(null, null, null) == "0",
                "static version falls back to 0 when everything is empty");
        }
        finally
        {
            File.Delete(probe);
        }
    }

    private void CheckSchemaVersion()
        => Check(SchemaVersion.Expected == "1.2.0", "schema version constant is 1.2.0");

    private void CheckPeriodicBase()
    {
        var svc = new TestPeriodicService();
        svc.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        Task.Delay(200).GetAwaiter().GetResult();
        svc.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
        Check(svc.Ticks >= 1, "periodic base ticks immediately and stops cleanly");
    }

    private void CheckMustChangePasswordPaths()
    {
        Check(MustChangePasswordMiddleware.IsAllowedPath("/account/password"),
            "must-change-password allows the forced password page itself");
        Check(MustChangePasswordMiddleware.IsAllowedPath("/Components/Layout/FluidSidebar.razor.js"),
            "must-change-password allows colocated sidebar razor.js module");
        Check(MustChangePasswordMiddleware.IsAllowedPath("/Components/Shared/ThemeSkySwitch.razor.js"),
            "must-change-password allows colocated theme switch razor.js module");
        Check(!MustChangePasswordMiddleware.IsAllowedPath("/"),
            "must-change-password intercepts the home page");
        Check(!MustChangePasswordMiddleware.IsAllowedPath("/exams/quick-publish"),
            "must-change-password intercepts exam pages");
        Check(!MustChangePasswordMiddleware.IsAllowedPath("/api/question-banks/template"),
            "must-change-password intercepts api endpoints");
        Check(MustChangePasswordMiddleware.IsAllowedPath("/_content/Radzen.Blazor/themes.css"),
            "must-change-password allows _content static assets");
        Check(!MustChangePasswordMiddleware.IsAllowedPath("/files/42"),
            "must-change-password intercepts file download endpoints");
        Check(MustChangePasswordMiddleware.IsApiLikePath("/api/question-banks/template")
            && MustChangePasswordMiddleware.IsApiLikePath(new PathString("/files/42")),
            "api and file endpoints are classified as api-like paths");
        Check(!MustChangePasswordMiddleware.IsApiLikePath("/exams/quick-publish"),
            "exam pages are not classified as api-like paths");
    }

    private void CheckR9Guards()
    {
        Check(MustChangePasswordMiddleware.IsAllowedPath("/auth/login"),
            "must-change-password allows the POST /auth/login endpoint");
        Check(RequestLogging.ShouldLogAccessPath("/auth/login"),
            "access log keeps the POST /auth/login endpoint");

        var local = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Local);
        var utc = TimeFormat.FromLocalToUtc(local);
        Check(utc.Kind == DateTimeKind.Utc && TimeFormat.ToLocal(utc) == local,
            "local-to-utc conversion round-trips through TimeFormat");
        var alreadyUtc = new DateTime(2026, 6, 15, 2, 0, 0, DateTimeKind.Utc);
        Check(TimeFormat.FromLocalToUtc(alreadyUtc) == alreadyUtc,
            "utc input passes through FromLocalToUtc unchanged");

        var bucket = new DashboardSubmissionBucket(new DateTime(2026, 6, 15, 12, 0, 0, DateTimeKind.Utc), 7);
        Check(bucket.Count == 7 && bucket.BucketUtc.Kind == DateTimeKind.Utc,
            "submission bucket keeps UTC hour and count for DB-side aggregation");

        var accessor = new CircuitFallbackPrincipalAccessor(42, "dept-user", "部门用户");
        CurrentUserService BuildUser(IReadOnlyList<RoleAssignmentData> roles) => new(
            userId => Task.FromResult<CurrentUserData?>(new CurrentUserData(
                userId, "dept-user", "部门用户", "Active", 1,
                [Permissions.UserRead, Permissions.AuditRead], roles, [], false)),
            accessor);

        var deptUser = BuildUser([]);
        deptUser.LoadAsync().GetAwaiter().GetResult();
        var deptScope = new DataScopeService(deptUser, null!, null!, null!);
        Check(!deptScope.HasGlobalAccess(Permissions.UserRead) && !deptScope.HasGlobalAccess(Permissions.AuditRead),
            "department-only reader has no global user/audit access (empty-department guard)");

        var globalUser = BuildUser([
            new RoleAssignmentData(RoleCodes.PlatformAdmin, null, "All", [Permissions.UserRead, Permissions.AuditRead])]);
        globalUser.LoadAsync().GetAwaiter().GetResult();
        var globalScope = new DataScopeService(globalUser, null!, null!, null!);
        Check(globalScope.HasGlobalAccess(Permissions.UserRead) && globalScope.HasGlobalAccess(Permissions.AuditRead),
            "platform admin keeps global access for detail and audit timeline");
        Check(DataScopeRules.MatchesDepartment("DepartmentSubtree", 5, "001.002.001.", 2, "001.002."),
            "department subtree rule still scopes shared-bank visibility");
    }

    private void CheckDefaultCredentialsAndSecretValidator()
    {
        Check(AdminBootstrap.DefaultAdminPassword == "P@ssw0rd"
            && AdminBootstrap.DefaultAdminPassword.Length is >= 8 and <= 128,
            "default admin password matches P@ssw0rd and satisfies 8-128 length policy");
        SecretConfigValidator.ValidateProductionConnectionString(
            "Host=postgres;Port=5432;Database=examops_db;Username=examops_app;Password=P@ssw0rd;SSL Mode=Disable");
        Check(true, "production connection string accepts least-privilege examops_app with default password");
        Check(ThrowsInvalidOperation(() => SecretConfigValidator.ValidateProductionConnectionString(
            "Host=postgres;Port=5432;Database=examops_db;Username=postgres;Password=P@ssw0rd;SSL Mode=Disable")),
            "production connection string still rejects postgres superuser");
        Check(ThrowsInvalidOperation(() => SecretConfigValidator.ValidateProductionConnectionString(
            "Host=postgres;Port=5432;Database=examops_db;Username=examops_app;Password=CHANGE_ME;SSL Mode=Disable")),
            "production connection string rejects placeholder password");

        // R7 零配置回退：纯重载在无环境变量、无配置连接串时回退默认连接串（离线断言，不依赖环境）。
        Check(SecretConfigValidator.ResolveConnectionString(null, null, false) == SecretConfigValidator.DefaultAppConnectionString,
            "resolve connection string falls back to default when both override and configured are null");
        Check(SecretConfigValidator.ResolveConnectionString("  ", null, true) == SecretConfigValidator.DefaultAppConnectionString,
            "resolve connection string treats whitespace override as absent and falls back to default");
        Check(SecretConfigValidator.ResolveConnectionString("Host=a;Username=examops_app;Password=custom;", null, false)
            == "Host=a;Username=examops_app;Password=custom;",
            "resolve connection string returns trimmed override verbatim when provided");
        Check(DatabaseBootstrapper.IsValidIdentifier("examops_db") && DatabaseBootstrapper.IsValidIdentifier("_db_1"),
            "database identifier accepts ascii identifier shapes");
        Check(!DatabaseBootstrapper.IsValidIdentifier("")
            && !DatabaseBootstrapper.IsValidIdentifier("1db")
            && !DatabaseBootstrapper.IsValidIdentifier("db; DROP TABLE x")
            && !DatabaseBootstrapper.IsValidIdentifier("db-name")
            && !DatabaseBootstrapper.IsValidIdentifier(new string('a', 64)),
            "database identifier rejects empty, leading digit, injection, dash and 64-char inputs");
    }

    private void CheckDashboardWorkflow()
    {
        static WorkflowStepState[] States(DashboardQuestionMetrics? questions, DashboardExamMetrics? exam)
            => [.. DashboardWorkflow.BuildSteps(questions, exam).Select(s => s.State)];
        static DashboardExamMetrics Exam(int published = 0, int draft = 0, int closed = 0, int released = 0, int pendingReview = 0)
            => new(published, draft, closed, released, 0, 0, pendingReview, null);
        static DashboardQuestionMetrics Bank(int banks, int published)
            => new(banks, published, 0, 0, 0, 0);

        Check(States(null, null).SequenceEqual(
                [WorkflowStepState.Current, WorkflowStepState.Upcoming, WorkflowStepState.Upcoming, WorkflowStepState.Upcoming]),
            "workflow starts at step 01 when the database is empty");
        Check(States(Bank(2, 40), Exam()).SequenceEqual(
                [WorkflowStepState.Completed, WorkflowStepState.Current, WorkflowStepState.Upcoming, WorkflowStepState.Upcoming]),
            "workflow advances to step 02 once questions exist but no exam task does");
        Check(States(Bank(1, 10), Exam(draft: 3)).SequenceEqual(
                [WorkflowStepState.Completed, WorkflowStepState.Current, WorkflowStepState.Upcoming, WorkflowStepState.Upcoming]),
            "draft-only tasks keep step 02 current");
        Check(States(Bank(1, 10), Exam(published: 2, pendingReview: 5)).SequenceEqual(
                [WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Current, WorkflowStepState.Upcoming]),
            "pending reviews move step 03 to current");
        Check(States(Bank(1, 10), Exam(published: 2)).SequenceEqual(
                [WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Current, WorkflowStepState.Upcoming]),
            "published tasks without closed exams keep step 03 current");
        Check(States(Bank(1, 10), Exam(closed: 2)).SequenceEqual(
                [WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Current]),
            "closed unpublished exams move step 04 to current");
        Check(States(Bank(1, 10), Exam(released: 4)).SequenceEqual(
                [WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Completed, WorkflowStepState.Completed]),
            "released exams with nothing pending complete the whole rail");

        var steps = DashboardWorkflow.BuildSteps(Bank(3, 120), Exam(published: 2, draft: 1, pendingReview: 4));
        Check(steps.Count == 4
                && steps.Select(s => s.Number).SequenceEqual(["01", "02", "03", "04"])
                && steps.Select(s => s.Href).SequenceEqual(
                    ["/content/banks", "/exams/quick-publish", "/exams/reviews", "/exams/publication"]),
            "workflow rail keeps four numbered steps with stable hrefs");
        Check(steps[0].Count == "3 题库 · 120 题" && steps[2].Count == "4 份待复核",
            "workflow counts render live metrics instead of hard-coded text");
        Check(DashboardWorkflow.BuildSteps(null, null)[0].Count == "题库与随机抽题",
            "workflow falls back to guidance text when metrics are unavailable");
    }

    private void CheckR10Features()
    {
        Check(WebhookOutboxNotifier.DetectFormat("https://qyapi.weixin.qq.com/cgi-bin/webhook/send?key=demo", null) == "wecom",
            "webhook format detects wecom by host");
        Check(WebhookOutboxNotifier.DetectFormat("https://oapi.dingtalk.com/robot/send?access_token=demo", null) == "dingtalk",
            "webhook format detects dingtalk by host");
        Check(WebhookOutboxNotifier.DetectFormat("https://open.feishu.cn/open-apis/bot/v2/hook/demo", null) == "feishu",
            "webhook format detects feishu by host");
        Check(WebhookOutboxNotifier.DetectFormat("https://open.larksuite.com/open-apis/bot/v2/hook/demo", null) == "feishu",
            "webhook format detects larksuite as feishu");
        Check(WebhookOutboxNotifier.DetectFormat("http://localhost:5089/hook", null) == "generic",
            "webhook format falls back to generic for unknown hosts");
        Check(WebhookOutboxNotifier.DetectFormat("https://qyapi.weixin.qq.com/hook", "generic") == "generic",
            "explicit webhook format overrides host detection");
        Check(WebhookOutboxNotifier.DetectFormat("http://localhost:5089/hook", "bogus") == "generic",
            "invalid webhook format falls back to host detection");

        static OutboxMessage Message(string type, string payload) => new()
        {
            Type = type, AggregateType = "ExamTask", AggregateId = 7, PayloadJson = payload, EventKey = "self-check"
        };
        const string payload = "{\"taskId\":7,\"title\":\"期末测评\",\"endedAssignmentCount\":3,\"secret\":\"hidden-key\"}";
        var closed = Message("exam_task.closed", payload);
        var wecom = WebhookOutboxNotifier.BuildPayloadJson("wecom", closed, "https://exam.example.com/base?token=leak")!;
        Check(wecom.Contains("\"msgtype\":\"markdown\"") && wecom.Contains("期末测评") && wecom.Contains("3 条"),
            "wecom payload carries a markdown Chinese summary");
        Check(!wecom.Contains("hidden-key") && !wecom.Contains("token=leak"),
            "webhook payload never carries payload secrets or public-url tokens");
        Check(wecom.Contains("https://exam.example.com/exams/my?taskId=7"),
            "webhook link keeps only the public origin");
        var dingtalk = WebhookOutboxNotifier.BuildPayloadJson("dingtalk", closed, null)!;
        Check(dingtalk.Contains("\"title\"") && dingtalk.Contains("\"text\""),
            "dingtalk payload carries title and text");
        var feishu = WebhookOutboxNotifier.BuildPayloadJson("feishu", closed, null)!;
        Check(feishu.Contains("\"msg_type\":\"text\"") && feishu.Contains("\"text\""),
            "feishu payload is a plain text message");
        var generic = WebhookOutboxNotifier.BuildPayloadJson("generic", closed, null)!;
        Check(generic.Contains("\"event\":\"exam_task.closed\"") && generic.Contains("\"taskId\":7"),
            "generic payload is a structured event");
        Check(WebhookOutboxNotifier.BuildPayloadJson("wecom", Message("report.exported", "{}"), null) is null,
            "internal detail events skip webhook delivery");
        Check(WebhookOutboxNotifier.BuildPayloadJson("wecom", Message("exam_result.published", "{\"taskId\":7}"), null) is not null,
            "result published is a high-value event");
        Check(WebhookOutboxNotifier.BuildPayloadJson("unknown", closed, null) is null,
            "unknown webhook format yields no payload");

        var deadline = new DateTime(2026, 6, 15, 10, 0, 0, DateTimeKind.Unspecified);
        var urge = UrgeMessageFormatter.Build("期末测评", deadline, "https://exam.example.com/exams/my?taskId=7",
        [
            new TaskProgressItemDto(1, "张三", "教研室", "Pending", null),
            new TaskProgressItemDto(2, "李四", "教研室", "Pending", null)
        ]);
        Check(urge.Contains("《期末测评》") && urge.Contains(TimeFormat.Display(deadline))
                && urge.Contains("尚有 2 人未开始参考") && urge.Contains("张三(教研室)、李四(教研室)")
                && urge.Contains("https://exam.example.com/exams/my?taskId=7"),
            "urge message carries exam title, deadline, direct link and the full not-started list");
    }

    private void CheckR10LazyAdminFeatures()
    {
        Check(BatchRetakeModes.All.Length == 3
                && BatchRetakeModes.All.Contains(BatchRetakeModes.ExpiredOnly, StringComparer.Ordinal)
                && BatchRetakeModes.All.Contains(BatchRetakeModes.FailedOnly, StringComparer.Ordinal)
                && BatchRetakeModes.All.Contains(BatchRetakeModes.ExpiredOrFailed, StringComparer.Ordinal),
            "batch retake modes expose exactly three stable constants");

        const string pasted = """
            1. [单选] 下列哪项属于正确的安全操作？
            A. 擅自绕过审批流程
            B. 按规程执行双人复核
            C. 将账号告知同事
            答案：B
            分值：5
            难度：中
            标签：安全,操作规范
            解析：双人复核降低误操作风险。

            2. 值班冲突可申请统一重考。
            答案：对

            3. [多选] 应急演练前应完成哪些准备？
            A. 确认演练范围
            B. 通知参与人员
            C. 准备应急物资
            答案：ABC
            分值：2.5
            """;

        var parsed = TextQuestionParser.Parse(pasted);
        Check(parsed.IsSuccess && parsed.Rows.Count == 3, "text parser splits three blocks by blank lines and question numbers");
        Check(parsed.Rows[0].Type == "SingleChoice" && parsed.Rows[0].AnswerValues.SequenceEqual(["B"])
                && parsed.Rows[0].DefaultScore == 5m && parsed.Rows[0].Difficulty == "Medium"
                && parsed.Rows[0].ExternalCode == "TXT-001",
            "text parser keeps single-choice answer, explicit score/difficulty and auto code");
        Check(parsed.Rows[1].Type == "TrueFalse" && parsed.Rows[1].TrueFalseAnswer
                && parsed.Rows[1].DefaultScore == 5m && parsed.Rows[1].Difficulty == "Medium"
                && parsed.Rows[1].ExternalCode == "TXT-002",
            "text parser infers judgment type, answer and defaults");
        Check(parsed.Rows[2].Type == "MultipleChoice" && parsed.Rows[2].AnswerValues.SequenceEqual(["A", "B", "C"])
                && parsed.Rows[2].DefaultScore == 2.5m && parsed.Rows[2].ExternalCode == "TXT-003",
            "text parser splits concatenated multi-answer letters into A,B,C");
        Check(parsed.Errors.Count == 0 && parsed.Rows.All(row => row.Errors.Count == 0),
            "well-formed pasted text has no block or row errors");
        var invalid = TextQuestionParser.Parse("1. [单选] 只有题干\n答案：Z");
        Check(invalid.Rows[0].Errors.Any(error => error.Contains("正确答案", StringComparison.Ordinal)),
            "text parser surfaces invalid answer as a row error");

        // R10 Stage 2 L0 预检回归：答案边界不得静默兜底或截断。
        var sixOption = TextQuestionParser.Parse("""
            1. [单选] 下列哪一项是第六个选项？
            A. 甲
            B. 乙
            C. 丙
            D. 丁
            E. 戊
            F. 己
            答案：F
            """);
        Check(sixOption.Rows[0].Type == "SingleChoice" && sixOption.Rows[0].AnswerValues.SequenceEqual(["F"])
                && sixOption.Errors.Count == 0 && sixOption.Rows[0].Errors.Count == 0,
            "text parser keeps letter F as single-choice answer for six-option question");

        var missingJudgmentAnswer = TextQuestionParser.Parse("1. [判断] 这是一道缺少答案的判断题。");
        Check(missingJudgmentAnswer.Rows[0].Type == "TrueFalse"
                && missingJudgmentAnswer.Rows[0].Errors.Count > 0 && missingJudgmentAnswer.Errors.Count > 0,
            "text parser reports error when judgment answer is missing instead of defaulting to 正确");

        var multiLetterSingle = TextQuestionParser.Parse("1. [单选] 多字母单选。\nA. 甲\nB. 乙\n答案：AB");
        Check(multiLetterSingle.Rows[0].Type == "SingleChoice"
                && multiLetterSingle.Rows[0].Errors.Count > 0 && multiLetterSingle.Errors.Count > 0,
            "text parser reports error for multi-letter single-choice answer instead of truncating to A");

        using var workbook = TextQuestionParser.BuildXlsxFromParsedRows(parsed.Rows);
        var roundTrip = XlsxQuestionParser.Parse(workbook);
        Check(roundTrip.IsSuccess && roundTrip.Rows.Count == 3 && roundTrip.Rows.All(row => row.Errors.Count == 0),
            "generated xlsx passes XlsxQuestionParser with no row errors");
        workbook.Position = 0;
        using (var archive = new ZipArchive(workbook, ZipArchiveMode.Read, leaveOpen: true))
        {
            var sheet = archive.GetEntry("xl/worksheets/sheet1.xml");
            var book = archive.GetEntry("xl/workbook.xml");
            Check(sheet is not null && book is not null, "generated xlsx has worksheet and workbook parts");
            using var reader = new StreamReader(book!.Open());
            var bookXml = reader.ReadToEnd();
            using var relReader = new StreamReader(archive.GetEntry("xl/_rels/workbook.xml.rels")!.Open());
            var relXml = relReader.ReadToEnd();
            Check(bookXml.Contains("name=\"题目\"") && relXml.Contains("worksheets/sheet1.xml"),
                "generated xlsx first sheet is named 题目 and maps to sheet1.xml");
            using var sheetReader = new StreamReader(sheet!.Open());
            Check(sheetReader.ReadToEnd().Contains("TXT-001"), "generated xlsx carries parsed rows");
        }

        var packTable = new ReportTable("校验", clock.UtcNow,
            [new ReportColumn("text", "文本"), new ReportColumn("number", "数值", ReportColumnKind.Integer)],
            [new ReportRow(new Dictionary<string, object?> { ["text"] = "=1+1", ["number"] = 7 })]);
        var pack = ReportFileWriter.WriteMultiSheetXlsx(
        [
            ("总览/与:排行", packTable), ("未参考人员名单", packTable),
            ("高频错题Top", packTable), ("成绩明细", packTable)
        ]);
        using var packStream = new MemoryStream(pack);
        using (var archive = new ZipArchive(packStream, ZipArchiveMode.Read))
        {
            Check(archive.Entries.Count(entry => entry.FullName.StartsWith("xl/worksheets/sheet", StringComparison.Ordinal)) == 4,
                "multi-sheet writer emits four worksheet parts");
            using var bookReader = new StreamReader(archive.GetEntry("xl/workbook.xml")!.Open());
            var bookXml = bookReader.ReadToEnd();
            Check(bookXml.Contains("name=\"总览与排行\"") && bookXml.Contains("name=\"成绩明细\""),
                "sheet names are sanitized and deduplicated");
            using var sheetReader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
            var sheetXml = sheetReader.ReadToEnd();
            Check(sheetXml.Contains("'=1+1"), "formula-leading string is prefixed for injection safety");
            Check(sheetXml.Contains("<v>7</v>"), "numeric cell stays numeric in multi-sheet writer");
        }

        for (var attempt = 0; attempt < 12; attempt++)
        {
            var password = UserService.GenerateTemporaryPassword();
            Check(password.Length == 14, "temporary password is 14 chars");
            Check(password.Any(char.IsUpper) && password.Any(char.IsLower)
                    && password.Any(char.IsDigit) && password.Any(character => !char.IsLetterOrDigit(character)),
                "temporary password has upper, lower, digit and special char");
            Check(!password.Any(character => character is '0' or 'O' or 'o' or '1' or 'l' or 'I'),
                "temporary password excludes confusing characters");
        }
    }

    private void CheckR10Stage3()
    {
        Check(AnswerReviewPolicy.Disabled == "Disabled"
                && AnswerReviewPolicy.WrongOnlyAfterRelease == "WrongOnlyAfterRelease"
                && AnswerReviewPolicy.FullAfterRelease == "FullAfterRelease"
                && AnswerReviewPolicy.Default == AnswerReviewPolicy.WrongOnlyAfterRelease
                && AnswerReviewPolicy.All.Length == 3,
            "answer review policy exposes three stable constants with a wrong-only default");
        Check(AnswerReviewPolicy.IsValid("Disabled") && AnswerReviewPolicy.IsValid("FullAfterRelease")
                && !AnswerReviewPolicy.IsValid("Bogus") && !AnswerReviewPolicy.IsValid(null),
            "answer review policy validator accepts only the whitelisted values");

        var valid = new CreateExamTaskInput("SC-R10", "自检任务", null, 1, null, null,
            new DateTime(2030, 1, 1, 9, 0, 0), new DateTime(2030, 1, 1, 10, 0, 0),
            60, 1, "Latest", "None", 0, null, "AfterClose", "Score");
        Check(valid.AnswerReviewPolicy == AnswerReviewPolicy.Default,
            "create task input defaults to WrongOnlyAfterRelease for backward compatibility");
        Check(ExamTaskValidator.Validate(valid).IsSuccess
                && ExamTaskValidator.Validate(valid with { AnswerReviewPolicy = AnswerReviewPolicy.Disabled }).IsSuccess
                && ExamTaskValidator.Validate(valid with { AnswerReviewPolicy = AnswerReviewPolicy.FullAfterRelease }).IsSuccess,
            "exam task validator accepts all three answer review policies");
        Check(ExamTaskValidator.Validate(valid with { AnswerReviewPolicy = "Bogus" }).Code == "VALIDATION_ERROR",
            "exam task validator rejects an unknown answer review policy");

        Check(ExamLabels.AnswerReviewPolicy("Disabled") == "成绩公布后不开放解析"
                && ExamLabels.AnswerReviewPolicy("WrongOnlyAfterRelease") == "公布后仅看错题与解析"
                && ExamLabels.AnswerReviewPolicy("FullAfterRelease") == "公布后可查看全部解析",
            "answer review policy labels render all three Chinese descriptions");

        Check(MustChangePasswordMiddleware.IsAllowedPath("/auth/change-password"),
            "must-change-password allows the SSR change-password endpoint to avoid a redirect loop");
        Check(MustChangePasswordMiddleware.IsSafePostLoginTarget("/exams/my?taskId=7")
                && !MustChangePasswordMiddleware.IsSafePostLoginTarget("/login")
                && !MustChangePasswordMiddleware.IsSafePostLoginTarget("/auth/change-password")
                && !MustChangePasswordMiddleware.IsSafePostLoginTarget("/account/password")
                && !MustChangePasswordMiddleware.IsSafePostLoginTarget("//evil.example.com")
                && !MustChangePasswordMiddleware.IsSafePostLoginTarget("\\evil"),
            "post-login target whitelist keeps direct exam links and rejects loop/external targets");
        Check(MustChangePasswordMiddleware.BuildPasswordChangeUrl("/exams/my?taskId=7")
                == "/account/password?returnUrl=%2Fexams%2Fmy%3FtaskId%3D7",
            "password change redirect preserves an escaped local return url");
    }

    private static bool ThrowsInvalidOperation(Action action)
    {
        try { action(); return false; }
        catch (InvalidOperationException) { return true; }
    }

    private sealed class TestPeriodicService : PeriodicHostedServiceBase
    {
        private int _ticks;
        public TestPeriodicService() : base(TimeSpan.FromMilliseconds(50)) { }
        public int Ticks => _ticks;
        protected override bool RunImmediately => true;
        protected override Task TickAsync(CancellationToken ct)
        {
            Interlocked.Increment(ref _ticks);
            return Task.CompletedTask;
        }
    }

    private void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException($"Self-check failed: {name}");
        _checks++;
    }

    private sealed class CircuitFallbackPrincipalAccessor(long userId, string username, string displayName) : IUserPrincipalAccessor
    {
        private ClaimsPrincipal? _resolved;
        public ClaimsPrincipal? CurrentPrincipal => _resolved;

        public Task<ClaimsPrincipal?> ResolvePrincipalAsync()
        {
            _resolved = new ClaimsPrincipal(new ClaimsIdentity(
            [
                new Claim("examops_user_id", userId.ToString()),
                new Claim(ClaimTypes.NameIdentifier, username),
                new Claim(ClaimTypes.Name, displayName)
            ], "ExamOps.Circuit"));
            return Task.FromResult<ClaimsPrincipal?>(_resolved);
        }

        public AuditRequestInfo GetRequestInfo() => new(null, null, null);
    }
}
