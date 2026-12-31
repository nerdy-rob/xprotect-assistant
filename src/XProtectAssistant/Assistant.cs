using System.Collections.Concurrent;
using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

public sealed class ApiException(int status, string detail) : Exception(detail)
{
    public int Status { get; } = status;
}

public sealed class Connection
{
    public bool Connected { get; set; }
    public string? Profile { get; set; }
    public string? Server { get; set; }
    public string? Auth { get; set; }
    public string? Name { get; set; }
    public bool IncludeChildSites { get; set; }

    public JsonObject ToJson() => new()
    {
        ["connected"] = Connected, ["profile"] = Profile, ["server"] = Server, ["auth"] = Auth,
        ["name"] = Name, ["include_child_sites"] = IncludeChildSites,
    };
}

/// <summary>Everything behind the page: the same API and behaviour as the original Python app.</summary>
public sealed partial class Assistant
{
    public Settings Settings { get; }
    public CommandIndex Index { get; }
    public ReportCatalog Catalog { get; }
    public PowerShellRunner Ps { get; }
    public ILlm Llm { get; }
    public Connection Conn { get; } = new();
    public StatusHistory History { get; }

    private sealed record Pending(string Code, double Ts, int? Timeout, string? Report, string? Profile);
    private readonly ConcurrentDictionary<string, Pending> _pending = new();
    private readonly ConcurrentDictionary<string, (StorageTarget Target, double Ts)> _choices = new();
    private const double PendingTtl = 3600, ChoiceTtl = 1800;
    private const int MaxHistory = 20;

    /// <summary>The connection profile of one phone; null for the page on this PC.</summary>
    private readonly string? _phoneProfile;
    /// <summary>For a phone: only reads, and keeps nothing on this PC.</summary>
    public bool ViewOnly => _phoneProfile is not null;
    /// <summary>Reports a phone cannot run: these read other servers with this PC's Windows account, or hand out the
    /// whole configuration.</summary>
    public static readonly IReadOnlySet<string> NotOnPhones = new HashSet<string> { "server_health", "backup" };
    private const string OnThePc = "This is view only on a phone. Use XProtect Assistant on the PC to change anything.";

    public Assistant(Settings settings, CommandIndex index, ReportCatalog catalog, PowerShellRunner ps, ILlm llm, string? phoneProfile = null)
    {
        _phoneProfile = phoneProfile;
        Settings = settings; Index = index; Catalog = catalog; Ps = ps; Llm = llm;
        History = new StatusHistory(Path.Combine(settings.UserDir, "history"), settings.HistoryDays);
        UndoFile = Path.Combine(settings.UserDir, "scheduled_undo.json");
        ConnFile = Path.Combine(settings.UserDir, "connection.json");
    }

    public static double Now() => DateTimeOffset.UtcNow.ToUnixTimeMilliseconds() / 1000.0;
    public static string NewId() => Guid.NewGuid().ToString("N");

    /// <summary>Line every script starts with. It reuses the connection profile saved by the connection window.</summary>
    public string Preamble()
    {
        if (!string.IsNullOrEmpty(Conn.Profile))
            return $"Import-Module MilestonePSTools; Connect-Vms -Name '{Conn.Profile}' -AcceptEula{(Conn.IncludeChildSites ? " -IncludeChildSites" : "")} | Out-Null;";
        return "Import-Module MilestonePSTools; Connect-Vms -AcceptEula | Out-Null;";
    }

