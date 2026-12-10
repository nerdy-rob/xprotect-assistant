# Local model performance: GPU vs CPU

How fast the AI chat answers with a local model (Ollama) depends almost entirely on whether a graphics card
does the work. This page records measured results so you can size a machine. Quick reports and quick
actions never use the model and run the same everywhere.

## How it was measured

`tools\benchmark.py` (run from the app folder with `.venv\Scripts\python tools\benchmark.py`) sends the app's
real requests to Ollama: the same system prompt the app builds (rules, the MilestonePSTools command index and
the command docs for the question, about 4,900 to 5,500 tokens), "thinking" off, the app's JSON reply format
and a 16k context. Four questions from the lab tests, two runs each, first with the GPU and then with the GPU
switched off (`num_gpu = 0`) on the same machine, so the only difference is the graphics card. Timings are
Ollama's own.

Three numbers matter in use:

- **First answer**: the model loads, then reads the whole prompt. This is what you wait for after the app or
  Ollama starts, or after the model was unloaded (Ollama unloads it after 30 minutes without a question).
- **New question**: the typical case. The app's prompt is rebuilt for each question, so it is read again.
- **Exact repeat**: the same question again; Ollama reuses its earlier reading of the prompt, so only the
  answer is written. Shown for completeness; it is not typical.

## Results: NVIDIA Tesla T4, `qwen3.5:4b`

Lab VM "BC-Process": AMD EPYC 7V12 (4 logical processors), 28 GB RAM, NVIDIA Tesla T4 (16 GB, driver 572.61),
Windows, Ollama 0.40.21, app 1.1.1. Benchmark run 2026-12-10.

| Measure (median) | GPU | CPU only | GPU uplift |
|---|---|---|---|
| First answer (load + uncached prompt + answer) | 10.6 s | 151.8 s | **14x** |
| New question | 9.2 s | 148.9 s | **16x** |
| Exact repeat | 6.0 s | 34.5 s | 6x |
| Reading the prompt (uncached) | ~1,810 tokens/s | 42.9 tokens/s | **42x** |
| Writing the answer | 59.3 tokens/s | 7.6 tokens/s | 8x |
| Valid replies | 8/8 | 8/8 | |

GPU use peaked at 100% and 4.3 GB of the T4's 16 GB memory, so there is room for a larger model.

What it means: on this CPU a question takes about two and a half minutes, almost all of it reading the
app's 5,000-token prompt (43 tokens a second). The T4 reads the same prompt in under 3 seconds, and writes
the answer 8 times faster, so a typical question comes back in under 10 seconds. The quality of the answers
is the same in both modes (same model); only the wait changes.

Earlier, on a 4-core, 5 GB CPU-only lab VM with the smaller `qwen3.5:2b`, a question took about 4.5 minutes
and a follow-up about 8 minutes (measured in the app, before the 1.1.1 speed fixes).

## Sizing guidance

- **No graphics card**: usable for occasional questions if you can wait 2 to 5 minutes. Quick reports are the
  practical way to use the app on such machines; a cloud model (`AI_PROVIDER=anthropic` or `openai`) answers
  in seconds.
- **NVIDIA GPU with 8 GB or more**: `qwen3.5:4b` answers in about 10 seconds. With 16 GB, larger models fit
  entirely on the card (see below).
- Keep the whole model on the GPU. When a model does not fit, Ollama splits it between GPU and CPU and the
  speed falls towards the CPU numbers.

Run the benchmark on your own hardware the same way; it saves a Markdown and JSON report in `benchmarks\`.
