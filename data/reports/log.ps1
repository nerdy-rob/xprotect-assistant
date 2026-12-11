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
