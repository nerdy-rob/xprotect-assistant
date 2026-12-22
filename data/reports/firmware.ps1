# Hardware grouped by brand, model and firmware, to see where one model runs several firmware versions
$map = Get-HardwareMap
$cams = @{}
foreach ($c in @(Get-VmsCamera -EnableFilter All | Where-Object { $_ })) { $hw = Get-HardwareOf $c $map; if ($hw) { $cams["$($hw.Hardware.Id)"] = 1 + [int]$cams["$($hw.Hardware.Id)"] } }
$rows = @(foreach ($x in @($map.Values)) {
    $h = $x.Hardware
    $s = $null; try { $s = Get-HardwareSetting -Hardware $h } catch { }
    $brand = $null; try { $brand = (Get-VmsHardwareDriver -Hardware $h | Select-Object -First 1).GroupName } catch { }
    $model = "$(Pick $h @('Model'))"
    if (-not $brand -and $model) { $brand = ($model -split '\s+')[0] }
    [pscustomobject]@{ Name = $h.Name; Brand = "$brand"; Model = $model; Firmware = "$(Pick $s @('FirmwareVersion', 'Firmware'))".Trim(); Cameras = [int]$cams["$($h.Id)"] }
})
if (-not $rows) { 'No hardware found.'; return }
$versions = @{}
foreach ($g in @($rows | Group-Object -Property Brand, Model)) { $versions["$($g.Group[0].Brand)|$($g.Group[0].Model)"] = @($g.Group | ForEach-Object { $_.Firmware } | Where-Object { $_ } | Sort-Object -Unique).Count }
$view = @($rows | Group-Object -Property Brand, Model, Firmware | ForEach-Object {
    $f = $_.Group[0]
    [pscustomobject][ordered]@{ Brand = $f.Brand; Model = $f.Model; Firmware = $(if ($f.Firmware) { $f.Firmware } else { '(not known)' }); Devices = $_.Count
        Cameras = [int]($_.Group | Measure-Object -Property Cameras -Sum).Sum; 'Versions of this model' = $versions["$($f.Brand)|$($f.Model)"]
        'Hardware names' = (@($_.Group | ForEach-Object { $_.Name } | Sort-Object) -join '; ') }
} | Sort-Object -Property Brand, Model, Firmware)
$mixed = @($versions.Values | Where-Object { $_ -gt 1 }).Count
"Hardware devices: $($rows.Count), models: $($versions.Count). Models with more than one firmware version: $mixed. Firmware not known: $(@($rows | Where-Object { -not $_.Firmware }).Count) device(s)."
Save-Csv $view 'models-and-firmware'
if ($mixed) { ''; 'Models with more than one firmware version'; Show-Table ($view | Where-Object { $_.'Versions of this model' -gt 1 } | Select-Object Brand, Model, Firmware, Devices, 'Hardware names') }
''
'All models and firmware versions (the CSV also has the hardware names)'
Show-Table ($view | Select-Object Brand, Model, Firmware, Devices, Cameras)
Save-Chart (New-CountChart 'Devices by model and firmware' 'devices' @($rows | ForEach-Object { "$($_.Model) $(if ($_.Firmware) { $_.Firmware } else { '(not known)' })".Trim() })) '1-firmware'
