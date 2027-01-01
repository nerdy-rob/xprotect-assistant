using System.Text;
using System.Text.Json.Nodes;
using VideoOS.Platform.SDK.Core;
using VideoOS.Platform.SDK.Core.Configuration;
using VideoOS.Platform.SDK.Core.Configuration.Items;
using VideoOS.Platform.SDK.Core.Extensions;

namespace XProtectAssistant;

/// <summary>The one thing read with Milestone's .NET SDK (MIP SDK Core) instead of MilestonePSTools: until when the
/// licences and Milestone Care run. data/reports/care.ps1 starts the app with --licence-dates for it, so the SDK runs in a
/// process of its own. The server's address and the sign-in token come in as two lines; the answer goes out as JSON.</summary>
internal static class MilestoneSdk
{
    public static async Task<JsonObject> LicenceDates(Stream input, TimeSpan limit)
    {
        try
        {
            // Windows PowerShell can put a byte order mark in front of the first line
            using var reader = new StreamReader(input, new UTF8Encoding(false), detectEncodingFromByteOrderMarks: true);
            var address = ((await reader.ReadLineAsync()) ?? "").Trim('\uFEFF', ' ');
            var token = ((await reader.ReadLineAsync()) ?? "").Trim();
            if (!Uri.TryCreate(address, UriKind.Absolute, out var given) || given.Scheme is not ("http" or "https")) return Problem("no server address was given");
            if (token.Length == 0) return Problem("no sign-in token was given");
            return await Read(new Uri(given.GetLeftPart(UriPartial.Authority) + "/"), token).WaitAsync(limit);
        }
        catch (TimeoutException) { return Problem("the server did not answer in time"); }
        catch (Exception e)
        {
            while (e.InnerException is { } inner) e = inner;
            return Problem(e.Message.Length > 300 ? e.Message[..300] : e.Message);
        }
    }

    private static async Task<JsonObject> Read(Uri server, string token)
    {
        await using var services = new ServiceCollection().AddLogging().Also(s => s.AddMipServices()).BuildServiceProvider();
        var session = new Session(new ServerConfiguration(server, new Uri(server, "idp")), services, token);
        var products = new JsonArray();
        foreach (var licence in await new ConfigurationService(session).Get<LicenseInformation>() ?? [])
            foreach (var p in await licence.GetLicenseInstalledProducts() ?? [])
                products.Add(new JsonObject
                {
                    ["product"] = p.ProductDisplayName, ["expirationDate"] = p.ExpirationDate,
                    ["carePlus"] = p.CarePlus, ["carePremium"] = p.CarePremium,
                });
        return new JsonObject { ["products"] = products };
    }

    private static T Also<T>(this T it, Action<T> act) { act(it); return it; }

    private static JsonObject Problem(string why) => new() { ["error"] = why };
}
