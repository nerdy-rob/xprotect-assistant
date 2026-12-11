using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

public sealed record CommandDoc(string Synopsis, List<string> Syntax, List<(string Code, string Description)> Examples);
public sealed record ReferenceExample(string Title, string Notes, string Code, string Keywords);
public sealed record StorageTarget(string Name, string RecordingServer, string Id, bool IsDefault, string Path);

/// <summary>The MilestonePSTools command reference (data/commands_index.json and friends) and the model's prompt.</summary>
public sealed class CommandIndex
{
    public List<string> Names { get; } = new();
    public HashSet<string> NameSet { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> FromVersion { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, CommandDoc> Docs { get; } = new(StringComparer.Ordinal);
    public Dictionary<string, string> AliasToName { get; } = new(StringComparer.Ordinal);   // lower-case alias
    public HashSet<string> Known { get; } = new(StringComparer.Ordinal);                     // lower case
    public HashSet<string> ReadOnlyIndex { get; } = new(StringComparer.Ordinal);             // lower case
    public List<ReferenceExample> References { get; } = new();
    public string IndexText { get; private set; } = "";
    public string SystemPromptBase { get; private set; } = "";

    public static readonly HashSet<string> ReadVerbs = new(StringComparer.Ordinal)
        { "get", "find", "test", "resolve", "split", "join", "assert", "convertto", "convertfrom" };

    private static JsonNode? ReadJson(IEnumerable<string> dirs, string file)
    {
        foreach (var d in dirs)
        {
            var p = Path.Combine(d, file);
            if (!File.Exists(p)) continue;
            try { return JsonNode.Parse(File.ReadAllText(p)); } catch (Exception) { }
        }
        return null;
    }

    private static string S(JsonNode? n) => n is JsonValue v && v.TryGetValue<string>(out var s) ? s : "";

    /// <summary>Loads from the first folder that has each file (a user folder can override the shipped data).</summary>
    public static CommandIndex Load(params string[] dataDirs)
    {
        var idx = new CommandIndex();
        if (ReadJson(dataDirs, "commands_index.json")?["commands"] is JsonArray cmds)
        {
            foreach (var c in cmds)
            {
                var name = S(c?["name"]);
                if (name.Length == 0) continue;
                if (idx.NameSet.Add(name)) idx.Names.Add(name);
                idx.FromVersion[name] = S(c?["from_version"]);
                if (c?["aliases"] is JsonArray al)
                    foreach (var a in al) { var s = S(a); if (s.Length > 0) idx.AliasToName[s.ToLowerInvariant()] = name; }
            }
        }
        if (ReadJson(dataDirs, "commands_docs.json") is JsonObject docs)
        {
            foreach (var (name, d) in docs)
            {
                if (d is not JsonObject o) continue;
                var syntax = (o["syntax"] as JsonArray)?.Select(S).ToList() ?? new();
                var examples = (o["examples"] as JsonArray)?.Select(e => (S(e?["code"]), S(e?["description"]))).ToList() ?? new();
                idx.Docs[name] = new CommandDoc(S(o["synopsis"]), syntax, examples);
            }
        }
        if (ReadJson(dataDirs, "reference_examples.json") is JsonArray refs)
            foreach (var r in refs)
                idx.References.Add(new ReferenceExample(S(r?["title"]), S(r?["notes"]), S(r?["code"]), S(r?["keywords"])));
        foreach (var n in idx.Names) idx.Known.Add(n.ToLowerInvariant());
        foreach (var a in idx.AliasToName.Keys) idx.Known.Add(a);
        foreach (var n in idx.Names)
            if (ReadVerbs.Contains(n.Split('-')[0].ToLowerInvariant())) idx.ReadOnlyIndex.Add(n.ToLowerInvariant());
        idx.IndexText = idx.BuildIndexText();
        foreach (var d in dataDirs)
        {
            var p = Path.Combine(d, "system_prompt.txt");
            if (File.Exists(p)) { idx.SystemPromptBase = File.ReadAllText(p).Replace("\r\n", "\n"); break; }
        }
        return idx;
    }

    private static (string Verb, string Noun) Split(string name)
    {
        var i = name.IndexOf('-');
        return i < 0 ? (name, "") : (name[..i], name[(i + 1)..]);
    }

    private string BuildIndexText()
    {
        var byVerb = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var name in Names)
        {
            var (verb, noun) = Split(name);
            var ver = FromVersion.GetValueOrDefault(name) ?? "";
            var major = ver.Split('.')[0];
            var newer = major.Length > 0 && major.All(char.IsDigit) && int.TryParse(major, out var m) && m >= 24;
            if (!byVerb.TryGetValue(verb, out var list)) byVerb[verb] = list = new();
            list.Add(noun + (newer ? "@" + ver : ""));
        }
        var lines = byVerb.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}-: " + string.Join(", ", kv.Value));
        var text = string.Join("\n", lines);
        if (AliasToName.Count > 0 && AliasToName.Count < 200)
            text += "\nAliases: " + string.Join(", ", AliasToName.OrderBy(kv => kv.Key, StringComparer.Ordinal).Select(kv => $"{kv.Key}={kv.Value}"));
        return text;
    }

