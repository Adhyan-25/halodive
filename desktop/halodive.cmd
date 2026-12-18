@echo off
powershell.exe -NoLogo -NoProfile -ExecutionPolicy Bypass -File "%~dp0halodive-cli.ps1" %*
exit /b %errorlevel%
