using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

public sealed class PsResult
{
    public string Stdout { get; set; } = "";
    /// <summary>The errors, without the notes MilestonePSTools writes there when it skips a live picture and carries on.</summary>
    public string Stderr { get => _stderr; set => _stderr = PictureNoteRe.Replace(value, ""); }
    private string _stderr = "";
    private static readonly Regex PictureNoteRe = new(@"^[ \t]*\*\* ReadThread: Failed to retrieve IMAGE data\. Response ignored\.[ \t\r]*(?:\n|\z)", RegexOptions.Multiline);
    public int ExitCode { get; set; }
    public bool TimedOut { get; set; }
    public double Duration { get; set; }
    /// <summary>Ran in a PowerShell that was already open and connected.</summary>
    public bool Reused { get; set; }
    public JsonArray Images { get; set; } = new();
    public JsonArray Charts { get; set; } = new();
    public JsonArray Files { get; set; } = new();

    public bool Failed => ExitCode != 0 || Stderr.Trim().Length > 0;

    public JsonObject ToJson() => new()
    {
        ["stdout"] = Stdout, ["stderr"] = Stderr, ["exit_code"] = ExitCode, ["timed_out"] = TimedOut,
        ["duration"] = Duration, ["images"] = Images.DeepClone(), ["charts"] = Charts.DeepClone(), ["files"] = Files.DeepClone(),
    };

    public static PsResult NotRun(string why) => new() { Stderr = why, ExitCode = -1 };
}

/// <summary>Runs scripts in Windows PowerShell (or pwsh) and collects the images, charts and files they save.</summary>
public sealed partial class PowerShellRunner(Settings settings)
{
    public const int MaxOutputChars = 20_000;