    private static readonly Regex FenceRe = new(@"^```(?:powershell|ps1|pwsh)?\s*\n(.*?)\n```$", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex Spaces = new(@"\s+");
    // A connection line the model wrote itself (seen with the small built-in model: Connect-Vms -ShowDialog, which
    // would open a sign-in window nobody can see). The app's own preamble replaces it.
    private static readonly Regex OwnConnectRe = new(@"^\s*(?:Import-Module\s+MilestonePSTools\b[^;\n]*|Connect-Vms\b[^;\n]*)\s*;?[ \t]*\r?\n?",
                                                     RegexOptions.IgnoreCase);

    public string EnsurePreamble(string code)
    {
        code = code.Trim();
        var fence = FenceRe.Match(code);
        if (fence.Success) code = fence.Groups[1].Value.Trim();
        if (code.Length == 0) return "";
        var preamble = Preamble();
        static string Norm(string s) => Spaces.Replace(s, " ").Trim().TrimEnd(';').Trim().ToLowerInvariant();
        if (Norm(code).StartsWith(Norm(preamble), StringComparison.Ordinal)) return code;
        while (OwnConnectRe.Match(code) is { Success: true, Length: > 0 } m) code = code[m.Length..];
        code = code.Trim();
        return code.Length == 0 ? "" : $"{preamble}\n{code}";
    }

    public JsonObject Status() => new()
    {
        ["version"] = Settings.Version,
        ["provider"] = Llm.Name,
        ["model"] = Llm.ModelLabel,
        ["api_key_set"] = Llm.Configured,
        ["powershell"] = Ps.Find(),
        ["commands"] = Index.Names.Count,
        ["docs"] = Index.Docs.Count,
        ["model_status"] = Llm is LocalLlm l ? l.Status : "ready",
    };

    private void PrunePending()
    {
        var cutoff = Now() - PendingTtl;
        foreach (var kv in _pending) if (kv.Value.Ts < cutoff) _pending.TryRemove(kv.Key, out _);
    }

    private void PruneChoices()
    {
        var cutoff = Now() - ChoiceTtl;
        foreach (var kv in _choices) if (kv.Value.Ts < cutoff) _choices.TryRemove(kv.Key, out _);
    }

    // ------------------------------------------------------------------ quick reports

    public (string Code, List<string> Shown) ReportCode(string reportId, IReadOnlyDictionary<string, string>? raw, string extra = "")
    {
        var (line, shown) = Catalog.ReportInputs(reportId, raw, Settings.AppUrl());
        return (Preamble() + "\n" + line + "\n" + extra + Catalog.CommonPs.Trim() + "\n" + Catalog.Reports[reportId].Script.Trim(), shown);
    }

    private static readonly Regex PlanRe = new(@"^XPA_PLAN\|([0-9a-f]{64})[ \t]*\r?$", RegexOptions.Multiline);

    /// <summary>The fingerprint an action printed after listing its changes, and the output without that line.</summary>
    public static (string? PlanId, string Output) TakePlan(string stdout)
    {
        var m = PlanRe.Match(stdout);
        return m.Success ? (m.Groups[1].Value, PlanRe.Replace(stdout, "").TrimEnd()) : (null, stdout);
    }

    private static readonly Regex WarningLineRe = new(@"^WARNING: .*$");
    private static readonly Regex WrappedIdRe = new(@"^\s*\(?[0-9a-fA-F-]{36}\)?\s*$");

    /// <summary>MilestonePSTools writes some warnings straight to the console from background threads, where nothing
    /// can stop them. Quick reports already say the same in their own words, so drop those lines.</summary>
    public static string StripModuleWarnings(string text)
    {
        var o = new List<string>();
        var skipNext = false;
        foreach (var line in text.Split('\n'))
        {
            if (WarningLineRe.IsMatch(line)) { skipNext = true; continue; }
            if (skipNext && WrappedIdRe.IsMatch(line)) { skipNext = false; continue; }
            skipNext = false;
            o.Add(line);
        }
        return string.Join("\n", o);
    }

    public async Task<JsonObject> RunReport(string reportId, IReadOnlyDictionary<string, string>? raw)
    {
        var rep = Catalog.Reports[reportId];
        if (ViewOnly && rep.Changes) throw new ApiException(403, OnThePc);
        if (ViewOnly && NotOnPhones.Contains(reportId)) throw new ApiException(403, $"{rep.Label} is only available on the PC.");
        var (code, shown) = ReportCode(reportId, raw, rep.Preview ? "$P.preview = '1'\n" : "");
        var bas = new JsonObject
        {
            ["powershell_code"] = code, ["model_requires_approval"] = false, ["forced_reasons"] = new JsonArray(),
            ["warnings"] = new JsonArray(), ["target"] = null, ["report"] = reportId, ["report_label"] = rep.Label,
            ["inputs"] = new JsonArray(shown.Select(x => (JsonNode)x).ToArray()),
        };
        if (rep.Preview)
        {
            // The action lists its changes first. Approving runs it with the fingerprint of that list, so it stops if
            // XProtect has changed in between. No list (nothing to do, or an input it cannot take): nothing to approve.
            var pre = await Ps.RunAsync(code, timeout: Math.Max(Settings.ScriptTimeout, rep.Timeout));
            var (planId, listed) = TakePlan(StripModuleWarnings(pre.Stdout));
            pre.Stdout = listed;
            if (planId is null || pre.ExitCode != 0 || pre.TimedOut)
            {
                bas["explanation"] = "Nothing was changed. The output below says why.";
                bas["requires_approval"] = false; bas["approval_id"] = null; bas["result"] = pre.ToJson();
                return bas;
            }
            code = ReportCode(reportId, raw, $"$P.plan = '{planId}'\n").Code;
            bas["powershell_code"] = code;
            bas["preview"] = pre.ToJson();
        }
        if (rep.Changes)
        {
            // Quick actions that change XProtect wait for Approve & Execute, like any other change.
            PrunePending();
            var approvalId = NewId();
            _pending[approvalId] = new Pending(code, Now(), Math.Max(Settings.ScriptTimeout, rep.Timeout), reportId, Conn.Profile);
            var note = "";
            var undoMin = reportId == "enable_camera" && int.TryParse(raw?.GetValueOrDefault("undo"), out var u) ? u : 0;
            if (undoMin != 0)
            {
                var back = raw?.GetValueOrDefault("state") == "Disable" ? "enabled" : "disabled";
                note = $" Approving also schedules switching it back to {back} {UndoLabel(undoMin)} after the change. " +
                       "The app does that itself: if it is closed at that time, it happens when the app next starts.";
            }
            bas["explanation"] = rep.Explanation + " This changes XProtect: check the details, then click Approve & Execute." + note;
            bas["requires_approval"] = true;
            bas["approval_id"] = approvalId;
            bas["result"] = null;
            return bas;
        }
        var result = await Ps.RunReusedAsync(code, Math.Max(Settings.ScriptTimeout, rep.Timeout));
        result.Stdout = StripModuleWarnings(result.Stdout);
        var ok = result.ExitCode == 0 && !result.TimedOut;
        bas["explanation"] = ok ? rep.Explanation : $"The {rep.Label.ToLowerInvariant()} did not finish. The output below says why.";
        bas["requires_approval"] = false;
        bas["approval_id"] = null;
        bas["result"] = result.ToJson();
        return bas;
    }

    // ------------------------------------------------------------------ pick-lists for report inputs

    private readonly ConcurrentDictionary<string, (double Ts, JsonArray Options)> _optionCache = new();
    private const double OptionTtl = 300;
    private static readonly Regex OptionRe = new(@"^XPA_OPT\|([^|\r\n]+)\|([^\r\n]*)$", RegexOptions.Multiline);

    public void ClearOptionCache() => _optionCache.Clear();

    public async Task<JsonObject> ListOptions(string kind, bool refresh)
    {
        if (!Catalog.OptionScripts.TryGetValue(kind, out var script)) throw new ApiException(404, "Unknown list.");
        if (!Conn.Connected) throw new ApiException(409, "Not connected to an XProtect server.");
        var key = $"{Conn.Profile}|{kind}";
        if (!refresh && _optionCache.TryGetValue(key, out var hit) && Now() - hit.Ts < OptionTtl)
            return new JsonObject { ["options"] = hit.Options.DeepClone() };
        var code = Preamble() + "\n$P = @{}\n" + Catalog.CommonPs.Trim() + "\n" + script.Trim();
        var r = await Ps.RunReusedAsync(code, 180);
        if (r.ExitCode != 0 && !OptionRe.IsMatch(r.Stdout))
            throw new ApiException(502, "Could not read the list from XProtect: " + Trunc(r.Stderr.Trim(), 300));
        var opts = OptionRe.Matches(r.Stdout)
            .Select(m => (Value: m.Groups[1].Value.Trim(), Label: Trunc(m.Groups[2].Value.Trim(), 160)))
            .OrderBy(o => o.Label.ToLowerInvariant(), StringComparer.Ordinal).Take(2000)
            .Select(o => (JsonNode)new JsonObject { ["value"] = o.Value, ["label"] = o.Label }).ToArray();
        var arr = new JsonArray(opts);
        _optionCache[key] = (Now(), arr);
        return new JsonObject { ["options"] = arr.DeepClone() };
    }

    public static string Trunc(string s, int n) => s.Length > n ? s[..n] : s;

    public static string FirstLine(string? text, int limit = 160)
    {
        var line = (text ?? "").Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0) ?? "";
        return line.Length > limit ? line[..limit] + "..." : line;
    }

