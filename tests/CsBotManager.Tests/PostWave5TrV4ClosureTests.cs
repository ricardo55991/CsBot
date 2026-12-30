using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;
using Xunit.Abstractions;

namespace CsBotManager.Tests;

public sealed class PostWave5TrV4ClosureTests
{
    private readonly ITestOutputHelper _output;

    public PostWave5TrV4ClosureTests(ITestOutputHelper output) => _output = output;

    private static NavMeshGraph LoadMirageNav()
    {
        var nav = NavMeshGraph.TryLoadForMap("de_mirage");
        Assert.NotNull(nav);
        return nav!;
    }

    private static V4TacticalContinuityContext BaseCtx() => new(
        AliveTrAllies: 5,
        ConfirmedEnemiesInTargetSector: 0,
        TotalRecentlyConfirmedEnemies: 0,
        SelfEnemyVisible: false,
        PartnerEnemyVisible: false,
        SelfInActiveCombat: false,
        PartnerInActiveCombat: false,
        SelfTookRecentDamage: false,
        SelfSecondsSinceDamage: 99f,
        SelfRecentDamageHp: 0,
        SelfDamageWithoutVision: false,
        CriticalSoundNearSelf: false,
        ThreatDistanceUnits: 9999f,
        SelfIsEntry: false,
        SelfIsTrader: false,
        PartnerAlive: true,
        PartnerCanTrade: false,
        C4InTransit: true,
        C4NearTargetSite: false,
        C4Planted: false,
        C4DroppedUnsecured: false,
        RoundTimeRemainingSeconds: 85f,
        RemainingRouteEtaSeconds: 10.0,
        TeamSmokeCount: 2,
        TeamFlashCount: 2,
        HasPrimaryFirearm: true,
        ActiveStrategyIntent: "A_EXECUTE",
        SelfPhase: PositioningV4ExecutionPhase.STAGING_APPROACH,
        PartnerPhase: PositioningV4ExecutionPhase.STAGING_APPROACH,
        TeamPhysicalProgressRatio: 0.45);

