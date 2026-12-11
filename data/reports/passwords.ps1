$common = @('', 'pass', 'password', 'passw0rd', 'admin', 'administrator', 'root', 'user', 'guest', 'default', 'camera',
            'system', 'service', 'support', '1234', '12345', '123456', '12345678', '123456789', '1111', '0000', '9999',
            '888888', '666666', 'admin123', 'admin1234', 'Password1', 'ubnt', 'meinsm', 'jvc', 'wbox123', '4321', 'fliradmin')
$sha = [System.Security.Cryptography.SHA256]::Create()
$hws = @(Get-VmsHardware | Where-Object { $_ })
if (-not $hws) { 'No hardware found.'; return }
$rows = foreach ($h in $hws) {
    $flags = @(); $key = $null
    try {
        $pw = "$(Get-VmsHardwarePassword -Hardware $h)"
        $key = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($pw))).Replace('-', '').Substring(0, 16)
        if ($pw -eq '') { $flags += 'Blank password' }
        elseif ($common -contains $pw) { $flags += 'Common default password' }
        if ($pw -and $h.UserName -and $pw -eq "$($h.UserName)") { $flags += 'Password same as user name' }
        if ($pw -and $pw.Length -lt 8) { $flags += 'Shorter than 8 characters' }
        $pw = $null
    } catch { $flags += 'Could not be read' }
    [pscustomobject]@{ Hardware = $h.Name; Address = "$($h.Address)"; User = "$($h.UserName)"; Key = $key; Flags = $flags }
}
$sha.Dispose()
$rows = @($rows)
# Shared passwords: same password on more than one device. Groups are labelled A, B, C... (the password is never shown)
$groups = @($rows | Where-Object { $_.Key } | Group-Object -Property Key | Where-Object { $_.Count -gt 1 } | Sort-Object -Property Count -Descending)
$label = @{}; $i = 0
foreach ($g in $groups) { $label[$g.Name] = [string][char](65 + ($i % 26)) + $(if ($i -ge 26) { [int]($i / 26) } else { '' }); $i++ }
$view = foreach ($r in $rows) {
    $f = @($r.Flags)
    if ($r.Key -and $label.ContainsKey($r.Key)) { $n = ($groups | Where-Object { $_.Name -eq $r.Key }).Count; $f += "Shared (group $($label[$r.Key]), $n devices)" }
    [pscustomobject][ordered]@{ Hardware = $r.Hardware; Address = $r.Address; 'User name' = $r.User; Findings = $(if ($f) { $f -join '; ' } else { 'OK' }) }
}
$view = @($view)
$flagged = @($view | Where-Object { $_.Findings -ne 'OK' })
"Hardware checked: $($view.Count). With findings: $($flagged.Count). Shared password groups: $($groups.Count)."
'Passwords are compared inside PowerShell on this computer and are never shown, saved or sent anywhere.'
'Devices in the same group use the same password as each other.'
if ($flagged) { ''; 'Findings'; Show-Table ($flagged | Sort-Object -Property Findings, Hardware) -Csv 'hardware-password-findings' }
else { ''; 'No findings: every device has its own password that is not a common default.' }
Save-Chart (New-CountChart 'Hardware password findings' 'devices' @($view | ForEach-Object { ($_.Findings -replace ' \(group [^)]*\)', '' -split '; ') })) '1-findings'
