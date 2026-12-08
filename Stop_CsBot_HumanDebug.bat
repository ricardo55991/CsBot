@echo off
setlocal EnableExtensions
set "REPO_ROOT=%~dp0"
if "%REPO_ROOT:~-1%"=="\" set "REPO_ROOT=%REPO_ROOT:~0,-1%"
echo [CsBot] Encerrando Modo Debug Humano, coletando logs e restaurando baseline R8...
python "%REPO_ROOT%\tools\human_debug\stop_human_debug.py" %*
set "RC=%ERRORLEVEL%"
if not "%RC%"=="0" echo [CsBot] ERRO: Falha durante encerramento/rollback - exit code %RC%
if defined CSBOT_BAT_NO_PAUSE goto :DONE
echo %cmdcmdline% | find /i "/c" >nul 2>&1
if not errorlevel 1 pause
:DONE
exit /b %RC%
