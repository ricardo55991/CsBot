using System;
using System.IO;
using System.Reflection;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4HandoffCompletion2B12R3Tests
{
    private static NavMeshGraph LoadMirageNavMesh()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var nav = NavMeshGraph.LoadFromFile(Path.Combine(dir!.FullName, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void PortalTraversal_ProximityBehindPortalPlane_DoesNotAdvanceIndex()
    {
        var nav = LoadMirageNavMesh();
        var ctrl = new PositioningV4CertifiedPortalTraversalController();
        // Area 611 -> 693 -> 704 -> 740 -> 749 (trecho real de B Apps)
        var route = new PositioningV4PhaseRoute(
            "STAGING_APPROACH_ROUTE", "test_b_apps_611", "hash_611",
            new[] { 524, 611, 693, 704, 740, 749 },
            Array.Empty<PositioningV4Waypoint>(), 250.0, 1000.0, 1400.0, 18000.0);

        Assert.True(nav.TryGetAreaView(611, out var av611));
        Assert.True(nav.TryGetPortalMidpoint(611, 693, out float pmx, out float pmy, out float pmz));

        // Bot dentro de Area 611, a <= 56u mas ATRAS do plano do portal 611->693 -> NAO PODE AVANCAR!
        var res = ctrl.EvaluateTraversal(nav, route, currentAreaIndex: 1,
            botX: av611.Cx, botY: av611.Cy, botZ: av611.Cz, currentNavAreaId: 611);

        Assert.Equal(1, res.NextAreaIndex);
        Assert.False(res.PortalAdvanced);
        Assert.NotEqual(PositioningV4PortalTraversalState.PORTAL_EXIT_CONFIRMED, res.State);
        Assert.True(res.UseCertifiedLocalPortalTargetOnly);
    }

    [Fact]
    public void PortalTraversal_ConsecutiveShortPortals_AdvanceExactlyOneAtATime_AndPrevent611To704Jump()
    {
        var nav = LoadMirageNavMesh();
        var ctrl = new PositioningV4CertifiedPortalTraversalController();
        var route = new PositioningV4PhaseRoute(
            "STAGING_APPROACH_ROUTE", "test_b_apps_611", "hash_611",
            new[] { 524, 611, 693, 704, 740, 749 },
            Array.Empty<PositioningV4Waypoint>(), 250.0, 1000.0, 1400.0, 18000.0);

        // Bot entra fisicamente em 693 -> avanca exatamente de 1 (611->693) para 2 (693->704), NUNCA pula para 704->740!
        Assert.True(nav.TryGetAreaView(693, out var av693));
        var r1 = ctrl.EvaluateTraversal(nav, route, currentAreaIndex: 1,
            botX: av693.Cx, botY: av693.Cy, botZ: av693.Cz, currentNavAreaId: 693);
        Assert.Equal(2, r1.NextAreaIndex);
        Assert.True(r1.PortalAdvanced);
        Assert.Equal(PositioningV4PortalTraversalState.PORTAL_EXIT_CONFIRMED, r1.State);

        // Mesmo tick repetido em 693 (oscilacao de projecao) NAO causa duplo avanco
        var r2 = ctrl.EvaluateTraversal(nav, route, currentAreaIndex: 2,
            botX: av693.Cx, botY: av693.Cy, botZ: av693.Cz, currentNavAreaId: 693);
        Assert.Equal(2, r2.NextAreaIndex);
        Assert.False(r2.PortalAdvanced);
    }

    [Fact]
    public void ApplyIsolatedMoveTo_PreservesUseInternalNavSteerFallbackDefaultTrue_ForV3CtTrSingle()
    {
        var method = typeof(NativeCcsBotLocomotionBridge).GetMethod("ApplyIsolatedMoveTo", BindingFlags.Public | BindingFlags.Static);
        Assert.NotNull(method);
        var param = Array.Find(method!.GetParameters(), p => p.Name == "useInternalNavSteerFallback");
        Assert.NotNull(param);
        Assert.True(param!.HasDefaultValue);
        Assert.Equal(true, param.DefaultValue);
    }

    [Fact]
    public void PredictiveWeaponFsm_StartsEarlyAt1650ms_Completes984msDeploy_AndForbidsSlot3AfterStart()
    {
        var fsm = new PositioningV4WeaponReadinessFsm();
        Assert.Equal(1650.0, PositioningV4WeaponReadinessFsm.PredictivePrepWindowMs);
        Assert.Equal(2, PositioningV4WeaponReadinessFsm.MaxSelectionAttempts);

        // A 1500ms (< 1650ms) da risk boundary -> inicia PRIMARY_SWITCH_REQUESTED e proibe faca (slot3)
        var s1 = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 4, Tick: 1000, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 1500.0,
            ActiveWeapon: "weapon_knife", ActiveWeaponHandle: 10, NextPrimaryAttackTick: 900,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        Assert.Equal(PositioningV4WeaponReadinessState.PRIMARY_SWITCH_REQUESTED, s1.State);
        Assert.True(s1.ShouldEmitSwitchCommand);
        Assert.False(s1.AllowKnife);

        // Deploy real de ~984ms (63 ticks) completa antes da risk boundary
        var s2 = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 4, Tick: 1001, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 1480.0,
            ActiveWeapon: "weapon_glock", ActiveWeaponHandle: 88, NextPrimaryAttackTick: 1064,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        Assert.Equal(PositioningV4WeaponReadinessState.PRIMARY_DEPLOYING, s2.State);
        Assert.False(s2.AllowKnife);

        // 2 ticks estaveis apos tick 1064 -> PRIMARY_READY_CONFIRMED com ~450ms de folga!
        fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 4, Tick: 1064, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 500.0,
            ActiveWeapon: "weapon_glock", ActiveWeaponHandle: 88, NextPrimaryAttackTick: 1064,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        var sReady = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 4, Tick: 1065, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 484.0,
            ActiveWeapon: "weapon_glock", ActiveWeaponHandle: 88, NextPrimaryAttackTick: 1064,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        Assert.Equal(PositioningV4WeaponReadinessState.PRIMARY_READY_CONFIRMED, sReady.State);
        Assert.True(sReady.PrimaryReadyConfirmed);
        Assert.False(sReady.AllowKnife); // Nunca volta para slot3 apos iniciar preparacao!
    }

    [Fact]
    public void PhaseDeadline_PreservesNominal14s18s_AllowsOneTickQuantizationOnlyWithSuccess_AndDeniesRealOverrun()
    {
        Assert.Equal(14000.0, PositioningV4TeamExecutionLifecycle.OpeningPhaseDeadlineMs);
        Assert.Equal(18000.0, PositioningV4TeamExecutionLifecycle.StagingApproachDeadlineMs);

        var lc = new PositioningV4TeamExecutionLifecycle("plan_dl", "hash_dl", startTick: 1000);
        lc.TryTransitionTo(PositioningV4ExecutionPhase.PRE_ACTIVATION_VALIDATED, "T", 1000);
        lc.TryTransitionTo(PositioningV4ExecutionPhase.OPENING_TRANSIT, "FREEZE_END", 1000);

        // 897 ticks = 14015.625 ms (overrun de 15.625ms <= 16ms) SEM transicao satisfeita -> REAL_PHASE_OVERRUN (NEGADO!)
        bool exceededReal = lc.IsDeadlineExceededWithQuantization(
            currentTick: 1897, transitionSatisfiedThisTick: false, positiveProgressPrevTick: true,
            out string reasonReal, out bool qUsedReal);
        Assert.True(exceededReal);
        Assert.False(qUsedReal);
        Assert.Contains("PHASE_DEADLINE_EXCEEDED", reasonReal);

        // Mesmo tick 1897 COM transicao satisfeita e progresso positivo -> tolerancia unica de 1 tick autorizada
        bool exceededOk = lc.IsDeadlineExceededWithQuantization(
            currentTick: 1897, transitionSatisfiedThisTick: true, positiveProgressPrevTick: true,
            out _, out bool qUsedOk);
        Assert.False(exceededOk);
        Assert.True(qUsedOk);

        // Nao acumula: segunda chamada na mesma fase e negada
        bool exceededSecond = lc.IsDeadlineExceededWithQuantization(
            currentTick: 1897, transitionSatisfiedThisTick: true, positiveProgressPrevTick: true,
            out _, out bool qUsedSecond);
        Assert.True(exceededSecond);
        Assert.False(qUsedSecond);
    }
}
