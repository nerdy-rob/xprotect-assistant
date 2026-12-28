using System.Globalization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

public sealed record Report(string Id, string Label, string Group, bool Pinned, bool Changes, int Timeout,
                            string Explanation, JsonArray Params, string Script)
{
    /// <summary>An action that first lists what it will change (see Get-PlanId in _common.ps1).</summary>
    public bool Preview { get; init; }
    /// <summary>Its button runs it at once with the default inputs; the inputs are offered under All reports.</summary>
    public bool Direct { get; init; }
    /// <summary>Has an input that must be filled in and has no default, so it cannot run from a chat message alone.</summary>
    public bool NeedsInput => Params.Any(p => ModelReply.Truthy(p?["required"]) && p?["default"] is null && p?["default_hours"] is null);
}

/// <summary>Quick reports: fixed read-only scripts that skip the model (data/reports.json and data/reports/*.ps1).</summary>
public sealed class ReportCatalog
{
    public List<string> Groups { get; } = new();
    public Dictionary<string, Report> Reports { get; } = new(StringComparer.Ordinal);
    public List<string> Order { get; } = new();
    public string CommonPs { get; private set; } = "";
    public string GlancePs { get; private set; } = "";
    /// <summary>What the built-in model is told when it chooses a report (data/report_chooser.txt).</summary>
    public string ChooserPrompt { get; private set; } = "";
    /// <summary>The reports and actions it may choose from.</summary>
    public List<string> ChooserIds { get; } = new();
    public Dictionary<string, string> OptionScripts { get; } = new(StringComparer.Ordinal);

    public static ReportCatalog Load(string dataDir)
    {
        var cat = new ReportCatalog();
        var meta = JsonNode.Parse(File.ReadAllText(Path.Combine(dataDir, "reports.json")))!.AsObject();
        foreach (var g in meta["groups"]!.AsArray()) cat.Groups.Add((string)g!);
        foreach (var r in meta["reports"]!.AsArray())
        {
            var id = (string)r!["id"]!;
            var script = File.ReadAllText(Path.Combine(dataDir, "reports", id + ".ps1"));
            var rep = new Report(id, (string)r["label"]!, (string?)r["group"] ?? "", (bool?)r["pinned"] ?? false,
                (bool?)r["changes"] ?? false, (int?)r["timeout"] ?? 120, (string)r["explanation"]!,
                (r["params"] as JsonArray)?.DeepClone().AsArray() ?? new JsonArray(), script)
            {
                Preview = (bool?)r["preview"] ?? false, Direct = (bool?)r["direct"] ?? false,
            };
            cat.Reports[id] = rep;
            cat.Order.Add(id);
        }
        cat.CommonPs = File.ReadAllText(Path.Combine(dataDir, "reports", "_common.ps1"));
        cat.GlancePs = File.ReadAllText(Path.Combine(dataDir, "reports", "_glance.ps1"));
        foreach (var f in Directory.GetFiles(Path.Combine(dataDir, "options"), "*.ps1"))
            cat.OptionScripts[Path.GetFileNameWithoutExtension(f)] = File.ReadAllText(f);
        cat.ChooserPrompt = File.ReadAllText(Path.Combine(dataDir, "report_chooser.txt")).Replace("\r\n", "\n").Trim();
        foreach (Match m in Regex.Matches(cat.ChooserPrompt, @"^- (\w+):", RegexOptions.Multiline)) cat.ChooserIds.Add(m.Groups[1].Value);
        return cat;
    }

    /// <summary>The report named in a reply such as {"report": "storage"}; null for "none" and anything else.</summary>
    public string? ChosenReport(string? reply)
    {
        var m = Regex.Match(reply ?? "", "\"report\"\\s*:\\s*\"(\\w+)\"");
        return m.Success && ChooserIds.Contains(m.Groups[1].Value) && Reports.ContainsKey(m.Groups[1].Value) ? m.Groups[1].Value : null;
    }

    private const RegexOptions I = RegexOptions.IgnoreCase;
    private static readonly Regex Edit = new(@"\b(set|change|update|modify|increase|decrease|reduce|extend|shorten|delete|remove|rename|move|" +
        @"enable|disable|create|new|add|send|trigger|acknowledge|close|assign|restart|replace|lock|unlock|" +
        @"import|restore|reset|turn\s+(?:on|off)|switch\s+(?:on|off))\b", I);
    private static readonly Regex Breakdown = new(@"\b(breakdown|break\s+down|summary|summari[sz]e|count|counts|how\s+many|group|grouped|" +
        @"distribution|split|chart|graph|per|by|each|list|show|report)\b", I);
    private static readonly Regex Chart = new(@"\b(chart|charts|graph|graphs|plot|visuali[sz]e|visuali[sz]ation|dashboard|how\s+full|" +
        @"used\s+(?:vs\.?|versus|against|and)|usage|free\s+space|space\s+left)\b", I);
    private static readonly Regex StorageRe = new(@"\b(storage|storages|disk|disks|drive|drives|space|capacity|full|archive|archives)\b", I);
    private static readonly Regex Recorder = new(@"\b(recorders?|recording\s+servers?)\b", I);

