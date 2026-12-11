# XProtect Assistant

A local chat app that turns plain-English Milestone XProtect admin tasks into
[MilestonePSTools](https://www.milestonepstools.com) PowerShell. Read-only scripts run
immediately. Anything that changes or deletes waits for your **Approve & Execute** click.

**Version 1.1.1.** Tested against XProtect 2025 R2 with MilestonePSTools 25.2.61 on Windows Server 2019
(Windows PowerShell 5.1), with local models on a CPU-only VM and on an NVIDIA Tesla T4.
See [CHANGELOG.md](CHANGELOG.md) for what is included.

**Version 2 preview:** a .NET 10 version with an MSI installer and a built-in AI model (no Python, no Ollama)
is being built on the `dotnet` branch. See [docs/DOTNET.md](docs/DOTNET.md).

## Screenshots

Taken on a test system with a local model (`qwen3.5:9b` on an NVIDIA Tesla T4).

| | |
|---|---|
| ![A question answered by the recording servers report, with a chart and a CSV download](docs/images/recorders.png) | ![The camera report with its table, downloads and charts](docs/images/camera-report.png) |
| **Ask in plain English.** "Show the status of all recording servers" is answered by a built-in report: a table, a chart, a CSV download and Save as PDF. The line under the header is the live status strip. | **Quick reports** run without the AI model, so they are quick and give the same answer every time. |
| ![A change waiting for Approve & Execute](docs/images/approval.png) | ![The connect dialog](docs/images/connect.png) |
| **Changes wait for you.** Anything that changes XProtect shows its full script first and only runs after **Approve & Execute**. | **Connect** with your Windows sign-in, a Windows or Active Directory account, or a Milestone basic user. |

## Getting it

On GitHub, click **Code > Download ZIP** (or clone the repository), then follow the quick install below on
the Windows machine that will run the app. Once the module is on the PowerShell Gallery you can instead run
`Install-Module XProtectAssistant -Scope CurrentUser`, then `Install-XProtectAssistant` and
`Start-XProtectAssistant` (see [docs/PUBLISHING.md](docs/PUBLISHING.md)). It needs network access to your XProtect management server and an
XProtect user with the rights for what you ask it to do.

**Try it in a lab or test system first.** It is an experimental tool. Read-only questions run straight away,
and every change waits for your approval, but always read a script before you approve it; the AI model can
be wrong. Answers from small local models in particular need checking (see
[docs/PERFORMANCE.md](docs/PERFORMANCE.md)).

## Quick install (recommended)

1. Unzip the pack. Optional: right-click the zip > Properties > tick **Unblock** first.
2. Double-click **install.bat** and accept the administrator prompt.
3. When it finishes, start the app from the **XProtect Assistant** desktop shortcut.

`install.bat` installs only what is missing, so it is safe to run again:

| Step | What it does |
|---|---|
| Unblock | Removes the "downloaded from the internet" mark from the app files |
| Python | Python 3.13 from python.org for all users (skips the Microsoft Store alias) |
| MilestonePSTools | Latest from the PowerShell Gallery, for all users, into Windows PowerShell 5.1 |
| Ollama | Installs Ollama, sets `OLLAMA_CONTEXT_LENGTH=16384`, restarts it and downloads a model picked by hardware: `qwen3.5:9b` with an NVIDIA GPU that has 10 GB of memory or more, otherwise `qwen3.5:4b` with 8 GB of RAM or more, `qwen3.5:2b` (about half the size) with 4 to 8 GB. Skipped, with the reason shown, below 4 GB of RAM or with too little free disk (`-GpuModelVramGB`, `-MinRamGB`, `-LargeModelRamGB`, `-MinFreeGB`) |
| App | Creates `.venv` and installs `requirements.txt` (a few minutes on a first run) |
| .env | Points the shipped `.env` at the local model, or creates it from `.env.example` if it is missing; existing values are kept |
| Shortcut | "XProtect Assistant" on the desktop, running `start.bat` |

Python and Ollama installers are checked for a valid publisher signature before they run. Everything is
logged to `install.log`. Options (pass them to install.bat or install.ps1):

```
install.bat -Model qwen3.5:4b             use this Ollama model instead of picking one
install.bat -SkipModel                     install Ollama but do not download a model
install.bat -SkipOllama                    cloud AI only (Anthropic/OpenAI); no Ollama
install.bat -SkipPython -SkipPSTools       skip those steps
install.bat -ContextLength 32768           bigger context window (needs more memory)
install.bat -NoShortcut
```

A first MilestonePSTools install downloads about 200 MB and can take 5 to 10 minutes with no progress
shown; the installer says so before it starts.

Needs internet access to python.org, ollama.com, the PowerShell Gallery and PyPI. Ollama installs for the
account that approves the administrator prompt, so approve it with your own admin account.

## Requirements (manual install)

- Windows machine that can reach your XProtect Management Server
- Python 3.10+
- PowerShell with the module installed: `Install-Module MilestonePSTools -Scope CurrentUser`
- An Anthropic or OpenAI API key, or a local model server (see Using a local model)

## Start it

```powershell
cd xprotect-assistant
python -m venv .venv
.venv\Scripts\Activate.ps1
pip install -r requirements.txt

notepad .env          # set AI_PROVIDER; put API keys in environment variables, not in .env

python main.py
```

Open http://127.0.0.1:8000.

## Connecting to XProtect

A connection window opens every time the app starts. Enter the management server (a name or a URL
such as `http://my-server`) and choose how to sign in:

- **Current Windows user**: the Windows account running the app.
- **Windows or Active Directory account**: type a user name (`DOMAIN\user`) and password.
- **Milestone basic user**: type a basic user's name and password.

Options: **Require HTTPS** refuses to fall back to plain HTTP, and **Include child sites** also logs in
to child sites of a Milestone Federated Hierarchy.

On success the app saves a MilestonePSTools connection profile named `XProtectAssistant-<server>`
(via `Connect-Vms -Name ... -ServerAddress ...`). Every script the AI writes then starts with
`Import-Module MilestonePSTools; Connect-Vms -Name '<profile>' -AcceptEula;`. Next launch, pick the
server under **Recent connections** to reconnect from the saved profile without retyping the password.

How credentials are handled:

- The password is sent to PowerShell on stdin for the single connection test. It is not written to a
  file, put on a command line, or kept by this app. Only MilestonePSTools stores it, encrypted for the
  Windows user running the app, as part of the saved profile.
- The app remembers only non-secret details (server, sign-in type, user name) in `connection.json`
  next to the program. Delete that file and the saved profile (`Remove-VmsConnectionProfile`) to forget a server.
- The page is served from localhost over plain HTTP, so keep `HOST=127.0.0.1`.
- Profiles belong to a Windows user. Run the app as the same user each time.

The reports and quick actions below work without any AI model, so the app is useful even on a machine that cannot
run one.

## Reports and quick actions

23 built-in scripts run without the AI model, so they are fast, give the same answer every time, and work
on a machine that cannot run a model. The most used ones are buttons above the message box; the rest are
under **All reports and actions…**, grouped by job. Most read-only reports also run when a message asks
for them in plain words ("which cameras are offline", "show the audit log", "licence status").

| Group | Report | What it shows |
|---|---|---|
| Health | Camera health check | Cameras not started or with errors, as each recording server reports them (the Management Client's view), with a note when the Event Server disagrees (optionally one recording server) |
| Health | Recording servers and failover | Whether each recorder answers, cameras responding and recording, failover servers and their assignment |
| Health | Open alarms | Alarms that are not closed, by priority and state |
| Health | Recent log entries | System, audit or rule log for a chosen period, errors first, counts by category, user and source |
| Storage and recording | Recorder disk usage | Storage used against each storage's maximum, then the recorder disks |
| Storage and recording | Retention check | Each camera's oldest recording against its retention target, and space used per camera |
| Storage and recording | Evidence locks and bookmarks | Every evidence lock and its expiry; bookmarks for a chosen period |
| Cameras and devices | Camera report | `Get-VmsCameraReport` summary; full report as a CSV (the password column is left out) |
| Cameras and devices | Cameras by resolution and FPS | What each camera is actually sending: resolution, frame rate, codec |
| Cameras and devices | Cameras by brand and model | Hardware by driver group and model |
| Cameras and devices | Hardware inventory | Model, address, MAC, serial number, firmware and driver for every device |
| Cameras and devices | Licences | Product, care level, expiry, licences activated against owned, devices in grace |
| Security and access | Who has access (roles) | Every role and its members, Administrators first |
| Security and access | Basic users | Milestone basic users, status and roles |
| Security and access | Hardware password check | Devices sharing a password or using a blank, short or common default one. Passwords are compared inside PowerShell on this computer and never shown |
| Configuration | Rules | Every rule, enabled or not, what starts it and what it does |
| Configuration | Configuration backup | Rules, roles, view groups, hardware (no passwords), storage, camera report and basic users in one zip, also kept in Documents\XProtect Assistant\Backups |

Quick actions:

| Action | Approval | What it does |
|---|---|---|
| Live snapshot wall | No (read-only) | Live images from up to 12 cameras, optionally one recording server |
| Check recordings on a camera | No (read-only) | Coverage for a period, every recording sequence and the gaps |
| Enable or disable a camera | Yes | For maintenance windows. Optionally switches the camera back after 15 minutes to 24 hours (see below) |
| Add an evidence lock | Yes | Protects one camera's footage for a period, kept 7 days to 1 year |
| Remove an evidence lock | Yes | The footage then follows normal retention |
| Add the assistant to Smart Client | Yes | A view group and a 1x1 view whose tile shows this app as a web page (see below) |

**The app inside Smart Client.** "Add the assistant to Smart Client" creates a top-level view group (default
"XProtect Assistant"), a child group of the same name (views cannot sit directly in a top-level group) and a
1x1 view with one HTML page tile set to the app's address. Things to know:

- `http://127.0.0.1:8000` means the PC running Smart Client, so the app has to run on that PC. To show an app
  running elsewhere, use that PC's address and let the app accept connections from other PCs (`HOST` in
  `.env`). Anyone who can reach it can then use it, so only do that on a trusted network.
- Smart Client shows the page in its Standard display mode (the Edge engine). Smart Client cannot use that
  mode when it is run as administrator, and shows a message in the tile instead.
- Users see the view if their role has access to the view group (Management Client, Client > View groups).
- If a view with the same name already exists in that group, nothing is changed.

**Switching a camera back automatically.** The enable/disable action has a "Switch back after" choice.
Approving the change also approves switching it back. The app does the undo itself (no Windows scheduled
task, so no administrator rights), keeps it in `scheduled_undo.json` so it survives a restart, and runs an
undo that fell due while it was closed as soon as it starts again. A bar under the header shows each
pending undo with **Do it now** and **Cancel**, and the result for an hour afterwards. Nothing is switched
back if the change itself did not happen (for example, the camera was already in that state).

Reports with inputs open a short form first; recording servers, cameras, hardware and evidence locks are
picked from lists read from XProtect, so there is nothing to type. Every input is checked by the app
(ids must be real ids, choices must be on the list, dates must be dates, text is one line) before it goes
into the script. Actions that change XProtect show their script and only run after **Approve & Execute**.

### Status strip

A line under the header shows cameras OK, cameras recording, recording servers up and the fullest
recorder disk, refreshed in the background every 5 minutes while connected (`GLANCE_MINUTES` in `.env`;
0 turns it off). Amber and red mark problems. Click a figure to open the matching report, or **Refresh**
to check now. The disk figure needs WinRM access to the recording servers, like the disk usage report.

### Scheduled reports

Any read-only report can run on a schedule through Windows Task Scheduler (`schedule_report.bat`) and save `report.html`
(printable, with the charts), `output.txt` and its CSV or zip files to
Documents\XProtect Assistant\Reports\Scheduled:

```
schedule_report.bat -Report health -At 07:30 -Every Weekdays
schedule_report.bat -Report retention -At 06:00 -Every Weekly
schedule_report.bat -Report log -Param logtype=Audit,hours=24 -At 08:00
schedule_report.bat -List
schedule_report.bat -Report health -Remove
```

Tasks are named "XProtect Assistant - Report - <report>" in Task Scheduler. Where Windows needs
administrator rights to create a task (always on a domain controller), the script asks for them once;
the task itself runs as you without them. Tested on the lab: create, run (report saved, result 0), remove.

The task runs `run_report.py` as you, while you are signed in, because the saved connection profile is
encrypted for your Windows account: connect once in the app first. `python run_report.py --list` shows the
report ids and their inputs. Quick actions that change XProtect cannot be scheduled. Scheduling needs the
source install (`install.bat` or `start.bat`), not the single-file exe.

### Downloading results

- **CSV and zip files**: every report saves its tables as CSV files, shown as download links under the
  output (the configuration backup is a zip). Scripts the assistant writes can do the same: any `.csv`,
  `.zip` or `.json` saved into `$env:XPA_OUT_DIR` becomes a download. Links last 24 hours.
- **Charts**: each chart has **PNG** (an image in a light style, ready for a document or email) and
  **CSV** (the numbers behind it) buttons. Both are made in the browser, so they work offline.
- **Save as PDF**: opens a clean, light print view of the whole result (charts and text). Pick
  "Save as PDF" or "Microsoft Print to PDF" as the printer.

Typed requests to change anything (set, change, acknowledge, close ...) never trigger a report; they go to
the model and wait for Approve as usual, and quick actions only run from their buttons. The disk part of
the storage report reads each recording server's drives remotely, which needs WinRM access to that server.

## Command reference

`data/commands_index.json` lists all 291 MilestonePSTools commands (with the version each
appeared in, and aliases), taken from https://milestonepstools.com/commands/en-US/. It goes into
the system prompt, and any script that uses a `*-Vms*` cmdlet missing from it is sent back to the
model once to be fixed, then flagged and forced to approval if it is still unknown.

`data/commands_docs.json` holds the synopsis, every syntax form and the examples for each command,
taken from the module's GitHub docs. It ships with the app, which adds the docs for the commands most
relevant to each request. To refresh it after upgrading MilestonePSTools, run this on a machine with
internet access and restart the app:

```powershell
python scrape_docs.py
```

## Using a local model

Set `AI_PROVIDER=local` in `.env`. Any server with an OpenAI-compatible `/v1/chat/completions`
endpoint works.

**Ollama**

```powershell
ollama pull <model>                      # pick an instruct or coder model, see sizing below
$env:OLLAMA_CONTEXT_LENGTH = 16384       # set before `ollama serve`, or use `PARAMETER num_ctx 16384` in a Modelfile
```

```
AI_PROVIDER=local
LOCAL_BASE_URL=http://localhost:11434/v1
LOCAL_MODEL=<the model name you pulled>
```

**LM Studio**: load a model, set its context length to 16384 or more, start the local server, then use
`LOCAL_BASE_URL=http://localhost:1234/v1` and `LOCAL_MODEL=<model identifier shown in LM Studio>`.

Things that matter with local models:

- **Context window.** The system prompt (rules plus the 291-command index) is about 3,000 tokens, plus
  docs, history and script output. Many servers default to 2,048 or 4,096 tokens and silently cut the
  start of the prompt off, which makes the model ignore the rules. Use 16k or more.
- **The default models.** On an NVIDIA GPU with 10 GB or more the installer picks `qwen3.5:9b`, which writes
  the best scripts of the three and answers in about 15 seconds on a T4. Without such a GPU, `qwen3.5:4b` writes noticeably better scripts; `qwen3.5:2b` is about twice
  as fast and half the size, so it fits a 4 to 8 GB machine, but invents parameters and breaks the JSON
  format more often. The command, parameter and property checks catch most of that and ask the model to
  fix it, and anything that changes XProtect still waits for approval, so expect more "could not produce
  a valid script" answers rather than wrong changes. Switch with `install.bat -Model qwen3.5:4b` (or edit
  `LOCAL_MODEL` in `.env`).
