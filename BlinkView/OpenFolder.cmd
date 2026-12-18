@echo off
if "%~1"=="" (
 echo Drag a folder onto OpenFolder.cmd to open images recursively in BlinkView.
 pause
 exit /b 1
)
start "" "%~dp0BlinkView.exe" --recursive-images "%~1"
