@echo off
rem One-click start. Builds the launcher if needed, then opens the classic-style UI
rem (solar-launcher.exe) or, if that could not be built, the plain window (SolarLauncher.exe).
cd /d "%~dp0"
if not exist "solar-cli.exe" call build.cmd || (pause & exit /b 1)
rem Do not let the game inherit a Low integrity token (e.g. from a sandboxed build/download
rem folder): a Low process cannot write to .minecraft (JFR repository, options, screenshots).
icacls "%~dp0solar-cli.exe" /setintegritylevel M >nul 2>nul
icacls "%~dp0SolarLauncher.exe" /setintegritylevel M >nul 2>nul
if exist "%~dp0solar-launcher.exe" icacls "%~dp0solar-launcher.exe" /setintegritylevel M >nul 2>nul
if exist "solar-launcher.exe" (start "" "%~dp0solar-launcher.exe" %*) else (start "" "%~dp0SolarLauncher.exe" %*)
