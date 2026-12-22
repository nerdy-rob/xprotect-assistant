$cams = @(Get-ActionCameras)
if (-not $cams) { 'No enabled cameras match, so there is nothing to rename.'; return }
if ($cams.Count -gt 1 -and $P.pattern -notmatch '\{(name|n)\}') { "'$($P.pattern)' would give $($cams.Count) cameras the same name. Put {n} (a number) or {name} (the old name) in it."; return }
$n = 0
$plan = @(foreach ($c in $cams) { $n++; [pscustomobject]@{ Camera = $c; Old = $c.Name; New = $P.pattern.Replace('{n}', "$n").Replace('{name}', $c.Name).Trim() } })
$wrong = @($plan | Where-Object { -not $_.New -or $_.New.Length -gt 255 })
if ($wrong) { "'$($wrong[0].Old)' cannot be renamed: the new name would be empty or longer than 255 characters."; return }
$twice = @($plan | Group-Object -Property New | Where-Object { $_.Count -gt 1 })
if ($twice) { "Two cameras would be called '$($twice[0].Name)'. Change the pattern."; return }
$ids = @($plan | ForEach-Object { "$($_.Camera.Id)" })
$taken = @(Get-VmsCamera -EnableFilter All | Where-Object { $_ -and $ids -notcontains "$($_.Id)" } | ForEach-Object { $_.Name })
$plan = @($plan | Where-Object { $_.New -cne $_.Old })
if (-not $plan) { 'Every camera already has the name this pattern gives it.'; return }
$planId = Get-PlanId @($plan | ForEach-Object { "$($_.Camera.Id)|$($_.Old)|$($_.New)" })
if ($P.preview) {
    "$($plan.Count) camera(s) will be renamed:"
    Show-Table ($plan | Select-Object @{ n = 'Name now'; e = { $_.Old } }, @{ n = 'New name'; e = { $_.New } }) 2000
    $clash = @($plan | Where-Object { $taken -contains $_.New })
    if ($clash) { "Note: $($clash.Count) of the new names are already used by other cameras, for example '$($clash[0].New)'." }
    "XPA_PLAN|$planId"
    return
}
Assert-Plan $planId
$done = 0; $failed = @()
foreach ($x in $plan) {
    try { $x.Camera | Set-VmsCamera -Name $x.New -Confirm:$false -ErrorAction Stop; $done++; "$($x.Old)  ->  $($x.New)" }
    catch { $failed += "$($x.Old): $($_.Exception.Message)" }
}
''
"Renamed: $done of $($plan.Count)."
if ($failed) { Write-Error ("Not renamed: " + ($failed -join '; ')) -ErrorAction Continue; exit 1 }
