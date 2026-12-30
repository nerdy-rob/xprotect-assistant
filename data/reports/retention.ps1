$rs = @(Get-ScopeRecorders)
$all = @(if ($rs) { Get-VmsCameraReport -RecordingServer $rs -IncludeRetentionInfo } else { Get-VmsCameraReport -IncludeRetentionInfo })
if (-not $all) { 'No cameras were returned.'; return }
# MediaDatabaseBegin is in UTC (checked on XProtect 2025 R2), so compare it with UTC now
$nowUtc = (Get-Date).ToUniversalTime()
# When each camera was added, and whether its recording is switched off: a new camera cannot have a full history yet
$cams = @{}
try { foreach ($c in @(Get-VmsCamera -EnableFilter All | Where-Object { $_ })) { $cams["$($c.Id)".ToLower()] = $c } } catch { }
$rows = foreach ($c in $all) {
    $target = 0.0; [double]::TryParse("$($c.ExpectedRetentionDays)", [ref]$target) | Out-Null
    $begin = $c.MediaDatabaseBegin
    if (-not ($begin -is [datetime])) { $d = [datetime]::MinValue; if ([datetime]::TryParse("$begin", [ref]$d)) { $begin = $d } else { $begin = $null } }
    if ($begin) { $begin = [datetime]::SpecifyKind($begin, [DateTimeKind]::Utc) }
    # Footage kept only by an evidence lock can be far older than the rest. For those cameras the report also gives the
    # oldest recording inside the retention period (MilestonePSTools 25.2.61 and later), and that is what counts.
    $locked = "$(Pick $c @('HasEvidenceLock'))" -eq 'True'
    $from = $begin
    if ($locked) { $from = Pick $c @('OldestVideoInRetentionWindow'); if ($from -is [datetime]) { $from = [datetime]::SpecifyKind($from, [DateTimeKind]::Utc) } else { $from = $null } }
    $days = if ($from) { [math]::Round([math]::Max([double]0, ($nowUtc - $from).TotalDays), 2) } else { $null }
    $used = 0.0; [double]::TryParse("$($c.UsedSpaceInGB)", [ref]$used) | Out-Null
    $end = Pick $c @('MediaDatabaseEnd')
    if ($end -and -not ($end -is [datetime])) { $d = [datetime]::MinValue; if ([datetime]::TryParse("$end", [ref]$d)) { $end = $d } else { $end = $null } }
    if ($end) { $end = [datetime]::SpecifyKind($end, [DateTimeKind]::Utc) }
    $cam = $cams["$($c.Id)".ToLower()]
    $created = Pick $cam @('CreatedDate')
    $age = if ($created -is [datetime] -and $created.Year -ge 2000) { ($nowUtc - $created.ToUniversalTime()).TotalDays } else { $null }
    # That oldest recording is the first one after the period starts, so a camera that records on motion can be a little short
    $enough = if ($locked) { [math]::Max($target * 0.9, $target - 1) } else { $target * 0.98 }
    $status = if ($locked -and $begin -and $null -eq $days -and -not ($end -and ($nowUtc - $end).TotalDays -gt 1)) { 'Evidence lock, not checked' }
              elseif ($null -eq $days -and -not $begin) { if ($cam -and "$($cam.RecordingEnabled)" -eq 'False') { 'Recording switched off' } else { 'No recordings' } }
              elseif ($end -and ($nowUtc - $end).TotalDays -gt 1) { 'Nothing in 24 hours' }
              elseif ($target -le 0) { 'No target' }
              elseif ($days -ge $enough) { 'Meets target' }
              elseif ($null -ne $age -and $age -lt $target -and $days -ge $age - 1) { 'New camera, on track' }
              else { 'Short of target' }
    [pscustomobject][ordered]@{
        Camera             = $c.Name
        'Recording server' = $c.RecorderName
        Storage            = $c.RecordingStorageName
        'Target days'      = $target
        'Oldest recording' = $(if ($begin) { $begin.ToLocalTime().ToString('yyyy-MM-dd HH:mm') } else { '' })
        'Newest recording' = $(if ($end) { $end.ToLocalTime().ToString('yyyy-MM-dd HH:mm') } else { '' })
        'Days kept'        = $days
        'Evidence lock'    = $(if ($locked) { 'Yes' } else { '' })
        'Used GB'          = [math]::Round($used, 2)
        Status             = $status
    }
}
$rows = @($rows)
$short = @($rows | Where-Object { $_.Status -eq 'Short of target' })
$none = @($rows | Where-Object { $_.Status -in 'No recordings', 'Recording switched off' })
$stopped = @($rows | Where-Object { $_.Status -eq 'Nothing in 24 hours' })
"Cameras: $($rows.Count). Meeting the retention target: $(@($rows | Where-Object { $_.Status -eq 'Meets target' }).Count). Short: $($short.Count). Nothing recorded in the last 24 hours: $($stopped.Count). No recordings: $($none.Count)."
$dated = @($cams.Values | Where-Object { $d = Pick $_ @('CreatedDate'); $d -is [datetime] -and $d.Year -ge 2000 }).Count
if ($dated -or -not $cams.Count) { 'A camera added less than its target ago counts as on track while it still has everything since it was added. After a cleared database a camera shows as short until enough time has passed.' }
else { 'XProtect did not say when these cameras were added, so a camera added less than its target ago shows as short too, until enough time has passed.' }
$locks = @($rows | Where-Object { $_.'Evidence lock' }).Count
if ($locks) { "Cameras with an evidence lock: $locks. Their days kept leave out older footage that only the lock keeps." }
elseif (-not $all[0].PSObject.Properties['HasEvidenceLock']) { 'Note: this MilestonePSTools version counts footage kept by an evidence lock, so a camera with a lock can look better than it is. Version 25.2.61 or later leaves it out.' }
$unchecked = @($rows | Where-Object { $_.Status -eq 'Evidence lock, not checked' })
if ($unchecked) { "Not checked, because XProtect did not give their oldest recording without the lock: $(@($unchecked | ForEach-Object { $_.Camera }) -join ', ')." }
Save-Csv $rows 'retention-check'
if ($short -or $none -or $stopped) {
    ''
    'Cameras short of their target, or with nothing recorded lately'
    Show-Table (@($short) + @($stopped) + @($none) | Sort-Object -Property 'Days kept', Camera)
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
