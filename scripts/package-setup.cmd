@echo off
setlocal
set "EVENTLOGMONITOR_SETUP=%~dp0setup.ps1"
if not exist "%EVENTLOGMONITOR_SETUP%" (
    echo setup.ps1 was not found beside this file.
    pause
    exit /b 1
)
powershell.exe -NoProfile -ExecutionPolicy Bypass -Command "try { $script = [char]34 + $env:EVENTLOGMONITOR_SETUP + [char]34; Start-Process -FilePath powershell.exe -Verb RunAs -ArgumentList @('-NoProfile','-ExecutionPolicy','Bypass','-NoExit','-File',$script) -ErrorAction Stop } catch { Write-Error $_; exit 1 }"
if errorlevel 1 (
    echo Could not start elevated setup. Approve the Windows administrator prompt and try again.
    pause
    exit /b 1
)
endlocal
