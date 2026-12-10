# Changelog

## 1.13.0
- New colours from the Milestone Systems palette (milestonesys.com design system), still dark: Midnight Blue backgrounds, Cobalt Blue for the Send button and header accent, Milestone Blue for read-only items, links, focus and chart bars, Sunny Yellow for anything that needs approval, Danger Red for errors.
- Chart images and the PDF view use the same palette in a light style (Cobalt Blue bars).

## 1.12.0
- Download report results: each report saves its tables as CSV files, offered as download links under the output (the camera report includes the full report with every column). Any .csv a script writes to $env:XPA_OUT_DIR becomes a download, so the assistant's own scripts can offer exports too. Files are kept for 24 hours.
- Every chart has PNG and CSV buttons. The PNG is drawn in a light style for documents and email; both are made in the browser and work offline.
- "Save as PDF" opens a light, print-ready view of a result (title, server, time, charts and text) and opens the print dialog.

## 1.11.2
Fixes from the second lab (XProtect 2025 R2, MilestonePSTools 25.2.61, Windows Server 2019, 5 GB RAM). All five quick reports ran against the live system.
- Cameras by resolution and FPS now uses Get-VmsCameraReport, so FPS and codec show what each camera actually sends. Stream settings only hold FPS and codec for some drivers, so 31 of 32 lab cameras showed "unknown". "Unavailable" values fall back to the configured setting.
- Clear message when the local model is not downloaded or Ollama is not running, instead of advice about context length.
- Connect errors start with a plain-English reason (for example: the account is not in an XProtect role).
- Installer: notes before the slow MilestonePSTools and Python package steps; stops waiting for the Ollama installer once Ollama is in place (it can stay open), with a 15-minute limit on any installer.
- The app window no longer prints raw colour codes on older Windows consoles.
- Checked on the lab: storage MaxSize is in MB (1,024,000 = 1,000 GB) and RetainMinutes in minutes; storage has no used-space property, so the folder size is the right source; reading recorder disks remotely works.

## 1.11.1
Installer fixes from the first real install (XT lab management server, Windows Server 2019, PowerShell 5.1):
- Upgrades MilestonePSTools when commands the app needs are missing (the lab had 22.3.0, which has no Connect-Vms); the version check also showed "version :" because the inner script lost its quotes (now passed base64-encoded).
- No longer hangs after installing Ollama: it waited for the Ollama app the setup launches; it now waits for the installer process only.
- Checks disk space and RAM before installing Ollama and before downloading the model (default: 12 GB free for both, 8 GB free for the model alone, 8 GB RAM); skips with a clear reason instead of filling the system drive.
- Writes .env through a temporary file, so a failed write can no longer leave it empty.

## 1.11.0
- Quick reports (reports.py): camera report (with full CSV), open alarms, recorder disk usage, cameras by resolution and FPS, cameras by brand and model. Fixed read-only scripts that skip the AI model, run from buttons above the message box or from plain wording. They also work when no model is configured.
- The storage chart is now the "Recorder disk usage" report and also shows the disks each storage sits on.
- Bar charts say "1 device", not "1 devices"; the report buttons scroll sideways on narrow screens.

## 1.10.0
- Bundled the MilestonePSTools command reference (data/commands_docs.json: synopsis, every syntax form and examples for all 291 commands), so the model sees real parameters and examples for the commands that match each request. Refresh it any time with `python scrape_docs.py`.
- Better command matching: ignores filler words such as "settings", understands synonyms (retention means storage, recorder means recording server) and prefers the verb asked for (import, create, remove ...).
- Storage chart also finds archives through Get-VmsArchiveStorage.

## 1.9.0
- Storage chart: ask for a storage chart (or click "Chart storage used vs capacity") to see used space against each storage profile's maximum size, live and archive, grouped by recording server. Built-in read-only script; the model is not involved. Bars turn amber at 75% and red at 90%.
- Chart channel: scripts can draw bar and capacity charts by writing *.chart.json into $env:XPA_OUT_DIR. Drawn without any web library, so it works offline.

