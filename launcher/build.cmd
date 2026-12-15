@echo off
rem Builds SolarLauncher.exe (GUI) and solar-cli.exe (command line) with the C# compiler
rem that ships with Windows (.NET Framework 4.x). Nothing to install.
setlocal
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
if not exist "%CSC%" (
  echo The .NET Framework 4 C# compiler was not found. & exit /b 1
)
set REFS=/r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.IO.Compression.dll /r:System.IO.Compression.FileSystem.dll /r:Microsoft.VisualBasic.dll
set COMMON=/nologo /optimize+ /platform:anycpu /codepage:65001 /win32icon:assets\solar.ico %REFS% src\*.cs
"%CSC%" /target:winexe /out:SolarLauncher.exe %COMMON% || exit /b 1
"%CSC%" /target:exe /define:CLI /out:solar-cli.exe %COMMON% || exit /b 1
rem A Low integrity label (common for files built/run inside a sandbox) makes the game
rem inherit Low integrity and fail to write .minecraft. Give the executables normal access.
icacls SolarLauncher.exe /setintegritylevel M >nul 2>nul
icacls solar-cli.exe /setintegritylevel M >nul 2>nul
echo Built SolarLauncher.exe and solar-cli.exe
rem Optional: the classic-Lunar style UI (Rust). Needs cargo; the C# window above is the fallback.
where cargo >nul 2>nul && (
  pushd ui && cargo build --release && popd && copy /y "ui\target\release\solar-launcher.exe" "solar-launcher.exe" >nul && icacls "solar-launcher.exe" /setintegritylevel M >nul 2>nul && echo Built solar-launcher.exe
)
exit /b 0
