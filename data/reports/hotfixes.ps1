# The hotfixes that are installed on the XProtect servers, next to the newest ones Milestone has published for this version.
# XProtect has no command for either: the installed ones come from Windows' list of installed programs on each computer,
# the published ones from Milestone's public download storage.
$look = {
    $ErrorActionPreference = 'SilentlyContinue'
    foreach ($key in 'HKLM:\SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*', 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\*') {
        foreach ($i in @(Get-ItemProperty -Path $key)) {
            if ("$($i.DisplayName)" -match '^Milestone\.Hotfix\.' -or "$($i.BundleTag)" -like 'Milestone.Patch*') {
                [pscustomobject]@{ Kind = 'hotfix'; Name = "$($i.DisplayName)"; Version = "$($i.DisplayVersion)"; Parent = "$($i.ParentDisplayName)" }
            } elseif ("$($i.DisplayName)" -match '^(Milestone|XProtect)\b') {
                [pscustomobject]@{ Kind = 'product'; Name = "$($i.DisplayName)"; Version = "$($i.DisplayVersion)"; Parent = '' }
            }
        }
    }
    # A hotfix replaces program files, so their version also gives it away
    foreach ($s in @(Get-CimInstance -ClassName Win32_Service -Filter "DisplayName LIKE 'Milestone%'")) {
        if ("$($s.PathName)" -match '^\s*"?([^"]+?\.exe)') {
            $folder = Split-Path $Matches[1]
            $top = @(Get-ChildItem -LiteralPath $folder -File | Where-Object { $_.Name -match '^VideoOS\..*\.(dll|exe)$' } |
                ForEach-Object { $_.VersionInfo.FileVersion -as [version] } | Where-Object { $_ } | Sort-Object -Descending)[0]
            if ($top) { [pscustomobject]@{ Kind = 'files'; Name = "$($s.DisplayName)"; Version = "$top"; Parent = '' } }
        }
    }
    [pscustomobject]@{ Kind = 'done'; Name = ''; Version = ''; Parent = '' }
}
function Get-Letters([string]$text) { ($text -replace '[^A-Za-z0-9]', '').ToLower() }
function Read-Web([string]$uri) {
    $r = Invoke-WebRequest -UseBasicParsing -Uri $uri -TimeoutSec 30 -ErrorAction Stop
    return [Text.Encoding]::UTF8.GetString($r.RawContentStream.ToArray())
}

$version = "$((Get-VmsManagementServer).Version)"
if ($version -notmatch '^(\d+\.\d+)') { "XProtect did not give its version ($version), so the right hotfixes are not known."; return }
$release = $Matches[1]
$releaseName = if ($release -match '^(2\d)\.(\d)$') { "20$($Matches[1]) R$($Matches[2])" } else { $release }

