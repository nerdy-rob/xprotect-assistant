#!/usr/bin/env bash
# Builds the model that ships inside the installer. Runs in GitHub Actions only: users never need Python.
#   tools/build_model.sh <output folder>
# Converts Qwen3-1.7B to ONNX with int4 weights for ONNX Runtime GenAI (DirectML, which also runs on the processor).
set -euo pipefail
OUT="${1:-model}"
MODEL_ID="${MODEL_ID:-Qwen/Qwen3-1.7B}"
# The converter must be the same version as the runtime the app uses (the NuGet package in the .csproj),
# or the app cannot read the model's settings file.
GENAI_VERSION="${GENAI_VERSION:-$(grep -oP 'OnnxRuntimeGenAI\.DirectML" Version="\K[^"]+' "$(dirname "$0")/../src/XProtectAssistant/XProtectAssistant.csproj")}"
echo "Model $MODEL_ID, onnxruntime-genai $GENAI_VERSION"
python -m pip install --quiet --upgrade pip
python -m pip install --quiet torch --index-url https://download.pytorch.org/whl/cpu
python -m pip install --quiet "onnxruntime-genai==$GENAI_VERSION" onnxruntime onnx onnx_ir transformers huggingface_hub sentencepiece
# The model is public: download it without a Hugging Face token, then convert from the local copy.
python -c "import sys; from huggingface_hub import snapshot_download; snapshot_download(sys.argv[1], local_dir='hf_model', token=False)" "$MODEL_ID"
python -m onnxruntime_genai.models.builder -m "$MODEL_ID" -i hf_model -o "$OUT" -p int4 -e dml -c hf_cache --extra_options hf_token=false
python - "$OUT" "$MODEL_ID" <<'PY'
import shutil, sys
out, model_id = sys.argv[1], sys.argv[2]
shutil.copy("hf_model/LICENSE", f"{out}/LICENSE.txt")
open(f"{out}/model_name.txt", "w").write(model_id.split("/")[-1] + " int4\n")
PY
rm -rf hf_cache hf_model
ls -la "$OUT"
du -sh "$OUT"
