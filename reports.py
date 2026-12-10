"""Quick reports: fixed, read-only PowerShell reports that run without the AI model.

Each report is picked either by its button in the page or by wording in the chat (see match_report).
They are faster than a model round trip and give the same answer every time. Every script is
read-only: it only uses Get-* commands and writes nothing to XProtect. Charts are written as
*.chart.json files into $env:XPA_OUT_DIR, which the app draws under the text output.

To add a report: write its script, add an entry to REPORTS, and add a matching rule in match_report.
"""
from __future__ import annotations

import re

# ---------------------------------------------------------------------------------------------
# Helpers shared by every report script
# ---------------------------------------------------------------------------------------------

COMMON_PS = r"""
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

# Inputs picked in the page arrive in $P (the app defines it before this block)
if (-not (Get-Variable -Name P -Scope Script -ErrorAction SilentlyContinue)) { $P = @{} }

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
"""

# ---------------------------------------------------------------------------------------------
# 1. Camera report
# ---------------------------------------------------------------------------------------------

CAMERA_REPORT_PS = r"""
$all = @(Get-VmsCameraReport)
if (-not $all) { 'No cameras were returned.'; return }

$csv = Join-Path (Get-ReportFolder) ('camera-report_{0:yyyy-MM-dd_HH-mm-ss}.csv' -f (Get-Date))
$all = @($all | Select-Object -Property * -ExcludeProperty Password)
$all | Export-Csv -Path $csv -NoTypeInformation -Encoding UTF8
Save-Csv $all 'camera-report-full'

# Summary columns: the first property name that exists in this MilestonePSTools version
$columns = [ordered]@{
    'Camera'           = @('Name')
    'Recording server' = @('RecorderName', 'RecordingServer', 'Recorder')
    'Model'            = @('Model', 'HardwareModel')
    'Address'          = @('Address', 'HardwareAddress', 'IPAddress')
    'State'            = @('State', 'Status')
    'Recording'        = @('IsRecording', 'Recording')
    'Resolution'       = @('CurrentRecordedResolution', 'ConfiguredRecordedResolution', 'CurrentLiveResolution', 'ConfiguredLiveResolution', 'Resolution')
    'FPS'              = @('CurrentRecordedFPS', 'ConfiguredRecordedFPS', 'CurrentLiveFPS', 'ConfiguredLiveFPS', 'FPS')
}
$present = [ordered]@{}
foreach ($k in $columns.Keys) {
    foreach ($n in $columns[$k]) { if ($all[0].PSObject.Properties[$n]) { $present[$k] = $n; break } }
}

"Cameras: $($all.Count)"
if ($present.Contains('Recording')) {
    $rec = @($all | Where-Object { "$($_.($present['Recording']))" -eq 'True' }).Count
    "Recording now: $rec"
}
$view = foreach ($r in $all) {
    $o = [ordered]@{}
    foreach ($k in $present.Keys) { $o[$k] = $r.($present[$k]) }
    [pscustomobject]$o
}
$sortBy = @('Recording server', 'Camera' | Where-Object { $present.Contains($_) })
Show-Table ($view | Sort-Object -Property $sortBy) -Csv 'camera-report-summary'
"Full report with all $(@($all[0].PSObject.Properties).Count) columns saved to: $csv (also below as a download)"

if ($present.Contains('Recording server')) {
    Save-Chart (New-CountChart 'Cameras per recording server' 'cameras' @($all | ForEach-Object { $_.($present['Recording server']) })) '1-cameras-per-recorder'
}
if ($present.Contains('State')) {
    Save-Chart (New-CountChart 'Cameras by state' 'cameras' @($all | ForEach-Object { $_.($present['State']) })) '2-camera-state'
}
"""

# ---------------------------------------------------------------------------------------------
# 2. Open alarms
# ---------------------------------------------------------------------------------------------

OPEN_ALARMS_PS = r"""
$stateNames = @{ 1 = 'New'; 4 = 'In progress'; 9 = 'On hold'; 11 = 'Closed' }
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

"Open alarms: $($open.Count) ($how)"
if ($open) {
    $view = foreach ($a in $open) {
        $t = Pick $a @('Timestamp', 'Time')
        if ($t -is [datetime]) { $t = $t.ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss') }
        $lvl = Pick $a @('StateLevel', 'State')
        [pscustomobject][ordered]@{
            Time     = $t
            Priority = Pick $a @('PriorityName', 'Priority')
            State    = $(if (Pick $a @('StateName')) { Pick $a @('StateName') } elseif ($null -ne $lvl -and $stateNames.ContainsKey([int]$lvl)) { $stateNames[[int]$lvl] } else { $lvl })
            Alarm    = Pick $a @('Name', 'Message', 'Description')
            Source   = Pick $a @('SourceName', 'Source')
            Assigned = Pick $a @('AssignedTo', 'Owner')
        }
    }
    Show-Table $view 200 -Csv 'open-alarms'
    Save-Chart (New-CountChart 'Open alarms by priority' 'alarms' @($view | ForEach-Object { $_.Priority })) '1-alarms-priority'
}

# Alarm counts in every state (the Event Server's estimate)
try {
    $stats = @(Get-AlarmStatistics)
    if ($stats) {
        $items = @($stats | ForEach-Object {
            $n = [int]$_.Number
            [ordered]@{ label = $(if ($stateNames.ContainsKey($n)) { $stateNames[$n] } else { "State $n" }); value = [int]$_.Value }
        })
        Save-Chart ([ordered]@{ kind = 'bar'; title = 'All alarms by state'; unit = 'alarms'; items = $items
            notes = @('From Get-AlarmStatistics: estimates that the Event Server updates periodically, so they can differ slightly from the list above.') }) '2-alarms-state'
    }
} catch { "Note: alarm statistics are not available: $($_.Exception.Message)" }
"""

# ---------------------------------------------------------------------------------------------
# 3. Recorders: storage profiles and disks
# ---------------------------------------------------------------------------------------------

STORAGE_PS = r"""
$UsedNames = 'UsedSpace', 'UsedSpaceInBytes', 'UsedSpaceBytes', 'UsedSpaceMB', 'UsedSpaceInMB', 'UsedSize', 'Used', 'UsedStorage'
$script:Diag = $null

function Get-Num($o, [string[]]$names) {
    foreach ($n in $names) {
        $p = $o.PSObject.Properties[$n]
        if ($p -and $null -ne $p.Value -and "$($p.Value)" -match '^\s*[\d.]+\s*$') { return @{ name = $p.Name; value = [double]$p.Value } }
    }
    return $null
}

# Used space in MB plus where it came from. Tries, in order: a used-space property on the storage, the
# storage information the Configuration API exposes (Read*/Get*StorageInformation, or a StorageInformation
# property), then the size of the storage folder measured on the recording server.
function Get-UsedMB($item, [double]$capMB, [string]$rsHost) {
    $sources = @(@{ obj = $item; via = '' })
    foreach ($m in @($item.PSObject.Methods | Where-Object { $_.Name -match '^(Read|Get)\w*StorageInformation$' })) {
        if (-not ($m.OverloadDefinitions -match '\(\)')) { continue }
        try { foreach ($r in @($item.($m.Name)())) { if ($r) { $sources += @{ obj = $r; via = "$($m.Name)()." } } } } catch { }
    }
    foreach ($p in @($item.PSObject.Properties | Where-Object { $_.Name -match 'StorageInformation' })) {
        try { foreach ($r in @($p.Value)) { if ($r) { $sources += @{ obj = $r; via = "$($p.Name)." } } } } catch { }
    }
    foreach ($s in $sources) {
        $hit = Get-Num $s.obj $UsedNames
        if (-not $hit) { continue }
        $v = $hit.value
        if ($hit.name -match 'Bytes') { return @{ mb = $v / 1MB; source = "$($s.via)$($hit.name) (bytes)" } }
        if ($hit.name -match 'MB$') { return @{ mb = $v; source = "$($s.via)$($hit.name) (MB)" } }
        # Unit not in the name: a used value far above the storage's maximum size can only be bytes.
        if ($capMB -gt 0 -and $v -gt $capMB * 1.5) { return @{ mb = $v / 1MB; source = "$($s.via)$($hit.name) (read as bytes)" } }
        return @{ mb = $v; source = "$($s.via)$($hit.name) (read as MB)" }
    }

    # Fallback: measure the folder on the recording server (needs remote PowerShell to that server).
    $path = $item.DiskPath
    if (-not $path) { $path = $item.Path }
    if ($path) {
        $measure = { param($p) if (Test-Path -LiteralPath $p) { [double](Get-ChildItem -LiteralPath $p -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum } }
        try {
            $bytes = if (Test-IsLocal $rsHost) { & $measure $path } else { Invoke-Command -ComputerName $rsHost -ScriptBlock $measure -ArgumentList $path -ErrorAction Stop }
            if ($null -ne $bytes) { return @{ mb = [double]$bytes / 1MB; source = "folder size of $path" } }
        } catch {
            if (-not $script:Diag) { $script:Diag = "Could not measure $path on ${rsHost}: $($_.Exception.Message)" }
        }
    }
    if (-not $script:Diag) {
        $names = @($item.PSObject.Properties.Name) + @($item.PSObject.Methods.Name) | Where-Object { $_ -match 'used|space|size|info|capacity' } | Sort-Object -Unique
        $script:Diag = "No used-space value found. Storage members with size or space in the name: $($names -join ', ')"
    }
    return @{ mb = $null; source = 'not available' }
}

function Get-CapMB($item) {
    $hit = Get-Num $item @('MaxSize', 'MaxSizeMB', 'MaxSizeInMB', 'Capacity')
    if ($hit) { return $hit.value }
    return $null
}

$diskMap = @{}
function Add-Drive($rs, $item) {
    $p = [string]$item.DiskPath
    if ($p -match '^([A-Za-z]:)') {
        $h = [string]$rs.HostName
        if (-not $diskMap.ContainsKey($h)) { $diskMap[$h] = @{ name = [string]$rs.Name; drives = @{} } }
        $diskMap[$h].drives[$Matches[1].ToUpper()] = $true
    }
}

function Add-Row($rows, $item, [string]$rsName, [string]$rsHost, [string]$kind) {
    $cap = Get-CapMB $item
    $used = Get-UsedMB $item ([double]$(if ($cap) { $cap } else { 0 })) $rsHost
    $days = $null
    $rm = Get-Num $item @('RetainMinutes')
    if ($rm) { $days = [math]::Round($rm.value / 1440, 1) }
    $detailParts = @($kind)
    if ($null -ne $days) { $detailParts += "keeps $days days" }
    if ($item.DiskPath) { $detailParts += [string]$item.DiskPath }
    $rows.Add([ordered]@{
        label  = [string]$item.Name
        group  = $rsName
        used   = if ($null -ne $used.mb) { [math]::Round($used.mb / 1024, 2) } else { $null }
        total  = if ($null -ne $cap) { [math]::Round($cap / 1024, 2) } else { $null }
        detail = ($detailParts -join ' | ')
        source = $used.source
    }) | Out-Null
}

$rows = New-Object System.Collections.ArrayList
foreach ($rs in @(Get-VmsRecordingServer)) {
    $storages = @()
    try { $storages = @($rs.StorageFolder.Storages) } catch { }
    if (-not $storages) { try { $storages = @(Get-VmsStorage -RecordingServer $rs) } catch { } }
    foreach ($st in $storages) {
        Add-Row $rows $st ([string]$rs.Name) ([string]$rs.HostName) $(if ($st.IsDefault) { 'Live (default)' } else { 'Live' })
        Add-Drive $rs $st
        $archives = @()
        try { $archives = @($st.ArchiveStorageFolder.ArchiveStorages) } catch { }
        if (-not $archives) { try { $archives = @($st | Get-VmsArchiveStorage) } catch { } }
        foreach ($ar in $archives) {
            if (-not $ar) { continue }
            Add-Row $rows $ar ([string]$rs.Name) ([string]$rs.HostName) "Archive of $($st.Name)"
            Add-Drive $rs $ar
        }
    }
}

$notes = @('Maximum size is the storage limit set in XProtect (MaxSize, read as MB), not the size of the disk.')
$sources = @($rows | ForEach-Object { $_.source } | Where-Object { $_ -ne 'not available' } | Sort-Object -Unique)
if ($sources) { $notes += "Used space from: $($sources -join '; '). Check one value against the Management Client the first time." }
if ($script:Diag) { $notes += $script:Diag }
Save-Chart ([ordered]@{ kind = 'capacity'; title = 'Storage used vs maximum size'; unit = 'GB'; items = @($rows); notes = $notes }) '1-storage'

# Disks holding the storage and archive folders, read from each recording server
$diskRows = New-Object System.Collections.ArrayList
$diskNotes = @('Whole drives on each recording server, including anything else stored on them.')
foreach ($h in $diskMap.Keys) {
    $entry = $diskMap[$h]
    try {
        $disks = if (Test-IsLocal $h) { Get-CimInstance -ClassName Win32_LogicalDisk -Filter 'DriveType=3' }
                 else { Get-CimInstance -ClassName Win32_LogicalDisk -Filter 'DriveType=3' -ComputerName $h -OperationTimeoutSec 20 }
        foreach ($d in @($disks)) {
            if (-not $entry.drives.ContainsKey(([string]$d.DeviceID).ToUpper()) -or -not $d.Size) { continue }
            $diskRows.Add([ordered]@{
                label  = ("$($d.DeviceID) $($d.VolumeName)").Trim()
                group  = $entry.name
                used   = [math]::Round(($d.Size - $d.FreeSpace) / 1GB, 1)
                total  = [math]::Round($d.Size / 1GB, 1)
                detail = ('{0:N0} GB free' -f ($d.FreeSpace / 1GB))
                source = 'Win32_LogicalDisk'
            }) | Out-Null
        }
    } catch { $diskNotes += "Could not read the disks on ${h}: $($_.Exception.Message)" }
}
if ($diskRows.Count) {
    Save-Chart ([ordered]@{ kind = 'capacity'; title = 'Recording server disks: used vs size'; unit = 'GB'; items = @($diskRows); notes = $diskNotes }) '2-disks'
}

# Text version, for the chat history and for copying
'Storage profiles'
Show-Table ($rows | ForEach-Object {
    $pct = if ($null -ne $_.used -and $_.total) { '{0:N0}%' -f (100 * $_.used / $_.total) } else { '-' }
    [pscustomobject][ordered]@{ 'Recording server' = $_.group; Storage = $_.label; Type = ($_.detail -split ' \| ')[0]
        'Used GB' = $_.used; 'Max GB' = $_.total; Used = $pct }
}) -Csv 'storage-profiles'
if ($diskRows.Count) {
    'Disks'
    Show-Table ($diskRows | ForEach-Object {
        [pscustomobject][ordered]@{ 'Recording server' = $_.group; Drive = $_.label; 'Used GB' = $_.used; 'Size GB' = $_.total
            Used = ('{0:N0}%' -f (100 * $_.used / $_.total)); Free = $_.detail }
    }) -Csv 'recorder-disks'
}
($notes + $diskNotes) | ForEach-Object { "Note: $_" }
"""

