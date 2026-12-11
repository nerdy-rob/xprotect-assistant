foreach ($l in @(Get-EvidenceLock -PageSize 1000 | Where-Object { $_ })) {
    $id = "$(Pick $l @('Id', 'ObjectId'))"
    $from = Pick $l @('StartTime', 'FootageFrom', 'TimeBegin')
    if ($id) { "XPA_OPT|$id|$(Pick $l @('Header', 'Name'))$(if ($from -is [datetime]) { '  (' + $from.ToLocalTime().ToString('yyyy-MM-dd HH:mm') + ')' })" }
}
