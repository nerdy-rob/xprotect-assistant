#!/usr/bin/env bash
# Builds the model that ships inside the installer. Runs in GitHub Actions only: users never need Python.
#   tools/build_model.sh <output folder>
# Converts Qwen3-1.7B to ONNX with int4 weights for ONNX Runtime GenAI (DirectML, which also runs on the processor).
set -euo pipefail
OUT="${1:-model}"
MODEL_ID="${MODEL_ID:-Qwen/Qwen3-1.7B}"
python -m pip install --quiet --upgrade pip
python -m pip install --quiet torch --index-url https://download.pytorch.org/whl/cpu
python -m pip install --quiet onnxruntime-genai onnxruntime onnx onnx_ir transformers huggingface_hub sentencepiece
python -m onnxruntime_genai.models.builder -m "$MODEL_ID" -o "$OUT" -p int4 -e dml -c hf_cache
python - "$OUT" "$MODEL_ID" <<'PY'
import shutil, sys
from huggingface_hub import hf_hub_download
out, model_id = sys.argv[1], sys.argv[2]
shutil.copy(hf_hub_download(model_id, "LICENSE"), f"{out}/LICENSE.txt")
open(f"{out}/model_name.txt", "w").write(model_id.split("/")[-1] + " int4\n")
PY
rm -rf hf_cache
ls -la "$OUT"
du -sh "$OUT"
