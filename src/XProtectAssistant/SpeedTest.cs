using System.Diagnostics;
using System.Globalization;
using System.Text;

namespace XProtectAssistant;

/// <summary>--speedtest: times built-in read-only reports with a new PowerShell each time and with one that stays open,
/// on the most recent connection. Nothing in XProtect is changed.</summary>
public static class SpeedTest
{
    private static readonly string[] Usual = { "status", "recorders", "device_counts" };

    public static double Median(IReadOnlyList<double> values)
    {
        var s = values.Order().ToList();
        return s.Count == 0 ? 0 : s.Count % 2 == 1 ? s[s.Count / 2] : (s[s.Count / 2 - 1] + s[s.Count / 2]) / 2;
    }

    public static async Task<int> Run(Assistant assistant, IReadOnlyList<string> reports, int rounds = 3)
    {
        var log = new StringBuilder();
        void Say(FormattableString line)
        {
            var text = line.ToString(CultureInfo.InvariantCulture);
            Console.WriteLine(text);
            log.AppendLine(text);
        }

        var last = assistant.LoadRecent().FirstOrDefault();
        if (last is null) { Console.WriteLine("Connect to XProtect in the app once first. This test uses that connection."); return 2; }
        assistant.Conn.Connected = true;
        assistant.Conn.Profile = ModelReply.Str(last["profile"]);
        assistant.Conn.IncludeChildSites = ModelReply.Truthy(last["include_child_sites"]);

        var ids = reports.Count > 0 ? reports : Usual;
        var unknown = ids.Where(id => id != "status" && !(assistant.Catalog.Reports.TryGetValue(id, out var r) && !r.Changes && !r.NeedsInput)).ToList();
        if (unknown.Count > 0) { Console.WriteLine("Not a read-only report that runs without inputs: " + string.Join(", ", unknown)); return 2; }

        Say($"XProtect Assistant {Settings.Version}: each report {rounds} times with a new PowerShell, then {rounds} times with one that stays open.");
        var failed = false;
        foreach (var id in ids)
        {
            var code = id == "status"
                ? assistant.Preamble() + "\n$P = @{}\n" + assistant.Catalog.CommonPs.Trim() + "\n" + assistant.Catalog.GlancePs.Trim()
                : assistant.ReportCode(id, null).Code;
            var timeout = id == "status" ? 240 : Math.Max(assistant.Settings.ScriptTimeout, assistant.Catalog.Reports[id].Timeout);

            async Task<double?> Time(bool reuse)
            {
                var sw = Stopwatch.StartNew();
                var r = reuse ? await assistant.Ps.RunReusedAsync(code, timeout) : await assistant.Ps.RunAsync(code, timeout: timeout);
                var seconds = sw.Elapsed.TotalSeconds;
                if (r.ExitCode == 0 && !r.TimedOut) return !reuse || r.Reused ? seconds : null;
                failed = true;
                Say($"  {id} failed: {Assistant.FirstLine(r.Stderr, 300)}");
                return null;
            }

            var fresh = new List<double>();
            var open = new List<double>();
            for (var i = 0; i < rounds; i++) if (await Time(false) is { } t) fresh.Add(t);
            await Time(true);   // opens the PowerShell if none is open yet
            for (var i = 0; i < rounds; i++) if (await Time(true) is { } t) open.Add(t);
            if (fresh.Count == 0) continue;
            if (open.Count == 0) { failed = true; Say($"{id,-16} new {Median(fresh),7:0.0} s   the open PowerShell could not be used again"); continue; }
            Say($"{id,-16} new {Median(fresh),7:0.0} s   open {Median(open),7:0.0} s   saves {Median(fresh) - Median(open),6:0.0} s");
        }
        var path = Path.Combine(assistant.Settings.UserDir, "speedtest.txt");
        try { File.WriteAllText(path, log.ToString()); Console.WriteLine($"Saved to {path}"); } catch (Exception) { }
        return failed ? 1 : 0;
    }
}
