using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Perception;

namespace CsBotManager;

public class CombatAdapter
{
    private readonly CsBotManagerPlugin _plugin;
    private readonly BotLocomotionDriver _locomotionDriver;
    private readonly MidRoundAdapter _midRoundAdapter;

    public TacticalCalloutSystem? CalloutSystem { get; set; }
    public MapProfileManager? MapProfileManager { get; set; }

    // Cooldown para evitar re-gatilhos contínuos enquanto o bot troca de arma ou recua
    private readonly Dictionary<int, float> _actionCooldowns = new();
    private readonly Dictionary<int, float> _lastCombatTime = new();
    private float _lastTickCheck = 0.0f;

    public CombatAdapter(
        CsBotManagerPlugin plugin,
        BotLocomotionDriver locomotionDriver,
        MidRoundAdapter midRoundAdapter)
    {
        _plugin = plugin;
        _locomotionDriver = locomotionDriver;
        _midRoundAdapter = midRoundAdapter;
    }

    public void OnRoundStart()
    {
        _actionCooldowns.Clear();
        _lastCombatTime.Clear();
        _lastTickCheck = 0.0f;
    }

    public void OnPlayerHurt(EventPlayerHurt @event)
    {
        float now = Server.CurrentTime;

        if (@event.Userid != null && @event.Userid.IsValid && @event.Userid.IsBot)
        {
            _lastCombatTime[@event.Userid.Slot] = now;
            CheckBotCombatState(@event.Userid, now);
        }

        if (@event.Attacker != null && @event.Attacker.IsValid && @event.Attacker.IsBot)
        {
            _lastCombatTime[@event.Attacker.Slot] = now;
            CheckBotCombatState(@event.Attacker, now);
        }
    }

