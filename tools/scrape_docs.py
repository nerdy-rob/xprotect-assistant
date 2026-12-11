"""Download MilestonePSTools command docs (synopsis, syntax, examples) for the assistant.

Run once, on a machine with internet access:

    python scrape_docs.py

It reads data/commands_index.json, fetches each command's markdown source from the
MilestonePSTools GitHub repo (the same files the docs site is built from), and writes
data/commands_docs.json. Restart the app afterwards; it loads the file automatically and
uses the examples for whichever commands are relevant to each request.

Standard library only. Re-run any time to refresh (for example after a module update).
"""
from __future__ import annotations

import json
import re
import sys
import time
import urllib.error
import urllib.request
from concurrent.futures import ThreadPoolExecutor, as_completed
from pathlib import Path

BASE = Path(__file__).resolve().parent.parent  # the repository root
RAW_URL = "https://raw.githubusercontent.com/milestonesys/MilestonePSTools/main/docs/commands/en-US/{name}.md"
WORKERS = 6
RETRIES = 3

FENCE_RE = re.compile(r"```[a-zA-Z]*\n(.*?)```", re.S)


def fetch(name: str) -> str | None:
    req = urllib.request.Request(RAW_URL.format(name=name), headers={"User-Agent": "xprotect-assistant-docs-scraper"})
    for attempt in range(RETRIES):
        try:
            with urllib.request.urlopen(req, timeout=20) as r:
                return r.read().decode("utf-8", errors="replace")
        except urllib.error.HTTPError as e:
            if e.code == 404:
                return None
        except Exception:
            pass
        time.sleep(1.5 * (attempt + 1))
    return None


def sections(md: str, level: str) -> dict[str, str]:
    """Split markdown into {heading: body} for headings that start with `level` (e.g. '## ')."""
    out: dict[str, list[str]] = {}
    current = None
    for line in md.splitlines():
        if line.startswith(level) and not line.startswith(level + "#"):
            current = line[len(level):].strip()
            out[current] = []
        elif current is not None:
            out[current].append(line)
    return {k: "\n".join(v).strip() for k, v in out.items()}


def clean(text: str) -> str:
    return re.sub(r"\n{3,}", "\n\n", text).strip()


def parse(md: str) -> dict:
    md = re.sub(r"\A---\n.*?\n---\n", "", md, flags=re.S)  # front matter
    top = sections(md, "## ")

    syntax = [clean(b) for b in FENCE_RE.findall(top.get("SYNTAX", ""))]

    examples = []
    for title, body in sections(top.get("EXAMPLES", ""), "### ").items():
        code = "\n".join(clean(b) for b in FENCE_RE.findall(body))
        desc = clean(FENCE_RE.sub("", body))
        if code:
            examples.append({"title": title, "code": code, "description": desc})

    return {
        "synopsis": clean(top.get("SYNOPSIS", "")),
        "description": clean(top.get("DESCRIPTION", ""))[:800],
        "syntax": syntax,
        "examples": examples,
    }


def main() -> int:
    index = json.loads((BASE / "data" / "commands_index.json").read_text(encoding="utf-8"))
    names = [c["name"] for c in index["commands"]]
    docs: dict[str, dict] = {}
    missing: list[str] = []

    print(f"Fetching {len(names)} command pages...")
    with ThreadPoolExecutor(max_workers=WORKERS) as pool:
        futures = {pool.submit(fetch, n): n for n in names}
        for i, fut in enumerate(as_completed(futures), 1):
            name = futures[fut]
            md = fut.result()
            if md is None:
                missing.append(name)
            else:
                docs[name] = parse(md)
            if i % 25 == 0 or i == len(names):
                print(f"  {i}/{len(names)}")

    out = BASE / "data" / "commands_docs.json"
    ordered = {n: docs[n] for n in names if n in docs}
    out.write_text(json.dumps(ordered, indent=1, ensure_ascii=False), encoding="utf-8")

    with_examples = sum(1 for d in ordered.values() if d["examples"])
    print(f"Saved {len(ordered)} commands to {out} ({with_examples} with examples).")
    if missing:
        print(f"Could not fetch {len(missing)}: {', '.join(sorted(missing)[:20])}{' ...' if len(missing) > 20 else ''}")
    return 0 if ordered else 1


if __name__ == "__main__":
    sys.exit(main())
