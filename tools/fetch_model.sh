#!/usr/bin/env bash
# Fetches the AI model file that data/model.json describes, for the build. Needs gh, jq and python3.
#   tools/fetch_model.sh <output folder>
# From the model's own release; the first model (ft1) comes out of the 2.1.0 installer until that release exists.
set -euo pipefail
cd "$(dirname "$0")/.."
OUT="${1:-model-zip}"
REPO="${GITHUB_REPOSITORY:-nerdy-rob/xprotect-assistant}"
id="$(jq -r .id data/model.json)"
file="$(basename "$(jq -r .url data/model.json)")"
mkdir -p "$OUT"
if gh release download "model-$id" --repo "$REPO" --pattern "$file" --dir "$OUT" --clobber; then exit 0; fi
if [ "$id" != ft1 ]; then
  echo "::error::Release model-$id has no $file. Make it first: Actions > Model > Run workflow."; exit 1
fi
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
command -v msiextract >/dev/null || { sudo apt-get update -q; sudo apt-get install -y -q msitools; }
gh release download v2.1.0 --repo "$REPO" --pattern '*.msi' --dir "$work"
msiextract -C "$work/x" "$work"/*.msi >/dev/null
python3 tools/model_package.py pack "$(dirname "$(find "$work/x" -name genai_config.json)")" "$OUT/$file"
