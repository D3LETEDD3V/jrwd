@echo off
setlocal
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 /win32manifest:app.manifest /win32icon:ikona.ico /resource:Okno.xaml,Okno.xaml /r:System.Management.dll /r:System.Xaml.dll /r:"%FW%\WPF\WindowsBase.dll" /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\PresentationFramework.dll" /out:MinecraftJVM.exe MinecraftJVM.cs Detector.cs Okno.cs
if errorlevel 1 (echo BLAD KOMPILACJI & exit /b 1)
copy /y MinecraftJVM.exe strona\MinecraftJVM.exe >nul
if errorlevel 1 (echo BLAD KOPIOWANIA NA STRONE & exit /b 1)
echo Gotowe: MinecraftJVM.exe
