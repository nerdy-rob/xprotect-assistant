using System.Diagnostics;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using Microsoft.Extensions.FileProviders;
using XProtectAssistant;

var startDir = Environment.CurrentDirectory;   // for a file name given on the command line
// Always work from the install folder, whatever folder the app was started from (for example an administrator
// PowerShell in C:\Windows\System32), so Windows never picks up other copies of the app's DLLs from there.
try { Environment.CurrentDirectory = AppContext.BaseDirectory; } catch (Exception) { }
var settings = Settings.Load();
var noBrowser = args.Contains("--no-browser");
var commandLine = args.Contains("--version") || args.Contains("--selftest") || args.Contains("--settings") || args.Contains("--prompts") || args.Contains("--speedtest") || args.Contains("--install-model") || args.Contains("--choose");
// The app has no console window: command-line options print to the console that started them, and the running
// app writes its output to a log file (tray icon > Open log).
if (commandLine) Tray.AttachParentConsole(); else if (!args.Contains("--console")) Tray.LogToFile(settings);
if (args.Contains("--version")) { Console.WriteLine(Settings.Version); return 0; }

// First run: a settings file the user can open from the page or the Start menu folder.
if (!File.Exists(settings.UserEnvPath))
{
    try { File.WriteAllText(settings.UserEnvPath, Settings.DefaultEnv + Environment.NewLine); } catch (Exception) { }
    settings = Settings.Load();
}
if (args.Contains("--settings"))
{
    Process.Start(new ProcessStartInfo("notepad.exe", $"\"{settings.UserEnvPath}\"") { UseShellExecute = false });
    return 0;
}

// --prompts in.jsonl out.jsonl: add the full prompt text the built-in model would get for each "question" (used to build
// the fine-tuning data in training/, so the model is trained on the same prompt it sees in the app).
if (args.Length >= 3 && args[0] == "--prompts")
{
    var promptIndex = CommandIndex.Load(Path.Combine(AppContext.BaseDirectory, "data"));
    const string trainingPreamble = "Import-Module MilestonePSTools; Connect-Vms -Name 'XProtectAssistant-vms' -AcceptEula | Out-Null;";
    var lines = new List<string>();
    foreach (var line in File.ReadLines(args[1]).Where(l => l.Trim().Length > 0))
    {
        var row = JsonNode.Parse(line)!.AsObject();
        var question = (string)row["question"]!;
        var system = promptIndex.BuildSystemPrompt(question, null, trainingPreamble, compact: true);
        row["prompt"] = LocalLlm.BuildPrompt(new[] { new ChatMessage("user", question) }, system);
        lines.Add(row.ToJsonString());
    }
    File.WriteAllLines(args[2], lines);
    Console.WriteLine($"Wrote {lines.Count} prompts to {args[2]}");
    return 0;
}

// --install-model [zip]: put the built-in model on this PC, by download or from a zip fetched elsewhere (used by the
// PowerShell module). Does nothing if it is already there.
if (args.Length >= 1 && args[0] == "--install-model")
{
    var fromZip = args.Length >= 2 ? Path.GetFullPath(args[1], startDir) : null;
    if (settings.Provider != "local" && fromZip is null)
    {
        Console.WriteLine($"The settings file uses {settings.Provider}, so the built-in model is not needed.");
        return 0;
    }
    using var store = new ModelStore(settings);
    if (await store.AdoptAsync()) Console.WriteLine("Kept the AI model from the version that was installed before.");
    if (store.UpToDate) { Console.WriteLine($"The AI model is ready in {store.ModelPath}"); return 0; }
    if (fromZip is not null && !File.Exists(fromZip)) { Console.WriteLine($"{fromZip} was not found."); return 1; }
    Console.WriteLine(fromZip is null ? $"Downloading the AI model ({store.DownloadSize / 1e9:0.0} GB, once) from {store.Url}" : $"Installing the AI model from {fromZip}");
    store.Start(fromZip);
    var work = store.Wait();
    var shown = "";
    while (await Task.WhenAny(work, Task.Delay(500)) != work)
    {
        var p = store.Status();
        var total = (long)p["total"]!;
        if (total <= 0) continue;
        var text = $"  {((string)p["state"]! == "checking" ? "checking and unpacking" : "downloaded")} {(long)p["done"]! * 10 / total * 10}%";
        if (text != shown) Console.WriteLine(shown = text);
    }
    if ((string)store.Status()["error"]! is { Length: > 0 } problem) { Console.WriteLine("The AI model was not installed: " + problem); return 1; }
    store.RemoveOld();
    Console.WriteLine($"The AI model is ready in {store.ModelPath}");
    return 0;
}

