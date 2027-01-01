# A small pretend XProtect: the MilestonePSTools commands the tested reports use, with the documented parameters.
# Two recording servers, four hardware devices, five cameras. Changes are kept in memory.
function New-Id([int]$n) { [guid]('00000000-0000-0000-0000-{0:D12}' -f $n) }
$utc = (Get-Date).ToUniversalTime()
$global:Rec = @(
    [pscustomobject]@{ Id = New-Id 1; Name = 'Rec A'; HostName = 'rec-a' }
    [pscustomobject]@{ Id = New-Id 2; Name = 'Rec B'; HostName = 'rec-b' }
)
function New-Hw($n, $rec, $name, $address, $model, $enabled, $changed) {
    [pscustomobject]@{ Id = New-Id $n; Name = $name; Address = $address; Model = $model; Enabled = $enabled; PasswordLastModified = $changed; UserName = 'root'; Rec = New-Id $rec }
}
$global:Hw = @(
    New-Hw 11 1 'Axis 1' 'http://192.0.2.11/' 'AXIS P3245' $true $utc.AddDays(-400)
    New-Hw 12 1 'Axis 2' 'https://192.0.2.12/' 'AXIS P3245' $true $utc.AddDays(-10)
    New-Hw 13 2 'Bosch 1' 'http://192.0.2.13/' 'Bosch X' $true ([datetime]'0001-01-01')
    New-Hw 14 2 'Old one' 'http://192.0.2.14/' 'Bosch X' $false $utc.AddDays(-20)
)
$global:HwSet = @{ 11 = @{ FirmwareVersion = '10.1'; HTTPSEnabled = 'no' }; 12 = @{ FirmwareVersion = '11.2'; HTTPSEnabled = 'no' }; 13 = @{ FirmwareVersion = ''; HTTPSEnabled = 'yes' }; 14 = @{ FirmwareVersion = '7' } }
function New-Cam($n, $hw, $name, $enabled, $recording, $created) {
    [pscustomobject]@{ Id = New-Id $n; Name = $name; Enabled = $enabled; RecordingEnabled = $recording; CreatedDate = $created; ParentItemPath = "Hardware[$(New-Id $hw)]" }
}
$global:Cam = @(
    New-Cam 21 11 'CAM-001-Gate' $true $true $utc.AddDays(-300)
    New-Cam 22 11 'Gate 10' $true $false $utc.AddDays(-300)
    New-Cam 23 12 'Gate 2' $true $true $utc.AddDays(-5)
    New-Cam 24 13 'gate 2' $true $true $utc.AddDays(-300)
    New-Cam 25 13 'Yard' $false $true $utc.AddDays(-300)
)
$global:Fps = @{}; foreach ($c in $global:Cam) { $global:Fps["$($c.Id)"] = '25' }
$global:Roles = @([pscustomobject]@{ Id = New-Id 31; Name = 'Operators' }); $global:RoleSec = @{}
$global:Calls = New-Object System.Collections.ArrayList

