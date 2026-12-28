"""Scores a model on choosing a built-in report (tests/eval/reports.csv and the held-out written examples).

    python training/reports.py --out data
    python training/score_reports.py --model merged --data data/reports-test.jsonl --out report_replies.jsonl

Counted: right; no report although one fits (the app then writes a script, as before); the wrong report; and a report
where none fits (the worst for the person, though "Ask the AI instead" is one click away). No JSON guidance, so the
app does at least as well.
"""
import argparse, json, re
from collections import Counter

KINDS = ("right", "missed", "wrong report", "not wanted")

def kind(want, got):
    return "right" if got == want else "missed" if got == "none" else "not wanted" if want == "none" else "wrong report"

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--model", required=True)
    ap.add_argument("--data", default="reports-test.jsonl")
    ap.add_argument("--out", default="report_replies.jsonl")
    args = ap.parse_args()
    import torch
    from transformers import AutoModelForCausalLM, AutoTokenizer
    rows = [json.loads(l) for l in open(args.data, encoding="utf-8") if l.strip()]
    tok = AutoTokenizer.from_pretrained(args.model)
    model = AutoModelForCausalLM.from_pretrained(args.model, dtype=torch.float16 if torch.cuda.is_available() else torch.float32, device_map="auto")
    count = Counter()
    with open(args.out, "w", encoding="utf-8") as out:
        for r in rows:
            ids = tok(r["prompt"], return_tensors="pt", add_special_tokens=False).to(model.device)
            gen = model.generate(**ids, max_new_tokens=32, do_sample=False)
            text = tok.decode(gen[0][ids["input_ids"].shape[1]:], skip_special_tokens=True).strip()
            m = re.search(r'"report"\s*:\s*"(\w+)"', text)
            got, want = m.group(1) if m else "none", r["answer"]["report"]
            k = kind(want, got)
            count[k] += 1
            out.write(json.dumps({"id": r["id"], "question": r["question"], "want": want, "got": got, "reply": text, "kind": k}, ensure_ascii=False) + "\n")
            if k != "right":
                print(f"{k.upper()}: {r['question']}  (wanted {want}, got {got})")
    print(f"\n{args.model} on {len(rows)} questions: " + ", ".join(f"{count[k]} {k}" for k in KINDS))

if __name__ == "__main__":
    main()
