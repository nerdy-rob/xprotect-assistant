"""One-off migration helper: writes the quick reports from reports.py into data files for the .NET app.

    python tools/export_reports.py

data/reports.json         labels, groups, inputs and explanations (no scripts)
data/reports/<id>.ps1     one script per report
data/reports/_common.ps1  helper functions every report script starts with
data/reports/_glance.ps1  the status strip script
data/options/<kind>.ps1   scripts that fill the pick-lists
tests/data/safety_cases.json  the read-only check cases from tests/test_safety.py
"""
import json
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, ROOT)
import reports as r  # noqa: E402


def write(rel, text):
    path = os.path.join(ROOT, rel)
    os.makedirs(os.path.dirname(path), exist_ok=True)
    with open(path, "w", encoding="utf-8", newline="\n") as f:
        f.write(text.strip("\n") + "\n")


meta = {"groups": r.GROUPS, "reports": []}
for rid, rep in r.REPORTS.items():
    write(f"data/reports/{rid}.ps1", rep["script"])
    meta["reports"].append({
        "id": rid, "label": rep["label"], "group": rep.get("group", ""), "pinned": bool(rep.get("pinned")),
        "changes": bool(rep.get("changes")), "timeout": int(rep.get("timeout", 120)),
        "explanation": rep["explanation"], "params": rep.get("params", []),
    })
write("data/reports.json", json.dumps(meta, indent=1, ensure_ascii=False))
write("data/reports/_common.ps1", r.COMMON_PS)
write("data/reports/_glance.ps1", r.GLANCE_PS)
for kind, script in r.OPTION_SCRIPTS.items():
    write(f"data/options/{kind}.ps1", script)

sys.argv = ["x"]
import importlib.util  # noqa: E402
spec = importlib.util.spec_from_file_location("ts", os.path.join(ROOT, "tests", "test_safety.py"))
src = open(spec.origin, encoding="utf-8").read()
# Load only the CASES list (the file also imports main and runs the checks)
ns: dict = {}
exec(src.split("CASES = [", 1)[0].split("import main", 1)[1].split("\n", 1)[1] + "CASES = [" +
     src.split("CASES = [", 1)[1].split("\n]\n", 1)[0] + "\n]\n", ns)
write("tests/data/safety_cases.json",
      json.dumps([{"name": n, "code": c, "needs_approval": b} for n, c, b in ns["CASES"]], indent=1))
print(f"{len(meta['reports'])} reports, {len(r.OPTION_SCRIPTS)} option lists, {len(ns['CASES'])} safety cases")

# The model's system prompt, read from main.py's source with ast so no Python packages are needed.
import ast  # noqa: E402
tree = ast.parse(open(os.path.join(ROOT, "main.py"), encoding="utf-8").read())
prompt = next(n.value.value for n in tree.body if isinstance(n, ast.Assign)
              and getattr(n.targets[0], "id", "") == "SYSTEM_PROMPT_BASE")
with open(os.path.join(ROOT, "data", "system_prompt.txt"), "w", encoding="utf-8", newline="\n") as f:
    f.write(prompt)
print("system prompt:", len(prompt), "characters")
