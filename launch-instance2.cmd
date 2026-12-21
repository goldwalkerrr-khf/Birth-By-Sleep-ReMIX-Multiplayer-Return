@echo off
rem Starts a second, sandboxed copy of Birth by Sleep for two-player testing on this PC (see scripts\launch-instance2.ps1).
rem Runs the PowerShell script with the execution policy bypassed for this one run; system settings are not changed.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\launch-instance2.ps1" %*
if errorlevel 1 pause
