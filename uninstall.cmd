@echo off
rem Runs scripts\uninstall.ps1 with the execution policy bypassed for this one run; system settings are not changed.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\uninstall.ps1" %*
pause
