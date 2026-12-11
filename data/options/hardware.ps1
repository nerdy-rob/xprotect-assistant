foreach ($r in @(Get-VmsRecordingServer | Sort-Object Name)) {
    foreach ($h in @($r | Get-VmsHardware | Sort-Object Name)) { "XPA_OPT|$($h.Id)|$($h.Name)  ($($r.Name))" }
}
