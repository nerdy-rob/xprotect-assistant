# Camera names against a pattern (* any text, # one digit, ? one character), and names that two cameras share
$rx = '^' + (-join @(($P.pattern -replace '\*+', '*').ToCharArray() | ForEach-Object {
    switch ("$_") { '*' { '.*' } '#' { '[0-9]' } '?' { '.' } default { [regex]::Escape("$_") } } })) + '$'
$map = Get-HardwareMap
$cams = @(Get-VmsCamera -EnableFilter All | Where-Object { $_ })
$count = @{}   # keys are not case-sensitive
foreach ($c in $cams) { $count[$c.Name] = 1 + [int]$count[$c.Name] }
$rows = @(foreach ($c in $cams) {
    $hw = Get-HardwareOf $c $map
    if (-not $hw) { continue }
    [pscustomobject][ordered]@{ Camera = $c.Name; 'Fits the pattern' = $(if ($c.Name -match $rx) { 'Yes' } else { 'No' })
        'Same name as another' = $(if ($count[$c.Name] -gt 1) { 'Yes' } else { 'No' }); Enabled = $c.Enabled
        Hardware = $hw.Hardware.Name; 'Recording server' = $hw.Recorder.Name }
})
if (-not $rows) { 'No cameras found.'; return }
$misfit = @($rows | Where-Object { $_.'Fits the pattern' -eq 'No' })
$twice = @($rows | Where-Object { $_.'Same name as another' -eq 'Yes' })
"Cameras: $($rows.Count). Not matching '$($P.pattern)': $($misfit.Count). Sharing a name with another camera: $($twice.Count)."
$sorted = @($rows | Sort-Object -Property @{ Expression = { $_.'Fits the pattern' -eq 'Yes' -and $_.'Same name as another' -eq 'No' } }, @{ Expression = { Get-NaturalKey $_.Camera } })
Save-Csv $sorted 'naming-check'
if ($misfit -or $twice) {
    ''; 'Names to look at'
    Show-Table ($sorted | Where-Object { $_.'Fits the pattern' -eq 'No' -or $_.'Same name as another' -eq 'Yes' })
    'To rename several cameras at once, use the action Rename cameras by pattern.'
} else { ''; 'Every camera name fits the pattern and is used once.' }
Save-Chart ([ordered]@{ kind = 'bar'; title = 'Camera names'; unit = 'cameras'; notes = @(); items = @(
    [ordered]@{ label = 'Fits the pattern'; value = $rows.Count - $misfit.Count }, [ordered]@{ label = 'Does not fit'; value = $misfit.Count }, [ordered]@{ label = 'Name used more than once'; value = $twice.Count }) }) '1-names'
