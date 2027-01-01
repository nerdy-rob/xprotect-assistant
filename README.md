# XProtect Assistant

A local app that turns plain-English Milestone XProtect admin tasks into
[MilestonePSTools](https://www.milestonepstools.com) PowerShell. Read-only scripts run
immediately. Anything that changes or deletes waits for your **Approve & Execute** click.

**Version 2.** One installer, no Python and no Ollama: the app is built on .NET 10 and comes with a small AI
model that runs on your PC. Tested against XProtect 2026 R2 with MilestonePSTools 25.2. See
[CHANGELOG.md](CHANGELOG.md) for what is included, and [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for how it
is built and released.

## Screenshots

| | |
|---|---|
| ![A question answered by the recording servers report, with a chart and a CSV download](docs/images/recorders.png) | ![The camera report with its table, downloads and charts](docs/images/camera-report.png) |
| **Ask in plain English.** "Show the status of all recording servers" is answered by a built-in report: a table, a chart, a CSV download and Save as PDF. The line under the header is the live status strip. | **Quick reports** run without the AI model, so they are quick and give the same answer every time. |
| ![A change waiting for Approve & Execute](docs/images/approval.png) | ![The connect dialog](docs/images/connect.png) |
| **Changes wait for you.** Anything that changes XProtect shows its full script first and only runs after **Approve & Execute**. Read-only scripts stay out of the way behind **See code**. | **Connect** with your Windows sign-in, a Windows or Active Directory account, or a Milestone basic user. |

**Try it in a lab or test system first.** It is an experimental tool. Read-only questions run straight away,
and every change waits for your approval, but always read a script before you approve it: the AI model can
be wrong, and the small built-in model in particular needs checking.

## Install

1. Download `XProtectAssistant-<version>.msi` from the
   [Releases](https://github.com/nerdy-rob/xprotect-assistant/releases) page.
2. Run it and click through the wizard. It installs to `C:\Program Files\XProtect Assistant` and adds
   **XProtect Assistant** and **XProtect Assistant settings** to the Start menu.
3. Start **XProtect Assistant**. The page opens in your browser at http://127.0.0.1:8000, and the app keeps
   running in the system tray (next to the clock). Right-click the tray icon for **Open**, **Settings**,
   **Open log**, **Start with Windows** and **Quit**. There is no console window; what it used to show is in
   `%LOCALAPPDATA%\XProtectAssistant\logs\XProtectAssistant.log`.
4. Choose **Download** at the top of the page to fetch the built-in AI model (1.4 GB, once). Quick reports work
   without it. An update from an earlier version keeps the model you already have.

Or from PowerShell, with the module on the PowerShell Gallery (it downloads the latest release, checks its
SHA-256, installs it, and fetches the AI model if this PC does not have it; `-SkipModel` leaves the model out). An administrator PowerShell window works best: there are no prompts during the
install, and the app is still started without administrator rights. From a normal window, Windows asks for
administrator permission when it installs:

```powershell
Install-Module XProtectAssistant -Scope CurrentUser
Install-XProtectAssistant          # later: Update-XProtectAssistant
```

To install somewhere other than `C:\Program Files`, add `-InstallFolder 'D:\XProtect Assistant'`. Updates stay in
the folder you chose, whether you installed with the module or the installer wizard.

`Get-XProtectAssistant` shows the installed and latest versions, and `Uninstall-XProtectAssistant` removes the
app and its AI model (your settings and schedules are kept).

### Updates

The app looks on GitHub once a day for a newer version. When there is one, a strip at the top of the page offers it:
**What's new** shows the changes, and **Update** downloads the installer (about 80 MB), checks it against the release's
`SHA256SUMS.txt` and starts it. Windows asks for administrator approval. The app then restarts and the page reloads, which
clears the chat; settings, schedules and the AI model stay. If a script is running, the update waits until it has finished.

**Check for updates** under the version number looks straight away. The daily look can be switched off under
**Settings > General**. The installer is not signed, so Windows shows an unknown publisher. Updates start only on the PC, not from a phone.
Version 2.3.5 and older have no such button: use the installer or `Update-XProtectAssistant` once more.

### On a PC without internet

Download two files on another PC and copy them over: the MSI from the
[latest release](https://github.com/nerdy-rob/xprotect-assistant/releases/latest), and the
[AI model file](https://github.com/nerdy-rob/xprotect-assistant/releases/tag/model-ft1). Install the MSI, start the app
and choose **Use a downloaded file** at the top of the page. For later updates you only need the MSI, unless its
release notes mention a new model.

The PC also needs Windows PowerShell 5.1 (part of Windows) and the
[MilestonePSTools](https://www.milestonepstools.com) module, because every script runs through it.
`Install-XProtectAssistant` installs MilestonePSTools if it is missing (add `-SkipMilestonePSTools` to leave it
out). With the MSI installer, install it yourself from an administrator PowerShell window:
`Install-Module MilestonePSTools -Scope AllUsers -Force`.

## The built-in AI model

A small model runs inside the app through
[ONNX Runtime GenAI](https://github.com/microsoft/onnxruntime-genai): Qwen3-1.7B, fine-tuned on a worked example for
every MilestonePSTools command ([nerdy-rob/xprotect-assistant-qwen3-1.7b](https://huggingface.co/nerdy-rob/xprotect-assistant-qwen3-1.7b),
see [training/](training/README.md)), int4. It is
a separate 1.4 GB download (1.6 GB on disk), so app updates stay small:

- It is kept in `%LOCALAPPDATA%\XProtectAssistant\models`, per Windows user, and every file is checked against the
  SHA-256 in the app before it is used. An interrupted download goes on from where it stopped.
- When an app update comes with a newer model, the app downloads it in the background and the old one works until then.
  **Stop** on the page leaves it until you choose **Download**; **Settings > AI** has a switch for it.
- On a PC with a DirectX 12 graphics card it runs on the card (DirectML).
- Otherwise it runs on the processor. On a typical desktop processor a question takes about one to
  three minutes; a graphics card is much faster. If the card runs out of memory the app switches to the
  processor by itself.
- The model's answers go through the same checks as before: unknown commands, invented parameters and
  properties, PowerShell syntax, and the read-only check that decides whether a script needs **Approve & Execute**.

To use Claude or OpenAI instead, open **Settings > AI**, choose it and enter an API key. **Check connection** tries the key
and fills in the list of models it can use. The OpenAI choice also works with any OpenAI-compatible server, such as LM
Studio: change the server address.

## Settings

Open **Settings** under the version number at the top left of the page, from the tray icon, or from the Start menu. Changes
are used as soon as you save them; only another port for the page needs a restart, which the window offers. The settings
can only be seen and changed on the PC, not from a phone.

API keys and the certificate password are saved encrypted for your Windows account, and the page never shows them again. A
saved OpenAI key is only sent to the server it was entered for: another server address asks for the key again.

Everything is kept in `%LOCALAPPDATA%\XProtectAssistant\.env`, which you can also edit by hand (**Open the settings file**);
restart the app after that. A few settings are only in the file: `HOST`, `LOCAL_MODEL_URL` and `UPDATE_URL`. A Windows
environment variable with the same name wins over the file, and the window then shows that setting as fixed. The same folder holds `connection.json` (recent connections, never a
password) and `scheduled_undo.json`.

| Setting | Default | What it does |
|---|---|---|
| `AI_PROVIDER` | `local` | `local`, `anthropic` or `openai` |
| `LOCAL_DEVICE` | `auto` | `auto` (graphics card, else processor), `dml` or `cpu` |
| `LOCAL_MODEL_PATH` | empty (the downloaded model) | another ONNX Runtime GenAI model folder |
| `LOCAL_MODEL_URL` | the GitHub release | another address for the model file, such as a server on your own network |
| `AUTO_MODEL_DOWNLOAD` | 1 | fetch a newer built-in model (1.4 GB) by itself when an app update comes with one; 0 asks first |
| `UPDATE_CHECK` | 1 | look on GitHub once a day for a newer version of the app; 0 only looks when you ask |
| `UPDATE_URL` | the GitHub release | another address that answers like GitHub's latest release, such as a server on your own network |
| `LOCAL_PROMPT` | `compact` | `full` sends the small model the whole prompt |
| `SCRIPT_TIMEOUT`, `CONNECT_TIMEOUT` | 120, 45 | seconds |
| `REUSE_POWERSHELL` | 1 | keep a connected PowerShell open for the built-in read-only reports; 0 starts a new one each time |
| `GLANCE_MINUTES` | 5 | minutes between checks for the status strip and dashboard; 0 turns both off |
| `HISTORY_DAYS` | 90 | days of checks kept for the dashboard's charts |
| `DASHBOARD_RETENTION_HOURS` | 24 | hours between the dashboard's retention checks; 0 turns them off |
| `HOST`, `PORT` | 127.0.0.1, 8000 | where the page is served, for this PC only |
| `PHONE_ACCESS`, `PHONE_PORT` | 0, 8001 | 1 opens a view-only page for phones on the local network; see [On a phone](#on-a-phone) |
| `PHONE_CERTIFICATE`, `PHONE_CERTIFICATE_PASSWORD` | empty | a `.pfx` certificate file and its password, for HTTPS on the phone page |

`XProtectAssistant.exe --selftest "list all cameras"` asks the configured AI one question without
connecting to XProtect and prints the reply, which is a quick way to check the model works on a PC.

The built-in read-only reports, pick-lists and background checks run in a PowerShell that stays open and connected to
XProtect (two at most), so MilestonePSTools is not loaded again each time. Its cache is cleared before every report. It is
closed after 15 minutes without use, after an hour, when you connect again and after any change you approve. Scripts from the AI and
everything that changes XProtect always get a new PowerShell. `XProtectAssistant.exe --speedtest` times a few reports both
ways on the last connection, changes nothing in XProtect, and also saves the result to `speedtest.txt` in the settings folder;
add report names from `data/reports.json` to time others.

The installer is not code-signed yet, so Chrome and Windows SmartScreen may warn about it.

## On a phone

A phone on the same network can open XProtect Assistant in its browser, view only. This is off until you switch it on:

1. Open **Settings > Phones** and switch on **Let phones on the local network open the page**.
2. Allow it through Windows Firewall when Windows asks, for private networks only. If it does not ask, run this in an
   administrator PowerShell window:
   `New-NetFirewallRule -DisplayName 'XProtect Assistant phones' -Direction Inbound -Protocol TCP -LocalPort 8001 -Profile Private,Domain -Action Allow`
3. Connect the app to XProtect on the PC. The page there then shows the address for phones, such as `http://192.168.1.20:8001`.
   **Show QR codes** next to it gives two codes to scan: one opens the page, the other also fills in the user name and kind
   of account you choose. The password is never in a code.
4. Open that address on the phone and sign in with an XProtect account (Windows, Active Directory or Milestone basic user).

Each phone uses its own account, so it sees what that account may see in XProtect. Disk space is the exception: like the rest
of the app, it is read with the Windows account of the PC. The built-in reports that only read, the dashboard's current
figures and questions to the AI work. Nothing can be changed: the phone page has a port of its own without the calls that
change things, and a script from the AI only runs if every command in it is on a short list of reads. Server health and the
configuration backup are only on the PC, as are schedules, settings and the dashboard's history.

A phone is signed out after an hour without use, after 12 hours, when the app closes, or from the page on the PC. Until then
MilestonePSTools keeps its sign-in on the PC, encrypted for your Windows account. After five wrong passwords a phone has to
wait 15 minutes.

**HTTPS is optional.** Without it, the password crosses your network unencrypted, and the sign-in page says so. To use it, choose
a `.pfx` file whose certificate the phones trust under **Settings > Phones**.

**Do not open this port to the internet.** Access from outside your network is yours to set up and secure.

## Connecting to XProtect

A connection window opens when the page opens and the app is not connected. Enter the management server (a name or a URL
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
  in `%LOCALAPPDATA%\XProtectAssistant`. Delete that file and the saved profile (`Remove-VmsConnectionProfile`) to forget a server.
- The page is served from localhost over plain HTTP, so keep `HOST=127.0.0.1`.
- Profiles belong to a Windows user. Run the app as the same user each time.

The reports and quick actions below work without any AI model, so the app is useful even on a machine that cannot
run one.

## Reports and quick actions

40 built-in scripts run without the AI model, so they are fast, give the same answer every time, and work
on a machine that cannot run a model. The most used ones are buttons above the message box; the rest are
under **All reports and actions…**, grouped by job. Most read-only reports also run when a message asks
for them in plain words ("which cameras are offline", "show the audit log", "licence status").

| Group | Report | What it shows |
|---|---|---|
| Health | Camera health check | Cameras not started or with errors, as each recording server reports them (the Management Client's view), whether a rule may be the reason, with a note when the Event Server disagrees (optionally one recording server) |
| Health | Recording servers and failover | Whether each recorder answers, cameras responding and recording, the installed device pack, failover servers and their assignment, and whether failover would really take over |
| Health | Server health | Stopped Windows services and IIS application pools, video lost on its way to disk, and storages that are not available or nearly full. Services and lost video on other computers need WinRM there; storages do not |
| Health | Milestone hotfixes | The hotfixes installed on each XProtect server, next to the newest ones on Milestone's public download site for your version, and what those change. Needs internet access on this PC (only the version number is sent) and WinRM on other servers. Installs nothing |
| Health | Care and XProtect version | Until when Milestone Care runs, where your version is in Milestone's lifecycle (discontinued after three years, terminated after four), and whether to update. Read with Milestone's new .NET SDK, or with MilestonePSTools when that gives no answer |
| Health | Camera clocks | Cameras whose live picture carries a time more than 5 seconds off this computer's clock. If a picture is only old, it waits for the next one before judging. The recording server corrects large errors in a camera's own clock, so those may not show |
| Health | Open alarms | Alarms that are not closed, by priority and state, optionally only one state or a search |
| Health | Recent log entries | System, audit or rule log for a chosen period, errors first, counts by category, user and source. On XProtect 2026 R1 and later, run the app on the management server or turn on WinRM there. Logs sent to another log system are not included |
| Storage and recording | Recorder disk usage | Storage used against each storage's maximum, then the recorder disks |
| Storage and recording | Retention check | Each camera's oldest and newest recording against its retention target, cameras that recorded nothing in the last 24 hours, and space used per camera. New cameras are judged by how long they have been there. Footage kept only by an evidence lock is left out (MilestonePSTools 25.2.61 or later) |
| Storage and recording | Recording status | Cameras whose recording is switched off, and cameras online but not recording now |
| Storage and recording | Will each camera record? | Puts each camera's settings next to the rules: recording or motion detection off, no rule that covers it, or a rule that asks for more pre-recording than the camera keeps |
| Storage and recording | Evidence locks and bookmarks | Every evidence lock and its expiry; bookmarks for a chosen period |
| Cameras and devices | Camera report | `Get-VmsCameraReport` summary; full report as a CSV (the password column is left out) |
| Cameras and devices | Cameras by resolution and FPS | What each camera is actually sending: resolution, frame rate, codec |
| Cameras and devices | Cameras by brand and model | Hardware by driver group and model |
| Cameras and devices | Models and firmware | Hardware by brand, model and firmware, with the models that run more than one version |
| Cameras and devices | Naming check | Camera names that do not follow your pattern (`*` any text, `#` one digit, `?` one character, such as `CAM-###-*`), and names two cameras share |
| Cameras and devices | Motion detection | Whether motion detection is on for each camera, with sensitivity, threshold and keyframe settings (optionally one recording server) |
| Cameras and devices | Hardware inventory | Model, address, MAC, serial number, firmware and driver for every device |
| Cameras and devices | Device counts | Per recording server: hardware, cameras by state, and the other kinds of devices |
| Cameras and devices | Disabled devices | Every hardware device, camera, microphone, speaker, metadata device, input and output that is switched off |
| Cameras and devices | Licences | Product, care level, expiry, licences activated against owned, devices in grace |
| Security and access | Who has access (roles) | Every role and its members, Administrators first |
| Security and access | What each role can do | What each role really allows on each camera, worked out by XProtect from overall security and single-camera permissions. Needs XProtect 2025 R3 or later |
| Security and access | Roles that can see passwords | Roles whose overall permissions show the stored passwords of cameras and the mail server. Reads no passwords |
| Security and access | Who is logged in now | Users and services connected at this moment, and from which address |
| Security and access | Basic users | Milestone basic users, status and roles |
| Security and access | Security check | Hardware reached over plain HTTP, with a password not changed for over a year, or with unknown firmware. Reads no passwords |
| Security and access | Certificates about to expire | When the certificates of the XProtect servers expire, read over the network the way a client sees them. XProtect does not warn about this itself |
| Security and access | Hardware password check | Devices sharing a password or using a blank, short or common default one. Passwords are compared inside PowerShell on this computer and never shown |
| Configuration | Rules | Every rule, enabled or not, what starts it and what it does |
| Configuration | Configuration backup | Rules, roles, view groups, hardware (no passwords), storage, camera report and basic users in one zip, also kept in Documents\XProtect Assistant\Backups |

Quick actions:

| Action | Approval | What it does |
|---|---|---|
| Live snapshot wall | No (read-only) | Live images from up to 12 cameras, optionally one recording server |
| Check recordings on a camera | No (read-only) | Coverage for a period, every recording sequence and the gaps |
| Enable or disable a camera | Yes | For maintenance windows. Optionally switches the camera back after 15 minutes to 24 hours (see below) |
| Rename cameras by pattern | Yes | Renames several cameras at once; `{n}` counts from 1 and `{name}` is the old name |
| Set the frame rate of cameras | Yes | One frame rate for several cameras. If one of them cannot take it, nothing changes |
| Create a role | Yes | A new role that can use live video, recordings or export on all cameras. It starts without members |
| Add an evidence lock | Yes | Protects one camera's footage for a period, kept 7 days to 1 year |
| Remove an evidence lock | Yes | The footage then follows normal retention |
| Add the assistant to Smart Client | Yes | A view group and a 1x1 view whose tile shows this app as a web page (see below) |

**Actions that list their changes first.** Renaming cameras, setting the frame rate and creating a role check
everything and show **What will change** above **Approve & Execute**. Approving runs exactly that list: if XProtect
has changed since it was shown, nothing is changed and you are asked to run the action again.

**The app inside Smart Client.** "Add the assistant to Smart Client" creates a top-level view group (default
"XProtect Assistant"), a child group of the same name (views cannot sit directly in a top-level group) and a
1x1 view with one HTML page tile set to the app's address. Things to know:

- `http://127.0.0.1:8000` means the PC running Smart Client, so the app has to run on that PC. To show an app
  running elsewhere, switch on [phone access](#on-a-phone) there and use that address: view only, with a sign-in.
- Smart Client shows the page in its Standard display mode (the Edge engine). Smart Client cannot use that
  mode when it is run as administrator, and shows a message in the tile instead.
- Users see the view if their role has access to the view group (Management Client, Client > View groups).
- If a view with the same name already exists in that group, nothing is changed.

**Switching a camera back automatically.** The enable/disable action has a "Switch back after" choice.
Approving the change also approves switching it back. The app does the undo itself (no Windows scheduled
task, so no administrator rights), keeps it in `scheduled_undo.json` (in `%LOCALAPPDATA%\XProtectAssistant`) so it survives a restart, and runs an
undo that fell due while it was closed as soon as it starts again. A bar under the header shows each
pending undo with **Do it now** and **Cancel**, and the result for an hour afterwards. Nothing is switched
back if the change itself did not happen (for example, the camera was already in that state).

Reports with inputs open a short form first; recording servers, cameras, hardware and evidence locks are
picked from lists read from XProtect, so there is nothing to type. Every input is checked by the app
(ids must be real ids, choices must be on the list, dates must be dates, text is one line) before it goes
into the script. Actions that change XProtect show their script and only run after **Approve & Execute**.

### Saved reports

In a report's form, **Save these choices as** keeps the report with its inputs under a name, for example the open
alarms of one gate. Saved ones are at the top of **All reports and actions…** and run with one click. They are kept
in this browser, up to 20. Actions that change XProtect cannot be saved.

### Status strip

A line under the header shows cameras OK, cameras recording, recording servers up, the fullest
recorder disk and cameras whose recording is switched off (if any), refreshed in the background every 5 minutes while connected (`GLANCE_MINUTES` in the settings;
0 turns it off). Amber and red mark problems. Click a figure to open the matching report, or **Refresh**
to check now. The disk figure needs WinRM access to the recording servers, like the disk usage report. Without it,
the dashboard says why and shows how full each XProtect storage is against its own maximum size instead.

### Dashboard

The **Dashboard** tab at the top (or `http://127.0.0.1:8000/#dashboard`, for a bookmark) shows the system at a glance:

- **Right now**: cameras OK, recording, recording servers, the fullest disk and open alarms, with
  the change since yesterday once there is a day of history. Click one for its report.
- **Needs attention**: recording servers that do not answer, cameras with problems, lost storages, open high priority alarms, disks above 75% and cameras short of
  their retention target, problems first, with when the app first saw each one.
  Beside it, the share of cameras that are OK.
- **Recording servers**: a card for each with its cameras, disks and how many cameras are recording, problems first.
- **Over time**: cameras OK, the fullest disk and open alarms over 24 hours, 7 days or 30 days. Each step shows its worst value, so a
  short outage stays visible. **Show the numbers** lists the values.
- **Alarms and retention**: bars for the open alarms by priority and the retention check.

The figures come from the same check as the status strip. The history starts when you first run this version and
grows while the app is running and connected; a gap in a chart means it was not. It stays on this PC, in
`%LOCALAPPDATA%\XProtectAssistant\history` (camera ids and recording server names, no camera names), for 90 days
(`HISTORY_DAYS`). The retention check can take minutes on a large system, so it runs once a day
(`DASHBOARD_RETENTION_HOURS`), or when you click **Check retention now**.

### Scheduled reports

**Scheduled reports…** in the quick actions lists your schedules and sets up new ones with a short wizard:

1. **Report**: any read-only report (actions that change XProtect cannot be scheduled).
2. **Options**: the report's inputs. Periods such as "last 24 hours" count back from each run.
3. **Save to**: a folder on this PC or a network share (**Browse…** opens the Windows folder picker). Each run
   makes its own folder there, such as `Camera health check 2026-12-12 0730`, with `report.html` (charts
   included; open it or print it to PDF), `output.txt` and the report's CSV or zip files. Optionally, it can
   also **email each run** to up to 20 addresses (see below).
4. **How often**: every day, weekdays, once a week, once a month, or every 1 to 12 hours, at a set time.
5. **Check**: review and save.

You can also just ask: "every Monday at 7 save the camera report to D:\Reports", or "email the storage report every
weekday at 7:45 to ops@example.com". The wizard opens filled in, and nothing is scheduled until you save it. This
works without the AI model.

The list shows each schedule's next and last run with **Run now**, **Pause** and **Delete**. Schedules are kept
in `%LOCALAPPDATA%\XProtectAssistant\schedules.json` and use the saved connection of the server you were
connected to when you made them. XProtect Assistant runs them itself while it is running in the tray, so tick
**Start with Windows** (offered by the wizard, or in the tray menu) to keep them going after a restart; a run
missed while the app was closed happens as soon as it starts again.

#### Emailing reports

Reports are emailed through [Brevo](https://www.brevo.com)'s web API, so no mail server is needed; Brevo's free
plan sends 300 emails a day. Once, in Brevo: verify a sender address (**Senders, Domains & Dedicated IPs**) and
create an API key (**SMTP & API**) with **Restricted** permissions and **Transactional email: Read/write**. Then in
XProtect Assistant: **Scheduled reports… > Email settings…**, enter the sender and the key, and **Send test**.
The key is stored encrypted for your Windows account (`%LOCALAPPDATA%\XProtectAssistant\email.json`) and is
never shown again. Each email has a short summary and the run's files attached (up to 8 MB; anything larger stays
in the report folder). If Brevo blocks the PC's IP address the first time, approve it from Brevo's security email.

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
the storage report reads each recording server's drives remotely, which needs WinRM access to that server
(see [Troubleshooting](#troubleshooting)).

## Command reference

`data/commands_index.json` lists all 291 MilestonePSTools commands (with the version each appeared in, and
aliases), and `data/commands_docs.json` holds the synopsis, syntax and examples for each. The app gives the
model the commands and docs most relevant to each request, and any script that uses a `*-Vms*` cmdlet
missing from the full list is sent back to the model once to be fixed, then flagged and forced to approval
if it is still unknown. To refresh the docs after a MilestonePSTools upgrade, see
[docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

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

## How approval works

1. The model returns JSON: `explanation`, `powershell_code`, `requires_approval`.
2. The server does not trust that flag on its own. It also scans the script, and if it finds
   anything that is not clearly read-only (non-`Get-` cmdlets, property assignments, `.Save()`
   calls, redirection, `Invoke-Expression`, and so on) it forces approval. PowerShell's own parser
   lists every command in the script, so programs (`shutdown`), short names (`del`) and words
   PowerShell does not know wait for approval too. The card says when this happened.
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
white. The colours are CSS variables at the top of `static/css/base.css`. The app icon (a camera lens in a chat
bubble) is `static/icon.svg`, with `static/icon.ico` (16 to 256 px) for the exe, the tray and the Start menu.

## Troubleshooting

- **Nothing happens when you start it**: it is already running. Look for the tray icon next to the clock
  (it may be under the ^ arrow), or open http://127.0.0.1:8000.
- **"Another program is using port 8000"**: close that program, or change `PORT` in the settings file, which opens by itself.
- **Something went wrong**: tray icon > **Open log** shows what the app did, including how long the model took.
- **"Not in an XProtect role" (VMO61008) or "Failed to receive token from IDP" when connecting**: the server
  did not accept that account. Sign in with **Windows or Active Directory account** using an account in an
  XProtect role.
- **"Unable to load DLL 'onnxruntime-genai'" (0x8007045A)** in version 2.0.0: quit the app from the tray and
  start it from the Start menu (newer Windows builds have their own older copy of the AI engine, which 2.0.0
  could pick up when started from a PowerShell window in System32). Fixed in 2.0.1.
- **No free disk space on the dashboard or in the disk usage report**: Windows remote management (WinRM) has to be on
  for that recording server. Run `Enable-PSRemoting` there in PowerShell as administrator, and let this PC reach it on
  port 5985. The Windows account that runs XProtect Assistant must be an administrator on the recording server. If the
  two are not in the same domain, this PC must also trust the server: with the WinRM service running, run
  `Set-Item WSMan:\localhost\Client\TrustedHosts -Value 'SERVER-NAME' -Concatenate` here as administrator. To test it, run
  `Get-CimInstance Win32_LogicalDisk -ComputerName SERVER-NAME`. Not needed when the app runs on the recording server.
- **WinRM says "A specified logon session does not exist" (0x8009030e)**: Windows has no password to send to that server,
  for example because you sign in to this PC with a Microsoft account or a PIN. Save one for that server, as the user who
  runs the app: `cmdkey /add:SERVER-NAME /user:SERVER-NAME\ACCOUNT /pass` asks for the password and keeps it in Windows
  Credential Manager. The account must be an administrator on the server. `cmdkey /delete:SERVER-NAME` removes it.
- **Recent log entries cannot be read on XProtect 2026 R1 or later**: the logs are now in VictoriaLogs on the management
  server, which only answers on that computer. Run the app there, or turn on WinRM on the management server as described
  above for recording servers. Do not open the VictoriaLogs ports (9428 to 9430) to other computers.
- **AI answers are slow**: without a graphics card the built-in model runs on the processor. Quick reports
  never need the model, or choose Claude or OpenAI under **Settings > AI**.
- **PowerShell not found**: choose it under **Settings > Advanced**.
- **Script fails at Connect-Vms**: the saved profile belongs to a different Windows user, or was removed. Use
  Change in the header and connect again.
- **Module not found**: install MilestonePSTools for Windows PowerShell 5.1 (`Install-Module MilestonePSTools`).
- **Script times out**: raise **Stop a script after** under **Settings > Advanced**.

## Licence

The app includes Milestone's .NET SDK (MIP SDK Core), which has its own terms: `MIPSDK_EULA.txt` in the install folder.

MIT, see [LICENSE](LICENSE). Free to use, change and share; it comes with no warranty, so test in a lab
before using it on a production system. The built-in model, a fine-tuned Qwen3-1.7B, is licensed under Apache 2.0
(`LICENSE.txt` in the model's folder).
