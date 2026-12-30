using Xunit;

namespace XProtectAssistant.Tests;

public class ConnectHintTests
{
    [Fact]
    public void MissingMilestonePSToolsSaysHowToInstallIt()
    {
        // The error Windows PowerShell gives on a PC without the module (seen on a Windows Server 2019 lab server).
        var error = "Import-Module : The specified module 'MilestonePSTools' was not loaded because no valid module file " +
                    "was found in any module directory.";
        var hint = Assistant.ConnectHint(error, "windows");
        Assert.Contains("Install-Module MilestonePSTools -Scope AllUsers", hint);
    }

    [Fact]
    public void OtherErrorsKeepTheirOwnHints()
    {
        Assert.StartsWith("The user name or password was not accepted", Assistant.ConnectHint("VMO61002: invalid credentials", "basic"));
        Assert.Equal("", Assistant.ConnectHint("something else entirely", "windows"));
    }

    [Fact]
    public void AnErrorWithoutTextStillSaysWhatKindItIs()
    {
        // Seen on 2.3.5: PowerShell only printed the place in the module, because Milestone's error had no text.
        Assert.Equal("LoginFailedInternalMIPException (Milestone gave no further explanation) / WebException: The remote server returned an error",
            Assistant.ConnectError("CONNECTFAIL|LoginFailedInternalMIPException:\r\nCONNECTFAIL|WebException: The remote server returned an error\r\n"));
        Assert.Equal("a b", Assistant.ConnectError("a\n\nb"));
        Assert.Equal("Could not connect.", Assistant.ConnectError(""));
        Assert.StartsWith("The user name or password was not accepted",
            Assistant.ConnectHint("InvalidCredentialsMIPException: Credentials are not valid for the server. Host name: x.", "credential"));
        Assert.StartsWith("The management server could not be reached", Assistant.ConnectHint("ServerNotFoundMIPException: x", "credential"));
    }
}
