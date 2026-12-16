"""Scores a model on the held-out questions (eval.jsonl) without a VMS: asks each question with the app's exact
prompt and checks the reply. Run it before and after fine-tuning to see whether training helped.

    python training/score.py --model Qwen/Qwen3-1.7B --data eval.jsonl
    python training/score.py --model merged --data eval.jsonl

Checks per question: the reply is valid JSON; the script uses only real commands and parameters; it uses the
command the question is about; requires_approval matches the expected answer;
the explanation doesn't call a change read-only. A clean run in the lab is not tested.
"""
import argparse, json, re, sys
from pathlib import Path
import torch
from transformers import AutoModelForCausalLM, AutoTokenizer

sys.path.insert(0, str(Path(__file__).resolve().parent))
import examples as ex

def script_problems(code):
    body = re.sub(r"^Import-Module MilestonePSTools;[^\n]*\n?", "", code)
    fake = {"command": "Get-VmsCamera", "changes": "no", "question": "", "explanation": "x", "script": body, "where": ""}
    return [p for p in ex.check(fake) if not p.startswith("script does not use")]

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--model", required=True)
    ap.add_argument("--data", default="eval.jsonl")
    ap.add_argument("--out", default=None, help="write every reply and its checks to this JSONL file")
    args = ap.parse_args()
    tok = AutoTokenizer.from_pretrained(args.model)
    model = AutoModelForCausalLM.from_pretrained(args.model, dtype=torch.float16, device_map="auto")
    rows = [json.loads(l) for l in open(args.data, encoding="utf-8") if l.strip()]
    totals = {"json": 0, "real_commands": 0, "uses_command": 0, "approval": 0, "wording": 0}
    out = open(args.out, "w", encoding="utf-8") if args.out else None
    for r in rows:
        ids = tok(r["prompt"], return_tensors="pt", add_special_tokens=False).to(model.device)
        gen = model.generate(**ids, max_new_tokens=1024, do_sample=False)
        text = tok.decode(gen[0][ids["input_ids"].shape[1]:], skip_special_tokens=True).strip()
        checks = {k: False for k in totals}
        try:
            reply = json.loads(text[text.index("{"):text.rindex("}") + 1])
            checks["json"] = True
            code = str(reply.get("powershell_code") or "")
            want = r["answer"]
            checks["real_commands"] = not script_problems(code)
            command = r["id"].split("-", 1)[1] if r["id"].startswith("cmd-") else ""
            checks["uses_command"] = (not want["powershell_code"]) or command.lower() in code.lower() or command in reply.get("explanation", "")
            checks["approval"] = bool(reply.get("requires_approval")) == bool(want["requires_approval"])
            # The explanation must not call a change read-only (or a read-only script a change).
            said = str(reply.get("explanation", "")).lower()
            changes = bool(reply.get("requires_approval"))
            checks["wording"] = (not code) or (("read-only" not in said) if changes else ("approve" not in said))
        except ValueError:
            reply = None
        for k, v in checks.items():
            totals[k] += v
        print(f"{'PASS' if all(checks.values()) else 'FAIL'} {r['id']}: {', '.join(k for k, v in checks.items() if not v) or 'ok'}")
        if out:
            out.write(json.dumps({"id": r["id"], "question": r["question"], "reply": reply or text, "checks": checks}) + "\n")
    n = len(rows)
    print(f"\nModel {args.model} on {n} questions:")
    for k, v in totals.items():
        print(f"  {k:14} {v}/{n} ({100 * v / n:.0f}%)")

if __name__ == "__main__":
    main()
