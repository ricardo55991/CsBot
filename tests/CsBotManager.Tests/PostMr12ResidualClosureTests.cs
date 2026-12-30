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

public sealed class PostMr12ResidualClosureTests
{
    private sealed class FakeX7Runtime : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 10f;
        public int CurrentServerTick { get; set; } = 640;
        public long CurrentRoundId => 1;
        public bool Alive { get; set; } = true;
        public UtilityWeaponEquipSnapshot WeaponSnap { get; set; } =
            new("weapon_ak47", 7, true, false, 704, true, "OK");

        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        {
            botName = "X7Bot";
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
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) =>
            new(false, null, 0, 0, 0, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, BotControllerApi.IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex)
        {
            activeDefIndex = WeaponSnap.ActiveWeaponDef;
            return WeaponSnap.ActiveWeaponDef.HasValue;
        }
        public bool TryReadWeaponEquipSnapshot(int slot, out UtilityWeaponEquipSnapshot snapshot, bool isCombatEmergency = false)
        {
            snapshot = WeaponSnap;
            return true;
        }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private static NavMeshGraph LoadMirageNav()
    {
        var nav = NavMeshGraph.TryLoadForMap("de_mirage");
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void Mov01_OffAxisTeammate_DoesNotSuppressWallContactDetection_AheadTeammateStillSuppresses()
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
        var openRoute = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "open_722", "h_open_722", openingAreas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT_ROUTE") }, 500, 2000, 3000, 14000);
        var gA = new PositioningV4GlobalRoute(true, "", "ga", "gha", "cda", "spot_a", CanonicalSector.B, "stg_a", false, Array.Empty<string>(), 1200, 1.0, openRoute, openRoute, openRoute, 4000, 9000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gb", "ghb", "cdb", "spot_b", CanonicalSector.B, "stg_a", false, Array.Empty<string>(), 1200, 1.0, openRoute, openRoute, openRoute, 4000, 9000, 0);
        var sched = new SynchronizationSchedule(true, "SYNC", 0, 0, 0, 0, 4000, 0);
        var plan = new PositioningV4TeamPlan("plan_wall_side", "ph_ws", "pair_ws", "snap_ws", 1, "B", "B_EXECUTE", 7, "SUPPORT", gA, 10, "LURK", gB, sched);
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(101, true, true));

        // Cenario real R26: s=7 em [1232.1, 138.9, -166.6] empurrando -X contra parede (vel=0);
        // aliado s=10 em [1206.9, 106.9] (40.7u ao sul — NAO bloqueia o vetor -X!).
        coord.BotA!.NavAreaIndex = 4; // 722->724
        for (int t = 102; t <= 116; t++)
        {
            coord.BotA.LastSteerDirX = -1f;
            coord.BotA.LastSteerDirY = 0f;
            coord.BotA.LastNavProgressSample = new NavProgressSample(plan.PlanId, 1, 7, "722->724", 100.0, 0.0, 0.0, "OPENING_TRANSIT", 0.0, 0.2, NavProgressClassification.WORLD_BLOCK, "ZERO_PROGRESS");
            coord.EvaluateBotTick(
                7, t, 1232.1f, 138.9f, -166.6f, 0.0, "weapon_ak47", true,
                true, false, false, false, false, true, true, false,
                40.7, 0.0, nav: nav, currentNavAreaId: 722,
                velX: 0f, velY: 0f, velZ: 0f,
                nearestTeammateX: 1206.9, nearestTeammateY: 106.9);
        }
        Assert.True(coord.BotA.ConsecutivePhysicalWallContactTicks >= 12);
        Assert.NotNull(coord.BotA.RecentObstacle);

        // Quando o aliado esta diretamente A FRENTE (< 38u, dot > 0.55), reseta contato de parede (preserva yield!).
        coord.BotA.LastSteerDirX = -1f;
        coord.BotA.LastSteerDirY = 0f;
        coord.EvaluateBotTick(
            7, 117, 1232.1f, 138.9f, -166.6f, 0.0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false,
            25.0, 0.0, nav: nav, currentNavAreaId: 722,
            velX: 0f, velY: 0f, velZ: 0f,
            nearestTeammateX: 1207.1, nearestTeammateY: 138.9);
        Assert.Equal(0, coord.BotA.ConsecutivePhysicalWallContactTicks);
    }

    [Fact]
    public void Mov01_CertifiedTraversal_BackStepContour_BypassFlushBoxCorner()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        int[] areas = { 718, 719, 725, 723, 722, 724 };
        var route = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "r_722_724", "h_722_724", areas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT_ROUTE") }, 500, 2000, 3000, 14000);

        // Simula obstaculo solido X in [1200, 1216], Y >= 134: bot em [1232.1, 138.9] colado na face leste,
        // precisa recuar em +X/-Y (back-step) para contornar e entrar em 724.
        bool? BoxBlocked(float ax, float ay, float az, float bx, float by, float bz)
        {
            for (int i = 0; i <= 16; i++)
            {
                float t = i / 16f;
                float px = ax + (bx - ax) * t;
                float py = ay + (by - ay) * t;
                if (px >= 1196f && px <= 1220f && py >= 130f && py <= 165f)
                    return true;
            }
            return false;
        }

