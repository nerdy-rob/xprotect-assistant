# The status strip and the dashboard, in one pass: counts, each camera with a problem, disks and open alarms.
$out = [ordered]@{ cameras = 0; cameras_ok = 0; cameras_enabled = $null; recording = 0; recorders = 0; recorders_up = 0; disk_pct = $null; disk_name = ''
    recording_off = $null; errors = @(); problems = @(); disks = @(); unchecked = @(); disks_unread = @(); alarms = $null }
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
        $out.recording += @($ds | Where-Object { "$($_.Recording)" -eq 'True' }).Count
        foreach ($d in $ds) {
            if ("$($d.Started)" -eq 'True' -and "$($d.Error)" -ne 'True') { $out.cameras_ok++; continue }
            $issue = if ("$($d.ErrorNoConnection)" -eq 'True') { 'No connection' } elseif ("$($d.ErrorNotLicensed)" -eq 'True') { 'Not licensed' }
                     elseif ("$($d.ErrorWritingGop)" -eq 'True') { 'Error writing video' } elseif ("$($d.ErrorOverflow)" -eq 'True') { 'Database overflow' }
                     elseif ("$($d.Started)" -ne 'True') { 'Not started' } else { 'Error' }
            $id = "$(Pick $d @('DeviceId', 'Id'))".ToLower()
            $name = if ($names[$id]) { $names[$id] } else { [string](Pick $d @('DeviceName', 'Name')) }
            $out.problems += [ordered]@{ id = $id; name = $name; recorder = [string]$r.Name; issue = $issue }
        }
    } catch { $out.errors += "$($r.Name): not reachable"; $out.unchecked += [string]$r.Name }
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
    } catch { $out.disks_unread += [string]$r.Name }
}
# The app reads at most 20,000 characters of output, so the lists are kept short
$out.problems = @($out.problems | Select-Object -First 60)
$out.disks = @($out.disks | Sort-Object -Property @{ Expression = { $_.pct }; Descending = $true } | Select-Object -First 40)
try {
    $open = (Get-OpenAlarms).Alarms
    $out.alarms = @($open | Group-Object -Property { "$(Pick $_ @('PriorityName', 'Priority'))" } | Sort-Object -Property Count -Descending |
        ForEach-Object { [ordered]@{ label = $(if ($_.Name) { $_.Name } else { '(no priority)' }); value = $_.Count } })
} catch { }
'XPA_GLANCE|' + (ConvertTo-Json -InputObject $out -Compress -Depth 5)
