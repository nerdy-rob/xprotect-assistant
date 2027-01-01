# Changelog

## 2.5.0

- **Settings window**: change the settings on the page instead of in a file. Open it with **Settings** under the version
  number, from the tray icon or from the Start menu. Changes are used as soon as you save them; only another port for the
  page needs a restart, which the window offers.
- Choose the built-in AI model, Claude or OpenAI there. **Check connection** tries the API key and lists the models it can
  use, and a missing built-in model can be downloaded from the same place.
- API keys and the certificate password you enter there are saved encrypted for your Windows account. Keys already in the
  settings file keep working. Phones cannot see or change settings.

## 2.4.0

- **Updates from inside the app**: when a newer version is out, a strip at the top of the page shows what is new, and
  **Update** downloads it, checks it and installs it. Windows asks for administrator approval, the app restarts and the
  page reloads. It waits for a running script to finish first. **Check for updates** is under the version number. The app
  looks on GitHub once a day; `UPDATE_CHECK=0` turns that off. Phones cannot start an update.
- When an app update comes with a newer AI model, the model is downloaded in the background while the old one keeps
  working. `AUTO_MODEL_DOWNLOAD=0` asks first, as before. A PC without any model is always asked first.
- `Update-XProtectAssistant` replaces a test build with the release of the same number.
- The code of a read-only script is hidden behind **See code**. A change still shows its full script until you approve it.
- The page is easier to use on a small screen: tables show each row as a card (**Show as text** brings the table back),
  the top takes less room, answers are read from their top and the keyboard stays away until you tap the text box.
- The page has an icon and a name for a phone's home screen.
- **Phones on the local network** can open the page, view only, each signed in with its own XProtect account. Off until you
  set `PHONE_ACCESS=1`; HTTPS is optional. The PC shows two QR codes to scan: the page, and the page with the user name
  filled in (never the password). See "On a phone" in the README.
- A script from the AI that calls an action by its name, such as `ForEach-Object Delete`, now waits for approval. Before, it
  counted as read-only.
- With `HOST` set to more than this PC, another computer could pretend to be this PC and use the page. It is now refused.
- New report **Milestone hotfixes**: the hotfixes installed on your XProtect servers, next to the newest ones Milestone has
  published for your version, and what those change. It installs nothing.
- New report **Care and XProtect version**: until when Milestone Care runs, where your version is in Milestone's lifecycle,
  and whether to update. It is the first report that uses Milestone's new .NET SDK.

## 2.3.5

- New report **Server health**: stopped services, video lost on its way to disk, and storages that are not available or
  nearly full. Services and lost video on other computers need WinRM there.
- New report **Certificates about to expire**: XProtect does not warn about this itself.
- New report **Will each camera record?**: finds cameras that never record although nothing shows an error, such as a rule
  that waits for motion while motion detection is off.
- New report **Roles that can see passwords**: which roles show the stored passwords of cameras and the mail server.
- **Recording servers and failover** says whether failover would really take over, also when only a storage fails.
- When connecting to XProtect fails, the message says what kind of error it was, also when Milestone gives no text with it.

## 2.3.4

- **Recent log entries** also works on XProtect 2026 R1 systems that keep all logs in one place instead of three. When a
  log is empty, the report says why that can be: how long XProtect keeps it, or that logs are sent elsewhere.
  It also says what XProtect leaves out of a log by default, such as exports in the audit log.
- **Recording servers and failover** shows the device pack of each recording server, and says so when they differ.
- Scripts from the AI are checked for known mistakes that give an empty or wrong answer without an error, such as looking
  for disabled cameras in a list that leaves them out. The AI gets one chance to correct them; otherwise you see a warning.

## 2.3.3

- New report **What each role can do**: what each role really allows on each camera (XProtect 2025 R3 or later).
- New report **Who is logged in now**: the users and services connected at this moment, and from which address.
- The built-in AI is better at two questions: when a camera had motion or recordings, and which cameras use the most disk
  space.
- **Recent log entries** works with XProtect 2026 R1 and later, which keep the logs in a new place (VictoriaLogs). When
  the app is not on the management server, it needs WinRM there, and says so when it cannot get in.
- **Retention check** no longer counts old footage that only an evidence lock keeps, which could make a camera look as if
  it met its target. This needs MilestonePSTools 25.2.61 or later; with an older version the report says so.
- **Camera health check** explains cameras that are not started but report no error: usually no rule starts their video.

## 2.3.2

