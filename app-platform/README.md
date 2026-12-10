# XProtect Assistant for the App Platform (draft)

This folder is a first cut of XProtect Assistant as a **Milestone App Center app**: a page inside Smart
Client (a "microfrontend") with a small service behind it, running on the XProtect App Platform. It sits on
the `app-platform` branch next to the Windows app so the two can be compared. Nothing here has been built
or deployed yet: that needs access to Milestone's Developer Portal (App Builder and the `@milestone` npm
packages) and an App Platform system.

The layout follows Milestone's App Builder guide and the public
[appcenter-samples](https://github.com/milestonesys/appcenter-samples) `restful-config-api` sample, which
does the same thing (a Smart Client microfrontend with a Python backend).

## How the app splits

| Part of today's Windows app | Where it goes on the App Platform | Status here |
|---|---|---|
| Chat page (`static/index.html`) | Smart Client microfrontend (`client/`, React) shown as a main-menu page in Smart Client | Ask box, report buttons, tables and bar charts |
| Connect dialog and saved logins | Gone. Smart Client adds the operator's session token to every request | Done |
| FastAPI server (`main.py`) | Backend-for-frontend container (`app/src/main.py`) | Routing, reports, token handling |
| MilestonePSTools PowerShell | **No equivalent**: containers are Linux. Reads use the XProtect API Gateway REST API instead (`app/src/gateway.py`) | 3 reports ported |
| AI writes PowerShell scripts | AI only **picks a report**; it never writes code here | Keyword match first, model second |
| Approve & Execute for changes | Not yet. Changes would be fixed REST actions, still approve-first | Not started |
| Ollama / local model | Any Ollama-compatible server set by `MODEL_URL`; on the platform if it can run GPU containers | Open question |
| Quick reports (23) | Rebuilt one by one on the REST API where it has the data | 3 of 23 |
| Scheduled reports, CSV/PDF downloads, Smart Client view action | Later | Not started |

```
Smart Client (2026 R2+)
  └─ loads /mfe/xpa/assistant/remote-entry.js           (client/, built with webpack Module Federation)
       │  fetch /mfe/xpa/assistant/api/...               (Smart Client adds "Authorization: Bearer <session token>")
       ▼
  xprotect-assistant container  (app/src/main.py, FastAPI)
       ├─ passes the same token on ──▶ XProtect API Gateway  /api/rest/v1/...   (operator's own permissions)
       └─ optional question routing ──▶ Ollama-compatible model  (MODEL_URL)
```

### Why the AI no longer writes scripts here

On Windows the model writes PowerShell and the app checks it before running anything. In a hosted app every
operator shares the same service, so this version keeps the model on a short lead: it can only choose one of
the vetted read-only reports. A question that matches none gets a plain "can't answer that yet" with the
list of what it can do. More reports make it more useful; the model never gains new powers.

### Reports in this draft

| Report | REST calls |
|---|---|
| Cameras on each recording server | `recordingServers`, then `recordingServers/{id}/hardware`, then `hardware/{id}/cameras` |
| Recording servers | `recordingServers`, `recordingServers/{id}/hardware` |
| Disabled cameras | as the first, filtered |

These run as the operator, so someone who cannot see a camera in Smart Client does not see it here either.

## Files

```
app-platform/
├── app-definition.yaml         App Center definition: the container, its routes, and the microfrontend
├── Makefile                    make client / make image / make run
└── containers/xprotect-assistant/
    ├── Dockerfile
    ├── app/
    │   ├── requirements.txt
    │   └── src/
    │       ├── main.py         backend-for-frontend: /api/ask, /api/reports, serves the built page
    │       └── gateway.py      API Gateway client (token in, JSON out)
    └── client/                 the Smart Client microfrontend
        ├── .npmrc              Milestone's npm registry (Developer Portal login needed)
        ├── package.json, tsconfig.json, webpack.config.js
        ├── public/manifest.json  registers the "XProtect Assistant" main-menu page
        └── src/App.tsx, api.ts, index.tsx
```

## What was checked without a platform

- The backend against a stand-in API Gateway: all three reports, the chart data, a refused token (401) and
  a question it cannot answer.
- Question routing, including "which cameras are on each recording server" and "list every camera with its
  recording server and whether it is enabled", which the 4B and 9B models answered wrongly on the lab.
- The page's TypeScript with stand-in declarations for Milestone's packages (syntax and types of our own
  code; not that Milestone's packages match).

Not checked: building with the real `@milestone` packages, App Builder packaging, and running in Smart
Client. The REST response shapes (`{"array": [...]}`, `displayName`, `enabled`, `hostName`) are as
Milestone's samples and the API Gateway documentation show them, and need confirming on a real system.

## Trying it once portal access is in place

1. Follow the App Center samples' setup (installation wizard with `--cluster-sandbox`, Docker, kubectl,
   Helm) and get App Builder from the Developer Portal.
2. Install Milestone's **System Native Shell App** v2.0 from the App Center, and use Smart Client 2026 R2 or
   later.
3. Log in to the `@milestone` npm registry (Developer Portal, NPM Authentication Guide).
4. `make image`, then package, push and install with App Builder, as in the samples' README.
5. In Smart Client, open **XProtect Assistant** from the main menu.

For quick local work without a platform: run the backend with `MANAGEMENT_SERVER` set, then
`npm start` in `client/` with `ACCESS_TOKEN` set to a token from the XProtect identity provider.

## Open questions for Milestone

1. Can a microfrontend's backend call a service outside the platform, for example the Windows app, so
   PowerShell-only features (storage changes, evidence locks, configuration backup) could stay there?
2. Can that service use the operator's Smart Client token, for example with MilestonePSTools or the MIP SDK?
3. Can a microfrontend be a tile in a view, or only a main-menu page?
4. Can the platform run GPU containers for the model?
5. Is the App Platform generally available, and is it licensed separately?
