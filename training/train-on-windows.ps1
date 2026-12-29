<#
.SYNOPSIS
    Fine-tunes the built-in model on a Windows machine with an NVIDIA GPU, end to end.

.DESCRIPTION
    Everything goes in one folder (default C:\xpa-training), including a private copy of Python, so nothing else
    on the machine changes. Steps, each skipped when already done so a second run carries on where it stopped:
      1. check the GPU                      6. score the current model on the held-out questions
      2. Python 3.12 (private copy)         7. train (LoRA) and merge
      3. Python packages (PyTorch + CUDA)   8. score the trained model
      4. this repository (main)             9. convert it to the app's format (ONNX int4, DirectML)
      5. training data, with the prompts from the installed app (XProtectAssistant.exe --prompts)
    A log is written to train.log in that folder. To try the trained model in the app, set
    LOCAL_MODEL_PATH=<folder>\model-tuned in the app's settings (tray icon > Settings) and restart the app.

    The file name is lower case so it can be fetched and run on a lab machine whose console can't type capitals:
        curl.exe --location --output t.ps1 raw.githubusercontent.com/nerdy-rob/xprotect-assistant/main/training/train-on-windows.ps1
        powershell -executionpolicy bypass -file t.ps1
    Add -retrain to train again after the examples change.

    To run a round unattended after another job on the same card:
        -Python <python.exe>    use this Python 3.12 instead of installing a private copy
        -FromRelease            take the training data, prompts included, from the "training-data" pre-release, so
                                the app need not be installed
        -Compare <model>        also score an earlier model (a Hugging Face id or a folder) on the same script questions
#>
[CmdletBinding()]
param(
    [string]$Folder = 'C:\xpa-training',
    [string]$Branch = 'main',
    [switch]$SkipBaseScore,
    [switch]$Retrain,   # train, score and convert again (keeps Python, packages and the before score)
    [double]$Epochs = 3,
    [string]$Python = '',
    [switch]$FromRelease,
    [string]$Compare = ''
)
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
New-Item -ItemType Directory -Force -Path $Folder | Out-Null
if ($Retrain) {
    # Keep what the last round made: its app model and replies get the date in their name.
    foreach ($f in 'model-tuned', 'tuned_replies.jsonl', 'report_replies.jsonl', 'misses_replies.jsonl', 'misses_report_replies.jsonl') {
        $old = Join-Path $Folder $f
        if (Test-Path $old) { Rename-Item $old ('{0}-{1:yyyyMMdd-HHmm}{2}' -f [IO.Path]::GetFileNameWithoutExtension($f), (Get-Item $old).LastWriteTime, [IO.Path]::GetExtension($f)) }
    }
}
if ($Retrain) { Remove-Item (Join-Path $Folder 'done-score-misses'), (Join-Path $Folder 'done-train'), (Join-Path $Folder 'done-score-tuned'), (Join-Path $Folder 'done-convert'), (Join-Path $Folder 'done-score-reports') -ErrorAction SilentlyContinue; Remove-Item (Join-Path $Folder 'checkpoints') -Recurse -Force -ErrorAction SilentlyContinue }
Start-Transcript -Path (Join-Path $Folder 'train.log') -Append | Out-Null
$env:HF_HOME = Join-Path $Folder 'hf'
$env:PYTHONUTF8 = '1'
$env:PYTHONIOENCODING = 'utf-8'
# Newer transformers fetch optional "hub kernels" that need Triton, which doesn't run on Windows: turn them off.
$env:USE_HUB_KERNELS = '0'

function Step([string]$t) { Write-Host ''; Write-Host "==> $(Get-Date -Format 'HH:mm:ss') $t" -ForegroundColor Cyan }
function Done([string]$name) { Test-Path (Join-Path $Folder "done-$name") }
function Mark([string]$name) { Set-Content -Path (Join-Path $Folder "done-$name") -Value (Get-Date -Format o) }
function Run {
    # Run a program and stop if it fails. Windows PowerShell treats stderr as an error under 'Stop'.
    param([string]$Exe, [string[]]$Arguments)
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    try { & $Exe @Arguments 2>&1 | ForEach-Object { "$_" } } finally { $ErrorActionPreference = $old }
    if ($LASTEXITCODE -ne 0) { throw "$(Split-Path $Exe -Leaf) $($Arguments -join ' ') failed with exit code $LASTEXITCODE" }
}

