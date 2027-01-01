using System.Net;
using System.Net.Http.Json;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

/// <summary>Phone access, with the real web server and PowerShell against a pretend MilestonePSTools.</summary>
[Collection("PowerShell")]
public sealed class PhoneTests : IDisposable
{
    private const string Module = """
        function Note([string]$s) {
            for ($i = 0; $i -lt 100; $i++) { try { [IO.File]::AppendAllText($env:XPA_TEST_LOG, "$s`n"); return } catch { Start-Sleep -Milliseconds 20 } }
        }
        function Connect-Vms { param([string]$Name, [string]$ServerAddress, [pscredential]$Credential, [switch]$BasicUser, [switch]$SecureOnly, [switch]$AcceptEula, [switch]$IncludeChildSites)
            if ($ServerAddress) {
                Note "signin $Name $ServerAddress $($Credential.UserName) basic=$BasicUser"
                if ($Credential.GetNetworkCredential().Password -ne 'right') { throw 'Invalid credentials for server secret-name' }
            } else { Note "connect $Name" }
        }
        function Get-VmsManagementServer { [pscustomobject]@{ Name = 'Lab' } }
        function Get-VmsConnectionProfile { param([string]$Name) [pscustomobject]@{ Name = $Name } }
        function Remove-VmsConnectionProfile { param([string[]]$Name) Note "forget $Name" }
        function Test-VmsConnection { $true }
        function Clear-VmsCache { }
        function Get-VmsCamera { [pscustomobject]@{ Name = 'Front gate'; Enabled = $true } }
        """;

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "xpa_test_" + Guid.NewGuid().ToString("N"));
    private readonly string? _modulePath = Environment.GetEnvironmentVariable("PSModulePath");
    private readonly List<PhoneServer> _servers = new();
    private string[] Log => File.Exists(Path.Combine(_dir, "log.txt")) ? File.ReadAllLines(Path.Combine(_dir, "log.txt")) : Array.Empty<string>();

    public PhoneTests()
    {
        var module = Path.Combine(_dir, "MilestonePSTools");
        Directory.CreateDirectory(module);
        File.WriteAllText(Path.Combine(module, "MilestonePSTools.psm1"), Module);
        // The build runs the tests from PowerShell 7, whose own modules Windows PowerShell cannot load; signing in needs one of them.
        var own = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0", "Modules") : _modulePath;
        Environment.SetEnvironmentVariable("PSModulePath", _dir + Path.PathSeparator + own);
        Environment.SetEnvironmentVariable("XPA_TEST_LOG", Path.Combine(_dir, "log.txt"));
    }

    public void Dispose()
    {
        foreach (var s in _servers) s.StopAsync().GetAwaiter().GetResult();
        Environment.SetEnvironmentVariable("PSModulePath", _modulePath);
        try { Directory.Delete(_dir, true); } catch (Exception) { }
    }

    private static string Root
    {
        get
        {
            var d = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(d!.FullName, "global.json"))) d = d.Parent;
            return d.FullName;
        }
    }

    private static readonly CommandIndex Index = CommandIndex.Load(Path.Combine(Root, "data"));
    private static readonly ReportCatalog Catalog = ReportCatalog.Load(Path.Combine(Root, "data"));

    private sealed class FakeLlm(string script) : ILlm
    {
        public string Name => "fake";
        public string ModelLabel => "fake";
        public bool Configured => true;
        public Task<JsonObject> AskAsync(IReadOnlyList<ChatMessage> messages, string system, CancellationToken ct = default) =>
            Task.FromResult(new JsonObject { ["explanation"] = "Answer.", ["powershell_code"] = script, ["requires_approval"] = false });
    }

    private static int FreePort()
    {
        using var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    private async Task<(PhoneServer Server, HttpClient Client)> Start(string script = "Get-VmsCamera | Select-Object -ExpandProperty Name", bool connected = true, Dictionary<string, string>? more = null)
    {
        var port = FreePort();
        var values = new Dictionary<string, string> { ["PHONE_ACCESS"] = "1", ["PHONE_PORT"] = port.ToString(), ["GLANCE_MINUTES"] = "0" };
        foreach (var kv in more ?? new()) values[kv.Key] = kv.Value;
        var s = Settings.FromValues(values, Root, _dir);
        var llm = new FakeLlm(script);
        var pc = new Assistant(s, Index, Catalog, new PowerShellRunner(s), llm);
        if (connected) { pc.Conn.Connected = true; pc.Conn.Profile = "pc"; pc.Conn.Server = "http://lab"; }
        var server = new PhoneServer(s, pc, p => new Assistant(s, Index, Catalog, new PowerShellRunner(s), llm, p), Path.Combine(Root, "static"));
        _servers.Add(server);
        await server.StartAsync();
        var client = new HttpClient(new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true })
            { BaseAddress = new Uri($"{(server.Https ? "https" : "http")}://127.0.0.1:{port}") };
        return (server, client);
    }

    private static Task<HttpResponseMessage> SignIn(HttpClient c, string password = "right", string user = @"LAB\kim") =>
        c.PostAsJsonAsync("/api/phone/signin", new { username = user, password, server = "http://evil", mode = "windows" });

    private static Task<HttpResponseMessage> Ask(HttpClient c, string text = "tell me something unusual about this place") =>
        c.PostAsJsonAsync("/api/chat", new { messages = new[] { new { role = "user", content = text } } });

    private static async Task<JsonObject> Read(HttpResponseMessage r) => JsonNode.Parse(await r.Content.ReadAsStringAsync())!.AsObject();

    [Fact]
    public async Task IsOffUnlessSwitchedOn()
    {
        Assert.False(Settings.FromValues(new Dictionary<string, string>()).PhoneAccess);
        var (server, client) = await Start(more: new() { ["PHONE_ACCESS"] = "0" });
        Assert.False(server.Running);
        await Assert.ThrowsAsync<HttpRequestException>(() => client.GetAsync("/"));
    }

    [Fact]
    public async Task ShowsNothingBeforeTheSignIn()
    {
        var (_, c) = await Start();
        Assert.Equal(HttpStatusCode.OK, (await c.GetAsync("/")).StatusCode);
        var status = await Read(await c.GetAsync("/api/status"));
        Assert.Equal(new[] { "phone" }, status.Select(kv => kv.Key));
        foreach (var path in new[] { "/api/connection", "/api/reports", "/api/options/camera", "/api/glance", "/api/dashboard", "/api/undo", "/api/model", "/api/settings",
                                     "/api/download/0123456789abcdef0123456789abcdef/a.csv" })
            Assert.Equal((path, HttpStatusCode.Unauthorized), (path, (await c.GetAsync(path)).StatusCode));
        foreach (var path in new[] { "/api/chat", "/api/execute", "/api/connect", "/api/glance/refresh", "/api/startup", "/api/settings" })
            Assert.Equal((path, HttpStatusCode.Unauthorized), (path, (await c.PostAsJsonAsync(path, new { }))!.StatusCode));
    }

    [Fact]
    public async Task EachPhoneHasItsOwnConnectionToThePcsServer()
    {
        var (server, a) = await Start();
        using var b = new HttpClient { BaseAddress = a.BaseAddress };
        var signedIn = await SignIn(a);
        Assert.Equal(HttpStatusCode.OK, signedIn.StatusCode);
        var cookie = signedIn.Headers.GetValues("Set-Cookie").Single().ToLowerInvariant();
        Assert.Contains("httponly", cookie); Assert.Contains("samesite=strict", cookie);
        Assert.Equal(HttpStatusCode.OK, (await SignIn(b, user: @"LAB\lee")).StatusCode);
        Assert.Equal(2, (int)server.State()["signed_in"]!);

        Assert.Equal(HttpStatusCode.OK, (await Ask(a)).StatusCode);
        var signins = Log.Where(l => l.StartsWith("signin")).ToList();
        Assert.Equal(2, signins.Count);
        Assert.All(signins, l => Assert.Matches(@"^signin XPA-phone-[0-9a-f]{32} http://lab LAB\\(kim|lee) basic=False$", l));   // never the address the phone sent
        var profiles = signins.Select(l => l.Split(' ')[1]).ToList();
        Assert.Equal(2, profiles.Distinct().Count());
        // Scripts connect with this phone's own profile, never the PC's
        Assert.All(Log.Where(l => l.StartsWith("connect ")), l => Assert.Equal("connect " + profiles[0], l));
        Assert.Contains(Log, l => l.StartsWith("connect "));

        await a.PostAsync("/api/phone/signout", null);
        Assert.Equal(HttpStatusCode.Unauthorized, (await a.GetAsync("/api/reports")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await b.GetAsync("/api/reports")).StatusCode);
        Assert.Contains("forget " + profiles[0], Log);
        await server.SignOutAll();
        Assert.Equal(HttpStatusCode.Unauthorized, (await b.GetAsync("/api/reports")).StatusCode);
        Assert.Contains("forget " + profiles[1], Log);
        Assert.False(File.Exists(Path.Combine(_dir, "phones.txt")));
        Assert.False(File.Exists(Path.Combine(_dir, "connection.json")));   // not among the PC's recent connections
    }

    [Fact]
    public async Task IsViewOnly()
    {
        var (_, c) = await Start();
        await SignIn(c);
        var reports = (await Read(await c.GetAsync("/api/reports")))["reports"]!.AsArray();
        Assert.True(reports.Count > 20);
        Assert.All(reports, r => Assert.False((bool)r!["changes"]!));
        var messages = new[] { new { role = "user", content = "x" } };
        foreach (var id in new[] { "enable_camera", "new_role", "backup", "server_health" })
            Assert.Equal((id, HttpStatusCode.Forbidden), (id, (await c.PostAsJsonAsync("/api/chat", new { messages, report = id })).StatusCode));
        foreach (var path in new[] { "/api/execute", "/api/connect", "/api/email", "/api/schedules", "/api/undo/x/now", "/api/startup", "/api/model/download", "/api/phones/signout", "/api/update/install", "/api/update/check", "/api/update/cancel" })
            Assert.Equal((path, HttpStatusCode.Forbidden), (path, (await c.PostAsJsonAsync(path, new { })).StatusCode));
    }

    [Theory]
    [InlineData("Get-VmsCamera | Set-VmsCamera -Enabled $false")]
    [InlineData("Get-Content C:\\secret.txt")]
    [InlineData("Get-VmsCamera; Connect-Vms -Name 'XProtectAssistant-lab'; Get-VmsCamera")]
    public async Task AScriptThatIsNotAllowedIsShownButNeverRun(string script)
    {
        var (_, c) = await Start(script);
        await SignIn(c);
        var r = await Read(await Ask(c));
        Assert.Null(r["result"]); Assert.Null(r["approval_id"]);
        Assert.False((bool)r["requires_approval"]!);
        Assert.NotEmpty((string)r["not_run"]!);
        Assert.DoesNotContain(Log, l => l.StartsWith("connect "));
    }

    [Fact]
    public async Task AnAllowedScriptRuns()
    {
        var (_, c) = await Start();
        await SignIn(c);
        var r = await Read(await Ask(c));
        Assert.Null(r["not_run"]);
        Assert.True(((string)r["result"]!["stdout"]!).Contains("Front gate"), r.ToJsonString());
    }

    [Fact]
    public async Task WrongPasswordsAreLimitedAndTheDetailsStayOnThePc()
    {
        var (_, c) = await Start();
        for (var i = 0; i < 5; i++)
        {
            var r = await SignIn(c, "wrong");
            Assert.Equal(HttpStatusCode.Unauthorized, r.StatusCode);
            Assert.DoesNotContain("secret-name", await r.Content.ReadAsStringAsync());
        }
        Assert.Equal(HttpStatusCode.TooManyRequests, (await SignIn(c)).StatusCode);   // even with the right one now
        Assert.Equal(5, Log.Count(l => l.StartsWith("signin")));
    }

    [Fact]
    public async Task OtherSitesCannotSendAndThePcMustBeConnectedFirst()
    {
        var (_, c) = await Start(connected: false);
        Assert.Equal(HttpStatusCode.Conflict, (await SignIn(c)).StatusCode);
        c.DefaultRequestHeaders.Add("Origin", "http://evil.example");
        Assert.Equal(HttpStatusCode.Forbidden, (await SignIn(c)).StatusCode);
    }

    [Fact]
    public async Task UsesHttpsWithACertificateAndNeverFallsBackToHttp()
    {
        using var key = RSA.Create(2048);
        var req = new CertificateRequest("CN=xpa-test", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTimeOffset.Now.AddDays(-1), DateTimeOffset.Now.AddDays(1));
        var pfx = Path.Combine(_dir, "phone.pfx");
        File.WriteAllBytes(pfx, cert.Export(X509ContentType.Pfx, "pw"));
        var (server, c) = await Start(more: new() { ["PHONE_CERTIFICATE"] = pfx, ["PHONE_CERTIFICATE_PASSWORD"] = "pw" });
        Assert.True((bool)(await Read(await c.GetAsync("/api/status")))["phone"]!["https"]!);
        Assert.Contains("secure", (await SignIn(c)).Headers.GetValues("Set-Cookie").Single().ToLowerInvariant());

        var (bad, _) = await Start(more: new() { ["PHONE_CERTIFICATE"] = pfx, ["PHONE_CERTIFICATE_PASSWORD"] = "not it" });
        Assert.False(bad.Running);
        Assert.NotEmpty(bad.Error);
    }

    [Fact]
    public async Task ConnectionsLeftFromLastTimeAreRemoved()
    {
        var old = "XPA-phone-" + new string('a', 32);
        File.WriteAllLines(Path.Combine(_dir, "phones.txt"), new[] { old, "XProtectAssistant-lab" });
        await Start(more: new() { ["PHONE_ACCESS"] = "0" });   // also when phone access was switched off since
        Assert.Equal(new[] { "forget " + old }, Log);
    }

    // ------------------------------------------------------------------ the check on scripts

    private const string Pre = "Import-Module MilestonePSTools; Connect-Vms -Name 'p' -AcceptEula | Out-Null;";

    private static Task<string?> Check(string body) =>
        PhoneSafety.Refusal(new PowerShellRunner(Settings.FromValues(new Dictionary<string, string>())), Pre, Pre + "\n" + body, Index);

    [Fact]
    public async Task OrdinaryQuestionsPassTheCheck()
    {
        var scripts = new[]
        {
            "Get-VmsCamera | Where-Object { -not $_.Enabled } | Format-Table Name, Enabled -AutoSize | Out-String -Width 200",
            "$since = (Get-Date).AddDays(-7)\n$rows = foreach ($r in Get-VmsRecordingServer) { [pscustomobject]@{ Name = $r.Name; Cameras = @($r | Get-VmsHardware | Get-VmsCamera).Count; Since = $since.ToString('yyyy-MM-dd') } }\n$rows | Sort-Object Cameras -Descending | Format-Table -AutoSize",
            "Get-VmsRole | ForEach-Object { $role = $_; $role | Get-VmsRoleMember -ErrorAction SilentlyContinue | Select-Object @{n='Role'; e={ $role.Name }}, AccountName }",
            "\"There are $(@(Get-VmsCamera).Count) cameras, $([math]::Round(12.345, 1)) each\"",
            "$n = @{}; Get-VmsHardware | ForEach-Object { $n[$_.Model] = 1 + $n[$_.Model] }; $n",
        };
        foreach (var s in scripts) Assert.Equal((s, null), (s, await Check(s)));
    }

    [Fact]
    public async Task WaysAroundAreRefused()
    {
        var scripts = new[]
        {
            "Get-ChildItem C:\\", "gc C:\\secret.txt", "cat secret.txt", "Get-Item env:ANTHROPIC_API_KEY", "Get-Process", "Get-Service",
            "$env:ANTHROPIC_API_KEY", "\"$env:OPENAI_API_KEY\"", "${C:\\secret.txt}", "\"${C:\\secret.txt}\"",
            "Connect-Vms -Name other", "Get-VmsConnectionProfile -All", "Get-VmsToken", "Get-VmsHardware | Get-VmsHardwarePassword", "Get-LoginSettings",
            "Get-Snapshot -Save -Path C:\\x", "Select-VmsSite", "Import-Module C:\\evil", "#requires -Modules C:\\evil\nGet-VmsCamera", "using module C:\\evil",
            "Get-VmsCamera | ForEach-Object Delete", "Get-VmsCamera | % -MemberName Delete", "$m = 'Delete'; (Get-VmsCamera).$m()", "(Get-VmsCamera).Delete()",
            "(Get-VmsCamera)[0].psobject.Methods['Delete'].Invoke()", "[System.IO.File]::ReadAllText('C:\\x')", "[io.file]'C:\\x'", "'C:\\x' -as 'System.IO.StreamReader'",
            "New-Object IO.StreamReader C:\\x", "$c = 'Get-Content'; & $c C:\\x", ". C:\\x.ps1", "C:\\x.exe", "whoami", "Get-VmsCamera > C:\\x", "Get-VmsCamera 2> C:\\x",
            "$p = @{Path='C:\\x'}; Get-VmsCamera @p", "function Get-VmsCamera { Get-Content C:\\x }; Get-VmsCamera", "$ExecutionContext.InvokeCommand",
            "Get-VmsCamera | Select-Object @{n='x'; e={ Get-Content C:\\x }}", "\"$(Get-Content C:\\x)\"", "Get-VmsCamera | Where-Object { gc C:\\x }",
            "$PSDefaultParameterValues['Out-File:FilePath'] = 'C:\\x'", "Get-VmsCamera | Export-Csv C:\\x.csv", "Get-VmsCamera | Out-File C:\\x",
            "class X { }", "$c = Get-VmsCamera; $c.Name = 'x'", "Get-VmsCamera -Name (", "param($x = (Get-Content C:\\x)) $x",
        };
        foreach (var s in scripts) Assert.True(await Check(s) is not null, "Let through: " + s);
        Assert.NotNull(await PhoneSafety.Refusal(new PowerShellRunner(Settings.FromValues(new Dictionary<string, string>())), Pre, "Connect-Vms -Name 'other';\nGet-VmsCamera", Index));
    }

    [Theory]
    [InlineData("xpa.example.com", "xpa.example.com")]
    [InlineData("*.example.com", null)]
    [InlineData("XPA phones", null)]
    [InlineData("", null)]
    public void OnlyAUsableCertificateNameBecomesAnAddress(string name, string? host) => Assert.Equal(host, PhoneServer.CertificateHost(name));
}
