@echo off
setlocal EnableExtensions
chcp 65001 >nul
title Conectar ao Servidor CS2 AI [127.0.0.1:27016]
color 0A

set "SERVER_ADDR=127.0.0.1:27016"

echo ==============================================================================
echo                 CONECTAR AO SERVIDOR CS2 AI (CsBot)
echo                 Endereco: %SERVER_ADDR%
echo ==============================================================================
echo.

:: Copia o comando de conexao para a area de transferencia por conveniencia
echo connect %SERVER_ADDR%| clip
echo [+] Comando "connect %SERVER_ADDR%" copiado para a area de transferencia!
echo.

echo [*] Abrindo CS2 e conectando diretamente em %SERVER_ADDR%...
start "" "steam://rungameid/730//+connect %SERVER_ADDR%"

echo.
echo [i] Se o CS2 ja estiver aberto, pressione ' (ou ~) e aperte Ctrl+V + Enter.
timeout /t 4 >nul
exit /b 0