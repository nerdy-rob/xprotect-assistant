"""Scores a model on the held-out questions (eval.jsonl) without a VMS: asks each question with the app's exact
prompt and checks the reply. Run it before and after fine-tuning to see whether training helped.

    python training/score.py --model Qwen/Qwen3-1.7B --data eval.jsonl
    python training/score.py --model merged --data eval.jsonl
    python training/score.py --rescore tuned_replies.jsonl --data eval.jsonl   (check saved replies again)

Checks per question: the reply is valid JSON; the script uses only real commands and parameters; it reads no made-up
properties (properties.py); it uses the command the question is about; requires_approval matches the expected answer;
the explanation doesn't call a change read-only. A clean run in the lab is not tested.
"""
import argparse, json, re, sys
from pathlib import Path

sys.path.insert(0, str(Path(__file__).resolve().parent))
import examples as ex
from properties import problems as made_up

def script_problems(code):
    body = re.sub(r"^Import-Module MilestonePSTools;[^\n]*\n?", "", code)
    fake = {"command": "Get-VmsCamera", "changes": "no", "question": "", "explanation": ex.READ_ONLY, "script": body, "where": ""}
    # Only the command and parameter checks apply to a model's script (not the example-writing rules).
    return [p for p in ex.check(fake) if p.startswith("unknown command") or " has no parameter " in p]

CHECKS = ("json", "real_commands", "real_properties", "uses_command", "approval", "wording")

def check_reply(r, text):
    """Checks one reply (raw model text, or an already parsed reply) against the expected answer in row r."""
    checks = {k: False for k in CHECKS}
    try:
        reply = text if isinstance(text, dict) else json.loads(text[text.index("{"):text.rindex("}") + 1])
    except ValueError:
        return None, checks
    checks["json"] = True
    code = str(reply.get("powershell_code") or "")
    want = r["answer"]
    checks["real_commands"] = not script_problems(code)
    checks["real_properties"] = not made_up(code)
    command = r["id"].split("-", 1)[1] if r["id"].startswith("cmd-") else ""
    checks["uses_command"] = (not want["powershell_code"]) or command.lower() in code.lower() or command in reply.get("explanation", "")
    checks["approval"] = bool(reply.get("requires_approval")) == bool(want["requires_approval"])
    # The explanation must not call a change read-only (or a read-only script a change).
    said = str(reply.get("explanation", "")).lower()
    changes = bool(reply.get("requires_approval"))
    checks["wording"] = (not code) or (("read-only" not in said) if changes else ("approve" not in said))
    return reply, checks

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--model", help="model to ask (a Hugging Face id or a folder)")
    ap.add_argument("--data", default="eval.jsonl")
    ap.add_argument("--out", default=None, help="write every reply and its checks to this JSONL file")
    ap.add_argument("--rescore", default=None, help="check the replies saved in this --out file again, without a model")
    args = ap.parse_args()
    rows = [json.loads(l) for l in open(args.data, encoding="utf-8") if l.strip()]
    if args.rescore:
        saved = {d["id"]: d["reply"] for d in (json.loads(l) for l in open(args.rescore, encoding="utf-8") if l.strip())}
        rows = [r for r in rows if r["id"] in saved]
        ask = lambda r: saved[r["id"]]
        label = args.rescore
    else:
        if not args.model:
            ap.error("give --model, or --rescore with a saved replies file")
        import torch
        from transformers import AutoModelForCausalLM, AutoTokenizer
        tok = AutoTokenizer.from_pretrained(args.model)
        model = AutoModelForCausalLM.from_pretrained(args.model, dtype=torch.float16, device_map="auto")
        def ask(r):
            ids = tok(r["prompt"], return_tensors="pt", add_special_tokens=False).to(model.device)
            gen = model.generate(**ids, max_new_tokens=1024, do_sample=False)
            return tok.decode(gen[0][ids["input_ids"].shape[1]:], skip_special_tokens=True).strip()
        label = args.model
    totals = {k: 0 for k in CHECKS}
    results = []
    for r in rows:
        text = ask(r)
        reply, checks = check_reply(r, text)
        for k, v in checks.items():
            totals[k] += v
        print(f"{'PASS' if all(checks.values()) else 'FAIL'} {r['id']}: {', '.join(k for k, v in checks.items() if not v) or 'ok'}")
        results.append({"id": r["id"], "question": r["question"], "reply": reply or text, "checks": checks,
                        "made_up": made_up(str((reply or {}).get("powershell_code") or ""))})
    out = args.out or args.rescore
    if out:
        with open(out, "w", encoding="utf-8") as f:
            f.writelines(json.dumps(x) + "\n" for x in results)
    n = len(rows)
    print(f"\n{label} on {n} questions:")
    for k, v in totals.items():
        print(f"  {k:14} {v}/{n} ({100 * v / n:.0f}%)")

if __name__ == "__main__":
    main()
