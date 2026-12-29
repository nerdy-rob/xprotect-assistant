$stateNames = @{ 1 = 'New'; 4 = 'In progress'; 9 = 'On hold'; 11 = 'Closed' }
$found = Get-OpenAlarms
$open = $found.Alarms; $how = $found.How

"Open alarms: $($open.Count) ($how)"
if ($open) {
    $view = @(foreach ($a in $open) {
        $t = Pick $a @('Timestamp', 'Time')
        if ($t -is [datetime]) { $t = $t.ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss') }
        $lvl = Pick $a @('StateLevel', 'State')
        [pscustomobject][ordered]@{
            Time     = $t
            Priority = Pick $a @('PriorityName', 'Priority')
            State    = $(if (Pick $a @('StateName')) { Pick $a @('StateName') } elseif ($null -ne $lvl -and $stateNames.ContainsKey([int]$lvl)) { $stateNames[[int]$lvl] } else { $lvl })
            Alarm    = Pick $a @('Name', 'Message', 'Description')
            Source   = Pick $a @('SourceName', 'Source')
            Assigned = Pick $a @('AssignedTo', 'Owner')
            Number   = Pick $a @('LocalId')
            Message  = Pick $a @('Message', 'Description')
            Level    = $lvl
        }
    })
    # The filter picked in the page: a state, and text found in the name, message, source or number
    if ($P.state -and $P.state -ne 'open') { $view = @($view | Where-Object { "$($_.Level)" -eq $P.state }) }
    if ($P.search) {
        $view = @($view | Where-Object { "$($_.Alarm) $($_.Message) $($_.Source) $($_.Number)".IndexOf($P.search, [StringComparison]::OrdinalIgnoreCase) -ge 0 })
    }
    if ($P.search -or ($P.state -and $P.state -ne 'open')) { "Matching the filter: $($view.Count)" }
    $view = @($view | Select-Object -Property * -ExcludeProperty Level)
    if ($view) { Show-Table $view 200 -Csv 'open-alarms'
    Save-Chart (New-CountChart 'Open alarms by priority' 'alarms' @($view | ForEach-Object { $_.Priority })) '1-alarms-priority' }
}

# Alarm counts in every state (the Event Server's estimate)
try {
    $stats = @(Get-AlarmStatistics)
    if ($stats) {
        $items = @($stats | ForEach-Object {
            $n = [int]$_.Number
            [ordered]@{ label = $(if ($stateNames.ContainsKey($n)) { $stateNames[$n] } else { "State $n" }); value = [int]$_.Value }
        })
        Save-Chart ([ordered]@{ kind = 'bar'; title = 'All alarms by state'; unit = 'alarms'; items = $items
            notes = @('From Get-AlarmStatistics: estimates that the Event Server updates periodically, so they can differ slightly from the list above.') }) '2-alarms-state'
    }
} catch { "Note: alarm statistics are not available: $($_.Exception.Message)" }
