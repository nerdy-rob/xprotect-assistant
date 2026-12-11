# Checks that every script in training/examples/*.ps1x is valid PowerShell (parse only; nothing is run).
$ErrorActionPreference = 'Stop'
$bad = 0; $count = 0
foreach ($file in Get-ChildItem (Join-Path $PSScriptRoot 'examples') -Filter *.ps1x) {
    $blocks = [regex]::Split((Get-Content $file.FullName -Raw), '(?m)^(?=### (?!EXPLAIN))')
    foreach ($block in $blocks | Where-Object { $_.Trim() }) {
        $lines = $block -split "`r?`n"
        $header = $lines[0]
        $script = ($lines | Select-Object -Skip 1 | Where-Object { $_ -notmatch '^### EXPLAIN ' }) -join "`n"
        $count++
        $errors = $null
        [void][System.Management.Automation.Language.Parser]::ParseInput($script, [ref]$null, [ref]$errors)
        foreach ($e in $errors) {
            $bad++
            Write-Host "$($file.Name) $header : line $($e.Extent.StartLineNumber): $($e.Message)"
        }
    }
}
Write-Host "$count example scripts parsed, $bad errors"
if ($bad) { exit 1 }
