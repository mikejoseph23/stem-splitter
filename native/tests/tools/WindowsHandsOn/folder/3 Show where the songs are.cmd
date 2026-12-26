@echo off
title Where the songs are
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\show.ps1"
echo.
echo Press any key to close this window.
pause >nul
