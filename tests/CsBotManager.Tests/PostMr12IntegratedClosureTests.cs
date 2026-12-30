using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.Diagnostics;
using CsBotManager.PositioningV4;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class PostMr12IntegratedClosureTests
{
    private sealed class FakeCancelRuntime : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 10f;
        public int CurrentServerTick { get; set; } = 640;
        public long CurrentRoundId => 1;
        public bool Alive { get; set; } = true;
        public bool AuthorityAllowedNonCombat { get; set; } = true;
        public UtilityWeaponEquipSnapshot WeaponSnap { get; set; } = new("weapon_smokegrenade", 45, false, false, 640, true, "OK");
        public int RestoreCalls { get; private set; }

        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        {
            botName = "TestBot";
            team = CsTeam.Terrorist;
            isEnemyVisible = false;
            return Alive;
        }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        {
            snapshot = new PawnPhysicalSnapshot(0, 0, 0, 0, 0, 0, 0, 0, 65681, 2, 2, 0, 0, 0, 0, 0, 0, 0, 0);
            return true;
        }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) { lockReason = string.Empty; return false; }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) => new(false, null, 0, 0, 0, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, BotControllerApi.IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = WeaponSnap.ActiveWeaponDef; return WeaponSnap.ActiveWeaponDef.HasValue; }
        public bool TryReadWeaponEquipSnapshot(int slot, out UtilityWeaponEquipSnapshot snapshot, bool isCombatEmergency = false)
        {
            bool canWrite = isCombatEmergency || AuthorityAllowedNonCombat;
            snapshot = WeaponSnap with { AuthorityCanWrite = canWrite, AuthorityReason = canWrite ? "OK" : "BLOCKED_BY_AUTHORITY_GATE" };
            return true;
        }
        public void RestoreBestFirearm(int slot) { RestoreCalls++; }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private static NavMeshGraph LoadMirageNav()
    {
        var nav = NavMeshGraph.TryLoadForMap("de_mirage");
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void Mov01_AirbornePortalCrossing_OverElevatedSideArea_DoesNotFailOffRoute()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        int[] areas = { 1024, 1138, 1139, 1219, 1224 };
        var route = new PositioningV4PhaseRoute("FINAL_APPROACH_V3_ROUTE", "r_air", "h_air", areas,
            new[] { new PositioningV4Waypoint(-1454.5f, 700.0f, -48.7f, 1224, "FINAL_APPROACH_V3_ROUTE") }, 200, 1000, 1500, 18000);

        // Caso real MR12 match_20261230_001509: 8/8 falhas em 1139->1219 sobre area=1204 no ar (velZ=+27.5)
        var airRes = trav.EvaluateTraversal(nav, route, 2, -1416.4f, 694.8f, -12.3f, 1204, botVelZ: 27.5f);
        Assert.Equal(PositioningV4PortalTraversalState.PORTAL_CROSSING, airRes.State);
        Assert.Equal("AIRBORNE_PORTAL_CROSSING", airRes.AdvancementReason);
        Assert.True(airRes.CertifiedPortalConditionsValid);
        Assert.Equal(2, airRes.NextAreaIndex);

        // Negativo 1: em solo, area desconexa distante => OFF_ROUTE_UNRECOVERABLE
        var failRes = trav.EvaluateTraversal(nav, route, 2, -1800.0f, 200.0f, -164.0f, 723, botVelZ: 0f);
        Assert.Equal(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED, failRes.State);
        Assert.Equal("OFF_ROUTE_UNRECOVERABLE", failRes.AdvancementReason);
        Assert.False(failRes.CertifiedPortalConditionsValid);

        // Negativo 2: queda extrema fora do envelope vertical (dz > 72u) => NAO mascara como AIRBORNE_PORTAL_CROSSING
        var highFall = trav.EvaluateTraversal(nav, route, 2, -1416.4f, 694.8f, -200.0f, 1204, botVelZ: -250.0f);
        Assert.NotEqual("AIRBORNE_PORTAL_CROSSING", highFall.AdvancementReason);

        // Negativo 3: velocidade vertical extrema (> 350 u/s) ou distancia > 96u do portal => NAO mascara
        var extremeVel = trav.EvaluateTraversal(nav, route, 2, -1416.4f, 694.8f, -12.3f, 1204, botVelZ: -450.0f);
        Assert.NotEqual("AIRBORNE_PORTAL_CROSSING", extremeVel.AdvancementReason);
        var farAir = trav.EvaluateTraversal(nav, route, 2, -1550.0f, 694.8f, -12.3f, 1204, botVelZ: 25.0f);
        Assert.NotEqual("AIRBORNE_PORTAL_CROSSING", farAir.AdvancementReason);
    }

    [Fact]
    public void Mov01_GroundedOvershoot_RejoinsDstAreaAndDescendingDrop_FailClosed()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        int[] areas = { 1024, 1138, 1139, 1219, 1224 };
        var route = new PositioningV4PhaseRoute("FINAL_APPROACH_V3_ROUTE", "r_drop", "h_drop", areas,
            new[] { new PositioningV4Waypoint(-1454.5f, 700.0f, -48.7f, 1224, "FINAL_APPROACH_V3_ROUTE") }, 200, 1000, 1500, 18000);

        // Positivo: trace explicito confirma linha livre => OFF_ROUTE_OVERSHOOT_REJOIN
        var dropRes = trav.EvaluateTraversal(
            nav, route, 2, -1412.0f, 675.0f, -44.0f, 1204,
            tryTraceWall: (_, _, _, _, _, _) => false,
            botVelZ: 0f);
        Assert.Equal(PositioningV4PortalTraversalState.PORTAL_ALIGNMENT, dropRes.State);
        Assert.Equal("OFF_ROUTE_OVERSHOOT_REJOIN", dropRes.AdvancementReason);
        Assert.True(dropRes.OffRouteOvershootRejoin);

        // Negativo fail-closed 1: parede bloqueada => OFF_ROUTE_UNRECOVERABLE
        var blockedRes = trav.EvaluateTraversal(
            nav, route, 2, -1412.0f, 675.0f, -44.0f, 1204,
            tryTraceWall: (_, _, _, _, _, _) => true,
            botVelZ: 0f);
        Assert.Equal(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED, blockedRes.State);
        Assert.Equal("OFF_ROUTE_UNRECOVERABLE", blockedRes.AdvancementReason);

        // Negativo fail-closed 2: tryTraceWall retorna null (inconclusivo) => NAO dispara fallback de drop
        var inconclusiveRes = trav.EvaluateTraversal(
            nav, route, 2, -1412.0f, 675.0f, -44.0f, 1204,
            tryTraceWall: (_, _, _, _, _, _) => null,
            botVelZ: 0f);
        Assert.Equal(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED, inconclusiveRes.State);
        Assert.Equal("OFF_ROUTE_UNRECOVERABLE", inconclusiveRes.AdvancementReason);

        // Negativo fail-closed 3: altura excede 48u acima de dstArea (-64.7 + 60 = -4.7) => OFF_ROUTE_UNRECOVERABLE
        var tooHigh = trav.EvaluateTraversal(
            nav, route, 2, -1412.0f, 675.0f, -4.7f, 1204,
            tryTraceWall: (_, _, _, _, _, _) => false,
            botVelZ: 0f);
        Assert.Equal(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED, tooHigh.State);
        Assert.Equal("OFF_ROUTE_UNRECOVERABLE", tooHigh.AdvancementReason);
    }

    [Fact]
    public void Mov01_TangentialWallSlide_RecordsAfter12Ticks_AndResetsOnBodyBlockOrHold()
    {
        var nav = LoadMirageNav();
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true,
        };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags, logDir: "");
        int[] openingAreas = { 718, 719, 725, 723, 722, 724 };
        var openRoute = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "open_slide", "h_open_slide", openingAreas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT_ROUTE") }, 500, 2000, 3000, 14000);
        var gA = new PositioningV4GlobalRoute(true, "", "ga", "gha", "cda", "spot_a", CanonicalSector.B, "stg_a", false, Array.Empty<string>(), 1200, 1.0, openRoute, openRoute, openRoute, 4000, 9000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gb", "ghb", "cdb", "spot_b", CanonicalSector.B, "stg_a", false, Array.Empty<string>(), 1200, 1.0, openRoute, openRoute, openRoute, 4000, 9000, 0);
        var sched = new SynchronizationSchedule(true, "SYNC", 0, 0, 0, 0, 4000, 0);
        var plan = new PositioningV4TeamPlan("plan_slide", "ph_slide", "pair_slide", "snap_slide", 1, "B", "B_EXECUTE", 1, "SUPPORT", gA, 2, "LURK", gB, sched);
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(101, true, true));

        var st = coord.BotA!;
        st.NavAreaIndex = 0;

        // 1) Negativo: com BodyBlock (aliado < 48u), contador permanece 0 e nao cria obstaculo fantasma
        for (int i = 0; i < 14; i++)
        {
            st.LastSteerDirX = 0f; st.LastSteerDirY = 1f;
            st.LastNavProgressSample = new NavProgressSample(plan.PlanId, 1, 1, "723->722", 300.0, 0.0, 0.0, "OPENING_TRANSIT", 1.5, 0.1, NavProgressClassification.BUDDY_BLOCK, "TEAMMATE_BLOCKING_PATH");
            coord.EvaluateBotTick(1, 102 + i, 1190f, 120f, -164f, 108.0, "weapon_ak47", true, true, false, false, false, false, true, true, false, 30.0, 0.0, nav: nav, currentNavAreaId: 723, velX: 108f, velY: 0f, velZ: 0f);
        }
        Assert.Null(st.RecentObstacle);
        Assert.Equal(0, st.ConsecutivePhysicalWallContactTicks);

        // 2) Positivo: deslize tangencial sem aliado bloqueador por 12 ticks grava RecentObstacle sem queimar recovery
        for (int i = 0; i < 13; i++)
        {
            st.LastSteerDirX = 0f; st.LastSteerDirY = 1f;
            st.LastNavProgressSample = new NavProgressSample(plan.PlanId, 1, 1, "723->722", 300.0, 0.0, 0.0, "OPENING_TRANSIT", 1.6, 0.2, NavProgressClassification.LATERAL_MOVEMENT, "LATERAL_WITHOUT_NAV_GAIN");
            coord.EvaluateBotTick(1, 120 + i, 1190f + i * 1.6f, 120f, -164f, 108.0, "weapon_ak47", true, true, false, false, false, false, true, true, false, 250.0, 0.0, nav: nav, currentNavAreaId: 723, velX: 108f, velY: 0f, velZ: 0f);
        }
        Assert.NotNull(st.RecentObstacle);
        Assert.Equal(0, coord.StuckController.GetPhaseRecoveries(1, PositioningV4ExecutionPhase.OPENING_TRANSIT));
    }

    [Fact]
    public void Mov01_PostRecoveryMemory_SkipsWallBlockedEdgeCandidate_AndAvoidsBlockedY()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        int[] areas = { 723, 722, 724 };
        var route = new PositioningV4PhaseRoute("OPENING_TRANSIT", "r_mem", "h_mem", areas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT") }, 200, 1000, 1500, 14000);
        string digest = trav.EvaluateTraversal(nav, route, 0, 1190.3f, 119.9f, -163.9f, 723).PortalDigest;
        var mem = new PostRecoveryPortalMemory(digest, 723, 722, 1190.3f, 128.0f, 0.0, 1.0, 1150.0f, 110.0f, 500);

        int blockedCalls = 0;
        var res = trav.EvaluateTraversal(
            nav, route, 0, 1190.3f, 119.9f, -163.9f, 723,
            postRecoveryMemory: mem,
            currentTick: 100,
            tryTraceWall: (ax, ay, az, bx, by, bz) =>
            {
                // Parede parcial apenas para x >= 1185 e y >= 125
                if (bx >= 1185.0f && by >= 125.0f) { blockedCalls++; return true; }
                return false;
            });

        Assert.True(blockedCalls > 0);
        Assert.NotEqual(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED, res.State);
        Assert.False(res.TargetX >= 1185.0f && res.TargetY >= 125.0f);
    }

    [Fact]
    public void Perf10_BoundedMultiRoundCap_PreservesManualSlotsAndPersistsJsonl()
    {
        var tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_perf10_test_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        string jsonlPath;
        try
        {
            using (var buf = new LatencyAlertCorrelationBuffer(tmpDir, "test_match_perf10"))
            {
                jsonlPath = buf.FilePath;
                // Warmup nao consome janelas
                buf.RecordTick(1, 10, 50.0, 5.0, 1.0, 0.1, 0.1, 2.0, 1.0, 0, 0, 0, 10.0, 10, allowAutoTrigger: false);
                Assert.Equal(0, buf.WindowsTriggered);

                for (int i = 0; i < 3; i++)
                    buf.TriggerAlertWindow($"auto_r1_{i}", "SERVER_SEVERE_TICK_SPIKE", 0L, 1, 100 + i * 700, "test", flushImmediately: true, isAutoTrigger: true);
                Assert.Equal(1, buf.AutoWindowsTriggered);

                for (int r = 2; r <= 30; r++)
                    buf.TriggerAlertWindow($"auto_r{r}", "SERVER_SEVERE_TICK_SPIKE", 0L, r, r * 1000, "test", flushImmediately: true, isAutoTrigger: true);
                Assert.Equal(LatencyAlertCorrelationBuffer.MaxAutoWindowsPerMatch, buf.AutoWindowsTriggered);
                Assert.Equal(24, buf.AutoRoundsCoveredCount);

                for (int m = 1; m <= LatencyAlertCorrelationBuffer.ReservedManualWindows; m++)
                    Assert.True(buf.TriggerAlertWindow($"man_{m}", "CLIENT_CHAT_MARKER", 0L, 5, 50000 + m, "hud", flushImmediately: true, isAutoTrigger: false));
                Assert.False(buf.TriggerAlertWindow("man_overflow", "CLIENT_CHAT_MARKER", 0L, 5, 60000, "hud", flushImmediately: true, isAutoTrigger: false));
                Assert.Equal(LatencyAlertCorrelationBuffer.MaxWindowsPerMatch, buf.WindowsTriggered);
            }

            // Verifica gravacao assincrona completa em JSONL apos Dispose (thread de fundo serializou)
            var lines = File.ReadAllLines(jsonlPath).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
            Assert.Equal(32, lines.Count);
            Assert.Contains("\"detects_client_hud_color\":false", lines[0]);
        }
        finally
        {
            try { Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void X7_PreThrowCancel_SeparatesEquippedFromDeployReady_AndTracksTimeoutAndDeath()
    {
        var rt = new FakeCancelRuntime { CurrentServerTick = 1000, CurrentServerTime = 15.625f };
        var tracker = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, tracker, new DummyThrowRuntime());
        var catalog = new UtilityLineupCatalog();
        var coord = new UtilityLineupTaskCoordinator(throwCoord, tracker, catalog, null, rt);

        var lineup = new UtilityLineupEntry
        {
            LineupId = "test_smoke_x7",
            Side = "TR",
            UtilityKind = "smoke",
            TargetSectorId = "mid",
            TargetSite = "MID",
            ThrowOriginX = 100f,
            ThrowOriginY = 100f,
            ThrowOriginZ = 0f,
            ThrowYaw = 0f,
            ThrowPitch = -10f,
            ThrowType = "STAND",
            OriginToleranceUnits = 24f,
            Enabled = true,
            DataNature = "REAL_VALIDATED",
        };

        // 1) Combate: equipada no tick +2 (DeployReady=false => NAO marca WeaponRestored ainda), pronta no tick +5
        Assert.True(coord.TryEnqueueLineupTask(3, lineup, "UnitTestX7", out string t1, out _, out _, ignoreSectorCooldown: true));
        Assert.True(coord.CancelTaskForSlot(3, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "EnemyVisibleBeforeThrow", restoreNav: false));
        Assert.Equal(1, rt.RestoreCalls);

        rt.CurrentServerTick = 1002;
        rt.WeaponSnap = new UtilityWeaponEquipSnapshot("weapon_ak47", 7, true, false, 1005, true, "OK");
        coord.OnTick(15.656f, 1002, null);
        var midTrace = coord.GetLatestTraceForTask(t1)!;
        Assert.False(midTrace.WeaponRestored);
        Assert.Equal(2, midTrace.PreThrowCancelWeaponAudit!.TicksToFirearmEquipped);
        Assert.Null(midTrace.PreThrowCancelWeaponAudit.TicksToFirearmReady);
        Assert.Equal("OBSERVING_EQUIPPED_DEPLOYING", midTrace.PreThrowCancelWeaponAudit.FinalStatus);

        rt.CurrentServerTick = 1005;
        rt.WeaponSnap = new UtilityWeaponEquipSnapshot("weapon_ak47", 7, true, true, 1005, true, "OK");
        coord.OnTick(15.703f, 1005, null);
        Assert.True(midTrace.WeaponRestored);
        Assert.Equal(5, midTrace.PreThrowCancelWeaponAudit.TicksToFirearmReady);
        Assert.Equal(1005, midTrace.PreThrowCancelWeaponAudit.FirstFireOpportunityTick);
        Assert.Equal("CANCELLED_FIREARM_CONFIRMED", midTrace.PreThrowCancelWeaponAudit.FinalStatus);

        // 2) Timeout sem arma de fogo + autoridade nao-combate bloqueada
        rt.CurrentServerTick = 2000;
        rt.AuthorityAllowedNonCombat = false;
        rt.WeaponSnap = new UtilityWeaponEquipSnapshot("weapon_smokegrenade", 45, false, false, 2000, true, "OK");
        Assert.True(coord.TryEnqueueLineupTask(4, lineup, "UnitTestX7Timeout", out string t2, out _, out _, ignoreSectorCooldown: true));
        Assert.True(coord.CancelTaskForSlot(4, UtilityThrowRejectionReason.OUTSIDE_LINEUP_ORIGIN, "NavigationTimeout", restoreNav: false));
        rt.CurrentServerTick = 2096;
        coord.OnTick(31.7f, 2096, null);
        var t2Trace = coord.GetLatestTraceForTask(t2)!;
        Assert.False(t2Trace.PreThrowCancelWeaponAudit!.WeaponAuthorityAuthorized);
        Assert.Equal("CANCELLED_NO_FIREARM_CONFIRMED", t2Trace.PreThrowCancelWeaponAudit.FinalStatus);

        // 3) Morte durante observacao => CANCELLED_BOT_DEAD
        rt.CurrentServerTick = 3000;
        rt.AuthorityAllowedNonCombat = true;
        rt.Alive = true;
        Assert.True(coord.TryEnqueueLineupTask(5, lineup, "UnitTestX7Dead", out string t3, out _, out _, ignoreSectorCooldown: true));
        Assert.True(coord.CancelTaskForSlot(5, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "PlayerHurtDuringThrow", restoreNav: false));
        rt.Alive = false;
        rt.CurrentServerTick = 3002;
        coord.OnTick(46.9f, 3002, null);
        Assert.Equal("CANCELLED_BOT_DEAD", coord.GetLatestTraceForTask(t3)!.PreThrowCancelWeaponAudit!.FinalStatus);
    }

    private sealed class DummyThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = "TestBot"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot) { snapshot = default; return false; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = 45; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, BotControllerApi.IBotControllerApi api) { }
        public int CurrentServerTick => 640;
        public float CurrentServerTime => 10f;
    }
}