    // =========================================================================
    // CICLO DE MONITORAMENTO DE COMBATE A ~10Hz (MÓDULO 4)
    // =========================================================================
    public void UpdateTick(float currentTime, List<CCSPlayerController> aliveBots, IReadOnlyList<CCSPlayerController>? preFetchedPlayers = null)
    {
        if (currentTime - _lastTickCheck < 0.10f) return;
        _lastTickCheck = currentTime;

        foreach (var bot in aliveBots)
        {
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive || !bot.IsBot) continue;

            float lastCombat = _lastCombatTime.GetValueOrDefault(bot.Slot, -100f);
            bool isEnemyVisible = bot.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;

            if (isEnemyVisible || (currentTime - lastCombat <= 2.5f))
            {
                CheckBotCombatState(bot, currentTime, preFetchedPlayers);
            }
        }
    }

    private void CheckBotCombatState(CCSPlayerController bot, float currentTime, IReadOnlyList<CCSPlayerController>? preFetchedPlayers = null)
    {
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return;

        // Respeita cooldown mínimo de ação por bot
        if (_actionCooldowns.TryGetValue(bot.Slot, out float cd) && currentTime < cd)
        {
            return;
        }

        var pawn = bot.PlayerPawn.Value;
        if (pawn == null || pawn.AbsOrigin == null) return;

        var weaponServices = pawn.WeaponServices;
        var activeWeapon = weaponServices?.ActiveWeapon.Value;
        if (activeWeapon == null || !activeWeapon.IsValid) return;

        string designerName = activeWeapon.DesignerName ?? "";
        if (!IsPrimaryWeapon(designerName)) return;

        // Verifica se a munição no pente zerou durante o tiroteio ativo
        if (activeWeapon.Clip1 > 0) return;

        var botPos = pawn.AbsOrigin;

        // Localiza o inimigo vivo mais próximo para calcular a distância de engajamento (reusa snapshot do tick quando vindo do UpdateTick; fresh em OnPlayerHurt)
        var allPlayers = preFetchedPlayers ?? Utilities.GetPlayers();
        CCSPlayerController? closestEnemy = null;
        float minEnemyDist = float.MaxValue;

        foreach (var p in allPlayers)
        {
            if (p == null || !p.IsValid || !p.PawnIsAlive || p.Team == bot.Team) continue;
            var enemyPawn = p.PlayerPawn.Value;
            if (enemyPawn?.AbsOrigin == null) continue;

            // Bloco 1 / F-009: Percepção legítima sem wallhack de raio cego
            if (!TacticalCalloutSystem.CanBotPerceiveEnemy(bot, p, CalloutSystem, MapProfileManager)) continue;

            float dist = (enemyPawn.AbsOrigin - botPos).Length();
            if (dist < minEnemyDist)
            {
                minEnemyDist = dist;
                closestEnemy = p;
            }
        }

        if (closestEnemy == null || minEnemyDist > 2000.0f) return;

        // ---------------------------------------------------------------------
        // CASO 1: Curta Distância (< 500u) -> Pistol Swap Seguro (Item 05)
        // Só dispara se confirmar pistola equipada com bala no pente, alvo visível e nenhum aliado na linha de tiro!
        // ---------------------------------------------------------------------
        if (minEnemyDist < 500.0f)
        {
            _actionCooldowns[bot.Slot] = currentTime + 2.0f;

            // Saca a pistola imediatamente e cancela a recarga lenta (emergência de combate sempre permitida pelo gate AUTH-03)
            _locomotionDriver.WeaponAuthorityGate.TryAuthorizeWrite(bot.Slot, "COMBAT_ADAPTER_EMERGENCY_PISTOL_SWAP", isCombatEmergency: true);
            bot.ExecuteClientCommand("slot2");

            var capturedEnemy = closestEnemy;
            var api = _locomotionDriver.BotApi;
            _plugin.AddRoundTimer(0.18f, () =>
            {
                if (api == null || !bot.IsValid || !bot.PawnIsAlive || capturedEnemy == null || !capturedEnemy.IsValid || !capturedEnemy.PawnIsAlive)
                    return;

                var bp = bot.PlayerPawn.Value;
                var ep = capturedEnemy.PlayerPawn.Value;
                if (bp?.AbsOrigin == null || ep?.AbsOrigin == null) return;

                var curWep = bp.WeaponServices?.ActiveWeapon.Value;
                if (curWep == null || !curWep.IsValid || !IsSecondaryWeapon(curWep.DesignerName) || curWep.Clip1 <= 0)
                    return;

                // Garante visão legítima real e nenhuma oclusão de smoke ou aliado na linha de fogo
                float nowVis = Server.CurrentTime;
                var lastVis = _locomotionDriver.PerceptionService.GetLastVisualContact(bot.Slot, capturedEnemy.Slot, 1.0f, nowVis);
                bool smokeBlocked = _locomotionDriver.PerceptionService.IsSegmentOccludedByAnySmoke(
                    bp.AbsOrigin.X, bp.AbsOrigin.Y, bp.AbsOrigin.Z + 64f,
                    ep.AbsOrigin.X, ep.AbsOrigin.Y, ep.AbsOrigin.Z + 52f,
                    nowVis);
                if (smokeBlocked || (lastVis == null && !(bp.Bot?.IsEnemyVisible ?? false))) return;

                var friendlyPositions = Utilities.GetPlayers()
                    .Where(f => f != null && f.IsValid && f.PawnIsAlive && f.Team == bot.Team && f.Slot != bot.Slot && f.PlayerPawn.Value?.AbsOrigin != null)
                    .Select(f =>
                    {
                        var o = f.PlayerPawn.Value!.AbsOrigin!;
                        return (o.X, o.Y, o.Z);
                    })
                    .ToList();

                if (HasFriendlyInFireLane(bp.AbsOrigin.X, bp.AbsOrigin.Y, bp.AbsOrigin.Z,
                        ep.AbsOrigin.X, ep.AbsOrigin.Y, ep.AbsOrigin.Z, friendlyPositions))
                {
                    return;
                }

                api.InjectUsercmd(bot.Slot, BotLocomotionDriver.IN_ATTACK, 240);
            });

            UtilityAndClockCoordinator.PrintTeamChatAndRadio(
                bot,
                bot.Team,
                bot.PlayerName,
                $"Pente seco no tiroteio a queima-roupa! Puxei a pistola!",
                "takingfire");
        }
        // ---------------------------------------------------------------------
        // CASO 2: Média / Longa Distância (>= 500u) -> Recuo Seguro & Recarga
        // ---------------------------------------------------------------------
        else
        {
            _actionCooldowns[bot.Slot] = currentTime + 3.2f;

            // Recua para cobertura furtiva e não fica aberto no meio do bomb
            _midRoundAdapter.ApplyAction(bot, MidRoundAction.HIDE_COVER, null);

            // Inicia recarga protegida atrás da parede (F-006: AddRoundTimer)
            bot.ExecuteClientCommand("+reload");
            _plugin.AddRoundTimer(0.1f, () =>
            {
                if (bot.IsValid && bot.PawnIsAlive)
                {
                    bot.ExecuteClientCommand("-reload");
                }
            });

            UtilityAndClockCoordinator.PrintTeamChatAndRadio(
                bot,
                bot.Team,
                bot.PlayerName,
                $"Pente zerado! Recuando para cobertura para recarregar!",
                "coverme");

            // Já notificado apenas ao próprio time via PrintTeamChatAndRadio acima.

            // Após tempo seguro de recarga (~2.4s), retoma o combate com Jiggle Peek (F-006: AddRoundTimer)
            _plugin.AddRoundTimer(2.4f, () =>
            {
                if (bot.IsValid && bot.PawnIsAlive)
                {
                    _midRoundAdapter.ApplyAction(bot, MidRoundAction.JIGGLE_PEEK, null);
                }
            });
        }
    }

    public static bool HasFriendlyInFireLane(
        float shooterX, float shooterY, float shooterZ,
        float targetX, float targetY, float targetZ,
        IReadOnlyList<(float X, float Y, float Z)> friendlyPositions,
        float halfConeDeg = 9.0f)
    {
        float tx = targetX - shooterX;
        float ty = targetY - shooterY;
        float tz = targetZ - shooterZ;
        float tDist = MathF.Sqrt(tx * tx + ty * ty + tz * tz);
        if (tDist < 10f) return false;

        float cosThresh = MathF.Cos(halfConeDeg * MathF.PI / 180f);
        foreach (var (fx, fy, fz) in friendlyPositions)
        {
            float dx = fx - shooterX;
            float dy = fy - shooterY;
            float dz = fz - shooterZ;
            float fDist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (fDist < 5f || fDist >= tDist) continue;
            float dot = (tx * dx + ty * dy + tz * dz) / (tDist * fDist);
            if (dot >= cosThresh) return true;
        }
        return false;
    }

    public static bool IsPrimaryWeapon(string? weaponDesignerName)
    {
        if (string.IsNullOrEmpty(weaponDesignerName)) return false;
        string name = weaponDesignerName.ToLowerInvariant();

        if (name.Contains("knife") || name.Contains("bayonet")) return false;
        if (name.Contains("grenade") || name.Contains("flashbang") || name.Contains("molotov") || name.Contains("incgrenade") || name.Contains("decoy")) return false;
        if (name.Contains("c4")) return false;

        // Pistolas
        if (name.Contains("glock") || name.Contains("usp") || name.Contains("hkp2000") ||
            name.Contains("p250") || name.Contains("deagle") || name.Contains("fiveseven") ||
            name.Contains("tec9") || name.Contains("cz75a") || name.Contains("revolver") ||
            name.Contains("elite"))
        {
            return false;
        }

        return true;
    }

    public static bool IsSecondaryWeapon(string? weaponDesignerName)
    {
        if (string.IsNullOrEmpty(weaponDesignerName)) return false;
        string name = weaponDesignerName.ToLowerInvariant();

        return name.Contains("glock") || name.Contains("usp") || name.Contains("hkp2000") ||
               name.Contains("p250") || name.Contains("deagle") || name.Contains("fiveseven") ||
               name.Contains("tec9") || name.Contains("cz75a") || name.Contains("revolver") ||
               name.Contains("elite");
    }
}

