Get-VmsRecordingServer | Sort-Object Name | ForEach-Object { "XPA_OPT|$($_.Id)|$($_.Name)" }
