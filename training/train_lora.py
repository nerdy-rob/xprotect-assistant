"""Fine-tunes Qwen3-1.7B for XProtect Assistant with a LoRA adapter, then merges it into a full model.

Needs an NVIDIA GPU (a free Google Colab T4 works: about an hour). Run the notebook training/train_colab.ipynb, or:
    pip install torch transformers peft accelerate datasets
    python training/train_lora.py --data train.jsonl --eval eval.jsonl --out merged

The data files come from the "Training data" GitHub workflow (training-data release). Each line has "prompt", the
exact text the app sends to the built-in model, and "answer", the reply it should give. The model learns the reply
only; the prompt is masked out of the loss.
"""
import argparse, json, math, random
from pathlib import Path
import torch
from torch.utils.data import Dataset
from transformers import AutoModelForCausalLM, AutoTokenizer, Trainer, TrainingArguments
from peft import LoraConfig, get_peft_model

def read(path):
    with open(path, encoding="utf-8") as f:
        return [json.loads(l) for l in f if l.strip()]

class Examples(Dataset):
    def __init__(self, rows, tok, max_len):
        self.items = []
        for r in rows:
            reply = json.dumps(r["answer"], ensure_ascii=False) + "<|im_end|>\n"
            p = tok(r["prompt"], add_special_tokens=False)["input_ids"]
            c = tok(reply, add_special_tokens=False)["input_ids"]
            if len(p) + len(c) > max_len:
                print(f"Skipped {r['id']}: {len(p) + len(c)} tokens is over --max-len {max_len}")
                continue
            self.items.append((p + c, [-100] * len(p) + c))
    def __len__(self):
        return len(self.items)
    def __getitem__(self, i):
        ids, labels = self.items[i]
        return {"input_ids": ids, "labels": labels}

def collate(batch, pad_id):
    n = max(len(b["input_ids"]) for b in batch)
    ids = torch.full((len(batch), n), pad_id)
    labels = torch.full((len(batch), n), -100)
    mask = torch.zeros((len(batch), n), dtype=torch.long)
    for i, b in enumerate(batch):
        k = len(b["input_ids"])
        ids[i, :k] = torch.tensor(b["input_ids"])
        labels[i, :k] = torch.tensor(b["labels"])
        mask[i, :k] = 1
    return {"input_ids": ids, "labels": labels, "attention_mask": mask}

def main():
    ap = argparse.ArgumentParser()
    ap.add_argument("--base", default="Qwen/Qwen3-1.7B")
    ap.add_argument("--data", default="train.jsonl", nargs="+", help="one or more files of examples")
    ap.add_argument("--eval", default="eval.jsonl")
    ap.add_argument("--out", default="merged")
    ap.add_argument("--epochs", type=float, default=3)
    ap.add_argument("--lr", type=float, default=2e-4)
    ap.add_argument("--rank", type=int, default=16)
    ap.add_argument("--max-len", type=int, default=4096)
    args = ap.parse_args()

    tok = AutoTokenizer.from_pretrained(args.base)
    # Real bfloat16 needs an Ampere or newer GPU; older ones (T4) only emulate it, slowly, so use float16 there.
    bf16 = torch.cuda.is_available() and torch.cuda.get_device_capability()[0] >= 8
    model = AutoModelForCausalLM.from_pretrained(args.base, dtype=torch.bfloat16 if bf16 else torch.float16, device_map="auto")
    model.gradient_checkpointing_enable()
    model.enable_input_require_grads()
    model = get_peft_model(model, LoraConfig(
        r=args.rank, lora_alpha=args.rank * 2, lora_dropout=0.05, task_type="CAUSAL_LM",
        target_modules=["q_proj", "k_proj", "v_proj", "o_proj", "gate_proj", "up_proj", "down_proj"]))
    # Train the small adapter weights in float32 (mixed precision needs that; T4 GPUs have no bfloat16).
    for p in model.parameters():
        if p.requires_grad:
            p.data = p.data.float()
    model.print_trainable_parameters()

    train_rows = [r for f in ([args.data] if isinstance(args.data, str) else args.data) for r in read(f)]
    random.Random(1).shuffle(train_rows)
    train = Examples(train_rows, tok, args.max_len)
    evals = Examples(read(args.eval), tok, args.max_len)
    print(f"{len(train)} training examples, {len(evals)} evaluation examples")

    # About 5% of the optimizer steps warm the learning rate up (warmup_ratio is gone from newer transformers).
    warmup = max(1, int(0.05 * math.ceil(len(train) / 8) * args.epochs))
    trainer = Trainer(
        model=model,
        train_dataset=train,
        eval_dataset=evals,
        data_collator=lambda b: collate(b, tok.pad_token_id or tok.eos_token_id),
        args=TrainingArguments(
            output_dir="checkpoints", num_train_epochs=args.epochs, learning_rate=args.lr,
            per_device_train_batch_size=1, gradient_accumulation_steps=8, per_device_eval_batch_size=1,
            lr_scheduler_type="cosine", warmup_steps=warmup, logging_steps=10, eval_strategy="epoch",
            save_strategy="steps", save_steps=50, save_total_limit=1, bf16=bf16, fp16=not bf16, report_to=[], remove_unused_columns=False),
    )
    # After a stop, the same command goes on from the last checkpoint (delete the folder "checkpoints" to start again).
    trainer.train(resume_from_checkpoint=any(Path("checkpoints").glob("checkpoint-*")))
    loss = trainer.evaluate()["eval_loss"]
    print(f"Evaluation loss {loss:.3f} (perplexity {math.exp(loss):.2f})")

    merged = model.merge_and_unload().to(torch.float16)
    merged.save_pretrained(args.out, safe_serialization=True)
    tok.save_pretrained(args.out)
    print(f"Merged model saved to {args.out}")

if __name__ == "__main__":
    main()
