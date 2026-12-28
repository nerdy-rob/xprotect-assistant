using System.Diagnostics;
using System.Text;

namespace XProtectAssistant;

/// <summary>One PowerShell that stays open and runs scripts one after another, so MilestonePSTools is loaded and
/// connected only once. Only for the app's own read-only scripts: see PowerShellRunner.RunReusedAsync.</summary>
internal sealed class PowerShellSession : IDisposable
{
    /// <summary>Reads one request per line: a marker, the script's path, its output folder (both base64) and whether it is
    /// the script that connects. When a script is done, the marker goes to both output streams, so the app knows where the
    /// script's output ends. The loop ends when the app closes the input, also when the app itself is gone.
    /// Scripts run as powershell -File runs them: in the global scope (the module's own functions follow the global
    /// $ErrorActionPreference and $WarningPreference), piped to Out-Default with their errors merged. That needs a second
    /// runspace, because in a try block here an error that a script silences would act differently. What a script leaves
    /// behind is undone afterwards: variables and functions go back to what they were once connected.</summary>
    private const string HostScript = """
        [Console]::OutputEncoding = [System.Text.Encoding]::UTF8
        [Console]::InputEncoding = [System.Text.Encoding]::UTF8
        $space = [runspacefactory]::CreateRunspace($Host)
        if ([Threading.Thread]::CurrentThread.GetApartmentState() -eq 'STA') { $space.ApartmentState = 'STA' }
        $space.ThreadOptions = 'ReuseThread'
        $space.Open()
        $look = {
            $vars = @{}; Get-Variable -Scope Global | ForEach-Object { $vars[$_.Name] = $_.Value }
            $functions = @{}; Get-ChildItem function: | ForEach-Object { $functions[$_.Name] = $true }
            @{ Vars = $vars; Functions = $functions; Folder = (Get-Location).Path }
        }.ToString()
        $tidy = {
            param($then)
            $automatic = '?', '^', '$', '_', 'args', 'input', 'Error', 'LASTEXITCODE', 'Matches', 'MyInvocation', 'PSBoundParameters', 'StackTrace', 'PWD'
            foreach ($v in @(Get-Variable -Scope Global)) {
                if (-not $then.Vars.ContainsKey($v.Name)) { if (-not $v.ModuleName) { Remove-Variable -Name $v.Name -Scope Global -Force } }
                elseif ($v.Name -notin $automatic -and -not [object]::ReferenceEquals($v.Value, $then.Vars[$v.Name])) {
                    try { $v.Value = $then.Vars[$v.Name] } catch { }   # read-only ones stay as they are
                }
            }
            foreach ($f in @(Get-ChildItem function:)) {
                if (-not $f.ModuleName -and -not $then.Functions.ContainsKey($f.Name)) { Remove-Item -LiteralPath "function:$($f.Name)" -Force }
            }
            Set-Location -LiteralPath $then.Folder
            $global:Error.Clear()
        }.ToString()
        $then = $null
        while ($null -ne ($request = [Console]::In.ReadLine())) {
            $mark, $path, $out, $connects = $request.Split('|')
            $env:XPA_OUT_DIR = [Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($out))
            $space.SessionStateProxy.SetVariable('LASTEXITCODE', 0)
            $code = 0
            $ps = [powershell]::Create()
            $ps.Runspace = $space
            try {
                $null = $ps.AddCommand([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String($path)), $false)
                $ps.Commands.Commands[0].MergeMyResults('Error', 'Output')
                $null = $ps.AddCommand('Out-Default')
                $null = $ps.Invoke()
                $code = [int]$space.SessionStateProxy.GetVariable('LASTEXITCODE')
            }
            catch {
                $code = 1
                $e = $_.Exception
                if ($e -is [System.Management.Automation.MethodInvocationException] -and $e.InnerException) { $e = $e.InnerException }
                $record = if ($e.ErrorRecord) { $e.ErrorRecord } else { $_ }
                [Console]::Error.WriteLine(($record | Out-String).Trim())
            }
            $ps.Dispose()
            $ps = [powershell]::Create()
            $ps.Runspace = $space
            if ($connects -eq '1') { $then = $ps.AddScript($look, $true).Invoke()[0] }
            else { $null = $ps.AddScript($tidy, $true).AddArgument($then).Invoke() }
            $ps.Dispose()
            [Console]::Out.Write("`n$mark|$code`n"); [Console]::Out.Flush()
            [Console]::Error.Write("`n$mark|`n"); [Console]::Error.Flush()
        }
        """;

    private readonly Process _proc;
    private readonly string _hostPath;
    private readonly long _started = Stopwatch.GetTimestamp();
    private long _lastUsed = Stopwatch.GetTimestamp();