# ---------------------------------------------------------------------------------------------
# 4. Cameras by resolution and frame rate
# ---------------------------------------------------------------------------------------------

STREAMS_PS = r"""
function Norm([string]$v) {
    if (-not $v) { return $null }
    $v = $v.Trim()
    $d = 0.0
    if ([double]::TryParse($v, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$d)) {
        return ([math]::Round($d, 2)).ToString([Globalization.CultureInfo]::InvariantCulture)
    }
    return $v
}
function First($o, [string[]]$names) {
    # The report says "Unavailable" when the server is not getting video right now
    foreach ($n in $names) { $v = Pick $o @($n); if ($v -and "$v".Trim() -and "$v".Trim() -ne 'Unavailable') { return "$v".Trim() } }
    return $null
}

# Main source: Get-VmsCameraReport. "Current" values are what the recording server is actually receiving
# (every driver reports them); "Configured" values are only filled in by drivers that expose the setting.
$report = @()
try { $report = @(Get-VmsCameraReport) } catch { "Note: Get-VmsCameraReport failed ($($_.Exception.Message)); reading stream settings instead." }

$rows = @()
if ($report) {
    $rows = foreach ($r in $report) {
        $source = 'recorded'
        $res = First $r @('CurrentRecordedResolution', 'ConfiguredRecordedResolution')
        $fps = First $r @('CurrentRecordedFPS', 'ConfiguredRecordedFPS')
        $codec = First $r @('CurrentRecordedCodec', 'ConfiguredRecordedCodec')
        if (-not ($res -or $fps -or $codec)) {
            $source = 'live'
            $res = First $r @('CurrentLiveResolution', 'ConfiguredLiveResolution')
            $fps = First $r @('CurrentLiveFPS', 'ConfiguredLiveFPS')
            $codec = First $r @('CurrentLiveCodec', 'ConfiguredLiveCodec')
        }
        $cfg = First $r @('ConfiguredRecordedResolution', 'ConfiguredLiveResolution')
        [pscustomobject][ordered]@{
            Camera       = First $r @('Name')
            Stream       = $source
            Resolution   = $res
            FPS          = Norm $fps
            Codec        = $codec
            'Set to'     = $(if ($cfg -and $cfg -ne $res) { $cfg } else { '' })
        }
    }
    "Cameras: $(@($rows).Count). Values are what each camera is actually sending (recorded stream, or live if not recording). 'Set to' shows the configured resolution where it differs."
}
else {
    $cams = @(Get-VmsCamera)
    if (-not $cams) { 'No enabled cameras found.'; return }
    function Find-Key($keys, [string]$exact, [string]$loose, [string]$skip = '^$') {
        $k = @($keys | Where-Object { $_ -match $exact }) + @($keys | Where-Object { $_ -match $loose -and $_ -notmatch $skip })
        return ($k | Select-Object -First 1)
    }
    $rows = foreach ($cam in $cams) {
        $streams = @()
        try { $streams = @(Get-VmsCameraStream -Camera $cam -Enabled) } catch { }
        $st = $streams | Where-Object { $_.Recorded } | Select-Object -First 1
        $use = 'recorded'
        if (-not $st) { $st = $streams | Where-Object { $_.LiveDefault } | Select-Object -First 1; $use = 'live' }
        $res = $null; $fps = $null; $codec = $null
        if ($st -and $st.Settings) {
            $keys = @($st.Settings.Keys)
            $rk = Find-Key $keys '^resolution$' 'resolution'
            $fk = Find-Key $keys '^(fps|framerate|frame ?rate)$' 'fps|frame ?rate' 'mode|keyframe|between|interval'
            $ck = Find-Key $keys '^codec$' 'codec|encoding'
            if ($rk) { $res = [string]$st.Settings[$rk] }
            if ($fk) { $fps = Norm ([string]$st.Settings[$fk]) }
            if ($ck) { $codec = [string]$st.Settings[$ck] }
        }
        [pscustomobject][ordered]@{ Camera = $cam.Name; Stream = $use; Resolution = $res; FPS = $fps; Codec = $codec }
    }
    "Cameras: $(@($rows).Count). Values are the configured stream settings (FPS and codec only where the driver exposes them)."
}

'Breakdown'
Show-Table (@($rows) | Group-Object -Property Resolution, FPS | Sort-Object -Property Count -Descending | ForEach-Object {
    [pscustomobject][ordered]@{ Resolution = $_.Group[0].Resolution; FPS = $_.Group[0].FPS; Cameras = $_.Count }
}) -Csv 'resolution-fps-summary'
'Cameras'
Show-Table (@($rows) | Sort-Object -Property Resolution, FPS, Camera) -Csv 'cameras-resolution-fps'

Save-Chart (New-CountChart 'Cameras by resolution' 'cameras' @($rows | ForEach-Object { $_.Resolution })) '1-resolution'
Save-Chart (New-CountChart 'Cameras by frame rate (FPS)' 'cameras' @($rows | ForEach-Object { $_.FPS })) '2-fps'
if (@($rows | Where-Object { $_.Codec })) {
    Save-Chart (New-CountChart 'Cameras by codec' 'cameras' @($rows | ForEach-Object { $_.Codec })) '3-codec'
}
"""

# ---------------------------------------------------------------------------------------------
# 5. Cameras by brand and model
# ---------------------------------------------------------------------------------------------

MODELS_PS = r"""
$hw = @(Get-VmsHardware)
if (-not $hw) { 'No enabled hardware found.'; return }

$rows = foreach ($h in $hw) {
    $brand = $null
    try { $brand = (Get-VmsHardwareDriver -Hardware $h | Select-Object -First 1).GroupName } catch { }
    $model = Pick $h @('Model')
    if (-not $brand -and $model) { $brand = ($model -split '\s+')[0] }
    $camCount = 0
    try { $camCount = @($h | Get-VmsCamera).Count } catch { }
    [pscustomobject][ordered]@{ Hardware = $h.Name; Brand = $brand; Model = $model; Cameras = $camCount; Address = [string]$h.Address }
}
$rows = @($rows)

"Hardware devices: $($rows.Count), cameras on them: $(($rows | Measure-Object -Property Cameras -Sum).Sum). Brand is the driver group (for example Axis, Bosch)."
'By brand'
Show-Table ($rows | Group-Object -Property Brand | ForEach-Object {
    [pscustomobject][ordered]@{ Brand = $(if ($_.Name) { $_.Name } else { '(unknown)' }); Devices = $_.Count
        Cameras = ($_.Group | Measure-Object -Property Cameras -Sum).Sum }
} | Sort-Object -Property Cameras -Descending) -Csv 'brands'
'By model'
Show-Table ($rows | Group-Object -Property Brand, Model | ForEach-Object {
    [pscustomobject][ordered]@{ Brand = $_.Group[0].Brand; Model = $_.Group[0].Model; Devices = $_.Count
        Cameras = ($_.Group | Measure-Object -Property Cameras -Sum).Sum }
} | Sort-Object -Property Cameras -Descending) -Csv 'models'
Save-Csv ($rows | Sort-Object -Property Brand, Model, Hardware) 'hardware-list'

$byBrand = @($rows | Group-Object -Property Brand | ForEach-Object {
    [ordered]@{ label = $(if ($_.Name) { $_.Name } else { '(unknown)' }); value = [int]($_.Group | Measure-Object -Property Cameras -Sum).Sum }
} | Sort-Object -Property @{ Expression = { $_.value }; Descending = $true })
Save-Chart ([ordered]@{ kind = 'bar'; title = 'Cameras by brand'; unit = 'cameras'; items = $byBrand; notes = @() }) '1-brand'
Save-Chart (New-CountChart 'Hardware devices by model' 'devices' @($rows | ForEach-Object { if ($_.Model) { "$($_.Brand) $($_.Model)".Trim() } })) '2-model'
"""

