/**
 * ==============================================================================
 * CsBot Tactical Radar 2D & Operations Center (TOC) Engine
 * Renderizador de alta performance via HTML5 Canvas + WebSocket 20Hz
 * ==============================================================================
 */

(() => {
    'use strict';

    // 1. Constantes de Projeção Oficial de de_mirage (CS2 Source 2)
    const MIRAGE_PROJECTION = {
        pos_x: -3230.0,
        pos_y: 1713.0,
        scale: 5.0
    };

    // 2. Principais Spots Táticos e Callouts da Mirage (calibrados por de_mirage.json / plant_zones)
    const MIRAGE_CALLOUTS = [
        { name: "BOMBSITE A", x: -450, y: -2100, type: "site" },
        { name: "BOMBSITE B", x: -1850, y: 320, type: "site" },
        { name: "Ticket / CT", x: -1021, y: -2489, type: "ct" },
        { name: "Jungle", x: -1234, y: -1240, type: "mid" },
        { name: "Cabecinha", x: -541, y: -1444, type: "a" },
        { name: "Conector", x: -700, y: -980, type: "mid" },
        { name: "Janela (Window)", x: -1200, y: -650, type: "mid" },
        { name: "Varanda / Short", x: -903, y: 191, type: "mid" },
        { name: "Underpass (Rato)", x: -1030, y: -429, type: "mid" },
        { name: "Top Mid", x: 368, y: -223, type: "mid" },
        { name: "Palácio", x: 120, y: -2200, type: "a" },
        { name: "Rampa A", x: 320, y: -1590, type: "a" },
        { name: "Van", x: -2100, y: 750, type: "b" },
        { name: "Apartamentos B", x: -850, y: 620, type: "b" },
        { name: "Mercado", x: -1800, y: -600, type: "b" },
        { name: "Banco (Forest)", x: -2500, y: 320, type: "b" },
        { name: "Base CT", x: -1750, y: -1780, type: "base" },
        { name: "Base TR", x: 1220, y: -100, type: "base" }
    ];

    // 3. Estado Global do Radar
    const state = {
        ws: null,
        wsConnected: false,
        telemetry: null,
        interpolatedPlayers: new Map(), // slot -> { x, y, yaw, hp, targetX, targetY, targetYaw }
        radarImage: new Image(),
        radarLoaded: false,
        lastFrameTime: performance.now(),
        pulsePhase: 0,
        pauseCommandPending: false,
        pendingPauseTarget: null,
        pendingPauseTimer: null,
        debugActive: false,
        debugClosingTimer: null,
        debugState: 'idle', // 'idle' | 'active' | 'closing'
        debugPending: false,
        debugPendingTimer: null,
        tabVisible: true,
        rafId: null,
        bgCacheCanvas: null,
        bgCacheKey: '',
        rosterNodes: new Map(), // slot -> { el, key, avatar, role, name, weapon, hpBar, hpVal, spot, stance }
        lastAlertsSig: '',
        myPosModalOpen: true,
        preferredCtPos: 'auto',
        lastPositionSyncSent: false,
        options: {
            showCallouts: true,
            showFov: true
        }
    };

    const CT_POS_STORAGE_KEY = 'csbot_ct_pos_pref';
    const DEBUG_CLOSING_MS = 10000;

    // 4. Elementos DOM
    const DOM = {
        canvas: document.getElementById('radarCanvas'),
        ctx: null,
        mapNameText: document.getElementById('mapNameText'),
        tickrateText: document.getElementById('tickrateText'),
        toggleCallouts: document.getElementById('toggleCallouts'),
        toggleFov: document.getElementById('toggleFov'),
        btnMyPosModal: document.getElementById('btnMyPosModal'),
        btnFullscreen: document.getElementById('btnFullscreen'),
        myPosModal: document.getElementById('myPosModal'),
        myPosBadge: document.getElementById('myPosBadge'),
        myPosValue: document.getElementById('myPosValue'),
        myPosDetail: document.getElementById('myPosDetail'),
        btnCloseMyPos: document.getElementById('btnCloseMyPos'),
        ctPosSwitch: document.getElementById('ctPosSwitch'),
        posModeHint: document.getElementById('posModeHint'),
        c4Banner: document.getElementById('c4Banner'),
        c4Title: document.getElementById('c4Title'),
        c4Timer: document.getElementById('c4Timer'),
        c4DefuseBar: document.getElementById('c4DefuseBar'),
        defuseProgress: document.getElementById('defuseProgress'),
        ctScore: document.getElementById('ctScore'),
        trScore: document.getElementById('trScore'),
        roundBadge: document.getElementById('roundBadge'),
        phaseBadge: document.getElementById('phaseBadge'),
        buyStatePill: document.getElementById('buyStatePill'),
        teamCashText: document.getElementById('teamCashText'),
        tacticName: document.getElementById('tacticName'),
        tacticSummary: document.getElementById('tacticSummary'),
        tempoPill: document.getElementById('tempoPill'),
        tierPill: document.getElementById('tierPill'),
        stagingTimerPill: document.getElementById('stagingTimerPill'),
        alertsContainer: document.getElementById('alertsContainer'),
        voiceCmdText: document.getElementById('voiceCmdText'),
        voiceActionText: document.getElementById('voiceActionText'),
        rosterCount: document.getElementById('rosterCount'),
        rosterList: document.getElementById('rosterList'),
        btnPause: document.getElementById('btnPause'),
        btnDebug: document.getElementById('btnDebug'),
        debugIcon: document.getElementById('debugIcon'),
        debugLabel: document.getElementById('debugLabel'),
        debugDot: document.getElementById('debugDot')
    };

    if (DOM.canvas) {
        DOM.ctx = DOM.canvas.getContext('2d');
    }

    // 5. Conversão Matemática: CS2 World -> Radar Canvas 1024x1024
    function worldToRadar(worldX, worldY) {
        const rx = (worldX - MIRAGE_PROJECTION.pos_x) / MIRAGE_PROJECTION.scale;
        const ry = (MIRAGE_PROJECTION.pos_y - worldY) / MIRAGE_PROJECTION.scale;
        return { x: rx, y: ry };
    }

    // Normaliza ângulo com o menor delta circular (-PI a +PI)
    function lerpAngle(fromRad, toRad, t) {
        let diff = (toRad - fromRad) % (Math.PI * 2);
        if (diff < -Math.PI) diff += Math.PI * 2;
        if (diff > Math.PI) diff -= Math.PI * 2;
        return fromRad + diff * t;
    }

    // 6. Atualização e Interpolação de Jogadores a 60 FPS
    function updateInterpolation(deltaTime) {
        if (!state.telemetry || !state.telemetry.players) return;

        const lerpFactor = Math.min(1.0, deltaTime * 12.0); // Convergência suave (~0.2 a 0.35)

        const currentSlots = new Set();
        state.telemetry.players.forEach(p => {
            currentSlots.add(p.slot);
            const radarPos = worldToRadar(p.x, p.y);
            const targetYawRad = -p.yaw * (Math.PI / 180.0);

            if (!state.interpolatedPlayers.has(p.slot)) {
                state.interpolatedPlayers.set(p.slot, {
                    x: radarPos.x,
                    y: radarPos.y,
                    yawRad: targetYawRad,
                    hp: p.hp,
                    dto: p
                });
            } else {
                const interp = state.interpolatedPlayers.get(p.slot);
                interp.x += (radarPos.x - interp.x) * lerpFactor;
                interp.y += (radarPos.y - interp.y) * lerpFactor;
                interp.yawRad = lerpAngle(interp.yawRad, targetYawRad, lerpFactor);
                interp.hp += (p.hp - interp.hp) * lerpFactor;
                interp.dto = p;
            }
        });

        // Limpa slots desconectados
        for (const slot of state.interpolatedPlayers.keys()) {
            if (!currentSlots.has(slot)) {
                state.interpolatedPlayers.delete(slot);
            }
        }
    }

    function ensureBackgroundCache() {
        const key = `${state.radarLoaded ? 1 : 0}|${state.options.showCallouts ? 1 : 0}`;
        if (state.bgCacheCanvas && state.bgCacheKey === key) return state.bgCacheCanvas;

        if (!state.bgCacheCanvas) {
            state.bgCacheCanvas = document.createElement('canvas');
            state.bgCacheCanvas.width = 1024;
            state.bgCacheCanvas.height = 1024;
        }
        const bctx = state.bgCacheCanvas.getContext('2d');
        bctx.clearRect(0, 0, 1024, 1024);

        if (state.radarLoaded) {
            bctx.drawImage(state.radarImage, 0, 0, 1024, 1024);
        } else {
            bctx.fillStyle = "#388bfd";
            bctx.font = "bold 20px 'Cascadia Mono', monospace";
            bctx.textAlign = "center";
            bctx.fillText("CARREGANDO RADAR DE_MIRAGE...", 512, 512);
        }

        if (state.options.showCallouts) {
            drawCallouts(bctx);
        }

        state.bgCacheKey = key;
        return state.bgCacheCanvas;
    }

    function shouldAnimate() {
        return !document.hidden && state.tabVisible;
    }

    function scheduleNextFrame() {
        if (state.rafId !== null || !shouldAnimate()) return;
        state.lastFrameTime = performance.now();
        state.rafId = requestAnimationFrame(render);
    }

    function stopAnimationLoop() {
        if (state.rafId !== null) {
            cancelAnimationFrame(state.rafId);
            state.rafId = null;
        }
    }

    // 7. Loop de Desenho do Canvas (60 FPS apenas quando aba estiver visível)
    function render(currentTime) {
        state.rafId = null;
        if (!shouldAnimate()) return;

        const deltaTime = Math.min(0.1, (currentTime - state.lastFrameTime) / 1000.0);
        state.lastFrameTime = currentTime;
        state.pulsePhase = (currentTime / 300.0) % (Math.PI * 2);

        updateInterpolation(deltaTime);

        const ctx = DOM.ctx;
        if (ctx) {
            ctx.clearRect(0, 0, DOM.canvas.width, DOM.canvas.height);
            ctx.drawImage(ensureBackgroundCache(), 0, 0);
            drawC4(ctx);
            drawPlayers(ctx);
        }

        scheduleNextFrame();
    }

    // Camada decorativa de overlay tático
    function drawRadarOverlay(ctx) {
        const grad = ctx.createRadialGradient(512, 512, 380, 512, 512, 600);
        grad.addColorStop(0, "rgba(7, 9, 13, 0)");
        grad.addColorStop(1, "rgba(7, 9, 13, 0.55)");
        ctx.fillStyle = grad;
        ctx.fillRect(0, 0, 1024, 1024);
    }

    // Desenha Callouts e Nomes das Áreas
    function drawCallouts(ctx) {
        ctx.save();
        ctx.font = "bold 11px 'Inter', sans-serif";
        ctx.textAlign = "center";
        ctx.textBaseline = "middle";

        MIRAGE_CALLOUTS.forEach(callout => {
            const pos = worldToRadar(callout.x, callout.y);
            
            // Fundo da etiqueta
            const textWidth = ctx.measureText(callout.name).width;
            const padX = 6;
            const padY = 3;

            let bgColor = "rgba(13, 17, 23, 0.75)";
            let textColor = "#8b949e";
            let borderColor = "rgba(255, 255, 255, 0.1)";

            if (callout.type === "site") {
                bgColor = "rgba(255, 51, 68, 0.22)";
                textColor = "#ff6b77";
                borderColor = "rgba(255, 51, 68, 0.4)";
            } else if (callout.type === "ct") {
                textColor = "#79b8ff";
            } else if (callout.type === "base") {
                textColor = "#d29922";
            }

            ctx.fillStyle = bgColor;
            ctx.strokeStyle = borderColor;
            ctx.lineWidth = 1;

            const rx = pos.x - textWidth / 2 - padX;
            const ry = pos.y - 8 - padY;
            const rw = textWidth + padX * 2;
            const rh = 16 + padY * 2;

            ctx.beginPath();
            ctx.roundRect(rx, ry, rw, rh, 4);
            ctx.fill();
            ctx.stroke();

            ctx.fillStyle = textColor;
            ctx.fillText(callout.name, pos.x, pos.y);
        });
        ctx.restore();
    }

    // Desenha a C4 com Fidelidade Competitiva Oficial (Sem Visão Noturna / Sem Cheat)
    function drawC4(ctx) {
        if (!state.telemetry || !state.telemetry.c4) return;
        const c4 = state.telemetry.c4;

        // Determina o time do jogador humano
        let myTeam = "CT";
        for (const interp of state.interpolatedPlayers.values()) {
            if (interp.dto.is_human) {
                myTeam = interp.dto.team;
                break;
            }
        }

        if (c4.is_planted) {
            // Regra Oficial CS2: Se for CT e a bomba ainda não foi avistada/confirmada, NÃO desenha no radar!
            const isVisibleToTeam = (myTeam === "TR") || c4.is_spotted;
            if (!isVisibleToTeam) {
                return; // Oculta a bomba no radar para manter realismo competitivo
            }

            const pos = worldToRadar(c4.x, c4.y);
            const pulse = (Math.sin(state.pulsePhase * 3) + 1) * 0.5;

            ctx.save();
            // Onda de choque vermelha em expansão
            ctx.beginPath();
            ctx.arc(pos.x, pos.y, 14 + pulse * 10, 0, Math.PI * 2);
            ctx.fillStyle = `rgba(255, 51, 68, ${0.35 - pulse * 0.25})`;
            ctx.fill();

            // Círculo base da bomba
            ctx.beginPath();
            ctx.arc(pos.x, pos.y, 10, 0, Math.PI * 2);
            ctx.fillStyle = "#ff2233";
            ctx.strokeStyle = "#ffffff";
            ctx.lineWidth = 1.5;
            ctx.fill();
            ctx.stroke();

            // Ícone de Bomba
            ctx.font = "bold 12px 'Inter'";
            ctx.textAlign = "center";
            ctx.textBaseline = "middle";
            ctx.fillStyle = "#ffffff";
            ctx.fillText("💣", pos.x, pos.y + 1);

            // Texto Flutuante com strokeText leve (sem shadowBlur caro)
            ctx.font = "bold 10px 'Cascadia Mono', monospace";
            ctx.lineWidth = 3;
            ctx.strokeStyle = "rgba(0, 0, 0, 0.85)";
            ctx.fillStyle = "#ffffff";
            const siteLabel = c4.site && c4.site !== "?" ? `C4 (${c4.site})` : "C4 ARMADA";
            ctx.strokeText(siteLabel, pos.x, pos.y - 15);
            ctx.fillText(siteLabel, pos.x, pos.y - 15);

            ctx.restore();
        } else if (c4.is_dropped) {
            const isVisibleToTeam = (myTeam === "TR") || c4.is_spotted;
            if (!isVisibleToTeam) {
                return;
            }

            const pos = worldToRadar(c4.x, c4.y);
            const pulse = (Math.sin(state.pulsePhase * 2) + 1) * 0.5;

            ctx.save();
            ctx.beginPath();
            ctx.arc(pos.x, pos.y, 10 + pulse * 5, 0, Math.PI * 2);
            ctx.fillStyle = `rgba(255, 165, 0, ${0.35 - pulse * 0.2})`;
            ctx.fill();

            ctx.beginPath();
            ctx.arc(pos.x, pos.y, 8, 0, Math.PI * 2);
            ctx.fillStyle = "#ffa500";
            ctx.strokeStyle = "#ffffff";
            ctx.lineWidth = 1.5;
            ctx.fill();
            ctx.stroke();

            ctx.font = "bold 10px 'Inter'";
            ctx.textAlign = "center";
            ctx.textBaseline = "middle";
            ctx.fillStyle = "#ffffff";
            ctx.fillText("💣", pos.x, pos.y + 1);

            ctx.font = "bold 10px 'JetBrains Mono'";
            ctx.fillStyle = "#ffa500";
            ctx.fillText("C4 DROP", pos.x, pos.y - 13);
            ctx.restore();
        }
    }

    // Desenha Todos os Jogadores com Cones de Visão, Mira e Status
    function drawPlayers(ctx) {
        // Encontra o time do jogador humano
        let humanTeam = "CT";
        for (const interp of state.interpolatedPlayers.values()) {
            if (interp.dto.is_human) {
                humanTeam = interp.dto.team;
                break;
            }
        }

        // Desenha primeiro os mortos apenas da equipe aliada (evita vazar abates de inimigos não avistados)
        for (const interp of state.interpolatedPlayers.values()) {
            if (!interp.dto.is_alive && interp.dto.team === humanTeam) {
                drawDeadPlayer(ctx, interp);
            }
        }

        // Desenha cones de visão dos vivos (se ativado)
        if (state.options.showFov) {
            for (const interp of state.interpolatedPlayers.values()) {
                if (interp.dto.is_alive && (interp.dto.team === humanTeam || interp.dto.is_spotted)) {
                    drawPlayerFov(ctx, interp);
                }
            }
        }

        // Desenha os pontos dos jogadores vivos
        for (const interp of state.interpolatedPlayers.values()) {
            if (interp.dto.is_alive) {
                drawLivePlayer(ctx, interp, humanTeam);
            }
        }
    }

    // Marcador de Morte Suave
    function drawDeadPlayer(ctx, interp) {
        ctx.save();
        ctx.strokeStyle = "rgba(139, 148, 158, 0.45)";
        ctx.lineWidth = 2;
        const size = 5;

        ctx.beginPath();
        ctx.moveTo(interp.x - size, interp.y - size);
        ctx.lineTo(interp.x + size, interp.y + size);
        ctx.moveTo(interp.x + size, interp.y - size);
        ctx.lineTo(interp.x - size, interp.y + size);
        ctx.stroke();
        ctx.restore();
    }

    // Cone de Visão (FOV ~75 graus com gradiente direcional)
    function drawPlayerFov(ctx, interp) {
        const isHuman = interp.dto.is_human;
        const fovAngle = (75 * Math.PI) / 180.0;
        const fovRadius = isHuman ? 130 : 95;
        const halfFov = fovAngle / 2;

        ctx.save();
        ctx.beginPath();
        ctx.moveTo(interp.x, interp.y);
        ctx.arc(interp.x, interp.y, fovRadius, interp.yawRad - halfFov, interp.yawRad + halfFov);
        ctx.closePath();

        const grad = ctx.createRadialGradient(interp.x, interp.y, 5, interp.x, interp.y, fovRadius);
        if (isHuman) {
            grad.addColorStop(0, "rgba(255, 215, 0, 0.35)");
            grad.addColorStop(1, "rgba(255, 215, 0, 0.0)");
        } else if (interp.dto.team === "CT") {
            grad.addColorStop(0, "rgba(56, 139, 253, 0.22)");
            grad.addColorStop(1, "rgba(56, 139, 253, 0.0)");
        } else if (interp.dto.team === "TR") {
            grad.addColorStop(0, "rgba(240, 136, 62, 0.22)");
            grad.addColorStop(1, "rgba(240, 136, 62, 0.0)");
        } else {
            grad.addColorStop(0, "rgba(255, 51, 68, 0.25)");
            grad.addColorStop(1, "rgba(255, 51, 68, 0.0)");
        }

        ctx.fillStyle = grad;
        ctx.fill();
        ctx.restore();
    }

    // Desenha o Ponto do Jogador com Anel de HP, Direção e Identidade
    function drawLivePlayer(ctx, interp, humanTeam) {
        const p = interp.dto;
        const isHuman = p.is_human;
        const isTeammate = p.team === humanTeam;
        const isEnemy = !isTeammate && p.team !== "SPEC";

        // Se for inimigo e não estiver 'spotted', não desenha (preserva realismo tático)
        if (isEnemy && !p.is_spotted) {
            return;
        }

        ctx.save();

        const dotRadius = isHuman ? 10 : 8;

        // Cores Primárias
        let mainColor = "#388bfd"; // CT
        if (isHuman) {
            mainColor = "#ffd700"; // Dourado exclusivo para o humano
        } else if (p.team === "TR") {
            mainColor = "#f0883e"; // TR
        }
        if (isEnemy) {
            mainColor = "#ff3344"; // Inimigo spotted
        }

        // 1. Halo Pulsante para o Humano ou Inimigo Revelado
        if (isHuman) {
            const pulse = (Math.sin(state.pulsePhase * 2.5) + 1) * 0.5;
            ctx.beginPath();
            ctx.arc(interp.x, interp.y, dotRadius + 4 + pulse * 5, 0, Math.PI * 2);
            ctx.strokeStyle = `rgba(255, 215, 0, ${0.45 - pulse * 0.25})`;
            ctx.lineWidth = 2;
            ctx.stroke();
        } else if (isEnemy) {
            const pulse = (Math.sin(state.pulsePhase * 4) + 1) * 0.5;
            ctx.beginPath();
            ctx.arc(interp.x, interp.y, dotRadius + 3 + pulse * 4, 0, Math.PI * 2);
            ctx.strokeStyle = `rgba(255, 51, 68, ${0.5 - pulse * 0.25})`;
            ctx.lineWidth = 1.5;
            ctx.stroke();
        }

        // 2. Anel de Vida (HP Arc) ao redor do círculo
        const hpPercent = Math.max(0, Math.min(100, interp.hp)) / 100.0;
        ctx.beginPath();
        ctx.arc(interp.x, interp.y, dotRadius + 2.5, -Math.PI / 2, -Math.PI / 2 + Math.PI * 2 * hpPercent);
        let hpColor = "#00ff66";
        if (interp.hp < 30) hpColor = "#ff3344";
        else if (interp.hp < 60) hpColor = "#ffa500";
        ctx.strokeStyle = hpColor;
        ctx.lineWidth = 2.5;
        ctx.stroke();

        // 3. Círculo do Jogador
        ctx.beginPath();
        ctx.arc(interp.x, interp.y, dotRadius, 0, Math.PI * 2);
        ctx.fillStyle = mainColor;
        ctx.strokeStyle = "#07090d";
        ctx.lineWidth = 2;
        ctx.fill();
        ctx.stroke();

        // 4. Ponteiro de Direção (Ângulo de Mira Yaw)
        const arrowLen = dotRadius + 8;
        const arrowTipX = interp.x + Math.cos(interp.yawRad) * arrowLen;
        const arrowTipY = interp.y + Math.sin(interp.yawRad) * arrowLen;

        ctx.beginPath();
        ctx.moveTo(interp.x + Math.cos(interp.yawRad) * (dotRadius - 1), interp.y + Math.sin(interp.yawRad) * (dotRadius - 1));
        ctx.lineTo(arrowTipX, arrowTipY);
        ctx.strokeStyle = "#ffffff";
        ctx.lineWidth = 2.5;
        ctx.lineCap = "round";
        ctx.stroke();

        // 5. Se o jogador é o portador da C4, desenha o selo da bomba
        if (state.telemetry.c4 && state.telemetry.c4.carrier_name === p.name) {
            ctx.font = "bold 11px 'Inter'";
            ctx.fillStyle = "#ffffff";
            ctx.fillText("💣", interp.x + 10, interp.y - 10);
        }

        // 6. Rótulo com Nome e Função (Role)
        ctx.font = isHuman ? "bold 11px 'Inter'" : "600 10px 'Inter'";
        ctx.textAlign = "center";
        ctx.textBaseline = "bottom";

        let labelText = isHuman ? `${p.name} (VOCÊ)` : p.name;
        if (p.role && !isHuman && isTeammate) {
            const shortRole = p.role.replace("Role_", "").substring(0, 4).toUpperCase();
            labelText = `[${shortRole}] ${p.name}`;
        }

        const textWidth = ctx.measureText(labelText).width;
        ctx.fillStyle = "rgba(7, 9, 13, 0.85)";
        ctx.fillRect(interp.x - textWidth / 2 - 3, interp.y - dotRadius - 16, textWidth + 6, 13);
        
        ctx.fillStyle = isHuman ? "#ffd700" : (isEnemy ? "#ff6b77" : "#f0f6fc");
        ctx.fillText(labelText, interp.x, interp.y - dotRadius - 4);

        ctx.restore();
    }

    function clearPausePending() {
        state.pauseCommandPending = false;
        state.pendingPauseTarget = null;
        if (state.pendingPauseTimer) {
            clearTimeout(state.pendingPauseTimer);
            state.pendingPauseTimer = null;
        }
        if (DOM.btnPause) {
            DOM.btnPause.disabled = false;
            DOM.btnPause.classList.remove('pending');
        }
    }

    function setPausePending(targetPaused) {
        clearPausePending();
        state.pauseCommandPending = true;
        state.pendingPauseTarget = targetPaused;
        if (DOM.btnPause) {
            DOM.btnPause.disabled = true;
            DOM.btnPause.classList.add('pending');
        }
        state.pendingPauseTimer = setTimeout(() => {
            clearPausePending();
        }, 1200);
    }

    function updatePauseUi(isPaused) {
        const paused = Boolean(isPaused);

        if (DOM.btnPause) {
            DOM.btnPause.textContent = paused ? "▶️ Retomar" : "⏸️ Pausar";
            DOM.btnPause.classList.toggle('paused', paused);
            DOM.btnPause.setAttribute('aria-pressed', paused ? 'true' : 'false');
            DOM.btnPause.dataset.paused = paused ? 'true' : 'false';
        }

        if (DOM.phaseBadge) {
            if (paused) {
                DOM.phaseBadge.textContent = "PAUSADO";
                DOM.phaseBadge.classList.add('paused');
            } else {
                DOM.phaseBadge.classList.remove('paused');
            }
        }

        if (state.pauseCommandPending && (state.pendingPauseTarget === null || paused === state.pendingPauseTarget)) {
            clearPausePending();
        }
    }

    function clearDebugPending() {
        state.debugPending = false;
        if (state.debugPendingTimer) {
            clearTimeout(state.debugPendingTimer);
            state.debugPendingTimer = null;
        }
        if (DOM.btnDebug) {
            DOM.btnDebug.disabled = false;
            DOM.btnDebug.classList.remove('pending');
        }
    }

    function setDebugPending() {
        clearDebugPending();
        state.debugPending = true;
        if (DOM.btnDebug) {
            DOM.btnDebug.disabled = true;
            DOM.btnDebug.classList.add('pending');
        }
        state.debugPendingTimer = setTimeout(clearDebugPending, 1500);
    }

    function applyDebugVisualState(visualState) {
        state.debugState = visualState;
        if (DOM.btnDebug) {
            DOM.btnDebug.dataset.debugState = visualState;
            DOM.btnDebug.classList.toggle('active', visualState === 'active');
            DOM.btnDebug.classList.toggle('closing', visualState === 'closing');
            DOM.btnDebug.setAttribute('aria-pressed', visualState === 'active' ? 'true' : 'false');
        }
        if (DOM.debugIcon) {
            DOM.debugIcon.textContent = visualState === 'active' ? '⏹️' : '🐞';
        }
        if (DOM.debugLabel) {
            DOM.debugLabel.textContent = visualState === 'active' ? 'Debug ON' : 'Debug';
        }
        if (DOM.debugDot) {
            DOM.debugDot.className = `debug-dot ${visualState}`;
            const tip = visualState === 'active'
                ? 'Debug ativo — gravando log forense'
                : (visualState === 'closing'
                    ? 'Debug encerrado e salvo'
                    : 'Debug inativo');
            DOM.debugDot.title = tip;
            DOM.debugDot.setAttribute('aria-label', tip);
        }
    }

    function updateDebugUi(isDebugActive, triggeredByStop = false) {
        const active = Boolean(isDebugActive);
        const wasActive = state.debugActive;
        state.debugActive = active;

        if (active) {
            if (state.debugClosingTimer) {
                clearTimeout(state.debugClosingTimer);
                state.debugClosingTimer = null;
            }
            applyDebugVisualState('active');
        } else if (triggeredByStop || wasActive) {
            if (state.debugClosingTimer) {
                clearTimeout(state.debugClosingTimer);
            }
            applyDebugVisualState('closing');
            state.debugClosingTimer = setTimeout(() => {
                state.debugClosingTimer = null;
                if (!state.debugActive) {
                    applyDebugVisualState('idle');
                }
            }, DEBUG_CLOSING_MS);
        } else if (!state.debugClosingTimer) {
            applyDebugVisualState('idle');
        }

        if (state.debugPending) {
            clearDebugPending();
        }
    }

    function updatePositionUi(data) {
        const mode = (data && data.human_position_mode) || (state.preferredCtPos === 'auto' ? 'auto' : 'locked');
        const lockedKey = (data && data.human_locked_sector) || (state.preferredCtPos === 'auto' ? '' : state.preferredCtPos);
        const lockedLabel = (data && data.human_locked_label) || 'Automático';
        const assignedSector = (data && data.human_assigned_sector) || lockedLabel || 'Automático';
        const detail = (data && data.human_assigned_detail) || 'Ajusta a cada round conforme a tática ativa.';
        const selectedKey = lockedKey || 'auto';

        if (DOM.ctPosSwitch) {
            const buttons = DOM.ctPosSwitch.querySelectorAll('.pos-pill');
            buttons.forEach(btn => {
                const isSel = btn.dataset.pos === selectedKey;
                btn.classList.toggle('active', isSel);
                btn.setAttribute('aria-pressed', isSel ? 'true' : 'false');
            });
        }

        if (DOM.posModeHint) {
            if (mode === 'tactic_override') {
                DOM.posModeHint.textContent = `Override stack • Fixo: ${lockedLabel}`;
                DOM.posModeHint.style.color = 'var(--accent-orange)';
            } else if (mode === 'locked') {
                DOM.posModeHint.textContent = `Fixo (2-1-2): ${lockedLabel}`;
                DOM.posModeHint.style.color = 'var(--accent-gold)';
            } else {
                DOM.posModeHint.textContent = 'Padrão: Automático';
                DOM.posModeHint.style.color = 'var(--accent-cyan)';
            }
        }

        if (DOM.myPosModal) {
            DOM.myPosModal.classList.toggle('mode-locked', mode === 'locked');
            DOM.myPosModal.classList.toggle('mode-override', mode === 'tactic_override');
        }
        if (DOM.myPosBadge) {
            if (mode === 'tactic_override') {
                DOM.myPosBadge.textContent = 'STACK OVERRIDE';
                DOM.myPosBadge.className = 'my-pos-badge override';
            } else if (mode === 'locked') {
                DOM.myPosBadge.textContent = 'FIXO';
                DOM.myPosBadge.className = 'my-pos-badge locked';
            } else {
                DOM.myPosBadge.textContent = 'AUTO';
                DOM.myPosBadge.className = 'my-pos-badge auto';
            }
        }
        if (DOM.myPosValue) {
            DOM.myPosValue.textContent = assignedSector;
        }
        if (DOM.myPosDetail) {
            DOM.myPosDetail.textContent = detail;
        }
    }

    function setMyPosModalOpen(open) {
        state.myPosModalOpen = Boolean(open);
        if (DOM.myPosModal) {
            DOM.myPosModal.classList.toggle('hidden', !state.myPosModalOpen);
        }
        if (DOM.btnMyPosModal) {
            DOM.btnMyPosModal.setAttribute('aria-expanded', state.myPosModalOpen ? 'true' : 'false');
        }
    }

    // ==========================================================================
    // 8. Atualização do Painel Lateral (TOC - 30% Right Sidebar)
    // ==========================================================================
    function updateSidebar(data) {
        if (!data) return;

        // 8.1 Header & Placar
        if (DOM.ctScore) DOM.ctScore.textContent = data.ct_score;
        if (DOM.trScore) DOM.trScore.textContent = data.tr_score;
        if (DOM.roundBadge) DOM.roundBadge.textContent = `ROUND ${data.round}`;

        if (DOM.phaseBadge) {
            let phaseText = data.phase;
            if (data.is_paused) phaseText = "PAUSADO";
            else if (data.is_warmup) phaseText = "AQUECIMENTO";
            else if (data.is_freezetime) phaseText = "FREEZETIME";
            else if (data.phase === "Staging") phaseText = "STAGING";
            else if (data.phase === "Executing") phaseText = "EXECUTANDO";
            else if (data.phase === "PostPlantHold") phaseText = "PÓS-PLANT";
            else if (data.phase === "Retake") phaseText = "RETAKE";
            else if (data.phase === "TacticalSave") phaseText = "SAVE TÁTICO";

            DOM.phaseBadge.textContent = phaseText;
            DOM.phaseBadge.className = `phase-badge ${data.is_freezetime ? 'freezetime' : ''} ${data.is_paused ? 'paused' : ''}`.trim();
        }

        if (DOM.buyStatePill) {
            const buyMap = {
                "FULL_BUY": "FULL BUY",
                "FORCE_BUY": "FORCE BUY",
                "HALF_BUY": "HALF BUY",
                "LIGHT_BUY": "LIGHT BUY",
                "FULL_ECO": "ECO TOTAL",
                "ECO": "ECO TOTAL",
                "PISTOL_ROUND": "PISTOL ROUND",
                "UNKNOWN_INCOMPLETE_BUY": "EM COMPRA"
            };
            const buyText = buyMap[data.buy_state] || data.buy_state;
            DOM.buyStatePill.textContent = buyText;
            DOM.buyStatePill.className = `econ-pill ${(data.buy_state || "full_buy").toLowerCase().replace(/_/g, '-')}`;
        }

        updatePauseUi(Boolean(data.is_paused));
        if (typeof data.is_debug_active === 'boolean') {
            updateDebugUi(data.is_debug_active, false);
        }
        updatePositionUi(data);

        if (DOM.teamCashText) {
            DOM.teamCashText.textContent = `Caixa da Equipe: $${(data.team_money || 0).toLocaleString('en-US')}`;
        }

        // 8.2 Tática Ativa
        if (DOM.tacticName) {
            DOM.tacticName.textContent = data.tactic_name || "Aguardando definição tática...";
        }
        if (DOM.tacticSummary) {
            DOM.tacticSummary.textContent = data.tactic_summary || "Bots aguardando chamada de posicionamento.";
        }
        if (DOM.tempoPill) {
            DOM.tempoPill.textContent = `RITMO: ${data.tempo || "PADRÃO"}`;
        }
        if (DOM.tierPill) {
            DOM.tierPill.textContent = `${data.tier || "TIER 1"}`;
        }
        if (DOM.stagingTimerPill) {
            if (data.staging_time_remaining > 0) {
                DOM.stagingTimerPill.style.display = "inline-block";
                DOM.stagingTimerPill.textContent = `STAGING: ${data.staging_time_remaining.toFixed(1)}s`;
            } else {
                DOM.stagingTimerPill.style.display = "none";
            }
        }

        // Alertas contextuais (atualiza apenas se mudar)
        if (DOM.alertsContainer) {
            const alerts = Array.isArray(data.alerts) ? data.alerts : [];
            const sig = alerts.join('|');
            if (sig !== state.lastAlertsSig) {
                state.lastAlertsSig = sig;
                DOM.alertsContainer.innerHTML = "";
                alerts.forEach(alertText => {
                    const alertDiv = document.createElement("div");
                    alertDiv.className = "alert-item";
                    alertDiv.textContent = `⚠️ ${alertText}`;
                    DOM.alertsContainer.appendChild(alertDiv);
                });
            }
        }

        // 8.3 Feed de Voz IGL (Faster-Whisper)
        if (DOM.voiceCmdText) {
            if (data.last_voice_command && data.last_voice_command.trim().length > 0) {
                DOM.voiceCmdText.innerHTML = `"${escapeHtml(data.last_voice_command)}"`;
            } else {
                DOM.voiceCmdText.innerHTML = `<i>Segure 'V' no jogo para comandar por voz...</i>`;
            }
        }
        if (DOM.voiceActionText) {
            if (data.last_voice_action && data.last_voice_action.trim().length > 0) {
                DOM.voiceActionText.textContent = data.last_voice_action;
            } else {
                DOM.voiceActionText.textContent = "Status: Reconhecimento ativo via Faster-Whisper";
            }
        }

        // 8.4 Banner Flutuante de Bomba (C4) - Regra Oficial CS2 Sem Trapaça
        if (data.c4 && data.c4.is_planted) {
            DOM.c4Banner.classList.remove('hidden');

            const human = data.players.find(p => p.is_human);
            const myTeam = human ? human.team : "CT";
            const isSpotted = data.c4.is_spotted || myTeam === "TR";

            if (myTeam === "TR") {
                if (DOM.c4Title) DOM.c4Title.textContent = `💣 C4 ARMADA NO BOMBSITE ${data.c4.site || "BOMB"}`;
                if (DOM.c4Timer) DOM.c4Timer.textContent = "PROTEJA O PLANT - IMPEÇA O DEFUSE";
            } else {
                if (isSpotted && data.c4.site && data.c4.site !== "?") {
                    if (DOM.c4Title) DOM.c4Title.textContent = `💣 C4 LOCALIZADA NO BOMBSITE ${data.c4.site}`;
                    if (DOM.c4Timer) DOM.c4Timer.textContent = "INICIE O RETAKE COM A EQUIPE";
                } else {
                    if (DOM.c4Title) DOM.c4Title.textContent = "⚠️ C4 PLANTADA (LOCAL NÃO CONFIRMADO)";
                    if (DOM.c4Timer) DOM.c4Timer.textContent = "PROCURE POR BARULHOS OU VÁ AO BOMB";
                }
            }

            // Oculta barra de progresso de defuse para manter fidelidade competitiva oficial
            if (DOM.c4DefuseBar) {
                DOM.c4DefuseBar.classList.add('hidden');
            }
        } else {
            DOM.c4Banner.classList.add('hidden');
        }

        // 8.5 Lista de Posicionamento da Equipe (Roster)
        updateRoster(data.players);
    }

    const TEAM_BOT_AVATARS = {
        braum: "/static/icons/ct/Braum.jpg",
        eldrin: "/static/icons/ct/Eldrin.jpg",
        gunter: "/static/icons/ct/Gunter.jpg",
        kaelen: "/static/icons/ct/Kaelen.jpg",
        max: "/static/icons/ct/Max.jpg",
        kragor: "/static/icons/tr/Kragor.jpg",
        mordecai: "/static/icons/tr/Mordecai.jpg",
        saurak: "/static/icons/tr/Saurak.jpg",
        twitch: "/static/icons/tr/Twitch.jpg",
        vex: "/static/icons/tr/Vex.jpg"
    };

    function resolvePlayerAvatarUrl(player) {
        if (!player || player.is_human) return "";
        if (player.avatar_url && typeof player.avatar_url === "string" && player.avatar_url.length > 0) {
            return player.avatar_url;
        }
        const key = (player.name || "").trim().toLowerCase();
        return TEAM_BOT_AVATARS[key] || "";
    }

    // Atualiza Lista de Jogadores da Equipe com keyed DOM diffing por slot (evita reflow 20x/s)
    function updateRoster(players) {
        if (!DOM.rosterList || !players) return;

        const human = players.find(p => p.is_human);
        const myTeam = human ? human.team : "CT";
        const teamPlayers = players.filter(p => p.team === myTeam);
        const aliveCount = teamPlayers.filter(p => p.is_alive).length;

        if (DOM.rosterCount) {
            const countText = `${aliveCount}/${teamPlayers.length} VIVOS`;
            if (DOM.rosterCount.textContent !== countText) {
                DOM.rosterCount.textContent = countText;
            }
        }

        teamPlayers.sort((a, b) => {
            if (a.is_human) return -1;
            if (b.is_human) return 1;
            return a.name.localeCompare(b.name);
        });

        const activeSlots = new Set();
        teamPlayers.forEach((p, idx) => {
            activeSlots.add(p.slot);

            let roleClass = "rotator";
            let roleLabel = p.role || "Bot";
            if (p.is_human) {
                roleClass = "human";
                roleLabel = "IGL";
            } else if (roleLabel.toLowerCase().includes("awp")) {
                roleClass = "awp";
                roleLabel = "AWP";
            } else if (roleLabel.toLowerCase().includes("entry")) {
                roleClass = "entry";
                roleLabel = "ENTRY";
            } else if (roleLabel.toLowerCase().includes("anchor")) {
                roleClass = "anchor";
                roleLabel = "ANCHOR";
            } else if (roleLabel.toLowerCase().includes("support") || roleLabel.toLowerCase().includes("rotator")) {
                roleClass = "rotator";
                roleLabel = "ROTATOR";
            }

            let hpColor = "#00e676";
            if (p.hp < 30) hpColor = "#ff3344";
            else if (p.hp < 60) hpColor = "#ffa500";

            let stanceClass = "passivo";
            const sLower = (p.stance || "").toLowerCase();
            if (sLower.includes("jiggle")) stanceClass = "jiggle";
            else if (sLower.includes("poke") || sLower.includes("aggress")) stanceClass = "poke";
            else if (sLower.includes("one")) stanceClass = "oneanddone";

            const weaponFormatted = (p.weapon || "faca").toUpperCase();
            const avatarUrl = resolvePlayerAvatarUrl(p);
            const teamClass = (p.team || "").toLowerCase() === "tr" ? "tr" : "ct";
            const hpDisplay = p.is_alive ? p.hp : 0;
            const spotText = p.spot || "Base";
            const stanceText = p.stance || "Hold";
            const cardClass = `roster-card ${p.is_human ? 'is-human' : ''} ${!p.is_alive ? 'dead' : ''}`.trim();

            let entry = state.rosterNodes.get(p.slot);
            if (!entry) {
                const card = document.createElement("div");
                card.className = cardClass;
                card.innerHTML = `
                    <div class="card-top">
                        <div class="player-identity">
                            <img class="player-avatar ${teamClass}" alt="" loading="lazy" style="display:none" />
                            <span class="role-badge"></span>
                            <span class="player-name"></span>
                        </div>
                        <span class="weapon-label"></span>
                    </div>
                    <div class="card-mid">
                        <div class="hp-bar-bg">
                            <div class="hp-bar-fill"></div>
                        </div>
                        <span class="hp-val"></span>
                    </div>
                    <div class="card-bottom">
                        <div class="spot-tag">
                            <span>📍</span>
                            <span class="spot-text"></span>
                        </div>
                        <span class="stance-pill"></span>
                    </div>
                `;
                entry = {
                    el: card,
                    avatar: card.querySelector('.player-avatar'),
                    role: card.querySelector('.role-badge'),
                    name: card.querySelector('.player-name'),
                    weapon: card.querySelector('.weapon-label'),
                    hpBar: card.querySelector('.hp-bar-fill'),
                    hpVal: card.querySelector('.hp-val'),
                    spot: card.querySelector('.spot-text'),
                    stance: card.querySelector('.stance-pill'),
                    sig: ''
                };
                state.rosterNodes.set(p.slot, entry);
            }

            const sig = `${cardClass}|${avatarUrl}|${teamClass}|${roleClass}|${roleLabel}|${p.name}|${weaponFormatted}|${hpDisplay}|${hpColor}|${spotText}|${stanceClass}|${stanceText}`;
            if (entry.sig !== sig) {
                entry.sig = sig;
                entry.el.className = cardClass;
                if (avatarUrl) {
                    if (entry.avatar.getAttribute('src') !== avatarUrl) {
                        entry.avatar.setAttribute('src', avatarUrl);
                    }
                    entry.avatar.alt = p.name;
                    entry.avatar.className = `player-avatar ${teamClass}`;
                    entry.avatar.style.display = '';
                } else {
                    entry.avatar.style.display = 'none';
                }
                entry.role.className = `role-badge ${roleClass}`;
                entry.role.textContent = roleLabel;
                entry.name.textContent = p.name;
                entry.weapon.textContent = weaponFormatted;
                entry.hpBar.style.width = `${hpDisplay}%`;
                entry.hpBar.style.backgroundColor = hpColor;
                entry.hpVal.style.color = hpColor;
                entry.hpVal.textContent = String(hpDisplay);
                entry.spot.textContent = spotText;
                entry.stance.className = `stance-pill ${stanceClass}`;
                entry.stance.textContent = stanceText;
            }

            const currentAtIdx = DOM.rosterList.children[idx];
            if (currentAtIdx !== entry.el) {
                DOM.rosterList.insertBefore(entry.el, currentAtIdx || null);
            }
        });

        for (const [slot, entry] of state.rosterNodes.entries()) {
            if (!activeSlots.has(slot)) {
                entry.el.remove();
                state.rosterNodes.delete(slot);
            }
        }
    }

    // ==========================================================================
    // 9. Comunicação em Tempo Real (WebSocket + Fallback Polling)
    // ==========================================================================
    function connectWebSocket() {
        const protocol = window.location.protocol === 'https:' ? 'wss:' : 'ws:';
        const wsUrl = `${protocol}//${window.location.host}/ws/radar`;

        try {
            state.ws = new WebSocket(wsUrl);

            state.ws.onopen = () => {
                state.wsConnected = true;
                if (DOM.tickrateText) {
                    DOM.tickrateText.textContent = "20Hz WS LIVE";
                    DOM.tickrateText.style.color = "var(--accent-cyan)";
                }
                if (!state.lastPositionSyncSent && state.preferredCtPos && state.preferredCtPos !== 'auto') {
                    state.lastPositionSyncSent = true;
                    sendCommand(`!pos ${state.preferredCtPos}`);
                }
            };

            state.ws.onmessage = (event) => {
                try {
                    const data = JSON.parse(event.data);
                    if (!data) return;

                    if (data.type === 'command_ack') {
                        if (typeof data.is_paused === 'boolean') {
                            state.telemetry = { ...(state.telemetry || {}), is_paused: data.is_paused };
                            updatePauseUi(data.is_paused);
                        }
                        if (typeof data.is_debug_active === 'boolean') {
                            state.telemetry = { ...(state.telemetry || {}), is_debug_active: data.is_debug_active };
                            updateDebugUi(data.is_debug_active, data.command === '!debug stop');
                        }
                        if (data.human_position_mode) {
                            state.telemetry = {
                                ...(state.telemetry || {}),
                                human_position_mode: data.human_position_mode,
                                human_locked_sector: data.human_locked_sector || '',
                                human_locked_label: data.human_locked_label || 'Automático',
                                human_assigned_sector: data.human_assigned_sector || '',
                                human_assigned_detail: data.human_assigned_detail || ''
                            };
                            updatePositionUi(state.telemetry);
                        }
                        if (data.command === '!pause' || data.command === '!continue') {
                            clearPausePending();
                        }
                        if (data.command && data.command.startsWith('!debug')) {
                            clearDebugPending();
                        }
                        return;
                    }

                    if (data.type === 'command_error') {
                        const errMsg = data.message || data.error || 'Servidor CS2 offline';
                        console.error(`[Radar WS] Erro ao executar ${data.command}: ${errMsg}`);
                        if (DOM.voiceActionText) {
                            DOM.voiceActionText.textContent = `Erro no comando ${data.command || ''}: ${errMsg}`.trim();
                        }
                        if (data.command === '!pause' || data.command === '!continue') {
                            clearPausePending();
                        }
                        if (data.command && data.command.startsWith('!debug')) {
                            clearDebugPending();
                        }
                        return;
                    }

                    if (data.map) {
                        state.telemetry = data;
                        updateSidebar(data);
                    } else if (typeof data.is_paused === 'boolean') {
                        state.telemetry = { ...(state.telemetry || {}), is_paused: data.is_paused };
                        updatePauseUi(data.is_paused);
                    }
                } catch (e) {
                    console.error("[Radar WS] Erro ao processar telemetria:", e);
                }
            };

            state.ws.onclose = () => {
                state.wsConnected = false;
                if (DOM.tickrateText) {
                    DOM.tickrateText.textContent = "FALLBACK HTTP";
                    DOM.tickrateText.style.color = "var(--accent-red)";
                }
                startHttpFallbackPolling();
                setTimeout(connectWebSocket, 1500);
            };

            state.ws.onerror = () => {
                state.ws?.close();
            };
        } catch (e) {
            console.warn("[Radar WS] Falha ao instanciar WebSocket. Ativando fallback polling.");
            startHttpFallbackPolling();
            setTimeout(connectWebSocket, 2500);
        }
    }

    async function fetchRadarStateOnce() {
        try {
            const resp = await fetch('/api/radar/state');
            if (!resp.ok) return;
            const data = await resp.json();
            if (!data) return;
            if (data.map) {
                state.telemetry = data;
                updateSidebar(data);
            } else if (typeof data.is_paused === 'boolean') {
                state.telemetry = { ...(state.telemetry || {}), is_paused: data.is_paused };
                updatePauseUi(data.is_paused);
            }
        } catch { }
    }

    let fallbackTimer = null;
    function startHttpFallbackPolling() {
        if (fallbackTimer) return;
        fallbackTimer = setInterval(async () => {
            if (state.wsConnected) {
                clearInterval(fallbackTimer);
                fallbackTimer = null;
                return;
            }
            await fetchRadarStateOnce();
        }, 750);
    }

    // Envio de Comando Tático ao C# Bridge via WebSocket ou REST
    async function sendCommand(cmd) {
        if (!cmd) return { ok: false, error: 'empty_command' };

        if (state.ws && state.ws.readyState === WebSocket.OPEN) {
            state.ws.send(JSON.stringify({ command: cmd }));
            console.log(`[Radar CMD] Comando enviado via WS: ${cmd}`);
            return { ok: true, transport: 'ws' };
        }

        try {
            const resp = await fetch('/api/radar/command', {
                method: 'POST',
                headers: { 'Content-Type': 'application/json' },
                body: JSON.stringify({ command: cmd })
            });

            let payload = null;
            try {
                payload = await resp.json();
            } catch {
                payload = null;
            }

            if (!resp.ok || (payload && payload.status === 'error')) {
                const errMsg = (payload && (payload.message || payload.error)) || `HTTP ${resp.status}`;
                console.error(`[Radar CMD] Erro HTTP ao enviar ${cmd}:`, errMsg);
                if (DOM.voiceActionText) {
                    DOM.voiceActionText.textContent = `Erro no comando ${cmd}: ${errMsg}`;
                }
                if (cmd === '!pause' || cmd === '!continue') {
                    clearPausePending();
                }
                if (cmd.startsWith('!debug')) {
                    clearDebugPending();
                }
                return { ok: false, error: errMsg, status: resp.status, data: payload };
            }

            if (payload && typeof payload.is_debug_active === 'boolean') {
                state.telemetry = { ...(state.telemetry || {}), is_debug_active: payload.is_debug_active };
                updateDebugUi(payload.is_debug_active, cmd === '!debug stop');
            }
            if (payload && payload.human_position_mode) {
                state.telemetry = {
                    ...(state.telemetry || {}),
                    human_position_mode: payload.human_position_mode,
                    human_locked_sector: payload.human_locked_sector || '',
                    human_locked_label: payload.human_locked_label || 'Automático',
                    human_assigned_sector: payload.human_assigned_sector || '',
                    human_assigned_detail: payload.human_assigned_detail || ''
                };
                updatePositionUi(state.telemetry);
            }
            if (cmd.startsWith('!debug')) {
                clearDebugPending();
            }

            if (payload && typeof payload.is_paused === 'boolean') {
                state.telemetry = { ...(state.telemetry || {}), is_paused: payload.is_paused };
                updatePauseUi(payload.is_paused);
                if (state.telemetry.map) {
                    updateSidebar(state.telemetry);
                }
                if (cmd === '!pause' || cmd === '!continue') {
                    clearPausePending();
                }
            } else if (cmd === '!pause' || cmd === '!continue') {
                await fetchRadarStateOnce();
                clearPausePending();
            }

            console.log(`[Radar CMD] Comando enviado via HTTP: ${cmd}`);
            return { ok: true, transport: 'http', data: payload };
        } catch (err) {
            console.error("[Radar CMD] Erro ao enviar comando:", err);
            if (DOM.voiceActionText) {
                DOM.voiceActionText.textContent = `Falha de conexão ao enviar ${cmd}`;
            }
            if (cmd === '!pause' || cmd === '!continue') {
                clearPausePending();
            }
            if (cmd.startsWith('!debug')) {
                clearDebugPending();
            }
            return { ok: false, error: String(err) };
        }
    }

    // Utilitário de escape HTML
    function escapeHtml(text) {
        if (!text) return "";
        return text.replace(/&/g, "&amp;")
                   .replace(/</g, "&lt;")
                   .replace(/>/g, "&gt;")
                   .replace(/"/g, "&quot;")
                   .replace(/'/g, "&#039;");
    }

    // ==========================================================================
    // 10. Inicialização de Eventos e Listeners
    // ==========================================================================
    function init() {
        // 1. Carrega a Imagem do Radar Oficial
        state.radarImage.src = "/static/de_mirage_radar.png";
        state.radarImage.onload = () => {
            state.radarLoaded = true;
            state.bgCacheKey = '';
        };

        // Restaura preferência salva do switch CT
        try {
            const savedPos = localStorage.getItem(CT_POS_STORAGE_KEY);
            if (savedPos) state.preferredCtPos = savedPos;
        } catch {}
        updatePositionUi({
            human_position_mode: state.preferredCtPos === 'auto' ? 'auto' : 'locked',
            human_locked_sector: state.preferredCtPos === 'auto' ? '' : state.preferredCtPos
        });

        // 2. Controles de Toggle
        if (DOM.toggleCallouts) {
            DOM.toggleCallouts.addEventListener('change', (e) => {
                state.options.showCallouts = e.target.checked;
                state.bgCacheKey = '';
            });
        }

        if (DOM.toggleFov) {
            DOM.toggleFov.addEventListener('change', (e) => {
                state.options.showFov = e.target.checked;
            });
        }

        if (DOM.btnMyPosModal) {
            DOM.btnMyPosModal.addEventListener('click', () => setMyPosModalOpen(!state.myPosModalOpen));
        }
        if (DOM.btnCloseMyPos) {
            DOM.btnCloseMyPos.addEventListener('click', () => setMyPosModalOpen(false));
        }

        if (DOM.btnFullscreen) {
            DOM.btnFullscreen.addEventListener('click', () => {
                if (!document.fullscreenElement) {
                    document.documentElement.requestFullscreen().catch(() => {});
                } else {
                    document.exitFullscreen().catch(() => {});
                }
            });
        }

        // 3. Switch de Posição CT
        if (DOM.ctPosSwitch) {
            DOM.ctPosSwitch.addEventListener('click', (e) => {
                const btn = e.target.closest('.pos-pill');
                if (!btn) return;
                const posKey = btn.dataset.pos || 'auto';
                state.preferredCtPos = posKey;
                state.lastPositionSyncSent = true;
                try { localStorage.setItem(CT_POS_STORAGE_KEY, posKey); } catch {}
                updatePositionUi({
                    ...(state.telemetry || {}),
                    human_position_mode: posKey === 'auto' ? 'auto' : 'locked',
                    human_locked_sector: posKey === 'auto' ? '' : posKey,
                    human_locked_label: btn.textContent.trim(),
                    human_assigned_sector: btn.textContent.trim(),
                    human_assigned_detail: posKey === 'auto'
                        ? 'Ajusta a cada round conforme a tática ativa.'
                        : 'Fixo em todos os rounds 2-1-2 (em STACK ECO você acompanha o stack).'
                });
                sendCommand(`!pos ${posKey}`);
            });
        }

        // 4. Ações Rápidas (Apenas Pausar/Retomar e Debug)
        if (DOM.btnPause) {
            DOM.btnPause.addEventListener('click', () => {
                if (state.pauseCommandPending) return;
                const isPaused = !!(state.telemetry && state.telemetry.is_paused);
                const targetPaused = !isPaused;
                setPausePending(targetPaused);
                sendCommand(isPaused ? "!continue" : "!pause");
            });
        }

        if (DOM.btnDebug) {
            DOM.btnDebug.addEventListener('click', () => {
                if (state.debugPending) return;
                const turningOff = state.debugActive;
                setDebugPending();
                if (turningOff) {
                    sendCommand("!debug stop");
                } else {
                    sendCommand("!debug on");
                }
            });
        }

        // Pausa/retoma Canvas quando aba do navegador ou aba da Central estiver oculta
        document.addEventListener('visibilitychange', () => {
            if (shouldAnimate()) scheduleNextFrame();
            else stopAnimationLoop();
        });
        window.addEventListener('message', (event) => {
            if (event.origin !== window.location.origin) return;
            const msg = event.data;
            if (msg && msg.type === 'csbot_tab_visibility') {
                state.tabVisible = Boolean(msg.active);
                if (shouldAnimate()) scheduleNextFrame();
                else stopAnimationLoop();
            }
        });

        // 5. Inicia WebSocket, Sincronização Inicial e Loop de Renderização
        applyDebugVisualState('idle');
        fetchRadarStateOnce();
        connectWebSocket();
        scheduleNextFrame();
    }

    // Inicia quando o DOM estiver pronto
    if (document.readyState === 'loading') {
        document.addEventListener('DOMContentLoaded', init);
    } else {
        init();
    }
})();
