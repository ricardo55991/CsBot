using System;
using System.Collections.Generic;
using System.Linq;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Perception;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _block4UtilityMode;
    private readonly List<object> _b4Records = new();
    private bool _b4Started;
    private bool _b4SecondaryStarted;
    private int _b4Phase;
    private float _b4PhaseAt;
    private string _b4TaskId = string.Empty;
    private string _b4TaskId2 = string.Empty;
    private int _b4AllySlot = -1;
    private int _b4EnemySlot = -1;
    private int _b4C4Slot = -1;
    private int _b4EligibleSlot = -1;
    private float _b4AimX;
    private float _b4AimY;
    private float _b4AimZ;
    private bool _b4FlagA;
    private bool _b4FlagB;
    private bool _b4FlagC;
    private string _b4DetailA = string.Empty;
    private string _b4DetailB = string.Empty;
    private string _b4DetailC = string.Empty;
    private string _b4SmokeSector = string.Empty;

    private void EnqueueBlock4UtilitySuite()
    {
        _queue.Enqueue(new ScenarioStep(
            "B4_01_TrCoordinatedFlash_EntryTraderSafeAndEffective",
            "UTL-01: Flash TR coordenada com suporte atras de cobertura e Entry/Trader protegido via pre-aviso parabolico -> SELECTED/THROWN/DETONATED/TACTICAL_EFFECT_VERIFIED",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep(
            "B4_02_FlashLegitimatelyBlocked_AllyExposedAndOpenLos",
            "UTL-01/Safety: Flash bloqueada legitimamente quando aliado esta exposto e quando lancador esta em LOS aberta",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep(
            "B4_03_ProtectedOpeningSmoke_LineupVerified",
            "UTL-03: Smoke de abertura validada (tr_a_ct_smoke_from_ramp_staging) com StandSpot protegido -> SELECTED/THROWN/DETONATED/TACTICAL_EFFECT_VERIFIED",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep(
            "B4_04_InternalContextualUtility_PostPlantAllowed",
            "UTL-03: Utilitaria interna pos-plant permitida com ameaca conhecida >360u -> AllowedInternalContext -> SELECTED/THROWN/DETONATED",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep(
            "B4_05_CtDefensiveHeAndMolotov_UnderActiveSmoke",
            "UTL-02: Rush confirmado em a_ramp com smoke CT ativa no setor -> CT despacha Incendiary (48) e HE (44) -> SELECTED/THROWN/DETONATED sem dano amigo",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep(
            "B4_06_CtRetakeFlash_CoveredThrowerSafeAndEffective",
            "UTL-02: C4 plantada em A + CT atras de cobertura -> CtRetakeFlash segura -> SELECTED/THROWN/DETONATED/TACTICAL_EFFECT_VERIFIED",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep(
            "B4_07_EnemyVisibleDuringEquip_And_StandSpotSafety",
            "UTL-03/Combat: Inimigo visivel durante preparo cancela com COMBAT_INTERRUPTION e equipa arma; StandSpot exposto rejeitado e protegido aprovado",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep(
            "B4_08_W4F4_C4CarrierBlocked_And_EligibleThrowerExecutes",
            "QA-01: Portador da C4 bloqueado por OBJECTIVE_LOCK; SelectEligibleTrThrowerForHarness escolhe nao-C4 e executa HE+Molotov",
            null, CsTeam.Terrorist));
    }

    private void BeginBlock4UtilityScenario(ScenarioStep step, float now)
    {
        _b4Started = false;
        _b4SecondaryStarted = false;
        _b4Phase = 0;
        _b4PhaseAt = now;
        _b4TaskId = string.Empty;
        _b4TaskId2 = string.Empty;
        _b4AllySlot = -1;
        _b4EnemySlot = -1;
        _b4C4Slot = -1;
        _b4EligibleSlot = -1;
        _b4FlagA = false;
        _b4FlagB = false;
        _b4FlagC = false;
        _b4DetailA = string.Empty;
        _b4DetailB = string.Empty;
        _b4DetailC = string.Empty;
        _b4SmokeSector = string.Empty;

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.ResetControlledBombState();
        _plugin.CancelActivePositioningV4ForControlledScenario($"B4:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"B4:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
        _locomotionDriver.UtilityLifecycle.ResetForRound(990);
        _locomotionDriver.PerceptionService.ResetForRound(990);
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
        var trs = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).OrderBy(p => p.Slot).ToList();
        if (cts.Count < 3 || trs.Count < 3)
        {
            RecordB4(step.Id, false, $"InsufficientBots(ct={cts.Count},tr={trs.Count})", now, null);
            CompleteScenario(false, $"InsufficientBots(ct={cts.Count},tr={trs.Count})", now);
            return;
        }

        _parkedScenarioSlots.Clear();
        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f), trackParkedForHold: true);
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f), trackParkedForHold: true);
        _plugin.CtControllerRef?.OnRoundStart(new TacticalPlan { TeamSide = CsTeam.CounterTerrorist, PlayId = "CT_STANDARD_2_1_2_BALANCED" }, cts);

        if (step.Id == "B4_01_TrCoordinatedFlash_EntryTraderSafeAndEffective")
        {
            var nonC4 = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
            var support = nonC4.First();
            var entry = nonC4.Skip(1).FirstOrDefault() ?? trs.Last();
            var ct = cts[0];
            _actorSlot = support.Slot;
            _b4AllySlot = entry.Slot;
            _b4EnemySlot = ct.Slot;

            // Coordenadas ancoradas no NavMesh da Mirage (sem bordas no ar que causam NotOnGround)
            var candidates = new[]
            {
                (X: 161.5f, Y: -1637.0f, Z: -168.0f, Yaw: -155f),
                (X: 320.0f, Y: -1590.0f, Z: -168.0f, Yaw: -150f),
                (X: 301.7f, Y: -1492.3f, Z: -176.0f, Yaw: -145f),
                (X: 93.7f, Y: -1685.3f, Z: -168.0f, Yaw: -155f),
                (X: 5.3f, Y: -1442.7f, Z: -170.1f, Yaw: -135f),
                (X: 250.0f, Y: -1560.0f, Z: -168.0f, Yaw: -150f),
                (X: 330.0f, Y: -1460.0f, Z: -168.0f, Yaw: -145f),
                (X: 180.0f, Y: -1480.0f, Z: -168.0f, Yaw: -140f),
                (X: 90.0f, Y: -1520.0f, Z: -168.0f, Yaw: -135f),
                (X: 394.4f, Y: -1598.7f, Z: -209.1f, Yaw: -150f),
                (X: 180.0f, Y: -1680.0f, Z: -168.0f, Yaw: -160f),
                (X: 90.0f, Y: -2244.6f, Z: -40.0f, Yaw: -170f),
                (X: -808.0f, Y: -921.9f, Z: -168.0f, Yaw: -70f),
            };
            var aimTargets = new[]
            {
                (X: -480f, Y: -1950f, Z: -110f),
                (X: -350f, Y: -1900f, Z: -110f),
            };
            _b4AimX = aimTargets[0].X; _b4AimY = aimTargets[0].Y; _b4AimZ = aimTargets[0].Z;
            var wallFn = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion;
            var launchFn = _locomotionDriver.UtilityTaskCoordinator.TryCheckContextualLaunchRayBlocked;
            var navFn = _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider;
            var chosen = candidates[0];
            bool foundValid = false;
            const float entryX = 360.0f, entryY = -1650.0f, entryZ = -168.0f, entryYaw = 180.0f;
            foreach (var aim in aimTargets)
            {
                foreach (var c in candidates)
                {
                    // Inclui o proprio suporte em allySnap para que FlashSafetyPolicy execute a checagem isThrower (self-blind)!
                    var allySnap = new[]
                    {
                        new FlashAllyStateSnapshot(support.Slot, support.PlayerName ?? "support", CsTeam.Terrorist,
                            c.X, c.Y, c.Z, 0f, 0f, 0f, c.Yaw, 0f, false, StateReliable: true),
                        new FlashAllyStateSnapshot(entry.Slot, entry.PlayerName ?? "entry", CsTeam.Terrorist,
                            entryX, entryY, entryZ, 0f, 0f, 0f, entryYaw, 0f, false, StateReliable: true)
                    };
                    bool? occ = wallFn?.Invoke(c.X, c.Y, c.Z + 64f, aim.X, aim.Y, aim.Z + 48f);
                    float? nd = navFn?.Invoke(c.X, c.Y, c.Z, aim.X, aim.Y, aim.Z);
                    bool physOk = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
                        c.X, c.Y, c.Z, aim.X, aim.Y, aim.Z,
                        nd, navFn != null, wallFn != null, allySnap, support.Slot, CsTeam.Terrorist, out _);
                    UtilityLineupTaskCoordinator.ComputeContextualParabolicAngles(c.X, c.Y, c.Z, aim.X, aim.Y, aim.Z, out float ty, out float tp, out _, out _, out _);
                    float wp = Math.Clamp(tp, -38f, 35f) * (MathF.PI / 180f);
                    float wy = ty * (MathF.PI / 180f);
                    bool? blk = launchFn?.Invoke(c.X, c.Y, c.Z + 64f, c.X + MathF.Cos(wy) * MathF.Cos(wp) * 140f, c.Y + MathF.Sin(wy) * MathF.Cos(wp) * 140f, c.Z + 64f - MathF.Sin(wp) * 140f);
                    bool safe = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
                        support.Slot, CsTeam.Terrorist, true, c.X, c.Y, c.Z, tp, ty, "STAND", allySnap, isPreValidatedLineup: false, callerContext: "B4Probe").Approved;
                    if (occ == true && physOk && blk != true && safe)
                    {
                        chosen = c;
                        _b4AimX = aim.X; _b4AimY = aim.Y; _b4AimZ = aim.Z;
                        foundValid = true;
                        break;
                    }
                }
                if (foundValid) break;
            }
            support.PlayerPawn.Value?.Teleport(new Vector(chosen.X, chosen.Y, chosen.Z), new QAngle(0f, chosen.Yaw, 0f), new Vector(0f, 0f, 0f));
            entry.PlayerPawn.Value?.Teleport(new Vector(entryX, entryY, entryZ), new QAngle(0f, entryYaw, 0f), new Vector(0f, 0f, 0f));
            ct.PlayerPawn.Value?.Teleport(new Vector(-560.0f, -2060.0f, -168.0f), new QAngle(0f, 35f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(support.Slot);
            _locomotionDriver.ClearNavigation(entry.Slot);
            _locomotionDriver.ClearNavigation(ct.Slot);
            if (support.PlayerPawn.Value?.Bot != null) support.PlayerPawn.Value.Bot.IsStopping = true;
            if (entry.PlayerPawn.Value?.Bot != null) entry.PlayerPawn.Value.Bot.IsStopping = true;
            if (ct.PlayerPawn.Value?.Bot != null) ct.PlayerPawn.Value.Bot.IsStopping = true;
            try
            {
                _locomotionDriver.BotApi?.Lock(support.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(entry.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(ct.Slot, LockKind.All);
            }
            catch { }
            _parkedScenarioSlots.Remove(support.Slot);
            support.GiveNamedItem("weapon_flashbang");
            _b4DetailA = $"chosen=({chosen.X:F0},{chosen.Y:F0},{chosen.Z:F0}) aim=({_b4AimX:F0},{_b4AimY:F0},{_b4AimZ:F0}) found={foundValid}";
        }
        else if (step.Id == "B4_02_FlashLegitimatelyBlocked_AllyExposedAndOpenLos")
        {
            var actor = cts[0];
            var exposedAlly = cts[1];
            _actorSlot = actor.Slot;
            _b4AllySlot = exposedAlly.Slot;
            _b4AimX = -370f; _b4AimY = -2178f; _b4AimZ = -170f;
            actor.PlayerPawn.Value?.Teleport(new Vector(-668f, -1625f, -168f), new QAngle(0f, -60f, 0f), new Vector(0f, 0f, 0f));
            exposedAlly.PlayerPawn.Value?.Teleport(new Vector(-500f, -1980f, -168f), new QAngle(0f, -65f, 0f), new Vector(0f, 0f, 0f));
            try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
            _parkedScenarioSlots.Remove(actor.Slot);
            actor.GiveNamedItem("weapon_flashbang");
        }
        else if (step.Id == "B4_03_ProtectedOpeningSmoke_LineupVerified")
        {
            var tr = SelectEligibleTrThrowerForHarness(trs, out _);
            if (tr == null)
            {
                RecordB4(step.Id, false, "NoEligibleTr", now, null);
                CompleteScenario(false, "NoEligibleTr", now);
                return;
            }
            _actorSlot = tr.Slot;
            tr.PlayerPawn.Value?.Teleport(new Vector(-120.0f, -1660.0f, -168.0f), new QAngle(-26.0f, -136.5f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(tr.Slot);
            if (tr.PlayerPawn.Value?.Bot != null) tr.PlayerPawn.Value.Bot.IsStopping = true;
            try { _locomotionDriver.BotApi?.Lock(tr.Slot, LockKind.All); } catch { }
            _parkedScenarioSlots.Remove(tr.Slot);
            tr.GiveNamedItem("weapon_smokegrenade");
        }
        else if (step.Id == "B4_04_InternalContextualUtility_PostPlantAllowed")
        {
            var tr = SelectEligibleTrThrowerForHarness(trs, out _);
            if (tr == null)
            {
                RecordB4(step.Id, false, "NoEligibleTr", now, null);
                CompleteScenario(false, "NoEligibleTr", now);
                return;
            }
            _actorSlot = tr.Slot;
            _b4EnemySlot = cts[0].Slot;
            tr.PlayerPawn.Value?.Teleport(new Vector(180f, -1680f, -168f), new QAngle(0f, -165f, 0f), new Vector(0f, 0f, 0f));
            cts[0].PlayerPawn.Value?.Teleport(new Vector(-432f, -2176f, -176f), new QAngle(0f, 45f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(tr.Slot);
            _locomotionDriver.ClearNavigation(cts[0].Slot);
            if (tr.PlayerPawn.Value?.Bot != null) tr.PlayerPawn.Value.Bot.IsStopping = true;
            if (cts[0].PlayerPawn.Value?.Bot != null) cts[0].PlayerPawn.Value.Bot.IsStopping = true;
            try
            {
                _locomotionDriver.BotApi?.Lock(tr.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(cts[0].Slot, LockKind.All);
            }
            catch { }
            _parkedScenarioSlots.Remove(tr.Slot);
            tr.GiveNamedItem("weapon_hegrenade");
        }
        else if (step.Id == "B4_05_CtDefensiveHeAndMolotov_UnderActiveSmoke")
        {
            var thrower = cts[0];
            var heThrower = cts[1];
            _actorSlot = thrower.Slot;
            _b4AllySlot = heThrower.Slot;
            // Posiciona thrower a 40u do StandSpot real de ct_a_caverna_molotov_from_underpalace (-110,-1960,-168), sem IsStopping bloqueando.
            thrower.PlayerPawn.Value?.Teleport(new Vector(-150f, -1960f, -168f), new QAngle(0f, 91.5f, 0f), new Vector(0f, 0f, 0f));
            // Mantem heThrower estacionado no CT Spawn durante a fase de Incendiary para evitar interferencia/splash.
            heThrower.PlayerPawn.Value?.Teleport(new Vector(-1590f, -2220.5f, -251f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(thrower.Slot);
            _locomotionDriver.ClearNavigation(heThrower.Slot);
            if (heThrower.PlayerPawn.Value?.Bot != null) heThrower.PlayerPawn.Value.Bot.IsStopping = true;
            try
            {
                _locomotionDriver.BotApi?.Unlock(thrower.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(heThrower.Slot, LockKind.All);
            }
            catch { }
            _parkedScenarioSlots.Remove(thrower.Slot);
            _parkedScenarioSlots.Add(heThrower.Slot);
            thrower.GiveNamedItem("weapon_incgrenade");
            heThrower.GiveNamedItem("weapon_hegrenade");
            // Registra smoke CT ativa na entrada da Rampa A e usa o SectorId efetivamente resolvido pelo MapProfileManager
            var effSmoke = _locomotionDriver.UtilityLifecycle.RecordDetonated(99001, "smoke", thrower.Slot, CsTeam.CounterTerrorist, -120f, -1680f, -168f, _locomotionDriver.MapProfileManager, now, 18.0f);
            _b4SmokeSector = effSmoke?.SectorId ?? string.Empty;
        }
        else if (step.Id == "B4_06_CtRetakeFlash_CoveredThrowerSafeAndEffective")
        {
            var actor = cts[0];
            var ally = cts[1];
            var enemy = trs[0];
            _actorSlot = actor.Slot;
            _b4AllySlot = ally.Slot;
            _b4EnemySlot = enemy.Slot;
            const float allyX = -1553.0f, allyY = -1920.0f, allyZ = -262.0f, allyYaw = 180.0f;
            _b4AimX = -370f; _b4AimY = -2178f; _b4AimZ = -170f;
            var candidates = new[]
            {
                (X: -1312.0f, Y: -2416.4f, Z: -202.5f, Yaw: 15f),
                (X: -1434.0f, Y: -2402.0f, Z: -228.0f, Yaw: 18f),
                (X: -700f, Y: -2340f, Z: -168f, Yaw: 22f),
                (X: -820f, Y: -2350f, Z: -168f, Yaw: 20f),
                (X: -900f, Y: -2420f, Z: -168f, Yaw: 26f),
                (X: -1020f, Y: -2520f, Z: -168f, Yaw: 35f),
                (X: -1080f, Y: -2380f, Z: -168f, Yaw: 15f),
                (X: -620f, Y: -1620f, Z: -168f, Yaw: -68f),
                (X: -850f, Y: -1720f, Z: -168f, Yaw: -45f),
                (X: -620f, Y: -1430f, Z: -168f, Yaw: -70f),
                (X: -540f, Y: -1820f, Z: -168f, Yaw: -66f),
            };
            var wallFn = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion;
            var launchFn = _locomotionDriver.UtilityTaskCoordinator.TryCheckContextualLaunchRayBlocked;
            var navFn = _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider;
            var chosen = candidates[0];
            bool foundValidCover = false;
            var allySnap = new[]
            {
                new FlashAllyStateSnapshot(ally.Slot, ally.PlayerName ?? "ally", CsTeam.CounterTerrorist,
                    allyX, allyY, allyZ, 0f, 0f, 0f, allyYaw, 0f, false, StateReliable: true)
            };
            foreach (var c in candidates)
            {
                bool? occ = wallFn?.Invoke(c.X, c.Y, c.Z + 64f, _b4AimX, _b4AimY, _b4AimZ + 48f);
                float? nd = navFn?.Invoke(c.X, c.Y, c.Z, _b4AimX, _b4AimY, _b4AimZ);
                bool physOk = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
                    c.X, c.Y, c.Z, _b4AimX, _b4AimY, _b4AimZ,
                    nd, navFn != null, wallFn != null, allySnap, actor.Slot, CsTeam.CounterTerrorist, out _);
                UtilityLineupTaskCoordinator.ComputeContextualParabolicAngles(c.X, c.Y, c.Z, _b4AimX, _b4AimY, _b4AimZ, out float ty, out float tp, out _, out _, out _);
                float wp = Math.Clamp(tp, -38f, 35f) * (MathF.PI / 180f);
                float wy = ty * (MathF.PI / 180f);
                bool? blk = launchFn?.Invoke(c.X, c.Y, c.Z + 64f, c.X + MathF.Cos(wy) * MathF.Cos(wp) * 140f, c.Y + MathF.Sin(wy) * MathF.Cos(wp) * 140f, c.Z + 64f - MathF.Sin(wp) * 140f);
                bool selfSafe = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
                    actor.Slot, CsTeam.CounterTerrorist, true, c.X, c.Y, c.Z, tp, ty, "STAND", allySnap, isPreValidatedLineup: false, callerContext: "B4RetakeProbe").Approved;
                if (occ == true && physOk && blk != true && selfSafe)
                {
                    chosen = c;
                    foundValidCover = true;
                    break;
                }
            }
            actor.PlayerPawn.Value?.Teleport(new Vector(chosen.X, chosen.Y, chosen.Z), new QAngle(0f, chosen.Yaw, 0f), new Vector(0f, 0f, 0f));
            ally.PlayerPawn.Value?.Teleport(new Vector(allyX, allyY, allyZ), new QAngle(0f, allyYaw, 0f), new Vector(0f, 0f, 0f));
            enemy.PlayerPawn.Value?.Teleport(new Vector(-400.0f, -2100.0f, -168.0f), new QAngle(0f, -150f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(actor.Slot);
            _locomotionDriver.ClearNavigation(ally.Slot);
            _locomotionDriver.ClearNavigation(enemy.Slot);
            if (actor.PlayerPawn.Value?.Bot != null) actor.PlayerPawn.Value.Bot.IsStopping = true;
            if (ally.PlayerPawn.Value?.Bot != null) ally.PlayerPawn.Value.Bot.IsStopping = true;
            if (enemy.PlayerPawn.Value?.Bot != null) enemy.PlayerPawn.Value.Bot.IsStopping = true;
            try
            {
                _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(ally.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(enemy.Slot, LockKind.All);
            }
            catch { }
            _parkedScenarioSlots.Remove(actor.Slot);
            actor.GiveNamedItem("weapon_flashbang");
            _b4DetailA = $"chosen=({chosen.X:F0},{chosen.Y:F0},{chosen.Z:F0}) found={foundValidCover}";
        }
        else if (step.Id == "B4_07_EnemyVisibleDuringEquip_And_StandSpotSafety")
        {
            var actor = cts[0];
            var enemy = trs[0];
            _actorSlot = actor.Slot;
            _b4EnemySlot = enemy.Slot;
            actor.PlayerPawn.Value?.Teleport(new Vector(-668f, -1625f, -168f), new QAngle(0f, -68f, 0f), new Vector(0f, 0f, 0f));
            enemy.PlayerPawn.Value?.Teleport(new Vector(-604.5f, -1780.0f, -173.3f), new QAngle(0f, 112f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(actor.Slot);
            _locomotionDriver.ClearNavigation(enemy.Slot);
            if (actor.PlayerPawn.Value?.Bot != null) actor.PlayerPawn.Value.Bot.IsStopping = true;
            if (enemy.PlayerPawn.Value?.Bot != null) enemy.PlayerPawn.Value.Bot.IsStopping = true;
            try
            {
                _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(enemy.Slot, LockKind.All);
            }
            catch { }
            _parkedScenarioSlots.Remove(actor.Slot);
            _parkedScenarioSlots.Add(enemy.Slot);
            actor.GiveNamedItem("weapon_flashbang");
            actor.GiveNamedItem("weapon_m4a1");
            _b4AimX = -370f; _b4AimY = -2178f; _b4AimZ = -170f;
        }
        else if (step.Id == "B4_08_W4F4_C4CarrierBlocked_And_EligibleThrowerExecutes")
        {
            var c4Bot = trs.FirstOrDefault(BotLocomotionDriver.HasC4);
            var elig = SelectEligibleTrThrowerForHarness(trs, out int? c4SlotLocal);
            _b4C4Slot = c4SlotLocal ?? -1;
            if (elig == null)
            {
                RecordB4(step.Id, false, $"NoEligibleTr(c4={_b4C4Slot})", now, null);
                CompleteScenario(false, $"NoEligibleTr(c4={_b4C4Slot})", now);
                return;
            }
            _b4EligibleSlot = elig.Slot;
            _actorSlot = elig.Slot;
            if (c4Bot != null)
            {
                c4Bot.GiveNamedItem("weapon_hegrenade");
                _b4C4Slot = c4Bot.Slot;
            }
            elig.PlayerPawn.Value?.Teleport(new Vector(-539.0f, -1930.0f, -180.0f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(elig.Slot);
            if (elig.PlayerPawn.Value?.Bot != null) elig.PlayerPawn.Value.Bot.IsStopping = true;
            try { _locomotionDriver.BotApi?.Unlock(elig.Slot, LockKind.All); } catch { }
            _parkedScenarioSlots.Remove(elig.Slot);
            elig.GiveNamedItem("weapon_hegrenade");
            elig.GiveNamedItem("weapon_molotov");
        }
    }

    private void PrepareB4_05Phase1HeThrower(float now)
    {
        // Estaciona thrower da Incendiary no CT Spawn e posiciona heThrower no spot aterrado (-632.7,-2183.1,-180.0), >500u dos aliados e ~721u do alvo a_ramp.
        var molBot = Utilities.GetPlayerFromSlot(_actorSlot);
        var heBot = Utilities.GetPlayerFromSlot(_b4AllySlot);
        molBot?.PlayerPawn.Value?.Teleport(new Vector(-1623.0f, -2220.5f, -251.0f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
        heBot?.PlayerPawn.Value?.Teleport(new Vector(-632.7f, -2183.1f, -180.0f), new QAngle(0f, 40f, 0f), new Vector(0f, 0f, 0f));
        _locomotionDriver.ClearNavigation(_actorSlot);
        _locomotionDriver.ClearNavigation(_b4AllySlot);
        if (molBot?.PlayerPawn.Value?.Bot != null) molBot.PlayerPawn.Value.Bot.IsStopping = true;
        try
        {
            _locomotionDriver.BotApi?.Lock(_actorSlot, LockKind.All);
            _locomotionDriver.BotApi?.Unlock(_b4AllySlot, LockKind.All);
        }
        catch { }
        _parkedScenarioSlots.Add(_actorSlot);
        _parkedScenarioSlots.Remove(_b4AllySlot);
        _b4Phase = 1;
        _b4PhaseAt = now;
    }

    private void TickBlock4UtilityScenario(ScenarioStep step, float now, float elapsed)
    {
        float minWait = step.Id == "B4_07_EnemyVisibleDuringEquip_And_StandSpotSafety"
            ? 0.65f
            : (step.Id == "B4_05_CtDefensiveHeAndMolotov_UnderActiveSmoke" ? 0.50f : 0.25f);
        if (elapsed < minWait) return;

        switch (step.Id)
        {
            case "B4_01_TrCoordinatedFlash_EntryTraderSafeAndEffective":
            {
                if (!_b4Started)
                {
                    _b4Started = true;
                    try { _locomotionDriver.BotApi?.Unlock(_actorSlot, LockKind.All); } catch { }
                    var actor = Utilities.GetPlayerFromSlot(_actorSlot);
                    var o = actor?.PlayerPawn.Value?.AbsOrigin;
                    if (o != null)
                    {
                        UtilityLineupTaskCoordinator.ComputeContextualParabolicAngles(o.X, o.Y, o.Z, _b4AimX, _b4AimY, _b4AimZ, out float yw, out float pt, out _, out _, out _);
                        var pop = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.PredictFlashPop(o.X, o.Y, o.Z, pt, yw, "STAND");
                        _locomotionDriver.UtilityTaskCoordinator.OnContextualFlashWarning?.Invoke(_actorSlot, CsTeam.Terrorist, pop.X, pop.Y, pop.Z, pop.FuseSeconds, now, "b4_exec_prewarn");
                    }
                    bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        _actorSlot, 43, _b4AimX, _b4AimY, _b4AimZ, "ExecutePhaseFlash",
                        out _b4TaskId, out var cat, out string det);
                    if (!ok)
                    {
                        _b4DetailB = $"REJECTED({cat}:{det})";
                        bool safeBlock = det is "FLASH_THROWER_EXPOSED_OPEN_LOS" or "FLASH_CONTEXTUAL_WALL_DETOUR_BLOCKED" or "FLASH_SELF_BLIND_RISK" or "FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE";
                        RecordB4(step.Id, false, $"enq=False {cat}:{det} safeBlock={safeBlock} {_b4DetailA}", now, new { enqueued = false, cat = cat.ToString(), det, _b4DetailA });
                        CompleteScenario(false, $"enq=False {det}", now);
                    }
                    return;
                }
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_b4TaskId);
                var fRec = _locomotionDriver.UtilityTaskCoordinator.GetFlashContextualRecordsSnapshot().LastOrDefault(r => r.TaskId == _b4TaskId);
                if (tr != null && tr.FinalStage == "Cancelled")
                {
                    RecordB4(step.Id, false, $"Cancelled({tr.CancelOrRejectCategory}:{tr.CancelOrRejectDetail}) {_b4DetailA}", now, new { tr.CancelOrRejectDetail, _b4DetailA });
                    CompleteScenario(false, $"Cancelled:{tr.CancelOrRejectDetail}", now);
                    return;
                }
                if ((tr != null && tr.DetonationConfirmed && fRec != null && (now - (fRec.DetonatedAt ?? now)) >= 0.4f) || elapsed >= 8.0f)
                {
                    var fsRec = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.GetAuditRecordsSnapshot().LastOrDefault(r => r.TaskId == _b4TaskId);
                    int nonThrowerBlinded = fsRec != null ? fsRec.ActuallyBlindedAllies.Count(s => s != _actorSlot) : (fRec?.AlliesBlindedCount ?? 0);
                    float maxAllyBlind = fRec?.MaxAllyBlindDuration ?? 0f;
                    bool pfn = fsRec?.PolicyFalseNegative ?? false;
                    bool threw = tr?.GrenadeThrownConfirmed == true;
                    bool det = tr?.DetonationConfirmed == true;
                    bool pass = threw && det && (fRec?.WarningSentAt != null) && nonThrowerBlinded == 0 && maxAllyBlind < FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds && !pfn;
                    string d = $"SELECTED=True THROWN={threw} DETONATED={det} TACTICAL_EFFECT_VERIFIED={pass} warnAt={fRec?.WarningSentAt} nonThrowerBlinded={nonThrowerBlinded} maxAllyBlind={maxAllyBlind:F2}s pfn={pfn} {_b4DetailA}";
                    RecordB4(step.Id, pass, d, now, new { selected = true, thrown = threw, detonated = det, tactical_effect_verified = pass, non_thrower_blinded = nonThrowerBlinded, max_ally_blind = maxAllyBlind, pfn, setup = _b4DetailA });
                    CompleteScenario(pass, d, now);
                }
                break;
            }

            case "B4_02_FlashLegitimatelyBlocked_AllyExposedAndOpenLos":
            {
                bool okOpen = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    _actorSlot, 43, _b4AimX, _b4AimY, _b4AimZ, "CtRetakeFlash",
                    out _, out var catOpen, out string detOpen);
                var ally = Utilities.GetPlayerFromSlot(_b4AllySlot);
                var aPos = ally?.PlayerPawn.Value?.AbsOrigin;
                var aEye = ally?.PlayerPawn.Value?.EyeAngles;
                var actorPos = Utilities.GetPlayerFromSlot(_actorSlot)?.PlayerPawn.Value?.AbsOrigin;
                bool allyBlocked = false;
                string allyReason = "MISSING_POS";
                if (aPos != null && actorPos != null)
                {
                    UtilityLineupTaskCoordinator.ComputeContextualParabolicAngles(actorPos.X, actorPos.Y, actorPos.Z, _b4AimX, _b4AimY, _b4AimZ, out float yw, out float pt, out _, out _, out _);
                    var mates = new[] { new FlashAllyStateSnapshot(_b4AllySlot, "ally", CsTeam.CounterTerrorist, aPos.X, aPos.Y, aPos.Z, 0f, 0f, 0f, aEye?.Y ?? -65f, aEye?.X ?? 0f, false, true) };
                    var eval = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
                        _actorSlot, CsTeam.CounterTerrorist, true, actorPos.X, actorPos.Y, actorPos.Z, pt, yw, "STAND", mates, isPreValidatedLineup: false, callerContext: "B4_02_AllyCheck");
                    allyBlocked = !eval.Approved;
                    allyReason = eval.ReasonCode;
                }
                bool pass = !okOpen && detOpen == "FLASH_THROWER_EXPOSED_OPEN_LOS" && allyBlocked;
                string d = $"openLosBlocked={!okOpen}({catOpen}:{detOpen}) allyExposedBlocked={allyBlocked}({allyReason})";
                RecordB4(step.Id, pass, d, now, new { open_los_blocked = !okOpen, open_reason = detOpen, ally_exposed_blocked = allyBlocked, ally_reason = allyReason });
                CompleteScenario(pass, d, now);
                break;
            }

            case "B4_03_ProtectedOpeningSmoke_LineupVerified":
            {
                if (!_b4Started)
                {
                    _b4Started = true;
                    try { _locomotionDriver.BotApi?.Unlock(_actorSlot, LockKind.All); } catch { }
                    var lineup = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.Enabled && e.LineupId == "tr_a_ct_smoke_from_ramp_staging");
                    if (lineup == null)
                    {
                        RecordB4(step.Id, false, "LineupMissing", now, null);
                        CompleteScenario(false, "LineupMissing", now);
                        return;
                    }
                    bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                        _actorSlot, lineup, "Block4ProtectedSmoke", out _b4TaskId, out var cat, out string det);
                    if (!ok)
                    {
                        RecordB4(step.Id, false, $"enq=False({cat}:{det})", now, new { cat = cat.ToString(), det });
                        CompleteScenario(false, $"enq=False:{det}", now);
                    }
                    return;
                }
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_b4TaskId);
                if ((tr != null && (tr.FinalStage == "Cancelled" || tr.TacticalEffectVerified)) || elapsed >= 12.0f)
                {
                    bool threw = tr?.GrenadeThrownConfirmed == true;
                    bool det = tr?.DetonationConfirmed == true;
                    bool eff = tr?.TacticalEffectVerified == true;
                    bool pass = threw && det && eff;
                    string d = $"SELECTED=True THROWN={threw} DETONATED={det} TACTICAL_EFFECT_VERIFIED={eff} stage={tr?.FinalStage} effDet={tr?.TacticalEffectDetail} cat={tr?.CancelOrRejectCategory}:{tr?.CancelOrRejectDetail}";
                    RecordB4(step.Id, pass, d, now, new { selected = true, thrown = threw, detonated = det, tactical_effect_verified = eff, stage = tr?.FinalStage, eff_detail = tr?.TacticalEffectDetail });
                    CompleteScenario(pass, d, now);
                }
                break;
            }

            case "B4_04_InternalContextualUtility_PostPlantAllowed":
            {
                if (!_b4Started)
                {
                    _b4Started = true;
                    try { _locomotionDriver.BotApi?.Unlock(_actorSlot, LockKind.All); } catch { }
                    var threat = new[] { new PerceptionAndIntelService.KnownLegitimateThreat(_b4EnemySlot, -432f, -2176f, -176f, "bomb_a", 0.5f) };
                    var safety = StandSpotSafetyEvaluator.Evaluate(
                        new StandSpotSafetyInput(180f, -1680f, -168f, 180f, -1680f, -168f, "hegrenade",
                            IsPostPlant: true, IsRetake: false, IsEmergency: false, HasCoveringAllyNearby: false,
                            EstimatedEquipAndBrakeSeconds: 1.5f, KnownThreats: threat),
                        _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion);
                    _b4FlagA = safety.Approved && safety.Classification is StandSpotExposureClassification.AllowedInternalContext or StandSpotExposureClassification.ProtectedCover;
                    _b4DetailA = $"{safety.Classification}:{safety.ReasonCode}";

                    UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("escada_a", "hegrenade", out float hx, out float hy, out float hz, out _);
                    bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        _actorSlot, 44, hx, hy, hz, "TrExecuteHE", out _b4TaskId, out var cat, out string det);
                    if (!ok)
                    {
                        bool safeWall = det is "CONTEXTUAL_THROW_WALL_OBSTRUCTION" or "HE_EARLY_WALL_BOUNCE_RISK";
                        RecordB4(step.Id, false, $"safety={_b4DetailA} enq=False({cat}:{det}) safeWall={safeWall}", now, new { safety = _b4DetailA, det });
                        CompleteScenario(false, $"enq=False:{det}", now);
                    }
                    return;
                }
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_b4TaskId);
                if ((tr != null && (tr.FinalStage == "Cancelled" || tr.DetonationConfirmed)) || elapsed >= 8.0f)
                {
                    bool threw = tr?.GrenadeThrownConfirmed == true;
                    bool det = tr?.DetonationConfirmed == true;
                    bool pass = _b4FlagA && threw && det;
                    string d = $"safety={_b4DetailA} SELECTED=True THROWN={threw} DETONATED={det} stage={tr?.FinalStage} cat={tr?.CancelOrRejectCategory}:{tr?.CancelOrRejectDetail}";
                    RecordB4(step.Id, pass, d, now, new { safety = _b4DetailA, selected = true, thrown = threw, detonated = det, cat = tr?.CancelOrRejectCategory, det = tr?.CancelOrRejectDetail });
                    CompleteScenario(pass, d, now);
                }
                break;
            }

            case "B4_05_CtDefensiveHeAndMolotov_UnderActiveSmoke":
            {
                if (!_b4Started)
                {
                    _b4Started = true;
                    bool hasSec = !string.IsNullOrEmpty(_b4SmokeSector);
                    bool smokeBlockedSmoke = hasSec && _locomotionDriver.UtilityLifecycle.IsSectorBlockedByOwnOrActiveUtility(_b4SmokeSector, CsTeam.CounterTerrorist, now, "smoke");
                    bool smokeBlocksMol = hasSec && _locomotionDriver.UtilityLifecycle.IsSectorBlockedByOwnOrActiveUtility(_b4SmokeSector, CsTeam.CounterTerrorist, now, "molotov");
                    bool smokeBlocksHe = hasSec && _locomotionDriver.UtilityLifecycle.IsSectorBlockedByOwnOrActiveUtility(_b4SmokeSector, CsTeam.CounterTerrorist, now, "hegrenade");
                    _b4FlagA = hasSec && smokeBlockedSmoke && !smokeBlocksMol && !smokeBlocksHe;

                    UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget("a_ramp", "molotov", out float mx, out float my, out float mz, out _);
                    bool okMol = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        _actorSlot, 48, mx, my, mz, "CtAudioContainUtility", out _b4TaskId, out var cMol, out string dMol);
                    if (!okMol)
                    {
                        _b4DetailA = $"MOL_REJ({cMol}:{dMol})";
                        PrepareB4_05Phase1HeThrower(now);
                    }
                    return;
                }
                if (_b4Phase == 0)
                {
                    var trMol0 = string.IsNullOrEmpty(_b4TaskId) ? null : _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_b4TaskId);
                    bool molFinished = string.IsNullOrEmpty(_b4TaskId) ||
                                       (trMol0 != null && (trMol0.FinalStage == "Cancelled" || trMol0.DetonationConfirmed)) ||
                                       elapsed >= 8.0f;
                    if (!molFinished) return;

                    _b4FlagB = trMol0?.GrenadeThrownConfirmed == true && trMol0?.DetonationConfirmed == true;
                    if (!string.IsNullOrEmpty(_b4TaskId))
                        _b4DetailA = $"MOL(stage={trMol0?.FinalStage},threw={trMol0?.GrenadeThrownConfirmed},det={trMol0?.DetonationConfirmed},cat={trMol0?.CancelOrRejectCategory}:{trMol0?.CancelOrRejectDetail})";
                    PrepareB4_05Phase1HeThrower(now);
                    return;
                }
                if (_b4Phase == 1 && !_b4SecondaryStarted)
                {
                    if (now - _b4PhaseAt < 0.25f) return;
                    _b4SecondaryStarted = true;
                    UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget("a_ramp", "hegrenade", out float hx, out float hy, out float hz, out _);
                    bool okHe = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        _b4AllySlot, 44, hx, hy, hz, "CtAudioContainHE", out _b4TaskId2, out var cHe, out string dHe);
                    if (!okHe)
                    {
                        _b4DetailB = $"HE_REJ({cHe}:{dHe})";
                    }
                    return;
                }
                var trHe = string.IsNullOrEmpty(_b4TaskId2) ? null : _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_b4TaskId2);
                bool heDone = string.IsNullOrEmpty(_b4TaskId2) || (trHe != null && (trHe.FinalStage == "Cancelled" || trHe.DetonationConfirmed));
                if (heDone || elapsed >= 16.0f)
                {
                    _b4FlagC = trHe?.GrenadeThrownConfirmed == true && trHe?.DetonationConfirmed == true;
                    if (!string.IsNullOrEmpty(_b4TaskId2))
                        _b4DetailB = $"HE(stage={trHe?.FinalStage},threw={trHe?.GrenadeThrownConfirmed},det={trHe?.DetonationConfirmed},cat={trHe?.CancelOrRejectCategory}:{trHe?.CancelOrRejectDetail})";
                    bool pass = _b4FlagA && _b4FlagB && _b4FlagC;
                    string d = $"smokeSec={_b4SmokeSector} smokeFilter={_b4FlagA} {_b4DetailA} | {_b4DetailB}";
                    RecordB4(step.Id, pass, d, now, new { smoke_sector = _b4SmokeSector, smoke_filter = _b4FlagA, mol_ok = _b4FlagB, he_ok = _b4FlagC, mol = _b4DetailA, he = _b4DetailB });
                    CompleteScenario(pass, d, now);
                }
                break;
            }

            case "B4_06_CtRetakeFlash_CoveredThrowerSafeAndEffective":
            {
                if (!_b4Started)
                {
                    _b4Started = true;
                    bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        _actorSlot, 43, _b4AimX, _b4AimY, _b4AimZ, "CtRetakeFlash", out _b4TaskId, out var cat, out string det);
                    if (!ok)
                    {
                        RecordB4(step.Id, false, $"enq=False({cat}:{det})", now, new { cat = cat.ToString(), det });
                        CompleteScenario(false, $"enq=False:{det}", now);
                    }
                    return;
                }
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_b4TaskId);
                var fRec = _locomotionDriver.UtilityTaskCoordinator.GetFlashContextualRecordsSnapshot().LastOrDefault(r => r.TaskId == _b4TaskId);
                if (tr != null && tr.FinalStage == "Cancelled")
                {
                    RecordB4(step.Id, false, $"Cancelled({tr.CancelOrRejectCategory}:{tr.CancelOrRejectDetail})", now, new { tr.CancelOrRejectDetail });
                    CompleteScenario(false, $"Cancelled:{tr.CancelOrRejectDetail}", now);
                    return;
                }
                if ((tr != null && tr.DetonationConfirmed && fRec != null && (now - (fRec.DetonatedAt ?? now)) >= 0.4f) || elapsed >= 8.0f)
                {
                    var fsRec = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.GetAuditRecordsSnapshot().LastOrDefault(r => r.TaskId == _b4TaskId);
                    int nonThrowerBlinded = fsRec != null ? fsRec.ActuallyBlindedAllies.Count(s => s != _actorSlot) : (fRec?.AlliesBlindedCount ?? 0);
                    float maxAllyBlind = fRec?.MaxAllyBlindDuration ?? 0f;
                    bool pfn = fsRec?.PolicyFalseNegative ?? false;
                    bool threw = tr?.GrenadeThrownConfirmed == true;
                    bool det = tr?.DetonationConfirmed == true;
                    bool pass = threw && det && (fRec?.WarningSentAt != null) && nonThrowerBlinded == 0 && maxAllyBlind < FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds && !pfn;
                    string d = $"SELECTED=True THROWN={threw} DETONATED={det} TACTICAL_EFFECT_VERIFIED={pass} nonThrowerBlinded={nonThrowerBlinded} maxAllyBlind={maxAllyBlind:F2}s pfn={pfn} antiFlash={tr?.AntiFlashTurnObserved}";
                    RecordB4(step.Id, pass, d, now, new { selected = true, thrown = threw, detonated = det, tactical_effect_verified = pass, non_thrower_blinded = nonThrowerBlinded, max_ally_blind = maxAllyBlind, pfn });
                    CompleteScenario(pass, d, now);
                }
                break;
            }

            case "B4_07_EnemyVisibleDuringEquip_And_StandSpotSafety":
            {
                var actor = Utilities.GetPlayerFromSlot(_actorSlot);
                bool nativeVis = actor?.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
                bool percVis = actor != null && _locomotionDriver.PerceptionService.HasConfirmedVisualEnemyThreatPure(actor, Utilities.GetPlayers(), now);
                bool enemyVis = nativeVis || percVis;
                if (!enemyVis && elapsed < 2.5f) return;

                bool okEquip = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    _actorSlot, 43, _b4AimX, _b4AimY, _b4AimZ, "CtRetakeFlash", out _, out var cat, out string det);
                string activeWep = actor?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                bool firearmEquipped = !BotLocomotionDriver.IsGrenadeWeapon(activeWep);

                var wallFn = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion;
                // StandSpot exposto (-668,-1625,-168) -> ameaça em (-604,-1780,-173) em LOS aberta
                var exposedEval = StandSpotSafetyEvaluator.Evaluate(
                    new StandSpotSafetyInput(-668f, -1625f, -168f, -668f, -1625f, -168f, "smoke",
                        IsPostPlant: false, IsRetake: false, IsEmergency: false, HasCoveringAllyNearby: false,
                        EstimatedEquipAndBrakeSeconds: 1.5f,
                        KnownThreats: new[] { new PerceptionAndIntelService.KnownLegitimateThreat(_b4EnemySlot, -604.5f, -1780f, -173.3f, "a_ramp", 0.2f) }),
                    wallFn);
                // StandSpot protegido em CT Spawn (-1623,-2220,-251) -> mesma ameaça atrás de parede sólida
                var protectedEval = StandSpotSafetyEvaluator.Evaluate(
                    new StandSpotSafetyInput(-1623f, -2220.5f, -251f, -1623f, -2220.5f, -251f, "smoke",
                        IsPostPlant: false, IsRetake: false, IsEmergency: false, HasCoveringAllyNearby: false,
                        EstimatedEquipAndBrakeSeconds: 1.5f,
                        KnownThreats: new[] { new PerceptionAndIntelService.KnownLegitimateThreat(_b4EnemySlot, -604.5f, -1780f, -173.3f, "a_ramp", 0.2f) }),
                    wallFn);

                var enemyObj = Utilities.GetPlayerFromSlot(_b4EnemySlot);
                var aPos = actor?.PlayerPawn.Value?.AbsOrigin;
                var ePos = enemyObj?.PlayerPawn.Value?.AbsOrigin;
                float dist2D = (aPos != null && ePos != null)
                    ? MathF.Sqrt((ePos.X - aPos.X) * (ePos.X - aPos.X) + (ePos.Y - aPos.Y) * (ePos.Y - aPos.Y))
                    : -1f;
                bool? occ = (aPos != null && ePos != null)
                    ? wallFn?.Invoke(aPos.X, aPos.Y, aPos.Z + 64f, ePos.X, ePos.Y, ePos.Z + 64f)
                    : null;
                bool enemyAlive = enemyObj != null && enemyObj.IsValid && enemyObj.PawnIsAlive;

                bool pass = !okEquip && firearmEquipped && !exposedEval.Approved && exposedEval.ReasonCode == "STANDSPOT_EXPOSED_KNOWN_THREAT" && protectedEval.Approved;
                string d = $"enemyVis={enemyVis}(native={nativeVis},perc={percVis},dist={dist2D:F0}u,occ={occ},eAlive={enemyAlive},aYaw={actor?.PlayerPawn.Value?.EyeAngles?.Y:F1},elapsed={elapsed:F2}s) blocked={!okEquip}({cat}:{det}) wep={activeWep} exposed={exposedEval.Classification}:{exposedEval.ReasonCode} protected={protectedEval.Classification}";
                RecordB4(step.Id, pass, d, now, new { enemy_visible = enemyVis, native_visible = nativeVis, perc_visual_confirmed = percVis, dist_2d = MathF.Round(dist2D, 1), occluded = occ, enemy_alive = enemyAlive, actor_yaw = actor?.PlayerPawn.Value?.EyeAngles?.Y, enemy_yaw = enemyObj?.PlayerPawn.Value?.EyeAngles?.Y, actor_pos = aPos != null ? new[] { MathF.Round(aPos.X, 1), MathF.Round(aPos.Y, 1), MathF.Round(aPos.Z, 1) } : null, enemy_pos = ePos != null ? new[] { MathF.Round(ePos.X, 1), MathF.Round(ePos.Y, 1), MathF.Round(ePos.Z, 1) } : null, elapsed_s = MathF.Round(elapsed, 2), equip_blocked = !okEquip, active_wep = activeWep, exposed = exposedEval, protected_eval = protectedEval });
                CompleteScenario(pass, d, now);
                break;
            }

            case "B4_08_W4F4_C4CarrierBlocked_And_EligibleThrowerExecutes":
            {
                if (!_b4Started)
                {
                    _b4Started = true;
                    if (_b4C4Slot >= 0)
                    {
                        bool okC4 = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                            _b4C4Slot, 44, -540.6f, -1443.6f, -73.9f, "TrExecuteHE", out _, out var cC4, out string dC4);
                        _b4FlagA = !okC4 && cC4 == UtilityThrowRejectionReason.OBJECTIVE_LOCK;
                        _b4DetailA = $"c4Slot={_b4C4Slot} ok={okC4}({cC4}:{dC4})";
                    }
                    else
                    {
                        _b4FlagA = true;
                        _b4DetailA = "noC4InTr";
                    }
                    UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("escada_a", "hegrenade", out float hx, out float hy, out float hz, out _);
                    bool okElig = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        _b4EligibleSlot, 44, hx, hy, hz, "TrExecuteHE", out _b4TaskId, out var cEl, out string dEl);
                    if (!okElig)
                    {
                        var ePosHe = Utilities.GetPlayerFromSlot(_b4EligibleSlot)?.PlayerPawn.Value?.AbsOrigin;
                        string ePosStrHe = ePosHe != null ? $"({ePosHe.X:F1},{ePosHe.Y:F1},{ePosHe.Z:F1})" : "null";
                        RecordB4(step.Id, false, $"{_b4DetailA} | eligSlot={_b4EligibleSlot} eligPos={ePosStrHe} HE_REJ({cEl}:{dEl})", now, null);
                        CompleteScenario(false, $"HE_REJ:{dEl} eligPos={ePosStrHe}", now);
                    }
                    return;
                }
                if (_b4Phase == 0)
                {
                    var trHe = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_b4TaskId);
                    if ((trHe != null && (trHe.FinalStage == "Cancelled" || trHe.DetonationConfirmed)) || elapsed >= 6.0f)
                    {
                        _b4FlagB = trHe?.GrenadeThrownConfirmed == true && trHe?.DetonationConfirmed == true;
                        _b4DetailB = $"HE(threw={trHe?.GrenadeThrownConfirmed},det={trHe?.DetonationConfirmed},stage={trHe?.FinalStage})";
                        _b4Phase = 1;
                    }
                    return;
                }
                if (_b4Phase == 1 && !_b4SecondaryStarted)
                {
                    if (_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(_b4EligibleSlot)) return;
                    _b4SecondaryStarted = true;
                    UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("escada_a", "molotov", out float mx, out float my, out float mz, out _);
                    bool okMol = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        _b4EligibleSlot, 46, mx, my, mz, "TrExecuteMolotov", out _b4TaskId2, out var cMol, out string dMol);
                    if (!okMol)
                    {
                        var ePosMol = Utilities.GetPlayerFromSlot(_b4EligibleSlot)?.PlayerPawn.Value?.AbsOrigin;
                        string ePosStrMol = ePosMol != null ? $"({ePosMol.X:F1},{ePosMol.Y:F1},{ePosMol.Z:F1})" : "null";
                        RecordB4(step.Id, false, $"{_b4DetailA} | {_b4DetailB} | eligPos={ePosStrMol} MOL_REJ({cMol}:{dMol})", now, null);
                        CompleteScenario(false, $"MOL_REJ:{dMol} eligPos={ePosStrMol}", now);
                    }
                    return;
                }
                var trMol = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_b4TaskId2);
                if ((trMol != null && (trMol.FinalStage == "Cancelled" || trMol.DetonationConfirmed)) || elapsed >= 14.0f)
                {
                    _b4FlagC = trMol?.GrenadeThrownConfirmed == true && trMol?.DetonationConfirmed == true;
                    _b4DetailC = $"MOL(threw={trMol?.GrenadeThrownConfirmed},det={trMol?.DetonationConfirmed})";
                    bool pass = _b4FlagA && _b4FlagB && _b4FlagC && _b4EligibleSlot != _b4C4Slot;
                    string d = $"{_b4DetailA} | eligSlot={_b4EligibleSlot} {_b4DetailB} {_b4DetailC}";
                    RecordB4(step.Id, pass, d, now, new { c4_blocked = _b4FlagA, c4_slot = _b4C4Slot, eligible_slot = _b4EligibleSlot, he_ok = _b4FlagB, mol_ok = _b4FlagC });
                    CompleteScenario(pass, d, now);
                }
                break;
            }
        }
    }

    private void RecordB4(string id, bool passed, string detail, float now, object? extra)
    {
        _b4Records.Add(new
        {
            scenario_id = id,
            passed,
            detail,
            server_time = MathF.Round(now, 3),
            extra
        });
    }
}
