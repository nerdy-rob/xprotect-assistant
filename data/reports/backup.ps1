$stamp = '{0:yyyy-MM-dd_HH-mm}' -f (Get-Date)
$dir = Join-Path $env:XPA_OUT_DIR 'backup'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$done = @()
function Step([string]$what, [string]$file, [scriptblock]$sb) {
    try { $n = & $sb; $script:done += [pscustomobject][ordered]@{ Item = $what; File = $file; Result = $(if ("$n") { "$n" } else { 'Saved' }) } }
    catch { $script:done += [pscustomobject][ordered]@{ Item = $what; File = $file; Result = 'Failed: ' + $_.Exception.Message.Split([Environment]::NewLine)[0] } }
}
Step 'Rules' 'rules.json' { $r = @(Get-VmsRule | Where-Object { $_ }); $null = Export-VmsRule -Rule $r -Path (Join-Path $dir 'rules.json') -Force; "$($r.Count) rules" }
Step 'Roles' 'roles.json' { $r = @(Get-VmsRole | Where-Object { $_ }); $null = Export-VmsRole -Role $r -Path (Join-Path $dir 'roles.json'); "$($r.Count) roles" }
Step 'View groups' 'view-groups\*.json' {
    $vd = Join-Path $dir 'view-groups'; New-Item -ItemType Directory -Path $vd -Force | Out-Null
    $vgs = @(Get-VmsViewGroup | Where-Object { $_ })
    foreach ($vg in $vgs) { $safe = ($vg.DisplayName -replace '[^A-Za-z0-9 ._-]', '_').Trim(); Export-VmsViewGroup -ViewGroup $vg -Path (Join-Path $vd "$safe.json") -Force | Out-Null }
    "$($vgs.Count) view groups"
}
# The same columns as Export-VmsHardware, one row per enabled camera, but without the password. That command can only
# write a file with the passwords in it, so the rows are made here and the passwords are never read.
Step 'Hardware' 'hardware.csv' {
    $groups = @{}
    foreach ($g in @(Get-VmsDeviceGroup -Type Camera -Recurse | Where-Object { $_ })) {
        $groupPath = $g | Resolve-VmsDeviceGroupPath -NoTypePrefix
        foreach ($c in @($g | Get-VmsDeviceGroupMember -EnableFilter Enabled | Where-Object { $_ })) { $groups["$($c.Id)"] = @($groups["$($c.Id)"] | Where-Object { $_ }) + $groupPath }
    }
    $rows = @(foreach ($r in @(Get-VmsRecordingServer)) {
        $storages = @{}; foreach ($x in @(Get-VmsStorage -RecordingServer $r | Where-Object { $_ })) { $storages["$($x.Path)"] = $x.Name }
        foreach ($h in @($r | Get-VmsHardware -EnableFilter Enabled | Where-Object { $_ })) {
            $driver = $null; try { $driver = $h | Get-VmsHardwareDriver } catch { }
            foreach ($c in @($h | Get-VmsCamera -EnableFilter Enabled | Where-Object { $_ })) {
                $place = $null; if ($c.GisPoint -and $c.GisPoint -ne 'POINT EMPTY') { $place = $c.GisPoint | ConvertFrom-GisPoint }
                [pscustomobject][ordered]@{
                    DeviceType = 'Camera'; Name = $c.Name; Address = $h.Address; Channel = $c.Channel; UserName = $h.UserName
                    DriverNumber = $driver.Number; DriverGroup = $driver.GroupName; RecordingServer = $r.Name; Enabled = $c.Enabled
                    HardwareName = $h.Name; StorageName = $storages["$($c.RecordingStorage)"]; Coordinates = $place; DeviceGroups = $groups["$($c.Id)"] -join ';'
                }
            }
        }
    })
    $rows | Export-Csv -Path (Join-Path $dir 'hardware.csv') -NoTypeInformation -Encoding UTF8
    "$($rows.Count) rows (passwords left out)"
}
Step 'Storage' 'storage.csv' {
    $s = foreach ($r in @(Get-VmsRecordingServer)) { foreach ($x in @(Get-VmsStorage -RecordingServer $r)) {
        [pscustomobject][ordered]@{ 'Recording server' = $r.Name; Storage = $x.Name; Path = $x.DiskPath; 'Retain minutes' = $x.RetainMinutes; 'Max size MB' = $x.MaxSize; Default = $x.IsDefault } } }
    @($s) | Export-Csv -Path (Join-Path $dir 'storage.csv') -NoTypeInformation -Encoding UTF8; "$(@($s).Count) storages"
}
Step 'Camera report' 'camera-report.csv' {
    $c = @(Get-VmsCameraReport); $c | Select-Object -Property * -ExcludeProperty Password | Export-Csv -Path (Join-Path $dir 'camera-report.csv') -NoTypeInformation -Encoding UTF8; "$($c.Count) cameras"
}
Step 'Basic users' 'basic-users.csv' {
    $u = @(Get-VmsBasicUser | Where-Object { $_ } | Select-Object Name, Status, IsExternal, CreatedDate, LastModified)
    $u | Export-Csv -Path (Join-Path $dir 'basic-users.csv') -NoTypeInformation -Encoding UTF8; "$($u.Count) users"
}
$zipName = "xprotect-config-backup_$stamp.zip"
$zip = Join-Path $env:XPA_OUT_DIR $zipName
Compress-Archive -Path (Join-Path $dir '*') -DestinationPath $zip -Force
$keep = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'XProtect Assistant\Backups'
New-Item -ItemType Directory -Path $keep -Force | Out-Null
Copy-Item $zip (Join-Path $keep $zipName) -Force
Remove-Item $dir -Recurse -Force
Show-Table $done
"Backup saved to: $(Join-Path $keep $zipName) (also offered as a download below)."
'This is a record of the configuration and a starting point for rebuilding it with the Import- commands. It is not a full system backup: use the Management Server''s own configuration backup and a SQL backup for that.'
'Hardware passwords are not included, and were not read.'