# ---------------------------------------------------------------------------------------------
# 6. Camera health: offline, errors, no video
# ---------------------------------------------------------------------------------------------

HEALTH_PS = r"""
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
"""

# ---------------------------------------------------------------------------------------------
# 7. Recording servers and failover
# ---------------------------------------------------------------------------------------------

RECORDERS_PS = r"""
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
"""

# ---------------------------------------------------------------------------------------------
# 8. Retention check: oldest recording against the retention target
# ---------------------------------------------------------------------------------------------

RETENTION_PS = r"""
$rs = @(Get-ScopeRecorders)
$all = @(if ($rs) { Get-VmsCameraReport -RecordingServer $rs -IncludeRetentionInfo } else { Get-VmsCameraReport -IncludeRetentionInfo })
if (-not $all) { 'No cameras were returned.'; return }
# MediaDatabaseBegin is in UTC (checked on XProtect 2025 R2), so compare it with UTC now
$nowUtc = (Get-Date).ToUniversalTime()
$rows = foreach ($c in $all) {
    $target = 0.0; [double]::TryParse("$($c.ExpectedRetentionDays)", [ref]$target) | Out-Null
    $begin = $c.MediaDatabaseBegin
    if (-not ($begin -is [datetime])) { $d = [datetime]::MinValue; if ([datetime]::TryParse("$begin", [ref]$d)) { $begin = $d } else { $begin = $null } }
    if ($begin) { $begin = [datetime]::SpecifyKind($begin, [DateTimeKind]::Utc) }
    $days = if ($begin) { [math]::Round([math]::Max([double]0, ($nowUtc - $begin).TotalDays), 2) } else { $null }
    $used = 0.0; [double]::TryParse("$($c.UsedSpaceInGB)", [ref]$used) | Out-Null
    $status = if ($null -eq $days) { 'No recordings' } elseif ($target -le 0) { 'No target' } elseif ($days -ge $target * 0.98) { 'Meets target' } else { 'Short of target' }
    [pscustomobject][ordered]@{
        Camera             = $c.Name
        'Recording server' = $c.RecorderName
        Storage            = $c.RecordingStorageName
        'Target days'      = $target
        'Oldest recording' = $(if ($begin) { $begin.ToLocalTime().ToString('yyyy-MM-dd HH:mm') } else { '' })
        'Days kept'        = $days
        'Used GB'          = [math]::Round($used, 2)
        Status             = $status
    }
}
$rows = @($rows)
$short = @($rows | Where-Object { $_.Status -eq 'Short of target' })
$none = @($rows | Where-Object { $_.Status -eq 'No recordings' })
"Cameras: $($rows.Count). Meeting the retention target: $(@($rows | Where-Object { $_.Status -eq 'Meets target' }).Count). Short: $($short.Count). No recordings: $($none.Count)."
'A camera added (or a database cleared) less than its target ago will show as short until enough time has passed.'
Save-Csv $rows 'retention-check'
if ($short -or $none) {
    ''
    'Cameras short of their target or with no recordings'
    Show-Table (@($short) + @($none) | Sort-Object -Property 'Days kept', Camera)
}
''
'By storage'
Show-Table ($rows | Group-Object -Property 'Recording server', Storage | ForEach-Object {
    $g = $_.Group
    [pscustomobject][ordered]@{ 'Recording server' = $g[0].'Recording server'; Storage = $g[0].Storage; 'Target days' = $g[0].'Target days'
        Cameras = $g.Count; 'Shortest days kept' = ($g | Where-Object { $null -ne $_.'Days kept' } | Measure-Object -Property 'Days kept' -Minimum).Minimum
        'Used GB' = [math]::Round(($g | Measure-Object -Property 'Used GB' -Sum).Sum, 1) }
}) -Csv 'retention-by-storage'

Save-Chart (New-CountChart 'Retention status' 'cameras' @($rows | ForEach-Object { $_.Status })) '1-status'
$top = @($rows | Where-Object { $_.'Used GB' -gt 0 } | Sort-Object -Property 'Used GB' -Descending | Select-Object -First 15)
if ($top) {
    Save-Chart ([ordered]@{ kind = 'bar'; title = 'Space used by camera (top 15)'; unit = 'GB'
        items = @($top | ForEach-Object { [ordered]@{ label = $_.Camera; value = $_.'Used GB'; detail = "$($_.'Days kept') of $($_.'Target days') days" } }); notes = @() }) '2-space'
}
"""

# ---------------------------------------------------------------------------------------------
# 9. Recent log entries
# ---------------------------------------------------------------------------------------------

LOG_PS = r"""
$hours = [int]$P.hours; if ($hours -le 0) { $hours = 24 }
$type = if ($P.logtype) { $P.logtype } else { 'System' }
$start = (Get-Date).AddHours(-$hours)
$logs = @()
try { $logs = @(Get-VmsLog -LogType $type -StartTime $start -EndTime (Get-Date) -ErrorAction Stop | Where-Object { $_ }) }
catch { "Could not read the $type log: $($_.Exception.Message)"; return }
"$type log, last $hours hours: $($logs.Count) entries."
if (-not $logs) { return }
$rows = foreach ($l in $logs) {
    [pscustomobject][ordered]@{
        Time     = Pick $l @('Local time', 'Time', 'Timestamp')
        Level    = Pick $l @('Log level', 'Level', 'Severity')
        Category = Pick $l @('Category')
        Source   = Pick $l @('Source name', 'Source')
        User     = Pick $l @('User')
        Message  = Pick $l @('Message text', 'Message')
    }
}
$rows = @($rows)
$problems = @($rows | Where-Object { "$($_.Level)" -match 'Error|Warn|Critical|Fatal' -or "$($_.Message)" -match 'fail|error|denied|lost|stopp' })
if ($type -eq 'System' -and $problems) {
    ''
    "Errors and warnings ($($problems.Count))"
    Show-Table ($problems | Select-Object -First 100)
}
''
'Newest entries'
Show-Table ($rows | Select-Object -First 200) -Csv ("log-{0}-last-{1}h" -f $type.ToLower(), $hours)
Save-Chart (New-CountChart "$type log by category" 'entries' @($rows | ForEach-Object { $_.Category })) '1-category'
if ($type -eq 'System') { Save-Chart (New-CountChart 'System log by level' 'entries' @($rows | ForEach-Object { $_.Level })) '2-level' }
else { Save-Chart (New-CountChart "$type log by user" 'entries' @($rows | ForEach-Object { $_.User }) 15) '2-user' }
Save-Chart (New-CountChart "$type log by source" 'entries' @($rows | ForEach-Object { $_.Source }) 15) '3-source'
"""

# ---------------------------------------------------------------------------------------------
# 10. Licences
# ---------------------------------------------------------------------------------------------

LICENCE_PS = r"""
$info = $null; try { $info = Get-VmsLicenseInfo } catch { }
$sys = $null; try { $sys = Get-VmsSystemLicense } catch { }
if ($info) {
    "Product: $(Pick $info @('DisplayName', 'Name'))"
    "Software licence code: $(Pick $info @('Slc'))   Care level: $(Pick $info @('CareLevel'))"
}
if ($sys) {
    $exp = Pick $sys @('Expire')
    if ($exp -is [datetime]) {
        if ($exp.Year -ge 9000) { 'Licence expiry: none (perpetual)' }
        else { "Licence expiry: $($exp.ToString('yyyy-MM-dd')) ($([int]($exp - (Get-Date)).TotalDays) days from now)" }
    }
    try {
        $dates = $sys.ExpirationDateTimes
        if ($dates -and $dates.Count) {
            ''
            'Expiry dates'
            Show-Table ($dates.GetEnumerator() | ForEach-Object {
                $d = $_.Value
                [pscustomobject][ordered]@{ Item = "$($_.Key)"; Expires = $(if ($d -is [datetime]) { $d.ToString('yyyy-MM-dd') } else { "$d" })
                    'Days left' = $(if ($d -is [datetime] -and $d.Year -lt 9000) { [int]($d - (Get-Date)).TotalDays } else { '' }) }
            })
        }
    } catch { }
}

$ov = @(); try { $ov = @(Get-VmsLicenseOverview | Where-Object { $_ }) } catch { "Note: licence overview not available: $($_.Exception.Message)" }
$items = @()
$view = foreach ($o in $ov) {
    $type = Pick $o @('LicenseType', 'DisplayName')
    $act = "$(Pick $o @('Activated'))"
    $used = $null; $total = $null
    if ($act -match '^\s*(\d+)\s+out\s+of\s+(\d+)') { $used = [double]$Matches[1]; $total = [double]$Matches[2] }
    elseif ($act -match '^\s*(\d+)\s*$') { $used = [double]$Matches[1] }
    if ($null -ne $used) { $items += [ordered]@{ label = "$type"; used = $used; total = $total } }
    [pscustomobject][ordered]@{ 'Licence type' = $type; Activated = $act }
}
if ($view) { ''; 'Licences in use (all sites)'; Show-Table $view -Csv 'licence-overview' }

$det = @(); try { $det = @(Get-VmsLicenseDetails | Where-Object { $_ }) } catch { }
if ($det) {
    $dv = foreach ($d in $det) {
        [pscustomobject][ordered]@{
            'Licence type'              = Pick $d @('LicenseType', 'DisplayName')
            Activated                   = Pick $d @('Activated')
            'Changes without activation' = Pick $d @('ChangesWithoutActivation')
            'In grace'                  = Pick $d @('InGrace')
            'Grace expired'             = Pick $d @('GraceExpired')
            'Not licensed'              = Pick $d @('NotLicensed')
            'First grace expiry'        = Pick $d @('FirstGraceExpirationDate')
        }
    }
    ''
    'Licence details (this site)'
    Show-Table $dv -Csv 'licence-details'
    $warn = @($dv | Where-Object { [int]("0" + "$($_.'In grace')" -replace '\D','') -gt 0 -or [int]("0" + "$($_.'Grace expired')" -replace '\D','') -gt 0 -or [int]("0" + "$($_.'Not licensed')" -replace '\D','') -gt 0 })
    if ($warn) { "Attention: $(($warn | ForEach-Object { $_.'Licence type' }) -join ', ') have devices in grace, past grace or not licensed." }
    else { 'No devices are in grace or unlicensed.' }
}
if ($items) {
    Save-Chart ([ordered]@{ kind = 'capacity'; title = 'Licences activated vs available'; unit = 'licences'; items = @($items)
        notes = @('Bars turn amber above 75% and red above 90% of the licences you own.') }) '1-licences'
}
"""

