@echo off
setlocal
set "CLAMAV_GUI_PORTABLE_ROOT=%~dp0Data"
set "PATH=%~dp0Engine;%PATH%"
start "" "%~dp0App\ClamAVGui.App.exe"
endlocal
