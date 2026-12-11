$url = "$($P.url)".Trim()
if ($url -notmatch '^https?://[^\s"<>]+$') { 'The page address must start with http:// or https:// and have no spaces. Nothing was changed.'; return }
$groupName = "$($P.group)".Trim(); $viewName = "$($P.view)".Trim()
# Views cannot sit directly in a top-level view group (the level roles get permissions on), so the view goes
# into a child group of the same name: <group> > <group> > <view> in Smart Client.
$top = @(Get-VmsViewGroup | Where-Object { $_.DisplayName -eq $groupName }) | Select-Object -First 1
$sub = if ($top) { @(Get-VmsViewGroup -Parent $top | Where-Object { $_.DisplayName -eq $groupName }) | Select-Object -First 1 }
if ($sub -and @(Get-VmsView -ViewGroup $sub | Where-Object { $_.DisplayName -eq $viewName }).Count) {
    "A view named '$viewName' already exists in '$groupName'. Nothing was changed; choose another view name, or change that view in Smart Client."
    return
}
if ($top) { "Using the existing view group '$groupName'." }
else { $top = New-VmsViewGroup -Name $groupName -Description 'Created by XProtect Assistant'; "Created the view group '$groupName'." }
if (-not $sub) { $sub = New-VmsViewGroup -Name $groupName -Parent $top }
$view = New-VmsView -ViewGroup $sub -Name $viewName -Columns 1 -Rows 1
# One HTML page tile. renderingEngine 1 is the Edge (WebView2) engine, which the page needs; the Smart Client
# navigation bar is hidden because the page has its own.
$id = [guid]::NewGuid().ToString()
$u = [System.Security.SecurityElement]::Escape($url)
$item = '<viewitem id="' + $id + '" displayname="' + [System.Security.SecurityElement]::Escape($viewName) + '" shortcut="" ' +
        'type="VideoOS.RemoteClient.Plugin.HtmlViewItem.HtmlViewItem, VideoOS.RemoteClient.Plugin.HtmlViewItem">' +
        '<iteminfo url="' + $u + '" scaling="0" addscript="False" hidenavigationbar="True" />' +
        '<properties><property name="renderingEngine" value="1" /></properties></viewitem>'
$view | Set-VmsView -ViewItemDefinition @($item) -Confirm:$false
# Read it back from the server to confirm what was saved
$after = Get-VmsView -Id $view.Id
$saved = @($after.ViewItemChildItems)
$savedUrl = if ($saved.Count) { ([xml]$saved[0].ViewItemDefinitionXml).viewitem.iteminfo.url }
if ($saved.Count -eq 1 -and $savedUrl -eq $url) {
    "Done: view '$($after.DisplayName)' (1x1) in '$groupName' shows $url."
    "In Smart Client it is under $groupName > $groupName > $viewName. Users see it if their role has access to the '$groupName' view group (set in Management Client under Client > View groups)."
} else {
    "The view '$($after.DisplayName)' was created, but reading it back did not show the page address. Check it in Smart Client setup mode."
}
