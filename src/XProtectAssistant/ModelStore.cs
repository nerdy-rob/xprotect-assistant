using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json.Nodes;

namespace XProtectAssistant;

/// <summary>The built-in model on this PC. It is not part of the installer: data\model.json names the model this version
/// of the app wants, with the SHA-256 of each file, and it lives in %LOCALAPPDATA%\XProtectAssistant\models\(id), where
/// app updates leave it alone. It gets there by download, from a zip the user fetched on another PC, or from the copy
/// the installer saves when it replaces a version that still had the model inside (models\from-installer).</summary>
public sealed class ModelStore : IDisposable
{
    public sealed record ModelFile(string Name, long Size, string Sha256);

    public const string MissingHelp = "The AI model is not on this PC yet. Choose Download at the top of the page, or set AI_PROVIDER to " +
                                      "anthropic or openai in the settings file. Quick reports work without a model.";
    private const string Marker = "verified.txt";
    private const string FromInstaller = "from-installer";
    private readonly Settings _s;
    private readonly HttpClient _http;
    private readonly string _root;
    private readonly object _lock = new();
    private readonly List<ModelFile> _files = new();
    private CancellationTokenSource? _cancel;
    private Task _work = Task.CompletedTask;
    private string _state = "idle";   // idle, downloading, checking
    private string _error = "";
    private long _done, _total;
    private bool _gaveUp;

    public string Id { get; } = "";
    public string Name { get; } = "";
    public string Url { get; } = "";
    public long DownloadSize { get; }

    /// <summary>Called when a model has just been installed, so the app can load it without a restart.</summary>
    public Func<Task>? Installed { get; set; }

