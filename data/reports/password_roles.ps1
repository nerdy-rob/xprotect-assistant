# Roles whose members can see stored user names and passwords. This only reads the permissions, never a password.
$ErrorActionPreference = 'Stop'
$roles = @(Get-VmsRole | Where-Object { $_ } | Sort-Object -Property Name)
if (-not $roles) { 'No roles found.'; return }
$failed = @(); $sawServer = $false; $sawPassword = $false
$allowed = { param($area, [string]$pattern) @($area.Keys | Where-Object { $_ -match $pattern -and "$($area[$_])" -eq 'Allow' }).Count -gt 0 }
$denied = { param($area, [string]$pattern) @($area.Keys | Where-Object { $_ -match $pattern -and "$($area[$_])" -eq 'Deny' }).Count -gt 0 }
$rows = foreach ($r in $roles) {
    $members = $null; try { $members = @(Get-VmsRoleMember -Role $r | Where-Object { $_ }).Count } catch { }
    $why = @(); $hasServer = $false; $hasPassword = $false
    if ("$($r.RoleType)" -match 'Adm') { $why += 'Administrators can see and change everything' }
    else {
        try { $areas = @(Get-VmsRoleOverallSecurity -Role $r -ErrorAction Stop | Where-Object { $_ }) } catch { $failed += "$($r.Name): $($_.Exception.Message)"; continue }
        foreach ($a in $areas) {
            if ("$($a.DisplayName)" -match '^Management ?Server') {
                $hasServer = $a.ContainsKey('GENERIC_READ')
                if ((& $allowed $a '^(GENERIC_READ|GENERIC_ALL|FULL_?CONTROL)$') -and -not (& $denied $a '^GENERIC_READ$')) { $why += 'Read on Management Server: shows the user names and passwords stored for cameras and the mail server' }
            }
            if ("$($a.DisplayName)" -match '^Hardware') {
                $hasPassword = [bool]@($a.Keys | Where-Object { $_ -match 'PASSWORD' })
                if ((& $allowed $a 'PASSWORD') -and -not (& $denied $a 'PASSWORD')) { $why += 'View passwords on Hardware' }
            }
        }
        $sawServer = $sawServer -or $hasServer; $sawPassword = $sawPassword -or $hasPassword
    }
    [pscustomobject][ordered]@{ Role = $r.Name; Members = $members; 'Can see passwords' = $(if ($why) { 'Yes' } elseif ($hasServer -and $hasPassword) { 'No' } else { 'Not known' }); Why = $why -join '; ' }
}
$rows = @($rows)
$yes = @($rows | Where-Object { $_.'Can see passwords' -eq 'Yes' })
"Roles checked: $($rows.Count). Roles whose members can see stored passwords: $($yes.Count)."
foreach ($f in $failed) { "Could not be read for the role $f" }
$checked = @($rows | Where-Object { $_.Why -notlike 'Administrators*' }).Count
if ($checked -and -not $sawServer) { 'This XProtect did not show the Management Server permissions, so Read on Management Server is not known.' }
if ($checked -and -not $sawPassword) { 'This XProtect did not show a separate permission for viewing hardware passwords, so that one is not known.' }
'Checked are the overall permissions of each role. Permissions given on a single hardware device are not. Someone in several roles gets all of them together, but a Deny in one role wins.'
''
Show-Table ($rows | Sort-Object -Property @{ Expression = { [array]::IndexOf(@('Yes', 'Not known', 'No'), $_.'Can see passwords') } }, Role) -Csv 'password-roles'
if ($yes) { 'If a role does not need this, take the permission away in the Management Client: Security > Roles > Overall Security.' }
