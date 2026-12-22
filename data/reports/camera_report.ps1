$all = @(Get-VmsCameraReport)
if (-not $all) { 'No cameras were returned.'; return }

$csv = Join-Path (Get-ReportFolder) ('camera-report_{0:yyyy-MM-dd_HH-mm-ss}.csv' -f (Get-Date))
$all = @($all | Select-Object -Property * -ExcludeProperty Password)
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
    'Recording switched on' = @('RecordingEnabled')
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
