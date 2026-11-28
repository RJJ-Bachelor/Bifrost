@echo off
setlocal

pushd "%~dp0..\..\.."
if errorlevel 1 exit /b %errorlevel%

dotnet run --project "src\Bifrost\Orchestration\YggdrasilService\YggdrasilService.AppHost" --launch-profile https-gemini
set "DEMO_EXIT_CODE=%errorlevel%"

popd
exit /b %DEMO_EXIT_CODE%
