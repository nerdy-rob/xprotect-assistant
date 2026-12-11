$rules = @(Get-VmsRule | Where-Object { $_ })
if (-not $rules) { 'No rules found.'; return }
function RuleProp($r, [string]$k) { try { $p = $r.Properties | Where-Object { $_.Key -eq $k } | Select-Object -First 1; if ($p) { return "$($p.Value)" } } catch { }; return '' }
$rows = foreach ($r in $rules) {
    $name = RuleProp $r 'Name'; if (-not $name) { $name = "$($r.DisplayName)" }
    $en = $null; try { $en = $r.EnableProperty.Enabled } catch { }
    $always = RuleProp $r 'Always'
    [pscustomobject][ordered]@{
        Rule          = $name.Trim()
        Enabled       = $en
        'Starts on'   = RuleProp $r 'StartRuleType'
        'Time limits' = $(if ($always -eq 'True') { 'Always' } else { 'Time profile or days' })
        Actions       = (RuleProp $r 'StartActions') -replace ',', ', '
        'Stop actions' = (RuleProp $r 'StopActions') -replace ',', ', '
        Default       = ($name -like 'Default *')
        Description   = (RuleProp $r 'Description') -replace '\s+', ' '
    }
}
$rows = @($rows)
"Rules: $($rows.Count). Enabled: $(@($rows | Where-Object { "$($_.Enabled)" -eq 'True' }).Count). Built-in defaults: $(@($rows | Where-Object { $_.Default }).Count)."
Show-Table ($rows | Sort-Object -Property Default, Rule | Select-Object Rule, Enabled, 'Starts on', 'Time limits', Actions, 'Stop actions') -Csv 'rules'
Save-Chart (New-CountChart 'Rules enabled and disabled' 'rules' @($rows | ForEach-Object { if ("$($_.Enabled)" -eq 'True') { 'Enabled' } else { 'Disabled' } })) '1-enabled'
Save-Chart (New-CountChart 'What starts each rule' 'rules' @($rows | ForEach-Object { $_.'Starts on' })) '2-start'
