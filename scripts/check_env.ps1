# ==============================================================================
# CsBot AI - Environment & Dependency Checker + Auto Steam Sync
# ==============================================================================

# 0. Sincronização Automática com o CS2 Oficial da Steam
$serverRoot = if (Test-Path "E:\CS2_AI_Server") { "E:\CS2_AI_Server" } else { (Resolve-Path "$PSScriptRoot\..").Path }
$serverGame = Join-Path $serverRoot "game"

# Detectar pasta do CS2 oficial da Steam (prioriza Disco C:)
$candidateSteamPaths = @(
    "C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game",
    "E:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game",
    "D:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game",
    "H:\SteamLibrary\steamapps\common\Counter-Strike Global Offensive\game",
    "C:\Steam\steamapps\common\Counter-Strike Global Offensive\game"
)

$steamGame = $candidateSteamPaths | Where-Object { Test-Path "$_\csgo\steam.inf" } | Select-Object -First 1

function Repair-Cs2Junctions {
    param([string]$SteamGameDir, [string]$ServerGameDir)

    $pairs = @(
        @{ Dst = (Join-Path $ServerGameDir "csgo_community_addons"); Src = (Join-Path $SteamGameDir "csgo_community_addons") },
        @{ Dst = (Join-Path $ServerGameDir "csgo_lv"); Src = (Join-Path $SteamGameDir "csgo_lv") }
    )
    foreach ($sub in @("maps", "panorama", "resource", "rpt", "save", "_iconcache")) {
        $pairs += @{
            Dst = (Join-Path $ServerGameDir "csgo\$sub")
            Src = (Join-Path $SteamGameDir "csgo\$sub")
        }
    }

    foreach ($p in $pairs) {
        if (-not (Test-Path $p.Src)) { continue }
        $needsFix = $false
        $item = Get-Item -LiteralPath $p.Dst -Force -ErrorAction SilentlyContinue
        if (-not $item) {
            $needsFix = $true
        } elseif ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            $curTarget = ($item.Target | Select-Object -First 1)
            if (-not $curTarget -or -not (Test-Path $p.Dst) -or ($curTarget.TrimEnd('\','/') -ne $p.Src.TrimEnd('\','/'))) {
                $needsFix = $true
            }
        }
        if ($needsFix) {
            if ($item) {
                cmd /c "rmdir `"$($p.Dst)`"" 2>$null | Out-Null
            }
            New-Item -ItemType Junction -Path $p.Dst -Target $p.Src -ErrorAction SilentlyContinue | Out-Null
            Write-Host "[+] Juncao reparada: $($p.Dst) -> $($p.Src)" -ForegroundColor Green
        }
    }
}

if ($steamGame -and (Test-Path $serverGame)) {
    Repair-Cs2Junctions -SteamGameDir $steamGame -ServerGameDir $serverGame

    $steamInfPath = Join-Path $steamGame "csgo\steam.inf"
    $serverInfPath = Join-Path $serverGame "csgo\steam.inf"

    $steamInfRaw = Get-Content $steamInfPath -Raw -ErrorAction SilentlyContinue
    $serverInfRaw = if (Test-Path $serverInfPath) { Get-Content $serverInfPath -Raw -ErrorAction SilentlyContinue } else { "" }

    $steamPatch = if ($steamInfRaw -match 'PatchVersion=([^\r\n]+)') { $matches[1] } else { "Desconhecido" }
    $steamBuild = if ($steamInfRaw -match 'ClientVersion=([^\r\n]+)') { $matches[1] } else { "Desconhecido" }

    $serverPatch = if ($serverInfRaw -match 'PatchVersion=([^\r\n]+)') { $matches[1] } else { "Ausente" }
    $serverBuild = if ($serverInfRaw -match 'ClientVersion=([^\r\n]+)') { $matches[1] } else { "Ausente" }

    $isOutOfDate = ($steamBuild -ne $serverBuild) -or ($steamPatch -ne $serverPatch)

    if ($isOutOfDate) {
        Write-Host "[!] Atualizacao do CS2 detectada na Steam ($steamGame)!" -ForegroundColor Yellow
        Write-Host "    -> Versao Steam:    $steamPatch (Build $steamBuild)" -ForegroundColor Cyan
        Write-Host "    -> Versao Servidor: $serverPatch (Build $serverBuild)" -ForegroundColor Magenta
        Write-Host "[*] Sincronizando binarios e definicoes do jogo automaticamente..." -ForegroundColor Yellow

        # 1. Copiar steam.inf atualizado
        Copy-Item -Path $steamInfPath -Destination $serverInfPath -Force

        # 2. Sincronizar binários executáveis e dlls mais novos via robocopy incremental
        $robocopyArgs = @("/xo", "/fft", "/e", "/r:1", "/w:1", "/njh", "/njs", "/ndl", "/nc", "/ns")
        & robocopy (Join-Path $steamGame "bin") (Join-Path $serverGame "bin") @robocopyArgs | Out-Null
        & robocopy (Join-Path $steamGame "csgo\bin") (Join-Path $serverGame "csgo\bin") @robocopyArgs | Out-Null
        & robocopy (Join-Path $steamGame "core") (Join-Path $serverGame "core") @robocopyArgs | Out-Null

        # 3. Verificar arquivos VPK novos ou modificados (HardLink no mesmo disco; Copy-Item entre discos diferentes)
        $srcVpks = Get-ChildItem -Path (Join-Path $steamGame "csgo") -Filter "*.vpk" -File -ErrorAction SilentlyContinue
        $dstCsgo = Join-Path $serverGame "csgo"
        $sameVolume = ($steamGame[0] -eq $serverGame[0])
        $newVpks = 0
        foreach ($vpk in $srcVpks) {
            $targetVpk = Join-Path $dstCsgo $vpk.Name
            $needsLink = $false
            if (Test-Path $targetVpk) {
                $targetItem = Get-Item $targetVpk
                if ($vpk.Length -ne $targetItem.Length -or $vpk.LastWriteTime -ne $targetItem.LastWriteTime) {
                    Remove-Item $targetVpk -Force -ErrorAction SilentlyContinue
                    $needsLink = $true
                }
            } else {
                $needsLink = $true
            }

            if ($needsLink) {
                if ($sameVolume) {
                    New-Item -ItemType HardLink -Path $targetVpk -Target $vpk.FullName -ErrorAction SilentlyContinue | Out-Null
                } else {
                    Copy-Item -Path $vpk.FullName -Destination $targetVpk -Force -ErrorAction SilentlyContinue
                }
                $newVpks++
            }
        }
        if ($newVpks -gt 0) {
            Write-Host "[+] Atualizados/Criados $newVpks arquivos VPK em game/csgo/." -ForegroundColor Green
        }

        Write-Host "[+] Servidor CS2 sincronizado com sucesso para a Versao $steamPatch (Build $steamBuild)!" -ForegroundColor Green
    } else {
        Write-Host "[+] Servidor CS2 sincronizado com o cliente Steam (Patch: $serverPatch, Build: $serverBuild | $steamGame)." -ForegroundColor Green
    }
} else {
    Write-Host "[i] Pasta oficial do CS2 da Steam nao encontrada para verificacao de versao." -ForegroundColor DarkGray
}

# 1. Verificando Injeção do Metamod no gameinfo.gi
$gi = Join-Path $serverGame "csgo\gameinfo.gi"
if (Test-Path $gi) {
    $content = [System.IO.File]::ReadAllText($gi, [System.Text.Encoding]::UTF8)
    if ($content -notmatch 'csgo/addons/metamod') {
        Write-Host "[!] Metamod ausente no gameinfo.gi do servidor dedicado. Injetando..." -ForegroundColor Yellow
        $target = "Game_LowViolence\s+csgo_lv[^\r\n]*"
        $content = $content -replace $target, "`$0`r`n`t`t`tGame`tcsgo/addons/metamod"
        [System.IO.File]::WriteAllText($gi, $content, [System.Text.Encoding]::UTF8)
        Write-Host "[+] Metamod configurado com sucesso em $serverRoot!" -ForegroundColor Green
    } else {
        Write-Host "[+] Metamod verificado com sucesso no gameinfo.gi do servidor ($serverRoot)." -ForegroundColor Green
    }
}

# 2. Verificando MariaDB (Porta 3306)
$mysqldProc = Get-Process mysqld -ErrorAction SilentlyContinue
if ($mysqldProc) {
    Write-Host "[+] MariaDB ja esta em execucao na porta 3306." -ForegroundColor Green
} else {
    Write-Host "[*] Iniciando MariaDB portatil em $serverRoot\database..." -ForegroundColor Cyan
    $myIni = (Resolve-Path (Join-Path $serverRoot "database\my.ini")).Path
    $mysqld = (Resolve-Path (Join-Path $serverRoot "database\mariadb\bin\mysqld.exe")).Path
    Start-Process -FilePath $mysqld -ArgumentList "--defaults-file=`"$myIni`"" -WindowStyle Hidden
    Start-Sleep -Seconds 2
    Write-Host "[+] MariaDB iniciado." -ForegroundColor Green
}

# 3. Verificando Ollama (Porta 11434) apontando para G:\ollama-models
if (-not $env:OLLAMA_MODELS) {
    $env:OLLAMA_MODELS = "G:\ollama-models"
}
try {
    $null = Invoke-RestMethod -Uri "http://localhost:11434/api/tags" -Method Get -TimeoutSec 2 -ErrorAction Stop
    Write-Host "[+] Ollama ja esta em execucao na porta 11434 (OLLAMA_MODELS=$($env:OLLAMA_MODELS))." -ForegroundColor Green
} catch {
    Write-Host "[*] Iniciando servico do Ollama em segundo plano (OLLAMA_MODELS=$($env:OLLAMA_MODELS))..." -ForegroundColor Cyan
    $ollamaExe = "C:\Users\ricar\AppData\Local\Programs\Ollama\ollama.exe"
    if (Test-Path $ollamaExe) {
        Start-Process -FilePath $ollamaExe -ArgumentList "serve" -WindowStyle Hidden
        Start-Sleep -Seconds 3
        Write-Host "[+] Ollama iniciado." -ForegroundColor Green
    } else {
        Write-Host "[!] Executavel do Ollama nao encontrado em $ollamaExe" -ForegroundColor Red
    }
}

# 4. Aquecendo classificador primario lfm3:1.7b (com fallback qwen3:1.7b) na VRAM da GPU (keep_alive: -1, think: false)
$warmed = $false
foreach ($warmModel in @("lfm3:1.7b", "qwen3:1.7b")) {
    Write-Host "[*] Aquecendo modelo $warmModel na VRAM..." -ForegroundColor Cyan
    try {
        $warmup = @{
            model = $warmModel
            prompt = "ok"
            stream = $false
            think = $false
            keep_alive = -1
            options = @{ num_predict = 1 }
        } | ConvertTo-Json
        $null = Invoke-RestMethod -Uri "http://localhost:11434/api/generate" -Method Post -Body $warmup -ContentType "application/json" -TimeoutSec 20
        Write-Host "[+] $warmModel aquecido e mantido na VRAM (keep_alive: -1, think: false)." -ForegroundColor Green
        $warmed = $true
        break
    } catch {
        Write-Host "[!] Falha ao aquecer $warmModel no Ollama: $($_.Exception.Message)" -ForegroundColor Yellow
    }
}
if (-not $warmed) {
    Write-Host "[!] Nenhum modelo Ollama aquecido. Execute 'ollama pull lfm3:1.7b' com OLLAMA_MODELS=G:\ollama-models." -ForegroundColor Yellow
}

Write-Host ""
Write-Host "================================================================================" -ForegroundColor Cyan
Write-Host "                  >>> COMANDO PARA CONECTAR NO JOGO <<<                         " -ForegroundColor Yellow
Write-Host "  No seu CS2, abra o console de desenvolvedor (tecla ' ou ~) e digite:          " -ForegroundColor White
Write-Host "                           connect 127.0.0.1:27016                              " -ForegroundColor Green
Write-Host "                                                                                " -ForegroundColor White
Write-Host "  Ou de duplo clique em 'conectar_cs2.bat' para conectar automaticamente!      " -ForegroundColor DarkGray
Write-Host "================================================================================" -ForegroundColor Cyan
Write-Host ""
