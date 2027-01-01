# Until when Milestone Care runs, and whether this XProtect version should be updated. The Care dates are read twice: with
# Milestone's new .NET SDK (by the app itself, started as a small helper) and with MilestonePSTools, which also steps in
# when the new SDK gives no answer.
# Milestone's lifecycle dates, from https://www.milestonesys.com/xprotect-product-lifecycle.md: version, released,
# discontinued (3 years), terminated (4 years). Add new versions here.
$listDate = '2027-01-01'
$versions = @(
    @('26.2', '2026-10-27', '2029-10-27', '2030-10-27'), @('26.1', '2026-04-28', '2029-04-28', '2030-04-28')
    @('25.3', '2025-10-28', '2028-10-28', '2029-10-28'), @('25.2', '2025-06-10', '2028-06-10', '2029-06-10'), @('25.1', '2025-03-18', '2028-03-18', '2029-03-18')
    @('24.2', '2024-11-07', '2027-11-07', '2028-11-07'), @('24.1', '2024-06-25', '2027-06-25', '2028-06-25')
    @('23.3', '2023-11-14', '2026-11-14', '2027-11-14'), @('23.2', '2023-06-20', '2026-06-20', '2027-06-20'), @('23.1', '2023-03-07', '2026-03-07', '2027-03-07')
    @('22.3', '2022-10-11', '2025-10-11', '2026-10-11'), @('22.2', '2022-06-14', '2025-06-14', '2026-06-14'), @('22.1', '2022-03-08', '2025-03-08', '2026-03-08')
    @('21.2', '2021-10-27', '2024-10-27', '2025-10-27'), @('21.1', '2021-06-29', '2024-06-29', '2025-06-29')
)
$soon = 90
$today = (Get-Date).Date

# Asks the app's helper, which uses Milestone's .NET SDK. The sign-in token goes to it through its input, never to a
# command line, a file or the screen.
function Read-WithSdk {
    if (-not $env:XPA_APP -or -not (Test-Path -LiteralPath $env:XPA_APP)) { throw 'the helper was not found' }
    $logins = @(Get-LoginSettings | Where-Object { $_ })
    $site = ''; try { $site = "$((Get-VmsSite).FQID.ServerId.Id)" } catch { }
    $login = @($logins | Where-Object { $site -and "$($_.Guid)" -eq $site })[0]
    if (-not $login -and $logins.Count -eq 1) { $login = $logins[0] }
    $token = "$($login.IdentityTokenCache.Token)" -replace '^Bearer\s+', ''
    if (-not $token -or -not $login.Uri) { throw 'this connection has no sign-in token for it' }
    $start = New-Object System.Diagnostics.ProcessStartInfo $env:XPA_APP, '--licence-dates'
    $start.UseShellExecute = $false; $start.CreateNoWindow = $true
    $start.RedirectStandardInput = $true; $start.RedirectStandardOutput = $true
    $helper = [System.Diagnostics.Process]::Start($start)
    try {
        $helper.StandardInput.WriteLine("$($login.Uri)"); $helper.StandardInput.WriteLine($token); $helper.StandardInput.Close()
        $answer = $helper.StandardOutput.ReadToEndAsync()
        if (-not $answer.Wait(75000)) { throw 'it did not answer in time' }
    } finally { if (-not $helper.HasExited) { if (-not $helper.WaitForExit(2000)) { $helper.Kill() } }; $helper.Dispose() }
    $got = ConvertFrom-Json $answer.Result
    if ($got.error) { throw $got.error }
    return $got
}
# A date as XProtect writes it, as a day; other words (Unrestricted, N/A) stay as they are.
function Read-Day($value) {
    if ($value -is [datetime]) { $d = $value } else {
        $at = [datetimeoffset]::MinValue
        if ("$value" -notmatch '^\d{4}-\d\d-\d\d' -or -not [datetimeoffset]::TryParse("$value", [Globalization.CultureInfo]::InvariantCulture, 'AssumeUniversal', [ref]$at)) { return "$value".Trim() }
        $d = $at.UtcDateTime
    }
    if ($d.Year -lt 2000) { '' } elseif ($d.Year -ge 9000) { 'Unrestricted' } else { $d.ToString('yyyy-MM-dd') }
}
function ConvertTo-Row($p) {
    [pscustomobject][ordered]@{
        Product = "$(Pick $p @('product', 'DisplayName', 'ProductDisplayName', 'Name'))"; 'Licence expires' = Read-Day (Pick $p @('ExpirationDate'))
        'Care Plus until' = Read-Day (Pick $p @('CarePlus')); 'Care Premium until' = Read-Day (Pick $p @('CarePremium'))
    }
}

