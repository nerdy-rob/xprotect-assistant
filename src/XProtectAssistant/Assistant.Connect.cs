using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace XProtectAssistant;

public sealed partial class Assistant
{
    private readonly string ConnFile;
    // MilestonePSTools keeps all saved connections in one file, so only one script at a time may change it.
    private static readonly SemaphoreSlim ProfileLock = new(1, 1);
    private static readonly Regex ServerRe = new(@"^https?://[A-Za-z0-9.\-\[\]:]+(/[A-Za-z0-9._~\-/]*)?$", RegexOptions.IgnoreCase);

    // Parameters travel in environment variables and the password on stdin, so nothing user-supplied is ever
    // pasted into script text and no secret is on a command line.
    private const string ConnectScript = """

        $ErrorActionPreference = 'Stop'
        $ProgressPreference = 'SilentlyContinue'
        try {
        Import-Module MilestonePSTools
        $p = @{ Name = $env:XPA_PROFILE; AcceptEula = $true }
        if ($env:XPA_CHILD -eq '1') { $p.IncludeChildSites = $true }
        if ($env:XPA_SERVER) {
            $p.ServerAddress = $env:XPA_SERVER
            if ($env:XPA_SECURE -eq '1') { $p.SecureOnly = $true }
            if ($env:XPA_USER) {
                $pw = [Console]::In.ReadLine()
                $p.Credential = New-Object System.Management.Automation.PSCredential($env:XPA_USER, (ConvertTo-SecureString $pw -AsPlainText -Force))
                if ($env:XPA_BASIC -eq '1') { $p.BasicUser = $true }
            }
        }
        Connect-Vms @p | Out-Null
        $ms = Get-VmsManagementServer
        Write-Output ('CONNECTED|' + $ms.Name)
        } catch {
            if ($env:XPA_PHONE -eq '1') { Remove-VmsConnectionProfile -Name $env:XPA_PROFILE -ErrorAction SilentlyContinue }
            # Milestone's errors can come without a text, and PowerShell then only shows a place in the module. So give the
            # kind of error as well, and the errors behind it.
            $seen = @()
            for ($e = $_.Exception; $e -and $seen.Count -lt 5; $e = $e.InnerException) {
                $line = ($e.GetType().Name + ': ' + ("$($e.Message)" -replace '\s+', ' ')).Trim()
                if ($seen -notcontains $line) { $seen += $line; [Console]::Error.WriteLine('CONNECTFAIL|' + $line) }
            }
            exit 1
        }
        """;

    public static string NormalizeServer(string raw)
    {
        var server = raw.Trim();
        if (server.Length == 0) throw new ApiException(400, "Enter the management server address.");
        if (server.Contains("://") && !Regex.IsMatch(server, "^https?://", RegexOptions.IgnoreCase))
            throw new ApiException(400, "Use an http:// or https:// address, or just the server name.");
        if (!Regex.IsMatch(server, "^https?://", RegexOptions.IgnoreCase)) server = "http://" + server;
        server = Regex.Replace(server, "^https?", m => m.Value.ToLowerInvariant(), RegexOptions.IgnoreCase).TrimEnd('/');
        if (!ServerRe.IsMatch(server))
            throw new ApiException(400, "That server address is not valid. Use a name or URL such as http://my-server.");
        return server;
    }

