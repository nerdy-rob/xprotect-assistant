"""Builds the question list for fine-tuning from:
  - training/examples/*.ps1x: one written example per MilestonePSTools command (checked by examples.py)
  - data/commands_docs.json: the official examples, where they suit a non-interactive script

Writes training/out/questions.jsonl, one line per example:
  {"id", "split": "train"|"eval", "source", "question", "answer": {"explanation", "powershell_code", "requires_approval"}}

The app then adds the exact system prompt it would use for each question (XProtectAssistant.exe --prompts), so the
model is trained on the same prompt it sees when running. Every 10th written example is kept out for evaluation.
"""
import hashlib, json, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import examples as ex

ROOT = Path(__file__).resolve().parent.parent
PREAMBLE = "Import-Module MilestonePSTools; Connect-Vms -Name 'XProtectAssistant-vms' -AcceptEula | Out-Null;"
INTERACTIVE = re.compile(r"Out-GridView|-ShowDialog|Select-Camera|Select-VideoOSItem|Read-Host|Get-Credential|<example usage>|^\s*<#|# Deprecated", re.I | re.M)
READ_VERBS = ("Get-", "Find-", "Test-", "Export-", "Resolve-", "Split-", "Join-", "ConvertFrom-", "ConvertTo-", "Select-", "Measure-")

def answer(explanation, script, changes):
    code = f"{PREAMBLE}\n{script}" if script else ""
    if script:
        # Same endings as the written examples (examples.py checks those), so the ending always matches the flag.
        ending = ex.APPROVE if changes else ex.READ_ONLY
        if not explanation.endswith(ending):
            explanation = f"{explanation.rstrip()} {ending}"
    return {"explanation": explanation, "powershell_code": code, "requires_approval": bool(script) and changes}

def written():
    rows = []
    for n, e in enumerate(ex.load()):
        if ex.check(e):
            raise SystemExit(f"{e['where']}: fix the problems reported by training/examples.py first")
        rows.append({"id": f"extra-{n}-{e['command']}" if e["extra"] else f"cmd-{e['command']}",
                     "split": "eval" if n % 10 == 9 and not e["extra"] else "train", "source": "written",
                     "question": e["question"], "answer": answer(e["explanation"], e["script"], e["changes"] == "yes")})
    return rows

def official():
    rows = []
    for name, doc in sorted(ex.DOCS.items()):
        for i, item in enumerate(doc.get("examples", [])):
            code, desc = item.get("code", "").strip(), " ".join(item.get("description", "").split())
            if not code or not desc or len(desc) < 15 or INTERACTIVE.search(code):
                continue
            code = re.sub(r"(?m)^\s*Connect-(Vms|ManagementServer)\b.*$\n?", "", code).strip()
            cmds = re.findall(r"\b([A-Z][a-z]+-[A-Za-z]+)\b", code)
            changes = any(c in ex.DOCS and not c.startswith(READ_VERBS) for c in cmds)
            rows.append({"id": f"doc-{name}-{i + 1}", "split": "train", "source": "official",
                         "question": desc, "answer": answer(desc, code, changes)})
    return rows

if __name__ == "__main__":
    rows = written() + official()
    out = ROOT / "training" / "out"
    out.mkdir(exist_ok=True)
    with open(out / "questions.jsonl", "w", encoding="utf-8") as f:
        for r in rows:
            f.write(json.dumps(r, ensure_ascii=False) + "\n")
    count = lambda **k: sum(all(r[a] == b for a, b in k.items()) for r in rows)
    print(f"{len(rows)} examples: {count(source='written', split='train')} written for training, "
          f"{count(split='eval')} kept for evaluation, {count(source='official')} official examples")
    digest = hashlib.sha256((out / "questions.jsonl").read_bytes()).hexdigest()[:12]
    print(f"training/out/questions.jsonl ({digest})")
