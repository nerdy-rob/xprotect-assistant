# Will each camera really record? Puts the camera's settings and the rules side by side. XProtect's own check of the
# rules does not look at the camera: a rule can wait for motion on a camera whose motion detection is off.
$allCameras = '0e1b0ad3-f67c-4d5f-b792-4bd6c3cf52f8'   # the built-in group of all cameras
$motionStarted = '6eb95dd6-7ccc-4bce-99f8-af0d0b582d77'
$map = Get-HardwareMap
$cams = @(foreach ($c in @(Get-VmsCamera -EnableFilter Enabled | Where-Object { $_ })) {
    $hw = Get-HardwareOf $c $map
    if ($hw -and "$($hw.Hardware.Enabled)" -ne 'False') { [pscustomobject]@{ Id = "$($c.Id)".ToLower(); Camera = $c; Recorder = $hw.Recorder.Name } }
})
if (-not $cams) { 'No enabled cameras found.'; return }

$groups = @{}
function Get-GroupCameras([string]$id) {
    if (-not $groups.ContainsKey($id)) {
        $groups[$id] = $null
        if (-not $script:groupList) { $script:groupList = @(Get-VmsDeviceGroup -Type Camera -Recurse | Where-Object { $_ }) }
        $g = @($script:groupList | Where-Object { "$($_.Id)" -eq $id })[0]
        if ($g) { $groups[$id] = @(@($g) + @($g | Get-VmsDeviceGroup -Type Camera -Recurse) | Where-Object { $_ } | Get-VmsDeviceGroupMember -EnableFilter Enabled | Where-Object { $_ } | ForEach-Object { "$($_.Id)".ToLower() }) }
    }
    return $groups[$id]
}
# The cameras a rule names, written as CameraGroup[id];Camera[id]. An empty id is the camera the event came from.
function Read-Devices([string]$text, [string]$sources) {
    $r = @{ All = $false; Ids = @{}; Unknown = $false }
    foreach ($m in [regex]::Matches($text, '(\w+)\[([0-9a-fA-F-]{36})\]')) {
        $kind = $m.Groups[1].Value; $id = $m.Groups[2].Value.ToLower()
        if ($id -eq $allCameras) { $r.All = $true }
        elseif ($id -eq '00000000-0000-0000-0000-000000000000') {
            if ($sources) { $s = Read-Devices $sources ''; if ($s.All) { $r.All = $true }; if ($s.Unknown) { $r.Unknown = $true }; foreach ($k in $s.Ids.Keys) { $r.Ids[$k] = 1 } } else { $r.Unknown = $true }
        }
        elseif ($kind -eq 'Camera') { $r.Ids[$id] = 1 }
        elseif ($kind -eq 'CameraGroup') { $members = Get-GroupCameras $id; if ($null -eq $members) { $r.Unknown = $true } else { foreach ($k in $members) { $r.Ids[$k] = 1 } } }
        elseif ($kind -notmatch '^(Microphone|Speaker|Metadata|Input|Output)') { $r.Unknown = $true }
    }
    if ($text -and $text -notmatch '\[[0-9a-fA-F-]{36}\]') { $r.Unknown = $true }
    return $r
}

try { $rules = @(Get-VmsRule -ErrorAction Stop | Where-Object { $_ }) } catch { "The rules could not be read, so this cannot be checked: $($_.Exception.Message)"; return }
$feed = @(); $record = @()
foreach ($rule in $rules) {
    $on = $true; try { $on = "$($rule.EnableProperty.Enabled)" -ne 'False' } catch { }
    if (-not $on) { continue }
    $p = @{}; foreach ($x in @($rule.Properties)) { if ($x) { $p["$($x.Key)"] = "$($x.Value)" } }
    foreach ($action in 'StartFeed', 'StartRecording') {
        if ($p.StartActions -notmatch "(^|[;,\s])$action([;,\s]|$)") { continue }
        $delay = 0; $null = [int]::TryParse($p["Start.$action.Delay"], [ref]$delay)
        $entry = [pscustomobject]@{
            Name = "$($rule.DisplayName)".Trim(); Devices = Read-Devices $p["Start.$action.DeviceIds"] $p.StartEventSources
            Motion = $p.StartRuleType -eq 'Event' -and $p.StartEventType -eq $motionStarted
            Before = [math]::Max(0, -$delay); Limited = @('WithinTimeProfile', 'OutsideTimeProfile', 'TimeOfDayBetween', 'DaysOfWeek' | Where-Object { $p[$_] -eq 'True' }).Count -gt 0
        }
        if ($action -eq 'StartFeed') { $feed += $entry } else { $record += $entry }
    }
}
function Select-Covering($list, [string]$id) { return @($list | Where-Object { $_.Devices.All -or $_.Devices.Ids.ContainsKey($id) }) }
$feedUnknown = @($feed | Where-Object { $_.Devices.Unknown }).Count -gt 0
$recordUnknown = @($record | Where-Object { $_.Devices.Unknown }).Count -gt 0

