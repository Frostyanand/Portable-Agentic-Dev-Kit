@echo off
setlocal
title Diagnostic Check - Portable Ollama AI Kit
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\check.ps1"

echo.
pause
endlocal

