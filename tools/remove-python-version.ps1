<#
.SYNOPSIS
    Finds and removes the old Python version of XProtect Assistant (version 1).

.DESCRIPTION
    Version 1 was a folder with main.py, start.bat and install.ps1. Its installer added Python 3.13, Ollama with a
    local model, a desktop shortcut, an OLLAMA_CONTEXT_LENGTH setting and, from schedule_report, scheduled tasks.
    Without -remove this only lists what it finds. With -remove it:
      - stops the app's Python processes and Ollama
      - removes the "XProtect Assistant - Report - *" scheduled tasks
      - deletes the app folders (including .venv, .env and logs) and their downloaded zip files
      - deletes desktop shortcuts that point to start.bat (the version 2 shortcut is kept)
      - uninstalls Ollama and deletes its downloaded models
      - uninstalls Python 3.13 if the old installer installed it (its install.log says so)
    MilestonePSTools is kept: version 2 uses it too.

    The file names are all lower case so it can be fetched and run on a lab machine whose console can't type
    capitals or symbols:
        curl.exe --location --output r.ps1 raw.githubusercontent.com/nerdy-rob/xprotect-assistant/main/tools/remove-python-version.ps1
        powershell -executionpolicy bypass -file r.ps1
        powershell -executionpolicy bypass -file r.ps1 -remove
    Add -python to remove Python 3.13 when the app folder (with its install.log) is already gone.
#>
[CmdletBinding()]
param([switch]$Remove, [switch]$Python)   # -python: remove Python 3.13 even when no old install.log is left

$ErrorActionPreference = 'Continue'
$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
if ($Remove -and -not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Run this from an administrator PowerShell window to remove things.' -ForegroundColor Red
    exit 1
}
function Head([string]$t) { Write-Host ''; Write-Host "== $t" -ForegroundColor Cyan }
function Item([string]$t) { Write-Host "   $t" }
$verb = if ($Remove) { 'Removing' } else { 'Found' }

# ------------------------------------------------------------------ app folders
# A version 1 folder has main.py and start.bat side by side. Look in every profile's usual places and C:\.
$roots = @('C:\') + @(Get-ChildItem 'C:\Users' -Directory -ErrorAction SilentlyContinue | ForEach-Object {
    $u = $_.FullName
    foreach ($s in 'Desktop', 'Downloads', 'Documents', 'OneDrive\Desktop', 'OneDrive\Documents', '') { Join-Path $u $s }
}) | Where-Object { Test-Path $_ }
$apps = @()
foreach ($r in $roots) {
    foreach ($d in @(Get-Item $r -Force) + @(Get-ChildItem $r -Directory -ErrorAction SilentlyContinue)) {
        foreach ($c in @($d) + @(Get-ChildItem $d.FullName -Directory -ErrorAction SilentlyContinue)) {
            if ((Test-Path (Join-Path $c.FullName 'main.py')) -and (Test-Path (Join-Path $c.FullName 'start.bat'))) { $apps += $c.FullName }
        }
    }
}
# Python 3.13 counts as ours only if an old install.log shows the installer downloading it.
$installedPython = [bool]$Python
foreach ($a in $apps) {
    $log = Join-Path $a 'install.log'
    if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'python-3\.13.*amd64\.exe' -Quiet)) { $installedPython = $true }
}
# A zip extracted with Explorer leaves the app one folder down (xprotect-assistant-main\xprotect-assistant-main):
# take the outer folder too when the app folder is all it holds.
$apps = @($apps | ForEach-Object {
    $parent = Split-Path $_
    if ((Split-Path $parent -Leaf) -like 'xprotect-assistant*' -and @(Get-ChildItem $parent -Force).Count -eq 1) { $parent } else { $_ }
} | Sort-Object -Unique)
$zips = @($roots | ForEach-Object { Get-ChildItem $_ -Filter 'xprotect-assistant*.zip' -File -ErrorAction SilentlyContinue } | ForEach-Object FullName | Sort-Object -Unique)

Head 'Version 1 app folders'
if (-not $apps) { Item '(none)' } else { $apps | ForEach-Object { Item $_ } }
Head 'Downloaded version 1 zip files'
if (-not $zips) { Item '(none)' } else { $zips | ForEach-Object { Item $_ } }

# ------------------------------------------------------------------ processes
Head 'Running processes'
$procs = @(Get-CimInstance Win32_Process -ErrorAction SilentlyContinue | Where-Object {
    $proc = $_
    ($proc.Name -match '^ollama( app)?\.exe$') -or
    ($proc.Name -match '^pythonw?\.exe$' -and @($apps | Where-Object { $proc.ExecutablePath -like "$_*" -or $proc.CommandLine -like "*$_*" }).Count -gt 0)
})
if (-not $procs) { Item '(none)' }
foreach ($p in $procs) {
    Item "$verb process $($p.Name) ($($p.ProcessId))"
    if ($Remove) { Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }
}

