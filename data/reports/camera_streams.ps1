function Norm([string]$v) {
    if (-not $v) { return $null }
    $v = $v.Trim()
    $d = 0.0
    if ([double]::TryParse($v, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$d)) {
        return ([math]::Round($d, 2)).ToString([Globalization.CultureInfo]::InvariantCulture)
    }
    return $v
}
function First($o, [string[]]$names) {
    # The report says "Unavailable" when the server is not getting video right now
    foreach ($n in $names) { $v = Pick $o @($n); if ($v -and "$v".Trim() -and "$v".Trim() -ne 'Unavailable') { return "$v".Trim() } }
    return $null
}

# Main source: Get-VmsCameraReport. "Current" values are what the recording server is actually receiving
# (every driver reports them); "Configured" values are only filled in by drivers that expose the setting.
$report = @()
try { $report = @(Get-VmsCameraReport) } catch { "Note: Get-VmsCameraReport failed ($($_.Exception.Message)); reading stream settings instead." }

$rows = @()
if ($report) {
    $rows = foreach ($r in $report) {
        $source = 'recorded'
        $res = First $r @('CurrentRecordedResolution', 'ConfiguredRecordedResolution')
        $fps = First $r @('CurrentRecordedFPS', 'ConfiguredRecordedFPS')
        $codec = First $r @('CurrentRecordedCodec', 'ConfiguredRecordedCodec')
        if (-not ($res -or $fps -or $codec)) {
            $source = 'live'
            $res = First $r @('CurrentLiveResolution', 'ConfiguredLiveResolution')
            $fps = First $r @('CurrentLiveFPS', 'ConfiguredLiveFPS')
            $codec = First $r @('CurrentLiveCodec', 'ConfiguredLiveCodec')
        }
        $cfg = First $r @('ConfiguredRecordedResolution', 'ConfiguredLiveResolution')
        [pscustomobject][ordered]@{
            Camera       = First $r @('Name')
            Stream       = $source
            Resolution   = $res
            FPS          = Norm $fps
            Codec        = $codec
            'Set to'     = $(if ($cfg -and $cfg -ne $res) { $cfg } else { '' })
        }
    }
    "Cameras: $(@($rows).Count). Values are what each camera is actually sending (recorded stream, or live if not recording). 'Set to' shows the configured resolution where it differs."
}
else {
    $cams = @(Get-VmsCamera)
    if (-not $cams) { 'No enabled cameras found.'; return }
    function Find-Key($keys, [string]$exact, [string]$loose, [string]$skip = '^$') {
        $k = @($keys | Where-Object { $_ -match $exact }) + @($keys | Where-Object { $_ -match $loose -and $_ -notmatch $skip })
        return ($k | Select-Object -First 1)
    }
    $rows = foreach ($cam in $cams) {
        $streams = @()
        try { $streams = @(Get-VmsCameraStream -Camera $cam -Enabled) } catch { }
        $st = $streams | Where-Object { $_.Recorded } | Select-Object -First 1
        $use = 'recorded'
        if (-not $st) { $st = $streams | Where-Object { $_.LiveDefault } | Select-Object -First 1; $use = 'live' }
        $res = $null; $fps = $null; $codec = $null
        if ($st -and $st.Settings) {
            $keys = @($st.Settings.Keys)
            $rk = Find-Key $keys '^resolution$' 'resolution'
            $fk = Find-Key $keys '^(fps|framerate|frame ?rate)$' 'fps|frame ?rate' 'mode|keyframe|between|interval'
            $ck = Find-Key $keys '^codec$' 'codec|encoding'
            if ($rk) { $res = [string]$st.Settings[$rk] }
            if ($fk) { $fps = Norm ([string]$st.Settings[$fk]) }
            if ($ck) { $codec = [string]$st.Settings[$ck] }
        }
        [pscustomobject][ordered]@{ Camera = $cam.Name; Stream = $use; Resolution = $res; FPS = $fps; Codec = $codec }
    }
    "Cameras: $(@($rows).Count). Values are the configured stream settings (FPS and codec only where the driver exposes them)."
}

'Breakdown'
Show-Table (@($rows) | Group-Object -Property Resolution, FPS | Sort-Object -Property Count -Descending | ForEach-Object {
    [pscustomobject][ordered]@{ Resolution = $_.Group[0].Resolution; FPS = $_.Group[0].FPS; Cameras = $_.Count }
}) -Csv 'resolution-fps-summary'
'Cameras'
Show-Table (@($rows) | Sort-Object -Property Resolution, FPS, Camera) -Csv 'cameras-resolution-fps'

Save-Chart (New-CountChart 'Cameras by resolution' 'cameras' @($rows | ForEach-Object { $_.Resolution })) '1-resolution'
Save-Chart (New-CountChart 'Cameras by frame rate (FPS)' 'cameras' @($rows | ForEach-Object { $_.FPS })) '2-fps'
if (@($rows | Where-Object { $_.Codec })) {
    Save-Chart (New-CountChart 'Cameras by codec' 'cameras' @($rows | ForEach-Object { $_.Codec })) '3-codec'
}
