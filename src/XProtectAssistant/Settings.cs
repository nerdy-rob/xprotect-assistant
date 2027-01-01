using System.Reflection;
using System.Security.Cryptography;
using System.Text;

namespace XProtectAssistant;

/// <summary>Settings from environment variables, then %LOCALAPPDATA%\XProtectAssistant\.env, then a .env beside the exe.</summary>
public sealed class Settings
{
    public string AppDir { get; private init; } = AppContext.BaseDirectory;
    public string UserDir { get; private init; } = "";
    private volatile Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _saveLock = new();

    public static Settings Load(string? appDir = null, string? userDir = null)
    {
        appDir ??= AppContext.BaseDirectory;
        userDir ??= Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XProtectAssistant");
        try { Directory.CreateDirectory(userDir); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        var s = new Settings { AppDir = appDir, UserDir = userDir };
        s.Reload();
        return s;
    }

    private void Reload()
    {
        var values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ReadEnv(Path.Combine(AppDir, ".env"), values);
        ReadEnv(UserEnvPath, values);   // the user's own file wins over one beside the exe
        _values = values;
    }

    /// <summary>Changes settings in the user's file and in this object. Everything else in the file stays as it was. An
    /// empty value brings the default back.</summary>
    public void Save(IReadOnlyDictionary<string, string> changes)
    {
        lock (_saveLock)
        {
            var lines = (File.Exists(UserEnvPath) ? File.ReadAllLines(UserEnvPath) : DefaultEnv.ReplaceLineEndings("\n").Split('\n')).ToList();
            foreach (var (key, value) in changes)
            {
                if (value.Any(char.IsControl)) throw new ArgumentException($"{key} cannot hold more than one line.");
                // Reading takes off one pair of quotes, and without them cuts the value at " #".
                var quote = value.Contains('#') || value.StartsWith('"') || value.StartsWith('\'');
                var line = $"{key}={(quote ? $"\"{value}\"" : value)}";
                var at = lines.FindLastIndex(l => KeyOf(l).Equals(key, StringComparison.OrdinalIgnoreCase));   // the last one counts
                if (at >= 0) lines[at] = line; else lines.Add(line);
            }
            Directory.CreateDirectory(UserDir);
            var tmp = UserEnvPath + ".tmp";
            File.WriteAllLines(tmp, lines);
            File.Move(tmp, UserEnvPath, true);
            Reload();
        }
    }

    private static string KeyOf(string line)
    {
        line = line.Trim();
        if (line.StartsWith("export ", StringComparison.Ordinal)) line = line[7..].TrimStart();
        var eq = line.IndexOf('=');
        return eq <= 0 || line.StartsWith('#') ? "" : line[..eq].Trim();
    }

    public static Settings FromValues(IDictionary<string, string> values, string? appDir = null, string? userDir = null)
    {
        var s = new Settings { AppDir = appDir ?? AppContext.BaseDirectory, UserDir = userDir ?? Path.GetTempPath() };
        s._values = new Dictionary<string, string>(values, StringComparer.OrdinalIgnoreCase);
        return s;
    }

    private static void ReadEnv(string path, Dictionary<string, string> values)
    {
        string[] lines;
        try { lines = File.ReadAllLines(path); } catch (IOException) { return; } catch (UnauthorizedAccessException) { return; }
        foreach (var raw in lines)
        {
            var key = KeyOf(raw);
            if (key.Length == 0) continue;
            var value = raw[(raw.IndexOf('=') + 1)..].Trim();
            if (value.Length >= 2 && (value[0] == '"' || value[0] == '\'') && value[^1] == value[0])
                value = value[1..^1];
            else
            {
                var hash = value.IndexOf(" #", StringComparison.Ordinal);
                if (hash >= 0) value = value[..hash].TrimEnd();
            }
            values[key] = value;
        }
    }

    /// <summary>A setting, or the default when it is missing or blank.</summary>
    public string Get(string name, string fallback = "")
    {
        var env = Environment.GetEnvironmentVariable(name);
        if (!string.IsNullOrWhiteSpace(env)) return env.Trim();
        return _values.TryGetValue(name, out var v) && !string.IsNullOrWhiteSpace(v) ? v.Trim() : fallback;
    }

    /// <summary>The value comes from Windows itself, which wins over the settings file.</summary>
    public static bool FromWindows(string name) => !string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(name));

    private const string Protected = "protected:";
    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("XProtectAssistant.Settings");

    /// <summary>A key or password as the settings window saves it: encrypted for this Windows user.</summary>
    public static string Protect(string secret) =>
        Protected + Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(secret), Entropy, DataProtectionScope.CurrentUser));

    /// <summary>A key or password, also one typed into the file as it is. Empty when another Windows user saved it.</summary>
    public string Secret(string name)
    {
        var v = Get(name);
        if (!v.StartsWith(Protected, StringComparison.Ordinal)) return v;
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(v[Protected.Length..]), Entropy, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException) { return ""; }
    }

    public int GetInt(string name, int fallback) => int.TryParse(Get(name), out var v) ? v : fallback;

    private bool On(string name, bool fallback) => Get(name, fallback ? "1" : "0").ToLowerInvariant() is "1" or "true" or "yes" or "on";

    public double GetDouble(string name, double fallback) =>
        double.TryParse(Get(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) ? v : fallback;

    public string Provider => Get("AI_PROVIDER", "local").ToLowerInvariant();
    public string AnthropicKey => Secret("ANTHROPIC_API_KEY");
    public string AnthropicModel => Get("ANTHROPIC_MODEL", "claude-sonnet-5-5");
    public string OpenAiKey => Secret("OPENAI_API_KEY");
    public string OpenAiModel => Get("OPENAI_MODEL", "gpt-4o");
    public string OpenAiBaseUrl => Get("OPENAI_BASE_URL", "https://api.openai.com/v1").TrimEnd('/');
    /// <summary>auto (graphics card through DirectML, else the processor), dml or cpu.</summary>
    public string LocalDevice => Get("LOCAL_DEVICE", "auto").ToLowerInvariant();
    public bool CompactPrompt => Provider == "local" && Get("LOCAL_PROMPT", "compact").ToLowerInvariant() == "compact";
    /// <summary>After an app update that comes with a newer built-in model, fetch that model without asking.</summary>
    public bool AutoModelDownload => On("AUTO_MODEL_DOWNLOAD", true);
    /// <summary>Look for a newer version of the app once a day. Looking by hand always works.</summary>
    public bool UpdateCheck => On("UPDATE_CHECK", true);
    public int LocalMaxTokens => Math.Clamp(GetInt("LOCAL_MAX_TOKENS", 2048), 256, 16384);
    public int ConnectTimeout => GetInt("CONNECT_TIMEOUT", 45);
    public int ScriptTimeout => GetInt("SCRIPT_TIMEOUT", 120);
    /// <summary>Keep a connected PowerShell open for the built-in read-only reports and checks.</summary>
    public bool ReusePowerShell => Get("REUSE_POWERSHELL", "1") is not ("0" or "false" or "no" or "off");
    public double GlanceMinutes => GetDouble("GLANCE_MINUTES", 5);
    /// <summary>Days of status checks kept on this PC for the dashboard's charts.</summary>
    public int HistoryDays => Math.Clamp(GetInt("HISTORY_DAYS", 90), 1, 730);
    /// <summary>Hours between the dashboard's retention checks; 0 turns them off.</summary>
    public double RetentionHours => GetDouble("DASHBOARD_RETENTION_HOURS", 24);
    public string Host => Get("HOST", "127.0.0.1");
    public int Port => GetInt("PORT", 8000);
    /// <summary>Lets phones and other computers on the local network open the page: view only, each with its own sign-in.</summary>
    public bool PhoneAccess => On("PHONE_ACCESS", false);
    public int PhonePort => GetInt("PHONE_PORT", 8001);
    /// <summary>A .pfx file with a certificate, for HTTPS. Without one, phones use plain HTTP.</summary>
    public string PhoneCertificate => Get("PHONE_CERTIFICATE").Trim('"');
    public string PhoneCertificatePassword => Secret("PHONE_CERTIFICATE_PASSWORD");
    public string PowerShellExe => Get("POWERSHELL_EXE").Trim('"');

    public string UserEnvPath => Path.Combine(UserDir, ".env");

    public static string Version
    {
        get
        {
            var v = typeof(Settings).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "dev";
            var plus = v.IndexOf('+');
            return plus > 0 ? v[..plus] : v;
        }
    }

    /// <summary>This app's own address, as a browser on this PC reaches it.</summary>
    public string AppUrl()
    {
        var host = Host;
        if (host is "0.0.0.0" or "::" or "localhost") host = "127.0.0.1";
        return $"http://{host}:{Port}";
    }

    public const string DefaultEnv = """
        # XProtect Assistant settings. Easier to change in the app: Settings, at the top of the page.
        # Restart the app after changing this file by hand.

        # Which AI to use: local (the built-in model, which the app downloads once), anthropic or openai
        AI_PROVIDER=local

        # Claude (AI_PROVIDER=anthropic)
        ANTHROPIC_API_KEY=
        ANTHROPIC_MODEL=claude-sonnet-5-5

        # OpenAI or any OpenAI-compatible server such as LM Studio (AI_PROVIDER=openai)
        OPENAI_API_KEY=
        OPENAI_MODEL=gpt-4o
        OPENAI_BASE_URL=https://api.openai.com/v1

        # Built-in model: auto uses the graphics card when it can, otherwise the processor (auto, dml or cpu)
        LOCAL_DEVICE=auto
        # Folder of another ONNX Runtime GenAI model to use instead of the built-in one
        LOCAL_MODEL_PATH=
        # compact sends the small model a shorter prompt; full sends everything
        LOCAL_PROMPT=compact
        LOCAL_MAX_TOKENS=2048
        # 1 fetches a newer built-in model (1.4 GB) by itself when an app update comes with one; 0 asks first
        AUTO_MODEL_DOWNLOAD=1

        # 1 looks on GitHub once a day for a newer version of the app and shows it on the page; 0 only looks when you ask
        UPDATE_CHECK=1

        # Seconds to wait for the connection step, and for a script
        CONNECT_TIMEOUT=45
        SCRIPT_TIMEOUT=120
        # 1 keeps PowerShell open and connected between the built-in reports, which is faster; 0 starts a new one each time
        REUSE_POWERSHELL=1
        # Full path to powershell.exe or pwsh.exe if auto-detection fails
        POWERSHELL_EXE=
        # Minutes between status checks for the status strip and the dashboard (0 turns both off)
        GLANCE_MINUTES=5
        # Days of status checks to keep on this PC for the dashboard's charts
        HISTORY_DAYS=90
        # Hours between the dashboard's retention checks (0 turns them off)
        DASHBOARD_RETENTION_HOURS=24

        HOST=127.0.0.1
        PORT=8000

        # 1 lets phones on the local network open the page on PHONE_PORT: view only, and each signs in to XProtect
        PHONE_ACCESS=0
        PHONE_PORT=8001
        # Optional HTTPS for phones: a .pfx certificate file and its password. Without it, passwords cross the network unencrypted
        PHONE_CERTIFICATE=
        PHONE_CERTIFICATE_PASSWORD=
        """;
}
