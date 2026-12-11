$cam = Get-VmsCamera -Id $P.camera
$want = ($P.state -eq 'Enable')
"Camera '$($cam.Name)' is currently $(if ($cam.Enabled) { 'enabled' } else { 'disabled' })."
if ([bool]$cam.Enabled -eq $want) { "Nothing to change$(if ([int]$P.undo -gt 0) { ', so nothing will be switched back either' })."; return }
$cam | Set-VmsCamera -Enabled $want
$after = Get-VmsCamera -Id $P.camera
"Done: '$($after.Name)' is now $(if ($after.Enabled) { 'enabled' } else { 'disabled' })."
# Tells the app to switch it back later (only read from this action, never from other scripts)
if ([int]$P.undo -gt 0 -and [bool]$after.Enabled -eq $want) {
    "XPA_UNDO|$($cam.Id)|$(if ($want) { 'Disable' } else { 'Enable' })|$([int]$P.undo)|$($cam.Name)"
}
