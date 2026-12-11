$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$WarningPreference = 'SilentlyContinue'   # MilestonePSTools warns per camera with no recordings; reports say it themselves

# First non-empty property out of a list of possible names (property names differ between versions)
function Pick($o, [string[]]$names) {
    if ($null -eq $o) { return $null }
    foreach ($n in $names) {
        $p = $o.PSObject.Properties[$n]
        if ($p -and $null -ne $p.Value -and "$($p.Value)" -ne '') { return $p.Value }
    }
    return $null
}

function Save-Chart($chart, [string]$name) {
    $json = ConvertTo-Json -InputObject $chart -Depth 6 -Compress
    [System.IO.File]::WriteAllText((Join-Path $env:XPA_OUT_DIR "$name.chart.json"), $json, (New-Object System.Text.UTF8Encoding($false)))
}

# Bar chart of how often each value occurs
function New-CountChart([string]$title, [string]$unit, $values, [int]$top = 25) {
    $groups = @($values | ForEach-Object { if ($null -eq $_ -or "$_" -eq '') { '(unknown)' } else { "$_" } } |
        Group-Object | Sort-Object -Property @{ Expression = 'Count'; Descending = $true }, Name)
    $items = @($groups | Select-Object -First $top | ForEach-Object { [ordered]@{ label = $_.Name; value = $_.Count } })
    $notes = @()
    if ($groups.Count -gt $top) { $notes += "Showing the top $top of $($groups.Count)." }
    [ordered]@{ kind = 'bar'; title = $title; unit = $unit; items = $items; notes = $notes }
}

function Test-IsLocal([string]$hostName) {
    if (-not $hostName) { return $true }
    $short = ($hostName -split '\.')[0]
    $names = @($env:COMPUTERNAME, 'localhost', '127.0.0.1')
    try { $names += [System.Net.Dns]::GetHostEntry('').HostName } catch { }
    return [bool]($names | Where-Object { $_ -and ($_ -ieq $hostName -or $_ -ieq $short) })
}

# Inputs picked in the page arrive in $P (the app defines it before this block)
if (-not (Get-Variable -Name P -Scope Script -ErrorAction SilentlyContinue)) { $P = @{} }

# Recording servers to report on: the one picked in the page, or none (= all)
function Get-ScopeRecorders {
    if ($P.recorder) { return @(Get-VmsRecordingServer -Id $P.recorder) }
    return @()
}

function Get-ReportFolder {
    $dir = Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'XProtect Assistant\Reports'
    New-Item -ItemType Directory -Path $dir -Force | Out-Null
    return $dir
}

# Prints a table. With -Csv, also saves every row as <name>.csv in $env:XPA_OUT_DIR, which the page
# offers as a download (the on-screen table may be cut at $max rows; the CSV never is).
function Show-Table($rows, [int]$max = 500, [string]$Csv) {
    $rows = @($rows)
    if ($Csv -and $rows.Count) { Save-Csv $rows $Csv }
    $rows | Select-Object -First $max | Format-Table -AutoSize | Out-String -Width 260
    if ($rows.Count -gt $max) { "(showing the first $max of $($rows.Count) rows; the CSV download has them all)" }
}

function Save-Csv($rows, [string]$name) {
    if (-not $env:XPA_OUT_DIR) { return }
    $path = Join-Path $env:XPA_OUT_DIR ("$name.csv")
    @($rows) | Export-Csv -Path $path -NoTypeInformation -Encoding UTF8
}
