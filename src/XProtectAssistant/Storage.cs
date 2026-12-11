using System.Text.RegularExpressions;

namespace XProtectAssistant;

/// <summary>Changing a storage profile always needs an explicit target; creating one needs its settings.</summary>
public static class StorageRules
{
    private const RegexOptions I = RegexOptions.IgnoreCase;
    private static readonly Regex StorageWordsRe = new(@"\b(storage|storages|retention|retain|retaining|archive|archiving)\b", I);
    private static readonly Regex ChangeWordsRe = new(
        @"\b(change|set|update|modify|edit|increase|decrease|extend|reduce|shorten|lengthen|raise|lower|rename|" +
        @"delete|remove|add|create|enable|disable|configure|adjust|switch|move)\b", I);
    private static readonly string[] FuzzyWords = { "storage", "retention", "retain", "archive", "archiving" };
    private static readonly Regex SizeRe = new(@"\b\d+(?:\.\d+)?\s*(?:gb|tb|mb|gig|gigs|terabytes?|gigabytes?)\b", I);
    private static readonly Regex DaysRe = new(@"\b\d+\s*(?:days?|weeks?|hours?|hrs?)\b", I);
    public static readonly Regex CreateStorageRe = new(
        @"\b(?:create|make|set\s*up|add|build)\s+(?:a\s+|an\s+|another\s+)?(?:new\s+)?(?:storage|archive)\b" +
        @"|\bnew\s+(?:storage|archive)\b", I);
    private static readonly Regex PathRe = new(@"(?:\b[A-Za-z]:[\\/]|\\\\[\w.-]+\\)");
    private static readonly Regex StorageNameRe = new(
        @"\b(?:called|named)\s+['""]?([\w][\w .-]{0,40}?)['""]?(?=\s+(?:and|on|with|for|in|at)\b|[,.]|$)", I);
    private static readonly Regex LongWords = new(@"[a-z]{6,}");

    public const string DiscoverPs = """

        $ErrorActionPreference = 'Stop'
        $rows = @()
        foreach ($rs in Get-VmsRecordingServer) {
            foreach ($st in @(Get-VmsStorage -RecordingServer $rs)) {
                $rows += [pscustomobject]@{ Name = [string]$st.Name; RecordingServer = [string]$rs.Name; Id = [string]$st.Id; IsDefault = [bool]$st.IsDefault; Path = [string]$st.DiskPath }
            }
        }
        'XPA_JSON|' + (ConvertTo-Json -InputObject @($rows) -Compress)
        """;

    public const string DiscoverPsFallback = """

        $ErrorActionPreference = 'Stop'
        $rows = @(Get-VmsStorage | ForEach-Object { [pscustomobject]@{ Name = [string]$_.Name; RecordingServer = ''; Id = [string]$_.Id; IsDefault = [bool]$_.IsDefault } })
        'XPA_JSON|' + (ConvertTo-Json -InputObject @($rows) -Compress)
        """;

    /// <summary>Python difflib's SequenceMatcher.ratio() for short words.</summary>
    public static double Ratio(string a, string b)
    {
        static int Matches(string a, int alo, int ahi, string b, int blo, int bhi)
        {
            int besti = alo, bestj = blo, bestk = 0;
            for (var i = alo; i < ahi; i++)
                for (var j = blo; j < bhi; j++)
                {
                    var k = 0;
                    while (i + k < ahi && j + k < bhi && a[i + k] == b[j + k]) k++;
                    if (k > bestk) { besti = i; bestj = j; bestk = k; }
                }
            if (bestk == 0) return 0;
            return bestk + Matches(a, alo, besti, b, blo, bestj) + Matches(a, besti + bestk, ahi, b, bestj + bestk, bhi);
        }
        var total = a.Length + b.Length;
        return total == 0 ? 1.0 : 2.0 * Matches(a, 0, a.Length, b, 0, b.Length) / total;
    }

    /// <summary>True for storage wording, including typos such as 'rentention', or a size plus a time span.</summary>
    public static bool MentionsStorage(string text)
    {
        if (StorageWordsRe.IsMatch(text)) return true;
        foreach (Match w in LongWords.Matches(text.ToLowerInvariant()))
            if (FuzzyWords.Any(f => Ratio(w.Value, f) >= 0.8)) return true;
        return SizeRe.IsMatch(text) && DaysRe.IsMatch(text);
    }

