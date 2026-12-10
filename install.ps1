<#
.SYNOPSIS
    One-step setup for XProtect Assistant on Windows.

.DESCRIPTION
    Installs whatever is missing, then prepares the app:
      1. Python 3.13 (python.org installer, all users, added to PATH)
      2. MilestonePSTools PowerShell module (PowerShell Gallery)
      3. Ollama, with a 16k context window, and the local model: qwen3.5:9b with an NVIDIA GPU that has
         10 GB of memory or more, otherwise qwen3.5:4b with 8 GB of RAM or more, qwen3.5:2b with 4 to 8 GB,
         none below 4 GB (choose another with -Model)
      4. The app's Python environment (.venv) and packages from requirements.txt
      5. .env set up for the local model (an existing .env is only filled in, never overwritten)
      6. Unblocks the downloaded app files and adds a desktop shortcut

    Safe to run again: each step checks first and skips what is already in place.
    Downloaded installers are checked for a valid publisher signature before they run.
    A log is written to install.log next to this script.

.EXAMPLE
    .\install.ps1
.EXAMPLE
    .\install.ps1 -Model qwen2.5:7b-instruct -SkipPSTools
#>
[CmdletBinding()]
param(
    [string]$Model = '',                 # empty = pick by RAM (see $LargeModelRamGB)
    [int]$ContextLength = 16384,
    [switch]$SkipPython,
    [switch]$SkipPSTools,
    [switch]$SkipOllama,
    [switch]$SkipModel,
    [switch]$NoShortcut,
    [double]$MinFreeGB = 8,
    [double]$MinRamGB = 4,               # below this no local model is installed
    [double]$LargeModelRamGB = 8,        # from this much RAM the default model is qwen3.5:4b, below it qwen3.5:2b
    [double]$GpuModelVramGB = 10         # an NVIDIA GPU with this much memory gets qwen3.5:9b (it peaks near 7 GB)
)
# The models the installer picks by itself. An .env that names one of these follows the installer's choice;
# any other model name in .env was chosen by someone and is left alone.
$AutoModels = @('qwen3.5:9b', 'qwen3.5:4b', 'qwen3.5:2b')

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'   # Invoke-WebRequest is far faster without the progress bar
$AppDir = $PSScriptRoot

$PythonVersion = '3.13.17'
$PythonUrl = "https://www.python.org/ftp/python/$PythonVersion/python-$PythonVersion-amd64.exe"
$OllamaUrl = 'https://ollama.com/download/OllamaSetup.exe'

