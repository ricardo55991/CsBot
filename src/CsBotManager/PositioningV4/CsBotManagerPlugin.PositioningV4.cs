using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;

namespace CsBotManager;

public partial class CsBotManagerPlugin
{
    private PositioningV4AtomicExecutionCoordinator? _positioningV4Coordinator;
    private readonly HashSet<int> _v4HurtSlotsThisRound = new();
    private readonly Dictionary<int, int> _v4LastWeaponCmdTickBySlot = new();

    private void InitPositioningV4FullRouteCoordinator()
    {
        var flags = PositioningV4FeatureFlags.FromEnvironmentOrDefault();
        string logDir = Path.Combine(ModuleDirectory, "logs");
        _positioningV4Coordinator = new PositioningV4AtomicExecutionCoordinator(flags, logDir);
    }

    private void TryStartPositioningV4FullRouteOnFreezeEnd(List<CCSPlayerController> trBots)
    {
        if (_positioningV4Coordinator == null || !_positioningV4Coordinator.Flags.IsFullRouteTrTwoBotActive)
            return;

        _v4HurtSlotsThisRound.Clear();
        _v4LastWeaponCmdTickBySlot.Clear();
        var nav = NavMeshGraph.Default;
        if (nav == null || _mapProfileManager == null) return;

        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        int tick = Server.TickCount;

        // Determinar bombsite planejado (alternancia / plano TR atual)
        var trPlan = _currentTrPlan ?? _currentPlan;
        string plannedSite = trPlan != null && BombsiteParser.ResolveBombCarrierTargetSite(trPlan) == BombsiteTarget.B ? "B" : "A";

        var freezeBots = new List<FreezeBotInput>();
        foreach (var b in trBots)
        {
            if (b == null || !b.IsValid || !b.PawnIsAlive) continue;
            var pos = b.PlayerPawn.Value?.AbsOrigin;
            if (pos == null) continue;
            bool hasC4 = BotLocomotionDriver.HasC4(b);
            var roleEnum = _roleManager.GetBotRole(b);
            string roleStr = hasC4 ? "BOMB_CARRIER"
                : roleEnum == BotRole.EntryFragger ? "ENTRY"
                : roleEnum == BotRole.Anchor ? "LURK"
                : "SUPPORT";

            freezeBots.Add(new FreezeBotInput(
                b.Slot, roleStr, hasC4, IsAlive: true, PlantIntent: false,
                C4AndObjectiveOk: !_isBombPlanted, pos.X, pos.Y, pos.Z));
        }

        // Carregar os 11 spots autoritativos TR do MapProfile (sem alterar MapProfile nem AuthoritativeCanaryMask)
        var authSpots = new List<TeamSpotInput>();
        var profile = _mapProfileManager.CurrentProfile;
        if (profile?.Spots != null)
        {
            foreach (var sp in profile.Spots)
            {
                if (!PositioningSpotSemanticContract.TryGetIndex(sp.Id, out int sIdx)) continue;
                if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, sp.Id)) continue;
                var canon = CanonicalSectorNormalizer.NormalizeSpotSector(sp.Id, sp.Sector ?? string.Empty);
                bool supOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(sp.Id, TrOffensiveRole.SUPPORT, out bool sc) && sc;
                bool lrkOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(sp.Id, TrOffensiveRole.LURK, out bool lc) && lc;
                authSpots.Add(new TeamSpotInput(sp.Id, canon, supOk, lrkOk, sp.X, sp.Y, sp.Z));
            }
        }

        string snapHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"r{roundId}|{plannedSite}|{tick}|{freezeBots.Count}"))).ToLowerInvariant();
        var plan = _positioningV4Coordinator.Planner.BuildFreezeTimePlan(
            nav, roundId, plannedSite, snapHash, freezeBots, authSpots,
            _positioningV4Coordinator.Flags.IsFullRouteTrTwoBotActive);

        if (plan == null)
        {
            _positioningV4Coordinator.Telemetry?.RecordEvent("V4_PLAN_SKIPPED", roundId, tick, new
            {
                planned_site = plannedSite,
                tr_bots_count = freezeBots.Count,
                eligible_roles_count = freezeBots.Count(b => b.IsAlive && !b.IsCarrier && (b.Role == "SUPPORT" || b.Role == "LURK")),
                auth_spots_count = authSpots.Count,
                is_bomb_planted = _isBombPlanted,
            });
            return;
        }

        if (_positioningV4Coordinator.TryCommitFreezePlan(plan, tick))
        {
            _positioningV4Coordinator.TryActivateOnFreezeEnd(tick, bothAlive: true, c4AndObjectiveValid: !_isBombPlanted);
            // 2B.12-R7 + 2B.12-R8: Limpa _botStates/Arbitrator residuais do freeze-time e zera IsStopping;
            // NAO escreve SafeTime = 0.0f (ownership de SafeTime = 25.0f preservado sob NativeSuppressionLease!).
            foreach (int s in new[] { plan.SlotA, plan.SlotB })
            {
                _locomotionDriver.ClearNavigation(s);
                var pb = Utilities.GetPlayerFromSlot(s)?.PlayerPawn.Value?.Bot;
                if (pb != null)
                {
                    pb.IsStopping = false;
                }
            }
        }
    }

    private void UpdatePositioningV4FullRouteTick()
    {
        if (_positioningV4Coordinator == null || !_positioningV4Coordinator.IsActive)
            return;

        var plan = _positioningV4Coordinator.ActivePlan;
        if (plan == null) return;

        int tick = Server.TickCount;
        int roundId = plan.RoundId;
        var slots = new[] { plan.SlotA, plan.SlotB };

        var allAliveTr = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.Terrorist && p.PlayerPawn.Value?.AbsOrigin != null)
            .ToList();

        foreach (int slot in slots)
        {
            if (!_positioningV4Coordinator.IsActive) break;

            var bot = Utilities.GetPlayerFromSlot(slot);
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive)
            {
                _positioningV4Coordinator.CancelAndRestoreUtilityAi("BOT_DEATH_OR_INVALID", tick);
                RestoreV4PairToUtilityAi(plan.SlotA, plan.SlotB, roundId, tick, "BOT_DEATH_OR_INVALID");
                break;
            }

            var pawn = bot.PlayerPawn.Value;
            var pos = pawn?.AbsOrigin;
            var vel = pawn?.AbsVelocity;
            if (pawn == null || pos == null)
            {
                _positioningV4Coordinator.CancelAndRestoreUtilityAi("PAWN_MISSING", tick);
                RestoreV4PairToUtilityAi(plan.SlotA, plan.SlotB, roundId, tick, "PAWN_MISSING");
                break;
            }

            double speed2D = vel != null ? Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0.0;
            var activeWp = pawn.WeaponServices?.ActiveWeapon.Value;
            string weaponName = activeWp?.DesignerName ?? string.Empty;
            uint weaponHandle = activeWp != null && activeWp.IsValid ? activeWp.Index : 0u;
            int nextPrimaryAtkTick = activeWp != null && activeWp.IsValid ? activeWp.NextPrimaryAttackTick : (tick + 64);
            bool deployReady = activeWp != null && activeWp.IsValid && nextPrimaryAtkTick <= tick;
            bool ammoValid = activeWp == null || !activeWp.IsValid || activeWp.Clip1 > 0 || activeWp.ReserveAmmo[0] > 0 || CombatAdapter.IsSecondaryWeapon(weaponName);
            bool enemyVisible = pawn.Bot?.IsEnemyVisible ?? false;
            bool tookDamage = _v4HurtSlotsThisRound.Contains(slot);

            var nav = NavMeshGraph.Default;
            int curNavAreaId = -1;
            if (nav != null)
            {
                var proj = nav.ProjectPoint(pos.X, pos.Y, pos.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (proj.IsValid) curNavAreaId = proj.AreaId;
            }

            // Distancia e velocidade do aliado mais proximo para detector causal de BodyBlock
            double nearestDist = 9999.0, nearestSpd = 250.0;
            foreach (var tm in allAliveTr)
            {
                if (tm.Slot == slot) continue;
                var tp = tm.PlayerPawn.Value!.AbsOrigin!;
                double d = Math.Sqrt((pos.X - tp.X) * (pos.X - tp.X) + (pos.Y - tp.Y) * (pos.Y - tp.Y) + (pos.Z - tp.Z) * (pos.Z - tp.Z));
                if (d < nearestDist)
                {
                    nearestDist = d;
                    var tv = tm.PlayerPawn.Value?.AbsVelocity;
                    nearestSpd = tv != null ? Math.Sqrt(tv.X * tv.X + tv.Y * tv.Y) : 0.0;
                }
            }

            var cmd = _positioningV4Coordinator.EvaluateBotTick(
                botSlot: slot, tick: tick,
                x: pos.X, y: pos.Y, z: pos.Z, speed2D: speed2D,
                activeWeapon: weaponName, weaponDeployReady: deployReady,
                isAlive: true, enemyVisible: enemyVisible, hasContact: enemyVisible,
                tookDamage: tookDamage, criticalSound: false,
                c4Valid: !_isBombPlanted, objectiveValid: !_isBombPlanted, plantIntent: false,
                nearestTeammateDistU: nearestDist, nearestTeammateSpeedUps: nearestSpd,
                occupancyCleanAtHandoff: true,
                nav: nav,
                currentNavAreaId: curNavAreaId,
                activeWeaponHandle: weaponHandle,
                nextPrimaryAttackTick: nextPrimaryAtkTick,
                ammoOrSecondaryValid: ammoValid,
                velX: vel?.X ?? 0f, velY: vel?.Y ?? 0f, velZ: vel?.Z ?? 0f,
                currentSafeTime: pawn.Bot?.SafeTime ?? 0f);

            if (!cmd.V4Controlling)
            {
                RestoreV4PairToUtilityAi(plan.SlotA, plan.SlotB, roundId, tick, cmd.Reason);
                break;
            }

            // Aplicar politica de arma explicita V4 (comando unico via BotApi.SwitchBotWeapon + fallback slot1/2 se faca)
            int lastWpTick = _v4LastWeaponCmdTickBySlot.GetValueOrDefault(slot, -999);
            if (cmd.RequirePrimarySwitch)
            {
                _v4LastWeaponCmdTickBySlot[slot] = tick;
                _locomotionDriver.ForceEquipBestFirearm(bot);
                if (PositioningV4WeaponPolicyController.IsKnife(weaponName))
                {
                    bool hasPrimary = pawn.WeaponServices?.MyWeapons != null && pawn.WeaponServices.MyWeapons
                        .Any(h => h.Value != null && h.Value.IsValid && CombatAdapter.IsPrimaryWeapon(h.Value.DesignerName ?? string.Empty));
                    bot.ExecuteClientCommand(hasPrimary ? "slot1" : "slot2");
                }
            }
            else if (cmd.AllowKnife && !PositioningV4WeaponPolicyController.IsKnife(weaponName))
            {
                // Regra 7 (2B.12-R3): um unico mecanismo de troca de faca (sem combinar SwitchBotWeapon(9001) + slot3!)
                if (tick - lastWpTick >= 24)
                {
                    _v4LastWeaponCmdTickBySlot[slot] = tick;
                    if (_locomotionDriver.BotApi != null)
                        _locomotionDriver.BotApi.SwitchBotWeapon(bot.Slot, 9001);
                    else
                        bot.ExecuteClientCommand("slot3");
                }
            }

            // Aplicar movimento fisico real via engine (ou hold seguro direto sem re-poluir _botStates)
            // 2B.12-R8 + Reparo 1/1: Em OPENING_TRANSIT preserva bot.SafeTime = 25.0f (sob NativeSuppressionLease);
            // em fases de risco/choke (>= STAGING_APPROACH) garante IsSafe()==false para impedir CCSBot::EquipKnife nativo!
            bool inRiskOrChokePhase = cmd.Phase >= PositioningV4ExecutionPhase.STAGING_APPROACH;
            if (cmd.HoldStop)
            {
                if (pawn.Bot != null)
                {
                    pawn.Bot.IsStopping = true;
                    if (inRiskOrChokePhase) pawn.Bot.SafeTime = 0.0f;
                }
                pawn.Teleport(null, null, new Vector(0f, 0f, pawn.AbsVelocity?.Z ?? 0f));
            }
            else if (pawn.Bot != null)
            {
                pawn.Bot.IsStopping = false;
                NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                    bot, pawn.Bot, bot.Slot, tick,
                    cmd.TargetX, cmd.TargetY, cmd.TargetZ,
                    forceRepath: cmd.RequestStepUpJump,
                    isolateExternalBotState: true,
                    applyStepUpJumpImpulse: cmd.RequestStepUpJump,
                    useInternalNavSteerFallback: !cmd.DisableInternalNavSteerFallback);
                if (inRiskOrChokePhase) pawn.Bot.SafeTime = 0.0f;
            }
        }
    }

    private void RestoreV4PairToUtilityAi(int slotA, int slotB, int roundId, int tick, string reason)
    {
        foreach (int s in new[] { slotA, slotB })
        {
            _locomotionDriver.ClearNavigation(s);
            var b = Utilities.GetPlayerFromSlot(s);
            var pb = b?.PlayerPawn.Value?.Bot;
            if (pb != null)
            {
                pb.IsStopping = false;
            }
            RestoreCanaryBotToUtilityAi(b, roundId, tick, $"V4_{reason}");
        }
    }
}