    private static readonly Regex WordRe = new(@"[A-Z]?[a-z]+|[A-Z]+(?![a-z])|\d+");

    public static HashSet<string> Words(string text) =>
        WordRe.Matches(text ?? "").Where(m => m.Length > 2).Select(m => m.Value.ToLowerInvariant().TrimEnd('s')).ToHashSet(StringComparer.Ordinal);

    public List<ReferenceExample> RelevantReferences(string query, int limit = 2)
    {
        var q = Words(query);
        return References
            .Select(ex => (Score: Words(ex.Keywords).Count(q.Contains), Ex: ex))
            .Where(t => t.Score >= 2)
            .OrderByDescending(t => t.Score)   // stable, like Python's sort
            .Take(limit).Select(t => t.Ex).ToList();
    }

    private static readonly HashSet<string> QueryNoise = new(StringComparer.Ordinal)
        { "setting", "settings", "general", "value", "values", "property", "properties", "detail", "details" };

    private static readonly Dictionary<string, string[]> QuerySynonyms = new(StringComparer.Ordinal)
    {
        ["retention"] = ["storage"], ["retain"] = ["storage"], ["archives"] = ["archive", "storage"],
        ["archive"] = ["storage"], ["recorder"] = ["recording", "server"], ["recorders"] = ["recording", "server"],
        ["users"] = ["role"], ["user"] = ["role"], ["permissions"] = ["role"], ["image"] = ["snapshot"],
        ["picture"] = ["snapshot"], ["screenshot"] = ["snapshot"],
    };

    private static readonly Dictionary<string, string> QueryVerbs = new(StringComparer.Ordinal)
    {
        ["create"] = "New", ["new"] = "New", ["add"] = "Add", ["delete"] = "Remove", ["remove"] = "Remove",
        ["import"] = "Import", ["export"] = "Export", ["update"] = "Set", ["change"] = "Set", ["set"] = "Set",
        ["modify"] = "Set", ["list"] = "Get", ["show"] = "Get", ["get"] = "Get", ["start"] = "Start", ["stop"] = "Stop",
        ["copy"] = "Copy", ["clear"] = "Clear", ["test"] = "Test",
    };

    private static readonly HashSet<string> CommonVerbs = new(StringComparer.Ordinal) { "Get", "Set", "New", "Remove", "Add" };

    public List<string> RelevantCommands(string query, int limit = 6)
    {
        var raw = Words(query);
        var q = new HashSet<string>(raw, StringComparer.Ordinal);
        q.ExceptWith(QueryNoise);
        foreach (var w in q.ToList())
            if (QuerySynonyms.TryGetValue(w, out var syn)) q.UnionWith(syn);
        var wanted = raw.Where(QueryVerbs.ContainsKey).Select(w => QueryVerbs[w]).ToHashSet(StringComparer.Ordinal);
        if (q.Count == 0) return new();
        var scored = new List<(double Score, string Name)>();
        foreach (var name in Names)
        {
            var (verb, noun) = Split(name);
            var nw = Words(noun);
            var hits = nw.Count(q.Contains);
            if (hits == 0) continue;
            double score = (double)hits / (nw.Count == 0 ? 1 : nw.Count) + hits;
            if (noun.StartsWith("Vms", StringComparison.Ordinal)) score += 0.5;
            if (CommonVerbs.Contains(verb)) score += 0.25;
            if (wanted.Contains(verb)) score += 1;
            scored.Add((score, name));
        }
        scored.Sort((a, b) => a.Score != b.Score ? b.Score.CompareTo(a.Score) : string.CompareOrdinal(a.Name, b.Name));
        return scored.Take(limit).Select(t => t.Name).ToList();
    }

