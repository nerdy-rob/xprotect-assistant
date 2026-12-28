using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

/// <summary>The model sent nothing usable.</summary>
public sealed class BadReplyException(string message) : Exception(message);

/// <summary>Turns whatever a model sent into {explanation, powershell_code, requires_approval}.</summary>
public static class ModelReply
{
    public static readonly JsonObject Schema = new()
    {
        ["type"] = "object",
        ["properties"] = new JsonObject
        {
            ["explanation"] = new JsonObject { ["type"] = "string" },
            ["powershell_code"] = new JsonObject { ["type"] = "string" },
            ["requires_approval"] = new JsonObject { ["type"] = "boolean" },
        },
        ["required"] = new JsonArray("explanation", "powershell_code", "requires_approval"),
        ["additionalProperties"] = false,
    };

    /// <summary>Like Python's str(): text as is, null as empty, anything else as its JSON text.</summary>
    public static string Str(JsonNode? n) => n switch
    {
        null => "",
        JsonValue v when v.TryGetValue<string>(out var s) => s,
        JsonValue v when v.TryGetValue<bool>(out var b) => b ? "True" : "False",
        _ => n.ToJsonString(),
    };

    /// <summary>Like Python's bool(): false, null, 0, "" and empty containers are false.</summary>
    public static bool Truthy(JsonNode? n) => n switch
    {
        null => false,
        JsonValue v when v.TryGetValue<bool>(out var b) => b,
        JsonValue v when v.TryGetValue<string>(out var s) => s.Length > 0,
        JsonValue v when v.TryGetValue<double>(out var d) => d != 0,
        JsonArray a => a.Count > 0,
        JsonObject o => o.Count > 0,
        _ => true,
    };

    // What a small model writes in the script field when it has no script: the field's own name (seen with the built-in
    // model on "what can you do?"), its type, or a word for nothing.
    private static readonly Regex NoScriptRe = new(
        @"^[\s`'""<>\[\](){}#]*(?:powershell[_ -]?(?:code|script)|code|script|string|empty(?:[_ ]string)?|none|null|n/?a|no[_ ]script(?:[_ ]needed)?)[\s`'""<>\[\](){}.;]*$",
        RegexOptions.IgnoreCase);

    /// <summary>The script in a reply; empty when the field holds a placeholder or only comments.</summary>
    public static string Script(JsonObject data)
    {
        var code = Str(data["powershell_code"]);
        return NoScriptRe.IsMatch(code) || Safety.StripLiterals(code).Trim().Length == 0 ? "" : code;
    }

    public static bool RequiresApproval(JsonObject data) =>
        !data.ContainsKey("requires_approval") || Truthy(data["requires_approval"]);

