using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

/// <summary>Status checks kept on this PC for the dashboard, for each connection profile:
/// history\&lt;profile&gt;_2026-12.jsonl (one line per check, one file a month), _open.json (since when each current
/// problem is known) and _retention.json (the last retention check). No camera names go in the monthly files.</summary>
public sealed class StatusHistory(string folder, int keepDays)
{
    public int KeepDays { get; set; } = keepDays;
    private sealed record Point(double T, int Ok, int Total, double? Disk, double? Alarms);
    private sealed class Server
    {
        public List<Point> Points = new();
        public JsonObject Open = new();
        public JsonObject? Retention;
    }

    private readonly object _lock = new();
    private readonly Dictionary<string, Server> _servers = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Regex ProfileRe = new(@"^[A-Za-z0-9 _.\-]{1,64}$");
    public const int DiskWarn = 75;   // the same limit as the storage report's amber

    private string FileOf(string profile, string rest) => Path.Combine(folder, $"{profile}_{rest}");

    private static double? Num(JsonNode? n) => n is JsonValue v && v.TryGetValue<double>(out var d) ? d : null;

    /// <summary>What is known about a server, read from disk the first time. Null for a name that is not a safe file name.</summary>
    private Server? Get(string profile)
    {
        if (!ProfileRe.IsMatch(profile)) return null;
        if (_servers.TryGetValue(profile, out var s)) return s;
        s = new Server();
        foreach (var file in MonthFiles(profile))
        {
            string[] lines;
            try { lines = File.ReadAllLines(file.Path); } catch (Exception) { continue; }
            foreach (var line in lines)
            {
                try
                {
                    if (JsonNode.Parse(line) is JsonObject o && Num(o["t"]) is { } t && Num(o["ok"]) is { } ok && Num(o["total"]) is { } total)
                        s.Points.Add(new Point(t, (int)ok, (int)total, Num(o["disk"]), Num(o["alarms"])));
                }
                catch (Exception) { }   // a line cut short when the PC lost power
            }
        }
        s.Points.Sort((a, b) => a.T.CompareTo(b.T));
        s.Open = ReadJson(FileOf(profile, "open.json")) ?? new JsonObject();
        s.Retention = ReadJson(FileOf(profile, "retention.json"));
        return _servers[profile] = s;
    }

    private static JsonObject? ReadJson(string path)
    {
        try { return JsonNode.Parse(File.ReadAllText(path)) as JsonObject; } catch (Exception) { return null; }
    }

    private void WriteJson(string path, JsonObject o)
    {
        try
        {
            Directory.CreateDirectory(folder);
            File.WriteAllText(path + ".tmp", o.ToJsonString());
            File.Move(path + ".tmp", path, true);
        }
        catch (Exception e) { Console.WriteLine("[history] could not save: " + e.Message); }
    }

    private List<(string Path, DateTime Month)> MonthFiles(string profile)
    {
        var re = new Regex("^" + Regex.Escape(profile) + @"_(\d{4}-\d{2})\.jsonl$", RegexOptions.IgnoreCase);
        var found = new List<(string, DateTime)>();
        try
        {
            foreach (var f in Directory.GetFiles(folder, "*.jsonl"))
                if (re.Match(Path.GetFileName(f)) is { Success: true } m && DateTime.TryParseExact(m.Groups[1].Value, "yyyy-MM",
                        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out var month))
                    found.Add((f, month));
        }
        catch (Exception) { }
        return found;
    }

    private static DateTime Utc(double t) => DateTimeOffset.FromUnixTimeMilliseconds((long)(t * 1000)).UtcDateTime;

