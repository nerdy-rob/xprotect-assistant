# XProtect Assistant: installs the app that ships inside this module and starts it.
# The app files are in the module's "app" folder. Install-XProtectAssistant copies them to a folder of
# your own (the module folder is versioned and may be read-only), then runs the app's install.ps1.

$script:AppSource = Join-Path $PSScriptRoot 'app'
$script:StateDir = Join-Path $env:LOCALAPPDATA 'XProtectAssistant'
$script:StateFile = Join-Path $script:StateDir 'module.json'
$script:DefaultPath = Join-Path $script:StateDir 'app'
$script:WinPS = Join-Path $env:SystemRoot 'System32\WindowsPowerShell\v1.0\powershell.exe'

# Files in the app folder that belong to the person, not to the app: never overwritten by an update.
$script:KeepFiles = @('.env', 'scheduled_undo.json', 'install.log')

function Get-XpaSavedPath {
    if (Test-Path -LiteralPath $script:StateFile) {
        try { return [string](Get-Content -LiteralPath $script:StateFile -Raw | ConvertFrom-Json).Path } catch { }
    }
    return $null
}

function Save-XpaPath([string]$Path) {
    if (-not (Test-Path -LiteralPath $script:StateDir)) { New-Item -ItemType Directory -Path $script:StateDir -Force | Out-Null }
    [pscustomobject]@{ Path = $Path } | ConvertTo-Json | Set-Content -LiteralPath $script:StateFile -Encoding UTF8
}

function Resolve-XpaPath([string]$Path) {
    if (-not $Path) { $Path = Get-XpaSavedPath }
    if (-not $Path) { $Path = $script:DefaultPath }
    return [IO.Path]::GetFullPath($Path)
}

function Get-XpaVersion([string]$Folder) {
    $file = Join-Path $Folder 'VERSION'
    if (Test-Path -LiteralPath $file) { return (Get-Content -LiteralPath $file -Raw).Trim() }
    return $null
}

function Test-XpaAdmin {
    $principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
    return $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
}

