using System.Text;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

/// <summary>Server-side safety net: never trust the model's requires_approval flag alone.</summary>
public static class Safety
{
    private const RegexOptions I = RegexOptions.IgnoreCase;

    private static readonly HashSet<string> SensitiveReads = new(StringComparer.Ordinal)
        { "get-vmshardwarepassword", "get-hardwarepassword", "get-vmstoken", "get-token" };

    private static readonly HashSet<string> ReadOnlyCmdlets = new(StringComparer.Ordinal)
    {
        "import-module", "connect-vms", "disconnect-vms",
        "select-object", "where-object", "sort-object", "measure-object",
        "group-object", "foreach-object", "compare-object",
        "format-table", "format-list", "out-string", "out-host", "out-null",
        "convertto-json", "convertfrom-json", "convertto-csv",
        "write-output", "write-host", "write-error", "write-warning", "write-verbose", "write-information",
        "write-debug", "write-progress", "test-path", "join-path", "split-path",
    };

    public static readonly Regex CmdletRe = new(@"\b([A-Za-z]+)-([A-Za-z]\w*)\b");

    // Static members that cannot change anything on the system (pure functions, constants, reflection reads).
    private static readonly Regex SafeStaticRe = new(
        @"\[(?:system\.)?(?:guid|datetime|datetimeoffset|timespan|math|string|int|int32|int64|double|convert|bitconverter)\]::\w+" +
        @"|\[(?:system\.)?appdomain\]::currentdomain\b" +
        @"|\[VideoOS\.Platform\.Kind\]::\w+(?![\w(])", I);

    private static readonly (Regex Re, string Label)[] DangerPatterns =
    {
        (new(@"\b(invoke-expression|iex|add-type|downloadstring|downloadfile|net\.webclient)\b", I | RegexOptions.Multiline), "dynamic or remote code execution"),
        (new(@"::", I | RegexOptions.Multiline), "static .NET method call"),
        (new(@"(^|[;|{(\s])&\s*[\w'""$(.]", I | RegexOptions.Multiline), "call operator"),
        (new(@"\b(cmd|cmd\.exe|powershell|pwsh|wscript|cscript)\b", I | RegexOptions.Multiline), "launches another process"),
        (new(@"(?<![-=<])>{1,2}", I | RegexOptions.Multiline), "output redirection"),
        (new(@"\.\s*(?!add(?:hours|minutes|days|seconds|milliseconds|months|years|ticks)\b)(save|update|delete|remove|add|set|clear|invoke|start|stop|kill|create|execute|run|move|copy)\w*\s*\(", I | RegexOptions.Multiline), "mutating method call"),
        (new(@"\$[\w:]+(?:\.\w+)+\s*[-+*/]?=(?!=)", I | RegexOptions.Multiline), "property assignment"),
    };

    private static readonly Regex FunctionDefRe = new(@"\b(?:function|filter)\s+([A-Za-z]+-[A-Za-z]\w*)", I);

