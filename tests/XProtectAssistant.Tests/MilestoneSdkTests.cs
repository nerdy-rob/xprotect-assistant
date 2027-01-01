using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json.Nodes;
using Xunit;

namespace XProtectAssistant.Tests;

/// <summary>Milestone's .NET SDK against a pretend management server, in the app's own helper process as care.ps1 starts it.</summary>
public class MilestoneSdkTests
{
    private static string Token()
    {
        static string E(string s) => Convert.ToBase64String(Encoding.UTF8.GetBytes(s)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var ends = DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds();
        return E("{\"alg\":\"HS256\",\"typ\":\"JWT\"}") + "." + E($"{{\"exp\":{ends},\"nbf\":{ends - 7200}}}") + "." + E("signature");
    }

    private static async Task<JsonObject> Ask(string input)
    {
        var start = new ProcessStartInfo(Path.Combine(AppContext.BaseDirectory, "XProtectAssistant.exe"), "--licence-dates")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(true),   // with the byte order mark Windows PowerShell can send
        };
        using var p = Process.Start(start)!;
        await p.StandardInput.WriteAsync(input);
        p.StandardInput.Close();
        var text = await p.StandardOutput.ReadToEndAsync().WaitAsync(TimeSpan.FromSeconds(90));
        await p.WaitForExitAsync();
        return JsonNode.Parse(text)!.AsObject();
    }

    [Fact]
    public async Task ReadsTheCareDates()
    {
        var port = Random.Shared.Next(20000, 40000);
        using var server = new HttpListener();
        server.Prefixes.Add($"http://127.0.0.1:{port}/");
        server.Start();
        var token = Token();
        var authorized = true;
        _ = Task.Run(async () =>
        {
            while (server.IsListening)
            {
                HttpListenerContext c;
                try { c = await server.GetContextAsync(); } catch (Exception) { return; }
                authorized &= c.Request.Headers["Authorization"] == "Bearer " + token;
                var body = c.Request.Url!.AbsolutePath switch
                {
                    "/api/rest/v1/licenseInformations" => """{"array":[{"displayName":"x","slc":"M01","careLevel":"Plus","relations":{"self":{"type":"licenseInformations","id":"11111111-1111-1111-1111-111111111111"}}}]}""",
                    "/api/rest/v1/licenseInformations/11111111-1111-1111-1111-111111111111/licenseInstalledProducts" =>
                        """{"array":[{"productDisplayName":"XProtect Corporate 2026 R2 \u00e9","expirationDate":"Unrestricted","carePlus":"2027-09-30T00:00:00.0000000Z","carePremium":"N/A"}]}""",
                    _ => null,
                };
                c.Response.StatusCode = body is null ? 404 : 200;
                c.Response.ContentType = "application/json";
                c.Response.Close(Encoding.UTF8.GetBytes(body ?? "{}"), false);
            }
        });
        var got = await Ask($"http://127.0.0.1:{port}/some/path\r\n{token}\r\n");
        Assert.Null(got["error"]);
        Assert.True(authorized);
        var product = Assert.Single(got["products"]!.AsArray())!;
        Assert.Equal("XProtect Corporate 2026 R2 \u00e9", (string)product["product"]!);
        Assert.Equal("2027-09-30T00:00:00.0000000Z", (string)product["carePlus"]!);
        Assert.Equal("Unrestricted", (string)product["expirationDate"]!);
    }

    [Theory]
    [InlineData("", "no server address")]
    [InlineData("file:///c:/x\n{T}\n", "no server address")]
    [InlineData("http://127.0.0.1:9/\n\n", "no sign-in token")]
    [InlineData("http://127.0.0.1:9/\n{T}\n", "")]
    public async Task SaysWhatWentWrong(string input, string expected)
    {
        var token = Token();
        var error = (string)(await Ask(input.Replace("{T}", token)))["error"]!;
        Assert.False(string.IsNullOrEmpty(error));
        Assert.Contains(expected, error);
        Assert.DoesNotContain(token, error);
    }
}