function Select-On($list, $filter) {
    switch ("$filter") { 'All' { $list } 'Disabled' { $list | Where-Object { -not $_.Enabled } } default { $list | Where-Object { $_.Enabled } } }
}
function Get-VmsRecordingServer { param([string]$Name, [guid]$Id) if ($Id) { $global:Rec | Where-Object { $_.Id -eq $Id } } else { $global:Rec } }
function Get-VmsHardware {
    param([Parameter(ValueFromPipeline)]$RecordingServer, [string]$EnableFilter)
    process { Select-On @($global:Hw | Where-Object { -not $RecordingServer -or $_.Rec -eq $RecordingServer.Id }) $EnableFilter }
}
# Like the real module, these ignore the filter when they are called with &.
function Get-VmsCamera {
    param([Parameter(ValueFromPipeline)]$Hardware, [guid]$Id, [string]$EnableFilter)
    process {
        if ($MyInvocation.InvocationName -eq '&') { $EnableFilter = 'All' }
        if ($Id) { $global:Cam | Where-Object { $_.Id -eq $Id } }
        else { Select-On @($global:Cam | Where-Object { -not $Hardware -or $_.ParentItemPath -eq "Hardware[$($Hardware.Id)]" }) $EnableFilter | ForEach-Object { $_.PSObject.Copy() } }
    }
}
function Get-VmsMicrophone { param([string]$EnableFilter) Select-On @([pscustomobject]@{ Id = New-Id 41; Name = 'Mic 1'; Enabled = $false; ParentItemPath = "Hardware[$(New-Id 11)]" }) $EnableFilter }
function Get-VmsSpeaker { param([string]$EnableFilter) }
function Get-VmsMetadata { param([string]$EnableFilter) }
function Get-VmsInput { param([string]$EnableFilter) throw 'no access' }
function Get-VmsOutput { param([string]$EnableFilter) Select-On @([pscustomobject]@{ Id = New-Id 42; Name = 'Out 1'; Enabled = $true; ParentItemPath = "Hardware[$(New-Id 12)]" }) $EnableFilter }
function Get-HardwareSetting { param($Hardware) [pscustomobject]$global:HwSet[[int]"$($Hardware.Id)".Substring(24)] }
$global:Packs = @{ 'Rec A' = '14.1a'; 'Rec B' = '14.1a' }; $global:Legacy = $false
function Get-VmsHardwareDriver { [CmdletBinding()] param([Parameter(ValueFromPipeline)]$Hardware, $RecordingServer) process {
    if ($RecordingServer) {
        $p = $global:Packs[$RecordingServer.Name]; if (-not $p) { throw 'no answer' }
        foreach ($v in "DevicePack: $p, Device Pack, Build: 13.8a.2089", "DevicePack: $p, Device Pack, Build: 13.8a.2089", 'DevicePack: 9.9z, Device Pack', '') { [pscustomobject]@{ Name = 'Driver'; DriverVersion = $v } }
        if ($global:Legacy) { [pscustomobject]@{ Name = 'z(Legacy) Old'; DriverVersion = 'DevicePack: 11.3a' } }
        return
    }
    [pscustomobject]@{ Number = 806; GroupName = ($Hardware.Model -split ' ')[0] } } }
