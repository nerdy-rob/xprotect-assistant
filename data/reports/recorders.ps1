function Test-Port([string]$h, [int]$port) {
    if (-not $h -or -not $port) { return $null }
    $c = New-Object System.Net.Sockets.TcpClient
    try { $ok = $c.BeginConnect($h, $port, $null, $null).AsyncWaitHandle.WaitOne(2000); return ($ok -and $c.Connected) }
    catch { return $false } finally { $c.Close() }
}

$recs = @(Get-VmsRecordingServer)
if (-not $recs) { 'No recording servers found.'; return }
$packs = [ordered]@{}; $cover = @()
$rows = foreach ($r in $recs) {
    $cams = 0
    try { $cams = @($r | Get-VmsHardware | Get-VmsCamera).Count } catch { }
    $status = 'Reachable'; $ok = 0; $recording = 0; $errors = 0
    try {
        $ds = @(Get-VmsDeviceStatus -RecordingServerId $r.Id -DeviceType Camera -ErrorAction Stop)
        $ok = @($ds | Where-Object { "$($_.Started)" -eq 'True' -and "$($_.Error)" -ne 'True' }).Count
        $recording = @($ds | Where-Object { "$($_.Recording)" -eq 'True' }).Count
        $errors = @($ds | Where-Object { "$($_.Error)" -eq 'True' -or "$($_.ErrorNoConnection)" -eq 'True' }).Count
    } catch { $status = 'Not reachable: ' + $_.Exception.Message.Split([Environment]::NewLine)[0] }
    $fo = ''
    try {
        $f = @($r.RecordingServerFailoverFolder.RecordingServerFailovers)[0]
        if ($f) {
            $parts = @()
            foreach ($n in 'PrimaryFailoverGroup', 'SecondaryFailoverGroup', 'HotStandby') {
                $v = Pick $f @($n)
                if ($v -and "$v" -notmatch '^(\s*|00000000-0000-0000-0000-000000000000|FailoverGroup\[00000000.*)$') { $parts += "$($n -replace 'FailoverGroup','' -replace 'HotStandby','Hot standby'): $v" }
            }
            $fo = $parts -join '; '
        }
        if ($fo) { $cover += [pscustomobject]@{ Recorder = $r; Targets = @([regex]::Matches($fo, '[0-9a-fA-F]{8}(-[0-9a-fA-F]{4}){3}-[0-9a-fA-F]{12}') | ForEach-Object { $_.Value.ToLower() }) } }
    } catch { }
    # Every driver says which device pack it came from: "DevicePack: 14.1a, ...". The most common one is the installed
    # pack. A few others can be drivers added by hand; own (plugin) drivers say nothing.
    $pack = ''; $legacy = $false
    try {
        $drivers = @(Get-VmsHardwareDriver -RecordingServer $r -ErrorAction Stop)
        $pack = [string](@($drivers | ForEach-Object { if ("$($_.DriverVersion)" -match 'DevicePack:\s*([\w.]+)') { $Matches[1] } } | Group-Object | Sort-Object -Property Count -Descending)[0].Name)
        $legacy = [bool]@($drivers | Where-Object { "$($_.Name)" -like 'z(Legacy)*' })
    } catch { }
    $packs[$r.Name] = $pack
    [pscustomobject][ordered]@{
        'Recording server'   = $r.Name
        Host                 = $r.HostName
        Status               = $status
        Cameras              = $cams
        'Responding'         = $ok
        'Recording now'      = $recording
        'With errors'        = $errors
        'Device pack'        = $(if (-not $pack) { 'not known' } elseif ($legacy) { "$pack + legacy" } else { $pack })
        Failover             = $(if ($fo) { $fo } else { '(none set)' })
    }
}
$rows = @($rows)
$down = @($rows | Where-Object { $_.Status -ne 'Reachable' })
"Recording servers: $($rows.Count). Reachable: $($rows.Count - $down.Count)."
Show-Table $rows -Csv 'recording-servers'
if (@($packs.Values | Where-Object { $_ } | Sort-Object -Unique).Count -gt 1) {
    ''
    'The recording servers do not have the same device pack, so a camera can work on one and not on another. Install the same one on all of them.'
    'A server that was updated but not restarted since can still show its old one.'
}

