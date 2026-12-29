# The time in each camera's live picture against this computer's clock. A picture that is only old is not a wrong clock.
$offBy = 5; $waitFor = 20   # seconds
$map = Get-HardwareMap
$cams = @(Get-VmsCamera -EnableFilter Enabled | Where-Object { $_ -and (Get-HardwareOf $_ $map) } | Sort-Object -Property @{ Expression = { Get-NaturalKey $_.Name } })
if (-not $cams) { 'No enabled cameras found.'; return }
# The time in one live picture, how far that is from this computer's clock, and when it was asked for
function Get-PictureTime($Camera) {
    $s = @(Get-Snapshot -Camera $Camera -Live -LiveTimeoutMS 4000 -ErrorAction Stop)[0]
    $now = (Get-Date).ToUniversalTime()
    $t = Pick $s @('BeginTime', 'EndTime')
    if ($t -isnot [datetime] -or $t.Year -lt 2000) { return }
    if ($t.Kind -eq [DateTimeKind]::Unspecified) { $t = [datetime]::SpecifyKind($t, [DateTimeKind]::Utc) }
    $t = $t.ToUniversalTime()
    [pscustomobject]@{ Time = $t; Now = $now; Diff = ($t - $now).TotalSeconds }
}
$found = @{}   # camera id -> Diff and Why
$behind = @(foreach ($c in $cams) {
    try {
        $p = Get-PictureTime $c
        if (-not $p) { $found["$($c.Id)"] = @{ Why = 'No live picture, or no time in it' } }
        elseif ($p.Diff -ge -$offBy) { $found["$($c.Id)"] = @{ Diff = $p.Diff } }
        else { @{ Camera = $c; First = $p.Time; Asked = $p.Now } }
    } catch { $found["$($c.Id)"] = @{ Why = $_.Exception.Message.Split([Environment]::NewLine)[0] } }
})
# Behind: the clock, or only an old picture. XProtect hands out the last full picture it has, which can be 10 seconds old
# or more, so wait for the next one and judge that. A few cameras at a time, to ask each of them often enough.
for ($i = 0; $i -lt $behind.Count; $i += 8) {
    $wait = @($behind[$i..([math]::Min($i + 7, $behind.Count - 1))])
    foreach ($w in $wait) { $w.Asked = $null }
    $end = (Get-Date).AddSeconds($waitFor)
    while ($wait.Count -and (Get-Date) -lt $end) {
        foreach ($w in $wait) {
            try { $n = Get-PictureTime $w.Camera } catch { continue }
            if (-not $n) { continue }
            if ($n.Time -ne $w.First -and $w.Asked) {
                # It came at some moment since the last look, so it can be that much older than now.
                $gap = ($n.Now - $w.Asked).TotalSeconds
                $found["$($w.Camera.Id)"] = @{ Diff = [math]::Max($n.Diff, [math]::Min($n.Diff + $gap, 0)) }
            }
            $w.First = $n.Time; $w.Asked = $n.Now
        }
        $wait = @($wait | Where-Object { -not $found["$($_.Camera.Id)"] })
        if ($wait.Count) { Start-Sleep -Milliseconds 500 }
    }
    foreach ($w in $wait) { $found["$($w.Camera.Id)"] = @{ Why = "No new picture in $waitFor seconds, so its clock cannot be told" } }
}
$rows = @(foreach ($c in $cams) {
    $f = $found["$($c.Id)"]
    $diff = $(if ($null -ne $f.Diff) { [math]::Round($f.Diff, 1) })
    [pscustomobject][ordered]@{
        Camera = $c.Name; 'Recording server' = (Get-HardwareOf $c $map).Recorder.Name; 'Difference (s)' = $diff
        State = $(if ($null -eq $diff) { 'Not checked' } elseif ([math]::Abs($diff) -gt $offBy) { "Off by more than $offBy s" } else { 'OK' }); Why = "$($f.Why)"
    }
})
$off = @($rows | Where-Object { $_.State -like 'Off*' }); $un = @($rows | Where-Object { $_.State -eq 'Not checked' })
"Cameras: $($rows.Count). Off by more than $offBy seconds: $($off.Count). Not checked: $($un.Count)."
'A minus means the picture''s time is behind the clock of this computer, so check that clock first.'
'The recording server corrects the times of a camera whose clock is far off, so a wrong clock in the camera itself may not show here.'
if ($off.Count -gt 1 -and $off.Count -eq $rows.Count - $un.Count) { 'Every camera that could be checked is off, so the clock of this computer or of the recording server is the likely cause.' }
''
Show-Table ($rows | Sort-Object -Property @{ Expression = { switch -Wildcard ($_.State) { 'Off*' { 0 } 'Not*' { 1 } default { 2 } } } }, @{ Expression = { -[math]::Abs([double]$_.'Difference (s)') } }) -Csv 'camera-clocks'
Save-Chart (New-CountChart 'Camera clocks' 'cameras' @($rows | ForEach-Object { $_.State })) '1-clocks'