# ------------------------------------------------------------------ scheduled tasks
Head 'Scheduled report tasks'
$tasks = @(Get-ScheduledTask -TaskPath '\' -ErrorAction SilentlyContinue | Where-Object TaskName -like 'XProtect Assistant - Report - *')
if (-not $tasks) { Item '(none)' }
foreach ($t in $tasks) {
    Item "$verb task $($t.TaskName)"
    if ($Remove) { Unregister-ScheduledTask -TaskName $t.TaskName -TaskPath '\' -Confirm:$false }
}

# ------------------------------------------------------------------ shortcuts
Head 'Desktop shortcuts to start.bat'
$shell = New-Object -ComObject WScript.Shell
$links = @($roots | Where-Object { $_ -like '*Desktop' } | ForEach-Object { Get-ChildItem $_ -Filter *.lnk -File -ErrorAction SilentlyContinue }) +
         @(Get-ChildItem "$env:PUBLIC\Desktop" -Filter *.lnk -File -ErrorAction SilentlyContinue)
$links = @($links | Where-Object { $shell.CreateShortcut($_.FullName).TargetPath -like '*\start.bat' })
if (-not $links) { Item '(none)' }
foreach ($l in $links) {
    Item "$verb $($l.FullName) -> $($shell.CreateShortcut($l.FullName).TargetPath)"
    if ($Remove) { Remove-Item $l.FullName -Force }
}

# ------------------------------------------------------------------ Ollama
Head 'Ollama'
$uninstallKeys = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*'
$ollamaUnins = @(Get-ChildItem 'C:\Users' -Directory -ErrorAction SilentlyContinue | ForEach-Object { Join-Path $_.FullName 'AppData\Local\Programs\Ollama\unins000.exe' }) +
               "$env:ProgramFiles\Ollama\unins000.exe" | Where-Object { Test-Path $_ }
$ollamaModels = @(Get-ChildItem 'C:\Users' -Directory -ErrorAction SilentlyContinue | ForEach-Object { Join-Path $_.FullName '.ollama' } | Where-Object { Test-Path $_ })
if (-not $ollamaUnins -and -not $ollamaModels) { Item '(not installed)' }
foreach ($u in $ollamaUnins) {
    Item "$verb Ollama ($(Split-Path $u))"
    if ($Remove) { Start-Process $u -ArgumentList '/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART' -Wait }
}
foreach ($m in $ollamaModels) {
    $gb = [math]::Round(((Get-ChildItem $m -Recurse -File -ErrorAction SilentlyContinue | Measure-Object Length -Sum).Sum) / 1GB, 1)
    Item "$verb Ollama models in $m ($gb GB)"
    if ($Remove) { Remove-Item $m -Recurse -Force -ErrorAction SilentlyContinue }
}
if ([Environment]::GetEnvironmentVariable('OLLAMA_CONTEXT_LENGTH', 'User')) {
    Item "$verb the OLLAMA_CONTEXT_LENGTH setting"
    if ($Remove) { [Environment]::SetEnvironmentVariable('OLLAMA_CONTEXT_LENGTH', $null, 'User') }
}

# ------------------------------------------------------------------ Python
Head 'Python'
$uninstallKeys += 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*'
$allPy = @(Get-ItemProperty $uninstallKeys -ErrorAction SilentlyContinue | Where-Object { $_.DisplayName -match '^Python 3\.\d+\.\d+ \(64-bit\)$' })
$py = @($allPy | Where-Object { $_.DisplayName -match '^Python 3\.13\.' -and $_.BundleCachePath })
if (-not $allPy) { Item '(no Python installed)' }
foreach ($p in $allPy | Where-Object { $_.DisplayName -notmatch '^Python 3\.13\.' }) { Item "Keeping $($p.DisplayName): the old installer only added 3.13" }
foreach ($p in $py) {
    if (-not $installedPython) { Item "Keeping $($p.DisplayName): the old installer's log doesn't show it installed it (add -python to remove it)"; continue }
    Item "$verb $($p.DisplayName) (installed by the old setup)"
    if ($Remove) {
        $exe = Get-ChildItem $p.BundleCachePath -Filter 'python-*.exe' -File -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($exe) { Start-Process $exe.FullName -ArgumentList '/uninstall', '/quiet' -Wait } else { Item '   (its uninstaller is missing; remove it in Apps & Features)' }
    }
}

# ------------------------------------------------------------------ folders last (processes are stopped by now)
foreach ($a in $apps + $zips) {
    if ($Remove) {
        Remove-Item $a -Recurse -Force -ErrorAction SilentlyContinue
        if (Test-Path $a) { Write-Host "   Could not delete $a (a file may still be in use)" -ForegroundColor Yellow }
    }
}

Head 'Kept'
Item "MilestonePSTools $((Get-Module MilestonePSTools -ListAvailable | Sort-Object Version -Descending | Select-Object -First 1).Version) (version 2 uses it)"
$v2 = Get-ItemProperty $uninstallKeys -ErrorAction SilentlyContinue | Where-Object DisplayName -eq 'XProtect Assistant' | Select-Object -First 1
Item $(if ($v2) { "XProtect Assistant $($v2.DisplayVersion) (version 2, installed)" } else { 'Version 2 is not installed yet' })
Write-Host ''
if ($Remove) { Write-Host 'Done.' -ForegroundColor Green } else { Write-Host 'Nothing was changed. Run again with -remove to remove the items above.' -ForegroundColor Yellow }
