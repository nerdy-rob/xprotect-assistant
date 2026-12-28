<#
.SYNOPSIS
    Uploads the fine-tuned model from train-on-windows.ps1 to Hugging Face, with a model card.

.DESCRIPTION
    Uploads <folder>\merged (the full fine-tuned model) to a public Hugging Face model repository, creating it if
    needed. The installer build downloads it from there and converts it (set MODEL_ID in .github/workflows/build.yml).
    The first time, it asks you to sign in: paste a Hugging Face access token with "Write" permission
    (huggingface.co > Settings > Access Tokens). The token is kept in <folder>\hf, not in the repository.

    Lower-case name so a lab console that can't type capitals can run it:
        powershell -executionpolicy bypass -file m.ps1
#>
[CmdletBinding()]
param(
    [string]$Repo = 'nerdy-rob/xprotect-assistant-qwen3-1.7b',
    [string]$Folder = 'C:\xpa-training'
)
$ErrorActionPreference = 'Stop'
$env:HF_HOME = Join-Path $Folder 'hf'
$env:PYTHONUTF8 = '1'
$hf = Join-Path $Folder 'venv\Scripts\hf.exe'
$merged = Join-Path $Folder 'merged'
if (-not (Test-Path (Join-Path $merged 'config.json'))) { throw "No trained model in $merged; run train-on-windows.ps1 first." }
if (-not (Test-Path $hf)) { throw "The Hugging Face tool is missing ($hf); run train-on-windows.ps1 first." }

# Sign in once (the token is stored under HF_HOME).
# (Windows PowerShell treats a native tool's error output as an error under 'Stop', so relax it for this check.)
$ErrorActionPreference = 'Continue'
& $hf auth whoami *> $null
$signedIn = $LASTEXITCODE -eq 0
$ErrorActionPreference = 'Stop'
if (-not $signedIn) {
    Write-Host 'Sign in to Hugging Face: paste an access token with Write permission, then press Enter.' -ForegroundColor Cyan
    & $hf auth login
    if ($LASTEXITCODE -ne 0) { throw 'Sign-in failed.' }
}
Write-Host "Signed in as: $((& $hf auth whoami) -join ' ')"

# Licence and model card.
$license = Get-ChildItem (Join-Path $env:HF_HOME 'hub\models--Qwen--Qwen3-1.7B\snapshots') -Recurse -Filter LICENSE -ErrorAction SilentlyContinue | Select-Object -First 1
if ($license -and -not (Test-Path (Join-Path $merged 'LICENSE'))) { Copy-Item $license.FullName (Join-Path $merged 'LICENSE') }
$scores = ''
foreach ($f in 'base_replies.jsonl', 'tuned_replies.jsonl') {
    $p = Join-Path $Folder $f
    if (Test-Path $p) {
        $rows = @(Get-Content $p -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json })
        $line = foreach ($k in 'json', 'real_commands', 'uses_command', 'approval') { '{0} {1}/{2}' -f $k, @($rows | Where-Object { $_.checks.$k }).Count, $rows.Count }
        $scores += "- $(if ($f -like 'base*') { 'Qwen3-1.7B' } else { 'This model' }): $($line -join ', ')`n"
    }
}
$card = @"
---
license: apache-2.0
base_model: Qwen/Qwen3-1.7B
language: [en]
pipeline_tag: text-generation
tags: [milestone, xprotect, powershell, milestonepstools, lora]
---

# XProtect Assistant: Qwen3-1.7B fine-tuned for MilestonePSTools

The built-in model of [XProtect Assistant](https://github.com/nerdy-rob/xprotect-assistant), a local app that turns
plain-English Milestone XProtect admin tasks into MilestonePSTools PowerShell. Read-only scripts run straight away;
anything that changes the system waits for approval.

It is [Qwen/Qwen3-1.7B](https://huggingface.co/Qwen/Qwen3-1.7B) with a LoRA adapter merged in, trained on:

- one written example for each of the 291 MilestonePSTools commands (question, explanation, script, and whether it
  changes anything), checked against the command syntax and parsed as PowerShell
- the official command examples from [MilestonePSTools](https://github.com/milestonesys/MilestonePSTools) (Apache 2.0)

Each example uses the exact prompt the app sends. The reply is JSON with ``explanation``, ``powershell_code`` and
``requires_approval``. Training code and data: [training/](https://github.com/nerdy-rob/xprotect-assistant/tree/main/training).

## Scores on 29 held-out questions (no VMS; reply checks only)

$scores
Checks: valid JSON; only real commands and parameters; uses the command asked about; correct approval flag.

## Limits

It learns how the commands work, not any particular system: camera and server names come from live lookups in the
app. It is still a small model and gets scripts wrong, so the app keeps its approval step and safety checks.
Property names in some training examples have not been checked against a live VMS.

Apache 2.0, like the base model.
"@
[IO.File]::WriteAllText((Join-Path $merged 'README.md'), $card, (New-Object Text.UTF8Encoding $false))

Write-Host "Uploading $merged to https://huggingface.co/$Repo (about 3.5 GB)..." -ForegroundColor Cyan
& $hf upload $Repo $merged . --repo-type model --commit-message 'Fine-tuned for XProtect Assistant'
if ($LASTEXITCODE -ne 0) { throw 'Upload failed.' }
Write-Host "Done: https://huggingface.co/$Repo" -ForegroundColor Green
