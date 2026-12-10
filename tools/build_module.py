"""Builds the PowerShell Gallery module in dist-module\\XProtectAssistant.

    python tools\\build_module.py

The module is the two files in module\\ plus a copy of the app in an "app" folder. The module version is
taken from the VERSION file. Then publish with tools\\publish_module.ps1 (see docs\\PUBLISHING.md).
"""
from __future__ import annotations

import re
import shutil
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parent.parent
OUT = ROOT / "dist-module" / "XProtectAssistant"

# Folders and files that are not part of the app: local environments, build output, personal settings and
# logs, the module sources themselves, and data/reference (lab reference files with camera logins, not used by
# the app at run time).
SKIP_DIRS = {".git", ".github", ".venv", ".venv-build", "build", "dist", "dist-module", "__pycache__",
             "benchmarks", "module"}
SKIP_PATHS = {"data/reference", "docs/images", "tools/build_module.py", "tools/publish_module.ps1"}
SKIP_FILES = {".env", ".gitignore", "install.log", "scheduled_undo.json"}
SKIP_SUFFIXES = {".spec", ".pyc", ".log", ".zip", ".exe"}
# NuGet packages leave out files whose names start with a dot, so these ship under another name and
# Install-XProtectAssistant puts the dot back.
RENAME = {".env.example": "env.example"}
# Files the app cannot start without; the build fails if one is missing.
REQUIRED = ["main.py", "reports.py", "launcher.py", "requirements.txt", "VERSION", "install.ps1", "install.bat",
            "start.bat", "static/index.html", "data/commands_index.json", "data/commands_docs.json",
            "data/reference_examples.json", ".env.example", "LICENSE"]


def app_files() -> list[Path]:
    files = []
    for path in sorted(ROOT.rglob("*")):
        if not path.is_file():
            continue
        rel = path.relative_to(ROOT)
        parts = rel.parts
        rel_posix = rel.as_posix()
        if any(p in SKIP_DIRS for p in parts[:-1]):
            continue
        if any(rel_posix == s or rel_posix.startswith(s + "/") for s in SKIP_PATHS):
            continue
        if rel.name in SKIP_FILES or path.suffix.lower() in SKIP_SUFFIXES:
            continue
        files.append(rel)
    return files


def main() -> int:
    version = (ROOT / "VERSION").read_text(encoding="utf-8").strip()
    if not re.fullmatch(r"\d+\.\d+\.\d+", version):
        print(f"VERSION must look like 1.2.3, not {version!r}")
        return 1
    missing = [r for r in REQUIRED if not (ROOT / r).is_file()]
    if missing:
        print("Missing app files: " + ", ".join(missing))
        return 1

    if OUT.exists():
        shutil.rmtree(OUT)
    (OUT / "app").mkdir(parents=True)

    manifest = (ROOT / "module" / "XProtectAssistant.psd1").read_text(encoding="utf-8")
    manifest, n = re.subn(r"(ModuleVersion\s*=\s*)'[^']*'", rf"\g<1>'{version}'", manifest)
    if n != 1:
        print("Could not find ModuleVersion in module\\XProtectAssistant.psd1")
        return 1
    # Windows PowerShell 5.1 reads .psd1/.psm1 files without a BOM as the system code page, so write them
    # with one (utf-8-sig) to keep any non-ASCII characters intact.
    (OUT / "XProtectAssistant.psd1").write_text(manifest, encoding="utf-8-sig")
    psm1 = (ROOT / "module" / "XProtectAssistant.psm1").read_text(encoding="utf-8")
    (OUT / "XProtectAssistant.psm1").write_text(psm1, encoding="utf-8-sig")

    count = 0
    for rel in app_files():
        name = RENAME.get(rel.name, rel.name)
        dest = OUT / "app" / rel.parent / name
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copy2(ROOT / rel, dest)
        count += 1

    dotted = [p.relative_to(OUT).as_posix() for p in OUT.rglob("*") if p.name.startswith(".")]
    if dotted:
        print("These would be dropped from the package (names start with a dot): " + ", ".join(dotted))
        return 1

    size = sum(p.stat().st_size for p in OUT.rglob("*") if p.is_file())
    print(f"Built XProtectAssistant {version}: {count} app files, {size / 1024 / 1024:.1f} MB in {OUT}")
    return 0


if __name__ == "__main__":
    sys.exit(main())
