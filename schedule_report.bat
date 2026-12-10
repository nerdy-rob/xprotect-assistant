@echo off
REM Runs a quick report on a schedule. Examples:
REM   schedule_report.bat -Report health -At 07:30 -Every Weekdays
REM   schedule_report.bat -List
REM   schedule_report.bat -Report health -Remove
cd /d "%~dp0"
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0schedule_report.ps1" %*