- **Model size.** Small models (7B and under) invent cmdlets and parameters often. Expect to need a 14B
  to 32B-class instruct or coder model, or larger, for reliable scripts. The command index check and the
  approval safeguards still apply, but they only catch problems; they do not make a weak model good.
- **Privacy.** With a local model, requests, script output and history never leave your network.
- **Speed.** See [docs/PERFORMANCE.md](docs/PERFORMANCE.md) for measured GPU and CPU timings and sizing advice
  (on an NVIDIA T4 a question takes about 9 seconds; on that machine's CPU about 2.5 minutes), and
  `tools\benchmark.py` to measure your own machine. Without a graphics card the model runs on the CPU. On the 4-core, 5 GB lab VM, `qwen3.5:2b`
  took several minutes for one answer, most of it reading the prompt. With a graphics card it is a different tool: on an
  NVIDIA Tesla T4, `qwen3.5:4b` answered in 10 to 20 seconds and wrote working scripts first time. The app talks to Ollama through its
  own API (so "thinking" is really switched off), streams the answer, keeps the model loaded for 30 minutes,
  and sends small models a shorter prompt (`LOCAL_PROMPT=compact`). `LOCAL_TIMEOUT` (default 600, minimum
  300) is how long to wait for the model to start or keep writing. Quick reports never need the model.

## Snapshots and images

Every script runs with `$env:XPA_OUT_DIR` pointing at an empty temporary folder. Any `.jpg` or `.png`
a script saves there is shown in the chat (click to enlarge) and the folder is deleted afterwards.
Ask things like "show a live snapshot of the lobby camera" or "show the front door camera as it was at
2pm yesterday". Only genuine JPEG/PNG files directly inside that folder are shown (up to 12 images,
6 MB each), and nothing else on disk is ever read. A script can caption an image by printing
`XPA_IMAGE|<caption>|<file name>`.

