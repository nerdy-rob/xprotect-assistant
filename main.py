"""XProtect Assistant: plain-English admin tasks -> MilestonePSTools PowerShell.

Run:  python main.py      (or: uvicorn main:app --host 127.0.0.1 --port 8000)
"""
from __future__ import annotations

import asyncio
import base64
import json
import os
import re
import shutil
import subprocess
import sys
import tempfile
import time
import uuid
from pathlib import Path
from urllib.parse import urlparse
from typing import Literal

from dotenv import load_dotenv
from fastapi import FastAPI, HTTPException, Request
from fastapi.responses import FileResponse, JSONResponse
from fastapi.staticfiles import StaticFiles
from pydantic import BaseModel

if getattr(sys, "frozen", False):  # packaged with PyInstaller
    APP_DIR = Path(sys.executable).parent                       # .env and optional data live beside the .exe
    BASE_DIR = Path(getattr(sys, "_MEIPASS", APP_DIR))          # bundled static/ and data/
else:
    APP_DIR = BASE_DIR = Path(__file__).parent
load_dotenv(APP_DIR / ".env")
try:
    APP_VERSION = (BASE_DIR / "VERSION").read_text(encoding="utf-8").strip()
except OSError:
    APP_VERSION = "dev"

PROVIDER = os.getenv("AI_PROVIDER", "anthropic").strip().lower()
ANTHROPIC_MODEL = os.getenv("ANTHROPIC_MODEL", "claude-sonnet-5-5")
OPENAI_MODEL = os.getenv("OPENAI_MODEL", "gpt-4o")
LOCAL_BASE_URL = os.getenv("LOCAL_BASE_URL", "http://localhost:11434/v1").strip()  # Ollama default
LOCAL_MODEL = os.getenv("LOCAL_MODEL", "").strip()
LOCAL_TIMEOUT = float(os.getenv("LOCAL_TIMEOUT", "180"))
LOCAL_THINK = os.getenv("LOCAL_THINK", "off").strip().lower()  # off: ask the server to skip reasoning
LOCAL_MAX_TOKENS = int(os.getenv("LOCAL_MAX_TOKENS", "4096") or 4096)
CONNECT_TIMEOUT = int(os.getenv("CONNECT_TIMEOUT", "45"))
CONN_FILE = APP_DIR / "connection.json"

# Current connection. Chosen in the connection window at launch; never contains a password.
CONN: dict = {"connected": False, "profile": None, "server": None, "auth": None,
              "name": None, "include_child_sites": False}


def current_preamble() -> str:
    """Line every script starts with. It reuses the connection profile saved by the connection window."""
    if CONN["profile"]:
        child = " -IncludeChildSites" if CONN["include_child_sites"] else ""
        return f"Import-Module MilestonePSTools; Connect-Vms -Name '{CONN['profile']}' -AcceptEula{child} | Out-Null;"
    return "Import-Module MilestonePSTools; Connect-Vms -AcceptEula | Out-Null;"

SCRIPT_TIMEOUT = int(os.getenv("SCRIPT_TIMEOUT", "120"))
MAX_OUTPUT_CHARS = 20_000
MAX_HISTORY = 20

# --------------------------------------------------------------------------
# Prompt and structured-output schema
# --------------------------------------------------------------------------

SYSTEM_PROMPT_BASE = """You are a Milestone XProtect expert who administers XProtect VMS \
installations using the MilestonePSTools PowerShell module. The user describes an \
administrative task in plain English. You respond with a PowerShell script that does it.

Rules for powershell_code:
1. The script MUST begin with exactly this line, before anything else:
   __PREAMBLE__
   The connection uses saved connection profiles or Windows authentication. Never put \
passwords, tokens, or credentials in a script.
2. Use only cmdlets listed in the COMMAND INDEX below (or their aliases) plus normal PowerShell \
cmdlets. Never invent a MilestonePSTools cmdlet or parameter. When reference documentation for a \
command is provided under RELEVANT COMMAND DOCS, follow its syntax and examples. If you are unsure \
a parameter exists, write a short read-only discovery script first (for example \
Get-Help Get-VmsCamera -Parameter * or Get-VmsCamera | Get-Member) instead of guessing. Entries \
marked @version need that module version or newer; prefer older commands when both would work.
3. Make the output readable in a terminal: select the useful properties and end with \
| Format-Table -AutoSize | Out-String -Width 200 (or Format-List for single objects).
4. Scripts must be non-interactive: no Read-Host, no prompts, no GUI dialogs.
5. Be conservative. Prefer scoping changes with a filter, and use -WhatIf only when the \
cmdlet supports it and the user asked for a preview.
6. If the request is ambiguous or risky (for example "delete old cameras"), return an \
empty powershell_code and use explanation to ask one clarifying question. If the user is \
just asking a question that needs no script, answer in explanation with empty \
powershell_code.

Showing images: every script runs with $env:XPA_OUT_DIR set to an empty temporary folder. Any \
.jpg or .png files a script saves there are shown inline in the chat after it runs. To show camera \
snapshots, save them into that folder, for example Get-Snapshot with -Save and -Path $env:XPA_OUT_DIR \
(add -Live for the current image, or -Timestamp for a moment in the past). If the command docs below \
do not show Get-Snapshot's parameters, run Get-Help Get-Snapshot -Parameter * first instead of \
guessing. Show 12 images or fewer, and say which camera and time each one is. A script may print a \
line XPA_IMAGE|<caption>|<file name> to caption an image. Write files only to that folder. \
Writing snapshots there does not make a script need approval.

Showing charts: a script can also draw a chart by writing a file named <something>.chart.json into \
$env:XPA_OUT_DIR, for example with ConvertTo-Json -Depth 6 and Set-Content -Encoding UTF8. Two kinds: \
{"kind":"bar","title":"...","unit":"cameras","items":[{"label":"REC1","value":42}]} for counts, and \
{"kind":"capacity","title":"...","unit":"GB","items":[{"label":"...","group":"...","used":12.5,"total":100}]} \
for used against total. Use chart files only when the user asks for a chart, graph or visual. Still print a \
short text table as well. Storage usage charts are built in, so do not write scripts for those.

Using the MIP SDK directly: connecting loads Milestone's MIP SDK (the VideoOS.Platform .NET \
assemblies) into the PowerShell session, so a script can use SDK types when no cmdlet does the job. \
Prefer a cmdlet whenever one exists. Never guess SDK type or member names. Discover them first with \
a short read-only script, for example: \
[AppDomain]::CurrentDomain.GetAssemblies() | Where-Object FullName -like 'VideoOS*' | \
ForEach-Object { $_.GetTypes() } | Where-Object FullName -like '*Snapshot*' | Select-Object FullName, \
and $object | Get-Member for members. [VideoOS.Platform.Kind] holds the Guid constants for item kinds \
(for example Camera). The Configuration API is also reachable through Get-ConfigurationItem, \
Find-ConfigurationItem, Set-ConfigurationItemProperty and Invoke-Method from the command index. In \
explanation, name the SDK types you used. Calls to SDK methods need approval unless they are clearly \
read-only.

Rules for requires_approval:
- true if the script creates, changes, enables, disables, moves, restarts, or deletes \
anything (New-, Set-, Remove-, Add-, Start-, Stop-, Restart-, Enable-, Disable-, \
Invoke-, property assignments followed by .Save(), and so on).
- false only if the script exclusively reads (Get- commands plus Select-Object, \
Where-Object, Sort-Object, Format-*, and similar).

7. Never select, sort or filter on a property you have not seen. Missing properties do not cause an \
error; they silently produce blank columns or empty results. If you have not been shown the real \
property names of an object in this conversation, first run a read-only script that inspects it \
(for example Get-VmsStorage | Select-Object -First 1 | Format-List *) and use the real names in the \
next script. If a result shows blank or empty columns, treat that as a wrong property name, inspect \
the object, and fix the script instead of reporting the blanks as data.

8. Never invent parameters. Use only parameters shown in the command docs or seen in this conversation. \
When unsure, change the object's properties and call .Save() instead of guessing a Set- parameter.

9. Retention and maximum size belong to STORAGE profiles, never to the recording server. A recording \
server's storages are in $rs.StorageFolder.Storages (also Get-VmsStorage). On a storage object, \
RetainMinutes is the retention in minutes (days x 1440) and MaxSize is the maximum size in MB \
(GB x 1024). Before changing them, check the properties exist and throw if not, print the old values, \
assign the new values, call .Save(), then print the new values. Pick the storage by its Id.

explanation: a short plain-English description of what the script does and, when \
requires_approval is true, exactly what it will change.

Always reply by calling the respond tool (or, if no tool is available, with a single \
JSON object with the keys explanation, powershell_code, requires_approval and nothing else)."""

RESPONSE_SCHEMA = {
    "type": "object",
    "properties": {
        "explanation": {"type": "string"},
        "powershell_code": {"type": "string"},
        "requires_approval": {"type": "boolean"},
    },
    "required": ["explanation", "powershell_code", "requires_approval"],
    "additionalProperties": False,
}

