# Motion detection settings for every camera (each camera's motion detection object, read with
# Get-VmsCameraMotion). Disabled cameras are listed too, marked as such.
$cams = @(Get-VmsCamera -EnableFilter All | Sort-Object Name)
if ($P.recorder) {
    $rs = Get-VmsRecordingServer -Id $P.recorder
    $cams = @($rs | Get-VmsHardware | Get-VmsCamera -EnableFilter All | Sort-Object Name)
}
if (-not $cams) { 'No cameras found.'; return }

$rows = foreach ($c in $cams) {
    $m = $null; $err = $null
    try { $m = $c | Get-VmsCameraMotion -ErrorAction Stop } catch { $err = $_.Exception.Message }
    $state = if ($m) { if ($m.Enabled) { 'On' } else { 'Off' } } else { 'Unknown' }
    [pscustomobject][ordered]@{
        Camera          = $c.Name
        CameraEnabled   = [bool]$c.Enabled
        MotionDetection = $state
        # ManualSensitivityEnabled is a true/false switch: show the manual value when it is on, otherwise Automatic.
        Sensitivity     = if (-not $m) { $null } elseif ($m.ManualSensitivityEnabled) { Pick $m @('ManualSensitivity', 'Sensitivity') } else { 'Automatic' }
        Threshold       = Pick $m @('Threshold')
        KeyframesOnly   = Pick $m @('KeyframesOnly')
        Acceleration    = Pick $m @('HardwareAccelerationMode')
        Note            = if ($err) { "Could not read: $err" } elseif (-not $c.Enabled) { 'Camera is disabled' } else { $null }
    }
}
$rows = @($rows)
$on = @($rows | Where-Object MotionDetection -eq 'On').Count
$off = @($rows | Where-Object MotionDetection -eq 'Off')
$unknown = @($rows | Where-Object MotionDetection -eq 'Unknown').Count
"Motion detection is on for $on of $($rows.Count) cameras."
if ($off) { "Off on: " + (($off | ForEach-Object Camera) -join ', ') }
if ($unknown) { "Could not read the setting on $unknown camera(s); see the Note column." }
''
Show-Table $rows -Csv 'motion-detection'
Save-Chart (New-CountChart 'Motion detection' 'cameras' @($rows | ForEach-Object { $_.MotionDetection })) '1-motion'
