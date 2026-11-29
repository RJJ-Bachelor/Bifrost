@echo off
setlocal

rem Use --fast after a successful build when the .NET code has not changed.
set "DEMO_RUN_OPTIONS="
if /i "%~1"=="--fast" (
    set "DEMO_RUN_OPTIONS=--no-build"
    echo Fast startup: using the existing .NET build without build or restore.
)

pushd "%~dp0..\..\.."
if errorlevel 1 exit /b %errorlevel%

rem Open the dashboard in Chrome and the four frontend windows once the dashboard is ready.
start "" /b powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0OpenDemoBrowsers.ps1"

dotnet run --project "src\Bifrost\Orchestration\YggdrasilService\YggdrasilService.AppHost" --launch-profile https-gemini %DEMO_RUN_OPTIONS%
set "DEMO_EXIT_CODE=%errorlevel%"

popd
exit /b %DEMO_EXIT_CODE%
