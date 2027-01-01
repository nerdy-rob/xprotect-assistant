using System.Diagnostics;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace XProtectAssistant;

/// <summary>Updates the app itself. It looks at the latest GitHub release, downloads its installer when the user asks for
/// it, checks that against the release's SHA256SUMS.txt, and hands it to data\update\install.ps1. That script outlives the
/// app, which the installer closes, and starts the new version. Windows asks for administrator approval.
/// The installer is not signed, so the checksum shows that the download is complete and is what GitHub has, no more.</summary>
public sealed class AppUpdate : IDisposable
{
    private const string Releases = "https://api.github.com/repos/nerdy-rob/xprotect-assistant/releases/latest";
    private const string Assets = "https://github.com/nerdy-rob/xprotect-assistant/releases/download/";
    private const string Again = "The download was interrupted. Try again.";
    private const long MaxSize = 500_000_000;
    private static readonly Regex VersionRe = new(@"^v?(\d{1,5})\.(\d{1,5})\.(\d{1,5})(-.+)?$");
    private static readonly Regex MsiRe = new(@"^XProtectAssistant-\d+\.\d+\.\d+\.msi$");

    private sealed record Release(string Version, string Notes, string Page, string Msi, string MsiUrl, string SumsUrl, long Size);

    private readonly Settings _s;
    private readonly HttpClient _http;
    private readonly Func<bool> _busy;
    private readonly string _source, _folder;
    private readonly object _lock = new();
    private Release? _latest;
    private CancellationTokenSource? _cancel;
    private Task _work = Task.CompletedTask;
    private string _state = "idle";   // idle, downloading, waiting (for a script to finish), installing
    private string _error = "";
    private double _checked;
    private long _done;

    /// <summary>The version that runs now. Tests set it.</summary>
    internal string Current { get; init; } = Settings.Version;
    /// <summary>This copy is the one the installer put here. Another copy (a development build) would not be replaced.</summary>
    internal bool Installed { get; init; }
    /// <summary>Starts the script that installs (installer, SHA-256, version) and returns once it is done, if the app is still there.</summary>
    internal Func<string, string, string, Task> Install { get; init; }
    internal TimeSpan BusyWait { get; init; } = TimeSpan.FromSeconds(1);