# ---------------------------------------------------------------------------------------------
# 11. Roles and members (who has access)
# ---------------------------------------------------------------------------------------------

ACCESS_PS = r"""
$roles = @(Get-VmsRole | Where-Object { $_ })
if (-not $roles) { 'No roles found.'; return }
$memberRows = @()
$roleRows = foreach ($r in $roles) {
    $m = @()
    try { $m = @(Get-VmsRoleMember -Role $r | Where-Object { $_ }) } catch { }
    foreach ($x in $m) {
        $dom = Pick $x @('Domain'); $acc = Pick $x @('AccountName', 'DisplayName', 'Name')
        $memberRows += [pscustomobject][ordered]@{
            Role = $r.Name; 'Role type' = $r.RoleType
            Member = $(if ($dom) { "$dom\$acc" } else { "$acc" })
            'Member type' = Pick $x @('IdentityType', 'MemberType')
            Sid = Pick $x @('Sid')
        }
    }
    [pscustomobject][ordered]@{
        Role = $r.Name
        Type = $(if ("$($r.RoleType)" -match 'Adm') { 'Administrators' } else { "$($r.RoleType)" })
        Members = $m.Count
        'Dual authorization' = Pick $r @('DualAuthorizationRequired')
        Description = "$(Pick $r @('Description'))" -replace '\s+', ' '
    }
}
$roleRows = @($roleRows)
$admins = @($memberRows | Where-Object { "$($_.'Role type')" -match 'Adm' })
"Roles: $($roleRows.Count). Role memberships: $($memberRows.Count)."
''
"Administrators ($($admins.Count) members, full control of the system)"
if ($admins) { Show-Table ($admins | Select-Object Member, 'Member type') } else { '(none)' }
''
'Roles'
Show-Table $roleRows -Csv 'roles'
''
'Members of each role'
Show-Table ($memberRows | Sort-Object -Property Role, Member | Select-Object Role, Member, 'Member type') -Csv 'role-members'
Save-Chart ([ordered]@{ kind = 'bar'; title = 'Members per role'; unit = 'members'
    items = @($roleRows | Sort-Object -Property Members -Descending | ForEach-Object { [ordered]@{ label = $_.Role; value = $_.Members; detail = $_.Type } }); notes = @() }) '1-members'
"""

# ---------------------------------------------------------------------------------------------
# 12. Basic users
# ---------------------------------------------------------------------------------------------

BASIC_USERS_PS = r"""
$users = @(Get-VmsBasicUser | Where-Object { $_ })
if (-not $users) { 'No basic users are set up (everyone signs in with a Windows account).'; return }
$roleOf = @{}
try {
    foreach ($r in @(Get-VmsRole | Where-Object { $_ })) {
        foreach ($m in @(Get-VmsRoleMember -Role $r | Where-Object { $_ })) {
            $sid = "$(Pick $m @('Sid'))"
            if ($sid) { if (-not $roleOf[$sid]) { $roleOf[$sid] = @() }; $roleOf[$sid] += $r.Name }
        }
    }
} catch { }
$rows = foreach ($u in $users) {
    $lock = Pick $u @('LockoutEnd')
    [pscustomobject][ordered]@{
        'User name'   = $u.Name
        Status        = Pick $u @('Status')
        External      = Pick $u @('IsExternal')
        Roles         = $(if ($roleOf["$($u.Sid)"]) { $roleOf["$($u.Sid)"] -join ', ' } else { '(none)' })
        'Must change password' = Pick $u @('ForcePasswordChange')
        'Locked until' = $(if ($lock -is [datetime] -and $lock -gt (Get-Date)) { $lock.ToString('yyyy-MM-dd HH:mm') } else { '' })
        Created       = $(if ($u.CreatedDate -is [datetime]) { $u.CreatedDate.ToString('yyyy-MM-dd') } else { "$($u.CreatedDate)" })
        'Last changed' = $(if ($u.LastModified -is [datetime]) { $u.LastModified.ToString('yyyy-MM-dd') } else { "$($u.LastModified)" })
    }
}
$rows = @($rows)
"Basic users: $($rows.Count). Not in any role: $(@($rows | Where-Object { $_.Roles -eq '(none)' }).Count)."
'Basic users sign in with a Milestone user name and password instead of Windows. Remove any that are no longer needed.'
Show-Table $rows -Csv 'basic-users'
Save-Chart (New-CountChart 'Basic users by status' 'users' @($rows | ForEach-Object { $_.Status })) '1-status'
"""

# ---------------------------------------------------------------------------------------------
# 13. Hardware passwords: shared or common defaults (never shows a password)
# ---------------------------------------------------------------------------------------------

PASSWORDS_PS = r"""
$common = @('', 'pass', 'password', 'passw0rd', 'admin', 'administrator', 'root', 'user', 'guest', 'default', 'camera',
            'system', 'service', 'support', '1234', '12345', '123456', '12345678', '123456789', '1111', '0000', '9999',
            '888888', '666666', 'admin123', 'admin1234', 'Password1', 'ubnt', 'meinsm', 'jvc', 'wbox123', '4321', 'fliradmin')
$sha = [System.Security.Cryptography.SHA256]::Create()
$hws = @(Get-VmsHardware | Where-Object { $_ })
if (-not $hws) { 'No hardware found.'; return }
$rows = foreach ($h in $hws) {
    $flags = @(); $key = $null
    try {
        $pw = "$(Get-VmsHardwarePassword -Hardware $h)"
        $key = [BitConverter]::ToString($sha.ComputeHash([Text.Encoding]::UTF8.GetBytes($pw))).Replace('-', '').Substring(0, 16)
        if ($pw -eq '') { $flags += 'Blank password' }
        elseif ($common -contains $pw) { $flags += 'Common default password' }
        if ($pw -and $h.UserName -and $pw -eq "$($h.UserName)") { $flags += 'Password same as user name' }
        if ($pw -and $pw.Length -lt 8) { $flags += 'Shorter than 8 characters' }
        $pw = $null
    } catch { $flags += 'Could not be read' }
    [pscustomobject]@{ Hardware = $h.Name; Address = "$($h.Address)"; User = "$($h.UserName)"; Key = $key; Flags = $flags }
}
$sha.Dispose()
$rows = @($rows)
# Shared passwords: same password on more than one device. Groups are labelled A, B, C... (the password is never shown)
$groups = @($rows | Where-Object { $_.Key } | Group-Object -Property Key | Where-Object { $_.Count -gt 1 } | Sort-Object -Property Count -Descending)
$label = @{}; $i = 0
foreach ($g in $groups) { $label[$g.Name] = [string][char](65 + ($i % 26)) + $(if ($i -ge 26) { [int]($i / 26) } else { '' }); $i++ }
$view = foreach ($r in $rows) {
    $f = @($r.Flags)
    if ($r.Key -and $label.ContainsKey($r.Key)) { $n = ($groups | Where-Object { $_.Name -eq $r.Key }).Count; $f += "Shared (group $($label[$r.Key]), $n devices)" }
    [pscustomobject][ordered]@{ Hardware = $r.Hardware; Address = $r.Address; 'User name' = $r.User; Findings = $(if ($f) { $f -join '; ' } else { 'OK' }) }
}
$view = @($view)
$flagged = @($view | Where-Object { $_.Findings -ne 'OK' })
"Hardware checked: $($view.Count). With findings: $($flagged.Count). Shared password groups: $($groups.Count)."
'Passwords are compared inside PowerShell on this computer and are never shown, saved or sent anywhere.'
'Devices in the same group use the same password as each other.'
if ($flagged) { ''; 'Findings'; Show-Table ($flagged | Sort-Object -Property Findings, Hardware) -Csv 'hardware-password-findings' }
else { ''; 'No findings: every device has its own password that is not a common default.' }
Save-Chart (New-CountChart 'Hardware password findings' 'devices' @($view | ForEach-Object { ($_.Findings -replace ' \(group [^)]*\)', '' -split '; ') })) '1-findings'
"""

# ---------------------------------------------------------------------------------------------
# 14. Hardware inventory
# ---------------------------------------------------------------------------------------------

INVENTORY_PS = r"""
$rs = @(Get-ScopeRecorders); if (-not $rs) { $rs = @(Get-VmsRecordingServer) }
$rows = foreach ($r in $rs) {
    foreach ($h in @($r | Get-VmsHardware | Where-Object { $_ })) {
        $s = $null; try { $s = Get-HardwareSetting -Hardware $h } catch { }
        $drv = $null; try { $drv = Get-VmsHardwareDriver -Hardware $h | Select-Object -First 1 } catch { }
        $cams = 0; try { $cams = @($h | Get-VmsCamera).Count } catch { }
        [pscustomobject][ordered]@{
            Hardware           = $h.Name
            'Recording server' = $r.Name
            Model              = $(if (Pick $s @('DetectedModelName')) { Pick $s @('DetectedModelName') } else { Pick $h @('Model') })
            Address            = "$($h.Address)"
            MAC                = Pick $s @('MacAddress', 'MACAddress', 'Mac')
            'Serial number'    = Pick $s @('SerialNumber', 'Serial')
            Firmware           = Pick $s @('FirmwareVersion', 'Firmware')
            Driver             = Pick $drv @('Name', 'DisplayName')
            Brand              = Pick $drv @('GroupName')
            Enabled            = $h.Enabled
            Cameras            = $cams
        }
    }
}
$rows = @($rows)
if (-not $rows) { 'No hardware found.'; return }
"Hardware devices: $($rows.Count), cameras on them: $(($rows | Measure-Object -Property Cameras -Sum).Sum)."
Show-Table ($rows | Sort-Object -Property 'Recording server', Hardware) -Csv 'hardware-inventory'
Save-Chart (New-CountChart 'Hardware per recording server' 'devices' @($rows | ForEach-Object { $_.'Recording server' })) '1-per-recorder'
Save-Chart (New-CountChart 'Firmware versions (model and firmware)' 'devices' @($rows | ForEach-Object { if ($_.Firmware) { "$($_.Model) $($_.Firmware)".Trim() } })) '2-firmware'
"""

# ---------------------------------------------------------------------------------------------
# 15. Rules
# ---------------------------------------------------------------------------------------------

