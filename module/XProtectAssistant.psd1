@{
    # ModuleVersion is set from the VERSION file by tools\build_module.py; keep the two in step.
    RootModule           = 'XProtectAssistant.psm1'
    ModuleVersion        = '1.1.1'
    GUID                 = '6cb8eff5-a876-4d6d-91a4-3bcaebea9f26'
    Author               = 'Robert Cannizzaro'
    Copyright            = '(c) 2026 Robert Cannizzaro. MIT License.'
    Description          = 'Installs and starts XProtect Assistant, a local chat app that turns plain-English Milestone XProtect admin tasks into MilestonePSTools PowerShell. Read-only scripts run straight away; anything that changes XProtect waits for your approval. Works with a local Ollama model or a cloud model. Experimental: try it on a test system first.'
    PowerShellVersion    = '5.1'
    CompatiblePSEditions = @('Desktop', 'Core')
    FunctionsToExport    = @('Install-XProtectAssistant', 'Start-XProtectAssistant', 'Get-XProtectAssistant')
    CmdletsToExport      = @()
    VariablesToExport    = @()
    AliasesToExport      = @()
    PrivateData          = @{
        PSData = @{
            Tags         = @('Milestone', 'XProtect', 'MilestonePSTools', 'VMS', 'AI', 'Ollama', 'Windows')
            LicenseUri   = 'https://github.com/nerdy-rob/xprotect-assistant/blob/main/LICENSE'
            ProjectUri   = 'https://github.com/nerdy-rob/xprotect-assistant'
            IconUri      = 'https://raw.githubusercontent.com/nerdy-rob/xprotect-assistant/main/static/icon-256.png'
            ReleaseNotes = 'See https://github.com/nerdy-rob/xprotect-assistant/blob/main/CHANGELOG.md'
        }
    }
}
