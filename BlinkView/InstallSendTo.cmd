@echo off
setlocal
set "BLINKVIEW_DIR=%~dp0"
powershell.exe -NoProfile -Command "$w=New-Object -ComObject WScript.Shell; $p=Join-Path ([Environment]::GetFolderPath('SendTo')) 'BlinkView-Recursive-Images.lnk'; $s=$w.CreateShortcut($p); $s.TargetPath=Join-Path $env:BLINKVIEW_DIR 'BlinkView.exe'; $s.Arguments='--recursive-images'; $s.WorkingDirectory=$env:BLINKVIEW_DIR; $s.Save()"
if errorlevel 1 (
 echo Could not create the Send To shortcut.
 pause
 exit /b 1
)
echo Created: Send to - BlinkView-Recursive-Images
pause
