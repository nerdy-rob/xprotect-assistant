<#
.SYNOPSIS
    Starts a training round unattended once another job on the same graphics card has finished.

.DESCRIPTION
    Looks once a minute and starts nothing until the card has been idle for -IdleMinutes in a row (-NeedMiB of its memory
    free, under 10% busy; a model server that only sits on the card does not hold the round up). With -WaitForLog, the wait only counts after that log contains -WaitForText; if the text
    never comes, a card idle for -GiveUpMinutes in a row is enough. It never stops another program.
    Then it runs train-on-windows.ps1 beside it with the options in -Round. Progress is in queue.log.
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Folder,
    [string]$WaitForLog = '',
    [string]$WaitForText = 'ALL DONE',
    [int]$NeedMiB = 10500,
    [int]$IdleMinutes = 30,
    [int]$GiveUpMinutes = 120,
    [hashtable]$Round = @{}
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path $Folder | Out-Null
function Say([string]$t) { $line = "$(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') $t"; Write-Host $line; Add-Content (Join-Path $Folder 'queue.log') $line }

Say "Waiting for the card$(if ($WaitForLog) { " and for '$WaitForText' in $WaitForLog" })"
$idle = 0; $n = 0
while ($true) {
    $smi = "$(& nvidia-smi --query-gpu=memory.free,utilization.gpu --format=csv,noheader,nounits)"
    $free = $false
    if ($LASTEXITCODE -eq 0 -and $smi -match '^\s*(\d+)\s*,\s*(\d+)') { $free = [int]$Matches[1] -ge $NeedMiB -and [int]$Matches[2] -lt 10 }
    if ($free) { $idle++ } else { $idle = 0 }
    $done = -not $WaitForLog -or ((Test-Path $WaitForLog) -and [bool](Select-String -Path $WaitForLog -Pattern $WaitForText -SimpleMatch -Quiet))
    if ($n++ % 15 -eq 0) { Say "card '$smi' (MiB free, % busy), idle for $idle min, earlier job finished: $done" }
    if (($done -and $idle -ge $IdleMinutes) -or $idle -ge $GiveUpMinutes) { break }
    Start-Sleep -Seconds 60
}
Say 'The card is free: starting the round'
& (Join-Path $PSScriptRoot 'train-on-windows.ps1') -Folder $Folder @Round
Say 'The round has ended; see train.log'