/// <summary>
/// Detector deterministico de ameaca imediata (visao direta, proximidade periferica ou passos audiveis)
/// para impedir que bots em deslocamento passem reto por inimigos ao lado.
/// </summary>
public static class CombatThreatDetector
{
    public const float ImmediateProximityUnits = 240.0f;
    public const float AudibleRunProximityUnits = 400.0f;
    public const float WidePeripheralFovUnits = 460.0f;
    public const float WidePeripheralHalfAngleDeg = 105.0f;
    public const float MaxVerticalDeltaUnits = 90.0f;
    public const float AudibleRunSpeedThreshold = 135.0f;

    public static bool ShouldInterruptMovementForEnemy(
        bool isEnemyVisible,
        float botX, float botY, float botZ, float botYawDeg,
        float enemyX, float enemyY, float enemyZ, float enemySpeed2D,
        out float dist3D)
    {
        float dx = enemyX - botX;
        float dy = enemyY - botY;
        float dz = enemyZ - botZ;
        dist3D = MathF.Sqrt(dx * dx + dy * dy + dz * dz);

        if (isEnemyVisible) return true;
        if (MathF.Abs(dz) > MaxVerticalDeltaUnits) return false;

        // 1. Contato colado / periferico imediato (<= 240u)
        if (dist3D <= ImmediateProximityUnits) return true;

        // 2. Passos audiveis de corrida proxima (<= 400u e correndo >= 135 u/s)
        if (dist3D <= AudibleRunProximityUnits && enemySpeed2D >= AudibleRunSpeedThreshold) return true;

        // 3. Cone frontal/periferico amplo (<= 460u e dentro de +-105 graus)
        if (dist3D <= WidePeripheralFovUnits)
        {
            float targetYaw = MathF.Atan2(dy, dx) * (180.0f / MathF.PI);
            float diff = ((targetYaw - botYawDeg + 540.0f) % 360.0f) - 180.0f;
            if (MathF.Abs(diff) <= WidePeripheralHalfAngleDeg) return true;
        }

        return false;
    }

