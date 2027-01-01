using System.Collections.Concurrent;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Extensions.FileProviders;

namespace XProtectAssistant;

/// <summary>The page for phones on the local network (PHONE_ACCESS=1). It is a second web server on a port of its own
/// that only has the view-only calls below, so the calls that change something do not exist there. Each phone signs in
/// with an XProtect account and gets an Assistant of its own: its own connection, PowerShell and figures.</summary>
public sealed class PhoneServer(Settings settings, Assistant pc, Func<string, Assistant> create, string staticDir)
{
    public static readonly Regex ProfileRe = new("^XPA-phone-[0-9a-f]{32}$");
    private const string Cookie = "xpa_phone";
    private const int MaxPhones = 10, MaxWaiting = 3, TriesPerAddress = 5, TriesPerUser = 10;
    private static readonly TimeSpan MaxIdle = TimeSpan.FromHours(1), MaxAge = TimeSpan.FromHours(12), TryWindow = TimeSpan.FromMinutes(15);

    private sealed class Phone(string profile, string user, Assistant assistant)
    {
        public string Profile => profile;
        public string User => user;
        public Assistant Assistant => assistant;
        public SemaphoreSlim Questions { get; } = new(2, 2);
        public DateTime Since { get; } = DateTime.UtcNow;
        public DateTime Used { get; set; } = DateTime.UtcNow;
    }

    private readonly ConcurrentDictionary<string, Phone> _phones = new();   // by the hash of the cookie
    private readonly Dictionary<string, List<DateTime>> _failed = new();
    private readonly object _fileLock = new();
    private int _signingIn;
    private WebApplication? _app;
    private string _certificateName = "";

    public string Error { get; private set; } = "";
    public bool Running => _app is not null;
    public bool Https => settings.PhoneCertificate.Length > 0;
    private string ProfileFile => Path.Combine(settings.UserDir, "phones.txt");

    /// <summary>For the page on this PC.</summary>
    public JsonObject State() => new()
    {
        ["on"] = settings.PhoneAccess, ["error"] = Error, ["https"] = Https, ["signed_in"] = _phones.Count,
        ["addresses"] = Running ? new JsonArray(Names().Select(a => (JsonNode)$"{(Https ? "https" : "http")}://{a}:{settings.PhonePort}").ToArray()) : new JsonArray(),
    };

    /// <summary>With HTTPS the certificate's own name comes first: phones warn about an address that is not in it.</summary>
    private IEnumerable<string> Names() => CertificateHost(_certificateName) is { } host ? Addresses().Prepend(host).Distinct() : Addresses();

    internal static string? CertificateHost(string name) =>
        name.Contains('.') && Uri.CheckHostName(name) is UriHostNameType.Dns or UriHostNameType.IPv4 && !name.Contains('*') ? name : null;

