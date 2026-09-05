@echo off
chcp 65001 >nul
rem Build timer shutdown assistant (ShutdownTimer.cs -> exe)
rem Requires .NET Framework 4.x compiler (built into Windows)
rem app.manifest: PerMonitorV2 DPI awareness + Win10 supportedOS (dark titlebar)
rem -r:Microsoft.CSharp.dll: 任务计划 COM(dynamic) 绑定需要
set CSC="C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
%CSC% -nologo -target:winexe -optimize+ -codepage:65001 -win32icon:shutdown-timer.ico -win32manifest:app.manifest -out:"定时关机助手.exe" -r:System.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll -r:Microsoft.CSharp.dll ShutdownTimer.cs
if %errorlevel%==0 (echo BUILD OK) else (echo BUILD FAILED)
pause
