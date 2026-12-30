# What the members of each role can really do on each camera: overall security and the permissions set on single cameras
# together, worked out by XProtect itself. No MilestonePSTools command gives this; the API Gateway does, from 2025 R3.
$version = $null; try { $version = [version]"$((Get-VmsManagementServer).Version)" } catch { }
if ($version -and $version -lt [version]'25.3') { "This report needs XProtect 2025 R3 or later. This system is version $version."; return }
$gateway = @((Get-RegisteredService | Where-Object { "$($_.Type)" -eq 'e46b7bf9-03ce-44eb-bbdc-8ba16d0aaa80' }).UriArray | Where-Object { "$_" -match '^https?://' })[0]
if (-not $gateway) { 'The API Gateway was not found among the registered services of this XProtect system, so permissions could not be read.'; return }
$rest = "$gateway".TrimEnd('/') + '/rest/v1'
$headers = @{ Authorization = "Bearer $((Get-LoginSettings | Select-Object -First 1).IdentityTokenCache.Token)" }
# The list is in a property named array or data
function Read-Gateway([string]$path) {
    $r = Invoke-RestMethod -Uri "$rest/$path" -Headers $headers -TimeoutSec 120 -ErrorAction Stop
    foreach ($n in 'array', 'data') { if ($r.PSObject.Properties[$n]) { return $r.$n } }
    return $r
}

$map = Get-HardwareMap
$cams = @{}
foreach ($c in @(Get-VmsCamera -EnableFilter Enabled | Where-Object { $_ })) {
    $hw = Get-HardwareOf $c $map
    if ($hw) { $cams["$($c.Id)".ToLower()] = [pscustomobject]@{ Name = $c.Name; Recorder = $hw.Recorder.Name } }
}
if (-not $cams.Count) { 'No enabled cameras found.'; return }
try {
    $area = @(Read-Gateway 'securityNamespaces' | Where-Object { "$($_.id)" -eq '623d03f8-c5d5-46bc-a2f4-4c03562d4f85' })[0]
} catch { "The API Gateway at $gateway did not answer: $($_.Exception.Message)"; return }
$actions = @($area.securityActions | Where-Object { $_ -and $_.securityMask -and "$($_.visible)" -ne 'False' })
function Get-ActionName($a) { if ($a.PSObject.Properties['displayName'] -and $a.displayName) { "$($a.displayName)" } else { "$($a.name)" } }
if (-not $actions) { 'The API Gateway did not say which permissions cameras have, so nothing could be worked out.'; return }

$view = @(); $detail = New-Object System.Collections.ArrayList; $failed = @(); $unseen = @()
foreach ($role in @(Get-VmsRole | Where-Object { $_ } | Sort-Object -Property Name)) {
    if ("$($role.RoleType)" -match 'Adm') { $view += [pscustomobject][ordered]@{ Role = $role.Name; 'On every camera' = 'Everything (administrators)'; 'On some cameras' = ''; 'On none' = '' }; continue }
    try { $answer = Read-Gateway "effectivePermissions/$($area.id)?roleId=$($role.Id)" } catch { $failed += "$($role.Name): $($_.Exception.Message)"; continue }
    if ("$($answer.isAdministrator)" -eq 'True') { $view += [pscustomobject][ordered]@{ Role = $role.Name; 'On every camera' = 'Everything (administrators)'; 'On some cameras' = ''; 'On none' = '' }; continue }
    # An entry names its camera by id, in a field whose name is not documented, so look for a known camera id in it.
    # One entry stands for all cameras together and has no camera id.
    $masks = @{}; $overall = [int64]0
    foreach ($e in @($answer.objectPermissions | Where-Object { $_ })) {
        if ("$($e.id)" -eq "$($area.id)") { $overall = [int64]$e.mask }
        foreach ($m in [regex]::Matches((ConvertTo-Json -InputObject $e -Compress -Depth 4), '[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}')) {
            $id = $m.Value.ToLower(); if ($cams.ContainsKey($id)) { $masks[$id] = [int64]$e.mask }
        }
    }
    $can = [ordered]@{}; foreach ($a in $actions) { $can[(Get-ActionName $a)] = 0 }
    foreach ($id in $cams.Keys) {
        $names = @(foreach ($a in $actions) { $bits = [int64]$a.securityMask; if ($masks.ContainsKey($id) -and ($masks[$id] -band $bits) -eq $bits) { $n = Get-ActionName $a; $n; $can[$n]++ } })
        $null = $detail.Add([pscustomobject][ordered]@{ Role = $role.Name; Camera = $cams[$id].Name; 'Recording server' = $cams[$id].Recorder; Permissions = $names -join ', ' })
    }
    $view += [pscustomobject][ordered]@{
        Role = $role.Name
        'On every camera' = @($can.Keys | Where-Object { $can[$_] -eq $cams.Count }) -join ', '
        'On some cameras' = @($can.Keys | Where-Object { $can[$_] -gt 0 -and $can[$_] -lt $cams.Count } | ForEach-Object { "$_ ($($can[$_]) of $($cams.Count))" }) -join ', '
        'On none' = @($can.Keys | Where-Object { $can[$_] -eq 0 }) -join ', '
    }
    # Without Read the members do not see a camera at all, whatever else is allowed. XProtect then lists no cameras.
    $idle = @(if (-not $masks.Count) { foreach ($a in $actions) { $bits = [int64]$a.securityMask; if (($overall -band $bits) -eq $bits) { Get-ActionName $a } } })
    if ($idle) { $unseen += "$($role.Name): $($idle -join ', ')" }
}
"Roles: $($view.Count). Enabled cameras: $($cams.Count)."
'This is what each role gives on its own. Someone in several roles gets all of them together, and a time profile on a role can limit when they apply.'
foreach ($f in $failed) { "Could not be read for the role $f" }
foreach ($u in $unseen) { "Allowed, but without effect because the role has no Read permission on any camera - $u" }
Save-Csv $view 'role-permissions'
''
foreach ($v in $view) {
    $v.Role
    foreach ($k in 'On every camera', 'On some cameras', 'On none') { if ($v.$k) { "  ${k}: $($v.$k)" } }
    ''
}
if ($detail.Count) {
    'The CSV role-permissions-per-camera has every role and camera.'
    Save-Csv @($detail | Sort-Object -Property Role, 'Recording server', Camera) 'role-permissions-per-camera'
}