## 1.8.0
- Parameter guard: every MilestonePSTools parameter is checked against Get-Command (cached) before a script is shown or run; invented ones (e.g. -RetentionDays) trigger an automatic rewrite, then a warning.
- Storage prompt now triggers on misspellings (e.g. "rentention") and on size + time wording, and lists only the storages of a recording server named in the request.
- Retention guidance: retention and max size are set on storage profiles (RetainMinutes in minutes, MaxSize in MB) with a worked example that checks the properties exist and prints before and after.

## 1.7.0
- Removed the Lab checkpoints panel (lab/ folder, /api/lab endpoints, LAB_* settings). The checkpoint restore tool is kept as a separate package.

## 1.6.0
- One-step installer (install.bat / install.ps1): Python 3.13, MilestonePSTools, Ollama with 16k context and qwen3.5:4b, .venv + packages, .env for the local model, unblock, desktop shortcut. Signature-checked downloads, safe to re-run, logged to install.log.

## 1.5.2
- Lab panel: no trainer password (the restore asks for confirmation instead).

## 1.5.1
- Lab panel: no run-once lock; restores can be repeated. Shows the last restore instead.

## 1.5.0
- Lab panel: lab series detected from labData.json (LAB_SERIES now optional), Check VMs button (ping and WinRM per VM), automatic pre-flight check before a restore, empty rundata no longer breaks the panel.

## 1.4.0
- Lab checkpoints panel: run the trainer section restore headless with live status, progress and log (lab/Invoke-HeadlessRestore.ps1, /api/lab endpoints).
- Fixed: [hidden] elements with flex layout stayed visible.
- LAB_* settings in .env.example; lab folder bundled into the exe.

## 1.3.1
- Local models: ask the server to skip thinking (LOCAL_THINK=off), set LOCAL_MAX_TOKENS, retry without the switch if a server rejects it.
- Restored .env.example.

## 1.3.0
- Worked-examples library (data/reference_examples.json, originals in data/reference/): role import from JSON, bulk hardware add from CSV, intercom setup. Relevant examples are added to the prompt automatically.

## 1.2.1
- Fixed the connection window layout (chat-bar CSS was leaking into the dialog).
- Property guard: column names are checked against the real objects before a script runs; guessed names trigger an automatic rewrite.

## 1.2.0

- Changing a storage profile now requires an explicit target: the app lists profiles and asks you to pick one (or skips this when your message names exactly one), tells the AI to act only on that Id, shows the target on the code card, and warns if the script ignores it.
- Tolerant parsing of malformed AI replies (unescaped quotes, prose, code fences); JSON schema enforced for local servers.
- Connect output suppressed (`| Out-Null`) and a rule against guessing property names.

## 1.1.0

- Snapshots in chat: scripts save images to `$env:XPA_OUT_DIR` and the app shows them inline (validated JPEG/PNG only, size and count limits, temp folder removed after each run).
- MIP SDK access: prompt guidance for using `VideoOS.Platform` types from PowerShell with reflection-based discovery; read-only SDK helpers no longer force approval.
- Date arithmetic (`.AddHours()` etc.) no longer counts as a mutating call.
- PowerShell launch now tries real executables first and reports why a launch failed (fixes WinError 5 with Store aliases).

## 1.0.0

- Local web app (FastAPI, dark-mode chat UI) that turns plain-English XProtect tasks into MilestonePSTools PowerShell.
- AI returns structured JSON (`explanation`, `powershell_code`, `requires_approval`); read-only scripts run automatically, changing scripts need **Approve & Execute**.
- Server-side safety check that forces approval for anything not clearly read-only, and for credential-returning commands.
- Command index of all 291 MilestonePSTools commands in the prompt, unknown-command detection with one automatic retry, and `scrape_docs.py` to add syntax and examples.
- Connection window at launch: server address, current Windows user, Windows/AD account or Milestone basic user, HTTPS-only and child-site options, recent connections via saved profiles.
- Providers: Anthropic, OpenAI, and local OpenAI-compatible servers (Ollama, LM Studio, llama.cpp, vLLM).
- Windows packaging: `build_exe.bat` (PyInstaller single file) and `start.bat` (run from source).
