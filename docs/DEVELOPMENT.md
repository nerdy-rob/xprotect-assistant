# Building and releasing XProtect Assistant

How the app is built, tested and released. For using it, see the [README](../README.md).

## How it is built

Everything is built by GitHub Actions ([.github/workflows/build.yml](../.github/workflows/build.yml)):

| Step | Runs on | What it does |
|---|---|---|
| test | every push and pull request | builds the solution, runs the xUnit tests, then the browser tests on the built app |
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

After the GitHub release, the release workflow publishes the `XProtectAssistant` module in `module/` to the
PowerShell Gallery with the same version ([publish-module.yml](../.github/workflows/publish-module.yml)). It
needs the repository secret `PSGALLERY_API_KEY`: create an API key at powershellgallery.com (Account > API
Keys, glob pattern `XProtectAssistant`, scope "Push new packages and package versions"), then add it under
Settings > Secrets and variables > Actions. Without it the release still happens and the module step says it
was skipped; run **Actions > Publish module** afterwards to publish that version. The module is only an
installer: it downloads the MSI from the GitHub release and checks it against `SHA256SUMS.txt`.

To check a download, compare `Get-FileHash .\XProtectAssistant-2.0.1.msi` with the line in `SHA256SUMS.txt`.

Test builds from pushes use the number in `VERSION`, so installing a newer test build of the same version
replaces the older one.

The tests in `tests/XProtectAssistant.Tests` include parity tests: `tests/data/golden.json` holds the
answers version 1 (the Python app) gave for the safety check, report matching, command lookup, reply parsing
and report inputs, and the .NET code must give the same answers. `tests/data/safety_cases.json` holds the
read-only check cases from the lab.

The quick reports live in `data/reports.json` (names, groups, inputs) and `data/reports/*.ps1` (the scripts).
The model's instructions are `data/system_prompt.txt`.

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

Copy a converted model into `publish\model` (download the `model` artifact from a build, or run
`tools/build_model.sh` on Linux or WSL), then build the installer:

```
dotnet build installer/XProtectAssistant.Installer.wixproj -c Release -p:PublishDir=%CD%\publish\
```
