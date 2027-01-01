# Installs an update that the app has downloaded (AppUpdate.cs), then starts the new version. It runs on its own because
# the installer closes the app. It runs as the user; only Windows Installer gets administrator rights, after the user
# approves that.
param([string]$File, [string]$Sha256, [string]$Version, [string]$Exe, [int]$AppId, [string]$Result)
$ErrorActionPreference = 'Stop'
$problem = ''
$lock = $null
try {
    # Kept open until the installer is done, so nothing can swap the file between this check and the install.
    $lock = [IO.File]::Open($File, 'Open', 'Read', 'Read')
    $sha = [Security.Cryptography.SHA256]::Create()
    $actual = -join ($sha.ComputeHash($lock) | ForEach-Object { $_.ToString('x2') })
    if ($actual -ne $Sha256) { throw 'The installer changed after it was downloaded, so nothing was installed.' }
    try { $p = Start-Process "$env:SystemRoot\System32\msiexec.exe" -ArgumentList "/i `"$File`" /passive /norestart" -Verb RunAs -Wait -PassThru }
    catch { throw "Windows did not start the installer, so nothing was installed: $($_.Exception.Message)" }
    switch ($p.ExitCode) {
        { $_ -in 0, 1641, 3010 } { break }
        1602 { throw 'The installation was cancelled.' }
        1618 { throw 'Windows is busy with another installation. Try again when that has finished.' }
        default { throw "Installing version $Version failed (Windows Installer code $($p.ExitCode)). The Application log in Event Viewer has the details." }
    }
} catch { $problem = $_.Exception.Message }
finally { if ($lock) { $lock.Dispose() } }

$text = ConvertTo-Json @{ version = $Version; error = $problem }
try { [IO.File]::WriteAllText($Result, $text) } catch { }
# After a failure the app may have been closed already, or may still be running.
$running = Get-Process -Id $AppId -ErrorAction SilentlyContinue | Where-Object ProcessName -eq 'XProtectAssistant'
if ((-not $problem -or -not $running) -and (Test-Path -LiteralPath $Exe)) {
    Start-Process $Exe -ArgumentList '--no-browser' -WorkingDirectory (Split-Path $Exe)
}
