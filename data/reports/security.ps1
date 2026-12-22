# Hardware reached over plain HTTP, with an old password, or whose firmware XProtect does not know. No password is read.
$oldDays = 365
$map = Get-HardwareMap
$now = (Get-Date).ToUniversalTime()
# Older MilestonePSTools versions may not have the password date at all; then nothing is said about it
$hasDate = [bool]@($map.Values | Where-Object { $_.Hardware.PSObject.Properties['PasswordLastModified'] })
$rows = foreach ($x in @($map.Values)) {
    $h = $x.Hardware
    $s = $null; try { $s = Get-HardwareSetting -Hardware $h } catch { }
    $firmware = "$(Pick $s @('FirmwareVersion', 'Firmware'))".Trim()
    $address = "$($h.Address)"
    # HTTPS is on when the address says so, or when the driver's own HTTPS setting is on
    $https = $address -match '^https://' -or "$(Pick $s @('HTTPSEnabled'))" -match '^(yes|true|1|on|enabled)$'
    $changed = Pick $h @('PasswordLastModified')
    if ($changed -and -not ($changed -is [datetime])) { $d = [datetime]::MinValue; if ([datetime]::TryParse("$changed", [ref]$d)) { $changed = $d } else { $changed = $null } }
    if ($changed -and $changed.Year -lt 2000) { $changed = $null }   # XProtect writes the year 1 for a password it never changed
    $age = if ($changed) { [int][math]::Floor(($now - $changed.ToUniversalTime()).TotalDays) } else { $null }
    $f = @()
    if (-not $https) { $f += 'Reached over HTTP, not HTTPS' }
    if (-not $hasDate) { } elseif ($null -eq $age) { $f += 'No password change recorded in XProtect' } elseif ($age -gt $oldDays) { $f += "Password not changed for $age days" }
    if (-not $firmware) { $f += 'Firmware not known' }
    [pscustomobject][ordered]@{
        Hardware = $h.Name; 'Recording server' = $x.Recorder.Name; Address = $address; HTTPS = $(if ($https) { 'Yes' } else { 'No' })
        Model = Pick $h @('Model'); Firmware = $firmware; 'Password changed' = $(if ($changed) { $changed.ToString('yyyy-MM-dd') } else { '' })
        'Password age (days)' = $age; Enabled = $h.Enabled; Findings = ($f -join '; ')
    }
}
$rows = @($rows | Sort-Object -Property @{ Expression = { -not $_.Findings } }, 'Recording server', Hardware)
if (-not $rows) { 'No hardware found.'; return }
$found = @($rows | Where-Object { $_.Findings })
"Hardware checked: $($rows.Count). With findings: $($found.Count)."
"Checked: HTTPS, passwords not changed for more than $oldDays days, and unknown firmware. XProtect only knows about password changes made through it. For shared or default passwords, run the Hardware password check."
if (-not $hasDate) { 'Note: this MilestonePSTools version does not say when passwords were changed, so password age was not checked.' }
Save-Csv $rows 'security-check'
if ($found) { ''; 'Findings'; Show-Table ($found | Select-Object Hardware, 'Recording server', Address, Firmware, Findings) } else { ''; 'No findings.' }
Save-Chart (New-CountChart 'Security findings' 'devices' @($rows | ForEach-Object { if ($_.Findings) { $_.Findings -replace 'for \d+ days', "for over $oldDays days" -split '; ' } else { 'No findings' } })) '1-findings'
