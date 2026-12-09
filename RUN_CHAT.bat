@echo off
setlocal
title Portable Ollama AI Kit - Plain Chat (Local SSD Mode)
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\launcher.ps1" -Mode "LOCAL" -LaunchTarget "Chat" %*

if errorlevel 1 (
    echo.
    echo Launcher encountered an error.
    pause
)
endlocal
