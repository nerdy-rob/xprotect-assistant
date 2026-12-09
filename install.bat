@echo off
REM One-step setup: Python, MilestonePSTools, Ollama + local model, app packages.
REM Safe to run again; finished steps are skipped. Log: install.log
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0install.ps1" %*