    /// <summary>The line that connects. A session is only used for scripts that start with the same one.</summary>
    public string ConnectLine { get; }
    public int Generation { get; }
    public int Runs { get; private set; }
    public TimeSpan Age => Stopwatch.GetElapsedTime(_started);
    public TimeSpan Idle => Stopwatch.GetElapsedTime(_lastUsed);
    public bool Exited { get { try { return _proc.HasExited; } catch (Exception) { return true; } } }
    internal int ProcessId => _proc.Id;

    private PowerShellSession(Process proc, string hostPath, string connectLine, int generation)
    {
        _proc = proc; _hostPath = hostPath; ConnectLine = connectLine; Generation = generation;
    }

    /// <summary>Starts a session, or returns null when none of the PowerShells can be started.</summary>
    public static PowerShellSession? Start(IEnumerable<string> candidates, string connectLine, int generation)
    {
        var path = Path.Combine(Path.GetTempPath(), "xpa_host_" + Guid.NewGuid().ToString("N") + ".ps1");
        File.WriteAllText(path, HostScript, new UTF8Encoding(true));
        foreach (var exe in candidates)
        {
            try
            {
                if (Process.Start(PowerShellRunner.StartInfo(exe, path)) is { } proc)
                    return new PowerShellSession(proc, path, connectLine, generation);
            }
            catch (Exception) { }
        }
        try { File.Delete(path); } catch (Exception) { }
        return null;
    }

    /// <summary>Runs one script file. Finished is false when PowerShell ended or did not answer in time; the session
    /// cannot be used again then.</summary>
    public async Task<(PsResult Result, bool Finished)> RunAsync(string scriptPath, string outDir, bool connects, double seconds, CancellationToken ct)
    {
        if (!connects) Runs++;
        var mark = "XPA_DONE_" + Guid.NewGuid().ToString("N");
        var stdout = new StringBuilder();
        var stderr = new StringBuilder();
        static string B64(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s));
        try
        {
            await _proc.StandardInput.WriteLineAsync($"{mark}|{B64(scriptPath)}|{B64(outDir)}|{(connects ? 1 : 0)}");
            await _proc.StandardInput.FlushAsync(CancellationToken.None);
        }
        catch (IOException) { return (PsResult.NotRun("PowerShell ended unexpectedly."), false); }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(seconds));
        var outTask = ReadUntil(_proc.StandardOutput, mark, stdout, cts.Token);
        var errTask = ReadUntil(_proc.StandardError, mark, stderr, cts.Token);
        try
        {
            var code = await outTask;
            var err = await errTask;
            _lastUsed = Stopwatch.GetTimestamp();
            var finished = code is not null && err is not null;
            return (new PsResult
            {
                Stdout = stdout.ToString(), Stderr = stderr.ToString(), ExitCode = finished && int.TryParse(code, out var c) ? c : -1,
            }, finished);
        }
        catch (OperationCanceledException)
        {
            try { await Task.WhenAll(outTask, errTask); } catch (OperationCanceledException) { }
            return (new PsResult { Stdout = stdout.ToString(), Stderr = "Stopped.", ExitCode = -1, TimedOut = true }, false);
        }
    }

    /// <summary>Adds lines to the text until the marker line, and returns what follows the marker, or null when the
    /// stream ended first. The line break the host writes before the marker is not part of the script's output.</summary>
    private static async Task<string?> ReadUntil(StreamReader reader, string mark, StringBuilder text, CancellationToken ct)
    {
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (line.StartsWith(mark + "|", StringComparison.Ordinal))
            {
                if (text.Length > 0) text.Length--;
                return line[(mark.Length + 1)..];
            }
            text.Append(line).Append('\n');
        }
        return null;
    }

    public void Dispose()
    {
        try { if (!_proc.HasExited) _proc.Kill(entireProcessTree: true); } catch (Exception) { }
        _proc.Dispose();
        try { File.Delete(_hostPath); } catch (Exception) { }
    }
}

public sealed partial class PowerShellRunner : IDisposable
{
    // Two, so a report someone asks for need not wait for the background checks. A third script at the same time gets
    // a PowerShell of its own, as every script did before.
    internal const int MaxSessions = 2;
    private static readonly TimeSpan MaxIdle = TimeSpan.FromMinutes(15), MaxAge = TimeSpan.FromHours(1);
    private const string ConnectStart = "Import-Module MilestonePSTools; Connect-Vms ";

    // Before each further script: stop if the connection is gone (the script then runs again in a new PowerShell),
    // and drop what MilestonePSTools remembers, so a report never shows the configuration of an earlier one.
    private const string NextRunStart = "if (-not (Test-VmsConnection)) { throw 'The XProtect connection was lost.' }\nClear-VmsCache\n";

    private readonly object _sessionLock = new();
    private readonly List<PowerShellSession> _idle = new();
    private int _busy, _generation;
    private bool _closed;
    private Timer? _pruner;

