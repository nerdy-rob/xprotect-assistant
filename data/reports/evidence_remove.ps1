$lock = @(Get-EvidenceLock -PageSize 1000 | Where-Object { $_ -and "$(Pick $_ @('Id', 'ObjectId'))" -eq $P.lock }) | Select-Object -First 1
if (-not $lock) { 'That evidence lock was not found (it may already be gone).'; return }
"Removing evidence lock '$(Pick $lock @('Header', 'Name'))'. The footage it protected can then be deleted by normal retention."
Remove-EvidenceLock -EvidenceLockIds @($P.lock) -Force -Confirm:$false
'Done: the evidence lock was removed.'