    /// <summary>JSON text with raw control characters inside strings escaped (Python's json.loads(strict=False)).</summary>
    internal static string EscapeControlsInStrings(string text)
    {
        var sb = new StringBuilder(text.Length + 16);
        var inString = false;
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (inString)
            {
                if (c == '\\' && i + 1 < text.Length) { sb.Append(c).Append(text[++i]); continue; }
                if (c == '"') inString = false;
                if (c < 0x20)
                {
                    sb.Append(c switch { '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", '\b' => "\\b", '\f' => "\\f", _ => $"\\u{(int)c:x4}" });
                    continue;
                }
            }
            else if (c == '"') inString = true;
            sb.Append(c);
        }
        return sb.ToString();
    }

    private static readonly JsonDocumentOptions StrictJson = new() { AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow };

    private static JsonObject? TryParseObject(string text)
    {
        try { return JsonNode.Parse(EscapeControlsInStrings(text), documentOptions: StrictJson) as JsonObject; }
        catch (Exception) { return null; }
    }

    private static string UnescapeLoose(string raw)
    {
        try
        {
            var s = JsonSerializer.Deserialize<string>("\"" + EscapeControlsInStrings2(raw) + "\"");
            if (s is not null) return s;
        }
        catch (Exception) { }
        return raw.Replace("\\r\\n", "\n").Replace("\\n", "\n").Replace("\\t", "\t").Replace("\\\"", "\"").Replace("\\\\", "\\");
    }

    // For a bare string body (no surrounding quotes to track): escape every raw control character.
    private static string EscapeControlsInStrings2(string raw)
    {
        var sb = new StringBuilder(raw.Length);
        foreach (var c in raw)
            if (c < 0x20) sb.Append(c switch { '\n' => "\\n", '\r' => "\\r", '\t' => "\\t", _ => $"\\u{(int)c:x4}" });
            else sb.Append(c);
        return sb.ToString();
    }

    private static readonly string[] Keys = { "explanation", "powershell_code", "requires_approval" };

    /// <summary>Recover the three fields from almost-JSON (unescaped quotes, trailing text, stray commas).</summary>
    private static JsonObject? Salvage(string text)
    {
        var found = new List<(int Start, int End, string Key)>();
        foreach (var k in Keys)
        {
            var m = Regex.Match(text, "[\"']?" + k + "[\"']?\\s*[:=]\\s*", RegexOptions.IgnoreCase);
            if (m.Success) found.Add((m.Index, m.Index + m.Length, k));
        }
        if (found.Count == 0) return null;
        found.Sort((a, b) => a.Start != b.Start ? a.Start.CompareTo(b.Start) : string.CompareOrdinal(a.Key, b.Key));
        var o = new JsonObject();
        for (var i = 0; i < found.Count; i++)
        {
            var (_, vstart, k) = found[i];
            var vend = i + 1 < found.Count ? found[i + 1].Start : text.Length;
            var chunk = vend > vstart ? text[vstart..vend] : "";
            chunk = chunk.Trim().TrimEnd(',', '}').Trim();
            if (k == "requires_approval")
                o[k] = !Regex.IsMatch(chunk, "^false", RegexOptions.IgnoreCase);
            else
            {
                chunk = chunk.TrimEnd().TrimEnd(',').TrimEnd();
                if (chunk.Length == 0 || chunk[0] is '"' or '\'') chunk = chunk.Length > 0 ? chunk[1..] : chunk;
                if (chunk.Length > 0 && chunk[^1] is '"' or '\'') chunk = chunk[..^1];
                o[k] = UnescapeLoose(chunk);
            }
        }
        return o.ContainsKey("powershell_code") || o.ContainsKey("explanation") ? o : null;
    }

    private static readonly Regex OuterFence = new(@"^```(?:json)?\s*|\s*```$", RegexOptions.IgnoreCase);
    private static readonly Regex CodeFence = new(@"```(?:powershell|ps1|pwsh)?\s*\n(.*?)```", RegexOptions.Singleline | RegexOptions.IgnoreCase);
    private static readonly Regex AnyFence = new(@"```.*?```", RegexOptions.Singleline);

    /// <summary>Never throws on prose: a plain-text answer becomes an explanation, and a fenced code block becomes
    /// the script (flagged for approval). Only an empty reply is an error.</summary>
    public static JsonObject ParseLoose(string? text)
    {
        var raw = (text ?? "").Trim();
        if (raw.Length == 0)
            throw new BadReplyException("The model returned an empty reply. Try again, or use a larger model or a longer context window.");
        var t = OuterFence.Replace(raw, "").Trim();
        int start = t.IndexOf('{'), end = t.LastIndexOf('}');
        var candidates = new List<string> { t };
        if (start != -1 && end > start) candidates.Add(t[start..(end + 1)]);
        foreach (var cand in candidates)
            if (TryParseObject(cand) is { } d) return d;
        if (Salvage(t) is { } s) return s;
        var fence = CodeFence.Match(raw);
        if (fence.Success)
        {
            var expl = AnyFence.Replace(raw, "").Trim();
            return new JsonObject
            {
                ["explanation"] = expl.Length > 0 ? expl : "Script returned by the model.",
                ["powershell_code"] = fence.Groups[1].Value.Trim(),
                ["requires_approval"] = true,
            };
        }
        return new JsonObject { ["explanation"] = raw, ["powershell_code"] = "", ["requires_approval"] = false };
    }
}
