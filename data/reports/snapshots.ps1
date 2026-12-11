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