function Get-VmsDeviceStatus {
    param([guid[]]$RecordingServerId, [string[]]$DeviceType)
    process {
        foreach ($c in @($global:Cam | Where-Object { $_.Enabled })) {
            $h = $global:Hw | Where-Object { "Hardware[$($_.Id)]" -eq $c.ParentItemPath }
            if ($h.Rec -ne $RecordingServerId[0]) { continue }
            $down = $c.Name -ceq 'gate 2'; $idle = $global:Idle -contains $c.Name
            [pscustomobject]@{ DeviceId = $c.Id; DeviceName = $c.Name; Started = (-not $idle); Error = $down; ErrorNoConnection = $down; ErrorNotLicensed = $false; Recording = ($c.Name -eq 'CAM-001-Gate') }
        }
    }
}
function Get-VmsCameraReport {
    param($RecordingServer, [switch]$IncludeRetentionInfo)
    $kept = @{ 21 = @(-30, 0); 23 = @(-5, 0); 24 = @(-10, -2) }
    foreach ($c in @($global:Cam | Where-Object { $_.Enabled })) {
        $k = $kept[[int]"$($c.Id)".Substring(24)]
        $o = [pscustomobject]@{ Id = $c.Id; Name = $c.Name; RecorderName = 'Rec'; RecordingStorageName = 'Local'; ExpectedRetentionDays = 30
            MediaDatabaseBegin = $(if ($k) { $utc.AddDays($k[0]) }); MediaDatabaseEnd = $(if ($k) { $utc.AddDays($k[1]) }); UsedSpaceInGB = 1 }
        # $global:Locks: {camera number: days kept without the lock, or $null when not known}
        if ($global:Locks) {
            $n = [int]"$($c.Id)".Substring(24); $has = $global:Locks.ContainsKey($n)
            $o | Add-Member HasEvidenceLock $has
            $o | Add-Member OldestVideoInRetentionWindow $(if (-not $has) { $o.MediaDatabaseBegin } elseif ($null -ne $global:Locks[$n]) { $utc.AddDays(-$global:Locks[$n]) })
        }
        $o
    }
}
function Get-Snapshot {
    param($Camera, [switch]$Live, [int]$LiveTimeoutMS)
    if ($Camera.Name -ceq 'gate 2') { Write-Error 'No picture in time' -ErrorAction $ErrorActionPreference; return }
    # Gate 10: its clock is a minute behind, with a new picture every second. CAM-001-Gate: right, but 8 seconds between
    # pictures and first asked for 7 seconds after one. A camera in $global:Stuck keeps sending the same old picture.
    $now = (Get-Date).ToUniversalTime()
    if (-not $global:Shots) { $global:Shots = $now }
    $time = switch ($Camera.Name) {
        'Gate 10' { $now.AddSeconds(-61) }
        'CAM-001-Gate' { $global:Shots.AddSeconds(-7 + 8 * [math]::Floor((($now - $global:Shots).TotalSeconds + 7) / 8)) }
        default { $now }
    }
    if ($global:Stuck -contains $Camera.Name) { $time = $global:Shots.AddMinutes(-5) }
    [pscustomobject]@{ BeginTime = [datetime]::SpecifyKind($time, 'Unspecified'); Content = 1 }
}
function New-AlarmOrder { param($Order, $Target) }
function New-AlarmCondition { param($Operator, $Target, $Value) 1 }
function Get-AlarmLine {
    param($Conditions, $SortOrders, $PageSize, [switch]$SinglePage)
    [pscustomobject]@{ LocalId = 7; Timestamp = $utc; PriorityName = 'High'; StateLevel = 1; StateName = 'New'; Name = 'Door forced'; Message = 'Back door'; SourceName = 'Gate 2' }
    [pscustomobject]@{ LocalId = 8; Timestamp = $utc; PriorityName = 'Low'; StateLevel = 4; StateName = 'In progress'; Name = 'Motion'; Message = 'Yard'; SourceName = 'Yard' }
}
function Get-AlarmStatistics { }
function Set-VmsCamera {
    [CmdletBinding(SupportsShouldProcess)] param([Parameter(ValueFromPipeline)]$InputObject, [string]$Name)
    process { $null = $global:Calls.Add("rename $($InputObject.Name) -> $Name"); ($global:Cam | Where-Object { $_.Id -eq $InputObject.Id }).Name = $Name }
}
function Get-VmsCameraStream {
    [CmdletBinding()] param([Parameter(ValueFromPipeline)]$Camera, [switch]$Enabled, [switch]$Recorded, [string]$Name)
    process {
        $list = $Camera.Name -like 'Gate*'   # these take a choice of values, the others a range
        $info = if ($list) { [pscustomobject]@{ Name = '12 fps'; Value = '12' }, [pscustomobject]@{ Name = '25'; Value = '25' } }
                else { [pscustomobject]@{ Name = 'MinValue'; Value = '1' }, [pscustomobject]@{ Name = 'MaxValue'; Value = '30' }, [pscustomobject]@{ Name = 'StepValue'; Value = '1' } }
        [pscustomobject]@{ Name = 'Video stream 1'; CamId = "$($Camera.Id)"; Settings = @{ FPS = $global:Fps["$($Camera.Id)"]; Codec = 'H.264' }; ValueTypeInfo = @{ FPS = $info; Codec = @() } }
    }
}
function Set-VmsCameraStream {
    [CmdletBinding(SupportsShouldProcess)] param([Parameter(ValueFromPipeline)]$Stream, [hashtable]$Settings)
    process { $null = $global:Calls.Add("fps $($Stream.CamId.Substring(34)) = $($Settings.FPS)"); $global:Fps[$Stream.CamId] = $Settings.FPS }
}
function Get-VmsRole { $global:Roles }
function New-VmsRole {
    [CmdletBinding(SupportsShouldProcess)] param([string]$Name, [string]$Description, [switch]$AllowSmartClientLogOn, [switch]$PassThru)
    $r = [pscustomobject]@{ Id = New-Id 32; Name = $Name }; $global:Roles += $r; $null = $global:Calls.Add("role $Name login=$AllowSmartClientLogOn"); $r
}
function Get-VmsRoleOverallSecurity {
    [CmdletBinding()] param($Role, [guid[]]$SecurityNamespace)
    if (-not $SecurityNamespace) { return $global:Overall[$Role.Name] }   # every area, as the real one does
    $h = @{ Role = 'x'; SecurityNamespace = $SecurityNamespace[0] }
    foreach ($k in 'GENERIC_READ', 'VIEW_LIVE', 'LISTEN', 'LIVE', 'OPERATE', 'PLAYBACK', 'READ_SEQUENCES', 'READ_BOOKMARKS', 'EXPORT') { $h[$k] = 'None' }
    $h
}
function Set-VmsRoleOverallSecurity {
    [CmdletBinding(SupportsShouldProcess)] param($Role, [guid]$SecurityNamespace, [hashtable]$Permissions)
    $global:RoleSec["$SecurityNamespace"] = $Permissions
}
function Get-VmsStorage { param($RecordingServer) [pscustomobject]@{ Id = New-Id $(if ($RecordingServer.Name -eq 'Rec A') { 51 } else { 52 }); Name = 'Local'; Path = "Storage[$($RecordingServer.Name)]"; DiskPath = 'D:\MediaDatabase'; MaxSize = 1000 * 1024; RetainMinutes = 1440; IsDefault = $true } }
function Get-VmsArchiveStorage { param([Parameter(ValueFromPipeline)]$Storage) process { } }
function Get-VmsToken { param([Parameter(ValueFromPipeline)]$Site) process { 'TOKEN' } }
function Get-RecorderStatusService2 {
    [CmdletBinding()] param([Parameter(ValueFromPipeline)]$RecordingServer)
    process {
        $s = [pscustomobject]@{ Rec = $RecordingServer.Name }
        $s | Add-Member ScriptMethod GetRecordingStorageStatus { param($token) [pscustomobject]@{ StorageId = New-Id $(if ($this.Rec -eq 'Rec A') { 51 } else { 52 }); Name = "Local $($this.Rec)"; Path = 'D:\MediaDatabase'; Available = $true; UsedSpaceInBytes = [uint64]970GB; FreeSpaceInBytes = [uint64]$(if ($global:Free[$this.Rec]) { $global:Free[$this.Rec] } else { 30GB }) } }
        $s | Add-Member ScriptMethod GetArchiveStorageStatus { param($token) if ($this.Rec -eq 'Rec B') { [pscustomobject]@{ Name = 'Archive'; Path = 'E:\Archive'; Available = $false; UsedSpaceInBytes = [uint64]0; FreeSpaceInBytes = [uint64]0 } } }
        $s
    }
}
function Get-CimInstance {
    param($ClassName, $Filter, $ComputerName, $OperationTimeoutSec)
    if ($ComputerName -eq 'rec-b') { throw 'The WinRM client cannot process the request (0x803380e4)' }
    [pscustomobject]@{ DeviceID = 'C:'; Size = 100; FreeSpace = 60 }
    [pscustomobject]@{ DeviceID = 'D:'; Size = 100; FreeSpace = 12 }
}

