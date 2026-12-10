"""Checks for the read-only safety check (classify_script). Run from the app folder:
    .venv\\Scripts\\python tests\\test_safety.py
Each case says whether the script must be held for approval (True) or may run on its own (False)."""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))
import main  # noqa: E402

LAB_SAVE = """Import-Module MilestonePSTools; Connect-Vms -Name 'X' -AcceptEula | Out-Null
# Retrieve the camera's configuration item directly
$cameraConfig = Get-ConfigurationItem -Kind 'Camera' -Name 'Corridor'
# Update the description property directly on the configuration object
$cameraConfig.Description = 'test from assistant'
try { $cameraConfig.Save() } catch { exit 1 }
"""

CASES = [
    ("comment with apostrophe hides a Save (found on the lab)", LAB_SAVE, True),
    ("helper function defined in the script, read-only",
     "function Test-Thing($a) { return $false }\nGet-VmsCamera | Where-Object { Test-Thing $_ }", False),
    ("plain read", "Get-VmsCamera | Select-Object Name, Description | Format-Table", False),
    ("apostrophe in comment, then Set-", "# the camera's name\nGet-VmsCamera | Set-VmsCamera -Description 'x'", True),
    ("escaped quote in a string, then Set-", "$a = 'it''s'; Set-VmsCamera -Description 'x'", True),
    ("block comment with apostrophe", "<# don't #>\n$c = Get-VmsCamera; $c.Description = 'x'; $c.Save()", True),
    ("single-quoted here-string is text", "$t = @'\nSet-VmsCamera won't run\n'@\nGet-VmsCamera", False),
    ("subexpression in a double-quoted string runs", 'Write-Host "$(Remove-VmsCamera -Camera $c)"', True),
    ("command name inside a single-quoted string", "Write-Host 'Remove-VmsCamera is dangerous'", False),
    ("Verb-Noun words inside a double-quoted message", 'Write-Host "User-defined Events: $n"', False),
    ("backtick-escaped quote, then Save", 'Write-Host "say `"hi`" it\'s"; $c.Save()', True),
    ("CSV into the output folder", "$p = Join-Path $env:XPA_OUT_DIR 'a.csv'\nGet-VmsCamera | Export-Csv -Path $p", False),
    ("CSV anywhere else", "Get-VmsCamera | Export-Csv -Path 'C:\\x.csv'", True),
    ("chart file into the output folder, double-quoted path (found on the lab)",
     'Set-Content -Path "$env:XPA_OUT_DIR\\cameras_per_port.chart.json" -Value $j -Encoding UTF8', False),
    ("double-quoted output path with a subexpression",
     'Set-Content -Path "$env:XPA_OUT_DIR\\$(Remove-VmsCamera -Camera $c)" -Value 1', True),
    ("double-quoted path elsewhere", 'Set-Content -Path "C:\\Windows\\x.txt" -Value 1', True),
    ("variable from double-quoted output path", '$p = "$env:XPA_OUT_DIR\\a.csv"\nGet-VmsCamera | Export-Csv -Path $p', False),
    ("output-folder variable reassigned elsewhere",
     "$p = Join-Path $env:XPA_OUT_DIR 'a.csv'\n$p = 'C:\\Windows\\a.csv'\nGet-VmsCamera | Export-Csv -Path $p", True),
]


def main_() -> int:
    failures = 0
    for name, code, must_hold in CASES:
        reasons = main.classify_script(code)
        ok = bool(reasons) == must_hold
        failures += not ok
        print(("ok    " if ok else "FAIL  ") + name + (f"  {reasons}" if reasons else ""))
    used = main._used_params(LAB_SAVE)
    if "Kind" not in used.get("Get-ConfigurationItem", set()):
        failures += 1
        print("FAIL  parameter check must see Get-ConfigurationItem -Kind behind the comment")
    else:
        print("ok    parameter check sees parameters behind a comment with an apostrophe")
    print(f"{len(CASES) + 1 - failures} passed, {failures} failed")
    return 1 if failures else 0


if __name__ == "__main__":
    sys.exit(main_())
