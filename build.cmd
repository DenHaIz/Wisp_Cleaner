@echo off
rem Builds bin\WispCleaner.exe with the C# compiler that ships with Windows (.NET Framework 4.x).
rem   build.cmd       - release exe (asks for administrator rights on start)
rem   build.cmd dev   - also bin\WispCleaner.dev.exe that runs without elevation (for testing)
setlocal
cd /d "%~dp0"

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo csc.exe not found. .NET Framework 4.x is required.
  exit /b 1
)

if not exist bin mkdir bin
if not exist obj mkdir obj

set "OPTS=/nologo /preferreduilang:en-US /codepage:65001 /optimize+ /platform:anycpu /unsafe"
set "REFS=/r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xml.dll /r:System.Web.Extensions.dll /r:System.ServiceProcess.dll"

rem Windows' own package manager (removal of Microsoft Store apps), described by the system itself.
set "WMD=%WINDIR%\System32\WinMetadata"
if not exist "%WMD%\Windows.Management.winmd" set "WMD=%WINDIR%\Sysnative\WinMetadata"
for %%C in ("%CSC%") do set "FX=%%~dpC"
set "WINRT=/r:"%WMD%\Windows.Foundation.winmd" /r:"%WMD%\Windows.Management.winmd" /r:"%WMD%\Windows.ApplicationModel.winmd" /r:"%WMD%\Windows.Storage.winmd" /r:"%WMD%\Windows.System.winmd" /r:"%FX%System.Runtime.dll" /r:"%FX%System.Runtime.InteropServices.WindowsRuntime.dll" /r:"%FX%System.Runtime.WindowsRuntime.dll""

rem 1. The .exe icon is drawn by the same code as the in-app logo (src\Logo.cs).
"%CSC%" %OPTS% /target:exe /out:obj\MakeIcon.exe %REFS% tools\MakeIcon.cs src\Logo.cs src\Theme.cs src\Settings.cs src\Lang.cs
if errorlevel 1 goto failed
obj\MakeIcon.exe obj\app.ico
if errorlevel 1 goto failed

rem 2. The application: one self-contained exe, nothing else is needed next to it.
"%CSC%" %OPTS% /target:winexe /out:bin\WispCleaner.exe /win32manifest:app.manifest /win32icon:obj\app.ico %REFS% %WINRT% src\*.cs
if errorlevel 1 goto failed

if /i "%~1"=="dev" (
  powershell -NoProfile -Command "(Get-Content app.manifest) -replace 'requireAdministrator','asInvoker' | Set-Content obj\dev.manifest -Encoding UTF8"
  "%CSC%" %OPTS% /target:winexe /out:bin\WispCleaner.dev.exe /win32manifest:obj\dev.manifest /win32icon:obj\app.ico %REFS% %WINRT% src\*.cs
  if errorlevel 1 goto failed
)

echo Build OK: %CD%\bin\WispCleaner.exe
exit /b 0

:failed
echo Build FAILED
exit /b 1
