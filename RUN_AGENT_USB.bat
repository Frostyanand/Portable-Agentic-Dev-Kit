@echo off
setlocal
title Portable Ollama Agentic Coding Workstation (USB Mode)
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\launcher.ps1" -Mode "USB" -LaunchTarget "Agent" %*

if errorlevel 1 (
    echo.
    echo Agent launcher encountered an error.
    pause
)
endlocal