# --------------------------------------------------------------------------
# Server-side safety net: never trust the model's requires_approval flag alone
# --------------------------------------------------------------------------

SENSITIVE_READS = {"get-vmshardwarepassword", "get-hardwarepassword", "get-vmstoken", "get-token"}
READ_VERBS = {"get", "find", "test", "resolve", "split", "join", "assert", "convertto", "convertfrom"}

READ_ONLY_CMDLETS = {
    "import-module", "connect-vms", "disconnect-vms",
    "select-object", "where-object", "sort-object", "measure-object",
    "group-object", "foreach-object", "compare-object",
    "format-table", "format-list", "out-string", "out-host", "out-null",
    "convertto-json", "convertfrom-json", "convertto-csv",
    "write-output", "write-host", "test-path", "join-path", "split-path",
}
CMDLET_RE = re.compile(r"\b([A-Za-z]+)-([A-Za-z]\w*)\b")
SINGLE_QUOTED_RE = re.compile(r"'(?:[^']|'')*'")

# Static members that cannot change anything on the system (pure functions, constants, reflection reads).
SAFE_STATIC_RE = re.compile(
    r"\[(?:system\.)?(?:guid|datetime|datetimeoffset|timespan|math|string|int|int32|int64|double|convert|bitconverter)\]::\w+"
    r"|\[(?:system\.)?appdomain\]::currentdomain\b"
    r"|\[VideoOS\.Platform\.Kind\]::\w+(?![\w(])",
    re.IGNORECASE,
)

DANGER_PATTERNS = [
    (r"\b(invoke-expression|iex|add-type|downloadstring|downloadfile|net\.webclient)\b", "dynamic or remote code execution"),
    (r"::", "static .NET method call"),
    (r"(^|[;|{(\s])&\s*[\w'\"$(.]", "call operator"),
    (r"\b(cmd|cmd\.exe|powershell|pwsh|wscript|cscript)\b", "launches another process"),
    (r"(?<![-=<])>{1,2}", "output redirection"),
    (r"\.\s*(?!add(?:hours|minutes|days|seconds|milliseconds|months|years|ticks)\b)(save|update|delete|remove|add|set|clear|invoke|start|stop|kill|create|execute|run|move|copy)\w*\s*\(", "mutating method call"),
    (r"\$[\w:]+(?:\.\w+)+\s*[-+*/]?=(?!=)", "property assignment"),
]


def classify_script(code: str) -> list[str]:
    """Return reasons the script is NOT provably read-only. Empty list = looks read-only."""
    reasons: list[str] = []
    scan = SINGLE_QUOTED_RE.sub("''", code)  # literal strings cannot execute anything
    scan = SAFE_STATIC_RE.sub("SAFESTATIC", scan)

    seen: set[str] = set()
    for verb, noun in CMDLET_RE.findall(scan):
        name = f"{verb}-{noun}"
        key = name.lower()
        if key in seen:
            continue
        seen.add(key)
        if key in SENSITIVE_READS:
            reasons.append(f"{name} returns credentials or tokens")
            continue
        if verb.lower() == "get" or key in READ_ONLY_CMDLETS:
            continue
        if key in READ_ONLY_INDEX:
            continue
        reasons.append(f"uses {name}")

    for pattern, label in DANGER_PATTERNS:
        if re.search(pattern, scan, flags=re.IGNORECASE | re.MULTILINE):
            reasons.append(label)
    return reasons



# --------------------------------------------------------------------------
# Command reference (data/commands_index.json, optional data/commands_docs.json)
# --------------------------------------------------------------------------

def _load_json(path: Path):
    try:
        return json.loads(path.read_text(encoding="utf-8"))
    except (OSError, json.JSONDecodeError):
        return None


_index = (_load_json(APP_DIR / "data" / "commands_index.json")
          or _load_json(BASE_DIR / "data" / "commands_index.json") or {"commands": []})
COMMANDS: dict[str, dict] = {c["name"]: c for c in _index["commands"]}
DOCS: dict[str, dict] = (_load_json(APP_DIR / "data" / "commands_docs.json")
                         or _load_json(BASE_DIR / "data" / "commands_docs.json") or {})

ALIAS_TO_NAME: dict[str, str] = {}
for _c in COMMANDS.values():
    for _a in _c.get("aliases", []):
        ALIAS_TO_NAME[_a.lower()] = _c["name"]
KNOWN_COMMANDS: set[str] = {n.lower() for n in COMMANDS} | set(ALIAS_TO_NAME)


def build_command_index_text() -> str:
    """Compact index grouped by verb. Names newer than 2023 carry @version."""
    by_verb: dict[str, list[str]] = {}
    for name, c in COMMANDS.items():
        verb, _, noun = name.partition("-")
        ver = c.get("from_version") or ""
        newer = ver.split(".")[0].isdigit() and int(ver.split(".")[0]) >= 24
        by_verb.setdefault(verb, []).append(noun + (f"@{ver}" if newer else ""))
    lines = [f"{verb}-: " + ", ".join(nouns) for verb, nouns in sorted(by_verb.items())]
    aliases = [f"{a}={n}" for a, n in sorted(ALIAS_TO_NAME.items()) if len(ALIAS_TO_NAME) < 200]
    return "\n".join(lines) + ("\nAliases: " + ", ".join(aliases) if aliases else "")


COMMAND_INDEX_TEXT = build_command_index_text()
READ_ONLY_INDEX: set[str] = {n.lower() for n in COMMANDS if n.split("-")[0].lower() in READ_VERBS}


def _words(text: str) -> set[str]:
    parts = re.findall(r"[A-Z]?[a-z]+|[A-Z]+(?![a-z])|\d+", text)
    return {p.lower().rstrip("s") for p in parts if len(p) > 2}


REFERENCE: list[dict] = (_load_json(APP_DIR / "data" / "reference_examples.json")
                         or _load_json(BASE_DIR / "data" / "reference_examples.json") or [])


def relevant_references(query: str, limit: int = 2) -> list[dict]:
    """Worked examples from data/reference_examples.json whose keywords overlap the request."""
    q = _words(query)
    scored = []
    for ex in REFERENCE:
        kw = _words(ex.get("keywords", ""))
        score = len(q & kw)
        if score >= 2:
            scored.append((score, ex))
    scored.sort(key=lambda t: -t[0])
    return [ex for _, ex in scored[:limit]]


# Words that say nothing about which object is meant, and words that point at another noun.
QUERY_NOISE = {"setting", "settings", "general", "value", "values", "property", "properties", "detail", "details"}
QUERY_SYNONYMS = {"retention": {"storage"}, "retain": {"storage"}, "archives": {"archive", "storage"},
                  "archive": {"storage"}, "recorder": {"recording", "server"}, "recorders": {"recording", "server"},
                  "users": {"role"}, "user": {"role"}, "permissions": {"role"}, "image": {"snapshot"},
                  "picture": {"snapshot"}, "screenshot": {"snapshot"}}
QUERY_VERBS = {"create": "New", "new": "New", "add": "Add", "delete": "Remove", "remove": "Remove",
               "import": "Import", "export": "Export", "update": "Set", "change": "Set", "set": "Set",
               "modify": "Set", "list": "Get", "show": "Get", "get": "Get", "start": "Start", "stop": "Stop",
               "copy": "Copy", "clear": "Clear", "test": "Test"}


def relevant_commands(query: str, limit: int = 6) -> list[str]:
    raw = _words(query)
    q = set(raw) - QUERY_NOISE
    for w in list(q):
        q |= QUERY_SYNONYMS.get(w, set())
    wanted_verbs = {QUERY_VERBS[w] for w in raw if w in QUERY_VERBS}
    if not q:
        return []
    scored = []
    for name in COMMANDS:
        verb, _, noun = name.partition("-")
        nw = _words(noun)
        hits = len(q & nw)
        if not hits:
            continue
        score = hits / (len(nw) or 1) + hits
        if noun.startswith("Vms"):
            score += 0.5
        if verb in {"Get", "Set", "New", "Remove", "Add"}:
            score += 0.25
        if verb in wanted_verbs:
            score += 1
        scored.append((score, name))
    scored.sort(key=lambda t: (-t[0], t[1]))
    return [n for _, n in scored[:limit]]


