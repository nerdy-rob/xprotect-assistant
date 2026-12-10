<#
.SYNOPSIS
    Builds the XProtectAssistant module and publishes it to the PowerShell Gallery (or tests it locally).
.DESCRIPTION
    1. Runs tools\build_module.py to make dist-module\XProtectAssistant (the module with a copy of the app).
    2. Checks the module manifest.
    3. -LocalTest: publishes to a temporary folder repository, installs the module from it for the current
       user, copies the app into a temporary folder with Install-XProtectAssistant -NoSetup and checks the
       files. Nothing goes to the PowerShell Gallery.
       Otherwise: publishes to the PowerShell Gallery with your API key.
    See docs\PUBLISHING.md.
.EXAMPLE
    .\tools\publish_module.ps1 -LocalTest
.EXAMPLE
    .\tools\publish_module.ps1
    Asks for the API key without showing it, then publishes.
#>
[CmdletBinding()]
param(
    [switch]$LocalTest
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$moduleDir = Join-Path $root 'dist-module\XProtectAssistant'

# ---- 1. build
$python = Join-Path $root '.venv\Scripts\python.exe'
if (-not (Test-Path $python)) {
    $cmd = Get-Command python.exe -ErrorAction SilentlyContinue
    if (-not $cmd) { throw 'Python not found. Run install.bat first (it creates .venv), or install Python 3.10+.' }
    $python = $cmd.Source
}
& $python (Join-Path $root 'tools\build_module.py')
if ($LASTEXITCODE -ne 0) { throw 'Build failed (see above).' }

# ---- 2. check the manifest
$manifest = Test-ModuleManifest -Path (Join-Path $moduleDir 'XProtectAssistant.psd1')
Write-Host "Manifest OK: $($manifest.Name) $($manifest.Version), exports $(@($manifest.ExportedFunctions.Keys) -join ', ')" -ForegroundColor Green

$usePSResourceGet = [bool](Get-Command Publish-PSResource -ErrorAction SilentlyContinue)

if ($LocalTest) {
    # ---- 3a. local round trip: publish to a folder repository, install from it, copy the app
    $stamp = Get-Date -Format 'yyyyMMddHHmmss'
    $repoDir = Join-Path $env:TEMP "xpa-repo-$stamp"
    $appDir = Join-Path $env:TEMP "xpa-app-$stamp"
    $repoName = "XpaLocalTest$stamp"
    New-Item -ItemType Directory -Path $repoDir | Out-Null
    # Install-XProtectAssistant remembers the folder it used; keep the real setting and put it back afterwards.
    $state = Join-Path $env:LOCALAPPDATA 'XProtectAssistant\module.json'
    $savedState = if (Test-Path $state) { Get-Content $state -Raw } else { $null }
    try {
        if ($usePSResourceGet) {
            Register-PSResourceRepository -Name $repoName -Uri $repoDir -Trusted
            Publish-PSResource -Path $moduleDir -Repository $repoName
            Install-PSResource -Name XProtectAssistant -Repository $repoName -Scope CurrentUser -Reinstall -TrustRepository
        }
        else {
            Register-PSRepository -Name $repoName -SourceLocation $repoDir -PublishLocation $repoDir -InstallationPolicy Trusted
            Publish-Module -Path $moduleDir -Repository $repoName
            Install-Module -Name XProtectAssistant -Repository $repoName -Scope CurrentUser -Force
        }
        $nupkg = Get-ChildItem $repoDir -Filter *.nupkg | Select-Object -First 1
        Write-Host "Package: $($nupkg.Name) ($([math]::Round($nupkg.Length / 1KB)) KB)" -ForegroundColor Green

        Remove-Module XProtectAssistant -ErrorAction SilentlyContinue
        Import-Module XProtectAssistant -RequiredVersion $manifest.Version -Force
        Install-XProtectAssistant -Path $appDir -NoSetup
        $expected = @('main.py', 'reports.py', 'launcher.py', 'install.ps1', 'install.bat', 'start.bat', 'VERSION',
                      '.env.example', 'requirements.txt', 'static\index.html', 'data\commands_index.json',
                      'data\commands_docs.json', 'data\reference_examples.json')
        $missing = @($expected | Where-Object { -not (Test-Path (Join-Path $appDir $_)) })
        if ($missing) { throw "Missing after Install-XProtectAssistant: $($missing -join ', ')" }
        if (Test-Path (Join-Path $appDir 'env.example')) { throw 'env.example was not renamed to .env.example' }
        if (Test-Path (Join-Path $appDir 'data\reference')) { throw 'data\reference should not be in the package' }
        $info = Get-XProtectAssistant -Path $appDir
        if ($info.InstalledVersion -ne "$($manifest.Version)") { throw "Installed version $($info.InstalledVersion), expected $($manifest.Version)" }
        Write-Host "Local test passed: the module installs and copies the app ($($info.InstalledVersion))." -ForegroundColor Green
        Write-Host "Note: this test pointed Install-XProtectAssistant at a temporary folder. Run Install-XProtectAssistant (without -Path) for a real install." -ForegroundColor Gray
    }
    finally {
        Remove-Module XProtectAssistant -ErrorAction SilentlyContinue
        # Take away the test install of the module, so the real one comes from the PowerShell Gallery.
        if ($usePSResourceGet) {
            Uninstall-PSResource -Name XProtectAssistant -Version "$($manifest.Version)" -Scope CurrentUser -ErrorAction SilentlyContinue
            Unregister-PSResourceRepository -Name $repoName -ErrorAction SilentlyContinue
        }
        else {
            Uninstall-Module -Name XProtectAssistant -RequiredVersion $manifest.Version -ErrorAction SilentlyContinue
            Unregister-PSRepository -Name $repoName -ErrorAction SilentlyContinue
        }
        # The test copy and the temporary repository are throwaway folders made by this script.
        Remove-Item -LiteralPath $repoDir, $appDir -Recurse -Force -ErrorAction SilentlyContinue
        if ($null -ne $savedState) { Set-Content -LiteralPath $state -Value $savedState -Encoding UTF8 }
        elseif (Test-Path $state) { Remove-Item -LiteralPath $state -Force }
    }
    return
}

# ---- 3b. publish to the PowerShell Gallery
$secure = Read-Host -Prompt 'PowerShell Gallery API key (input hidden)' -AsSecureString
$apiKey = [Runtime.InteropServices.Marshal]::PtrToStringBSTR([Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure))
if (-not $apiKey) { throw 'No API key given; nothing was published.' }
Write-Host "Publishing XProtectAssistant $($manifest.Version) to the PowerShell Gallery..."
if ($usePSResourceGet) { Publish-PSResource -Path $moduleDir -Repository PSGallery -ApiKey $apiKey }
else { Publish-Module -Path $moduleDir -Repository PSGallery -NuGetApiKey $apiKey }
Write-Host "Published. It appears at https://www.powershellgallery.com/packages/XProtectAssistant after the Gallery's checks (usually a few minutes)." -ForegroundColor Green
