@echo off
setlocal
title DiscThumb uninstaller

set "CLSID={7C4E5B2A-9F1D-4D3B-8A6E-1B2C3D4E5F60}"
set "THUMB={E357FCCD-A995-4576-B01F-234630154E96}"

reg delete "HKCU\Software\Classes\CLSID\%CLSID%" /f >nul 2>&1
for %%E in (.discproj .iso .json) do (
  reg delete "HKCU\Software\Classes\%%E\ShellEx\%THUMB%" /f >nul 2>&1
)
reg delete "HKCU\Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved" /v "%CLSID%" /f >nul 2>&1

taskkill /f /im explorer.exe >nul 2>&1
timeout /t 1 /nobreak >nul
if exist "%LOCALAPPDATA%\DiscThumb" rmdir /s /q "%LOCALAPPDATA%\DiscThumb"
if exist "%LOCALAPPDATA%\Microsoft\Windows\Explorer\thumbcache_*.db" del /f /q "%LOCALAPPDATA%\Microsoft\Windows\Explorer\thumbcache_*.db" >nul 2>&1
start "" explorer.exe

echo Uninstalled. Explorer restarted.
pause
