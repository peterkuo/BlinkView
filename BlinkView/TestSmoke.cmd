@echo off
setlocal
powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File "%~dp0..\tools\test_smoke.ps1" -Candidate "%~dp0BlinkView.exe"
exit /b %errorlevel%
