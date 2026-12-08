@echo off
setlocal EnableExtensions
set "REPO_ROOT=%~dp0"
if "%REPO_ROOT:~-1%"=="\" set "REPO_ROOT=%REPO_ROOT:~0,-1%"

if not "%~1"=="" goto :RUN_DIRECT
if defined CSBOT_BAT_NO_PAUSE goto :RUN_DEFAULT_SPEC

echo.
echo ====================================================================
echo   CSBOT HUMAN DEBUG - SELECIONE O MODO DA PARTIDA
echo ====================================================================
echo   [1] SPECTATOR_5V5_FULL_MATCH_DEBUG - Warmup 120s, 5 TR x 5 CT bots, Espectador
echo   [2] NORMAL_MATCH_DEBUG             - Jogar 5v5 em CT ou TR substituindo 1 bot
echo ====================================================================
set "MODE_CHOICE=1"
set /p "MODE_CHOICE=Escolha 1 ou 2 [Enter=1]: "
if "%MODE_CHOICE%"=="2" goto :RUN_NORMAL

:RUN_DEFAULT_SPEC
echo [CsBot] Iniciando SPECTATOR_5V5_FULL_MATCH_DEBUG com Warmup de 120 segundos...
python "%REPO_ROOT%\tools\human_debug\start_human_debug.py" --mode SPECTATOR_5V5_FULL_MATCH_DEBUG
goto :AFTER_RUN

:RUN_NORMAL
echo [CsBot] Iniciando NORMAL_MATCH_DEBUG...
python "%REPO_ROOT%\tools\human_debug\start_human_debug.py" --mode NORMAL_MATCH_DEBUG
goto :AFTER_RUN

:RUN_DIRECT
echo [CsBot] Iniciando Modo Debug Humano...
python "%REPO_ROOT%\tools\human_debug\start_human_debug.py" %*

:AFTER_RUN
set "RC=%ERRORLEVEL%"
if not "%RC%"=="0" echo [CsBot] ERRO: Falha ao iniciar Modo Debug Humano - exit code %RC%
if defined CSBOT_BAT_NO_PAUSE goto :DONE
echo %cmdcmdline% | find /i "/c" >nul 2>&1
if not errorlevel 1 pause
:DONE
exit /b %RC%
