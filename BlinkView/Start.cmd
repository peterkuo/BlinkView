@echo off
setlocal
pushd "%~dp0"
if exist BlinkView.exe goto launch
call Build.cmd
if errorlevel 1 goto failed
:launch
start "" "%~dp0BlinkView.exe" %*
popd
exit /b 0
:failed
pause
popd
exit /b 1
