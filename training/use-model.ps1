<#
.SYNOPSIS
    Points XProtect Assistant at a different built-in model folder (for example a fine-tuned one), or back.

.DESCRIPTION
    Sets LOCAL_MODEL_PATH in the user's settings file (%LOCALAPPDATA%\XProtectAssistant\.env) and restarts the app
    without administrator rights. With -reset it removes the setting, so the app uses the model it was installed
    with. Lower-case name so it can be fetched and run from a lab console that can't type capitals:
        powershell -executionpolicy bypass -file u.ps1                 (uses C:\xpa-training\model-tuned)
        powershell -executionpolicy bypass -file u.ps1 -reset
#>
[CmdletBinding()]
param([string]$Path = 'C:\xpa-training\model-tuned', [switch]$Reset)
$ErrorActionPreference = 'Stop'
if (-not $Reset -and -not (Test-Path (Join-Path $Path 'genai_config.json'))) { throw "No model in $Path (genai_config.json is missing)." }

$dir = Join-Path $env:LOCALAPPDATA 'XProtectAssistant'
$file = Join-Path $dir '.env'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$lines = @(if (Test-Path $file) { Get-Content $file } else { @() }) | Where-Object { $_ -notmatch '^\s*LOCAL_MODEL_PATH\s*=' }
if (-not $Reset) { $lines += "LOCAL_MODEL_PATH=$Path" }
[IO.File]::WriteAllLines($file, [string[]]$lines, (New-Object Text.UTF8Encoding $false))
Write-Host $(if ($Reset) { 'The app will use its installed model.' } else { "The app will use the model in $Path" })

# The app can be installed on any drive: the installer records where (older installers: the Start menu shortcut).
$appDir = (Get-ItemProperty 'HKLM:\SOFTWARE\XProtectAssistant' -Name InstallDir -ErrorAction SilentlyContinue).InstallDir
$lnk = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\XProtect Assistant\XProtect Assistant.lnk'
if (-not $appDir -and (Test-Path $lnk)) { $appDir = Split-Path (New-Object -ComObject WScript.Shell).CreateShortcut($lnk).TargetPath }
if (-not $appDir) { $appDir = Join-Path $env:ProgramFiles 'XProtect Assistant' }
$exe = Join-Path $appDir 'XProtectAssistant.exe'
Get-Process XProtectAssistant -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
# Start it through Explorer so it runs without administrator rights, like the Start menu shortcut.
Start-Process explorer.exe -ArgumentList "`"$exe`""
Write-Host 'XProtect Assistant restarted. Its page shows the model in the top-right corner.'
