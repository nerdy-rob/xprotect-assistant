# XProtect Assistant 2 (.NET)

Version 2 is the same app rebuilt on .NET 10 so that installing it is one step: run the MSI and it works.
There is no Python and no Ollama. The page, the quick reports and the safety checks are the same as in
version 1.

## Install

1. Download `XProtectAssistant-<version>.msi` from the
   [Releases](https://github.com/nerdy-rob/xprotect-assistant/releases) page.
2. Run it and click through the wizard. It installs to `C:\Program Files\XProtect Assistant` and adds
   **XProtect Assistant** and **XProtect Assistant settings** to the Start menu.
3. Start **XProtect Assistant**. The page opens in your browser at http://127.0.0.1:8000, and the app keeps
   running in the system tray (next to the clock). Right-click the tray icon for **Open**, **Settings**,
   **Open log**, **Start with Windows** and **Quit**. There is no console window; what it used to show is in
   `%LOCALAPPDATA%\XProtectAssistant\logs\XProtectAssistant.log`.

The PC still needs Windows PowerShell 5.1 (part of Windows) and the
[MilestonePSTools](https://www.milestonepstools.com) module, because every script runs through it.

## The built-in AI model

The installer includes a small model (Qwen3-1.7B, int4, about 1 GB) that runs inside the app through
[ONNX Runtime GenAI](https://github.com/microsoft/onnxruntime-genai):

- On a PC with a DirectX 12 graphics card it runs on the card (DirectML).
- Otherwise it runs on the processor. On the 4-core GitHub build machine a first answer took about
  100 seconds; a graphics card is much faster.
- The model's answers go through the same checks as before: unknown commands, invented parameters and
  properties, PowerShell syntax, and the read-only check that decides whether a script needs **Approve & Execute**.

To use Claude or OpenAI instead, open **XProtect Assistant settings** from the Start menu and set
`AI_PROVIDER=anthropic` (with `ANTHROPIC_API_KEY`) or `AI_PROVIDER=openai` (with `OPENAI_API_KEY`).
`OPENAI_BASE_URL` points the openai option at any OpenAI-compatible server, such as LM Studio.

## Settings

The settings file is `%LOCALAPPDATA%\XProtectAssistant\.env`. It is created on first start with every
setting listed and explained. The same folder holds `connection.json` (recent connections, never a
password) and `scheduled_undo.json`.

| Setting | Default | What it does |
|---|---|---|
| `AI_PROVIDER` | `local` | `local`, `anthropic` or `openai` |
| `LOCAL_DEVICE` | `auto` | `auto` (graphics card, else processor), `dml` or `cpu` |
| `LOCAL_MODEL_PATH` | the installed `model` folder | another ONNX Runtime GenAI model folder |
| `LOCAL_PROMPT` | `compact` | `full` sends the small model the whole prompt |
| `SCRIPT_TIMEOUT`, `CONNECT_TIMEOUT` | 120, 45 | seconds |
| `GLANCE_MINUTES` | 5 | status strip refresh; 0 turns it off |
| `HOST`, `PORT` | 127.0.0.1, 8000 | where the page is served |

`XProtectAssistant.exe --selftest "list all cameras"` asks the configured AI one question without
connecting to XProtect and prints the reply, which is a quick way to check the model works on a PC.

## How it is built

Everything is built by GitHub Actions ([.github/workflows/build.yml](../.github/workflows/build.yml)):

| Step | Runs on | What it does |
|---|---|---|
| test | every push and pull request | builds the solution and runs the xUnit tests |
| model | pushes | converts Qwen3-1.7B to ONNX int4 with `tools/build_model.sh` (cached, so only when the model or runtime version changes) |
| package | pushes | publishes the app self-contained for win-x64, asks the bundled model a test question, builds the MSI with WiX (kept as a build artifact for 7 days) |

Pushes never publish a release. Releases are made by [release.yml](../.github/workflows/release.yml), below.

### Making a release

1. On `main`, set `VERSION` to the new number (for example `2.0.1`) and add a section for it at the top of
   `CHANGELOG.md`, headed `## 2.0.1`. That section becomes the release text, so write it for users.
2. Push, and wait for the Build check on that commit to pass.
3. Start the release, either way:
   - On GitHub: **Actions > Release > Run workflow**, type `2.0.1`, and click **Run workflow**. The tag
     `v2.0.1` is created for you.
   - Or from a terminal: `git tag v2.0.1` then `git push origin v2.0.1`.
4. About 15 minutes later the release appears under **Releases** with the MSI, `SHA256SUMS.txt` and the notes.

The release workflow first checks that the version looks like `2.0.1`, matches `VERSION`, has a CHANGELOG
section, is on `main`, and has not been released before. If any check fails it stops before building, and
the error says what to fix. It then runs the full build and tests with that version number, so the exe, the
installer and the release all carry the same version.

To check a download, compare `Get-FileHash .\XProtectAssistant-2.0.1.msi` with the line in `SHA256SUMS.txt`.

Test builds from pushes use the number in `VERSION`, so installing a newer test build of the same version
replaces the older one.

The tests in `tests/XProtectAssistant.Tests` include parity tests: `tools/make_golden.py` recorded the Python
app's answers (safety check, report matching, command lookup, reply parsing, report inputs and so on) into
`tests/data/golden.json`, and the .NET code must give the same answers.

The quick reports live in `data/reports.json` and `data/reports/*.ps1`. They were exported from `reports.py`
by `tools/export_reports.py`; edit the `.ps1` files directly from now on.

### Security checks on GitHub

- **Dependabot** ([.github/dependabot.yml](../.github/dependabot.yml)) checks the NuGet packages and the
  GitHub Actions every week and opens pull requests for updates.
- **CodeQL** ([.github/workflows/codeql.yml](../.github/workflows/codeql.yml)) scans the C# code, the page's
  JavaScript and the workflows on every push and weekly.
- **Dependabot alerts and security updates** are repository settings: turn them on under
  **Settings > Code security** (Dependabot alerts, Dependabot security updates, and Secret scanning).

### Building on your own PC

Install the .NET 10 SDK, then:

```
dotnet test XProtectAssistant.slnx
dotnet publish src/XProtectAssistant -c Release -r win-x64 --self-contained -o publish
```

Copy a converted model into `publish\model` (download the `model` artifact from a build, or run
`tools/build_model.sh` on Linux or WSL), then build the installer:

```
dotnet build installer/XProtectAssistant.Installer.wixproj -c Release -p:PublishDir=%CD%\publish\
```