function Install-XProtectAssistant {
    <#
    .SYNOPSIS
        Installs or updates XProtect Assistant and the things it needs.
    .DESCRIPTION
        Copies the app that ships with this module into a folder (by default
        %LOCALAPPDATA%\XProtectAssistant\app), then runs the app's installer, which adds whatever is missing:
        Python, the MilestonePSTools module, Ollama with a local model picked for this machine's hardware, the
        app's Python packages and a desktop shortcut. The installer needs administrator rights and asks for
        them. Running it again is safe: finished steps are skipped.

        To update: Update-Module XProtectAssistant, open a new PowerShell window, then run
        Install-XProtectAssistant again. Your settings (.env) and pending undo actions are kept.
    .PARAMETER Path
        Folder for the app. Remembered for later runs and for Start-XProtectAssistant.
    .PARAMETER Model
        Ollama model to use instead of the one the installer picks.
    .PARAMETER SkipOllama
        Do not install Ollama or a local model (for example when you use a cloud model).
    .PARAMETER SkipModel
        Install Ollama but do not download a model.
    .PARAMETER NoShortcut
        Do not add the desktop shortcut.
    .PARAMETER NoSetup
        Only copy the app files; do not run the installer.
    .EXAMPLE
        Install-XProtectAssistant
    .EXAMPLE
        Install-XProtectAssistant -Path 'D:\Tools\XProtect Assistant' -SkipOllama
    #>
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [string]$Path,
        [string]$Model,
        [switch]$SkipOllama,
        [switch]$SkipModel,
        [switch]$NoShortcut,
        [switch]$NoSetup
    )

    if (-not (Test-Path -LiteralPath (Join-Path $script:AppSource 'main.py'))) {
        throw "The app files are missing from the module ($script:AppSource). Reinstall the module: Install-Module XProtectAssistant -Force"
    }
    $target = Resolve-XpaPath $Path
    $newVersion = Get-XpaVersion $script:AppSource
    $oldVersion = Get-XpaVersion $target

    if (-not $PSCmdlet.ShouldProcess($target, "Install XProtect Assistant $newVersion")) { return }

    if (-not (Test-Path -LiteralPath $target)) { New-Item -ItemType Directory -Path $target -Force | Out-Null }
    $sourceRoot = (Resolve-Path -LiteralPath $script:AppSource).ProviderPath.TrimEnd('\')
    $copied = 0
    foreach ($file in Get-ChildItem -LiteralPath $sourceRoot -Recurse -File -Force) {
        $relative = $file.FullName.Substring($sourceRoot.Length).TrimStart('\')
        # Package tools drop files whose names start with a dot, so .env.example ships as env.example.
        if ($relative -eq 'env.example') { $relative = '.env.example' }
        if ($script:KeepFiles -contains $relative) { continue }
        $destination = Join-Path $target $relative
        $folder = Split-Path -Parent $destination
        if (-not (Test-Path -LiteralPath $folder)) { New-Item -ItemType Directory -Path $folder -Force | Out-Null }
        Copy-Item -LiteralPath $file.FullName -Destination $destination -Force
        $copied++
    }
    Save-XpaPath $target
    if ($oldVersion) { Write-Host "Updated XProtect Assistant $oldVersion to $newVersion in $target ($copied files)." -ForegroundColor Green }
    else { Write-Host "Copied XProtect Assistant $newVersion to $target ($copied files)." -ForegroundColor Green }

    if ($NoSetup) {
        Write-Host "Run Install-XProtectAssistant again without -NoSetup (or install.bat in that folder) to finish the setup."
        return
    }

    $installer = Join-Path $target 'install.ps1'
    $arguments = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $installer)
    if ($Model) { $arguments += @('-Model', $Model) }
    if ($SkipOllama) { $arguments += '-SkipOllama' }
    if ($SkipModel) { $arguments += '-SkipModel' }
    if ($NoShortcut) { $arguments += '-NoShortcut' }

    if (Test-XpaAdmin) {
        & $script:WinPS @arguments
    }
    else {
        Write-Host 'The installer needs administrator rights and will ask for them in a new window...' -ForegroundColor Yellow
        # Start-Process joins the arguments with spaces, so quote the ones that contain spaces.
        $quoted = foreach ($a in $arguments) { if ($a -match '\s') { '"' + $a + '"' } else { $a } }
        $process = Start-Process -FilePath $script:WinPS -ArgumentList $quoted -Verb RunAs -Wait -PassThru
        if ($process -and $process.ExitCode -ne 0) {
            Write-Warning "The installer ended with exit code $($process.ExitCode). See $(Join-Path $target 'install.log')."
        }
    }
    Write-Host "Start the app with Start-XProtectAssistant or the desktop shortcut."
}

function Start-XProtectAssistant {
    <#
    .SYNOPSIS
        Starts XProtect Assistant and opens it in your browser.
    .DESCRIPTION
        Runs start.bat in the folder Install-XProtectAssistant used, in its own window. Close that window to
        stop the app.
    .PARAMETER Path
        The app folder, if it is not the one Install-XProtectAssistant remembered.
    .EXAMPLE
        Start-XProtectAssistant
    #>
    [CmdletBinding()]
    param([string]$Path)

    $target = Resolve-XpaPath $Path
    $start = Join-Path $target 'start.bat'
    if (-not (Test-Path -LiteralPath $start)) {
        throw "XProtect Assistant is not installed in $target. Run Install-XProtectAssistant first."
    }
    if (-not (Test-Path -LiteralPath (Join-Path $target '.venv\Scripts\python.exe'))) {
        Write-Warning 'The app environment (.venv) is missing, so the setup has not finished. Run Install-XProtectAssistant.'
    }
    Start-Process -FilePath $start -WorkingDirectory $target
}

function Get-XProtectAssistant {
    <#
    .SYNOPSIS
        Shows where XProtect Assistant is installed and which versions are in use.
    .EXAMPLE
        Get-XProtectAssistant
    #>
    [CmdletBinding()]
    param([string]$Path)

    $target = Resolve-XpaPath $Path
    [pscustomobject]@{
        Path             = $target
        InstalledVersion = Get-XpaVersion $target
        ModuleVersion    = Get-XpaVersion $script:AppSource
        SetupFinished    = Test-Path -LiteralPath (Join-Path $target '.venv\Scripts\python.exe')
        Settings         = Join-Path $target '.env'
    }
}

Export-ModuleMember -Function Install-XProtectAssistant, Start-XProtectAssistant, Get-XProtectAssistant
