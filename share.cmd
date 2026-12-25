@echo off
rem Makes a ZIP of this MirageNet for another PC or another player (see scripts\share.ps1). Changes nothing on this PC.
rem Runs the PowerShell script with the execution policy bypassed for this one run; system settings are not changed.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\share.ps1" %*
pause
