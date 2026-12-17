using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

/// <summary>Emails scheduled reports through Brevo's HTTPS API (no SMTP server needed; Brevo's free plan sends 300
/// emails a day). The settings live in email.json in the user's folder; the API key in it is encrypted with Windows
/// data protection (DPAPI) for the current Windows user, so it is useless if the file is copied elsewhere.</summary>
public sealed class EmailSender(Settings settings, HttpClient http)
{
    public const string ApiUrl = "https://api.brevo.com/v3/smtp/email";
    /// <summary>Attachments above this total are left out (the email says so); the report stays in its folder.</summary>
    public const long MaxAttachmentBytes = 8 * 1024 * 1024;
    private static readonly Regex AddressRe = new(@"^[^@\s,;<>""]+@[^@\s,;<>""]+\.[^@\s,;<>""]+$");
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("XProtectAssistant.Brevo");

    private string FilePath => Path.Combine(settings.UserDir, "email.json");

    private JsonObject Read()
    {
        try { return File.Exists(FilePath) ? JsonNode.Parse(File.ReadAllText(FilePath)) as JsonObject ?? new() : new(); }
        catch (Exception) { return new(); }
    }

    public string Sender => ModelReply.Str(Read()["sender"]);
    public string SenderName => ModelReply.Str(Read()["sender_name"]) is { Length: > 0 } n ? n : "XProtect Assistant";
    public bool HasKey => ModelReply.Str(Read()["api_key"]).Length > 0;
    public bool Configured => HasKey && Sender.Length > 0;

    /// <summary>What the page shows. Never includes the key.</summary>
    public JsonObject Status() => new()
    {
        ["provider"] = "brevo", ["configured"] = Configured, ["key_set"] = HasKey,
        ["sender"] = Sender, ["sender_name"] = SenderName,
    };