    public AppUpdate(Settings s, Func<bool> busy, HttpMessageHandler? handler = null)
    {
        _s = s;
        _busy = busy;
        _source = s.Get("UPDATE_URL", Releases);
        _folder = Path.Combine(s.UserDir, "updates");
        _http = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(30) }) { Timeout = Timeout.InfiniteTimeSpan };
        _http.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("XProtectAssistant", "2"));
        Installed = IsInstalled(s.AppDir);
        Install = RunInstaller;
    }

    private string ResultPath => Path.Combine(_folder, "result.json");

    private static bool IsInstalled(string appDir)
    {
        if (!OperatingSystem.IsWindows()) return false;
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry64);
            using var key = root.OpenSubKey(@"Software\XProtectAssistant");
            return key?.GetValue("InstallDir") is string dir && dir.Length > 0
                   && string.Equals(Path.GetFullPath(dir).TrimEnd('\\'), Path.GetFullPath(appDir).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception) { return false; }
    }

    /// <summary>A test build (2.4.0-build.160) is older than the release with its number.</summary>
    internal static bool IsNewer(string latest, string current)
    {
        var (a, b) = (VersionRe.Match(latest), VersionRe.Match(current));
        if (!a.Success || !b.Success || a.Groups[4].Success) return false;
        static Version Number(Match m) => new(int.Parse(m.Groups[1].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[3].Value));
        var order = Number(a).CompareTo(Number(b));
        return order > 0 || (order == 0 && b.Groups[4].Success);
    }

    public JsonObject Status()
    {
        lock (_lock)
        {
            var available = _latest is not null && IsNewer(_latest.Version, Current);
            return new JsonObject
            {
                ["current"] = Current, ["available"] = available, ["latest"] = _latest?.Version,
                ["notes"] = available ? _latest!.Notes : "", ["page"] = _latest?.Page ?? "", ["size"] = _latest?.Size ?? 0,
                ["can_install"] = Installed, ["checked"] = _checked,
                ["state"] = _state, ["done"] = Interlocked.Read(ref _done), ["error"] = _error,
            };
        }
    }

    /// <summary>Looks once shortly after the start and then once a day, unless that is switched off.</summary>
    public async Task Loop(CancellationToken ct)
    {
        ReadLastResult();
        await Task.Delay(TimeSpan.FromSeconds(20), ct);
        while (true)
        {
            if (!_s.UpdateCheck) { await Task.Delay(TimeSpan.FromMinutes(1), ct); continue; }   // can be switched on in the settings
            // A PC without internet is normal, so only the log says so.
            try { await LookAsync(ct); }
            catch (Exception e) when (!ct.IsCancellationRequested) { Console.WriteLine("[update] could not look for a new version: " + e.Message); }
            await Task.Delay(TimeSpan.FromHours(24), ct);
        }
    }

    /// <summary>The user asked. A problem is shown on the page.</summary>
    public async Task CheckAsync()
    {
        lock (_lock) { if (_state != "idle") return; _error = ""; }
        try { await LookAsync(CancellationToken.None); }
        catch (Exception e) { lock (_lock) _error = "Could not look for a new version: " + e.Message; }
    }

    private async Task LookAsync(CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(TimeSpan.FromSeconds(30));
        string text;
        try
        {
            using var resp = await _http.GetAsync(_source, limit.Token);
            if (!resp.IsSuccessStatusCode) throw new IOException($"{new Uri(_source).Host} answered HTTP {(int)resp.StatusCode}.");
            text = await resp.Content.ReadAsStringAsync(limit.Token);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new IOException($"{new Uri(_source).Host} did not answer."); }
        var found = Read(text);
        lock (_lock)
        {
            if (_state == "idle") _latest = found;   // never swap the release under a running update
            _checked = Assistant.Now();
        }
        if (IsNewer(found.Version, Current)) Console.WriteLine($"[update] version {found.Version} is available");
    }

    private Release Read(string text)
    {
        try
        {
            var o = JsonNode.Parse(text)!.AsObject();
            var version = ((string)o["tag_name"]!).TrimStart('v');
            if (!VersionRe.IsMatch(version)) throw new InvalidDataException("its version is not one this app knows");
            var assets = o["assets"]!.AsArray().Select(a => (Name: (string)a!["name"]!, Url: (string)a["browser_download_url"]!, Size: (long)a["size"]!)).ToList();
            var msi = assets.Single(a => MsiRe.IsMatch(a.Name));
            var sums = assets.Single(a => a.Name == "SHA256SUMS.txt");
            // Only this project's own release files, unless the user chose another source themselves.
            if (_source == Releases && !(msi.Url.StartsWith(Assets, StringComparison.Ordinal) && sums.Url.StartsWith(Assets, StringComparison.Ordinal)))
                throw new InvalidDataException("its files are somewhere else");
            var notes = ((string?)o["body"] ?? "").Replace("\r\n", "\n");
            var install = notes.IndexOf("\n### Install", StringComparison.Ordinal);   // release.yml adds this for people on GitHub
            if (install >= 0) notes = notes[..install];
            var page = (string?)o["html_url"] ?? "";
            return new Release(version, notes.Trim(), page.StartsWith("https://", StringComparison.Ordinal) ? page : "", msi.Name, msi.Url, sums.Url, msi.Size);
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or NullReferenceException or FormatException or InvalidDataException)
        {
            throw new IOException("the latest release could not be read (" + e.Message + ")", e);
        }
    }

    /// <summary>Downloads, checks and installs the release that was found, in the background.</summary>
    public void Start()
    {
        lock (_lock)
        {
            if (_state != "idle") return;
            if (_latest is not { } release || !IsNewer(release.Version, Current)) throw new ApiException(409, "There is no newer version to install.");
            if (!Installed) throw new ApiException(409, "This copy was not put here by the installer, so it cannot update itself. Get the new version from GitHub.");
            _error = "";
            _state = "downloading";
            _done = 0;
            _cancel = new CancellationTokenSource();
            var ct = _cancel.Token;
            _work = Task.Run(async () =>
            {
                try
                {
                    var (file, sha) = await DownloadAsync(release, ct);
                    // The installer closes the app. Never in the middle of a script, which may be changing XProtect.
                    Set("waiting");
                    while (_busy()) await Task.Delay(BusyWait, ct);
                    lock (_lock) { ct.ThrowIfCancellationRequested(); _state = "installing"; }
                    Console.WriteLine($"[update] installing {release.Version}");
                    await Install(file, sha, release.Version);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception e)
                {
                    Console.WriteLine("[update] " + e);
                    lock (_lock) _error = e.Message;
                }
                finally { Set("idle"); }
            });
        }
    }

    private void Set(string state) { lock (_lock) _state = state; }

    public Task Wait() { lock (_lock) return _work; }

    /// <summary>Stops the download. Once Windows is installing, only its own window can stop it.</summary>
    public void Cancel() { lock (_lock) if (_state != "installing") _cancel?.Cancel(); }

    private async Task<(string File, string Sha256)> DownloadAsync(Release r, CancellationToken ct)
    {
        string sums;
        try { sums = await _http.GetStringAsync(r.SumsUrl, ct); }
        catch (HttpRequestException e) { throw new IOException("Could not get the checksum of the new version, so nothing was installed: " + e.Message, e); }
        var want = sums.Split('\n').Select(l => l.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
            .Where(p => p.Length == 2 && p[1].TrimStart('*') == r.Msi).Select(p => p[0].ToLowerInvariant()).FirstOrDefault();
        if (want is not { Length: 64 }) throw new IOException("The release has no checksum for its installer, so nothing was installed.");

        Directory.CreateDirectory(_folder);
        var file = Path.Combine(_folder, r.Msi);
        // Still here when the user said no to Windows the last time
        if (File.Exists(file) && await HashAsync(file, ct) == want) { Interlocked.Exchange(ref _done, r.Size); return (file, want); }
        var part = file + ".part";
        try
        {
            await using (var dst = new FileStream(part, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                HttpResponseMessage resp;
                try { resp = await _http.GetAsync(r.MsiUrl, HttpCompletionOption.ResponseHeadersRead, ct); }
                catch (HttpRequestException e) { throw new IOException($"Could not reach {new Uri(r.MsiUrl).Host}: {e.Message}", e); }
                using (resp)
                {
                    if (!resp.IsSuccessStatusCode) throw new IOException($"The download answered HTTP {(int)resp.StatusCode}.");
                    await using var body = await resp.Content.ReadAsStreamAsync(ct);
                    await Downloads.CopyAsync(body, dst, n =>
                    {
                        if (Interlocked.Add(ref _done, n) > MaxSize) throw new InvalidDataException("The download is much larger than an installer, so it was stopped.");
                    }, ct, Again);
                }
            }
            if (await HashAsync(part, ct) != want)
                throw new InvalidDataException("The download does not match the checksum of the release, so it was deleted and nothing was installed. Try again.");
            File.Move(part, file, true);
            return (file, want);
        }
        finally { TryDelete(part); }
    }

    private static async Task<string> HashAsync(string path, CancellationToken ct)
    {
        await using var f = File.OpenRead(path);
        return Convert.ToHexStringLower(await SHA256.HashDataAsync(f, ct));
    }

    private async Task RunInstaller(string msi, string sha, string version)
    {
        var system = Environment.SystemDirectory;
        // Not in the install folder, which the installer replaces
        var psi = new ProcessStartInfo(Path.Combine(system, "WindowsPowerShell", "v1.0", "powershell.exe"))
            { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = system };
        foreach (var a in new[]
                 {
                     "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(_s.AppDir, "data", "update", "install.ps1"),
                     "-File", msi, "-Sha256", sha, "-Version", version, "-Exe", Path.Combine(_s.AppDir, "XProtectAssistant.exe"),
                     "-AppId", Environment.ProcessId.ToString(), "-Result", ResultPath,
                 }) psi.ArgumentList.Add(a);
        TryDelete(ResultPath);
        using var p = Process.Start(psi) ?? throw new IOException("PowerShell could not be started.");
        await p.WaitForExitAsync();
        // Normally the installer has closed the app by now. Still here: it was refused, or it failed early.
        var why = TakeResult();
        throw new IOException(why.Length > 0 ? why : "The installer finished, but this version is still running. Quit it from the tray icon and start it again.");
    }

    /// <summary>What the script left behind, once: why the update did not work, or "" when it did.</summary>
    private string TakeResult()
    {
        try
        {
            if (!File.Exists(ResultPath)) return "The update stopped before Windows could install it.";
            var o = JsonNode.Parse(File.ReadAllText(ResultPath))!;
            File.Delete(ResultPath);
            return (string?)o["error"] ?? "";
        }
        catch (Exception e) { return "The result of the update could not be read: " + e.Message; }
    }

    /// <summary>After a restart: says so when the last update failed, and removes its files.</summary>
    internal void ReadLastResult()
    {
        if (!Directory.Exists(_folder)) return;
        if (File.Exists(ResultPath) && TakeResult() is { Length: > 0 } why)
        {
            Console.WriteLine("[update] " + why);
            lock (_lock) _error = why;
        }
        foreach (var f in Directory.GetFiles(_folder, "XProtectAssistant-*")) TryDelete(f);
    }

    private static void TryDelete(string path)
    {
        try { File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"[update] could not delete {path}: {e.Message}"); }
    }

    public void Dispose() => _http.Dispose();
}
