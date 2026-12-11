$users = @(Get-VmsBasicUser | Where-Object { $_ })
if (-not $users) { 'No basic users are set up (everyone signs in with a Windows account).'; return }
$roleOf = @{}
try {
    foreach ($r in @(Get-VmsRole | Where-Object { $_ })) {
        foreach ($m in @(Get-VmsRoleMember -Role $r | Where-Object { $_ })) {
            $sid = "$(Pick $m @('Sid'))"
            if ($sid) { if (-not $roleOf[$sid]) { $roleOf[$sid] = @() }; $roleOf[$sid] += $r.Name }
        }
    }
} catch { }
$rows = foreach ($u in $users) {
    $lock = Pick $u @('LockoutEnd')
    [pscustomobject][ordered]@{
        'User name'   = $u.Name
        Status        = Pick $u @('Status')
        External      = Pick $u @('IsExternal')
        Roles         = $(if ($roleOf["$($u.Sid)"]) { $roleOf["$($u.Sid)"] -join ', ' } else { '(none)' })
        'Must change password' = Pick $u @('ForcePasswordChange')
        'Locked until' = $(if ($lock -is [datetime] -and $lock -gt (Get-Date)) { $lock.ToString('yyyy-MM-dd HH:mm') } else { '' })
        Created       = $(if ($u.CreatedDate -is [datetime]) { $u.CreatedDate.ToString('yyyy-MM-dd') } else { "$($u.CreatedDate)" })
        'Last changed' = $(if ($u.LastModified -is [datetime]) { $u.LastModified.ToString('yyyy-MM-dd') } else { "$($u.LastModified)" })
    }
}
$rows = @($rows)
"Basic users: $($rows.Count). Not in any role: $(@($rows | Where-Object { $_.Roles -eq '(none)' }).Count)."
'Basic users sign in with a Milestone user name and password instead of Windows. Remove any that are no longer needed.'
Show-Table $rows -Csv 'basic-users'
Save-Chart (New-CountChart 'Basic users by status' 'users' @($rows | ForEach-Object { $_.Status })) '1-status'