    private static List<string> Addresses()
    {
        try
        {
            return NetworkInterface.GetAllNetworkInterfaces()
                .Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
                .Select(n => n.GetIPProperties()).Where(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
                .SelectMany(p => p.UnicastAddresses).Select(a => a.Address).Where(a => a.AddressFamily == AddressFamily.InterNetwork)
                .Select(a => a.ToString()).Distinct().ToList();
        }
        catch (NetworkInformationException) { return new(); }
    }

    /// <summary>Starts the server when it is switched on. A problem is kept in Error; the page on this PC goes on.</summary>
    public async Task StartAsync()
    {
        Error = "";
        await ForgetOldProfiles();
        if (!settings.PhoneAccess) return;
        WebApplication? app = null;
        try
        {
            if (settings.PhonePort == settings.Port) throw new InvalidOperationException("phones need another port than the page on this PC.");
            // Never plain HTTP when a certificate was asked for
            var certificate = Https ? X509CertificateLoader.LoadPkcs12FromFile(settings.PhoneCertificate, settings.PhoneCertificatePassword) : null;
            if (certificate is { HasPrivateKey: false }) throw new InvalidOperationException("the certificate file has no private key.");
            _certificateName = certificate?.GetNameInfo(X509NameType.DnsName, false) ?? "";
            app = Build(certificate);
            await app.StartAsync();
            _app = app;
            _ = Task.Run(() => PruneLoop(app.Lifetime.ApplicationStopping));
            Console.WriteLine($"Phone access is on, view only: {string.Join(", ", State()["addresses"]!.AsArray().Select(a => (string)a!))}");
        }
        catch (Exception e)
        {
            Error = "Phone access could not start: " + e.Message;
            Console.WriteLine(Error);
            if (app is not null) await app.DisposeAsync();
        }
    }

    private WebApplication Build(X509Certificate2? certificate)
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions { ContentRootPath = settings.AppDir, WebRootPath = staticDir });
        builder.WebHost.ConfigureKestrel(o =>
        {
            o.Limits.MaxRequestBodySize = 1_000_000;
            o.ListenAnyIP(settings.PhonePort, l => { if (certificate is not null) l.UseHttps(certificate); });
        });
        builder.Logging.ClearProviders();
        builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.ColorBehavior = Microsoft.Extensions.Logging.Console.LoggerColorBehavior.Disabled; });
        builder.Logging.SetMinimumLevel(LogLevel.Warning);
        var app = builder.Build();

        app.Use(async (ctx, next) =>
        {
            var h = ctx.Response.Headers;
            h.XFrameOptions = "DENY"; h.XContentTypeOptions = "nosniff"; h["Referrer-Policy"] = "no-referrer";
            if (ctx.Request.Path.StartsWithSegments("/api")) h.CacheControl = "no-store";
            var origin = ctx.Request.Headers.Origin.ToString();
            if (origin.Length > 0 && !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method)
                && !(Uri.TryCreate(origin, UriKind.Absolute, out var o) && o.Authority.Equals(ctx.Request.Host.Value, StringComparison.OrdinalIgnoreCase)))
            {
                await Detail(ctx, 403, "Cross-origin requests are not allowed.");
                return;
            }
            try { await next(); }
            catch (ApiException e) when (!ctx.Response.HasStarted) { await Detail(ctx, e.Status, e.Message); }
            catch (BadReplyException e) when (!ctx.Response.HasStarted) { await Detail(ctx, 502, e.Message); }
            catch (JsonException) when (!ctx.Response.HasStarted) { await Detail(ctx, 422, "The request was not valid JSON."); }
        });

        app.MapGet("/api/status", (HttpContext ctx) =>
        {
            var phone = Find(ctx);
            var o = phone?.Assistant.Status() ?? new JsonObject();
            o["phone"] = new JsonObject { ["signed_in"] = phone is not null, ["user"] = phone?.User, ["https"] = ctx.Request.IsHttps };
            return Json(o);
        });
        app.MapPost("/api/phone/signin", async (HttpContext ctx) => { await SignIn(ctx); return Json(new JsonObject { ["signed_in"] = true }); });
        app.MapPost("/api/phone/signout", async (HttpContext ctx) =>
        {
            if (ctx.Request.Cookies[Cookie] is { } c && _phones.TryRemove(Hash(c), out var phone)) await End(phone);
            ctx.Response.Cookies.Delete(Cookie);
            return Json(new JsonObject { ["signed_in"] = false });
        });
        app.MapGet("/api/connection", (HttpContext ctx) => Json(Need(ctx).Assistant.ConnectionState()));
        app.MapGet("/api/reports", (HttpContext ctx) =>
        {
            var list = Need(ctx).Assistant.Catalog.ListJson("");
            var reports = list["reports"]!.AsArray();
            foreach (var r in reports.ToList())
                if ((bool)r!["changes"]! || Assistant.NotOnPhones.Contains((string)r["id"]!)) reports.Remove(r);
            return Json(list);
        });
        app.MapGet("/api/options/{kind}", (HttpContext ctx, string kind) =>
            OneOfTwo(Need(ctx), async p => Json(await p.Assistant.ListOptions(kind, false))));
        app.MapGet("/api/glance", (HttpContext ctx) => { var a = Need(ctx).Assistant; a.RefreshGlanceIfOld(); return Json(a.Glance()); });
        app.MapPost("/api/glance/refresh", (HttpContext ctx) => Json(Need(ctx).Assistant.StartGlanceRefresh()));
        app.MapGet("/api/dashboard", (HttpContext ctx, int? hours) =>
        {
            var a = Need(ctx).Assistant;
            a.RefreshGlanceIfOld();
            return Json(a.Dashboard(hours ?? 168));
        });
        app.MapPost("/api/chat", (Delegate)((HttpContext ctx) => OneOfTwo(Need(ctx), async p => Json(await p.Assistant.Chat(await Body(ctx.Request), ctx.RequestAborted)))));
        app.MapGet("/api/download/{fid}/{name}", (HttpContext ctx, string fid, string name) => { Need(ctx); return Download(fid, name); });
        app.MapFallback("/api/{**rest}", (HttpContext ctx) => { Need(ctx); throw new ApiException(403, "This is view only on a phone. Use XProtect Assistant on the PC."); });

        app.UseStaticFiles(new StaticFileOptions
        {
            RequestPath = "/static", FileProvider = new PhysicalFileProvider(staticDir),
            OnPrepareResponse = f => f.Context.Response.Headers.CacheControl = "no-cache",
        });
        app.MapGet("/favicon.ico", () => Results.File(Path.Combine(staticDir, "icon.ico"), "image/x-icon"));
        app.MapGet("/", (HttpContext ctx) =>
        {
            ctx.Response.Headers.CacheControl = "no-cache";
            return Results.File(Path.Combine(staticDir, "index.html"), "text/html; charset=utf-8");
        });
        return app;
    }

    internal static IResult Download(string fid, string name)
    {
        if (!PowerShellRunner.DownloadIdRe.IsMatch(fid) || !PowerShellRunner.DownloadNameRe.IsMatch(name)) throw new ApiException(404, "Not found.");
        var path = Path.Combine(PowerShellRunner.DownloadDir, fid, name);
        if (!File.Exists(path)) throw new ApiException(404, "This download has expired. Run the report again.");
        return Results.File(path, PowerShellRunner.DownloadTypes.GetValueOrDefault(Path.GetExtension(path)) ?? "application/octet-stream", name);
    }

    private static IResult Json(JsonNode node) => Results.Content(node.ToJsonString(), "application/json");

    private static async Task Detail(HttpContext ctx, int status, string detail)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json";
        await ctx.Response.WriteAsync(new JsonObject { ["detail"] = detail }.ToJsonString());
    }

    private static async Task<JsonObject> Body(HttpRequest req) =>
        await JsonNode.ParseAsync(req.Body) as JsonObject ?? throw new ApiException(422, "Expected a JSON object.");

    // ------------------------------------------------------------------ who is signed in

    private static string Hash(string token) => Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(token)));

    private static bool Expired(Phone p) => DateTime.UtcNow - p.Used > MaxIdle || DateTime.UtcNow - p.Since > MaxAge;

    private Phone? Find(HttpContext ctx)
    {
        if (ctx.Request.Cookies[Cookie] is not { Length: > 0 } c || !_phones.TryGetValue(Hash(c), out var phone) || Expired(phone)) return null;
        phone.Used = DateTime.UtcNow;
        return phone;
    }

    private Phone Need(HttpContext ctx) => Find(ctx) ?? throw new ApiException(401, "Sign in first.");

    /// <summary>Two questions at a time for each phone, because each can start a PowerShell on this PC.</summary>
    private static async Task<IResult> OneOfTwo(Phone phone, Func<Phone, Task<IResult>> run)
    {
        if (!await phone.Questions.WaitAsync(TimeSpan.FromSeconds(30))) throw new ApiException(429, "Still busy with the last questions. Try again in a moment.");
        try { return await run(phone); } finally { phone.Questions.Release(); }
    }

    private async Task SignIn(HttpContext ctx)
    {
        var req = await Body(ctx.Request);
        var user = ModelReply.Str(req["username"]).Trim();
        var password = ModelReply.Str(req["password"]);
        if (user.Length is 0 or > 200 || password.Length is 0 or > 500) throw new ApiException(400, "Enter a user name and password.");
        var basic = ModelReply.Truthy(req["basic"]);
        // Always the server this PC uses. A phone cannot point the app at another address.
        var recent = pc.LoadRecent();
        var saved = recent.FirstOrDefault(r => ModelReply.Str(r["profile"]) == pc.Conn.Profile) ?? recent.FirstOrDefault();
        var server = pc.Conn.Connected && pc.Conn.Server is { Length: > 0 } s ? s : ModelReply.Str(saved?["server"]);
        if (server.Length == 0) throw new ApiException(409, "Connect XProtect Assistant to XProtect on the PC first.");
        var address = "address " + ctx.Connection.RemoteIpAddress;
        var account = "user " + user.ToLowerInvariant();
        if (TooMany(address, TriesPerAddress) || TooMany(account, TriesPerUser)) throw new ApiException(429, "Too many failed tries. Wait 15 minutes and try again.");
        if (_phones.Count >= MaxPhones) throw new ApiException(429, "Too many phones are signed in. Sign one out first.");
        if (Interlocked.Increment(ref _signingIn) > MaxWaiting)
        {
            Interlocked.Decrement(ref _signingIn);
            throw new ApiException(429, "Others are signing in just now. Try again in a moment.");
        }
        var profile = "XPA-phone-" + Assistant.NewId();
        var assistant = create(profile);
        var phone = new Phone(profile, user, assistant);
        try
        {
            NoteProfile(profile, true);
            // Counted before the answer, so tries sent at the same time count too
            Failed(address); Failed(account);
            await assistant.Connect(new JsonObject
            {
                ["mode"] = basic ? "basic" : "credential", ["server"] = server, ["username"] = user, ["password"] = password,
                ["secure_only"] = ModelReply.Truthy(saved?["secure_only"]), ["include_child_sites"] = ModelReply.Truthy(saved?["include_child_sites"]),
            });
            lock (_failed) { _failed.Remove(address); _failed.Remove(account); }
        }
        catch (Exception)
        {
            await End(phone);
            throw;
        }
        finally { Interlocked.Decrement(ref _signingIn); }
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        _phones[Hash(token)] = phone;
        ctx.Response.Cookies.Append(Cookie, token, new CookieOptions
        {
            HttpOnly = true, SameSite = SameSiteMode.Strict, Secure = ctx.Request.IsHttps, MaxAge = MaxAge, Path = "/",
        });
        Console.WriteLine($"A phone signed in as {PowerShellRunner.Clean(user)} from {ctx.Connection.RemoteIpAddress}.");
    }

    private bool TooMany(string key, int most)
    {
        lock (_failed) return _failed.TryGetValue(key, out var l) && l.Count(t => DateTime.UtcNow - t < TryWindow) >= most;
    }

    private void Failed(string key)
    {
        lock (_failed)
        {
            if (!_failed.TryGetValue(key, out var l)) _failed[key] = l = new();
            l.Add(DateTime.UtcNow);
        }
    }

    private async Task End(Phone phone)
    {
        phone.Assistant.Conn.Connected = false;
        phone.Assistant.Ps.Dispose();
        if (await Assistant.ForgetProfiles(pc.Ps, new[] { phone.Profile })) NoteProfile(phone.Profile, false);
    }

    /// <summary>Signs every phone out, from the page on this PC or when the app closes.</summary>
    public async Task SignOutAll()
    {
        var all = new List<Phone>();
        foreach (var key in _phones.Keys) if (_phones.TryRemove(key, out var p)) all.Add(p);
        foreach (var p in all) { p.Assistant.Conn.Connected = false; p.Assistant.Ps.Dispose(); }
        if (all.Count > 0 && await Assistant.ForgetProfiles(pc.Ps, all.Select(p => p.Profile).ToList()))
            foreach (var p in all) NoteProfile(p.Profile, false);
    }

    /// <summary>After a change in the settings. Signs every phone out.</summary>
    public async Task RestartAsync()
    {
        await StopAsync();
        await StartAsync();
    }

    public async Task StopAsync()
    {
        if (_app is null) return;
        using var soon = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        try { await _app.StopAsync(soon.Token); } catch (Exception) { }
        try { await SignOutAll(); } catch (Exception) { }
        await _app.DisposeAsync();
        _app = null;
    }

    private async Task PruneLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromMinutes(1), ct); } catch (OperationCanceledException) { return; }
            try
            {
                foreach (var kv in _phones.Where(kv => Expired(kv.Value)).ToList())
                    if (_phones.TryRemove(kv.Key, out var p)) await End(p);
                lock (_failed)
                    foreach (var key in _failed.Where(f => f.Value.All(t => DateTime.UtcNow - t >= TryWindow)).Select(f => f.Key).ToList()) _failed.Remove(key);
            }
            catch (Exception) { }
        }
    }

    // ------------------------------------------------------------------ saved connections to clean up
    // MilestonePSTools saves each connection on this PC (passwords encrypted for the Windows account). phones.txt lists
    // the ones made for phones, so they are also removed after the app was stopped without warning.

    private void NoteProfile(string profile, bool add)
    {
        lock (_fileLock)
        {
            var names = OldProfiles().Where(p => p != profile).ToList();
            if (add) names.Add(profile);
            if (names.Count > 0) File.WriteAllLines(ProfileFile, names);
            else File.Delete(ProfileFile);
        }
    }

    private List<string> OldProfiles()
    {
        try { return File.ReadAllLines(ProfileFile).Where(l => ProfileRe.IsMatch(l)).ToList(); } catch (IOException) { return new(); }
    }

    private async Task ForgetOldProfiles()
    {
        try
        {
            var old = OldProfiles();
            if (old.Count > 0 && await Assistant.ForgetProfiles(pc.Ps, old)) File.Delete(ProfileFile);
        }
        catch (Exception e) { Console.WriteLine("Could not remove old phone connections: " + e.Message); }
    }
}
