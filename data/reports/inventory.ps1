$rs = @(Get-ScopeRecorders); if (-not $rs) { $rs = @(Get-VmsRecordingServer) }
$rows = foreach ($r in $rs) {
    foreach ($h in @($r | Get-VmsHardware | Where-Object { $_ })) {
        $s = $null; try { $s = Get-HardwareSetting -Hardware $h } catch { }
        $drv = $null; try { $drv = Get-VmsHardwareDriver -Hardware $h | Select-Object -First 1 } catch { }
        $cams = 0; try { $cams = @($h | Get-VmsCamera).Count } catch { }
        [pscustomobject][ordered]@{
            Hardware           = $h.Name
            'Recording server' = $r.Name
            Model              = $(if (Pick $s @('DetectedModelName')) { Pick $s @('DetectedModelName') } else { Pick $h @('Model') })
            Address            = "$($h.Address)"
            MAC                = Pick $s @('MacAddress', 'MACAddress', 'Mac')
            'Serial number'    = Pick $s @('SerialNumber', 'Serial')
            Firmware           = Pick $s @('FirmwareVersion', 'Firmware')
            Driver             = Pick $drv @('Name', 'DisplayName')
            Brand              = Pick $drv @('GroupName')
            Enabled            = $h.Enabled
            Cameras            = $cams
        }
    }
}
$rows = @($rows)
if (-not $rows) { 'No hardware found.'; return }
"Hardware devices: $($rows.Count), cameras on them: $(($rows | Measure-Object -Property Cameras -Sum).Sum)."
Show-Table ($rows | Sort-Object -Property 'Recording server', Hardware) -Csv 'hardware-inventory'
Save-Chart (New-CountChart 'Hardware per recording server' 'devices' @($rows | ForEach-Object { $_.'Recording server' })) '1-per-recorder'
Save-Chart (New-CountChart 'Firmware versions (model and firmware)' 'devices' @($rows | ForEach-Object { if ($_.Firmware) { "$($_.Model) $($_.Firmware)".Trim() } })) '2-firmware'
