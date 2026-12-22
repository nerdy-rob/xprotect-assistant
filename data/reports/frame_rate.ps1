# Drivers name the setting differently: FPS, Frame rate, MaxFPS...
$fpsKey = '^(fps|framerate|framespersecond|maxfps|maxframerate)$'
$inv = [Globalization.CultureInfo]::InvariantCulture
function ConvertTo-Number($v) { $x = 0.0; if ([double]::TryParse("$v".Replace(',', '.'), [Globalization.NumberStyles]::Float, $inv, [ref]$x)) { return $x }; return $null }

$fps = ConvertTo-Number $P.fps
if ($null -eq $fps -or $fps -le 0 -or $fps -gt 1000) { "'$($P.fps)' is not a frame rate. Type a number such as 12 or 7.5."; return }
$cams = @(Get-ActionCameras)
if (-not $cams) { 'No enabled cameras match, so there is nothing to change.'; return }

# Every camera is checked before anything changes: one that cannot take the value stops the whole action
$plan = @(); $problems = @(); $same = 0
foreach ($c in $cams) {
    try { $streams = @(if ($P.streams -eq 'recorded') { $c | Get-VmsCameraStream -Recorded -ErrorAction Stop } else { $c | Get-VmsCameraStream -Enabled -ErrorAction Stop }) }
    catch { $problems += "$($c.Name): its streams could not be read ($($_.Exception.Message))"; continue }
    $found = $false
    foreach ($s in @($streams | Where-Object { $_ })) {
        foreach ($key in @($s.Settings.Keys | Where-Object { ("$_" -replace '[^A-Za-z]', '') -match $fpsKey })) {
            $found = $true
            $info = @($s.ValueTypeInfo[$key] | Where-Object { $_ })
            $limit = @{}; foreach ($i in $info) { if ("$($i.Name)" -match '^(Min|Max|Step)Value$') { $limit["$($i.Name)"] = ConvertTo-Number $i.Value } }
            $options = @($info | Where-Object { "$($_.Name)" -notmatch '^(Min|Max|Step)Value$' })
            $new = $fps.ToString($inv)
            if ($options) {
                $hit = @($options | Where-Object { (ConvertTo-Number $_.Name) -eq $fps -or (ConvertTo-Number $_.Value) -eq $fps })
                if (-not $hit) { $problems += "$($c.Name), $($s.Name): takes $(@($options | ForEach-Object { $_.Name }) -join ', ')"; continue }
                $new = "$($hit[0].Name)"
            } elseif (($null -ne $limit.MinValue -and $fps -lt $limit.MinValue) -or ($null -ne $limit.MaxValue -and $fps -gt $limit.MaxValue)) {
                $problems += "$($c.Name), $($s.Name): takes $($limit.MinValue) to $($limit.MaxValue)"; continue
            } elseif ($limit.StepValue -ge 1 -and $fps -ne [math]::Floor($fps)) {
                $problems += "$($c.Name), $($s.Name): takes whole numbers only"; continue
            }
            $old = "$($s.Settings[$key])"
            if ($old -eq $new -or (ConvertTo-Number $old) -eq $fps) { $same++; continue }
            $plan += [pscustomobject]@{ Camera = $c; Stream = $s; Key = "$key"; Old = $old; New = $new }
        }
    }
    if (-not $found) { $problems += "$($c.Name): no frame rate among its stream settings" }
}
if ($problems) { "Nothing will be changed, because $($problems.Count) of the settings checked cannot take $($P.fps) frames a second:"; $problems | ForEach-Object { "  $_" }; ''; 'Choose another frame rate, or narrow down the cameras.'; return }
if (-not $plan) { "Every stream already runs at $($P.fps) frames a second."; return }
$planId = Get-PlanId @($plan | ForEach-Object { "$($_.Camera.Id)|$($_.Stream.Name)|$($_.Key)|$($_.Old)|$($_.New)" })
if ($P.preview) {
    "$($plan.Count) stream(s) on $(@($plan | ForEach-Object { "$($_.Camera.Id)" } | Sort-Object -Unique).Count) camera(s) will be changed$(if ($same) { "; $same already have this frame rate" }):"
    Show-Table ($plan | Select-Object @{ n = 'Camera'; e = { $_.Camera.Name } }, @{ n = 'Stream'; e = { $_.Stream.Name } }, @{ n = 'FPS now'; e = { $_.Old } }, @{ n = 'New FPS'; e = { $_.New } }) 2000
    'Lower frame rates use less storage and bandwidth; higher ones use more, so recordings may be kept for a shorter time.'
    "XPA_PLAN|$planId"
    return
}
Assert-Plan $planId
$done = 0; $failed = @()
foreach ($x in $plan) {
    $what = "$($x.Camera.Name), $($x.Stream.Name)"
    try {
        $x.Stream | Set-VmsCameraStream -Settings @{ $x.Key = $x.New } -Confirm:$false -ErrorAction Stop
        $now = "$(@($x.Camera | Get-VmsCameraStream -Name $x.Stream.Name)[0].Settings[$x.Key])"
        if ($now -ne $x.New -and (ConvertTo-Number $now) -ne $fps) { throw "XProtect still shows $now" }
        $done++; "${what}: $($x.Old) -> $now"
    } catch { $failed += "${what}: $($_.Exception.Message)" }
}
''
"Changed: $done of $($plan.Count)."
if ($failed) { Write-Error ("Not changed: " + ($failed -join '; ')) -ErrorAction Continue; exit 1 }
