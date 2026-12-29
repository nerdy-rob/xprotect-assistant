using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

/// <summary>When a schedule runs: every day, on weekdays, once a week, once a month, or every few hours.</summary>
public sealed record Frequency(string Kind, string Time, int Day = 0, int Every = 0)
{
    public static readonly string[] Kinds = { "daily", "weekdays", "weekly", "monthly", "hourly" };
    public static readonly int[] HourSteps = { 1, 2, 3, 4, 6, 8, 12 };
    private static readonly string[] DayNames = CultureInfo.InvariantCulture.DateTimeFormat.DayNames;

    public TimeSpan TimeOfDay => TimeSpan.ParseExact(Time, "hh\\:mm", CultureInfo.InvariantCulture);

    /// <summary>Checks the values; returns a message for the page, or null when they are fine.</summary>
    public string? Problem()
    {
        if (!Kinds.Contains(Kind)) return "Choose how often the report runs.";
        if (!TimeSpan.TryParseExact(Time ?? "", "hh\\:mm", CultureInfo.InvariantCulture, out var t) || t >= TimeSpan.FromDays(1))
            return "Choose a time such as 07:30.";
        if (Kind == "weekly" && (Day < 0 || Day > 6)) return "Choose a day of the week.";
        if (Kind == "monthly" && (Day < 1 || Day > 28)) return "Choose a day of the month from 1 to 28.";
        if (Kind == "hourly" && !HourSteps.Contains(Every)) return "Choose how many hours between runs.";
        return null;
    }

    /// <summary>The first run time strictly after the given local time.</summary>
    public DateTime NextAfter(DateTime after)
    {
        var tod = TimeOfDay;
        if (Kind == "hourly")
        {
            var anchor = after.Date + tod;
            while (anchor > after) anchor = anchor.AddHours(-Every);
            while (anchor <= after) anchor = anchor.AddHours(Every);
            return anchor;
        }
        for (var d = after.Date; d < after.Date.AddDays(400); d = d.AddDays(1))
        {
            var at = d + tod;
            if (at <= after) continue;
            var ok = Kind switch
            {
                "daily" => true,
                "weekdays" => d.DayOfWeek is not (DayOfWeek.Saturday or DayOfWeek.Sunday),
                "weekly" => (int)d.DayOfWeek == Day,
                "monthly" => d.Day == Day,
                _ => false,
            };
            if (ok) return at;
        }
        throw new InvalidOperationException("No next run time.");
    }

    public string Describe() => Kind switch
    {
        "daily" => $"Every day at {Time}",
        "weekdays" => $"Weekdays at {Time}",
        "weekly" => $"Every {DayNames[Day]} at {Time}",
        "monthly" => $"On day {Day} of every month at {Time}",
        "hourly" => Every == 1 ? $"Every hour (from {Time})" : $"Every {Every} hours (from {Time})",
        _ => Kind,
    };

    public JsonObject ToJson() => new() { ["kind"] = Kind, ["time"] = Time, ["day"] = Day, ["every"] = Every };

    public static Frequency FromJson(JsonNode? n) => new(
        ModelReply.Str(n?["kind"]), ModelReply.Str(n?["time"]),
        n?["day"] is JsonValue d && d.TryGetValue<int>(out var di) ? di : int.TryParse(ModelReply.Str(n?["day"]), out var ds) ? ds : 0,
        n?["every"] is JsonValue e && e.TryGetValue<int>(out var ei) ? ei : int.TryParse(ModelReply.Str(n?["every"]), out var es) ? es : 0);
}

public sealed class Schedule
{
    public string Id { get; set; } = "";
    public string Report { get; set; } = "";
    public Dictionary<string, string> Params { get; set; } = new();
    public List<string> Shown { get; set; } = new();
    public string Folder { get; set; } = "";
    /// <summary>Addresses that get each run by email (empty: no email).</summary>
    public List<string> EmailTo { get; set; } = new();
    public Frequency Frequency { get; set; } = new("daily", "07:00");
    public bool Enabled { get; set; } = true;
    public string Profile { get; set; } = "";
    public string Server { get; set; } = "";
    public double Created { get; set; }
    public double NextRun { get; set; }
    public double? LastRun { get; set; }
    public bool? LastOk { get; set; }
    public string LastMessage { get; set; } = "";
    public string LastFolder { get; set; } = "";
    public bool Running { get; set; }

