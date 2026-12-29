"""Packs and checks the AI model file that the app downloads. data/model.json describes it.

  python3 tools/model_package.py pack  <model folder> <file.zip>
  python3 tools/model_package.py check <file.zip>                  compare a zip with data/model.json
  python3 tools/model_package.py describe <model folder> <id> <file.zip>   print data/model.json for a new model
"""
import hashlib
import json
import pathlib
import re
import sys
import zipfile

ROOT = pathlib.Path(__file__).resolve().parent.parent


def sha256(stream):
    return hashlib.file_digest(stream, "sha256").hexdigest()


def engine_version():
    csproj = (ROOT / "src/XProtectAssistant/XProtectAssistant.csproj").read_text(encoding="utf-8")
    return re.search(r'OnnxRuntimeGenAI\.DirectML" Version="([^"]+)', csproj)[1]


def pack(folder, out):
    # Fixed dates, order and compression, so the same model gives the same zip.
    with zipfile.ZipFile(out, "w", zipfile.ZIP_DEFLATED, compresslevel=1) as z:
        for p in sorted(folder.iterdir()):
            info = zipfile.ZipInfo(p.name, (2026, 1, 1, 0, 0, 0))
            info.compress_type = zipfile.ZIP_DEFLATED
            info.file_size = p.stat().st_size
            with p.open("rb") as src, z.open(info, "w") as dst:
                while block := src.read(1 << 20):
                    dst.write(block)


def check(path):
    spec = json.loads((ROOT / "data/model.json").read_text(encoding="utf-8"))
    bad = [] if path.name == spec["url"].rsplit("/", 1)[1] else [f"the file name should be {spec['url'].rsplit('/', 1)[1]}"]
    if spec["genai"] != engine_version():
        bad.append(f"it was converted for OnnxRuntimeGenAI {spec['genai']} and the app uses {engine_version()} (make a new model: Actions > Model)")
    with zipfile.ZipFile(path) as z:
        names = {i.filename: i for i in z.infolist()}
        for f in spec["files"]:
            if f["name"] not in names:
                bad.append(f"{f['name']} is missing")
            elif names[f["name"]].file_size != f["size"] or sha256(z.open(f["name"])) != f["sha256"]:
                bad.append(f"{f['name']} differs")
    if bad:
        sys.exit("::error::The model file does not match data/model.json: " + "; ".join(bad))
    print(f"{path.name}: {path.stat().st_size:,} bytes, all {len(spec['files'])} files match data/model.json")


def describe(folder, model_id, zip_path):
    name = f"xprotect-assistant-model-{model_id}.zip"
    files = []
    for p in sorted(folder.iterdir()):
        with p.open("rb") as f:
            files.append({"name": p.name, "size": p.stat().st_size, "sha256": sha256(f)})
    print(json.dumps({
        "id": model_id,
        "name": (folder / "model_name.txt").read_text(encoding="utf-8").strip(),
        "genai": engine_version(),
        "url": f"https://github.com/nerdy-rob/xprotect-assistant/releases/download/model-{model_id}/{name}",
        "download_size": zip_path.stat().st_size,
        "files": files,
    }, indent=2))


if __name__ == "__main__":
    command, *rest = sys.argv[1:] or [""]
    if command == "pack" and len(rest) == 2:
        pack(pathlib.Path(rest[0]), pathlib.Path(rest[1]))
    elif command == "check" and len(rest) == 1:
        check(pathlib.Path(rest[0]))
    elif command == "describe" and len(rest) == 3:
        describe(pathlib.Path(rest[0]), rest[1], pathlib.Path(rest[2]))
    else:
        sys.exit(__doc__)