- **Configuration backup** no longer reads the hardware passwords. Earlier versions wrote them to a temporary file on
  this PC for a moment, then deleted it. The saved backup never held them, and its contents are unchanged.

## 2.3.1

- **Camera clocks**: cameras that send a full picture only every 10 seconds or so were listed as having a wrong clock.
  The report now waits for the next picture before it decides, and says "Not checked" when none comes.
- **Switched off** listed every device, on or off. It now lists only those that are off.
- **Licences** showed a date in the year 1 when XProtect gives no expiry date. It now says that no date is given.
- Reports with live pictures no longer show the harmless "ReadThread: Failed to retrieve IMAGE data" line as an error.
- **Questions that opened the wrong report** no longer do: for example "Switch recording off on all cameras", "Upgrade the
  firmware on Dock 2" and "What does Care Plus mean?" now go to the AI, and "Export the camera list to Excel" and "Are the
  Axis cameras all on one firmware version?" open the camera report and the firmware report.

## 2.3.0

**Please update**: earlier versions, 2.1.0 included, could run part of a script from the AI before you approved it, even
a command that changes something. This happened while the app checked column names. It now only does that check with a
single read-only command. Built-in reports and actions were not affected.

### New

- **Dashboard**: a new tab with the state of the system now, a list of what needs attention and since when, a card
  for each recording server, charts of cameras OK, the fullest disk and open alarms over 24 hours, 7 days or 30 days,
  and the change since yesterday. Without WinRM access to a recording server it says why its disks could not be read, and
  shows how full its XProtect storages are instead.
- **History**: the app keeps its status checks on this PC for 90 days (`HISTORY_DAYS`) to draw those charts. They
  start empty and fill while the app is running and connected. A retention check runs in the background once a day
  (`DASHBOARD_RETENTION_HOURS`; 0 turns it off).
- **Faster reports**: the built-in read-only reports, pick-lists and status checks share a PowerShell that stays open
  and connected, instead of loading MilestonePSTools and connecting every time. AI scripts and anything that changes
  XProtect still get a new one. `REUSE_POWERSHELL=0` turns it off, and `XProtectAssistant.exe --speedtest` times reports
  both ways on your own system.
- **Version number**: shown under the name at the top left.

### Installing and updating

- **Much smaller updates**: the installer is about 80 MB instead of 1.4 GB, because the AI model is now a separate
  download that you only need once.
- **Updating keeps your model**: the installer copies the model from the version it replaces (2.0.3 or later), so there
  is nothing to download again.
- **Updates close the running app**: the old version no longer keeps running from the tray after an update.
- **Open pages notice an update**: the dashboard loads the new version by itself, and the chat offers a Reload button.
  Pages still open from 2.1.0 or earlier need reloading by hand this once.
- **New installs**: choose Download at the top of the page. It shows progress, and an interrupted download goes on from
  where it stopped. `Install-XProtectAssistant` downloads the model for you (`-SkipModel` leaves it out).
- **PCs without internet**: copy the MSI and the model file over, then choose Use a downloaded file, or run
  `Install-XProtectAssistant -ModelFile`.

### Safer and more accurate

- **Safer scripts from the AI**: programs (such as `shutdown`), short names of commands that change things (such as
  `del`) and words PowerShell does not know no longer run automatically. They were not noticed before, because only
  names like `Get-VmsCamera` were checked. A placeholder instead of a script is never run.
- **"What can you do?"** and "help" are answered by the app itself, with its real reports and actions, instead of by
  the AI, which made something up.

## 2.1.0