$sdk = $null; $sdkProblem = ''
try { $sdk = Read-WithSdk } catch { $e = $_.Exception; while ($e.InnerException) { $e = $e.InnerException }; $sdkProblem = ("$($e.Message)" -replace '\s+', ' ').Trim().TrimEnd('.') }
$old = @(); $oldProblem = ''
try { $old = @(Get-VmsLicensedProducts | Where-Object { $_ } | ForEach-Object { ConvertTo-Row $_ }) } catch { $oldProblem = ("$($_.Exception.Message)" -replace '\s+', ' ').Trim() }
$new = @(if ($sdk) { $sdk.products | Where-Object { $_ } | ForEach-Object { ConvertTo-Row $_ } })
$rows = if ($new) { $new } else { $old }
$flat = { param($list) (@($list | ForEach-Object { ($_.PSObject.Properties | ForEach-Object { "$($_.Value)" }) -join '|' } | Sort-Object) -join "`n") }

# ---- the version
$ms = Get-VmsManagementServer
$version = "$($ms.Version)"
$key = if ($version -match '^(\d+\.\d+)') { $Matches[1] } else { '' }
function Get-ReleaseName([string]$v) { if ($v -match '^(2\d)\.(\d)$') { "20$($Matches[1]) R$($Matches[2])" } else { $v } }
$newest = @($versions | Where-Object { [datetime]$_[1] -le $today })[0]
$mine = @($versions | Where-Object { $_[0] -eq $key })[0]
$state = if (-not $key) { 'Not known' }
    elseif (-not $mine) { if ([version]$key -gt [version]$versions[0][0]) { 'Newer than this app knows' } elseif ([version]$key -lt [version]$versions[-1][0]) { 'Terminated' } else { 'Not known' } }
    elseif ([datetime]$mine[3] -le $today) { 'Terminated' } elseif ([datetime]$mine[2] -le $today) { 'Discontinued' } elseif ($mine[0] -eq $newest[0]) { 'Newest version' } else { 'In support' }
$behind = $state -in 'Terminated', 'Discontinued', 'In support'
$newestName = Get-ReleaseName $newest[0]

# ---- Care, of the XProtect product itself
$main = @($rows | Where-Object { $_.Product -match '^(Milestone )?XProtect (Corporate|Expert|Professional|Express|Essential|Enterprise)' })[0]
if (-not $main) { $main = @($rows | Where-Object { $_.'Care Plus until' -match '^\d' })[0] }
if (-not $main) { $main = @($rows)[0] }
$free = "$($main.Product)" -match 'Essential'
$test = "$($main.Product)" -match '\b(Test|Trial|Demo)\b'
$until = @($main.'Care Plus until', $main.'Care Premium until' | Where-Object { $_ -match '^\d{4}-' } | Sort-Object -Descending)[0]
$days = if ($until) { [int]([datetime]$until - $today).TotalDays }
$care = if (-not $main) { 'Not known' } elseif ($until) { if ($days -lt 0) { 'Ended' } elseif ($days -le $soon) { 'Ends soon' } else { 'Active' } }
    elseif (@($main.'Care Plus until', $main.'Care Premium until') -contains 'Unrestricted') { 'Active' } else { 'None' }

