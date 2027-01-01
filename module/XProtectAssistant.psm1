# XProtect Assistant installer module. The app itself is a Windows installer (MSI) on the GitHub releases page;
# these commands download it, check its SHA-256 against the release's SHA256SUMS.txt, and install it.

$script:Repo = 'nerdy-rob/xprotect-assistant'
$script:DisplayName = 'XProtect Assistant'

function Get-InstallFolder {
    # The folder chosen in the installer, which need not be on C:. Newer installers record it in the registry;
    # for older ones, the uninstall entry or the Start menu shortcut shows where it went.
    $candidates = @(
        (Get-ItemProperty 'HKLM:\SOFTWARE\XProtectAssistant' -Name InstallDir -ErrorAction SilentlyContinue).InstallDir
        Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*' -ErrorAction SilentlyContinue |
            Where-Object DisplayName -eq $script:DisplayName | ForEach-Object InstallLocation
    )
    $lnk = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\XProtect Assistant\XProtect Assistant.lnk'
    if (Test-Path $lnk) {
        $target = (New-Object -ComObject WScript.Shell).CreateShortcut($lnk).TargetPath
        if ($target) { $candidates += Split-Path $target }
    }
    $candidates += Join-Path $env:ProgramFiles 'XProtect Assistant'
    foreach ($c in $candidates) {
        if ($c -and (Test-Path (Join-Path $c 'XProtectAssistant.exe'))) { return $c.TrimEnd('\') }
    }
}

function Get-InstalledExe {
    $dir = Get-InstallFolder
    if ($dir) { Get-Item (Join-Path $dir 'XProtectAssistant.exe') }
}

function ConvertTo-BaseVersion([string]$Text) {
    # "2.0.0-build.20" or "2.0.0+abc" -> [version]2.0.0
    if ($Text -match '^(\d+)\.(\d+)\.(\d+)') { [version]"$($Matches[1]).$($Matches[2]).$($Matches[3])" }
}

function Get-Release([string]$Version) {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
    $uri = if ($Version) { "https://api.github.com/repos/$script:Repo/releases/tags/v$($Version.TrimStart('v'))" }
           else { "https://api.github.com/repos/$script:Repo/releases/latest" }
    try { $r = Invoke-RestMethod -Uri $uri -Headers @{ 'User-Agent' = 'XProtectAssistant-module' } -ErrorAction Stop }
    catch { throw "Could not find $(if ($Version) { "version $Version" } else { 'the latest version' }) of XProtect Assistant on GitHub: $($_.Exception.Message)" }
    $msi = $r.assets | Where-Object name -like '*.msi' | Select-Object -First 1
    $sums = $r.assets | Where-Object name -eq 'SHA256SUMS.txt' | Select-Object -First 1
    if (-not $msi) { throw "Release $($r.tag_name) has no installer attached." }
    [pscustomobject]@{
        Version   = ConvertTo-BaseVersion $r.tag_name.TrimStart('v')
        Tag       = $r.tag_name
        MsiName   = $msi.name
        MsiUrl    = $msi.browser_download_url
        SizeMB    = [math]::Round($msi.size / 1MB)
        SumsUrl   = $(if ($sums) { $sums.browser_download_url })
        Published = $r.published_at
        Url       = $r.html_url
    }
}

function Get-WindowsPowerShell {
    # The app runs its scripts in Windows PowerShell 5.1, which has its own module folders (PowerShell 7's
    # "AllUsers" folder is a different one), so MilestonePSTools is checked and installed there.
    Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'
}

function Test-MilestonePSTools {
    $ps = Get-WindowsPowerShell
    # Answer as text, not an exit code, so the caller's $LASTEXITCODE is left alone.
    $answer = & $ps -NoProfile -NonInteractive -Command 'if (Get-Module -ListAvailable MilestonePSTools) { ''yes'' } else { ''no'' }'
    $global:LASTEXITCODE = 0
    ($answer | Select-Object -Last 1) -eq 'yes'
}

function Install-MilestonePSTools {
    # Installs MilestonePSTools for all users of Windows PowerShell 5.1 from the PowerShell Gallery (asks for
    # administrator permission if this window doesn't have it).
    $ps = Get-WindowsPowerShell
    $cmd = '[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12; ' +
           'Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force -Scope AllUsers | Out-Null; ' +
           'Install-Module MilestonePSTools -Scope AllUsers -Force -AllowClobber -ErrorAction Stop'
    Write-Host 'Installing MilestonePSTools (every XProtect command runs through it; a minute or two)...'
    $p = Start-Process $ps -ArgumentList '-NoProfile', '-ExecutionPolicy', 'Bypass', '-Command', $cmd -Verb RunAs -Wait -PassThru
    if ($p.ExitCode -ne 0 -or -not (Test-MilestonePSTools)) {
        Write-Warning ('MilestonePSTools could not be installed automatically. In an administrator PowerShell window run: ' +
                       'Install-Module MilestonePSTools -Scope AllUsers -Force')
        return
    }
    Write-Host 'MilestonePSTools is installed.'
}

function Install-Model([string]$File) {
    # Puts the built-in AI model on this PC: the app itself downloads and checks it, and does nothing when it is
    # already there. Versions before 2.3 have the model in their installer.
    $dir = Get-InstallFolder
    if (-not $dir -or -not (Test-Path (Join-Path $dir 'data\model.json'))) { return }
    $exeArgs = @('--install-model') + $(if ($File) { $File })
    & (Join-Path $dir 'XProtectAssistant.exe') $exeArgs | Out-Host   # the pipe makes PowerShell wait for it
    if ($LASTEXITCODE -ne 0) { Write-Warning 'XProtect Assistant works without the AI model. Its page offers the download again.' }
    $global:LASTEXITCODE = 0
}

function Get-XProtectAssistant {
    <#
    .SYNOPSIS
    Shows the installed version of XProtect Assistant, the latest release, and whether it is running.
    #>
    [CmdletBinding()]
    param([switch]$Offline)
    $exe = Get-InstalledExe
    $installed = if ($exe) { $exe.VersionInfo.ProductVersion }
    $latest = if (-not $Offline) { try { Get-Release } catch { Write-Warning $_; $null } }
    [pscustomobject]@{
        Installed        = $installed
        InstallPath      = $(if ($exe) { $exe.DirectoryName })
        Running          = [bool](Get-Process XProtectAssistant -ErrorAction SilentlyContinue)
        Latest           = $(if ($latest) { $latest.Version })
        UpdateAvailable  = [bool]($latest -and (-not $installed -or (ConvertTo-BaseVersion $installed) -lt $latest.Version -or
                                  # a test build (2.4.0-build.160) is older than the release with its number
                                  ($installed -like '*-build.*' -and (ConvertTo-BaseVersion $installed) -eq $latest.Version)))
        MilestonePSTools = Test-MilestonePSTools
        ReleasePage      = $(if ($latest) { $latest.Url })
    }
}

function Install-XProtectAssistant {
    <#
    .SYNOPSIS
    Downloads XProtect Assistant from its GitHub release, checks the download, and installs it.
    .DESCRIPTION
    Downloads the MSI installer (about 80 MB), checks its SHA-256 against the release's SHA256SUMS.txt, stops the
    app if it is running, and installs it with a progress bar. Windows asks for administrator permission. The
    built-in AI model (1.4 GB) is downloaded once, for the Windows user who runs this; updates keep it. The app then
    starts in the tray and opens its page in your browser.
    .PARAMETER Version
    A release such as 2.0.1. Default: the latest release.
    .PARAMETER InstallFolder
    Where to install, for example D:\Apps\XProtect Assistant. Default: the folder it is already installed in, or
    C:\Program Files\XProtect Assistant for a new install.
    .PARAMETER NoStart
    Do not start the app after installing.
    .PARAMETER ModelFile
    The AI model's zip file, fetched on another PC, for a PC that cannot download it.
    .PARAMETER SkipModel
    Do not download the AI model. Quick reports work without it, and the app's page offers the download later.
    .PARAMETER SkipMilestonePSTools
    Do not install MilestonePSTools when it is missing (the app needs it to work with XProtect).
    .EXAMPLE
    Install-XProtectAssistant
    .EXAMPLE
    Install-XProtectAssistant -InstallFolder 'D:\XProtect Assistant'
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([string]$Version, [string]$InstallFolder, [switch]$NoStart, [switch]$KeepDownload, [switch]$SkipMilestonePSTools,
          [string]$ModelFile, [switch]$SkipModel)
    if ($ModelFile) { $ModelFile = (Resolve-Path -LiteralPath $ModelFile -ErrorAction Stop).ProviderPath }
    if (-not $InstallFolder) { $InstallFolder = Get-InstallFolder }   # an update stays where it is
    $rel = Get-Release $Version
    if (-not $PSCmdlet.ShouldProcess("$script:DisplayName $($rel.Version)", "Download $($rel.SizeMB) MB and install")) { return }
    $file = Join-Path $env:TEMP $rel.MsiName
    Write-Host "Downloading $($rel.MsiName) ($($rel.SizeMB) MB) from $($rel.Tag)..."
    if (Get-Command Start-BitsTransfer -ErrorAction SilentlyContinue) {
        Start-BitsTransfer -Source $rel.MsiUrl -Destination $file -Description "XProtect Assistant $($rel.Version)"
    } else {
        $old = $ProgressPreference; $ProgressPreference = 'SilentlyContinue'
        try { Invoke-WebRequest -Uri $rel.MsiUrl -OutFile $file -UseBasicParsing } finally { $ProgressPreference = $old }
    }
    if ($rel.SumsUrl) {
        $sums = (Invoke-WebRequest -Uri $rel.SumsUrl -UseBasicParsing).Content
        if ($sums -is [byte[]]) { $sums = [Text.Encoding]::UTF8.GetString($sums) }
        $line = ($sums -split "`n") | Where-Object { $_ -match [regex]::Escape($rel.MsiName) } | Select-Object -First 1
        $expected = if ($line) { ($line -split '\s+')[0].Trim().ToLower() }
        $actual = (Get-FileHash $file -Algorithm SHA256).Hash.ToLower()
        if (-not $expected -or $expected -ne $actual) {
            Remove-Item $file -Force -ErrorAction SilentlyContinue
            throw "The download does not match the release's SHA-256 checksum, so it was deleted and nothing was installed."
        }
        Write-Host "Checksum OK ($actual)."
    } else {
        Write-Warning "This release has no SHA256SUMS.txt, so the download could not be checked."
    }
    $running = Get-Process XProtectAssistant -ErrorAction SilentlyContinue
    if ($running) { Write-Host 'Stopping XProtect Assistant...'; $running | Stop-Process -Force; Start-Sleep -Seconds 2 }
    Write-Host 'Installing (approve the Windows administrator prompt)...'
    $msiArgs = "/i `"$file`" /passive /norestart"
    if ($InstallFolder) {
        $msiArgs += " INSTALLFOLDER=`"$($InstallFolder.TrimEnd('\'))\`""
        Write-Host "Install folder: $InstallFolder"
    }
    $p = Start-Process msiexec.exe -ArgumentList $msiArgs -Verb RunAs -Wait -PassThru
    if (-not $KeepDownload) { Remove-Item $file -Force -ErrorAction SilentlyContinue }
    if ($p.ExitCode -notin 0, 3010) { throw "The installer finished with code $($p.ExitCode); XProtect Assistant may not be installed." }
    Write-Host "XProtect Assistant $($rel.Version) is installed."
    if (Test-MilestonePSTools) {
        Write-Host 'MilestonePSTools is already installed.'
    } elseif ($SkipMilestonePSTools) {
        Write-Warning 'MilestonePSTools is not installed; the app needs it. Run: Install-Module MilestonePSTools -Scope AllUsers -Force'
    } else {
        Install-MilestonePSTools
    }
    if (-not $SkipModel) { Install-Model $ModelFile }
    if (-not $NoStart) { Start-XProtectAssistant }
}

function Update-XProtectAssistant {
    <#
    .SYNOPSIS
    Installs the latest XProtect Assistant release if it is newer than the one installed.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param([switch]$Force, [switch]$NoStart, [string]$ModelFile, [switch]$SkipModel)
    $info = Get-XProtectAssistant   # the update installs into the same folder (see Install-XProtectAssistant)
    if (-not $info.Latest) { throw 'Could not check for the latest version.' }
    if (-not $Force -and $info.Installed -and -not $info.UpdateAvailable) {
        Write-Host "XProtect Assistant $($info.Installed) is up to date (latest release: $($info.Latest))."
        return
    }
    Install-XProtectAssistant -Version $info.Latest.ToString() -NoStart:$NoStart -ModelFile $ModelFile -SkipModel:$SkipModel
}

function Start-XProtectAssistant {
    <#
    .SYNOPSIS
    Starts XProtect Assistant (it runs in the tray and opens its page in your browser).
    #>
    [CmdletBinding()]
    param()
    $exe = Get-InstalledExe
    if (-not $exe) { throw 'XProtect Assistant is not installed. Run Install-XProtectAssistant first.' }
    $admin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole(
        [Security.Principal.WindowsBuiltInRole]::Administrator)
    if ($admin) {
        # From an administrator window, start it through Explorer so it runs as you without administrator rights:
        # the app runs PowerShell scripts, and those should not get more rights than they need.
        Start-Process explorer.exe -ArgumentList "`"$($exe.FullName)`"" -WorkingDirectory $exe.DirectoryName
    } else {
        Start-Process $exe.FullName -WorkingDirectory $exe.DirectoryName
    }
}

function Uninstall-XProtectAssistant {
    <#
    .SYNOPSIS
    Removes XProtect Assistant and its AI model. Your settings, schedules and saved reports are kept.
    #>
    [CmdletBinding(SupportsShouldProcess)]
    param()
    $keys = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
    $app = Get-ItemProperty $keys -ErrorAction SilentlyContinue | Where-Object DisplayName -eq $script:DisplayName | Select-Object -First 1
    if (-not $app) { Write-Host 'XProtect Assistant is not installed.'; return }
    if (-not $PSCmdlet.ShouldProcess("$script:DisplayName $($app.DisplayVersion)", 'Uninstall')) { return }
    Get-Process XProtectAssistant -ErrorAction SilentlyContinue | Stop-Process -Force
    $p = Start-Process msiexec.exe -ArgumentList "/x $($app.PSChildName) /passive /norestart" -Verb RunAs -Wait -PassThru
    if ($p.ExitCode -notin 0, 3010) { throw "The uninstaller finished with code $($p.ExitCode)." }
    Write-Host 'XProtect Assistant was removed. Settings and schedules in %LOCALAPPDATA%\XProtectAssistant were kept.'
}
