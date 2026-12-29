"""Reads training/examples/*.ps1x and checks each example against the MilestonePSTools syntax in data/.

File format, one example per block:
    ### <Command> | <yes|no: changes anything> | <question>
    ### EXPLAIN <explanation for the user>
    <script lines, without the Import-Module/Connect-Vms preamble; may be empty when the answer is a question>

Files named extra-*.ps1x hold more examples for commands that need them; those are only trained on, so the held-out
questions stay the same from round to round.

Run: python training/examples.py   (exits non-zero on problems)
"""
import json, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
from properties import problems as made_up

ROOT = Path(__file__).resolve().parent.parent
DOCS = json.loads((ROOT / "data" / "commands_docs.json").read_text(encoding="utf-8"))
INDEX = json.loads((ROOT / "data" / "commands_index.json").read_text(encoding="utf-8"))["commands"]
ALIASES = {a.lower(): c["name"] for c in INDEX for a in c.get("aliases", [])}
APPROVE = "Nothing changes until you approve it."
READ_ONLY = "Read-only."
COMMON = {"verbose", "debug", "erroraction", "warningaction", "informationaction", "errorvariable", "warningvariable",
          "informationvariable", "outvariable", "outbuffer", "pipelinevariable", "whatif", "confirm"}

def params(cmd):
    out = set()
    for s in DOCS[cmd]["syntax"]:
        out |= {p.lower() for p in re.findall(r"-(\w+)", s)}
    return out - {"commonparameters"}

PARAMS = {c: params(c) for c in DOCS}
LOWER = {c.lower(): c for c in DOCS}
# Verb-Noun commands that belong to PowerShell itself, not MilestonePSTools.
BUILTIN = re.compile(r"^(Get-(Date|Item|ChildItem|Content|Help|Member|Random|Credential|Process|Service|Command|Variable|"
                     r"Location|FileHash|CimInstance|WinEvent|EventLog)|Set-(Content|Item|Location|Variable)|Select-Object|"
                     r"Where-Object|ForEach-Object|Sort-Object|Group-Object|Measure-Object|Format-(Table|List|Wide)|"
                     r"Out-(String|Null|File)|Export-Csv|Import-Csv|ConvertTo-(Json|Csv|Html|SecureString)|"
                     r"ConvertFrom-(Json|Csv|SecureString)|Write-(Output|Host|Warning|Error|Verbose)|New-(Object|TimeSpan|Item)|"
                     r"Join-Path|Split-Path|Test-Path|Resolve-Path|Remove-Item|Copy-Item|Add-Member|Add-Content|"
                     r"Compare-Object|Start-Sleep|Tee-Object|Invoke-WebRequest|Invoke-RestMethod|Test-NetConnection|"
                     r"Resolve-DnsName|Import-Module|Get-Module|Select-String|Compress-Archive|Expand-Archive|"
                     r"Import-Clixml|Export-Clixml|Get-PSDrive)$", re.I)

def load():
    examples = []
    for f in sorted((ROOT / "training" / "examples").glob("*.ps1x")):
        cur = None
        for n, line in enumerate(f.read_text(encoding="utf-8").splitlines(), 1):
            if line.startswith("### EXPLAIN "):
                cur["explanation"] = line[len("### EXPLAIN "):].strip()
            elif line.startswith("### "):
                parts = [p.strip() for p in line[4:].split("|", 2)]
                cur = {"command": parts[0], "changes": parts[1], "question": parts[2], "explanation": "",
                       "script": [], "where": f"{f.name}:{n}", "extra": f.name.startswith("extra-")}
                examples.append(cur)
            elif cur is not None:
                cur["script"].append(line)
    for e in examples:
        e["script"] = "\n".join(e["script"]).strip()
    return examples

def strip_strings(code):
    code = re.sub(r"@'.*?'@", "''", code, flags=re.S)
    code = re.sub(r'@".*?"@', '""', code, flags=re.S)
    code = re.sub(r"'(?:[^']|'')*'", "''", code)
    return re.sub(r"#.*", "", code)

def check(e):
    problems = []
    if e["command"] not in DOCS:
        problems.append(f"unknown command in header: {e['command']}")
    if e["changes"] not in ("yes", "no"):
        problems.append("changes must be yes or no")
    if not e["explanation"]:
        problems.append("missing EXPLAIN line")
    elif e["script"]:
        # The model copies how explanations end, so the ending must match the approval flag every time.
        if e["changes"] == "yes" and not e["explanation"].endswith(APPROVE):
            problems.append(f"a change's explanation must end with '{APPROVE}'")
        if e["changes"] == "yes" and "read-only" in e["explanation"].lower():
            problems.append("a change's explanation must not say read-only")
        if e["changes"] == "no" and not e["explanation"].endswith(READ_ONLY):
            problems.append(f"a read-only script's explanation must end with '{READ_ONLY}'")
    code = strip_strings(e["script"])
    functions = {f.lower() for f in re.findall(r"function\s+([\w-]+)", code, re.I)}
    for m in re.finditer(r"(?<![\w$.-])([A-Za-z]+-[A-Za-z]+)\b", code):
        name = m.group(1)
        cmd = LOWER.get(name.lower()) or ALIASES.get(name.lower())
        if cmd is None:
            if name.lower() in functions:
                continue
            if not BUILTIN.match(name) and re.match(r"^(Get|Set|New|Remove|Add|Start|Stop|Invoke|Import|Export|Send|Clear|Copy|Test|Update|Find|Select|Resolve|Split|Join|Wait|Trace|Install|Move|Save|Assert|Connect|Disconnect|Convert\w*|Resize)-", name, re.I):
                problems.append(f"unknown command {name}")
            continue
        # parameters until the end of this pipeline element
        seg, depth = [], 0
        for ch in code[m.end():]:
            if ch in "([{":
                depth += 1
            elif ch in ")]}":
                if depth == 0:
                    break
                depth -= 1
            elif depth == 0 and ch in "|;\n":
                break
            if depth == 0 and ch not in ")]}":
                seg.append(ch)
        for p in re.findall(r"(?<![\w$])-([A-Za-z]\w*)", "".join(seg)):
            pl = p.lower()
            if pl in COMMON or pl in ("eq", "ne", "lt", "gt", "le", "ge", "like", "notlike", "match", "notmatch", "and",
                                      "or", "not", "in", "notin", "contains", "replace", "split", "join", "f", "is", "as", "band"):
                continue
            if not any(x.startswith(pl) for x in PARAMS[cmd]):
                problems.append(f"{cmd} has no parameter -{p}")
    if e["script"] and e["command"].lower() not in code.lower() and e["command"] not in e["explanation"] \
            and not DOCS.get(e["command"], {}).get("synopsis", "").startswith("Deprecated"):
        problems.append(f"script does not use {e['command']}")
    return problems + made_up(e["script"])

if __name__ == "__main__":
    ex = load()
    bad = 0
    for e in ex:
        for p in check(e):
            bad += 1
            print(f"{e['where']} {e['command']}: {p}")
    covered = {e["command"] for e in ex}
    print(f"{len(ex)} examples, {len(covered)} of {len(DOCS)} commands covered, {bad} problems")
    if "--missing" in sys.argv:
        print("missing:", ", ".join(sorted(set(DOCS) - covered)))
    sys.exit(1 if bad else 0)
