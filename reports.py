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
# Registry and matching
# ---------------------------------------------------------------------------------------------

REPORTS: dict[str, dict] = {
    "camera_report": {
        "label": "Camera report",
        "script": CAMERA_REPORT_PS,
        "timeout": 900,
        "explanation": "Camera report from Get-VmsCameraReport: a summary table here, with the full report "
                       "(every column) saved as a CSV file in Documents\\XProtect Assistant\\Reports.",
    },
    "open_alarms": {
        "label": "Open alarms",
        "script": OPEN_ALARMS_PS,
        "timeout": 180,
        "explanation": "Alarms that are not closed, newest first, with counts by priority and by state.",
    },
    "storage": {
        "label": "Recorder disk usage",
        "script": STORAGE_PS,
        "timeout": 600,
        "explanation": "Storage used against each storage profile's maximum size, then the disks those storages "
                       "are on, grouped by recording server. Bars turn amber above 75% and red above 90%.",
    },
    "camera_streams": {
        "label": "Cameras by resolution and FPS",
        "script": STREAMS_PS,
        "timeout": 900,
        "explanation": "Cameras grouped by the resolution, frame rate and codec each camera is actually sending "
                       "(recorded stream, or live if not recording), from Get-VmsCameraReport.",
    },
    "camera_models": {
        "label": "Cameras by brand and model",
        "script": MODELS_PS,
        "timeout": 600,
        "explanation": "Hardware grouped by brand (the driver group) and model, with the number of cameras on each.",
    },
}

_EDIT = re.compile(r"\b(set|change|update|modify|increase|decrease|reduce|extend|shorten|delete|remove|rename|move|"
                   r"enable|disable|create|new|add|send|trigger|acknowledge|close|assign|restart|replace)\b", re.I)
_BREAKDOWN = re.compile(r"\b(breakdown|break\s+down|summary|summari[sz]e|count|counts|how\s+many|group|grouped|"
                        r"distribution|split|chart|graph|per|by|each|list|show|report)\b", re.I)
_CHART = re.compile(r"\b(chart|charts|graph|graphs|plot|visuali[sz]e|visuali[sz]ation|dashboard|how\s+full|"
                    r"used\s+(?:vs\.?|versus|against|and)|usage|free\s+space|space\s+left)\b", re.I)
_STORAGE = re.compile(r"\b(storage|storages|disk|disks|drive|drives|space|capacity|full|archive|archives)\b", re.I)
_RECORDER = re.compile(r"\b(recorders?|recording\s+servers?)\b", re.I)


def match_report(text: str) -> str | None:
    """The quick report a chat message asks for, or None. Requests to change anything never match."""
    t = text or ""
    if _EDIT.search(t):
        return None
    if re.search(r"\bcameras?\s+report\b|\breport\s+(?:on|of|for)\s+(?:all\s+)?(?:the\s+|my\s+)?cameras\b", t, re.I):
        return "camera_report"
    if re.search(r"\balarms?\b", t, re.I) and re.search(
            r"\b(open|active|current|outstanding|unacknowledged|unresolved|pending|list|show|any|which)\b", t, re.I):
        return "open_alarms"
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