    public static bool FindImmediateThreat(
        CCSPlayerController bot,
        PerceptionAndIntelService? intel,
        MapProfileManager? mapProfile,
        float currentTime,
        int currentTick,
        out CCSPlayerController? threatController,
        out WorldAimPoint? threatAimPoint,
        out bool yieldToNativeCombat,
        IReadOnlyList<CCSPlayerController>? preFetchedPlayers = null)
    {
        threatController = null;
        threatAimPoint = null;
        yieldToNativeCombat = false;

        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return false;
        var pawn = bot.PlayerPawn.Value;
        if (pawn == null || pawn.AbsOrigin == null) return false;

        if (intel != null)
        {
            var allPlayers = preFetchedPlayers ?? Utilities.GetPlayers();
            var outcome = intel.EvaluateObserverDecision(
                bot,
                allPlayers,
                mapProfile,
                currentTime,
                currentTick,
                out var visualSample,
                out var audioCue);

            if (outcome == PerceptionOutcomeKind.VisualConfirmed && visualSample != null)
            {
                threatController = allPlayers.FirstOrDefault(p => p != null && p.IsValid && p.Slot == visualSample.Value.CandidateSlot);
                threatAimPoint = visualSample.Value.ResolvedAimPoint;
                return true;
            }
            if (outcome == PerceptionOutcomeKind.YieldToNativeCombat)
            {
                // Motor diz que há inimigo visível, mas SpottedByMask individual não identificou:
                // não inventa coordenada do mais próximo atrás da parede!
                yieldToNativeCombat = true;
                return true;
            }
            if (outcome == PerceptionOutcomeKind.AudioInvestigation && audioCue != null)
            {
                threatAimPoint = audioCue.Value.EstimatedOrigin.ToEnemyAimPoint(isDucked: false, preferHead: false)
                    with { Source = AimPointSource.SectorEntrance };
                return true;
            }
            return false;
        }

        // Fallback legado se PerceptionService não estiver anexado (ex: testes sem serviço)
        if (FindImmediateThreat(bot, out threatController, out var legacyVec) && legacyVec != null)
        {
            threatAimPoint = new WorldAimPoint(legacyVec.X, legacyVec.Y, legacyVec.Z, AimPointSource.ObservedEnemyPose);
            return true;
        }
        return false;
    }

    public static bool FindImmediateThreat(
        CCSPlayerController bot,
        out CCSPlayerController? threatController,
        out Vector? threatPosition)
    {
        threatController = null;
        threatPosition = null;
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return false;

        var pawn = bot.PlayerPawn.Value;
        var pos = pawn?.AbsOrigin;
        if (pawn == null || pos == null) return false;

        bool nativeVisible = pawn.Bot?.IsEnemyVisible ?? false;
        float botYaw = pawn.EyeAngles?.Y ?? 0f;
        float bestDist = float.MaxValue;

        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.PawnIsAlive || p.Team == bot.Team) continue;
            if (p.Team != CsTeam.CounterTerrorist && p.Team != CsTeam.Terrorist) continue;
            var ep = p.PlayerPawn.Value;
            var epos = ep?.AbsOrigin;
            if (ep == null || epos == null) continue;

            var evel = ep.AbsVelocity;
            float eSpeed2D = evel != null ? MathF.Sqrt(evel.X * evel.X + evel.Y * evel.Y) : 0f;
            if (ShouldInterruptMovementForEnemy(
                nativeVisible,
                pos.X, pos.Y, pos.Z, botYaw,
                epos.X, epos.Y, epos.Z, eSpeed2D,
                out float d3d))
            {
                if (d3d < bestDist)
                {
                    bestDist = d3d;
                    threatController = p;
                    bool enemyDucked = false;
                    try { enemyDucked = (ep.Flags & 2u) != 0u; } catch { }
                    var aimPt = new GroundOrigin(epos.X, epos.Y, epos.Z).ToEnemyAimPoint(enemyDucked, preferHead: true);
                    threatPosition = new Vector(aimPt.X, aimPt.Y, aimPt.Z);
                }
            }
        }

        return nativeVisible || threatController != null;
    }
}
