function Test-Port([string]$h, [int]$port) {
    if (-not $h -or -not $port) { return $null }
    $c = New-Object System.Net.Sockets.TcpClient
    try { $ok = $c.BeginConnect($h, $port, $null, $null).AsyncWaitHandle.WaitOne(2000); return ($ok -and $c.Connected) }
    catch { return $false } finally { $c.Close() }
}

$recs = @(Get-VmsRecordingServer)
if (-not $recs) { 'No recording servers found.'; return }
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
    } catch { }
    [pscustomobject][ordered]@{
        'Recording server'   = $r.Name
        Host                 = $r.HostName
        Status               = $status
        Cameras              = $cams
        'Responding'         = $ok
        'Recording now'      = $recording
        'With errors'        = $errors
        Failover             = $(if ($fo) { $fo } else { '(none set)' })
    }
}
$rows = @($rows)
$down = @($rows | Where-Object { $_.Status -ne 'Reachable' })
"Recording servers: $($rows.Count). Reachable: $($rows.Count - $down.Count)."
Show-Table $rows -Csv 'recording-servers'

# Failover recorders
$fr = @()
try {
    foreach ($g in @(Get-VmsFailoverGroup | Where-Object { $_ })) {
        foreach ($x in @(Get-VmsFailoverRecorder -FailoverGroup $g | Where-Object { $_ })) { $fr += [pscustomobject]@{ r = $x; role = "Group: $($g.Name)" } }
    }
    foreach ($x in @(Get-VmsFailoverRecorder -HotStandby | Where-Object { $_ })) { $fr += [pscustomobject]@{ r = $x; role = 'Hot standby' } }
    foreach ($x in @(Get-VmsFailoverRecorder -Unassigned | Where-Object { $_ })) { $fr += [pscustomobject]@{ r = $x; role = 'Not assigned' } }
} catch { "Note: failover recorders could not be read: $($_.Exception.Message)" }
if ($fr) {
    ''
    'Failover recording servers'
    Show-Table ($fr | ForEach-Object {
        $p = Test-Port $_.r.HostName ([int](Pick $_.r @('PortNumber')))
        [pscustomobject][ordered]@{ 'Failover server' = $_.r.Name; Host = $_.r.HostName; Role = $_.role; Enabled = $_.r.Enabled
            'Port open' = $(if ($null -eq $p) { 'not checked' } elseif ($p) { 'Yes' } else { 'No' }) }
    }) -Csv 'failover-recorders'
} else { ''; 'No failover recording servers are set up.' }

Save-Chart ([ordered]@{ kind = 'bar'; title = 'Cameras responding per recording server'; unit = 'cameras'
    items = @($rows | ForEach-Object { [ordered]@{ label = $_.'Recording server'; value = $_.Responding; detail = "$($_.Cameras) cameras, $($_.'With errors') with errors" } }); notes = @() }) '1-responding'
