@echo off
setlocal
chcp 65001 >nul
pushd "%~dp0"
set "palaceSnapshot=%~f1"
if not defined palaceSnapshot (
    if exist "%~dp0Resources\Snapshot.json" (
        set "palaceSnapshot=%~dp0Resources"
    ) else (
        for %%I in ("%~dp0..\Resources") do set "palaceSnapshot=%%~fI"
    )
)
set "palaceOut=%~f2"
if not defined palaceOut (
    if exist "..\SilverPalacePS.sln" (
        for %%I in ("%~dp0..\publish") do set "palaceOut=%%~fI"
    ) else (
        set "palaceOut=%~dp0publish"
    )
)
dotnet publish SPServer.csproj -c Release -r win-x64 -p:PublishProfile=NativeAot "-p:ResourceRoot=%palaceSnapshot%" -o "%palaceOut%"
set "palaceResult=%errorlevel%"
popd
if not "%palaceResult%"=="0" if not defined PALACE_BATCH pause
exit /b %palaceResult%
