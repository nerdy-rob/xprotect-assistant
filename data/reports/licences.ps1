# XProtect gives year 1 for a date it does not have, and year 9999 for never.
function Format-Expiry($d) {
    if ("$d" -and $d -isnot [datetime]) { try { $d = [datetime]::Parse("$d", [Globalization.CultureInfo]::InvariantCulture) } catch { return "$d" } }
    if ($d -isnot [datetime] -or $d.Year -lt 2000) { 'Not given' } elseif ($d.Year -ge 9000) { 'Never' } else { $d.ToString('yyyy-MM-dd') }
}
$info = $null; try { $info = Get-VmsLicenseInfo } catch { }
$sys = $null; try { $sys = Get-VmsSystemLicense } catch { }
if ($info) {
    "Product: $(Pick $info @('DisplayName', 'Name'))"
    "Software licence code: $(Pick $info @('Slc'))   Care level: $(Pick $info @('CareLevel'))"
}
if ($sys) {
    $exp = Pick $sys @('Expire')
    if ($exp -is [datetime]) {
        if ($exp.Year -lt 2000) { 'Licence expiry: not given by XProtect' }
        elseif ($exp.Year -ge 9000) { 'Licence expiry: none (perpetual)' }
        else { "Licence expiry: $($exp.ToString('yyyy-MM-dd')) ($([int]($exp - (Get-Date)).TotalDays) days from now)" }
    }
    try {
        $dates = $sys.ExpirationDateTimes
        if ($dates -and $dates.Count) {
            ''
            'Expiry dates'
            Show-Table ($dates.GetEnumerator() | ForEach-Object {
                $d = $_.Value
                [pscustomobject][ordered]@{ Item = "$($_.Key)"; Expires = Format-Expiry $d
                    'Days left' = $(if ($d -is [datetime] -and $d.Year -ge 2000 -and $d.Year -lt 9000) { [int]($d - (Get-Date)).TotalDays } else { '' }) }
            })
        }
    } catch { }
}

$ov = @(); try { $ov = @(Get-VmsLicenseOverview | Where-Object { $_ }) } catch { "Note: licence overview not available: $($_.Exception.Message)" }
$items = @()
$view = foreach ($o in $ov) {
    $type = Pick $o @('LicenseType', 'DisplayName')
    $act = "$(Pick $o @('Activated'))"
    $used = $null; $total = $null
    if ($act -match '^\s*(\d+)\s+out\s+of\s+(\d+)') { $used = [double]$Matches[1]; $total = [double]$Matches[2] }
    elseif ($act -match '^\s*(\d+)\s*$') { $used = [double]$Matches[1] }
    if ($null -ne $used) { $items += [ordered]@{ label = "$type"; used = $used; total = $total } }
    [pscustomobject][ordered]@{ 'Licence type' = $type; Activated = $act }
}
if ($view) { ''; 'Licences in use (all sites)'; Show-Table $view -Csv 'licence-overview' }

$det = @(); try { $det = @(Get-VmsLicenseDetails | Where-Object { $_ }) } catch { }
if ($det) {
    $dv = foreach ($d in $det) {
        [pscustomobject][ordered]@{
            'Licence type'              = Pick $d @('LicenseType', 'DisplayName')
            Activated                   = Pick $d @('Activated')
            'Changes without activation' = Pick $d @('ChangesWithoutActivation')
            'In grace'                  = Pick $d @('InGrace')
            'Grace expired'             = Pick $d @('GraceExpired')
            'Not licensed'              = Pick $d @('NotLicensed')
            'First grace expiry'        = $(if ("$(Pick $d @('FirstGraceExpirationDate'))") { Format-Expiry (Pick $d @('FirstGraceExpirationDate')) } else { '' })
        }
    }
    ''
    'Licence details (this site)'
    Show-Table $dv -Csv 'licence-details'
    $warn = @($dv | Where-Object { [int]("0" + "$($_.'In grace')" -replace '\D','') -gt 0 -or [int]("0" + "$($_.'Grace expired')" -replace '\D','') -gt 0 -or [int]("0" + "$($_.'Not licensed')" -replace '\D','') -gt 0 })
    if ($warn) { "Attention: $(($warn | ForEach-Object { $_.'Licence type' }) -join ', ') have devices in grace, past grace or not licensed." }
    else { 'No devices are in grace or unlicensed.' }
}
if ($items) {
    Save-Chart ([ordered]@{ kind = 'capacity'; title = 'Licences activated vs available'; unit = 'licences'; items = @($items)
        notes = @('Bars turn amber above 75% and red above 90% of the licences you own.') }) '1-licences'
}
