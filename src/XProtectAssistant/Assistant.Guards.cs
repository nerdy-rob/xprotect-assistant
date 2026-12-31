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
        if (ViewOnly) return (new(), new());   // it runs part of the script before the whole is checked for a phone
        foreach (var (src, names) in GuessPropertyChecks(code))
        {
            // The check runs this part of the script before anyone approves it, so it must be one plain read.
            if (src.IndexOfAny(new[] { '\n', ';' }) >= 0 || Safety.ClassifyScript(src, Index).Count > 0) continue;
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

    // ------------------------------------------------------------------ syntax and command guard

    // Names that are not Verb-Noun are looked up, to tell a program or alias from a word PowerShell does not know.
    private const string ScriptProbe =
        "$code = [Console]::In.ReadToEnd()\n" +
        "$tokens = $null; $errors = $null\n" +
        "$ast = [System.Management.Automation.Language.Parser]::ParseInput($code, [ref]$tokens, [ref]$errors)\n" +
        "foreach ($e in $errors) { 'XPA_SYN|' + $e.Extent.StartLineNumber + '|' + $e.Message }\n" +
        "foreach ($f in $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.FunctionDefinitionAst] }, $true)) { 'XPA_FUN|' + $f.Name }\n" +
        // Dot-sourcing something worked out while it runs ('. $x') has no name to check; '&' is caught by Safety.
        "if ($ast.FindAll({ $args[0] -is [System.Management.Automation.Language.CommandAst] -and $args[0].InvocationOperator -eq 'Dot' -and -not $args[0].GetCommandName() }, $true)) { 'XPA_CMD|1|code chosen while the script runs' }\n" +
        // A method can also be called by its name as text: ForEach-Object Delete, $x.'Delete'(), $x.$name(). Safety only sees
        // .Delete(). ForEach-Object Name reads a property, so a plain name only counts when it sounds like an action.
        "$act = '^(?!address|setting|runn)(save|update|delete|remove|add|set|clear|invoke|start|stop|kill|create|execute|run|move|copy|change|enable|disable|reset|restart|send|trigger|close|rename|write|import|replace|assign)(?!.*(time|date|ed|count|name|id)$)'\n" +
        "foreach ($m in $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.InvokeMemberExpressionAst] }, $true)) {\n" +
        "  if ($m.Member -isnot [System.Management.Automation.Language.StringConstantExpressionAst] -or $m.Member.StringConstantType -ne 'BareWord') { 'XPA_CMD|1|a method by name' }\n" +
        "}\n" +
        "foreach ($c in $ast.FindAll({ $args[0] -is [System.Management.Automation.Language.CommandAst] -and $args[0].GetCommandName() -in 'ForEach-Object', 'foreach', '%' }, $true)) {\n" +
        "  $for = ''; $given = 0\n" +
        "  foreach ($e in @($c.CommandElements | Select-Object -Skip 1)) {\n" +
        "    if ($e -is [System.Management.Automation.Language.CommandParameterAst]) {\n" +
        "      $for = $e.ParameterName; if (-not $e.Argument) { if ($for -match '^(verbose|vb|debug|db|whatif|wi|confirm|cf|asjob|usenewrunspace)$') { $for = '' }; continue }\n" +
        "      $e = $e.Argument\n" +
        "    }\n" +
        "    $was = $for; $for = ''\n" +
        "    if ($e -is [System.Management.Automation.Language.ScriptBlockExpressionAst] -or ($was -and $was -notmatch '^(m|arg)')) { continue }\n" +
        "    $given++\n" +
        "    if ($given -gt 1 -or $was -match '^arg' -or $e -isnot [System.Management.Automation.Language.StringConstantExpressionAst] -or $e.Value -match $act) { 'XPA_CMD|1|a method by name' }\n" +
        "  }\n" +
        "}\n" +
        "$names = @($ast.FindAll({ $args[0] -is [System.Management.Automation.Language.CommandAst] }, $true) | ForEach-Object { $_.GetCommandName() } | Where-Object { $_ } | Sort-Object -Unique)\n" +
        "foreach ($n in $names) {\n" +
        "  $known = ($n -match '^[A-Za-z]+-\\w+$') -or [bool](Get-Command -Name ([WildcardPattern]::Escape($n)) -ErrorAction SilentlyContinue)\n" +
        "  'XPA_CMD|' + [int]$known + '|' + ($n -replace '\\s+', ' ')\n" +
        "}\n" +
        "'XPA_SYN_DONE'";

    /// <summary>What PowerShell's own parser says about a script. Bare: commands not written as Verb-Noun that need
    /// approval. Missing: those of them that do not exist on this PC. Checked: false when the check could not run.</summary>
    public sealed record ScriptCheck(List<string> Syntax, List<string> Bare, List<string> Missing, bool Checked)
    {
        /// <summary>Reasons to ask for approval, on top of Safety.ClassifyScript.</summary>
        public IEnumerable<string> Reasons =>
            Checked ? Bare.Except(Missing).Select(b => $"runs {b}") : new[] { "its commands could not be checked" };
    }

    /// <summary>Parses the script without running it: syntax errors, and the commands it calls.</summary>
    public async Task<ScriptCheck> CheckScript(string code)
    {
        if (code.Trim().Length == 0) return new(new(), new(), new(), true);
        var r = await Ps.RunAsync(ScriptProbe, stdin: code, timeout: 60);
        return ReadCheck(r.Stdout);
    }

    internal static ScriptCheck ReadCheck(string output)
    {
        var errs = new List<string>();
        var functions = new List<string>();
        var commands = new List<(string Name, bool Known)>();
        var done = false;
        foreach (var line in output.Split('\n').Select(l => l.TrimEnd('\r')))
        {
            var parts = line.Split('|', 3);
            if (line == "XPA_SYN_DONE") done = true;
            else if (parts[0] == "XPA_SYN" && parts.Length == 3) errs.Add($"line {parts[1]}: {parts[2].Trim()}");
            else if (parts[0] == "XPA_FUN" && parts.Length == 2) functions.Add(parts[1]);
            else if (parts[0] == "XPA_CMD" && parts.Length == 3) commands.Add((parts[2], parts[1] == "1"));
        }
        if (!done) return new(new(), new(), new(), false);
        var bare = Safety.BareCommands(commands.Select(c => c.Name), functions);
        // In a script that does not parse, stray words look like commands.
        var missing = errs.Count > 0 ? new List<string>() : bare.Where(b => commands.Any(c => c.Name == b && !c.Known)).ToList();
        return new(errs.Take(8).ToList(), bare, missing, true);
    }
}
