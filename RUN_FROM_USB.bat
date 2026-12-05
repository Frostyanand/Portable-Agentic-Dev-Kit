@echo off
setlocal
title Portable Ollama AI Kit - Plain Chat (USB Mode)
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\launcher.ps1" -Mode "USB" -LaunchTarget "Chat" %*

if errorlevel 1 (
    echo.
    echo Launcher encountered an error.
    pause
)
endlocal