    /// <summary>Saves the sender and, when given, a new key (an empty key keeps the saved one; clear_key removes it).</summary>
    public JsonObject Save(JsonObject req)
    {
        var o = Read();
        var sender = ModelReply.Str(req["sender"]).Trim();
        if (sender.Length > 0 && !AddressRe.IsMatch(sender)) throw new ApiException(400, "The sender must be one email address, such as reports@example.com.");
        o["sender"] = sender;
        o["sender_name"] = ModelReply.Str(req["sender_name"]).Trim();
        var key = ModelReply.Str(req["api_key"]).Trim();
        if (ModelReply.Truthy(req["clear_key"])) o.Remove("api_key");
        else if (key.Length > 0)
        {
            if (key.Length < 20 || key.Any(char.IsWhiteSpace)) throw new ApiException(400, "That doesn't look like a Brevo API key (they start with xkeysib-).");
            o["api_key"] = Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(key), Entropy, DataProtectionScope.CurrentUser));
        }
        Directory.CreateDirectory(settings.UserDir);
        File.WriteAllText(FilePath, o.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true }));
        Console.WriteLine($"[email] settings saved (sender {(sender.Length > 0 ? sender : "not set")}, key {(HasKey ? "set" : "not set")})");
        return Status();
    }

    private string Key()
    {
        var stored = ModelReply.Str(Read()["api_key"]);
        if (stored.Length == 0) throw new ApiException(400, "Add a Brevo API key in Email settings first.");
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(stored), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception) { throw new ApiException(400, "The saved Brevo API key can't be read by this Windows user. Enter it again in Email settings."); }
    }

    /// <summary>Splits "a@x.com, b@y.com; c@z.com" into checked addresses (at most 20).</summary>
    public static List<string> ParseAddresses(string raw)
    {
        var list = raw.Split(new[] { ',', ';', '\n', ' ' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var bad = list.Where(a => !AddressRe.IsMatch(a)).ToList();
        if (bad.Count > 0) throw new ApiException(400, "Not an email address: " + string.Join(", ", bad));
        if (list.Count > 20) throw new ApiException(400, "Send to at most 20 addresses.");
        return list;
    }

    /// <summary>Picks the files to attach, smallest first, up to the size limit. Returns what was left out.</summary>
    public static (List<string> Attach, List<string> Skipped) ChooseAttachments(IEnumerable<string> paths)
    {
        var attach = new List<string>(); var skipped = new List<string>(); long total = 0;
        foreach (var p in paths.Where(File.Exists).OrderBy(p => new FileInfo(p).Length))
        {
            var size = new FileInfo(p).Length;
            if (total + size > MaxAttachmentBytes) { skipped.Add(Path.GetFileName(p)); continue; }
            attach.Add(p); total += size;
        }
        return (attach, skipped);
    }

    /// <summary>Sends one email. Returns Brevo's message id; throws ApiException with a plain-English reason.</summary>
    public async Task<string> SendAsync(IReadOnlyList<string> to, string subject, string html, IEnumerable<string> attachments, CancellationToken ct = default)
    {
        if (!Configured) throw new ApiException(400, "Set up email first: Email settings needs a Brevo API key and a sender address.");
        var body = new JsonObject
        {
            ["sender"] = new JsonObject { ["name"] = SenderName, ["email"] = Sender },
            ["to"] = new JsonArray(to.Select(a => (JsonNode)new JsonObject { ["email"] = a }).ToArray()),
            ["subject"] = subject,
            ["htmlContent"] = html,
        };
        var files = attachments.ToList();
        if (files.Count > 0)
            body["attachment"] = new JsonArray(files.Select(f => (JsonNode)new JsonObject
            {
                ["name"] = Path.GetFileName(f), ["content"] = Convert.ToBase64String(File.ReadAllBytes(f)),
            }).ToArray());
        using var req = new HttpRequestMessage(HttpMethod.Post, ApiUrl) { Content = new StringContent(body.ToJsonString(), Encoding.UTF8, "application/json") };
        req.Headers.Add("api-key", Key());
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        HttpResponseMessage resp;
        try { resp = await http.SendAsync(req, ct); }
        catch (HttpRequestException e) { throw new ApiException(502, "Could not reach Brevo (api.brevo.com): " + e.Message); }
        using (resp)
        {
            var text = await resp.Content.ReadAsStringAsync(ct);
            if (resp.IsSuccessStatusCode)
            {
                var id = "";
                try { id = ModelReply.Str(JsonNode.Parse(text)?["messageId"]); } catch (Exception) { }
                Console.WriteLine($"[email] sent '{subject}' to {to.Count} address(es) {id}");
                return id;
            }
            var message = text;
            try { message = ModelReply.Str(JsonNode.Parse(text)?["message"]) is { Length: > 0 } m ? m : text; } catch (Exception) { }
            throw new ApiException(502, ExplainError((int)resp.StatusCode, message));
        }
    }

    /// <summary>A plain-English reason for a failed send, with Brevo's own message after it.</summary>
    public static string ExplainError(int status, string message)
    {
        var m = message.ToLowerInvariant();
        var hint = m switch
        {
            _ when m.Contains("ip") && (m.Contains("unrecognised") || m.Contains("unrecognized") || m.Contains("not authorized") || m.Contains("authorised")) =>
                "Brevo blocked this PC's IP address. Approve it from the security email Brevo sent, or under Security > Authorised IPs in Brevo. ",
            _ when status == 401 || m.Contains("key not found") || m.Contains("unauthorized") =>
                "Brevo did not accept the API key. Check it in Email settings (and that it has Transactional email permission). ",
            _ when m.Contains("sender") =>
                "Brevo did not accept the sender address. Verify it under Senders, Domains & Dedicated IPs in Brevo. ",
            _ when m.Contains("attachment") || m.Contains("extension") =>
                "Brevo refused an attachment. ",
            _ when status == 402 || m.Contains("credit") || m.Contains("limit") =>
                "The Brevo plan's sending limit was reached (the free plan sends 300 a day). ",
            _ => "Brevo did not send the email. ",
        };
        var detail = message.Length > 300 ? message[..300] : message;
        return $"{hint}(HTTP {status}: {detail})";
    }
}