    /// <summary>Keeps one status check (the XPA_GLANCE object from _glance.ps1).</summary>
    public void Add(string profile, double now, JsonObject snap)
    {
        lock (_lock)
        {
            if (Get(profile) is not { } s) return;
            int ok = (int)(Num(snap["cameras_ok"]) ?? 0), total = CameraTotal(snap);
            var disk = Num(snap["disk_pct"]);
            double? alarms = snap["alarms"] is JsonArray a ? a.OfType<JsonObject>().Sum(x => Num(x["value"]) ?? 0) : null;
            s.Points.Add(new Point(now, ok, total, disk, alarms));
            // Recording is kept too, so a later chart has a past to show
            var line = new JsonObject
            {
                ["t"] = Math.Round(now), ["ok"] = ok, ["total"] = total, ["rec"] = Num(snap["recording"]), ["disk"] = disk,
                ["up"] = Num(snap["recorders_up"]), ["servers"] = Num(snap["recorders"]), ["alarms"] = alarms,
            }.ToJsonString();
            try
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(FileOf(profile, Utc(now).ToString("yyyy-MM", CultureInfo.InvariantCulture) + ".jsonl"), line + "\n", new UTF8Encoding(false));
            }
            catch (Exception e) { Console.WriteLine("[history] could not save: " + e.Message); }

            s.Open = UpdateOpen(s.Open, snap, now);
            WriteJson(FileOf(profile, "open.json"), s.Open);

            var cutoff = now - KeepDays * 86400.0;
            s.Points.RemoveAll(p => p.T < cutoff);
            foreach (var f in MonthFiles(profile).Where(f => f.Month.AddMonths(1) <= Utc(cutoff)))
                try { File.Delete(f.Path); } catch (Exception) { }
        }
    }

    /// <summary>Enabled cameras. A recording server that does not answer reports none, so its cameras are not in
    /// "cameras", but they still belong in the total.</summary>
    public static int CameraTotal(JsonObject snap) => (int)Math.Max(Num(snap["cameras"]) ?? 0, Num(snap["cameras_enabled"]) ?? 0);

    /// <summary>{problem: {since, recorder}}. A problem keeps its first time while it lasts. One on a recording server
    /// that could not be checked this time is kept, because nothing says that it is over.</summary>
    public static JsonObject UpdateOpen(JsonObject before, JsonObject snap, double now)
    {
        var after = new JsonObject();
        void Keep(string key, string recorder)
        {
            if (!after.ContainsKey(key))
                after[key] = new JsonObject { ["since"] = Num(before[key]?["since"]) ?? Math.Round(now), ["recorder"] = recorder };
        }
        static IEnumerable<JsonObject> Objects(JsonNode? n) => (n as JsonArray ?? new JsonArray()).OfType<JsonObject>();
        static HashSet<string> Names(JsonNode? n) => (n as JsonArray ?? new JsonArray()).Select(ModelReply.Str).ToHashSet(StringComparer.Ordinal);

        foreach (var p in Objects(snap["problems"])) Keep("camera|" + ModelReply.Str(p["id"]), ModelReply.Str(p["recorder"]));
        foreach (var d in Objects(snap["disks"]))
            if (Num(d["pct"]) >= DiskWarn) Keep($"disk|{ModelReply.Str(d["recorder"])}|{ModelReply.Str(d["name"])}", ModelReply.Str(d["recorder"]));
        HashSet<string> down = Names(snap["unchecked"]), unread = Names(snap["disks_unread"]);
        foreach (var r in down) Keep("recorder|" + r, r);
        foreach (var (key, value) in before)
        {
            var recorder = ModelReply.Str(value?["recorder"]);
            if ((key.StartsWith("camera|", StringComparison.Ordinal) && down.Contains(recorder)) ||
                (key.StartsWith("disk|", StringComparison.Ordinal) && unread.Contains(recorder))) Keep(key, recorder);
        }
        return after;
    }

    /// <summary>{problem: the time it was first seen}.</summary>
    public JsonObject FirstSeen(string profile)
    {
        lock (_lock)
        {
            var o = new JsonObject();
            if (Get(profile) is { } s) foreach (var (key, v) in s.Open) o[key] = Num(v?["since"]);
            return o;
        }
    }

    /// <summary>The last hours in about 60 equal steps: the lowest number of cameras OK, the fullest disk and the most open alarms in each,
    /// null where the app was not running. A step is never shorter than two checks, so a normal run has no holes.</summary>
    public JsonObject Series(string profile, int hours, double now, double checkMinutes)
    {
        var step = Math.Max(hours * 60.0, checkMinutes * 60 * 2);
        var n = (int)Math.Ceiling(hours * 3600 / step);
        var from = now - n * step;
        int?[] ok = new int?[n], total = new int?[n];
        double?[] disk = new double?[n], alarms = new double?[n];
        double? first = null;
        lock (_lock)
        {
            if (Get(profile) is { } s)
            {
                if (s.Points.Count > 0) first = s.Points[0].T;
                foreach (var p in s.Points.Where(p => p.T > from && p.T <= now))
                {
                    var i = Math.Min(n - 1, (int)((p.T - from) / step));
                    if (ok[i] is null || p.Ok < ok[i]) { ok[i] = p.Ok; total[i] = p.Total; }
                    if (p.Disk is { } d && !(d <= disk[i])) disk[i] = d;
                    if (p.Alarms is { } a && !(a <= alarms[i])) alarms[i] = a;
                }
            }
        }
        return new JsonObject
        {
            ["hours"] = hours, ["step"] = step, ["now"] = now, ["first"] = first,
            ["points"] = new JsonArray(Enumerable.Range(0, n).Select(i => (JsonNode)new JsonObject
                { ["t"] = Math.Round(from + (i + 1) * step), ["ok"] = ok[i], ["total"] = total[i], ["disk"] = disk[i], ["alarms"] = alarms[i] }).ToArray()),
        };
    }

    /// <summary>The check closest to 24 hours ago, or null when there is none within an hour of it.</summary>
    public JsonObject? Yesterday(string profile, double now)
    {
        var at = now - 86400;
        lock (_lock)
            return Get(profile)?.Points.Where(p => Math.Abs(p.T - at) <= 3600).MinBy(p => Math.Abs(p.T - at)) is { } p
                ? new JsonObject { ["ok"] = p.Ok, ["total"] = p.Total, ["disk"] = p.Disk, ["alarms"] = p.Alarms } : null;
    }

    public JsonObject? Retention(string profile)
    {
        lock (_lock) return Get(profile)?.Retention?.DeepClone() as JsonObject;
    }

    public void SetRetention(string profile, double now, JsonArray items)
    {
        lock (_lock)
        {
            if (Get(profile) is not { } s) return;
            s.Retention = new JsonObject { ["ts"] = Math.Round(now), ["items"] = items };
            WriteJson(FileOf(profile, "retention.json"), s.Retention);
        }
    }
}