# 1. What Milestone has published for this version
$store = 'https://milestonedownload.blob.core.windows.net/files'
$published = @{}; $offline = ''
try {
    [Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor 3072
    $next = ''; $pages = 0
    do {
        $text = Read-Web "${store}?restype=container&comp=list&prefix=Hotfixes/$release/$(if ($next) { '&marker=' + [uri]::EscapeDataString($next) })"
        $xml = [xml]$text.Substring($text.IndexOf('<'))
        foreach ($b in @($xml.SelectNodes('//Blob'))) {
            $path = $b.SelectSingleNode('Name').InnerText
            if ($path -notmatch "^Hotfixes/$([regex]::Escape($release))/([^/]+)/(?:.+/)?([^/]+)$") { continue }
            $part = $Matches[1]; $file = $Matches[2]; $key = Get-Letters $part
            $when = [datetime]::MinValue
            $null = [datetime]::TryParse("$($b.SelectSingleNode('Properties/Last-Modified').InnerText)", [Globalization.CultureInfo]::InvariantCulture, 'AdjustToUniversal', [ref]$when)
            if (-not $published[$key]) { $published[$key] = [pscustomobject]@{ Part = ($part -creplace '(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])', ' '); Code = ''; Build = $null; Made = ''; Notes = ''; Installer = $null; File = ''; Full = $null; All = @{}; Seen = $false } }
            $p = $published[$key]
            if ($file -match '^Milestone\.Hotfix\.(\d{12})\.([A-Z]+)\.(\d+\.\d+\.\d+\.\d+)\.exe$') {
                $build = [version]$Matches[3]; $p.All["$build"] = $Matches[1].Substring(0, 8)
                if (-not $p.Build -or $build -gt $p.Build) { $p.Build = $build; $p.Code = $Matches[2]; $p.Made = $Matches[1]; $p.Notes = "$store/" + (($path -replace '\.exe$', '.ReleaseNotes.txt') -replace ' ', '%20') }
            } elseif ($file -match '\.(exe|msi|zip)$' -and $file -notmatch '^Milestone\.Hotfix\.' -and (-not $p.Installer -or $when -gt $p.Installer)) { $p.Installer = $when; $p.File = "$store/" + ($path -replace ' ', '%20') }
        }
        $m = $xml.SelectSingleNode('//NextMarker'); $next = if ($m) { $m.InnerText } else { '' }
        $pages++
    } while ($next -and $pages -lt 20)
    # Some parts come as a whole new installer. The checksum file next to it has its version.
    foreach ($p in @($published.Values | Where-Object { $_.File -and -not $_.Build })) {
        try { if ((Read-Web "$($p.File).SHA.txt") -match '(?m)^\s*Version\s*:\s*(\d+\.\d+\.\d+(?:\.\d+)?)') { $p.Full = [version]$Matches[1] } } catch { }
    }
} catch { $offline = ("$($_.Exception.Message)" -replace '\s+', ' ').Trim() }

# 2. What is installed, on each computer
$rows = @(); $unread = @(); $read = 0
$recs = @(Get-VmsRecordingServer | Where-Object { $_ })
$hosts = @(Get-XProtectHosts)
foreach ($h in $hosts) {
    try {
        $found = @(if (Test-IsLocal $h.Host) { & $look } else { Invoke-Command -ComputerName $h.Host -ScriptBlock $look -SessionOption (New-PSSessionOption -OpenTimeout 20000) -ErrorAction Stop })
        if (-not @($found | Where-Object { $_.Kind -eq 'done' })) { throw 'the answer was not complete' }
    } catch {
        $unread += "$($h.Host) ($($h.Role)): $(Get-RemoteReadProblem $_ $h.Host)"
        $rows += [pscustomobject][ordered]@{ Server = $h.Host; Part = $h.Role; State = 'Not known'; Installed = ''; Newest = ''; Published = ''; 'Release notes' = ''; Download = '' }
        continue
    }
    $read++
    $fixes = @($found | Where-Object { $_.Kind -eq 'hotfix' }); $used = @()
    $seen = @{}
    foreach ($i in @($found | Where-Object { $_.Kind -eq 'product' })) {
        $name = Get-Letters $i.Name
        $keys = @($published.Keys | Where-Object { $name.Contains($_) })
        # Without a published hotfix only the server programs are worth a line
        if (-not $keys -and $i.Name -notmatch '\b(Server|Gateway|Management Client)\b') { continue }
        $key = if ($keys) { $keys[0] } else { $name }
        if ($seen[$key]) { continue }; $seen[$key] = $true
        $p = $published[$key]; if ($p) { $p.Seen = $true }
        $mine = @($fixes | Where-Object { ($_.Parent -and (Get-Letters $_.Parent) -eq $name) -or ($p -and $p.Code -and $_.Name -match "^Milestone\.Hotfix\.\d+\.$($p.Code)\.") })
        $used += $mine
        $have = $null
        foreach ($f in $mine) {
            $v = if ($f.Name -match '\.(\d+\.\d+\.\d+\.\d+)$') { [version]$Matches[1] } else { $f.Version -as [version] }
            if ($v -and "$v".StartsWith("$release.") -and (-not $have -or $v -gt $have)) { $have = $v }
        }
        $own = $i.Version -as [version]
        $files = @($found | Where-Object { $_.Kind -eq 'files' -and $name.Contains((Get-Letters $_.Name)) } | ForEach-Object { $_.Version -as [version] } | Where-Object { $_ -and "$_".StartsWith("$release.") } | Sort-Object -Descending)[0]
        $newest = if ($p) { $p.Build }
        $state = if ($own -and "$($own.Major).$($own.Minor)" -ne $release) { 'Other version' }
            elseif ($offline) { if ($have) { 'Installed' } else { 'None found' } }
            elseif ($newest -and $have) { if ($have -ge $newest) { 'Up to date' } else { 'Newer hotfix out' } }
            elseif ($mine) { 'Check by hand' }
            elseif ($newest -and $files -and $files.Build -gt $newest.Build) { 'Check by hand' }
            elseif ($newest) { 'Hotfix out' }
            elseif ($p -and $p.Full -and $own -and $own.Build -gt 0) { if ($own -ge $p.Full) { 'Up to date' } else { 'New installer out' } }
            elseif ($p -and $p.Installer) { 'Check by hand' }
            else { 'None published' }
        $rows += [pscustomobject][ordered]@{
            Server = $h.Host; Part = $(if ($p) { $p.Part } else { $i.Name }); State = $state
            Installed = $(if ($have) { "$have" } elseif ($mine) { $mine[0].Name } elseif ($own -and $p -and $p.Installer -and -not $newest) { "$own" } elseif ($own) { "none ($own)" } else { 'none' })
            Newest = $(if ($newest) { "$newest" } elseif ($p -and $p.Full) { "$($p.Full)" } elseif ($p -and $p.Installer) { 'new installer' } else { '' })
            Published = $(if ($newest) { [datetime]::ParseExact($p.Made.Substring(0, 8), 'yyyyMMdd', $null).ToString('yyyy-MM-dd') } elseif ($p -and $p.Installer -gt [datetime]::MinValue) { $p.Installer.ToString('yyyy-MM-dd') } else { '' })
            'Release notes' = $(if ($newest) { $p.Notes } else { '' })
            Download = $(if ($newest) { $p.Notes -replace '\.ReleaseNotes\.txt$', '.exe' } elseif ($p) { $p.File } else { '' })
        }
    }
    foreach ($f in @($fixes | Where-Object { $used -notcontains $_ })) {
        $rows += [pscustomobject][ordered]@{ Server = $h.Host; Part = $(if ($f.Parent) { $f.Parent } else { 'Other hotfix' }); State = 'Check by hand'; Installed = $f.Name; Newest = ''; Published = ''; 'Release notes' = ''; Download = '' }
    }
}

$order = 'Newer hotfix out', 'Hotfix out', 'New installer out', 'Check by hand', 'Not known', 'Other version', 'None found', 'Installed', 'Up to date', 'None published'
$rows = @($rows | Sort-Object -Property @{ Expression = { [array]::IndexOf($order, $_.State) } }, Server, Part)
$n = { param([string[]]$s) @($rows | Where-Object { $s -contains $_.State }).Count }
"XProtect $releaseName ($version). Computers read: $read of $($hosts.Count)."
if ($offline) { "Milestone's download site did not answer ($offline), so only what is installed is shown. This PC needs internet access to milestonedownload.blob.core.windows.net." }
elseif (-not $published.Count) { "Milestone has published no hotfixes for $releaseName." }
else { "Newer hotfix than the installed one: $(& $n 'Newer hotfix out'). Hotfix published, none installed: $(& $n 'Hotfix out'). Up to date: $(& $n 'Up to date')." }
foreach ($u in $unread) { "Could not read $u" }
if ($unread) {
    'The other computers are read with Windows remote management (WinRM). It must be on there,'
    'and your Windows account must be an administrator on them.'
}
if (& $n 'Check by hand') {
    'Check by hand: Milestone published a new installer that does not say its version,'
    'or something is installed that cannot be compared with the list.'
}
if (& $n 'New installer out') {
    'New installer out: this part gets a whole new installer from Milestone, not a hotfix with a number:'
    @($rows | Where-Object { $_.State -eq 'New installer out' } | ForEach-Object { "$($_.Part) $($_.Newest): $($_.Download)" } | Select-Object -Unique)
}
if (& $n 'Other version') { "Other version: this program is not XProtect $releaseName, so its hotfixes were not looked up." }
''
if ($rows) { Show-Table @($rows | Select-Object -Property * -ExcludeProperty 'Release notes', Download); Save-Csv $rows 'hotfixes' } else { 'No XProtect programs were found on the computers that could be read.' }

# 3. What the missing ones change, from Milestone's own notes
$todo = @($rows | Where-Object { $_.State -in 'Newer hotfix out', 'Hotfix out' -and $_.'Release notes' } | Group-Object -Property 'Release notes' | Select-Object -First 8)
$changes = foreach ($g in $todo) {
    # Only what came after the installed one; everything when a server has none, or one that is no longer in the list
    $part = @($published.Values | Where-Object { $_.Notes -eq $g.Name })[0]
    $since = @($g.Group | ForEach-Object { "$($part.All["$($_.Installed)"])" } | Sort-Object)[0]
    try { $notes = Read-Web $g.Name } catch { "The release notes of the $($g.Group[0].Part) could not be read."; continue }
    foreach ($line in $notes -split "`r?`n") {
        if ($line -match '^\s*-\s*([A-Z]+-\d+)\s+-\s+(\d{1,2})/(\d{1,2})/(\d{4})\s+-\s+(.+)$') {
            $change = [pscustomobject][ordered]@{ Part = $g.Group[0].Part; Date = ('{0}-{1:00}-{2:00}' -f $Matches[4], [int]$Matches[3], [int]$Matches[2]); Change = $Matches[5].Trim(); Number = $Matches[1] }
            if (-not $since -or ($change.Date -replace '-', '') -ge $since) { $change }
        }
    }
}
$said = @($changes | Where-Object { $_ -is [string] }); $changes = @($changes | Where-Object { $_ -isnot [string] } | Sort-Object -Property Part, @{ Expression = 'Date'; Descending = $true })
if ($todo) {
    "What the newest hotfixes change, from Milestone's release notes."
    'Where a hotfix is installed, only what came after it.'
    $said
    $holes = @($changes | Where-Object { $_.Change -match 'vulnerab' })
    if ($holes) { "Security: $($holes.Count) of these fix a vulnerability ($((@($holes | ForEach-Object { $_.Part } | Select-Object -Unique)) -join ', '))." }
    if ($changes) { Show-Table $changes 60 -Csv 'hotfix-changes' }
    "hotfixes.csv has the address of each one's release notes and download."
    'Read the notes and make a backup before installing.'
}
# Without a look at every computer, at least what there is to compare by hand
if ($unread -and $published.Count) {
    "The newest hotfixes for $releaseName, to compare by hand with a computer that could not be read:"
    Show-Table @($published.Values | Sort-Object Part | ForEach-Object {
        [pscustomobject][ordered]@{ Part = $_.Part; Newest = $(if ($_.Build) { "$($_.Build)" } elseif ($_.Full) { "$($_.Full)" } else { 'new installer' })
            Published = $(if ($_.Build) { [datetime]::ParseExact($_.Made.Substring(0, 8), 'yyyyMMdd', $null).ToString('yyyy-MM-dd') } elseif ($_.Installer -gt [datetime]::MinValue) { $_.Installer.ToString('yyyy-MM-dd') } else { '' }) }
    }) -Csv 'hotfixes-published'
}
$other = @($published.Values | Where-Object { -not $_.Seen } | ForEach-Object { $_.Part } | Sort-Object)
if ($other -and $read) { "Also published for $releaseName,"; "for parts not found on the computers that were read: $($other -join ', ')." }