    public JsonObject ToJson(ReportCatalog cat)
    {
        var o = new JsonObject
        {
            ["id"] = Id, ["report"] = Report, ["report_label"] = cat.Reports.TryGetValue(Report, out var r) ? r.Label : Report,
            ["params"] = new JsonObject(Params.Select(kv => KeyValuePair.Create(kv.Key, (JsonNode?)kv.Value))),
            ["shown"] = new JsonArray(Shown.Select(s => (JsonNode)s).ToArray()),
            ["folder"] = Folder, ["frequency"] = Frequency.ToJson(), ["when"] = Frequency.Describe(),
            ["email_to"] = new JsonArray(EmailTo.Select(a => (JsonNode)a).ToArray()),
            ["enabled"] = Enabled, ["profile"] = Profile, ["server"] = Server, ["created"] = Created,
            ["next_run"] = Enabled ? NextRun : null, ["last_run"] = LastRun, ["last_ok"] = LastOk,
            ["last_message"] = LastMessage, ["last_folder"] = LastFolder, ["running"] = Running,
        };
        return o;
    }

    public static Schedule FromJson(JsonObject o) => new()
    {
        Id = ModelReply.Str(o["id"]), Report = ModelReply.Str(o["report"]),
        Params = (o["params"] as JsonObject)?.ToDictionary(kv => kv.Key, kv => ModelReply.Str(kv.Value)) ?? new(),
        Shown = (o["shown"] as JsonArray)?.Select(ModelReply.Str).ToList() ?? new(),
        Folder = ModelReply.Str(o["folder"]), Frequency = Frequency.FromJson(o["frequency"]),
        EmailTo = (o["email_to"] as JsonArray)?.Select(ModelReply.Str).Where(a => a.Length > 0).ToList() ?? new(),
        Enabled = o["enabled"] is null || ModelReply.Truthy(o["enabled"]),
        Profile = ModelReply.Str(o["profile"]), Server = ModelReply.Str(o["server"]),
        Created = (double?)o["created"] ?? 0, NextRun = (double?)o["next_run"] ?? 0,
        LastRun = (double?)o["last_run"], LastOk = o["last_ok"] is null ? null : ModelReply.Truthy(o["last_ok"]),
        LastMessage = ModelReply.Str(o["last_message"]), LastFolder = ModelReply.Str(o["last_folder"]),
    };
}

/// <summary>Scheduled reports. The app runs them itself while it is running (it lives in the tray; "Start with
/// Windows" keeps it running). A run that fell due while the app was closed happens when it next starts. Each run
/// writes a folder with report.html (open it, or print it to PDF), output.txt and the report's CSV or zip files.</summary>
public sealed class ScheduleStore(Assistant assistant)
{
    /// <summary>Sends runs by email for schedules that have addresses (set at startup).</summary>
    public EmailSender? Email { get; set; }
    private readonly object _lock = new();
    private List<Schedule> _items = new();
    private string FilePath => Path.Combine(assistant.Settings.UserDir, "schedules.json");
    private static readonly Regex ProfileRe = new(@"^[A-Za-z0-9 _.\-]{1,64}$");