// --selftest "question": ask the configured AI once, without XProtect, and print its reply (used by the build).
if (args.Length >= 2 && args[0] == "--selftest")
{
    using var testHttp = new HttpClient { Timeout = TimeSpan.FromMinutes(10) };
    var testLlm = LlmFactory.Create(settings, testHttp);
    var testIndex = CommandIndex.Load(Path.Combine(AppContext.BaseDirectory, "data"));
    var testPs = new PowerShellRunner(settings);
    var tester = new Assistant(settings, testIndex, ReportCatalog.Load(Path.Combine(AppContext.BaseDirectory, "data")), testPs, testLlm);
    Console.WriteLine($"AI: {testLlm.Name} {testLlm.ModelLabel}, configured: {testLlm.Configured}");
    var sw = Stopwatch.StartNew();
    var system = testIndex.BuildSystemPrompt(args[1], null, tester.Preamble(), settings.CompactPrompt);
    var reply = await testLlm.AskAsync(new[] { new ChatMessage("user", args[1]) }, system);
    var code = tester.EnsurePreamble(ModelReply.Script(reply));
    Console.WriteLine($"Model: {testLlm.ModelLabel}. Reply in {sw.Elapsed.TotalSeconds:0} s:");
    Console.WriteLine(reply.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
    Console.WriteLine("Needs approval: " + string.Join(", ", Safety.ClassifyScript(code, testIndex)));
    Console.WriteLine("Unknown commands: " + string.Join(", ", Safety.FindUnknownCommands(code, testIndex)));
    return code.Length > 0 ? 0 : 2;
}

// --choose questions.jsonl: which report opens for each "question", without XProtect: by the word rules, or else by a
// model that was trained to choose. With "answer": {"report": ...} in the file it also counts how many are right.
if (args.Length >= 2 && args[0] == "--choose")
{
    using var chooseHttp = new HttpClient();
    if (LlmFactory.Create(settings, chooseHttp) is not LocalLlm { Configured: true, ChoosesReports: true } chooser)
    {
        Console.WriteLine("The model in use was not trained to choose a report.");
        return 1;
    }
    var catalog = ReportCatalog.Load(Path.Combine(AppContext.BaseDirectory, "data"));
    int asked = 0, right = 0, byRule = 0;
    var seconds = new List<double>();
    foreach (var line in File.ReadLines(Path.GetFullPath(args[1], startDir)).Where(l => l.Trim().Length > 0))
    {
        var row = JsonNode.Parse(line)!;
        var question = (string)row["question"]!;
        var want = (string?)row["answer"]?["report"];
        var got = ReportCatalog.MatchReport(question);
        var how = "word rule";
        if (got is null)
        {
            var sw = Stopwatch.StartNew();
            got = await chooser.ChooseReportAsync(question, catalog);
            seconds.Add(sw.Elapsed.TotalSeconds);
            how = "model";
        }
        else byRule++;
        asked++;
        if (want is null || want == (got ?? "none")) right++;
        if (want is null || want != (got ?? "none")) Console.WriteLine($"{question} -> {got ?? "none"} ({how}){(want is null ? "" : $", wanted {want}")}");
    }
    Console.WriteLine($"{chooser.ModelLabel}: {right} of {asked} right, {byRule} by word rules. " +
                      (seconds.Count == 0 ? "" : $"First answer {seconds[0]:0.0} s with loading, then {seconds.Skip(1).DefaultIfEmpty(0).Average():0.0} s on average."));
    return 0;
}

// --speedtest [report ...]: time built-in read-only reports with a new PowerShell and with one that stays open.
if (args.Length >= 1 && args[0] == "--speedtest")
{
    using var speedHttp = new HttpClient();
    using var speedPs = new PowerShellRunner(settings);
    var speedData = Path.Combine(AppContext.BaseDirectory, "data");
    return await SpeedTest.Run(new Assistant(settings, CommandIndex.Load(speedData), ReportCatalog.Load(speedData), speedPs,
                                             LlmFactory.Create(settings, speedHttp)), args.Skip(1).ToList());
}

var url = settings.AppUrl();
if (PortInUse(settings.Host is "0.0.0.0" or "::" ? "127.0.0.1" : settings.Host, settings.Port))
{
    var running = await RunningVersion(url);
    // An older version can still be running after an update: stop it and take over.
    if (running is not null && running != Settings.Version && StopOtherCopies())
    {
        Console.WriteLine($"Stopped version {running}, which was still running.");
        running = null;
    }
    else if (running is null)
    {
        Tray.ShowError($"Another program is using port {settings.Port}, so XProtect Assistant cannot start.\n\n" +
                       $"Close that program, or open the settings (Start menu > XProtect Assistant settings) and change PORT.");
        return 1;
    }
    if (running is not null)
    {
        // Already running (for example started from the Start menu twice): just open the page.
        Console.WriteLine($"XProtect Assistant is already running at {url}.");
        if (!noBrowser) OpenBrowser(url);
        return 0;
    }
}

var appDir = AppContext.BaseDirectory;
var staticDir = Path.Combine(appDir, "static");
var dataDirs = new[] { Path.Combine(settings.UserDir, "data"), Path.Combine(appDir, "data") };

var builder = WebApplication.CreateBuilder(new WebApplicationOptions { Args = args, ContentRootPath = appDir, WebRootPath = staticDir });
builder.WebHost.UseUrls($"http://{settings.Host}:{settings.Port}");
builder.Logging.ClearProviders();
builder.Logging.AddSimpleConsole(o => { o.SingleLine = true; o.ColorBehavior = Microsoft.Extensions.Logging.Console.LoggerColorBehavior.Disabled; });
builder.Logging.SetMinimumLevel(LogLevel.Warning);

var http = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
var models = new ModelStore(settings);
var llm = LlmFactory.Create(settings, http, models);
var assistant = new Assistant(settings, CommandIndex.Load(dataDirs), ReportCatalog.Load(Path.Combine(appDir, "data")),
                              new PowerShellRunner(settings), llm);
builder.Services.AddSingleton(assistant);
var schedules = new ScheduleStore(assistant);
var email = new EmailSender(settings, http);
schedules.Email = email;

var app = builder.Build();
var stopping = app.Lifetime.ApplicationStopping;

// Only requests addressed to this PC (blocks DNS rebinding) and no cross-site posts; errors as {"detail": ...}.
app.Use(async (ctx, next) =>
{
    var host = ctx.Request.Host.Host.ToLowerInvariant();
    if (host is not ("127.0.0.1" or "localhost" or "[::1]" or "::1"))
    {
        await Detail(ctx, 403, "Local access only.");
        return;
    }
    var origin = ctx.Request.Headers.Origin.ToString();
    if (origin.Length > 0 && !HttpMethods.IsGet(ctx.Request.Method) && !HttpMethods.IsHead(ctx.Request.Method) && !HttpMethods.IsOptions(ctx.Request.Method))
    {
        var oh = Uri.TryCreate(origin, UriKind.Absolute, out var ou) ? ou.Host.Trim('[', ']').ToLowerInvariant() : "";
        if (oh is not ("127.0.0.1" or "localhost" or "::1"))
        {
            await Detail(ctx, 403, "Cross-origin requests are not allowed.");
            return;
        }
    }
    try { await next(); }
    catch (ApiException e) when (!ctx.Response.HasStarted) { await Detail(ctx, e.Status, e.Message); }
    catch (BadReplyException e) when (!ctx.Response.HasStarted) { await Detail(ctx, 502, e.Message); }
    catch (System.Text.Json.JsonException) when (!ctx.Response.HasStarted) { await Detail(ctx, 422, "The request was not valid JSON."); }
});

static async Task Detail(HttpContext ctx, int status, string detail)
{
    ctx.Response.StatusCode = status;
    ctx.Response.ContentType = "application/json";
    await ctx.Response.WriteAsync(new JsonObject { ["detail"] = detail }.ToJsonString());
}

static async Task<JsonObject> Body(HttpRequest req) =>
    await JsonNode.ParseAsync(req.Body) as JsonObject ?? throw new ApiException(422, "Expected a JSON object.");

static IResult Json(JsonNode node) => Results.Content(node.ToJsonString(), "application/json");

app.MapGet("/api/status", () => Json(assistant.Status()));
app.MapGet("/api/undo", () => Json(assistant.ListUndo()));
app.MapPost("/api/undo/{uid}/{what}", async (string uid, string what) => Json(await assistant.ChangeUndo(uid, what)));
app.MapGet("/api/reports", () => Json(assistant.Catalog.ListJson(settings.AppUrl())));
app.MapGet("/api/options/{kind}", async (string kind, bool? refresh) => Json(await assistant.ListOptions(kind, refresh ?? false)));
app.MapGet("/api/glance", () => Json(assistant.Glance()));
app.MapPost("/api/glance/refresh", () => Json(assistant.StartGlanceRefresh()));
app.MapGet("/api/dashboard", (int? hours) => Json(assistant.Dashboard(hours ?? 168)));
app.MapPost("/api/dashboard/retention", () => Json(assistant.StartRetentionRefresh()));
app.MapPost("/api/chat", async (HttpRequest req) => Json(await assistant.Chat(await Body(req), req.HttpContext.RequestAborted)));
app.MapPost("/api/execute", async (HttpRequest req) =>
    Json(await assistant.Execute(ModelReply.Str((await Body(req))["approval_id"]))));
app.MapGet("/api/connection", () => Json(assistant.ConnectionState()));
app.MapPost("/api/connect", async (HttpRequest req) => Json(await assistant.Connect(await Body(req))));
app.MapGet("/api/download/{fid}/{name}", (string fid, string name) =>
{
    if (!PowerShellRunner.DownloadIdRe.IsMatch(fid) || !PowerShellRunner.DownloadNameRe.IsMatch(name))
        throw new ApiException(404, "Not found.");
    var path = Path.Combine(PowerShellRunner.DownloadDir, fid, name);
    if (!File.Exists(path)) throw new ApiException(404, "This download has expired. Run the report again.");
    var type = PowerShellRunner.DownloadTypes.GetValueOrDefault(Path.GetExtension(path)) ?? "application/octet-stream";
    return Results.File(path, type, name);
});
// The built-in model: its state, download it, stop, or install it from a zip chosen on this PC.
app.MapGet("/api/model", () => Json(models.Status()));
app.MapPost("/api/model/download", () => { models.Start(); return Json(models.Status()); });
app.MapPost("/api/model/cancel", () => { models.Cancel(); return Json(models.Status()); });
app.MapPost("/api/model/file", async () =>
{
    if (await Tray.BrowseFile("Choose the XProtect Assistant model file", "Model file (*.zip)|*.zip") is { } zip) models.Start(zip);
    return Json(models.Status());
});
app.MapGet("/api/schedules", () => Json(schedules.List()));
app.MapPost("/api/schedules", async (HttpRequest req) => Json(schedules.Create(await Body(req))));
app.MapPost("/api/schedules/{id}/{what}", async (string id, string what) => Json(await schedules.Change(id, what)));
// Email for scheduled reports (Brevo). The key is write-only: it is never sent back to the page.
app.MapGet("/api/email", () => Json(email.Status()));
app.MapPost("/api/email", async (HttpRequest req) => Json(email.Save(await Body(req))));
app.MapPost("/api/email/test", async (HttpRequest req) =>
{
    var to = EmailSender.ParseAddresses(ModelReply.Str((await Body(req))["to"]));
    if (to.Count == 0) throw new ApiException(400, "Enter an address to send the test to.");
    var id = await email.SendAsync(to, "XProtect Assistant test email",
        "<p style=\"font-family:Segoe UI,Arial,sans-serif\">This is a test from XProtect Assistant. Scheduled reports can now be emailed from this PC.</p>",
        Array.Empty<string>(), req.HttpContext.RequestAborted);
    return Json(new JsonObject { ["sent"] = true, ["to"] = string.Join(", ", to), ["message_id"] = id });
});
app.MapPost("/api/schedules/browse", async (HttpRequest req) =>
{
    var start = ModelReply.Str((await Body(req))["folder"]);
    var picked = await Tray.BrowseFolder(start.Length > 0 ? start : ScheduleStore.DefaultFolder());
    return Json(new JsonObject { ["folder"] = picked });
});
app.MapPost("/api/startup", async (HttpRequest req) =>
{
    var on = ModelReply.Truthy((await Body(req))["enabled"]);
    try { Tray.StartsWithWindows = on; } catch (Exception e) { throw new ApiException(500, "Could not change Start with Windows: " + e.Message); }
    return Json(new JsonObject { ["start_with_windows"] = on });
});
// The browser may keep the page and its files, but asks each time whether they changed, so an updated app never
// shows a new page with old scripts.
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

stopping.Register(assistant.Ps.Dispose);   // closes the PowerShell kept open for reports
_ = Task.Run(() => assistant.UndoLoop(stopping));
_ = Task.Run(() => assistant.GlanceLoop(stopping));
_ = Task.Run(() => assistant.RetentionLoop(stopping));
_ = Task.Run(() => schedules.Loop(stopping));
if (llm is LocalLlm local)
{
    models.Installed = async () => { await local.ReloadAsync(); models.RemoveOld(); };
    _ = Task.Run(async () =>
    {
        await models.AdoptAsync(stopping);
        if (local.Configured) await local.WarmUpAsync();
        models.RemoveOld();
    });
}

Console.WriteLine($"XProtect Assistant {Settings.Version} running at {url}  (tray icon > Quit to stop)");
Console.WriteLine($"AI: {llm.Name} {llm.ModelLabel}. Settings: {settings.UserEnvPath}");
if (!llm.Configured) Console.WriteLine($"Warning: {llm.Name} is not set up. Quick reports still work. Edit {settings.UserEnvPath}.");
app.Lifetime.ApplicationStarted.Register(() =>
{
    Tray.RefreshStartupEntry();
    Tray.Run(settings, url, Path.Combine(staticDir, "icon.ico"), () => app.Lifetime.StopApplication(),
             () => assistant.Conn.Connected ? $"connected to {assistant.Conn.Name}" : "not connected");
    if (!noBrowser) OpenBrowser(url);
});
try
{
    await app.RunAsync();
}
catch (Exception e)
{
    Console.WriteLine("Stopped: " + e);
    Tray.ShowError($"XProtect Assistant stopped: {e.Message}\n\nDetails are in {Tray.LogPath(settings)}");
    return 1;
}
Console.WriteLine("Stopped.");
return 0;

// Stops other copies started from this same install folder. False if there are none or one could not be stopped.
static bool StopOtherCopies()
{
    var stopped = false;
    foreach (var p in Process.GetProcessesByName("XProtectAssistant"))
        using (p)
        {
            try
            {
                if (p.Id == Environment.ProcessId || !string.Equals(p.MainModule?.FileName, Environment.ProcessPath, StringComparison.OrdinalIgnoreCase)) continue;
                p.Kill();
                if (!p.WaitForExit(10_000)) return false;
                stopped = true;
            }
            catch (Exception e) { Console.WriteLine("Could not stop the running copy: " + e.Message); return false; }
        }
    return stopped;
}

/// The version of XProtect Assistant that answers at this address, or null when it is another program.
static async Task<string?> RunningVersion(string url)
{
    try
    {
        using var c = new HttpClient { Timeout = TimeSpan.FromSeconds(3) };
        var j = System.Text.Json.Nodes.JsonNode.Parse(await c.GetStringAsync(url + "/api/status"));
        return (string?)j?["version"];
    }
    catch (Exception) { return null; }
}

static bool PortInUse(string host, int port)
{
    try
    {
        using var c = new TcpClient();
        return c.ConnectAsync(host, port).Wait(300) && c.Connected;
    }
    catch (Exception) { return false; }
}

static void OpenBrowser(string url)
{
    try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch (Exception) { }
}
