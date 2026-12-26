@echo off
rem Builds with the C# compiler that ships with Windows. Nothing to install.
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set REFS=/r:System.Management.dll /r:System.Xaml.dll /r:"%FW%\WPF\WindowsBase.dll" /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\PresentationFramework.dll"
if not exist dist mkdir dist
if "%1"=="test" (
  "%FW%\csc.exe" /nologo /codepage:65001 /platform:x64 /out:dist\tests.exe %REFS% tests\Tests.cs src\Core.cs src\Disks.cs || exit /b 1
  dist\tests.exe %2 %3
  exit /b
)
"%FW%\csc.exe" /nologo /codepage:65001 /optimize /platform:x64 /target:winexe /out:dist\OmarchyMediaWriter.exe /win32icon:data\app.ico /win32manifest:data\app.manifest /resource:src\Styles.xaml,Styles.xaml /resource:data\app.ico,app.ico /resource:src\Themes.txt,Themes.txt /resource:src\Logo.txt,Logo.txt %REFS% src\Program.cs src\MainWindow.cs src\Drawing.cs src\Core.cs src\Disks.cs || exit /b 1
echo Built dist\OmarchyMediaWriter.exe