    // The health reports show how things are now, so a question about the past is not theirs.
    private static readonly Regex Past = new(@"\b(was|were|yesterday|last|past|ago|how\s+long|since|overnight)\b", I);

    private static bool M(string t, string pattern) => Regex.IsMatch(t, pattern, I);

    /// <summary>The read-only report a chat message asks for, or null. Requests to change anything never match,
    /// and quick actions only run from their buttons.</summary>
    public static string? MatchReport(string? text)
    {
        var t = text ?? "";
        return Edit.IsMatch(t) ? null : ReportFor(t);
    }

    /// <summary>The read-only report some words are about, without the check for requests to change something.</summary>
    internal static string? ReportFor(string t)
    {
        if (M(t, @"\bcameras?\s+report\b|\breport\s+(?:on|of|for)\s+(?:all\s+)?(?:the\s+|my\s+)?cameras\b")) return "camera_report";
        if (M(t, @"\b(?:not|aren'?t|isn'?t)\s+recording\b|\brecording\s+(?:is\s+|are\s+)?(?:(?:switched|turned)\s+)?(?:off|disabled)\b|\brecording\s+status\b"))
            return "recording";
        if (M(t, @"\bcameras?'?s?\s+clocks?\b|\bclocks?\b.*\bcameras?\b|\bcameras?\b.*\bwrong\s+time\b")) return "clocks";
        if (M(t, @"\bevery\s+camera\s+recording\b|\b(?:never|don'?t|doesn'?t)\s+record\b|\brecording\s+(?:is\s+)?(?:switched|turned)\s+off\b|\brecording\s+disabled\b"))
            return "recording";
        if (Recorder.IsMatch(t) && !Past.IsMatch(t) && M(t, @"\b(?:(?:dis)?connected|not\s+responding|offline|down|healthy)\b|\bcheck\s+(?:all\s+)?(?:the\s+|my\s+)?(?:recorders|recording\s+servers)\b"))
            return "recorders";
        if (!Past.IsMatch(t) && !M(t, @"\brecord|\bnames?\b|\bclocks?\b|\btimes?\b|\bfirmware\b|\bpasswords?\b") &&
            (M(t, @"\b(?:cameras|cams)\b.*\b(?:down(?!\s+to)|dead|disconnected|healthy|problems?|issues|need(?:s|ing)?\s+attention|lost\s+(?:their\s+)?connection|" +
                  @"not\s+online|(?:not|aren'?t|stopped)\s+working)\b") ||
             M(t, @"\bwrong\s+with\s+(?:the\s+|my\s+|any\s+of\s+the\s+|our\s+)?(?:cameras|cams)\b|\bcamera\s+(?:problems|issues)\b|\bdead\s+cameras\b")))
            return "health";
        if (M(t, @"\bcameras?\b") && M(t, @"\bmost\s+(?:disk\s+)?(?:space|storage|disk|recorded\s+data)\b|\bby\s+(?:storage|disk)(?:\s+(?:used|usage))?\b")) return "retention";
        if (M(t, @"\b(?:storages?|disks?|(?:recording\s+)?drives?)\b.*\b(?:full|problems?|unavailable|running\s+out|space\s+left)\b|\brunning\s+out\s+of\s+(?:disk\s+)?(?:space|storage)\b|" +
                 @"\b(?:disk\s+)?space\s+(?:is\s+|do\s+we\s+have\s+)?left\b|\bcheck\s+(?:the\s+|my\s+)?(?:storages?|disks)\b"))
            return "storage";
        if (M(t, @"\b(health\s*check|camera\s+health|offline|not\s+responding|not\s+recording|(cameras?|devices?)\s+" +
                 @"(?:that\s+are\s+|which\s+are\s+)?(down(?!\s+to)|failing|broken|with\s+(?:problems|errors|issues)))\b")) return "health";
        if (M(t, @"\bfailover\b") || (Recorder.IsMatch(t) && M(t, @"\b(status|health|up|down|online|offline|reachable|running|responding)\b")))
            return "recorders";
        if (M(t, @"\balarms?\b") && M(t, @"\b(open|active|current|outstanding|unacknowledged|unresolved|pending|list|show|any|which)\b"))
            return "open_alarms";
        if (M(t, @"\b(audit|system|rule)\s+logs?\b|\blog\s+(entries|errors|messages)\b|\b(recent|latest)\s+(errors|" +
                 @"warnings)\b|\bwho\s+(logged|signed)\s+in\b")) return "log";
        if (M(t, @"\bretention\b") && M(t, @"\b(check|actual|really|met|meet|meets|meeting|short|enough|kept|keeping|oldest|how\s+(?:many|long|far))\b"))
            return "retention";
        if (M(t, @"\bevidence\s+locks?\b|\bbookmarks?\b")) return "evidence";
        if (M(t, @"\blicen[cs]es?\b|\blicen[cs]ing\b|\bcare\s+plus\b|\bSUP\b")) return "licences";
        if (M(t, @"\bwho\s+(has|have|can)\s+(access|admin|rights|permission)|\broles?\b.*\bmembers?\b|" +
                 @"\bmembers?\b.*\broles?\b|\baccess\s+review\b|\bwho\s+(?:is|are)\s+(?:an?\s+)?admins?\b")) return "access";
        if (M(t, @"\bbasic\s+users?\b")) return "basic_users";
        if (M(t, @"\b(default|shared|weak|same|duplicate|blank)\s+(hardware\s+|camera\s+|device\s+)?passwords?\b|" +
                 @"\bpassword\s+(check|audit|review)\b")) return "passwords";
        if (M(t, @"\bsecurity\s+(?:check|audit|review)\b|\bhttps?\b(?!:).*\b(?:cameras?|devices?|hardware)\b|\b(?:cameras?|devices?|hardware)\b.*\bhttps?\b(?!:)|" +
                 @"\bold\s+(?:hardware\s+|camera\s+|device\s+)?passwords?\b|\bpasswords?\b.*\b(?:not|never)\s+(?:been\s+)?changed\b")) return "security";
        if (M(t, @"\bfirmware\b") && M(t, @"\b(by|models?|mixed|different|more\s+than\s+one)\b")) return "firmware";
        if (M(t, @"\bnaming\s+(?:check|convention|pattern|scheme|standard|rules?)\b|\b(?:duplicate|same)\s+(?:camera\s+)?names?\b")) return "naming";
        if (M(t, @"\b(hardware|device|camera)\s+(inventory|list)\b|\bfirmware\b|\bmac\s+address(es)?\b|" +
                 @"\bserial\s+numbers?\b")) return "inventory";
        if (M(t, @"\b(back\s*up|backup)\b.*\b(config|configuration|settings)\b|\bexport\b.*\b(config|configuration)\b"))
            return "backup";
        if (M(t, @"\brules?\b") && Breakdown.IsMatch(t)) return "rules";
        if (M(t, @"\b(resolutions?|frame\s?rates?|fps|codecs?)\b") && M(t, @"\bcameras?\b") && Breakdown.IsMatch(t))
            return "camera_streams";
        if (M(t, @"\b(brands?|makes?|manufacturers?|vendors?|models?)\b") && M(t, @"\b(cameras?|hardware|devices?)\b") && Breakdown.IsMatch(t))
            return "camera_models";
        if (M(t, @"\bmotion\b") && M(t, @"\b(detection|detect|enabled|on|off|which|all|every|each|cameras?|settings?|status|sensitivity)\b"))
            return "motion";
        if (M(t, @"\b(?:disabled|switched\s+off|turned\s+off)\b") && M(t, @"\b(cameras?|devices?|hardware|microphones?|speakers?)\b") && !M(t, @"\bmotion\b"))
            return "disabled";
        if (M(t, @"\bdevice\s+counts?\b|\bhow\s+many\s+(?:cameras|devices)\s+(?:do\s+(?:we|i)\s+have|are\s+there)(?:\s+(?:per|on\s+each)\s+recording\s+server)?\s*\??\s*$"))
            return "device_counts";
        if (M(t, @"\b(snap\s?shots?|live\s+(?:images?|pictures?|views?|feeds?)|(?:images?|pictures?|photos?|stills?)\s+(?:of|from))\b") &&
            M(t, @"\b(cameras?|all|each|every)\b") && !M(t, @"\b(yesterday|ago|at\s+\d|recorded|playback|from\s+\d)\b"))
            return "snapshots";
        if ((Chart.IsMatch(t) && StorageRe.IsMatch(t)) || (Recorder.IsMatch(t) && M(t, @"\b(disk|disks|drive|drives|space|storage|capacity|usage)\b")))
            return "storage";
        return null;
    }