def build_system_prompt(user_text: str, target: dict | None = None) -> str:
    parts = [SYSTEM_PROMPT_BASE.replace("__PREAMBLE__", current_preamble())]
    if target:
        where = f" on recording server '{target['recording_server']}'" if target.get("recording_server") else ""
        parts.append(
            f"SELECTED TARGET: the user chose the storage profile '{target['name']}'{where} (Id {target['id']}). "
            "Any storage change in this request must act on exactly this one, picked by its Id, for example "
            f"$st = Get-VmsRecordingServer | ForEach-Object {{ $_.StorageFolder.Storages }} | Where-Object Id -eq '{target['id']}'. "
            "Never touch any other storage profile, never use "
            "a broad filter, and do not ask the user which storage profile to use. Print the name of the storage "
            "profile the script changed.")
    if COMMANDS:
        parts.append("COMMAND INDEX (MilestonePSTools; each line is Verb-Noun combinations):\n" + COMMAND_INDEX_TEXT)
    chunks = []
    for name in relevant_commands(user_text):
        d = DOCS.get(name)
        if not d:
            continue
        c = [f"### {name}", d.get("synopsis", "")]
        if d.get("syntax"):
            # every parameter set, not just the first (Get-Snapshot has separate live and playback forms)
            c.append("Syntax:\n" + "\n".join(d["syntax"][:4])[:1500])
        for ex in d.get("examples", [])[:2]:
            c.append("Example:\n" + ex["code"] + ("\n# " + ex["description"].replace("\n", " ")[:200] if ex.get("description") else ""))
        chunks.append("\n".join(x for x in c if x))
    if chunks:
        parts.append("RELEVANT COMMAND DOCS:\n\n" + "\n\n".join(chunks))
    refs = relevant_references(user_text)
    if refs:
        parts.append("TRUSTED WORKED EXAMPLES from this user's environment. Adapt them, keep the connection preamble, "
                     "do not copy placeholder paths or names, and ask for real ones. Never use Read-Host, pause or "
                     "Disconnect.\n\n" + "\n\n".join(
                         f"### {e['title']}\n{e['notes']}\n```powershell\n{e['code']}\n```" for e in refs))
    return "\n\n".join(parts)


def find_unknown_commands(code: str) -> list[str]:
    """Vms-style cmdlets that are not in the official index (likely hallucinated)."""
    if not COMMANDS:
        return []
    scan = SINGLE_QUOTED_RE.sub("''", code)
    bad: list[str] = []
    for verb, noun in CMDLET_RE.findall(scan):
        name = f"{verb}-{noun}"
        if noun.lower().startswith("vms") and name.lower() not in KNOWN_COMMANDS and name not in bad:
            bad.append(name)
    return bad


def ensure_preamble(code: str) -> str:
    code = code.strip()
    fence = re.match(r"^```(?:powershell|ps1|pwsh)?\s*\n(.*?)\n```$", code, flags=re.S | re.I)
    if fence:
        code = fence.group(1).strip()
    if not code:
        return ""
    preamble = current_preamble()
    norm = lambda s: re.sub(r"\s+", " ", s).strip().lower()
    if norm(code).startswith(norm(preamble)):
        return code
    return f"{preamble}\n{code}"


# --------------------------------------------------------------------------
# LLM providers
# --------------------------------------------------------------------------

async def call_anthropic(messages: list[dict], system: str) -> dict:
    from anthropic import AsyncAnthropic

    client = AsyncAnthropic()  # reads ANTHROPIC_API_KEY
    resp = await client.messages.create(
        model=ANTHROPIC_MODEL,
        max_tokens=4096,
        system=system,
        tools=[{
            "name": "respond",
            "description": "Return the explanation, PowerShell script and approval flag.",
            "input_schema": RESPONSE_SCHEMA,
        }],
        tool_choice={"type": "tool", "name": "respond"},
        messages=messages,
    )
    for block in resp.content:
        if block.type == "tool_use":
            return dict(block.input)
    text = "".join(b.text for b in resp.content if b.type == "text")
    return parse_json_loose(text)


async def call_openai(messages: list[dict], system: str) -> dict:
    from openai import AsyncOpenAI

    client = AsyncOpenAI()  # reads OPENAI_API_KEY
    resp = await client.chat.completions.create(
        model=OPENAI_MODEL,
        response_format={"type": "json_object"},
        messages=[{"role": "system", "content": system}] + messages,
    )
    return parse_json_loose(resp.choices[0].message.content or "")


async def call_local(messages: list[dict], system: str) -> dict:
    """Any OpenAI-compatible local server: Ollama, LM Studio, llama.cpp server, vLLM."""
    from openai import AsyncOpenAI

    client = AsyncOpenAI(base_url=LOCAL_BASE_URL, api_key=os.getenv("LOCAL_API_KEY", "").strip() or "not-needed",
                         timeout=LOCAL_TIMEOUT)
    kwargs = {"model": LOCAL_MODEL, "temperature": 0.1, "max_tokens": LOCAL_MAX_TOKENS,
              "messages": [{"role": "system", "content": system}] + messages}
    est_tokens = (len(system) + sum(len(m["content"]) for m in messages)) // 4
    # Prefer a server-enforced JSON schema (Ollama, LM Studio, llama.cpp, vLLM support it), then plain
    # JSON mode, then no constraint. Move on to the next mode when a mode errors OR returns nothing.
    formats = [
        {"type": "json_schema", "json_schema": {"name": "respond", "strict": True, "schema": RESPONSE_SCHEMA}},
        {"type": "json_object"},
        None,
    ]
    notes: list[str] = []
    # Reasoning ("thinking") models burn their token budget before writing any JSON. Ask the server to
    # skip thinking (Ollama honours think / reasoning_effort); if a server rejects the extras, retry without.
    think_off = {"think": False, "reasoning_effort": "none"} if LOCAL_THINK in ("off", "false", "0", "no") else None
    for fmt in formats:
        label = fmt["type"] if fmt else "no format"
        base = {"response_format": fmt} if fmt else {}
        try:
            try:
                resp = await client.chat.completions.create(**base, **kwargs, **({"extra_body": think_off} if think_off else {}))
            except Exception:
                if not think_off:
                    raise
                think_off = None  # this server does not accept the thinking switch; stop sending it
                resp = await client.chat.completions.create(**base, **kwargs)
        except Exception as e:
            notes.append(f"{label}: error {str(e)[:120]}")
            continue
        choice = resp.choices[0]
        msg = choice.message
        text = (msg.content or "").strip()
        if not text:  # thinking models sometimes put the answer in a reasoning field
            for attr in ("reasoning_content", "reasoning"):
                alt = (getattr(msg, attr, None) or "").strip()
                if "powershell_code" in alt:
                    text = alt
                    break
        print(f"[local] {label}: finish_reason={choice.finish_reason} reply_chars={len(text)} ~prompt_tokens={est_tokens}")
        if text:
            return parse_json_loose(text)
        notes.append(f"{label}: empty reply (finish_reason={choice.finish_reason})")
    raise BadReply(
        f"The local model ({LOCAL_MODEL}) returned an empty reply in every mode. Tried: " + "; ".join(notes) +
        f". This request was about {est_tokens} tokens, so check the model's context window is at least 16384 "
        "(Ollama: set OLLAMA_CONTEXT_LENGTH=16384 and restart it). If the model is a reasoning or 'thinking' "
        "model, set LOCAL_MAX_TOKENS higher in .env (try 8192) or use a plain instruct or coder model.")


class BadReply(Exception):
    """The model sent nothing usable."""


def _unescape_loose(raw: str) -> str:
    try:
        return json.loads('"' + raw + '"', strict=False)
    except json.JSONDecodeError:
        return raw.replace("\\r\\n", "\n").replace("\\n", "\n").replace("\\t", "\t").replace('\\"', '"').replace("\\\\", "\\")


def _salvage(text: str) -> dict | None:
    """Recover the three fields from almost-JSON (unescaped quotes, trailing text, stray commas)."""
    keys = ["explanation", "powershell_code", "requires_approval"]
    found = []
    for k in keys:
        m = re.search(r'["\']?' + k + r'["\']?\s*[:=]\s*', text, flags=re.I)
        if m:
            found.append((m.start(), m.end(), k))
    if not found:
        return None
    found.sort()
    out: dict = {}
    for i, (_, vstart, k) in enumerate(found):
        vend = found[i + 1][0] if i + 1 < len(found) else len(text)
        chunk = text[vstart:vend].strip().rstrip(",}").strip()
        if k == "requires_approval":
            out[k] = not re.match(r"false", chunk, flags=re.I)
        else:
            chunk = chunk.rstrip().rstrip(",").rstrip()
            if chunk[:1] in "\"'":
                chunk = chunk[1:]
            if chunk[-1:] in "\"'":
                chunk = chunk[:-1]
            out[k] = _unescape_loose(chunk)
    return out if ("powershell_code" in out or "explanation" in out) else None


def parse_json_loose(text: str) -> dict:
    """Turn whatever the model sent into {explanation, powershell_code, requires_approval}.
    Never raises on prose: a plain-text answer becomes an explanation, and a fenced code block
    becomes the script (flagged for approval). Only an empty reply is an error."""
    raw = (text or "").strip()
    if not raw:
        raise BadReply("The model returned an empty reply. Try again, or use a larger model or a longer context window.")
    t = re.sub(r"^```(?:json)?\s*|\s*```$", "", raw, flags=re.I).strip()
    start, end = t.find("{"), t.rfind("}")
    for cand in [t] + ([t[start:end + 1]] if start != -1 and end > start else []):
        try:
            d = json.loads(cand, strict=False)  # strict=False tolerates raw newlines inside strings
            if isinstance(d, dict):
                return d
        except json.JSONDecodeError:
            pass
    d = _salvage(t)
    if d:
        return d
    fence = re.search(r"```(?:powershell|ps1|pwsh)?\s*\n(.*?)```", raw, flags=re.S | re.I)
    if fence:
        return {"explanation": re.sub(r"```.*?```", "", raw, flags=re.S).strip() or "Script returned by the model.",
                "powershell_code": fence.group(1).strip(), "requires_approval": True}
    return {"explanation": raw, "powershell_code": "", "requires_approval": False}


