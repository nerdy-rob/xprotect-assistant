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
