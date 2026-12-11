foreach ($r in @(Get-VmsRecordingServer | Sort-Object Name)) {
    foreach ($c in @($r | Get-VmsHardware | Get-VmsCamera | Sort-Object Name)) { "XPA_OPT|$($c.Id)|$($c.Name)  ($($r.Name))" }
}
