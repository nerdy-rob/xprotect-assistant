<#
.SYNOPSIS
    Tries the model of training round 2 (it picks a built-in report before it writes a script) in XProtect Assistant.

.DESCRIPTION
    Downloads the model from the private Hugging Face repository nerdy-rob/xpa-training-backup (about 1.6 GB), checks
    every large file against its known SHA-256, and points the app at it with LOCAL_MODEL_PATH. The model the app
    came with stays where it is. The token is asked at a hidden prompt, used only for this download and never saved;
    a Read token is enough. Run it again after a broken download: finished files are kept.

        powershell -ExecutionPolicy Bypass -File try-model.ps1           download and use the test model
        powershell -ExecutionPolicy Bypass -File try-model.ps1 -Back     go back to the model the app came with
#>
[CmdletBinding()]
param([switch]$Back, [string]$Folder = (Join-Path $env:LOCALAPPDATA 'XProtectAssistant-test-model\round2'))
$ErrorActionPreference = 'Stop'
$OutputEncoding = [Text.Encoding]::ASCII   # a byte-order mark would hide the token from curl
$base = 'https://huggingface.co/nerdy-rob/xpa-training-backup/resolve/main/round2/model-tuned'
$files = @(
    @('chat_template.jinja', 4256, ''), @('genai_config.json', 1719, ''), @('tokenizer_config.json', 722, ''),
    @('model.onnx', 344638, 'd02f2f520c6406712c5794ea7fb067e892bdef57c0abfb828c8ff68a317618ea'),
    @('tokenizer.json', 11422650, 'be75606093db2094d7cd20f3c2f385c212750648bd6ea4fb2bf507a6a4c55506'),
    @('model.onnx.data', 1600817152, 'a08a4caa030ec6b27f9c6071237b1524049114ef3925f380b162e90a39253137'))

function Test-File($f) {
    $p = Join-Path $Folder $f[0]
    if (-not (Test-Path $p) -or (Get-Item $p).Length -ne $f[1]) { return $false }
    return -not $f[2] -or (Get-FileHash $p -Algorithm SHA256).Hash -eq $f[2]
}

if (-not $Back) {
    New-Item -ItemType Directory -Force -Path $Folder | Out-Null
    $todo = @($files | Where-Object { -not (Test-File $_) })
    if ($todo.Count) {
        $secret = Read-Host 'Paste a Hugging Face Read token (nothing shows) and press Enter' -AsSecureString
        $token = (New-Object Net.NetworkCredential '', $secret).Password.Trim()
        if (-not $token) { throw 'No token entered.' }
        foreach ($f in $todo) {
            Write-Host "Downloading $($f[0]) ($([math]::Round($f[1] / 1MB, 1)) MB)"
            $p = Join-Path $Folder $f[0]
            if ((Test-Path $p) -and (Get-Item $p).Length -ge $f[1]) { Remove-Item $p }
            # The token goes in through standard input, so it is not visible in the list of running programs. curl
            # does not pass it on when Hugging Face sends the download to its file server.
            "header = `"Authorization: Bearer $token`"" | & curl.exe --config - --location --fail --continue-at - --retry 3 --progress-bar --output $p "$base/$($f[0])"
            if ($LASTEXITCODE -ne 0) { throw "Downloading $($f[0]) failed (curl $LASTEXITCODE). Check the token, then run this again." }
            if (-not (Test-File $f)) { Remove-Item $p; throw "$($f[0]) arrived damaged and was removed. Run this again." }
        }
        $token = $null
    }
    # The app asks only a model with this file to pick a report. The name shows at the top right of the page.
    Set-Content (Join-Path $Folder 'chooses_reports.txt') 'This model was trained to choose a built-in report (training/reports.py).'
    Set-Content (Join-Path $Folder 'model_name.txt') 'TEST MODEL round 2 (Qwen3-1.7B int4)'
}

$dir = Join-Path $env:LOCALAPPDATA 'XProtectAssistant'
$env_ = Join-Path $dir '.env'
New-Item -ItemType Directory -Force -Path $dir | Out-Null
$lines = @(if (Test-Path $env_) { Get-Content $env_ -Encoding UTF8 }) | Where-Object { $_ -notmatch '^\s*LOCAL_MODEL_PATH\s*=' }
if (-not $Back) { $lines = @($lines) + "LOCAL_MODEL_PATH=$Folder" }
[IO.File]::WriteAllLines($env_, [string[]]@($lines), (New-Object Text.UTF8Encoding $false))

$app = (Get-ItemProperty 'HKLM:\SOFTWARE\XProtectAssistant' -Name InstallDir -ErrorAction SilentlyContinue).InstallDir
if (-not $app) { $app = Join-Path $env:ProgramFiles 'XProtect Assistant' }
$exe = Join-Path $app 'XProtectAssistant.exe'
Get-Process XProtectAssistant -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Seconds 2
# Through Explorer, so that it runs without administrator rights, like the Start menu shortcut.
if (Test-Path $exe) { Start-Process explorer.exe -ArgumentList "`"$exe`"" }
Write-Host $(if ($Back) { "Back on the model the app came with. The test model is still in $Folder; delete that folder to free 1.6 GB." }
             else { 'XProtect Assistant now uses the test model. To go back, run this with -Back.' })
