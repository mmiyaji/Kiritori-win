@echo off
setlocal
if "%~1"=="" (
  echo Usage: release.bat 27.105.1 [-Target Portable^|Store^|All] [-Verification Full]
  exit /b 2
)
where.exe pwsh.exe >nul 2>nul
if errorlevel 1 goto winps

pwsh.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\Build-Release.ps1" %*
exit /b %ERRORLEVEL%

:winps
REM CMD does not apply PowerShell 7's PSModulePath compatibility handling.
set "PSModulePath=%SystemRoot%\System32\WindowsPowerShell\v1.0\Modules;%ProgramFiles%\WindowsPowerShell\Modules"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -ExecutionPolicy Bypass -File "%~dp0tools\Build-Release.ps1" %*
exit /b %ERRORLEVEL%
