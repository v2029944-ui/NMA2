@echo off
setlocal
set "NMA2_PORTABLE=1"
pushd "%~dp0"
start "" "%~dp0NMA2.exe"
popd
endlocal
