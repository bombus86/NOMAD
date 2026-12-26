@echo off
setlocal EnableExtensions
chcp 65001 >nul
rem NOMAD 2.1 portable/client launcher (Windows).
rem Portable mode uses only app\nomad.exe inside the NOMAD root and never relies on PATH or SDK.
rem Launches CLI + local WEB/API. The browser is NOT opened automatically: the actual address is printed in the terminal.
set "NOMAD_ROOT_DIR=%~dp0"
if "%NOMAD_ROOT_DIR:~-1%"=="\" set "NOMAD_ROOT_DIR=%NOMAD_ROOT_DIR:~0,-1%"
set "NOMAD_EXE=%NOMAD_ROOT_DIR%\app\nomad.exe"
set "NOMAD_LOG_DIR=%NOMAD_ROOT_DIR%\data\logs"
set "NOMAD_LAUNCH_LOG=%NOMAD_LOG_DIR%\launcher-error.log"

if not exist "%NOMAD_EXE%" (
  echo [NOMAD] Не знайдено portable-компонент: app\nomad.exe
  echo [NOMAD] Зберіть portable-пакет: tools\build-portable.ps1 або запустіть Start-Dev.bat для режиму розробки.
  call :log_error "Missing app\nomad.exe in %NOMAD_ROOT_DIR%"
  call :maybe_pause
  exit /b 1
)

"%NOMAD_EXE%" %*
set "NOMAD_EXIT=%ERRORLEVEL%"
if not "%NOMAD_EXIT%"=="0" (
  echo [NOMAD] Завершення з кодом %NOMAD_EXIT%. Журнал: %NOMAD_LAUNCH_LOG%
  call :log_error "app\nomad.exe exited with code %NOMAD_EXIT%"
  call :maybe_pause
)
exit /b %NOMAD_EXIT%

:log_error
if not exist "%NOMAD_LOG_DIR%" mkdir "%NOMAD_LOG_DIR%" >nul 2>nul
>>"%NOMAD_LAUNCH_LOG%" echo [%DATE% %TIME%] [Start.bat] %~1
exit /b 0

:maybe_pause
rem Пауза лише при подвійному кліку (оболонка з /c), щоб повідомлення про помилку не зникало.
echo %CMDCMDLINE% | find /i "/c" >nul && pause
exit /b 0
