# The time in each camera's live picture against this computer's clock
$offBy = 5
$map = Get-HardwareMap
$cams = @(Get-VmsCamera -EnableFilter Enabled | Where-Object { $_ -and (Get-HardwareOf $_ $map) } | Sort-Object -Property @{ Expression = { Get-NaturalKey $_.Name } })
if (-not $cams) { 'No enabled cameras found.'; return }
$rows = @(foreach ($c in $cams) {
    $diff = $null; $why = ''
    try {
        $s = @(Get-Snapshot -Camera $c -Live -LiveTimeoutMS 4000 -ErrorAction Stop)[0]
        $now = (Get-Date).ToUniversalTime()
        $t = Pick $s @('BeginTime', 'EndTime')
        if ($t -is [datetime] -and $t.Year -ge 2000) {
            if ($t.Kind -eq [DateTimeKind]::Unspecified) { $t = [datetime]::SpecifyKind($t, [DateTimeKind]::Utc) }
            $diff = [math]::Round(($t.ToUniversalTime() - $now).TotalSeconds, 1)
        } else { $why = 'No live picture, or no time in it' }
    } catch { $why = $_.Exception.Message.Split([Environment]::NewLine)[0] }
    [pscustomobject][ordered]@{
        Camera = $c.Name; 'Recording server' = (Get-HardwareOf $c $map).Recorder.Name; 'Difference (s)' = $diff
        State = $(if ($null -eq $diff) { 'Not checked' } elseif ([math]::Abs($diff) -gt $offBy) { "Off by more than $offBy s" } else { 'OK' }); Why = $why
    }
})
$off = @($rows | Where-Object { $_.State -like 'Off*' }); $un = @($rows | Where-Object { $_.State -eq 'Not checked' })
"Cameras: $($rows.Count). Off by more than $offBy seconds: $($off.Count). Not checked: $($un.Count)."
'A minus means the picture is behind the clock of this computer, so check that clock first. A camera that sends only a few pictures a minute can look late without its clock being wrong.'
''
Show-Table ($rows | Sort-Object -Property @{ Expression = { switch -Wildcard ($_.State) { 'Off*' { 0 } 'Not*' { 1 } default { 2 } } } }, @{ Expression = { -[math]::Abs([double]$_.'Difference (s)') } }) -Csv 'camera-clocks'
Save-Chart (New-CountChart 'Camera clocks' 'cameras' @($rows | ForEach-Object { $_.State })) '1-clocks'