function Get-VmsLicenseInfo { [pscustomobject]@{ DisplayName = 'XProtect Test'; Slc = 'T01'; CareLevel = 'Basic' } }
function Get-VmsSystemLicense { [pscustomobject]@{ Expire = [datetime]'0001-01-01'; ExpirationDateTimes = [ordered]@{ Base = [datetime]'9999-12-31'; Care = [datetime]'0001-01-01' } } }
function Get-VmsLicenseOverview { [pscustomobject]@{ LicenseType = 'Device licence'; Activated = '0 out of 8' } }
function Get-VmsLicenseDetails { [pscustomobject]@{ LicenseType = 'Device licence'; Activated = '0'; ChangesWithoutActivation = '0 out of 10'; InGrace = 4; GraceExpired = 0; NotLicensed = 0; FirstGraceExpirationDate = '2027-01-27T09:47:56.3703312Z' } }

# ---- the configuration backup. Export-VmsHardware writes the passwords to its file, as the real one does.
function Get-VmsHardwarePassword { param([Parameter(ValueFromPipeline)]$Hardware) process { $null = $global:Calls.Add('password read'); 'S3cret-Pw' } }
function Export-VmsHardware { param([string]$Path) $null = $global:Calls.Add('passwords written'); [pscustomobject]@{ Name = 'x'; Password = 'S3cret-Pw' } | Export-Csv -Path $Path -NoTypeInformation }
$global:FeedOn = $false; $global:Idle = @()
function New-FeedRule($name, $on, $devices) { [pscustomobject]@{ DisplayName = $name; EnableProperty = [pscustomobject]@{ Enabled = $on }; Properties = @([pscustomobject]@{ Key = 'StartActions'; Value = 'StartFeed' }, [pscustomobject]@{ Key = 'Start.StartFeed.DeviceIds'; Value = $devices }) } }
function Get-VmsRule { [CmdletBinding()] param() if ($null -ne $global:Rules) { return $global:Rules }; New-FeedRule 'Start feeds' $global:FeedOn 'CameraGroup[1]'; New-FeedRule 'Start sound' $true 'MicrophoneGroup[1];SpeakerGroup[2]' }
function Export-VmsRule { param($Rule, [string]$Path, [switch]$Force) Set-Content -Path $Path -Value '[]' }
function Export-VmsRole { param($Role, [string]$Path) Set-Content -Path $Path -Value '[]' }
function Get-VmsViewGroup { [pscustomobject]@{ DisplayName = 'Main: views' } }
function Export-VmsViewGroup { param($ViewGroup, [string]$Path, [switch]$Force) Set-Content -Path $Path -Value '[]' }
function Get-VmsBasicUser { [pscustomobject]@{ Name = 'user1'; Status = 'Enabled'; IsExternal = $false; CreatedDate = $utc; LastModified = $utc } }
function Get-VmsDeviceGroup { param([Parameter(ValueFromPipeline)]$ParentGroup, [string]$Type, [switch]$Recurse) process { if ($ParentGroup) { return }; [pscustomobject]@{ Name = 'All'; Id = New-Id 61 }; [pscustomobject]@{ Name = 'Gates'; Id = New-Id 62 } } }
function Resolve-VmsDeviceGroupPath { param([Parameter(ValueFromPipeline)]$Group, [switch]$NoTypePrefix) process { "/$($Group.Name)" } }
function Get-VmsDeviceGroupMember {
    param([Parameter(ValueFromPipeline)]$Group, [string]$EnableFilter)
    process { Select-On @($global:Cam | Where-Object { $Group.Name -eq 'All' -or $_.Name -like '*gate*' }) $EnableFilter }
}
function ConvertFrom-GisPoint { param([Parameter(ValueFromPipeline)][string]$GisPoint) process { $long, $lat = $GisPoint.Substring(7, $GisPoint.Length - 8) -split ' '; "$lat, $long" } }

