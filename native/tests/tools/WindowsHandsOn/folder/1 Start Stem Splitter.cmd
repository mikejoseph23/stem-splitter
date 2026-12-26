@echo off
call "%~dp0tools\environment.cmd"
if not exist "%TESTROOT%\local" powershell -NoProfile -ExecutionPolicy Bypass -File "%TESTROOT%\tools\reset.ps1"
start "" /D "%TESTROOT%\app" "%TESTROOT%\app\StemSplitter.App.exe"