The bundled command reference gives the assistant the official `Get-Snapshot`, `Get-PlaybackInfo` and
`Get-SequenceData` syntax and examples.

## Using the MIP SDK directly

MilestonePSTools loads Milestone's MIP SDK (the `VideoOS.Platform` .NET assemblies, the same ones as the
`MilestoneSystems.VideoOS.Platform.SDK` NuGet package) when it connects, so a script can call SDK types
when no cmdlet covers a task. The assistant is told to prefer cmdlets, to discover SDK type and member
names with a read-only reflection script instead of guessing, and to name the SDK types it used.

Approval rules for SDK use: reading constants such as `[VideoOS.Platform.Kind]::Camera`, plain data
helpers (`[guid]`, `[datetime]`, `[math]`, `[convert]`...) and `[AppDomain]` reflection run
automatically. Any other static .NET call or method that could change state needs your approval.
Date arithmetic like `(Get-Date).AddHours(-2)` does not need approval.

The Milestone sample code is at https://github.com/milestonesys (`mipsdk-samples-component` is the closest
match for standalone apps). It is C#, so use it as a reference for type and method names; scripts here
are PowerShell.

## Storage profile changes need an explicit target

If a request looks like it changes storage or retention ("change retention to 30 days") the app
first lists your storage profiles itself, using a fixed read-only script, and asks you to pick one
with buttons, even when there is only one. If your message names exactly one profile (and its recording
server when several share a name), it skips the question. The AI is then told to act only on the
chosen profile by its Id, the code card shows "Target: <name> on <recording server>", and a warning
appears if the script never mentions the chosen profile. If the profiles cannot be listed, nothing runs.
The choice is held on the server and the page only holds an opaque token.