    public static string DefaultFolder() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "XProtect Assistant", "Reports");

    public void Load()
    {
        try
        {
            if (JsonNode.Parse(File.ReadAllText(FilePath))?["schedules"] is JsonArray a)
                lock (_lock) _items = a.OfType<JsonObject>().Select(Schedule.FromJson)
                    .Where(s => s.Id.Length > 0 && assistant.Catalog.Reports.ContainsKey(s.Report)).ToList();
        }
        catch (Exception) { }
    }

    private void Save()
    {
        try
        {
            JsonArray arr;
            lock (_lock) arr = new JsonArray(_items.Select(s => (JsonNode)StoreJson(s)).ToArray());
            var tmp = FilePath + ".tmp";
            File.WriteAllText(tmp, new JsonObject { ["schedules"] = arr }.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, FilePath, true);
        }
        catch (Exception e) { Console.WriteLine("[schedules] could not save: " + e.Message); }
    }

    private JsonObject StoreJson(Schedule s)
    {
        var o = s.ToJson(assistant.Catalog);
        o["next_run"] = s.NextRun;   // keep it even when paused
        o.Remove("running"); o.Remove("when"); o.Remove("report_label");
        return o;
    }

    public JsonObject List() => new()
    {
        ["schedules"] = new JsonArray(Snapshot().OrderBy(s => s.Created).Select(s => (JsonNode)s.ToJson(assistant.Catalog)).ToArray()),
        ["default_folder"] = DefaultFolder(),
        ["start_with_windows"] = SafeStartup(),
        ["now"] = Assistant.Now(),
    };

    private static bool SafeStartup() { try { return Tray.StartsWithWindows; } catch (Exception) { return false; } }

    private List<Schedule> Snapshot() { lock (_lock) return _items.ToList(); }

    private Schedule Find(string id) =>
        Snapshot().FirstOrDefault(s => s.Id == id) ?? throw new ApiException(404, "That schedule no longer exists.");

    /// <summary>A usable output folder: a full local or network path. Created and test-written now, so a typo shows
    /// up in the wizard rather than at 3 a.m.</summary>
    public static string CheckFolder(string raw)
    {
        var folder = (raw ?? "").Trim().Trim('"');
        if (folder.Length == 0) throw new ApiException(400, "Choose a folder to save the reports in.");
        if (folder.Length > 200 || folder.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || folder.Contains('*') || folder.Contains('?'))
            throw new ApiException(400, "That folder name is not valid.");
        if (!(Regex.IsMatch(folder, @"^[A-Za-z]:\\") || folder.StartsWith(@"\\", StringComparison.Ordinal)))
            throw new ApiException(400, @"Use a full path, such as C:\Reports or \\server\share\Reports.");
        try
        {
            folder = Path.GetFullPath(folder);
            Directory.CreateDirectory(folder);
            var probe = Path.Combine(folder, ".xpa-write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            throw new ApiException(400, $"Reports cannot be saved in that folder: {e.Message}");
        }
        return folder;
    }

    public JsonObject Create(JsonObject req)
    {
        if (!assistant.Conn.Connected || string.IsNullOrEmpty(assistant.Conn.Profile) || !ProfileRe.IsMatch(assistant.Conn.Profile))
            throw new ApiException(409, "Connect to the XProtect server first: schedules use its saved connection.");
        var reportId = ModelReply.Str(req["report"]);
        if (!assistant.Catalog.Reports.TryGetValue(reportId, out var rep)) throw new ApiException(400, "Choose a report.");
        if (rep.Changes) throw new ApiException(400, "Only read-only reports can be scheduled; actions that change XProtect cannot.");
        var raw = (req["params"] as JsonObject)?.ToDictionary(kv => kv.Key, kv => ModelReply.Str(kv.Value)) ?? new();
        var (_, shown) = assistant.Catalog.ReportInputs(reportId, raw, assistant.Settings.AppUrl());   // validates the inputs
        var freq = Frequency.FromJson(req["frequency"]);
        if (freq.Problem() is { } problem) throw new ApiException(400, problem);
        var folder = CheckFolder(ModelReply.Str(req["folder"]));
        var emailTo = EmailSender.ParseAddresses(ModelReply.Str(req["email_to"]));
        if (emailTo.Count > 0 && Email is not { Configured: true })
            throw new ApiException(400, "To email this report, set up email first (Email settings: a Brevo API key and a sender address).");
        var s = new Schedule
        {
            Id = Assistant.NewId(), Report = reportId,
            Params = raw.Where(kv => kv.Value.Length > 0).ToDictionary(kv => kv.Key, kv => kv.Value),
            Shown = shown, Folder = folder, EmailTo = emailTo, Frequency = freq, Enabled = true,
            Profile = assistant.Conn.Profile!, Server = assistant.Conn.Name ?? assistant.Conn.Server ?? assistant.Conn.Profile!,
            Created = Assistant.Now(), NextRun = ToEpoch(freq.NextAfter(DateTime.Now)),
        };
        lock (_lock) _items.Add(s);
        Save();
        Console.WriteLine($"[schedules] added '{rep.Label}' ({freq.Describe()}) saving to {folder}");
        if (req["start_with_windows"] is JsonValue sw && sw.TryGetValue<bool>(out var on) && on)
            try { Tray.StartsWithWindows = true; } catch (Exception) { }
        return s.ToJson(assistant.Catalog);
    }

    public async Task<JsonObject> Change(string id, string what)
    {
        var s = Find(id);
        switch (what)
        {
            case "delete":
                lock (_lock) _items.RemoveAll(x => x.Id == id);
                Save();
                return new JsonObject { ["deleted"] = true };
            case "pause":
                s.Enabled = false; Save(); break;
            case "resume":
                s.Enabled = true; s.NextRun = ToEpoch(s.Frequency.NextAfter(DateTime.Now)); Save(); break;
            case "run":
                if (s.Running) throw new ApiException(409, "This report is already running.");
                await RunOne(s, manual: true);
                break;
            default:
                throw new ApiException(404, "Not found.");
        }
        return s.ToJson(assistant.Catalog);
    }

    public static double ToEpoch(DateTime local) => new DateTimeOffset(local).ToUnixTimeMilliseconds() / 1000.0;
    public static DateTime FromEpoch(double ts) => DateTimeOffset.FromUnixTimeMilliseconds((long)(ts * 1000)).LocalDateTime;

    public async Task Loop(CancellationToken ct)
    {
        Load();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                foreach (var s in Snapshot().Where(s => s.Enabled && !s.Running && s.NextRun <= Assistant.Now()))
                {
                    if (ct.IsCancellationRequested) break;
                    await RunOne(s, manual: false);
                }
            }
            catch (Exception e) { Console.WriteLine("[schedules] " + e.Message); }
            try { await Task.Delay(TimeSpan.FromSeconds(30), ct); } catch (OperationCanceledException) { return; }
        }
    }

    private static readonly Regex BadNameChars = new($"[{Regex.Escape(new string(Path.GetInvalidFileNameChars()))}]");

    private async Task RunOne(Schedule s, bool manual)
    {
        var rep = assistant.Catalog.Reports[s.Report];
        s.Running = true;
        var started = DateTime.Now;
        try
        {
            Console.WriteLine($"[schedules] running '{rep.Label}'{(manual ? " (run now)" : "")}");
            var (line, shown) = assistant.Catalog.ReportInputs(s.Report, s.Params, assistant.Settings.AppUrl());
            var preamble = $"Import-Module MilestonePSTools; Connect-Vms -Name '{s.Profile}' -AcceptEula | Out-Null;";
            var code = preamble + "\n" + line + "\n" + assistant.Catalog.CommonPs.Trim() + "\n" + rep.Script.Trim();
            var timeout = Math.Max(assistant.Settings.ScriptTimeout, rep.Timeout);
            var result = rep.Changes ? await assistant.Ps.RunAsync(code, timeout: timeout) : await assistant.Ps.RunReusedAsync(code, timeout);
            result.Stdout = Assistant.StripModuleWarnings(result.Stdout);
            var ok = result.ExitCode == 0 && !result.TimedOut;
            var dir = WriteRun(s, rep, shown, result, started, ok);
            s.LastOk = ok;
            s.LastFolder = dir;
            s.LastMessage = ok ? $"Saved to {dir}" : "Finished with errors: " + Assistant.FirstLine(result.Stderr, 200);
            Console.WriteLine($"[schedules] '{rep.Label}' {(ok ? "saved" : "had errors")}: {dir}");
            if (s.EmailTo.Count > 0) s.LastMessage += ". " + await EmailRun(s, rep, shown, result, started, ok, dir);
        }
        catch (Exception e)
        {
            s.LastOk = false;
            s.LastMessage = "Could not run: " + Assistant.FirstLine(e.Message, 200);
            Console.WriteLine($"[schedules] '{rep.Label}' failed: {e.Message}");
        }
        finally
        {
            s.LastRun = ToEpoch(started);
            if (!manual || s.NextRun <= Assistant.Now()) s.NextRun = ToEpoch(s.Frequency.NextAfter(DateTime.Now));
            s.Running = false;
            Save();
        }
    }

    /// <summary>Emails one run (the report folder is already saved, so a failed email loses nothing). Returns a
    /// sentence for the schedule's status.</summary>
    private async Task<string> EmailRun(Schedule s, Report rep, List<string> shown, PsResult result, DateTime started, bool ok, string dir)
    {
        if (Email is not { Configured: true }) return "Not emailed: email is not set up";
        try
        {
            var files = Directory.GetFiles(dir).OrderBy(f => Path.GetFileName(f) == "report.html" ? 0 : 1);
            var (attach, skipped) = EmailSender.ChooseAttachments(files);
            var subject = $"{rep.Label} - {s.Server} - {started:yyyy-MM-dd HH:mm}{(ok ? "" : " (with errors)")}";
            await Email.SendAsync(s.EmailTo, subject, ReportEmail.Body(rep.Label, s.Server, started, shown, result, ok, dir, skipped), attach);
            return $"Emailed to {string.Join(", ", s.EmailTo)}";
        }
        catch (Exception e)
        {
            Console.WriteLine($"[schedules] email failed: {e.Message}");
            return "Email failed: " + Assistant.FirstLine(e.Message, 300);
        }
    }

    /// <summary>Writes one run: "<folder>\<report> 2026-12-11 0730\" with report.html, output.txt and data files.</summary>
    private string WriteRun(Schedule s, Report rep, List<string> shown, PsResult result, DateTime started, bool ok)
    {
        var name = BadNameChars.Replace($"{rep.Label} {started:yyyy-MM-dd HHmm}", "-");
        var dir = Path.Combine(s.Folder, name);
        for (var i = 2; Directory.Exists(dir); i++) dir = Path.Combine(s.Folder, $"{name} ({i})");
        Directory.CreateDirectory(dir);
        foreach (var f in result.Files.OfType<JsonObject>())
        {
            var m = Regex.Match(ModelReply.Str(f["url"]), @"^/api/download/([0-9a-f]{32})/(.+)$");
            if (!m.Success || !PowerShellRunner.DownloadNameRe.IsMatch(m.Groups[2].Value)) continue;
            var src = Path.Combine(PowerShellRunner.DownloadDir, m.Groups[1].Value, m.Groups[2].Value);
            try { File.Copy(src, Path.Combine(dir, m.Groups[2].Value), true); } catch (Exception) { }
        }
        var text = new StringBuilder();
        text.AppendLine($"{rep.Label} - {s.Server} - {started:yyyy-MM-dd HH:mm}");
        if (shown.Count > 0) text.AppendLine(string.Join(", ", shown));
        text.AppendLine().AppendLine(result.Stdout.Trim());
        if (result.Stderr.Trim().Length > 0) text.AppendLine().AppendLine("Errors:").AppendLine(result.Stderr.Trim());
        File.WriteAllText(Path.Combine(dir, "output.txt"), text.ToString(), new UTF8Encoding(true));
        var files = Directory.GetFiles(dir).Select(Path.GetFileName).Where(n => n != "output.txt").Select(n => n!).ToList();
        File.WriteAllText(Path.Combine(dir, "report.html"),
            ReportHtml.Build(rep.Label, rep.Explanation, s.Server, started, shown, result, ok, files), new UTF8Encoding(false));
        return dir;
    }
}

