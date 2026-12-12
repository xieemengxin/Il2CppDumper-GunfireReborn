@echo off
setlocal EnableExtensions DisableDelayedExpansion
chcp 65001 >nul
pushd "%~dp0" || exit /b 1
call :dump "%~1" "%~2"
set "result=%errorlevel%"
popd
if "%~1"=="" pause
exit /b %result%

:dump
set "game=%~1"
if not defined game for %%G in ("..") do set "game=%%~fG"
if not exist "%game%\GameAssembly.dll" (
    echo Cannot find GameAssembly.dll in "%game%". Drag the game folder onto this batch file.
    exit /b 2
)
if not exist "runtime\Il2CppDumper.exe" (
    echo Building the source checkout with the .NET SDK...
    dotnet publish "Il2CppDumper\Il2CppDumper.csproj" -c Release -r win-x64 --self-contained true -o runtime
    if errorlevel 1 exit /b 1
)
set "output=%~2"
if defined output goto run
for /f %%T in ('powershell -NoProfile -Command "Get-Date -Format yyyyMMdd-HHmmss-fff"') do set "stamp=%%T"
if not defined stamp exit /b 1
set "output=%CD%\output\dump-%stamp%"
:run
"runtime\Il2CppDumper.exe" "%game%" "%output%"
exit /b %errorlevel%
