"""Measure how fast the local AI model answers the assistant's real requests, with and without the GPU.

Run from the app folder (no XProtect connection needed, nothing is changed):

    .venv\\Scripts\\python tools\\benchmark.py

Options:
    --runs 3             timed runs per question and mode (default 2, after one untimed warm-up)
    --modes gpu,cpu      which modes to run (default both; cpu forces num_gpu=0 on the same machine)
    --model NAME         model to test (default: LOCAL_MODEL from .env, or the installed qwen3.5 model)
    --quick              one question only

It sends the same system prompt the app sends (rules, command index and docs for the question) to Ollama's
own API, with "thinking" off and the app's JSON format, and records Ollama's own timings for each answer:
model load, reading the prompt, writing the answer. Results are printed and saved as Markdown and JSON in
benchmarks\\ inside the app folder.
"""
from __future__ import annotations

import argparse
import json
import os
import platform
import statistics
import subprocess
import sys
import threading
import time
import urllib.request
from datetime import datetime
from pathlib import Path

APP_DIR = Path(__file__).resolve().parent.parent
sys.path.insert(0, str(APP_DIR))
os.chdir(APP_DIR)

QUESTIONS = [
    "How many cameras does each hardware device have? Show the hardware name and the count.",
    "Show each camera with whether motion detection is enabled and its sensitivity setting.",
    "List every user defined event and every generic event with their names, and say how many of each there are.",
    "Export every camera with its hardware name, hardware address, driver and recording server to a CSV file.",
]


def ollama_root() -> str:
    base = os.getenv("LOCAL_BASE_URL", "http://localhost:11434/v1").strip()
    from urllib.parse import urlparse
    u = urlparse(base)
    return f"{u.scheme}://{u.netloc}"


def get_json(url: str, timeout: float = 10):
    with urllib.request.urlopen(url, timeout=timeout) as r:
        return json.loads(r.read())


def post_json(url: str, body: dict, timeout: float = 1800):
    req = urllib.request.Request(url, data=json.dumps(body).encode(), headers={"Content-Type": "application/json"})
    with urllib.request.urlopen(req, timeout=timeout) as r:
        return json.loads(r.read())


def run(cmd: list[str]) -> str:
    try:
        return subprocess.run(cmd, capture_output=True, text=True, timeout=30,
                              creationflags=getattr(subprocess, "CREATE_NO_WINDOW", 0)).stdout.strip()
    except Exception:
        return ""


def system_info() -> dict:
    info = {"os": platform.platform(), "python": platform.python_version(), "cpu": platform.processor(),
            "logical_cpus": os.cpu_count()}
    if sys.platform == "win32":
        ps = run(["powershell", "-NoProfile", "-Command",
                  "$c = Get-CimInstance Win32_Processor | Select-Object -First 1; "
                  "$m = (Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory; "
                  "$c.Name + '|' + [math]::Round($m / 1GB, 1)"])
        if "|" in ps:
            name, ram = ps.rsplit("|", 1)
            info["cpu"] = name.strip()
            info["ram_gb"] = ram.strip()
    gpu = run(["nvidia-smi", "--query-gpu=name,memory.total,driver_version", "--format=csv,noheader"])
    info["gpu"] = gpu or "none found (nvidia-smi not available)"
    return info


class GpuSampler:
    """Polls nvidia-smi while a mode runs, for peak GPU use and memory."""

    def __init__(self):
        self.util: list[int] = []
        self.mem: list[int] = []
        self._stop = threading.Event()
        self._t = threading.Thread(target=self._loop, daemon=True)

    def _loop(self):
        while not self._stop.is_set():
            out = run(["nvidia-smi", "--query-gpu=utilization.gpu,memory.used", "--format=csv,noheader,nounits"])
            try:
                u, m = [int(x.strip()) for x in out.splitlines()[0].split(",")[:2]]
                self.util.append(u)
                self.mem.append(m)
            except Exception:
                pass
            self._stop.wait(0.5)

    def __enter__(self):
        self._t.start()
        return self

    def __exit__(self, *exc):
        self._stop.set()
        self._t.join(timeout=3)


