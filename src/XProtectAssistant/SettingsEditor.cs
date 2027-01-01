using System.Globalization;
using System.Net.Sockets;
using System.Text.Json.Nodes;

namespace XProtectAssistant;

/// <summary>The settings window: which settings it has, what they may be, and putting a change to work at once. The values
/// stay in the settings file (Settings.cs); what is not listed here can still be set there. Only the page on this PC has
/// these calls, not the one for phones.</summary>
public sealed class SettingsEditor(Settings settings, HttpClient http, Assistant assistant, PhoneServer phones, CurrentLlm llm)
{
    /// <summary>Called when the built-in model is chosen, or should load in another way.</summary>
    public Action? StartLocalModel { get; set; }

    /// <param name="Kind">switch, choice, number, text, secret, file or folder</param>
    /// <param name="When">Only shown while another setting has this value, as KEY=value</param>
    public sealed record Item(string Key, string Section, string Label, string Kind, string Default = "", string Help = "", string When = "",
                              double Min = 0, double Max = 0, string Unit = "", string[]? Choices = null);

    private const string Startup = "START_WITH_WINDOWS";   // not in the file: Windows keeps it

    public static readonly Item[] Items =
    {
        new("AI_PROVIDER", "AI", "Which AI to use", "choice", "local", Choices: new[]
        {
            "local|Built-in model|Free, and nothing leaves this PC. Needs a one-time download.",
            "anthropic|Claude|Usually better answers. Needs an API key from Anthropic; your questions go to Anthropic.",
            "openai|OpenAI or compatible|OpenAI with an API key, or your own server such as LM Studio.",
        }),
        new("LOCAL_DEVICE", "AI", "Run it on", "choice", "auto", When: "AI_PROVIDER=local",
            Choices: new[] { "auto|Graphics card when possible", "dml|Graphics card only", "cpu|Processor only" }),
        new("AUTO_MODEL_DOWNLOAD", "AI", "Download a newer model by itself", "switch", "1",
            "1.4 GB, when an app update comes with a newer model. Otherwise the page asks first.", "AI_PROVIDER=local"),
        new("ANTHROPIC_API_KEY", "AI", "API key", "secret", "", "Make one at platform.claude.com, under API keys.", "AI_PROVIDER=anthropic"),
        new("ANTHROPIC_MODEL", "AI", "Model", "text", "claude-sonnet-5-5", "Check connection fills in the list of models your key can use.", "AI_PROVIDER=anthropic"),
        new("OPENAI_BASE_URL", "AI", "Server address", "text", "https://api.openai.com/v1", "For LM Studio on this PC: http://localhost:1234/v1", "AI_PROVIDER=openai"),
        new("OPENAI_API_KEY", "AI", "API key", "secret", "", "Your own server may not need one.", "AI_PROVIDER=openai"),
        new("OPENAI_MODEL", "AI", "Model", "text", "gpt-4o", "Check connection fills in the list of models this server has.", "AI_PROVIDER=openai"),

        new("PHONE_ACCESS", "Phones", "Let phones on the local network open the page", "switch", "0",
            "View only. Each phone signs in with its own XProtect account. Windows may ask to allow it through the firewall."),
        new("PHONE_PORT", "Phones", "Port for phones", "number", "8001", "", "PHONE_ACCESS=1", 1, 65535),
        new("PHONE_CERTIFICATE", "Phones", "Certificate for HTTPS (optional)", "file", "",
            "A .pfx file that the phones trust. Without one, passwords cross your network unencrypted.", "PHONE_ACCESS=1"),
        new("PHONE_CERTIFICATE_PASSWORD", "Phones", "Password of the certificate file", "secret", When: "PHONE_ACCESS=1"),

        new("GLANCE_MINUTES", "Dashboard", "Check XProtect every", "number", "5", "For the figures at the top of the page and the dashboard. 0 turns both off.", "", 0, 1440, "minutes"),
        new("DASHBOARD_RETENTION_HOURS", "Dashboard", "Check retention every", "number", "24", "This check can take minutes. 0 turns it off.", "", 0, 8760, "hours"),
        new("HISTORY_DAYS", "Dashboard", "Keep history for", "number", "90", "For the dashboard's charts. With a lower number, older checks are deleted.", "", 1, 730, "days"),

        new(Startup, "General", "Start with Windows", "switch", "0", "Scheduled reports only run while the app is running."),
        new("UPDATE_CHECK", "General", "Look for a new version once a day", "switch", "1", "On GitHub. Check for updates always works."),
        new("PORT", "General", "Port of this page", "number", "8000", "Change it when another program needs this one.", "", 1, 65535),

        new("SCRIPT_TIMEOUT", "Advanced", "Stop a script after", "number", "120", "", "", 10, 7200, "seconds"),
        new("CONNECT_TIMEOUT", "Advanced", "Stop connecting after", "number", "45", "", "", 5, 600, "seconds"),
        new("REUSE_POWERSHELL", "Advanced", "Keep PowerShell open between reports", "switch", "1", "Makes the built-in reports faster."),
        new("POWERSHELL_EXE", "Advanced", "PowerShell to use", "file", "", "Empty finds it by itself."),
        new("LOCAL_MODEL_PATH", "Advanced", "Folder of another built-in model", "folder", "", "An ONNX Runtime GenAI model. Empty uses the one that belongs to this version."),
        new("LOCAL_PROMPT", "Advanced", "Instructions for the built-in model", "choice", "compact", Choices: new[] { "compact|Short (faster)", "full|Everything" }),
        new("LOCAL_MAX_TOKENS", "Advanced", "Longest answer of the built-in model", "number", "2048", "", "", 256, 16384, "tokens"),
    };

