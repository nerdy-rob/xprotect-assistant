"""XProtect Assistant backend-for-frontend (BFF) for the App Platform.

Runs in a Linux container next to the Smart Client microfrontend. Smart Client adds the signed-in
operator's bearer token to every request the microfrontend makes; this service passes that token on to the
XProtect API Gateway, so everything runs with the operator's own permissions. No passwords are handled.

Difference from the Windows app: there is no PowerShell here (MilestonePSTools needs Windows), so the AI
model does not write scripts. It only picks one of the read-only reports below, which are plain REST calls.
Anything that changes XProtect is left for a later version, with the same approve-first rule.

The service also serves the built microfrontend (remote-entry.js, manifest.json, chunks).
"""
from __future__ import annotations

import json
import os
import re
import urllib.request
from collections import Counter
from pathlib import Path
from typing import Callable, Optional

import requests
import uvicorn
from fastapi import Depends, FastAPI, Header, HTTPException
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel

from gateway import Gateway, GatewayError

# Set by the App Platform for every container
USE_TLS = os.getenv("LEGACY_USE_TLS", "true").lower() == "true"
MANAGEMENT_SERVER = os.getenv("LEGACY_MANAGEMENT_SERVER", "")
SERVER_URL = f"{'https' if USE_TLS else 'http'}://{MANAGEMENT_SERVER}"

# Ollama-compatible model server. Empty = no model: questions are matched to reports by keywords only.
MODEL_URL = os.getenv("MODEL_URL", "").rstrip("/")
MODEL_NAME = os.getenv("MODEL_NAME", "qwen3.5:9b")
MODEL_TIMEOUT = float(os.getenv("MODEL_TIMEOUT", "120"))

CLIENT_DIR = Path(os.getenv("CLIENT_DIR", Path(__file__).resolve().parent.parent / "client"))

gateway = Gateway(SERVER_URL)
app = FastAPI(title="XProtect Assistant (App Platform)")


def operator_token(authorization: Optional[str] = Header(default=None)) -> str:
    """The Smart Client session token. Not checked here: the API Gateway checks it when we pass it on."""
    kind, _, token = (authorization or "").partition(" ")
    if kind.lower() != "bearer" or not token.strip():
        raise HTTPException(status_code=401, detail="Open this from Smart Client: the request had no access token.")
    return token.strip()


# ---------------------------------------------------------------------------------------------------------
# Read-only reports. Each returns {"title", "summary", "columns", "rows", "chart"}.
# ---------------------------------------------------------------------------------------------------------

def _name(item: dict) -> str:
    return str(item.get("displayName") or item.get("name") or item.get("id") or "")


def report_cameras_by_recorder(s: requests.Session, token: str) -> dict:
    rows = []
    per_recorder: Counter = Counter()
    for rec in gateway.list(s, "recordingServers", token):
        rec_name = _name(rec)
        per_recorder[rec_name] += 0
        for hw in gateway.children(s, "recordingServers", rec["id"], "hardware", token):
            for cam in gateway.children(s, "hardware", hw["id"], "cameras", token):
                per_recorder[rec_name] += 1
                rows.append([_name(cam), rec_name, _name(hw), "Yes" if cam.get("enabled", True) else "No"])
    rows.sort(key=lambda r: (r[1].lower(), r[0].lower()))
    return {
        "title": "Cameras on each recording server",
        "summary": f"{len(rows)} cameras on {len(per_recorder)} recording servers.",
        "columns": ["Camera", "Recording server", "Hardware", "Enabled"],
        "rows": rows,
        "chart": {"title": "Cameras per recording server", "unit": "cameras",
                  "items": [{"label": k, "value": v} for k, v in per_recorder.most_common()]},
    }


def report_recording_servers(s: requests.Session, token: str) -> dict:
    rows = []
    for rec in gateway.list(s, "recordingServers", token):
        hardware = gateway.children(s, "recordingServers", rec["id"], "hardware", token)
        rows.append([_name(rec), str(rec.get("hostName", "")), str(len(hardware)),
                     "Yes" if rec.get("enabled", True) else "No"])
    rows.sort(key=lambda r: r[0].lower())
    return {
        "title": "Recording servers",
        "summary": f"{len(rows)} recording servers.",
        "columns": ["Recording server", "Host", "Hardware devices", "Enabled"],
        "rows": rows,
        "chart": None,
    }


