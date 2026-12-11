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
        return (JsonObject)done.DeepClone();
    }

    // ------------------------------------------------------------------ status strip

    private JsonNode? _glanceData;
    private double _glanceTs;
    private volatile bool _glanceRunning;
    private string _glanceError = "";
    private string? _glanceProfile = "";
    private static readonly Regex GlanceRe = new(@"^XPA_GLANCE\|(\{.*\})\s*$", RegexOptions.Multiline);

    public async Task RefreshGlance()
    {
        if (_glanceRunning || !Conn.Connected) return;
        _glanceRunning = true;
        var profile = Conn.Profile;
        try
        {
            var code = Preamble() + "\n$P = @{}\n" + Catalog.CommonPs.Trim() + "\n" + Catalog.GlancePs.Trim();
            var r = await Ps.RunAsync(code, timeout: 240);
            var m = GlanceRe.Match(r.Stdout);
            if (m.Success && Conn.Profile == profile)
            {
                _glanceData = JsonNode.Parse(m.Groups[1].Value);
                _glanceTs = Now(); _glanceError = ""; _glanceProfile = profile;
            }
            else if (!m.Success)
                _glanceError = Trunc(r.Stderr.Trim().Split('\n').FirstOrDefault() is { Length: > 0 } f ? f : "No status returned.", 200);
        }
        catch (Exception e) { _glanceError = Trunc(e.Message, 200); }
        finally { _glanceRunning = false; }
    }

    public async Task GlanceLoop(CancellationToken ct)
    {
        var minutes = Settings.GlanceMinutes;
        if (minutes <= 0) return;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                var due = Now() - _glanceTs >= minutes * 60 || _glanceProfile != Conn.Profile;
                if (Conn.Connected && due) await RefreshGlance();
            }
            catch (Exception) { }
            try { await Task.Delay(TimeSpan.FromSeconds(20), ct); } catch (OperationCanceledException) { return; }
        }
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

    public JsonObject StartGlanceRefresh()
    {
        if (!Conn.Connected) throw new ApiException(409, "Not connected to an XProtect server.");
        _ = Task.Run(RefreshGlance);
        return new JsonObject { ["started"] = true };
    }
}
