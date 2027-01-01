using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

public sealed partial class Assistant
{
    // ------------------------------------------------------------------ scheduled undo
    // "Enable or disable a camera" can switch the camera back after a set time. Kept in scheduled_undo.json so it
    // survives a restart; an undo that falls due while the app is closed runs when it next starts.

    private readonly string UndoFile;
    private static readonly Regex UndoMarkRe = new(@"^XPA_UNDO\|([0-9a-fA-F-]{36})\|(Enable|Disable)\|(\d{1,5})\|(.*)$", RegexOptions.Multiline);
    private static readonly Regex ProfileRe = new(@"^[A-Za-z0-9 _.\-]{1,64}$");
    private readonly SemaphoreSlim _undoLock = new(1, 1);
    private List<JsonObject> _undoPending = new();
    private List<JsonObject> _undoDone = new();

    public static string UndoLabel(int minutes) =>
        minutes % 60 == 0 && minutes >= 60 ? $"{minutes / 60} hour{(minutes >= 120 ? "s" : "")}" : $"{minutes} minutes";

    private static JsonObject? LoadJsonFile(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonObject; } catch (Exception) { return null; }
    }

    public void UndoLoad()
    {
        var data = LoadJsonFile(UndoFile) ?? new JsonObject();
        _undoPending = (data["pending"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Where(p => ReportCatalog.GuidRe.IsMatch(ModelReply.Str(p["camera"])) && ModelReply.Str(p["state"]) is "Enable" or "Disable"
                        && ProfileRe.IsMatch(ModelReply.Str(p["profile"])))
            .Select(p => (JsonObject)p.DeepClone()).ToList();
        _undoDone = (data["done"] as JsonArray ?? new JsonArray()).OfType<JsonObject>().Select(p => (JsonObject)p.DeepClone()).TakeLast(20).ToList();
    }

    private void UndoSave()
    {
        try
        {
            var o = new JsonObject
            {
                ["pending"] = new JsonArray(_undoPending.Select(p => (JsonNode)p.DeepClone()).ToArray()),
                ["done"] = new JsonArray(_undoDone.Select(p => (JsonNode)p.DeepClone()).ToArray()),
            };
            var tmp = UndoFile + ".tmp";
            File.WriteAllText(tmp, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(tmp, UndoFile, true);
        }
        catch (Exception) { }
    }

    /// <summary>Turns XPA_UNDO lines from the enable/disable action into scheduled undos, and a readable line.</summary>
    public string TakeUndoMarkers(string stdout, string profile) => UndoMarkRe.Replace(stdout, m =>
    {
        var minutes = Math.Clamp(int.Parse(m.Groups[3].Value), 1, 7 * 24 * 60);
        var due = Now() + minutes * 60;
        var name = Trunc(m.Groups[4].Value.Trim(), 120);
        lock (_undoPending)
        {
            _undoPending.Add(new JsonObject
            {
                ["id"] = NewId(), ["camera"] = m.Groups[1].Value, ["state"] = m.Groups[2].Value, ["name"] = name,
                ["due"] = due, ["profile"] = profile, ["created"] = Now(),
            });
            UndoSave();
        }
        var back = m.Groups[2].Value == "Enable" ? "enabled" : "disabled";
        var when = DateTimeOffset.FromUnixTimeMilliseconds((long)(due * 1000)).LocalDateTime;
        return $"Scheduled: '{name}' will be switched back to {back} at {Culture(when, "HH:mm 'on' ddd dd MMM")} ({UndoLabel(minutes)} from now).";
    });

    private async Task<JsonObject> RunUndo(JsonObject entry)
    {
        var profile = ModelReply.Str(entry["profile"]);
        var preamble = $"Import-Module MilestonePSTools; Connect-Vms -Name '{profile}' -AcceptEula | Out-Null;";
        var pLine = $"$P = @{{ camera = '{ModelReply.Str(entry["camera"])}'; state = '{ModelReply.Str(entry["state"])}'; undo = '0' }}";
        var code = preamble + "\n" + pLine + "\n" + Catalog.CommonPs.Trim() + "\n" + Catalog.Reports["enable_camera"].Script.Trim();
        var r = await Ps.RunAsync(code, timeout: 180);
        var ok = (r.ExitCode == 0 && !r.TimedOut && r.Stdout.Contains("Done:")) || r.Stdout.Contains("Nothing to change");
        var lines = r.Stdout.Split('\n').Where(l => l.StartsWith("Done:", StringComparison.Ordinal) || l.StartsWith("Nothing", StringComparison.Ordinal)).ToList();
        var msg = lines.Count > 0 ? lines[^1] : Trunc(r.Stderr.Trim().Split('\n').FirstOrDefault() is { Length: > 0 } f ? f : "No result.", 300);
        var done = (JsonObject)entry.DeepClone();
        done["ran"] = Now(); done["ok"] = ok; done["message"] = msg;
        return done;
    }

    private void AddDone(JsonObject done)
    {
        lock (_undoPending)
        {
            _undoDone.Add(done);
            if (_undoDone.Count > 20) _undoDone = _undoDone.TakeLast(20).ToList();
            UndoSave();
        }
    }

    public async Task UndoLoop(CancellationToken ct)
    {
        UndoLoad();
        while (!ct.IsCancellationRequested)
        {
            try
            {
                List<JsonObject> due;
                lock (_undoPending) due = _undoPending.Where(e => ((double?)e["due"] ?? 0) <= Now()).ToList();
                foreach (var e in due)
                {
                    await _undoLock.WaitAsync(ct);
                    try
                    {
                        lock (_undoPending)
                        {
                            if (!_undoPending.Remove(e)) continue;   // cancelled or already run meanwhile
                            UndoSave();
                        }
                    }
                    finally { _undoLock.Release(); }
                    AddDone(await RunUndo(e));
                    ClearOptionCache();
                    Ps.ResetSessions();
                }
            }
            catch (OperationCanceledException) { return; }
            catch (Exception) { }
            try { await Task.Delay(TimeSpan.FromSeconds(15), ct); } catch (OperationCanceledException) { return; }
        }
    }

    public JsonObject ListUndo()
    {
        var now = Now();
        lock (_undoPending)
            return new JsonObject
            {
                ["now"] = now,
                ["pending"] = new JsonArray(_undoPending.OrderBy(e => (double?)e["due"] ?? 0).Select(e => (JsonNode)e.DeepClone()).ToArray()),
                ["recent"] = new JsonArray(_undoDone.Where(d => now - ((double?)d["ran"] ?? 0) < 3600).Select(e => (JsonNode)e.DeepClone()).ToArray()),
            };
    }

    public async Task<JsonObject> ChangeUndo(string uid, string what)
    {
        if (what is not ("cancel" or "now") || !Regex.IsMatch(uid, "^[0-9a-f]{32}$")) throw new ApiException(404, "Not found.");
        JsonObject? entry;
        await _undoLock.WaitAsync();
        try
        {
            lock (_undoPending)
            {
                entry = _undoPending.FirstOrDefault(e => ModelReply.Str(e["id"]) == uid);
                if (entry is null) throw new ApiException(404, "That scheduled undo has already run or was cancelled.");
                _undoPending.Remove(entry);
                UndoSave();
            }
        }
        finally { _undoLock.Release(); }
        if (what == "cancel") return new JsonObject { ["cancelled"] = true };
        var done = await RunUndo(entry);
        AddDone(done);
        ClearOptionCache();
        Ps.ResetSessions();
        return (JsonObject)done.DeepClone();
    }

    // ------------------------------------------------------------------ status strip

    private JsonNode? _glanceData;
    private double _glanceTs, _glanceTried;
    private volatile bool _glanceRunning;
    private string _glanceError = "";
    private string? _glanceProfile = "";
    private static readonly Regex GlanceRe = new(@"^XPA_GLANCE\|(\{.*\})\s*$", RegexOptions.Multiline);

    public async Task RefreshGlance()
    {
        if (_glanceRunning || !Conn.Connected) return;
        _glanceRunning = true; _glanceTried = Now();
        var profile = Conn.Profile;
        try
        {
            var code = Preamble() + "\n$P = @{}\n" + Catalog.CommonPs.Trim() + "\n" + Catalog.GlancePs.Trim();
            var r = await Ps.RunReusedAsync(code, 240);
            var m = GlanceRe.Match(r.Stdout);
            // Before the dashboard says a recording server went away, ask again on a new connection.
            if (r.Reused && m.Success && NewlyUnreachable(m.Groups[1].Value, profile))
            {
                r = await Ps.RunAsync(code, timeout: 240);
                m = GlanceRe.Match(r.Stdout);
            }
            if (m.Success && Conn.Profile == profile)
            {
                _glanceData = JsonNode.Parse(m.Groups[1].Value);
                if (!ViewOnly && _glanceData is JsonObject snap && !string.IsNullOrEmpty(profile)) History.Add(profile, Now(), snap);
                _glanceTs = Now(); _glanceError = ""; _glanceProfile = profile;
            }
            else if (!m.Success)
                _glanceError = Trunc(r.Stderr.Trim().Split('\n').FirstOrDefault() is { Length: > 0 } f ? f : "No status returned.", 200);
        }
        catch (Exception e) { _glanceError = Trunc(e.Message, 200); }
        finally { _glanceRunning = false; }
    }

    private bool NewlyUnreachable(string json, string? profile)
    {
        static IEnumerable<string> Names(JsonNode? data) => (data?["unchecked"] as JsonArray ?? new JsonArray()).Select(ModelReply.Str);
        return Names(JsonNode.Parse(json)).Except(_glanceProfile == profile ? Names(_glanceData) : Array.Empty<string>()).Any();
    }

    public async Task GlanceLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var minutes = Settings.GlanceMinutes;   // read each time: the settings window can change it
                var due = Now() - _glanceTs >= minutes * 60 || _glanceProfile != Conn.Profile;
                if (minutes > 0 && Conn.Connected && due) await RefreshGlance();
            }
            catch (Exception) { }
            try { await Task.Delay(TimeSpan.FromSeconds(20), ct); } catch (OperationCanceledException) { return; }
        }
    }

    // ------------------------------------------------------------------ dashboard

    private volatile bool _retentionRunning;
    private double _retentionTried;
    private string? _retentionProfile;
    private string _retentionError = "";

    /// <summary>Runs the retention report once a day (it can take minutes, so not with every status check).</summary>
    public async Task RetentionLoop(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try { await Task.Delay(TimeSpan.FromSeconds(60), ct); } catch (OperationCanceledException) { return; }
            try
            {
                var hours = Settings.RetentionHours;
                if (hours <= 0 || Settings.GlanceMinutes <= 0 || !Conn.Connected || string.IsNullOrEmpty(Conn.Profile)) continue;
                var last = (double?)History.Retention(Conn.Profile)?["ts"] ?? 0;
                // After a failure, try again in an hour rather than every minute
                var tried = _retentionProfile == Conn.Profile ? _retentionTried : 0;
                if (Now() - last >= hours * 3600 && Now() - tried >= 3600) await RefreshRetention();
            }
            catch (Exception) { }
        }
    }

    public async Task RefreshRetention()
    {
        var profile = Conn.Profile;
        if (_retentionRunning || !Conn.Connected || string.IsNullOrEmpty(profile)) return;
        _retentionRunning = true;
        _retentionTried = Now(); _retentionProfile = profile; _retentionError = "";
        try
        {
            var rep = Catalog.Reports["retention"];
            var r = await Ps.RunReusedAsync(Preamble() + "\n$P = @{}\n" + Catalog.CommonPs.Trim() + "\n" + rep.Script.Trim(), rep.Timeout);
            var chart = r.Charts.OfType<JsonObject>().FirstOrDefault(c => ModelReply.Str(c["title"]) == "Retention status");
            if (r.ExitCode == 0 && !r.TimedOut && chart?["items"] is JsonArray items)
                History.SetRetention(profile, Now(), new JsonArray(items.OfType<JsonObject>()
                    .Select(i => (JsonNode)new JsonObject { ["label"] = i["label"]?.DeepClone(), ["value"] = i["value"]?.DeepClone() }).ToArray()));
            else _retentionError = r.Stderr.Trim() is { Length: > 0 } e ? FirstLine(e, 200) : "The retention check returned nothing.";
        }
        catch (Exception e) { _retentionError = Trunc(e.Message, 200); }
        finally { _retentionRunning = false; }
    }

    public JsonObject StartRetentionRefresh()
    {
        if (!Conn.Connected) throw new ApiException(409, "Not connected to an XProtect server.");
        _ = Task.Run(RefreshRetention);
        return new JsonObject { ["started"] = true };
    }

    /// <summary>Everything the Dashboard tab draws: the latest check, since when each problem is known, and the history.</summary>
    public JsonObject Dashboard(int hours)
    {
        if (hours is not (24 or 168 or 720)) throw new ApiException(400, "Choose 24 hours, 7 days or 30 days.");
        var o = Glance();
        var profile = Conn.Connected ? Conn.Profile : null;
        o["server"] = Conn.Name ?? Conn.Server;
        if (string.IsNullOrEmpty(profile) || ViewOnly) return o;   // the history was read with the PC's account
        o["first_seen"] = History.FirstSeen(profile);
        o["history"] = History.Series(profile, hours, Now(), Settings.GlanceMinutes);
        o["yesterday"] = History.Yesterday(profile, Now());
        o["retention"] = new JsonObject
        {
            ["enabled"] = Settings.RetentionHours > 0, ["running"] = _retentionRunning,
            ["error"] = _retentionProfile == profile ? _retentionError : "", ["last"] = History.Retention(profile),
        };
        return o;
    }

    public JsonObject Glance()
    {
        var same = _glanceProfile == Conn.Profile;
        return new JsonObject
        {
            ["enabled"] = Settings.GlanceMinutes > 0, ["connected"] = Conn.Connected, ["running"] = _glanceRunning,
            ["data"] = same ? _glanceData?.DeepClone() : null,
            ["age"] = same && _glanceTs > 0 ? Now() - _glanceTs : null,
            ["error"] = _glanceError,
        };
    }

    /// <summary>For a phone, which has no loop of its own: checks again when someone looks and the figures are old.</summary>
    public void RefreshGlanceIfOld()
    {
        if (Settings.GlanceMinutes > 0 && Conn.Connected && !_glanceRunning && Now() - _glanceTried >= Settings.GlanceMinutes * 60)
            _ = Task.Run(RefreshGlance);
    }

    public JsonObject StartGlanceRefresh()
    {
        if (!Conn.Connected) throw new ApiException(409, "Not connected to an XProtect server.");
        _ = Task.Run(RefreshGlance);
        return new JsonObject { ["started"] = true };
    }
}
