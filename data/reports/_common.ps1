$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$WarningPreference = 'SilentlyContinue'   # MilestonePSTools warns per camera with no recordings; reports say it themselves

# First non-empty property out of a list of possible names (property names differ between versions)
function Pick($o, [string[]]$names) {
    if ($null -eq $o) { return $null }
    foreach ($n in $names) {
        $p = $o.PSObject.Properties[$n]
        if ($p -and $null -ne $p.Value -and "$($p.Value)" -ne '') { return $p.Value }
    }
    return $null
}

function Save-Chart($chart, [string]$name) {
    $json = ConvertTo-Json -InputObject $chart -Depth 6 -Compress
    [System.IO.File]::WriteAllText((Join-Path $env:XPA_OUT_DIR "$name.chart.json"), $json, (New-Object System.Text.UTF8Encoding($false)))
}

# Bar chart of how often each value occurs
function New-CountChart([string]$title, [string]$unit, $values, [int]$top = 25) {
    $groups = @($values | ForEach-Object { if ($null -eq $_ -or "$_" -eq '') { '(unknown)' } else { "$_" } } |
        Group-Object | Sort-Object -Property @{ Expression = 'Count'; Descending = $true }, Name)
    $items = @($groups | Select-Object -First $top | ForEach-Object { [ordered]@{ label = $_.Name; value = $_.Count } })
    $notes = @()
    if ($groups.Count -gt $top) { $notes += "Showing the top $top of $($groups.Count)." }
    [ordered]@{ kind = 'bar'; title = $title; unit = $unit; items = $items; notes = $notes }
}

function Test-IsLocal([string]$hostName) {
    if (-not $hostName) { return $true }
    $short = ($hostName -split '\.')[0]
    $names = @($env:COMPUTERNAME, 'localhost', '127.0.0.1')
    try { $names += [System.Net.Dns]::GetHostEntry('').HostName } catch { }
    return [bool]($names | Where-Object { $_ -and ($_ -ieq $hostName -or $_ -ieq $short) })
}

# Why Windows on another computer could not be read, in a short sentence. The numbers are WinRM's own error codes and
# the words Invoke-Command's names for them, because the messages are long and in the language of Windows.
function Get-RemoteReadProblem($problem, [string]$hostName) {
    switch -Regex ("$($problem.FullyQualifiedErrorId) $($problem.Exception.Message)") {
        '0x803380e4|TrustedHosts|ServerNotTrusted' { return "this PC does not trust $hostName for WinRM (TrustedHosts)" }
        '0x80070005|access is denied|AccessDenied' { return "your Windows login is not an administrator on $hostName" }
        '0x80338012|0x80338126|0x80338125|CannotConnect|NetworkPathNotFound|WinRMOperationTimeout' { return "$hostName does not answer on WinRM (port 5985)" }
        '0x80090311|0x8009030e|0x80090322' { return "Windows could not sign in to $hostName" }
    }
    $text = "$($problem.Exception.Message)" -replace '\s+', ' '
    if ($text.Length -gt 120) { $text = $text.Substring(0, 120).Trim() + '...' }
    return $text
}

# The recording and archive storages of a recording server with their used space, asked from the recording server itself.
# Works without access to Windows. Free space is what is left of the storage's maximum size, not of the disk (measured
# on a real system: used + free = MaxSize).
function Get-RecorderStorages($recorder) {
    $svc = $recorder | Get-RecorderStatusService2 -ErrorAction Stop
    $token = $recorder | Get-VmsToken -ErrorAction Stop
    return @(@($svc.GetRecordingStorageStatus($token)) + @($svc.GetArchiveStorageStatus($token)) | Where-Object { $_ })
}

# Inputs picked in the page arrive in $P (the app defines it before this block)
if (-not (Get-Variable -Name P -Scope Script -ErrorAction SilentlyContinue)) { $P = @{} }

# The computers XProtect runs on: the management server, the recording servers, and those of the registered services.
# One computer can be known by several names, so its addresses are compared too.
function Get-XProtectHosts {
    $list = @(); $seen = @{}
    $names = @()
    $server = ''; try { $server = [string](Get-VmsSite).FQID.ServerId.ServerHostname } catch { }
    if (-not $server) { try { $server = [string](Get-VmsManagementServer).Name } catch { } }
    $names += [pscustomobject]@{ Host = $server; Role = 'management server'; IsRecorder = $false }
    foreach ($r in @(Get-VmsRecordingServer | Where-Object { $_ })) { $names += [pscustomobject]@{ Host = "$($r.HostName)"; Role = "recording server $($r.Name)"; IsRecorder = $true } }
    try {
        foreach ($u in @(Get-RegisteredService | Where-Object { $_ } | ForEach-Object { $_.UriArray })) {
            $uri = "$u" -as [uri]
            if ($uri -and $uri.IsAbsoluteUri -and $uri.Host) { $names += [pscustomobject]@{ Host = $uri.Host; Role = 'registered service'; IsRecorder = $false } }
        }
    } catch { }
    foreach ($n in $names) {
        if (-not $n.Host) { continue }
        $keys = @($n.Host.ToLower())
        if ($n.Host -notmatch '^[\d.]+$') { $keys += ($n.Host -split '\.')[0].ToLower() }
        if (Test-IsLocal $n.Host) { $keys += 'this computer' }
        try { $keys += @([System.Net.Dns]::GetHostAddresses($n.Host) | ForEach-Object { "$_" }) } catch { }
        $known = @($keys | Where-Object { $seen.ContainsKey($_) } | ForEach-Object { $seen[$_] })[0]
        if ($known) { if ($n.IsRecorder) { $known.IsRecorder = $true } } else { $known = $n; $list += $n }
        foreach ($k in $keys) { $seen[$k] = $known }
    }
    return $list
}