    public static readonly Regex GuidRe = new(@"^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");
    private static readonly Regex EvidenceIdRe = new(@"^[A-Za-z0-9{}\-_.:]{1,80}$");

    public static string PsQuote(string value) =>
        "'" + value.Replace("'", "''").Replace("‘", "''").Replace("’", "''") + "'";

    private static string Prop(JsonObject spec, string key) => ModelReply.Str(spec[key]);

    private static readonly string[] DateFormats =
    {
        "yyyy-MM-dd'T'HH:mm", "yyyy-MM-dd HH:mm", "yyyy-MM-dd'T'HH:mm:ss", "yyyy-MM-dd HH:mm:ss",
        "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF", "yyyy-MM-dd HH:mm:ss.FFFFFFF", "yyyy-MM-dd", "yyyy-MM-dd'T'HH",
    };

    /// <summary>Checks the inputs for a report and returns the PowerShell line that defines $P, plus a short
    /// description of each input for the chat. Throws ApiException(400) for anything invalid.</summary>
    public (string Line, List<string> Shown) ReportInputs(string reportId, IReadOnlyDictionary<string, string>? raw, string appUrl, DateTime? now = null)
    {
        raw ??= new Dictionary<string, string>();
        var lines = new List<string>();
        var shown = new List<string>();
        foreach (var node in Reports[reportId].Params)
        {
            var spec = node!.AsObject();
            string name = Prop(spec, "name"), kind = Prop(spec, "type"), labelText = Prop(spec, "label");
            var val = (raw.GetValueOrDefault(name) ?? "").Trim();
            var label = (raw.GetValueOrDefault(name + "__label") ?? "").Trim();
            if (label.Length > 120) label = label[..120];
            var required = ModelReply.Truthy(spec["required"]);
            if (kind == "choice")
            {
                var allowed = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var c in spec["choices"]!.AsArray()) allowed[ModelReply.Str(c![0])] = ModelReply.Str(c[1]);
                if (val.Length == 0) val = Prop(spec, "default");
                if (!allowed.TryGetValue(val, out var chosen))
                    throw new ApiException(400, $"{labelText}: choose one of the listed options.");
                label = chosen;
            }
            else if (kind == "datetime")
            {
                if (val.Length == 0)
                {
                    if (!required) continue;
                    var hours = (double?)spec["default_hours"] ?? 0;
                    val = (now ?? DateTime.Now).AddHours(hours).ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
                }
                if (!DateTime.TryParseExact(val, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var dt))
                    throw new ApiException(400, $"{labelText}: use a date and time such as 2026-12-10 14:30.");
                val = dt.ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture);
                label = dt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            }
            else if (kind == "text")
            {
                if (val.Length == 0)
                    val = ModelReply.Truthy(spec["default_app_url"]) ? appUrl : Prop(spec, "default");
                if (val.Any(ch => ch < 32))
                    throw new ApiException(400, $"{labelText}: use a single line of text.");
                var max = (int?)spec["max"] ?? 100;
                if (val.Length > max) val = val[..max];
                label = val;
            }
            else if (OptionScripts.ContainsKey(kind))
            {
                if (val.Length > 0 && !(GuidRe.IsMatch(val) || (kind == "evidence_lock" && EvidenceIdRe.IsMatch(val))))
                    throw new ApiException(400, $"{labelText}: pick an item from the list.");
                if (val.Length == 0) label = Prop(spec, "all_label");
            }
            else
                throw new ApiException(500, $"Unknown input type {kind}.");
            if (required && val.Length == 0)
                throw new ApiException(400, $"{labelText} is required.");
            if (val.Length > 0) lines.Add($"{name} = {PsQuote(val)}");
            if (label.Length > 0) shown.Add($"{labelText}: {label}");
        }
        return ("$P = @{ " + string.Join("; ", lines) + " }", shown);
    }

    private static readonly string[] PublicKeys = { "name", "type", "label", "required", "choices", "default", "all_label", "max", "placeholder" };

    public JsonObject PublicParam(JsonObject spec, string appUrl)
    {
        var o = new JsonObject();
        foreach (var k in PublicKeys)
            if (spec.ContainsKey(k)) o[k] = spec[k]?.DeepClone();
        if (ModelReply.Truthy(spec["default_app_url"])) o["default"] = appUrl;
        if (Prop(spec, "type") == "datetime") o["default_hours"] = spec["default_hours"]?.DeepClone() ?? 0;
        return o;
    }

    public JsonObject ListJson(string appUrl) => new()
    {
        ["groups"] = new JsonArray(Groups.Select(g => (JsonNode)g).ToArray()),
        ["reports"] = new JsonArray(Order.Select(id => Reports[id]).Select(r => (JsonNode)new JsonObject
        {
            ["id"] = r.Id, ["label"] = r.Label, ["group"] = r.Group, ["pinned"] = r.Pinned, ["changes"] = r.Changes, ["direct"] = r.Direct,
            ["explanation"] = r.Explanation,
            ["params"] = new JsonArray(r.Params.Select(p => (JsonNode)PublicParam(p!.AsObject(), appUrl)).ToArray()),
        }).ToArray()),
    };
}