/// <summary>A self-contained, printable HTML page for one scheduled run (charts drawn with plain HTML, images
/// embedded), in the same colours as the app's Save as PDF view.</summary>
public static class ReportHtml
{
    private static string E(string? s) => System.Net.WebUtility.HtmlEncode(s ?? "");

    private static string Num(double v) =>
        Math.Abs(v) >= 100 ? v.ToString("N0", CultureInfo.InvariantCulture) : v.ToString("0.##", CultureInfo.InvariantCulture);

    public static string Build(string title, string explanation, string server, DateTime when, List<string> shown,
                               PsResult r, bool ok, List<string> files)
    {
        var b = new StringBuilder();
        b.Append("<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><title>")
         .Append(E($"{title} {when:yyyy-MM-dd HHmm}")).Append("</title><style>")
         .Append("body{font:13px/1.5 'Segoe UI',system-ui,sans-serif;color:#081927;margin:28px 32px;max-width:1100px}")
         .Append("h1{font-size:20px;margin:0 0 4px;border-top:4px solid #0c62ad;padding-top:10px}")
         .Append("h2{font-size:15px;margin:22px 0 8px}.meta{color:#56636b;margin:0 0 10px}")
         .Append(".err{color:#e52343}pre{white-space:pre-wrap;word-break:break-word;font:10.5px/1.45 Consolas,monospace;")
         .Append("background:#f7f7f7;border:1px solid #ced3d7;border-radius:4px;padding:10px 12px}")
         .Append(".chart{border:1px solid #ced3d7;border-radius:6px;padding:12px 14px;margin:14px 0;break-inside:avoid}")
         .Append(".row{display:grid;grid-template-columns:minmax(120px,28%) 1fr 130px;gap:10px;align-items:center;margin:4px 0}")
         .Append(".track{background:#e8ecef;height:12px;border-radius:3px;overflow:hidden;-webkit-print-color-adjust:exact;print-color-adjust:exact}")
         .Append(".fill{background:#0c62ad;height:100%;-webkit-print-color-adjust:exact;print-color-adjust:exact}")
         .Append(".fill.warn{background:#f2b600}.fill.bad{background:#e52343}.val{text-align:right;color:#56636b}")
         .Append(".lab small{display:block;color:#56636b}.note{color:#56636b;margin:6px 0 0}")
         .Append("img{max-width:100%;border:1px solid #ced3d7;border-radius:4px}figure{margin:12px 0}figcaption{color:#56636b}")
         .Append("@page{margin:14mm}</style></head><body>");
        b.Append("<h1>").Append(E(title)).Append("</h1>");
        b.Append("<p class=\"meta\">").Append(E($"{server} · {when:dddd d MMMM yyyy, HH:mm} · scheduled by XProtect Assistant")).Append("</p>");
        if (shown.Count > 0) b.Append("<p class=\"meta\">").Append(E(string.Join(" · ", shown))).Append("</p>");
        b.Append("<p>").Append(E(explanation)).Append("</p>");
        if (!ok) b.Append("<p class=\"err\"><b>The report did not finish cleanly.</b> The errors are at the end of this page.</p>");
        foreach (var c in r.Charts.OfType<JsonObject>()) b.Append(Chart(c));
        foreach (var img in r.Images.OfType<JsonObject>())
            b.Append("<figure><img alt=\"").Append(E(ModelReply.Str(img["label"]))).Append("\" src=\"data:")
             .Append(E(ModelReply.Str(img["mime"]))).Append(";base64,").Append(ModelReply.Str(img["data"]))
             .Append("\"><figcaption>").Append(E(ModelReply.Str(img["label"]))).Append("</figcaption></figure>");
        if (r.Stdout.Trim().Length > 0) b.Append("<h2>Output</h2><pre>").Append(E(r.Stdout.Trim())).Append("</pre>");
        if (files.Count > 0)
        {
            b.Append("<h2>Files</h2><ul>");
            foreach (var f in files) b.Append("<li><a href=\"").Append(E(Uri.EscapeDataString(f))).Append("\">").Append(E(f)).Append("</a></li>");
            b.Append("</ul>");
        }
        if (r.Stderr.Trim().Length > 0) b.Append("<h2 class=\"err\">Errors</h2><pre>").Append(E(r.Stderr.Trim())).Append("</pre>");
        b.Append("</body></html>");
        return b.ToString();
    }

