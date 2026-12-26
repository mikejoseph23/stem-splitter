rem Everything Stem Splitter keeps goes into this folder. A restarted app inherits these variables from the one before.
for %%I in ("%~dp0..") do set "TESTROOT=%%~fI"
for /f "delims==" %%V in ('set STEM_ 2^>nul') do set "%%V="
set "LOCALAPPDATA=%TESTROOT%\local"
set "APPDATA=%TESTROOT%\local\Roaming"
set "TEMP=%TESTROOT%\local\Temp"
set "TMP=%TESTROOT%\local\Temp"
set "STEM_RECORDINGS_DIR=%TESTROOT%\local\Recordings"
set "STEM_MOVE_LIBRARY=1"