def report_disabled_cameras(s: requests.Session, token: str) -> dict:
    full = report_cameras_by_recorder(s, token)
    rows = [r for r in full["rows"] if r[3] == "No"]
    return {
        "title": "Disabled cameras",
        "summary": f"{len(rows)} of {len(full['rows'])} cameras are disabled." if rows else "No cameras are disabled.",
        "columns": full["columns"][:3],
        "rows": [r[:3] for r in rows],
        "chart": None,
    }


REPORTS: dict[str, dict] = {
    # Checked in this order, most specific first
    "disabled-cameras": {"label": "Disabled cameras", "run": report_disabled_cameras,
                         "keywords": r"\b(disabled|turned off|switched off|not enabled)\b"},
    "cameras-by-recorder": {"label": "Cameras on each recording server", "run": report_cameras_by_recorder,
                            "keywords": r"\bcameras?\b.*\b(recorders?|recording servers?)\b|\b(list|which|all|every)\b.*\bcameras?\b"},
    "recording-servers": {"label": "Recording servers", "run": report_recording_servers,
                          "keywords": r"\b(recorders?|recording servers?)\b"},
}


def run_report(report_id: str, token: str) -> dict:
    spec = REPORTS.get(report_id)
    if not spec:
        raise HTTPException(status_code=404, detail="Unknown report")
    run: Callable = spec["run"]
    with requests.Session() as s:
        try:
            result = run(s, token)
        except GatewayError as err:
            raise HTTPException(status_code=err.status, detail=str(err))
    result["report"] = report_id
    return result


# ---------------------------------------------------------------------------------------------------------
# Questions: pick a report. Keywords first; the model only when keywords do not decide.
# ---------------------------------------------------------------------------------------------------------

def match_by_keywords(text: str) -> Optional[str]:
    for report_id, spec in REPORTS.items():  # ordered most specific first
        if re.search(spec["keywords"], text, re.I):
            return report_id
    return None


def match_by_model(text: str) -> Optional[str]:
    if not MODEL_URL:
        return None
    choices = {k: v["label"] for k, v in REPORTS.items()}
    schema = {"type": "object", "properties": {"report": {"type": "string", "enum": list(choices) + ["none"]}},
              "required": ["report"]}
    body = {
        "model": MODEL_NAME, "stream": False, "think": False, "format": schema,
        "messages": [
            {"role": "system", "content": "Pick the one report that answers the question, or none. Reports: "
                                          + json.dumps(choices)},
            {"role": "user", "content": text[:2000]},
        ],
    }
    req = urllib.request.Request(f"{MODEL_URL}/api/chat", data=json.dumps(body).encode(),
                                 headers={"Content-Type": "application/json"})
    try:
        with urllib.request.urlopen(req, timeout=MODEL_TIMEOUT) as r:
            content = json.loads(r.read())["message"]["content"]
        choice = json.loads(content).get("report")
    except Exception:
        return None
    return choice if choice in REPORTS else None


class Question(BaseModel):
    text: str


@app.get("/api/server-info")
def server_info():
    return {"serverUrl": SERVER_URL, "model": MODEL_NAME if MODEL_URL else None}


@app.get("/api/reports")
def list_reports():
    return [{"id": k, "label": v["label"]} for k, v in REPORTS.items()]


@app.post("/api/reports/{report_id}")
def post_report(report_id: str, token: str = Depends(operator_token)):
    return run_report(report_id, token)


@app.post("/api/ask")
def ask(question: Question, token: str = Depends(operator_token)):
    text = question.text.strip()
    if not text:
        raise HTTPException(status_code=400, detail="Type a question first.")
    report_id = match_by_keywords(text) or match_by_model(text)
    if not report_id:
        return {"answer": "I can't answer that one yet. This version answers questions that match one of these "
                          "reports: " + ", ".join(v["label"] for v in REPORTS.values()) + ".",
                "report": None}
    result = run_report(report_id, token)
    result["answer"] = f"Answered with the \"{REPORTS[report_id]['label']}\" report."
    return result


# Registered last so it does not hide the API routes above.
if CLIENT_DIR.is_dir():
    app.mount("/", StaticFiles(directory=CLIENT_DIR), name="client")


if __name__ == "__main__":
    uvicorn.run(app, host="0.0.0.0", port=int(os.getenv("PORT", "8080")))
