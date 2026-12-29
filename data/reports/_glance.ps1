# The status strip and the dashboard, in one pass: counts, each camera with a problem, each recording server, disks and open alarms.
$out = [ordered]@{ cameras = 0; cameras_ok = 0; cameras_enabled = $null; recording = 0; recorders = 0; recorders_up = 0; disk_pct = $null; disk_name = ''
    recording_off = $null; errors = @(); problems = @(); disks = @(); servers = @(); unchecked = @(); disks_unread = @(); disk_errors = @(); storages = @(); alarms = $null }
$names = @{}
try {
    $enabled = @(Get-VmsCamera -EnableFilter Enabled | Where-Object { $_ })
    foreach ($c in $enabled) { $names["$($c.Id)".ToLower()] = [string]$c.Name }
    $out.cameras_enabled = $enabled.Count
    $out.recording_off = @($enabled | Where-Object { "$($_.RecordingEnabled)" -eq 'False' }).Count
} catch { }
foreach ($r in @(Get-VmsRecordingServer)) {
    $out.recorders++
    try {
        $ds = @(Get-VmsDeviceStatus -RecordingServerId $r.Id -DeviceType Camera -ErrorAction Stop | Where-Object { $_ })
        $out.recorders_up++
        $out.cameras += $ds.Count
        $rec = @($ds | Where-Object { "$($_.Recording)" -eq 'True' }).Count; $okBefore = $out.cameras_ok
        $out.recording += $rec
        foreach ($d in $ds) {
            if ("$($d.Started)" -eq 'True' -and "$($d.Error)" -ne 'True') { $out.cameras_ok++; continue }
            $issue = if ("$($d.ErrorNoConnection)" -eq 'True') { 'No connection' } elseif ("$($d.ErrorNotLicensed)" -eq 'True') { 'Not licensed' }
                     elseif ("$($d.ErrorWritingGop)" -eq 'True') { 'Error writing video' } elseif ("$($d.ErrorOverflow)" -eq 'True') { 'Database overflow' }
                     elseif ("$($d.Started)" -ne 'True') { 'Not started' } else { 'Error' }
            $id = "$(Pick $d @('DeviceId', 'Id'))".ToLower()
            $name = if ($names[$id]) { $names[$id] } else { [string](Pick $d @('DeviceName', 'Name')) }
            $out.problems += [ordered]@{ id = $id; name = $name; recorder = [string]$r.Name; issue = $issue }
        }
        $out.servers += [ordered]@{ name = [string]$r.Name; up = $true; ok = $out.cameras_ok - $okBefore; total = $ds.Count; recording = $rec }
    } catch { $out.errors += "$($r.Name): not reachable"; $out.unchecked += [string]$r.Name
        $out.servers += [ordered]@{ name = [string]$r.Name; up = $false; ok = $null; total = $null; recording = $null } }
    try {
        $h = [string]$r.HostName
        $disks = if (Test-IsLocal $h) { Get-CimInstance -ClassName Win32_LogicalDisk -Filter 'DriveType=3' }
                 else { Get-CimInstance -ClassName Win32_LogicalDisk -Filter 'DriveType=3' -ComputerName $h -OperationTimeoutSec 15 }
        foreach ($d in @($disks)) {
            if ($d.Size -gt 0) {
                $pct = [math]::Round(100 * ($d.Size - $d.FreeSpace) / $d.Size)
                $out.disks += [ordered]@{ name = [string]$d.DeviceID; recorder = [string]$r.Name; pct = $pct }
                if ($null -eq $out.disk_pct -or $pct -gt $out.disk_pct) { $out.disk_pct = $pct; $out.disk_name = "$($d.DeviceID) on $(($h -split '\.')[0])" }
            }
        }
    } catch {
        $out.disks_unread += [string]$r.Name
        $out.disk_errors += [ordered]@{ recorder = [string]$r.Name; why = (Get-RemoteReadProblem $_ $h) }
    }
    # XProtect's own figure needs no access to Windows, but its free space is what is left of the storage's maximum
    # size, not of the disk. A storage that has run for a while is always nearly full, so this is never a warning.
    if ($out.unchecked -notcontains [string]$r.Name) {
        try {
            foreach ($s in Get-RecorderStorages $r) {
                $size = [double]$s.UsedSpaceInBytes + [double]$s.FreeSpaceInBytes
                $full = $null   # a real null: Windows PowerShell 5.1 writes an "if" without a result as {} in JSON
                if ($size -gt 0) { $full = [math]::Round(100 * [double]$s.UsedSpaceInBytes / $size) }
                $out.storages += [ordered]@{ recorder = [string]$r.Name; name = [string]$s.Name; available = "$($s.Available)" -eq 'True'
                    used_gb = [math]::Round([double]$s.UsedSpaceInBytes / 1GB, 1); size_gb = [math]::Round($size / 1GB, 1)
                    pct = $full }
            }
        } catch { }
    }
}
# The app reads at most 20,000 characters of output, so the lists are kept short
$out.problems = @($out.problems | Select-Object -First 50)
$out.disks = @($out.disks | Sort-Object -Property @{ Expression = { $_.pct }; Descending = $true } | Select-Object -First 40)
$out.storages = @($out.storages | Sort-Object -Property @{ Expression = { $_.available } }, @{ Expression = { $_.pct }; Descending = $true } | Select-Object -First 40)
$out.disk_errors = @($out.disk_errors | Select-Object -First 40)
# Servers that are down or have cameras with problems come first, so a long list never hides them
$out.servers = @($out.servers | Sort-Object -Property @{ Expression = { if (-not $_.up) { 0 } elseif ($_.ok -lt $_.total) { 1 } else { 2 } } }, @{ Expression = { $_.name } } | Select-Object -First 40)
try {
    $open = (Get-OpenAlarms).Alarms
    $out.alarms = @($open | Group-Object -Property { "$(Pick $_ @('PriorityName', 'Priority'))" } | Sort-Object -Property Count -Descending |
        ForEach-Object { [ordered]@{ label = $(if ($_.Name) { $_.Name } else { '(no priority)' }); value = $_.Count } })
} catch { }
'XPA_GLANCE|' + (ConvertTo-Json -InputObject $out -Compress -Depth 5)
