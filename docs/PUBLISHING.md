# Publishing to the PowerShell Gallery

XProtect Assistant is published as a PowerShell module, `XProtectAssistant`, so people can install it the
same way they install MilestonePSTools:

```powershell
Install-Module XProtectAssistant -Scope CurrentUser
Install-XProtectAssistant
Start-XProtectAssistant
```

The module carries a copy of the app (about 1 MB). `Install-XProtectAssistant` copies it to
`%LOCALAPPDATA%\XProtectAssistant\app` (or `-Path`) and runs the app's `install.ps1`, which adds Python,
MilestonePSTools, Ollama and a model as usual and asks for administrator rights. `data\reference` (lab files
with camera logins) and personal files (`.env`, logs) are never packaged.

## One-time setup

1. Sign in at <https://www.powershellgallery.com> with a Microsoft account.
2. Under your account name, choose **API Keys** and create a key: glob pattern `XProtectAssistant`, scope
   **Push new packages and package versions**, and an expiry (365 days is the maximum). Copy it somewhere safe;
   the Gallery shows it only once. Anyone with the key can publish over your package.

## Each release

On a Windows machine with this repository (Python is needed for the build; `install.bat` provides it):

1. Update `VERSION` and `CHANGELOG.md`. The module version always comes from `VERSION`, and the Gallery
   refuses a version that was already published.
2. Test the package locally. Nothing goes to the Gallery:

   ```powershell
   .\tools\publish_module.ps1 -LocalTest
   ```

   This builds `dist-module\XProtectAssistant`, checks the manifest, publishes to a temporary folder
   repository, installs the module from it, runs `Install-XProtectAssistant -NoSetup` into a temporary folder,
   checks the files, then removes the test install, the folders and the temporary repository.
3. Publish:

   ```powershell
   .\tools\publish_module.ps1
   ```

   It asks for the API key without showing it. The package appears at
   <https://www.powershellgallery.com/packages/XProtectAssistant> after the Gallery's automatic checks, usually
   within a few minutes. A package can be unlisted from the Gallery website but not deleted, so test first.

If `.\tools\publish_module.ps1` will not run because of the execution policy, run
`Set-ExecutionPolicy -Scope Process Bypass` in that window first.

## For people installing it

- PowerShell must be allowed to run module scripts: `Set-ExecutionPolicy -Scope CurrentUser RemoteSigned`
  (Windows Server already allows this; Windows 10 and 11 do not by default). Anyone already using
  MilestonePSTools has done this.
- To update: `Update-Module XProtectAssistant`, open a new PowerShell window, run `Install-XProtectAssistant`.
  Settings in `.env` and pending undo actions are kept.
- `Get-XProtectAssistant` shows the app folder and the installed and module versions.