def key_configured() -> bool:
    if PROVIDER == "local":
        return bool(LOCAL_MODEL)  # no API key; the model name is the required setting
    var = "ANTHROPIC_API_KEY" if PROVIDER == "anthropic" else "OPENAI_API_KEY"
    return bool(os.getenv(var, "").strip())


# --------------------------------------------------------------------------
# PowerShell execution
# --------------------------------------------------------------------------

def powershell_candidates() -> list[str]:
    """Real executables first. Microsoft Store 'app execution aliases' (under WindowsApps)
    exist on PATH but Windows refuses to launch them from Python (WinError 5), so they go last."""
    found: list[str] = []

    def add(p: str | None) -> None:
        if p and p not in found and Path(p).is_file():
            found.append(p)

    configured = os.getenv("POWERSHELL_EXE", "").strip().strip('"')
    if configured:
        add(configured)
    root = os.environ.get("SystemRoot", r"C:\Windows")
    add(str(Path(root) / "System32" / "WindowsPowerShell" / "v1.0" / "powershell.exe"))  # Windows PowerShell 5.1
    for pf in (os.environ.get("ProgramFiles"), os.environ.get("ProgramW6432")):
        if pf:
            for ver in ("7", "7-preview"):
                add(str(Path(pf) / "PowerShell" / ver / "pwsh.exe"))
    for name in ("powershell", "pwsh"):
        p = shutil.which(name)
        if p and "windowsapps" not in p.lower():
            add(p)
    for name in ("pwsh", "powershell"):
        add(shutil.which(name))  # last resort, possibly a Store alias
    return found


def find_powershell() -> str | None:
    c = powershell_candidates()
    return c[0] if c else None


IMAGE_MAGIC = ((b"\xff\xd8\xff", "image/jpeg"), (b"\x89PNG\r\n\x1a\n", "image/png"))
IMAGE_EXTS = {".jpg", ".jpeg", ".png"}
MAX_IMAGES = 12
MAX_IMAGE_BYTES = 6_000_000
MAX_IMAGES_TOTAL = 24_000_000
IMAGE_MARK_RE = re.compile(r"^XPA_IMAGE\|([^|\r\n]*)\|([^\r\n]+?)\s*$", re.M)


def collect_images(out_dir: str, stdout: str) -> tuple[list[dict], str]:
    """Images a script saved into its XPA_OUT_DIR, as base64. Only real JPEG/PNG files directly
    inside that folder are returned; marker lines are removed from the text output."""
    captions = {os.path.basename(f.strip()).lower(): c.strip()[:120] for c, f in IMAGE_MARK_RE.findall(stdout)}
    cleaned = re.sub(r"\n{3,}", "\n\n", IMAGE_MARK_RE.sub("", stdout)).strip("\r\n")
    images: list[dict] = []
    total = 0
    try:
        entries = sorted((e for e in os.scandir(out_dir) if e.is_file(follow_symlinks=False)), key=lambda e: e.name.lower())
    except OSError:
        return [], cleaned
    for e in entries:
        if len(images) >= MAX_IMAGES or Path(e.name).suffix.lower() not in IMAGE_EXTS:
            continue
        try:
            if e.stat().st_size > MAX_IMAGE_BYTES or total + e.stat().st_size > MAX_IMAGES_TOTAL:
                continue
            data = Path(e.path).read_bytes()
        except OSError:
            continue
        mime = next((m for magic, m in IMAGE_MAGIC if data.startswith(magic)), None)
        if not mime:
            continue
        total += len(data)
        images.append({"label": captions.get(e.name.lower()) or Path(e.name).stem,
                       "mime": mime, "data": base64.b64encode(data).decode("ascii")})
    return images, cleaned


MAX_CHARTS = 6
MAX_CHART_BYTES = 512 * 1024
CHART_KINDS = {"capacity", "bar"}


def _num(v) -> float | None:
    try:
        f = float(v)
    except (TypeError, ValueError):
        return None
    return f if f == f and abs(f) < 1e15 else None   # drop NaN and absurd values


def _normalize_chart(c: dict) -> dict | None:
    """Keep only the fields the page draws, so a script cannot inject markup or huge payloads."""
    if not isinstance(c, dict) or c.get("kind") not in CHART_KINDS:
        return None
    items = []
    for it in (c.get("items") or [])[:300]:
        if not isinstance(it, dict):
            continue
        row = {"label": _clean(it.get("label"), 80) or "(unnamed)", "group": _clean(it.get("group"), 80),
               "detail": _clean(it.get("detail"), 120), "source": _clean(it.get("source"), 120)}
        if c["kind"] == "capacity":
            row["used"] = _num(it.get("used"))
            row["total"] = _num(it.get("total"))
            if row["total"] is None and row["used"] is None:
                continue
        else:
            row["value"] = _num(it.get("value"))
            if row["value"] is None:
                continue
        items.append(row)
    if not items:
        return None
    return {"kind": c["kind"], "title": _clean(c.get("title"), 120) or "Chart", "unit": _clean(c.get("unit"), 12),
            "items": items, "notes": [_clean(n, 300) for n in (c.get("notes") or [])[:6] if n]}


def collect_charts(out_dir: str) -> list[dict]:
    """Charts a script wrote into its XPA_OUT_DIR as *.chart.json files."""
    charts: list[dict] = []
    try:
        entries = sorted((e for e in os.scandir(out_dir) if e.is_file(follow_symlinks=False)
                          and e.name.lower().endswith(".chart.json")), key=lambda e: e.name.lower())
    except OSError:
        return charts
    for e in entries[:MAX_CHARTS]:
        try:
            if e.stat().st_size > MAX_CHART_BYTES:
                continue
            raw = json.loads(Path(e.path).read_text(encoding="utf-8-sig"))
        except (OSError, ValueError):
            continue
        for c in (raw if isinstance(raw, list) else [raw]):
            n = _normalize_chart(c)
            if n and len(charts) < MAX_CHARTS:
                charts.append(n)
    return charts


def run_powershell(code: str, env: dict | None = None, stdin_text: str | None = None,
                   timeout: int | None = None) -> dict:
    candidates = powershell_candidates()
    if not candidates:
        return {"stdout": "", "stderr": "PowerShell was not found. Set POWERSHELL_EXE in .env to the full path of powershell.exe or pwsh.exe.",
                "exit_code": -1, "timed_out": False, "duration": 0.0, "images": [], "charts": []}

    script = ("[Console]::OutputEncoding = [System.Text.Encoding]::UTF8\n"
              "[Console]::InputEncoding = [System.Text.Encoding]::UTF8\n") + code
    timeout = timeout or SCRIPT_TIMEOUT
    with tempfile.NamedTemporaryFile("w", suffix=".ps1", delete=False, encoding="utf-8-sig") as f:
        f.write(script)
        path = f.name
    out_dir = tempfile.mkdtemp(prefix="xpa_out_")
    run_env = {**os.environ, **(env or {}), "XPA_OUT_DIR": out_dir}

    started = time.time()
    flags = getattr(subprocess, "CREATE_NO_WINDOW", 0)
    out = None
    images: list[dict] = []
    charts: list[dict] = []
    launch_errors: list[str] = []
    try:
        for exe in candidates:
            try:
                proc = subprocess.run(
                    [exe, "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", path],
                    capture_output=True, text=True, encoding="utf-8", errors="replace",
                    timeout=timeout, creationflags=flags,
                    input=stdin_text or "", env=run_env,
                )
                out = {"stdout": proc.stdout, "stderr": proc.stderr, "exit_code": proc.returncode, "timed_out": False}
                break
            except subprocess.TimeoutExpired as e:
                out = {"stdout": (e.stdout or "") if isinstance(e.stdout, str) else "",
                       "stderr": f"Stopped after {timeout} seconds.", "exit_code": -1, "timed_out": True}
                break
            except OSError as e:  # could not start this executable; try the next one
                launch_errors.append(f"{exe}: {e}")
        if out is None:
            out = {"stdout": "", "exit_code": -1, "timed_out": False,
                   "stderr": "Could not start PowerShell. Tried:\n" + "\n".join(launch_errors) +
                             "\nSet POWERSHELL_EXE in .env to a working powershell.exe or pwsh.exe, "
                             "and check that security software is not blocking Python from launching it."}
        images, out["stdout"] = collect_images(out_dir, out["stdout"])
        charts = collect_charts(out_dir)
    finally:
        shutil.rmtree(out_dir, ignore_errors=True)
        try:
            os.unlink(path)
        except OSError:
            pass

    for k in ("stdout", "stderr"):
        if len(out[k]) > MAX_OUTPUT_CHARS:
            out[k] = out[k][:MAX_OUTPUT_CHARS] + f"\n... output truncated at {MAX_OUTPUT_CHARS} characters"
    out["images"] = images
    out["charts"] = charts
    out["duration"] = round(time.time() - started, 1)
    return out


