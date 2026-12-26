@echo off
title Remove everything
echo This closes the test and deletes this folder: %~dp0
choice /C YN /N /M "Delete it? Press Y or N. "
if errorlevel 2 exit
cd /d "%SystemDrive%\" & (powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\remove.ps1" || pause) & exit
