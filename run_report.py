"""Run a quick report without the browser and save the result, for Windows Task Scheduler.

    .venv\\Scripts\\python.exe run_report.py health
    .venv\\Scripts\\python.exe run_report.py retention --param recorder=<recording server id>
    .venv\\Scripts\\python.exe run_report.py --list

Each run makes a folder (Documents\\XProtect Assistant\\Reports\\Scheduled\\<report>_<date>) with
report.html (the text and charts, printable), output.txt and any CSV or zip files the report made.
It connects with a saved connection profile: the most recent one, or --profile. Run it as the same
Windows user that connected in the app, because profiles are stored per user.

schedule_report.ps1 registers this as a scheduled task. Reports that change XProtect cannot be run
from here: they always need someone to approve them in the app.
"""
from __future__ import annotations

import argparse
import html
import os
import shutil
import sys
from datetime import datetime
from pathlib import Path

import main
from main import APP_VERSION, CONN, DOWNLOAD_DIR, REPORTS, load_recent, run_report


def documents_dir() -> Path:
    if os.name == "nt":
        try:
            import ctypes
            from ctypes import wintypes
            buf = ctypes.create_unicode_buffer(wintypes.MAX_PATH)
            ctypes.windll.shell32.SHGetFolderPathW(None, 5, None, 0, buf)  # CSIDL_PERSONAL = Documents
            if buf.value:
                return Path(buf.value)
        except Exception:
            pass
    return Path.home() / "Documents"


def fmt(v: float | None) -> str:
    if v is None:
        return "?"
    return f"{round(v):,}" if v >= 100 else f"{v:,.1f}".rstrip("0").rstrip(".")


def chart_html(c: dict) -> str:
    e = html.escape
    unit = (" " + c["unit"]) if c.get("unit") else ""
    out = [f'<figure class="chart"><h3>{e(c["title"])}</h3>']
    items = c["items"]
    if c["kind"] == "capacity":
        known = [i for i in items if i.get("used") is not None and i.get("total")]
        used = sum(i["used"] for i in known)
        total = sum(i["total"] for i in known)
        if known:
            out.append(f'<p class="sum">{fmt(used)} of {fmt(total)}{e(unit)} used overall ({round(100 * used / total)}%)</p>')
    peak = max([i.get("value") or 0 for i in items] + [0]) or 1
    group = None
    for i in items:
        if i.get("group") and i["group"] != group:
            group = i["group"]
            out.append(f'<div class="grp">{e(group)}</div>')
        label = e(i["label"]) + (f'<small>{e(i["detail"])}</small>' if i.get("detail") else "")
        if c["kind"] == "capacity":
            if i.get("used") is None or not i.get("total"):
                bar, cls, val = 0, "", ("used unknown" if i.get("used") is None else f'{fmt(i["used"])}{unit} used, no limit')
            else:
                pct = 100 * i["used"] / i["total"]
                bar, cls = min(100, pct), ("full" if pct >= 90 else "warn" if pct >= 75 else "")
                val = f'{fmt(i["used"])} of {fmt(i["total"])}{unit} ({round(pct)}%)'
        else:
            v = i.get("value") or 0
            bar, cls = 100 * max(0, v) / peak, ""
            val = fmt(v) + (unit.rstrip("s") if v == 1 else unit)
        out.append(f'<div class="row"><div class="lab">{label}</div><div class="track"><div class="fill {cls}" '
                   f'style="width:{bar:.1f}%"></div></div><div class="val {cls}">{e(val)}</div></div>')
    for n in c.get("notes") or []:
        out.append(f'<p class="note">{e(n)}</p>')
    out.append("</figure>")
    return "".join(out)


def page_html(title: str, explanation: str, server: str, when: datetime, result: dict) -> str:
    e = html.escape
    charts = "".join(chart_html(c) for c in result.get("charts") or [])
    files = "".join(f"<li>{e(f['name'])}</li>" for f in result.get("files") or [])
    images = "".join(f'<figure class="img"><img src="data:{e(i["mime"])};base64,{i["data"]}" alt="{e(i["label"])}">'
                     f'<figcaption>{e(i["label"])}</figcaption></figure>' for i in result.get("images") or [])
    text = (result.get("stdout") or "").strip()
    err = (result.get("stderr") or "").strip()
    return f"""<!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>{e(title)} {when:%Y-%m-%d %H:%M}</title>
<style>
body {{ font: 14px/1.5 "Segoe UI", system-ui, sans-serif; color: #081927; margin: 28px 32px; }}
h1 {{ font-size: 22px; margin: 0 0 4px; border-top: 4px solid #0c62ad; padding-top: 10px; }}
.meta {{ color: #56636b; margin: 0 0 6px; }} .lead {{ margin: 8px 0 16px; }}
.chart {{ border: 1px solid #ced3d7; border-radius: 6px; margin: 14px 0; padding: 12px 16px; break-inside: avoid; }}
.chart h3 {{ margin: 0 0 8px; font-size: 15px; }} .sum, .note {{ color: #56636b; font-size: 13px; margin: 4px 0; }}
.grp {{ color: #56636b; font-weight: 600; font-size: 13px; margin: 10px 0 4px; }}
.row {{ display: grid; grid-template-columns: 30% 1fr 13rem; gap: 12px; align-items: center; margin: 5px 0; }}
.lab small {{ display: block; color: #56636b; font-size: 12px; }}
.track {{ height: 13px; background: #f7f7f7; border: 1px solid #ced3d7; border-radius: 4px; overflow: hidden; }}
.fill {{ height: 100%; background: #0c62ad; -webkit-print-color-adjust: exact; print-color-adjust: exact; }}
.fill.warn {{ background: #f2b600; }} .fill.full {{ background: #e52343; }}
.val {{ text-align: right; font-size: 13px; white-space: nowrap; }} .val.full {{ color: #e52343; }}
pre {{ white-space: pre-wrap; word-break: break-word; font: 11px/1.45 Consolas, monospace; background: #f7f7f7;
      border: 1px solid #ced3d7; border-radius: 4px; padding: 10px 12px; }}
pre.err {{ color: #b0172f; }}
.imgs {{ display: grid; grid-template-columns: repeat(auto-fill, minmax(260px, 1fr)); gap: 12px; }}
.img {{ margin: 0; break-inside: avoid; }} .img img {{ width: 100%; border: 1px solid #ced3d7; border-radius: 4px; }}
.img figcaption {{ font-size: 12px; color: #56636b; }}
</style></head><body>
<h1>{e(title)}</h1>
<p class="meta">{e(server)} &middot; {when:%Y-%m-%d %H:%M} &middot; XProtect Assistant {e(APP_VERSION)}</p>
<p class="lead">{e(explanation)}</p>
{charts}
{f'<div class="imgs">{images}</div>' if images else ""}
{f"<p>Files saved with this report:</p><ul>{files}</ul>" if files else ""}
{f"<pre>{e(text)}</pre>" if text else ""}
{f'<pre class="err">{e(err)}</pre>' if err else ""}
</body></html>"""


