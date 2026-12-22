# Overall security (so it also covers cameras added later). Nothing is denied.
$live = [ordered]@{
    '623d03f8-c5d5-46bc-a2f4-4c03562d4f85' = @('GENERIC_READ', 'VIEW_LIVE')     # Cameras
    '15f48f88-ca89-4926-9a84-2b02864ec77a' = @('GENERIC_READ', 'LISTEN')        # Microphones
    'ede4d51c-f691-4894-9c0b-c3ae096dc04d' = @('GENERIC_READ', 'LIVE')          # Metadata
    'ec543c56-adf7-4600-b9ad-97e166552be9' = @('GENERIC_READ', 'OPERATE')       # View groups
}
$archive = [ordered]@{
    '623d03f8-c5d5-46bc-a2f4-4c03562d4f85' = @('PLAYBACK', 'READ_SEQUENCES', 'SMARTSEARCH', 'READ_BOOKMARKS')
    '15f48f88-ca89-4926-9a84-2b02864ec77a' = @('PLAYBACK', 'READ_SEQUENCES')
    'ede4d51c-f691-4894-9c0b-c3ae096dc04d' = @('PLAYBACK', 'READ_SEQUENCES')
    'd2d396e4-819e-4226-aa7f-af36896d78bc' = @('GENERIC_READ')                  # Search
}
$export = [ordered]@{}
foreach ($k in '623d03f8-c5d5-46bc-a2f4-4c03562d4f85', '15f48f88-ca89-4926-9a84-2b02864ec77a', 'ede4d51c-f691-4894-9c0b-c3ae096dc04d') { $export[$k] = @('EXPORT') }
$parts = @(switch ($P.rights) { 'live' { $live } 'archive' { $live; $archive } 'export' { $live; $archive; $export } })
$words = @{ live = 'live video and audio'; archive = 'live and recorded video and audio, smart search and bookmarks'; export = 'live and recorded video and audio, smart search, bookmarks and export'; none = 'nothing yet' }[$P.rights]

$name = "$($P.name)".Trim()
if (@(Get-VmsRole | Where-Object { $_.Name -eq $name })) { "A role named '$name' already exists. Choose another name."; return }
$planId = Get-PlanId @($name, $P.rights)
if ($P.preview) {
    "A new role '$name' will be made. Its members will be able to use: $words, on all cameras, including ones added later."
    if ($P.rights -ne 'none') { 'Members will be able to sign in with Smart Client.' }
    'The role has no members yet. XProtect also makes a view group with the same name.'
    "XPA_PLAN|$planId"
    return
}
Assert-Plan $planId
$role = New-VmsRole -Name $name -Description 'Created by XProtect Assistant' -AllowSmartClientLogOn:($P.rights -ne 'none') -PassThru -Confirm:$false
"Made the role '$($role.Name)'."
try {
    $missing = @()
    foreach ($ns in @($parts | ForEach-Object { $_.Keys } | Select-Object -Unique)) {
        $now = Get-VmsRoleOverallSecurity -Role $role -SecurityNamespace $ns
        $set = @{}
        foreach ($key in @($parts | ForEach-Object { $_[$ns] } | Where-Object { $_ })) { if ($now -and $now.ContainsKey($key)) { $set[$key] = 'Allow' } else { $missing += $key } }
        if ($set.Count) { Set-VmsRoleOverallSecurity -Role $role -SecurityNamespace $ns -Permissions $set -Confirm:$false -ErrorAction Stop }
    }
    if ($P.rights -ne 'none') { "Its members can use: $words." }
    if ($missing) { "Note: this XProtect version does not have these permissions, so they were left out: $(@($missing | Sort-Object -Unique) -join ', ')." }
    'Add members in the Management Client, or ask here: "add user ... to the role ...".'
} catch {
    Write-Error "The role was made, but not all of its permissions could be set: $($_.Exception.Message) Check the role in the Management Client." -ErrorAction Continue
    exit 1
}
