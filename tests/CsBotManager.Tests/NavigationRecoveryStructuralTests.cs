using System;
using System.IO;
using System.Linq;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;
using Xunit.Abstractions;

namespace CsBotManager.Tests;

public sealed class NavigationRecoveryStructuralTests
{
    private readonly ITestOutputHelper _output;

    public NavigationRecoveryStructuralTests(ITestOutputHelper output) => _output = output;

    private static NavMeshGraph LoadMirageNav()
    {
        var nav = NavMeshGraph.TryLoadForMap("de_mirage");
        Assert.NotNull(nav);
        return nav!;
    }

    private static PositioningV4AtomicExecutionCoordinator CreateCoordinatorWithPlan(
        out PositioningV4TeamPlan plan,
        int[] openingAreas,
        int[]? stagingAreas = null,
        int[]? finalAreas = null,
        string[]? chokeFrontiers = null)
    {
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true,
        };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags, logDir: "");
        var nav = LoadMirageNav();

        var stg = stagingAreas ?? openingAreas;
        var fin = finalAreas ?? stg;
        nav.TryGetAreaView(openingAreas[0], out var av0);
        nav.TryGetAreaView(openingAreas[^1], out var avOEnd);
        nav.TryGetAreaView(stg[^1], out var avSEnd);
        nav.TryGetAreaView(fin[^1], out var avFEnd);

        var openRoute = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "open_b1", "h_open_b1", openingAreas,
            new[] { new PositioningV4Waypoint(avOEnd.Cx, avOEnd.Cy, avOEnd.Cz, openingAreas[^1], "OPENING_TRANSIT_ROUTE") }, 500, 2000, 3000, 14000);
        var stgRoute = new PositioningV4PhaseRoute("STAGING_APPROACH_ROUTE", "stg_b1", "h_stg_b1", stg,
            new[] { new PositioningV4Waypoint(avSEnd.Cx, avSEnd.Cy, avSEnd.Cz, stg[^1], "STAGING_APPROACH_ROUTE") }, 400, 2000, 3000, 18000);
        var finRoute = new PositioningV4PhaseRoute("FINAL_APPROACH_V3_ROUTE", "fin_b1", "h_fin_b1", fin,
            new[] { new PositioningV4Waypoint(avFEnd.Cx, avFEnd.Cy, avFEnd.Cz, fin[^1], "FINAL_APPROACH_V3_ROUTE") }, 300, 2000, 3000, 18000);

        var gA = new PositioningV4GlobalRoute(true, "", "ga", "gha", "cda", "spot_a", CanonicalSector.B, "stg_a", false, chokeFrontiers ?? Array.Empty<string>(), 1200, 1.0, openRoute, stgRoute, finRoute, 4000, 9000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gb", "ghb", "cdb", "spot_b", CanonicalSector.B, "stg_a", false, chokeFrontiers ?? Array.Empty<string>(), 1200, 1.0, openRoute, stgRoute, finRoute, 4000, 9000, 0);
        var sched = new SynchronizationSchedule(true, "SYNC", 0, 0, 0, 0, 4000, 0);
        plan = new PositioningV4TeamPlan("plan_b1", "ph_b1", "pair_b1", "snap_b1", 1, "B", "B_EXECUTE", 2, "SUPPORT", gA, 9, "LURK", gB, sched);
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));
        return coord;
    }

    [Fact]
    public void FrozenRecoveryBudgets_Block1_RemainLiteral()
    {
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
        Assert.Equal(38, PositioningV4StuckAndRecoveryController.MaxBodyBlockYieldTicks);
        Assert.Equal(64, PositioningV4StuckAndRecoveryController.StuckContinuousTicksThreshold);
    }

    [Fact] // C1
    public void C1_RecoveryMemoryRedirectsAwayFromFailedObstacleAndP0AvoidsFailedDir()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        var steer = new PositioningV4CorridorSteeringController();
        int[] areas = { 723, 722, 724 };
        var route = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "c1", "h_c1", areas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT_ROUTE") }, 200, 1000, 1500, 14000);

        Assert.True(nav.TryGetPortalSegment(723, 722, out float sx0, out float sy0, out _, out float sx1, out float sy1, out _));
        double segLen = Math.Sqrt((sx1 - sx0) * (sx1 - sx0) + (sy1 - sy0) * (sy1 - sy0));
        Assert.True(segLen > 36.0, $"Expected wide portal segment, got {segLen:F2}u");

        var baseRes = trav.EvaluateTraversal(nav, route, 0, 1220.4f, 118.8f, -163.7f, 723);
        double fdx = 1190.9 - 1220.4, fdy = 119.9 - 118.8;
        double flen = Math.Sqrt(fdx * fdx + fdy * fdy);
        var mem = new PostRecoveryPortalMemory(
            baseRes.PortalDigest, 723, 722,
            BlockedAnchorX: 1190.9f, BlockedAnchorY: 119.9f,
            FailedDirX: fdx / flen, FailedDirY: fdy / flen,
            EscapeEndX: 1222.5f, EscapeEndY: 115.8f,
            ExpiresAtTick: 2280);

        var altRes = trav.EvaluateTraversal(nav, route, 0, 1220.4f, 118.8f, -163.7f, 723, mem, currentTick: 2183);
        double distToBlocked = Math.Sqrt(Math.Pow(altRes.TargetX - 1190.9, 2) + Math.Pow(altRes.TargetY - 119.9, 2));
        Assert.True(distToBlocked >= 28.0, $"M1 failed: alt target ({altRes.TargetX:F1},{altRes.TargetY:F1}) too close to blocked anchor ({distToBlocked:F1}u)");
        // P2 #5: M1 deve preservar invariante 2B.12-R4 (nao cair atras de avSrc na direcao da rota)
        Assert.True(nav.TryGetAreaView(723, out var av723));
        Assert.True(nav.TryGetAreaView(722, out var av722));
        double nx = av722.Cx - av723.Cx, ny = av722.Cy - av723.Cy;
        double nlen = Math.Sqrt(nx * nx + ny * ny);
        Assert.True(((altRes.TargetX - av723.Cx) * (nx / nlen) + (altRes.TargetY - av723.Cy) * (ny / nlen)) >= -4.0);

        // Memory expired must restore default target cleanly
        var expRes = trav.EvaluateTraversal(nav, route, 0, 1220.4f, 118.8f, -163.7f, 723, mem, currentTick: 2281);
        Assert.Equal(baseRes.TargetX, expRes.TargetX, 2);
        Assert.Equal(baseRes.TargetY, expRes.TargetY, 2);

        // P2 #9: Limpeza de PostRecoveryMemory em topoProgressed (avanco para 722) via EvaluateBotTick
        var coordTopo = CreateCoordinatorWithPlan(out _, new[] { 723, 722, 724 });
        coordTopo.BotA!.PostRecoveryMemory = mem;
        coordTopo.EvaluateBotTick(2, 110, 1191.5f, 135.5f, -162.0f, 120.0, "weapon_ak47", true, true,
            false, false, false, false, true, true, false, 200.0, 100.0, true, nav, 722, 1, 100, true);
        Assert.Null(coordTopo.BotA.PostRecoveryMemory);

        // P2 #9: Limpeza de PostRecoveryMemory em AbortAndReturn (enemyVisible com continuityContext == null) via EvaluateBotTick
        var coordPreempt = CreateCoordinatorWithPlan(out _, new[] { 723, 722, 724 });
        var stPreempt = coordPreempt.BotA!;
        stPreempt.PostRecoveryMemory = mem;
        coordPreempt.EvaluateBotTick(2, 110, 1220.4f, 118.8f, -163.7f, 120.0, "weapon_ak47", true, true,
            enemyVisible: true, hasContact: false, tookDamage: false, criticalSound: false,
            c4Valid: true, objectiveValid: true, plantIntent: false,
            nearestTeammateDistU: 200.0, nearestTeammateSpeedUps: 100.0, occupancyCleanAtHandoff: true,
            nav: nav, currentNavAreaId: 723, activeWeaponHandle: 1, nextPrimaryAttackTick: 100, ammoOrSecondaryValid: true);
        Assert.Null(stPreempt.PostRecoveryMemory);

        // P0 must prefer candidate diverse from pre-recovery failedDir
        var p0Rec = steer.SelectTopologicalRecoveryNode(
            nav, route, 0, 1, 1190.3f, 119.9f, -163.9f,
            tryTraceWall: (_, _, _, _, _, _) => false,
            failedDirX: -0.94, failedDirY: 0.35);
        Assert.True(p0Rec.Valid);
        double rdx = p0Rec.TargetX - 1190.3, rdy = p0Rec.TargetY - 119.9;
        double rlen = Math.Sqrt(rdx * rdx + rdy * rdy);
        double dot = (rdx / rlen) * (-0.94) + (rdy / rlen) * 0.35;
        Assert.True(dot < 0.35, $"P0 recovery repeated failedDir (dot={dot:F2}, node={p0Rec.NodeStrategy})");
        _output.WriteLine($"C1 PASS: base=({baseRes.TargetX:F1},{baseRes.TargetY:F1}) alt=({altRes.TargetX:F1},{altRes.TargetY:F1}) distBlocked={distToBlocked:F1}u p0Dot={dot:F2}");
    }

    [Fact] // Causa 1A (W44_PORTAL_743_783): M1 nao cruza de volta sobre BlockedAnchor em portal medio
    public void C1_M1_DoesNotCrossBackThroughBlockedAnchorOnMediumPortal_743_783()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        int[] areas = { 743, 783, 789 };
        var route = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "c1_743", "h_c1_743", areas,
            new[] { new PositioningV4Waypoint(1153.5f, 294.0f, -252.0f, 789, "OPENING_TRANSIT_ROUTE") }, 200, 1000, 1500, 14000);

        var baseRes = trav.EvaluateTraversal(nav, route, 0, 1135.8f, 243.0f, -238.4f, 743);
        var mem = new PostRecoveryPortalMemory(
            baseRes.PortalDigest, 743, 783,
            BlockedAnchorX: 1135.8f, BlockedAnchorY: 243.0f,
            FailedDirX: -0.012, FailedDirY: 1.0,
            EscapeEndX: 1122.2f, EscapeEndY: 243.0f,
            ExpiresAtTick: 2100);

        var alt = trav.EvaluateTraversal(nav, route, 0, 1122.2f, 243.0f, -237.5f, 743, mem, currentTick: 1985);
        Assert.True(alt.TargetX < 1135.8f, $"M1 crossed back east of BlockedAnchor: tgt=({alt.TargetX:F1},{alt.TargetY:F1})");
        double segDist = PositioningV4CorridorSteeringController.PointToSegmentDistance2D(
            1135.8, 243.0, 1122.2, 243.0, alt.TargetX, alt.TargetY);
        Assert.True(segDist >= 13.0, $"M1 path passed too close to BlockedAnchor: segDist={segDist:F2}u");

        // P2 R3 / P1 R4: banda 12..17.9u com recuo perpendicular atras de BlockedAnchor ((1135.8, 229.4), 13.6u atras)
        // NAO deve descartar os 4 candidatos nem cair no fallback baseRes (segDist=0.09u sobre BlockedAnchor).
        var basePerp = trav.EvaluateTraversal(nav, route, 0, 1135.8f, 229.4f, -238.4f, 743);
        var memPerp = mem with { EscapeEndX = 1135.8f, EscapeEndY = 229.4f };
        var altPerp = trav.EvaluateTraversal(nav, route, 0, 1135.8f, 229.4f, -238.4f, 743, memPerp, currentTick: 1985);
        double perpDistBlocked = Math.Sqrt(Math.Pow(altPerp.TargetX - 1135.8, 2) + Math.Pow(altPerp.TargetY - 243.0, 2));
        double perpSegDist = PositioningV4CorridorSteeringController.PointToSegmentDistance2D(
            1135.8, 243.0, 1135.8, 229.4, altPerp.TargetX, altPerp.TargetY);
        Assert.True(altPerp.TargetX != basePerp.TargetX || altPerp.TargetY != basePerp.TargetY,
            $"M1 perpendicular escape fell back to default target ({basePerp.TargetX:F2},{basePerp.TargetY:F2})");
        Assert.True(perpSegDist >= 10.0, $"M1 perpendicular path passed too close to BlockedAnchor: segDist={perpSegDist:F2}u");
        Assert.True(perpDistBlocked >= 28.0, $"M1 perpendicular escape collapsed onto BlockedAnchor: tgt=({altPerp.TargetX:F1},{altPerp.TargetY:F1}) dist={perpDistBlocked:F2}u");
        _output.WriteLine($"C1_743 PASS: tgt=({alt.TargetX:F1},{alt.TargetY:F1},{alt.TargetZ:F1}) segDist={segDist:F2}u perpTgt=({altPerp.TargetX:F1},{altPerp.TargetY:F1}) perpSegDist={perpSegDist:F2}u perpDist={perpDistBlocked:F2}u");
    }

    [Fact] // C2
    public void C2_ActiveRecoveryWithPhysicalProgressDoesNotBurnStuckWindow()
    {
        var stuck = new PositioningV4StuckAndRecoveryController();
        // Trigger initial stuck -> consumes 1/phase recovery
        StuckEvaluationDecision d = default!;
        for (int t = 1; t <= 64; t++)
        {
            d = stuck.Evaluate(new StuckEvaluationInput(2, t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.1, 0.0, 5.0, true, 999, 0, false, false, 1190.0, 120.0));
        }
        Assert.True(d.ShouldAttemptBoundedRecovery);
        Assert.Equal(1, stuck.GetPhaseRecoveries(2, PositioningV4ExecutionPhase.OPENING_TRANSIT));

        // 40 ticks of intentional retreat with physical progress MUST NOT burn _noProgressTicks
        for (int t = 65; t <= 104; t++)
        {
            var r = stuck.Evaluate(new StuckEvaluationInput(2, t, PositioningV4ExecutionPhase.OPENING_TRANSIT,
                2.0, -2.0, 140.0, true, 999, 0, false, false, 1190.0 + (t - 64) * 0.8, 120.0,
                InActiveRecovery: true, RecoveryPhysicalProgressMade: true));
            Assert.False(r.MustCancelFailClosed);
            Assert.Equal("ACTIVE_RECOVERY_MAKING_PHYSICAL_PROGRESS", r.Reason);
        }

        // After recovery finishes, full 63 stalled ticks must NOT prematurely exhaust; 64th must!
        for (int t = 105; t <= 167; t++)
        {
            var post = stuck.Evaluate(new StuckEvaluationInput(2, t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.0, 0.0, 0.0, true, 999, 0, false, false, 1222.0, 116.0));
            Assert.False(post.MustCancelFailClosed, $"Premature exhaust at tick offset {t - 104}");
        }
        var exhaust = stuck.Evaluate(new StuckEvaluationInput(2, 168, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.0, 0.0, 0.0, true, 999, 0, false, false, 1222.0, 116.0));
        Assert.True(exhaust.MustCancelFailClosed);
        Assert.Equal("V4_RECOVERY_BUDGET_EXHAUSTED", exhaust.Reason);
    }

    [Fact] // C3
    public void C3_ActiveRecoveryWithoutPhysicalProgressCancelsFailClosedWithoutInfiniteLoop()
    {
        var stuck = new PositioningV4StuckAndRecoveryController();
        for (int t = 1; t <= 64; t++)
            stuck.Evaluate(new StuckEvaluationInput(2, t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.0, 0.0, 0.0, true, 999, 0, false, false, 1190.0, 120.0));

        // Recovery active but NO physical progress (bot pinned) -> MUST keep counting and exhaust at 64 ticks
        StuckEvaluationDecision last = default!;
        for (int t = 65; t <= 128; t++)
        {
            last = stuck.Evaluate(new StuckEvaluationInput(2, t, PositioningV4ExecutionPhase.OPENING_TRANSIT,
                0.0, 0.0, 0.0, true, 999, 0, false, false, 1190.0, 120.0,
                InActiveRecovery: true, RecoveryPhysicalProgressMade: false));
        }
        Assert.True(last.MustCancelFailClosed);
        Assert.Equal("V4_RECOVERY_BUDGET_EXHAUSTED", last.Reason);
    }

    [Fact] // B1_M1_M2_PORTAL_723_722 (105410): BodyBlockYield NAO pode congelar recovery ativo e exaure fail-closed no 64o tick
    public void C2_ActiveRecoveryNeverFreezesOnBodyBlockYield()
    {
        var stuck = new PositioningV4StuckAndRecoveryController();
        // Consumir budget 1/phase (64 ticks iniciais sem aliado)
        for (int t = 1; t <= 64; t++)
            stuck.Evaluate(new StuckEvaluationInput(1, t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.0, 0.0, 0.0, true, 999.0, 0.0, false));
        StuckEvaluationDecision last = default!;
        for (int t = 65; t <= 128; t++)
        {
            last = stuck.Evaluate(new StuckEvaluationInput(
                BotSlot: 1, Tick: t, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
                DisplacementUnits: 0.0, NavProgressUnits: 0.0, ObservedSpeedUps: 0.0,
                CommandedMovement: true,
                NearestTeammateDistanceUnits: 36.0, NearestTeammateSpeedUps: 0.0,
                InsideNarrowChoke: false,
                InActiveRecovery: true, RecoveryPhysicalProgressMade: false));
            Assert.False(last.ShouldYieldForBodyBlock, $"Active recovery frozen by BodyBlockYield at tick {t}");
        }
        Assert.True(last.MustCancelFailClosed);
        Assert.Equal("V4_RECOVERY_BUDGET_EXHAUSTED", last.Reason);
    }

    [Fact] // P1 #1 + P2 #7 + P2 #9 end-to-end via EvaluateBotTick
    public void C2_C3_EndToEnd_DeadbandOscillationAndSubProbeInit_ViaEvaluateBotTick()
    {
        var nav = LoadMirageNav();

        // 1) Deadband P1 #1: avanca apenas 0.60u (< 0.75u) em direcao ao alvo de recovery e para -> DEVE esgotar fail-closed
        var coordDead = CreateCoordinatorWithPlan(out _, new[] { 723, 722, 724 });
        var stDead = coordDead.BotA!;
        float x0 = 1190.3f, y0 = 119.9f, z0 = -163.9f;
        int t = 101;
        for (; t <= 180; t++)
        {
            coordDead.EvaluateBotTick(2, t, x0, y0, z0, 0.0, "weapon_ak47", true, true,
                false, false, false, false, true, true, false, 200.0, 100.0, true, nav, 723, 1, 100, true);
            if (stDead.ActiveRecoveryUntilTick >= t) break;
        }
        Assert.True(stDead.ActiveRecoveryUntilTick >= t, "Recovery did not start in EvaluateBotTick");
        double rdx = stDead.ActiveRecoveryX - x0, rdy = stDead.ActiveRecoveryY - y0;
        double rlen = Math.Sqrt(rdx * rdx + rdy * rdy);
        Assert.True(rlen > 1.0);
        float xDead = (float)(x0 + (rdx / rlen) * 0.60);
        float yDead = (float)(y0 + (rdy / rlen) * 0.60);
        V4BotTickCommand lastDead = default!;
        for (int k = 1; k <= 70; k++)
        {
            t++;
            lastDead = coordDead.EvaluateBotTick(2, t, xDead, yDead, z0, 0.0, "weapon_ak47", true, true,
                false, false, false, false, true, true, false, 200.0, 100.0, true, nav, 723, 1, 100, true);
            if (!lastDead.V4Controlling) break;
        }
        Assert.False(lastDead.V4Controlling);
        Assert.Equal("V4_RECOVERY_BUDGET_EXHAUSTED", lastDead.Reason);

        // 2) Oscilacao lateral P2 #7 + Sub-probe init P1 #1: oscilacao lateral +/-1.5u a speed2D=120
        // nao pode mascarar travamento e sub-probe P1 deve inicializar BestDistToTarget finito (nunca double.MaxValue)
        var coordOsc = CreateCoordinatorWithPlan(out _, new[] { 723, 722, 724 });
        var stOsc = coordOsc.BotA!;
        t = 101;
        for (; t <= 180; t++)
        {
            coordOsc.EvaluateBotTick(2, t, x0, y0, z0, 0.0, "weapon_ak47", true, true,
                false, false, false, false, true, true, false, 200.0, 100.0, true, nav, 723, 1, 100, true);
            if (stOsc.ActiveRecoveryUntilTick >= t) break;
        }
        Assert.True(stOsc.ActiveRecoveryUntilTick >= t);
        double odx = stOsc.ActiveRecoveryX - x0, ody = stOsc.ActiveRecoveryY - y0;
        double olen = Math.Sqrt(odx * odx + ody * ody);
        float px = (float)(-ody / olen), py = (float)(odx / olen);
        bool sawSubProbeFinite = false;
        V4BotTickCommand lastOsc = default!;
        for (int k = 1; k <= 75; k++)
        {
            t++;
            float sign = (k % 2 == 0) ? 1.5f : -1.5f;
            float ox = x0 + px * sign;
            float oy = y0 + py * sign;
            lastOsc = coordOsc.EvaluateBotTick(2, t, ox, oy, z0, 120.0, "weapon_ak47", true, true,
                false, false, false, false, true, true, false, 200.0, 100.0, true, nav, 723, 1, 100, true);
            if (stOsc.ActiveRecoverySubProbe >= 1 && stOsc.ActiveRecoveryUntilTick >= t)
            {
                sawSubProbeFinite = double.IsFinite(stOsc.ActiveRecoveryBestDistToTarget)
                    && stOsc.ActiveRecoveryBestDistToTarget < 1000.0;
            }
            if (!lastOsc.V4Controlling) break;
        }
        Assert.True(sawSubProbeFinite, "Expected P1 sub-probe to initialize finite ActiveRecoveryBestDistToTarget");
        Assert.False(lastOsc.V4Controlling);
        Assert.Equal("V4_RECOVERY_BUDGET_EXHAUSTED", lastOsc.Reason);
    }

    [Fact] // P1 #2: entrar em narrow choke durante recovery NAO reseta stuck nem grava PostRecoveryMemory
    public void C2_ChokeEntryDuringActiveRecovery_DoesNotResetStuckOrWriteMemory()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoordinatorWithPlan(out _, new[] { 1139, 1219, 1224, 1232 });
        var st = coord.BotA!;
        float x = -1395.0f, y = 700.0f, z = -72.0f;
        V4BotTickCommand cmd = default!;
        // 63 ticks parados dentro do choke certificado 1139->1219
        for (int t = 101; t <= 163; t++)
        {
            if (t == 163)
            {
                // Simula recovery iniciado fora (>18u de distancia) encerrando ao entrar no choke no tick 163
                st.ActiveRecoveryStartTick = 120;
                st.ActiveRecoveryUntilTick = 180;
                st.ActiveRecoveryOriginX = -1350.6f;
                st.ActiveRecoveryOriginY = 726.1f;
                st.ActiveRecoveryPortalDigest = "choketest";
            }
            cmd = coord.EvaluateBotTick(2, t, x, y, z, 0.0, "weapon_ak47", true, true,
                false, false, false, false, true, true, false, 200.0, 100.0, true, nav, 1139, 1, 100, true);
        }
        Assert.True(cmd.V4Controlling);
        Assert.Equal(-1, st.ActiveRecoveryUntilTick);
        Assert.Null(st.PostRecoveryMemory);

        // Tick 164 (64o tick sem progresso): como o contador NAO foi zerado no choke, DEVE cancelar fail-closed agora!
        var cancel = coord.EvaluateBotTick(2, 164, x, y, z, 0.0, "weapon_ak47", true, true,
            false, false, false, false, true, true, false, 200.0, 100.0, true, nav, 1139, 1, 100, true);
        Assert.False(cancel.V4Controlling);
        Assert.Equal("STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED", cancel.Reason);
    }

    [Fact] // C4
    public void C4_OffRouteOvershootRejoinsWithoutArtificialIndexAdvanceOr180Oscillation()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        // Real 1139->1219->1224->1232 sequence from R13 s1
        int[] areas = { 1139, 1219, 1224, 1232 };
        var route = new PositioningV4PhaseRoute("FINAL_APPROACH_V3_ROUTE", "c4", "h_c4", areas,
            new[] { new PositioningV4Waypoint(-1454.5f, 700.0f, -48.7f, 1232, "FINAL_APPROACH_V3_ROUTE") }, 200, 1000, 1500, 18000);

        // Bot overshot past 1139->1219 and landed in off-route area 1227 (-1436.2, 689.7, -48.0)
        var res = trav.EvaluateTraversal(nav, route, 0, -1436.2f, 689.7f, -48.0f, 1227);
        Assert.NotEqual(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED, res.State);
        Assert.Equal(0, res.NextAreaIndex); // MUST NOT advance NavAreaIndex artificially!
        Assert.False(res.PortalAdvanced);
        Assert.True(res.OffRouteOvershootRejoin);
        Assert.Equal("OFF_ROUTE_OVERSHOOT_REJOIN", res.AdvancementReason);
        Assert.True(res.TargetX < -1436.2f, $"Expected forward rejoin target westward toward 1232, got ({res.TargetX:F1},{res.TargetY:F1})");

        // P2 #6: OFF_ROUTE_RETURN_TO_SRC (fim de fase {723,722}, bot em area adjacente larga 725 conectada a srcArea 723,
        // apos o plano do portal 723->722: signedDist ~ +19.3u >= 8.0u) NAO deve marcar OffRouteOvershootRejoin=true
        var retRoute = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "c4_ret", "h_c4_ret", new[] { 723, 722 },
            new[] { new PositioningV4Waypoint(1191.5f, 135.5f, -162.0f, 722, "OPENING_TRANSIT_ROUTE") }, 200, 1000, 1500, 14000);
        var ret = trav.EvaluateTraversal(nav, retRoute, 0, 1180.0f, 145.0f, -163.3f, 725);
        Assert.Equal(PositioningV4PortalTraversalState.PORTAL_ALIGNMENT, ret.State);
        Assert.Equal("OFF_ROUTE_RETURN_TO_SRC", ret.AdvancementReason);
        Assert.Equal(0, ret.NextAreaIndex);
        Assert.False(ret.OffRouteOvershootRejoin);

        // P1 #3: FORWARD_NEAREST_AREA_SNAP_CROSSED_NARROW positivo (dentro de safeLateralLimit) vs negativo (fora lateralmente)
        var snapOk = trav.EvaluateTraversal(nav, route, 0, -1434.0f, 702.0f, -56.7f, 1224);
        Assert.True(snapOk.PortalAdvanced);
        Assert.Equal("FORWARD_NEAREST_AREA_SNAP_CROSSED_NARROW", snapOk.AdvancementReason);
        Assert.Equal(2, snapOk.NextAreaIndex);

        var snapLatOut = trav.EvaluateTraversal(nav, route, 0, -1434.0f, 802.0f, -56.7f, 1224);
        Assert.False(snapLatOut.PortalAdvanced);
        Assert.NotEqual("FORWARD_NEAREST_AREA_SNAP_CROSSED_NARROW", snapLatOut.AdvancementReason);

        _output.WriteLine($"C4 PASS: reason={res.AdvancementReason} tgt=({res.TargetX:F1},{res.TargetY:F1},{res.TargetZ:F1}) idx={res.NextAreaIndex} ret={ret.AdvancementReason} snapOk={snapOk.NextAreaIndex}");
    }

    [Fact] // C5
    public void C5_LowObstacleDetectedOnFlatGroundWithoutBlockingWalkableStep()
    {
        var nav = LoadMirageNav();
        var steer = new PositioningV4CorridorSteeringController();
        int[] areas = { 723, 722, 724 };
        var route = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "c5", "h_c5", areas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT_ROUTE") }, 200, 1000, 1500, 14000);

        int lowProbeHits = 0;
        // P1 #4: obstaculo de 20u (invisivel em z+24u, bloqueando em z+19u) em Y >= 122 (estritamente acima de sv_stepsize=18u)
        bool? LowPropWall(float ax, float ay, float az, float bx, float by, float bz)
        {
            float midZ = (az + bz) * 0.5f - (-163.9f);
            if (midZ <= 20.5f && (ay >= 122.0f || by >= 122.0f))
            {
                lowProbeHits++;
                return true;
            }
            return false;
        }

        var rec = steer.SelectTopologicalRecoveryNode(nav, route, 0, 1, 1190.3f, 119.9f, -163.9f, LowPropWall);
        Assert.True(lowProbeHits > 0, "Expected low-height probe (z+19u) to fire on flat ground");
        Assert.True(rec.Valid);
        Assert.True(rec.TargetY < 122.0f, $"Expected recovery avoiding low prop at Y>=122, got ({rec.TargetX:F1},{rec.TargetY:F1})");

        // P1 #4: degrau/meio-fio caminhavel de 15u (<= 18u) em piso plano NAO pode disparar falso positivo em z+19u
        var recCurb = steer.SelectTopologicalRecoveryNode(nav, route, 0, 1, 1190.3f, 119.9f, -163.9f,
            tryTraceWall: (_, _, az, _, _, bz) => ((az + bz) * 0.5f - (-163.9f)) <= 15.0f);
        Assert.True(recCurb.Valid);

        // Teste simetrico A/B de preferencia 3D (IsHullSegmentClear) no corredor largo 743->783->789 (centroide 1144.2, 210.1, -227.5),
        // onde existem candidatos tangenciais estritamente dentro de 743 tanto a oeste (X<1144) quanto a leste (X>1144).
        int hullCalls = 0;
        var hullRoute = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "c5_hull", "h_c5_hull", new[] { 743, 783, 789 },
            new[] { new PositioningV4Waypoint(1153.5f, 294.0f, -252.0f, 789, "OPENING_TRANSIT_ROUTE") }, 200, 1000, 1500, 14000);
        var hullEast = steer.SelectTopologicalRecoveryNode(nav, hullRoute, 0, 1, 1144.2f, 210.1f, -227.5f,
            tryTraceWall: (_, _, _, _, _, _) => false,
            tryTraceNavHull: (_, _, _, bx, _, _) => { hullCalls++; return bx < 1144.0f; });
        Assert.True(hullCalls > 0);
        Assert.True(hullEast.Valid && hullEast.TargetX > 1144.0f, $"Expected east hull-clear candidate X>1144, got ({hullEast.TargetX:F1},{hullEast.TargetY:F1})");

        var hullWest = steer.SelectTopologicalRecoveryNode(nav, hullRoute, 0, 1, 1144.2f, 210.1f, -227.5f,
            tryTraceWall: (_, _, _, _, _, _) => false,
            tryTraceNavHull: (_, _, _, bx, _, _) => { hullCalls++; return bx > 1144.0f; });
        Assert.True(hullWest.Valid && hullWest.TargetX < 1144.0f, $"Expected west hull-clear candidate X<1144, got ({hullWest.TargetX:F1},{hullWest.TargetY:F1})");

        // Causa 1B (W44_PORTAL_743_783): quando tryTraceWall (eixo central) esta livre mas tryTraceNavHull bloqueia
        // todos os candidatos (corredor estreito <29u com aliado), recovery NAO deve sofrer hard-reject.
        var narrowOk = steer.SelectTopologicalRecoveryNode(nav, hullRoute, 0, 1, 1144.2f, 210.1f, -227.5f,
            tryTraceWall: (_, _, _, _, _, _) => false,
            tryTraceNavHull: (_, _, _, _, _, _) => true);
        Assert.True(narrowOk.Valid);

        // Walkable step (389->504) must remain valid with line fallback (bz - az > 6.5 skips z+19 flat probe)
        var stepRoute = new PositioningV4PhaseRoute("STAGING_APPROACH_ROUTE", "c5_step", "h_c5_step", new[] { 389, 504 },
            new[] { new PositioningV4Waypoint(-690f, 546f, -82f, 504, "STAGING_APPROACH_ROUTE") }, 200, 1000, 1500, 14000);
        var stepRec = steer.SelectTopologicalRecoveryNode(nav, stepRoute, 0, 0, -690.5f, 546.1f, -94.0f,
            tryTraceWall: (_, _, az, _, _, bz) => az <= -82.0f && bz <= -82.0f);
        Assert.True(stepRec.Valid);
        _output.WriteLine($"C5 PASS: lowProbeHits={lowProbeHits} hullCalls={hullCalls} tgtY={rec.TargetY:F1}");
    }

    [Fact] // C6
    public void C6_AllyBodyBlockYieldRespects38TickBudgetAndAvoidsBlocker()
    {
        var stuck = new PositioningV4StuckAndRecoveryController();
        // 15 ticks below window
        for (int t = 1; t <= 15; t++)
        {
            var r = stuck.Evaluate(new StuckEvaluationInput(2, t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.0, 0.0, 0.0, true, 36.0, 0.0, false));
            Assert.False(r.ShouldYieldForBodyBlock);
        }
        // Next 38 ticks yield cleanly
        for (int t = 16; t <= 53; t++)
        {
            var r = stuck.Evaluate(new StuckEvaluationInput(2, t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.0, 0.0, 0.0, true, 36.0, 0.0, false));
            Assert.True(r.ShouldYieldForBodyBlock);
            Assert.False(r.MustCancelFailClosed);
        }
        // Beyond 38 ticks must promote out of yield into normal stuck counting
        var promoted = stuck.Evaluate(new StuckEvaluationInput(2, 54, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.0, 0.0, 0.0, true, 36.0, 0.0, false));
        Assert.False(promoted.ShouldYieldForBodyBlock);

        // Recovery must avoid blocker position
        var nav = LoadMirageNav();
        var steer = new PositioningV4CorridorSteeringController();
        int[] areas = { 960, 962, 1068 };
        var route = new PositioningV4PhaseRoute("STAGING_APPROACH_ROUTE", "c6", "h_c6", areas,
            new[] { new PositioningV4Waypoint(733f, -1174f, -256.5f, 1068, "STAGING_APPROACH_ROUTE") }, 200, 1000, 1500, 14000);
        var rec = steer.SelectTopologicalRecoveryNode(nav, route, 0, 1, 750.1f, -1146.8f, -258.2f,
            tryTraceWall: (_, _, _, _, _, _) => false, blockerX: 765.0f, blockerY: -1110.0f);
        Assert.True(rec.Valid);
        double dBlk = Math.Sqrt(Math.Pow(rec.TargetX - 765.0, 2) + Math.Pow(rec.TargetY - (-1110.0), 2));
        Assert.True(dBlk >= PositioningV4CorridorSteeringController.MinBlockerEndpointRejectUnits, $"dBlk={dBlk:F1}u");
    }

    [Fact] // C7
    public void C7_NarrowChokeStillCancelsFailClosedWhenPhysicallyInsideChoke()
    {
        var stuck = new PositioningV4StuckAndRecoveryController();
        StuckEvaluationDecision last = default!;
        for (int t = 1; t <= 64; t++)
        {
            last = stuck.Evaluate(new StuckEvaluationInput(2, t, PositioningV4ExecutionPhase.FINAL_APPROACH_V3,
                0.0, 0.0, 0.0, true, 999.0, 0.0, InsideNarrowChoke: true));
        }
        Assert.True(last.MustCancelFailClosed);
        Assert.Equal("STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED", last.Reason);
    }

    [Fact] // C8
    public void C8_PhaseChangeDuringRecoveryClearsActiveStateAndPostRecoveryMemory()
    {
        var nav = LoadMirageNav();
        int[] open = { 723, 722 };
        int[] stg = { 722, 724 };
        var coord = CreateCoordinatorWithPlan(out _, open, stg, stg);
        var st = coord.BotA!;
        st.ActiveRecoveryStartTick = 110;
        st.ActiveRecoveryUntilTick = 150;
        st.ActiveRecoveryPortalDigest = "deadbeef";
        st.PostRecoveryMemory = new PostRecoveryPortalMemory("deadbeef", 723, 722, 1190f, 120f, -1, 0, 1222f, 116f, 300);

        // Bot physically reaches 722 with primary ready across stability ticks -> transitions OPENING_TRANSIT -> STAGING_APPROACH
        V4BotTickCommand cmd = default!;
        for (int t = 120; t <= 126; t++)
        {
            cmd = coord.EvaluateBotTick(
                botSlot: 2, tick: t,
                x: 1191.5f, y: 135.5f, z: -162.0f, speed2D: 120.0,
                activeWeapon: "weapon_ak47", weaponDeployReady: true,
                isAlive: true, enemyVisible: false, hasContact: false, tookDamage: false, criticalSound: false,
                c4Valid: true, objectiveValid: true, plantIntent: false,
                nearestTeammateDistU: 200.0, nearestTeammateSpeedUps: 100.0,
                occupancyCleanAtHandoff: true,
                nav: nav, currentNavAreaId: 722, activeWeaponHandle: 1, nextPrimaryAttackTick: 100, ammoOrSecondaryValid: true);
            if (st.Phase == PositioningV4ExecutionPhase.STAGING_APPROACH) break;
        }

        Assert.True(cmd.V4Controlling);
        Assert.Equal(PositioningV4ExecutionPhase.STAGING_APPROACH, st.Phase);
        Assert.Equal(-1, st.ActiveRecoveryUntilTick);
        Assert.Equal("NONE", st.ActiveRecoveryStrategy);
        Assert.Null(st.PostRecoveryMemory);
    }

    [Fact] // C9
    public void C9_HealthyPortalWithoutRecoveryPreservesExactDefaultSteering()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        int[] areas = { 725, 723, 722 };
        var route = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "c9", "h_c9", areas,
            new[] { new PositioningV4Waypoint(1191.5f, 135.5f, -162f, 722, "OPENING_TRANSIT_ROUTE") }, 200, 1000, 1500, 14000);

        var rNoMem = trav.EvaluateTraversal(nav, route, 0, 1275.5f, 94.0f, -163.3f, 725);
        var rOtherDigest = trav.EvaluateTraversal(nav, route, 0, 1275.5f, 94.0f, -163.3f, 725,
            new PostRecoveryPortalMemory("other_digest", 1, 2, 0f, 0f, 1, 0, 10f, 10f, 99999), 500);
        Assert.Equal(rNoMem.TargetX, rOtherDigest.TargetX, 3);
        Assert.Equal(rNoMem.TargetY, rOtherDigest.TargetY, 3);
        Assert.Equal(rNoMem.State, rOtherDigest.State);
        Assert.False(rNoMem.OffRouteOvershootRejoin);
        Assert.NotEqual(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED, rNoMem.State);
    }

    [Fact] // C10
    public void C10_ImpossibleRecoveryAndUnreachableOffRouteCancelFailClosedWithinFrozenBudgets()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController();
        int[] areas = { 723, 722, 724 };
        var route = new PositioningV4PhaseRoute("OPENING_TRANSIT_ROUTE", "c10", "h_c10", areas,
            new[] { new PositioningV4Waypoint(1134f, 143f, -160.7f, 724, "OPENING_TRANSIT_ROUTE") }, 200, 1000, 1500, 14000);

        // Bot far off-route ahead of portal plane with disconnected area ID (1496) -> must fail closed
        var fail = trav.EvaluateTraversal(nav, route, 0, 0f, -1760f, -108f, 1496);
        Assert.Equal(PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED, fail.State);
        Assert.Equal("OFF_ROUTE_UNRECOVERABLE", fail.AdvancementReason);
        Assert.False(fail.CertifiedPortalConditionsValid);

        // Budget exhaustion after 1 recovery/phase
        var stuck = new PositioningV4StuckAndRecoveryController();
        for (int t = 1; t <= 64; t++)
            stuck.Evaluate(new StuckEvaluationInput(5, t, PositioningV4ExecutionPhase.STAGING_APPROACH, 0.0, 0.0, 0.0, true, 999, 0, false));
        StuckEvaluationDecision last = default!;
        for (int t = 65; t <= 128; t++)
            last = stuck.Evaluate(new StuckEvaluationInput(5, t, PositioningV4ExecutionPhase.STAGING_APPROACH, 0.0, 0.0, 0.0, true, 999, 0, false));
        Assert.True(last.MustCancelFailClosed);
        Assert.Equal("V4_RECOVERY_BUDGET_EXHAUSTED", last.Reason);
    }

    [Fact] // Regression across all 6 target portals
    public void Regression_SixTargetPortals_SegmentAndTraversalInvariants()
    {
        var nav = LoadMirageNav();
        var pairs = new (int From, int To, bool ExpectSegment)[]
        {
            (723, 722, true),
            (722, 724, true),
            (1139, 1219, true),
            (960, 962, true),
            (389, 504, true),
            (510, 573, false), // disjunta -> usa TryGetClosestBoundaryBridgePoint
        };
        foreach (var (from, to, expectSeg) in pairs)
        {
            bool hasSeg = nav.TryGetPortalSegment(from, to, out float x0, out float y0, out _, out float x1, out float y1, out _);
            if (expectSeg)
            {
                Assert.True(hasSeg, $"Expected portal segment for {from}->{to}");
                double len = Math.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));
                Assert.True(len > 1.0, $"Degenerate segment for {from}->{to}: len={len}");
            }
            else
            {
                Assert.True(nav.TryGetClosestBoundaryBridgePoint(from, to, out _, out _, out _), $"Expected boundary bridge for {from}->{to}");
            }
        }
    }
}