    /// <summary>What went wrong, from what the connection script wrote: its own lines with the kind of error, or else the
    /// first lines of what PowerShell said.</summary>
    public static string ConnectError(string text)
    {
        var lines = text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0).ToList();
        var own = lines.Where(l => l.StartsWith("CONNECTFAIL|", StringComparison.Ordinal)).Select(l => l["CONNECTFAIL|".Length..]).ToList();
        var detail = own.Count > 0
            ? string.Join(" / ", own.Select(l => l.EndsWith(':') ? l[..^1] + " (Milestone gave no further explanation)" : l))
            : string.Join(" ", lines.Take(4));
        return detail.Length > 0 ? Trunc(detail, 600) : "Could not connect.";
    }

    /// <summary>A plain-English first sentence for the common connection failures.</summary>
    public static string ConnectHint(string text, string mode)
    {
        var t = text.ToLowerInvariant();
        if (t.Contains("milestonepstools") && (t.Contains("no valid module file") || t.Contains("was not loaded") || t.Contains("module could not be loaded")))
            return "MilestonePSTools is not installed on this PC, and every XProtect command runs through it. In an " +
                   "administrator PowerShell window run: Install-Module MilestonePSTools -Scope AllUsers -Force " +
                   "(answer Y if asked about NuGet), then click Connect again. Details: ";
        if (t.Contains("vmo61008") || t.Contains("sufficient permissions"))
        {
            var who = mode is "windows" or "profile" ? "This Windows account" : "That account";
            return $"{who} reached the server but is not in an XProtect role. Sign in with an account in the " +
                   "Administrators role (choose 'Windows or Active Directory account'). Details: ";
        }
        if (t.Contains("failed to receive token from idp"))
            return mode == "windows"
                ? "The server did not accept this PC's Windows sign-in. Choose 'Windows or Active Directory account' " +
                  "or 'Milestone basic user' and enter an account the server knows. Details: "
                : "The server's identity provider did not issue a sign-in token. Check the account and that the server's " +
                  "Identity Provider service is running. Details: ";
        if (t.Contains("vmo61002") || t.Contains("invalid credentials") || t.Contains("invalidcredentials") || t.Contains("credentials are not valid") || t.Contains("logon failure") || t.Contains("unknown user name"))
            return "The user name or password was not accepted. Details: ";
        if (t.Contains("lockedoutmip"))
            return "This account is locked out in XProtect. Wait a while or have an administrator unlock it. Details: ";
        if (t.Contains("servernotfoundmip") || t.Contains("could not be resolved") || t.Contains("no such host") || t.Contains("unable to connect") || t.Contains("timed out"))
            return "The management server could not be reached. Check the name and that the server is running. Details: ";
        return "";
    }

    public static string PhoneConnectHint(string text)
    {
        var t = text.ToLowerInvariant();
        if (t.Contains("vmo61008") || t.Contains("sufficient permissions"))
            return "That account has no role in XProtect that lets it sign in here. Ask your XProtect administrator.";
        var hint = ConnectHint(text, "credential");
        return hint.Contains("not accepted") || hint.Contains("locked out") || hint.Contains("could not be reached")
            ? hint.Replace(" Details: ", "") : "Could not sign in. The log on the PC says why.";
    }

    /// <summary>Removes saved phone connections from this PC's MilestonePSTools.</summary>
    public static async Task<bool> ForgetProfiles(PowerShellRunner ps, IReadOnlyCollection<string> profiles)
    {
        var names = profiles.Where(p => PhoneServer.ProfileRe.IsMatch(p)).ToList();
        if (names.Count == 0) return true;
        await ProfileLock.WaitAsync();
        try
        {
            var r = await ps.RunAsync("$ErrorActionPreference = 'Stop'\nImport-Module MilestonePSTools\n" +
                $"foreach ($n in @({string.Join(",", names.Select(n => $"'{n}'"))})) {{ if (Get-VmsConnectionProfile -Name $n -ErrorAction SilentlyContinue) {{ Remove-VmsConnectionProfile -Name $n }} }}\n'XPA_FORGOTTEN'", timeout: 60);
            return r.ExitCode == 0 && r.Stdout.Contains("XPA_FORGOTTEN");
        }
        finally { ProfileLock.Release(); }
    }

    public static string ProfileFor(string server)
    {
        var host = Uri.TryCreate(server, UriKind.Absolute, out var u) ? u.Host.Trim('[', ']').ToLowerInvariant() : "server";
        if (host.Length == 0) host = "server";
        var cleaned = Regex.Replace(host, @"[^A-Za-z0-9.\-]", "-");
        return "XProtectAssistant-" + (cleaned.Length > 40 ? cleaned[..40] : cleaned);
    }

    public List<JsonObject> LoadRecent()
    {
        var data = LoadJsonFile(ConnFile) ?? new JsonObject();
        return (data["recent"] as JsonArray ?? new JsonArray()).OfType<JsonObject>()
            .Where(r => ProfileRe.IsMatch(ModelReply.Str(r["profile"]))).Select(r => (JsonObject)r.DeepClone()).ToList();
    }

    private void SaveRecent(JsonObject entry)
    {
        var recent = LoadRecent().Where(r => ModelReply.Str(r["profile"]) != ModelReply.Str(entry["profile"])).ToList();
        recent.Insert(0, entry);
        try
        {
            var o = new JsonObject { ["recent"] = new JsonArray(recent.Take(5).Select(r => (JsonNode)r).ToArray()) };
            File.WriteAllText(ConnFile, o.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception) { }   // remembering recent connections is a convenience only
    }

    public JsonObject ConnectionState()
    {
        var o = Conn.ToJson();
        o["recent"] = ViewOnly ? new JsonArray() : new JsonArray(LoadRecent().Select(r => (JsonNode)r).ToArray());
        return o;
    }

    public async Task<JsonObject> Connect(JsonObject req)
    {
        var mode = ModelReply.Str(req["mode"]);
        if (mode is not ("windows" or "credential" or "basic" or "profile")) throw new ApiException(422, "Choose how to sign in.");
        // A phone never gets the Windows account or the saved connections of this PC.
        if (ViewOnly && mode is not ("credential" or "basic")) throw new ApiException(422, "Enter a user name and password.");
        var env = new Dictionary<string, string>();
        var stdin = "";
        var username = "";
        var secureOnly = ModelReply.Truthy(req["secure_only"]);
        var includeChild = ModelReply.Truthy(req["include_child_sites"]);
        var known = (ViewOnly ? new() : LoadRecent()).ToDictionary(r => ModelReply.Str(r["profile"]), r => r);
        string profile;
        string? server;
        if (mode == "profile")
        {
            profile = ModelReply.Str(req["profile"]).Trim();
            if (!ProfileRe.IsMatch(profile)) throw new ApiException(400, "Invalid profile name.");
            server = known.TryGetValue(profile, out var k) && k["server"] is JsonValue sv && sv.TryGetValue<string>(out var ss) ? ss : null;
        }
        else
        {
            server = NormalizeServer(ModelReply.Str(req["server"]));
            profile = _phoneProfile ?? ProfileFor(server);
            env["XPA_SERVER"] = server;
            if (secureOnly) env["XPA_SECURE"] = "1";
            if (mode is "credential" or "basic")
            {
                username = ModelReply.Str(req["username"]).Trim();
                var password = ModelReply.Str(req["password"]);
                if (username.Length == 0 || password.Length == 0) throw new ApiException(400, "Enter a user name and password.");
                if ((username + password).IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
                    throw new ApiException(400, "User name and password cannot contain line breaks.");
                env["XPA_USER"] = username;
                stdin = password + "\n";
                if (mode == "basic") env["XPA_BASIC"] = "1";
            }
        }
        env["XPA_PROFILE"] = profile;
        if (includeChild) env["XPA_CHILD"] = "1";

        if (ViewOnly) env["XPA_PHONE"] = "1";

        PsResult result;
        await ProfileLock.WaitAsync();
        try { result = await Ps.RunAsync(ConnectScript, env, stdin, Settings.ConnectTimeout); }
        finally { ProfileLock.Release(); }
        var match = Regex.Match(result.Stdout, @"CONNECTED\|(.*)");
        if (result.ExitCode != 0 || !match.Success)
        {
            var text = (result.Stderr.Length > 0 ? result.Stderr : result.Stdout).Trim();
            var detail = ConnectError(text);
            if (ViewOnly)
            {
                // The details can name servers, and nobody has signed in yet: they go to the log on the PC.
                Console.WriteLine("A phone could not sign in: " + detail);
                throw new ApiException(401, PhoneConnectHint(text));
            }
            detail = ConnectHint(text, mode) + detail;
            if (mode == "profile") detail += " (If this profile no longer exists, connect again with the server address.)";
            throw new ApiException(401, detail);
        }
        Ps.ResetSessions();   // the profile may now sign in as someone else
        var msName = match.Groups[1].Value.Trim();
        Conn.Connected = true; Conn.Profile = profile; Conn.Server = server; Conn.Auth = mode;
        Conn.Name = msName.Length > 0 ? msName : server ?? profile;
        Conn.IncludeChildSites = includeChild;
        if (ViewOnly) return ConnectionState();
        var prior = known.GetValueOrDefault(profile) ?? new JsonObject();
        SaveRecent(new JsonObject
        {
            ["profile"] = profile, ["server"] = server, ["name"] = Conn.Name,
            ["auth"] = mode == "profile" ? (prior["auth"]?.DeepClone() ?? mode) : mode,
            ["username"] = mode == "profile" ? (prior["username"]?.DeepClone() ?? "") : username,
            ["secure_only"] = mode == "profile" ? (prior["secure_only"]?.DeepClone() ?? false) : secureOnly,
            ["include_child_sites"] = includeChild,
        });
        return ConnectionState();
    }
}