    // Commands almost every request builds on; always listed for the small model alongside the relevant ones.
    private static readonly string[] CoreCommands =
    {
        "Get-VmsCamera", "Set-VmsCamera", "Get-VmsHardware", "Set-VmsHardware", "Get-VmsRecordingServer",
        "Get-VmsStorage", "Get-VmsDeviceStatus", "Get-VmsCameraReport", "Get-VmsManagementServer",
        "Get-VmsRole", "Get-VmsBasicUser", "Get-VmsDeviceGroup", "Get-VmsCameraStream", "Get-Snapshot",
    };

    /// <summary>The full index lists all ~290 commands (about 2,500 tokens). The built-in model is slow to read
    /// that on a processor, so it gets the core commands plus the ~30 most relevant to the request. The check for
    /// invented commands still uses the full index.</summary>
    public string CompactIndexText(string userText, int relevant = 30)
    {
        var picked = new List<string>();
        foreach (var n in CoreCommands.Concat(RelevantCommands(userText, relevant)))
            if (NameSet.Contains(n) && !picked.Contains(n)) picked.Add(n);
        return string.Join(", ", picked.Select(n =>
        {
            var ver = FromVersion.GetValueOrDefault(n) ?? "";
            var major = ver.Split('.')[0];
            return major.Length > 0 && int.TryParse(major, out var m) && m >= 24 ? $"{n}@{ver}" : n;
        }));
    }

    private static readonly Regex StorageWord = new(@"\bstorage\b");
    private static readonly Regex CameraWord = new(@"\bcameras?\b");

    public string BuildSystemPrompt(string userText, StorageTarget? target, string preamble, bool compact)
    {
        var parts = new List<string> { SystemPromptBase.Replace("__PREAMBLE__", preamble) };
        if (target is not null)
        {
            var where = target.RecordingServer.Length > 0 ? $" on recording server '{target.RecordingServer}'" : "";
            parts.Add(
                $"SELECTED TARGET: the user chose the storage profile '{target.Name}'{where} (Id {target.Id}). " +
                "Any storage change in this request must act on exactly this one, picked by its Id, for example " +
                $"$st = Get-VmsRecordingServer | ForEach-Object {{ $_.StorageFolder.Storages }} | Where-Object Id -eq '{target.Id}'. " +
                "Never touch any other storage profile, never use " +
                "a broad filter, and do not ask the user which storage profile to use. Print the name of the storage " +
                "profile the script changed.");
        }
        if (Names.Count > 0)
            parts.Add(compact
                ? "COMMAND INDEX (the MilestonePSTools commands most relevant to this request):\n" + CompactIndexText(userText)
                : "COMMAND INDEX (MilestonePSTools; each line is Verb-Noun combinations):\n" + IndexText);
        var chunks = new List<string>();
        var names = RelevantCommands(userText, compact ? 3 : 6);
        var low = userText.ToLowerInvariant();
        if (StorageWord.IsMatch(low) && CameraWord.IsMatch(low) && NameSet.Contains("Set-VmsDeviceStorage"))
            names = new[] { "Set-VmsDeviceStorage" }.Concat(names.Where(n => n != "Set-VmsDeviceStorage")).ToList();
        foreach (var name in names.Take(compact ? 3 : 7))
        {
            if (!Docs.TryGetValue(name, out var d)) continue;
            var c = new List<string> { $"### {name}", d.Synopsis };
            if (d.Syntax.Count > 0)
            {
                var syn = string.Join("\n", d.Syntax.Take(compact ? 1 : 4));
                var max = compact ? 500 : 1500;
                c.Add("Syntax:\n" + (syn.Length > max ? syn[..max] : syn));
            }
            foreach (var ex in d.Examples.Take(compact ? 1 : 2))
            {
                var desc = ex.Description.Replace("\n", " ");
                if (desc.Length > 200) desc = desc[..200];
                c.Add("Example:\n" + ex.Code + (ex.Description.Length > 0 ? "\n# " + desc : ""));
            }
            chunks.Add(string.Join("\n", c.Where(x => x.Length > 0)));
        }
        if (chunks.Count > 0) parts.Add("RELEVANT COMMAND DOCS:\n\n" + string.Join("\n\n", chunks));
        var refs = RelevantReferences(userText, compact ? 1 : 2);
        if (refs.Count > 0)
            parts.Add("TRUSTED WORKED EXAMPLES from this user's environment. Adapt them, keep the connection preamble, " +
                      "do not copy placeholder paths or names, and ask for real ones. Never use Read-Host, pause or " +
                      "Disconnect.\n\n" + string.Join("\n\n", refs.Select(e => $"### {e.Title}\n{e.Notes}\n```powershell\n{e.Code}\n```")));
        return string.Join("\n\n", parts);
    }
}
