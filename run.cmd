@echo off
pwsh.exe -NoLogo -NoProfile -File "%~dp0scripts\Start-AssetEditorMCP.ps1" %*
if errorlevel 1 pause