    // ------------------------------------------------------------------ storage discovery

    public async Task<(List<StorageTarget> Rows, string Error)> DiscoverStorages()
    {
        var err = "";
        foreach (var script in new[] { StorageRules.DiscoverPs, StorageRules.DiscoverPsFallback })
        {
            var r = await Ps.RunReusedAsync(Preamble() + "\n" + script);
            var m = Regex.Match(r.Stdout, @"XPA_JSON\|(.*)");
            if (r.ExitCode == 0 && m.Success)
            {
                JsonNode? data;
                try { data = JsonNode.Parse(m.Groups[1].Value); } catch (JsonException) { continue; }
                var list = data is JsonArray a ? a.ToList() : new List<JsonNode?> { data };
                return (list.OfType<JsonObject>().Where(x => ModelReply.Truthy(x["Id"]))
                    .Select(x => new StorageTarget(PowerShellRunner.Clean(x["Name"]), PowerShellRunner.Clean(x["RecordingServer"]),
                        PowerShellRunner.Clean(x["Id"], 64), ModelReply.Truthy(x["IsDefault"]), PowerShellRunner.Clean(x["Path"], 200)))
                    .ToList(), "");
            }
            err = Trunc((r.Stderr.Length > 0 ? r.Stderr : r.Stdout).Trim(), 400);
        }
        return (new(), err);
    }