# Failover recorders
$fr = @()
try {
    foreach ($g in @(Get-VmsFailoverGroup | Where-Object { $_ })) {
        foreach ($x in @(Get-VmsFailoverRecorder -FailoverGroup $g | Where-Object { $_ })) { $fr += [pscustomobject]@{ r = $x; role = "Group: $($g.Name)"; group = "$($g.Id)".ToLower() } }
    }
    foreach ($x in @(Get-VmsFailoverRecorder -HotStandby | Where-Object { $_ })) { $fr += [pscustomobject]@{ r = $x; role = 'Hot standby'; group = '' } }
    foreach ($x in @(Get-VmsFailoverRecorder -Unassigned | Where-Object { $_ })) { $fr += [pscustomobject]@{ r = $x; role = 'Not assigned'; group = '' } }
} catch { $foProblem = $true; "Note: failover recorders could not be read: $($_.Exception.Message)" }
foreach ($x in $fr) { $x | Add-Member open (Test-Port $x.r.HostName ([int](Pick $x.r @('PortNumber')))) }
if ($fr) {
    ''
    'Failover recording servers'
    Show-Table ($fr | ForEach-Object {
        $p = $_.open
        [pscustomobject][ordered]@{ 'Failover server' = $_.r.Name; Host = $_.r.HostName; Role = $_.role; Enabled = $_.r.Enabled
            'Port open' = $(if ($null -eq $p) { 'not checked' } elseif ($p) { 'Yes' } else { 'No' }) }
    }) -Csv 'failover-recorders'
} elseif (-not $foProblem) { ''; 'No failover recording servers are set up.' }

# Will it really take over? By default a recording server keeps running when a storage fails, and then nothing takes over.
if ($cover) {
    ''
    'Will failover take over?'
    Show-Table ($cover | ForEach-Object {
        $c = $_; $why = @(); $sure = $true
        $stops = "$(Pick $c.Recorder @('ShutdownOnStorageFailure'))"
        if ($stops -eq 'False') { $why += 'Not when a storage fails: the recording server keeps running without it' }
        elseif (-not $stops) { $sure = $false; $why += 'What happens when a storage fails is not known' }
        if ($foProblem) { $sure = $false; $why += 'The failover servers could not be read' }
        else {
            $mine = @($fr | Where-Object { $c.Targets -contains $_.group -or $c.Targets -contains "$($_.r.Id)".ToLower() })
            $on = @($mine | Where-Object { "$($_.r.Enabled)" -ne 'False' })
            if (-not $mine) { $why += 'Its failover group has no server' }
            elseif (-not $on) { $why += 'Its failover servers are all disabled' }
            elseif (-not @($on | Where-Object { $_.open -ne $false })) { $why += 'None of its failover servers answers from this computer' }
        }
        [pscustomobject][ordered]@{ 'Recording server' = $c.Recorder.Name; 'Will take over' = $(if (-not $why) { 'Yes' } elseif (-not $sure) { 'Not known' } elseif ($mine -and $on -and $why.Count -eq 1 -and $stops -eq 'False') { 'Only when the server stops' } else { 'No' }); Why = $why -join '; ' }
    }) -Csv 'failover-check'
    if (@($cover | Where-Object { "$(Pick $_.Recorder @('ShutdownOnStorageFailure'))" -eq 'False' })) {
        "To let failover start when a storage fails too, turn on 'Stop the recording server if a recording storage is unavailable' for that recording server in the Management Client."
    }
}

Save-Chart ([ordered]@{ kind = 'bar'; title = 'Cameras responding per recording server'; unit = 'cameras'
    items = @($rows | ForEach-Object { [ordered]@{ label = $_.'Recording server'; value = $_.Responding; detail = "$($_.Cameras) cameras, $($_.'With errors') with errors" } }); notes = @() }) '1-responding'
