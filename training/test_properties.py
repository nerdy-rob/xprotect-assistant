"""Run: python training/test_properties.py   (checks properties.py on scripts that are known to be right or wrong)"""
from properties import problems

G = "Get-VmsDeviceGroup -Type Camera -Recurse"
WRONG = {
    G + " | Where-Object Enabled | Select-Object Name": "CameraGroup has no property Enabled",
    G + " | Select-Object Name, @{ n = 'Count'; e = { ($_ | Get-VmsDeviceGroupMember).DeviceGroup } }": "Camera has no property DeviceGroup",
    G + " | ForEach-Object {\n  [pscustomobject]@{ Group = $_.Name; Subgroups = ($_ | Get-VmsDeviceGroupMember).DeviceGroup | Select-Object -ExpandProperty Name }\n}": "Camera has no property DeviceGroup",
    "foreach ($c in Get-VmsCamera) { \"$($c.IpAddress)\" }": "Camera has no property IpAddress",
    "$g = " + G + "\n$g | ForEach-Object { $_.CameraCount }": "CameraGroup has no property CameraCount",
    "Get-VmsCamera | Where-Object { $_.Recording -eq $false } | Select-Object Name": "Camera has no property Recording",
    "Get-VmsHardware |\n    Sort-Object MacAddress | Format-Table Name": "Hardware has no property MacAddress",
}
RIGHT = [
    G + " | ForEach-Object { [pscustomobject]@{ Group = $_.Name; Cameras = @($_ | Get-VmsDeviceGroupMember).Count } } | Sort-Object Cameras",
    "Get-VmsCamera | Select-Object Name, @{ n = 'X'; e = { $_.Id } } | Where-Object X -eq 1 | Sort-Object X",
    "Get-VmsCamera | Where-Object Name -like '*Lobby.Gate*' | Select-Object -First 5 Name, Enabled | Format-Table -AutoSize | Out-String -Width 200",
    "Get-VmsCamera | Group-Object Enabled | Select-Object Name, Count",
    "$c = Get-VmsCamera\n$c = 5\n$c.Anything",
    "Get-VmsCamera | Get-VmsCameraMotion | Select-Object @{ n = 'Camera'; e = { $_.Camera.Name } }, Enabled",
    "Get-VmsCamera | Select-Object Name | Export-Csv -Path (Join-Path $env:XPA_OUT_DIR 'a.csv') -NoTypeInformation",
]
bad = [(s, problems(s)) for s, p in WRONG.items() if p not in problems(s)] + [(s, problems(s)) for s in RIGHT if problems(s)]
for s, p in bad:
    print("FAIL", s, "->", p)
print(f"{len(WRONG) + len(RIGHT)} scripts, {len(bad)} failed")
raise SystemExit(1 if bad else 0)
