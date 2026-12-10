@echo off
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\run-lan-easy.ps1" -NodeId 2
if errorlevel 1 pause
