@echo off
rem ============================================
rem  Scheduled Shutdown Timer - launcher
rem  Double-click for interactive menu, or pass args:
rem    -Minutes 30   shutdown in 30 minutes
rem    -At 23:00     shutdown at 23:00
rem    -Cancel       cancel pending shutdown
rem    -Status       show current plan
rem    -DryRun       preview only (no real shutdown)
rem ============================================
chcp 65001 >nul
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0shutdown-timer.ps1" %*
echo.
pause