    private readonly SemaphoreSlim _busy = new(1, 1);
    private readonly int _port = settings.Port;   // the one the page is served on now

    private string Value(Item i)
    {
        if (i.Key == Startup) { try { return Tray.StartsWithWindows ? "1" : "0"; } catch (Exception) { return "0"; } }
        var v = settings.Get(i.Key, i.Default);
        return i.Kind switch
        {
            "switch" => v.ToLowerInvariant() is "1" or "true" or "yes" or "on" ? "1" : "0",
            "choice" => i.Choices!.Select(c => c.Split('|')[0]).FirstOrDefault(c => c.Equals(v, StringComparison.OrdinalIgnoreCase)) ?? i.Default,
            "number" => double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _) ? v : i.Default,
            "file" or "folder" => v.Trim('"'),
            _ => v,
        };
    }

    /// <summary>For the page. Of a key or password it only says whether there is one.</summary>
    public JsonObject Read()
    {
        var items = new JsonArray();
        foreach (var i in Items)
        {
            var secret = i.Kind == "secret";
            var o = new JsonObject
            {
                ["key"] = i.Key, ["section"] = i.Section, ["label"] = i.Label, ["kind"] = i.Kind, ["help"] = i.Help, ["when"] = i.When,
                ["value"] = secret ? "" : Value(i), ["default"] = i.Default, ["fixed"] = i.Key != Startup && Settings.FromWindows(i.Key),
            };
            if (i.Kind == "number") { o["min"] = i.Min; o["max"] = i.Max; o["unit"] = i.Unit; }
            if (secret)
            {
                o["saved"] = settings.Get(i.Key).Length > 0;
                o["unreadable"] = (bool)o["saved"]! && settings.Secret(i.Key).Length == 0;
            }
            if (i.Choices is not null)
                o["choices"] = new JsonArray(i.Choices.Select(c => c.Split('|')).Select(c => (JsonNode)new JsonObject
                    { ["value"] = c[0], ["label"] = c[1], ["help"] = c.Length > 2 ? c[2] : "" }).ToArray());
            items.Add(o);
        }
        return new JsonObject { ["items"] = items, ["file"] = settings.UserEnvPath, ["restart"] = settings.Port != _port || llm.Local.NeedsRestart };
    }

    /// <summary>Saves {"values": {KEY: "new value", or null for the default}} and uses it straight away.</summary>
    public async Task<JsonObject> SaveAsync(JsonObject req)
    {
        var values = req["values"] as JsonObject ?? throw new ApiException(422, "Expected the changed values.");
        await _busy.WaitAsync();
        try
        {
            var changes = new Dictionary<string, string>();
            string? startup = null;
            foreach (var (key, node) in values)
            {
                var item = Items.FirstOrDefault(i => i.Key == key) ?? throw new ApiException(400, $"{key} is not a setting of this window.");
                var value = Checked(item, node is null ? "" : ModelReply.Str(node).Trim());
                if (key == Startup) { startup = value; continue; }
                if (Settings.FromWindows(key)) throw new ApiException(409, $"{item.Label} is set by the Windows environment variable {key}. Change it there.");
                changes[key] = value;
            }
            CheckTogether(changes);
            // Encrypted last, so the checks above see what was typed
            foreach (var i in Items.Where(i => i.Kind == "secret" && changes.GetValueOrDefault(i.Key) is { Length: > 0 }))
                changes[i.Key] = Settings.Protect(changes[i.Key]);

            if (startup is not null)
                try { Tray.StartsWithWindows = startup == "1"; } catch (Exception e) { throw new ApiException(500, "Could not change Start with Windows: " + e.Message); }
            if (changes.Count > 0)
            {
                var before = Items.ToDictionary(i => i.Key, i => settings.Get(i.Key, i.Default));
                try { settings.Save(changes); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw new ApiException(500, "Could not write the settings file: " + e.Message); }
                // Compared with the whole file, which may also have been changed by hand since the app started
                var changed = Items.Where(i => settings.Get(i.Key, i.Default) != before[i.Key]).Select(i => i.Key).ToHashSet();
                Console.WriteLine("[settings] changed: " + string.Join(", ", changed));
                await Apply(changed);
            }
            var o = Read();
            o["problem"] = changes.Keys.Any(k => k.StartsWith("PHONE_", StringComparison.Ordinal)) ? phones.Error : "";
            return o;
        }
        finally { _busy.Release(); }
    }

    private static string Checked(Item i, string v)
    {
        if (v.Length > 1000 || v.Any(char.IsControl)) throw new ApiException(400, $"{i.Label}: that value cannot be used.");
        if (v.Length == 0) return i.Kind is "switch" ? i.Default : "";
        switch (i.Kind)
        {
            case "switch" when v is not ("0" or "1"):
            case "choice" when i.Choices!.All(c => c.Split('|')[0] != v):
                throw new ApiException(400, $"{i.Label}: that value cannot be used.");
            case "number":
                // Minutes and hours may have a fraction, the rest not
                var fraction = i.Unit is "minutes" or "hours";
                if (!double.TryParse(v, fraction ? NumberStyles.AllowDecimalPoint : NumberStyles.None, CultureInfo.InvariantCulture, out var n) || n < i.Min || n > i.Max)
                    throw new ApiException(400, $"{i.Label}: enter a number from {i.Min.ToString(CultureInfo.InvariantCulture)} to {i.Max.ToString(CultureInfo.InvariantCulture)}.");
                break;
            case "file" or "folder":
                v = v.Trim('"');
                if (i.Kind == "file" ? !File.Exists(v) : !Directory.Exists(v)) throw new ApiException(400, $"{i.Label}: {v} was not found.");
                if (i.Key == "POWERSHELL_EXE" && Path.GetFileName(v).ToLowerInvariant() is not ("powershell.exe" or "pwsh.exe"))
                    throw new ApiException(400, $"{i.Label}: choose powershell.exe or pwsh.exe.");
                if (i.Key == "LOCAL_MODEL_PATH" && !File.Exists(Path.Combine(v, "genai_config.json")))
                    throw new ApiException(400, $"{i.Label}: that folder has no genai_config.json, so it does not hold a model.");
                break;
            case "text" when i.Key == "OPENAI_BASE_URL":
                if (!Uri.TryCreate(v, UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https") || u.UserInfo.Length > 0)
                    throw new ApiException(400, $"{i.Label}: enter an address such as https://api.openai.com/v1.");
                break;
        }
        return v;
    }

    private void CheckTogether(Dictionary<string, string> changes)
    {
        // A saved key only goes to the server it was entered for. Otherwise a changed address would hand it to another one.
        if (changes.TryGetValue("OPENAI_BASE_URL", out var address) && !changes.ContainsKey("OPENAI_API_KEY") && settings.Get("OPENAI_API_KEY").Length > 0)
        {
            static string Server(string url) => Uri.TryCreate(url, UriKind.Absolute, out var u) ? u.GetLeftPart(UriPartial.Authority) : url;
            var to = address.Length > 0 ? address : Items.First(i => i.Key == "OPENAI_BASE_URL").Default;
            if (!Server(to).Equals(Server(settings.OpenAiBaseUrl), StringComparison.OrdinalIgnoreCase))
                throw new ApiException(400, "The server address changed, so the saved API key is not sent there. Enter the key for the new server, or remove the saved one.");
        }
        int Port(string key) => int.Parse(changes.GetValueOrDefault(key) is { Length: > 0 } v ? v : changes.ContainsKey(key)
            ? Items.First(i => i.Key == key).Default : (key == "PORT" ? settings.Port : settings.PhonePort).ToString(CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        if ((changes.ContainsKey("PORT") || changes.ContainsKey("PHONE_PORT") || changes.ContainsKey("PHONE_ACCESS")) && Port("PORT") == Port("PHONE_PORT"))
            throw new ApiException(400, "Port for phones: it must be another one than the port of this page.");
        // The page is where settings are changed, so it must be able to start on the new port
        if (changes.ContainsKey("PORT") && Port("PORT") is var port && port != _port && port != settings.Port && InUse(port))
            throw new ApiException(400, $"Port of this page: another program already uses {port}.");
    }

    private bool InUse(int port)
    {
        try
        {
            var address = settings.Host is "0.0.0.0" or "::" or "localhost" ? "127.0.0.1" : settings.Host;
            using var l = new TcpListener(System.Net.IPAddress.Parse(address), port);
            l.Start();
            return false;
        }
        catch (Exception e) when (e is SocketException or FormatException) { return e is SocketException; }
    }

    private async Task Apply(HashSet<string> changed)
    {
        bool Any(params string[] keys) => keys.Any(changed.Contains);
        if (Any("AI_PROVIDER", "LOCAL_DEVICE", "LOCAL_MODEL_PATH", "AUTO_MODEL_DOWNLOAD"))
        {
            // In the background: loading a model takes a while, and a question being answered finishes first
            _ = Task.Run(async () =>
            {
                try
                {
                    if (Any("AI_PROVIDER", "LOCAL_DEVICE", "LOCAL_MODEL_PATH")) await llm.Local.UnloadAsync();
                    if (settings.Provider is not ("anthropic" or "openai")) StartLocalModel?.Invoke();
                }
                catch (Exception e) { Console.WriteLine("[settings] could not switch the AI: " + e.Message); }
            });
        }
        if (Any("HISTORY_DAYS")) assistant.History.KeepDays = settings.HistoryDays;
        if (Any("REUSE_POWERSHELL", "POWERSHELL_EXE")) assistant.Ps.ResetSessions();
        if (Any("PHONE_ACCESS") || settings.PhoneAccess && Any("PHONE_PORT", "PHONE_CERTIFICATE", "PHONE_CERTIFICATE_PASSWORD")) await phones.RestartAsync();
    }

    /// <summary>Tries the saved key and address of the chosen AI, and lists the models it offers.</summary>
    public async Task<JsonObject> CheckAsync(CancellationToken ct)
    {
        var provider = settings.Provider;
        if (provider is not ("anthropic" or "openai")) throw new ApiException(400, "The built-in model needs no connection.");
        if (!llm.Configured) throw new ApiException(400, "Enter an API key first.");
        using var soon = CancellationTokenSource.CreateLinkedTokenSource(ct);
        soon.CancelAfter(TimeSpan.FromSeconds(20));
        try
        {
            var models = await Http.ListModels(settings, http, provider, soon.Token);
            return new JsonObject { ["models"] = new JsonArray(models.Select(m => (JsonNode)m).ToArray()), ["found"] = models.Contains(llm.ModelLabel) };
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { throw new ApiException(502, "No answer within 20 seconds."); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            throw new ApiException(502, e.Message.StartsWith("HTTP 401", StringComparison.Ordinal) ? "The API key was not accepted." : "That did not work: " + e.Message);
        }
    }

    public async Task<string?> BrowseAsync(string key) => key switch
    {
        "PHONE_CERTIFICATE" => await Tray.BrowseFile("Choose the certificate for phones", "Certificate (*.pfx;*.p12)|*.pfx;*.p12"),
        "POWERSHELL_EXE" => await Tray.BrowseFile("Choose PowerShell", "PowerShell|powershell.exe;pwsh.exe"),
        "LOCAL_MODEL_PATH" => await Tray.BrowseFolder(Value(Items.First(i => i.Key == key)), "Choose the folder of the model"),
        _ => throw new ApiException(400, "There is nothing to browse for."),
    };
}