# ---- the logs. Before 2026 R1 from the Log Server; from then on from VictoriaLogs, which answers one JSON object a line.
$global:Ms = [pscustomobject]@{ Name = 'mgmt'; Version = '25.3.1.1' }; $global:SiteHost = 'localhost'; $global:Asked = @(); $global:Remote = ''; $global:OnePort = $false
$global:LogLines = @(
    '{"_time":"2026-12-29T01:00:00.123Z","_msg":"raw text","Log type":"System","Log level":"Error","Description":"Device K\u00f8benhavn lost","Category":"Device","Source name":"Gate 2"}'
    'not json'
    '{"_time":"2026-12-29T02:00:00Z","_msg":"Service started","severity_text":"Information","attributes.source_name":"Rec A"}'
)
function Get-VmsManagementServer { $global:Ms }
function Get-VmsSite { [pscustomobject]@{ FQID = [pscustomobject]@{ ServerId = [pscustomobject]@{ ServerHostname = $global:SiteHost } } } }
function Get-VmsLog { [CmdletBinding()] param($LogType, $StartTime, $EndTime) [pscustomobject]@{ 'Local time' = '2026-12-29 09:00'; 'Log level' = 'Warning'; 'Message text' = 'Old log'; Category = 'Device'; 'Source name' = 'Gate 2' } }
function Invoke-WebRequest {
    [CmdletBinding()] param([switch]$UseBasicParsing, $Method, $Uri, $Body, $TimeoutSec)
    if ("$Uri" -like 'https://milestonedownload.blob.core.windows.net/*') {
        if (-not $global:Store) { throw 'The remote name could not be resolved' }
        $global:Asked += "$Uri"
        $hit = @($global:Store.Keys | Where-Object { "$Uri".EndsWith($_) })[0]
        if (-not $hit) { throw "404 $Uri" }
        return [pscustomobject]@{ RawContentStream = New-Object IO.MemoryStream (, [Text.Encoding]::UTF8.GetBytes([char]0xFEFF + $global:Store[$hit])) }
    }
    $global:Asked += "$Uri $($Body.query) $($Body.limit)"
    if ($global:OnePort -and $Uri -notmatch ':9428/') { throw 'Unable to connect to the remote server' }
    [pscustomobject]@{ RawContentStream = New-Object IO.MemoryStream (, [Text.Encoding]::UTF8.GetBytes(($global:LogLines -join "`n"))) }
}
function Invoke-Command {
    [CmdletBinding()] param([string]$ComputerName, [scriptblock]$ScriptBlock, $ArgumentList, $SessionOption)
    if ($global:Remote -eq 'refused') { throw (New-Object Management.Automation.ErrorRecord ((New-Object Exception 'A long text'), 'ServerNotTrusted,PSSessionStateBroken', 'OpenError', $null)) }
    $global:Remote = $ComputerName; & $ScriptBlock @ArgumentList
}
# Only Windows has all options of the real command.
if ($env:OS -ne 'Windows_NT') { function New-PSSessionOption { param([int]$OpenTimeout) } }

