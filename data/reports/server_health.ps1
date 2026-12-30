# The servers themselves: stopped Windows services, video lost on the way to disk, and storages that are not available.
# The recording servers tell about their storages over XProtect's own connection. The rest is read with WinRM.
$ErrorActionPreference = 'Stop'
$look = {
    $ErrorActionPreference = 'SilentlyContinue'
    foreach ($s in Get-Service) {
        if ($s.DisplayName -match '^(Milestone|XProtect|VideoOS)|VictoriaLogs|OpenTelemetry' -or $s.Name -match '^(Milestone|MSSQLSERVER$|MSSQL\$|W3SVC$|WAS$)') {
            [pscustomobject]@{ Kind = 'service'; Name = $s.DisplayName; State = "$($s.Status)"; Start = "$($s.StartType)" }
        }
    }
    $appcmd = "$env:windir\System32\inetsrv\appcmd.exe"
    if (Test-Path $appcmd) {
        foreach ($line in @(& $appcmd list apppool)) {
            if ("$line" -match '"(VideoOS [^"]+)".*state:(\w+)') { [pscustomobject]@{ Kind = 'pool'; Name = $Matches[1]; State = $Matches[2]; Start = '' } }
        }
    }
    # Asking for a whole set with * fails, so only the exact names the sets give are used.
    $want = 'Medias? lost|Medias? in queue|ArchiveAvailable|DatabaseAvailable|Event Queue Size|Alarm Queue Size'
    $paths = @((Get-Counter -ListSet 'VideoOS*').Paths | Where-Object { $_ -match $want })
    if ($paths) {
        $all = @(Get-Counter -Counter $paths -SampleInterval 2 -MaxSamples 5 | ForEach-Object { $_.CounterSamples })
        foreach ($g in $all | Group-Object -Property Path) {
            $m = $g.Group | Measure-Object -Property CookedValue -Minimum -Maximum -Average
            [pscustomobject]@{ Kind = 'counter'; Name = ($g.Name -split '\\')[-1]; State = "$($g.Group[0].InstanceName)"; Start = ''; Min = $m.Minimum; Max = $m.Maximum; Average = $m.Average }
        }
    }
    [pscustomobject]@{ Kind = 'done'; Name = "$($paths.Count)"; State = ''; Start = '' }
}
$problems = New-Object System.Collections.ArrayList
function Add-Problem([string]$server, [string]$what, [string]$detail) { $null = $problems.Add([pscustomobject][ordered]@{ Server = $server; Problem = $what; Detail = $detail }) }

# 1. Storages, over XProtect's own connection
$recs = @(Get-VmsRecordingServer | Where-Object { $_ })
$storages = 0; $silent = @()
foreach ($r in $recs) {
    try { $list = @(Get-RecorderStorages $r) } catch { $silent += "$($r.Name): $($_.Exception.Message.Split([Environment]::NewLine)[0])"; continue }
    foreach ($s in $list) {
        $storages++
        $name = "$($s.Name) ($($s.Path))"
        if ("$($s.Available)" -eq 'False') { Add-Problem $r.Name 'Storage not available' $name; continue }
        $free = [double]$s.FreeSpaceInBytes
        if ($free -lt 1GB) { Add-Problem $r.Name 'Disk full' "${name}: less than 1 GB free, so XProtect deletes the oldest recordings" }
        elseif ($free -lt 5GB) { Add-Problem $r.Name 'Disk nearly full' "${name}: $([math]::Round($free / 1GB, 1)) GB free. Below 5 GB XProtect archives or deletes the oldest recordings early" }
    }
}

# 2. Services and performance counters, on each computer
$services = @(); $figures = @(); $unread = @(); $noCounters = @(); $read = 0
$hosts = @(Get-XProtectHosts)
foreach ($h in $hosts) {
    try {
        $found = @(if (Test-IsLocal $h.Host) { & $look } else { Invoke-Command -ComputerName $h.Host -ScriptBlock $look -SessionOption (New-PSSessionOption -OpenTimeout 20000) -ErrorAction Stop })
    } catch { $unread += "$($h.Host) ($($h.Role)): $(Get-RemoteReadProblem $_ $h.Host)"; continue }
    $read++
    foreach ($f in $found) {
        switch ($f.Kind) {
            'service' {
                $services += [pscustomobject][ordered]@{ Server = $h.Host; Service = $f.Name; State = $f.State; 'Start type' = $f.Start }
                if ($f.State -ne 'Running' -and $f.Start -like 'Automatic*') { Add-Problem $h.Host 'Service not running' "$($f.Name): $($f.State)" }
            }
            'pool' {
                $services += [pscustomobject][ordered]@{ Server = $h.Host; Service = "$($f.Name) (IIS application pool)"; State = $f.State; 'Start type' = '' }
                if ($f.State -ne 'Started') { Add-Problem $h.Host 'IIS application pool not running' "$($f.Name): $($f.State)" }
            }
            'counter' {
                $figures += [pscustomobject][ordered]@{ Server = $h.Host; Figure = $f.Name; For = $f.State; Lowest = [math]::Round($f.Min, 2); Average = [math]::Round($f.Average, 2); Highest = [math]::Round($f.Max, 2) }
                if ($f.State -eq '_total') { continue }
                if ($f.Name -match 'lost' -and $f.Max -gt 0) { Add-Problem $h.Host 'Video is being lost' "$($f.State): up to $([math]::Round($f.Max, 1)) lost a second. The server cannot write as fast as the cameras send; check its disks and load" }
                if ($f.Name -match 'Available$' -and $f.Min -eq 0) { Add-Problem $h.Host 'Storage not available' $f.State }
            }
            'done' { if ($f.Name -eq '0' -and $h.IsRecorder) { $noCounters += $h.Host } }
        }
    }
}

"Computers checked: $read of $($hosts.Count). Storages checked: $storages. Problems: $($problems.Count)."
foreach ($s in $silent) { "Recording server did not answer, its storages are unknown: $s" }
foreach ($u in $unread) { "Services and lost video could not be read on $u" }
foreach ($n in $noCounters) { "No XProtect performance counters on $n, so lost video is not known there." }
if ($unread) { 'The other computers are read with Windows remote management (WinRM). It must be on there, and your Windows account must be an administrator on them.' }
''
if ($problems.Count) { 'Problems'; Show-Table $problems -Csv 'server-problems' }
elseif ($unread -or $silent -or $noCounters -or -not $storages) { 'No problems found in what could be read.' }
else { 'No problems found.' }
if ($figures) { 'Lost video and queues were measured for about 10 seconds, so a short disturbance at another time does not show.' }
if ($services) { ''; 'Services'; Show-Table ($services | Sort-Object -Property Server, Service) -Csv 'services' }
if ($figures) { 'The CSV server-figures has every figure that was measured.'; Save-Csv $figures 'server-figures' }