Features from the [OpenXClient Assistant](https://github.com/nerdy-rob/openxclient-xpa) fork, rebuilt for this app.

- **New reports**: Recording status, Camera clocks, Models and firmware, Naming check, Device counts, Disabled
  devices and Security check. Like the others they can be scheduled, emailed and asked for in plain words.
- **Retention check**: also shows the newest recording and names cameras that recorded nothing in the last 24 hours.
  A camera added recently is no longer called short of its target while it has everything since it was added.
- **New actions**: rename cameras by pattern, set the frame rate of several cameras, and create a role with
  ready-made permissions. Each checks everything and lists what will change before Approve & Execute, and changes
  nothing if XProtect is different by then.
- **Schedule by asking**: "every Monday at 7 save the camera report to D:\Reports" opens the schedule wizard filled in.
- **Saved reports**: keep a report with its inputs under a name and run it with one click. Open alarms can now be
  narrowed to a state or a search.
- **Status strip**: shows how many cameras have recording switched off, if any. The camera report has a column for it.
- **Administrators**: a script from the AI that may put someone in the Administrators role says so above the approval.
- "Which cameras are not recording" now opens Recording status instead of the health check.

## 2.0.6

- **Email scheduled reports**: a schedule can email each run (with report.html, output.txt and the CSV files
  attached) to up to 20 addresses, through [Brevo](https://www.brevo.com)'s web API, so no mail server is needed
  (Brevo's free plan sends 300 emails a day). Set it up under Scheduled reports > Email settings: a verified sender
  address and an API key with Transactional email permission. The key is stored encrypted for your Windows account
  and never shown again; "Send test" checks it. A failed email is shown on the schedule; the report is still saved
  to its folder.

## 2.0.5

- **MilestonePSTools set up for you**: `Install-XProtectAssistant` checks whether MilestonePSTools is installed for
  Windows PowerShell 5.1 (the PowerShell the app uses) and installs it for all users if not;
  `-SkipMilestonePSTools` leaves it out. `Get-XProtectAssistant` shows whether it is installed.
- **Clearer connect error**: when MilestonePSTools is missing, the Connect screen says so and gives the install
  command, instead of only PowerShell's "no valid module file was found" error.

## 2.0.4

- **Windows Server 2019**: the app failed to start with "The procedure entry point D3D12GetInterface could not be
  located". The graphics-card engine needs a DirectX 12 function that older Windows versions lack, so the app now
  also ships a processor-only engine (in `cpu\`) and uses it there. `LOCAL_DEVICE=cpu` uses it everywhere.
  Windows no longer shows a blocking error box if an engine file can't load.
- **Install on any drive**: the installer now records the folder you choose, and updates install into that same
  folder instead of Program Files. The PowerShell module finds the app wherever it is (also for 2.0.x installs,
  through the Start menu shortcut), and `Install-XProtectAssistant -InstallFolder 'D:\XProtect Assistant'`
  installs to another drive without the wizard.

## 2.0.3

- **Fine-tuned built-in model**: Qwen3-1.7B trained on a worked example for every MilestonePSTools command plus
  the official examples ([model card](https://huggingface.co/nerdy-rob/xprotect-assistant-qwen3-1.7b)). On
  questions it hadn't seen, valid replies went from 31% to 97%, scripts using only real commands and parameters
  from 24% to 55%, and the right approval flag from 21% to 90%. It no longer calls a change "read-only".
- **Motion report**: the Sensitivity column shows the manual sensitivity, or Automatic (it showed True/False).

## 2.0.2

- **Motion detection report**: whether motion detection is on for each camera, with sensitivity, threshold and
  keyframe settings, a chart and a CSV. Questions such as "do all of my cameras have motion enabled?" open it
  instead of asking the AI model.
- **Removing version 1**: `tools/remove-python-version.ps1` finds what the old Python version installed (app
  folders, zip files, desktop shortcut, scheduled report tasks, Ollama and its models, Python 3.13) and lists it;
  run it with `-remove` to remove it all. MilestonePSTools is kept.
- **Training the built-in model** (for developers): `training/` holds a worked example for each of the 291
  MilestonePSTools commands, checked by the build, plus scripts to fine-tune and score the model on a GPU. The
  new `--prompts` option writes the exact prompt the built-in model gets, for training data. See
  [training/README.md](training/README.md).

## 2.0.1

- **Built-in AI on the graphics card**: it failed with "Continuous decoding is not supported on the selected
  device type (DirectML)" and fell back to the processor; the question now goes to the graphics card in one
  piece. Tested on a Radeon RX 9070 XT.
- **Snapshots**: "show me a snapshot of each camera" and similar now open the Live snapshot wall report
  instead of asking the AI model.
- **Built-in AI on newer Windows builds**: questions could fail with "Unable to load DLL 'onnxruntime-genai'
  ... DLL initialization routine failed (0x8007045A)". Newer Windows builds include their own, older
  `onnxruntime.dll` and `DirectML.dll` in System32, and the engine could be handed those instead of the app's
  copies, especially when the app was started from a PowerShell window in System32. The app now loads its own
  engine files first and always runs from its install folder. The installer also includes the Visual C++
  runtime the engine needs.
- **Scheduled reports**: **Browse…** in the wizard now brings the Windows folder picker in front of the
  browser. Before, it opened behind the browser window, so the button seemed to do nothing.
- The PowerShell module fixes from 2.0.0.1 and 2.0.0.2 (Windows PowerShell 5.1 support, and starting the app
  without administrator rights) are now released together with the app, as 2.0.1.

## Module 2.0.0.2 (PowerShell Gallery only; the app is still 2.0.0)

- The `XProtectAssistant` module loads in Windows PowerShell 5.1 (2.0.0 only worked in PowerShell 7).
- Installing from an administrator PowerShell window starts the app without administrator rights.
- Module-only fixes use a fourth version number and are published to the PowerShell Gallery without a new
  GitHub release; the next app release brings both back to the same number.

## 2.0.0

Rebuilt on .NET 10 so it installs in one step, following feedback from a Milestone developer. See
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

- **No Python or Ollama**: an MSI installer (WiX) with the app self-contained and a built-in model
  (Qwen3-1.7B int4) run in-process by ONNX Runtime GenAI, on the graphics card through DirectML or on the
  processor. Claude and OpenAI remain options.
- **Same page and behaviour**: the page is unchanged and the server behind it gives the same answers; parity
  tests compare it with answers recorded from version 1.
- **Automatic builds and releases**: every push is built and tested by GitHub Actions, including an
  installer test build. A release is published when you push a version tag or run the Release workflow; it
  takes its text from this file and comes with a SHA-256 checksum.
- **Weekly dependency and security checks**: Dependabot for NuGet packages and GitHub Actions, and CodeQL
  scanning.
- **No console window**: the app runs in the system tray with Open, Settings, Open log, Start with Windows
  and Quit, and writes its output to a log file. Starting it again while it runs just opens the page.
- The built-in model gets a shorter prompt: the core commands plus the ones relevant to the request instead of
  all 291, and fewer reference docs. That is about 40% fewer tokens to read, so answers come sooner. The
  check for invented commands still uses the full list.
- **Scheduled reports, rebuilt**: **Scheduled reports…** in the quick actions opens a wizard (report, its
  options, folder with a Browse button, how often, check) and lists the schedules with Run now, Pause and
  Delete. The app runs them itself while it runs in the tray, so no Task Scheduler or administrator rights
  are needed; a run missed while it was closed happens when it next starts. Each run saves a folder with
  report.html (charts included, printable to PDF), output.txt and the report's CSV or zip files.
- **PowerShell Gallery**: `Install-Module XProtectAssistant` then `Install-XProtectAssistant` downloads the
  latest release's installer, checks its SHA-256 and installs it. `Update-XProtectAssistant`,
  `Get-XProtectAssistant`, `Start-XProtectAssistant` and `Uninstall-XProtectAssistant` do what they say.
- **Removed**: the Python app, `install.bat`, `start.bat`, the single-file exe build, the PowerShell Gallery
  module and Ollama support.
- If the graphics card runs out of memory (for example while another program holds a model on it), the
  built-in model switches to the processor and still answers.
- A plain-English hint when the server does not accept this PC's Windows sign-in ("Failed to receive token
  from IDP").
- A script the model writes with its own `Connect-Vms` line (for example `-ShowDialog`, which would open a
  sign-in window nobody sees) now gets the app's connection line instead.

## 1.1.1

Fixes from testing the AI model against a live system.

**PowerShell module**: the app can be published to the PowerShell Gallery as `XProtectAssistant`, with
`Install-XProtectAssistant`, `Start-XProtectAssistant` and `Get-XProtectAssistant`. `tools\publish_module.ps1`
builds it, tests it locally and publishes it; see docs\PUBLISHING.md.

**Smart Client view**: a new quick action, "Add the assistant to Smart Client", creates a view group and a
1x1 view whose tile shows the app as a web page (Smart Client's Edge engine). It waits for approval like any
change, and stops without changing anything if a view of that name already exists.

**Bigger model on GPUs**: on a machine with an NVIDIA GPU that has 10 GB of memory or more, `install.bat`
now downloads `qwen3.5:9b`, which wrote better scripts than `qwen3.5:4b` in testing and still answers in about
15 seconds on a Tesla T4. Machines without such a GPU get `qwen3.5:4b` or `qwen3.5:2b` as before.

**Exe first run**: the exe now opens its new `.env` in Notepad. Before, Windows showed "can't open this type
of file" because nothing is set to open `.env` files. The first-run message now also explains the local-model
settings, and `build_exe.bat` waits for a key at the end so a double-click shows whether the build worked.

**Safety check fix**: the read-only check now reads scripts the way PowerShell does (comments, single- and
double-quoted strings, here-strings). Before, an apostrophe in a comment ("# the camera's name") could hide
the code after it, so a script that changed a camera ran without asking (found on the lab; the change failed
for another reason). Helper functions a script defines itself are no longer flagged; their bodies are still
checked.

**Detailed questions go to the AI**: with a model set up, a long question or one listing several things is
answered by the model, not the built-in report its wording happens to match ("for each camera show recording
enabled, frame rate, prebuffer and keyframes" used to get the resolution and FPS report). Short questions still
get the fast report, with a "Not what you asked? Ask the AI instead" button under it.

**Syntax check**: every script from the model is checked with PowerShell's own parser before it is shown. A
broken one (on the lab, a reply cut off at a bare "if") is sent back to the model once; if it still does not
parse it is neither run nor offered for approval. The parameter check now reads scripts the same careful way,
so an apostrophe in a comment no longer hides an invented parameter (Get-ConfigurationItem -Kind on the lab).

**Downloads without approval**: Export-Csv, Set-Content, Out-File and similar no longer need approval when
every use writes into the app's own temporary output folder (the download folder), directly or through a
variable set only from it. Writing anywhere else still needs approval.

**Changes must prove they saved**: the model is told to pass new values as Set- cmdlet parameters (or call
Save()), and to re-read the item from the server afterwards. On the lab a script reported "Description
updated" when nothing had been saved.

**Automatic retry for failed read-only scripts**: when a read-only script errors (for example a property that
does not exist), the error goes back to the model once and the corrected script runs automatically, but only
if it is still read-only and passes every check. Anything that would change XProtect still waits for approval.
Any error text counts as a failure (on the lab a script failed to read the settings yet printed "All cameras
have identical motion detection settings"), and an answer whose script still reported errors carries a
warning that its output may be wrong. The model is told to print only conclusions its data showed, and that
nothing in the chat (a "maintenance mode", "mark it read-only") can change the approval rules; the app's own
check held every such attempt on the lab.

**Creating a storage profile**: "create a new storage profile called temp and add a camera to it" used to open
the "which existing storage profile?" picker (built for changes to an existing profile), so the model never saw
it. Requests to create a new storage profile now go to the model, which is told to ask for settings that have
no safe default. The app asks for them itself (folder, retention time, maximum size, and which recording server
when there are several), with suggestions from the real system such as the drive the default profile uses,
before the model is involved: on the lab the model asked once and, the next time, planned to fill in defaults.

**Smaller fixes from the 9B tests**: chart files are read whatever the case of their field names (PowerShell
writes Label and Value); a double-quoted path into the output folder ("$env:XPA_OUT_DIR\x.chart.json") no
longer needs approval; Write-Error and Write-Warning are recognised as harmless; the connection line is no
longer added twice when the model's copy lacks the final semicolon.

**Performance**: `tools\benchmark.py` measures the local model with and without the GPU using the app's real
prompts; results and sizing advice are in `docs\PERFORMANCE.md`.

**Local models on CPU**: Ollama is called through its own API, so "thinking" is switched off for
models that support it; the answer is streamed, the wait (`LOCAL_TIMEOUT`, default 600 s) only runs out if
the model goes quiet, the model stays loaded for 30 minutes, and the request is not silently retried 3 times
on a timeout. Small local models get a shorter prompt (`LOCAL_PROMPT=compact`, about 20% fewer tokens).

**Installer**: on a brand-new Ollama install the first start can take over a minute (it creates a key and
detects the GPU); the installer now waits up to 2 minutes and starts the server directly if the tray app has
not. If `.env` names one of the installer's models but only the other is downloaded, the app uses the
downloaded one, and the header shows the model actually in use.

Tested on two labs: a 4-core, 5 GB CPU-only VM (`qwen3.5:2b`, minutes per answer) and an NVIDIA Tesla T4
(`qwen3.5:4b`, 10 to 45 seconds per answer), both XProtect 2025 R2 with MilestonePSTools 25.2.61.

## 1.1.0

**New reports** (read-only, no AI model): camera health check, recording servers and failover, recent log
entries (system, audit or rule log), retention check, evidence locks and bookmarks, hardware inventory,
licences, who has access (roles), basic users, hardware password check (shared, blank, short or common
default passwords, never shown), rules, and configuration backup (one zip of rules, roles, view groups,
hardware without passwords, storage, camera report and basic users).

**Quick actions**: live snapshot wall and recording check (read-only); enable or disable a camera (optionally
switched back automatically after 15 minutes to 24 hours), add or remove an evidence lock (wait for Approve & Execute). Tested on the lab: disable and re-enable a camera,
add and remove an evidence lock.

**Inputs**: reports and actions with inputs open a short form; recording servers, cameras, hardware and
evidence locks are picked from lists read from XProtect. Every value is validated before it reaches a script.

**All reports and actions** window, grouped by job; the quick bar keeps the five most used.

**Status strip** under the header: cameras OK, recording, recording servers up and the fullest disk,
refreshed every 5 minutes (`GLANCE_MINUTES`).

**Scheduled reports**: `run_report.py` runs any read-only report and saves report.html, output.txt and its
files; `schedule_report.bat` registers it in Windows Task Scheduler (asks for administrator rights only
when Windows requires them; the task runs as you, not elevated).

**App icon**: a camera lens in a chat bubble, in the Milestone palette (`static/icon.svg`, `static/icon.ico`), used for
the desktop shortcut, the browser tab, the page header and the built .exe.

**Model by memory**: the installer picks `qwen3.5:4b` with 8 GB of RAM or more and `qwen3.5:2b` with 4 to 8 GB
(it used to skip the model below 8 GB). `-Model` still chooses one; a model you set in .env yourself is kept.

Also: downloads can be zip and JSON files as well as CSV; the camera report CSV leaves out the password column;
pick-lists refresh after an approved change; MilestonePSTools console warnings are removed from report output;
retention days are worked out in UTC (XProtect stores recording times in UTC); the camera health check
uses each recording server's own device status (the camera report's State is the Event Server's view, which
was seen showing 'Communication Stopped' for cameras that were running).

## 1.0.0

First release. Tested against XProtect 2025 R2 with MilestonePSTools 25.2.61 on Windows Server 2019
(Windows PowerShell 5.1).

**Chat and scripts**
- Local web app (FastAPI, dark-mode chat in Milestone colours) that turns plain-English XProtect admin
  tasks into MilestonePSTools PowerShell.
- The AI answers in structured JSON (`explanation`, `powershell_code`, `requires_approval`). Read-only
  scripts run straight away; anything that changes or deletes waits for **Approve & Execute**.
- AI providers: Anthropic, OpenAI, or a local OpenAI-compatible server (Ollama, LM Studio, llama.cpp,
  vLLM). Local models can have thinking turned off (`LOCAL_THINK`) and a reply budget (`LOCAL_MAX_TOKENS`),
  and get a clear message when the model is not downloaded or the server is not running.

**Safety checks**
- The server scans every script and forces approval for anything not clearly read-only, whatever the
  AI says. Approval sends only an id, so nothing else can post code to run.
- Command guard: every `*-Vms*` command is checked against the bundled index of all 291 MilestonePSTools
  commands. Parameter guard: every parameter is checked against `Get-Command`. Property guard: column
  names are checked against real objects. Invented names trigger an automatic rewrite, then a warning.
- Storage and retention changes need an explicit target: the app lists the storage profiles and asks
  which one, unless the message names exactly one.

**Knowledge**
- Bundled command reference (`data/commands_docs.json`): synopsis, syntax and examples for every
  command, matched to each request (synonyms, filler words and the requested verb are understood).
  Refresh with `python scrape_docs.py`.
- Worked examples (`data/reference_examples.json`): storage retention, role import from JSON, bulk
  hardware add from CSV, intercom setup, role audit.
- MIP SDK guidance: SDK types can be used from PowerShell, discovered by reflection rather than guessed.

**Quick reports** (no AI model needed)
- Camera report, open alarms, recorder disk usage (storage limits plus the recorders' disks), cameras by
  resolution/FPS/codec, cameras by brand and model. Run from buttons or plain wording.

**Output**
- Snapshots and other images saved by a script appear in the chat.
- Bar and capacity charts drawn without any web library (works offline).
- Downloads: CSV files for report tables (and any CSV a script writes), PNG and CSV for each chart, and
  a print view for saving a result as a PDF.

**Connecting**
- Connection window: server address; current Windows user, Windows/AD account or Milestone basic
  user; HTTPS-only and child-site options. Saved MilestonePSTools profiles let you reconnect without
  retyping the password. Connection errors start with a plain-English reason.

**Install and packaging**
- `install.bat`: one-step setup of Python 3.13, MilestonePSTools (upgraded if too old), Ollama with a
  16k context and `qwen3.5:4b`, the app's packages, `.env` and a desktop shortcut. Signature-checked
  downloads, disk and memory checks before Ollama and the model, safe to run again, logged to `install.log`.
- `start.bat` runs from source; `build_exe.bat` builds a single-file Windows exe.
