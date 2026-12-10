<#
.SYNOPSIS
    Runs an XProtect Assistant quick report on a schedule (Windows Task Scheduler).

.DESCRIPTION
    Creates a scheduled task under "\XProtect Assistant\" that runs run_report.py with the app's
    Python environment. Each run saves report.html, output.txt and the report's CSV files in
    Documents\XProtect Assistant\Reports\Scheduled (or -OutFolder).

    The task runs as you, only while you are signed in, because the saved XProtect connection
    profile is encrypted for your Windows account. Connect once in the app before scheduling.

.EXAMPLE
    .\schedule_report.ps1 -Report health -At 07:30 -Every Weekdays
.EXAMPLE
    .\schedule_report.ps1 -Report retention -At 06:00 -Every Weekly
.EXAMPLE
    .\schedule_report.ps1 -List
.EXAMPLE
    .\schedule_report.ps1 -Report health -Remove
#>
[CmdletBinding(DefaultParameterSetName = 'Add')]
param(
    [Parameter(ParameterSetName = 'Add', Mandatory, Position = 0)]
    [Parameter(ParameterSetName = 'Remove', Mandatory, Position = 0)]
    [string]$Report,
    [Parameter(ParameterSetName = 'Add')] [string]$At = '07:00',
    [Parameter(ParameterSetName = 'Add')] [ValidateSet('Daily', 'Weekdays', 'Weekly')] [string]$Every = 'Daily',
    [Parameter(ParameterSetName = 'Add')] [string]$ConnectionProfile,
    [Parameter(ParameterSetName = 'Add')] [string]$OutFolder,
    [Parameter(ParameterSetName = 'Add')] [string[]]$Param,
    [Parameter(ParameterSetName = 'Remove', Mandatory)] [switch]$Remove,
    [Parameter(ParameterSetName = 'List', Mandatory)] [switch]$List
)
$ErrorActionPreference = 'Stop'
$taskPath = '\XProtect Assistant\'
$app = $PSScriptRoot

if ($List) {
    $tasks = @(Get-ScheduledTask -TaskPath $taskPath -ErrorAction SilentlyContinue)
    if (-not $tasks) { 'No scheduled reports.'; return }
    $tasks | ForEach-Object {
        $info = $_ | Get-ScheduledTaskInfo
        [pscustomobject]@{ Task = $_.TaskName; State = $_.State; 'Last run' = $info.LastRunTime; 'Last result' = $info.LastTaskResult; 'Next run' = $info.NextRunTime }
    } | Format-Table -AutoSize
    return
}

$name = "Report - $Report"
if ($Remove) {
    Unregister-ScheduledTask -TaskName $name -TaskPath $taskPath -Confirm:$false
    "Removed the scheduled task '$name'."
    return
}

$py = Join-Path $app '.venv\Scripts\pythonw.exe'          # no console window
if (-not (Test-Path $py)) { $py = Join-Path $app '.venv\Scripts\python.exe' }
if (-not (Test-Path $py)) { throw "The app's Python environment was not found ($app\.venv). Run install.bat first." }

# Check the report id and inputs now, so the task does not fail silently later
$check = & (Join-Path $app '.venv\Scripts\python.exe') (Join-Path $app 'run_report.py') --list
if (-not ($check | Where-Object { $_ -match "^$([regex]::Escape($Report))\s" })) {
    throw "Unknown report '$Report'. Reports that can be scheduled:`n$($check -join "`n")"
}

$argList = @("`"$(Join-Path $app 'run_report.py')`"", $Report)
if ($ConnectionProfile) { $argList += @('--profile', "`"$ConnectionProfile`"") }
if ($OutFolder) { $argList += @('--out', "`"$OutFolder`"") }
foreach ($p in $Param) { $argList += @('--param', "`"$p`"") }

$action = New-ScheduledTaskAction -Execute $py -Argument ($argList -join ' ') -WorkingDirectory $app
$time = [datetime]::ParseExact($At, 'HH:mm', $null)
$trigger = switch ($Every) {
    'Daily'    { New-ScheduledTaskTrigger -Daily -At $time }
    'Weekdays' { New-ScheduledTaskTrigger -Weekly -DaysOfWeek Monday, Tuesday, Wednesday, Thursday, Friday -At $time }
    'Weekly'   { New-ScheduledTaskTrigger -Weekly -DaysOfWeek Monday -At $time }
}
$principal = New-ScheduledTaskPrincipal -UserId ([Security.Principal.WindowsIdentity]::GetCurrent().Name) -LogonType Interactive
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 1) -MultipleInstances IgnoreNew
$null = Register-ScheduledTask -TaskName $name -TaskPath $taskPath -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force
"Scheduled '$Report' $($Every.ToLower()) at $At as $([Security.Principal.WindowsIdentity]::GetCurrent().Name)."
"Results: $(if ($OutFolder) { $OutFolder } else { 'Documents\XProtect Assistant\Reports\Scheduled' })"
"Run it now to test:  Start-ScheduledTask -TaskPath '$taskPath' -TaskName '$name'"
