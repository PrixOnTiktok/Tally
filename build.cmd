@echo off
rem Builds app\Tally.exe and app\TallySetup.exe with the C# compiler that comes with Windows.
setlocal
set F=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
cd /d "%~dp0"
if not exist app mkdir app
rem Sign in with Google is built in only when google-client.txt is there (line 1 client id, line 2 client secret; never committed).
set G=
if exist google-client.txt set G=/resource:google-client.txt
"%F%\csc.exe" /nologo /target:winexe /main:App /optimize+ /warn:4 /out:app\Tally.exe /win32icon:assets\tally.ico /win32manifest:app.manifest /resource:Tally.xaml /resource:assets\tally.ico,tally.ico %G% ^
 /lib:"%F%\WPF" /r:PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll,System.Windows.Forms.dll,System.Drawing.dll,System.Web.Extensions.dll,System.Security.dll Tally.cs Log.cs Sync.cs Setup.cs Check.cs || exit /b 1
"%F%\csc.exe" /nologo /target:winexe /optimize+ /warn:4 /define:SETUP /out:app\TallySetup.exe /win32icon:assets\tally.ico /win32manifest:app.manifest /resource:app\Tally.exe,Tally.exe /r:System.Windows.Forms.dll Setup.cs