    /// <summary>A change to an EXISTING storage profile, so the user must pick which one.</summary>
    public static bool WantsStorageChange(string? text)
    {
        text ??= "";
        if (CreateStorageRe.IsMatch(text)) return false;
        return MentionsStorage(text) && ChangeWordsRe.IsMatch(text);
    }

    /// <summary>Recording server named in the request by full name or short host name.</summary>
    public static bool ServerNamed(string rsName, string lowText)
    {
        if (string.IsNullOrEmpty(rsName)) return false;
        var full = rsName.ToLowerInvariant();
        var shortName = full.Split('.')[0];
        return lowText.Contains(full) || Regex.IsMatch(lowText, @"(?<![\w-])" + Regex.Escape(shortName) + @"(?![\w-])");
    }

    public static (StorageTarget? Chosen, List<StorageTarget> Options) Resolve(List<StorageTarget> rows, string text)
    {
        var low = text.ToLowerInvariant();
        var onServer = rows.Where(r => ServerNamed(r.RecordingServer, low)).ToList();
        if (onServer.Count > 0) rows = onServer;
        var named = rows.Where(r => r.Name.Length > 0 && low.Contains(r.Name.ToLowerInvariant())).ToList();
        if (named.Count > 0)
        {
            var byServer = named.Where(r => r.RecordingServer.Length > 0 && low.Contains(r.RecordingServer.ToLowerInvariant())).ToList();
            if (byServer.Count > 0) named = byServer;
            return named.Count == 1 ? (named[0], new()) : (null, named);
        }
        return (null, rows);
    }

    /// <summary>For "create a new storage profile ..." the app asks for what a storage profile needs and the user did
    /// not give, with suggestions from the real system. Null when nothing is missing.</summary>
    public static string? CreateQuestions(string text, List<StorageTarget> rows)
    {
        var missingDays = !DaysRe.IsMatch(text);
        var missingSize = !SizeRe.IsMatch(text);
        var missingPath = !PathRe.IsMatch(text);
        var servers = rows.Select(r => r.RecordingServer).Where(r => r.Length > 0).Distinct().OrderBy(r => r, StringComparer.Ordinal).ToList();
        var low = text.ToLowerInvariant();
        var serverNamed = servers.Where(sv => ServerNamed(sv, low)).ToList();
        var missingServer = servers.Count > 1 && serverNamed.Count == 0;
        if (!(missingDays || missingSize || missingPath || missingServer)) return null;
        var m = StorageNameRe.Match(text);
        var name = m.Success ? m.Groups[1].Value.Trim() : "";
        var target = serverNamed.Count > 0 ? serverNamed[0] : servers.Count == 1 ? servers[0] : "";
        var bas = rows.FirstOrDefault(r => r.IsDefault && (target.Length == 0 || r.RecordingServer == target))
                  ?? rows.FirstOrDefault(r => target.Length == 0 || r.RecordingServer == target);
        var qs = new List<string>();
        if (missingServer) qs.Add("Which recording server should it go on? Options: " + string.Join(", ", servers) + ".");
        if (missingPath)
        {
            if (bas is not null && bas.Path.Length > 0)
            {
                var folder = bas.Path.TrimEnd('\\', '/');
                qs.Add($"Which folder should it record to? Suggest {folder}\\{(name.Length > 0 ? name : "NewStorage")} " +
                       $"(the same drive as '{bas.Name}', which uses {folder}). Check the drive has room.");
            }
            else qs.Add("Which folder should it record to (a local path such as D:\\MediaDatabase or a UNC share)?");
        }
        if (missingDays) qs.Add("How long should recordings be kept? Suggest 7 days.");
        if (missingSize) qs.Add("What is the maximum size? Suggest 100 GB.");
        var head = "Before I create the storage profile" + (name.Length > 0 ? " " + PyRepr(name) : "") +
                   (target.Length > 0 && !missingServer ? " on " + target : "") + ", I need a few details:";
        var lines = new List<string> { head, "" };
        lines.AddRange(qs.Select((q, i) => $"{i + 1}. {q}"));
        lines.AddRange(new[] { "", "Reply with your values, or say \"use the suggestions\". Nothing has been changed." });
        return string.Join("\n", lines);
    }

    /// <summary>Python's repr() of a plain string, as the original wording used it.</summary>
    private static string PyRepr(string s) =>
        s.Contains('\'') && !s.Contains('"') ? "\"" + s + "\"" : "'" + s.Replace("\\", "\\\\").Replace("'", "\\'") + "'";
}