    /// <summary>Remove comments and blank out single-quoted strings, walking the script like PowerShell does.
    /// A regex cannot do this safely: an apostrophe in a comment ("# the camera's name") would start a fake string
    /// that hides the real code after it. Double-quoted strings are kept as their $(...) parts only, because those
    /// run code, unless blankDouble blanks them entirely.</summary>
    public static string StripLiterals(string code, bool blankDouble = false)
    {
        var o = new StringBuilder(code.Length);
        int i = 0, n = code.Length;
        bool At(int k, string s) => k + s.Length <= n && string.CompareOrdinal(code, k, s, 0, s.Length) == 0;
        while (i < n)
        {
            var c = code[i];
            if (At(i, "<#"))
            {
                var end = code.IndexOf("#>", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 2;
                o.Append(' ');
            }
            else if (c == '#')
            {
                var end = code.IndexOf('\n', i);
                i = end < 0 ? n : end;
            }
            else if (At(i, "@'") && i + 2 < n && (code[i + 2] == '\n' || code[i + 2] == '\r'))
            {
                var end = code.IndexOf("\n'@", i + 2, StringComparison.Ordinal);
                i = end < 0 ? n : end + 3;
                o.Append("''");
            }
            else if (c == '\'')
            {
                var j = i + 1;
                while (j < n)
                {
                    if (code[j] == '\'')
                    {
                        if (j + 1 < n && code[j + 1] == '\'') { j += 2; continue; }
                        break;
                    }
                    j++;
                }
                i = j + 1;
                o.Append("''");
            }
            else if (c == '"')
            {
                var j = i + 1;
                var subs = new List<string>();
                while (j < n && code[j] != '"')
                {
                    if (code[j] == '`') { j += 2; continue; }
                    if (At(j, "$("))
                    {
                        int depth = 0, k = j + 1;
                        while (k < n)
                        {
                            if (code[k] == '(') depth++;
                            else if (code[k] == ')') { depth--; if (depth == 0) break; }
                            k++;
                        }
                        subs.Add(code.Substring(j, Math.Min(k + 1, n) - j));
                        j = k + 1;
                        continue;
                    }
                    j++;
                }
                o.Append(blankDouble ? "''" : "\"\"" + (subs.Count > 0 ? " " + string.Join(" ; ", subs) : ""));
                i = j + 1;
            }
            else
            {
                o.Append(c);
                i++;
            }
        }
        return o.ToString();
    }

    private static readonly Regex OutDirStringRe = new(
        @"((?:-(?:Path|LiteralPath|FilePath)\s+)|(?:=\s*))""\$env:XPA_OUT_DIR(?:[\\/][^""$`]*)?""", I);
    private static readonly Regex OutDirVarRe = new(@"\$(\w+)\s*=\s*\(?\s*(?:Join-Path\s+(?:-Path\s+)?)?\$env:XPA_OUT_DIR\b", I);
    private static readonly Regex WriterRe = new(@"\b(Export-Csv|Set-Content|Out-File|Add-Content|Export-Clixml)\b([^\n;|]*)", I);
    private static readonly Regex WriterPathRe = new(@"-(?:Path|LiteralPath|FilePath)\s+(\(?\s*(?:Join-Path\s+(?:-Path\s+)?)?\$[\w:]+)", I);
    private static readonly Regex JoinPathPrefix = new(@"^\(?\s*(?:Join-Path\s+(?:-Path\s+)?)?", I);

    /// <summary>File-writing cmdlets whose every use writes into the app's own temporary output folder
    /// ($env:XPA_OUT_DIR, directly or through a variable set from it). Those files are downloads, not changes.</summary>
    public static HashSet<string> WritesOnlyToOutDir(string scan)
    {
        var fromOut = OutDirVarRe.Matches(scan).Select(m => m.Groups[1].Value.ToLowerInvariant()).ToList();
        var safeVars = fromOut.ToHashSet(StringComparer.Ordinal);
        foreach (var v in safeVars.ToList())
        {
            var total = Regex.Matches(scan, @"\$" + Regex.Escape(v) + @"\s*[-+]?=(?!=)", I).Count;
            if (total != fromOut.Count(x => x == v)) safeVars.Remove(v);
        }
        var ok = new Dictionary<string, bool>(StringComparer.Ordinal);
        foreach (Match w in WriterRe.Matches(scan))
        {
            var key = w.Groups[1].Value.ToLowerInvariant();
            var m = WriterPathRe.Match(w.Groups[2].Value);
            var good = false;
            if (m.Success)
            {
                var target = JoinPathPrefix.Replace(m.Groups[1].Value, "", 1).ToLowerInvariant();
                good = target == "$env:xpa_out_dir" || safeVars.Contains(target.TrimStart('$'));
            }
            ok[key] = ok.GetValueOrDefault(key, true) && good;
        }
        return ok.Where(kv => kv.Value).Select(kv => kv.Key).ToHashSet(StringComparer.Ordinal);
    }

    /// <summary>Reasons the script is NOT provably read-only. Empty = looks read-only.</summary>
    public static List<string> ClassifyScript(string code, CommandIndex index)
    {
        var reasons = new List<string>();
        code = OutDirStringRe.Replace(code, m => m.Groups[1].Value + "$env:XPA_OUT_DIR");
        var scan = StripLiterals(code);
        scan = SafeStaticRe.Replace(scan, "SAFESTATIC");
        var ownFunctions = FunctionDefRe.Matches(scan).Select(m => m.Groups[1].Value.ToLowerInvariant()).ToHashSet(StringComparer.Ordinal);
        var outDirWriters = WritesOnlyToOutDir(scan);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (Match m in CmdletRe.Matches(scan))
        {
            var verb = m.Groups[1].Value;
            var name = $"{verb}-{m.Groups[2].Value}";
            var key = name.ToLowerInvariant();
            if (!seen.Add(key)) continue;
            if (SensitiveReads.Contains(key)) { reasons.Add($"{name} returns credentials or tokens"); continue; }
            if (verb.Equals("get", StringComparison.OrdinalIgnoreCase) || ReadOnlyCmdlets.Contains(key)) continue;
            if (index.ReadOnlyIndex.Contains(key) || ownFunctions.Contains(key) || outDirWriters.Contains(key)) continue;
            reasons.Add($"uses {name}");
        }
        foreach (var (re, label) in DangerPatterns)
            if (re.IsMatch(scan)) reasons.Add(label);
        return reasons;
    }

    private static readonly Regex AddMemberRe = new(@"\bAdd-(?:VmsRoleMember|User)\b", I);
    private static readonly Regex AdminRoleRe = new(@"\bAdministrators?\b|\bRoleType\b[^\n;|]*Admin", I);

    /// <summary>Adds members to a role and mentions the Administrators role.</summary>
    public static bool AddsAdministrator(string code) => AddMemberRe.IsMatch(StripLiterals(code)) && AdminRoleRe.IsMatch(code);

    /// <summary>Vms-style cmdlets that are not in the official index (likely invented by the model).</summary>
    public static List<string> FindUnknownCommands(string code, CommandIndex index)
    {
        var bad = new List<string>();
        if (index.Names.Count == 0) return bad;
        foreach (Match m in CmdletRe.Matches(StripLiterals(code)))
        {
            var name = $"{m.Groups[1].Value}-{m.Groups[2].Value}";
            if (m.Groups[2].Value.StartsWith("vms", StringComparison.OrdinalIgnoreCase) &&
                !index.Known.Contains(name.ToLowerInvariant()) && !bad.Contains(name))
                bad.Add(name);
        }
        return bad;
    }

    private static readonly Regex VerbNounRe = new(@"^[A-Za-z]+-[A-Za-z]\w*$");

    // PowerShell's built-in short names for commands that only read, shape or print.
    private static readonly HashSet<string> ReadOnlyAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        "where", "?", "select", "sort", "foreach", "%", "group", "measure", "compare", "diff", "ft", "fl", "fw", "oh",
        "gm", "gci", "ls", "dir", "gi", "gc", "cat", "type", "gp", "gcm", "gsv", "gps", "ps", "gv", "gl", "pwd",
        "echo", "write", "sls",
    };

