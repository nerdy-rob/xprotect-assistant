<#
.SYNOPSIS
    Runs an XProtect Assistant quick report on a schedule (Windows Task Scheduler).

.DESCRIPTION
    Creates a scheduled task named "XProtect Assistant - Report - <report>" that runs run_report.py with the app's
    Python environment. Each run saves report.html, output.txt and the report's CSV files in
    Documents\XProtect Assistant\Reports\Scheduled (or -OutFolder).

    The task runs as you, only while you are signed in, because the saved XProtect connection
    profile is encrypted for your Windows account. Connect once in the app before scheduling.

    Creating or removing a task can need administrator rights (always on a domain controller). The
    script then asks for them once; the task itself still runs as you, without administrator rights.

.EXAMPLE
    schedule_report.bat -Report health -At 07:30 -Every Weekdays
.EXAMPLE
    schedule_report.bat -Report retention -At 06:00 -Every Weekly
.EXAMPLE
    schedule_report.bat -List
.EXAMPLE
    schedule_report.bat -Report health -Remove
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
    [Parameter(ParameterSetName = 'List', Mandatory)] [switch]$List,
    # Set by the script itself when it re-runs elevated, so the task still belongs to the original user
    [Parameter(ParameterSetName = 'Add')] [string]$ForUser,
    # Set when the script re-runs itself elevated: keeps its window open at the end so the result can be read
    [switch]$Elevated
)
$ErrorActionPreference = 'Stop'
# Tasks go in the root folder: creating a task folder needs administrator rights, the root folder does not.
$taskPath = '\'
$prefix = 'XProtect Assistant - Report - '
$app = $PSScriptRoot
$bound = $PSBoundParameters
$me = [Security.Principal.WindowsIdentity]::GetCurrent()
$isAdmin = ([Security.Principal.WindowsPrincipal]$me).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
if (-not $ForUser) { $ForUser = $me.Name }

# Re-runs this script with administrator rights, passing the same options (and who the task is for).
function Invoke-Elevated {
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    foreach ($k in $bound.Keys) {
        $v = $bound[$k]
        if ($v -is [switch]) { if ($v) { $argList += "-$k" } }
        elseif ($v -is [array]) { $argList += "-$k"; $argList += (($v | ForEach-Object { "`"$_`"" }) -join ',') }
        else { $argList += "-$k"; $argList += "`"$v`"" }
    }
    if (-not $bound.ContainsKey('ForUser') -and -not $Remove) { $argList += @('-ForUser', "`"$ForUser`"") }
    $argList += '-Elevated'
    Write-Host 'Windows needs administrator rights to change scheduled tasks here. Asking now...' -ForegroundColor Yellow
    $p = Start-Process powershell.exe -Verb RunAs -ArgumentList $argList -Wait -PassThru
    exit $p.ExitCode
}

if ($List) {
    $tasks = @(Get-ScheduledTask -TaskPath $taskPath -ErrorAction SilentlyContinue | Where-Object { $_.TaskName -like "$prefix*" })
    if (-not $tasks) { 'No scheduled reports.'; return }
    $tasks | ForEach-Object {
        $info = $_ | Get-ScheduledTaskInfo
        $never = $info.LastTaskResult -eq 267011 -or $info.LastRunTime.Year -lt 2000   # Windows' "has not run yet"
        [pscustomobject]@{ Report = $_.TaskName.Substring($prefix.Length); State = $_.State
            'Last run' = $(if ($never) { 'not run yet' } else { $info.LastRunTime })
            'Last result' = $(if ($never) { '' } elseif ($info.LastTaskResult -eq 0) { 'OK' } else { "error $($info.LastTaskResult)" })
            'Next run' = $info.NextRunTime }
    } | Format-Table -AutoSize
    return
}

$name = "$prefix$Report"
if ($Remove) {
    try { Unregister-ScheduledTask -TaskName $name -TaskPath $taskPath -Confirm:$false -ErrorAction Stop }
    catch {
        if (-not $isAdmin -and $_.Exception.Message -match 'denied') { Invoke-Elevated }
        throw
    }
    "Removed the scheduled task '$name'."
    if ($Elevated) { Read-Host 'Press Enter to close' | Out-Null }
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
# Runs as the user who scheduled it, signed in, without administrator rights (RunLevel Limited)
$principal = New-ScheduledTaskPrincipal -UserId $ForUser -LogonType Interactive -RunLevel Limited
$settings = New-ScheduledTaskSettingsSet -StartWhenAvailable -ExecutionTimeLimit (New-TimeSpan -Hours 1) -MultipleInstances IgnoreNew
try {
    $null = Register-ScheduledTask -TaskName $name -TaskPath $taskPath -Action $action -Trigger $trigger -Principal $principal -Settings $settings -Force -ErrorAction Stop
} catch {
    if (-not $isAdmin -and $_.Exception.Message -match 'denied') { Invoke-Elevated }
    throw
}
"Scheduled '$Report' $($Every.ToLower()) at $At as $ForUser."
"Results: $(if ($OutFolder) { $OutFolder } else { 'Documents\XProtect Assistant\Reports\Scheduled' })"
"Run it now to test:  Start-ScheduledTask -TaskName '$name'"
if ($Elevated) { Read-Host 'Press Enter to close' | Out-Null }
