@echo off
setlocal
pushd "%~dp0" || exit /b 1
powershell.exe -NoLogo -NoProfile -ExecutionPolicy RemoteSigned -File "%~dp0scripts\install.ps1" -Interactive %*
set "result=%errorlevel%"
popd
if not defined SW_MCP_NO_PAUSE pause
exit /b %result%