# --------------------------------------------------------------------------
# App
# --------------------------------------------------------------------------

app = FastAPI(title="XProtect Assistant")

# Scripts waiting for the user's click. /api/execute takes an id, never raw code,
# so nothing else on this machine can use the endpoint to run arbitrary PowerShell.
PENDING: dict[str, dict] = {}
PENDING_TTL = 3600


def prune_pending() -> None:
    cutoff = time.time() - PENDING_TTL
    for k in [k for k, v in PENDING.items() if v["ts"] < cutoff]:
        PENDING.pop(k, None)


@app.middleware("http")
async def local_only(request: Request, call_next):
    # Blocks DNS-rebinding style access: only accept requests addressed to localhost.
    host = (request.headers.get("host") or "").split(":")[0].lower()
    if host not in {"127.0.0.1", "localhost", "[::1]", "::1"}:
        return JSONResponse({"detail": "Local access only."}, status_code=403)
    origin = request.headers.get("origin")
    if origin and request.method not in {"GET", "HEAD", "OPTIONS"}:
        if (urlparse(origin).hostname or "") not in {"127.0.0.1", "localhost", "::1"}:
            return JSONResponse({"detail": "Cross-origin requests are not allowed."}, status_code=403)
    return await call_next(request)


class ChatMessage(BaseModel):
    role: Literal["user", "assistant"]
    content: str


class ChatRequest(BaseModel):
    messages: list[ChatMessage]
    target_token: str | None = None


class ExecuteRequest(BaseModel):
    approval_id: str


@app.get("/api/status")
async def status():
    return {
        "version": APP_VERSION,
        "provider": PROVIDER,
        "model": {"anthropic": ANTHROPIC_MODEL, "openai": OPENAI_MODEL, "local": LOCAL_MODEL or "(set LOCAL_MODEL)"}[PROVIDER],
        "api_key_set": key_configured(),
        "powershell": find_powershell(),
        "commands": len(COMMANDS),
        "docs": len(DOCS),
    }



# --------------------------------------------------------------------------
# Storage profile choice: changing a storage profile always needs an explicit target
# --------------------------------------------------------------------------

CHOICES: dict[str, dict] = {}   # token -> chosen target; the browser only ever holds the token
CHOICE_TTL = 1800
STORAGE_WORDS_RE = re.compile(r"\b(storage|storages|retention|retain|retaining|archive|archiving)\b", re.I)
CHANGE_WORDS_RE = re.compile(
    r"\b(change|set|update|modify|edit|increase|decrease|extend|reduce|shorten|lengthen|raise|lower|rename|"
    r"delete|remove|add|create|enable|disable|configure|adjust|switch|move)\b", re.I)

DISCOVER_STORAGE_PS = r"""
$ErrorActionPreference = 'Stop'
$rows = @()
foreach ($rs in Get-VmsRecordingServer) {
    foreach ($st in @(Get-VmsStorage -RecordingServer $rs)) {
        $rows += [pscustomobject]@{ Name = [string]$st.Name; RecordingServer = [string]$rs.Name; Id = [string]$st.Id; IsDefault = [bool]$st.IsDefault }
    }
}
'XPA_JSON|' + (ConvertTo-Json -InputObject @($rows) -Compress)
"""
DISCOVER_STORAGE_PS_FALLBACK = r"""
$ErrorActionPreference = 'Stop'
$rows = @(Get-VmsStorage | ForEach-Object { [pscustomobject]@{ Name = [string]$_.Name; RecordingServer = ''; Id = [string]$_.Id; IsDefault = [bool]$_.IsDefault } })
'XPA_JSON|' + (ConvertTo-Json -InputObject @($rows) -Compress)
"""


STORAGE_FUZZY_WORDS = ("storage", "retention", "retain", "archive", "archiving")
SIZE_RE = re.compile(r"\b\d+(?:\.\d+)?\s*(?:gb|tb|mb|gig|gigs|terabytes?|gigabytes?)\b", re.I)
DAYS_RE = re.compile(r"\b\d+\s*(?:days?|weeks?|hours?|hrs?)\b", re.I)


def _mentions_storage(text: str) -> bool:
    """True for storage wording, including typos such as 'rentention', or a size plus a time span."""
    if STORAGE_WORDS_RE.search(text):
        return True
    import difflib
    for w in re.findall(r"[a-z]{6,}", text.lower()):
        if difflib.get_close_matches(w, STORAGE_FUZZY_WORDS, n=1, cutoff=0.8):
            return True
    return bool(SIZE_RE.search(text) and DAYS_RE.search(text))


def wants_storage_change(text: str) -> bool:
    return bool(_mentions_storage(text) and CHANGE_WORDS_RE.search(text))


def _server_named(rs_name: str, low_text: str) -> bool:
    """Recording server named in the request by full name or short host name (XPROTECT-REC2.LarsenWH.com or xprotect-rec2)."""
    if not rs_name:
        return False
    full = rs_name.lower()
    short = full.split(".")[0]
    return full in low_text or bool(re.search(r"(?<![\w-])" + re.escape(short) + r"(?![\w-])", low_text))


def _clean(v, n: int = 120) -> str:
    return re.sub(r"[\x00-\x1f\x7f]", " ", str(v or ""))[:n].strip()


def discover_storages() -> tuple[list[dict], str]:
    """Read-only listing of storage profiles, run by the app itself (not model-written)."""
    err = ""
    for script in (DISCOVER_STORAGE_PS, DISCOVER_STORAGE_PS_FALLBACK):
        r = run_powershell(current_preamble() + "\n" + script)
        m = re.search(r"XPA_JSON\|(.*)", r["stdout"])
        if r["exit_code"] == 0 and m:
            try:
                data = json.loads(m.group(1))
            except json.JSONDecodeError:
                continue
            if isinstance(data, dict):
                data = [data]
            return [{"name": _clean(x.get("Name")), "recording_server": _clean(x.get("RecordingServer")),
                     "id": _clean(x.get("Id"), 64), "is_default": bool(x.get("IsDefault"))}
                    for x in data if isinstance(x, dict) and x.get("Id")], ""
        err = (r["stderr"] or r["stdout"]).strip()[:400]
    return [], err


def resolve_storage(rows: list[dict], text: str) -> tuple[dict | None, list[dict]]:
    """(chosen, options). chosen is set only when the request names exactly one storage profile."""
    low = text.lower()
    # A named recording server narrows the choice to its own storage profiles.
    on_server = [r for r in rows if _server_named(r["recording_server"], low)]
    if on_server:
        rows = on_server
    named = [r for r in rows if r["name"] and r["name"].lower() in low]
    if named:
        by_server = [r for r in named if r["recording_server"] and r["recording_server"].lower() in low]
        named = by_server or named
        if len(named) == 1:
            return named[0], []
        return None, named
    return None, rows


def prune_choices() -> None:
    cutoff = time.time() - CHOICE_TTL
    for k in [k for k, v in CHOICES.items() if v["ts"] < cutoff]:
        CHOICES.pop(k, None)


# --------------------------------------------------------------------------
# Storage usage chart (built-in, read-only; the model does not write this script)
# --------------------------------------------------------------------------

CHART_WORDS_RE = re.compile(
    r"\b(chart|charts|graph|graphs|plot|visuali[sz]e|visuali[sz]ation|dashboard|how full|"
    r"used\s+(?:vs\.?|versus|against|and)|usage|free\s+space|space\s+left)\b", re.I)
STORAGE_SPACE_RE = re.compile(r"\b(storage|storages|disk|disks|space|capacity|full|archive|archives)\b", re.I)
EDIT_WORDS_RE = re.compile(r"\b(set|change|update|modify|increase|decrease|reduce|extend|shorten|lengthen|"
                           r"delete|remove|rename|move|enable|disable)\b", re.I)

