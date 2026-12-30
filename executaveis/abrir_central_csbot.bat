@echo off
setlocal EnableExtensions
chcp 65001 >nul
title CsBot Central - Radar ^& Arsenal de Skins
color 0B

set "SERVER_ROOT=E:\CS2_AI_Server"
if exist "%~dp0..\game\bin\win64\cs2.exe" for %%I in ("%~dp0..") do set "SERVER_ROOT=%%~fI"

set "CSBOT_PY=%SERVER_ROOT%\.venv\Scripts\python.exe"
if not exist "%CSBOT_PY%" set "CSBOT_PY=python"

echo ==============================================================================
echo               CSBOT CENTRAL - RADAR 2D ^& ARSENAL DE SKINS
echo               Servidor: %SERVER_ROOT%
echo ==============================================================================
echo.

:: 1. Verificar/Iniciar MariaDB (Porta 3306)
echo [*] Verificando conexao com o banco MariaDB local (porta 3306)...
netstat -ano | findstr /R /C:":3306 .*LISTENING" >nul
if %ERRORLEVEL% equ 0 (
    echo [+] MariaDB ja esta ativo na porta 3306.
    goto mariadb_ready
)

echo [*] MariaDB inativo. Inicializando banco portatil...
if not exist "%SERVER_ROOT%\database\mariadb\bin\mysqld.exe" (
    echo [!] ERRO: Executavel do MariaDB nao encontrado em "%SERVER_ROOT%\database\mariadb\bin\mysqld.exe".
    pause
    exit /b 1
)
start "CsBot MariaDB" /min "%SERVER_ROOT%\database\mariadb\bin\mysqld.exe" --defaults-file="%SERVER_ROOT%\database\my.ini"

set /a DB_TRIES=0
:wait_mariadb
set /a DB_TRIES+=1
netstat -ano | findstr /R /C:":3306 .*LISTENING" >nul
if %ERRORLEVEL% equ 0 (
    echo [+] MariaDB inicializado e escutando na porta 3306.
    goto mariadb_ready
)
if %DB_TRIES% geq 15 (
    echo [!] Aviso: MariaDB nao respondeu na porta 3306 dentro de 15s. Tentando continuar...
    goto mariadb_ready
)
timeout /t 1 /nobreak >nul
goto wait_mariadb

:mariadb_ready
:: 2. Verificar/Iniciar FastAPI Central (Radar + Skins na porta 8080)
echo [*] Verificando servidor FastAPI (porta 8080)...
netstat -ano | findstr /R /C:":8080 .*LISTENING" >nul
if %ERRORLEVEL% equ 0 (
    echo [+] Servidor FastAPI ja esta ativo na porta 8080.
    goto fastapi_ready
)

if not exist "%SERVER_ROOT%\arsenal_web\app.py" (
    echo [!] ERRO: "%SERVER_ROOT%\arsenal_web\app.py" nao encontrado.
    pause
    exit /b 1
)

echo [*] Iniciando FastAPI (arsenal_web\app.py) em segundo plano...
start "CsBot Central Web UI" /D "%SERVER_ROOT%\arsenal_web" /min "%CSBOT_PY%" app.py

set /a WEB_TRIES=0
:wait_fastapi
set /a WEB_TRIES+=1
netstat -ano | findstr /R /C:":8080 .*LISTENING" >nul
if %ERRORLEVEL% equ 0 (
    echo [+] FastAPI inicializado e escutando na porta 8080.
    goto fastapi_ready
)
if %WEB_TRIES% geq 20 (
    echo [!] ERRO: FastAPI nao respondeu na porta 8080 dentro de 20s.
    pause
    exit /b 1
)
timeout /t 1 /nobreak >nul
goto wait_fastapi

:fastapi_ready
echo [*] Abrindo CsBot Central (aba padrao: Radar ^| segunda aba: Skins)...
if not "%CSBOT_NO_BROWSER%"=="1" start "" "http://localhost:8080/central"
exit /b 0