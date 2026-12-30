# Runs the report and action scripts against a pretend XProtect (mock.ps1) and checks what they say and change.
# The build runs it in Windows PowerShell 5.1, which the app uses:  powershell -File tests\reports\run.ps1
$ErrorActionPreference = 'Stop'
$data = Join-Path (Split-Path (Split-Path $PSScriptRoot)) 'data'
$common = Get-Content -Raw -Encoding UTF8 (Join-Path $data 'reports/_common.ps1')
$script:failed = 0; $script:checks = 0
$env:XPA_OUT_DIR = Join-Path ([IO.Path]::GetTempPath()) ("xpa_test_" + [guid]::NewGuid().ToString('N'))
$null = New-Item -ItemType Directory $env:XPA_OUT_DIR

function Check([string]$what, $ok) { $script:checks++; if (-not $ok) { $script:failed++; Write-Host "FAILED: $what" -ForegroundColor Red } }
# Runs one report as the app does: the inputs, the common part, the script. A terminating error comes back as text.
function Run([string]$id, [hashtable]$P = @{}) {
    $code = $common + "`n" + ((Get-Content -Raw -Encoding UTF8 (Join-Path $data "reports/$id.ps1")) -replace '(?m); exit 1 }$', ' }' -replace '(?m)^\s*exit 1\s*$', '')
    $script:P = $P
    try { return (& ([scriptblock]::Create($code)) 2>&1 | Out-String -Width 300) } catch { return "ERROR: $($_.Exception.Message)" }
}
function Csv([string]$name) { return @(Import-Csv (Join-Path $env:XPA_OUT_DIR "$name.csv")) }
function Row([string]$csv, [string]$col, [string]$value) { return @(Csv $csv | Where-Object { $_.$col -ceq $value })[0] }
function PlanOf([string]$out) { if ($out -match 'XPA_PLAN\|([0-9a-f]{64})') { return $Matches[1] } }
function Reset { . (Join-Path $PSScriptRoot 'mock.ps1') }
. (Join-Path $PSScriptRoot 'mock.ps1')

