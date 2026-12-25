@echo off
setlocal
cd /d "%~dp0"
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
"%FW%\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /platform:x64 /win32manifest:app.manifest /win32icon:ikona.ico /resource:Okno.xaml,Okno.xaml /r:System.Management.dll /r:System.Xaml.dll /r:"%FW%\WPF\WindowsBase.dll" /r:"%FW%\WPF\PresentationCore.dll" /r:"%FW%\WPF\PresentationFramework.dll" /out:strona\MinecraftJVM.exe MinecraftJVM.cs Detector.cs Okno.cs
if errorlevel 1 (echo BLAD KOMPILACJI & exit /b 1)
copy /y strona\MinecraftJVM.exe MinecraftJVM.exe >nul
if errorlevel 1 (echo Strona gotowa, ale MinecraftJVM.exe jest otwarty: zamknij program i uruchom build.bat jeszcze raz & exit /b 2)
echo Gotowe: MinecraftJVM.exe
