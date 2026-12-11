$cam = Get-VmsCamera -Id $P.camera
$from = [datetime]$P.from; $to = [datetime]$P.to
if ($to -le $from) { 'The end time must be after the start time.'; return }
$keep = [int]$P.keepdays
$lock = Add-EvidenceLock -Header $P.header -Description 'Created from XProtect Assistant' -CameraIds @($cam.Id) -FootageFrom $from -FootageTo $to -RetentionType UserDefined -ExpireDate (Get-Date).AddDays($keep)
"Done: evidence lock '$($P.header)' added on '$($cam.Name)' for $($from.ToString('yyyy-MM-dd HH:mm')) to $($to.ToString('yyyy-MM-dd HH:mm')), kept for $keep days."
if ($lock) { "Result: $(Pick $lock @('Status'))$(if (@($lock.FaultDevices).Count) { '. Devices that could not be locked: ' + (@($lock.FaultDevices) -join ', ') })" }
