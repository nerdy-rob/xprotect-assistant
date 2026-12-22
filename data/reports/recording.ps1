# Cameras that are not recording: recording switched off in the camera's settings, or online without recording now.
$map = Get-HardwareMap
$cams = @(Get-VmsCamera -EnableFilter Enabled | Where-Object { $_ })
$status = @{}; $unreachable = @()
foreach ($r in @($map.Values | ForEach-Object { $_.Recorder } | Sort-Object -Property Id -Unique)) {
    try { foreach ($d in @(Get-VmsDeviceStatus -RecordingServerId $r.Id -DeviceType Camera -ErrorAction Stop | Where-Object { $_ })) { $status["$(Pick $d @('DeviceId', 'Id'))".ToLower()] = $d } }
    catch { $unreachable += "$($r.Name): $($_.Exception.Message.Split([Environment]::NewLine)[0])" }
}
$rows = foreach ($c in $cams) {
    $hw = Get-HardwareOf $c $map
    if (-not $hw -or "$($hw.Hardware.Enabled)" -eq 'False') { continue }
    $d = $status["$($c.Id)".ToLower()]
    $online = $d -and "$($d.Started)" -eq 'True' -and "$($d.Error)" -ne 'True' -and "$($d.ErrorNoConnection)" -ne 'True'
    $state = if ("$($c.RecordingEnabled)" -eq 'False') { 'Recording switched off' }
             elseif (-not $d) { 'Status unknown' }
             elseif (-not $online) { 'Offline' }
             elseif ("$($d.Recording)" -eq 'True') { 'Recording' }
             else { 'Online, not recording now' }
    [pscustomobject][ordered]@{ Camera = $c.Name; 'Recording server' = $hw.Recorder.Name; State = $state; Hardware = $hw.Hardware.Name; Address = "$($hw.Hardware.Address)" }
}
$rows = @($rows)
if (-not $rows) { 'No enabled cameras found.'; return }
$n = { param($s) @($rows | Where-Object { $_.State -eq $s }).Count }
"Enabled cameras: $($rows.Count). Recording: $(& $n 'Recording'). Online, not recording now: $(& $n 'Online, not recording now'). Recording switched off: $(& $n 'Recording switched off'). Offline: $(& $n 'Offline')."
'Not recording now is normal for cameras that record on motion or on a schedule. Recording switched off means the camera never records.'
foreach ($u in $unreachable) { "Recording server not reachable, the state of its cameras is unknown: $u" }
Save-Csv $rows 'recording-status'
$order = 'Recording switched off', 'Online, not recording now', 'Offline', 'Status unknown'
$bad = @($rows | Where-Object { $_.State -ne 'Recording' } | Sort-Object -Property @{ Expression = { [array]::IndexOf($order, $_.State) } }, 'Recording server', Camera)
if ($bad) { ''; 'Cameras that are not recording'; Show-Table $bad -Csv 'not-recording' } else { ''; 'Every enabled camera is recording.' }
Save-Chart (New-CountChart 'Recording status' 'cameras' @($rows | ForEach-Object { $_.State })) '1-recording'
