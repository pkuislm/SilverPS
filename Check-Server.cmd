@echo off
setlocal
chcp 65001 >nul
set "palaceSnapshot=%~f1"
if not defined palaceSnapshot (
    if exist "%~dp0Resources\Snapshot.json" (
        set "palaceSnapshot=%~dp0Resources"
    ) else (
        for %%I in ("%~dp0..\Resources") do set "palaceSnapshot=%%~fI"
    )
)
pushd "%~dp0"
dotnet build Tools\Checks\Checks.csproj -c Release --nologo "-p:ResourceRoot=%palaceSnapshot%"
if errorlevel 1 goto finish
dotnet Tools\Checks\bin\Release\net8.0\Checks.dll "%palaceSnapshot%"
:finish
set "palaceResult=%errorlevel%"
popd
if not defined PALACE_BATCH pause
exit /b %palaceResult%