"XProtect version: $(Get-ReleaseName $key) ($version)   State: $state"
if ($mine) { "Released $($mine[1]). Discontinued from $($mine[2]), terminated from $($mine[3]) in Milestone's lifecycle." }
elseif ($state -eq 'Terminated') { "Older than $(Get-ReleaseName $versions[-1][0]), so past the four years of Milestone's lifecycle." }
"Newest version: $newestName, released $($newest[1])"
if ($main) {
    "Milestone Care for $($main.Product): $(switch ($care) {
        'None' { if ($free) { 'not part of this free product' } else { 'none' } }
        'Ended' { "ended on $until, $(-$days) days ago" }
        default { if ($until) { "$care, until $until ($days days from now)" } else { 'active, without an end date' } } })"
    if ("$($main.'Licence expires')" -match '^\d{4}-') {
        $left = [int]([datetime]$main.'Licence expires' - $today).TotalDays
        "This licence itself $(if ($left -lt 0) { "expired on $($main.'Licence expires')" } else { "expires on $($main.'Licence expires') ($left days from now)" })."
    }
} else { 'Milestone Care: not known, XProtect gave no licensed products.' }
''
'Advice'
$active = $care -in 'Active', 'Ends soon'
if ($behind) {
    $why = switch ($state) { 'Terminated' { 'This version is past the end of its lifecycle. ' } 'Discontinued' { 'This version is in the last year of its lifecycle. ' } default { '' } }
    if ($active) { "- ${why}Update to XProtect $newestName. Milestone Care includes new versions$(if ($care -eq 'Ends soon') { ", so do it before Care ends on $until" })." }
    elseif ($free) { "- ${why}Update to XProtect $newestName." }
    elseif ($care -eq 'Not known') { "- ${why}Update to XProtect $newestName. Check first that Milestone Care is active, because it includes new versions." }
    elseif ($test -and $care -eq 'None') { "- ${why}This is a test licence without Milestone Care. Ask Milestone or your reseller for a licence for XProtect $newestName." }
    else { "- ${why}Arrange Milestone Care with your Milestone reseller first, because it includes new versions. Then update to XProtect $newestName." }
} elseif ($state -eq 'Newest version') { '- No update needed: this is the newest version in the list of this app.' }
else { "- Compare this version with Milestone's lifecycle page." }
if ($care -eq 'Ends soon') { "- Renew Milestone Care before $until." }
elseif (-not $behind -and $care -eq 'None' -and $test) { '- This is a test licence without Milestone Care, so there is nothing to renew.' }
elseif (-not $behind -and $care -in 'Ended', 'None' -and -not $free) { "- $(if ($care -eq 'Ended') { 'Renew' } else { 'Arrange' }) Milestone Care with your Milestone reseller, so the next versions are included." }
"The version dates are from $listDate$(if (($today - [datetime]$newest[1]).TotalDays -gt 200) { ', and a newer version may be out by now' }). See https://www.milestonesys.com/xprotect-product-lifecycle.md"
''
if ($rows) { 'Licensed products'; Show-Table $rows -Csv 'care-dates' }
if ($new) {
    "Read with Milestone's new .NET SDK."
    if ($oldProblem) { "MilestonePSTools could not read the dates to compare: $oldProblem" }
    elseif ($old -and (& $flat $new) -eq (& $flat $old)) { 'MilestonePSTools gives the same dates.' }
    else { 'MilestonePSTools gives other dates, so check them in the Management Client:'; Show-Table $old -Csv 'care-dates-milestonepstools' }
} else {
    "Milestone's new .NET SDK could not read the dates: $(if ($sdkProblem) { $sdkProblem } else { 'it gave no products' }).$(if ($old) { ' They were read with MilestonePSTools instead.' })"
    if ($oldProblem) { "MilestonePSTools could not read them either: $oldProblem" }
}
