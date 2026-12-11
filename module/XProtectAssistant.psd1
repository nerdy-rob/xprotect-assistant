@{
    RootModule           = 'XProtectAssistant.psm1'
    ModuleVersion        = '2.0.0'
    GUID                 = '8f3c2b6e-4d1a-4c7e-9a52-3e1f0b7d6c21'
    Author               = 'nerdy-rob'
    CompanyName          = 'nerdy-rob'
    Copyright            = '(c) nerdy-rob. MIT licence.'
    Description          = 'Installs, updates and starts XProtect Assistant: a local app that turns plain-English Milestone XProtect admin tasks into MilestonePSTools PowerShell, with a built-in AI model. Downloads the installer from the project''s GitHub release and checks its SHA-256 before installing.'
    PowerShellVersion    = '5.1'
    CompatiblePSEditions = @('Desktop', 'Core')
    FunctionsToExport    = @('Install-XProtectAssistant', 'Update-XProtectAssistant', 'Get-XProtectAssistant',
                             'Start-XProtectAssistant', 'Uninstall-XProtectAssistant')
    CmdletsToExport      = @()
    VariablesToExport    = @()
    AliasesToExport      = @()
    PrivateData          = @{
        PSData = @{
            Tags         = @('Milestone', 'XProtect', 'MilestonePSTools', 'VMS', 'AI', 'Windows')
            LicenseUri   = 'https://github.com/nerdy-rob/xprotect-assistant/blob/main/LICENSE'
            ProjectUri   = 'https://github.com/nerdy-rob/xprotect-assistant'
            ReleaseNotes = 'https://github.com/nerdy-rob/xprotect-assistant/releases'
        }
    }
}
