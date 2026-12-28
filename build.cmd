@echo off
rem Builds BatteryTray.exe with the C# compiler that ships with .NET Framework 4 (part of Windows).
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /codepage:65001 ^
  /out:BatteryTray.exe ^
  /r:System.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Net.Http.dll /r:System.Security.dll ^
  /r:Microsoft.CSharp.dll /r:System.Web.Extensions.dll BatteryTray.cs Settings.cs Updates.cs
