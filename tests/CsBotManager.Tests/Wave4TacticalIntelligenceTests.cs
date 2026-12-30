using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class Wave4TacticalIntelligenceTests
{
    private static NavMeshGraph LoadMirageNavMesh()
    {
        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);
        return nav!;
    }

    private static List<CtFreezeBotInput> FiveCtBots() => new()
    {
        new(1, true, true, -1640, -1910, -268),
        new(2, true, false, -1680, -1920, -268),
        new(3, true, true, -1720, -1930, -268),
        new(4, true, false, -1600, -1940, -268),
        new(5, true, false, -1660, -1960, -268),
    };

    private static List<CtSpotInput> ActiveFiveSpots() => new()
    {
        new("a_triple_box_hold", "A", -432, -2176, -176, 35, 8.0, true),
        new("ct_retake_a_ticket_hold_ramp", "A", -1012, -2485, -168, 22, 7.0, true),
        new("mid_connector_top_hold_underpass", "Mid", -520.1, -1034.8, -168, 130.5, 11.0, true),
        new("ct_b_site_market_crossfire_1868", "B", -2080, -544, -164, 81.8, 11.6, true),
        new("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -164, 15, 9.5, true),
    };

    private static PositioningV4CtFeatureFlags ActiveCtFlags(bool rotationEnabled = true) => new()
    {
        PositioningV4CtFullTeamEnabled = true,
        PositioningV4CtFiveBotEnabled = true,
        PositioningV4CtRotationEnabled = rotationEnabled,
        PositioningV4CtShadowOnlyEnabled = false,
    };

    [Fact]
    public void Tac06_IglNon212Formations_DeferV4Ct_AndCompatible212MapsIntent()
    {
        Assert.False(PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Gamble Eco Stack A", "Gamble Eco Stack A (Curta Distância)", "CT_ECO_STACK_GAMBLE_A", false,
            out var i1, out string r1));
        Assert.Null(i1);
        Assert.Contains("DEFERRED_TO_IGL_NON_2_1_2_FORMATION", r1);

        Assert.False(PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Gamble Eco Stack B", "Gamble Eco Stack B (Emboscada Tapete)", "CT_ECO_STACK_GAMBLE_B", false,
            out _, out string r2));
        Assert.Contains("DEFERRED_TO_IGL_NON_2_1_2_FORMATION", r2);

        Assert.False(PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Domínio Agressivo de Meio (1-3-1)", "Domínio Agressivo de Meio (1-3-1)", "CT_MID_AGGRESSIVE_DOMINANCE", false,
            out _, out string r3));
        Assert.Contains("DEFERRED_TO_IGL_NON_2_1_2_FORMATION", r3);

        Assert.False(PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Stack Tático 4 no Bomb B", "[CHEESE] Stack Tático 4 no Bomb B", "CT_CHEESE_4_STACK_B", true,
            out _, out string r4));
        Assert.Contains("DEFERRED_TO_IGL_NON_2_1_2_FORMATION", r4);

        Assert.True(PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Setup Passivo de Retake", "Setup Passivo de Retake e Preservação de Utilitárias", "CT_RETAKE_PASSIVE_SETUP", false,
            out var iPass, out _));
        Assert.Equal(CtTeamIntent.PASSIVE_DEFAULT, iPass);

        Assert.True(PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Defesa 2-1-2 Anti-Rush B", "Defesa 2-1-2 Anti-Rush B (Tapete + Short)", "CT_2_1_2_HEAVY_ANCHOR_B", false,
            out var iHeavyB, out _));
        Assert.Equal(CtTeamIntent.STANDARD_2A_1MID_2B, iHeavyB);

        Assert.True(PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Defesa 2-1-2 Padrão Equilibrada", "Defesa 2-1-2 Padrão Equilibrada", "CT_STANDARD_2_1_2_BALANCED", false,
            out var iStd, out _));
        Assert.Equal(CtTeamIntent.STANDARD_2A_1MID_2B, iStd);
    }

    [Fact]
    public void Tac06_ReleaseSlotsForAuthorizedRotation_PreservesAnchors_ZeroMemberLosses_AndNotFull5()
    {
        var flags = ActiveCtFlags(rotationEnabled: true);
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var plan = coord.Planner.BuildFreezeTimePlan(
            1, "de_mirage", "snap_rot", FiveCtBots(), ActiveFiveSpots(), flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
            nav: LoadMirageNavMesh(), enforceCertifiedActiveScope: true);
        Assert.NotNull(plan);
        Assert.True(coord.TryCommitFreezePlan(plan!, tick: 100));
        Assert.Equal(5, coord.ActiveLeaseCount);

        var info = new CtInformationSnapshot(
            200, 1000.0, Confirmed: true, EnemyVisible: false, Contact: true, Damage: false,
            CriticalSound: true, C4Spotted: false, C4Dropped: false,
            PlantStarted: false, PlantConfirmed: false,
            SuspectedSite: "B", AliveCtCount: 5, SiteLost: false);
        var rot = PositioningV4CtFullTeamPlanner.EvaluateRotation(plan!, info, rotationFlagEnabled: true);
        Assert.True(rot.Allowed);
        Assert.NotEmpty(rot.RotatingSlots);

        int expectedRemaining = 5 - rot.RotatingSlots.Count;
        Assert.True(coord.ReleaseSlotsForAuthorizedRotation(rot.RotatingSlots, 200, "B", rot.Reason));
        Assert.Equal(expectedRemaining, coord.ActiveLeaseCount);
        Assert.False(coord.IsDegraded);
        Assert.Equal(0, coord.TombstonedMemberCount);
        Assert.Contains(plan!.Members.First(m => m.TargetSector == "A").Slot,
            plan.Members.Where(m => coord.IsSlotControlledByCtV4(m.Slot)).Select(m => m.Slot));
        Assert.All(rot.RotatingSlots, s => Assert.False(coord.IsSlotControlledByCtV4(s)));

        // Segurança pós-morte: se o único âncora vivo de A morrer antes da rotação, ReleaseSlotsForAuthorizedRotation NÃO pode liberar o último defensor vivo de A
        var coord2 = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var plan2 = coord2.Planner.BuildFreezeTimePlan(
            2, "de_mirage", "snap_rot2", FiveCtBots(), ActiveFiveSpots(), flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
            nav: LoadMirageNavMesh(), enforceCertifiedActiveScope: true)!;
        Assert.True(coord2.TryCommitFreezePlan(plan2, tick: 100));
        var aSlots = plan2.Members.Where(m => m.TargetSector == "A").Select(m => m.Slot).ToList();
        // Mata um defensor de A
        coord2.HandleConfirmedMemberLoss(aSlots[0], 110, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, isBombPlanted: false);
        // Tenta rotacionar o único defensor vivo de A para B -> DEVE recusar (return false)!
        Assert.False(coord2.ReleaseSlotsForAuthorizedRotation(new[] { aSlots[1] }, 120, "B", "TEST_ABANDON_A"));
        Assert.True(coord2.IsSlotControlledByCtV4(aSlots[1]));
    }

    [Fact]
    public void Tac01_ApplyIsolatedMoveTo_SignaturePreservesDefaultOptional()
    {
        var mi = typeof(NativeCcsBotLocomotionBridge).GetMethod("ApplyIsolatedMoveTo", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(mi);
        var ps = mi!.GetParameters();
        var useInternal = ps.Single(p => p.Name == "useInternalNavSteerFallback");
        var isFinal = ps.Single(p => p.Name == "isFinalApproachTarget");
        Assert.True(useInternal.HasDefaultValue && Equals(useInternal.DefaultValue, true));
        Assert.True(isFinal.HasDefaultValue && Equals(isFinal.DefaultValue, true));
    }

    [Fact]
    public void Tac02_FinalSpotArrivalRadius_Within1868AndBelowAuditThreshold()
    {
        Assert.Equal(72.0, PositioningV4CtRouteNavigator.FinalSpotArrivalRadius2D);
        Assert.True(PositioningV4CtRouteNavigator.FinalSpotArrivalRadius2D < PositioningV4AuthorityAuditLogger.ArrivalThresholdUnits2D);

        var audit = new PositioningV4AuthorityAuditLogger();
        audit.RegisterOrderPublishedAndObserveMovement(10.0f, 640, 1, "CT", 4, "p1", "V4_CT", -1640f, -1910f, true, "HoldStop:OPENING_DEPLOYMENT", "Defesa 2-1-2");
        audit.ObservePhysicalProgressionAndOrientation(
            10.0f, 640, 1, "CT", 4, "p1", "V4_CT", 1, "B_ANCHOR",
            "ct_b_site_market_crossfire_1868", "B",
            -1640f, -1910f, -268f, 0f,
            -2080f, -544f, -164f, -2080f, -324f,
            executorArrived: false);

        string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"w4_audit_{Guid.NewGuid():N}");
        try
        {
            string jsonPath = audit.ExportAuditJson(tmp);
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(jsonPath));
            var tr = doc.RootElement.GetProperty("bot_tracks").EnumerateArray().Single();
            Assert.False(tr.GetProperty("arrived").GetBoolean());
            Assert.Equal(JsonValueKind.Null, tr.GetProperty("elapsed_arrival_s").ValueKind);
            Assert.Equal(JsonValueKind.Null, tr.GetProperty("spawn_exit_time_s").ValueKind);
        }
        finally
        {
            try { System.IO.Directory.Delete(tmp, true); } catch { }
        }
    }

    [Fact]
    public void Tac03_ContextualFlash_OpenLosThrowerRejected_CoveredPopFlashApproved_AndTargetsExist()
    {
        // LOS aberta (utask_19_97): wallOcclusionChecker retorna false (sem parede)
        Assert.True(UtilityLineupTaskCoordinator.IsContextualFlashThrowerExposedOpenLos(
            -668f, -1625f, -168f, -370f, -2178f, -170f,
            (_, _, _, _, _, _) => false));

        // Atrás de cobertura sólida: wallOcclusionChecker retorna true (há parede entre lançador e alvo)
        Assert.False(UtilityLineupTaskCoordinator.IsContextualFlashThrowerExposedOpenLos(
            -1020f, -2520f, -168f, -370f, -2178f, -170f,
            (_, _, _, _, _, _) => true));

        // Sem checker vinculado: não inventa rejeição de LOS aberta
        Assert.False(UtilityLineupTaskCoordinator.IsContextualFlashThrowerExposedOpenLos(
            -668f, -1625f, -168f, -370f, -2178f, -170f, null));

        // Verifica ângulos parabólicos compartilhados
        UtilityLineupTaskCoordinator.ComputeContextualParabolicAngles(0f, 0f, 0f, 400f, 0f, 0f, out float yaw, out float pitch, out _, out _, out float lz);
        Assert.InRange(yaw, -0.5f, 0.5f);
        Assert.True(pitch < 0f);
        Assert.True(lz >= 160f);

        // Verifica novas chaves Mirage para HE/Molotov de execute TR
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("escada_a", "hegrenade", out _, out _, out _, out string s1));
        Assert.Equal("escada_a", s1);
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("ct_a", "molotov", out _, out _, out _, out string s2));
        Assert.Equal("ct_a", s2);
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("mercado", "hegrenade", out _, out _, out _, out string s3));
        Assert.Equal("mercado", s3);
    }

    [Fact]
    public void Tac04_UnreachableSiteSwitchesWhenNearOtherSite_AndKeepsPlannedWhenReachable()
    {
        // R13: portador em Bomb A (-523, -1963) com 15s restantes e plano B (-1800, 300) -> distB=2598u > 15*165=2475u -> troca para A
        var switched = BotLocomotionDriver.ResolveEffectiveC4TargetSite(
            ResolvedSite.B, roundTimeRemaining: 15.0f, curX: -523f, curY: -1963f,
            siteAX: -400f, siteAY: -2100f, siteBX: -1800f, siteBY: 300f);
        Assert.Equal(ResolvedSite.A, switched);

        // Com 60s restantes (>25s), mantém plano B
        var keptEarly = BotLocomotionDriver.ResolveEffectiveC4TargetSite(
            ResolvedSite.B, roundTimeRemaining: 60.0f, curX: -523f, curY: -1963f,
            siteAX: -400f, siteAY: -2100f, siteBX: -1800f, siteBY: 300f);
        Assert.Equal(ResolvedSite.B, keptEarly);

        // Perto do Meio (não está <= 450u de A), mantém plano B
        var keptMid = BotLocomotionDriver.ResolveEffectiveC4TargetSite(
            ResolvedSite.B, roundTimeRemaining: 18.0f, curX: -200f, curY: -700f,
            siteAX: -400f, siteAY: -2100f, siteBX: -1800f, siteBY: 300f);
        Assert.Equal(ResolvedSite.B, keptMid);
    }

    [Fact]
    public void Mov01_DropDown982To945FromArea946_SteersAndRecoversForwardTo945_NotBackwardTo982()
    {
        var nav = LoadMirageNavMesh();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        var steer = new PositioningV4CorridorSteeringController();
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "test_982_945", "hash_982",
            new[] { 982, 945 }, Array.Empty<PositioningV4Waypoint>(), 200.0, 900.0, 1200.0, 14000.0);

        Assert.False(nav.TryGetPortalMidpoint(982, 945, out _, out _, out _));

        // Bot em nav=946 (1191.7, -640, -213) deve ser guiado para 945, NÃO para o centro de 982!
        var step = trav.EvaluateTraversal(nav, route, currentAreaIndex: 0,
            botX: 1191.7f, botY: -640f, botZ: -213f, currentNavAreaId: 946);
        Assert.True(step.TargetY < -645f, $"Expected forward steer toward area 945, got ({step.TargetX:F1}, {step.TargetY:F1}, {step.TargetZ:F1})");
        Assert.True(step.TargetZ < -200f, $"Expected low Z toward 945/946, got Z={step.TargetZ:F1}");

        // Recovery sem midpoint 2D deve retornar NEXT_CORRIDOR_LOOKAHEAD -> área 945 (mesmo como última aresta da fase!)
        var rec = steer.SelectTopologicalRecoveryNode(nav, route, currentAreaIndex: 0, attemptIndex: 1);
        Assert.True(rec.Valid);
        Assert.Equal("NEXT_CORRIDOR_LOOKAHEAD", rec.NodeStrategy);
        Assert.Equal(945, rec.TargetAreaId);
        Assert.False(rec.BehindCompletedPortal);
    }

    [Fact]
    public void Section13_ArrivalTelemetry_RecordsRealSpawnExitAndArrivalTicks_AndClassifiesAll7Statuses()
    {
        var audit = new PositioningV4AuthorityAuditLogger();
        audit.RegisterOrderPublishedAndObserveMovement(10.0f, 640, 1, "CT", 1, "p1", "V4_CT", -1640f, -1910f, true, "MoveTo:OPENING_DEPLOYMENT", "Defesa 2-1-2");
        audit.ObservePhysicalProgressionAndOrientation(10.5f, 672, 1, "CT", 1, "p1", "V4_CT", 1, "A_ANCHOR", "a_triple_box_hold", "A", -1640f, -1910f, -268f, 0f, -432f, -2176f, -176f, -220f, -2176f, false);
        audit.ObservePhysicalProgressionAndOrientation(11.0f, 704, 1, "CT", 1, "p1", "V4_CT", 1, "A_ANCHOR", "a_triple_box_hold", "A", -1600f, -1910f, -268f, 0f, -432f, -2176f, -176f, -220f, -2176f, false);
        audit.ObservePhysicalProgressionAndOrientation(18.0f, 1152, 1, "CT", 1, "p1", "V4_CT", 1, "A_ANCHOR", "a_triple_box_hold", "A", -450f, -2176f, -176f, 0f, -432f, -2176f, -176f, -220f, -2176f, true);
        audit.ObservePhysicalProgressionAndOrientation(19.0f, 1216, 1, "CT", 1, "p1", "V4_CT", 1, "A_ANCHOR", "a_triple_box_hold", "A", -450f, -2176f, -176f, 0f, -432f, -2176f, -176f, -220f, -2176f, true);

        string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"w4_s13_{Guid.NewGuid():N}");
        try
        {
            string jsonPath = audit.ExportAuditJson(tmp);
            using var doc = JsonDocument.Parse(System.IO.File.ReadAllText(jsonPath));
            var tr = doc.RootElement.GetProperty("bot_tracks").EnumerateArray().Single();
            Assert.Equal("ARRIVED", tr.GetProperty("arrival_status").GetString());
            Assert.Equal(640, tr.GetProperty("order_tick").GetInt32());
            Assert.Equal(704, tr.GetProperty("movement_start_tick").GetInt32());
            Assert.Equal(1152, tr.GetProperty("arrival_tick").GetInt32());
            Assert.Equal(1.0, tr.GetProperty("spawn_exit_time_s").GetDouble(), 2);
            Assert.Equal(8.0, tr.GetProperty("elapsed_arrival_s").GetDouble(), 2);
            Assert.True(tr.GetProperty("idle_time_s").GetDouble() >= 0.49);
            Assert.True(tr.GetProperty("hold_time_s").GetDouble() >= 0.99);
            Assert.Equal("Defesa 2-1-2", tr.GetProperty("tactic_name").GetString());
        }
        finally
        {
            try { System.IO.Directory.Delete(tmp, true); } catch { }
        }

        Assert.Equal("ARRIVED", PositioningV4AuthorityAuditLogger.ClassifyArrivalStatus(new PositioningV4BotMovementTrack { OrdersPublishedCount = 1, ArrivedRecorded = true, MinDistToDestination2D = 50f }));
        Assert.Equal("VALID_NEARBY_HOLD", PositioningV4AuthorityAuditLogger.ClassifyArrivalStatus(new PositioningV4BotMovementTrack { OrdersPublishedCount = 1, ArrivedRecorded = true, MinDistToDestination2D = 120f, HeldRecorded = true }));
        Assert.Equal("AUTHORIZED_REPOSITION", PositioningV4AuthorityAuditLogger.ClassifyArrivalStatus(new PositioningV4BotMovementTrack { OrdersPublishedCount = 1, TerminalStage = "Superseded", CancelReason = "AUTHORIZED_ROTATION_B" }));
        Assert.Equal("COMBAT_INTERRUPTION", PositioningV4AuthorityAuditLogger.ClassifyArrivalStatus(new PositioningV4BotMovementTrack { OrdersPublishedCount = 1, CancelReason = "ENEMY_VISIBLE_INTERRUPTION" }));
        Assert.Equal("PATH_FAILURE", PositioningV4AuthorityAuditLogger.ClassifyArrivalStatus(new PositioningV4BotMovementTrack { OrdersPublishedCount = 1, CancelReason = "V4_RECOVERY_BUDGET_EXHAUSTED" }));
        Assert.Equal("NOT_REACHED", PositioningV4AuthorityAuditLogger.ClassifyArrivalStatus(new PositioningV4BotMovementTrack { OrdersPublishedCount = 1 }));
        Assert.Equal("INSUFFICIENT_EVIDENCE", PositioningV4AuthorityAuditLogger.ClassifyArrivalStatus(new PositioningV4BotMovementTrack { OrdersPublishedCount = 0 }));
    }

    private sealed class MinimalTaskRuntime : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime => 20f;
        public int CurrentServerTick => 1280;
        public long CurrentRoundId => 1;
        public PawnPhysicalSnapshot Snap { get; } = new(180f, -1680f, -168f, 0f, 0f, 0f, 0f, -165f, 65681u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        { botName = $"TR{slot}"; team = CsTeam.Terrorist; isEnemyVisible = false; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot) { snapshot = Snap; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) { lockReason = string.Empty; return false; }
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason, bool allowRetakeApproachCriticalNav) { lockReason = string.Empty; return false; }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) =>
            new(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, BotControllerApi.IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = 44; return true; }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private sealed class MinimalThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public PawnPhysicalSnapshot Snap { get; init; }
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = $"TR{slot}"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot) { snapshot = Snap; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = expectedDefIndex; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, CounterStrikeSharp.API.Modules.Utils.Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, BotControllerApi.IBotControllerApi api) { }
        public int CurrentServerTick => 1280;
        public float CurrentServerTime => 20f;
    }

    [Fact]
    public void Tac03_TrExecuteHe_ApprovedWhenClear_PreservedWhenExposedOrWall()
    {
        var rt = new MinimalTaskRuntime();
        var lifecycle = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new MinimalThrowRuntime { Snap = rt.Snap });
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, new UtilityLineupCatalog(), null, rt);
        coord.FlashSafety.TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => false;
        coord.GetTeammatesFlashSnapshot = (_, _) => Array.Empty<FlashAllyStateSnapshot>();

        // Clear execute HE: 0.68 * 0.68 = 0.4624 >= 0.3975 -> APPROVED
        var ok = coord.EvaluateContextualHe(1, CsTeam.Terrorist, "TR1", "TrExecuteHE", 180f, -1680f, -168f, -540.6f, -1443.6f, -73.9f, "escada_a", -18f, 165f, Array.Empty<FlashAllyStateSnapshot>(), 0.68f, 0.25f, 0.15f);
        Assert.True(ok.Approved, ok.Detail);
        Assert.True(ok.ExpectedTacticalValue >= ok.PreservationValue);

        // Exposed combat (0.90) -> still preserved!
        var exp = coord.EvaluateContextualHe(1, CsTeam.Terrorist, "TR1", "TrExecuteHE", 180f, -1680f, -168f, -540.6f, -1443.6f, -73.9f, "escada_a", -18f, 165f, Array.Empty<FlashAllyStateSnapshot>(), 0.68f, 0.25f, 0.90f);
        Assert.False(exp.Approved);
        Assert.Equal("HE_PRESERVED_LOW_VALUE", exp.ReasonCode);

        // Wall blocked (s1 == true even at shallow arc) -> still blocked!
        coord.FlashSafety.TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => true;
        var wall = coord.EvaluateContextualHe(1, CsTeam.Terrorist, "TR1", "TrExecuteHE", 180f, -1680f, -168f, -540.6f, -1443.6f, -73.9f, "escada_a", -18f, 165f, Array.Empty<FlashAllyStateSnapshot>(), 0.68f, 0.25f, 0.15f);
        Assert.False(wall.Approved);
        Assert.Equal("HE_EARLY_WALL_BOUNCE_RISK", wall.ReasonCode);
    }
}
