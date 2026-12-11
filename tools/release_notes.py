"""Prints the CHANGELOG.md section for one version, for the GitHub release text.

    python tools/release_notes.py 2.0.1 > notes.md

Exits with an error if CHANGELOG.md has no "## 2.0.1" heading or the section is empty,
so a release cannot go out without notes.
"""
import os
import re
import sys

version = sys.argv[1] if len(sys.argv) > 1 else ""
if not re.fullmatch(r"\d+\.\d+\.\d+", version):
    sys.exit(f"Version '{version}' is not in the form 2.0.1")
path = os.path.join(os.path.dirname(os.path.dirname(os.path.abspath(__file__))), "CHANGELOG.md")
text = open(path, encoding="utf-8").read()
m = re.search(rf"^## {re.escape(version)}(?![\d.])[^\n]*\n(.*?)(?=^## |\Z)", text, re.M | re.S)
if not m or not m.group(1).strip():
    sys.exit(f"CHANGELOG.md has no notes under a '## {version}' heading. Add them before releasing.")
print(m.group(1).strip())
