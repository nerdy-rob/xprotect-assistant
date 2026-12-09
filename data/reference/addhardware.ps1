Connect-ManagementServer XProtect-MGMT -AcceptEula -force

# Create devicegroups
New-VmsDeviceGroup -DeviceCategory Camera -Path '/LGW/Outdoor'
New-VmsDeviceGroup -DeviceCategory Camera -Path '/LGW/Indoor'
New-VmsDeviceGroup -DeviceCategory Camera -Path '/SGW/Outdoor'
New-VmsDeviceGroup -DeviceCategory Camera -Path '/SGW/Indoor'
New-VmsDeviceGroup -DeviceCategory Microphone -Path '/Intercom microphones'
New-VmsDeviceGroup -DeviceCategory Speaker -Path '/Intercom speakers'
New-VmsDeviceGroup -DeviceCategory Input -Path '/Doorbells'
New-VmsDeviceGroup -DeviceCategory Output -Path '/Door openers'

# Add StableFPS hardware as defined in stablefps.csv
$rows = Import-Csv C:\Users\XProtectAdmin\Desktop\stablefps.csv

foreach ($row in $rows) {
    $hwParams = @{
        Name = $row.HardwareName
        Address = $row.Address
        Credential = [pscredential]::new($row.User,($row.Pass | ConvertTo-SecureString -AsPlainText -force))
        DriverNumber = 5000
        RecordingServer = Get-RecordingServer -Name $row.Recorder -ErrorAction Stop
    }
    
    $hardware = Add-VmsHardware @hwParams -ErrorAction Stop -Verbose

    # Configure the first StableFPS stream for all devices
    $hardware | Set-HardwareSetting -Name VideoCodec -Value H264
    $hardware | Set-HardwareSetting -Name VideoH264Files -Value $row.FileName

    # Configure the second stream for devices on REC1
    if ($row.Recorder -match 'XProtect-REC1.LarsenWH.com') {
        $hardware | Set-HardwareSetting -Name VideoCodec+-+Stream+2 -Value H264
        $hardware | Set-HardwareSetting -Name VideoH264Files+-+Stream+2 -Value $row.FileName2
    }

    # Fish out FPS from the filename and use this to set the frame rate for the StableFPS device
    if ($row.FileName -match '.+(\d+)FPS.*') {
        $hardware | Set-HardwareSetting -Name FPS -Value $Matches[1]
    }

    # Change the camera name
    $camera = $hardware | Get-VmsCamera -Channel 0
    $camera.Name = $row.CameraName
    $camera.Save()

    # Assign camera to camera device group
    $deviceGroup = $row.GroupPath
    Get-VmsDeviceGroup -Path "$deviceGroup" -Type Camera | Add-VmsDeviceGroupMember -Device $camera
}


# Configure additional settings for LGW Driveway 2 device

#Set LGW Driveway 2 StableFPS audio and input parameters
$hardware = Get-Hardware | Where-Object Name -eq 'LGW Driveway 2' | Select-Object -First 1
$hardware | Set-HardwareSetting -Name AudioEncoding -value 'G711'
$hardware | Set-HardwareSetting -Name AudioG711files -value 'Bach'
$hardware | Set-HardwareSetting -Name InputTriggerFrequency -value 10000

# Set LGW Driveway 2 mic/spkr/input/output device parameters
$microphoneDevice = $hardware | Get-Microphone | Where-Object Channel -eq 0
$microphoneDevice.Name = 'Drive office E intercom mic'
$microphoneDevice.Enabled = $true
$microphoneDevice.Save()
$speakerDevice = $hardware | Get-Speaker | Where-Object Channel -eq 0
$speakerDevice.Name = 'Drive office E intercom speaker'
$speakerDevice.Enabled = $true
$speakerDevice.Save()
$inputDevice = $hardware | Get-Input | Where-Object Channel -eq 0
$inputDevice.Name = 'Drive office E doorbell'
$inputDevice.Enabled = $true
$inputDevice.Save()
$outputDevice = $hardware | Get-Output | Where-Object Channel -eq 0
$outputDevice.Name = 'Drive office E door opener'
$outputDevice.Enabled = $true
$outputDevice.Save()


# Configure additional settings for LGW Driveway 4 device

# Set LGW Driveway 4 StableFPS audio and input parameters
$hardware = Get-Hardware | Where-Object Name -eq 'LGW Driveway 4' | Select-Object -First 1
$hardware | Set-HardwareSetting -Name AudioEncoding -value 'G711'
$hardware | Set-HardwareSetting -Name AudioG711files -value 'Bach'
$hardware | Set-HardwareSetting -Name InputTriggerFrequency -value 10000

# Set LGW Driveway 4 mic/spkr/input/output device parameters
$microphoneDevice = $hardware | Get-Microphone | Where-Object Channel -eq 0
$microphoneDevice.Name = 'Gate A intercom mic'
$microphoneDevice.Enabled = $true
$microphoneDevice.Save()
$speakerDevice = $hardware | Get-Speaker | Where-Object Channel -eq 0
$speakerDevice.Name = 'Gate A intercom speaker'
$speakerDevice.Enabled = $true
$speakerDevice.Save()
$inputDevice = $hardware | Get-Input | Where-Object Channel -eq 0
$inputDevice.Name = 'Gate A doorbell'
$inputDevice.Enabled = $true
$inputDevice.Save()
$outputDevice = $hardware | Get-Output | Where-Object Channel -eq 0
$outputDevice.Name = 'Gate A door opener'
$outputDevice.Enabled = $true
$outputDevice.Save()


# Add microphonesa, speakers, inouts, and outputs to device groups

$microphone = Get-Hardware | Get-Microphone | Where-Object Name -like '*intercom*'
Get-VmsDeviceGroup -Type Microphone -Name 'Intercom microphones' | Add-VmsDeviceGroupMember -Device $microphone
$speaker = Get-Hardware | Get-Speaker | Where-Object Name -like '*intercom*'
Get-VmsDeviceGroup -Type Speaker -Name 'Intercom speakers' | Add-VmsDeviceGroupMember -Device $speaker
$input = Get-Hardware | Get-Input | Where-Object Name -like '*doorbell*'
Get-VmsDeviceGroup -Type Input -Name 'Doorbells' | Add-VmsDeviceGroupMember -Device $input
$output = Get-Hardware | Get-Output | Where-Object Name -like '*door opener*'
Get-VmsDeviceGroup -Type Output -Name 'Door openers' | Add-VmsDeviceGroupMember -Device $output


Disconnect-ManagementServer

pause