def main_cli() -> int:
    ap = argparse.ArgumentParser(description="Run an XProtect Assistant quick report and save the result.")
    ap.add_argument("report", nargs="?", help="report id (see --list)")
    ap.add_argument("--list", action="store_true", help="list the reports that can run from here")
    ap.add_argument("--profile", help="connection profile to use (default: the most recent one)")
    ap.add_argument("--out", help="folder for the results (default: Documents\\XProtect Assistant\\Reports\\Scheduled)")
    ap.add_argument("--param", action="append", default=[], metavar="NAME=VALUE", help="report input, repeatable")
    a = ap.parse_args()

    runnable = {k: v for k, v in REPORTS.items() if not v.get("changes")}
    if a.list or not a.report:
        for k, v in runnable.items():
            extra = ", ".join(f'{p["name"]} ({p["type"]})' for p in v.get("params", []))
            print(f"{k:16} {v['label']}" + (f"   inputs: {extra}" if extra else ""))
        return 0
    if a.report not in REPORTS:
        print(f"Unknown report '{a.report}'. Use --list to see them.", file=sys.stderr)
        return 2
    if a.report not in runnable:
        print(f"'{a.report}' changes XProtect, so it only runs from the app after someone approves it.", file=sys.stderr)
        return 2

    recent = load_recent()
    entry = next((r for r in recent if r["profile"] == a.profile), None) if a.profile else (recent[0] if recent else None)
    if a.profile and not entry:
        entry = {"profile": a.profile, "server": "", "name": a.profile}
    if not entry:
        print("No saved connection. Connect once in the app (as this Windows user), or pass --profile.", file=sys.stderr)
        return 2
    CONN.update(connected=True, profile=entry["profile"], server=entry.get("server", ""),
                name=entry.get("name") or entry.get("server") or entry["profile"],
                include_child_sites=bool(entry.get("include_child_sites")))

    params = {}
    for item in a.param:
        k, _, v = item.partition("=")
        params[k.strip()] = v.strip()
    try:
        data = run_report(a.report, params)
    except main.HTTPException as e:
        print(f"Invalid input: {e.detail}", file=sys.stderr)
        return 2

    result = data["result"]
    when = datetime.now()
    folder = Path(a.out) if a.out else documents_dir() / "XProtect Assistant" / "Reports" / "Scheduled"
    folder = folder / f"{a.report}_{when:%Y-%m-%d_%H-%M}"
    folder.mkdir(parents=True, exist_ok=True)
    (folder / "output.txt").write_text((result.get("stdout") or "") + ("\nERRORS:\n" + result["stderr"] if result.get("stderr") else ""),
                                       encoding="utf-8")
    import base64
    for n, im in enumerate(result.get("images") or [], 1):
        ext = ".png" if "png" in im.get("mime", "") else ".jpg"
        safe = "".join(ch if ch.isalnum() or ch in " ._-()" else "_" for ch in im.get("label", ""))[:80].strip()
        (folder / f"image_{n:02d}{(' ' + safe) if safe else ''}{ext}").write_bytes(base64.b64decode(im["data"]))
    for f in result.get("files") or []:
        fid = f["url"].split("/")[3]
        src = DOWNLOAD_DIR / fid / f["name"]
        if src.is_file():
            shutil.copy2(src, folder / f["name"])
    title = data["report_label"] + (f" ({', '.join(data['inputs'])})" if data.get("inputs") else "")
    (folder / "report.html").write_text(page_html(title, data["explanation"], CONN["name"], when, result), encoding="utf-8")
    ok = result.get("exit_code") == 0 and not result.get("timed_out")
    print(f"{'Saved' if ok else 'Finished with errors, saved'}: {folder}")
    return 0 if ok else 1


if __name__ == "__main__":
    sys.exit(main_cli())