RULES_PS = r"""
$rules = @(Get-VmsRule | Where-Object { $_ })
if (-not $rules) { 'No rules found.'; return }
function RuleProp($r, [string]$k) { try { $p = $r.Properties | Where-Object { $_.Key -eq $k } | Select-Object -First 1; if ($p) { return "$($p.Value)" } } catch { }; return '' }
$rows = foreach ($r in $rules) {
    $name = RuleProp $r 'Name'; if (-not $name) { $name = "$($r.DisplayName)" }
    $en = $null; try { $en = $r.EnableProperty.Enabled } catch { }
    $always = RuleProp $r 'Always'
    [pscustomobject][ordered]@{
        Rule          = $name.Trim()
        Enabled       = $en
        'Starts on'   = RuleProp $r 'StartRuleType'
        'Time limits' = $(if ($always -eq 'True') { 'Always' } else { 'Time profile or days' })
        Actions       = (RuleProp $r 'StartActions') -replace ',', ', '
        'Stop actions' = (RuleProp $r 'StopActions') -replace ',', ', '
        Default       = ($name -like 'Default *')
        Description   = (RuleProp $r 'Description') -replace '\s+', ' '
    }
}
$rows = @($rows)
"Rules: $($rows.Count). Enabled: $(@($rows | Where-Object { "$($_.Enabled)" -eq 'True' }).Count). Built-in defaults: $(@($rows | Where-Object { $_.Default }).Count)."
Show-Table ($rows | Sort-Object -Property Default, Rule | Select-Object Rule, Enabled, 'Starts on', 'Time limits', Actions, 'Stop actions') -Csv 'rules'
Save-Chart (New-CountChart 'Rules enabled and disabled' 'rules' @($rows | ForEach-Object { if ("$($_.Enabled)" -eq 'True') { 'Enabled' } else { 'Disabled' } })) '1-enabled'
Save-Chart (New-CountChart 'What starts each rule' 'rules' @($rows | ForEach-Object { $_.'Starts on' })) '2-start'
"""

# ---------------------------------------------------------------------------------------------
# 16. Evidence locks and bookmarks
# ---------------------------------------------------------------------------------------------

EVIDENCE_PS = r"""
$days = [int]$P.days; if ($days -le 0) { $days = 7 }
$names = @{}
try { foreach ($c in @(Get-VmsCamera -EnableFilter All)) { $names["$($c.Id)".ToLower()] = $c.Name } } catch { }
function DevNames($ids) { @($ids | ForEach-Object { $k = "$_".ToLower() -replace '^.*\[|\].*$', ''; if ($names[$k]) { $names[$k] } else { "$_" } }) -join ', ' }
function T($v) { if ($v -is [datetime]) { $v.ToLocalTime().ToString('yyyy-MM-dd HH:mm') } else { "$v" } }

$locks = @(); try { $locks = @(Get-EvidenceLock -PageSize 1000 -ErrorAction Stop | Where-Object { $_ }) } catch { "Note: evidence locks could not be read: $($_.Exception.Message)" }
$lockRows = foreach ($l in $locks) {
    $exp = Pick $l @('RetentionExpire', 'ExpireDate', 'Expire', 'RetentionExpireTime')
    [pscustomobject][ordered]@{
        Header    = Pick $l @('Header', 'Name')
        Cameras   = DevNames (Pick $l @('DeviceIds', 'Devices'))
        'Footage from' = T (Pick $l @('StartTime', 'FootageFrom', 'TimeBegin'))
        'Footage to'   = T (Pick $l @('EndTime', 'FootageTo', 'TimeEnd'))
        Expires   = T $exp
        'Days left' = $(if ($exp -is [datetime] -and $exp.Year -lt 9000) { [int]($exp.ToLocalTime() - (Get-Date)).TotalDays } else { '' })
        'Created by' = Pick $l @('UserName', 'User', 'CreatedBy')
        Created   = T (Pick $l @('CreateTime', 'Created', 'CreatedTime'))
        Id        = "$(Pick $l @('Id', 'ObjectId'))"
    }
}
$lockRows = @($lockRows)
"Evidence locks: $($lockRows.Count)."
if ($lockRows) { Show-Table ($lockRows | Sort-Object -Property Expires) -Csv 'evidence-locks' }

$bms = @(); try { $bms = @(Get-Bookmark -StartTime (Get-Date).AddDays(-$days) -EndTime (Get-Date) -PageSize 1000 -ErrorAction Stop | Where-Object { $_ }) } catch { "Note: bookmarks could not be read: $($_.Exception.Message)" }
$bmRows = foreach ($b in $bms) {
    $dev = Pick $b @('DeviceId'); if (-not $dev) { try { $dev = $b.GetDeviceFQID().ObjectId } catch { } }
    [pscustomobject][ordered]@{
        Time    = T (Pick $b @('TimeTrigged', 'TimeBegin', 'StartTime'))
        Camera  = DevNames @($dev)
        Header  = Pick $b @('Header', 'Name')
        User    = Pick $b @('Username', 'UserName', 'User')
        Description = "$(Pick $b @('Description'))" -replace '\s+', ' '
    }
}
$bmRows = @($bmRows)
''
"Bookmarks in the last $days days: $($bmRows.Count)."
if ($bmRows) {
    Show-Table ($bmRows | Sort-Object -Property Time -Descending) 200 -Csv "bookmarks-last-$($days)d"
    Save-Chart (New-CountChart 'Bookmarks per camera' 'bookmarks' @($bmRows | ForEach-Object { $_.Camera }) 15) '2-bookmarks'
}
if ($lockRows) {
    Save-Chart (New-CountChart 'Evidence locks by expiry' 'locks' @($lockRows | ForEach-Object {
        $d = $_.'Days left'; if ("$d" -eq '') { 'No expiry' } elseif ($d -lt 0) { 'Expired' } elseif ($d -le 30) { 'Within 30 days' } elseif ($d -le 90) { '31 to 90 days' } else { 'Over 90 days' } })) '1-locks'
}
"""

# ---------------------------------------------------------------------------------------------
# 17. Configuration backup (exports to a zip; changes nothing in XProtect)
# ---------------------------------------------------------------------------------------------

BACKUP_PS = r"""
$stamp = '{0:yyyy-MM-dd_HH-mm}' -f (Get-Date)
$dir = Join-Path $env:XPA_OUT_DIR 'backup'
New-Item -ItemType Directory -Path $dir -Force | Out-Null
$done = @()
function Step([string]$what, [string]$file, [scriptblock]$sb) {
    try { $n = & $sb; $script:done += [pscustomobject][ordered]@{ Item = $what; File = $file; Result = $(if ("$n") { "$n" } else { 'Saved' }) } }
    catch { $script:done += [pscustomobject][ordered]@{ Item = $what; File = $file; Result = 'Failed: ' + $_.Exception.Message.Split([Environment]::NewLine)[0] } }
}
Step 'Rules' 'rules.json' { $r = @(Get-VmsRule | Where-Object { $_ }); $null = Export-VmsRule -Rule $r -Path (Join-Path $dir 'rules.json') -Force; "$($r.Count) rules" }
Step 'Roles' 'roles.json' { $r = @(Get-VmsRole | Where-Object { $_ }); $null = Export-VmsRole -Role $r -Path (Join-Path $dir 'roles.json'); "$($r.Count) roles" }
Step 'View groups' 'view-groups\*.json' {
    $vd = Join-Path $dir 'view-groups'; New-Item -ItemType Directory -Path $vd -Force | Out-Null
    $vgs = @(Get-VmsViewGroup | Where-Object { $_ })
    foreach ($vg in $vgs) { $safe = ($vg.DisplayName -replace '[^A-Za-z0-9 ._-]', '_').Trim(); Export-VmsViewGroup -ViewGroup $vg -Path (Join-Path $vd "$safe.json") -Force | Out-Null }
    "$($vgs.Count) view groups"
}
Step 'Hardware' 'hardware.csv' {
    $tmp = Join-Path $dir 'hardware-full.csv'
    Export-VmsHardware -Path $tmp | Out-Null
    $rows = @(Import-Csv $tmp); Remove-Item $tmp -Force
    $rows | Select-Object -Property * -ExcludeProperty Password | Export-Csv -Path (Join-Path $dir 'hardware.csv') -NoTypeInformation -Encoding UTF8
    "$($rows.Count) rows (passwords left out)"
}
Step 'Storage' 'storage.csv' {
    $s = foreach ($r in @(Get-VmsRecordingServer)) { foreach ($x in @(Get-VmsStorage -RecordingServer $r)) {
        [pscustomobject][ordered]@{ 'Recording server' = $r.Name; Storage = $x.Name; Path = $x.DiskPath; 'Retain minutes' = $x.RetainMinutes; 'Max size MB' = $x.MaxSize; Default = $x.IsDefault } } }
    @($s) | Export-Csv -Path (Join-Path $dir 'storage.csv') -NoTypeInformation -Encoding UTF8; "$(@($s).Count) storages"
}
Step 'Camera report' 'camera-report.csv' {
    $c = @(Get-VmsCameraReport); $c | Select-Object -Property * -ExcludeProperty Password | Export-Csv -Path (Join-Path $dir 'camera-report.csv') -NoTypeInformation -Encoding UTF8; "$($c.Count) cameras"
}
Step 'Basic users' 'basic-users.csv' {
    $u = @(Get-VmsBasicUser | Where-Object { $_ } | Select-Object Name, Status, IsExternal, CreatedDate, LastModified)
    $u | Export-Csv -Path (Join-Path $dir 'basic-users.csv') -NoTypeInformation -Encoding UTF8; "$($u.Count) users"
}
$zipName = "xprotect-config-backup_$stamp.zip"
$zip = Join-Path $env:XPA_OUT_DIR $zipName
Compress-Archive -Path (Join-Path $dir '*') -DestinationPath $zip -Force
$keep = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'XProtect Assistant\Backups'
New-Item -ItemType Directory -Path $keep -Force | Out-Null
Copy-Item $zip (Join-Path $keep $zipName) -Force
Remove-Item $dir -Recurse -Force
Show-Table $done
"Backup saved to: $(Join-Path $keep $zipName) (also offered as a download below)."
'This is a record of the configuration and a starting point for rebuilding it with the Import- commands. It is not a full system backup: use the Management Server''s own configuration backup and a SQL backup for that.'
'Hardware passwords are not included.'
"""

# ---------------------------------------------------------------------------------------------
# Quick actions. Read-only ones run straight away; ones that change XProtect wait for Approve.
# Their inputs arrive in $P, built by the app from validated values.
# ---------------------------------------------------------------------------------------------

SNAPSHOTS_PS = r"""
$cams = @(if ($P.recorder) { Get-VmsRecordingServer -Id $P.recorder | Get-VmsHardware | Get-VmsCamera } else { Get-VmsCamera })
$cams = @($cams | Where-Object { $_ } | Sort-Object -Property Name)
if (-not $cams) { 'No enabled cameras found.'; return }
$max = 12
if ($cams.Count -gt $max) { "Showing the first $max of $($cams.Count) cameras (by name). Pick one recording server to narrow it down." }
$i = 0; $failed = @()
foreach ($c in ($cams | Select-Object -First $max)) {
    $i++; $file = 'snapshot_{0:D2}.jpg' -f $i
    try {
        $null = Get-Snapshot -Camera $c -Live -Save -Path $env:XPA_OUT_DIR -FileName $file -Width 640 -Height 480 -KeepAspectRatio -LiveTimeoutMS 6000 -ErrorAction Stop
        if (Test-Path (Join-Path $env:XPA_OUT_DIR $file)) { "XPA_IMAGE|$($c.Name) (live, $('{0:HH:mm:ss}' -f (Get-Date)))|$file" } else { $failed += $c.Name }
    } catch { $failed += "$($c.Name) ($($_.Exception.Message.Split([Environment]::NewLine)[0]))" }
}
"Live snapshots: $($i - $failed.Count) of $i."
if ($failed) { 'No image from: ' + ($failed -join '; ') }
"""

