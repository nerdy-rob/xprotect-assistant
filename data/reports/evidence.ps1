$days = [int]$P.days; if ($days -le 0) { $days = 7 }
$names = @{}
try { foreach ($c in @(Get-VmsCamera -EnableFilter All)) { $names["$($c.Id)".ToLower()] = $c.Name } } catch { }
function DevNames($ids) { @($ids | ForEach-Object { $k = "$_".ToLower() -replace '^.*\[|\].*$', ''; if ($names[$k]) { $names[$k] } else { "$_" } }) -join ', ' }
function T($v) { if ($v -is [datetime]) { $v.ToLocalTime().ToString('yyyy-MM-dd HH:mm') } else { "$v" } }

$locks = @(); try { $locks = @(Get-EvidenceLock -PageSize 1000 -ErrorAction Stop | Where-Object { $_ }) } catch { "Note: evidence locks could not be read: $($_.Exception.Message)" }
$lockRows = foreach ($l in $locks) {
    $exp = Pick $l @('RetentionExpire', 'ExpireDate', 'Expire', 'RetentionExpireTime')
    [pscustomobject][ordered]@{
        Header    = Pick $l @('Header', 'Name')
        Cameras   = DevNames (Pick $l @('DeviceIds', 'Devices'))
        'Footage from' = T (Pick $l @('StartTime', 'FootageFrom', 'TimeBegin'))
        'Footage to'   = T (Pick $l @('EndTime', 'FootageTo', 'TimeEnd'))
        Expires   = T $exp
        'Days left' = $(if ($exp -is [datetime] -and $exp.Year -lt 9000) { [int]($exp.ToLocalTime() - (Get-Date)).TotalDays } else { '' })
        'Created by' = Pick $l @('UserName', 'User', 'CreatedBy')
        Created   = T (Pick $l @('CreateTime', 'Created', 'CreatedTime'))
        Id        = "$(Pick $l @('Id', 'ObjectId'))"
    }
}
$lockRows = @($lockRows)
"Evidence locks: $($lockRows.Count)."
if ($lockRows) { Show-Table ($lockRows | Sort-Object -Property Expires) -Csv 'evidence-locks' }

$bms = @(); try { $bms = @(Get-Bookmark -StartTime (Get-Date).AddDays(-$days) -EndTime (Get-Date) -PageSize 1000 -ErrorAction Stop | Where-Object { $_ }) } catch { "Note: bookmarks could not be read: $($_.Exception.Message)" }
$bmRows = foreach ($b in $bms) {
    $dev = Pick $b @('DeviceId'); if (-not $dev) { try { $dev = $b.GetDeviceFQID().ObjectId } catch { } }
    [pscustomobject][ordered]@{
        Time    = T (Pick $b @('TimeTrigged', 'TimeBegin', 'StartTime'))
        Camera  = DevNames @($dev)
        Header  = Pick $b @('Header', 'Name')
        User    = Pick $b @('Username', 'UserName', 'User')
        Description = "$(Pick $b @('Description'))" -replace '\s+', ' '
    }
}
$bmRows = @($bmRows)
''
"Bookmarks in the last $days days: $($bmRows.Count)."
if ($bmRows) {
    Show-Table ($bmRows | Sort-Object -Property Time -Descending) 200 -Csv "bookmarks-last-$($days)d"
    Save-Chart (New-CountChart 'Bookmarks per camera' 'bookmarks' @($bmRows | ForEach-Object { $_.Camera }) 15) '2-bookmarks'
}
if ($lockRows) {
    Save-Chart (New-CountChart 'Evidence locks by expiry' 'locks' @($lockRows | ForEach-Object {
        $d = $_.'Days left'; if ("$d" -eq '') { 'No expiry' } elseif ($d -lt 0) { 'Expired' } elseif ($d -le 30) { 'Within 30 days' } elseif ($d -le 90) { '31 to 90 days' } else { 'Over 90 days' } })) '1-locks'
}