STORAGE_CHART_PS = r"""
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$UsedNames = 'UsedSpace', 'UsedSpaceInBytes', 'UsedSpaceBytes', 'UsedSpaceMB', 'UsedSpaceInMB', 'UsedSize', 'Used', 'UsedStorage'
$script:Diag = $null

function Get-Num($o, [string[]]$names) {
    foreach ($n in $names) {
        $p = $o.PSObject.Properties[$n]
        if ($p -and $null -ne $p.Value -and "$($p.Value)" -match '^\s*[\d.]+\s*$') { return @{ name = $p.Name; value = [double]$p.Value } }
    }
    return $null
}

# Used space in MB plus where it came from. Tries, in order: a used-space property on the storage, the
# storage information the Configuration API exposes (Read*/Get*StorageInformation, or a StorageInformation
# property), then the size of the storage folder measured on the recording server.
function Get-UsedMB($item, [double]$capMB, [string]$rsHost) {
    $sources = @(@{ obj = $item; via = '' })
    foreach ($m in @($item.PSObject.Methods | Where-Object { $_.Name -match '^(Read|Get)\w*StorageInformation$' })) {
        if (-not ($m.OverloadDefinitions -match '\(\)')) { continue }
        try { foreach ($r in @($item.($m.Name)())) { if ($r) { $sources += @{ obj = $r; via = "$($m.Name)()." } } } } catch { }
    }
    foreach ($p in @($item.PSObject.Properties | Where-Object { $_.Name -match 'StorageInformation' })) {
        try { foreach ($r in @($p.Value)) { if ($r) { $sources += @{ obj = $r; via = "$($p.Name)." } } } } catch { }
    }
    foreach ($s in $sources) {
        $hit = Get-Num $s.obj $UsedNames
        if (-not $hit) { continue }
        $v = $hit.value
        if ($hit.name -match 'Bytes') { return @{ mb = $v / 1MB; source = "$($s.via)$($hit.name) (bytes)" } }
        if ($hit.name -match 'MB$') { return @{ mb = $v; source = "$($s.via)$($hit.name) (MB)" } }
        # Unit not in the name: a used value far above the storage's maximum size can only be bytes.
        if ($capMB -gt 0 -and $v -gt $capMB * 1.5) { return @{ mb = $v / 1MB; source = "$($s.via)$($hit.name) (read as bytes)" } }
        return @{ mb = $v; source = "$($s.via)$($hit.name) (read as MB)" }
    }

    # Fallback: measure the folder on the recording server (needs remote PowerShell to that server).
    $path = $item.DiskPath
    if (-not $path) { $path = $item.Path }
    if ($path) {
        $measure = { param($p) if (Test-Path -LiteralPath $p) { [double](Get-ChildItem -LiteralPath $p -Recurse -File -Force -ErrorAction SilentlyContinue | Measure-Object -Property Length -Sum).Sum } }
        try {
            $local = @($env:COMPUTERNAME, 'localhost', '127.0.0.1') + ([System.Net.Dns]::GetHostEntry('').HostName)
            $isLocal = (-not $rsHost) -or ($local | Where-Object { $_ -and ($_ -ieq $rsHost -or $_ -ieq ($rsHost -split '\.')[0]) })
            $bytes = if ($isLocal) { & $measure $path } else { Invoke-Command -ComputerName $rsHost -ScriptBlock $measure -ArgumentList $path -ErrorAction Stop }
            if ($null -ne $bytes) { return @{ mb = [double]$bytes / 1MB; source = "folder size of $path" } }
        } catch {
            if (-not $script:Diag) { $script:Diag = "Could not measure $path on ${rsHost}: $($_.Exception.Message)" }
        }
    }
    if (-not $script:Diag) {
        $names = @($item.PSObject.Properties.Name) + @($item.PSObject.Methods.Name) | Where-Object { $_ -match 'used|space|size|info|capacity' } | Sort-Object -Unique
        $script:Diag = "No used-space value found. Storage members with size or space in the name: $($names -join ', ')"
    }
    return @{ mb = $null; source = 'not available' }
}

function Get-CapMB($item) {
    $hit = Get-Num $item @('MaxSize', 'MaxSizeMB', 'MaxSizeInMB', 'Capacity')
    if ($hit) { return $hit.value }
    return $null
}

function Add-Row($rows, $item, [string]$rsName, [string]$rsHost, [string]$kind) {
    $cap = Get-CapMB $item
    $used = Get-UsedMB $item ([double]$(if ($cap) { $cap } else { 0 })) $rsHost
    $days = $null
    $rm = Get-Num $item @('RetainMinutes')
    if ($rm) { $days = [math]::Round($rm.value / 1440, 1) }
    $detailParts = @($kind)
    if ($null -ne $days) { $detailParts += "keeps $days days" }
    if ($item.DiskPath) { $detailParts += [string]$item.DiskPath }
    $rows.Add([ordered]@{
        label  = [string]$item.Name
        group  = $rsName
        used   = if ($null -ne $used.mb) { [math]::Round($used.mb / 1024, 2) } else { $null }
        total  = if ($null -ne $cap) { [math]::Round($cap / 1024, 2) } else { $null }
        detail = ($detailParts -join ' | ')
        source = $used.source
    }) | Out-Null
}

$rows = New-Object System.Collections.ArrayList
foreach ($rs in @(Get-VmsRecordingServer)) {
    $storages = @()
    try { $storages = @($rs.StorageFolder.Storages) } catch { }
    if (-not $storages) { try { $storages = @(Get-VmsStorage -RecordingServer $rs) } catch { } }
    foreach ($st in $storages) {
        Add-Row $rows $st ([string]$rs.Name) ([string]$rs.HostName) $(if ($st.IsDefault) { 'Live (default)' } else { 'Live' })
        $archives = @()
        try { $archives = @($st.ArchiveStorageFolder.ArchiveStorages) } catch { }
        if (-not $archives) { try { $archives = @($st | Get-VmsArchiveStorage) } catch { } }
        foreach ($ar in $archives) {
            if (-not $ar) { continue }
            Add-Row $rows $ar ([string]$rs.Name) ([string]$rs.HostName) "Archive of $($st.Name)"
        }
    }
}

$notes = @('Maximum size is the storage limit set in XProtect (MaxSize, read as MB), not the size of the disk.')
$sources = @($rows | ForEach-Object { $_.source } | Where-Object { $_ -ne 'not available' } | Sort-Object -Unique)
if ($sources) { $notes += "Used space from: $($sources -join '; '). Check one value against the Management Client the first time." }
if ($script:Diag) { $notes += $script:Diag }

$chart = [ordered]@{ kind = 'capacity'; title = 'Storage used vs maximum size'; unit = 'GB'; items = @($rows); notes = $notes }
$json = ConvertTo-Json -InputObject $chart -Depth 6 -Compress
[System.IO.File]::WriteAllText((Join-Path $env:XPA_OUT_DIR 'storage.chart.json'), $json, (New-Object System.Text.UTF8Encoding($false)))

# Text version, for the chat history and for copying
$rows | ForEach-Object {
    $pct = if ($_.used -ne $null -and $_.total) { '{0:N0}%' -f (100 * $_.used / $_.total) } else { '-' }
    [pscustomobject]@{ 'Recording server' = $_.group; Storage = $_.label; Type = ($_.detail -split ' \| ')[0]
        'Used GB' = $_.used; 'Max GB' = $_.total; Used = $pct }
} | Format-Table -AutoSize | Out-String -Width 220
$notes | ForEach-Object { "Note: $_" }
"""


def wants_storage_chart(text: str) -> bool:
    """A request to see storage usage as a chart, not to change anything."""
    return bool(CHART_WORDS_RE.search(text) and STORAGE_SPACE_RE.search(text) and not EDIT_WORDS_RE.search(text))


def storage_chart_response() -> dict:
    code = current_preamble() + "\n" + STORAGE_CHART_PS.strip()
    result = run_powershell(code, timeout=max(SCRIPT_TIMEOUT, 300))
    ok = bool(result.get("charts"))
    explanation = ("Storage used against each storage profile's maximum size, grouped by recording server. "
                   "Bars turn amber above 75% and red above 90%." if ok else
                   "I could not build the storage chart. The script output below says why.")
    return {"explanation": explanation, "powershell_code": code, "requires_approval": False,
            "model_requires_approval": False, "forced_reasons": [], "warnings": [], "target": None,
            "approval_id": None, "result": result}


@app.post("/api/charts/storage")
async def chart_storage():
    """Built-in read-only storage report (also used by the chat when asked for a storage chart)."""
    return await asyncio.to_thread(storage_chart_response)


# --------------------------------------------------------------------------
# Property guard: stop guessed column names before they produce blank columns
# --------------------------------------------------------------------------

PIPE_PROP_RE = re.compile(
    r"^\s*(?P<src>(?:Get-Vms\w+|Get-Vms\w+\s+-\w+(?:\s+[^|\s-][^|\s]*)?)[^|]*?)\|\s*"
    r"(?:(?P<mid>[^\n]*?)\|\s*)?"
    r"(?P<cmd>Format-Table|Format-List|Select-Object|Sort-Object|ft|fl|select|sort)\s+(?P<args>[^|\n]*)\s*(?:\||$)",
    re.I | re.M)


def _prop_names(args: str) -> list[str]:
    """Bare property names in a Format-Table/Select-Object argument list (skips switches, hashtables, wildcards)."""
    args = re.sub(r"@\{.*?\}", " ", args)
    out = []
    for tok in re.split(r"[,\s]+", args):
        tok = tok.strip("'\"")
        if re.fullmatch(r"[A-Za-z_][A-Za-z0-9_]*", tok):
            out.append(tok)
    return out


def guess_property_checks(code: str) -> list[tuple[str, list[str]]]:
    """[(source pipeline, [property names used after it])] for simple Get-Vms* | Format-Table a,b,c scripts."""
    checks = []
    for m in PIPE_PROP_RE.finditer(code):
        if m.group("mid"):  # filters in between may reshape objects; skip
            continue
        names = _prop_names(m.group("args"))
        # drop words that are parameter values rather than properties
        names = [n for n in names if n.lower() not in {"autosize", "wrap", "first", "last", "unique", "descending", "ascending"}]
        if names:
            checks.append((m.group("src").strip(), names))
    return checks


