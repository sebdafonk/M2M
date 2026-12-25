@echo off
rem Compile M2M.exe avec le compilateur C# fourni par Windows.
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /codepage:65001 /optimize+ /target:winexe /win32icon:M2M.ico /resource:logo.png,logo.png /out:M2M.exe /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Core.dll Core.cs Program.cs
