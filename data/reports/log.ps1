$hours = [int]$P.hours; if ($hours -le 0) { $hours = 24 }
$type = if ($P.logtype) { $P.logtype } else { 'System' }
$start = (Get-Date).AddHours(-$hours)

# From 2026 R1, XProtect keeps its logs in VictoriaLogs on the management server and Get-VmsLog has nothing to read.
# Milestone says its ports must not be opened to other computers. So the question is asked on the management server
# itself: directly when this is that computer, otherwise through Windows remote management.
# 2026 R2 has a port for each log. 2026 R1 can have one port, 9428, with all three logs in it: then $shared is asked there.
$maxEntries = 5000
$ask = {
    param($port, $question, $shared)
    $ProgressPreference = 'SilentlyContinue'
    $mark = ''
    try { $r = Invoke-WebRequest -UseBasicParsing -Method Post -Uri "http://127.0.0.1:$port/select/logsql/query" -Body $question -TimeoutSec 120 -ErrorAction Stop }
    catch {
        # An answer that is an error, or a port that all logs share already, is not a missing port.
        if ($port -eq 9428 -or $_.Exception.Response) { throw }
        $mark = "XPA_SHARED`n"; $question.query = $shared
        $r = Invoke-WebRequest -UseBasicParsing -Method Post -Uri 'http://127.0.0.1:9428/select/logsql/query' -Body $question -TimeoutSec 120 -ErrorAction Stop
    }
    $mark + [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
}
# The first field that has one of the names, whatever its capitals, spaces and signs. Then one that ends with it.
function Pick-Field($o, [string[]]$names) {
    $fields = @($o.PSObject.Properties | Where-Object { "$($_.Value)" -ne '' } | ForEach-Object { [pscustomobject]@{ Key = ($_.Name -replace '[^A-Za-z0-9]', '').ToLower(); Value = $_.Value } })
    foreach ($n in $names) { foreach ($f in $fields) { if ($f.Key -eq $n) { return $f.Value } } }
    foreach ($n in $names) { foreach ($f in $fields) { if ($f.Key.EndsWith($n)) { return $f.Value } } }
}
$version = $null; try { $version = [version]"$((Get-VmsManagementServer).Version)" } catch { }
$note = ''
$newLog = $version -and $version -ge [version]'26.1'
if ($newLog) {
    $server = ''; try { $server = [string](Get-VmsSite).FQID.ServerId.ServerHostname } catch { }
    if (-not $server) { $server = [string](Get-VmsManagementServer).Name }
    $port = @{ System = 9428; Audit = 9429; Rules = 9430 }[$type]
    # The logs' names in the "Log type" field, by how they begin: System, Audit, Rule. (i: capitals do not matter.)
    $kind = @{ System = 'system'; Audit = 'audit'; Rules = 'rule' }[$type]
    $shared = '"Log type":i(' + $kind + '*) or FilterLogType:i(' + $kind + '*)'
    $all = if ($type -eq 'System' -and $version -lt [version]'26.2') { '* !"Log type":i(audit*) !"Log type":i(rule*) !FilterLogType:i(audit*) !FilterLogType:i(rule*)' } else { '*' }
    $question = @{ query = $all; start = $start.ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'); end = (Get-Date).ToUniversalTime().ToString('yyyy-MM-ddTHH:mm:ssZ'); limit = "$maxEntries" }
    try {
        $text = if (Test-IsLocal $server) { & $ask $port $question $shared }
                else { Invoke-Command -ComputerName $server -ScriptBlock $ask -ArgumentList $port, $question, $shared -SessionOption (New-PSSessionOption -OpenTimeout 20000) -ErrorAction Stop }
    } catch {
        "Could not read the $type log on ${server}: $(Get-RemoteReadProblem $_ $server)."
        if (Test-IsLocal $server) { "XProtect 2026 R1 and later keep the logs in VictoriaLogs. Check that its Windows services are running on this computer." }
        else { "XProtect 2026 R1 and later keep the logs in VictoriaLogs on the management server, which only answers on that computer. Run XProtect Assistant there, or turn on Windows remote management (WinRM) on $server with your Windows account as an administrator." }
        return
    }
    $text = "$text"; $isShared = $text.StartsWith('XPA_SHARED')
    if ($isShared) { $text = $text.Substring(10) }
    $unread = 0; $seen = [ordered]@{}
    $rows = foreach ($line in @($text -split "`n" | Where-Object { $_.Trim() })) {
        try { $l = ConvertFrom-Json $line } catch { $unread++; continue }
        if ("$(Pick-Field $l @('logtype', 'filterlogtype'))" -match '^(system|audit|rule)' -and $Matches[1] -ne $kind) { continue }
        foreach ($p in $l.PSObject.Properties) { $seen[$p.Name] = 1 }
        $time = $l._time
        if ($time -isnot [datetime]) { $d = [datetimeoffset]::MinValue; $time = if ([datetimeoffset]::TryParse("$time", [Globalization.CultureInfo]::InvariantCulture, 'AssumeUniversal', [ref]$d)) { $d.LocalDateTime } else { $null } }
        [pscustomobject][ordered]@{
            Time     = $(if ($time) { $time.ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss') } else { '' })
            Level    = Pick-Field $l @('loglevel', 'severitytext', 'severity', 'level')
            Category = Pick-Field $l @('category', 'eventtype', 'audittype', 'sourcetype')
            Source   = Pick-Field $l @('sourcename', 'resourcename', 'sourcetype', 'servicename')
            User     = Pick-Field $l @('user', 'username')
            Message  = "$(Pick-Field $l @('messagetext', 'description', 'msg', 'message'))" -replace '\s+', ' '
        }
    }
    $rows = @($rows | Sort-Object -Property Time -Descending)
    if ($rows.Count -ge $maxEntries) { $note = " Only the newest $maxEntries are read; choose a shorter period to see the rest." }
    if ($unread) { $note += " $unread could not be understood." }
    if ($rows -and -not @($rows | Where-Object { $_.Category -or $_.Source })) { $note += " No category or source was found in them. Their fields: $(@($seen.Keys) -join ', ')." }
} else {
    $logs = @()
    try { $logs = @(Get-VmsLog -LogType $type -StartTime $start -EndTime (Get-Date) -ErrorAction Stop | Where-Object { $_ }) }
    catch { "Could not read the $type log: $($_.Exception.Message)"; return }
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
}
$rows = @($rows)
"$type log, last $hours hours: $($rows.Count) entries.$note"
# The defaults, so nobody takes a missing entry for proof that nothing happened
if ($type -eq 'Audit') { 'By default XProtect only writes logins here. What users viewed, played back or exported is there only if user access logging is on (Management Client: Tools > Options > Server Logs).' }
if ($type -eq 'System') { 'By default XProtect only writes errors here. Warnings and information are there only if that is set (Management Client: Tools > Options > Server Logs).' }
if (-not $rows) {
    if ($newLog) {
        ''
        if ($isShared) {
            "The $type log has no service of its own on ${server} (port $port does not answer), and the shared one on port 9428 has no $type entries for this period."
            if ($version -ge [version]'26.2') { "XProtect 2026 R2 normally has one for each log: check that all the VictoriaLogs services are running on $server." }
        }
        'If you expected entries:'
        "- XProtect keeps them for a limited time, by default 30 days for the audit log and 7 days for the others."
        "- The logs may be sent to another log system. Then they are not kept here. That is set by logs_endpoint in C:\Program Files\Milestone\OpenTelemetry collector\config.yaml on $server."
    }
    return
}
# From 2026 R1 the level can be trusted. Words such as "stopped" are also in every normal restart, once per camera.
$problems = @($rows | Where-Object { "$($_.Level)" -match 'Error|Warn|Critical|Fatal' -or (-not ($newLog -and $_.Level) -and "$($_.Message)" -match 'fail|error|denied|lost|stopp') })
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