PLAYBACK_PS = r"""
$cam = Get-VmsCamera -Id $P.camera
$hours = [int]$P.hours; if ($hours -le 0) { $hours = 24 }
$end = Get-Date; $start = $end.AddHours(-$hours)
"Camera: $($cam.Name). Window: last $hours hours ($($start.ToString('yyyy-MM-dd HH:mm')) to $($end.ToString('HH:mm')))."
try {
    $pi = Get-PlaybackInfo -Device $cam -ErrorAction Stop | Select-Object -First 1
    if ($pi -and $pi.Begin) { "All recordings: from $(([datetime]$pi.Begin).ToLocalTime().ToString('yyyy-MM-dd HH:mm')) to $(([datetime]$pi.End).ToLocalTime().ToString('yyyy-MM-dd HH:mm'))." }
} catch { }
$seqs = @()
try { $seqs = @(Get-SequenceData -Path $cam.Path -StartTime $start.ToUniversalTime() -EndTime $end.ToUniversalTime() -SequenceType RecordingSequence -CropToTimeSpan -ErrorAction Stop | Where-Object { $_ }) }
catch { "Could not read recordings: $($_.Exception.Message)"; return }
$spans = foreach ($s in $seqs) {
    $ev = if ($s.EventSequence) { $s.EventSequence } else { $s }
    $a = Pick $ev @('StartDateTime', 'StartTime', 'Start'); $b = Pick $ev @('EndDateTime', 'EndTime', 'End')
    if ($a -and $b) { [pscustomobject]@{ From = ([datetime]$a).ToLocalTime(); To = ([datetime]$b).ToLocalTime() } }
}
$spans = @($spans | Sort-Object -Property From)
if (-not $spans) { 'No recordings in this window.'; return }
$total = ($spans | ForEach-Object { ($_.To - $_.From).TotalMinutes } | Measure-Object -Sum).Sum
"Recorded: $([math]::Round($total, 1)) minutes in $($spans.Count) sequences, $([math]::Round(100 * $total / ($hours * 60), 1))% of the window."
$gaps = @(); $prev = $start
foreach ($s in $spans) { if (($s.From - $prev).TotalMinutes -ge 1) { $gaps += [pscustomobject][ordered]@{ 'Gap from' = $prev.ToString('yyyy-MM-dd HH:mm'); 'Gap to' = $s.From.ToString('yyyy-MM-dd HH:mm'); Minutes = [math]::Round(($s.From - $prev).TotalMinutes, 1) } }; if ($s.To -gt $prev) { $prev = $s.To } }
if (($end - $prev).TotalMinutes -ge 1) { $gaps += [pscustomobject][ordered]@{ 'Gap from' = $prev.ToString('yyyy-MM-dd HH:mm'); 'Gap to' = 'now'; Minutes = [math]::Round(($end - $prev).TotalMinutes, 1) } }
''
'Recording sequences'
Show-Table ($spans | ForEach-Object { [pscustomobject][ordered]@{ From = $_.From.ToString('yyyy-MM-dd HH:mm:ss'); To = $_.To.ToString('yyyy-MM-dd HH:mm:ss'); Minutes = [math]::Round(($_.To - $_.From).TotalMinutes, 1) } }) 200 -Csv 'recording-sequences'
if ($gaps) { ''; "Gaps of a minute or more ($($gaps.Count))"; Show-Table ($gaps | Sort-Object -Property Minutes -Descending) 50 -Csv 'recording-gaps' }
# Recorded minutes per hour (or per day for long windows)
$byDay = $hours -gt 48
$buckets = [ordered]@{}
$t = if ($byDay) { $start.Date } else { $start.Date.AddHours($start.Hour) }
while ($t -lt $end) { $buckets[$t] = 0.0; $t = if ($byDay) { $t.AddDays(1) } else { $t.AddHours(1) } }
foreach ($s in $spans) {
    foreach ($k in @($buckets.Keys)) {
        $kEnd = if ($byDay) { $k.AddDays(1) } else { $k.AddHours(1) }
        $a = if ($s.From -gt $k) { $s.From } else { $k }; $b = if ($s.To -lt $kEnd) { $s.To } else { $kEnd }
        if ($b -gt $a) { $buckets[$k] += ($b - $a).TotalMinutes }
    }
}
Save-Chart ([ordered]@{ kind = 'bar'; title = $(if ($byDay) { 'Recorded minutes per day' } else { 'Recorded minutes per hour' }); unit = 'min'
    items = @($buckets.GetEnumerator() | ForEach-Object { [ordered]@{ label = $(if ($byDay) { $_.Key.ToString('ddd dd MMM') } else { $_.Key.ToString('ddd HH:00') }); value = [math]::Round($_.Value, 1) } }); notes = @() }) '1-minutes'
"""

ENABLE_PS = r"""
$cam = Get-VmsCamera -Id $P.camera
$want = ($P.state -eq 'Enable')
"Camera '$($cam.Name)' is currently $(if ($cam.Enabled) { 'enabled' } else { 'disabled' })."
if ([bool]$cam.Enabled -eq $want) { "Nothing to change$(if ([int]$P.undo -gt 0) { ', so nothing will be switched back either' })."; return }
$cam | Set-VmsCamera -Enabled $want
$after = Get-VmsCamera -Id $P.camera
"Done: '$($after.Name)' is now $(if ($after.Enabled) { 'enabled' } else { 'disabled' })."
# Tells the app to switch it back later (only read from this action, never from other scripts)
if ([int]$P.undo -gt 0 -and [bool]$after.Enabled -eq $want) {
    "XPA_UNDO|$($cam.Id)|$(if ($want) { 'Disable' } else { 'Enable' })|$([int]$P.undo)|$($cam.Name)"
}
"""

EVIDENCE_ADD_PS = r"""
$cam = Get-VmsCamera -Id $P.camera
$from = [datetime]$P.from; $to = [datetime]$P.to
if ($to -le $from) { 'The end time must be after the start time.'; return }
$keep = [int]$P.keepdays
$lock = Add-EvidenceLock -Header $P.header -Description 'Created from XProtect Assistant' -CameraIds @($cam.Id) -FootageFrom $from -FootageTo $to -RetentionType UserDefined -ExpireDate (Get-Date).AddDays($keep)
"Done: evidence lock '$($P.header)' added on '$($cam.Name)' for $($from.ToString('yyyy-MM-dd HH:mm')) to $($to.ToString('yyyy-MM-dd HH:mm')), kept for $keep days."
if ($lock) { "Result: $(Pick $lock @('Status'))$(if (@($lock.FaultDevices).Count) { '. Devices that could not be locked: ' + (@($lock.FaultDevices) -join ', ') })" }
"""

EVIDENCE_REMOVE_PS = r"""
$lock = @(Get-EvidenceLock -PageSize 1000 | Where-Object { $_ -and "$(Pick $_ @('Id', 'ObjectId'))" -eq $P.lock }) | Select-Object -First 1
if (-not $lock) { 'That evidence lock was not found (it may already be gone).'; return }
"Removing evidence lock '$(Pick $lock @('Header', 'Name'))'. The footage it protected can then be deleted by normal retention."
Remove-EvidenceLock -EvidenceLockIds @($P.lock) -Force -Confirm:$false
'Done: the evidence lock was removed.'
"""

SC_VIEWS_PS = r"""
# Every view group and view this user can see, with what is in each tile. Read-only.
$filter = "$($P.name)".Trim()
$showXml = ($P.xml -eq 'yes')
$rows = New-Object System.Collections.Generic.List[object]
$xmlOut = New-Object System.Collections.Generic.List[string]

function Get-TileInfo([string]$xml) {
    $kind = '(empty)'; $detail = ''
    if (-not $xml) { return @{ Kind = $kind; Detail = $detail } }
    try { $vi = ([xml]$xml).viewitem } catch { return @{ Kind = '(unreadable)'; Detail = '' } }
    $type = "$($vi.type)"
    $short = (($type -split ',')[0] -split '\.')[-1]
    $props = @{}
    foreach ($pr in @($vi.properties.property)) { if ($pr -and $pr.name) { $props["$($pr.name)"] = "$($pr.value)" } }
    switch -Wildcard ($short) {
        'CameraViewItem' { $kind = 'Camera' }
        'HtmlViewItem'   { $kind = 'Web page (built-in)'; $detail = "$($vi.iteminfo.url)" }
        default {
            $kind = if ($short) { $short } else { '(unknown)' }
            # Plugin tiles keep their settings as properties; show an address if there is one
            $url = Pick ([pscustomobject]$props) @('Url', 'URL', 'url')
            if ($url) { $detail = "$url" }
        }
    }
    return @{ Kind = $kind; Detail = $detail }
}

function Read-Group($group, [string]$path) {
    foreach ($view in @(Get-VmsView -ViewGroup $group)) {
        $name = "$($view.DisplayName)"
        if ($filter -and $name -notlike "*$filter*" -and $path -notlike "*$filter*") { continue }
        $items = @($view.ViewItemChildItems)
        $i = 0
        foreach ($item in $items) {
            $i++
            $info = Get-TileInfo "$($item.ViewItemDefinitionXml)"
            $rows.Add([pscustomobject]@{ 'View group' = $path; View = $name; Tile = "$i of $($items.Count)"; Content = $info.Kind; Detail = $info.Detail })
            if ($showXml) { $xmlOut.Add("--- $path > $name, tile $i ---"); $xmlOut.Add("$($item.ViewItemDefinitionXml)") }
        }
        if (-not $items.Count) { $rows.Add([pscustomobject]@{ 'View group' = $path; View = $name; Tile = '0'; Content = '(no tiles)'; Detail = '' }) }
    }
    foreach ($child in @(Get-VmsViewGroup -Parent $group)) { Read-Group $child "$path > $($child.DisplayName)" }
}

foreach ($top in @(Get-VmsViewGroup)) { Read-Group $top "$($top.DisplayName)" }

if (-not $rows.Count) { if ($filter) { "No views match '$filter'." } else { 'No views found.' }; return }
"Views: $(@($rows | Select-Object -Property 'View group', View -Unique).Count). Tiles: $(@($rows | Where-Object { $_.Content -ne '(no tiles)' }).Count)."
''
Show-Table ($rows | Sort-Object 'View group', View) -Csv 'smart-client-views'
Save-Chart (New-CountChart 'Tiles by content' 'tiles' @($rows | Where-Object { $_.Content -ne '(no tiles)' } | ForEach-Object { $_.Content })) '1-content'
if ($showXml) { ''; 'Tile definitions (XML as stored on the server):'; $xmlOut }
"""