# ---- permissions (from the API Gateway) and who is logged in
$global:NoRead = $false; $global:Gw = 'https://mgmt/api/'
function Get-RegisteredService { param([guid]$ServiceType) [pscustomobject]@{ Type = [guid]'e46b7bf9-03ce-44eb-bbdc-8ba16d0aaa80'; UriArray = @($global:Gw) } }
function Get-LoginSettings { [pscustomobject]@{ IdentityTokenCache = [pscustomobject]@{ Token = 'TOKEN' } } }
function Invoke-RestMethod {
    [CmdletBinding()] param([string]$Uri, $Headers, $TimeoutSec)
    if ($Headers.Authorization -ne 'Bearer TOKEN') { throw 'no token' }
    if ($Uri -eq 'https://mgmt/api/rest/v1/securityNamespaces') { return ConvertFrom-Json '{"array":[{"id":"623d03f8-c5d5-46bc-a2f4-4c03562d4f85","securityActions":[{"name":"VIEW_LIVE","securityMask":2},{"name":"PLAYBACK","securityMask":4},{"name":"EXPORT","displayName":"Export","visible":true,"securityMask":8},{"name":"GENERIC_WRITE","displayName":"Edit","visible":false,"securityMask":1}]}]}' }
    if ($Uri -notlike "https://mgmt/api/rest/v1/effectivePermissions/623d03f8-c5d5-46bc-a2f4-4c03562d4f85[?]roleId=$(New-Id 31)") { throw "unexpected $Uri" }
    $all = @(21, 22, 23, 24 | ForEach-Object { @{ objectId = "$(New-Id $_)"; mask = $(if ($_ -eq 21) { 6 } else { 2 }) } }) + @{ objectId = '623d03f8-c5d5-46bc-a2f4-4c03562d4f85'; mask = 15 }
    if ($global:NoRead) { $all = @(@{ id = '623d03f8-c5d5-46bc-a2f4-4c03562d4f85'; mask = 2 }) }
    ConvertFrom-Json (ConvertTo-Json -Depth 5 @{ data = @{ isAdministrator = $false; objectPermissions = $all } })
}
$global:Online = 'LAB\rob  (10.0.0.5)', 'LAB\rob  (10.0.0.5)', 'operator (10.0.0.6)', 'NT AUTHORITY\NETWORK SERVICE  (10.0.0.1)', 'LAB\REC1$ (10.0.0.2)'
$global:Misses = 0
function Get-WhoIsOnline { [CmdletBinding()] param([double]$Timeout) if ($global:Misses -gt 0) { $global:Misses--; if ($global:Misses) { throw 'Timeout' } else { return [pscustomobject]@{ IdentityName = '' } } }; if (-not $global:Online) { throw 'Timeout of 15 seconds reached' }; $global:Online | ForEach-Object { [pscustomobject]@{ IdentityName = $_ } } }

