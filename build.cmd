@echo off
rem Builds app\Tally.exe with the C# compiler that comes with Windows.
setlocal
set F=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
cd /d "%~dp0"
if not exist app mkdir app
"%F%\csc.exe" /nologo /target:winexe /optimize+ /warn:4 /out:app\Tally.exe /win32icon:assets\tally.ico /win32manifest:app.manifest /resource:Tally.xaml /resource:assets\tally.ico,tally.ico ^
 /lib:"%F%\WPF" /r:PresentationFramework.dll,PresentationCore.dll,WindowsBase.dll,System.Xaml.dll,System.Windows.Forms.dll,System.Drawing.dll,System.Web.Extensions.dll Tally.cs Log.cs Check.cs
