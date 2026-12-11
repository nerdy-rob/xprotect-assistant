"""Records what the Python app answers for a set of inputs, so the .NET port can be tested for the same answers.

    PYTHONPATH=<stubs> python tools/make_golden.py   ->  tests/data/golden.json
"""
import json
import os
import sys

ROOT = os.path.dirname(os.path.dirname(os.path.abspath(__file__)))
sys.path.insert(0, ROOT)
import main  # noqa: E402
import reports  # noqa: E402

cases = json.load(open(os.path.join(ROOT, "tests", "data", "safety_cases.json"), encoding="utf-8"))
scripts = [c["code"] for c in cases] + [
    "Get-VmsCamera | Where-Object Name -like '*door*' | Format-Table Name, Enabled -AutoSize | Out-String -Width 200",
    "$cams = Get-VmsCamera; foreach ($c in $cams) { $c.Enabled = $false; $c.Save() }",
    "Invoke-Expression 'Get-VmsCamera'",
    "[System.IO.File]::WriteAllText('C:\\x', 'y')",
    "[guid]::NewGuid(); [math]::Round(1.5); Get-VmsCamera",
    "& 'C:\\x.exe'",
    "Get-VmsCamera > C:\\out.txt",
    "Get-VmsHardwarePassword",
    "Remove-VmsCamera -Camera $c -Confirm:$false",
    "Start-Process notepad",
    "$x = Get-VmsCamera; $x.Name = 'new'",
    "Get-VmsCamera | ForEach-Object { $_.Name }",
    "Get-VmsDeviceStatus | Where-Object { $_.Error } | Select-Object -First 5",
    "New-Item -Path C:\\temp -ItemType Directory",
    "Get-Date; (Get-Date).AddDays(-1)",
    "@\"\nRemove-VmsCamera\n\"@\nGet-VmsCamera",
    "Write-Host \"Done: $($cam.Name) is now $(if ($x) {'on'} else {'off'})\"",
    "Get-ConfigurationItem -Path $p | Set-ConfigurationItemProperty -Key 'Enabled' -Value 'False'",
    "$ErrorActionPreference = 'Stop'\n$cam = Get-VmsCamera -Id 'x'\n$cam | Set-VmsCamera -Enabled $false",
    "Get-VmsCamera | Export-Csv -Path (Join-Path $env:XPA_OUT_DIR 'cams.csv') -NoTypeInformation",
    "$f = Join-Path $env:XPA_OUT_DIR 'a.png'; Get-Snapshot -Camera $c -Live -Save -Path $env:XPA_OUT_DIR",
]
questions = [
    "show me the camera report", "which cameras are offline", "status of the recording servers", "any failover?",
    "show open alarms", "list the alarms", "audit log", "who logged in today", "is the retention being met",
    "how long are we keeping video", "evidence locks", "show bookmarks", "licence status", "who has admin access",
    "list basic users", "default passwords check", "hardware inventory", "firmware versions", "backup the configuration",
    "how many rules are there", "camera resolution breakdown", "how many cameras per manufacturer",
    "chart of storage usage", "recorder disk space", "change retention to 30 days", "delete the old cameras",
    "list every camera with its recording server and whether it is enabled", "hello", "what is the weather",
    "which cameras are on each recording server", "show the status of all recording servers",
    "how full are the archives", "show me a graph of recorder storage",
]
loose = [
    '{"explanation": "hi", "powershell_code": "Get-VmsCamera", "requires_approval": false}',
    '```json\n{"explanation": "x", "powershell_code": "", "requires_approval": true}\n```',
    'Sure! Here is the script:\n```powershell\nGet-VmsCamera | Format-Table\n```',
    'Just a plain answer with no JSON.',
    '{"explanation": "it said "hello" there", "powershell_code": "Get-VmsCamera\nFormat-Table", "requires_approval": false}',
    'prefix {"explanation":"a","powershell_code":"b","requires_approval":true} suffix',
    "{'explanation': 'single', 'powershell_code': 'Get-X', 'requires_approval': False}",
    '{"explanation": "line\nbreak", "powershell_code": "a", "requires_approval": false',
]
main.CONN.update(connected=True, profile="XProtectAssistant-vms", include_child_sites=False)
golden = {
    "classify": [{"code": s, "reasons": main.classify_script(s)} for s in scripts],
    "strip": [{"code": s, "out": main.strip_literals(s), "out_blank": main.strip_literals(s, blank_double=True)}
              for s in scripts],
    "unknown": [{"code": s, "out": main.find_unknown_commands(s)} for s in scripts + [
        "Get-VmsMadeUpThing | Set-VmsNothing", "New-VmsArchiveStorage -Name x"]],
    "used_params": [{"code": s, "out": {k: sorted(v) for k, v in main._used_params(s).items()}} for s in scripts],
    "match_report": [{"text": q, "out": reports.match_report(q)} for q in questions],
    "detailed": [{"text": q, "out": main.is_detailed_question(q)} for q in questions],
    "storage_change": [{"text": q, "out": main.wants_storage_change(q)} for q in questions + [
        "set the rentention on the archive to 7 days", "create a new storage profile called temp",
        "increase storage to 500 GB for 30 days"]],
    "relevant_commands": [{"text": q, "out": main.relevant_commands(q)} for q in questions],
    "loose": [{"text": t, "out": main.parse_json_loose(t)} for t in loose],
    "preamble": main.current_preamble(),
    "ensure_preamble": [{"code": c, "out": main.ensure_preamble(c)} for c in [
        "Get-VmsCamera", "```powershell\nGet-VmsCamera\n```", main.current_preamble() + "\nGet-VmsCamera", "",
        "Import-Module MilestonePSTools; Connect-Vms -Name 'XProtectAssistant-vms' -AcceptEula | Out-Null\nGet-X"]],
    "server": [],
    "report_inputs": [],
    "system_prompt_len": len(main.build_system_prompt("set the retention on storage for camera Corridor")),
}
for raw in ["vms", "http://vms", "HTTPS://Vms.lab.local/", "rc-ms-01", "10.0.0.4", "ftp://x", "bad host!"]:
    try:
        golden["server"].append({"in": raw, "out": main.normalize_server(raw), "profile": main.profile_for(main.normalize_server(raw))})
    except Exception as e:
        golden["server"].append({"in": raw, "error": getattr(e, "status_code", 0)})
for rid, params in [("health", {}), ("enable_camera", {"camera": "11111111-2222-3333-4444-555555555555", "state": "Disable", "undo": "60"}),
                    ("enable_camera", {"camera": "not-a-guid", "state": "Disable"}), ("log", {}),
                    ("sc_view", {"group": "Ops", "view": "Bob's view", "url": "http://10.0.0.31:8000"}),
                    ("evidence_add", {"camera": "11111111-2222-3333-4444-555555555555", "from": "2026-12-10T10:00", "to": "2026-12-10 11:00", "header": "Test"})]:
    try:
        line, shown = main.report_inputs(rid, params)
        golden["report_inputs"].append({"id": rid, "params": params, "line": line, "shown": shown})
    except Exception as e:
        golden["report_inputs"].append({"id": rid, "params": params, "error": getattr(e, "status_code", 0)})
with open(os.path.join(ROOT, "tests", "data", "golden.json"), "w", encoding="utf-8", newline="\n") as f:
    json.dump(golden, f, indent=1, ensure_ascii=False)
print({k: len(v) if isinstance(v, list) else v for k, v in golden.items()})