# ---------------------------------------------------------------- elevation
$principal = [Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()
If (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    Write-Host 'Administrator rights are needed (Python and MilestonePSTools install for all users). Asking now...' -ForegroundColor Yellow
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    foreach ($kv in $PSBoundParameters.GetEnumerator()) {
        If ($kv.Value -is [switch]) { If ($kv.Value) { $argList += "-$($kv.Key)" } }
        Else { $argList += "-$($kv.Key)"; $argList += "`"$($kv.Value)`"" }
    }
    Start-Process -FilePath 'powershell.exe' -ArgumentList $argList -Verb RunAs
    exit
}

Start-Transcript -Path (Join-Path $AppDir 'install.log') -Append | Out-Null
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12

$script:Problems = @()
function Step([string]$Text) { Write-Host ''; Write-Host "==> $Text" -ForegroundColor Cyan }
function Ok([string]$Text) { Write-Host "    $Text" -ForegroundColor Green }
function Note([string]$Text) { Write-Host "    $Text" -ForegroundColor Gray }
function Problem([string]$Text) { Write-Host "    $Text" -ForegroundColor Red; $script:Problems += $Text }

# Windows PowerShell 5.1 turns a program's stderr output into a terminating error when
# $ErrorActionPreference is 'Stop' (pip, ollama and python all write progress to stderr).
# Run external programs through this and check $LASTEXITCODE instead.
function Invoke-Native([scriptblock]$Block) {
    $old = $ErrorActionPreference
    $ErrorActionPreference = 'Continue'
    Try { & $Block } Finally { $ErrorActionPreference = $old }
}

function Update-SessionPath {
    $env:Path = [Environment]::GetEnvironmentVariable('Path', 'Machine') + ';' + [Environment]::GetEnvironmentVariable('Path', 'User')
}

# Start an installer and wait for that process only. Start-Process -Wait also waits for every process the
# installer starts, so it never returns when a setup launches its app at the end (Ollama does).
# With -DoneCheck, stops waiting once the check has passed for
# -GraceSeconds while the installer is still open (OllamaSetup can stay running after the files are in
# place). The installer is left alone, not killed. Gives up after -TimeoutMinutes.
function Invoke-Installer {
    param([string]$Path, [string[]]$Arguments, [scriptblock]$DoneCheck, [int]$GraceSeconds = 45, [int]$TimeoutMinutes = 15)
    $p = Start-Process -FilePath $Path -ArgumentList $Arguments -PassThru
    $deadline = (Get-Date).AddMinutes($TimeoutMinutes)
    $doneSince = $null
    while (-not $p.WaitForExit(5000)) {
        If ($DoneCheck -and (& $DoneCheck)) {
            If (-not $doneSince) { $doneSince = Get-Date }
            ElseIf (((Get-Date) - $doneSince).TotalSeconds -ge $GraceSeconds) {
                Note "Files are in place; not waiting for $(Split-Path $Path -Leaf) to close."
                return 0
            }
        }
        If ((Get-Date) -gt $deadline) { throw "$(Split-Path $Path -Leaf) did not finish within $TimeoutMinutes minutes." }
    }
    return $p.ExitCode
}

function Get-VerifiedDownload {
    param([string]$Url, [string]$FileName, [string]$ExpectedSigner)
    $dest = Join-Path $env:TEMP $FileName
    Note "Downloading $Url"
    Invoke-WebRequest -Uri $Url -OutFile $dest -UseBasicParsing
    $sig = Get-AuthenticodeSignature -FilePath $dest
    If ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notlike "*$ExpectedSigner*") {
        Remove-Item $dest -Force -ErrorAction SilentlyContinue
        throw "Signature check failed for $FileName (status: $($sig.Status), signer: $($sig.SignerCertificate.Subject)). Not running it."
    }
    Note "Signature OK ($ExpectedSigner)"
    $dest
}

# A real python.exe, version 3.10 or newer. Skips the Microsoft Store alias in WindowsApps, which fails
# with "Access is denied" when launched by the app.
function Find-Python {
    $candidates = @()
    foreach ($root in 'HKLM:\SOFTWARE\Python\PythonCore', 'HKCU:\SOFTWARE\Python\PythonCore') {
        Get-ChildItem $root -ErrorAction SilentlyContinue | ForEach-Object {
            $ip = (Get-ItemProperty "$($_.PSPath)\InstallPath" -ErrorAction SilentlyContinue).'(default)'
            If ($ip) { $candidates += (Join-Path $ip 'python.exe') }
        }
    }
    $candidates += "$env:ProgramFiles\Python313\python.exe", "$env:LOCALAPPDATA\Programs\Python\Python313\python.exe"
    $candidates += @(Get-Command python.exe -All -ErrorAction SilentlyContinue | ForEach-Object Source)
    foreach ($exe in ($candidates | Where-Object { $_ -and $_ -notlike '*\WindowsApps\*' } | Select-Object -Unique)) {
        If (-not (Test-Path $exe)) { continue }
        Try {
            $v = Invoke-Native { & $exe -c "import sys; print('%d.%d' % sys.version_info[:2])" 2>$null }
            If ($v -and [version]$v -ge [version]'3.10') { return $exe }
        } Catch { }
    }
    return $null
}

function Find-Ollama {
    $cmd = Get-Command ollama.exe -ErrorAction SilentlyContinue
    If ($cmd) { return $cmd.Source }
    foreach ($p in "$env:LOCALAPPDATA\Programs\Ollama\ollama.exe", "$env:ProgramFiles\Ollama\ollama.exe") {
        If (Test-Path $p) { return $p }
    }
    return $null
}

function Test-OllamaServer {
    Try { $null = Invoke-RestMethod -Uri 'http://127.0.0.1:11434/api/version' -TimeoutSec 3; return $true } Catch { return $false }
}

Write-Host ''
Write-Host 'XProtect Assistant setup' -ForegroundColor White
Write-Host "App folder: $AppDir"

# ---------------------------------------------------------------- 0. unblock the app files
# Files from a downloaded zip carry a "from the internet" mark, and PowerShell refuses to run marked scripts.
Step 'Unblocking app files'
Get-ChildItem -Path $AppDir -Recurse -File | Unblock-File
Ok 'Done'

# ---------------------------------------------------------------- 1. Python
$python = Find-Python
If ($SkipPython) {
    Step 'Python (skipped)'
}
ElseIf ($python) {
    Step 'Python'
    Ok "Found $python"
}
Else {
    Step "Installing Python $PythonVersion"
    Try {
        $installer = Get-VerifiedDownload -Url $PythonUrl -FileName "python-$PythonVersion-amd64.exe" -ExpectedSigner 'Python Software Foundation'
        $code = Invoke-Installer $installer @('/quiet', 'InstallAllUsers=1', 'PrependPath=1', 'Include_test=0', 'Include_launcher=1')
        If ($code -ne 0) { throw "Python installer exit code $code" }
        Update-SessionPath
        $python = Find-Python
        If (-not $python) { throw 'Python installed but python.exe was not found afterwards.' }
        Ok "Installed: $python"
    }
    Catch { Problem "Python: $($_.Exception.Message)" }
}

# ---------------------------------------------------------------- 2. MilestonePSTools
If ($SkipPSTools) {
    Step 'MilestonePSTools (skipped)'
}
Else {
    Step 'MilestonePSTools'
    Try {
        # Always install into Windows PowerShell 5.1, which is what the app runs scripts with.
        $psScript = @'
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$have = Get-Module -ListAvailable MilestonePSTools | Sort-Object Version -Descending | Select-Object -First 1
# An old version is not enough: the app needs these commands (22.x, for example, has no Connect-Vms).
$needed = 'Connect-Vms', 'Get-VmsCameraReport', 'Get-VmsCameraStream', 'Get-VmsHardwareDriver', 'Get-VmsStorage'
$missing = @()
if ($have) {
    Import-Module MilestonePSTools -RequiredVersion $have.Version -ErrorAction SilentlyContinue
    $missing = @($needed | Where-Object { -not (Get-Command $_ -Module MilestonePSTools -ErrorAction SilentlyContinue) })
    if (-not $missing) { "FOUND $($have.Version)"; return }
    "OLD $($have.Version) lacks $($missing -join ', '); installing the latest version"
}
if (-not (Get-PackageProvider -ListAvailable -Name NuGet -ErrorAction SilentlyContinue | Where-Object { $_.Version -ge [version]'2.8.5.201' })) {
    $null = Install-PackageProvider -Name NuGet -MinimumVersion 2.8.5.201 -Force -Scope AllUsers
}
Install-Module -Name MilestonePSTools -Repository PSGallery -Scope AllUsers -Force -AllowClobber -SkipPublisherCheck
$m = Get-Module -ListAvailable MilestonePSTools | Sort-Object Version -Descending | Select-Object -First 1
if ($have -and $m.Version -le $have.Version) { throw "MilestonePSTools $($have.Version) is too old and the update did not install a newer version." }
"INSTALLED $($m.Version)"
'@
        # FIX: pass the script base64-encoded. Windows PowerShell 5.1 strips the double quotes from a script
        # given to another powershell.exe with -Command, which broke the version check ("version :").
        Note 'Checking the PowerShell Gallery. A first install downloads about 200 MB and can take 5-10 minutes.'
        $encoded = [Convert]::ToBase64String([Text.Encoding]::Unicode.GetBytes($psScript))
        $out = Invoke-Native { & "$env:SystemRoot\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -EncodedCommand $encoded 2>&1 }
        $line = ($out | Where-Object { "$_" -match '^(FOUND|INSTALLED) ' } | Select-Object -Last 1)
        If (-not $line) { throw (($out | Out-String).Trim()) }
        $old = $out | Where-Object { "$_" -match '^OLD ' } | Select-Object -First 1
        If ($old) { Note ("Version " + ("$old" -replace '^OLD ', '')) }
        If ("$line" -like 'FOUND*') { Ok "Already installed (version $("$line".Split(' ')[1]))" } Else { Ok "Installed version $("$line".Split(' ')[1])" }
    }
    Catch { Problem "MilestonePSTools: $($_.Exception.Message)" }
}

# ---------------------------------------------------------------- 3. Ollama, context length, model
function Get-FreeGB { [math]::Round((Get-PSDrive -Name (Split-Path $env:USERPROFILE -Qualifier).TrimEnd(':')).Free / 1GB, 1) }
$ramGB = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB, 1)

# Memory of the largest NVIDIA GPU in GB, or 0 when there is none (or the driver tools are missing).
function Get-NvidiaGpuGB {
    $smi = @(
        (Get-Command nvidia-smi.exe -ErrorAction SilentlyContinue | Select-Object -First 1 -ExpandProperty Source),
        (Join-Path $env:SystemRoot 'System32\nvidia-smi.exe'),
        (Join-Path $env:ProgramFiles 'NVIDIA Corporation\NVSMI\nvidia-smi.exe')
    ) | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
    If (-not $smi) { return 0 }
    Try {
        $mib = & $smi --query-gpu=memory.total --format=csv,noheader,nounits 2>$null |
               ForEach-Object { [double]("$_".Trim()) } | Measure-Object -Maximum
        If ($mib.Count) { return [math]::Round($mib.Maximum / 1024, 1) }
    }
    Catch { }
    return 0
}
$gpuGB = Get-NvidiaGpuGB

$autoModel = -not $Model
If ($autoModel) {
    # qwen3.5:9b writes noticeably better scripts but is only quick on a GPU (see docs\PERFORMANCE.md).
    # Without one, qwen3.5:4b gives better scripts than qwen3.5:2b, which is about half the size and fits
    # machines with less memory.
    $Model = If ($gpuGB -ge $GpuModelVramGB -and $ramGB -ge $LargeModelRamGB) { 'qwen3.5:9b' }
             ElseIf ($ramGB -ge $LargeModelRamGB) { 'qwen3.5:4b' }
             Else { 'qwen3.5:2b' }
}
# Ollama (about 3.5 GB) plus the model (about 3.5 GB) need room and memory. Do not start on a machine that
# cannot run them: on a lab management server this filled the system drive.
If (-not $SkipOllama -and -not (Find-Ollama) -and ((Get-FreeGB) -lt ($MinFreeGB + 4) -or $ramGB -lt $MinRamGB)) {
    Step 'Ollama (skipped)'
    Problem ("Ollama not installed: this machine has $(Get-FreeGB) GB free disk (needs $($MinFreeGB + 4)) and $ramGB GB RAM " +
             "(needs $MinRamGB). Run Ollama on a bigger machine and set LOCAL_BASE_URL in .env, or use a cloud " +
             "provider. Quick reports work without a model.")
    $SkipOllama = $true
}
ElseIf ($SkipOllama) {
    Step 'Ollama (skipped)'
}
Else {
    Step 'Ollama'
    Try {
        $ollama = Find-Ollama
        If ($ollama) {
            Ok "Found $ollama"
        }
        Else {
            $installer = Get-VerifiedDownload -Url $OllamaUrl -FileName 'OllamaSetup.exe' -ExpectedSigner 'Ollama'
            $code = Invoke-Installer -Path $installer -Arguments @('/VERYSILENT', '/SUPPRESSMSGBOXES', '/NORESTART') -DoneCheck { [bool](Find-Ollama) }
            If ($code -ne 0) { throw "Ollama installer exit code $code" }
            Update-SessionPath
            $ollama = Find-Ollama
            If (-not $ollama) { throw 'Ollama installed but ollama.exe was not found afterwards.' }
            Ok "Installed: $ollama"
        }

        # Context window: Ollama's default (4096) is too small for the assistant's prompt.
        $current = [Environment]::GetEnvironmentVariable('OLLAMA_CONTEXT_LENGTH', 'User')
        $restart = $false
        If (-not $current -or [int]$current -lt $ContextLength) {
            [Environment]::SetEnvironmentVariable('OLLAMA_CONTEXT_LENGTH', "$ContextLength", 'User')
            $env:OLLAMA_CONTEXT_LENGTH = "$ContextLength"
            $restart = $true
            Ok "Context length set to $ContextLength"
        }
        Else {
            $env:OLLAMA_CONTEXT_LENGTH = $current
            Ok "Context length already $current"
        }

        # Ollama only reads the setting at start-up, so restart it if it is running.
        If ($restart) {
            Get-Process -Name 'ollama app', 'ollama' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep -Seconds 2
        }
        If (-not (Test-OllamaServer)) {
            $trayApp = Join-Path (Split-Path $ollama) 'ollama app.exe'
            $served = $false
            If (Test-Path $trayApp) { Start-Process -FilePath $trayApp }
            Else { Start-Process -FilePath $ollama -ArgumentList 'serve' -WindowStyle Hidden; $served = $true }
            # A first start can be slow (the setup may still be finishing, or it is detecting the GPU). If the
            # tray app has not brought the server up after 40 seconds, start the server directly.
            $started = Get-Date
            $deadline = $started.AddSeconds(120)
            While (-not (Test-OllamaServer) -and (Get-Date) -lt $deadline) {
                If (-not $served -and ((Get-Date) - $started).TotalSeconds -ge 40) {
                    Note 'Ollama is slow to start; starting the server directly'
                    Start-Process -FilePath $ollama -ArgumentList 'serve' -WindowStyle Hidden
                    $served = $true
                }
                Start-Sleep -Seconds 2
            }
        }
        If (-not (Test-OllamaServer)) { throw 'Ollama did not start (nothing answering on http://127.0.0.1:11434).' }
        Ok 'Ollama is running'
        If ($autoModel -and $ramGB -ge $MinRamGB) {
            # The 9B is about 7 GB on disk; with too little room, use the 4B rather than fill the drive.
            If ($Model -eq 'qwen3.5:9b' -and (Get-FreeGB) -lt ($MinFreeGB + 4)) {
                Note "Not enough free disk for qwen3.5:9b ($(Get-FreeGB) GB, needs $($MinFreeGB + 4)); using qwen3.5:4b"
                $Model = 'qwen3.5:4b'
            }
            Note ("Model: $Model " + $(Switch ($Model) {
                'qwen3.5:9b' { "(picked for the NVIDIA GPU with $gpuGB GB; machines without one get qwen3.5:4b)" }
                'qwen3.5:4b' { "(picked for $ramGB GB RAM; an NVIDIA GPU with $GpuModelVramGB GB or more gets qwen3.5:9b, smaller machines get qwen3.5:2b)" }
                Default      { "(picked for $ramGB GB RAM; machines with $LargeModelRamGB GB or more get qwen3.5:4b, which writes better scripts)" }
            }))
        }

        # The model needs several GB of disk and RAM. On a small server (a management server in a lab, for
        # example) downloading it can fill the system drive, so check first and skip with a clear reason.
        $freeGB = Get-FreeGB
        If (-not $SkipModel -and ($freeGB -lt $MinFreeGB -or $ramGB -lt $MinRamGB)) {
            Problem ("Model not downloaded: this machine has $freeGB GB free disk (needs $MinFreeGB) and $ramGB GB RAM " +
                     "(needs $MinRamGB). Run Ollama on a bigger machine and set LOCAL_BASE_URL in .env, or use a cloud " +
                     "provider. Quick reports work without a model.")
            $SkipModel = $true
        }
        If ($SkipModel) {
            Note 'Model download skipped'
        }
        Else {
            $have = Invoke-Native { & $ollama list 2>$null } | Select-String -SimpleMatch $Model
            If ($have) {
                Ok "Model $Model already downloaded"
            }
            Else {
                Note "Downloading $Model (several GB, this can take a while)..."
                Invoke-Native { & $ollama pull $Model }
                If ($LASTEXITCODE -ne 0) { throw "ollama pull $Model failed (exit code $LASTEXITCODE)" }
                Ok "Model $Model ready"
            }
        }
    }
    Catch { Problem "Ollama: $($_.Exception.Message)" }
}

# ---------------------------------------------------------------- 4. app Python environment
Step 'App environment (.venv and packages)'
If (-not $python) { $python = Find-Python }
If (-not $python) {
    Problem 'App environment: no Python 3.10+ found, so the packages were not installed.'
}
Else {
    Try {
        $venvPy = Join-Path $AppDir '.venv\Scripts\python.exe'
        If (-not (Test-Path $venvPy)) {
            Invoke-Native { & $python -m venv (Join-Path $AppDir '.venv') }
            If ($LASTEXITCODE -ne 0) { throw 'Could not create .venv' }
        }
        Note 'Installing Python packages (a few minutes on a first run)...'
        Invoke-Native { & $venvPy -m pip install --upgrade pip --quiet --disable-pip-version-check }
        Invoke-Native { & $venvPy -m pip install -r (Join-Path $AppDir 'requirements.txt') --quiet --disable-pip-version-check }
        If ($LASTEXITCODE -ne 0) { throw 'pip install -r requirements.txt failed' }
        Ok 'Packages installed'
    }
    Catch { Problem "App environment: $($_.Exception.Message)" }
}

# ---------------------------------------------------------------- 5. .env
Step 'Settings (.env)'
Try {
    $envPath = Join-Path $AppDir '.env'
    If (-not (Test-Path $envPath)) {
        Copy-Item (Join-Path $AppDir '.env.example') $envPath
        Note 'Created .env from .env.example'
    }
    $lines = [System.Collections.Generic.List[string]]::new([string[]]@(Get-Content $envPath))
    function Set-EnvValue([string]$Key, [string]$Value, [switch]$OnlyIfEmpty) {
        $i = -1
        for ($n = 0; $n -lt $lines.Count; $n++) { If ($lines[$n] -match "^\s*#?\s*$Key\s*=") { $i = $n; break } }
        If ($i -ge 0) {
            $existing = ($lines[$i] -replace "^\s*#?\s*$Key\s*=", '').Trim()
            If ($OnlyIfEmpty -and $existing -and $lines[$i] -notmatch '^\s*#') { return }
            $lines[$i] = "$Key=$Value"
        }
        Else { $lines.Add("$Key=$Value") }
    }
    # Point the app at the local model only when no provider has been chosen yet.
    # (parentheses matter: PowerShell gives -and and -or the same precedence)
    $provider = ([string]($lines | Where-Object { $_ -match '^\s*AI_PROVIDER\s*=' } | Select-Object -First 1) -replace '^\s*AI_PROVIDER\s*=', '').Trim()
    $hasAnthropicKey = [bool]($lines | Where-Object { $_ -match '^\s*ANTHROPIC_API_KEY\s*=\s*\S' })
    $noProviderYet = (-not $provider) -or (($provider -eq 'anthropic') -and (-not $hasAnthropicKey))
    If ((-not $SkipOllama) -and $noProviderYet) {
        Set-EnvValue 'AI_PROVIDER' 'local'
    }
    Set-EnvValue 'LOCAL_BASE_URL' 'http://localhost:11434/v1' -OnlyIfEmpty
    $currentModel = ([string]($lines | Where-Object { $_ -match '^\s*LOCAL_MODEL\s*=' } | Select-Object -First 1) -replace '^\s*LOCAL_MODEL\s*=', '').Trim()
    If (-not $autoModel) { Set-EnvValue 'LOCAL_MODEL' $Model }                               # an explicit -Model wins
    ElseIf ((-not $SkipOllama) -and (-not $SkipModel) -and ((-not $currentModel) -or ($AutoModels -contains $currentModel))) {
        Set-EnvValue 'LOCAL_MODEL' $Model                                                     # follow the RAM choice
    }
    Else { Set-EnvValue 'LOCAL_MODEL' $Model -OnlyIfEmpty }                                   # keep a model someone chose
    Set-EnvValue 'LOCAL_API_KEY' 'ollama' -OnlyIfEmpty
    # UTF-8 without a byte-order mark (Set-Content -Encoding UTF8 adds one in Windows PowerShell).
    # FIX: write a temporary copy and swap it in, so a failed write (a full disk, for example) leaves the
    # existing .env untouched instead of empty. Skip the write when nothing changed.
    If (-not (Test-Path $envPath) -or (@(Get-Content $envPath) -join "`n") -ne ($lines -join "`n")) {
        $tmp = "$envPath.new"
        [System.IO.File]::WriteAllLines($tmp, [string[]]$lines, (New-Object System.Text.UTF8Encoding($false)))
        Move-Item -LiteralPath $tmp -Destination $envPath -Force
    }
    Ok ".env ready ($envPath)"
}
Catch { Problem ".env: $($_.Exception.Message)" }

# ---------------------------------------------------------------- 6. shortcut
If (-not $NoShortcut) {
    Step 'Desktop shortcut'
    Try {
        $desktop = [Environment]::GetFolderPath('Desktop')
        $lnk = (New-Object -ComObject WScript.Shell).CreateShortcut((Join-Path $desktop 'XProtect Assistant.lnk'))
        $lnk.TargetPath = Join-Path $AppDir 'start.bat'
        $lnk.WorkingDirectory = $AppDir
        $lnk.Description = 'Start XProtect Assistant'
        $ico = Join-Path $AppDir 'static\icon.ico'
        If (Test-Path $ico) { $lnk.IconLocation = "$ico,0" }
        $lnk.Save()
        Ok 'Added "XProtect Assistant" to the desktop'
    }
    Catch { Problem "Shortcut: $($_.Exception.Message)" }
}

# ---------------------------------------------------------------- summary
Write-Host ''
If ($script:Problems) {
    Write-Host 'Setup finished with problems:' -ForegroundColor Yellow
    $script:Problems | ForEach-Object { Write-Host " - $_" -ForegroundColor Yellow }
    Write-Host 'Fix the items above and run install.bat again; finished steps are skipped.' -ForegroundColor Yellow
}
Else {
    Write-Host 'Setup complete. Start the app with the "XProtect Assistant" desktop shortcut or start.bat.' -ForegroundColor Green
}
Write-Host "Log: $(Join-Path $AppDir 'install.log')"
Stop-Transcript | Out-Null
Read-Host 'Press Enter to close'
