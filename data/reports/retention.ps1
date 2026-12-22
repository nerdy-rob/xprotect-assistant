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
    $days = if ($begin) { [math]::Round([math]::Max([double]0, ($nowUtc - $begin).TotalDays), 2) } else { $null }
    $used = 0.0; [double]::TryParse("$($c.UsedSpaceInGB)", [ref]$used) | Out-Null
    $end = Pick $c @('MediaDatabaseEnd')
    if ($end -and -not ($end -is [datetime])) { $d = [datetime]::MinValue; if ([datetime]::TryParse("$end", [ref]$d)) { $end = $d } else { $end = $null } }
    if ($end) { $end = [datetime]::SpecifyKind($end, [DateTimeKind]::Utc) }
    $cam = $cams["$($c.Id)".ToLower()]
    $created = Pick $cam @('CreatedDate')
    $age = if ($created -is [datetime] -and $created.Year -ge 2000) { ($nowUtc - $created.ToUniversalTime()).TotalDays } else { $null }
    $status = if ($null -eq $days) { if ($cam -and "$($cam.RecordingEnabled)" -eq 'False') { 'Recording switched off' } else { 'No recordings' } }
              elseif ($end -and ($nowUtc - $end).TotalDays -gt 1) { 'Nothing in 24 hours' }
              elseif ($target -le 0) { 'No target' }
              elseif ($days -ge $target * 0.98) { 'Meets target' }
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
        'Used GB'          = [math]::Round($used, 2)
        Status             = $status
    }
}
$rows = @($rows)
$short = @($rows | Where-Object { $_.Status -eq 'Short of target' })
$none = @($rows | Where-Object { $_.Status -in 'No recordings', 'Recording switched off' })
$stopped = @($rows | Where-Object { $_.Status -eq 'Nothing in 24 hours' })
"Cameras: $($rows.Count). Meeting the retention target: $(@($rows | Where-Object { $_.Status -eq 'Meets target' }).Count). Short: $($short.Count). Nothing recorded in the last 24 hours: $($stopped.Count). No recordings: $($none.Count)."
'A camera added less than its target ago counts as on track while it still has everything since it was added. After a cleared database a camera shows as short until enough time has passed.'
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
