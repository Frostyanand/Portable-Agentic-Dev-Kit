@echo off
setlocal
title Portable Agentic Dev Kit - Cloud API and Waterfall Router Config
cd /d "%~dp0"

powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\cloud-launcher.ps1" -OpenGuiOnly %*

if errorlevel 1 (
    echo.
    echo Cloud Config GUI encountered an error.
    pause
)
endlocal
