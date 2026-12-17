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
}
