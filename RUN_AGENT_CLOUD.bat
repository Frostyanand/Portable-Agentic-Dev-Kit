@echo off
setlocal
title Portable Agentic Dev Kit - Cloud Agentic Workstation (OpenCode)
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\cloud-launcher.ps1" %*

if errorlevel 1 (
    echo.
    echo Cloud Launcher encountered an error.
    pause
)
endlocal
