$UsedNames = 'UsedSpace', 'UsedSpaceInBytes', 'UsedSpaceBytes', 'UsedSpaceMB', 'UsedSpaceInMB', 'UsedSize', 'Used', 'UsedStorage'
$script:Diag = $null

function Get-Num($o, [string[]]$names) {
    foreach ($n in $names) {
        $p = $o.PSObject.Properties[$n]
        if ($p -and $null -ne $p.Value -and "$($p.Value)" -match '^\s*[\d.]+\s*$') { return @{ name = $p.Name; value = [double]$p.Value } }
    }
    return $null
}

$storageUse = @{}   # {storage id: used bytes}, from the recording servers

# Used space in MB plus where it came from. Tries, in order: the recording server's own figure, a used-space property on the storage, the
# storage information the Configuration API exposes (Read*/Get*StorageInformation, or a StorageInformation
# property), then the size of the storage folder measured on the recording server.
function Get-UsedMB($item, [double]$capMB, [string]$rsHost) {
    $id = "$($item.Id)".ToLower()
    if ($id -and $storageUse.ContainsKey($id)) { return @{ mb = $storageUse[$id] / 1MB; source = 'the recording server' } }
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
    try { foreach ($s in Get-RecorderStorages $rs) { $storageUse["$($s.StorageId)".ToLower()] = [double]$s.UsedSpaceInBytes } } catch { }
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
if ($sources) { $notes += "Used space from: $($sources -join '; ')." + $(if (@($sources) -ne 'the recording server') { ' Check one value against the Management Client the first time.' }) }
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
    } catch { $diskNotes += "Could not read the disks on ${h}: $(Get-RemoteReadProblem $_ $h)." }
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
