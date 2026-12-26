@echo off
title Reset the test
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\reset.ps1"
if errorlevel 1 pause