    /// <summary>Commands not written as Verb-Noun, which the other checks cannot see: programs (shutdown), short names
    /// of commands that change things (del, kill) and words PowerShell does not know. The names come from PowerShell's
    /// own parser (see CheckScript).</summary>
    public static List<string> BareCommands(IEnumerable<string> commands, IEnumerable<string> ownFunctions)
    {
        var own = ownFunctions.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return commands.Where(c => !VerbNounRe.IsMatch(c) && !ReadOnlyAliases.Contains(c) && !own.Contains(c))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    private static readonly HashSet<string> PsOperators = new(StringComparer.Ordinal)
    {
        "eq", "ne", "gt", "ge", "lt", "le", "like", "notlike", "match", "notmatch", "contains", "notcontains",
        "in", "notin", "replace", "split", "join", "and", "or", "not", "xor", "is", "isnot", "as", "f", "band",
        "bor", "bxor", "bnot", "shl", "shr", "ceq", "cne", "ieq", "ine", "clike", "ilike", "cmatch", "imatch",
        "creplace", "ireplace", "csplit", "isplit", "ccontains", "icontains", "cin", "iin",
    };
    private static readonly Regex CallRe = new(@"(?<![\w$.-])([A-Za-z]+-[A-Za-z]\w*)(?![\w-])([^|;\n{}]*)");
    private static readonly Regex ParamTokenRe = new(@"(?<![\w$.-])-([A-Za-z][A-Za-z0-9]*)(?=[\s:]|$)");
    private static readonly Regex InnerParens = new(@"\([^()]*\)");

    /// <summary>{MilestonePSTools cmdlet: parameter names used} (string contents and operators ignored).</summary>
    public static Dictionary<string, HashSet<string>> UsedParams(string code, CommandIndex index)
    {
        var scan = StripLiterals(code, blankDouble: true);
        var used = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (Match m in CallRe.Matches(scan))
        {
            var name = m.Groups[1].Value;
            var canonical = index.AliasToName.GetValueOrDefault(name.ToLowerInvariant())
                            ?? index.Names.FirstOrDefault(n => n.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (canonical is null) continue;
            foreach (Match p in ParamTokenRe.Matches(InnerParens.Replace(m.Groups[2].Value, " ")))
            {
                var pn = p.Groups[1].Value;
                if (PsOperators.Contains(pn.ToLowerInvariant())) continue;
                if (!used.TryGetValue(canonical, out var set)) used[canonical] = set = new(StringComparer.Ordinal);
                set.Add(pn);
            }
        }
        return used;
    }
}
