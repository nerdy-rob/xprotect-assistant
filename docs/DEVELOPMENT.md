# Building and releasing XProtect Assistant

How the app is built, tested and released. For using it, see the [README](../README.md).

## How it is built

Everything is built by GitHub Actions ([.github/workflows/build.yml](../.github/workflows/build.yml)):

| Step | Runs on | What it does |
|---|---|---|
| test | every push and pull request | builds the solution, runs the xUnit tests, then the browser tests on the built app |
| model | pushes | fetches the AI model file that `data/model.json` describes (cached) and checks it |
| package | pushes | publishes the app self-contained for win-x64, installs the model by download and from a file, asks it a test question, builds the MSI with WiX (kept as a build artifact for 7 days) |
| update | pushes | installs 2.1.0, which had the model inside, updates it with the new MSI, and checks that the model is kept and still answers. Then lets the installed app update itself from a pretend release |

Pushes never publish a release. Releases are made by [release.yml](../.github/workflows/release.yml), below.

### The AI model file

The model is not in the installer. `data/model.json` names the model this version of the app uses, with the size and
SHA-256 of every file, and the app only accepts files that match. Each model has its own release, `model-<id>`, marked
as a pre-release so it never becomes the latest version. The Release workflow publishes `model-ft1` if it is not there
yet; until then, builds take that model out of the 2.1.0 installer.

For a new model (after training, or when the `Microsoft.ML.OnnxRuntimeGenAI` version changes):

1. Run **Actions > Model** with a new id, such as `ft2`. It converts the model with `tools/build_model.sh` and
   publishes `model-ft2`.
2. Commit the `data/model.json` it prints in its summary, and mention the new model in `CHANGELOG.md`.

After that app update, the app downloads the new model in the background; people use the model they have until then.

### Making a release

1. On `main`, set `VERSION` to the new number (for example `2.0.1`) and add a section for it at the top of
   `CHANGELOG.md`, headed `## 2.0.1`. That section becomes the release text, so write it for users.
2. Push, and wait for the Build check on that commit to pass.
3. Start the release, either way:
   - On GitHub: **Actions > Release > Run workflow**, type `2.0.1`, and click **Run workflow**. The tag
     `v2.0.1` is created for you.
   - Or from a terminal: `git tag v2.0.1` then `git push origin v2.0.1`.
4. About 15 minutes later the release appears under **Releases** with the MSI, `SHA256SUMS.txt` and the notes. The first
   release with a separate model also publishes `model-ft1`.

The release workflow first checks that the version looks like `2.0.1`, matches `VERSION`, has a CHANGELOG
section, is on `main`, and has not been released before. If any check fails it stops before building, and
the error says what to fix. It then runs the full build and tests with that version number, so the exe, the
installer and the release all carry the same version.

After the GitHub release, the release workflow publishes the `XProtectAssistant` module in `module/` to the
PowerShell Gallery with the same version ([publish-module.yml](../.github/workflows/publish-module.yml)). It
needs the repository secret `PSGALLERY_API_KEY`: create an API key at powershellgallery.com (Account > API
Keys, glob pattern `XProtectAssistant`, scope "Push new packages and package versions"), then add it under
Settings > Secrets and variables > Actions. Without it the release still happens and the module step says it
was skipped; run **Actions > Publish module** afterwards to publish that version. The module is only an
installer: it downloads the MSI from the GitHub release and checks it against `SHA256SUMS.txt`.

To check a download, compare `Get-FileHash .\XProtectAssistant-2.0.1.msi` with the line in `SHA256SUMS.txt`.

Test builds from pushes use the number in `VERSION`, so installing a newer test build of the same version
replaces the older one. The app sees a test build as older than the release with the same number, and offers that release.
So after a release, raise `VERSION` before making the next test build, or that build offers to go back to the release.

### Updates from inside the app

`AppUpdate.cs` reads GitHub's latest release, and needs exactly one `XProtectAssistant-<version>.msi` and a
`SHA256SUMS.txt` in it, as release.yml makes them. `data/update/install.ps1` checks the file again, runs Windows Installer
and starts the new version, because the installer closes the app. To try it with another release, set `UPDATE_URL` to an
address that answers with the same JSON, as the update job in build.yml does.

The tests in `tests/XProtectAssistant.Tests` include parity tests: `tests/data/golden.json` holds the
answers version 1 (the Python app) gave for the safety check, report matching, command lookup, reply parsing
and report inputs, and the .NET code must give the same answers. `tests/data/safety_cases.json` holds the
read-only check cases from the lab.

The quick reports live in `data/reports.json` (names, groups, inputs) and `data/reports/*.ps1` (the scripts).
The model's instructions are `data/system_prompt.txt`.

### The settings window

`SettingsEditor.cs` lists the settings the window has, with their texts and limits; `static/js/settings.js` draws whatever
that list holds. A new setting needs a property in `Settings.cs`, a line in its `DefaultEnv` and an entry in that list. If the
app reads it only once, put it to work in `Apply`.

### The page

The page is plain HTML, CSS and JavaScript in `static/`, with no build step: `index.html` holds the markup,
`static/css` the styles and `static/js` one script per part of the page. The scripts share one scope and load in the
order `index.html` lists them: `core.js` (shared elements and helpers) first and `main.js` (starts the page) last.
Code that runs while a file loads can only use the files above it; functions can use any of them. A new file needs a
`<link>` or `<script>` line in `index.html`, and a test fails if it has none.

The browser tests in `tests/web` open the page in a real browser with a pretend API (`fake-api.js`), so they need no
XProtect. They only need Node.js:

```
cd tests/web
npm ci
npx playwright install chromium
npm test
```

To use an installed browser instead, skip the install and set `XPA_BROWSER` to `msedge` or `chrome`. To test the page
as a built app serves it, set `XPA_EXE` to the path of `XProtectAssistant.exe`, as the build does.

### Refreshing the command reference

After a MilestonePSTools upgrade, refresh `data/commands_docs.json` on a machine with Python and internet
access, then commit it:

```
python tools/scrape_docs.py
```

Python is only used by maintainers and by the build machine (to convert the model); the app never needs it.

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

Build the installer (a model in `publish\model` would be used by the app, but would also end up in the installer):

```
dotnet build installer/XProtectAssistant.Installer.wixproj -c Release -p:PublishDir=%CD%\publish\
```
