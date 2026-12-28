#!/usr/bin/env bash
# Converts the built-in model for its own release (model.yml). Runs in GitHub Actions only: users never need Python.
#   tools/build_model.sh <output folder>
# Converts the model to ONNX with int4 weights for ONNX Runtime GenAI (DirectML, which also runs on the processor).
#   MODEL_ID    the Hugging Face model to ship (the fine-tuned one, see training/)
#   MODEL_BASE  the model it was trained from: its architecture and licence apply
#   MODEL_NAME  the name the app shows
set -euo pipefail
OUT="${1:-model}"
MODEL_ID="${MODEL_ID:-Qwen/Qwen3-1.7B}"
MODEL_BASE="${MODEL_BASE:-Qwen/Qwen3-1.7B}"
MODEL_NAME="${MODEL_NAME:-${MODEL_ID##*/} int4}"
# The converter must be the same version as the runtime the app uses (the NuGet package in the .csproj),
# or the app cannot read the model's settings file.
GENAI_VERSION="${GENAI_VERSION:-$(grep -oP 'OnnxRuntimeGenAI\.DirectML" Version="\K[^"]+' "$(dirname "$0")/../src/XProtectAssistant/XProtectAssistant.csproj")}"
echo "Model $MODEL_ID, onnxruntime-genai $GENAI_VERSION"
python -m pip install --quiet --upgrade pip
python -m pip install --quiet torch --index-url https://download.pytorch.org/whl/cpu
python -m pip install --quiet "onnxruntime-genai==$GENAI_VERSION" onnxruntime onnx onnx_ir transformers huggingface_hub sentencepiece
# The model is public: download it without a Hugging Face token, then convert from the local copy.
python -c "import sys; from huggingface_hub import snapshot_download; snapshot_download(sys.argv[1], local_dir='hf_model', token=False)" "$MODEL_ID"
python -m onnxruntime_genai.models.builder -m "$MODEL_BASE" -i hf_model -o "$OUT" -p int4 -e dml -c hf_cache --extra_options hf_token=false
python - "$OUT" "$MODEL_BASE" "$MODEL_NAME" <<'PY'
import os, shutil, sys
from huggingface_hub import hf_hub_download
out, base, name = sys.argv[1:4]
# A fine-tuned model may not carry its own licence file; it is under the base model's licence.
lic = "hf_model/LICENSE" if os.path.exists("hf_model/LICENSE") else hf_hub_download(base, "LICENSE", token=False)
shutil.copy(lic, f"{out}/LICENSE.txt")
open(f"{out}/model_name.txt", "w").write(name + "\n")
PY
rm -rf hf_cache hf_model
ls -la "$OUT"
du -sh "$OUT"
