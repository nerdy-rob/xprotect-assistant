$roles = @(Get-VmsRole | Where-Object { $_ })
if (-not $roles) { 'No roles found.'; return }
$memberRows = @()
$roleRows = foreach ($r in $roles) {
    $m = @()
    try { $m = @(Get-VmsRoleMember -Role $r | Where-Object { $_ }) } catch { }
    foreach ($x in $m) {
        $dom = Pick $x @('Domain'); $acc = Pick $x @('AccountName', 'DisplayName', 'Name')
        $memberRows += [pscustomobject][ordered]@{
            Role = $r.Name; 'Role type' = $r.RoleType
            Member = $(if ($dom) { "$dom\$acc" } else { "$acc" })
            'Member type' = Pick $x @('IdentityType', 'MemberType')
            Sid = Pick $x @('Sid')
        }
    }
    [pscustomobject][ordered]@{
        Role = $r.Name
        Type = $(if ("$($r.RoleType)" -match 'Adm') { 'Administrators' } else { "$($r.RoleType)" })
        Members = $m.Count
        'Dual authorization' = Pick $r @('DualAuthorizationRequired')
        Description = "$(Pick $r @('Description'))" -replace '\s+', ' '
    }
}
$roleRows = @($roleRows)
$admins = @($memberRows | Where-Object { "$($_.'Role type')" -match 'Adm' })
"Roles: $($roleRows.Count). Role memberships: $($memberRows.Count)."
''
"Administrators ($($admins.Count) members, full control of the system)"
if ($admins) { Show-Table ($admins | Select-Object Member, 'Member type') } else { '(none)' }
''
'Roles'
Show-Table $roleRows -Csv 'roles'
''
'Members of each role'
Show-Table ($memberRows | Sort-Object -Property Role, Member | Select-Object Role, Member, 'Member type') -Csv 'role-members'
Save-Chart ([ordered]@{ kind = 'bar'; title = 'Members per role'; unit = 'members'
    items = @($roleRows | Sort-Object -Property Members -Descending | ForEach-Object { [ordered]@{ label = $_.Role; value = $_.Members; detail = $_.Type } }); notes = @() }) '1-members'
