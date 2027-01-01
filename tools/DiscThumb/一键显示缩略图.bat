@echo off
setlocal
title DiscThumb installer

set "SRC=%~dp0DiscThumb.cs"
set "OUTDIR=%LOCALAPPDATA%\DiscThumb"
set "DLL=%OUTDIR%\DiscThumb.dll"
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo [ERROR] .NET Framework 4.x compiler ^(csc.exe^) not found.
  pause
  exit /b 1
)
if not exist "%OUTDIR%" mkdir "%OUTDIR%"

echo [0/3] Stopping Explorer (it locks DiscThumb.dll) ...
taskkill /f /im explorer.exe >nul 2>&1
timeout /t 1 /nobreak >nul

echo [1/3] Compiling DiscThumb.dll ...
"%CSC%" /nologo /target:library /optimize+ /platform:anycpu /codepage:65001 /out:"%DLL%" /r:System.dll /r:System.Drawing.dll "%SRC%"
if errorlevel 1 (
  echo [ERROR] Compile failed. See messages above.
  start "" explorer.exe
  pause
  exit /b 1
)

set "URL=file:///%DLL:\=/%"
set "CLSID={7C4E5B2A-9F1D-4D3B-8A6E-1B2C3D4E5F60}"
set "THUMB={E357FCCD-A995-4576-B01F-234630154E96}"

echo [2/3] Registering per-user thumbnail handler ...
reg add "HKCU\Software\Classes\CLSID\%CLSID%" /ve /d "DiscImageStudio Disc Thumbnail Provider" /f >nul
reg add "HKCU\Software\Classes\CLSID\%CLSID%" /v DisableProcessIsolation /t REG_DWORD /d 1 /f >nul
reg add "HKCU\Software\Classes\CLSID\%CLSID%\InprocServer32" /ve /d "%SystemRoot%\System32\mscoree.dll" /f >nul
reg add "HKCU\Software\Classes\CLSID\%CLSID%\InprocServer32" /v ThreadingModel /d "Both" /f >nul
reg add "HKCU\Software\Classes\CLSID\%CLSID%\InprocServer32" /v Class /d "DiscThumb.DiscThumbProvider" /f >nul
reg add "HKCU\Software\Classes\CLSID\%CLSID%\InprocServer32" /v Assembly /d "DiscThumb, Version=1.0.0.0, Culture=neutral, PublicKeyToken=null" /f >nul
reg add "HKCU\Software\Classes\CLSID\%CLSID%\InprocServer32" /v RuntimeVersion /d "v4.0.30319" /f >nul
reg add "HKCU\Software\Classes\CLSID\%CLSID%\InprocServer32" /v CodeBase /d "%URL%" /f >nul
for %%E in (.discproj .iso .json) do (
  reg add "HKCU\Software\Classes\%%E\ShellEx\%THUMB%" /ve /d "%CLSID%" /f >nul
)
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Shell Extensions\Approved" /v "%CLSID%" /d "DiscImageStudio Disc Thumbnail Provider" /f >nul

echo [3/3] Clearing thumbnail cache and starting Explorer ...
del /f /q "%LOCALAPPDATA%\Microsoft\Windows\Explorer\thumbcache_*.db" >nul 2>&1
start "" explorer.exe

echo.
echo Done. Open the folder and switch the view to Large icons / Extra large icons.
echo (Details view only shows icons, never thumbnails.)
echo.
pause