    public ModelStore(Settings s, HttpMessageHandler? handler = null)
    {
        _s = s;
        _root = Path.Combine(s.UserDir, "models");
        // No overall time limit: the download can take an hour on a slow line. A stalled one is caught while reading.
        _http = new HttpClient(handler ?? new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(30) }) { Timeout = Timeout.InfiniteTimeSpan };
        var path = Path.Combine(s.AppDir, "data", "model.json");
        if (!File.Exists(path)) return;
        var spec = JsonNode.Parse(File.ReadAllText(path))!.AsObject();
        Id = (string)spec["id"]!;
        Name = (string)spec["name"]!;
        Url = s.Get("LOCAL_MODEL_URL", (string)spec["url"]!);
        DownloadSize = (long)spec["download_size"]!;
        foreach (var f in spec["files"]!.AsArray())
            _files.Add(new ModelFile((string)f!["name"]!, (long)f["size"]!, (string)f["sha256"]!));
    }

    private string Folder => Path.Combine(_root, Id);
    /// <summary>The user stopped the download of this model, so it does not start by itself again.</summary>
    private string StoppedPath => Path.Combine(_root, $"{Id}.stopped");
    private string ZipPath => Path.Combine(_root, $"{Id}.zip.part");

    /// <summary>The user chose their own model folder, or a model sits beside the app (a development build).</summary>
    private string? Fixed
    {
        get
        {
            var own = _s.Get("LOCAL_MODEL_PATH");
            if (own.Length > 0) return own;
            var beside = Path.Combine(_s.AppDir, "model");
            return File.Exists(Path.Combine(beside, "genai_config.json")) ? beside : null;
        }
    }

    private static bool Verified(string folder) => File.Exists(Path.Combine(folder, Marker));

    /// <summary>The wanted model is here, or the user has chosen another one.</summary>
    public bool UpToDate => Fixed is not null || (Id.Length > 0 && Verified(Folder));

    /// <summary>The folder to load: the user's choice, the wanted model, or else an older one that is still here (it
    /// keeps working until the new one has been downloaded).</summary>
    public string ModelPath
    {
        get
        {
            if (Fixed is { } f) return f;
            if (Verified(Folder) || !Directory.Exists(_root)) return Folder;
            return Directory.GetDirectories(_root).Where(Verified).OrderByDescending(Directory.GetLastWriteTimeUtc).FirstOrDefault() ?? Folder;
        }
    }

    /// <summary>A newer model is fetched without asking: an older one is in use here, and the user neither switched this
    /// off nor stopped it. A PC without any model is asked first, because it may have been left out on purpose.</summary>
    public bool Auto => _s.AutoModelDownload && _s.Provider == "local" && Id.Length > 0 && !_gaveUp && !UpToDate
                        && Verified(ModelPath) && !File.Exists(StoppedPath);

    private static readonly TimeSpan[] AutoWaits =
        new[] { 0, 5, 30 }.Concat(Enumerable.Repeat(60, 12)).Select(m => TimeSpan.FromMinutes(m)).ToArray();

    /// <summary>Fetches a newer model in the background, and tries again for some hours when that fails.</summary>
    public async Task AutoAsync(CancellationToken ct, TimeSpan[]? waits = null)
    {
        foreach (var wait in waits ?? AutoWaits)
        {
            await Task.Delay(wait, ct);
            if (!Auto) return;
            Start();
            await Wait();
        }
        _gaveUp = true;   // until the next start; the page still offers the download
    }

    public JsonObject Status()
    {
        lock (_lock)
            return new JsonObject
            {
                ["installed"] = File.Exists(Path.Combine(ModelPath, "genai_config.json")),
                ["up_to_date"] = UpToDate,
                ["auto"] = Auto,
                ["name"] = Name, ["url"] = Url, ["size"] = DownloadSize,
                ["state"] = _state, ["done"] = Interlocked.Read(ref _done), ["total"] = Interlocked.Read(ref _total), ["error"] = _error,
            };
    }

    /// <summary>Starts a download, or an install from a zip, in the background. Does nothing while one is running.</summary>
    public void Start(string? zip = null)
    {
        lock (_lock)
        {
            if (_state != "idle") return;
            _error = "";
            _state = zip is null ? "downloading" : "checking";
            _done = _total = 0;
            TryDelete(StoppedPath);
            _cancel = new CancellationTokenSource();
            var ct = _cancel.Token;
            _work = Task.Run(async () =>
            {
                try
                {
                    await InstallAsync(zip, ct);
                    if (Installed is { } f) await f();
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
                catch (Exception e)
                {
                    Console.WriteLine("[model] " + e);
                    lock (_lock) _error = e.Message;
                }
                finally { lock (_lock) _state = "idle"; }
            });
        }
    }

    public Task Wait() { lock (_lock) return _work; }

    /// <summary>Stops a download. What has arrived is kept, and the next download goes on from there.</summary>
    public void Cancel()
    {
        lock (_lock)
        {
            if (_state == "idle") return;
            try { File.WriteAllText(StoppedPath, ""); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            _cancel?.Cancel();
        }
    }

    /// <summary>Uses the model the installer saved from the version it replaced, if it is the one this version wants.</summary>
    public async Task<bool> AdoptAsync(CancellationToken ct = default)
    {
        var saved = Path.Combine(_root, FromInstaller);
        if (Id.Length == 0 || !Directory.Exists(saved)) return false;
        var ok = false;
        if (!Verified(Folder))
        {
            lock (_lock) { if (_state != "idle") return false; _state = "checking"; _done = _total = 0; }
            try
            {
                ok = await Task.Run(() => Matches(saved, ct), ct);
                if (ok) Finish(saved);
                Console.WriteLine(ok ? "[model] kept the model from the version that was installed before"
                                     : "[model] the model from the version installed before is not the one this version uses");
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                Console.WriteLine("[model] could not use the saved model: " + e.Message);
                return false;   // left in place, so the next start tries again
            }
            finally { lock (_lock) _state = "idle"; }
        }
        if (!ok) TryDelete(saved);
        return ok;
    }

    private bool Matches(string folder, CancellationToken ct)
    {
        if (_files.Any(f => new FileInfo(Path.Combine(folder, f.Name)) is not { Exists: true } i || i.Length != f.Size)) return false;
        Interlocked.Exchange(ref _total, _files.Sum(f => f.Size));
        foreach (var f in _files)
        {
            using var src = File.OpenRead(Path.Combine(folder, f.Name));
            if (Copy(src, null, f.Size, ct) != f.Sha256) return false;
        }
        return true;
    }

    /// <summary>Installs the wanted model from a zip, or downloads it first. Throws with a message for the user.</summary>
    public async Task InstallAsync(string? zip, CancellationToken ct = default)
    {
        if (Id.Length == 0) throw new InvalidOperationException("data\\model.json is missing. Reinstall XProtect Assistant.");
        if (Verified(Folder)) return;
        Directory.CreateDirectory(_root);
        var downloaded = zip is null;
        CheckSpace(downloaded);
        if (downloaded)
        {
            await DownloadAsync(ct);
            zip = ZipPath;
        }
        lock (_lock) { if (_state != "idle") _state = "checking"; }
        try { await Task.Run(() => Unpack(zip!, ct), ct); }
        catch (InvalidDataException) when (downloaded)
        {
            TryDelete(ZipPath);   // damaged: going on from it would fail again
            _gaveUp = true;       // and fetching all of it again by itself could go on for hours
            throw;
        }
        if (downloaded) TryDelete(ZipPath);
    }

    private void CheckSpace(bool download)
    {
        var need = _files.Sum(f => f.Size) + 100_000_000;
        if (download) need += DownloadSize - (File.Exists(ZipPath) ? new FileInfo(ZipPath).Length : 0);
        long free;
        try { free = new DriveInfo(Path.GetFullPath(_root)).AvailableFreeSpace; } catch (Exception) { return; }
        if (free < need)
            throw new IOException($"The model needs {need / 1e9:0.0} GB free on the drive with {_root}, which has {free / 1e9:0.0} GB.");
    }

    private async Task DownloadAsync(CancellationToken ct)
    {
        FileStream file;
        try { file = new FileStream(ZipPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException e) { throw new IOException("Could not write the download. Another copy of the app may be downloading it already: " + e.Message, e); }
        await using (file)
        {
            var have = file.Length;
            using var req = new HttpRequestMessage(HttpMethod.Get, Url);
            req.Headers.UserAgent.Add(new ProductInfoHeaderValue("XProtectAssistant", "2"));
            if (have > 0) req.Headers.Range = new RangeHeaderValue(have, null);
            HttpResponseMessage resp;
            try { resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct); }
            catch (HttpRequestException e) { throw new IOException($"Could not reach {new Uri(Url).Host}: {e.Message}", e); }
            using (resp)
            {
                // Everything had already arrived the last time; the checks that follow decide whether it is right.
                if (have > 0 && resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable) return;
                if (!resp.IsSuccessStatusCode) throw new IOException($"The model download answered HTTP {(int)resp.StatusCode} ({Url}).");
                if (resp.StatusCode != HttpStatusCode.PartialContent || resp.Content.Headers.ContentRange?.From != have) have = 0;
                file.SetLength(have);
                file.Position = have;
                long? length = resp.Content.Headers.ContentLength is { } l ? have + l : null;
                Interlocked.Exchange(ref _done, have);
                Interlocked.Exchange(ref _total, length ?? DownloadSize);
                await using var body = await resp.Content.ReadAsStreamAsync(ct);
                await Downloads.CopyAsync(body, file, n => Interlocked.Add(ref _done, n), ct);
                if (length is { } want && file.Length < want)
                    throw new IOException(Downloads.Interrupted);
            }
        }
    }

    /// <summary>Unpacks only the files data\model.json names, each checked against its SHA-256 on the way.</summary>
    private void Unpack(string zip, CancellationToken ct)
    {
        var temp = Folder + ".new";
        if (Directory.Exists(temp)) Directory.Delete(temp, true);
        Directory.CreateDirectory(temp);
        Interlocked.Exchange(ref _done, 0);
        Interlocked.Exchange(ref _total, _files.Sum(f => f.Size));
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            foreach (var f in _files)
            {
                var entry = archive.GetEntry(f.Name) ?? throw new InvalidDataException($"This is not the model this version needs ({f.Name} is missing). Download it from {Url}");
                using var src = entry.Open();
                using var dst = File.Create(Path.Combine(temp, f.Name));
                if (Copy(src, dst, f.Size, ct) != f.Sha256)
                    throw new InvalidDataException($"{f.Name} is damaged or from another version of the model, so nothing was installed. Download it again from {Url}");
            }
            Finish(temp);
        }
        catch (Exception) { TryDelete(temp); throw; }
    }

    /// <summary>Hashes a stream, writing it to dst if given. Stops with "" as soon as it is longer than expected.</summary>
    private string Copy(Stream src, Stream? dst, long size, CancellationToken ct)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[1 << 20];
        long seen = 0;
        int n;
        while ((n = src.Read(buffer)) > 0)
        {
            ct.ThrowIfCancellationRequested();
            if ((seen += n) > size) return "";
            sha.AppendData(buffer, 0, n);
            dst?.Write(buffer, 0, n);
            Interlocked.Add(ref _done, n);
        }
        return Convert.ToHexStringLower(sha.GetHashAndReset());
    }

    private void Finish(string folder)
    {
        // Without the marker it is a leftover of an install that did not finish.
        if (Directory.Exists(Folder) && !Verified(Folder)) Directory.Delete(Folder, true);
        File.WriteAllText(Path.Combine(folder, Marker), $"{Id} {DateTime.UtcNow:u}{Environment.NewLine}");
        Directory.Move(folder, Folder);
    }

    /// <summary>Removes older models once the wanted one is here.</summary>
    public void RemoveOld()
    {
        if (Id.Length == 0 || !Verified(Folder)) return;
        foreach (var d in Directory.GetDirectories(_root).Where(d => Verified(d) && !string.Equals(d, Folder, StringComparison.OrdinalIgnoreCase)))
            TryDelete(d);
        // What is left of a download of another model, or of stopping one
        foreach (var f in Directory.GetFiles(_root).Where(f => f.EndsWith(".zip.part") || f.EndsWith(".stopped"))) TryDelete(f);
    }

    private static void TryDelete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Console.WriteLine($"[model] could not delete {path}: {e.Message}"); }
    }

    public void Dispose() => _http.Dispose();
}
