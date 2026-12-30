using System;
using System.IO;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

public class Wave4_4PortalClosureTests
{
    private static NavMeshGraph LoadMirageNav()
    {
        string path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        return NavMeshGraph.LoadFromFile(path);
    }

    private static PositioningV4PhaseRoute MakeRoute(int[] areas, PositioningV4Waypoint[]? wps = null) =>
        new(
            PhaseName: "OPENING_TRANSIT",
            PhaseRouteId: "w44_test_route",
            PhaseRouteHash: "w44test",
            NavAreas: areas,
            Waypoints: wps ?? Array.Empty<PositioningV4Waypoint>(),
            NavLengthUnits: 400.0,
            DurationP50Ms: 2000.0,
            DurationP95Ms: 2500.0,
            DeadlineMs: 14000.0);

    private static double Dist2D(double x1, double y1, double x2, double y2) =>
        Math.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));

    [Fact]
    public void Case1_611To693_BlockerAhead_SelectsTangentialBypassAwayFromBlockerAndMinSeparation()
    {
        var nav = LoadMirageNav();
        var steering = new PositioningV4CorridorSteeringController();
        var route = MakeRoute(new[] { 611, 693, 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 693, string.Empty) });

        // Reproducao exata de R05 s6 (slot 6 em -903.9, 576.0, -81.8; Kragor slot 1 em -936.0, 563.0)
        var rec = steering.SelectTopologicalRecoveryNode(
            nav, route, currentAreaIndex: 0, attemptIndex: 1,
            botX: -903.9f, botY: 576.0f, botZ: -81.8f,
            tryTraceWall: (_, _, _, _, _, _) => false,
            blockerX: -936.0f, blockerY: 563.0f);

        Assert.True(rec.Valid);
        Assert.False(rec.BehindCompletedPortal);
        Assert.Equal("TANGENTIAL_OBSTACLE_BYPASS", rec.NodeStrategy);
        double dBot = Dist2D(rec.TargetX, rec.TargetY, -903.9, 576.0);
        double dBlk = Dist2D(rec.TargetX, rec.TargetY, -936.0, 563.0);
        Assert.True(dBot >= PositioningV4CorridorSteeringController.MinRecoverySeparationFromBotUnits - 0.1, $"dBot={dBot:F1}");
        Assert.True(dBlk >= PositioningV4CorridorSteeringController.MinBlockerEndpointRejectUnits - 0.1, $"dBlk={dBlk:F1}");
    }

    [Fact]
    public void Case2_960To962_StuckNearPortalMidpoint_SelectsDistantBypassAndNeverSelfCancelsSameTick()
    {
        var nav = LoadMirageNav();
        var steering = new PositioningV4CorridorSteeringController();
        var route = MakeRoute(
            new[] { 960, 962, 1068 },
            new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 962, string.Empty) });

        // Reproducao exata de R06 s6 (travado em 750.1, -1146.8, -258.2, a 13.9u do midpoint de 960->962, sem raytrace positivo)
        var rec = steering.SelectTopologicalRecoveryNode(
            nav, route, currentAreaIndex: 0, attemptIndex: 1,
            botX: 750.1f, botY: -1146.8f, botZ: -258.2f,
            tryTraceWall: (_, _, _, _, _, _) => false);

        Assert.True(rec.Valid);
        Assert.False(rec.BehindCompletedPortal);
        double dBot = Dist2D(rec.TargetX, rec.TargetY, 750.1, -1146.8);
        Assert.True(dBot >= PositioningV4CorridorSteeringController.MinRecoverySeparationFromBotUnits - 0.1,
            $"Expected recovery target >= 28u from bot, got {dBot:F1} ({rec.NodeStrategy})");

        // Simula via coordenador: mantem recovery ativa por >= 8 ticks e nao autodestroi no mesmo tick de criacao!
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true
        };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var finRoute = MakeRoute(new[] { 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 1068, string.Empty) });
        var stgRoute = MakeRoute(new[] { 962, 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 962, string.Empty) });
        var gA = new PositioningV4GlobalRoute(true, "", "gid_a", "gh_a", "cd_a", "spot_a", CanonicalSector.A, "stg_a", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gid_b", "gh_b", "cd_b", "spot_b", CanonicalSector.A, "stg_b", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var sched = new SynchronizationSchedule(true, "TEST", 0, 0, 0, 0, 4000, 0);
        var plan = new PositioningV4TeamPlan("w44_c2", "h1", "p1", "s1", 6, "A", "A_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, sched);
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));

        V4BotTickCommand lastCmd = default!;
        for (int t = 101; t <= 165; t++)
        {
            lastCmd = coord.EvaluateBotTick(
                botSlot: 6, tick: t,
                x: 750.1f, y: -1146.8f, z: -258.2f, speed2D: 0.0,
                activeWeapon: "weapon_mac10", weaponDeployReady: true,
                isAlive: true, enemyVisible: false, hasContact: false, tookDamage: false, criticalSound: false,
                c4Valid: true, objectiveValid: true, plantIntent: false,
                nearestTeammateDistU: 500.0, nearestTeammateSpeedUps: 200.0,
                nav: nav, currentNavAreaId: 960,
                activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true);
        }

        Assert.True(lastCmd.V4Controlling);
        Assert.NotNull(coord.BotA);
        Assert.True(coord.BotA!.ActiveRecoveryUntilTick >= 165,
            $"Recovery self-cancelled prematurely! Until={coord.BotA.ActiveRecoveryUntilTick} Strategy={coord.BotA.ActiveRecoveryStrategy}");
        Assert.NotEqual("NONE", coord.BotA.ActiveRecoveryStrategy);
        double targetSep = Dist2D(coord.BotA.ActiveRecoveryX, coord.BotA.ActiveRecoveryY, 750.1, -1146.8);
        Assert.True(targetSep >= PositioningV4CorridorSteeringController.MinRecoverySeparationFromBotUnits - 0.1, $"targetSep={targetSep:F1}");
    }

    [Fact]
    public void Case3_743To783_StaticTeammateBlockingCorridor_BypassesLaterallyWithClearance()
    {
        var nav = LoadMirageNav();
        var steering = new PositioningV4CorridorSteeringController();
        var route = MakeRoute(new[] { 743, 783, 789 }, new[] { new PositioningV4Waypoint(1121.4f, 279.5f, -250.5f, 783, string.Empty) });

        // Reproducao exata de R17 s9 (slot 9 em 1137.0, 243.2, -238.5; Mordecai slot 3 parado em 1142.0, 275.0)
        var rec = steering.SelectTopologicalRecoveryNode(
            nav, route, currentAreaIndex: 0, attemptIndex: 1,
            botX: 1137.0f, botY: 243.2f, botZ: -238.5f,
            tryTraceWall: (_, _, _, _, _, _) => false,
            blockerX: 1142.0f, blockerY: 275.0f);

        Assert.True(rec.Valid);
        Assert.False(rec.BehindCompletedPortal);
        Assert.Equal("TANGENTIAL_OBSTACLE_BYPASS", rec.NodeStrategy);
        double dBot = Dist2D(rec.TargetX, rec.TargetY, 1137.0, 243.2);
        double dBlk = Dist2D(rec.TargetX, rec.TargetY, 1142.0, 275.0);
        Assert.True(dBot >= PositioningV4CorridorSteeringController.MinRecoverySeparationFromBotUnits - 0.1, $"dBot={dBot:F1}");
        Assert.True(dBlk >= PositioningV4CorridorSteeringController.MinBlockerEndpointRejectUnits - 0.1, $"dBlk={dBlk:F1}");
    }

    [Fact]
    public void Invariants_RecoveryCapsAndThresholds_Preserved()
    {
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
        Assert.Equal(38, PositioningV4StuckAndRecoveryController.MaxBodyBlockYieldTicks);
        Assert.Equal(64, PositioningV4StuckAndRecoveryController.StuckContinuousTicksThreshold);
    }

    [Fact]
    public void Recovery_TraceNullOrAllBlocked_FailsClosedWithoutCrossingWall()
    {
        var nav = LoadMirageNav();
        var steering = new PositioningV4CorridorSteeringController();
        var route = MakeRoute(new[] { 960, 962, 1068 });

        var recNull = steering.SelectTopologicalRecoveryNode(
            nav, route, 0, 1, 750.1f, -1146.8f, -258.2f,
            tryTraceWall: (_, _, _, _, _, _) => null);
        Assert.False(recNull.Valid);
        Assert.Equal("NO_VALID_RECOVERY_NODE", recNull.NodeStrategy);

        var recWall = steering.SelectTopologicalRecoveryNode(
            nav, route, 0, 1, 750.1f, -1146.8f, -258.2f,
            tryTraceWall: (_, _, _, _, _, _) => true);
        Assert.False(recWall.Valid);
        Assert.Equal("NO_VALID_RECOVERY_NODE", recWall.NodeStrategy);
    }

    [Fact]
    public void Recovery_BlockerVeryCloseUnder26u_StillFindsEscapeVectorAwayFromBlocker()
    {
        var nav = LoadMirageNav();
        var steering = new PositioningV4CorridorSteeringController();
        var route = MakeRoute(new[] { 743, 783, 789 }, new[] { new PositioningV4Waypoint(1121.4f, 279.5f, -250.5f, 783, string.Empty) });

        // Bots colados a 16u (< 26u)
        var rec = steering.SelectTopologicalRecoveryNode(
            nav, route, 0, 1, 1137.0f, 243.2f, -238.5f,
            tryTraceWall: (_, _, _, _, _, _) => false,
            blockerX: 1137.0f, blockerY: 259.2f);
        Assert.True(rec.Valid);
        Assert.Equal("TANGENTIAL_OBSTACLE_BYPASS", rec.NodeStrategy);
        double dBlk = Dist2D(rec.TargetX, rec.TargetY, 1137.0, 259.2);
        Assert.True(dBlk > 20.0, $"Expected escape away from close blocker, got dBlk={dBlk:F1}");
    }

    [Fact]
    public void Recovery_Exact48TickCapInclusive_IsEnforced()
    {
        var nav = LoadMirageNav();
        var route = MakeRoute(new[] { 960, 962, 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 962, string.Empty) });
        var stgRoute = MakeRoute(new[] { 962, 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 962, string.Empty) });
        var finRoute = MakeRoute(new[] { 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 1068, string.Empty) });
        var gA = new PositioningV4GlobalRoute(true, "", "gid_a", "gh_a", "cd_a", "spot_a", CanonicalSector.A, "stg_a", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gid_b", "gh_b", "cd_b", "spot_b", CanonicalSector.A, "stg_b", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var flags = new PositioningV4FeatureFlags { PositioningV4Enabled = true, PositioningV4FullRouteExecutionEnabled = true, PositioningV4TrTwoBotEnabled = true };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var plan = new PositioningV4TeamPlan("w44_cap", "h1", "p1", "s1", 6, "A", "A_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, new SynchronizationSchedule(true, "T", 0, 0, 0, 0, 4000, 0));
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));

        for (int t = 101; t <= 165; t++)
        {
            coord.EvaluateBotTick(6, t, 750.1f, -1146.8f, -258.2f, 0.0, "weapon_mac10", true, true, false, false, false, false, true, true, false, 500.0, 200.0, nav: nav, currentNavAreaId: 960, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true);
        }
        Assert.Equal(47, coord.BotA!.ActiveRecoveryUntilTick - coord.BotA.ActiveRecoveryStartTick);
    }

    [Fact]
    public void Case4_611To693_ElevatedBotAboveFloor_FloorRefTraceFindsValidRecoveryAndBlocksStepUpWithCloseTeammate()
    {
        var nav = LoadMirageNav();
        var steering = new PositioningV4CorridorSteeringController();
        var route = MakeRoute(new[] { 611, 693, 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 693, string.Empty) });

        // Simula verga/teto em Z > -20: trace acima de -20 retorna true (parede), abaixo retorna false (livre)
        bool? CeilingTrace(float ax, float ay, float az, float bx, float by, float bz) =>
            (az > -20.0f || bz > -20.0f);

        var rec = steering.SelectTopologicalRecoveryNode(
            nav, route, currentAreaIndex: 0, attemptIndex: 1,
            botX: -959.9f, botY: 549.7f, botZ: -25.9f,
            tryTraceWall: CeilingTrace);
        Assert.True(rec.Valid);
        Assert.False(rec.BehindCompletedPortal);

        // Continua fail-closed se todas as alturas retornarem null ou true
        Assert.False(steering.SelectTopologicalRecoveryNode(nav, route, 0, 1, -959.9f, 549.7f, -25.9f, (_, _, _, _, _, _) => null).Valid);
        Assert.False(steering.SelectTopologicalRecoveryNode(nav, route, 0, 1, -959.9f, 549.7f, -25.9f, (_, _, _, _, _, _) => true).Valid);

        // Nao autoriza stepUpJump quando ha aliado proximo (< 44u)
        var flags = new PositioningV4FeatureFlags { PositioningV4Enabled = true, PositioningV4FullRouteExecutionEnabled = true, PositioningV4TrTwoBotEnabled = true };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var stgRoute = MakeRoute(new[] { 693, 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 693, string.Empty) });
        var finRoute = MakeRoute(new[] { 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 704, string.Empty) });
        var gA = new PositioningV4GlobalRoute(true, "", "gid_a", "gh_a", "cd_a", "spot_a", CanonicalSector.B, "stg_a", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gid_b", "gh_b", "cd_b", "spot_b", CanonicalSector.B, "stg_b", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var plan = new PositioningV4TeamPlan("w44_c4", "h1", "p1", "s1", 6, "B", "B_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, new SynchronizationSchedule(true, "T", 0, 0, 0, 0, 4000, 0));
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));

        // 1) Aliado diretamente a frente (< 38u, dot > 0.55): NAO autoriza stepUpJump
        var cmdAhead = coord.EvaluateBotTick(
            6, 101, -936.0f, 562.4f, -81.6f, 0.0, "weapon_mac10", true, true, false, false, false, false, true, true, false,
            nearestTeammateDistU: 16.0, nearestTeammateSpeedUps: 0.0,
            nav: nav, currentNavAreaId: 611, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true,
            nearestTeammateX: -952.0, nearestTeammateY: 562.4);
        Assert.False(cmdAhead.RequestStepUpJump);

        // 2) Aliado lateral (< 38u, dot <= 0.55): guarda direcional NAO bloqueia salto legitimo sobre o degrau
        coord.BotA!.ActiveRecoveryStartTick = 95;
        coord.BotA.ActiveRecoveryUntilTick = 140;
        coord.BotA.ActiveRecoveryX = -962.0f;
        coord.BotA.ActiveRecoveryY = 562.4f;
        coord.BotA.ActiveRecoveryZ = -70.0f;
        coord.BotA.ActiveRecoveryStrategy = "TANGENTIAL_OBSTACLE_BYPASS:area_693";
        coord.BotA.LastStepUpJumpTick = -999;
        var cmdRecSide = coord.EvaluateBotTick(
            6, 103, -936.0f, 562.4f, -81.6f, 0.0, "weapon_mac10", true, true, false, false, false, false, true, true, false,
            nearestTeammateDistU: 23.6, nearestTeammateSpeedUps: 0.0,
            nav: nav, currentNavAreaId: 611, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true,
            nearestTeammateX: -936.0, nearestTeammateY: 586.0);
        Assert.True(cmdRecSide.RequestStepUpJump);
    }

    [Fact]
    public void Case5_960To962_StalledBypass_SubProbesChangeDirectionWithinSame48TickCap()
    {
        var nav = LoadMirageNav();
        var route = MakeRoute(new[] { 960, 962, 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 962, string.Empty) });
        var stgRoute = MakeRoute(new[] { 962, 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 962, string.Empty) });
        var finRoute = MakeRoute(new[] { 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 1068, string.Empty) });
        var gA = new PositioningV4GlobalRoute(true, "", "gid_a", "gh_a", "cd_a", "spot_a", CanonicalSector.A, "stg_a", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gid_b", "gh_b", "cd_b", "spot_b", CanonicalSector.A, "stg_b", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var flags = new PositioningV4FeatureFlags { PositioningV4Enabled = true, PositioningV4FullRouteExecutionEnabled = true, PositioningV4TrTwoBotEnabled = true };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var plan = new PositioningV4TeamPlan("w44_c5", "h1", "p1", "s1", 6, "A", "A_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, new SynchronizationSchedule(true, "T", 0, 0, 0, 0, 4000, 0));
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));

        float bx = 750.1f, by = -1146.8f, bz = -258.2f;
        int startTick = -1, untilTick = -1;
        double d0x = 0, d0y = 0, d1x = 0, d1y = 0;
        bool sawP1 = false, sawP2 = false;

        for (int t = 101; t <= 210; t++)
        {
            coord.EvaluateBotTick(6, t, bx, by, bz, 0.0, "weapon_mac10", true, true, false, false, false, false, true, true, false,
                500.0, 200.0, nav: nav, currentNavAreaId: 960, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true);
            var st = coord.BotA!;
            if (st.ActiveRecoveryStartTick >= 0 && startTick < 0)
            {
                startTick = st.ActiveRecoveryStartTick;
                untilTick = st.ActiveRecoveryUntilTick;
                double l0 = Math.Sqrt((st.ActiveRecoveryX - bx) * (st.ActiveRecoveryX - bx) + (st.ActiveRecoveryY - by) * (st.ActiveRecoveryY - by));
                d0x = (st.ActiveRecoveryX - bx) / l0;
                d0y = (st.ActiveRecoveryY - by) / l0;
            }
            if (st.ActiveRecoverySubProbe == 1 && !sawP1)
            {
                sawP1 = true;
                double l1 = Math.Sqrt((st.ActiveRecoveryX - bx) * (st.ActiveRecoveryX - bx) + (st.ActiveRecoveryY - by) * (st.ActiveRecoveryY - by));
                d1x = (st.ActiveRecoveryX - bx) / l1;
                d1y = (st.ActiveRecoveryY - by) / l1;
                Assert.Equal(untilTick, st.ActiveRecoveryUntilTick);
                Assert.Equal(startTick, st.ActiveRecoveryStartTick);
            }
            if (st.ActiveRecoverySubProbe == 2 && !sawP2)
            {
                sawP2 = true;
                Assert.Equal(untilTick, st.ActiveRecoveryUntilTick);
                Assert.Equal(startTick, st.ActiveRecoveryStartTick);
            }
        }

        Assert.True(startTick >= 0);
        Assert.Equal(47, untilTick - startTick);
        Assert.True(sawP1, "Expected subProbe=1 after 10 stalled ticks");
        Assert.True(sawP2, "Expected subProbe=2 after another 10 stalled ticks");
        double dot01 = d0x * d1x + d0y * d1y;
        Assert.True(dot01 < 0.35, $"Expected subProbe=1 direction diversity dot < 0.35, got {dot01:F3}");
    }

    [Fact]
    public void Case6_743To783_TangentialBypass_DoesNotEarlyCancelWhileBlockerStillClose()
    {
        var nav = LoadMirageNav();
        var route = MakeRoute(new[] { 743, 783, 789 }, new[] { new PositioningV4Waypoint(1121.4f, 279.5f, -250.5f, 783, string.Empty) });
        var stgRoute = MakeRoute(new[] { 783, 789 }, new[] { new PositioningV4Waypoint(1121.4f, 279.5f, -250.5f, 783, string.Empty) });
        var finRoute = MakeRoute(new[] { 789 }, new[] { new PositioningV4Waypoint(1121.4f, 279.5f, -250.5f, 789, string.Empty) });
        var gA = new PositioningV4GlobalRoute(true, "", "gid_a", "gh_a", "cd_a", "spot_a", CanonicalSector.B, "stg_a", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gid_b", "gh_b", "cd_b", "spot_b", CanonicalSector.B, "stg_b", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var flags = new PositioningV4FeatureFlags { PositioningV4Enabled = true, PositioningV4FullRouteExecutionEnabled = true, PositioningV4TrTwoBotEnabled = true };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var plan = new PositioningV4TeamPlan("w44_c6", "h1", "p1", "s1", 6, "B", "B_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, new SynchronizationSchedule(true, "T", 0, 0, 0, 0, 4000, 0));
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));

        // Dispara recovery em (1135.7, 243.0, -238.4) com bloqueador lento em (1142.0, 275.0)
        int t = 101;
        while (coord.BotA!.ActiveRecoveryStartTick < 0 && t < 250)
        {
            coord.EvaluateBotTick(6, t, 1135.7f, 243.0f, -238.4f, 0.0, "weapon_mac10", true, true, false, false, false, false, true, true, false,
                nearestTeammateDistU: 32.6, nearestTeammateSpeedUps: 0.0,
                nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true,
                nearestTeammateX: 1142.0, nearestTeammateY: 275.0);
            t++;
        }
        Assert.True(coord.BotA!.ActiveRecoveryStartTick >= 0);
        float rx = coord.BotA.ActiveRecoveryX;
        float ry = coord.BotA.ActiveRecoveryY;
        float ox = coord.BotA.ActiveRecoveryOriginX;
        float oy = coord.BotA.ActiveRecoveryOriginY;
        int start = coord.BotA.ActiveRecoveryStartTick;

        // Simula movimento de apenas 18u em direcao ao alvo ainda com bloqueador proximo (< 52u): NAO deve cancelar!
        double len = Math.Sqrt((rx - ox) * (rx - ox) + (ry - oy) * (ry - oy));
        float px18 = (float)(ox + (rx - ox) / len * 18.0);
        float py18 = (float)(oy + (ry - oy) / len * 18.0);
        coord.EvaluateBotTick(6, Math.Max(t, start + 10), px18, py18, -238.4f, 140.0, "weapon_mac10", true, true, false, false, false, false, true, true, false,
            nearestTeammateDistU: 38.0, nearestTeammateSpeedUps: 0.0,
            nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true,
            nearestTeammateX: 1142.0, nearestTeammateY: 275.0);
        Assert.True(coord.BotA.ActiveRecoveryUntilTick >= Math.Max(t, start + 10), "Tangential bypass cancelled prematurely at 18u with close blocker!");

        // Chegar perto do alvo (dist <= 12u) e afastado >= 26u da origem com bloqueador afastado (>= 52u): cancela limpo
        coord.EvaluateBotTick(6, Math.Max(t + 1, start + 11), rx, ry, -238.4f, 140.0, "weapon_mac10", true, true, false, false, false, false, true, true, false,
            nearestTeammateDistU: 80.0, nearestTeammateSpeedUps: 0.0,
            nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true);
        Assert.Equal(-1, coord.BotA.ActiveRecoveryUntilTick);
    }

    [Fact]
    public void Case7_StagingToFinalHandoff_AndSubProbe2RetreatBlocked_CleanStateAndNoRegression()
    {
        var nav = LoadMirageNav();
        var steering = new PositioningV4CorridorSteeringController();
        var route960 = MakeRoute(new[] { 960, 962, 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 962, string.Empty) });

        // M2: subProbe=2 com recuo bloqueado NAO pode regredir para p0 (dot < 0.35!)
        var p0 = steering.SelectTopologicalRecoveryNode(nav, route960, 0, 1, 750.1f, -1146.8f, -258.2f, (_, _, _, _, _, _) => false);
        Assert.True(p0.Valid);
        double d0x = p0.TargetX - 750.1, d0y = p0.TargetY - (-1146.8);
        double l0 = Math.Sqrt(d0x * d0x + d0y * d0y);
        d0x /= l0; d0y /= l0;
        var p2BlockedRetreat = steering.SelectTopologicalRecoveryNode(
            nav, route960, 0, 1, 750.1f, -1146.8f, -258.2f,
            tryTraceWall: (ax, ay, az, bx, by, bz) => bx > 755.0f && by > -1140.0f,
            subProbe: 2, failedDirX: 0.0, failedDirY: -1.0, avoidDirX2: d0x, avoidDirY2: d0y);
        if (p2BlockedRetreat.Valid)
        {
            double d2x = p2BlockedRetreat.TargetX - 750.1, d2y = p2BlockedRetreat.TargetY - (-1146.8);
            double l2 = Math.Sqrt(d2x * d2x + d2y * d2y);
            double dot02 = d0x * (d2x / l2) + d0y * (d2y / l2);
            Assert.True(dot02 < 0.35, $"subProbe=2 regressed to p0! dot={dot02:F3}");
        }

        // H1: transicao STAGING_APPROACH -> STAGING_READY -> FINAL_APPROACH_V3 limpa ActiveRecovery*
        var stgRoute = MakeRoute(new[] { 962, 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 962, string.Empty) });
        var finRoute = MakeRoute(new[] { 1068 }, new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 1068, string.Empty) });
        var gA = new PositioningV4GlobalRoute(true, "", "gid_a", "gh_a", "cd_a", "spot_a", CanonicalSector.A, "stg_a", false, Array.Empty<string>(), 800.0, 1.0, route960, stgRoute, finRoute, 4000, 5000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gid_b", "gh_b", "cd_b", "spot_b", CanonicalSector.A, "stg_b", false, Array.Empty<string>(), 800.0, 1.0, route960, stgRoute, finRoute, 4000, 5000, 0);
        var flags = new PositioningV4FeatureFlags { PositioningV4Enabled = true, PositioningV4FullRouteExecutionEnabled = true, PositioningV4TrTwoBotEnabled = true };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var plan = new PositioningV4TeamPlan("w44_c7", "h1", "p1", "s1", 6, "A", "A_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, new SynchronizationSchedule(true, "T", 0, 0, 0, 0, 4000, 0));
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));
        coord.Lifecycle.TryTransitionTo(PositioningV4ExecutionPhase.STAGING_APPROACH, "TEST_SETUP", 101);
        // Estabiliza FSM de arma (3 ticks) antes da transicao para STAGING_READY
        for (int t = 101; t <= 104; t++)
        {
            coord.EvaluateBotTick(6, t, 733.2f, -1174.4f, -256.5f, 0.0, "weapon_mac10", true, true, false, false, false, false, true, true, false,
                500.0, 200.0, nav: nav, currentNavAreaId: 962, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true);
        }
        coord.BotA!.Phase = PositioningV4ExecutionPhase.STAGING_APPROACH;
        coord.BotA.NavAreaIndex = stgRoute.NavAreas.Length - 1;
        coord.BotA.ActiveRecoveryStartTick = 90;
        coord.BotA.ActiveRecoveryUntilTick = 140;
        coord.BotA.ActiveRecoveryStrategy = "TANGENTIAL_OBSTACLE_BYPASS:area_962";
        coord.BotA.ActiveRecoveryStalledTicks = 7;
        coord.BotA.ActiveRecoverySubProbe = 1;
        coord.BotA.ActiveRecoveryOrigDirX = 1.0;
        coord.BotA.ActiveRecoveryOrigDirY = 0.0;
        coord.BotB!.Phase = PositioningV4ExecutionPhase.STAGING_READY;
        coord.BotB.LastPrimaryReady = true;
        coord.BotB.ActiveRecoveryStartTick = 92;
        coord.BotB.ActiveRecoveryUntilTick = 142;
        coord.BotB.ActiveRecoveryStrategy = "STALE_B";
        coord.BotB.ActiveRecoveryStalledTicks = 5;
        coord.BotB.ActiveRecoverySubProbe = 2;

        coord.EvaluateBotTick(6, 105, 733.2f, -1174.4f, -256.5f, 0.0, "weapon_mac10", true, true, false, false, false, false, true, true, false,
            500.0, 200.0, nav: nav, currentNavAreaId: 1068, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true);
        Assert.NotNull(coord.BotA);
        Assert.Equal(-1, coord.BotA!.ActiveRecoveryUntilTick);
        Assert.Equal(-1, coord.BotA.ActiveRecoveryStartTick);
        Assert.Equal("NONE", coord.BotA.ActiveRecoveryStrategy);
        Assert.Equal(0, coord.BotA.ActiveRecoveryStalledTicks);
        Assert.Equal(0, coord.BotA.ActiveRecoverySubProbe);
        Assert.True(double.IsNaN(coord.BotA.ActiveRecoveryOrigDirX));
        Assert.True(double.IsNaN(coord.BotA.ActiveRecoveryOrigDirY));
        Assert.Equal(-1, coord.BotB.ActiveRecoveryUntilTick);
        Assert.Equal("NONE", coord.BotB.ActiveRecoveryStrategy);
        Assert.Equal(0, coord.BotB.ActiveRecoveryStalledTicks);
        Assert.Equal(0, coord.BotB.ActiveRecoverySubProbe);
        Assert.Equal(double.MaxValue, coord.BotA.ActiveRecoveryBestDistToTarget);
    }

    [Fact]
    public void Case8_PinnedOscillationDuringRecovery_TriggersSubProbeWithinSame48TickCap()
    {
        var nav = LoadMirageNav();
        var route = MakeRoute(new[] { 611, 693, 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 693, string.Empty) });
        var stgRoute = MakeRoute(new[] { 693, 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 693, string.Empty) });
        var finRoute = MakeRoute(new[] { 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 704, string.Empty) });
        var gA = new PositioningV4GlobalRoute(true, "", "gid_a", "gh_a", "cd_a", "spot_a", CanonicalSector.B, "stg_a", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gid_b", "gh_b", "cd_b", "spot_b", CanonicalSector.B, "stg_b", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var flags = new PositioningV4FeatureFlags { PositioningV4Enabled = true, PositioningV4FullRouteExecutionEnabled = true, PositioningV4TrTwoBotEnabled = true };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var plan = new PositioningV4TeamPlan("w44_c8", "h1", "p1", "s1", 6, "B", "B_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, new SynchronizationSchedule(true, "T", 0, 0, 0, 0, 4000, 0));
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));

        coord.BotA!.ActiveRecoveryStartTick = 100;
        coord.BotA.ActiveRecoveryUntilTick = 147;
        coord.BotA.ActiveRecoveryOriginX = -935.9f;
        coord.BotA.ActiveRecoveryOriginY = 550.8f;
        coord.BotA.ActiveRecoveryX = -962.0f;
        coord.BotA.ActiveRecoveryY = 585.0f;
        coord.BotA.ActiveRecoveryZ = -76.0f;
        coord.BotA.ActiveRecoveryStrategy = "TANGENTIAL_OBSTACLE_BYPASS:area_611";
        coord.BotA.ActiveRecoveryBestDistToTarget = 26.1;

        bool sawP1 = false;
        for (int t = 101; t <= 120; t++)
        {
            float py = (t % 2 == 0) ? 583.0f : 589.0f;
            coord.EvaluateBotTick(6, t, -935.9f, py, -81.6f, 80.0, "weapon_mac10", true, true, false, false, false, false, true, true, false,
                nearestTeammateDistU: 23.0, nearestTeammateSpeedUps: 0.0,
                nav: nav, currentNavAreaId: 611, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true,
                nearestTeammateX: -936.0, nearestTeammateY: 563.0);
            if (coord.BotA.ActiveRecoverySubProbe >= 1)
            {
                sawP1 = true;
                Assert.Equal(147, coord.BotA.ActiveRecoveryUntilTick);
                Assert.Equal(100, coord.BotA.ActiveRecoveryStartTick);
                break;
            }
        }
        Assert.True(sawP1, "Expected pinned oscillation with stepDisp>0.35 to trigger subProbe=1 without extending cap");
    }

    [Fact]
    public void Case9_LateralSlidingAgainstPermissibleStep_AuthorizesSingleStepUpJumpWhenTeammateNotAhead()
    {
        var nav = LoadMirageNav();
        var route = MakeRoute(new[] { 611, 693, 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 693, string.Empty) });
        var stgRoute = MakeRoute(new[] { 693, 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 693, string.Empty) });
        var finRoute = MakeRoute(new[] { 704 }, new[] { new PositioningV4Waypoint(-965.5f, 563.8f, -76.0f, 704, string.Empty) });
        var gA = new PositioningV4GlobalRoute(true, "", "gid_a", "gh_a", "cd_a", "spot_a", CanonicalSector.B, "stg_a", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gid_b", "gh_b", "cd_b", "spot_b", CanonicalSector.B, "stg_b", false, Array.Empty<string>(), 800.0, 1.0, route, stgRoute, finRoute, 4000, 5000, 0);
        var flags = new PositioningV4FeatureFlags { PositioningV4Enabled = true, PositioningV4FullRouteExecutionEnabled = true, PositioningV4TrTwoBotEnabled = true };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var plan = new PositioningV4TeamPlan("w44_c9", "h1", "p1", "s1", 6, "B", "B_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, new SynchronizationSchedule(true, "T", 0, 0, 0, 0, 4000, 0));
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));

        coord.BotA!.ActiveRecoveryStartTick = 100;
        coord.BotA.ActiveRecoveryUntilTick = 147;
        coord.BotA.ActiveRecoveryOriginX = -935.9f;
        coord.BotA.ActiveRecoveryOriginY = 550.8f;
        coord.BotA.ActiveRecoveryX = -962.0f;
        coord.BotA.ActiveRecoveryY = 585.5f;
        coord.BotA.ActiveRecoveryZ = -77.2f; // dentro de area_611 (< 5.5u acima de -81.7)
        coord.BotA.ActiveRecoveryStrategy = "TANGENTIAL_OBSTACLE_BYPASS:area_611";
        coord.BotA.LastStepUpJumpTick = -999;

        // 1) Deslizando lateralmente em Y (velY=-87.1, fwdSpeed ~ -0.7 <= 12.0) contra degrau 611->693 (topo.SteerZ=-76.0, dz=5.7u)
        var cmdSlide = coord.EvaluateBotTick(
            6, 105, -935.9f, 585.5f, -81.7f, 87.1, "weapon_mac10", true, true, false, false, false, false, true, true, false,
            nearestTeammateDistU: 22.5, nearestTeammateSpeedUps: 0.0,
            nav: nav, currentNavAreaId: 611, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true,
            velX: 0.0f, velY: -87.1f, velZ: 0.0f,
            nearestTeammateX: -936.0, nearestTeammateY: 563.0);
        Assert.True(cmdSlide.RequestStepUpJump);

        // 2) Teto bloqueado (headClear=false): jamais autoriza salto
        coord.TryTraceSolidWall = (_, _, _, _, _, _) => true;
        coord.BotA.LastStepUpJumpTick = -999;
        var cmdCeil = coord.EvaluateBotTick(
            6, 106, -935.9f, 585.5f, -81.7f, 87.1, "weapon_mac10", true, true, false, false, false, false, true, true, false,
            nearestTeammateDistU: 22.5, nearestTeammateSpeedUps: 0.0,
            nav: nav, currentNavAreaId: 611, activeWeaponHandle: 1, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true,
            velX: 0.0f, velY: -87.1f, velZ: 0.0f,
            nearestTeammateX: -936.0, nearestTeammateY: 563.0);
        Assert.False(cmdCeil.RequestStepUpJump);

        // 3) Piso plano (dz < 5.5u): jamais autoriza salto mesmo com blockedForwardOverride
        Assert.False(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(-81.7f, -79.0f, 0.0, 87.1, 0f, headClear: true, blockedForwardOverride: true));
    }
}