SC_VIEW_PS = r"""
$url = "$($P.url)".Trim()
if ($url -notmatch '^https?://[^\s"<>]+$') { 'The page address must start with http:// or https:// and have no spaces. Nothing was changed.'; return }
$groupName = "$($P.group)".Trim(); $viewName = "$($P.view)".Trim()
# Views cannot sit directly in a top-level view group (the level roles get permissions on), so the view goes
# into a child group of the same name: <group> > <group> > <view> in Smart Client.
$top = @(Get-VmsViewGroup | Where-Object { $_.DisplayName -eq $groupName }) | Select-Object -First 1
$sub = if ($top) { @(Get-VmsViewGroup -Parent $top | Where-Object { $_.DisplayName -eq $groupName }) | Select-Object -First 1 }
if ($sub -and @(Get-VmsView -ViewGroup $sub | Where-Object { $_.DisplayName -eq $viewName }).Count) {
    "A view named '$viewName' already exists in '$groupName'. Nothing was changed; choose another view name, or change that view in Smart Client."
    return
}
if ($top) { "Using the existing view group '$groupName'." }
else { $top = New-VmsViewGroup -Name $groupName -Description 'Created by XProtect Assistant'; "Created the view group '$groupName'." }
if (-not $sub) { $sub = New-VmsViewGroup -Name $groupName -Parent $top }
$view = New-VmsView -ViewGroup $sub -Name $viewName -Columns 1 -Rows 1
# One HTML page tile. renderingEngine 1 is the Edge (WebView2) engine, which the page needs; the Smart Client
# navigation bar is hidden because the page has its own.
$id = [guid]::NewGuid().ToString()
$u = [System.Security.SecurityElement]::Escape($url)
$item = '<viewitem id="' + $id + '" displayname="' + [System.Security.SecurityElement]::Escape($viewName) + '" shortcut="" ' +
        'type="VideoOS.RemoteClient.Plugin.HtmlViewItem.HtmlViewItem, VideoOS.RemoteClient.Plugin.HtmlViewItem">' +
        '<iteminfo url="' + $u + '" scaling="0" addscript="False" hidenavigationbar="True" />' +
        '<properties><property name="renderingEngine" value="1" /></properties></viewitem>'
$view | Set-VmsView -ViewItemDefinition @($item) -Confirm:$false
# Read it back from the server to confirm what was saved
$after = Get-VmsView -Id $view.Id
$saved = @($after.ViewItemChildItems)
$savedUrl = if ($saved.Count) { ([xml]$saved[0].ViewItemDefinitionXml).viewitem.iteminfo.url }
if ($saved.Count -eq 1 -and $savedUrl -eq $url) {
    "Done: view '$($after.DisplayName)' (1x1) in '$groupName' shows $url."
    "In Smart Client it is under $groupName > $groupName > $viewName. Users see it if their role has access to the '$groupName' view group (set in Management Client under Client > View groups)."
} else {
    "The view '$($after.DisplayName)' was created, but reading it back did not show the page address. Check it in Smart Client setup mode."
}
"""

# ---------------------------------------------------------------------------------------------
# Pick-list sources for report inputs: each prints XPA_OPT|<id>|<label>
# ---------------------------------------------------------------------------------------------

OPTION_SCRIPTS: dict[str, str] = {
    "recorder": r"""
Get-VmsRecordingServer | Sort-Object Name | ForEach-Object { "XPA_OPT|$($_.Id)|$($_.Name)" }
""",
    "camera": r"""
foreach ($r in @(Get-VmsRecordingServer | Sort-Object Name)) {
    foreach ($c in @($r | Get-VmsHardware | Get-VmsCamera | Sort-Object Name)) { "XPA_OPT|$($c.Id)|$($c.Name)  ($($r.Name))" }
}
""",
    "camera_all": r"""
foreach ($r in @(Get-VmsRecordingServer | Sort-Object Name)) {
    foreach ($h in @($r | Get-VmsHardware -EnableFilter All)) {
        foreach ($c in @($h | Get-VmsCamera -EnableFilter All | Sort-Object Name)) {
            "XPA_OPT|$($c.Id)|$($c.Name)  ($($r.Name))$(if (-not $c.Enabled) { '  [disabled]' })"
        }
    }
}
""",
    "hardware": r"""
foreach ($r in @(Get-VmsRecordingServer | Sort-Object Name)) {
    foreach ($h in @($r | Get-VmsHardware | Sort-Object Name)) { "XPA_OPT|$($h.Id)|$($h.Name)  ($($r.Name))" }
}
""",
    "evidence_lock": r"""
foreach ($l in @(Get-EvidenceLock -PageSize 1000 | Where-Object { $_ })) {
    $id = "$(Pick $l @('Id', 'ObjectId'))"
    $from = Pick $l @('StartTime', 'FootageFrom', 'TimeBegin')
    if ($id) { "XPA_OPT|$id|$(Pick $l @('Header', 'Name'))$(if ($from -is [datetime]) { '  (' + $from.ToLocalTime().ToString('yyyy-MM-dd HH:mm') + ')' })" }
}
""",
}

# ---------------------------------------------------------------------------------------------
# Status strip: a quick summary refreshed in the background. Prints one XPA_GLANCE|<json> line.
# ---------------------------------------------------------------------------------------------

GLANCE_PS = r"""
$out = [ordered]@{ cameras = 0; cameras_ok = 0; recording = 0; recorders = 0; recorders_up = 0; disk_pct = $null; disk_name = ''; errors = @() }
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
'XPA_GLANCE|' + (ConvertTo-Json -InputObject $out -Compress -Depth 3)
"""

# ---------------------------------------------------------------------------------------------
# Registry and matching
# ---------------------------------------------------------------------------------------------
# Each entry: label, group (section in the "All reports" window), script, timeout (seconds),
# explanation, and optionally:
#   params  - inputs the user picks before running (see PARAM TYPES below)
#   changes - True when the script changes XProtect: it is shown and waits for Approve & Execute
#   pinned  - True to show the button in the quick bar above the message box
#
# PARAM TYPES
#   recorder, camera, camera_all, hardware, evidence_lock - picked from a list read from XProtect
#   choice   - one of "choices" [(value, label)], "default" is a value
#   datetime - a date and time; "default_hours" is an offset from now (for example -1 = an hour ago)
#   text     - free text up to "max" characters; "default" fills it in, "default_app_url" fills in this app's
#              own address
# Values reach the script as $P.<name>. The app validates every value (ids must be GUIDs, choices
# must be listed, dates must parse, text has no line breaks) and writes them as quoted literals.

GROUPS = ["Health", "Storage and recording", "Cameras and devices", "Security and access",
          "Configuration", "Quick actions"]

_RECORDER_OPT = {"name": "recorder", "type": "recorder", "label": "Recording server", "required": False,
                 "all_label": "All recording servers"}

