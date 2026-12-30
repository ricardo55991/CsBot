using System;
using System.Collections.Generic;
using CsBotManager;
using CsBotManager.Domain;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Bloco 2 TR-02: Testes por classe de comportamento (C1..C16) cobrindo T1..T6 e H-TR-01..03.
/// Preserva invariantes congelados (1/2/38/64), zero conhecimento privilegiado e TAC-05.
/// </summary>
public sealed class TrTacticalContinuityTests
{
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

    private static PositioningV4AtomicExecutionCoordinator CreateCoord(
        out PositioningV4TeamPlan plan,
        int[] openAreas,
        int[]? stgAreas = null,
        int[]? finAreas = null,
        string site = "A")
    {
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true,
        };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags, logDir: "");
        var nav = LoadMirageNav();

        PositioningV4PhaseRoute MakeRoute(string tag, int[] areas, double deadlineMs)
        {
            nav.TryGetAreaView(areas[^1], out var endAv);
            return new PositioningV4PhaseRoute(
                tag, $"r_{tag}", $"h_{tag}", areas,
                new[] { new PositioningV4Waypoint(endAv.Cx, endAv.Cy, endAv.Cz, areas[^1], tag) },
                400, 2000, 3000, deadlineMs);
        }

        var openR = MakeRoute("OPENING_TRANSIT_ROUTE", openAreas, 14000);
        var stgR = MakeRoute("STAGING_APPROACH_ROUTE", stgAreas ?? openAreas, 18000);
        var finR = MakeRoute("FINAL_APPROACH_V3_ROUTE", finAreas ?? openAreas, 18000);

        var sec = site == "B" ? CanonicalSector.B : CanonicalSector.A;
        var gA = new PositioningV4GlobalRoute(true, "", "ga", "gha", "cda", "spot_a", sec, "stg_a", false, Array.Empty<string>(), 1000, 1.0, openR, stgR, finR, 4000, 9000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", "gb", "ghb", "cdb", "spot_b", sec, "stg_a", false, Array.Empty<string>(), 1000, 1.0, openR, stgR, finR, 4000, 9000, 0);
        var sched = new SynchronizationSchedule(true, "SYNC", 0, 0, 0, 0, 4000, 0);
        plan = new PositioningV4TeamPlan("plan_b2", "ph_b2", "pair_b2", "snap_b2", 1, site, $"{site}_EXECUTE", 6, "SUPPORT", gA, 7, "LURK", gB, sched);
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(100, true, true));
        return coord;
    }

    [Fact]
    public void FrozenInvariants_Budgets1_2_38_64_AndContinuityCapsPreserved()
    {
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
        Assert.Equal(38, PositioningV4StuckAndRecoveryController.MaxBodyBlockYieldTicks);
        Assert.Equal(64, PositioningV4StuckAndRecoveryController.StuckContinuousTicksThreshold);
        Assert.Equal(48, PositioningV4TacticalContinuityEvaluator.ResumeHysteresisTicks);
        Assert.Equal(256, PositioningV4TacticalContinuityEvaluator.MaxLocalPreemptionTicks);
        Assert.Equal(224, PositioningV4TacticalContinuityEvaluator.MaxTeamHoldTicks);
        Assert.Equal(304, PositioningV4TacticalContinuityEvaluator.MaxTotalTeamHoldWithActiveDuelTicks);
        Assert.Equal(384, PositioningV4TacticalContinuityEvaluator.MaxCumulativeTeamHoldTicksPerPlan);
    }

    [Fact] // C1: Contato isolado com inimigo -> preempcao local preserva parceiro
    public void C1_IsolatedEnemyContact_LocalPreemptionPreservesPartner()
    {
        var ctx = BaseCtx() with { SelfIsEntry = true, SelfEnemyVisible = true, ConfirmedEnemiesInTargetSector = 1, TotalRecentlyConfirmedEnemies = 1, PartnerCanTrade = true, ThreatDistanceUnits = 420f };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION, d.Kind);
        Assert.True(d.SuspendSelfOnly);
        Assert.True(d.AllowFutureResume);
        Assert.Equal(V4PartnerTacticalAction.HoldCover, d.PartnerAction);
    }

    [Fact] // C2: Combate prolongado (190t duelo + 48t histerese) nao estoura TEAM_HOLD_TIMEOUT, mas teto rigido continua ativo
    public void C2_ProlongedLegitimateDuel_190tPlus48tHysteresis_DoesNotTimeout_HardCapStillApplies()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoord(out var plan, new[] { 743, 783, 789 });
        nav.TryGetAreaView(743, out var av);

        // Tick 120: BotA entra em duelo legitimo
        var cA = coord.EvaluateBotTick(plan.SlotA, 120, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: BaseCtx() with { SelfEnemyVisible = true, SelfIsEntry = true, PartnerCanTrade = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        Assert.True(cA.SuspendedSelfOnly);

        // Simula duelo legitimo de 190 ticks (120..310) + cauda de histerese 48t (310..358) -> total 238t > 224t antigo, < 256t MaxLocalPreemptionTicks
        V4BotTickCommand? lastB = null;
        for (int t = 121; t <= 310; t++)
        {
            if (t % 19 == 0 || t == 310)
            {
                // Mantem BotA em duelo ativo legitimo
                coord.EvaluateBotTick(plan.SlotA, t, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
                    true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: t - 5,
                    continuityContext: BaseCtx() with { SelfEnemyVisible = true, SelfIsEntry = true, PartnerCanTrade = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
            }
            lastB = coord.EvaluateBotTick(plan.SlotB, t, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
                true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 2, nextPrimaryAttackTick: t - 5,
                continuityContext: BaseCtx() with { PartnerCanTrade = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
            Assert.True(coord.IsActive);
        }
        Assert.NotNull(lastB);
        Assert.Equal(V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD, lastB!.ContinuityDecision);
        Assert.Equal(V4PartnerTacticalAction.HoldCover, lastB.PartnerAction);

        // H-TR-03: Pausa limitada idempotente registrada no lifecycle (nunca excede cap)
        Assert.True(coord.Lifecycle!.PausedPhaseTicks > 0);
        Assert.True(coord.Lifecycle.PausedPhaseTicks <= PositioningV4TeamExecutionLifecycle.MaxPausedDeadlineTicksPerPhase);

        // Aos 311 BotA nao ve mais inimigo -> cauda de histerese! BotB volta a CONTINUE_PLAN (PARTNER_HYSTERESIS_TAIL_CONTINUE_SUPPORT)
        coord.EvaluateBotTick(plan.SlotA, 311, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 300,
            continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        var bTail = coord.EvaluateBotTick(plan.SlotB, 312, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 2, nextPrimaryAttackTick: 300,
            continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        Assert.Equal(V4TacticalContinuityDecisionKind.CONTINUE_PLAN, bTail.ContinuityDecision);
        Assert.Equal("PARTNER_HYSTERESIS_TAIL_CONTINUE_SUPPORT", coord.BotB!.LastContinuityReason);
        Assert.Equal(V4PartnerTacticalAction.ContinueSupport, bTail.PartnerAction);

        // Apos 48t de histerese (310 + 48 = 358, 238t totais > 224t antigo, < 256t MaxLocalPreemptionTicks), BotA retoma normalmente!
        var aResume = coord.EvaluateBotTick(plan.SlotA, 360, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 350,
            continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        Assert.True(aResume.V4Controlling);
        Assert.True(aResume.ResumedFromPreemption);

        // Verifica que hold ativo de 240t (> 224t antigo) com parceiro em duelo limitado NAO aborta
        var hold240 = PositioningV4TacticalContinuityEvaluator.Evaluate(
            BaseCtx() with { PartnerInActiveCombat = true, PartnerCanTrade = true },
            true, true, true, false, 0, 0, teamHoldElapsedTicks: 240, partnerWithinBoundedDuel: true);
        Assert.Equal(V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD, hold240.Kind);

        // Teto rigido: acima de MaxTotalTeamHoldWithActiveDuelTicks (304t), hold encerra com ADAPT_OR_REPLAN
        var holdOver = PositioningV4TacticalContinuityEvaluator.Evaluate(
            BaseCtx() with { PartnerInActiveCombat = true, PartnerCanTrade = true },
            true, true, true, false, 0, 0, teamHoldElapsedTicks: 304, partnerWithinBoundedDuel: true);
        Assert.Equal(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN, holdOver.Kind);
        Assert.Equal("TEAM_HOLD_TIMEOUT", holdOver.Reason);

        var cumOver = PositioningV4TacticalContinuityEvaluator.Evaluate(
            BaseCtx() with { PartnerInActiveCombat = true, PartnerCanTrade = true },
            true, true, true, false, 0, 0, teamHoldElapsedTicks: 10, partnerWithinBoundedDuel: true, cumulativeTeamHoldTicks: 384);
        Assert.Equal(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN, cumOver.Kind);
        Assert.Equal("TEAM_HOLD_CUMULATIVE_TIMEOUT", cumOver.Reason);
    }

    [Fact] // C3: Combates sucessivos espacados nao acionam PREEMPTION_OSCILLATION_LIMIT; teto rigido evita loop infinito
    public void C3_SpacedLegitimateFights_NoFalseOscillation_HardCapApplies()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoord(out var plan, new[] { 743, 783, 789 });
        nav.TryGetAreaView(743, out var av);

        int[] fightTicks = { 120, 520, 920 }; // espacamento 400t > OscillationWindowTicks (320t)
        foreach (int ft in fightTicks)
        {
            var cFight = coord.EvaluateBotTick(plan.SlotA, ft, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
                true, true, true, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: ft - 5,
                continuityContext: BaseCtx() with { SelfEnemyVisible = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
            Assert.Equal(V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION, cFight.ContinuityDecision);
            Assert.True(coord.IsActive);

            // Apos 60t retoma e faz progresso
            var cRes = coord.EvaluateBotTick(plan.SlotA, ft + 60, av.Cx + 60f, av.Cy, av.Cz, 180, "weapon_ak47", true,
                true, false, false, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: ft + 50,
                continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
            Assert.True(cRes.ResumedFromPreemption);
        }
        Assert.Equal(3, coord.BotA!.PreemptCount);
        Assert.True(coord.IsActive);

        // Teto rigido (6) ainda impede loop infinito
        var hardCap = PositioningV4TacticalContinuityEvaluator.Evaluate(
            BaseCtx() with { SelfEnemyVisible = true, IsAlreadyLocallyPreempted = false, RecentRapidPreemptionCount = 1 },
            true, true, true, false, currentPreemptCount: 6, preemptElapsedTicks: 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN, hardCap.Kind);
        Assert.Equal("PREEMPTION_HARD_LIMIT_EXCEEDED", hardCap.Reason);
    }

    [Fact] // C4: Oscilacao real rapida dentro da janela deslizante aciona PREEMPTION_OSCILLATION_LIMIT
    public void C4_RapidPreemptionOscillation_TriggersAbort()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoord(out var plan, new[] { 743, 783, 789 });
        nav.TryGetAreaView(743, out var av);

        // 3 preempcoes rapidas dentro de OscillationWindowTicks (320t) sem progresso
        coord.EvaluateBotTick(plan.SlotA, 120, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true, true, true, true, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100, continuityContext: BaseCtx() with { SelfEnemyVisible = true });
        coord.EvaluateBotTick(plan.SlotA, 180, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true, true, false, false, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 170, continuityContext: BaseCtx());
        coord.EvaluateBotTick(plan.SlotA, 190, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true, true, true, true, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 180, continuityContext: BaseCtx() with { SelfEnemyVisible = true });
        coord.EvaluateBotTick(plan.SlotA, 250, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true, true, false, false, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 240, continuityContext: BaseCtx());
        coord.EvaluateBotTick(plan.SlotA, 260, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true, true, true, true, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 250, continuityContext: BaseCtx() with { SelfEnemyVisible = true });
        coord.EvaluateBotTick(plan.SlotA, 320, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true, true, false, false, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 310, continuityContext: BaseCtx());
        var abortCmd = coord.EvaluateBotTick(plan.SlotA, 330, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true, true, true, true, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 320, continuityContext: BaseCtx() with { SelfEnemyVisible = true });

        Assert.False(abortCmd.V4Controlling);
        Assert.Equal(V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT, abortCmd.ContinuityDecision);
        Assert.Equal("PREEMPTION_OSCILLATION_LIMIT", abortCmd.Reason);
        Assert.False(coord.IsActive);
    }

    [Fact] // C5: Suporte sem capacidade de trade pode continuar avancando em STAGING_APPROACH e FINAL_APPROACH_V3
    public void C5_SupportCannotTrade_ContinuesAdvancingWithoutHoldStop()
    {
        foreach (var phase in new[] { PositioningV4ExecutionPhase.OPENING_TRANSIT, PositioningV4ExecutionPhase.STAGING_APPROACH, PositioningV4ExecutionPhase.FINAL_APPROACH_V3 })
        {
            var ctx = BaseCtx() with { SelfPhase = phase, PartnerInActiveCombat = true, PartnerEnemyVisible = true, PartnerCanTrade = false };
            var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
            Assert.Equal(V4TacticalContinuityDecisionKind.CONTINUE_PLAN, d.Kind);
            Assert.Equal(V4PartnerTacticalAction.ContinueSupport, d.PartnerAction);
            Assert.False(d.HoldPartnerInCover);
        }

        // Em STAGING_READY delega a barreira natural STAGING_SAFE_HOLD_FOR_PARTNER (sem TEAM_HOLD_TIMEOUT)
        var rdyCtx = BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.STAGING_READY, PartnerInActiveCombat = true, PartnerCanTrade = false };
        var dRdy = PositioningV4TacticalContinuityEvaluator.Evaluate(in rdyCtx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.CONTINUE_PLAN, dRdy.Kind);
        Assert.Equal("STAGING_READY_AWAIT_PARTNER", dRdy.Reason);
    }

    [Fact] // C6: ComputePartnerCanTrade exige distancia, deltaZ, nav, arma, nao-cegueira e vida
    public void C6_SupportCanTrade_UsesPhysicalNavDeltaZFirearmBlindChecks()
    {
        Assert.True(PositioningV4TacticalContinuityEvaluator.ComputePartnerCanTrade(true, 260, 16, 310f, true, false, 100));
        Assert.False(PositioningV4TacticalContinuityEvaluator.ComputePartnerCanTrade(true, 260, 160, 310f, true, false, 100)); // deltaZ alto
        Assert.False(PositioningV4TacticalContinuityEvaluator.ComputePartnerCanTrade(true, 260, 16, 750f, true, false, 100)); // rota nav longa
        Assert.False(PositioningV4TacticalContinuityEvaluator.ComputePartnerCanTrade(true, 260, 16, 310f, false, false, 100)); // sem arma
        Assert.False(PositioningV4TacticalContinuityEvaluator.ComputePartnerCanTrade(true, 260, 16, 310f, true, true, 100)); // cego
        Assert.False(PositioningV4TacticalContinuityEvaluator.ComputePartnerCanTrade(true, 520, 16, 520f, true, false, 100)); // longe

        var ctx = BaseCtx() with { PartnerEnemyVisible = true, PartnerCanTrade = true };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD, d.Kind);
        Assert.Equal(V4PartnerTacticalAction.HoldCover, d.PartnerAction);
    }

    [Fact] // C7: C4 proxima ao bombsite -> portador protege cobertura (ou replaneja com pouco tempo); escolta cobre ou avanca
    public void C7_C4NearTargetSite_CarrierProtectsCover_LowTimeReplans_EscortContextual()
    {
        var carrierHold = BaseCtx() with { C4NearTargetSite = true, SelfCarryingC4 = true, PartnerEnemyVisible = true, RoundTimeRemainingSeconds = 40f };
        var dHold = PositioningV4TacticalContinuityEvaluator.Evaluate(in carrierHold, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD, dHold.Kind);
        Assert.Equal(V4PartnerTacticalAction.ProtectC4Cover, dHold.PartnerAction);

        var carrierLowTime = carrierHold with { RoundTimeRemainingSeconds = 14f };
        var dLow = PositioningV4TacticalContinuityEvaluator.Evaluate(in carrierLowTime, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN, dLow.Kind);
        Assert.Equal("C4_CARRIER_LOW_TIME_REPLAN", dLow.Reason);

        var escortAdvance = BaseCtx() with { C4NearTargetSite = true, PartnerCarryingC4 = true, PartnerEnemyVisible = true, PartnerCanTrade = false };
        var dEsc = PositioningV4TacticalContinuityEvaluator.Evaluate(in escortAdvance, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.CONTINUE_PLAN, dEsc.Kind);
        Assert.Equal("ESCORT_ADVANCE_TO_COVER_C4", dEsc.Reason);

        // Cobertura fisica real: portador em area 722 com area anterior plana 723 acessivel (61.0u, dz=-1.3u) recua para cobertura
        var nav = LoadMirageNav();
        var coord = CreateCoord(out var plan, new[] { 723, 722, 724 });
        nav.TryGetAreaView(723, out var av723);
        nav.TryGetAreaView(722, out var av722);
        coord.BotA!.NavAreaIndex = 1;
        coord.TryTraceSolidWall = (_, _, _, _, _, _) => false;
        var cmdCover = coord.EvaluateBotTick(plan.SlotA, 125, av722.Cx, av722.Cy, av722.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 300, 0, nav: nav, currentNavAreaId: 722, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: carrierHold);
        Assert.Equal(V4PartnerTacticalAction.ProtectC4Cover, cmdCover.PartnerAction);
        double distBack = Math.Sqrt((cmdCover.TargetX - av723.Cx) * (cmdCover.TargetX - av723.Cx) + (cmdCover.TargetY - av723.Cy) * (cmdCover.TargetY - av723.Cy));
        Assert.True(distBack <= 1.0);
        Assert.False(cmdCover.HoldStop); // move-se ativamente para a cobertura plana!

        // Degrau reverso nao caminhavel (783->743, dz=+23.0u > 18u) deve ficar fail-closed em HoldStop!
        var coordSteep = CreateCoord(out var planSteep, new[] { 743, 783, 789 });
        nav.TryGetAreaView(783, out var av783);
        coordSteep.BotA!.NavAreaIndex = 1;
        coordSteep.TryTraceSolidWall = (_, _, _, _, _, _) => false;
        var cmdSteep = coordSteep.EvaluateBotTick(planSteep.SlotA, 125, av783.Cx, av783.Cy, av783.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 300, 0, nav: nav, currentNavAreaId: 783, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: carrierHold);
        Assert.True(cmdSteep.HoldStop);
        Assert.Equal(V4PartnerTacticalAction.ProtectC4Cover, cmdSteep.PartnerAction);
    }

    [Fact] // C8: C4 distante em transito -> continua aproximacao sem congelar
    public void C8_C4DistantInTransit_ContinuesApproach()
    {
        var ctx = BaseCtx() with
        {
            SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT,
            C4InTransit = true,
            C4NearTargetSite = false,
            PartnerEnemyVisible = true,
            PartnerCanTrade = false,
            ThreatDistanceUnits = 750f,
            TeamPhysicalProgressRatio = 0.20,
        };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.CONTINUE_PLAN, d.Kind);
        Assert.Equal(V4PartnerTacticalAction.ContinueSupport, d.PartnerAction);
    }

    [Fact] // C9: Multiplos inimigos no setor alvo -> ADAPT_OR_REPLAN com TriggerMacroReplan=true
    public void C9_MultipleEnemiesInTargetSector_TriggersAdaptOrReplan()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoord(out var plan, new[] { 743, 783, 789 });
        nav.TryGetAreaView(743, out var av);
        var ctx = BaseCtx() with
        {
            ConfirmedEnemiesInTargetSector = 2,
            TotalRecentlyConfirmedEnemies = 2,
            ThreatDistanceUnits = 550f,
            C4NearTargetSite = false,
            RoundTimeRemainingSeconds = 60f,
            AliveTrAllies = 4,
        };
        var cmd = coord.EvaluateBotTick(plan.SlotA, 120, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 200, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: ctx);
        Assert.Equal(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN, cmd.ContinuityDecision);
        Assert.True(cmd.TriggerMacroReplan);
        Assert.False(coord.IsActive);
    }

    [Fact] // C10: Inimigos confirmados em outro setor e audio antigo/atras de parede nao abortam nem preemptam
    public void C10_EnemiesInOtherSectorAndStaleOrOccludedAudio_DoNotAbortOrPreempt()
    {
        var ctx = BaseCtx() with
        {
            ConfirmedEnemiesInTargetSector = 0,
            ConfirmedEnemiesInOtherSectors = 2,
            TotalRecentlyConfirmedEnemies = 2,
            ThreatDistanceUnits = 650f,
            SelfEnemyVisible = false,
            PartnerEnemyVisible = false,
        };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.CONTINUE_PLAN, d.Kind);

        Assert.False(PositioningV4TacticalContinuityEvaluator.IsCriticalSoundActionable(cueAgeSeconds: 1.5f, dist2D: 250f, wallOccluded: false, navDist: 300f));
        Assert.False(PositioningV4TacticalContinuityEvaluator.IsCriticalSoundActionable(cueAgeSeconds: 0.3f, dist2D: 250f, wallOccluded: true, navDist: 1400f));
        Assert.False(PositioningV4TacticalContinuityEvaluator.IsCriticalSoundActionable(cueAgeSeconds: 0.3f, dist2D: 250f, wallOccluded: true, navDist: null));
        Assert.True(PositioningV4TacticalContinuityEvaluator.IsCriticalSoundActionable(cueAgeSeconds: 0.2f, dist2D: 300f, wallOccluded: false, navDist: 300f));
    }

    [Fact] // C11: Retomada apos combate reacquire leases e IsSlotInActiveV4Plan protege slot durante preempcao (H-TR-02)
    public void C11_ResumeAfterCombat_ProtectsPlanMembershipDuringPreemption()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoord(out var plan, new[] { 743, 783, 789 });
        nav.TryGetAreaView(743, out var av);

        var c1 = coord.EvaluateBotTick(plan.SlotA, 120, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: BaseCtx() with { SelfEnemyVisible = true });
        Assert.True(c1.SuspendedSelfOnly);
        Assert.False(coord.IsSlotControlledByV4(plan.SlotA));
        Assert.True(coord.IsSlotInActiveV4Plan(plan.SlotA)); // H-TR-02: utilitaria NAO rouba slot!

        var cRes = coord.EvaluateBotTick(plan.SlotA, 175, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 165,
            continuityContext: BaseCtx());
        Assert.True(cRes.ResumedFromPreemption);
        Assert.True(coord.IsSlotControlledByV4(plan.SlotA));

        coord.CancelAndRestoreUtilityAi("DONE", 176);
        Assert.False(coord.IsSlotInActiveV4Plan(plan.SlotA));
    }

    [Fact] // C12: Replanejamento real via BuildV4MacroReplanInput + EvaluateContextualPivot + TAC-05 preservado
    public void C12_RealMacroReplan_ProducesPivotDecisionAndPreservesTac05DecisionId()
    {
        var input = TrMacroPivotController.BuildV4MacroReplanInput(
            currentSite: "A", roundTimeRemainingSeconds: 65f, aliveTrCount: 4,
            remainingTeamSmokes: 1, remainingTeamFlashes: 1, remainingTeamMolotovs: 0,
            confirmedEnemiesCurrentSite: 3, confirmedEnemiesOtherSite: 0,
            c4AvailableAndReachable: true, entryAlive: false, estimatedPivotTravelSecondsToOtherSite: 16f,
            deterministicSeed: 42);
        var res = TrMacroPivotController.EvaluateContextualPivot(input);
        Assert.Equal(TrContextualPivotAction.PIVOT_OTHER_SITE, res.Action);

        var plan = new TacticalPlan
        {
            DecisionId = "dec_tac05_unique_r01",
            CurrentTargetSite = "A",
            InitialTactic = "A_EXECUTE",
            CurrentTactic = "A_EXECUTE",
        };
        plan.ApplyPivotRevision("Hard Pivot Silencioso -> Bomb B", "B", "V4:MULTI_ENEMY", "V4AdaptOrReplan", 500, "01:05", 0.85f);
        Assert.Equal("dec_tac05_unique_r01", plan.DecisionId); // TAC-05 intacto
        Assert.Equal("B", plan.CurrentTargetSite);
        Assert.Equal(2, plan.TacticRevision);
    }

    [Fact] // C13: Execucao inviavel (3+ inimigos com <=2 TRs ou tempo critico) -> COLLECTIVE_ABORT fail-closed
    public void C13_InviableExecution_CollectiveAbortFailClosed()
    {
        var ctx = BaseCtx() with { ConfirmedEnemiesInTargetSector = 3, AliveTrAllies = 2, RoundTimeRemainingSeconds = 50f };
        var d = PositioningV4TacticalContinuityEvaluator.Evaluate(in ctx, true, true, true, false, 0, 0);
        Assert.Equal(V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT, d.Kind);
        Assert.Equal("MULTI_ENEMY_OVERWHELMING_SECTOR", d.Reason);
    }

    [Fact] // C14 & C15: Ciclo completo PLANO -> CONTATO -> PREEMPCAO -> RETOMADA -> HANDOFF V4->V3 -> READY_ON_SPOT -> PLAN_COMPLETED
    public void C14AndC15_FullCycle_PreemptResumeAtomicHandoffToPlanCompleted()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoord(out var plan, new[] { 743 }, new[] { 783 }, new[] { 789 });
        nav.TryGetAreaView(743, out var av743);
        nav.TryGetAreaView(783, out var av783);
        nav.TryGetAreaView(789, out var av789);

        // 1. Preempcao de BotA em OPENING_TRANSIT
        var p1 = coord.EvaluateBotTick(plan.SlotA, 110, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: BaseCtx() with { SelfEnemyVisible = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        Assert.True(p1.SuspendedSelfOnly);

        // 2. Retomada apos histerese + arma estabilizada -> chegada ao fim de OPENING_TRANSIT -> STAGING_APPROACH
        var r1 = coord.EvaluateBotTick(plan.SlotA, 170, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 160,
            continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        Assert.True(r1.ResumedFromPreemption);
        for (int t = 171; t <= 185 && coord.BotA!.Phase == PositioningV4ExecutionPhase.OPENING_TRANSIT; t++)
        {
            coord.EvaluateBotTick(plan.SlotA, t, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
                true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 160,
                continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        }
        Assert.Equal(PositioningV4ExecutionPhase.STAGING_APPROACH, coord.BotA!.Phase);

        for (int t = 186; t <= 200 && coord.BotB!.Phase == PositioningV4ExecutionPhase.OPENING_TRANSIT; t++)
        {
            coord.EvaluateBotTick(plan.SlotB, t, av743.Cx, av743.Cy, av743.Cz, 0, "weapon_ak47", true,
                true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 2, nextPrimaryAttackTick: 160,
                continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        }
        Assert.Equal(PositioningV4ExecutionPhase.STAGING_APPROACH, coord.BotB!.Phase);

        // 3. Ambos chegam a STAGING_READY -> Handoff atomico V4 -> V3
        coord.EvaluateBotTick(plan.SlotA, 210, av783.Cx, av783.Cy, av783.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 100, 0, nav: nav, currentNavAreaId: 783, activeWeaponHandle: 1, nextPrimaryAttackTick: 160,
            continuityContext: BaseCtx());
        coord.EvaluateBotTick(plan.SlotB, 211, av783.Cx, av783.Cy, av783.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 100, 0, nav: nav, currentNavAreaId: 783, activeWeaponHandle: 2, nextPrimaryAttackTick: 160,
            continuityContext: BaseCtx());
        Assert.Equal(PositioningV4ExecutionPhase.FINAL_APPROACH_V3, coord.BotA!.Phase);
        Assert.Equal(PositioningV4ExecutionPhase.FINAL_APPROACH_V3, coord.BotB!.Phase);
        Assert.Equal(0, coord.NativeSuppressionLease.ActiveLeaseCount); // liberado no handoff atomico!

        // 4. Novo combate em FINAL_APPROACH_V3 + retomada NAO ressuscita NativeSuppressionLease (C15)
        coord.EvaluateBotTick(plan.SlotA, 220, av789.Cx, av789.Cy, av789.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 100, 0, nav: nav, currentNavAreaId: 789, activeWeaponHandle: 1, nextPrimaryAttackTick: 210,
            continuityContext: BaseCtx() with { SelfEnemyVisible = true, SelfPhase = PositioningV4ExecutionPhase.FINAL_APPROACH_V3 });
        var rFinal = coord.EvaluateBotTick(plan.SlotA, 280, av789.Cx, av789.Cy, av789.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 100, 0, nav: nav, currentNavAreaId: 789, activeWeaponHandle: 1, nextPrimaryAttackTick: 270,
            continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.FINAL_APPROACH_V3 });
        Assert.True(rFinal.ResumedFromPreemption);
        Assert.Equal(0, coord.NativeSuppressionLease.ActiveLeaseCount); // nunca ressuscitado apos handoff!

        // 5. Dwell final de 2500ms (160t) para ambos -> PLAN_COMPLETED
        coord.EvaluateBotTick(plan.SlotB, 281, av789.Cx, av789.Cy, av789.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 100, 0, nav: nav, currentNavAreaId: 789, activeWeaponHandle: 2, nextPrimaryAttackTick: 270,
            continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.FINAL_APPROACH_V3 });
        coord.EvaluateBotTick(plan.SlotA, 450, av789.Cx, av789.Cy, av789.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 100, 0, nav: nav, currentNavAreaId: 789, activeWeaponHandle: 1, nextPrimaryAttackTick: 270,
            continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.FINAL_APPROACH_V3 });
        var endCmd = coord.EvaluateBotTick(plan.SlotB, 451, av789.Cx, av789.Cy, av789.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 100, 0, nav: nav, currentNavAreaId: 789, activeWeaponHandle: 2, nextPrimaryAttackTick: 270,
            continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.FINAL_APPROACH_V3 });

        Assert.Equal("V4_PLAN_COMPLETED", endCmd.Reason);
        Assert.Equal(PositioningV4ExecutionPhase.PLAN_COMPLETED, coord.Lifecycle!.CurrentPhase);
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.NativeSuppressionLease.ActiveLeaseCount);
        Assert.Equal(0, coord.WeaponAuthority.ActiveLeaseCount);
    }

    [Fact] // C16: Morte de parceiro adapta quando time viavel, aborta quando inviavel, 0 leases orfaos
    public void C16_PartnerDeath_AdaptsOrAborts_ZeroOrphanLeases()
    {
        var nav = LoadMirageNav();
        var coordViable = CreateCoord(out var planV, new[] { 743, 783, 789 });
        nav.TryGetAreaView(743, out var av);
        var cmdAdapt = coordViable.EvaluateBotTick(planV.SlotA, 120, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 9999, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: BaseCtx() with { PartnerAlive = false, AliveTrAllies = 3, RoundTimeRemainingSeconds = 60f });
        Assert.Equal(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN, cmdAdapt.ContinuityDecision);
        Assert.True(cmdAdapt.TriggerMacroReplan);
        Assert.Equal(0, coordViable.ActiveLeaseCount);
        Assert.Equal(0, coordViable.NativeSuppressionLease.ActiveLeaseCount);

        var coordAbort = CreateCoord(out var planA, new[] { 743, 783, 789 });
        var cmdAbort = coordAbort.EvaluateBotTick(planA.SlotA, 120, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 9999, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: BaseCtx() with { PartnerAlive = false, AliveTrAllies = 1, RoundTimeRemainingSeconds = 60f });
        Assert.Equal(V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT, cmdAbort.ContinuityDecision);
        Assert.False(cmdAbort.TriggerMacroReplan);
        Assert.Equal(0, coordAbort.ActiveLeaseCount);
    }

    [Fact] // P1 #2: ProtectC4Cover fail-closed (null/true trace) e histerese 28u/56u
    public void ProtectC4Cover_FailClosedOnNullTrace_AndHysteresisLatch()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoord(out var plan, new[] { 723, 722, 724 });
        nav.TryGetAreaView(723, out var av723);
        nav.TryGetAreaView(722, out var av722);
        coord.BotA!.NavAreaIndex = 1;
        var carrierHold = BaseCtx() with { C4NearTargetSite = true, SelfCarryingC4 = true, PartnerEnemyVisible = true, RoundTimeRemainingSeconds = 40f };

        // Trace null -> fail-closed (HoldStop == true)
        coord.TryTraceSolidWall = null;
        var cNull = coord.EvaluateBotTick(plan.SlotA, 125, av722.Cx, av722.Cy, av722.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 300, 0, nav: nav, currentNavAreaId: 722, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: carrierHold);
        Assert.True(cNull.HoldStop);
        Assert.Equal(V4PartnerTacticalAction.ProtectC4Cover, cNull.PartnerAction);

        // Chegou <= 28u de av723 -> latcha parado mesmo se oscilar para 42u (< 56u)
        coord.TryTraceSolidWall = (_, _, _, _, _, _) => false;
        var cArrived = coord.EvaluateBotTick(plan.SlotA, 140, av723.Cx + 10f, av723.Cy, av723.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 300, 0, nav: nav, currentNavAreaId: 722, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: carrierHold);
        Assert.True(cArrived.HoldStop);
        Assert.True(coord.BotA.ProtectC4CoverLatched);

        var cOsc = coord.EvaluateBotTick(plan.SlotA, 141, av723.Cx + 42f, av723.Cy, av723.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 300, 0, nav: nav, currentNavAreaId: 722, activeWeaponHandle: 1, nextPrimaryAttackTick: 100,
            continuityContext: carrierHold);
        Assert.True(cOsc.HoldStop); // histerese impede oscilacao!
    }

    [Fact] // P2 #7: BuildV4MacroReplanInput nao duplica inimigos como utilitarias bloqueadoras sinteticas
    public void BuildV4MacroReplanInput_DoesNotDoubleCountEnemiesAsBlockingUtilities()
    {
        var inp = TrMacroPivotController.BuildV4MacroReplanInput(
            currentSite: "A", roundTimeRemainingSeconds: 60f, aliveTrCount: 4,
            remainingTeamSmokes: 2, remainingTeamFlashes: 2, remainingTeamMolotovs: 1,
            confirmedEnemiesCurrentSite: 2, confirmedEnemiesOtherSite: 0,
            c4AvailableAndReachable: true, entryAlive: true, estimatedPivotTravelSecondsToOtherSite: 16f);
        Assert.Equal(0, inp.ActiveBlockingUtilitiesAtChoke);
        Assert.True(inp.PerceivedEnemyPressureCurrentSite > inp.PerceivedEnemyPressureOtherSite);
    }

    [Fact] // P3 #9: Histerese completando no tick exato 256t permite retomada sem timeout falso
    public void BoundaryTick256_HysteresisComplete_ResumesCleanly()
    {
        var nav = LoadMirageNav();
        var coord = CreateCoord(out var plan, new[] { 743, 783, 789 });
        nav.TryGetAreaView(743, out var av);

        coord.EvaluateBotTick(plan.SlotA, 100, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 90,
            continuityContext: BaseCtx() with { SelfEnemyVisible = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        // Ultima ameaca em 100 + 208 = 308; histerese de 48t termina exatamente em 356 (preemptElapsed == 256!)
        coord.EvaluateBotTick(plan.SlotA, 308, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 290,
            continuityContext: BaseCtx() with { SelfEnemyVisible = true, SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        var cExact = coord.EvaluateBotTick(plan.SlotA, 356, av.Cx, av.Cy, av.Cz, 0, "weapon_ak47", true,
            true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: 743, activeWeaponHandle: 1, nextPrimaryAttackTick: 340,
            continuityContext: BaseCtx() with { SelfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT });
        Assert.True(cExact.V4Controlling);
        Assert.True(cExact.ResumedFromPreemption);
    }
}
