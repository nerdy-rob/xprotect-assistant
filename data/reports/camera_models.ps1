$hw = @(Get-VmsHardware)
if (-not $hw) { 'No enabled hardware found.'; return }

$rows = foreach ($h in $hw) {
    $brand = $null
    try { $brand = (Get-VmsHardwareDriver -Hardware $h | Select-Object -First 1).GroupName } catch { }
    $model = Pick $h @('Model')
    if (-not $brand -and $model) { $brand = ($model -split '\s+')[0] }
    $camCount = 0
    try { $camCount = @($h | Get-VmsCamera).Count } catch { }
    [pscustomobject][ordered]@{ Hardware = $h.Name; Brand = $brand; Model = $model; Cameras = $camCount; Address = [string]$h.Address }
}
$rows = @($rows)

"Hardware devices: $($rows.Count), cameras on them: $(($rows | Measure-Object -Property Cameras -Sum).Sum). Brand is the driver group (for example Axis, Bosch)."
'By brand'
Show-Table ($rows | Group-Object -Property Brand | ForEach-Object {
    [pscustomobject][ordered]@{ Brand = $(if ($_.Name) { $_.Name } else { '(unknown)' }); Devices = $_.Count
        Cameras = ($_.Group | Measure-Object -Property Cameras -Sum).Sum }
} | Sort-Object -Property Cameras -Descending) -Csv 'brands'
'By model'
Show-Table ($rows | Group-Object -Property Brand, Model | ForEach-Object {
    [pscustomobject][ordered]@{ Brand = $_.Group[0].Brand; Model = $_.Group[0].Model; Devices = $_.Count
        Cameras = ($_.Group | Measure-Object -Property Cameras -Sum).Sum }
} | Sort-Object -Property Cameras -Descending) -Csv 'models'
Save-Csv ($rows | Sort-Object -Property Brand, Model, Hardware) 'hardware-list'

$byBrand = @($rows | Group-Object -Property Brand | ForEach-Object {
    [ordered]@{ label = $(if ($_.Name) { $_.Name } else { '(unknown)' }); value = [int]($_.Group | Measure-Object -Property Cameras -Sum).Sum }
} | Sort-Object -Property @{ Expression = { $_.value }; Descending = $true })
Save-Chart ([ordered]@{ kind = 'bar'; title = 'Cameras by brand'; unit = 'cameras'; items = $byBrand; notes = @() }) '1-brand'
Save-Chart (New-CountChart 'Hardware devices by model' 'devices' @($rows | ForEach-Object { if ($_.Model) { "$($_.Brand) $($_.Model)".Trim() } })) '2-model'
