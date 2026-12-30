@echo off
setlocal EnableExtensions
title CS2 AI Dedicated Server [connect 127.0.0.1:27016]

set "SERVER_ROOT=E:\CS2_AI_Server"
if exist "%~dp0..\game\bin\win64\cs2.exe" for %%I in ("%~dp0..") do set "SERVER_ROOT=%%~fI"
cd /d "%SERVER_ROOT%"

echo ================================================================================
echo             Iniciando CS2 Dedicated Server com IA (CsBot)
echo             Ambiente 100%% Isolado (%SERVER_ROOT%)
echo ================================================================================

powershell -NoProfile -ExecutionPolicy Bypass -File "%SERVER_ROOT%\scripts\check_env.ps1"

if exist "%SERVER_ROOT%\game\csgo\addons\counterstrikesharp\plugins\BotState" (
    echo [*] Desativando plugin conflitante BotState...
    if exist "%SERVER_ROOT%\game\csgo\addons\counterstrikesharp\plugins\BotState.disabled" (
        rmdir /s /q "%SERVER_ROOT%\game\csgo\addons\counterstrikesharp\plugins\BotState"
    ) else (
        move /y "%SERVER_ROOT%\game\csgo\addons\counterstrikesharp\plugins\BotState" "%SERVER_ROOT%\game\csgo\addons\counterstrikesharp\plugins\BotState.disabled" >nul
    )
)

set "CSBOT_PY=%SERVER_ROOT%\.venv\Scripts\python.exe"
if not exist "%CSBOT_PY%" set "CSBOT_PY=python"

echo.
echo [*] Iniciando Voice IGL Client ^(Push-to-Talk via Faster-Whisper^)...
start "CsBot Voice IGL (PTT: Segure V)" cmd /k "cd /d "%SERVER_ROOT%\voice_client" && "%CSBOT_PY%" voice_igl_client.py"

echo.
netstat -ano | findstr /R /C:":8080 .*LISTENING" >nul
if %ERRORLEVEL% equ 0 (
    echo [+] CsBot Central Web UI ^(Radar + Skins^) ja esta em execucao na porta 8080.
    goto after_central_web
)

set /a DB_WAIT=0
:wait_mariadb_ready
netstat -ano | findstr /R /C:":3306 .*LISTENING" >nul
if %ERRORLEVEL% equ 0 goto start_central_web
set /a DB_WAIT+=1
if %DB_WAIT% geq 15 (
    echo [!] Aviso: MariaDB ainda nao respondeu na porta 3306 apos 15s. Iniciando Central Web UI mesmo assim...
    goto start_central_web
)
timeout /t 1 /nobreak >nul
goto wait_mariadb_ready

:start_central_web
echo [*] Iniciando CsBot Central Web UI ^(Radar 2D + Arsenal de Skins^)...
start "CsBot Central Web UI" /D "%SERVER_ROOT%\arsenal_web" /min "%CSBOT_PY%" app.py

:after_central_web

echo.
echo [*] Verificando instancia anterior do servidor dedicado local ^(%SERVER_ROOT%^)...
powershell -NoProfile -Command "$srv='%SERVER_ROOT%'.ToLower(); $procs=@(Get-CimInstance Win32_Process | Where-Object { $_.Name -eq 'cs2.exe' -and (($_.ExecutablePath -and $_.ExecutablePath.ToLower().StartsWith($srv)) -or ($_.CommandLine -and ($_.CommandLine.ToLower().Contains($srv) -or $_.CommandLine -match '(^|\s)-dedicated(\s|$)'))) }); if ($procs.Count -gt 0) { foreach ($p in $procs) { Write-Host ('[*] Encerrando servidor dedicado local anterior PID ' + $p.ProcessId); Stop-Process -Id $p.ProcessId -Force -ErrorAction SilentlyContinue }; Start-Sleep -Seconds 2 }"

echo.
echo ================================================================================
echo   Servidor iniciando na porta 27016...
echo   Mapa: de_mirage ^| Modo: Competitivo 5v5 ^| Bots: 10
echo   Voice Bridge: http://127.0.0.1:27080/voice/ (Segure 'V' para falar)
echo   CsBot Central (Radar + Skins): http://localhost:8080/central
echo   Radar 2D direto: http://localhost:8080/radar ^| Skins: http://localhost:8080/
echo.
echo   ******************************************************************************
echo   *              ^>^>^> CONECTAR AO SERVIDOR NO SEU CS2: ^<^<^<                      *
echo   *                                                                            *
echo   *                        connect 127.0.0.1:27016                             *
echo   *                                                                            *
echo   *   (Abra o console ['] do CS2 e digite o comando acima para conectar)       *
echo   ******************************************************************************
echo ================================================================================
echo.
echo [*] Carregando mapa de_mirage e plugins de IA (aguarde ~15 segundos antes de conectar)...
echo [*] Servidor em execucao! Mantenha esta janela aberta enquanto estiver jogando.
echo.

set "OLLAMA_MODELS=G:\ollama-models"
set "CSBOT_POSITIONING_SHADOW_DISABLED=true"
set "CSBOT_POSITIONING_V4_ENABLED=true"
set "CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED=true"
set "CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED=true"
set "CSBOT_POSITIONING_V4_CT_FULL_TEAM_ENABLED=true"
set "CSBOT_POSITIONING_V4_CT_FIVE_BOT_ENABLED=true"
set "CSBOT_POSITIONING_V4_CT_ROTATION_ENABLED=true"
set "CSBOT_POSITIONING_V4_CT_SHADOW_ONLY_ENABLED=false"

"%SERVER_ROOT%\game\bin\win64\cs2.exe" -dedicated -insecure +sv_lan 1 -port 27016 +game_type 0 +game_mode 1 +map de_mirage +bot_quota 10 +bot_quota_mode fill +mp_spectators_max 4 +exec ai_competitive.cfg

echo.
echo [!] O servidor CS2 foi encerrado.
pause