    /// <summary>Runs one of the app's own read-only scripts in a PowerShell that is already open and connected, if there
    /// is one, and keeps it for the next. Never use this for a script the AI wrote or one that changes XProtect: those
    /// get a new PowerShell (RunAsync), and so does anything that goes wrong here.</summary>
    public async Task<PsResult> RunReusedAsync(string code, int? timeout = null, CancellationToken ct = default)
    {
        var eol = code.IndexOf('\n');
        if (!settings.ReusePowerShell || eol < 0 || !code.StartsWith(ConnectStart, StringComparison.Ordinal))
            return await RunAsync(code, timeout: timeout, ct: ct);
        var sw = Stopwatch.StartNew();
        var session = TakeSession(code[..eol]);
        if (session is null) return await RunAsync(code, timeout: timeout, ct: ct);

        var seconds = timeout is > 0 ? timeout.Value : settings.ScriptTimeout;
        var reused = session.Runs > 0;
        var keep = false;
        var id = Guid.NewGuid().ToString("N");
        var path = Path.Combine(Path.GetTempPath(), "xpa_" + id + ".ps1");
        var outDir = Path.Combine(Path.GetTempPath(), "xpa_out_" + id);
        try
        {
            Directory.CreateDirectory(outDir);
            async Task<(PsResult Result, bool Finished)> Run(string script, bool connects)
            {
                await File.WriteAllTextAsync(path, script, new UTF8Encoding(true), ct);
                var r = await session.RunAsync(path, outDir, connects, Math.Max(0.1, seconds - sw.Elapsed.TotalSeconds), ct);
                if (r.Result.TimedOut) r.Result.Stderr = $"Stopped after {seconds} seconds.";
                return r;
            }
            var body = code[(eol + 1)..];
            PsResult result;
            bool finished;
            if (reused) (result, finished) = await Run(NextRunStart + body, false);
            else
            {
                (result, finished) = await Run(code[..eol] + "\n", true);
                if (finished && !result.Failed) (result, finished) = await Run(body, false);
                else if (finished && result.ExitCode == 0) result.ExitCode = 1;   // not connected, so there is nothing to report on
            }
            // Only a session whose last script ended cleanly is used again.
            keep = finished && !result.Failed;
            // A script that fails in a new session would fail in a new PowerShell too. One that fails in a used session
            // may only have lost its connection. These scripts only read, so running one again is safe.
            if (result.TimedOut || (finished && (!reused || result.ExitCode == 0)))
            {
                Finish(result, outDir, sw);
                result.Reused = reused;
                return result;
            }
        }
        finally
        {
            ReturnSession(session, keep);
            try { Directory.Delete(outDir, true); } catch (Exception) { }
            try { File.Delete(path); } catch (Exception) { }
        }
        var again = await RunAsync(code, timeout: timeout, ct: ct);
        again.Duration = Math.Round(sw.Elapsed.TotalSeconds, 1);
        return again;
    }

    private PowerShellSession? TakeSession(string connectLine)
    {
        int generation;
        lock (_sessionLock)
        {
            if (_closed || _busy >= MaxSessions) return null;
            Prune();
            _busy++;
            // The most recently used one, so a second session that is no longer needed ages out
            var i = _idle.FindLastIndex(s => s.ConnectLine == connectLine);
            if (i >= 0)
            {
                var s = _idle[i];
                _idle.RemoveAt(i);
                return s;
            }
            while (_idle.Count > 0 && _idle.Count + _busy > MaxSessions) DropIdle(0);
            generation = _generation;
            _pruner ??= new Timer(_ => { lock (_sessionLock) Prune(); }, null, TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));
        }
        PowerShellSession? started = null;
        try { started = PowerShellSession.Start(Candidates(), connectLine, generation); }
        catch (Exception) { }
        if (started is null) lock (_sessionLock) _busy--;
        return started;
    }

    private void ReturnSession(PowerShellSession session, bool keep)
    {
        lock (_sessionLock)
        {
            _busy--;
            if (keep && !_closed && session.Generation == _generation) { _idle.Add(session); return; }
        }
        session.Dispose();
    }

    private void DropIdle(int i)
    {
        _idle[i].Dispose();
        _idle.RemoveAt(i);
    }

    private void Prune()
    {
        for (var i = _idle.Count - 1; i >= 0; i--)
            if (_idle[i].Exited || _idle[i].Idle > MaxIdle || _idle[i].Age > MaxAge) DropIdle(i);
    }

    /// <summary>Closes the open sessions; one that is running a script closes when that ends. Used after connecting and
    /// after a change to XProtect, so the next report starts with a new connection.</summary>
    public void ResetSessions()
    {
        lock (_sessionLock)
        {
            _generation++;
            while (_idle.Count > 0) DropIdle(0);
        }
    }

    internal IReadOnlyList<int> IdleSessionIds { get { lock (_sessionLock) return _idle.Select(s => s.ProcessId).ToList(); } }

    public void Dispose()
    {
        lock (_sessionLock) { _closed = true; _pruner?.Dispose(); }
        ResetSessions();
    }
}
