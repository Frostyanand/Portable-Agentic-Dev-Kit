@echo off
setlocal
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\jarvis-run-task.ps1" %*
endlocal