## Build a Windows .exe

On Windows with Python 3.10+, double-click `build_exe.bat` (or run it from a terminal). It installs
PyInstaller in a temporary virtual environment and produces `dist\XProtectAssistant.exe`, a single
file with the UI and command index bundled inside.

- Run the exe. On first launch it creates `.env` next to itself and opens it in Notepad: set
  `AI_PROVIDER` and your API key, or `AI_PROVIDER=local` and `LOCAL_MODEL` for Ollama. Save, press Enter
  in the console, and it starts the server and opens your browser. If you already ran `install.bat`,
  you can copy its `.env` next to the exe instead. A console window stays open for logs; close it to
  stop the app.
- The build takes a few minutes and makes a file of about 30 MB. The first start of the exe takes
  15 to 20 seconds while it unpacks itself.
- Keep `.env` next to the exe. The command reference is built into the exe; after refreshing it with
  `python scrape_docs.py`, rebuild the exe.
- The exe must run as the same Windows user that created the saved connection profile.
- Unsigned PyInstaller exes are sometimes flagged by antivirus. If that happens, use `start.bat`
  (runs from source, no build) or sign the exe with your organisation's certificate.

`start.bat` is the no-build alternative: it creates a virtual environment, installs requirements and
launches the app.

## How approval works

1. The model returns JSON: `explanation`, `powershell_code`, `requires_approval`.
2. The server does not trust that flag on its own. It also scans the script, and if it finds
   anything that is not clearly read-only (non-`Get-` cmdlets, property assignments, `.Save()`
   calls, redirection, `Invoke-Expression`, and so on) it forces approval. The card says when
   this happened.
