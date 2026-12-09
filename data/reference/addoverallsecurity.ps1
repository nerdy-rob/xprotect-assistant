$ErrorActionPreference = 'Stop'

$scriptDir = $PSScriptRoot

$mgmtServer = "XProtect-MGMT"

Write-Host "" ; Write-Host "Connecting to Management Server: $mgmtServer" -ForegroundColor Yellow

# connect to management server
Connect-ManagementServer $mgmtServer -AcceptEula -Force

# clear cache in case this script is ran more than once in the same PowerShell session
Clear-VmsCache

Write-Host "" ; Write-Host "Connected to $mgmtServer" -ForegroundColor Green

Write-Host "" ; Write-Host "---------------------------------------------------" ; Write-Host ""
# Add overall security settings as defined in respective json files
# If role exist: Existing role permissions will be overwritten
# If role does not exist: Role will be created and settings applied

# role definition files
$roleDefs = @(
    @{
        Name = "General Staff"
        Path = "$scriptDir\overallsecurity_generalstaff.json"
    },
    @{
        Name = "Operators"
        Path = "$scriptDir\overallsecurity_operators.json"
    },
    @{
        Name = "Supervisors"
        Path = "$scriptDir\overallsecurity_supervisors.json"
    }
)

$roleSummary = @()

ForEach ($role in $roleDefs) {
    
    Try {
        
        Write-Host "Importing '$($role.Name)' Role From File '$(Split-Path $role.Path -Leaf)'" -ForegroundColor Yellow
        
        Write-Host ""

        $roleSummary += Import-VmsRole -Path $role.Path -Confirm:$false -Force

        Write-Host "" ; Write-Host "Imported Role '$($role.Name)'" -ForegroundColor Green

        Write-Host "" ; Write-Host "---------------------------------------------------" ; Write-Host ""
    }
    Catch {

        Write-Host "Error Importing '$($role.Name)' Role From File '$(Split-Path $role.Path -Leaf)'"

        Write-Host "Error Message: $($_.Exception.Message)"

        Write-Host "" ; Write-Host "---------------------------------------------------" ; Write-Host ""

        exit

    }

}

# output summary of configured roles
Write-Host "Execution Summary:" -ForegroundColor Green ; Write-Host ""
$roleSummary

Write-Host "" ; Write-Host "---------------------------------------------------" ; Write-Host ""

# dispose connection to management server
Disconnect-ManagementServer

Write-Host "Management Server $mgmtServer Disconnected" -ForegroundColor Yellow

Write-Host "" ; Write-Host "---------------------------------------------------" ; Write-Host ""

Read-Host "Press any key to exit..."