def ask(root: str, model: str, system: str, question: str, cpu: bool, schema: dict) -> dict:
    body = {"model": model, "stream": False, "think": False, "keep_alive": "30m", "format": schema,
            "messages": [{"role": "system", "content": system}, {"role": "user", "content": question}],
            "options": {"temperature": 0.1, "num_predict": 4096, "num_ctx": 16384}}
    if cpu:
        body["options"]["num_gpu"] = 0
    started = time.time()
    r = post_json(f"{root}/api/chat", body)
    wall = time.time() - started
    ns = 1e9
    content = (r.get("message") or {}).get("content") or ""
    valid = False
    try:
        data = json.loads(content)
        valid = bool(str(data.get("powershell_code", "")).strip()) or bool(str(data.get("explanation", "")).strip())
    except Exception:
        pass
    pe_n, pe_d = r.get("prompt_eval_count") or 0, (r.get("prompt_eval_duration") or 0) / ns
    ev_n, ev_d = r.get("eval_count") or 0, (r.get("eval_duration") or 0) / ns
    return {"wall_s": round(wall, 2), "load_s": round((r.get("load_duration") or 0) / ns, 2),
            "prompt_tokens": pe_n, "prompt_s": round(pe_d, 2),
            "prompt_tok_s": round(pe_n / pe_d, 1) if pe_d else None,
            "answer_tokens": ev_n, "answer_s": round(ev_d, 2),
            "answer_tok_s": round(ev_n / ev_d, 1) if ev_d else None,
            "valid_json": valid, "done_reason": r.get("done_reason")}


def unload(root: str, model: str):
    try:
        post_json(f"{root}/api/generate", {"model": model, "keep_alive": 0}, timeout=60)
    except Exception:
        pass


def loaded_processor(root: str, model: str) -> str:
    try:
        for m in get_json(f"{root}/api/ps").get("models", []):
            if m.get("name") == model or m.get("model") == model:
                size, vram = m.get("size") or 0, m.get("size_vram") or 0
                if not size:
                    return "?"
                pct = round(100 * vram / size)
                return f"{pct}% GPU" if pct else "100% CPU"
    except Exception:
        pass
    return "?"


def median(xs):
    xs = [x for x in xs if x is not None]
    return round(statistics.median(xs), 2) if xs else None