    private static string Chart(JsonObject c)
    {
        var b = new StringBuilder("<div class=\"chart\"><h2 style=\"margin-top:0\">");
        b.Append(E(ModelReply.Str(c["title"]))).Append("</h2>");
        var unit = ModelReply.Str(c["unit"]);
        var items = (c["items"] as JsonArray ?? new()).OfType<JsonObject>().ToList();
        var capacity = ModelReply.Str(c["kind"]) == "capacity";
        var max = items.Select(i => (double?)i["value"] ?? 0).DefaultIfEmpty(0).Max();
        foreach (var it in items.Take(60))
        {
            double pct; string val, cls = "";
            if (capacity)
            {
                double used = (double?)it["used"] ?? 0, total = (double?)it["total"] ?? 0;
                pct = total > 0 ? Math.Clamp(used / total * 100, 0, 100) : 0;
                cls = pct >= 90 ? " bad" : pct >= 75 ? " warn" : "";
                val = total > 0 ? $"{Num(used)} / {Num(total)} {unit} ({pct:0}%)" : $"{Num(used)} {unit}";
            }
            else
            {
                var v = (double?)it["value"] ?? 0;
                pct = max > 0 ? Math.Clamp(v / max * 100, 0, 100) : 0;
                val = $"{Num(v)} {unit}".Trim();
            }
            var detail = ModelReply.Str(it["detail"]);
            b.Append("<div class=\"row\"><div class=\"lab\">").Append(E(ModelReply.Str(it["label"])));
            if (detail.Length > 0) b.Append("<small>").Append(E(detail)).Append("</small>");
            b.Append("</div><div class=\"track\"><div class=\"fill").Append(cls).Append("\" style=\"width:")
             .Append(pct.ToString("0.#", CultureInfo.InvariantCulture)).Append("%\"></div></div><div class=\"val\">")
             .Append(E(val)).Append("</div></div>");
        }
        foreach (var n in (c["notes"] as JsonArray ?? new()).Select(ModelReply.Str).Where(n => n.Length > 0))
            b.Append("<p class=\"note\">").Append(E(n)).Append("</p>");
        return b.Append("</div>").ToString();
    }
}