# ---- server health, certificates, whether a camera will record, failover and roles that can see passwords
$global:Overall = @{}; $global:NoMotion = @(); $global:Rules = $null; $global:Services = @{}; $global:Lost = 0; $global:NoCounters = $false; $global:Free = @{}
function Get-VmsRoleMember { [CmdletBinding()] param($Role) [pscustomobject]@{ AccountName = 'rob' } }
function Get-VmsCameraMotion { [CmdletBinding()] param([Parameter(ValueFromPipeline)]$Camera) process { [pscustomobject]@{ Enabled = (-not ($global:NoMotion -ccontains $Camera.Name)) } } }
function New-TestRule([string]$name, [hashtable]$props, $on = $true) { [pscustomobject]@{ DisplayName = $name; EnableProperty = [pscustomobject]@{ Enabled = $on }; Properties = @($props.Keys | ForEach-Object { [pscustomobject]@{ Key = $_; Value = $props[$_] } }) } }
function Get-Service {
    foreach ($n in 'Milestone XProtect Management Server', 'Milestone XProtect Event Server', 'Print Spooler') {
        [pscustomobject]@{ Name = $n; DisplayName = $n; Status = $(if ($global:Services[$n]) { $global:Services[$n] } else { 'Running' }); StartType = 'Automatic' }
    }
    [pscustomobject]@{ Name = 'x'; DisplayName = 'Milestone XProtect Failover Server'; Status = 'Stopped'; StartType = 'Manual' }
}
function Get-Counter {
    [CmdletBinding()] param($ListSet, $Counter, $SampleInterval, $MaxSamples)
    if ($global:NoCounters) { return }
    if ($ListSet) { return [pscustomobject]@{ Paths = @('\VideoOS Recording Server Pipeline(*)\Medias lost/sec', '\VideoOS Recording Server Storage Archive(*)\ArchiveAvailable', '\VideoOS Recording Server Device(*)\Other') } }
    if (@($Counter) -match 'Other') { throw 'not asked for' }
    foreach ($lost in 0, $global:Lost) { [pscustomobject]@{ CounterSamples = @(
        [pscustomobject]@{ Path = '\\pc\videoos recording server pipeline(gate)\medias lost/sec'; InstanceName = 'gate'; CookedValue = $lost }
        [pscustomobject]@{ Path = '\\pc\videoos recording server pipeline(_total)\medias lost/sec'; InstanceName = '_total'; CookedValue = $lost }
        [pscustomobject]@{ Path = '\\pc\videoos recording server storage archive(_total)\archiveavailable'; InstanceName = '_total'; CookedValue = 0 }) } }
}
$global:FailGroups = @(); $global:FailServers = @()
function Get-VmsFailoverGroup { $global:FailGroups }
function Get-VmsFailoverRecorder { param($FailoverGroup, [switch]$HotStandby, [switch]$Unassigned) if ($FailoverGroup) { $global:FailServers | Where-Object { $_.Group -eq $FailoverGroup.Id } } }

# ---- hotfixes and Milestone Care
function New-Blob([string]$name, [string]$date) { "<Blob><Name>$name</Name><Properties><Last-Modified>$date</Last-Modified></Properties></Blob>" }
function New-BlobList([string]$blobs, [string]$next) { '<?xml version="1.0" encoding="utf-8"?><EnumerationResults><Blobs>' + $blobs + "</Blobs><NextMarker>$next</NextMarker></EnumerationResults>" }
$global:Store = $null; $global:Programs = @()
function New-Program($name, $version, $parent, $tag) { [pscustomobject]@{ DisplayName = $name; DisplayVersion = $version; ParentDisplayName = $parent; BundleTag = $tag } }
function Get-ItemProperty { [CmdletBinding()] param([string]$Path, [string]$LiteralPath, [string]$Name) if ($Path -like '*WOW6432Node*') { $global:Programs } }
$global:Licensed = @([pscustomobject]@{ DisplayName = 'XProtect Corporate 2025 R3'; ExpirationDate = 'Unrestricted'; CarePlus = '2029-09-30T00:00:00.0000000Z'; CarePremium = 'N/A' })
function Get-VmsLicensedProducts { [CmdletBinding()] param() if ($global:Licensed -is [string]) { throw $global:Licensed }; $global:Licensed }