def main() -> int:
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--runs", type=int, default=2)
    ap.add_argument("--modes", default="gpu,cpu")
    ap.add_argument("--model", default="")
    ap.add_argument("--quick", action="store_true")
    args = ap.parse_args()

    try:
        import main as app  # the app's own prompt builder, so the benchmark sends what the app sends
    except Exception as e:
        print(f"Could not load the app ({e}). Run this from the app folder with the app's Python "
              r"(.venv\Scripts\python tools\benchmark.py).")
        return 1

    root = ollama_root()
    try:
        version = get_json(f"{root}/api/version").get("version", "?")
        installed = [m.get("name") for m in get_json(f"{root}/api/tags").get("models", [])]
    except Exception as e:
        print(f"Ollama is not answering at {root} ({e}). Start Ollama and try again.")
        return 1
    model = args.model or app.LOCAL_MODEL_ACTIVE or app.LOCAL_MODEL
    if ":" not in model and f"{model}:latest" in installed:  # "qwen3.5" means the default tag
        model = f"{model}:latest"
    if model not in installed:
        alt = next((m for m in app.AUTO_MODELS if m in installed), None)
        if not alt:
            print(f"Model {model!r} is not downloaded. Installed: {', '.join(installed) or 'none'}")
            return 1
        model = alt
    modes = [m.strip() for m in args.modes.split(",") if m.strip() in ("gpu", "cpu")]
    questions = QUESTIONS[:1] if args.quick else QUESTIONS
    info = system_info()
    info.update({"ollama": version, "model": model, "runs_per_question": args.runs, "app_version": app.APP_VERSION})

    print(f"XProtect Assistant benchmark  |  model {model}  |  Ollama {version}")
    print(f"CPU: {info.get('cpu')}  ({info.get('logical_cpus')} logical)  RAM: {info.get('ram_gb', '?')} GB")
    print(f"GPU: {info['gpu']}")
    print(f"{len(questions)} questions x {args.runs} runs x modes {', '.join(modes)}\n")

    results: dict[str, dict] = {}
    for mode in modes:
        cpu = mode == "cpu"
        print(f"== {mode.upper()} ==")
        unload(root, model)
        time.sleep(2)
        rows = []
        with GpuSampler() as gs:
            # Cold start: first request loads the model into memory (GPU or RAM).
            sys_prompt = app.build_system_prompt(questions[0])
            cold = ask(root, model, sys_prompt, questions[0], cpu, app.RESPONSE_SCHEMA)
            processor = loaded_processor(root, model)
            print(f"  cold start (load + first answer): {cold['wall_s']} s, load {cold['load_s']} s, prompt "
                  f"{cold['prompt_tok_s']} tok/s, answer {cold['answer_tok_s']} tok/s  [{processor}]")
            for qi, q in enumerate(questions, 1):
                sys_prompt = app.build_system_prompt(q)
                for r in range(args.runs):
                    res = ask(root, model, sys_prompt, q, cpu, app.RESPONSE_SCHEMA)
                    res.update({"question": qi, "run": r + 1})
                    rows.append(res)
                    print(f"  Q{qi} run {r + 1}: {res['wall_s']:>7} s  | prompt {res['prompt_tokens']} tok "
                          f"@ {res['prompt_tok_s']} tok/s | answer {res['answer_tokens']} tok "
                          f"@ {res['answer_tok_s']} tok/s | {'valid' if res['valid_json'] else 'INVALID'}")
        # Ollama reuses the work on a prompt it has just seen. Run 1 of each later question is a new question
        # (as in real use); run 2 repeats it exactly and is mostly cached, so it is reported apart.
        new_q = [r for r in rows if r["run"] == 1 and r["question"] > 1]
        repeat = [r for r in rows if r["run"] > 1]
        results[mode] = {
            "processor": processor, "cold": cold, "runs": rows,
            "new_question_wall_s": median([r["wall_s"] for r in new_q]),
            "new_question_prompt_tok_s": median([r["prompt_tok_s"] for r in new_q]),
            "repeat_wall_s": median([r["wall_s"] for r in repeat]),
            "cold_wall_s": cold["wall_s"],
            "cold_prompt_tok_s": cold["prompt_tok_s"],
            "median_wall_s": median([r["wall_s"] for r in rows]),
            "median_prompt_tok_s": median([r["prompt_tok_s"] for r in rows]),
            "median_answer_tok_s": median([r["answer_tok_s"] for r in rows]),
            "median_prompt_s": median([r["prompt_s"] for r in rows]),
            "median_answer_s": median([r["answer_s"] for r in rows]),
            "valid": sum(r["valid_json"] for r in rows), "total": len(rows),
            "gpu_util_peak": max(gs.util) if gs.util else None,
            "gpu_mem_peak_mb": max(gs.mem) if gs.mem else None,
        }
        print()
    unload(root, model)

    # Summary and files
    stamp = datetime.now().strftime("%Y-%m-%d_%H-%M")
    out_dir = APP_DIR / "benchmarks"
    out_dir.mkdir(exist_ok=True)
    report = {"system": info, "questions": questions, "results": results, "when": stamp}
    (out_dir / f"benchmark_{stamp}.json").write_text(json.dumps(report, indent=2), encoding="utf-8")

    lines = [f"# XProtect Assistant model benchmark, {stamp}", "",
             f"- App {info['app_version']}, model `{model}`, Ollama {version}",
             f"- CPU: {info.get('cpu')} ({info.get('logical_cpus')} logical), RAM {info.get('ram_gb', '?')} GB",
             f"- GPU: {info['gpu']}",
             f"- {len(questions)} questions x {args.runs} runs per mode, the app's real system prompt, "
             "thinking off, JSON format, 16k context", "",
             "| Measure (medians) | " + " | ".join(m.upper() for m in results) + (" | GPU uplift |" if len(results) == 2 else " |"),
             "|---|" + "---|" * len(results) + ("---|" if len(results) == 2 else "")]

    def row(label, key, unit, higher_is_better):
        vals = [results[m].get(key) for m in results]
        cells = [f"{v} {unit}" if v is not None else "-" for v in vals]
        up = ""
        if len(vals) == 2 and all(vals) and "gpu" in results and "cpu" in results:
            g, c = results["gpu"][key], results["cpu"][key]
            factor = (g / c) if higher_is_better else (c / g)
            up = f" {factor:.1f}x |"
        return f"| {label} | " + " | ".join(cells) + (" |" + up if up else " |")

    lines += [row("First answer (model load + uncached prompt)", "cold_wall_s", "s", False),
              row("New question (typical use)", "new_question_wall_s", "s", False),
              row("Exact repeat (prompt reused)", "repeat_wall_s", "s", False),
              row("Prompt reading speed, uncached", "cold_prompt_tok_s", "tok/s", True),
              row("Answer writing speed", "median_answer_tok_s", "tok/s", True)]
    lines.append("| Where the model ran | " + " | ".join(results[m]["processor"] for m in results) + (" | |" if len(results) == 2 else " |"))
    lines.append("| Valid replies | " + " | ".join(f"{results[m]['valid']}/{results[m]['total']}" for m in results) + (" | |" if len(results) == 2 else " |"))
    if "gpu" in results and results["gpu"]["gpu_util_peak"] is not None:
        lines += ["", f"Peak GPU use during the GPU runs: {results['gpu']['gpu_util_peak']}%, "
                      f"{results['gpu']['gpu_mem_peak_mb']} MB GPU memory."]
    md = "\n".join(lines) + "\n"
    (out_dir / f"benchmark_{stamp}.md").write_text(md, encoding="utf-8")
    print(md)
    print(f"Saved: {out_dir / f'benchmark_{stamp}.md'} and .json")
    return 0


if __name__ == "__main__":
    sys.exit(main())