/// <summary>The body of a report email: a short summary with the start of the output. The full report is attached.</summary>
public static class ReportEmail
{
    public static string Body(string label, string server, DateTime when, List<string> shown, PsResult result, bool ok,
                              string folder, List<string> skipped)
    {
        static string E(string t) => System.Net.WebUtility.HtmlEncode(t);
        var lines = result.Stdout.Trim().Split('\n');
        var preview = string.Join("\n", lines.Take(40)) + (lines.Length > 40 ? $"\n... ({lines.Length - 40} more lines in the attached report)" : "");
        var sb = new StringBuilder();
        sb.Append("<div style=\"font-family:Segoe UI,Arial,sans-serif;color:#1b2430\">");
        sb.Append($"<h2 style=\"margin:0 0 4px\">{E(label)}</h2>");
        sb.Append($"<p style=\"margin:0 0 12px;color:#5b6675\">{E(server)} &middot; {when:yyyy-MM-dd HH:mm}{(shown.Count > 0 ? " &middot; " + E(string.Join(", ", shown)) : "")}</p>");
        if (!ok) sb.Append($"<p style=\"color:#b42318\"><b>The report finished with errors:</b> {E(Assistant.FirstLine(result.Stderr, 300))}</p>");
        sb.Append($"<pre style=\"background:#f3f5f8;padding:10px;border-radius:6px;font-size:12px;white-space:pre-wrap\">{E(preview)}</pre>");
        sb.Append("<p>The full report (report.html) and its data files are attached. Open report.html in a browser; print it to save a PDF.</p>");
        if (skipped.Count > 0) sb.Append($"<p style=\"color:#5b6675\">Too large to attach: {E(string.Join(", ", skipped))}. They are in the report folder.</p>");
        sb.Append($"<p style=\"color:#5b6675;font-size:12px\">Saved on the XProtect Assistant PC in {E(folder)}.<br>Sent by XProtect Assistant.</p></div>");
        return sb.ToString();
    }
}
