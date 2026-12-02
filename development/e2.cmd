@echo off
setlocal DisableDelayedExpansion
set "E2_TOOL=%~dp0..\tools\EMSmart.LocalCli"
set "E2_DLL=%E2_TOOL%\bin\Debug\net8.0\e2.dll"

if not exist "%E2_DLL%" goto build
powershell -NoProfile -Command "$ErrorActionPreference = 'Stop'; $built = (Get-Item -LiteralPath $env:E2_DLL).LastWriteTimeUtc; $newer = Get-ChildItem -LiteralPath $env:E2_TOOL -Recurse -File | Where-Object { $_.FullName -notmatch '[\\/](bin|obj)[\\/]' -and $_.Extension -in '.cs', '.csproj' -and $_.LastWriteTimeUtc -gt $built } | Select-Object -First 1; if ($newer) { exit 1 }"
if not errorlevel 1 goto run

:build
pushd "%E2_TOOL%"
if errorlevel 1 exit /b 1
dotnet build -v:q --nologo 1>&2
set "E2_EXIT=%ERRORLEVEL%"
popd
if not "%E2_EXIT%"=="0" exit /b %E2_EXIT%

:run
dotnet "%E2_DLL%" %*
exit /b %ERRORLEVEL%