3. Scripts waiting for approval are held on the server. The Approve button sends only an id, so
   nothing else can post arbitrary code to the execute endpoint.
4. The server only answers requests addressed to `localhost` / `127.0.0.1`. Keep `HOST=127.0.0.1`
   unless you add your own authentication, because this app can run PowerShell as you.

The scan is a safety net, not a sandbox. Read every script before approving it, and run the app
under an account with only the XProtect rights you want it to have.

## Look and feel

The page uses the Milestone Systems colour palette in dark mode: Midnight Blue backgrounds, Cobalt Blue
for the main button, Milestone Blue for read-only items, links and chart bars, Sunny Yellow for anything
waiting for approval, and Danger Red for errors. Chart images and the PDF view use the same colours on
white. The colours are CSS variables at the top of `static/index.html`. The app icon (a camera lens in a chat
bubble) is `static/icon.svg`, with `static/icon.ico` (16 to 256 px) for the desktop shortcut and the .exe;
run `install.bat` again to give an existing shortcut the icon.

## Troubleshooting

- **"Not in an XProtect role" (VMO61008) when connecting**: the account reached the server but has no
  XProtect role. Sign in with **Windows or Active Directory account** using an account in the
  Administrators role.
- **"The local model ... is not downloaded"**: run `ollama pull qwen3.5:4b` (it needs about 8 GB of RAM to
  run well), or switch `AI_PROVIDER` to anthropic or openai. Quick reports still work.
- **Downloads go somewhere unexpected**: the browser decides where files are saved (some managed
  machines use the Desktop and ask before each download).
- **PowerShell not found**: set `POWERSHELL_EXE` in `.env` to the full path.
- **Script fails at Connect-Vms**: the saved profile belongs to a different Windows user, or was removed. Use Change in the header and connect again.
- **Module not found**: install MilestonePSTools for the same PowerShell edition the app uses
  (Windows PowerShell 5.1 is tried first, then `pwsh`).
- **Script times out**: raise `SCRIPT_TIMEOUT` (seconds).

## Licence

MIT, see [LICENSE](LICENSE). Free to use, change and share; it comes with no warranty, so test in a lab before using it on a production system.
