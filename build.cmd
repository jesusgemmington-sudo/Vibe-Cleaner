@echo off
rem Builds VibeCleaner.exe with the C# compiler that ships inside Windows (.NET Framework 4.8).
rem No Visual Studio or .NET SDK required.
setlocal
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

"%CSC%" /nologo /target:winexe /optimize+ /platform:anycpu ^
  /out:"%~dp0VibeCleaner.exe" ^
  /win32manifest:"%~dp0src\app.manifest" /win32icon:"%~dp0src\app.ico" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:Microsoft.VisualBasic.dll ^
  "%~dp0src\*.cs"

if errorlevel 1 (echo Build FAILED & exit /b 1)
echo Built %~dp0VibeCleaner.exe
