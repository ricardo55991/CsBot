using System;
using CsBotManager;
using CsBotManager.PositioningV4;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class FreezeTimeAndPortalNavigationTests
{
    private static NavMeshGraph LoadMirageNav()
    {
        var nav = NavMeshGraph.TryLoadForMap("de_mirage");
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void TR04_ResolveEffectiveFreezeTime_HonorsFlagEngineAndScenarioOverride()
    {
        Assert.True(CsBotManagerPlugin.ResolveEffectiveFreezeTime(true, false, false));
        Assert.True(CsBotManagerPlugin.ResolveEffectiveFreezeTime(false, true, false));
        Assert.True(CsBotManagerPlugin.ResolveEffectiveFreezeTime(true, true, false));
        Assert.False(CsBotManagerPlugin.ResolveEffectiveFreezeTime(false, false, false));
        Assert.False(CsBotManagerPlugin.ResolveEffectiveFreezeTime(true, true, true, null));
        Assert.True(CsBotManagerPlugin.ResolveEffectiveFreezeTime(false, false, true, true));
        Assert.False(CsBotManagerPlugin.ResolveEffectiveFreezeTime(true, true, true, false));
    }

    [Fact]
    public void TR04_ProducerGuard_BlocksPhysicalIntentsOnlyDuringFreeze()
    {
        Assert.False(BotLocomotionDriver.ShouldPublishPhysicalLocomotionIntents(true));
        Assert.True(BotLocomotionDriver.ShouldPublishPhysicalLocomotionIntents(false));
    }

    [Fact]
    public void TR04_ArbitratorAndBridge_SuppressesC4AdvanceDuringFreezeAndReleasesAfter()
    {
        var arb = new MovementArbitrator();
        bool prevBridge = NativeCcsBotLocomotionBridge.IsFreezeTimeActive;
        try
        {
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = true;
            arb.BeginTick(100, 10.0f, isFreezeTime: true);
            arb.PublishIntent(new MovementIntent
            {
                BotSlot = 4,
                BotName = "TR_C4",
                GameTick = 100,
                CurrentTime = 10.0f,
                Source = MovementIntentSource.BombObjective,
                Kind = MovementCommandKind.NavigateNavMesh,
                Reason = "C4Carrier_AdvanceToSite_B",
                ExpiresAtTime = 10.15f,
                GoalX = -1815f,
                GoalY = 243f,
                GoalZ = -168f,
                ExpectedMovement = true
            });
            int suppressed = arb.SuppressAndCloseTickForFreeze(null, null);
            Assert.Equal(1, suppressed);
            Assert.True(arb.FreezeTimeMovementSuppressedCount >= 1);
            Assert.Equal(ArbitrationWindowPhase.Closed, arb.CurrentPhase);

            // Bridge nativo tambem bloqueia fail-closed enquanto IsFreezeTimeActive == true
            Assert.False(NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(null, null, 4, 100, -1815f, 243f, -168f, false));
            Assert.False(NativeCcsBotLocomotionBridge.ApplyTacticalNavMeshMoveTo(null, null, 4, 100, -1815f, 243f, -168f, true, false, false, false, out bool hasSteer, out float fwd, out float left));
            Assert.False(hasSteer);
            Assert.Equal(0f, fwd);
            Assert.Equal(0f, left);
            Assert.False(NativeCcsBotLocomotionBridge.ApplyWalkableUtilityPortalDrive(null, null, 4, 100, 10.0f, -1815f, 243f, -168f, false));

            // ClearPendingIntentsForFreeze limpa intents enfileirados para o proximo tick
            arb.BeginTick(100, 10.0f, isFreezeTime: false);
            arb.PublishIntent(new MovementIntent
            {
                BotSlot = 4,
                BotName = "TR_C4",
                GameTick = 100,
                CurrentTime = 10.0f,
                Source = MovementIntentSource.BombObjective,
                Kind = MovementCommandKind.NavigateNavMesh,
                Reason = "C4Carrier_AdvanceToSite_B",
                ExpiresAtTime = 10.20f,
                GoalX = -1815f,
                GoalY = 243f,
                GoalZ = -168f,
                ExpectedMovement = true
            });
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = true;
            arb.ClearPendingIntentsForFreeze(null);
            Assert.Equal(0, arb.GetQueuedCount(4));

            // Defense-in-depth: ApplyWinningIntent tambem bloqueia e contabiliza durante freeze
            long supBeforeApply = arb.FreezeTimeMovementSuppressedCount;
            var syntheticDec = new ArbitratedMovementDecision
            {
                BotSlot = 4,
                GameTick = 100,
                WinningIntent = new MovementIntent
                {
                    BotSlot = 4,
                    BotName = "TR_C4",
                    GameTick = 100,
                    CurrentTime = 10.0f,
                    Source = MovementIntentSource.BombObjective,
                    Kind = MovementCommandKind.NavigateNavMesh,
                    Reason = "C4Carrier_AdvanceToSite_B",
                    ExpiresAtTime = 10.20f,
                    GoalX = -1815f,
                    GoalY = 243f,
                    GoalZ = -168f,
                    ExpectedMovement = true
                }
            };
            Assert.False(arb.ApplyWinningIntent(syntheticDec, null, null));
            Assert.Equal(supBeforeApply + 1, arb.FreezeTimeMovementSuppressedCount);

            // No tick seguinte apos FreezeEnd, resolucao normal volta a funcionar imediatamente
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
            arb.BeginTick(101, 10.0156f, isFreezeTime: false);
            arb.PublishIntent(new MovementIntent
            {
                BotSlot = 4,
                BotName = "TR_C4",
                GameTick = 101,
                CurrentTime = 10.0156f,
                Source = MovementIntentSource.BombObjective,
                Kind = MovementCommandKind.NavigateNavMesh,
                Reason = "C4Carrier_AdvanceToSite_B",
                ExpiresAtTime = 10.20f,
                GoalX = -1815f,
                GoalY = 243f,
                GoalZ = -168f,
                ExpectedMovement = true
            });
            var dec = arb.CollectAndResolveIntents(4, 101, 10.0156f);
            Assert.NotNull(dec);
            Assert.Equal(MovementIntentSource.BombObjective, dec!.WinningIntent.Source);
            Assert.False(arb.IsFreezeTimeThisTick);
        }
        finally
        {
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = prevBridge;
        }
    }

    [Fact]
    public void MOV01_ProactiveEdgeSelection_AvoidsBlockedMidpointWithoutRecovery()
    {
        var nav = LoadMirageNav();
        int[] areas = { 723, 722, 724 };
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "p1_edge", "h_p1_edge", areas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT_ROUTE") },
            300, 1000, 2000, 14000);
        var ctrl = new PositioningV4CorridorSteeringController();

        Assert.True(nav.TryGetPortalMidpoint(723, 722, out float midX, out float midY, out _));
        // Simula obstaculo pequeno exatamente no midpoint (raio 14u)
        bool? WallAtMidpoint(float ax, float ay, float az, float bx, float by, float bz)
        {
            double dist = PositioningV4CorridorSteeringController.PointToSegmentDistance2D(midX, midY, ax, ay, bx, by);
            return dist < 14.0;
        }

        var step = ctrl.EvaluateStep(
            nav, route, 0, 1210f, 108f, -163.5f, 723,
            tryTraceWall: WallAtMidpoint);

        Assert.Equal(0, step.NextAreaIndex);
        Assert.True(step.CertifiedPortalTraversalValid);
        double distFromBlockedMid = Math.Sqrt((step.SteerX - midX) * (step.SteerX - midX) + (step.SteerY - midY) * (step.SteerY - midY));
        Assert.True(distFromBlockedMid >= 14.0, $"Expected steering away from blocked midpoint, got dist={distFromBlockedMid:F1}u");
    }

    [Fact]
    public void MOV01_ProactiveTwoLegDetour_RoutesAroundOccludedCorner722To724()
    {
        var nav = LoadMirageNav();
        int[] areas = { 723, 722, 724, 743 };
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "p1_corner", "h_p1_corner", areas,
            new[] { new PositioningV4Waypoint(1135f, 220f, -162f, 743, "OPENING_TRANSIT_ROUTE") },
            300, 1000, 2000, 14000);
        var ctrl = new PositioningV4CorridorSteeringController();

        // Simula a quina exata observada na MR12 em [1232.1, 138.6] bloqueando linha direta de [1237.4, 129.1] para a aresta 722->724
        // (bot esta a 10.88u > 9.8u do centro da quina, enquanto todo raio direto bot->portal(t=0.15..0.85) passa a 7.65u..9.40u < 9.8u, forcando contorno de 2 segmentos via area 723)
        const float obsX = 1232.1f, obsY = 138.6f;
        bool? CornerWall(float ax, float ay, float az, float bx, float by, float bz)
        {
            double d = PositioningV4CorridorSteeringController.PointToSegmentDistance2D(obsX, obsY, ax, ay, bx, by);
            return d < 9.8;
        }

        var baseline = ctrl.EvaluateStep(nav, route, 1, 1237.4f, 129.1f, -166.6f, 722);
        var proactive = ctrl.EvaluateStep(nav, route, 1, 1237.4f, 129.1f, -166.6f, 722, tryTraceWall: CornerWall);

        Assert.Equal(1, proactive.NextAreaIndex);
        Assert.Equal(baseline.PortalPlaneSignedDistU, proactive.PortalPlaneSignedDistU, 2);
        Assert.Equal(baseline.LateralPortalCoordU, proactive.LateralPortalCoordU, 2);
        double steerDelta = Math.Sqrt(
            (proactive.SteerX - baseline.SteerX) * (proactive.SteerX - baseline.SteerX) +
            (proactive.SteerY - baseline.SteerY) * (proactive.SteerY - baseline.SteerY));
        Assert.True(steerDelta >= 10.0, $"Expected proactive detour away from corner obstacle, got delta={steerDelta:F1}u");
        Assert.False(CornerWall(1237.4f, 129.1f, -166.6f, proactive.SteerX, proactive.SteerY, proactive.SteerZ));
        Assert.True(nav.TryGetPortalMidpoint(722, 724, out float pmx, out float pmy, out float pmz));
        Assert.False(CornerWall(proactive.SteerX, proactive.SteerY, proactive.SteerZ, pmx, pmy, pmz));
        var wpProj = nav.ProjectPoint(proactive.SteerX, proactive.SteerY, proactive.SteerZ, 32.0f);
        Assert.True(wpProj.IsValid);
        Assert.Equal(723, wpProj.AreaId);
    }

    [Fact]
    public void MOV01_RecentObstacleMemory_DrivesAvoidanceEndToEndInEvaluateStep()
    {
        var nav = LoadMirageNav();
        int[] areas = { 723, 722, 724, 743 };
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "p1_obsmem", "h_p1_obsmem", areas,
            new[] { new PositioningV4Waypoint(1135f, 220f, -162f, 743, "OPENING_TRANSIT_ROUTE") },
            300, 1000, 2000, 14000);
        var ctrl = new PositioningV4CorridorSteeringController();
        static bool? AlwaysClear(float ax, float ay, float az, float bx, float by, float bz) => false;

        var mem = new RecentObstacleMemory(1232.1f, 138.6f, ExpiresAtTick: 248);
        var baseline = ctrl.EvaluateStep(nav, route, 1, 1237.4f, 129.1f, -166.6f, 722, currentTick: 205, tryTraceWall: AlwaysClear);
        var avoided = ctrl.EvaluateStep(nav, route, 1, 1237.4f, 129.1f, -166.6f, 722, currentTick: 205, tryTraceWall: AlwaysClear, recentObstacleMemory: mem);

        double delta = Math.Sqrt(
            (avoided.SteerX - baseline.SteerX) * (avoided.SteerX - baseline.SteerX) +
            (avoided.SteerY - baseline.SteerY) * (avoided.SteerY - baseline.SteerY));
        Assert.True(delta >= 10.0, $"Expected RecentObstacleMemory to trigger detour even with clear wall trace, got delta={delta:F1}u");
    }

    [Fact]
    public void MOV01_StepB_DoesNotReplaceWallClearDirectPathWithNonHullDetour()
    {
        var nav = LoadMirageNav();
        int[] areas = { 723, 722, 724, 743 };
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "p1_hull", "h_p1_hull", areas,
            new[] { new PositioningV4Waypoint(1135f, 220f, -162f, 743, "OPENING_TRANSIT_ROUTE") },
            300, 1000, 2000, 14000);
        var ctrl = new PositioningV4CorridorSteeringController();

        static bool? WallClear(float ax, float ay, float az, float bx, float by, float bz) => false;
        static bool? HullBlocked(float ax, float ay, float az, float bx, float by, float bz) => true;

        var baseline = ctrl.EvaluateStep(nav, route, 1, 1237.4f, 129.1f, -166.6f, 722);
        var tested = ctrl.EvaluateStep(nav, route, 1, 1237.4f, 129.1f, -166.6f, 722, tryTraceWall: WallClear, tryTraceNavHull: HullBlocked);
        // Nao deve substituir linha direta livre por desvio de 2 segmentos que tambem nao tem folga de hull
        Assert.Equal(baseline.SteerX, tested.SteerX, 2);
        Assert.Equal(baseline.SteerY, tested.SteerY, 2);
    }

    [Fact]
    public void MOV01_InconclusiveWallTrace_DoesNotBreakPortalTraversal()
    {
        var nav = LoadMirageNav();
        int[] areas = { 723, 722, 724 };
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "p1_nulltrace", "h_p1_nulltrace", areas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT_ROUTE") },
            300, 1000, 2000, 14000);
        var ctrl = new PositioningV4CorridorSteeringController();

        static bool? NullTrace(float ax, float ay, float az, float bx, float by, float bz) => null;
        var res = ctrl.EvaluateStep(nav, route, 0, 1210f, 108f, -163.5f, 723, tryTraceWall: NullTrace);
        Assert.True(res.CertifiedPortalTraversalValid);
        Assert.Equal(0, res.NextAreaIndex);
    }

    [Fact]
    public void MOV01_RecentObstacleMemory_SurvivesAdjacentPortalTransitionAndExpiresCleanly()
    {
        var mem = new RecentObstacleMemory(1232.1f, 138.6f, ExpiresAtTick: 248);
        Assert.True(mem.IsActive(200, 1237.0f, 129.0f));
        Assert.True(mem.IsActive(248, 1200.0f, 140.0f));
        Assert.False(mem.IsActive(249, 1237.0f, 129.0f));
        Assert.False(mem.IsActive(210, 1000.0f, 140.0f));
    }

    [Fact]
    public void MOV01_PhysicalContactMemory_WithNullTrace_SidestepsSidePocket798()
    {
        var nav = LoadMirageNav();
        int[] areas = { 723, 722, 724, 743 };
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "p1_798", "h_p1_798", areas,
            new[] { new PositioningV4Waypoint(1135f, 220f, -162f, 743, "OPENING_TRANSIT_ROUTE") },
            300, 1000, 2000, 14000);
        var ctrl = new PositioningV4CorridorSteeringController();

        // Bot parado em curArea=798 [1232.1, 139.8] com contato fisico 12u diretamente na direcao do portal 722->724
        // (tryTraceWall: null simula prop invisivel a PlayerSolidBrushOnly)
        var baseline = ctrl.EvaluateStep(nav, route, 1, 1232.1f, 139.8f, -166.6f, 798, currentTick: 200);
        double dx = baseline.SteerX - 1232.1, dy = baseline.SteerY - 139.8;
        double len = Math.Sqrt(dx * dx + dy * dy);
        Assert.True(len > 1.0);
        var contactMem = new RecentObstacleMemory(
            (float)(1232.1 + (dx / len) * 12.0),
            (float)(139.8 + (dy / len) * 12.0),
            ExpiresAtTick: 248);

        var avoided = ctrl.EvaluateStep(nav, route, 1, 1232.1f, 139.8f, -166.6f, 798, currentTick: 200, tryTraceWall: null, recentObstacleMemory: contactMem);
        Assert.Equal(1, avoided.NextAreaIndex);
        Assert.Equal(baseline.PortalPlaneSignedDistU, avoided.PortalPlaneSignedDistU, 2);
        Assert.Equal(baseline.LateralPortalCoordU, avoided.LateralPortalCoordU, 2);
        double steerDelta = Math.Sqrt(
            (avoided.SteerX - baseline.SteerX) * (avoided.SteerX - baseline.SteerX) +
            (avoided.SteerY - baseline.SteerY) * (avoided.SteerY - baseline.SteerY));
        Assert.True(steerDelta >= 15.0, $"Expected physical-contact sidestep away from pocket 798, got delta={steerDelta:F1}u");
    }

    [Fact]
    public void MOV01_NoTraceEquivalence_MatchesBaselineAndPreservesFrozenBudgets()
    {
        var nav = LoadMirageNav();
        int[] areas = { 723, 722, 724 };
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "p1_eq", "h_p1_eq", areas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT_ROUTE") },
            300, 1000, 2000, 14000);
        var ctrl = new PositioningV4CorridorSteeringController();
        var a = ctrl.EvaluateStep(nav, route, 0, 1240f, 112f, -163.3f, 723);
        var b = ctrl.EvaluateStep(nav, route, 0, 1240f, 112f, -163.3f, 723, tryTraceWall: null, tryTraceNavHull: null, recentObstacleMemory: null);
        Assert.Equal(a.SteerX, b.SteerX);
        Assert.Equal(a.SteerY, b.SteerY);
        Assert.Equal(a.PortalPlaneSignedDistU, b.PortalPlaneSignedDistU);

        // Invariantes congelados (zero relaxamento!)
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
        Assert.Equal(38, PositioningV4StuckAndRecoveryController.MaxBodyBlockYieldTicks);
        Assert.Equal(64, PositioningV4StuckAndRecoveryController.StuckContinuousTicksThreshold);
        Assert.Equal(0.75f, FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds);
    }
}
