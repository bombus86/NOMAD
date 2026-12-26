@echo off
setlocal EnableExtensions
chcp 65001 >nul
rem NOMAD 2.1 development launcher (Windows): CLI + local WEB/API from source code.
rem Requires .NET 10 SDK: NOMAD_DOTNET, PATH, or a local dev runtime next to the project root.
rem The browser is NOT opened automatically: the actual address is printed in the terminal.
set "NOMAD_ROOT_DIR=%~dp0"
if "%NOMAD_ROOT_DIR:~-1%"=="\" set "NOMAD_ROOT_DIR=%NOMAD_ROOT_DIR:~0,-1%"
set "NOMAD_LOG_DIR=%NOMAD_ROOT_DIR%\data\logs"
set "NOMAD_LAUNCH_LOG=%NOMAD_LOG_DIR%\launcher-dev-error.log"

if not exist "%NOMAD_ROOT_DIR%\src\Nomad.Cli\Nomad.Cli.csproj" (
  echo [NOMAD] Не знайдено вихідний код: src\Nomad.Cli\Nomad.Cli.csproj
  echo [NOMAD] Start-Dev.bat запускають із кореня проєкту NOMAD; для portable-запуску використовуйте Start.bat.
  call :log_error "Missing src\Nomad.Cli\Nomad.Cli.csproj"
  call :maybe_pause
  exit /b 1
)

set "DOTNET_CMD="
if defined NOMAD_DOTNET set "DOTNET_CMD=%NOMAD_DOTNET%"
if not defined DOTNET_CMD (
  for /f "delims=" %%i in ('where dotnet 2^>nul') do if not defined DOTNET_CMD set "DOTNET_CMD=%%i"
)
if not defined DOTNET_CMD if exist "%NOMAD_ROOT_DIR%\..\NOMAD-DEV-RUNTIME\dotnet\dotnet.exe" set "DOTNET_CMD=%NOMAD_ROOT_DIR%\..\NOMAD-DEV-RUNTIME\dotnet\dotnet.exe"
if not defined DOTNET_CMD if exist "%NOMAD_ROOT_DIR%\.dotnet\dotnet.exe" set "DOTNET_CMD=%NOMAD_ROOT_DIR%\.dotnet\dotnet.exe"
if not defined DOTNET_CMD (
  echo [NOMAD] Не знайдено .NET SDK ^(dotnet^): ні NOMAD_DOTNET, ні PATH, ні ..\NOMAD-DEV-RUNTIME\dotnet\dotnet.exe.
  echo [NOMAD] Встановіть .NET 10 SDK або задайте змінну NOMAD_DOTNET із повним шляхом до dotnet.exe.
  call :log_error "dotnet not found (NOMAD_DOTNET/PATH/..\NOMAD-DEV-RUNTIME\dotnet\dotnet.exe)"
  call :maybe_pause
  exit /b 1
)

echo [NOMAD] Dev-режим: .NET = %DOTNET_CMD%
echo [NOMAD] Запуск CLI + локального WEB/API із вихідного коду (Release). Браузер не відкривається автоматично.
"%DOTNET_CMD%" run --project "%NOMAD_ROOT_DIR%\src\Nomad.Cli\Nomad.Cli.csproj" -c Release -- %*
set "NOMAD_EXIT=%ERRORLEVEL%"
if not "%NOMAD_EXIT%"=="0" (
  echo [NOMAD] Завершення з кодом %NOMAD_EXIT%. Журнал: %NOMAD_LAUNCH_LOG%
  call :log_error "dotnet run exited with code %NOMAD_EXIT%"
  call :maybe_pause
)
exit /b %NOMAD_EXIT%

:log_error
if not exist "%NOMAD_LOG_DIR%" mkdir "%NOMAD_LOG_DIR%" >nul 2>nul
>>"%NOMAD_LAUNCH_LOG%" echo [%DATE% %TIME%] [Start-Dev.bat] %~1
exit /b 0

:maybe_pause
rem Пауза лише при подвійному кліку (оболонка з /c), щоб повідомлення про помилку не зникало.
echo %CMDCMDLINE% | find /i "/c" >nul && pause
exit /b 0
