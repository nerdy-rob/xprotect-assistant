# Who is connected to XProtect now, as the Event Server knows it. A name looks like "DOMAIN\user  (10.0.0.5)".
# The question can go unanswered, or a name can come back empty, for a moment after connecting (both seen on XProtect
# 2026 R2). So ask again before giving up.
$sessions = $null; $problem = $null
foreach ($try in 1..3) {
    try { $sessions = @(Get-WhoIsOnline -Timeout 10 -ErrorAction Stop | Where-Object { $_ }) } catch { $problem = $_; continue }
    if (-not @($sessions | Where-Object { -not "$($_.IdentityName)".Trim() })) { break }
    Start-Sleep -Seconds 1
}
if ($null -eq $sessions) { "Could not ask who is logged in: $($problem.Exception.Message)"; 'The Event Server answers this question. Check that its service is running.'; return }
$found = foreach ($s in $sessions) {
    $text = "$($s.IdentityName)".Trim(); $from = ''
    if ($text -match '^(.*?)\s*\(([^()]*)\)$') { $text = $Matches[1].Trim(); $from = $Matches[2].Trim() }
    # Windows' own service accounts, and computer accounts (which end with $)
    $service = $text -match '\$$|^(NT AUTHORITY|NT SERVICE)\\|^(SYSTEM|NETWORK SERVICE|LOCAL SERVICE)$'
    [pscustomobject]@{ User = $(if ($text) { $text } else { '(no name)' }); From = $from; Kind = $(if (-not $text) { 'Unknown' } elseif ($service) { 'Service' } else { 'User' }) }
}
$rows = @(@($found) | Where-Object { $_ } | Group-Object -Property User, From | ForEach-Object {
    [pscustomobject][ordered]@{ User = $_.Group[0].User; 'Connected from' = $_.Group[0].From; Kind = $_.Group[0].Kind; Connections = $_.Count }
} | Sort-Object -Property @{ Expression = { $_.Kind }; Descending = $true }, User, 'Connected from')
if (-not $rows) { 'Nobody is connected.'; return }
$people = @($rows | Where-Object { $_.Kind -eq 'User' })
"Users connected now: $(@($people | Select-Object -ExpandProperty User -Unique).Count), from $(@($people | Select-Object -ExpandProperty 'Connected from' -Unique).Count) address(es)."
'One program can have several connections, and this app is one of them. XProtect services that run under a user account are listed as users.'
Show-Table $rows -Csv 'logged-in-now'