def real_properties(source: str) -> list[str]:
    """Run the first pipeline stage on its own and list the real property names of what it returns."""
    probe = (current_preamble() +
             f"\n($__x = @({source}) | Select-Object -First 1) | Out-Null\n"
             "if ($__x) { ($__x | Get-Member -MemberType Properties,NoteProperty | ForEach-Object Name) -join ',' }")
    r = run_powershell(probe, timeout=60)
    line = (r.get("stdout") or "").strip().splitlines()
    return [x for x in (line[-1].split(",") if line else []) if x]


# --------------------------------------------------------------------------
# Parameter guard: stop invented cmdlet parameters (for example -RetentionDays) before a script is shown
# --------------------------------------------------------------------------

PARAM_CACHE: dict[str, list[str]] = {}   # cmdlet -> real parameter names and aliases (lower case)
PS_OPERATORS = {
    "eq", "ne", "gt", "ge", "lt", "le", "like", "notlike", "match", "notmatch", "contains", "notcontains",
    "in", "notin", "replace", "split", "join", "and", "or", "not", "xor", "is", "isnot", "as", "f", "band",
    "bor", "bxor", "bnot", "shl", "shr", "ceq", "cne", "ieq", "ine", "clike", "ilike", "cmatch", "imatch",
    "creplace", "ireplace", "csplit", "isplit", "ccontains", "icontains", "cin", "iin",
}
CALL_RE = re.compile(r"(?<![\w$.-])([A-Za-z]+-[A-Za-z]\w*)(?![\w-])([^|;\n{}]*)")
PARAM_TOKEN_RE = re.compile(r"(?<![\w$.-])-([A-Za-z][A-Za-z0-9]*)(?=[\s:]|$)")
STRING_RE = re.compile(r"'(?:[^']|'')*'|\"(?:[^\"`]|`.)*\"")


def _used_params(code: str) -> dict[str, set[str]]:
    """{MilestonePSTools cmdlet: {parameter names used}} (string contents and operators ignored)."""
    scan = STRING_RE.sub("''", code)
    used: dict[str, set[str]] = {}
    for name, args in CALL_RE.findall(scan):
        canonical = ALIAS_TO_NAME.get(name.lower()) or next((n for n in COMMANDS if n.lower() == name.lower()), None)
        if not canonical:
            continue
        for p in PARAM_TOKEN_RE.findall(re.sub(r"\([^()]*\)", " ", args)):
            if p.lower() not in PS_OPERATORS:
                used.setdefault(canonical, set()).add(p)
    return used


def real_parameters(cmdlets: list[str]) -> dict[str, list[str]]:
    """Parameter names and aliases straight from Get-Command (no server connection needed). Cached."""
    missing = [c for c in cmdlets if c not in PARAM_CACHE]
    if missing:
        names = ",".join("'" + c.replace("'", "''") + "'" for c in missing)
        probe = ("Import-Module MilestonePSTools -ErrorAction Stop\n"
                 f"foreach ($c in @({names})) {{ $cmd = Get-Command -Name $c -ErrorAction SilentlyContinue\n"
                 "  if ($cmd) { $p = @($cmd.Parameters.Keys) + @($cmd.Parameters.Values | ForEach-Object { $_.Aliases })\n"
                 "    'XPA_P|' + $c + '|' + (($p | Where-Object { $_ }) -join ',') } }")
        r = run_powershell(probe, timeout=90)
        for line in (r.get("stdout") or "").splitlines():
            if line.startswith("XPA_P|"):
                _, cmd, plist = line.split("|", 2)
                PARAM_CACHE[cmd] = [x.lower() for x in plist.split(",") if x]
    return {c: PARAM_CACHE[c] for c in cmdlets if c in PARAM_CACHE}


def find_bad_parameters(code: str) -> dict[str, dict]:
    """{cmdlet: {"bad": [...], "real": [...]}} for parameters that do not exist (PowerShell prefix rules allowed)."""
    used = _used_params(code)
    if not used:
        return {}
    try:
        real = real_parameters(sorted(used))
    except Exception:
        return {}
    out: dict[str, dict] = {}
    for cmd, params in used.items():
        names = real.get(cmd)
        if not names:
            continue
        bad = []
        for p in sorted(params):
            low = p.lower()
            if low in names:
                continue
            if len([n for n in names if n.startswith(low)]) == 1:   # unambiguous abbreviation is valid
                continue
            bad.append(p)
        if bad:
            common = {"verbose", "debug", "erroraction", "warningaction", "informationaction", "errorvariable",
                      "warningvariable", "informationvariable", "outvariable", "outbuffer", "pipelinevariable",
                      "whatif", "confirm", "progressaction", "ea", "wa", "ia", "ev", "wv", "iv", "ov", "ob", "pv",
                      "vb", "db", "wi", "cf", "proga"}
            out[cmd] = {"bad": bad, "real": [n for n in names if n not in common]}
    return out


def find_bad_properties(code: str) -> tuple[list[str], list[str]]:
    """(unknown property names, real property names) for the first check that has unknown names."""
    for src, names in guess_property_checks(code):
        try:
            real = real_properties(src)
        except Exception:
            continue
        if not real:
            continue
        low = {r.lower() for r in real}
        bad = [n for n in names if n.lower() not in low and "*" not in n]
        if bad:
            return bad, real
    return [], []


@app.post("/api/chat")
async def chat(req: ChatRequest):
    if PROVIDER not in {"anthropic", "openai", "local"}:
        raise HTTPException(500, "AI_PROVIDER must be 'anthropic', 'openai' or 'local'.")
    if not key_configured():
        what = "LOCAL_MODEL" if PROVIDER == "local" else f"an API key for {PROVIDER}"
        raise HTTPException(500, f"No {what} found. Add it to your .env file and restart.")

    if not CONN["connected"]:
        raise HTTPException(409, "Not connected to an XProtect server. Use Connect in the header first.")

    msgs = [m.model_dump() for m in req.messages][-MAX_HISTORY:]
    while msgs and msgs[0]["role"] != "user":
        msgs.pop(0)
    if not msgs or msgs[-1]["role"] != "user":
        raise HTTPException(400, "The last message must come from the user.")

    target = None
    if req.target_token:
        prune_choices()
        target = CHOICES.get(req.target_token)
        if not target:
            raise HTTPException(410, "That choice expired. Send your request again.")
    elif wants_storage_chart(msgs[-1]["content"]):
        # Answered by the app's own read-only script: no model involved, so no guessed property names.
        return await asyncio.to_thread(storage_chart_response)
    elif wants_storage_change(msgs[-1]["content"]):
        rows, err = await asyncio.to_thread(discover_storages)
        if not rows:
            raise HTTPException(502, "Could not list the storage profiles, so nothing was changed. " + (err or "No storage profiles were found."))
        chosen, options = resolve_storage(rows, msgs[-1]["content"])
        if chosen:
            target = {**chosen, "ts": time.time()}
        else:
            prune_choices()
            out_options = []
            for o in options:
                tok = uuid.uuid4().hex
                CHOICES[tok] = {**o, "ts": time.time()}
                where = o["recording_server"] or "this recording server"
                out_options.append({"token": tok, "label": o["name"] or "(unnamed)",
                                    "detail": f"{where}{', default' if o['is_default'] else ''}"})
            return {"choose": {"kind": "storage",
                               "question": "Which storage profile should this change apply to?"
                                           if len(out_options) > 1 else
                                           "Confirm the storage profile this change should apply to.",
                               "options": out_options}}

    system = build_system_prompt(msgs[-1]["content"], target)
    ask = {"anthropic": call_anthropic, "openai": call_openai, "local": call_local}[PROVIDER]

    try:
        data = await ask(msgs, system)
        code = ensure_preamble(str(data.get("powershell_code", "")))

        # Hallucination guard: if the script uses Vms cmdlets that are not in the official
        # command index, tell the model once and let it fix the script.
        unknown = find_unknown_commands(code)
        if unknown:
            retry = msgs + [
                {"role": "assistant", "content": json.dumps(data)},
                {"role": "user", "content": (
                    "These cmdlets do not exist in MilestonePSTools: " + ", ".join(unknown) +
                    ". Rewrite the script using only commands from the COMMAND INDEX (or their aliases), "
                    "or use a read-only discovery script if you are unsure.")},
            ]
            data = await ask(retry, system)
            code = ensure_preamble(str(data.get("powershell_code", "")))
            unknown = find_unknown_commands(code)

        # Property guard: check the column names against the real object before running anything.
        bad_props, real_props = await asyncio.to_thread(find_bad_properties, code)
        if bad_props:
            retry = msgs + [
                {"role": "assistant", "content": json.dumps(data)},
                {"role": "user", "content": (
                    "These properties do not exist on the objects that command returns: " + ", ".join(bad_props) +
                    ". The real properties are: " + ", ".join(real_props) +
                    ". Rewrite the script using only the real properties. Do not invent any.")},
            ]
            data = await ask(retry, system)
            code = ensure_preamble(str(data.get("powershell_code", "")))
            unknown = find_unknown_commands(code)
            bad_props, real_props = await asyncio.to_thread(find_bad_properties, code)

        # Parameter guard: check every MilestonePSTools parameter against Get-Command before anything runs.
        bad_params = await asyncio.to_thread(find_bad_parameters, code)
        if bad_params:
            detail = "; ".join(f"{c} has no parameter {', '.join('-' + b for b in v['bad'])} "
                               f"(its parameters are: {', '.join(v['real'][:40])})" for c, v in bad_params.items())
            retry = msgs + [
                {"role": "assistant", "content": json.dumps(data)},
                {"role": "user", "content": (
                    "Your script uses parameters that do not exist. " + detail +
                    ". Rewrite it using only real parameters. If no parameter does what is needed, get the object, "
                    "change its properties and call .Save(), after checking the properties exist.")},
            ]
            data = await ask(retry, system)
            code = ensure_preamble(str(data.get("powershell_code", "")))
            unknown = find_unknown_commands(code)
            bad_params = await asyncio.to_thread(find_bad_parameters, code)
    except Exception as e:  # surface provider errors in the chat instead of a blank 500
        raise HTTPException(502, f"The AI request failed: {e}")

    explanation = str(data.get("explanation", "")).strip()
    model_flag = bool(data.get("requires_approval", True))

    forced = classify_script(code) if code else []
    warnings = [f"{n} is not in the MilestonePSTools command index and may not exist." for n in unknown]
    if bad_params:
        warnings.append("This script still uses parameters that do not exist: " + "; ".join(
            f"{c} -{', -'.join(v['bad'])}" for c, v in bad_params.items()) + ". It will fail if run.")
    if bad_props:
        warnings.append("Some columns may be blank: " + ", ".join(bad_props) +
                        " are not properties of these objects. Real properties: " + ", ".join(real_props[:30]))
    requires_approval = bool(code) and (model_flag or bool(forced) or bool(unknown))
    if target and code and requires_approval and re.search(r"storage|retain", code, re.I):
        low_code = code.lower()
        if target["id"].lower() not in low_code and target["name"].lower() not in low_code:
            warnings.append(f"This script does not mention the storage profile you selected ({target['name']}). "
                            "Check exactly what it changes before approving.")

    result = None
    approval_id = None
    if code and requires_approval:
        prune_pending()
        approval_id = uuid.uuid4().hex
        PENDING[approval_id] = {"code": code, "ts": time.time()}
    elif code:
        result = await asyncio.to_thread(run_powershell, code)

    return {
        "explanation": explanation,
        "powershell_code": code,
        "requires_approval": requires_approval,
        "model_requires_approval": model_flag,
        "forced_reasons": forced if (forced and not model_flag) else [],
        "warnings": warnings,
        "target": ({"kind": "storage", "name": target["name"], "recording_server": target["recording_server"]}
                   if target else None),
        "approval_id": approval_id,
        "result": result,
    }