try {
    Step '1. GPU'
    Run 'nvidia-smi' @('--query-gpu=name,memory.total,driver_version', '--format=csv')

    $pyDir = Join-Path $Folder 'python'
    $py = if ($Python) { $Python } else { Join-Path $pyDir 'python.exe' }
    Step '2. Python 3.12 (private copy)'
    if (-not (Test-Path $py)) {
        $setup = Join-Path $Folder 'python-3.12.10-amd64.exe'
        Invoke-WebRequest 'https://www.python.org/ftp/python/3.12.10/python-3.12.10-amd64.exe' -OutFile $setup -UseBasicParsing
        $sig = Get-AuthenticodeSignature $setup
        if ($sig.Status -ne 'Valid' -or $sig.SignerCertificate.Subject -notlike '*Python Software Foundation*') { throw "Python installer signature check failed ($($sig.Status))" }
        $p = Start-Process $setup -ArgumentList '/quiet', 'InstallAllUsers=0', "TargetDir=$pyDir", 'PrependPath=0', 'Include_launcher=0', 'Shortcuts=0', 'Include_test=0', 'AssociateFiles=0' -Wait -PassThru
        if ($p.ExitCode -ne 0 -or -not (Test-Path $py)) { throw "Python install failed ($($p.ExitCode))" }
    }
    Run $py @('--version')

    $venvPy = Join-Path $Folder 'venv\Scripts\python.exe'
    Step '3. Python packages'
    if (-not (Done 'packages')) {
        if (-not (Test-Path $venvPy)) { Run $py @('-m', 'venv', (Join-Path $Folder 'venv')) }
        Run $venvPy @('-m', 'pip', 'install', '--quiet', '--upgrade', 'pip')
        Run $venvPy @('-m', 'pip', 'install', '--quiet', 'torch', '--index-url', 'https://download.pytorch.org/whl/cu126')
        Run $venvPy @('-m', 'pip', 'install', '--quiet', 'transformers', 'peft', 'accelerate', 'huggingface_hub', 'sentencepiece',
                      'onnxruntime-genai==0.14.1', 'onnxruntime', 'onnx', 'onnx_ir')
        Mark 'packages'
    }
    Run $venvPy @('-m', 'pip', 'uninstall', '--quiet', '--yes', 'kernels')
    Run $venvPy @('-c', "import torch; ok = torch.cuda.is_available(); print('PyTorch', torch.__version__, 'CUDA', ok, torch.cuda.get_device_name(0) if ok else ''); raise SystemExit(0 if ok else 1)")

    $repo = Join-Path $Folder 'repo'
    Step "4. Repository ($Branch)"
    if (Test-Path $repo) { Remove-Item $repo -Recurse -Force }
    $zip = Join-Path $Folder 'repo.zip'
    Invoke-WebRequest "https://codeload.github.com/nerdy-rob/xprotect-assistant/zip/refs/heads/$Branch" -OutFile $zip -UseBasicParsing
    Expand-Archive $zip -DestinationPath (Join-Path $Folder 'unzip') -Force
    Move-Item (Get-ChildItem (Join-Path $Folder 'unzip') -Directory | Select-Object -First 1).FullName $repo
    Remove-Item (Join-Path $Folder 'unzip'), $zip -Recurse -Force

    $data = Join-Path $Folder 'data'
    Step '5. Training data'
    New-Item -ItemType Directory -Force -Path $data | Out-Null
    Push-Location $repo
    try {
        Run $venvPy @('training/examples.py')
        Run $venvPy @('training/build_dataset.py')
    } finally { Pop-Location }
    if ($FromRelease) {
        foreach ($f in 'train.jsonl', 'eval.jsonl', 'reports-train.jsonl', 'reports-test.jsonl') {
            Invoke-WebRequest "https://github.com/nerdy-rob/xprotect-assistant/releases/download/training-data/$f" -OutFile (Join-Path $data $f) -UseBasicParsing
        }
        Get-FileHash (Join-Path $data '*.jsonl') | ForEach-Object { Write-Host "$($_.Hash.ToLower())  $(Split-Path $_.Path -Leaf)" }
    } else {
    # The app can be installed on any drive: the installer records where (older installers: the Start menu shortcut).
    $appDir = (Get-ItemProperty 'HKLM:\SOFTWARE\XProtectAssistant' -Name InstallDir -ErrorAction SilentlyContinue).InstallDir
    $lnk = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\XProtect Assistant\XProtect Assistant.lnk'
    if (-not $appDir -and (Test-Path $lnk)) { $appDir = Split-Path (New-Object -ComObject WScript.Shell).CreateShortcut($lnk).TargetPath }
    if (-not $appDir) { $appDir = Join-Path $env:ProgramFiles 'XProtect Assistant' }
    $exe = Join-Path $appDir 'XProtectAssistant.exe'
    if (-not (Test-Path $exe)) { throw "XProtect Assistant is not installed ($exe); it is needed for the prompts." }
    Run $exe @('--prompts', (Join-Path $repo 'training\out\questions.jsonl'), (Join-Path $data 'all.jsonl'))
    Run $venvPy @('-c', "import json,sys; d=sys.argv[1]; rows=[json.loads(l) for l in open(d+'/all.jsonl',encoding='utf-8')]; [open(d+f'/{s}.jsonl','w',encoding='utf-8').writelines(json.dumps(r,ensure_ascii=False)+'\n' for r in rows if r['split']==s) for s in ('train','eval')]; print(len(rows),'examples')", $data)
    Run $venvPy @((Join-Path $repo 'training\reports.py'), '--out', $data)
    }

    Push-Location $Folder
    try {
        if (-not $SkipBaseScore -and -not (Done 'score-base')) {
            Step '6. Score the current model'
            Run $venvPy @((Join-Path $repo 'training\score.py'), '--model', 'Qwen/Qwen3-1.7B', '--data', (Join-Path $data 'eval.jsonl'), '--out', 'base_replies.jsonl')
            Mark 'score-base'
        }
        if (-not (Done 'train')) {
            Step '7. Train (about an hour)'
            Run $venvPy @((Join-Path $repo 'training\train_lora.py'), '--data', (Join-Path $data 'train.jsonl'), (Join-Path $data 'reports-train.jsonl'), '--eval', (Join-Path $data 'eval.jsonl'), '--out', 'merged', '--epochs', "$Epochs")
            Mark 'train'
        }
        if (-not (Done 'score-tuned')) {
            Step '8. Score the trained model'
            Run $venvPy @((Join-Path $repo 'training\score.py'), '--model', 'merged', '--data', (Join-Path $data 'eval.jsonl'), '--out', 'tuned_replies.jsonl')
            Mark 'score-tuned'
        }
        if (-not (Done 'score-reports')) {
            Step '8b. Score choosing a report'
            Run $venvPy @((Join-Path $repo 'training\score_reports.py'), '--model', 'merged', '--data', (Join-Path $data 'reports-test.jsonl'), '--out', 'report_replies.jsonl')
            Mark 'score-reports'
        }
        if (-not (Done 'score-misses')) {
            Step '8d. Questions that went wrong before (tests/eval/misses*.jsonl)'
            Run $venvPy @((Join-Path $repo 'training\score.py'), '--model', 'merged', '--data', (Join-Path $repo 'tests\eval\misses.jsonl'), '--out', 'misses_replies.jsonl')
            Run $venvPy @((Join-Path $repo 'training\score_reports.py'), '--model', 'merged', '--data', (Join-Path $repo 'tests\eval\misses-reports.jsonl'), '--out', 'misses_report_replies.jsonl')
            Mark 'score-misses'
        }
        if ($Compare -and -not (Done 'score-compare')) {
            Step "8c. Score the earlier model ($Compare)"
            Run $venvPy @((Join-Path $repo 'training\score.py'), '--model', $Compare, '--data', (Join-Path $data 'eval.jsonl'), '--out', 'compare_replies.jsonl')
            Mark 'score-compare'
        }
        # Earlier replies are checked again, so every total uses the same checks.
        foreach ($f in 'base_replies.jsonl', 'compare_replies.jsonl') {
            if (Test-Path $f) { Step "Checks again: $f"; Run $venvPy @((Join-Path $repo 'training\score.py'), '--rescore', $f, '--data', (Join-Path $data 'eval.jsonl')) }
        }
        if (-not (Done 'convert')) {
            Step '9. Convert for the app (ONNX int4, DirectML)'
            Copy-Item (Join-Path $env:HF_HOME 'hub\models--Qwen--Qwen3-1.7B\snapshots\*\LICENSE') 'merged\LICENSE' -ErrorAction SilentlyContinue
            if (Test-Path 'model-tuned') { Remove-Item 'model-tuned' -Recurse -Force }
            Run $venvPy @('-m', 'onnxruntime_genai.models.builder', '-m', 'Qwen/Qwen3-1.7B', '-i', 'merged', '-o', 'model-tuned', '-p', 'int4', '-e', 'dml', '-c', 'convert-cache', '--extra_options', 'hf_token=false')
            if (Test-Path 'merged\LICENSE') { Copy-Item 'merged\LICENSE' 'model-tuned\LICENSE.txt' }
            Set-Content 'model-tuned\model_name.txt' 'Qwen3-1.7B int4, fine-tuned for XProtect Assistant'
            Set-Content 'model-tuned\chooses_reports.txt' 'This model was trained to choose a built-in report (training/reports.py).'
            Remove-Item 'convert-cache' -Recurse -Force -ErrorAction SilentlyContinue
            Mark 'convert'
        }
    } finally { Pop-Location }

    Step 'Finished'
    foreach ($f in 'base_replies.jsonl', 'compare_replies.jsonl', 'tuned_replies.jsonl') {
        $path = Join-Path $Folder $f
        if (Test-Path $path) {
            $rows = @(Get-Content $path -Encoding UTF8 | ForEach-Object { $_ | ConvertFrom-Json })
            $pass = @($rows | Where-Object { $c = $_.checks; $c.json -and $c.real_commands -and $c.real_properties -and $c.uses_command -and $c.approval }).Count
            Write-Host ("{0}: {1} of {2} questions pass every check" -f $f, $pass, $rows.Count)
        }
    }
    Write-Host "Trained model for the app: $(Join-Path $Folder 'model-tuned')"
    Write-Host "To try it: tray icon > Settings, set LOCAL_MODEL_PATH=$(Join-Path $Folder 'model-tuned'), restart the app."
} catch {
    Write-Host "FAILED: $($_.Exception.Message)" -ForegroundColor Red
    Write-Host 'Fix the problem and run the script again; finished steps are skipped.'
} finally {
    Stop-Transcript | Out-Null
}
