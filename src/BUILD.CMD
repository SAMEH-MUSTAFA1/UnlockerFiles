@echo off
setlocal

set CSC="%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist %CSC% set CSC="%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

set OUT=UnlockerFiles.exe

echo Compiling %OUT% ...
%CSC% ^
  /nologo ^
  /target:winexe ^
  /platform:anycpu ^
  /optimize+ ^
  /warn:4 ^
  /out:%OUT% ^
  /win32icon:unblock.ico ^
  /win32manifest:app.manifest ^
  /reference:System.dll ^
  /reference:System.Core.dll ^
  /reference:System.Drawing.dll ^
  /reference:System.Windows.Forms.dll ^
  Program.cs ^
  AssemblyInfo.cs

if errorlevel 1 (
  echo.
  echo BUILD FAILED.
  exit /b 1
)

echo.
echo BUILD OK  -^> %OUT%
endlocal
pause