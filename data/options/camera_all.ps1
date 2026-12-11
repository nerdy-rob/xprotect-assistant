foreach ($r in @(Get-VmsRecordingServer | Sort-Object Name)) {
    foreach ($h in @($r | Get-VmsHardware -EnableFilter All)) {
        foreach ($c in @($h | Get-VmsCamera -EnableFilter All | Sort-Object Name)) {
            "XPA_OPT|$($c.Id)|$($c.Name)  ($($r.Name))$(if (-not $c.Enabled) { '  [disabled]' })"
        }
    }
}