@app.post("/api/execute")
async def execute(req: ExecuteRequest):
    item = PENDING.pop(req.approval_id, None)
    if not item:
        raise HTTPException(404, "This approval expired or was already used. Ask again to get a fresh script.")
    return await asyncio.to_thread(run_powershell, item["code"])



# --------------------------------------------------------------------------
# Connection window backend
# --------------------------------------------------------------------------

PROFILE_RE = re.compile(r"^[A-Za-z0-9 _.\-]{1,64}$")
SERVER_RE = re.compile(r"^https?://[A-Za-z0-9.\-\[\]:]+(/[A-Za-z0-9._~\-/]*)?$", re.I)
AUTH_MODES = ("windows", "credential", "basic", "profile")

# Parameters travel in environment variables and the password on stdin, so nothing
# user-supplied is ever pasted into script text and no secret is on a command line.
CONNECT_SCRIPT = r"""
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
Import-Module MilestonePSTools
$p = @{ Name = $env:XPA_PROFILE; AcceptEula = $true }
if ($env:XPA_CHILD -eq '1') { $p.IncludeChildSites = $true }
if ($env:XPA_SERVER) {
    $p.ServerAddress = $env:XPA_SERVER
    if ($env:XPA_SECURE -eq '1') { $p.SecureOnly = $true }
    if ($env:XPA_USER) {
        $pw = [Console]::In.ReadLine()
        $p.Credential = New-Object System.Management.Automation.PSCredential($env:XPA_USER, (ConvertTo-SecureString $pw -AsPlainText -Force))
        if ($env:XPA_BASIC -eq '1') { $p.BasicUser = $true }
    }
}
Connect-Vms @p | Out-Null
$ms = Get-VmsManagementServer
Write-Output ('CONNECTED|' + $ms.Name)
"""


def normalize_server(raw: str) -> str:
    server = raw.strip()
    if not server:
        raise HTTPException(400, "Enter the management server address.")
    if "://" in server and not re.match(r"^https?://", server, re.I):
        raise HTTPException(400, "Use an http:// or https:// address, or just the server name.")
    if not re.match(r"^https?://", server, re.I):
        server = "http://" + server
    server = re.sub(r"^https?", lambda m: m.group(0).lower(), server, flags=re.I).rstrip("/")
    if not SERVER_RE.match(server):
        raise HTTPException(400, "That server address is not valid. Use a name or URL such as http://my-server.")
    return server


def profile_for(server: str) -> str:
    host = urlparse(server).hostname or "server"
    return "XProtectAssistant-" + re.sub(r"[^A-Za-z0-9.\-]", "-", host)[:40]


def load_recent() -> list[dict]:
    data = _load_json(CONN_FILE) or {}
    return [r for r in data.get("recent", []) if isinstance(r, dict) and PROFILE_RE.match(str(r.get("profile", "")))]


def save_recent(entry: dict) -> None:
    recent = [r for r in load_recent() if r["profile"] != entry["profile"]]
    recent.insert(0, entry)
    try:
        CONN_FILE.write_text(json.dumps({"recent": recent[:5]}, indent=1), encoding="utf-8")
    except OSError:
        pass  # remembering recent connections is a convenience only


def connection_state() -> dict:
    return {**CONN, "recent": load_recent()}


class ConnectRequest(BaseModel):
    mode: Literal["windows", "credential", "basic", "profile"]
    server: str = ""
    username: str = ""
    password: str = ""
    profile: str = ""
    secure_only: bool = False
    include_child_sites: bool = False


@app.get("/api/connection")
async def get_connection():
    return connection_state()


@app.post("/api/connect")
async def connect(req: ConnectRequest):
    env: dict[str, str] = {}
    stdin = ""
    username = ""
    known = {r["profile"]: r for r in load_recent()}

    if req.mode == "profile":
        profile = req.profile.strip()
        if not PROFILE_RE.match(profile):
            raise HTTPException(400, "Invalid profile name.")
        server = (known.get(profile) or {}).get("server")
    else:
        server = normalize_server(req.server)
        profile = profile_for(server)
        env["XPA_SERVER"] = server
        if req.secure_only:
            env["XPA_SECURE"] = "1"
        if req.mode in {"credential", "basic"}:
            username = req.username.strip()
            if not username or not req.password:
                raise HTTPException(400, "Enter a user name and password.")
            if any(c in username + req.password for c in "\r\n\0"):
                raise HTTPException(400, "User name and password cannot contain line breaks.")
            env["XPA_USER"] = username
            stdin = req.password + "\n"
            if req.mode == "basic":
                env["XPA_BASIC"] = "1"
    env["XPA_PROFILE"] = profile
    if req.include_child_sites:
        env["XPA_CHILD"] = "1"

    result = await asyncio.to_thread(run_powershell, CONNECT_SCRIPT, env, stdin, CONNECT_TIMEOUT)
    match = re.search(r"CONNECTED\|(.*)", result["stdout"])
    if result["exit_code"] != 0 or not match:
        text = (result["stderr"] or result["stdout"]).strip()
        lines = [ln.strip() for ln in text.splitlines() if ln.strip()][:4]
        detail = " ".join(lines)[:600] or "Could not connect."
        if req.mode == "profile":
            detail += " (If this profile no longer exists, connect again with the server address.)"
        raise HTTPException(401, detail)

    CONN.update(connected=True, profile=profile, server=server, auth=req.mode,
                name=match.group(1).strip() or server or profile,
                include_child_sites=req.include_child_sites)
    prior = known.get(profile, {})
    save_recent({
        "profile": profile,
        "server": server,
        "name": CONN["name"],
        "auth": prior.get("auth", req.mode) if req.mode == "profile" else req.mode,
        "username": prior.get("username", "") if req.mode == "profile" else username,
        "secure_only": prior.get("secure_only", False) if req.mode == "profile" else req.secure_only,
        "include_child_sites": req.include_child_sites,
    })
    return connection_state()


app.mount("/static", StaticFiles(directory=BASE_DIR / "static"), name="static")


@app.get("/")
async def index():
    return FileResponse(BASE_DIR / "static" / "index.html")


if __name__ == "__main__":
    import uvicorn

    if not key_configured():
        print(f"Warning: {PROVIDER} is not configured. Copy .env.example to .env and fill it in.", file=sys.stderr)
    host, port = os.getenv("HOST", "127.0.0.1"), int(os.getenv("PORT", "8000"))
    print(f"XProtect Assistant: http://{host}:{port}")
    uvicorn.run(app, host=host, port=port)
