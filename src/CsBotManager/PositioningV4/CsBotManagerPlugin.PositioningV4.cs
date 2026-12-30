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
    private readonly PositioningV4AuthorityAuditLogger _v4AuthorityAudit = new();
    private readonly HashSet<int> _v4HurtSlotsThisRound = new();
    private readonly Dictionary<int, (int Tick, float Time, int DmgHp)> _v4RecentDamageBySlot = new();
    private readonly Dictionary<int, int> _v4LastWeaponCmdTickBySlot = new();
    private readonly HashSet<int> _v4SeenEnemySlotsBuffer = new();
    private readonly int[] _v4PairSlotsBuffer = new int[2];
    private float? _v4CachedPairNavDist;
    private int _v4CachedPairNavTick = -999;
    private float _v4CachedPairAx, _v4CachedPairAy, _v4CachedPairBx, _v4CachedPairBy;
    private readonly Dictionary<(int Slot, int Kind, int BucketX, int BucketY, int HeardDeciSec), (bool WallOcc, float? NavDist, bool Actionable)> _v4AudioOccCache = new();
    private int _v4AudioOccCacheRoundId = -1;

    private void ResetV4PerTickCaches(int roundId = -1)
    {
        _v4CachedPairNavDist = null;
        _v4CachedPairNavTick = -999;
        _v4AudioOccCache.Clear();
        _v4AudioOccCacheRoundId = roundId;
    }

    private void InitPositioningV4FullRouteCoordinator(string? sessionId = null)
    {
        _v4RecentDamageBySlot.Clear();
        var flags = PositioningV4FeatureFlags.FromEnvironmentOrDefault();
        string logDir = Path.Combine(ModuleDirectory, "logs");
        string effSessionId = sessionId ?? _v4AuthorityAudit.MatchId;
        try { _positioningV4Coordinator?.Telemetry?.Dispose(); } catch { }
        _positioningV4Coordinator = new PositioningV4AtomicExecutionCoordinator(flags, logDir, sessionId: effSessionId)
        {
            TryTraceSolidWall = (ax, ay, az, bx, by, bz) => TryTraceSolidWallBetween(ax, ay, az, bx, by, bz),
            TryTraceNavigationHull = (ax, ay, az, bx, by, bz) => TryTraceNavigationHullBetween(ax, ay, az, bx, by, bz)
        };
        _locomotionDriver.V4AuthorityAuditLogger = _v4AuthorityAudit;
        if (_positioningV4CtCoordinator != null)
        {
            _v4AuthorityAudit.RecordInitialFlags(flags, _positioningV4CtCoordinator.Flags);
        }
    }

    private void RotatePositioningV4LoggersForNewSession(string reason)
    {
        string newSessionId = $"match_{DateTime.UtcNow:yyyyMMdd_HHmmss}_{Guid.NewGuid().ToString("N")[..6]}";
        _v4AuthorityAudit.MatchId = newSessionId;
        RotateLegacyJsonlWritersForNewSession(newSessionId);
        int tick = 0;
        try { tick = Server.TickCount; } catch { }
        try { _positioningV4Coordinator?.OnRoundEndOrUnload(tick, reason); } catch { }
        try { _positioningV4CtCoordinator?.OnRoundEndOrUnload(tick, reason); } catch { }
        InitPositioningV4FullRouteCoordinator(newSessionId);
        InitPositioningV4CtFullTeamCoordinator(newSessionId);
    }

    internal void CancelActivePositioningV4ForControlledScenario(string reason)
    {
        int tick = Server.TickCount;
        try { _positioningV4Coordinator?.CancelAndRestoreUtilityAi(reason, tick); } catch { }
        try { _positioningV4CtCoordinator?.CancelAndRestoreUtilityAi(reason, tick); } catch { }
    }

    internal void ExportControlledLatencyAuditJson(string outputDir)
    {
        try { _latencyProfiler.ExportAuditJson(outputDir); } catch { }
    }

    internal bool TryStartControlledTrV4Scenario(
        CCSPlayerController botA,
        CCSPlayerController botB,
        string plannedSite,
        string spotIdA,
        string spotIdB,
        out string planId,
        out int[] navAreasA,
        out string error)
    {
        planId = string.Empty;
        navAreasA = Array.Empty<int>();
        error = string.Empty;
        if (_positioningV4Coordinator == null || !_positioningV4Coordinator.Flags.IsFullRouteTrTwoBotActive)
        {
            error = "TrV4CoordinatorInactive";
            return false;
        }
        var nav = NavMeshGraph.Default;
        if (nav == null || _mapProfileManager == null)
        {
            error = "NavOrProfileMissing";
            return false;
        }
        var posA = botA.PlayerPawn.Value?.AbsOrigin;
        var posB = botB.PlayerPawn.Value?.AbsOrigin;
        if (posA == null || posB == null)
        {
            error = "OriginMissing";
            return false;
        }
        var spA = _mapProfileManager.GetSpotById(spotIdA);
        var spB = _mapProfileManager.GetSpotById(spotIdB);
        if (spA == null || spB == null)
        {
            error = $"SpotMissing({spotIdA},{spotIdB})";
            return false;
        }
        var secA = CanonicalSectorNormalizer.NormalizeSpotSector(spA.Id, spA.Sector ?? string.Empty);
        var secB = CanonicalSectorNormalizer.NormalizeSpotSector(spB.Id, spB.Sector ?? string.Empty);
        string intent = plannedSite == "B" ? "B_EXECUTE" : "A_EXECUTE";
        int tick = Server.TickCount;
        var rA = _positioningV4Coordinator.Planner.Certifier.BuildAndCertify(nav, posA.X, posA.Y, posA.Z, spA.Id, secA, spA.X, spA.Y, spA.Z, intent, true, botA.Slot);
        var rB = _positioningV4Coordinator.Planner.Certifier.BuildAndCertify(nav, posB.X, posB.Y, posB.Z, spB.Id, secB, spB.X, spB.Y, spB.Z, intent, true, botB.Slot);
        if (!rA.Certified || !rB.Certified)
        {
            error = $"RouteNotCertified(A={rA.Certified}:{rA.RejectReason},B={rB.Certified}:{rB.RejectReason})";
            return false;
        }
        var sched = _positioningV4Coordinator.Planner.SyncCalculator.ComputeSchedule(rA, rB);
        if (!sched.Valid)
        {
            sched = new SynchronizationSchedule(true, "CONTROLLED_FALLBACK", 0, 0, 0, 0, 4000, 0);
        }
        planId = $"w42_{intent}_s{botA.Slot}_{botB.Slot}_{tick}";
        string snapHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(planId))).ToLowerInvariant();
        var plan = new PositioningV4TeamPlan(
            planId, snapHash, snapHash[..16], snapHash,
            98, plannedSite, intent,
            botA.Slot, "SUPPORT", rA,
            botB.Slot, "LURK", rB, sched);
        if (!_positioningV4Coordinator.TryCommitFreezePlan(plan, tick, s => CanAcquireExclusiveSlotOwner(s, "V4_TR")))
        {
            error = "CommitFailed";
            return false;
        }
        if (!_positioningV4Coordinator.TryActivateOnFreezeEnd(tick, true, true))
        {
            error = "ActivateFailed";
            return false;
        }
        navAreasA = rA.OpeningRoute?.NavAreas ?? Array.Empty<int>();
        foreach (int s in new[] { botA.Slot, botB.Slot })
        {
            _locomotionDriver.ClearNavigation(s);
            var pb = Utilities.GetPlayerFromSlot(s)?.PlayerPawn.Value?.Bot;
            if (pb != null) pb.IsStopping = false;
        }
        return true;
    }

    internal PositioningV4AtomicExecutionCoordinator? GetControlledTrV4Coordinator() => _positioningV4Coordinator;

    internal void TickControlledTrV4ForScenario() => UpdatePositioningV4FullRouteTick();

    internal TacticalPlan? GetControlledTrMacroPlan() => _currentTrPlan;

    internal TacticalPlan EnsureControlledTrMacroPlan(string targetSite, string decisionId)
    {
        if (_currentTrPlan == null)
        {
            _currentTrPlan = new TacticalPlan
            {
                DecisionId = decisionId,
                Team = CsTeam.Terrorist,
                CurrentTargetSite = targetSite,
                SelectedTactic = targetSite == "B" ? "B_EXECUTE_DEFAULT" : "A_EXECUTE_DEFAULT",
                InitialTactic = targetSite == "B" ? "B_EXECUTE_DEFAULT" : "A_EXECUTE_DEFAULT",
                CurrentTactic = targetSite == "B" ? "B_EXECUTE_DEFAULT" : "A_EXECUTE_DEFAULT",
                CurrentPhase = RoundPhase.Executing,
            };
        }
        else
        {
            _currentTrPlan.DecisionId = decisionId;
            _currentTrPlan.CurrentTargetSite = targetSite;
            _currentTrPlan.CurrentPhase = RoundPhase.Executing;
        }
        _trPivotController?.OnRoundStart();
        return _currentTrPlan;
    }

    internal V4MacroReplanOutcome? DispatchControlledTrMacroReplan(
        List<CCSPlayerController> trBots,
        string currentSite,
        string reason,
        int confirmedCurrentSite,
        int confirmedOtherSite,
        bool c4Available,
        float roundTimeRemaining)
    {
        if (_trPivotController == null || _currentTrPlan == null) return null;
        return _trPivotController.TryHandleV4MacroReplan(
            _currentTrPlan, trBots, currentSite, reason,
            confirmedCurrentSite, confirmedOtherSite, c4Available, roundTimeRemaining);
    }

    internal (bool Active, int NavAreaIdx, int ActiveRecoveryUntilTick, int UnrecoveredStuck, int PhaseRec, string LastReason, int CurrentNavArea) GetControlledTrV4BotState(int slot)
    {
        var coord = _positioningV4Coordinator;
        if (coord == null) return (false, -1, -1, 0, 0, "Null", -1);
        var st = slot == coord.BotA?.BotSlot ? coord.BotA : (slot == coord.BotB?.BotSlot ? coord.BotB : null);
        var pos = Utilities.GetPlayerFromSlot(slot)?.PlayerPawn.Value?.AbsOrigin;
        int curArea = -1;
        if (pos != null && NavMeshGraph.Default != null)
        {
            var pr = NavMeshGraph.Default.ProjectPoint(pos.X, pos.Y, pos.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
            if (pr.IsValid) curArea = pr.AreaId;
        }
        return (
            coord.IsActive && st != null,
            st?.NavAreaIndex ?? -1,
            st?.ActiveRecoveryUntilTick ?? -1,
            coord.Telemetry?.UnrecoveredStuckCount ?? 0,
            st != null ? coord.StuckController.GetPhaseRecoveries(slot, st.Phase) : 0,
            coord.Lifecycle?.Cancellation?.Reason ?? string.Empty,
            curArea);
    }

    private void TryStartPositioningV4FullRouteOnFreezeEnd(List<CCSPlayerController> trBots)
    {
        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        int tick = Server.TickCount;
        float now = Server.CurrentTime;
        _v4AuthorityAudit.RecordStage("PlanningRequested", now, tick, roundId, "TR", -1, "", true, "FreezeEndTrTwoBotCheck", "PositioningV4AtomicExecutionCoordinator");

        if (_positioningV4Coordinator == null || !_positioningV4Coordinator.Flags.IsFullRouteTrTwoBotActive)
        {
            _v4AuthorityAudit.RecordStage("PlanValidated", now, tick, roundId, "TR", -1, "", false, "FlagsDisabled_IsFullRouteTrTwoBotActive=False", "PositioningV4AtomicExecutionCoordinator");
            return;
        }

        _v4HurtSlotsThisRound.Clear();
        _v4RecentDamageBySlot.Clear();
        _v4LastWeaponCmdTickBySlot.Clear();
        var nav = NavMeshGraph.Default;
        if (nav == null || _mapProfileManager == null)
        {
            _v4AuthorityAudit.RecordStage("PlanValidated", now, tick, roundId, "TR", -1, "", false, "NavOrMapProfileMissing", "PositioningV4AtomicExecutionCoordinator");
            return;
        }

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
            int eligCount = freezeBots.Count(b => b.IsAlive && !b.IsCarrier && (b.Role == "SUPPORT" || b.Role == "LURK"));
            _v4AuthorityAudit.RecordStage("CandidateGenerated", now, tick, roundId, "TR", -1, "", false,
                $"NoValidPairPlan(site={plannedSite},bots={freezeBots.Count},eligible={eligCount},spots={authSpots.Count})",
                "PositioningV4TeamPlanner");
            _positioningV4Coordinator.Telemetry?.RecordEvent("V4_PLAN_SKIPPED", roundId, tick, new
            {
                planned_site = plannedSite,
                tr_bots_count = freezeBots.Count,
                eligible_roles_count = eligCount,
                auth_spots_count = authSpots.Count,
                is_bomb_planted = _isBombPlanted,
            });
            return;
        }

        _v4AuthorityAudit.RecordStage("CandidateGenerated", now, tick, roundId, "TR", plan.SlotA, plan.PlanId, true,
            $"Pair({plan.SlotA}:{plan.RouteA.SpotId},{plan.SlotB}:{plan.RouteB.SpotId}) intent={plan.Intent}",
            "PositioningV4TeamPlanner", targetSpotId: plan.RouteA.SpotId);
        _v4AuthorityAudit.RecordStage("PlanValidated", now, tick, roundId, "TR", plan.SlotB, plan.PlanId, true,
            $"SyncValid skew={plan.SyncSchedule.PredictedArrivalSkewMs:F0}ms", "PositioningV4TeamPlanner", targetSpotId: plan.RouteB.SpotId);

        if (_positioningV4Coordinator.TryCommitFreezePlan(plan, tick, slot => CanAcquireExclusiveSlotOwner(slot, "V4_TR")))
        {
            bool activated = _positioningV4Coordinator.TryActivateOnFreezeEnd(tick, bothAlive: true, c4AndObjectiveValid: !_isBombPlanted);
            _v4AuthorityAudit.RecordStage("PlanCommitted", now, tick, roundId, "TR", plan.SlotA, plan.PlanId, activated,
                activated ? $"ActivatedPair({plan.SlotA},{plan.SlotB}) intent={plan.Intent}" : "CommitSucceededButActivateRejected",
                "PositioningV4AtomicExecutionCoordinator");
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
        else
        {
            _v4AuthorityAudit.RecordStage("PlanCommitted", now, tick, roundId, "TR", plan.SlotA, plan.PlanId, false,
                "TryCommitFreezePlanReturnedFalse", "PositioningV4AtomicExecutionCoordinator");
        }
    }

    private readonly List<CCSPlayerController> _v4AliveTrTickBuffer = new(8);

    private void UpdatePositioningV4FullRouteTick(IReadOnlyList<CCSPlayerController>? preFetchedPlayers = null)
    {
        if (_positioningV4Coordinator == null || !_positioningV4Coordinator.IsActive)
            return;

        var plan = _positioningV4Coordinator.ActivePlan;
        if (plan == null) return;

        int tick = Server.TickCount;
        int roundId = plan.RoundId;
        _v4PairSlotsBuffer[0] = plan.SlotA;
        _v4PairSlotsBuffer[1] = plan.SlotB;

        var playersSource = preFetchedPlayers ?? GetTickPlayersCached(tick);
        _v4AliveTrTickBuffer.Clear();
        for (int i = 0; i < playersSource.Count; i++)
        {
            var p = playersSource[i];
            if (p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.Terrorist && p.PlayerPawn.Value?.AbsOrigin != null)
                _v4AliveTrTickBuffer.Add(p);
        }
        var allAliveTr = _v4AliveTrTickBuffer;

        float nowTime = Server.CurrentTime;
        // Pre-coleta sinais legitimos de equipe (nunca coordenadas ocultas de inimigos nem hardcodes de Mirage)
        bool c4CarriedByAliveTr = false;
        float c4PosX = 0f, c4PosY = 0f;
        bool hasC4Pos = false;
        int teamSmokeCount = 0, teamFlashCount = 0;
        _v4SeenEnemySlotsBuffer.Clear();
        int targetSectorConfirmedEnemies = 0;
        int otherSectorConfirmedEnemies = 0;
        string plannedSiteNorm = string.Equals(plan.PlannedBombsite, "B", StringComparison.OrdinalIgnoreCase) ? "B" : "A";
        string otherSiteNorm = plannedSiteNorm == "A" ? "B" : "A";
        var targetZone = _mapProfileManager?.GetPlantZone(plan.PlannedBombsite);
        var targetPlantSpots = _mapProfileManager?.GetPlantSpotsForSite(plan.PlannedBombsite);
        float siteCenterX = 0f, siteCenterY = 0f, siteNearRadius = 700f;
        bool hasSiteCenter = false;
        if (targetZone?.Center != null)
        {
            siteCenterX = targetZone.Center.X;
            siteCenterY = targetZone.Center.Y;
            siteNearRadius = MathF.Max(600f, targetZone.Radius2D + 280f);
            hasSiteCenter = true;
        }
        else if (targetPlantSpots != null && targetPlantSpots.Count > 0)
        {
            siteCenterX = targetPlantSpots[0].X;
            siteCenterY = targetPlantSpots[0].Y;
            hasSiteCenter = true;
        }

        for (int i = 0; i < allAliveTr.Count; i++)
        {
            var tm = allAliveTr[i];
            if (BotLocomotionDriver.HasC4(tm))
            {
                c4CarriedByAliveTr = true;
                var co = tm.PlayerPawn.Value?.AbsOrigin;
                if (co != null) { c4PosX = co.X; c4PosY = co.Y; hasC4Pos = true; }
            }
            var wps = tm.PlayerPawn.Value?.WeaponServices?.MyWeapons;
            if (wps != null)
            {
                foreach (var wh in wps)
                {
                    var dn = wh.Value?.DesignerName;
                    if (string.IsNullOrEmpty(dn)) continue;
                    if (dn.Contains("smokegrenade", StringComparison.OrdinalIgnoreCase)) teamSmokeCount++;
                    else if (dn.Contains("flashbang", StringComparison.OrdinalIgnoreCase)) teamFlashCount++;
                }
            }
            var lastVis = _locomotionDriver.PerceptionService.GetMostRecentVisualContactByObserver(tm.Slot, 3.0f, nowTime);
            if (lastVis.HasValue && _v4SeenEnemySlotsBuffer.Add(lastVis.Value.TargetSlot))
            {
                var tg = lastVis.Value.TargetGround;
                var secInfo = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(tg.X, tg.Y, tg.Z);
                bool inTargetSite = string.Equals(secInfo.AssociatedBomb, plannedSiteNorm, StringComparison.OrdinalIgnoreCase);
                if (!inTargetSite && hasSiteCenter)
                {
                    float sdx = tg.X - siteCenterX, sdy = tg.Y - siteCenterY;
                    float sectorRadius = siteNearRadius + 250f;
                    inTargetSite = (sdx * sdx + sdy * sdy) <= (sectorRadius * sectorRadius);
                }
                if (inTargetSite)
                    targetSectorConfirmedEnemies++;
                else if (string.Equals(secInfo.AssociatedBomb, otherSiteNorm, StringComparison.OrdinalIgnoreCase))
                    otherSectorConfirmedEnemies++;
            }
        }
        bool c4NearTargetSite = false;
        if (hasC4Pos && hasSiteCenter)
        {
            float cdx = c4PosX - siteCenterX, cdy = c4PosY - siteCenterY;
            c4NearTargetSite = (cdx * cdx + cdy * cdy) <= (siteNearRadius * siteNearRadius);
        }

        var botAObj = Utilities.GetPlayerFromSlot(plan.SlotA);
        var botBObj = Utilities.GetPlayerFromSlot(plan.SlotB);
        bool botAAlive = botAObj != null && botAObj.IsValid && botAObj.PawnIsAlive;
        bool botBAlive = botBObj != null && botBObj.IsValid && botBObj.PawnIsAlive;
        bool botAEnemyVis = botAAlive && (botAObj!.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false);
        bool botBEnemyVis = botBAlive && (botBObj!.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false);
        double pairDistU = 9999.0;
        double pairDeltaZ = 9999.0;
        if (botAAlive && botBAlive)
        {
            var oa = botAObj!.PlayerPawn.Value?.AbsOrigin;
            var ob = botBObj!.PlayerPawn.Value?.AbsOrigin;
            if (oa != null && ob != null)
            {
                pairDistU = Math.Sqrt((oa.X - ob.X) * (oa.X - ob.X) + (oa.Y - ob.Y) * (oa.Y - ob.Y));
                pairDeltaZ = Math.Abs(oa.Z - ob.Z);
            }
        }
        float? pairNavDist = null;
        if (pairDistU <= 480.0 && botAAlive && botBAlive && NavMeshGraph.Default != null)
        {
            var oa = botAObj!.PlayerPawn.Value?.AbsOrigin;
            var ob = botBObj!.PlayerPawn.Value?.AbsOrigin;
            if (oa != null && ob != null)
            {
                bool movedEnough = MathF.Abs(oa.X - _v4CachedPairAx) >= 32f || MathF.Abs(oa.Y - _v4CachedPairAy) >= 32f
                    || MathF.Abs(ob.X - _v4CachedPairBx) >= 32f || MathF.Abs(ob.Y - _v4CachedPairBy) >= 32f;
                if (_v4CachedPairNavTick < 0 || (tick - _v4CachedPairNavTick) >= 12 || movedEnough)
                {
                    _v4CachedPairNavDist = (float?)NavMeshGraph.Default.GetNavDistance(oa.X, oa.Y, oa.Z, ob.X, ob.Y, ob.Z, 180f);
                    _v4CachedPairNavTick = tick;
                    _v4CachedPairAx = oa.X; _v4CachedPairAy = oa.Y;
                    _v4CachedPairBx = ob.X; _v4CachedPairBy = ob.Y;
                }
                pairNavDist = _v4CachedPairNavDist;
            }
        }
        if (_v4AudioOccCacheRoundId != roundId)
        {
            ResetV4PerTickCaches(roundId);
        }

        for (int pairIdx = 0; pairIdx < 2; pairIdx++)
        {
            int slot = _v4PairSlotsBuffer[pairIdx];
            if (!_positioningV4Coordinator.IsActive) break;

            // AUTH-05: checa morte/invalidez/bomba ANTES de pular slot por tarefa de utilitária ativa.
            var bot = slot == plan.SlotA ? botAObj : botBObj;
            bool selfAlive = slot == plan.SlotA ? botAAlive : botBAlive;
            if (bot == null || !selfAlive)
            {
                var deadCtx = new V4TacticalContinuityContext(
                    AliveTrAllies: allAliveTr.Count,
                    ConfirmedEnemiesInTargetSector: targetSectorConfirmedEnemies,
                    TotalRecentlyConfirmedEnemies: _v4SeenEnemySlotsBuffer.Count,
                    SelfEnemyVisible: false, PartnerEnemyVisible: slot == plan.SlotA ? botBEnemyVis : botAEnemyVis,
                    SelfInActiveCombat: false, PartnerInActiveCombat: false,
                    SelfTookRecentDamage: false, SelfSecondsSinceDamage: 99f, SelfRecentDamageHp: 0,
                    SelfDamageWithoutVision: false, CriticalSoundNearSelf: false, ThreatDistanceUnits: 9999f,
                    SelfIsEntry: false, SelfIsTrader: false,
                    PartnerAlive: slot == plan.SlotA ? botBAlive : botAAlive, PartnerCanTrade: false,
                    C4InTransit: c4CarriedByAliveTr && !c4NearTargetSite, C4NearTargetSite: c4NearTargetSite,
                    C4Planted: _isBombPlanted, C4DroppedUnsecured: !_isBombPlanted && !c4CarriedByAliveTr,
                    RoundTimeRemainingSeconds: _locomotionDriver.RoundTimeRemaining,
                    RemainingRouteEtaSeconds: 10.0,
                    TeamSmokeCount: teamSmokeCount, TeamFlashCount: teamFlashCount,
                    HasPrimaryFirearm: false, ActiveStrategyIntent: plan.Intent,
                    SelfPhase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
                    PartnerPhase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
                    TeamPhysicalProgressRatio: 0.0);
                var deadCmd = _positioningV4Coordinator.EvaluateBotTick(
                    slot, tick, 0f, 0f, 0f, 0.0, string.Empty, false,
                    isAlive: false, enemyVisible: false, hasContact: false, tookDamage: false, criticalSound: false,
                    c4Valid: !_isBombPlanted, objectiveValid: !_isBombPlanted, plantIntent: false,
                    9999.0, 0.0, continuityContext: deadCtx);
                RestoreV4PairToUtilityAi(plan.SlotA, plan.SlotB, roundId, tick, deadCmd.Reason);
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

            if (_isBombPlanted)
            {
                _positioningV4Coordinator.CancelAndRestoreUtilityAi("BOMB_PLANTED", tick);
                RestoreV4PairToUtilityAi(plan.SlotA, plan.SlotB, roundId, tick, "BOMB_PLANTED");
                break;
            }

            if (_locomotionDriver.UtilityThrowCoordinator.IsSlotActive(slot) ||
                _locomotionDriver.UtilityTaskCoordinator.IsSlotActive(slot)) continue;

            double speed2D = vel != null ? Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0.0;
            var activeWp = pawn.WeaponServices?.ActiveWeapon.Value;
            string weaponName = activeWp?.DesignerName ?? string.Empty;
            uint weaponHandle = activeWp != null && activeWp.IsValid ? activeWp.Index : 0u;
            int nextPrimaryAtkTick = activeWp != null && activeWp.IsValid ? activeWp.NextPrimaryAttackTick : (tick + 64);
            bool deployReady = activeWp != null && activeWp.IsValid && nextPrimaryAtkTick <= tick;
            bool ammoValid = activeWp == null || !activeWp.IsValid || activeWp.Clip1 > 0 || activeWp.ReserveAmmo[0] > 0 || CombatAdapter.IsSecondaryWeapon(weaponName);
            bool enemyVisible = pawn.Bot?.IsEnemyVisible ?? false;

            float secSinceDmg = 999f;
            int recentDmgHp = 0;
            bool tookRecentDamage = false;
            if (_v4RecentDamageBySlot.TryGetValue(slot, out var dmgRec))
            {
                secSinceDmg = Math.Max(0f, nowTime - dmgRec.Time);
                recentDmgHp = dmgRec.DmgHp;
                tookRecentDamage = secSinceDmg <= PositioningV4TacticalContinuityEvaluator.RecentDamageWindowSeconds;
            }

            // T4 + H-TR-01 (P1 #1 & P1 #3): Distancia real do contato legitimo + cache de oclusao acustica (64 Hz zero-spam).
            // Somente cues aprovados por IsCriticalSoundActionable atualizam threatDist!
            bool critSound = false;
            float threatDist = 9999f;
            var selfLastVis = _locomotionDriver.PerceptionService.GetMostRecentVisualContactByObserver(slot, 1.5f, nowTime);
            if (selfLastVis.HasValue)
            {
                var tg = selfLastVis.Value.TargetGround;
                float vdx = tg.X - pos.X, vdy = tg.Y - pos.Y;
                threatDist = MathF.Sqrt(vdx * vdx + vdy * vdy);
            }
            if ((tick % 8 == 0) || enemyVisible || _v4AudioOccCache.Count > 0)
            {
                var cues = _locomotionDriver.PerceptionService.GetFreshHostileAudioCues(slot, CsTeam.Terrorist, nowTime);
                var navForAudio = NavMeshGraph.Default;
                if (_v4AudioOccCache.Count >= 64) _v4AudioOccCache.Clear();
                for (int ci = 0; ci < cues.Count; ci++)
                {
                    var cue = cues[ci];
                    if (cue.Kind != CsBotManager.Perception.AudioCueKind.WeaponFire) continue;
                    float cdx = cue.EstimatedOrigin.X - pos.X, cdy = cue.EstimatedOrigin.Y - pos.Y;
                    float cd = MathF.Sqrt(cdx * cdx + cdy * cdy);
                    float cueAge = nowTime - cue.HeardAt;
                    if (cd > PositioningV4TacticalContinuityEvaluator.CriticalSoundThreatDistUnits
                        || cueAge < 0f
                        || cueAge > PositioningV4TacticalContinuityEvaluator.CriticalSoundMaxAgeSeconds)
                        continue;

                    var cacheKey = (slot, (int)cue.Kind, (int)(cue.EstimatedOrigin.X / 16f), (int)(cue.EstimatedOrigin.Y / 16f), (int)MathF.Round(cue.HeardAt * 10f));
                    bool actionable;
                    if (_v4AudioOccCache.TryGetValue(cacheKey, out var cachedOcc))
                    {
                        actionable = cachedOcc.Actionable;
                    }
                    else
                    {
                        bool wallOcc = TryTraceSolidWallBetween(
                            pos.X, pos.Y, pos.Z + 64f,
                            cue.EstimatedOrigin.X, cue.EstimatedOrigin.Y, cue.EstimatedOrigin.Z + 32f,
                            minClearFraction: 0.985f) == true;
                        float? cueNavDist = wallOcc && navForAudio != null
                            ? (float?)navForAudio.GetNavDistance(pos.X, pos.Y, pos.Z, cue.EstimatedOrigin.X, cue.EstimatedOrigin.Y, cue.EstimatedOrigin.Z, 180f)
                            : null;
                        actionable = PositioningV4TacticalContinuityEvaluator.IsCriticalSoundActionable(cueAge, cd, wallOcc, cueNavDist);
                        _v4AudioOccCache[cacheKey] = (wallOcc, cueNavDist, actionable);
                    }
                    if (actionable)
                    {
                        critSound = true;
                        if (cd < threatDist) threatDist = cd;
                    }
                }
            }

            var selfRoute = slot == plan.SlotA ? plan.RouteA : plan.RouteB;
            var selfSt = slot == plan.SlotA ? _positioningV4Coordinator.BotA : _positioningV4Coordinator.BotB;
            var partnerStRef = slot == plan.SlotA ? _positioningV4Coordinator.BotB : _positioningV4Coordinator.BotA;
            double totalRouteDistU = Math.Max(1.0, selfRoute.TotalNavLengthUnits);
            double progressRatio = selfSt != null
                ? Math.Clamp(selfSt.TraveledDistanceU / totalRouteDistU, 0.0, 1.0)
                : 0.0;
            double remEtaSec = Math.Max(0.0, (totalRouteDistU * (1.0 - progressRatio)) / 215.0);

            // P1 #1 & P2 #6: Zero-alloc foreach sobre MyWeapons + verificacao real de arma utilizavel com municao.
            bool hasPrimaryForContinuity = false;
            bool selfHasUsableFirearm = false;
            var myWeapons = pawn.WeaponServices?.MyWeapons;
            if (myWeapons != null)
            {
                foreach (var wh in myWeapons)
                {
                    var wv = wh.Value;
                    if (wv == null || !wv.IsValid) continue;
                    string dn = wv.DesignerName ?? string.Empty;
                    bool isPrim = CombatAdapter.IsPrimaryWeapon(dn);
                    bool isSec = CombatAdapter.IsSecondaryWeapon(dn);
                    if (isPrim) hasPrimaryForContinuity = true;
                    if ((isPrim || isSec) && (wv.Clip1 > 0 || wv.ReserveAmmo[0] > 0))
                        selfHasUsableFirearm = true;
                }
            }
            bool selfBlind = _locomotionDriver.PerceptionService.IsObserverBlind(slot, pawn.FlashDuration, nowTime);
            bool partnerVis = slot == plan.SlotA ? botBEnemyVis : botAEnemyVis;
            bool partnerAlive = slot == plan.SlotA ? botBAlive : botAAlive;
            var partnerObj = slot == plan.SlotA ? botBObj : botAObj;
            bool selfCarryingC4 = BotLocomotionDriver.HasC4(bot);
            bool partnerCarryingC4 = partnerAlive && partnerObj != null && BotLocomotionDriver.HasC4(partnerObj);
            bool partnerCanTrade = PositioningV4TacticalContinuityEvaluator.ComputePartnerCanTrade(
                partnerAlive, pairDistU, pairDeltaZ, pairNavDist, selfHasUsableFirearm, selfBlind, pawn.Health);
            bool selfIsEntry = string.Equals(slot == plan.SlotA ? plan.RoleA : plan.RoleB, "ENTRY", StringComparison.OrdinalIgnoreCase);
            bool selfIsTrader = string.Equals(slot == plan.SlotA ? plan.RoleA : plan.RoleB, "SUPPORT", StringComparison.OrdinalIgnoreCase);

            var continuityCtx = new V4TacticalContinuityContext(
                AliveTrAllies: allAliveTr.Count,
                ConfirmedEnemiesInTargetSector: targetSectorConfirmedEnemies,
                TotalRecentlyConfirmedEnemies: _v4SeenEnemySlotsBuffer.Count,
                SelfEnemyVisible: enemyVisible,
                PartnerEnemyVisible: partnerVis,
                SelfInActiveCombat: enemyVisible || tookRecentDamage,
                PartnerInActiveCombat: partnerVis,
                SelfTookRecentDamage: tookRecentDamage,
                SelfSecondsSinceDamage: secSinceDmg,
                SelfRecentDamageHp: recentDmgHp,
                SelfDamageWithoutVision: tookRecentDamage && !enemyVisible,
                CriticalSoundNearSelf: critSound,
                ThreatDistanceUnits: threatDist,
                SelfIsEntry: selfIsEntry,
                SelfIsTrader: selfIsTrader,
                PartnerAlive: partnerAlive,
                PartnerCanTrade: partnerCanTrade,
                C4InTransit: c4CarriedByAliveTr && !c4NearTargetSite,
                C4NearTargetSite: c4NearTargetSite,
                C4Planted: _isBombPlanted,
                C4DroppedUnsecured: !_isBombPlanted && !c4CarriedByAliveTr,
                RoundTimeRemainingSeconds: _locomotionDriver.RoundTimeRemaining,
                RemainingRouteEtaSeconds: remEtaSec,
                TeamSmokeCount: teamSmokeCount,
                TeamFlashCount: teamFlashCount,
                HasPrimaryFirearm: hasPrimaryForContinuity,
                ActiveStrategyIntent: plan.Intent,
                SelfPhase: selfSt?.Phase ?? PositioningV4ExecutionPhase.OPENING_TRANSIT,
                PartnerPhase: partnerStRef?.Phase ?? PositioningV4ExecutionPhase.OPENING_TRANSIT,
                TeamPhysicalProgressRatio: progressRatio,
                SelfCarryingC4: selfCarryingC4,
                PartnerCarryingC4: partnerCarryingC4,
                ConfirmedEnemiesInOtherSectors: otherSectorConfirmedEnemies);

            var nav = NavMeshGraph.Default;
            int curNavAreaId = -1;
            if (nav != null)
            {
                var proj = nav.ProjectPoint(pos.X, pos.Y, pos.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (proj.IsValid) curNavAreaId = proj.AreaId;
            }

            // Distancia, velocidade e posicao do aliado mais proximo para detector causal de BodyBlock e bypass consciente
            double nearestDist = 9999.0, nearestSpd = 250.0, nearestX = double.NaN, nearestY = double.NaN;
            foreach (var tm in allAliveTr)
            {
                if (tm.Slot == slot) continue;
                var tp = tm.PlayerPawn.Value!.AbsOrigin!;
                double d = Math.Sqrt((pos.X - tp.X) * (pos.X - tp.X) + (pos.Y - tp.Y) * (pos.Y - tp.Y) + (pos.Z - tp.Z) * (pos.Z - tp.Z));
                if (d < nearestDist)
                {
                    nearestDist = d;
                    nearestX = tp.X;
                    nearestY = tp.Y;
                    var tv = tm.PlayerPawn.Value?.AbsVelocity;
                    nearestSpd = tv != null ? Math.Sqrt(tv.X * tv.X + tv.Y * tv.Y) : 0.0;
                }
            }

            var cmd = _positioningV4Coordinator.EvaluateBotTick(
                botSlot: slot, tick: tick,
                x: pos.X, y: pos.Y, z: pos.Z, speed2D: speed2D,
                activeWeapon: weaponName, weaponDeployReady: deployReady,
                isAlive: true, enemyVisible: enemyVisible, hasContact: enemyVisible,
                tookDamage: tookRecentDamage, criticalSound: critSound,
                c4Valid: !_isBombPlanted, objectiveValid: !_isBombPlanted, plantIntent: false,
                nearestTeammateDistU: nearestDist, nearestTeammateSpeedUps: nearestSpd,
                occupancyCleanAtHandoff: true,
                nav: nav,
                currentNavAreaId: curNavAreaId,
                activeWeaponHandle: weaponHandle,
                nextPrimaryAttackTick: nextPrimaryAtkTick,
                ammoOrSecondaryValid: ammoValid,
                velX: vel?.X ?? 0f, velY: vel?.Y ?? 0f, velZ: vel?.Z ?? 0f,
                currentSafeTime: pawn.Bot?.SafeTime ?? 0f,
                nearestTeammateX: nearestX, nearestTeammateY: nearestY,
                continuityContext: continuityCtx);

            var navState = (slot == _positioningV4Coordinator.BotA?.BotSlot ? _positioningV4Coordinator.BotA : _positioningV4Coordinator.BotB);
            if (navState?.LastNavProgressSample != null)
            {
                _v4AuthorityAudit.RecordNavProgressSample(navState.LastNavProgressSample);
            }

            if (!cmd.V4Controlling)
            {
                if (cmd.SuspendedSelfOnly)
                {
                    // T3: Libera rota V4 na borda de entrada da suspensao sem forcar StagingSpotId sobre bot em duelo!
                    if (cmd.JustSuspendedThisTick)
                    {
                        RestoreSingleV4BotToUtilityAi(slot, roundId, tick, cmd.Reason, recordTerminal: false, suppressStagingRedirect: true);
                    }
                    continue;
                }
                RestoreV4PairToUtilityAi(plan.SlotA, plan.SlotB, roundId, tick, cmd.Reason, suppressStagingRedirect: cmd.TriggerMacroReplan);
                bool dispatchedReplan = false;
                V4MacroReplanOutcome? replanOutcome = null;
                if (cmd.TriggerMacroReplan && _trPivotController != null && _currentTrPlan != null)
                {
                    replanOutcome = _trPivotController.TryHandleV4MacroReplan(
                        _currentTrPlan,
                        allAliveTr,
                        plan.PlannedBombsite,
                        cmd.Reason,
                        targetSectorConfirmedEnemies,
                        otherSectorConfirmedEnemies,
                        c4CarriedByAliveTr,
                        _locomotionDriver.RoundTimeRemaining);
                    dispatchedReplan = replanOutcome.Dispatched;
                    if (_positioningV4Coordinator.Telemetry != null)
                    {
                        if (dispatchedReplan) _positioningV4Coordinator.Telemetry.MacroReplansDispatched++;
                        _positioningV4Coordinator.Telemetry.RecordEvent("V4_MACRO_REPLAN_DISPATCHED", roundId, tick, new
                        {
                            plan_id = plan.PlanId,
                            replan_reason = cmd.Reason,
                            dispatched = dispatchedReplan,
                            action = replanOutcome.Action.ToString(),
                            previous_site = replanOutcome.PreviousSite,
                            new_site = replanOutcome.NewSite,
                            new_tactic_revision = replanOutcome.NewTacticRevision,
                            bots_reassigned = replanOutcome.BotsReassigned,
                        });
                    }
                }
                // P2 #4: Se TriggerMacroReplan nao foi despachado (ex.: ALREADY_PIVOTED_THIS_ROUND ou plan/controller nulo),
                // aplica o fallback padrao de staging para nao deixar a dupla sem ordem de navegacao.
                if (cmd.TriggerMacroReplan && !dispatchedReplan)
                {
                    RestoreCanaryBotToUtilityAi(Utilities.GetPlayerFromSlot(plan.SlotA), roundId, tick, $"V4_FALLBACK_{cmd.Reason}", suppressStagingRedirect: false);
                    RestoreCanaryBotToUtilityAi(Utilities.GetPlayerFromSlot(plan.SlotB), roundId, tick, $"V4_FALLBACK_{cmd.Reason}", suppressStagingRedirect: false);
                }
                break;
            }

            // Aplicar politica de arma explicita V4 (comando unico via BotApi.SwitchBotWeapon + fallback slot1/2 se faca)
            int lastWpTick = _v4LastWeaponCmdTickBySlot.GetValueOrDefault(slot, -999);
            if (cmd.RequirePrimarySwitch && (tick - lastWpTick >= 16 || PositioningV4WeaponPolicyController.IsKnife(weaponName)))
            {
                _v4LastWeaponCmdTickBySlot[slot] = tick;
                _locomotionDriver.ForceEquipBestFirearm(bot, "POSITIONING_V4_TR", authorizationChecked: false);
                if (PositioningV4WeaponPolicyController.IsKnife(weaponName))
                {
                    bot.ExecuteClientCommand(hasPrimaryForContinuity ? "slot1" : "slot2");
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
            bool orderConsumed = false;
            if (cmd.HoldStop)
            {
                if (pawn.Bot != null)
                {
                    pawn.Bot.IsStopping = true;
                    if (inRiskOrChokePhase) pawn.Bot.SafeTime = 0.0f;
                    orderConsumed = true;
                }
                // T1/T6: Nao usar Teleport(0,0,vz) a 64 Hz durante TEMPORARY_TEAM_HOLD (permite frenagem/cobertura natural).
                if (!NativeCcsBotLocomotionBridge.IsFreezeTimeActive
                    && cmd.ContinuityDecision != V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD)
                {
                    var stopVel = new Vector(0f, 0f, pawn.AbsVelocity?.Z ?? 0f);
                    CsBotManager.Telemetry.FreezeTimeC4AuditLogger.NotifyPawnTeleport(bot.Slot, null, null, stopVel, "PositioningV4.ApplyIsolatedHoldStop");
                    pawn.Teleport(null, null, stopVel);
                }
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
                orderConsumed = true;
            }
            _v4AuthorityAudit.RegisterOrderPublishedAndObserveMovement(
                Server.CurrentTime, tick, roundId, "TR", slot, plan.PlanId,
                "PositioningV4AtomicExecutionCoordinator", pos.X, pos.Y,
                orderConsumed, cmd.HoldStop ? $"HoldStop:{cmd.Phase}" : $"MoveTo:{cmd.Phase}",
                tacticName: plan.Intent);
            _decisionTraceAudit?.Record(
                roundId, tick, Server.CurrentTime, slot, "TR", BotLocomotionDriver.HasC4(bot),
                CsBotManager.Telemetry.DecisionTraceStage.INTENT,
                CsBotManager.Telemetry.DecisionTraceSubsystem.POSITIONING_V4_TR,
                plan.PlanId, "PositioningV4_TR", "PositioningV4_TR", "V4_TR",
                cmd.HoldStop ? $"HoldStop:{cmd.Phase}" : $"MoveTo:{cmd.Phase}",
                orderConsumed ? "CONSUMED" : "HOLD_OR_SUPPRESSED",
                plan.Intent, dedupByTransition: true);
            var trRoute = slot == plan.SlotA ? plan.RouteA : plan.RouteB;
            string trRole = slot == plan.SlotA ? "ROUTE_A" : "ROUTE_B";
            var trSpot = _mapProfileManager?.GetSpotById(trRoute.SpotId);
            float? lookX = trSpot != null ? trSpot.X + MathF.Cos(trSpot.Yaw * (MathF.PI / 180f)) * 220f : (float?)null;
            float? lookY = trSpot != null ? trSpot.Y + MathF.Sin(trSpot.Yaw * (MathF.PI / 180f)) * 220f : (float?)null;
            _v4AuthorityAudit.ObservePhysicalProgressionAndOrientation(
                Server.CurrentTime, tick, roundId, "TR", slot, plan.PlanId,
                "PositioningV4AtomicExecutionCoordinator", 1, trRole,
                trRoute.SpotId, trSpot?.Sector ?? string.Empty,
                pos.X, pos.Y, pos.Z, pawn.EyeAngles?.Y ?? 0f,
                trSpot?.X ?? cmd.TargetX, trSpot?.Y ?? cmd.TargetY, trSpot?.Z ?? cmd.TargetZ,
                lookX, lookY,
                executorArrived: cmd.Phase >= PositioningV4ExecutionPhase.STAGING_READY);
        }
    }

    private void RestoreSingleV4BotToUtilityAi(int slot, int roundId, int tick, string reason, bool recordTerminal = true, bool suppressStagingRedirect = false)
    {
        string planId = _positioningV4Coordinator?.ActivePlan?.PlanId ?? string.Empty;
        float now = Server.CurrentTime;
        if (recordTerminal && !string.IsNullOrEmpty(planId))
        {
            string term = reason.Contains("COMPLETED", StringComparison.OrdinalIgnoreCase) ? "Held"
                : reason.Contains("DEAD", StringComparison.OrdinalIgnoreCase) ? "MemberLost"
                : "Cancelled";
            _v4AuthorityAudit.RecordTerminalOutcome("TR", roundId, slot, planId, term, reason, "UtilityAI_NavMesh", now, tick, "PositioningV4AtomicExecutionCoordinator");
        }
        _locomotionDriver.ClearNavigation(slot);
        var b = Utilities.GetPlayerFromSlot(slot);
        var pb = b?.PlayerPawn.Value?.Bot;
        if (pb != null)
        {
            pb.IsStopping = false;
        }
        RestoreCanaryBotToUtilityAi(b, roundId, tick, $"V4_{reason}", suppressStagingRedirect: suppressStagingRedirect);
    }

    private void RestoreV4PairToUtilityAi(int slotA, int slotB, int roundId, int tick, string reason, bool suppressStagingRedirect = false)
    {
        RestoreSingleV4BotToUtilityAi(slotA, roundId, tick, reason, recordTerminal: true, suppressStagingRedirect: suppressStagingRedirect);
        RestoreSingleV4BotToUtilityAi(slotB, roundId, tick, reason, recordTerminal: true, suppressStagingRedirect: suppressStagingRedirect);
    }

    // AUTH-05: Projeção e encerramento unificado de ownership exclusivo (sem criar segundo gerenciador de leases).
    private bool CanAcquireExclusiveSlotOwner(int slot, string requestingOwner)
    {
        bool trOwned = _positioningV4Coordinator?.IsSlotInActiveV4Plan(slot) == true;
        bool ctOwned = _positioningV4CtCoordinator?.IsSlotControlledByCtV4(slot) == true;
        bool canaryOwned = _openingCanaryGuard.LeaseManager.IsSlotLeasedByCanary(slot);

        bool hasOtherOwner = requestingOwner switch
        {
            "V4_TR" => ctOwned || canaryOwned,
            "V4_CT" => trOwned || canaryOwned,
            "CANARY" => trOwned || ctOwned,
            _ => trOwned || ctOwned || canaryOwned
        };

        _locomotionDriver?.OwnershipView.EvaluateOwnership(
            slot,
            isBombDefuseOrPlantLocked: false,
            isUtilityThrowActive: _locomotionDriver.UtilityThrowCoordinator.IsSlotActive(slot),
            isV4TrOwned: trOwned || requestingOwner == "V4_TR",
            isV4CtOwned: ctOwned || requestingOwner == "V4_CT",
            isOpeningCanaryOwned: canaryOwned || requestingOwner == "CANARY",
            isUtilityTaskActive: _locomotionDriver.UtilityTaskCoordinator.IsSlotActive(slot),
            recordConflict: hasOtherOwner);

        return !hasOtherOwner;
    }

    private void ReleaseAllTransientSlotOwners(int tick, string reason)
    {
        _locomotionDriver?.OwnershipView.RecordLifecycleRelease();
        try { _positioningV4Coordinator?.OnRoundEndOrUnload(tick, reason); } catch { }
        try { _positioningV4CtCoordinator?.OnRoundEndOrUnload(tick, reason); } catch { }
        try { _locomotionDriver?.UtilityThrowCoordinator.CancelAll(reason); } catch { }
        try { _locomotionDriver?.UtilityTaskCoordinator.ResetForRound(); } catch { }
        try
        {
            int roundId = Math.Max(1, _ctScore + _trScore + 1);
            _openingCanaryGuard.LeaseManager.OnRoundEnd(roundId, tick, lease =>
            {
                var bot = Utilities.GetPlayerFromSlot(lease.BotSlot);
                NativeCcsBotLocomotionBridge.RestoreSnapshot(bot, bot?.PlayerPawn.Value?.Bot, lease.OriginalState);
            });
            _openingCanaryGuard.FinalizeActiveSession(roundId, reason == "PLUGIN_UNLOAD" ? "CAPTURE_ENDED" : "AUTHORITY_RELEASED", tick);
        }
        catch { }
    }

    private void ReleaseSlotOwnerOnDeath(int victimSlot, int tick)
    {
        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        bool releasedAny = false;

        if (_positioningV4CtCoordinator != null && _positioningV4CtCoordinator.IsActive &&
            _positioningV4CtCoordinator.IsSlotControlledByCtV4(victimSlot))
        {
            var ctPlanId = _positioningV4CtCoordinator.ActivePlan?.CtTeamPlanId;
            var ctSlots = _positioningV4CtCoordinator.ActivePlan?.Members.Select(m => m.Slot).ToArray() ?? Array.Empty<int>();
            var dec = _positioningV4CtCoordinator.HandleConfirmedMemberLoss(
                victimSlot, tick, CsBotManager.PositioningV4.CtFullTeam.CtMemberLossKind.MEMBER_DEAD_CONFIRMED, _isBombPlanted);
            RestoreCtV4TeamToUtilityAi(new[] { victimSlot }, roundId, tick, "MEMBER_DEAD_CONFIRMED", ctPlanId);
            if (dec is CsBotManager.PositioningV4.CtFullTeam.CtDegradedPolicyDecision.CANCEL_FULL_TEAM
                or CsBotManager.PositioningV4.CtFullTeam.CtDegradedPolicyDecision.FALLBACK_SURVIVORS_TO_UTILITY)
            {
                var remainingCtSlots = ctSlots.Where(s => s != victimSlot).ToArray();
                if (remainingCtSlots.Length > 0)
                {
                    RestoreCtV4TeamToUtilityAi(remainingCtSlots, roundId, tick, dec.ToString(), ctPlanId);
                }
            }
            releasedAny = true;
        }

        if (_positioningV4Coordinator != null && _positioningV4Coordinator.IsActive &&
            _positioningV4Coordinator.IsSlotInActiveV4Plan(victimSlot))
        {
            var trPlan = _positioningV4Coordinator.ActivePlan;
            _positioningV4Coordinator.CancelAndRestoreUtilityAi("BOT_DEATH_OR_INVALID", tick);
            if (trPlan != null)
            {
                RestoreV4PairToUtilityAi(trPlan.SlotA, trPlan.SlotB, trPlan.RoundId, tick, "BOT_DEATH_OR_INVALID");
            }
            releasedAny = true;
        }

        if (_openingCanaryGuard.LeaseManager.ReleaseLeaseForSlot(roundId, victimSlot, tick, "PLAYER_DEATH", lease =>
            {
                var bot = Utilities.GetPlayerFromSlot(lease.BotSlot);
                NativeCcsBotLocomotionBridge.RestoreSnapshot(bot, bot?.PlayerPawn.Value?.Bot, lease.OriginalState);
            }))
        {
            releasedAny = true;
        }

        if (releasedAny)
        {
            _locomotionDriver?.OwnershipView.RecordDeathImmediateRelease();
        }
    }

    private void ReleaseSlotOwnerOnBombInteraction(int actorSlot, int tick, string reason)
    {
        int roundId = Math.Max(1, _ctScore + _trScore + 1);
        bool releasedAny = false;

        if (_positioningV4Coordinator != null && _positioningV4Coordinator.IsActive &&
            _positioningV4Coordinator.IsSlotInActiveV4Plan(actorSlot))
        {
            var trPlan = _positioningV4Coordinator.ActivePlan;
            _positioningV4Coordinator.CancelAndRestoreUtilityAi(reason, tick);
            if (trPlan != null)
            {
                RestoreV4PairToUtilityAi(trPlan.SlotA, trPlan.SlotB, trPlan.RoundId, tick, reason);
            }
            releasedAny = true;
        }

        if (_positioningV4CtCoordinator != null && _positioningV4CtCoordinator.IsActive &&
            _positioningV4CtCoordinator.IsSlotControlledByCtV4(actorSlot))
        {
            var ctPlanId = _positioningV4CtCoordinator.ActivePlan?.CtTeamPlanId;
            var ctSlots = _positioningV4CtCoordinator.ActivePlan?.Members
                .Where(m => _positioningV4CtCoordinator.IsSlotControlledByCtV4(m.Slot))
                .Select(m => m.Slot)
                .ToArray() ?? Array.Empty<int>();
            _positioningV4CtCoordinator.CancelAndRestoreUtilityAi(reason, tick);
            if (ctSlots.Length > 0)
            {
                RestoreCtV4TeamToUtilityAi(ctSlots, roundId, tick, reason, ctPlanId);
            }
            releasedAny = true;
        }

        if (releasedAny)
        {
            _locomotionDriver?.OwnershipView.RecordBombInteractRelease();
        }
    }
}