    private static PositioningV4AtomicExecutionCoordinator CreateCoordinatorWithPlan(out PositioningV4TeamPlan plan, int[] navAreas)
    {
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true,
        };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags, logDir: "");
        var nav = LoadMirageNav();
        int a0 = navAreas[0];
        nav.TryGetAreaView(a0, out var av0);
        var openRoute = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "open_t", "h_open", navAreas,
            new[] { new PositioningV4Waypoint(av0.Cx, av0.Cy, av0.Cz, navAreas[^1], "OPENING_TRANSIT_ROUTE") }, 500, 2000, 3000, 12000);
        var stgRoute = new PositioningV4PhaseRoute("STAGING_APPROACH_ROUTE", "stg_t", "h_stg", navAreas,
            new[] { new PositioningV4Waypoint(av0.Cx, av0.Cy, av0.Cz, navAreas[^1], "STAGING_APPROACH_ROUTE") }, 400, 2000, 3000, 12000);
        var finRoute = new PositioningV4PhaseRoute("FINAL_APPROACH_V3_ROUTE", "fin_t", "h_fin", navAreas,
            new[] { new PositioningV4Waypoint(av0.Cx, av0.Cy, av0.Cz, navAreas[^1], "FINAL_APPROACH_V3_ROUTE") }, 300, 2000, 3000, 18000);
        var gA = new PositioningV4GlobalRoute(true, "", "ga", "gha", "cda", "spot_a", CanonicalSector.A, "stg_a", false, Array.Empty<string>(), 1200, 1.0, openRoute, stgRoute, finRoute, 4000, 9000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gb", "ghb", "cdb", "spot_b", CanonicalSector.A, "stg_a", false, Array.Empty<string>(), 1200, 1.0, openRoute, stgRoute, finRoute, 4000, 9000, 0);
        var sched = new SynchronizationSchedule(true, "SYNC", 0, 0, 0, 0, 4000, 0);
        plan = new PositioningV4TeamPlan("plan_pw5", "ph_pw5", "pair_pw5", "snap_pw5", 1, "A", "A_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, sched);
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));
        return coord;
    }

    // ─────────────────────────────────────────────────────────────────────
    // INVARIANTE CONGELADO: RECOVERY BUDGETS (1 / 2 / 38 / 64)
    // ─────────────────────────────────────────────────────────────────────
    [Fact]
    public void FrozenRecoveryBudgets_RemainUnchanged()
    {
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
        Assert.Equal(38, PositioningV4StuckAndRecoveryController.MaxBodyBlockYieldTicks);
        Assert.Equal(64, PositioningV4StuckAndRecoveryController.StuckContinuousTicksThreshold);
    }

    // ─────────────────────────────────────────────────────────────────────
    // 14 CENÁRIOS TÁTICOS OBRIGATÓRIOS — CONTINUIDADE TÁTICA TR
    // ─────────────────────────────────────────────────────────────────────
    [Fact] // 1
    public void Tactical01_EnemyVisibleToEntry_LocalPreemption_PreservesPartner()
    {
        var ctx = BaseCtx() with { SelfIsEntry = true, SelfEnemyVisible = true, PartnerCanTrade = true };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION, d.Kind);
        Assert.True(d.SuspendSelfOnly);
        Assert.True(d.HoldPartnerInCover);
        Assert.True(d.AllowFutureResume);
    }

    [Fact] // 2
    public void Tactical02_EnemyVisibleOnlyToTrader_LocalPreemption_HoldsPartner()
    {
        var ctx = BaseCtx() with { SelfIsTrader = true, SelfEnemyVisible = true, PartnerCanTrade = true };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION, d.Kind);
        Assert.Contains("TRADER", d.Reason);
        Assert.True(d.SuspendSelfOnly);
    }

    [Fact] // 3
    public void Tactical03_IsolatedContact_LocalPreemption_NotCollectiveAbort()
    {
        var ctx = BaseCtx() with { SelfEnemyVisible = true, ConfirmedEnemiesInTargetSector = 1, TotalRecentlyConfirmedEnemies = 1 };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION, d.Kind);
        Assert.NotEqual(V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT, d.Kind);
    }

    [Fact] // 4
    public void Tactical04_MultipleConfirmedEnemies_AdaptsOrAbortsBasedOnViability()
    {
        var replanCtx = BaseCtx() with
        {
            ConfirmedEnemiesInTargetSector = 2,
            TotalRecentlyConfirmedEnemies = 2,
            ThreatDistanceUnits = 600f,
            C4NearTargetSite = false,
            RoundTimeRemainingSeconds = 55f,
            AliveTrAllies = 4
        };
        var dReplan = PositioningV4TacticalContinuityEvaluator.Evaluate(in replanCtx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN, dReplan.Kind);
        Assert.True(dReplan.TriggerMacroReplan);

        var overwhelmCtx = BaseCtx() with
        {
            ConfirmedEnemiesInTargetSector = 3,
            AliveTrAllies = 2,
        };
        var dAbort = PositioningV4TacticalContinuityEvaluator.Evaluate(in overwhelmCtx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT, dAbort.Kind);
    }

    [Fact] // 5
    public void Tactical05_DamageWithoutVision_PreemptsInsideWindow_ExpiresOutsideWindow()
    {
        var freshDmg = BaseCtx() with { SelfTookRecentDamage = true, SelfSecondsSinceDamage = 0.35f, SelfDamageWithoutVision = true, SelfRecentDamageHp = 24 };
        var d1 = PositioningV4TacticalContinuityEvaluator.Evaluate(in freshDmg, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION, d1.Kind);
        Assert.Contains("NO_VISION", d1.Reason);

        var staleDmg = BaseCtx() with { SelfTookRecentDamage = false, SelfSecondsSinceDamage = 3.5f, SelfDamageWithoutVision = false, SelfRecentDamageHp = 10 };
        var d2 = PositioningV4TacticalContinuityEvaluator.Evaluate(in staleDmg, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.CONTINUE_PLAN, d2.Kind);
    }

    [Fact] // 6
    public void Tactical06_CriticalSound_ClosePreempts_DistantContinues()
    {
        var close = BaseCtx() with { CriticalSoundNearSelf = true, ThreatDistanceUnits = 300f };
        Assert.Equal(V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION,
            PositioningV4TacticalContinuityEvaluator.Evaluate(in close, true, true, true, false, 0, 0).Kind);

        var far = BaseCtx() with { CriticalSoundNearSelf = true, ThreatDistanceUnits = 900f };
        Assert.Equal(V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
            PositioningV4TacticalContinuityEvaluator.Evaluate(in far, true, true, true, false, 0, 0).Kind);
    }

    [Fact] // 7
    public void Tactical07_TeammateLoss_AdaptsWhenTeamViable_AbortsWhenNot()
    {
        var viable = BaseCtx() with { PartnerAlive = false, AliveTrAllies = 3, RoundTimeRemainingSeconds = 50f };
        Assert.Equal(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN,
            PositioningV4TacticalContinuityEvaluator.Evaluate(in viable, true, true, true, false, 0, 0).Kind);

        var inviable = BaseCtx() with { PartnerAlive = false, AliveTrAllies = 1, RoundTimeRemainingSeconds = 50f };
        Assert.Equal(V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT,
            PositioningV4TacticalContinuityEvaluator.Evaluate(in inviable, true, true, true, false, 0, 0).Kind);
    }

    [Fact] // 8
    public void Tactical08_C4InTransit_DistantPartnerContact_ContinuesApproach()
    {
        var ctx = BaseCtx() with
        {
            SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT,
            PartnerEnemyVisible = true,
            PartnerInActiveCombat = true,
            PartnerCanTrade = false,
            ThreatDistanceUnits = 850f,
            C4InTransit = true,
            TeamPhysicalProgressRatio = 0.2
        };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.CONTINUE_PLAN, d.Kind);
    }

    [Fact] // 9
    public void Tactical09_C4NearTargetSite_HoldsCoverInsteadOfPrematurePivot()
    {
        var ctx = BaseCtx() with
        {
            ConfirmedEnemiesInTargetSector = 2,
            TotalRecentlyConfirmedEnemies = 2,
            C4NearTargetSite = true,
            PartnerEnemyVisible = true,
            PartnerInActiveCombat = true,
            RoundTimeRemainingSeconds = 30f
        };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD, d.Kind);
    }

    [Fact] // 10
    public void Tactical10_CriticalTimeUnderThreat_CollectiveAbort()
    {
        var ctx = BaseCtx() with
        {
            RoundTimeRemainingSeconds = 9.0f,
            RemainingRouteEtaSeconds = 8.0,
            SelfEnemyVisible = true
        };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT, d.Kind);
    }

    [Fact] // 11 & 13 — Viable execution + Combat resume + Lease invariants (0 dual-owner, 0 orphan)
    public void Tactical11And13_LocalPreempt_PartnerContinues_ResumesAfterHysteresis_ZeroOrphanLeases()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoordinatorWithPlan(out var plan, new[] { 743, 783, 789 });
        nav.TryGetAreaView(743, out var av743);

        var threatCtx = BaseCtx() with { SelfEnemyVisible = true, SelfIsEntry = true, PartnerCanTrade = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT };
        var cmdA1 = coord.EvaluateBotTick(plan.SlotA, 120, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 120, 100, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100, continuityContext: threatCtx);

        Assert.False(cmdA1.V4Controlling);
        Assert.True(cmdA1.SuspendedSelfOnly);
        Assert.Equal(V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION, cmdA1.ContinuityDecision);
        Assert.True(coord.IsActive); // Plan stays alive!
        Assert.False(coord.IsNativeLocomotionSuppressionActiveForSlot(plan.SlotA));
        Assert.False(coord.IsWeaponAuthorityActiveForSlot(plan.SlotA));
        Assert.True(coord.IsNativeLocomotionSuppressionActiveForSlot(plan.SlotB));
        Assert.True(coord.IsWeaponAuthorityActiveForSlot(plan.SlotB));
        Assert.Equal(1, coord.NativeSuppressionLease.ActiveLeaseCount);
        Assert.Equal(1, coord.WeaponAuthority.ActiveLeaseCount);

        // Partner holds cover cleanly while BotA fights
        var partnerCtx = BaseCtx() with { PartnerEnemyVisible = true, PartnerCanTrade = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT };
        var cmdB = coord.EvaluateBotTick(plan.SlotB, 121, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 2, nextPrimaryAttackTick: 100, continuityContext: partnerCtx);
        Assert.True(cmdB.V4Controlling);
        Assert.True(cmdB.HoldStop);
        Assert.Equal(V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD, cmdB.ContinuityDecision);

        // Threat clears at tick 130; during hysteresis (< 48 ticks) BotA stays suspended
        var calmCtx = BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT };
        var cmdWait = coord.EvaluateBotTick(plan.SlotA, 140, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100, continuityContext: calmCtx);
        Assert.False(cmdWait.V4Controlling);
        Assert.True(cmdWait.SuspendedSelfOnly);

        // After >= 48 ticks (120 + 48 = 168), BotA resumes cleanly and reacquires leases!
        var cmdResume = coord.EvaluateBotTick(plan.SlotA, 170, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100, continuityContext: calmCtx);
        Assert.True(cmdResume.V4Controlling);
        Assert.True(cmdResume.ResumedFromPreemption);
        Assert.Equal(2, coord.NativeSuppressionLease.ActiveLeaseCount);
        Assert.Equal(2, coord.WeaponAuthority.ActiveLeaseCount);

        coord.CancelAndRestoreUtilityAi("TEST_END", 171);
        Assert.Equal(0, coord.NativeSuppressionLease.ActiveLeaseCount);
        Assert.Equal(0, coord.WeaponAuthority.ActiveLeaseCount);
    }

    [Fact] // 12 & 14 — Inviable execution + Anti-oscillation limit
    public void Tactical12And14_AntiOscillationAndTimeout_TriggerSafeExit()
    {
        var ctx = BaseCtx() with { SelfEnemyVisible = true };
        var dOsc = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, currentPreemptCount: 3, preemptElapsedTicks: 10);
        Assert.Equal(V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT, dOsc.Kind);
        Assert.Equal("PREEMPTION_OSCILLATION_LIMIT", dOsc.Reason);

        var dTimeout = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, currentPreemptCount: 1, preemptElapsedTicks: 260);
        Assert.Equal(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN, dTimeout.Kind);
        Assert.Equal("LOCAL_PREEMPTION_TIMEOUT", dTimeout.Reason);
    }

    // ─────────────────────────────────────────────────────────────────────
    // MOV-01: CAUSAS COMPARTILHADAS DE NAVEGAÇÃO
    // ─────────────────────────────────────────────────────────────────────
    [Fact] // MOV-RC1: R07 s9 (743->783->789) e R08 s2 (760->757->981)
    public void MovRc1_PortalPlaneDoesNotAdvanceWhileStillInsideSourceArea()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();

        // Exact R07 s9 snapshot where old code prematurely advanced 743->783 to 783->789 while area=743
        var routeR07 = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "r07", "h07", new[] { 724, 743, 783, 789 },
            new[] { new PositioningV4Waypoint(1153.5f, 294f, -252f, 789, "OPENING_TRANSIT_ROUTE") }, 300, 1000, 2000, 12000);
        var stepR07 = trav.EvaluateTraversal(nav, routeR07, 1, 1114.4f, 250.0f, -240.8f, currentNavAreaId: 743);
        Assert.False(stepR07.PortalAdvanced);
        Assert.Equal(1, stepR07.NextAreaIndex);
        Assert.Equal(743, stepR07.SourceAreaId);
        Assert.Equal(783, stepR07.DestinationAreaId);

        // Exact R08 s2 snapshot where old code prematurely advanced 760->757 to 757->981 while area=760
        var routeR08 = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "r08", "h08", new[] { 748, 760, 757, 981 },
            new[] { new PositioningV4Waypoint(1316.5f, -531f, -164f, 981, "OPENING_TRANSIT_ROUTE") }, 400, 1000, 2000, 12000);
        var stepR08 = trav.EvaluateTraversal(nav, routeR08, 1, 1232.7f, -340.6f, -164.6f, currentNavAreaId: 760);
        Assert.False(stepR08.PortalAdvanced);
        Assert.Equal(1, stepR08.NextAreaIndex);
        Assert.Equal(760, stepR08.SourceAreaId);
        Assert.Equal(757, stepR08.DestinationAreaId);
    }

    [Fact] // MOV-RC2: R16 s7 (1468->1496) zero STEP_UP in V4 certifier + no upward cliff recovery
    public void MovRc2_V4CertifierRejectsExplicitSpecialStepUpAndRecoveryRejectsUpwardCliff()
    {
        var nav = LoadMirageNav();
        var ov = new PositioningV4PhysicallyCertifiedPortalOverride();
        var cert = new PositioningV4GlobalRouteCertifier(ov);

        // a_palace_deep_room raw shortest path used Palace STEP_UP edges; V4 must certify ONLY via pure stairs (zero ExplicitSpecialTransition) or reject.
        var routePalace = cert.BuildAndCertify(nav, 1200f, -200f, -164f, "a_palace_deep_room", CanonicalSector.A, 90.0f, -2244.6f, -40.0f, "A_EXECUTE", true, 7);
        if (routePalace.Certified)
        {
            var allAreas = (routePalace.OpeningRoute?.NavAreas ?? Array.Empty<int>())
                .Concat(routePalace.StagingRoute?.NavAreas ?? Array.Empty<int>())
                .Concat(routePalace.FinalV3Route?.NavAreas ?? Array.Empty<int>())
                .ToArray();
            for (int i = 1; i < allAreas.Length; i++)
            {
                var e = nav.EvaluateDirectedEdgeTraversability(allAreas[i - 1], allAreas[i], allowExplicitSpecialTransition: false);
                Assert.NotEqual(DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition, e.Status);
            }
        }
        else
        {
            Assert.False(routePalace.Certified);
        }

        // Recovery fallback must NOT return upward +56u cliff (1468->1496)
        var steer = new PositioningV4CorridorSteeringController(ov);
        var cliffRoute = new PositioningV4PhaseRoute("FINAL_APPROACH_V3_ROUTE", "cliff", "hcliff", new[] { 1468, 1496 },
            new[] { new PositioningV4Waypoint(-13.5f, -1761f, -108f, 1496, "FINAL_APPROACH_V3_ROUTE") }, 80, 500, 1000, 18000);
        var rec = steer.SelectTopologicalRecoveryNode(nav, cliffRoute, 0, 0, -20.0f, -1740.5f, -168.0f, (_, _, _, _, _, _) => false);
        Assert.NotEqual(1496, rec.TargetAreaId);
    }

    [Fact] // MOV-RC2: 510->573 closest boundary bridge point aims at foot of stairs, not behind wall
    public void MovRc2_ClosestBoundaryBridgePoint_510_573_PointsToStairFoot()
    {
        var nav = LoadMirageNav();
        bool ok = nav.TryGetClosestBoundaryBridgePoint(510, 573, out float bx, out float by, out float bz);
        Assert.True(ok);
        // Stair foot corner of 573 is around (861.5, 567.5, -230), well below centroid Z=-195.33
        Assert.True(bz <= -220f, $"Expected stair foot Z <= -220, got ({bx:F1}, {by:F1}, {bz:F1})");
        Assert.True(bx >= 840f, $"Expected stair foot X >= 840, got ({bx:F1}, {by:F1}, {bz:F1})");
    }

    [Fact] // MOV-RC3: Hull clearance preference + Angular corridor escape when sandwiched
    public void MovRc3_HullClearanceAndAngularEscape_ProduceRejectionSummaryAndValidNode()
    {
        var nav = LoadMirageNav();
        var steer = new PositioningV4CorridorSteeringController();
        var route960 = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "r960", "h960", new[] { 889, 960, 962, 1068 },
            new[] { new PositioningV4Waypoint(733.2f, -1174.4f, -256.5f, 962, "OPENING_TRANSIT_ROUTE") }, 250, 1000, 2000, 12000);

        // Simulate sandwich: forward-left wall close + blocker behind bot on 960->962 corner (750.1,-1146.8,-258.2)
        var rec = steer.SelectTopologicalRecoveryNode(
            nav, route960, currentAreaIndex: 1, attemptIndex: 1,
            botX: 750.1f, botY: -1146.8f, botZ: -258.2f,
            tryTraceWall: (ax, ay, az, bx, by, bz) =>
            {
                // Block narrow corner scraping South-West (x < 742 && y < -1152)
                return bx < 742f && by < -1152f;
            },
            blockerX: 770.0f, blockerY: -1125.0f,
            subProbe: 1, failedDirX: -0.995, failedDirY: 0.102);

        Assert.NotNull(rec.RejectionSummary);
        Assert.Contains("wall=", rec.RejectionSummary);
        Assert.True(rec.Valid, $"Expected valid escape node, got {rec.NodeStrategy} ({rec.RejectionSummary})");
        Assert.False(rec.BehindCompletedPortal);
    }

    [Fact] // Diagnostic check: verify TR authoritative spots certifiable after zero-STEP_UP rule
    public void Diagnostic_CheckAllTrAuthoritativeSpotsCertifiableFromTSpawn()
    {
        var nav = LoadMirageNav();
        var ov = new PositioningV4PhysicallyCertifiedPortalOverride();
        var cert = new PositioningV4GlobalRouteCertifier(ov);
        string profilePath = Path.Combine(AppContext.BaseDirectory, "MapProfiles", "de_mirage.json");
        if (!File.Exists(profilePath))
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string cand = Path.Combine(dir.FullName, "src", "CsBotManager", "MapProfiles", "de_mirage.json");
                if (File.Exists(cand)) { profilePath = cand; break; }
                dir = dir.Parent;
            }
        }
        var profileJson = File.ReadAllText(profilePath);
        // Locate de_mirage.json from repo root fallback if not copied to output
        if (string.IsNullOrEmpty(profileJson)) return;
        using var doc = System.Text.Json.JsonDocument.Parse(profileJson);
        int certCount = 0;
        int totalAuth = 0;
        foreach (var sp in doc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = sp.GetProperty("id").GetString() ?? "";
            if (!PositioningSpotSemanticContract.TryGetIndex(id, out int sIdx)) continue;
            if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, id)) continue;
            totalAuth++;
            float x = sp.GetProperty("x").GetSingle();
            float y = sp.GetProperty("y").GetSingle();
            float z = sp.GetProperty("z").GetSingle();
            var sec = CanonicalSectorNormalizer.NormalizeSpotSector(id, sp.GetProperty("sector").GetString() ?? "");
            var r = cert.BuildAndCertify(nav, 1216f, -211f, -164f, id, sec, x, y, z, sec == CanonicalSector.B ? "B_EXECUTE" : "A_EXECUTE", true, 6);
            if (r.Certified) certCount++;
            _output.WriteLine($"SPOT {id} ({sec}): certified={r.Certified} reason={r.RejectReason}");
        }
        _output.WriteLine($"TOTAL_CERTIFIED={certCount}/{totalAuth}");
        Assert.True(certCount >= totalAuth - 2, $"Too many TR authoritative spots lost certification: {certCount}/{totalAuth}");
    }

    // ─────────────────────────────────────────────────────────────────────
    // REGRESSÕES DOS BLOQUEADORES P0/P1 DA REVISÃO INDEPENDENTE
    // ─────────────────────────────────────────────────────────────────────
    [Fact]
    public void ReviewP0_1_JustSuspendedThisTick_OnlyTrueOnFirstTransitionTick()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoordinatorWithPlan(out var plan, new[] { 743, 783, 789 });
        nav.TryGetAreaView(743, out var av743);
        var threat = BaseCtx() with { SelfEnemyVisible = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT };

        var c1 = coord.EvaluateBotTick(plan.SlotA, 120, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100, continuityContext: threat);
        Assert.True(c1.SuspendedSelfOnly);
        Assert.True(c1.JustSuspendedThisTick);

        var c2 = coord.EvaluateBotTick(plan.SlotA, 121, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100, continuityContext: threat);
        Assert.True(c2.SuspendedSelfOnly);
        Assert.False(c2.JustSuspendedThisTick);
        Assert.True(coord.IsSlotInActiveV4Plan(plan.SlotA));
        Assert.False(coord.IsSlotControlledByV4(plan.SlotA));
    }

    [Fact]
    public void ReviewP0_2_ResumeGuardsAndNoSuppressionResurrectionInFinalV3()
    {
        var lease = new PositioningV4NativeLocomotionSuppressionLease();
        lease.AcquireForPair(6, 7, 100, "hash");
        Assert.False(lease.ResumeSlot(6, 101, "hash")); // Not suspended
        lease.SuspendSlot(6, 102, "LOCAL_COMBAT");
        Assert.True(lease.ResumeSlot(6, 103, "hash"));
        lease.CommitAtomicHandoffToV3(6, 7, 104, true, true);
        Assert.False(lease.ResumeSlot(6, 105, "hash")); // Must NEVER resurrect after handoff!

        var wpAuth = new PositioningV4WeaponAuthorityLease();
        wpAuth.AcquireForPair(6, 7, 100);
        Assert.False(wpAuth.ResumeSlot(9, 101)); // Slot outside active pair
        wpAuth.SuspendSlot(6, 102);
        Assert.True(wpAuth.ResumeSlot(6, 103));
        wpAuth.ReleaseAll(104);
        Assert.False(wpAuth.ResumeSlot(6, 105)); // Released

        // Handoff blocked when partner is locally preempted
        var nav = LoadMirageNav();
        var coord = CreateCoordinatorWithPlan(out var plan, new[] { 743, 783, 789 });
        coord.BotA!.Phase = PositioningV4ExecutionPhase.STAGING_READY;
        coord.BotA.IsLocallyPreempted = true;
        coord.BotA.IsActivelyInThreatNow = true;
        coord.BotB!.Phase = PositioningV4ExecutionPhase.STAGING_APPROACH;
        coord.BotB.NavAreaIndex = 2; // Already at final area index (789)
        nav.TryGetAreaView(789, out var av789);
        var calm = BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.STAGING_APPROACH, PartnerCanTrade = true };
        var cB = coord.EvaluateBotTick(plan.SlotB, 150, av789.Cx, av789.Cy, av789.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 789, activeWeaponHandle: 2, nextPrimaryAttackTick: 100, continuityContext: calm);
        Assert.Equal(V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD, cB.ContinuityDecision);
        Assert.NotEqual(PositioningV4ExecutionPhase.FINAL_APPROACH_V3, coord.BotA.Phase);
        Assert.NotEqual(PositioningV4ExecutionPhase.FINAL_APPROACH_V3, coord.BotB.Phase);

        // Even via legacy null continuityContext path, STAGING_READY handoff must NOT fire while BotA is preempted
        var cBLegacy = coord.EvaluateBotTick(plan.SlotB, 151, av789.Cx, av789.Cy, av789.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 789, activeWeaponHandle: 2, nextPrimaryAttackTick: 100);
        Assert.Equal(PositioningV4ExecutionPhase.STAGING_READY, coord.BotB.Phase);
        Assert.NotEqual(PositioningV4ExecutionPhase.FINAL_APPROACH_V3, coord.BotA.Phase);
        Assert.Equal("STAGING_SAFE_HOLD_FOR_PARTNER", cBLegacy.Reason);
    }

    [Fact]
    public void ReviewP0_3_MapAgnosticPlantZoneResolutionForMirageB()
    {
        var mpm = new MapProfileManager();
        string profileDir = Path.Combine(AppContext.BaseDirectory, "MapProfiles");
        if (!Directory.Exists(profileDir))
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir != null)
            {
                string cand = Path.Combine(dir.FullName, "src", "CsBotManager");
                if (Directory.Exists(Path.Combine(cand, "MapProfiles"))) { profileDir = cand; break; }
                dir = dir.Parent;
            }
        }
        mpm.LoadProfile("de_mirage", profileDir);
        var zoneB = mpm.GetPlantZone("B");
        Assert.NotNull(zoneB);
        Assert.True(zoneB!.Center.X < -1500f && zoneB.Center.Y > 100f);
        var spotsB = mpm.GetPlantSpotsForSite("B");
        Assert.NotEmpty(spotsB);
    }

    [Fact]
    public void ReviewP1_4_ResetTransientCountersPreservesRecoveryBudgets()
    {
        var stuck = new PositioningV4StuckAndRecoveryController();
        // Trigger 1 recovery on slot 6 in OPENING_TRANSIT
        PositioningV4StuckAndRecoveryController sc = stuck;
        StuckEvaluationDecision last = default!;
        for (int t = 1; t <= 70; t++)
        {
            last = sc.Evaluate(new StuckEvaluationInput(6, t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.0, 0.0, 0.0, true, 500.0, 200.0, false, false, 100.0, 100.0));
        }
        Assert.Equal(1, sc.GetPhaseRecoveries(6, PositioningV4ExecutionPhase.OPENING_TRANSIT));
        Assert.Equal(1, sc.GetGlobalRecoveries(6));

        sc.ResetTransientCountersForSlot(6);
        // Recovery budget MUST still be 1 (not wiped!)
        Assert.Equal(1, sc.GetPhaseRecoveries(6, PositioningV4ExecutionPhase.OPENING_TRANSIT));
        Assert.Equal(1, sc.GetGlobalRecoveries(6));
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
    }

    [Fact]
    public void ReviewP1_5_PortalPlaneCrossedBlockedOnRetreatAndOffNav()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        var route = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "ret", "hret", new[] { 724, 743, 783, 789 },
            new[] { new PositioningV4Waypoint(1153.5f, 294f, -252f, 789, "OPENING_TRANSIT_ROUTE") }, 300, 1000, 2000, 12000);

        // Retreated to areas[idx - 1] = 724 -> must NOT advance idx -> idx+1!
        var retStep = trav.EvaluateTraversal(nav, route, 1, 1144.0f, 175.0f, -164.0f, currentNavAreaId: 724);
        Assert.False(retStep.PortalAdvanced);
        Assert.Equal(1, retStep.NextAreaIndex);

        // Off-nav (currentNavAreaId == -1) -> must NOT advance by plane crossing!
        var offNavStep = trav.EvaluateTraversal(nav, route, 1, 1121.0f, 290.0f, -250.0f, currentNavAreaId: -1);
        Assert.False(offNavStep.PortalAdvanced);
        Assert.Equal(1, offNavStep.NextAreaIndex);
    }
}
