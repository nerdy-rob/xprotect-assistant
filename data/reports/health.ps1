# Findings come from each recording server (Get-VmsDeviceStatus): it is what the recorder itself reports,
# matches the Management Client, and is fast. The camera report's State column is the Event Server's view
# and can go stale (seen on 2025 R2: 'Communication Stopped' while the recorder had every camera running),
# so it is only shown as a note when the two disagree.
$recs = @(Get-ScopeRecorders); if (-not $recs) { $recs = @(Get-VmsRecordingServer) }
$info = @{}
try {
    foreach ($c in @(Get-VmsCameraReport -RecordingServer $recs)) { $info["$($c.Id)".ToLower()] = $c }
} catch { "Note: the camera report could not be read ($($_.Exception.Message)); names and addresses may be missing." }

$rows = @(); $unreachable = @()
foreach ($r in $recs) {
    $ds = $null
    try { $ds = @(Get-VmsDeviceStatus -RecordingServerId $r.Id -DeviceType Camera -ErrorAction Stop | Where-Object { $_ }) }
    catch { $unreachable += "$($r.Name): $($_.Exception.Message.Split([Environment]::NewLine)[0])"; continue }
    foreach ($d in $ds) {
        $id = "$(Pick $d @('DeviceId', 'Id'))".ToLower()
        $c = $info[$id]
        $issues = @()
        if ("$($d.Started)" -ne 'True') { $issues += 'Not started' }
        if ("$($d.ErrorNoConnection)" -eq 'True') { $issues += 'No connection' }
        elseif ("$($d.Error)" -eq 'True') { $issues += 'Error' }
        if ("$($d.ErrorNotLicensed)" -eq 'True') { $issues += 'Not licensed' }
        if ("$($d.ErrorWritingGop)" -eq 'True') { $issues += 'Error writing video' }
        if ("$($d.ErrorOverflow)" -eq 'True') { $issues += 'Database overflow' }
        if ("$($d.DbRepairInProgress)" -eq 'True') { $issues += 'Database repair' }
        if ("$($d.DbMoveInProgress)" -eq 'True') { $issues += 'Database move' }
        $rows += [pscustomobject][ordered]@{
            Camera             = $(if ($c) { $c.Name } else { Pick $d @('DeviceName', 'Name') })
            'Recording server' = $r.Name
            Status             = $(if ($issues) { ($issues -join '; ') } else { 'OK' })
            'Recording now'    = $d.Recording
            'Motion now'       = $d.Motion
            'Event Server state' = $(if ($c) { $c.State } else { '' })
            Address            = $(if ($c) { $c.Address } else { '' })
        }
    }
}
$disabled = 0
try { $disabled = @(Get-VmsCamera -EnableFilter Disabled -ErrorAction Stop | Where-Object { $_ }).Count } catch { }
$bad = @($rows | Where-Object { $_.Status -ne 'OK' })
$rec = @($rows | Where-Object { "$($_.'Recording now')" -eq 'True' }).Count
"Cameras checked: $($rows.Count) on $($recs.Count - $unreachable.Count) of $($recs.Count) recording servers. With problems: $($bad.Count). Recording right now: $rec."
'Status is what each recording server reports. Cameras that record on motion only show as recording while there is motion.'
if ($disabled) { "Disabled cameras (not checked): $disabled" }
foreach ($u in $unreachable) { "Recording server not reachable, its cameras were not checked: $u" }
Save-Csv $rows 'camera-health-all'
if ($bad) {
    ''
    'Cameras with problems'
    Show-Table ($bad | Sort-Object -Property 'Recording server', Camera | Select-Object Camera, 'Recording server', Status, 'Recording now', Address) -Csv 'camera-health-problems'
} elseif ($rows) {
    ''
    'No problems found: every camera is started and without errors on its recording server.'
}
# Not started and no error at all: nothing is wrong with the camera, no rule asks for its video
$idle = @($bad | Where-Object { $_.Status -eq 'Not started' })
if ($idle) {
    ''
    "$($idle.Count) of these are not started but report no error. That usually means no rule is starting their video, not that the camera is faulty. Check in the Management Client, under Rules, that a rule such as 'Default Start Feed Rule' is on and covers them."
    try {
        $feed = @(Get-VmsRule -ErrorAction Stop | Where-Object { $_ -and "$(@($_.Properties | Where-Object { $_.Key -eq 'StartActions' })[0].Value)" -match 'StartFeed' })
        # XProtect has separate rules like this for sound and metadata. The devices are written as CameraGroup[id];Camera[id].
        $feed = @($feed | Where-Object { $d = "$(@($_.Properties | Where-Object { $_.Key -eq 'Start.StartFeed.DeviceIds' })[0].Value)"; -not $d -or $d -match 'Camera' -or $d -notmatch '(Microphone|Speaker|Metadata)' })
        $on = @($feed | Where-Object { "$($_.EnableProperty.Enabled)" -eq 'True' })
        if ($on) { "Rules that start video and are on: $(@($on | ForEach-Object { $_.DisplayName }) -join ', ')." }
        elseif ($feed) { "Every rule that starts video is off: $(@($feed | ForEach-Object { $_.DisplayName }) -join ', ')." }
        else { 'No rule that starts video was found.' }
    } catch { }
}
$disagree = @($rows | Where-Object { $_.Status -eq 'OK' -and $_.'Event Server state' -and $_.'Event Server state' -ne 'Responding' })
if ($disagree) {
    ''
    "Note: the Event Server shows $($disagree.Count) of these cameras as '$(@($disagree | ForEach-Object { $_.'Event Server state' } | Select-Object -Unique) -join "', '")', but their recording servers report them running normally. This usually means the Event Server has lost its status connection to that recording server; alarms and rules based on device status may be affected. Restarting the Event Server service, or checking the connection between it and the recording server, normally clears it."
    Show-Table ($disagree | Group-Object -Property 'Recording server', 'Event Server state' | ForEach-Object {
        [pscustomobject][ordered]@{ 'Recording server' = $_.Group[0].'Recording server'; 'Event Server state' = $_.Group[0].'Event Server state'; Cameras = $_.Count } })
}
Save-Chart (New-CountChart 'Camera status (from the recording servers)' 'cameras' @($rows | ForEach-Object { $_.Status -split '; ' })) '1-status'
if ($bad) {
    Save-Chart (New-CountChart 'Cameras with problems per recording server' 'cameras' @($bad | ForEach-Object { $_.'Recording server' })) '2-problems-per-recorder'
}