# Recording servers to report on: the one picked in the page, or none (= all)
function Get-ScopeRecorders {
    if ($P.recorder) { return @(Get-VmsRecordingServer -Id $P.recorder) }
    return @()
}

function Get-ReportFolder {
    $dir = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'XProtect Assistant\Reports'
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    return $dir
}

# Prints a table. With -Csv, also saves every row as <name>.csv in $env:XPA_OUT_DIR, which the page
# offers as a download (the on-screen table may be cut at $max rows; the CSV never is).
function Show-Table($rows, [int]$max = 500, [string]$Csv) {
    $rows = @($rows)
    if ($Csv -and $rows.Count) { Save-Csv $rows $Csv }
    $rows | Select-Object -First $max | Format-Table -AutoSize | Out-String -Width 260
    if ($rows.Count -gt $max) { "(showing the first $max of $($rows.Count) rows; the CSV download has them all)" }
}

function Save-Csv($rows, [string]$name) {
    if (-not $env:XPA_OUT_DIR) { return }
    $path = Join-Path $env:XPA_OUT_DIR ("$name.csv")
    @($rows) | Export-Csv -Path $path -NoTypeInformation -Encoding UTF8
}

# ---- devices with their hardware and recording server

# {hardware id: hardware and its recording server} for every hardware device, disabled ones too, of the recording
# server picked in the page (or all of them)
function Get-HardwareMap {
    $map = @{}
    $rs = @(Get-ScopeRecorders); if (-not $rs) { $rs = @(Get-VmsRecordingServer) }
    foreach ($r in $rs) {
        foreach ($h in @($r | Get-VmsHardware -EnableFilter All | Where-Object { $_ })) {
            $map["$($h.Id)".ToLower()] = [pscustomobject]@{ Hardware = $h; Recorder = $r }
        }
    }
    return $map
}

# The entry of Get-HardwareMap a camera or other device belongs to (its ParentItemPath is "Hardware[id]"), or nothing
function Get-HardwareOf($device, $map) {
    if ("$($device.ParentItemPath)" -match '\[([0-9a-fA-F-]{36})\]') { return $map[$Matches[1].ToLower()] }
}

# Sorts "Camera 2" before "Camera 10"
function Get-NaturalKey([string]$name) {
    return [regex]::Replace($name.ToLowerInvariant(), '\d+', { param($m) $m.Value.PadLeft(12, '0') })
}

# ---- actions that show what they will do first
# The app runs such an action twice: with $P.preview to list the changes (nothing is changed), and after
# Approve & Execute with $P.plan, the fingerprint of the list that was shown. If the list would be different by then,
# the action stops instead of changing something nobody has seen.
function Get-PlanId([string[]]$lines) {
    $sha = [System.Security.Cryptography.SHA256]::Create()
    try { return [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes(($lines -join "`n")))).Replace('-', '').ToLower() }
    finally { $sha.Dispose() }
}

function Assert-Plan([string]$planId) {
    if ("$($P.plan)" -ne $planId) { throw 'Nothing was changed: XProtect has changed since the list was shown. Run the action again to see the new list.' }
}

# Cameras for a bulk action: the picked recording server, and names that contain the typed text
function Get-ActionCameras {
    $map = Get-HardwareMap
    $cams = @(Get-VmsCamera -EnableFilter Enabled | Where-Object { $_ -and (Get-HardwareOf $_ $map) })
    if ($P.filter) { $cams = @($cams | Where-Object { $_.Name.IndexOf($P.filter, [StringComparison]::OrdinalIgnoreCase) -ge 0 }) }
    return @($cams | Sort-Object -Property @{ Expression = { Get-NaturalKey $_.Name } })
}

# Alarms that are not closed (the newest 1000), and how they were found
function Get-OpenAlarms {
    $order = New-AlarmOrder -Order Descending -Target Timestamp

    # Ask the Event Server for alarms that are not closed (state 11). The condition's target name differs
    # between versions, so try the likely ones, then fall back to the latest 1000 alarms filtered here.
    $open = $null
    $how = ''
    foreach ($target in 'StateLevel', 'State') {
        foreach ($op in 'NotEquals', 'LessThan') {
            try {
                $cond = New-AlarmCondition -Operator $op -Target $target -Value 11
                $open = @(Get-AlarmLine -Conditions $cond -SortOrders $order -PageSize 1000 -SinglePage)
                $how = 'filtered on the Event Server'
                break
            } catch { }
        }
        if ($null -ne $open) { break }
    }
    if ($null -eq $open) {
        $open = @(Get-AlarmLine -SortOrders $order -PageSize 1000 -SinglePage)
        $how = 'from the latest 1000 alarms'
    }
    # Filter again here, in case the server-side condition meant something else
    $open = @($open | Where-Object {
        $lvl = Pick $_ @('StateLevel', 'State')
        $name = Pick $_ @('StateName')
        -not (("$lvl" -eq '11') -or ("$name" -eq 'Closed'))
    })
    return [pscustomobject]@{ Alarms = $open; How = $how }
}
