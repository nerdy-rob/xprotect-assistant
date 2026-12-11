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