try {
    # ---- health reports
    $o = Run 'recording'
    Check 'recording: switched off is found' ((Row 'recording-status' 'Camera' 'Gate 10').State -eq 'Recording switched off')
    Check 'recording: online, not recording' ((Row 'recording-status' 'Camera' 'Gate 2').State -eq 'Online, not recording now')
    Check 'recording: offline' ((Row 'recording-status' 'Camera' 'gate 2').State -eq 'Offline')
    Check 'recording: counts' ($o -match 'Enabled cameras: 4\. Recording: 1\.')
    $o = Run 'recording' @{ recorder = "$(New-Id 2)" }
    Check 'recording: one recording server only' ($o -match 'Enabled cameras: 1\.')

    $o = Run 'disabled'
    Check 'disabled: hardware, camera and microphone' ((@(Csv 'disabled-devices' | ForEach-Object { $_.Name }) -join ',') -eq 'Old one,Yard,Mic 1')
    Check 'disabled: says what could not be read' ($o -match 'Input devices could not be read')

    $o = Run 'licences'
    Check 'licences: no expiry date' ($o -match 'Licence expiry: not given' -and $o -notmatch '0001')
    Check 'licences: never, and a plain date' ($o -match 'Never' -and (Csv 'licence-details')[0].'First grace expiry' -eq '2027-01-27')

    $o = Run 'device_counts'
    $a = Row 'device-counts' 'Recording server' 'Rec A'; $all = Row 'device-counts' 'Recording server' 'All'
    Check 'counts: Rec A' ($a.Hardware -eq '2' -and $a.Cameras -eq '3' -and $a.'Recording off' -eq '1' -and $a.Microphones -eq '1' -and $a.Outputs -eq '1')
    Check 'counts: all' ($all.Hardware -eq '4' -and $all.'Hardware off' -eq '1' -and $all.Cameras -eq '5' -and $all.'Cameras off' -eq '1' -and $all.Online -eq '3' -and $all.Offline -eq '1')

    $o = Run 'security'
    Check 'security: http and old password' ((Row 'security-check' 'Hardware' 'Axis 1').Findings -match '^Reached over HTTP, not HTTPS; Password not changed for (399|400) days$')
    Check 'security: nothing on a good one' ((Row 'security-check' 'Hardware' 'Axis 2').Findings -eq '')
    Check 'security: the HTTPS setting counts, year 1 is no date' ((Row 'security-check' 'Hardware' 'Bosch 1').Findings -eq 'No password change recorded in XProtect; Firmware not known')
    $keep = $global:Hw; $global:Hw = @($keep | Select-Object -Property * -ExcludeProperty PasswordLastModified)
    $o = Run 'security'
    Check 'security: no password date in this version is not a finding' ($o -match 'password age was not checked' -and $o -notmatch 'No password change recorded')
    $global:Hw = $keep

    $o = Run 'firmware'
    Check 'firmware: one model with two versions' ($o -match 'Models with more than one firmware version: 1\.' -and @(Csv 'models-and-firmware' | Where-Object { $_.Model -eq 'AXIS P3245' }).Count -eq 2)

    $o = Run 'naming' @{ pattern = 'cam-###-*' }
    Check 'naming: fits without regard to case' ((Row 'naming-check' 'Camera' 'CAM-001-Gate').'Fits the pattern' -eq 'Yes')
    Check 'naming: does not fit, and shared' ((Row 'naming-check' 'Camera' 'Gate 2').'Fits the pattern' -eq 'No' -and (Row 'naming-check' 'Camera' 'gate 2').'Same name as another' -eq 'Yes')
    $o = Run 'naming' @{ pattern = 'Gate ?' }
    Check 'naming: ? is one character' ((Row 'naming-check' 'Camera' 'Gate 10').'Fits the pattern' -eq 'No' -and (Row 'naming-check' 'Camera' 'Gate 2').'Fits the pattern' -eq 'Yes')
    $o = Run 'naming' @{ pattern = '(.+' }
    Check 'naming: other signs are themselves' ($o -match "Not matching '\(\.\+': 5\.")

    $global:Shots = $null; $global:Stuck = @()
    $o = Run 'clocks'
    Check 'clocks: a minute behind' ((Row 'camera-clocks' 'Camera' 'Gate 10').State -like 'Off by more*' -and [double](Row 'camera-clocks' 'Camera' 'Gate 10').'Difference (s)' -lt -55)
    Check 'clocks: right' ((Row 'camera-clocks' 'Camera' 'Gate 2').State -eq 'OK')
    Check 'clocks: an old picture is not a wrong clock' ((Row 'camera-clocks' 'Camera' 'CAM-001-Gate').State -eq 'OK')
    Check 'clocks: no picture' ((Row 'camera-clocks' 'Camera' 'gate 2').State -eq 'Not checked')
    $global:Shots = $null; $global:Stuck = @('Gate 2')
    $o = Run 'clocks'
    Check 'clocks: no new picture' ((Row 'camera-clocks' 'Camera' 'Gate 2').State -eq 'Not checked' -and (Row 'camera-clocks' 'Camera' 'Gate 2').Why -like 'No new picture*')
    $global:Stuck = @()

    $o = Run 'retention'
    Check 'retention: meets' ((Row 'retention-check' 'Camera' 'CAM-001-Gate').Status -eq 'Meets target')
    Check 'retention: a new camera is on track' ((Row 'retention-check' 'Camera' 'Gate 2').Status -eq 'New camera, on track')
    Check 'retention: nothing lately' ((Row 'retention-check' 'Camera' 'gate 2').Status -eq 'Nothing in 24 hours')
    Check 'retention: recording switched off' ((Row 'retention-check' 'Camera' 'Gate 10').Status -eq 'Recording switched off')

    Check 'retention: an older module cannot leave out locked footage' ($o -match 'Version 25\.2\.61 or later')
    $status = { param($days) $global:Locks = @{ 21 = $days }; $global:out = Run 'retention'; (Row 'retention-check' 'Camera' 'CAM-001-Gate').Status }
    Check 'retention: footage only a lock keeps does not count' ((& $status 12) -eq 'Short of target' -and (Row 'retention-check' 'Camera' 'CAM-001-Gate').'Days kept' -eq '12')
    Check 'retention: says how many have a lock' ($global:out -match 'with an evidence lock: 1\.')
    Check 'retention: a lock, and enough without it' ((& $status 29.2) -eq 'Meets target')
    Check 'retention: a lock, and the rest not known' ((& $status $null) -eq 'Evidence lock, not checked' -and $global:out -match 'Not checked, .*CAM-001-Gate')
    Check 'retention: cameras without a lock are as before' ((Row 'retention-check' 'Camera' 'Gate 2').Status -eq 'New camera, on track')
    $global:Locks = $null

    $o = Run 'health'
    Check 'health: a camera without connection is not blamed on rules' ($o -match 'With problems: 1\.' -and $o -notmatch 'no rule is starting')
    $global:Idle = @('Gate 2')
    $o = Run 'health'
    Check 'health: not started without an error' ($o -match '1 of these are not started but report no error' -and $o -match 'Every rule that starts video is off: Start feeds')
    $global:FeedOn = $true
    Check 'health: the rules that are on' ((Run 'health') -match 'start video and are on: Start feeds')
    $global:Idle = @()

    $o = Run 'log' @{ logtype = 'System'; hours = '24' }
    Check 'log: the Log Server before 2026 R1' ($o -match 'System log, last 24 hours: 1 entries' -and $o -match 'Old log' -and $global:Asked.Count -eq 0)
    $global:Ms.Version = '26.2.1.1'
    $o = Run 'log' @{ logtype = 'System'; hours = '24' }
    $l = @(Csv 'log-system-last-24h')
    Check 'log: VictoriaLogs on this computer' ($global:Asked[0] -eq 'http://127.0.0.1:9428/select/logsql/query * 5000' -and -not $global:Remote -and $l.Count -eq 2 -and $o -match '1 could not be understood')
    Check 'log: newest first, fields under other names' ($l[0].Message -eq 'Service started' -and $l[0].Level -eq 'Information' -and $l[0].Source -eq 'Rec A')
    Check 'log: the text for people, in UTF-8 and local time' ($l[1].Message -eq "Device K$([char]0xF8)benhavn lost" -and $l[1].Time -eq ([datetime]'2026-12-29T01:00:00Z').ToLocalTime().ToString('yyyy-MM-dd HH:mm:ss'))
    $global:SiteHost = 'mgmt.example'
    $o = Run 'log' @{ logtype = 'Audit'; hours = '1' }
    Check 'log: another computer is asked through WinRM' ($global:Remote -eq 'mgmt.example' -and $global:Asked[-1] -match ':9429/')
    $global:Remote = 'refused'
    $o = Run 'log' @{ logtype = 'Rules'; hours = '1' }
    Check 'log: says why WinRM did not work' ($o -match 'Could not read the Rules log on mgmt.example: this PC does not trust mgmt.example' -and $o -match 'only answers on that computer')
    # As XProtect 2026 R2 writes them
    $global:SiteHost = 'localhost'
    $global:LogLines = @(
        '{"_time":"2026-12-29T01:00:00Z","_msg":"{Description}","Description":"Communication stopped.","Event type":"Communication Stopped","Resource name":"Gate A","Source type":"Device","service.name":"RecorderService","severity":"Information"}'
        '{"_time":"2026-12-29T02:00:00Z","_msg":"{Description}","Description":"The hardware is not licensed.","Resource name":"REC1","Source type":"Unknown","service.name":"RecorderService","severity":"Error"}')
    $o = Run 'log' @{ logtype = 'System'; hours = '24' }
    $l = @(Csv 'log-system-last-24h')
    Check 'log: the fields of 2026 R2' ($l[1].Source -eq 'Gate A' -and $l[1].Category -eq 'Communication Stopped' -and $l[0].Category -eq 'Unknown')
    Check 'log: a normal stop is not an error there' ($o -match 'Errors and warnings \(1\)')
    $global:LogLines = @('{"_time":"2026-12-29T01:00:00Z","_msg":"x","odd":"y"}')
    Check 'log: names the fields when it does not know them' ((Run 'log' @{ logtype = 'System' }) -match 'Their fields: _time, _msg, odd')
    # 2026 R1: all logs on one port
    $global:Ms.Version = '26.1.1.1'; $global:OnePort = $true; $global:Asked = @()
    $global:LogLines = @('{"_time":"2026-12-29T01:00:00Z","Description":"Login","Log type":"Audit","User name":"bob"}', '{"_time":"2026-12-29T01:00:00Z","Description":"Recorder up","Log type":"System"}')
    $o = Run 'log' @{ logtype = 'Audit'; hours = '24' }
    Check 'log: 2026 R1 has the audit log on the shared port' ($global:Asked.Count -eq 2 -and $global:Asked[1] -like 'http://127.0.0.1:9428/*"Log type":i(audit`*)*' -and $o -match 'Audit log, last 24 hours: 1 entries' -and $o -match 'Login' -and $o -notmatch 'Recorder up')
    $o = Run 'log' @{ logtype = 'System'; hours = '24' }
    Check 'log: 2026 R1 leaves the other logs out of the system log' ($global:Asked[-1] -like '*!"Log type":i(audit`*)*' -and $o -match 'Recorder up' -and $o -notmatch 'Login')
    $o = Run 'log' @{ logtype = 'Rules'; hours = '24' }
    Check 'log: an empty log says why it can be empty' ($o -match 'Rules log, last 24 hours: 0 entries' -and $o -match 'port 9430 does not answer' -and $o -match 'logs_endpoint' -and $o -notmatch '2026 R2 normally')
    $global:Ms.Version = '26.2.1.1'
    Check 'log: a stopped log service on 2026 R2' ((Run 'log' @{ logtype = 'Rules'; hours = '24' }) -match '2026 R2 normally has one for each log')
    $global:OnePort = $false; $global:LogLines = @()
    $o = Run 'log' @{ logtype = 'Audit'; hours = '24' }
    Check 'log: empty with its own port' ($o -match 'by default 30 days for the audit log' -and $o -notmatch 'does not answer')
    Check 'log: says what the audit log leaves out by default' ($o -match 'only writes logins' -and $o -notmatch 'only writes errors')

    $o = Run 'recorders'
    Check 'recorders: the device pack' ((Row 'recording-servers' 'Recording server' 'Rec A').'Device pack' -eq '14.1a' -and $o -notmatch 'same device pack')
    $global:Packs['Rec B'] = '13.9a'; $global:Legacy = $true
    $o = Run 'recorders'
    Check 'recorders: a different and a legacy device pack' ((Row 'recording-servers' 'Recording server' 'Rec B').'Device pack' -eq '13.9a + legacy' -and $o -match 'do not have the same device pack')
    $global:Packs['Rec B'] = ''
    $o = Run 'recorders'
    Check 'recorders: a device pack that cannot be read' ((Row 'recording-servers' 'Recording server' 'Rec B').'Device pack' -eq 'not known' -and $o -notmatch 'same device pack')

    $global:Roles = @([pscustomobject]@{ Id = New-Id 30; Name = 'Admins'; RoleType = 'Adminstrative' }) + $global:Roles
    $o = Run 'permissions'
    $r = Row 'role-permissions' 'Role' 'Operators'
    Check 'permissions: every, some and none' ($r.'On every camera' -eq 'VIEW_LIVE' -and $r.'On some cameras' -eq 'PLAYBACK (1 of 4)' -and $r.'On none' -eq 'Export')
    Check 'permissions: administrators, and each camera' ($o -match 'Everything \(administrators\)' -and @(Csv 'role-permissions-per-camera' | Where-Object { $_.Camera -ceq 'CAM-001-Gate' })[0].Permissions -eq 'VIEW_LIVE, PLAYBACK')
    $global:NoRead = $true
    Check 'permissions: allowed, but no Read' ((Run 'permissions') -match 'no Read permission on any camera - Operators: VIEW_LIVE')
    $global:NoRead = $false
    $global:Ms.Version = '25.2.1.1'
    Check 'permissions: too old' ((Run 'permissions') -match 'needs XProtect 2025 R3 or later')
    $global:Ms.Version = '26.2.1.1'; $global:Roles = @($global:Roles | Where-Object { $_.Name -ne 'Admins' })

    $global:Misses = 2
    $o = Run 'online'
    $r = @(Csv 'logged-in-now')
    Check 'online: users first, the same one once' ($o -match 'Users connected now: 2, from 2 address' -and $r.Count -eq 4 -and $r[0].User -eq 'LAB\rob' -and $r[0].Connections -eq '2' -and $r[0].'Connected from' -eq '10.0.0.5')
    Check 'online: service and computer accounts' (@($r | Where-Object { $_.Kind -eq 'Service' }).Count -eq 2)
    $global:Online = $null
    Check 'online: no answer' ((Run 'online') -match 'Check that its service is running')

    $o = Run 'open_alarms' @{ state = 'open' }
    Check 'alarms: all' (@(Csv 'open-alarms').Count -eq 2 -and $o -notmatch 'Matching the filter')
    $o = Run 'open_alarms' @{ state = '1'; search = 'BACK' }
    Check 'alarms: state and search' (@(Csv 'open-alarms').Count -eq 1 -and $o -match 'Matching the filter: 1')
    $o = Run 'open_alarms' @{ state = '9' }
    Check 'alarms: nothing matches' ($o -match 'Matching the filter: 0' -and $o -notmatch 'ERROR')

    $o = Run 'storage'
    $s = @(Csv 'storage-profiles')
    Check 'storage: used space from the recording server' ($s.Count -eq 2 -and $s[0].'Used GB' -eq '970' -and $s[0].'Max GB' -eq '1000' -and $o -match 'Used space from: the recording server\.')
    Check 'storage: says why a disk could not be read' ($o -match 'Could not read the disks on rec-b: this PC does not trust rec-b')

    # ---- the status strip and dashboard
    $o = Run '_glance'
    $g = if ($o -match '(?m)^XPA_GLANCE\|(\{.*\})\s*$') { ConvertFrom-Json $Matches[1] }
    Check 'glance: counts' ($g.cameras -eq 4 -and $g.cameras_ok -eq 3 -and $g.cameras_enabled -eq 4 -and $g.recorders_up -eq 2 -and $g.recording_off -eq 1)
    Check 'glance: the camera with a problem' (@($g.problems).Count -eq 1 -and $g.problems[0].name -ceq 'gate 2' -and $g.problems[0].issue -eq 'No connection' -and $g.problems[0].recorder -eq 'Rec B')
    Check 'glance: each recording server, problems first' (@($g.servers).Count -eq 2 -and $g.servers[0].name -eq 'Rec B' -and $g.servers[0].ok -eq 0 -and $g.servers[0].total -eq 1 -and $g.servers[1].ok -eq 3 -and $g.servers[1].recording -eq 1)
    Check 'glance: disks' (@($g.disks).Count -eq 2 -and $g.disk_pct -eq 88 -and $g.disk_name -eq 'D: on rec-a' -and @($g.disks_unread) -contains 'Rec B')
    Check 'glance: why the disks could not be read' (@($g.disk_errors).Count -eq 1 -and $g.disk_errors[0].recorder -eq 'Rec B' -and $g.disk_errors[0].why -match 'does not trust rec-b')
    Check 'glance: storages from XProtect, the lost one first' (@($g.storages).Count -eq 3 -and $g.storages[0].name -eq 'Archive' -and -not $g.storages[0].available -and $null -eq $g.storages[0].pct -and $g.storages[1].pct -eq 97 -and $g.storages[1].used_gb -eq 970 -and $g.storages[1].size_gb -eq 1000)
    Check 'glance: open alarms by priority' (@($g.alarms).Count -eq 2 -and @($g.alarms | Where-Object { $_.label -eq 'High' })[0].value -eq 1)

    # ---- the configuration backup: hardware without passwords, which are never read or written on the way
    Reset
    $first = $global:Cam[0]
    $first | Add-Member Channel 0; $first | Add-Member RecordingStorage 'Storage[Rec A]'; $first | Add-Member GisPoint 'POINT (12.5 55.6)'
    $script:done = @()
    $o = Run 'backup'
    $kept = if ($o -match '(?m)^Backup saved to: (.+\.zip) \(') { $Matches[1] }
    Check 'backup: saved' ($kept -and (Test-Path $kept))
    Check 'backup: no password was read or written' ($global:Calls.Count -eq 0)
    Check 'backup: every part worked' ($script:done.Count -eq 7 -and -not @($script:done | Where-Object { $_.Result -like 'Failed*' }))
    $un = Join-Path $env:XPA_OUT_DIR 'unzipped'
    Expand-Archive -Path (Get-Item (Join-Path $env:XPA_OUT_DIR 'xprotect-config-backup_*.zip')).FullName -DestinationPath $un
    $rows = @(Import-Csv (Join-Path $un 'hardware.csv'))
    Check 'backup: the enabled cameras' ((@($rows | ForEach-Object { $_.Name }) -join ',') -ceq 'CAM-001-Gate,Gate 10,Gate 2,gate 2')
    Check 'backup: the columns of Export-VmsHardware, without the password' ((@($rows[0].PSObject.Properties | ForEach-Object { $_.Name }) -join ',') -eq 'DeviceType,Name,Address,Channel,UserName,DriverNumber,DriverGroup,RecordingServer,Enabled,HardwareName,StorageName,Coordinates,DeviceGroups')
    Check 'backup: what a row says' ((@($rows[0].PSObject.Properties | ForEach-Object { $_.Value }) -join '|') -eq 'Camera|CAM-001-Gate|http://192.0.2.11/|0|root|806|AXIS|Rec A|True|Axis 1|Local|55.6, 12.5|/All;/Gates')
    Check 'backup: the working folder is gone' (-not (Test-Path (Join-Path $env:XPA_OUT_DIR 'backup')))
    if ($kept) { Remove-Item $kept -Force }

    # ---- actions: the list first, then only that list
    Reset
    $in = @{ filter = 'gate '; pattern = 'Site {n} ({name})' }
    $o = Run 'rename_cameras' ($in + @{ preview = '1' }); $id = PlanOf $o
    Check 'rename: the list changes nothing' ($id -and $global:Calls.Count -eq 0 -and $o -match '3 camera\(s\) will be renamed')
    $o = Run 'rename_cameras' ($in + @{ plan = 'x' })
    Check 'rename: another list stops it' ($o -match 'Nothing was changed' -and $global:Calls.Count -eq 0)
    $o = Run 'rename_cameras' ($in + @{ plan = $id })
    Check 'rename: done in number order' ($global:Calls.Count -eq 3 -and @($global:Cam | Where-Object { $_.Name -ceq 'Site 3 (Gate 10)' }).Count -eq 1 -and $o -match 'Renamed: 3 of 3')
    Reset
    $o = Run 'rename_cameras' @{ filter = 'gate'; pattern = 'Gate'; preview = '1' }
    Check 'rename: one name for several is refused' (-not (PlanOf $o) -and $o -match 'the same name')
    $o = Run 'rename_cameras' @{ filter = 'gate 10'; pattern = 'CAM-001-Gate'; preview = '1' }
    Check 'rename: says when a name is taken' ((PlanOf $o) -and $o -match 'already used by other cameras')
    $o = Run 'rename_cameras' @{ filter = 'no such'; pattern = '{n}'; preview = '1' }
    Check 'rename: nothing matches' (-not (PlanOf $o))

    $o = Run 'frame_rate' @{ fps = '12'; streams = 'enabled'; preview = '1' }; $id = PlanOf $o
    Check 'fps: the list changes nothing' ($id -and $global:Calls.Count -eq 0 -and $o -match '4 stream\(s\) on 4 camera')
    $o = Run 'frame_rate' @{ fps = '12'; streams = 'enabled'; plan = $id }
    Check 'fps: set, by range and by choice' ($o -match 'Changed: 4 of 4' -and $global:Fps["$(New-Id 21)"] -eq '12' -and $global:Fps["$(New-Id 22)"] -eq '12 fps')
    $o = Run 'frame_rate' @{ fps = '12'; streams = 'enabled'; preview = '1' }
    Check 'fps: already set' (-not (PlanOf $o) -and $o -match 'already runs')
    $o = Run 'frame_rate' @{ fps = '20'; streams = 'enabled'; preview = '1' }
    Check 'fps: one camera cannot, so none is changed' (-not (PlanOf $o) -and $o -match 'takes 12 fps, 25')
    $o = Run 'frame_rate' @{ fps = '60'; filter = 'CAM'; preview = '1' }
    Check 'fps: out of range' (-not (PlanOf $o) -and $o -match 'takes 1 to 30')
    $o = Run 'frame_rate' @{ fps = '7.5'; filter = 'CAM'; preview = '1' }
    Check 'fps: whole numbers only' ($o -match 'whole numbers')
    $o = Run 'frame_rate' @{ fps = 'fast'; preview = '1' }
    Check 'fps: not a number' ($o -match 'is not a frame rate')

    Reset
    $o = Run 'new_role' @{ name = 'operators'; rights = 'live'; preview = '1' }
    Check 'role: exists already' (-not (PlanOf $o) -and $o -match 'already exists')
    $o = Run 'new_role' @{ name = 'Guards'; rights = 'archive'; preview = '1' }; $id = PlanOf $o
    Check 'role: the list changes nothing' ($id -and $global:Calls.Count -eq 0)
    $o = Run 'new_role' @{ name = 'Guards'; rights = 'archive'; plan = $id }
    $cam = $global:RoleSec['623d03f8-c5d5-46bc-a2f4-4c03562d4f85']
    Check 'role: made with playback, without export' ($global:Calls[0] -eq 'role Guards login=True' -and $cam.PLAYBACK -eq 'Allow' -and $cam.VIEW_LIVE -eq 'Allow' -and -not $cam.ContainsKey('EXPORT'))
    Check 'role: four areas and Search' ($global:RoleSec.Count -eq 5)
    Check 'role: names a permission this version lacks' ($o -match 'left out: SMARTSEARCH')
} finally { Remove-Item -Recurse -Force $env:XPA_OUT_DIR }

"$($script:checks) checks, $($script:failed) failed (PowerShell $($PSVersionTable.PSVersion))"
if ($script:failed) { exit 1 }
