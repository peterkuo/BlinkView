@echo off
setlocal
pushd "%~dp0"
powershell -NoProfile -Command "$p = Start-Process -FilePath '%~dp0BlinkView.exe' -ArgumentList '--new-window' -PassThru; Start-Sleep -Seconds 2; $p.Refresh(); if ($p.HasExited) { Write-Host ('SMOKE FAIL: exited early with code ' + $p.ExitCode); exit 1 }; Write-Host ('SMOKE PASS: ' + $p.MainWindowTitle); $null = $p.CloseMainWindow(); Start-Sleep -Milliseconds 500; if (-not $p.HasExited) { $p.Kill() }"
set "RESULT=%ERRORLEVEL%"
popd
exit /b %RESULT%