    // ------------------------------------------------------------------ chat

    private static readonly Regex WordToken = new(@"\w+");

    /// <summary>Text used to pick the command docs and examples. A short follow-up ("use the suggestions") names no
    /// commands, so the previous turns are added.</summary>
    public string DocsQuery(IReadOnlyList<ChatMessage> msgs)
    {
        var last = msgs.Count > 0 ? msgs[^1].Content : "";
        if (WordToken.Matches(last).Count >= 8 && Index.RelevantCommands(last).Count > 0) return last;
        var recent = msgs.Skip(Math.Max(0, msgs.Count - 4)).Take(Math.Max(0, Math.Min(3, msgs.Count - 1))).Select(m => m.Content);
        return string.Join(" ", recent.Append(last));
    }

    /// <summary>More than a general ask: long, or a list of several things.</summary>
    public static bool IsDetailedQuestion(string? text) =>
        WordToken.Matches(text ?? "").Count > 14 || (text ?? "").Count(c => c == ',') >= 2;

    private static JsonArray Arr(IEnumerable<string> items) => new(items.Select(x => (JsonNode)x).ToArray());

    /// <summary>An answer in words only: no script, nothing to approve.</summary>
    private static JsonObject TextReply(string text) => new()
    {
        ["explanation"] = text, ["powershell_code"] = "", ["requires_approval"] = false,
        ["model_requires_approval"] = false, ["forced_reasons"] = new JsonArray(), ["warnings"] = new JsonArray(),
        ["target"] = null, ["approval_id"] = null, ["result"] = null,
    };

    private JsonObject ScheduleReply(ScheduleRequest wanted)
    {
        var o = TextReply($"I filled in a schedule: {Catalog.Reports[wanted.Report].Label}, {char.ToLowerInvariant(wanted.Frequency.Describe()[0])}{wanted.Frequency.Describe()[1..]}. " +
                          string.Concat(wanted.Notes.Select(n => n + " ")) + "Nothing is scheduled until you check it and save it.");
        o["schedule"] = wanted.ToJson();
        if (Llm.Configured) o["ask_ai"] = true;
        return o;
    }

