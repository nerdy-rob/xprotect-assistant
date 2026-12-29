# Everything that is switched off: hardware, cameras and the other kinds of devices
$map = Get-HardwareMap
$rows = @($map.Values | Where-Object { "$($_.Hardware.Enabled)" -eq 'False' } | ForEach-Object {
    [pscustomobject][ordered]@{ Kind = 'Hardware'; Name = $_.Hardware.Name; Hardware = ''; Address = "$($_.Hardware.Address)"; 'Recording server' = $_.Recorder.Name }
})
$failed = @()
foreach ($kind in 'Camera', 'Microphone', 'Speaker', 'Metadata', 'Input', 'Output') {
    # MilestonePSTools ignores the filter when the command is called by name with &, so look at each device too.
    try { $list = @(& "Get-Vms$kind" -EnableFilter All -ErrorAction Stop | Where-Object { $_ -and "$($_.Enabled)" -eq 'False' }) }
    catch { $failed += "$kind devices could not be read: $($_.Exception.Message)"; continue }
    foreach ($d in $list) {
        $hw = Get-HardwareOf $d $map
        if (-not $hw) { continue }
        $rows += [pscustomobject][ordered]@{ Kind = $kind; Name = $d.Name; Hardware = $hw.Hardware.Name; Address = "$($hw.Hardware.Address)"; 'Recording server' = $hw.Recorder.Name }
    }
}
$failed | ForEach-Object { "Note: $_" }
if (-not $rows) { 'Nothing is switched off.'; return }
"Switched off: $(@($rows | Group-Object -Property Kind | ForEach-Object { "$($_.Name) $($_.Count)" }) -join ', ')."
'Many cameras have microphones, speakers, inputs and outputs that nobody uses, so those are often switched off on purpose.'
''
Show-Table $rows -Csv 'disabled-devices'
Save-Chart (New-CountChart 'Switched off, by kind' 'devices' @($rows | ForEach-Object { $_.Kind })) '1-kinds'
