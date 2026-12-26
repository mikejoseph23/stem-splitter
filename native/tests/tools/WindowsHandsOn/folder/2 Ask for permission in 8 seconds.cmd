@echo off
title Play Music Online (test)
call "%~dp0tools\environment.cmd"
"%TESTROOT%\app\PlayMusicOnline.exe" --wait 8
