using System.Collections.Concurrent;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

public sealed partial class Assistant
{
    // ------------------------------------------------------------------ property guard

    private static readonly Regex PipePropRe = new(
        @"^\s*(?<src>(?:Get-Vms\w+|Get-Vms\w+\s+-\w+(?:\s+[^|\s-][^|\s]*)?)[^|]*?)\|\s*" +
        @"(?:(?<mid>[^\n]*?)\|\s*)?" +
        @"(?<cmd>Format-Table|Format-List|Select-Object|Sort-Object|ft|fl|select|sort)\s+(?<args>[^|\n]*)\s*(?:\||$)",
        RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly Regex HashtableRe = new(@"@\{.*?\}");
    private static readonly Regex PropNameRe = new(@"^[A-Za-z_][A-Za-z0-9_]*$");
    private static readonly HashSet<string> NotProps = new(StringComparer.Ordinal)
        { "autosize", "wrap", "first", "last", "unique", "descending", "ascending" };

    /// <summary>Bare property names in a Format-Table/Select-Object argument list.</summary>
    public static List<string> PropNames(string args)
    {
        args = HashtableRe.Replace(args, " ");
        return Regex.Split(args, @"[,\s]+").Select(t => t.Trim('\'', '"')).Where(t => PropNameRe.IsMatch(t)).ToList();
    }

    /// <summary>[(source pipeline, property names used after it)] for simple Get-Vms* | Format-Table a,b,c scripts.</summary>
    public static List<(string Source, List<string> Names)> GuessPropertyChecks(string code)
    {
        var checks = new List<(string, List<string>)>();
        foreach (Match m in PipePropRe.Matches(code))
        {
            if (m.Groups["mid"].Success && m.Groups["mid"].Value.Length > 0) continue;   // filters in between may reshape objects
            var names = PropNames(m.Groups["args"].Value).Where(n => !NotProps.Contains(n.ToLowerInvariant())).ToList();
            if (names.Count > 0) checks.Add((m.Groups["src"].Value.Trim(), names));
        }
        return checks;
    }

    private async Task<List<string>> RealProperties(string source)
    {
        var probe = Preamble() +
                    $"\n($__x = @({source}) | Select-Object -First 1) | Out-Null\n" +
                    "if ($__x) { ($__x | Get-Member -MemberType Properties,NoteProperty | ForEach-Object Name) -join ',' }";
        var r = await Ps.RunAsync(probe, timeout: 60);
        var lines = r.Stdout.Trim().Split('\n');
        var last = lines.Length > 0 ? lines[^1].Trim() : "";
        return last.Split(',').Where(x => x.Length > 0).ToList();
    }

    /// <summary>(unknown property names, real property names) for the first check that has unknown names.</summary>
    public async Task<(List<string> Bad, List<string> Real)> FindBadProperties(string code)
    {
        foreach (var (src, names) in GuessPropertyChecks(code))
        {
            List<string> real;
            try { real = await RealProperties(src); } catch (Exception) { continue; }
            if (real.Count == 0) continue;
            var low = real.Select(r => r.ToLowerInvariant()).ToHashSet();
            var bad = names.Where(n => !low.Contains(n.ToLowerInvariant()) && !n.Contains('*')).ToList();
            if (bad.Count > 0) return (bad, real);
        }
        return (new(), new());
    }

    // ------------------------------------------------------------------ parameter guard

    private readonly ConcurrentDictionary<string, List<string>> _paramCache = new(StringComparer.Ordinal);
    private static readonly HashSet<string> CommonParams = new(StringComparer.Ordinal)
    {
        "verbose", "debug", "erroraction", "warningaction", "informationaction", "errorvariable",
        "warningvariable", "informationvariable", "outvariable", "outbuffer", "pipelinevariable",
        "whatif", "confirm", "progressaction", "ea", "wa", "ia", "ev", "wv", "iv", "ov", "ob", "pv",
        "vb", "db", "wi", "cf", "proga",
    };

    /// <summary>Parameter names and aliases straight from Get-Command (no server connection needed). Cached.</summary>
    private async Task<Dictionary<string, List<string>>> RealParameters(List<string> cmdlets)
    {
        var missing = cmdlets.Where(c => !_paramCache.ContainsKey(c)).ToList();
        if (missing.Count > 0)
        {
            var names = string.Join(",", missing.Select(c => "'" + c.Replace("'", "''") + "'"));
            var probe = "Import-Module MilestonePSTools -ErrorAction Stop\n" +
                        $"foreach ($c in @({names})) {{ $cmd = Get-Command -Name $c -ErrorAction SilentlyContinue\n" +
                        "  if ($cmd) { $p = @($cmd.Parameters.Keys) + @($cmd.Parameters.Values | ForEach-Object { $_.Aliases })\n" +
                        "    'XPA_P|' + $c + '|' + (($p | Where-Object { $_ }) -join ',') } }";
            var r = await Ps.RunAsync(probe, timeout: 90);
            foreach (var line in r.Stdout.Split('\n'))
            {
                if (!line.StartsWith("XPA_P|", StringComparison.Ordinal)) continue;
                var parts = line.TrimEnd('\r').Split('|', 3);
                if (parts.Length == 3)
                    _paramCache[parts[1]] = parts[2].Split(',').Where(x => x.Length > 0).Select(x => x.ToLowerInvariant()).ToList();
            }
        }
        return cmdlets.Where(_paramCache.ContainsKey).ToDictionary(c => c, c => _paramCache[c]);
    }

    /// <summary>{cmdlet: (bad, real)} for parameters that do not exist (an unambiguous abbreviation is allowed).</summary>
    public async Task<Dictionary<string, (List<string> Bad, List<string> Real)>> FindBadParameters(string code)
    {
        var o = new Dictionary<string, (List<string>, List<string>)>(StringComparer.Ordinal);
        var used = Safety.UsedParams(code, Index);
        if (used.Count == 0) return o;
        Dictionary<string, List<string>> real;
        try { real = await RealParameters(used.Keys.OrderBy(k => k, StringComparer.Ordinal).ToList()); }
        catch (Exception) { return o; }
        foreach (var (cmd, ps) in used)
        {
            if (!real.TryGetValue(cmd, out var names) || names.Count == 0) continue;
            var bad = new List<string>();
            foreach (var p in ps.OrderBy(x => x, StringComparer.Ordinal))
            {
                var low = p.ToLowerInvariant();
                if (names.Contains(low)) continue;
                if (names.Count(n => n.StartsWith(low, StringComparison.Ordinal)) == 1) continue;
                bad.Add(p);
            }
            if (bad.Count > 0) o[cmd] = (bad, names.Where(n => !CommonParams.Contains(n)).ToList());
        }
        return o;
    }

    // ------------------------------------------------------------------ syntax guard

    private const string SyntaxProbe =
        "$code = [Console]::In.ReadToEnd()\n" +
        "$tokens = $null; $errors = $null\n" +
        "[void][System.Management.Automation.Language.Parser]::ParseInput($code, [ref]$tokens, [ref]$errors)\n" +
        "foreach ($e in $errors) { 'XPA_SYN|' + $e.Extent.StartLineNumber + '|' + $e.Message }\n" +
        "'XPA_SYN_DONE'";

    /// <summary>PowerShell's own parser on the script (nothing runs). Empty when it parses, or when the check itself
    /// could not run.</summary>
    public async Task<List<string>> FindSyntaxErrors(string code)
    {
        if (code.Trim().Length == 0) return new();
        var r = await Ps.RunAsync(SyntaxProbe, stdin: code, timeout: 30);
        if (!r.Stdout.Contains("XPA_SYN_DONE")) return new();
        var errs = new List<string>();
        foreach (var line in r.Stdout.Split('\n'))
        {
            if (!line.StartsWith("XPA_SYN|", StringComparison.Ordinal)) continue;
            var parts = line.Split('|', 3);
            if (parts.Length == 3) errs.Add($"line {parts[1]}: {parts[2].Trim()}");
        }
        return errs.Take(8).ToList();
    }
}
