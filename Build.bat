@echo off
setlocal
set "THERMAL_GAME=%~1"
if not defined THERMAL_GAME set "THERMAL_GAME=%NUCLEAR_OPTION_DIR%"
if not defined THERMAL_GAME for /f "tokens=2,*" %%A in ('reg query "HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 2168680" /v InstallLocation 2^>nul') do if /i "%%A"=="REG_SZ" set "THERMAL_GAME=%%B"
if not exist "%THERMAL_GAME%\NuclearOption_Data\Managed\Assembly-CSharp.dll" (
    echo Pass the Nuclear Option installation path as the first argument.
    exit /b 1
)
set "ENGINE=%THERMAL_GAME%\NuclearOption_Data\Managed"
set "OUT=%~dp0Release"
set "UNITY6=false"
if not "%~2"=="" set "ENGINE=%~2"
if not "%~2"=="" set "UNITY6=true"
for /f %%V in ('powershell -NoProfile -Command "(Get-Item -LiteralPath (Join-Path $env:THERMAL_GAME 'UnityPlayer.dll')).VersionInfo.FileMajorPart"') do if %%V GEQ 6000 set "UNITY6=true"
if "%UNITY6%"=="true" set "OUT=%OUT%\Unity6"
if not exist "%OUT%" mkdir "%OUT%"
dotnet build "%~dp0src\ThermalCamera.csproj" -c Release -o "%OUT%" "-p:GameDir=%THERMAL_GAME%" "-p:EngineDir=%ENGINE%" "-p:Unity6=%UNITY6%"
if errorlevel 1 exit /b 1
copy /y "%~dp0src\Assets\Spleen-LICENSE.txt" "%OUT%\Spleen-LICENSE.txt" >nul
if errorlevel 1 exit /b 1
copy /y "%~dp0src\ThermalCamera.ini" "%OUT%\ThermalCamera.ini" >nul
exit /b %errorlevel%