REPORTS: dict[str, dict] = {
    # --- Health
    "health": {
        "label": "Camera health check", "group": "Health", "pinned": True, "script": HEALTH_PS, "timeout": 600,
        "params": [_RECORDER_OPT],
        "explanation": "Cameras that are not started or have errors, as reported by each recording server "
                       "(the same view as the Management Client), with a note if the Event Server disagrees. "
                       "The full list is a CSV download.",
    },
    "recorders": {
        "label": "Recording servers and failover", "group": "Health", "script": RECORDERS_PS, "timeout": 600,
        "explanation": "Whether each recording server answers, how many of its cameras are responding and "
                       "recording, and the failover servers with their assignment.",
    },
    "open_alarms": {
        "label": "Open alarms", "group": "Health", "pinned": True, "script": OPEN_ALARMS_PS, "timeout": 180,
        "explanation": "Alarms that are not closed, newest first, with counts by priority and by state.",
    },
    "log": {
        "label": "Recent log entries", "group": "Health", "script": LOG_PS, "timeout": 600,
        "params": [
            {"name": "logtype", "type": "choice", "label": "Log", "default": "System",
             "choices": [["System", "System log"], ["Audit", "Audit log (who did what)"], ["Rules", "Rule log"]]},
            {"name": "hours", "type": "choice", "label": "Period", "default": "24",
             "choices": [["1", "Last hour"], ["4", "Last 4 hours"], ["24", "Last 24 hours"],
                         ["72", "Last 3 days"], ["168", "Last 7 days"]]},
        ],
        "explanation": "Entries from the XProtect log server for the period, with errors and warnings first "
                       "and counts by category and source.",
    },
    # --- Storage and recording
    "storage": {
        "label": "Recorder disk usage", "group": "Storage and recording", "pinned": True, "script": STORAGE_PS,
        "timeout": 600,
        "explanation": "Storage used against each storage profile's maximum size, then the disks those storages "
                       "are on, grouped by recording server. Bars turn amber above 75% and red above 90%.",
    },
    "retention": {
        "label": "Retention check", "group": "Storage and recording", "script": RETENTION_PS, "timeout": 600,
        "params": [_RECORDER_OPT],
        "explanation": "Each camera's oldest recording compared with its storage's retention target, and the "
                       "space each camera uses.",
    },
    "evidence": {
        "label": "Evidence locks and bookmarks", "group": "Storage and recording", "script": EVIDENCE_PS,
        "timeout": 300,
        "params": [{"name": "days", "type": "choice", "label": "Bookmarks from", "default": "7",
                    "choices": [["1", "Last 24 hours"], ["7", "Last 7 days"], ["30", "Last 30 days"],
                                ["90", "Last 90 days"]]}],
        "explanation": "Every evidence lock with its expiry, and recent bookmarks per camera.",
    },
    # --- Cameras and devices
    "camera_report": {
        "label": "Camera report", "group": "Cameras and devices", "pinned": True, "script": CAMERA_REPORT_PS,
        "timeout": 900,
        "explanation": "Camera report from Get-VmsCameraReport: a summary table here, with the full report "
                       "(every column) as a CSV download and saved in Documents\\XProtect Assistant\\Reports.",
    },
    "camera_streams": {
        "label": "Cameras by resolution and FPS", "group": "Cameras and devices", "script": STREAMS_PS,
        "timeout": 900,
        "explanation": "Cameras grouped by the resolution, frame rate and codec each camera is actually sending "
                       "(recorded stream, or live if not recording), from Get-VmsCameraReport.",
    },
    "camera_models": {
        "label": "Cameras by brand and model", "group": "Cameras and devices", "script": MODELS_PS, "timeout": 600,
        "explanation": "Hardware grouped by brand (the driver group) and model, with the number of cameras on each.",
    },
    "inventory": {
        "label": "Hardware inventory", "group": "Cameras and devices", "script": INVENTORY_PS, "timeout": 900,
        "params": [_RECORDER_OPT],
        "explanation": "Every hardware device with model, address, MAC, serial number, firmware and driver, "
                       "ready to hand over as a CSV.",
    },
    "licences": {
        "label": "Licences", "group": "Cameras and devices", "pinned": True, "script": LICENCE_PS, "timeout": 300,
        "explanation": "Product and care level, licence expiry, licences activated against those owned, and "
                       "any devices in grace or unlicensed.",
    },
    # --- Security and access
    "access": {
        "label": "Who has access (roles)", "group": "Security and access", "script": ACCESS_PS, "timeout": 300,
        "explanation": "Every role and its members, with the Administrators role (full control) listed first.",
    },
    "basic_users": {
        "label": "Basic users", "group": "Security and access", "script": BASIC_USERS_PS, "timeout": 300,
        "explanation": "Milestone basic users (not Windows accounts), their status and the roles they are in.",
    },
    "passwords": {
        "label": "Hardware password check", "group": "Security and access", "script": PASSWORDS_PS,
        "timeout": 600,
        "explanation": "Devices sharing the same password, or using a blank, short or common default password. "
                       "Passwords are compared on this computer and never shown.",
    },
    # --- Configuration
    "rules": {
        "label": "Rules", "group": "Configuration", "script": RULES_PS, "timeout": 300,
        "explanation": "Every rule, whether it is enabled, what starts it and what it does.",
    },
    "backup": {
        "label": "Configuration backup", "group": "Configuration", "script": BACKUP_PS, "timeout": 900,
        "explanation": "Exports rules, roles, view groups, hardware, storage, the camera report and basic users "
                       "into one zip file. Nothing in XProtect is changed.",
    },
    # --- Quick actions
    "snapshots": {
        "label": "Live snapshot wall", "group": "Quick actions", "script": SNAPSHOTS_PS, "timeout": 300,
        "params": [_RECORDER_OPT],
        "explanation": "A live image from up to 12 cameras.",
    },
    "playback": {
        "label": "Check recordings on a camera", "group": "Quick actions", "script": PLAYBACK_PS, "timeout": 300,
        "params": [
            {"name": "camera", "type": "camera", "label": "Camera", "required": True},
            {"name": "hours", "type": "choice", "label": "Period", "default": "24",
             "choices": [["1", "Last hour"], ["4", "Last 4 hours"], ["24", "Last 24 hours"],
                         ["72", "Last 3 days"], ["168", "Last 7 days"]]},
        ],
        "explanation": "How much of the period was recorded, every recording sequence, and the gaps.",
    },
    "enable_camera": {
        "label": "Enable or disable a camera", "group": "Quick actions", "script": ENABLE_PS, "timeout": 120,
        "changes": True,
        "params": [
            {"name": "camera", "type": "camera_all", "label": "Camera", "required": True},
            {"name": "state", "type": "choice", "label": "Change to", "default": "Disable",
             "choices": [["Disable", "Disabled"], ["Enable", "Enabled"]]},
            {"name": "undo", "type": "choice", "label": "Switch back after", "default": "0",
             "choices": [["0", "Don't switch back"], ["15", "15 minutes"], ["30", "30 minutes"], ["60", "1 hour"],
                         ["120", "2 hours"], ["240", "4 hours"], ["480", "8 hours"], ["1440", "24 hours"]]},
        ],
        "explanation": "Enables or disables one camera, for example for a maintenance window. It can switch the "
                       "camera back automatically after a set time.",
    },
    "sc_views": {
        "label": "Smart Client views", "group": "Configuration", "script": SC_VIEWS_PS, "timeout": 300,
        "params": [
            {"name": "name", "type": "text", "label": "View or group name contains", "max": 60, "required": False,
             "placeholder": "for example XProtect Assistant"},
            {"name": "xml", "type": "choice", "label": "Show tile definitions (XML)", "default": "no",
             "choices": [["no", "No"], ["yes", "Yes"]]},
        ],
        "explanation": "Every view group and view you can see, with what each tile shows (camera, web page or a "
                       "plugin such as Web Viewer). Optionally prints each tile's definition as stored on the server.",
    },
    "sc_view": {
        "label": "Add the assistant to Smart Client", "group": "Quick actions", "pinned": True,
        "script": SC_VIEW_PS, "timeout": 120, "changes": True,
        "params": [
            {"name": "group", "type": "text", "label": "View group", "max": 60, "required": True,
             "default": "XProtect Assistant"},
            {"name": "view", "type": "text", "label": "View name", "max": 60, "required": True,
             "default": "XProtect Assistant"},
            {"name": "url", "type": "text", "label": "Page address", "max": 300, "required": True,
             "default_app_url": True},
        ],
        "explanation": "Creates a Smart Client view with one tile showing this app as a web page. 127.0.0.1 means the "
                       "PC running Smart Client, so the app must run on that PC too (or use the address of the PC "
                       "running it, which then has to accept connections from other PCs). Smart Client shows it in "
                       "Standard display mode (Edge), which does not work when Smart Client runs as administrator.",
    },
    "evidence_add": {
        "label": "Add an evidence lock", "group": "Quick actions", "script": EVIDENCE_ADD_PS, "timeout": 120,
        "changes": True,
        "params": [
            {"name": "camera", "type": "camera", "label": "Camera", "required": True},
            {"name": "from", "type": "datetime", "label": "Footage from", "default_hours": -1, "required": True},
            {"name": "to", "type": "datetime", "label": "Footage to", "default_hours": 0, "required": True},
            {"name": "header", "type": "text", "label": "Title", "max": 100, "required": True,
             "placeholder": "Incident 1234, loading dock"},
            {"name": "keepdays", "type": "choice", "label": "Keep for", "default": "30",
             "choices": [["7", "7 days"], ["30", "30 days"], ["90", "90 days"], ["365", "1 year"]]},
        ],
        "explanation": "Protects the footage from one camera for the chosen period so retention does not delete it.",
    },
    "evidence_remove": {
        "label": "Remove an evidence lock", "group": "Quick actions", "script": EVIDENCE_REMOVE_PS, "timeout": 120,
        "changes": True,
        "params": [{"name": "lock", "type": "evidence_lock", "label": "Evidence lock", "required": True}],
        "explanation": "Removes an evidence lock. The footage it protected is then deleted by normal retention.",
    },
}

OPTION_TYPES = set(OPTION_SCRIPTS)

_EDIT = re.compile(r"\b(set|change|update|modify|increase|decrease|reduce|extend|shorten|delete|remove|rename|move|"
                   r"enable|disable|create|new|add|send|trigger|acknowledge|close|assign|restart|replace|lock|unlock|"
                   r"import|restore|reset)\b", re.I)
_BREAKDOWN = re.compile(r"\b(breakdown|break\s+down|summary|summari[sz]e|count|counts|how\s+many|group|grouped|"
                        r"distribution|split|chart|graph|per|by|each|list|show|report)\b", re.I)
_CHART = re.compile(r"\b(chart|charts|graph|graphs|plot|visuali[sz]e|visuali[sz]ation|dashboard|how\s+full|"
                    r"used\s+(?:vs\.?|versus|against|and)|usage|free\s+space|space\s+left)\b", re.I)
_STORAGE = re.compile(r"\b(storage|storages|disk|disks|drive|drives|space|capacity|full|archive|archives)\b", re.I)
_RECORDER = re.compile(r"\b(recorders?|recording\s+servers?)\b", re.I)


def match_report(text: str) -> str | None:
    """The read-only report a chat message asks for, or None. Requests to change anything never match,
    and quick actions only run from their buttons."""
    t = text or ""
    if _EDIT.search(t):
        return None
    if re.search(r"\bcameras?\s+report\b|\breport\s+(?:on|of|for)\s+(?:all\s+)?(?:the\s+|my\s+)?cameras\b", t, re.I):
        return "camera_report"
    if re.search(r"\b(health\s*check|camera\s+health|offline|not\s+responding|not\s+recording|(cameras?|devices?)\s+"
                 r"(?:that\s+are\s+|which\s+are\s+)?(down|failing|broken|with\s+(?:problems|errors|issues)))\b", t, re.I):
        return "health"
    if re.search(r"\bfailover\b", t, re.I) or (_RECORDER.search(t) and re.search(
            r"\b(status|health|up|down|online|offline|reachable|running|responding)\b", t, re.I)):
        return "recorders"
    if re.search(r"\balarms?\b", t, re.I) and re.search(
            r"\b(open|active|current|outstanding|unacknowledged|unresolved|pending|list|show|any|which)\b", t, re.I):
        return "open_alarms"
    if re.search(r"\b(audit|system|rule)\s+logs?\b|\blog\s+(entries|errors|messages)\b|\b(recent|latest)\s+(errors|"
                 r"warnings)\b|\bwho\s+(logged|signed)\s+in\b", t, re.I):
        return "log"
    if re.search(r"\bretention\b", t, re.I) and re.search(
            r"\b(check|actual|really|met|meet|meets|meeting|short|enough|kept|keeping|oldest|how\s+(?:many|long|far))\b",
            t, re.I):
        return "retention"
    if re.search(r"\bevidence\s+locks?\b|\bbookmarks?\b", t, re.I):
        return "evidence"
    if re.search(r"\blicen[cs]es?\b|\blicen[cs]ing\b|\bcare\s+plus\b|\bSUP\b", t, re.I):
        return "licences"
    if re.search(r"\bwho\s+(has|have|can)\s+(access|admin|rights|permission)|\broles?\b.*\bmembers?\b|"
                 r"\bmembers?\b.*\broles?\b|\baccess\s+review\b|\bwho\s+(?:is|are)\s+(?:an?\s+)?admins?\b", t, re.I):
        return "access"
    if re.search(r"\bbasic\s+users?\b", t, re.I):
        return "basic_users"
    if re.search(r"\b(default|shared|weak|same|duplicate|blank)\s+(hardware\s+|camera\s+|device\s+)?passwords?\b|"
                 r"\bpassword\s+(check|audit|review)\b", t, re.I):
        return "passwords"
    if re.search(r"\b(hardware|device|camera)\s+(inventory|list)\b|\bfirmware\b|\bmac\s+address(es)?\b|"
                 r"\bserial\s+numbers?\b", t, re.I):
        return "inventory"
    if re.search(r"\b(back\s*up|backup)\b.*\b(config|configuration|settings)\b|\bexport\b.*\b(config|configuration)\b",
                 t, re.I):
        return "backup"
    if re.search(r"\brules?\b", t, re.I) and _BREAKDOWN.search(t):
        return "rules"
    if re.search(r"\b(resolutions?|frame\s?rates?|fps|codecs?)\b", t, re.I) and (
            re.search(r"\bcameras?\b", t, re.I) and _BREAKDOWN.search(t)):
        return "camera_streams"
    if re.search(r"\b(brands?|makes?|manufacturers?|vendors?|models?)\b", t, re.I) and (
            re.search(r"\b(cameras?|hardware|devices?)\b", t, re.I) and _BREAKDOWN.search(t)):
        return "camera_models"
    if (_CHART.search(t) and _STORAGE.search(t)) or (_RECORDER.search(t) and re.search(
            r"\b(disk|disks|drive|drives|space|storage|capacity|usage)\b", t, re.I)):
        return "storage"
    return None