$rows = foreach ($c in $cams) {
    $result = 'Yes'; $why = @()
    $mine = @(Select-Covering $record $c.Id)
    $motion = ''
    if (@($mine | Where-Object { $_.Motion })) { try { $motion = "$(($c.Camera | Get-VmsCameraMotion -ErrorAction Stop).Enabled)" } catch { } }
    if ("$($c.Camera.RecordingEnabled)" -eq 'False') { $result = 'No'; $why += 'Recording is switched off in the camera settings' }
    if (-not @(Select-Covering $feed $c.Id)) {
        if ($feedUnknown) { if ($result -eq 'Yes') { $result = 'Not known' }; $why += 'A rule starts video on devices that could not be worked out' }
        else { $result = 'No'; $why += 'No rule that is on starts its video' }
    }
    if (-not $mine) {
        if ($recordUnknown) { if ($result -eq 'Yes') { $result = 'Not known' }; $why += 'A rule starts recording on devices that could not be worked out' }
        else { $result = 'No'; $why += 'No rule that is on starts its recording' }
    } elseif ($motion -eq 'False') {
        $other = @($mine | Where-Object { -not $_.Motion })
        if ($other) { $why += "The motion rule never starts, because motion detection is off. Recording depends on: $(@($other | ForEach-Object { $_.Name }) -join ', ')" ; if ($result -eq 'Yes') { $result = 'Partly' } }
        elseif ($recordUnknown) { if ($result -eq 'Yes') { $result = 'Not known' }; $why += 'The rule waits for motion, but motion detection is off. Another rule names devices that could not be worked out' }
        else { $result = 'No'; $why += 'The rule waits for motion, but motion detection is off on the camera' }
    } elseif (-not $motion -and @($mine | Where-Object { $_.Motion })) { if ($result -eq 'Yes') { $result = 'Not known' }; $why += 'Motion detection could not be read' }
    # A rule can ask for some seconds before the event; the camera must keep at least that much
    $before = [int](@($mine | ForEach-Object { $_.Before }) | Measure-Object -Maximum).Maximum
    if ($before -gt 0) {
        $on = "$(Pick $c.Camera @('PrebufferEnabled'))"; $keeps = Pick $c.Camera @('PrebufferSeconds')
        $short = if ($on -eq 'False') { "The rule asks for $before s before the event, but the camera's pre-buffer is off" }
                 elseif ($null -ne $keeps -and [int]$keeps -lt $before) { "The rule asks for $before s before the event, but the camera keeps only $keeps s" }
        if ($short) { $why += $short; if ($result -eq 'Yes') { $result = 'Partly' } }
    }
    if ($mine -and -not @($mine | Where-Object { -not $_.Limited })) { $why += 'Only at the times or days set in the rule' }
    [pscustomobject][ordered]@{ Camera = $c.Camera.Name; 'Recording server' = $c.Recorder; 'Will record' = $result; Why = $why -join '; '; Rules = @($mine | ForEach-Object { $_.Name }) -join ', ' }
}
$rows = @($rows)
$n = { param($s) @($rows | Where-Object { $_.'Will record' -eq $s }).Count }
"Enabled cameras: $($rows.Count). Set up to record: $(& $n 'Yes'). Partly: $(& $n 'Partly'). Will not record: $(& $n 'No'). Not known: $(& $n 'Not known')."
'This looks at the settings and rules, not at what is recording now (see Recording status) or whether the storage works (see Server health). Manual recording is not counted.'
Save-Csv $rows 'will-record'
$order = 'No', 'Partly', 'Not known', 'Yes'
$show = @($rows | Where-Object { $_.Why } | Sort-Object -Property @{ Expression = { [array]::IndexOf($order, $_.'Will record') } }, 'Recording server', Camera)
''
if ($show) { 'Cameras to look at'; Show-Table ($show | Select-Object Camera, 'Recording server', 'Will record', Why) } else { 'Every enabled camera is set up to record.' }
Save-Chart (New-CountChart 'Set up to record' 'cameras' @($rows | ForEach-Object { $_.'Will record' })) '1-will-record'