        var step = trav.EvaluateTraversal(
            nav, route, 4, 1232.1f, 138.9f, -166.6f, 722,
            tryTraceWall: BoxBlocked,
            recentObstacleMemory: new RecentObstacleMemory(1218f, 138.9f, 200),
            currentTick: 120);

        Assert.NotEqual(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED, step.State);
        Assert.False(BoxBlocked(1232.1f, 138.9f, -166.6f, step.TargetX, step.TargetY, step.TargetZ) == true);
    }

    [Fact]
    public void X7_ObserveWindow96Ticks_CoversRealCs2Draw_AndClassifiesRoundEndAndCooldown()
    {
        Assert.Equal(96, UtilityLineupTaskCoordinator.PreThrowCancelWeaponObserveMaxTicks);

        var rt = new FakeX7Runtime();
        var tracker = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, tracker, new FakeThrowRuntime());
        var catalog = new UtilityLineupCatalog();
        var coord = new UtilityLineupTaskCoordinator(throwCoord, tracker, catalog, null, rt);

        var lineup = new UtilityLineupEntry
        {
            LineupId = "test_smoke_x7_res",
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

        // Caso 1: AK-47 com deploy real de 64 ticks (1.00s) -> confirma READY_CONFIRMED antes de 96 ticks!
        rt.CurrentServerTick = 1000;
        rt.WeaponSnap = new("weapon_ak47", 7, true, false, 1064, true, "OK");
        Assert.True(coord.TryEnqueueLineupTask(1, lineup, "TestX7", out string tid1, out _, out _, ignoreSectorCooldown: true));
        coord.CancelTaskForSlot(1, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "CancelledByEnemyVisible", restoreNav: false, isLegitimateCancel: true);

        for (int t = 1001; t <= 1063; t++)
        {
            rt.CurrentServerTick = t;
            rt.WeaponSnap = new("weapon_ak47", 7, true, false, 1064, true, "OK");
            coord.OnTick(10f + (t - 1000) / 64f, t, null);
        }
        rt.CurrentServerTick = 1064;
        rt.WeaponSnap = new("weapon_ak47", 7, true, true, 1064, true, "OK");
        coord.OnTick(11f, 1064, null);

        // Caso 2: RoundEndReset com firearm equipada -> CANCELLED_ROUND_END_RESET imediato (nao NO_FIREARM_CONFIRMED!)
        rt.CurrentServerTick = 2000;
        rt.WeaponSnap = new("weapon_m4a1", 16, true, true, 1990, true, "OK");
        Assert.True(coord.TryEnqueueLineupTask(2, lineup, "TestX7Reset", out string tid2, out _, out _, ignoreSectorCooldown: true));
        coord.CancelTaskForSlot(2, UtilityThrowRejectionReason.OTHER, "RoundEndReset", restoreNav: false, isLegitimateCancel: true);

        // Caso 3: Reload de 186 ticks -> apos 96 ticks classifica ENGINE_DRAW_OR_RELOAD_PENDING (nao REAL_WEAPON_DEPLOY_BLOCK!)
        rt.CurrentServerTick = 3000;
        rt.WeaponSnap = new("weapon_m4a1", 16, true, false, 3186, true, "OK");
        Assert.True(coord.TryEnqueueLineupTask(3, lineup, "TestX7Reload", out string tid3, out _, out _, ignoreSectorCooldown: true));
        coord.CancelTaskForSlot(3, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "EnemyVisibleBeforeThrow", restoreNav: false, isLegitimateCancel: true);
        rt.CurrentServerTick = 3096;
        coord.OnTick(15f, 3096, null);

        var t1 = coord.GetLatestTraceForTask(tid1)!.PreThrowCancelWeaponAudit!;
        Assert.Equal("CANCELLED_FIREARM_CONFIRMED", t1.FinalStatus);
        Assert.Equal("READY_CONFIRMED", t1.DeployDelayClassification);
        Assert.Equal(64, t1.TicksToFirearmReady);

        var t2 = coord.GetLatestTraceForTask(tid2)!.PreThrowCancelWeaponAudit!;
        Assert.Equal("CANCELLED_ROUND_END_RESET", t2.FinalStatus);
        Assert.Equal("ROUND_END_RESET", t2.DeployDelayClassification);

        var t3 = coord.GetLatestTraceForTask(tid3)!.PreThrowCancelWeaponAudit!;
        Assert.Equal("CANCELLED_EQUIPPED_NOT_DEPLOYED", t3.FinalStatus);
        Assert.Equal("ENGINE_DRAW_OR_RELOAD_PENDING", t3.DeployDelayClassification);
        Assert.Equal(90, t3.PostCancelAttackTickDelta);

        // Caso 4 (P2): firearm->granada antes do tick 96 -> EXPIRED_WITHOUT_FRESH_FIREARM (nao mascara!)
        rt.CurrentServerTick = 4000;
        rt.WeaponSnap = new("weapon_ak47", 7, true, false, 4064, true, "OK");
        Assert.True(coord.TryEnqueueLineupTask(4, lineup, "TestX7SwapBack", out string tid4, out _, out _, ignoreSectorCooldown: true));
        coord.CancelTaskForSlot(4, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "EnemyVisibleBeforeThrow", restoreNav: false, isLegitimateCancel: true);
        rt.CurrentServerTick = 4010;
        coord.OnTick(16f, 4010, null);
        Assert.Equal("OBSERVING_EQUIPPED_DEPLOYING", coord.GetLatestTraceForTask(tid4)!.PreThrowCancelWeaponAudit!.FinalStatus);
        rt.CurrentServerTick = 4096;
        rt.WeaponSnap = new("weapon_smokegrenade", 45, false, false, 4120, true, "OK");
        coord.OnTick(17.5f, 4096, null);
        var t4 = coord.GetLatestTraceForTask(tid4)!.PreThrowCancelWeaponAudit!;
        Assert.Equal("CANCELLED_NO_FIREARM_CONFIRMED", t4.FinalStatus);
        Assert.Equal("EXPIRED_WITHOUT_FRESH_FIREARM", t4.DeployDelayClassification);

        // Caso 5 (P2): ResetForRound() drena OBSERVING_EQUIPPED_DEPLOYING -> CANCELLED_ROUND_END_RESET
        rt.CurrentServerTick = 5000;
        rt.WeaponSnap = new("weapon_awp", 9, true, false, 5081, true, "OK");
        Assert.True(coord.TryEnqueueLineupTask(5, lineup, "TestX7Drain", out string tid5, out _, out _, ignoreSectorCooldown: true));
        coord.CancelTaskForSlot(5, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "CancelledByEnemyVisible", restoreNav: false, isLegitimateCancel: true);
        rt.CurrentServerTick = 5005;
        coord.OnTick(18f, 5005, null);
        Assert.Equal("OBSERVING_EQUIPPED_DEPLOYING", coord.GetLatestTraceForTask(tid5)!.PreThrowCancelWeaponAudit!.FinalStatus);
        coord.ResetForRound();
        var t5 = coord.GetLatestTraceForTask(tid5)!.PreThrowCancelWeaponAudit!;
        Assert.Equal("CANCELLED_ROUND_END_RESET", t5.FinalStatus);
        Assert.Equal("ROUND_END_RESET", t5.DeployDelayClassification);
    }

    private sealed class FakeThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = "B"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot) { snapshot = default; return false; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = 45; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, BotControllerApi.IBotControllerApi api) { }
        public int CurrentServerTick => 1000;
        public float CurrentServerTime => 10f;
    }

    [Fact]
    public void Perf10_RoundStartTransitionSpike_DoesNotConsumeLiveRoundAutoWindow()
    {
        Assert.Equal(1024, LatencyAlertCorrelationBuffer.RingCapacity);
        Assert.Equal(32, LatencyAlertCorrelationBuffer.MaxWindowsPerMatch);
        Assert.Equal(24, LatencyAlertCorrelationBuffer.MaxAutoWindowsPerMatch);
        Assert.Equal(8, LatencyAlertCorrelationBuffer.ReservedManualWindows);
        Assert.Equal(1, LatencyAlertCorrelationBuffer.MaxAutoWindowsPerRound);

        string tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_perf10_rs_{Guid.NewGuid():N}");
        try
        {
            using var buf = new LatencyAlertCorrelationBuffer(tmpDir, "match_rs_test");
            // Spike durante warmup/pausa (allowAutoTrigger=false) NAO infla RoundStartTransitionSpikes
            buf.RecordTick(1, 500, 250.0, 9.2, 1.0, 0.5, 0.5, 6.0, 3.0, 0, 0, 0, 4.0, 10, allowAutoTrigger: false, isRoundStartTransition: true);
            Assert.Equal(0, buf.RoundStartTransitionSpikes);
            Assert.Equal(0, buf.AutoWindowsTriggered);

            // Spike de EventRoundStart (250ms, isRoundStartTransition=true) -> contabilizado, NAO consome janela do round!
            buf.RecordTick(2, 1000, 250.0, 9.2, 1.0, 0.5, 0.5, 6.0, 3.0, 0, 0, 0, 4.0, 10, allowAutoTrigger: true, isRoundStartTransition: true);
            Assert.Equal(1, buf.RoundStartTransitionSpikes);
            Assert.Equal(0, buf.AutoWindowsTriggered);

            // Spike real em combate vivo no mesmo round 2 -> DEVE consumir a janela automatica do round!
            buf.RecordTick(2, 1500, 48.0, 18.5, 2.0, 1.0, 1.0, 10.0, 4.0, 0, 0, 0, 6.0, 8, allowAutoTrigger: true, isRoundStartTransition: false);
            Assert.Equal(1, buf.AutoWindowsTriggered);
            Assert.Equal(1, buf.AutoRoundsCoveredCount);
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }
}
