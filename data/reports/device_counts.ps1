# How many devices of each kind every recording server has, and what state its cameras are in
$map = Get-HardwareMap
if (-not $map.Count) { 'No hardware found.'; return }
$kinds = [ordered]@{ Camera = 'Cameras'; Microphone = 'Microphones'; Speaker = 'Speakers'; Metadata = 'Metadata'; Input = 'Inputs'; Output = 'Outputs' }
$devices = @{}; $notes = @()
foreach ($k in $kinds.Keys) {
    try { $devices[$k] = @(& "Get-Vms$k" -EnableFilter All -ErrorAction Stop | Where-Object { $_ } | ForEach-Object { $hw = Get-HardwareOf $_ $map; if ($hw) { [pscustomobject]@{ D = $_; R = "$($hw.Recorder.Id)"; On = ($_.Enabled -and $hw.Hardware.Enabled) } } }) }
    catch { $devices[$k] = $null; $notes += "$($kinds[$k]) could not be read: $($_.Exception.Message)" }
}
$rows = foreach ($r in @($map.Values | ForEach-Object { $_.Recorder } | Sort-Object -Property Id -Unique | Sort-Object -Property Name)) {
    $id = "$($r.Id)"
    $hw = @($map.Values | Where-Object { "$($_.Recorder.Id)" -eq $id })
    $cams = @($devices['Camera'] | Where-Object { $_ -and $_.R -eq $id })
    $online = $null; $offline = $null; $rec = $null; $unlicensed = $null
    try {
        $ds = @(Get-VmsDeviceStatus -RecordingServerId $r.Id -DeviceType Camera -ErrorAction Stop | Where-Object { $_ })
        $online = @($ds | Where-Object { "$($_.Started)" -eq 'True' -and "$($_.Error)" -ne 'True' }).Count
        $unlicensed = @($ds | Where-Object { "$($_.ErrorNotLicensed)" -eq 'True' }).Count
        $offline = $ds.Count - $online
        $rec = @($ds | Where-Object { "$($_.Recording)" -eq 'True' }).Count
    } catch { $notes += "$($r.Name) is not reachable, so the state of its cameras is unknown." }
    $o = [ordered]@{
        'Recording server' = $r.Name; Hardware = $hw.Count; 'Hardware off' = @($hw | Where-Object { "$($_.Hardware.Enabled)" -eq 'False' }).Count
        Cameras = $cams.Count; 'Cameras off' = @($cams | Where-Object { -not $_.On }).Count
        Online = $online; Offline = $offline; 'Not licensed' = $unlicensed; 'Recording now' = $rec
        'Recording off' = @($cams | Where-Object { $_.On -and "$($_.D.RecordingEnabled)" -eq 'False' }).Count
    }
    foreach ($k in @($kinds.Keys | Where-Object { $_ -ne 'Camera' })) { $o[$kinds[$k]] = $(if ($null -eq $devices[$k]) { $null } else { @($devices[$k] | Where-Object { $_.R -eq $id }).Count }) }
    [pscustomobject]$o
}
$rows = @($rows)
$chart = @($rows | ForEach-Object { [ordered]@{ label = $_.'Recording server'; value = $_.Cameras; detail = "$($_.Hardware) hardware devices" } })
if ($rows.Count -gt 1) {
    $all = [ordered]@{ 'Recording server' = 'All' }
    foreach ($p in @($rows[0].PSObject.Properties.Name | Where-Object { $_ -ne 'Recording server' })) { $all[$p] = [int]($rows | Measure-Object -Property $p -Sum).Sum }
    $rows += [pscustomobject]$all
}
"Hardware devices: $($map.Count) on $($chart.Count) recording server(s). Off means switched off in XProtect."
Save-Csv $rows 'device-counts'
Show-Table ($rows | Select-Object 'Recording server', Hardware, 'Hardware off', Cameras, 'Cameras off', Online, Offline, 'Not licensed', 'Recording now', 'Recording off')
'Other devices'
Show-Table ($rows | Select-Object 'Recording server', Microphones, Speakers, Metadata, Inputs, Outputs)
$notes | ForEach-Object { "Note: $_" }
Save-Chart ([ordered]@{ kind = 'bar'; title = 'Cameras per recording server'; unit = 'cameras'; items = $chart; notes = @() }) '1-cameras'
