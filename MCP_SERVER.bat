@echo off
setlocal
set "KIT_ROOT=%~dp0"
if "%KIT_ROOT:~-1%"=="\" set "KIT_ROOT=%KIT_ROOT:~0,-1%"
"%KIT_ROOT%\agent\bin\portable-mcp.exe" --kit-root "%KIT_ROOT%" %*
