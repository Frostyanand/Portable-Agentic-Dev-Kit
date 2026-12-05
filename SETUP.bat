@echo off
title Portable Ollama & OpenCode Workstation - First-Time Setup
cd /d "%~dp0"
echo Starting Portable Ollama + OpenCode Setup...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\setup.ps1" %*
echo.
pause
