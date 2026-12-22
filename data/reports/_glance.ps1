$out = [ordered]@{ cameras = 0; cameras_ok = 0; recording = 0; recorders = 0; recorders_up = 0; disk_pct = $null; disk_name = ''; recording_off = $null; errors = @() }
foreach ($r in @(Get-VmsRecordingServer)) {
    $out.recorders++
    try {
        $ds = @(Get-VmsDeviceStatus -RecordingServerId $r.Id -DeviceType Camera -ErrorAction Stop | Where-Object { $_ })
        $out.recorders_up++
        $out.cameras += $ds.Count
        $out.cameras_ok += @($ds | Where-Object { "$($_.Started)" -eq 'True' -and "$($_.Error)" -ne 'True' }).Count
        $out.recording += @($ds | Where-Object { "$($_.Recording)" -eq 'True' }).Count
    } catch { $out.errors += "$($r.Name): not reachable" }
    try {
        $h = [string]$r.HostName
        $disks = if (Test-IsLocal $h) { Get-CimInstance -ClassName Win32_LogicalDisk -Filter 'DriveType=3' }
                 else { Get-CimInstance -ClassName Win32_LogicalDisk -Filter 'DriveType=3' -ComputerName $h -OperationTimeoutSec 15 }
        foreach ($d in @($disks)) {
            if ($d.Size -gt 0) {
                $pct = [math]::Round(100 * ($d.Size - $d.FreeSpace) / $d.Size)
                if ($null -eq $out.disk_pct -or $pct -gt $out.disk_pct) { $out.disk_pct = $pct; $out.disk_name = "$($d.DeviceID) on $(($h -split '\.')[0])" }
            }
        }
    } catch { }
}
try { $out.recording_off = @(Get-VmsCamera -EnableFilter Enabled | Where-Object { $_ -and "$($_.RecordingEnabled)" -eq 'False' }).Count } catch { }
'XPA_GLANCE|' + (ConvertTo-Json -InputObject $out -Compress -Depth 3)