    public async Task<JsonObject> Chat(JsonObject req, CancellationToken ct)
    {
        if (!Conn.Connected) throw new ApiException(409, "Not connected to an XProtect server. Use Connect in the header first.");
        var msgs = new List<ChatMessage>();
        foreach (var m in req["messages"] as JsonArray ?? new JsonArray())
        {
            var role = ModelReply.Str(m?["role"]);
            if (role is not ("user" or "assistant")) throw new ApiException(422, "Each message needs a role of user or assistant.");
            msgs.Add(new ChatMessage(role, ModelReply.Str(m?["content"])));
        }
        if (msgs.Count > MaxHistory) msgs = msgs.Skip(msgs.Count - MaxHistory).ToList();
        while (msgs.Count > 0 && msgs[0].Role != "user") msgs.RemoveAt(0);
        if (msgs.Count == 0 || msgs[^1].Role != "user") throw new ApiException(400, "The last message must come from the user.");
        var reportReq = req["report"] is JsonValue rv && rv.TryGetValue<string>(out var rs) ? rs : null;
        var targetToken = req["target_token"] is JsonValue tv && tv.TryGetValue<string>(out var ts) && ts.Length > 0 ? ts : null;
        var noReport = ModelReply.Truthy(req["no_report"]);
        Dictionary<string, string>? parms = null;
        if (req["params"] is JsonObject po) parms = po.ToDictionary(kv => kv.Key, kv => ModelReply.Str(kv.Value));

        // Quick reports: picked by button, or by wording; answered by fixed scripts without the model.
        if (reportReq is not null)
        {
            if (!Catalog.Reports.ContainsKey(reportReq)) throw new ApiException(400, "Unknown report.");
            return await RunReport(reportReq, parms);
        }
        if (targetToken is null && !noReport)
        {
            var text = msgs[^1].Content;
            // "What can you do?": the app knows this better than the model, which makes something up.
            if (AsksAboutTheApp(text)) return TextReply(AboutText());
            // "Every Monday at 7 save the camera report to D:\Reports": fills in the schedule wizard.
            if (ScheduleRequest.Parse(text, Catalog) is { } wanted)
                return ViewOnly ? TextReply("Reports can only be scheduled on the PC.") : ScheduleReply(wanted);
            var reportId = ReportCatalog.MatchReport(text);
            if (reportId is not null && Llm.Configured && IsDetailedQuestion(text)) reportId = null;
            if (reportId is not null && Catalog.Reports[reportId].NeedsInput)
            {
                var form = TextReply($"The {Catalog.Reports[reportId].Label.ToLowerInvariant()} needs some details first. Fill in the form to run it.");
                form["open_report"] = reportId;
                if (Llm.Configured) form["ask_ai"] = true;
                return form;
            }
            if (reportId is not null)
            {
                var quick = await RunReport(reportId, null);
                if (Llm.Configured) quick["ask_ai"] = true;   // the page offers "Ask the AI instead"
                return quick;
            }
        }
        if (!Llm.Configured)
            throw new ApiException(500, Llm.Name == "local"
                ? ModelStore.MissingHelp
                : $"No API key for {Llm.Name} found. Add it to the settings file ({Settings.UserEnvPath}) and restart.");

        StorageTarget? target = null;
        if (targetToken is not null)
        {
            PruneChoices();
            if (!_choices.TryGetValue(targetToken, out var ch)) throw new ApiException(410, "That choice expired. Send your request again.");
            target = ch.Target;
        }
        else if (ViewOnly && StorageRules.WantsStorageChange(msgs[^1].Content)) return TextReply(OnThePc);
        else if (StorageRules.WantsStorageChange(msgs[^1].Content))
        {
            var (rows, err) = await DiscoverStorages();
            if (rows.Count == 0)
                throw new ApiException(502, "Could not list the storage profiles, so nothing was changed. " + (err.Length > 0 ? err : "No storage profiles were found."));
            var (chosen, options) = StorageRules.Resolve(rows, msgs[^1].Content);
            if (chosen is not null) target = chosen;
            else
            {
                PruneChoices();
                var outOptions = new JsonArray();
                foreach (var o in options)
                {
                    var tok = NewId();
                    _choices[tok] = (o, Now());
                    var where = o.RecordingServer.Length > 0 ? o.RecordingServer : "this recording server";
                    outOptions.Add(new JsonObject
                    {
                        ["token"] = tok, ["label"] = o.Name.Length > 0 ? o.Name : "(unnamed)",
                        ["detail"] = where + (o.IsDefault ? ", default" : ""),
                    });
                }
                return new JsonObject
                {
                    ["choose"] = new JsonObject
                    {
                        ["kind"] = "storage",
                        ["question"] = outOptions.Count > 1 ? "Which storage profile should this change apply to?"
                                                           : "Confirm the storage profile this change should apply to.",
                        ["options"] = outOptions,
                    },
                };
            }
        }

        if (target is null && StorageRules.CreateStorageRe.IsMatch(msgs[^1].Content))
        {
            var (rows, _) = await DiscoverStorages();
            if (StorageRules.CreateQuestions(msgs[^1].Content, rows) is { } askText)
                return TextReply(askText);
        }

        var system = Index.BuildSystemPrompt(DocsQuery(msgs), target, Preamble(), Settings.CompactPrompt);
        JsonObject data;
        string code;
        List<string> unknown;
        ScriptCheck check;
        var badProps = new List<string>();
        var realProps = new List<string>();
        Dictionary<string, (List<string> Bad, List<string> Real)> badParams;
        List<string> mistakes;

        async Task<JsonObject> Retry(JsonObject previous, string feedback) =>
            await Llm.AskAsync(msgs.Concat(new[]
            {
                new ChatMessage("assistant", previous.ToJsonString()), new ChatMessage("user", feedback),
            }).ToList(), system, ct);

        async Task<(string, ScriptCheck, List<string>)> Inspect(JsonObject reply)
        {
            var script = EnsurePreamble(ModelReply.Script(reply));
            var found = await CheckScript(script);
            return (script, found, Safety.FindUnknownCommands(script, Index).Concat(found.Missing).ToList());
        }

        try
        {
            data = await Llm.AskAsync(msgs, system, ct);
            (code, check, unknown) = await Inspect(data);

            // Hallucination guard: Vms cmdlets that are not in the official index, and words PowerShell does not know as
            // a command, get one chance to be fixed.
            if (unknown.Count > 0)
            {
                data = await Retry(data, "These commands do not exist: " + string.Join(", ", unknown) +
                    ". Rewrite the script using only commands from the COMMAND INDEX (or their aliases), " +
                    "or use a read-only discovery script if you are unsure. If the question needs no script, answer it in explanation.");
                (code, check, unknown) = await Inspect(data);
            }

            // Property guard: check the column names against the real object before running anything.
            if (check is { Checked: true, Bare.Count: 0 }) (badProps, realProps) = await FindBadProperties(code);
            if (badProps.Count > 0)
            {
                data = await Retry(data, "These properties do not exist on the objects that command returns: " + string.Join(", ", badProps) +
                    ". The real properties are: " + string.Join(", ", realProps) +
                    ". Rewrite the script using only the real properties. Do not invent any.");
                (code, check, unknown) = await Inspect(data);
                (badProps, realProps) = check is { Checked: true, Bare.Count: 0 } ? await FindBadProperties(code) : (new(), new());
            }

            // Parameter guard: check every MilestonePSTools parameter against Get-Command before anything runs.
            badParams = await FindBadParameters(code);
            if (badParams.Count > 0)
            {
                var detail = string.Join("; ", badParams.Select(kv =>
                    $"{kv.Key} has no parameter {string.Join(", ", kv.Value.Bad.Select(b => "-" + b))} " +
                    $"(its parameters are: {string.Join(", ", kv.Value.Real.Take(40))})"));
                data = await Retry(data, "Your script uses parameters that do not exist. " + detail +
                    ". Rewrite it using only real parameters. If no parameter does what is needed, get the object, " +
                    "change its properties and call .Save(), after checking the properties exist.");
                (code, check, unknown) = await Inspect(data);
                badParams = await FindBadParameters(code);
            }

            // Syntax guard: the script must be complete, valid PowerShell (a reply cut off mid-script parses badly).
            if (check.Syntax.Count > 0)
            {
                data = await Retry(data, "Your script is not valid PowerShell: " + string.Join("; ", check.Syntax) +
                    ". It may have been cut off. Send the complete script again, shorter if you can.");
                (code, check, unknown) = await Inspect(data);
                badParams = await FindBadParameters(code);
            }

            // Known mistakes: the script would run, but its answer would be empty or wrong. The new script is only taken
            // when it is sound, so a second try never makes things worse.
            mistakes = KnownMistakes.Find(code);
            if (mistakes.Count > 0 && check is { Checked: true, Syntax.Count: 0 } && unknown.Count == 0 && badParams.Count == 0)
            {
                var data2 = await Retry(data, "Your script would run, but its answer would be wrong. " + string.Join(" ", mistakes) +
                    " Rewrite the script without this. Keep everything else.");
                var (code2, check2, unknown2) = await Inspect(data2);
                if (code2.Length > 0 && check2 is { Checked: true, Syntax.Count: 0 } && unknown2.Count == 0
                    && KnownMistakes.Find(code2).Count == 0 && (await FindBadParameters(code2)).Count == 0)
                {
                    (data, code, check, unknown) = (data2, code2, check2, unknown2);
                    mistakes.Clear();
                    (badProps, realProps) = check.Bare.Count == 0 ? await FindBadProperties(code) : (new(), new());
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception e)
        {
            throw new ApiException(502, $"The AI request failed: {e.Message}");
        }

        var explanation = ModelReply.Str(data["explanation"]).Trim();
        var modelFlag = ModelReply.RequiresApproval(data);
        // A script was expected (the field was filled in) but it was only a placeholder: say that nothing ran.
        if (code.Length == 0 && ModelReply.Str(data["powershell_code"]).Trim().Length > 0)
            explanation = (explanation + "\n\nThe AI wrote no script for this, so nothing was run.").Trim();
        var forced = code.Length > 0 ? Safety.ClassifyScript(code, Index).Concat(check.Reasons).ToList() : new List<string>();
        var warnings = unknown.Select(n => check.Missing.Contains(n)
            ? $"PowerShell does not know the command {n}. The script will fail if run."
            : $"{n} is not in the MilestonePSTools command index and may not exist.").ToList();
        if (Safety.AddsAdministrator(code))
            warnings.Add("This script may make someone an administrator, with full control of XProtect. Check exactly who before approving.");
        if (badParams.Count > 0)
            warnings.Add("This script still uses parameters that do not exist: " + string.Join("; ", badParams.Select(kv =>
                $"{kv.Key} -{string.Join(", -", kv.Value.Bad)}")) + ". It will fail if run.");
        if (badProps.Count > 0)
            warnings.Add("Some columns may be blank: " + string.Join(", ", badProps) +
                         " are not properties of these objects. Real properties: " + string.Join(", ", realProps.Take(30)));
        if (mistakes.Count > 0)
            warnings.Add("This script's answer may be empty or wrong. " + string.Join(" ", mistakes));
        if (KnownMistakes.ReadsOldLog(code))
            warnings.Add("From XProtect 2026 R1, Get-VmsLog finds nothing, because the logs moved. Use the report Recent log entries instead.");
        var requiresApproval = code.Length > 0 && (modelFlag || forced.Count > 0 || unknown.Count > 0);
        if (target is not null && code.Length > 0 && requiresApproval && Regex.IsMatch(code, "storage|retain", RegexOptions.IgnoreCase))
        {
            var lowCode = code.ToLowerInvariant();
            if (!lowCode.Contains(target.Id.ToLowerInvariant()) && !lowCode.Contains(target.Name.ToLowerInvariant()))
                warnings.Add($"This script does not mention the storage profile you selected ({target.Name}). " +
                             "Check exactly what it changes before approving.");
        }

        PsResult? result = null;
        string? approvalId = null;
        string? notRun = null;
        if (code.Length > 0 && check.Syntax.Count > 0)
        {
            // Never run or offer a script PowerShell cannot even parse.
            requiresApproval = false;
            result = PsResult.NotRun("Not run: the script is not valid PowerShell (" + string.Join("; ", check.Syntax) +
                                     "). Try asking again, perhaps in smaller steps.");
        }
        else if (ViewOnly && code.Length > 0 && (notRun = requiresApproval
                     ? OnThePc : await PhoneRefusal(code) is { } why ? $"This script {why}, which is not allowed from a phone. Ask on the PC instead." : null) is not null)
            requiresApproval = false;
        else if (code.Length > 0 && requiresApproval)
        {
            PrunePending();
            approvalId = NewId();
            _pending[approvalId] = new Pending(code, Now(), null, null, null);
        }
        else if (code.Length > 0)
        {
            result = await Ps.RunAsync(code, ct: ct);
            if (result.Failed)
            {
                var fixedRun = await AutoFixReadOnly(msgs, system, data, code, result, ct);
                if (fixedRun is { } f)
                {
                    var firstError = FirstLine(result.Stderr);
                    data = f.Data; code = f.Code; result = f.Result;
                    var e2 = ModelReply.Str(data["explanation"]).Trim();
                    if (e2.Length > 0) explanation = e2;
                    warnings.Add("The first read-only script failed (" + firstError + "), so it was corrected and " +
                                 "run again automatically. The script shown is the corrected one.");
                }
            }
            if (result.Failed && result.Stdout.Trim().Length > 0)
                warnings.Add("The script reported errors, so its output may be incomplete or wrong, including any " +
                             "summary it printed. Check the errors before relying on it.");
        }

        return new JsonObject
        {
            ["explanation"] = explanation,
            ["powershell_code"] = code,
            ["requires_approval"] = requiresApproval,
            ["model_requires_approval"] = modelFlag,
            ["forced_reasons"] = forced.Count > 0 && !modelFlag ? Arr(forced) : new JsonArray(),
            ["warnings"] = Arr(warnings),
            ["target"] = target is null ? null : new JsonObject { ["kind"] = "storage", ["name"] = target.Name, ["recording_server"] = target.RecordingServer },
            ["approval_id"] = approvalId,
            ["result"] = result?.ToJson(),
            ["not_run"] = notRun,
        };
    }

    private Task<string?> PhoneRefusal(string code) => PhoneSafety.Refusal(Ps, Preamble(), code, Index);

    /// <summary>One automatic retry for a read-only script that failed. The fix runs only if it is still provably
    /// read-only and passes the same checks as the first script.</summary>
    private async Task<(JsonObject Data, string Code, PsResult Result)?> AutoFixReadOnly(
        List<ChatMessage> msgs, string system, JsonObject data, string code, PsResult result, CancellationToken ct)
    {
        try
        {
            var retry = msgs.Concat(new[]
            {
                new ChatMessage("assistant", data.ToJsonString()),
                new ChatMessage("user", "Your read-only script ran but failed.\nErrors:\n" + Trunc(result.Stderr, 1500) +
                    "\nOutput:\n" + Trunc(result.Stdout, 600) +
                    "\nFix the script. If you are not sure a property exists, use one you know exists or discover it " +
                    "with Get-Member. Keep it read-only."),
            }).ToList();
            var data2 = await Llm.AskAsync(retry, system, ct);
            var code2 = EnsurePreamble(ModelReply.Script(data2));
            if (code2.Length == 0 || code2 == code || ModelReply.RequiresApproval(data2)) return null;
            if (Safety.FindUnknownCommands(code2, Index).Count > 0 || Safety.ClassifyScript(code2, Index).Count > 0) return null;
            if (await CheckScript(code2) is not { Checked: true, Syntax.Count: 0, Bare.Count: 0 }) return null;
            if ((await FindBadParameters(code2)).Count > 0 || KnownMistakes.Find(code2).Count > 0) return null;
            if (ViewOnly && await PhoneRefusal(code2) is not null) return null;
            return (data2, code2, await Ps.RunAsync(code2, ct: ct));
        }
        catch (Exception) { return null; }
    }

    public async Task<JsonObject> Execute(string approvalId)
    {
        if (ViewOnly) throw new ApiException(403, OnThePc);
        if (!_pending.TryRemove(approvalId, out var item))
            throw new ApiException(404, "This approval expired or was already used. Ask again to get a fresh script.");
        var result = await Ps.RunAsync(item.Code, timeout: item.Timeout);
        Ps.ResetSessions();   // reports start with a new connection after a change
        ClearOptionCache();   // an approved change can rename, enable or remove items in the pick-lists
        if (item.Report == "enable_camera")
            result.Stdout = TakeUndoMarkers(result.Stdout, item.Profile ?? Conn.Profile ?? "");
        return result.ToJson();
    }

    public static string Culture(DateTime t, string format) => t.ToString(format, CultureInfo.InvariantCulture);
}