    public List<string> Candidates()
    {
        var found = new List<string>();
        void Add(string? p)
        {
            if (!string.IsNullOrEmpty(p) && !found.Contains(p, StringComparer.OrdinalIgnoreCase) && File.Exists(p)) found.Add(p);
        }
        Add(settings.PowerShellExe);
        var root = Environment.GetEnvironmentVariable("SystemRoot") ?? @"C:\Windows";
        Add(Path.Combine(root, "System32", "WindowsPowerShell", "v1.0", "powershell.exe"));
        foreach (var pf in new[] { Environment.GetEnvironmentVariable("ProgramFiles"), Environment.GetEnvironmentVariable("ProgramW6432") })
            if (!string.IsNullOrEmpty(pf))
                foreach (var ver in new[] { "7", "7-preview" }) Add(Path.Combine(pf, "PowerShell", ver, "pwsh.exe"));
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            if (dir.Length == 0 || dir.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var exe in new[] { "powershell.exe", "pwsh.exe", "pwsh" }) Add(Path.Combine(dir, exe));
        }
        return found;
    }

    private int _running;
    /// <summary>Scripts running now in a PowerShell of their own. Every script that changes something is one of these.</summary>
    public int Running => Volatile.Read(ref _running);

    public string? Find() => Candidates().FirstOrDefault();

    internal static ProcessStartInfo StartInfo(string exe, string scriptPath)
    {
        var psi = new ProcessStartInfo(exe)
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false),
            StandardInputEncoding = new UTF8Encoding(false),
        };
        psi.Environment["XPA_APP"] = Path.Combine(AppContext.BaseDirectory, "XProtectAssistant.exe");   // for care.ps1
        foreach (var a in new[] { "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", scriptPath }) psi.ArgumentList.Add(a);
        return psi;
    }

    /// <summary>Runs a script in a PowerShell of its own.</summary>
    public async Task<PsResult> RunAsync(string code, IDictionary<string, string>? env = null, string? stdin = null,
                                         int? timeout = null, CancellationToken ct = default)
    {
        var candidates = Candidates();
        if (candidates.Count == 0)
            return PsResult.NotRun("PowerShell was not found. Set POWERSHELL_EXE in the settings file to the full path of powershell.exe or pwsh.exe.");
        var script = "[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n[Console]::InputEncoding = [System.Text.Encoding]::UTF8\n" + code;
        var seconds = timeout is > 0 ? timeout.Value : settings.ScriptTimeout;
        var path = Path.Combine(Path.GetTempPath(), "xpa_" + Guid.NewGuid().ToString("N") + ".ps1");
        await File.WriteAllTextAsync(path, script, new UTF8Encoding(true), ct);
        var outDir = Path.Combine(Path.GetTempPath(), "xpa_out_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(outDir);
        var sw = Stopwatch.StartNew();
        PsResult? result = null;
        Interlocked.Increment(ref _running);
        var launchErrors = new List<string>();
        try
        {
            foreach (var exe in candidates)
            {
                var psi = StartInfo(exe, path);
                if (env is not null) foreach (var kv in env) psi.Environment[kv.Key] = kv.Value;
                psi.Environment["XPA_OUT_DIR"] = outDir;
                Process proc;
                try { proc = Process.Start(psi) ?? throw new InvalidOperationException("no process"); }
                catch (Exception e) { launchErrors.Add($"{exe}: {e.Message}"); continue; }
                using (proc)
                {
                    var stdoutTask = proc.StandardOutput.ReadToEndAsync(CancellationToken.None);
                    var stderrTask = proc.StandardError.ReadToEndAsync(CancellationToken.None);
                    try
                    {
                        if (!string.IsNullOrEmpty(stdin)) await proc.StandardInput.WriteAsync(stdin);
                        proc.StandardInput.Close();
                    }
                    catch (IOException) { }
                    using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                    cts.CancelAfter(TimeSpan.FromSeconds(seconds));
                    try
                    {
                        await proc.WaitForExitAsync(cts.Token);
                        result = new PsResult { Stdout = await stdoutTask, Stderr = await stderrTask, ExitCode = proc.ExitCode };
                    }
                    catch (OperationCanceledException)
                    {
                        try { proc.Kill(entireProcessTree: true); } catch (Exception) { }
                        var partial = "";
                        try { partial = await stdoutTask.WaitAsync(TimeSpan.FromSeconds(5), CancellationToken.None); } catch (Exception) { }
                        result = new PsResult { Stdout = partial, Stderr = $"Stopped after {seconds} seconds.", ExitCode = -1, TimedOut = true };
                    }
                }
                break;
            }
            result ??= new PsResult
            {
                ExitCode = -1,
                Stderr = "Could not start PowerShell. Tried:\n" + string.Join("\n", launchErrors) +
                         "\nSet POWERSHELL_EXE in the settings file to a working powershell.exe or pwsh.exe, " +
                         "and check that security software is not blocking XProtect Assistant from launching it.",
            };
            Finish(result, outDir, sw);
        }
        finally
        {
            Interlocked.Decrement(ref _running);
            try { Directory.Delete(outDir, true); } catch (Exception) { }
            try { File.Delete(path); } catch (Exception) { }
        }
        return result;
    }

    /// <summary>Tidies the output and collects the images, charts and files the script left in its folder.</summary>
    private static void Finish(PsResult result, string outDir, Stopwatch sw)
    {
        result.Stdout = result.Stdout.Replace("\r\n", "\n");
        result.Stderr = result.Stderr.Replace("\r\n", "\n");
        (result.Images, result.Stdout) = CollectImages(outDir, result.Stdout);
        result.Charts = CollectCharts(outDir);
        result.Files = CollectFiles(outDir);
        if (result.Stdout.Length > MaxOutputChars) result.Stdout = result.Stdout[..MaxOutputChars] + $"\n... output truncated at {MaxOutputChars} characters";
        if (result.Stderr.Length > MaxOutputChars) result.Stderr = result.Stderr[..MaxOutputChars] + $"\n... output truncated at {MaxOutputChars} characters";
        result.Duration = Math.Round(sw.Elapsed.TotalSeconds, 1);
    }

    // ------------------------------------------------------------------ images
    private const int MaxImages = 12, MaxImageBytes = 6_000_000, MaxImagesTotal = 24_000_000;
    private static readonly Regex ImageMarkRe = new(@"^XPA_IMAGE\|([^|\r\n]*)\|([^\r\n]+?)\s*$", RegexOptions.Multiline);
    private static readonly Regex ManyBlankLines = new(@"\n{3,}");

    private static IEnumerable<FileInfo> FilesIn(string dir)
    {
        try
        {
            return new DirectoryInfo(dir).GetFiles()
                .Where(f => (f.Attributes & FileAttributes.ReparsePoint) == 0)
                .OrderBy(f => f.Name.ToLowerInvariant(), StringComparer.Ordinal).ToList();
        }
        catch (Exception) { return Array.Empty<FileInfo>(); }
    }

    /// <summary>Images a script saved into its XPA_OUT_DIR, as base64. Marker lines are removed from the output.</summary>
    public static (JsonArray Images, string Cleaned) CollectImages(string outDir, string stdout)
    {
        var captions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (Match m in ImageMarkRe.Matches(stdout))
        {
            var cap = m.Groups[1].Value.Trim();
            captions[Path.GetFileName(m.Groups[2].Value.Trim()).ToLowerInvariant()] = cap.Length > 120 ? cap[..120] : cap;
        }
        var cleaned = ManyBlankLines.Replace(ImageMarkRe.Replace(stdout, ""), "\n\n").Trim('\r', '\n');
        var images = new JsonArray();
        long total = 0;
        foreach (var f in FilesIn(outDir))
        {
            var ext = f.Extension.ToLowerInvariant();
            if (images.Count >= MaxImages || ext is not (".jpg" or ".jpeg" or ".png")) continue;
            if (f.Length > MaxImageBytes || total + f.Length > MaxImagesTotal) continue;
            byte[] data;
            try { data = File.ReadAllBytes(f.FullName); } catch (Exception) { continue; }
            string? mime = data.AsSpan().StartsWith(new byte[] { 0xFF, 0xD8, 0xFF }) ? "image/jpeg"
                : data.AsSpan().StartsWith(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }) ? "image/png" : null;
            if (mime is null) continue;
            total += data.Length;
            images.Add(new JsonObject
            {
                ["label"] = captions.GetValueOrDefault(f.Name.ToLowerInvariant()) is { Length: > 0 } c ? c : Path.GetFileNameWithoutExtension(f.Name),
                ["mime"] = mime, ["data"] = Convert.ToBase64String(data),
            });
        }
        return (images, cleaned);
    }

    // ------------------------------------------------------------------ charts
    private const int MaxCharts = 6, MaxChartBytes = 512 * 1024;
    private static readonly Regex ControlChars = new(@"[\x00-\x1f\x7f]");

    public static string Clean(JsonNode? v, int n = 120)
    {
        string s = v switch
        {
            null => "",
            JsonValue jv when jv.TryGetValue<string>(out var str) => str,
            JsonValue jv when jv.TryGetValue<bool>(out var b) => b ? "True" : "",
            JsonValue jv when jv.TryGetValue<double>(out var d) => d == 0 ? "" : d.ToString(CultureInfo.InvariantCulture),
            _ => v.ToJsonString(),
        };
        s = ControlChars.Replace(s, " ");
        return (s.Length > n ? s[..n] : s).Trim();
    }

    public static string Clean(string? v, int n = 120)
    {
        var s = ControlChars.Replace(v ?? "", " ");
        return (s.Length > n ? s[..n] : s).Trim();
    }

    private static double? Num(JsonNode? v)
    {
        double f;
        switch (v)
        {
            case JsonValue jv when jv.TryGetValue<double>(out var d): f = d; break;
            case JsonValue jv when jv.TryGetValue<bool>(out var b): f = b ? 1 : 0; break;
            case JsonValue jv when jv.TryGetValue<string>(out var s)
                                   && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var p): f = p; break;
            default: return null;
        }
        return !double.IsNaN(f) && Math.Abs(f) < 1e15 ? f : null;
    }

    private static JsonObject LowerKeys(JsonObject o)
    {
        var r = new JsonObject();
        foreach (var (k, v) in o) r[k.ToLowerInvariant()] = v?.DeepClone();
        return r;
    }

    /// <summary>Keep only the fields the page draws, so a script cannot inject markup or huge payloads.</summary>
    public static JsonObject? NormalizeChart(JsonNode? node)
    {
        if (node is not JsonObject raw) return null;
        var c = LowerKeys(raw);   // PowerShell objects serialise with capitalised names (Label, Value)
        var kind = c["kind"] is JsonValue kv && kv.TryGetValue<string>(out var ks) ? ks.ToLowerInvariant() : null;
        if (kind is not ("capacity" or "bar")) return null;
        var items = new JsonArray();
        if (c["items"] is JsonArray arr)
            foreach (var itNode in arr.Take(300))
            {
                if (itNode is not JsonObject itRaw) continue;
                var it = LowerKeys(itRaw);
                var label = Clean(it["label"], 80);
                var row = new JsonObject
                {
                    ["label"] = label.Length > 0 ? label : "(unnamed)", ["group"] = Clean(it["group"], 80),
                    ["detail"] = Clean(it["detail"], 120), ["source"] = Clean(it["source"], 120),
                };
                if (kind == "capacity")
                {
                    double? used = Num(it["used"]), total = Num(it["total"]);
                    row["used"] = used; row["total"] = total;
                    if (used is null && total is null) continue;
                }
                else
                {
                    var value = Num(it["value"]);
                    row["value"] = value;
                    if (value is null) continue;
                }
                items.Add(row);
            }
        if (items.Count == 0) return null;
        var title = Clean(c["title"], 120);
        var notes = new JsonArray();
        if (c["notes"] is JsonArray na)
            foreach (var n in na.Take(6))
                if (ModelReply.Truthy(n)) notes.Add(Clean(n, 300));
        return new JsonObject
        {
            ["kind"] = kind, ["title"] = title.Length > 0 ? title : "Chart", ["unit"] = Clean(c["unit"], 12),
            ["items"] = items, ["notes"] = notes,
        };
    }

    public static JsonArray CollectCharts(string outDir)
    {
        var charts = new JsonArray();
        foreach (var f in FilesIn(outDir).Where(f => f.Name.EndsWith(".chart.json", StringComparison.OrdinalIgnoreCase)).Take(MaxCharts))
        {
            JsonNode? raw;
            try
            {
                if (f.Length > MaxChartBytes) continue;
                raw = JsonNode.Parse(File.ReadAllText(f.FullName, Encoding.UTF8));
            }
            catch (Exception) { continue; }
            var list = raw is JsonArray a ? a.ToList() : new List<JsonNode?> { raw };
            foreach (var c in list)
                if (NormalizeChart(c) is { } n && charts.Count < MaxCharts) charts.Add(n);
        }
        return charts;
    }

    // ------------------------------------------------------------------ downloads
    public static readonly string DownloadDir = Path.Combine(Path.GetTempPath(), "xpa_downloads");
    private const int MaxDownloadFiles = 10;
    private const long MaxDownloadBytes = 50L * 1024 * 1024;
    public static readonly Regex DownloadNameRe = new(@"^[A-Za-z0-9][A-Za-z0-9 ._()-]{0,100}\.(csv|zip|json)$", RegexOptions.IgnoreCase);
    public static readonly Regex DownloadIdRe = new(@"^[0-9a-f]{32}$");
    public static readonly Dictionary<string, string> DownloadTypes = new(StringComparer.OrdinalIgnoreCase)
        { [".csv"] = "text/csv", [".zip"] = "application/zip", [".json"] = "application/json" };

    private static void PruneDownloads()
    {
        try
        {
            var cutoff = DateTime.UtcNow.AddHours(-24);
            foreach (var d in new DirectoryInfo(DownloadDir).GetDirectories())
                if ((d.Attributes & FileAttributes.ReparsePoint) == 0 && d.LastWriteTimeUtc < cutoff)
                    try { d.Delete(true); } catch (Exception) { }
        }
        catch (Exception) { }
    }

    /// <summary>CSV, zip and JSON files a script wrote into its XPA_OUT_DIR, moved to the download store for a day.</summary>
    public static JsonArray CollectFiles(string outDir)
    {
        var entries = FilesIn(outDir)
            .Where(f => DownloadTypes.ContainsKey(f.Extension) && !f.Name.EndsWith(".chart.json", StringComparison.OrdinalIgnoreCase))
            .Where(f => DownloadNameRe.IsMatch(f.Name) && f.Length > 0 && f.Length <= MaxDownloadBytes)
            .Take(MaxDownloadFiles).ToList();
        var files = new JsonArray();
        if (entries.Count == 0) return files;
        PruneDownloads();
        var fid = Guid.NewGuid().ToString("N");
        var dest = Path.Combine(DownloadDir, fid);
        try
        {
            Directory.CreateDirectory(dest);
            foreach (var e in entries)
            {
                var target = Path.Combine(dest, e.Name);
                File.Move(e.FullName, target);
                int? rows = null;
                if (e.Extension.Equals(".csv", StringComparison.OrdinalIgnoreCase))
                    rows = Math.Max(0, File.ReadLines(target).Count() - 1);   // minus the header line
                files.Add(new JsonObject
                {
                    ["name"] = e.Name, ["url"] = $"/api/download/{fid}/{e.Name}",
                    ["size"] = new FileInfo(target).Length, ["rows"] = rows,
                });
            }
        }
        catch (Exception) { }
        return files;
    }
}
