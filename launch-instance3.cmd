@echo off
rem Starts a third, sandboxed copy of Birth by Sleep, for testing with three players on this PC (see scripts\launch-instance2.ps1).
rem Runs the PowerShell script with the execution policy bypassed for this one run; system settings are not changed.
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\launch-instance2.ps1" -Instance 3 %*
if errorlevel 1 pause
