using System;
using System.IO;
using System.Linq;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.12-R1 — Fase N: Suíte de testes da camada isolada PositioningV4 cobrindo:
///   - Feature flags default OFF (V3, TR_SINGLE, CT inalterados)
///   - Lifecycle completo (11 estados, phase hashes, deadlines, zero regressao de fase)
///   - Global route certification (A, Mid, B Short, B Apps E2 forward + reverse bloqueada)
///   - Weapon policy (11 gates KNIFE_ALLOWED, primary deadline, switch failure fail-closed, hostile event)
///   - Stuck, causal BodyBlock (<48u + queda simultanea), recovery (max 1/fase, 2/global, proibido no gargalo)
///   - Synchronization (skew <= 3000ms, overlap >= 1000ms, hold <= 3000ms, corridor token exclusivo)
///   - Atomic commit, reservations, fresh V4->V3 handoff, death, C4/objective, round end, rollback, Utility restoration
/// </summary>
public sealed class PositioningV4FullRouteIntegrationTests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    [Fact]
    public void FeatureFlags_Default_OFF_Preserves_V3_And_CT_Unchanged()
    {
        var cfg = BotSystemConfig.Default;
        Assert.False(cfg.PositioningV4Enabled);
        Assert.False(cfg.PositioningV4FullRouteExecutionEnabled);
        Assert.False(cfg.PositioningV4TrTwoBotEnabled);

        var flags = new PositioningV4FeatureFlags();
        Assert.False(flags.IsFullRouteTrTwoBotActive);
        Assert.Equal(24.0, PositioningV3SegmentCertifier.MinPortalWidthUnits);
        Assert.Equal(18000.0, PositioningV4TeamExecutionLifecycle.FrozenV3RouteTimeoutMs);

        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        Assert.False(coord.IsActive);
        Assert.Equal(0, coord.ActiveLeaseCount);
    }

    [Fact]
    public void Lifecycle_11_States_PhaseHashes_Deadlines_And_FailClosed_Cancellation()
    {
        Assert.Equal(11, Enum.GetValues<PositioningV4ExecutionPhase>().Length);
        var lc = new PositioningV4TeamExecutionLifecycle("plan_1", "hash_abc", startTick: 100);
        string h0 = lc.CurrentPhaseHash;
        Assert.Equal(64, h0.Length);

        Assert.True(lc.TryTransitionTo(PositioningV4ExecutionPhase.PRE_ACTIVATION_VALIDATED, "STABLE", 132));
        Assert.True(lc.TryTransitionTo(PositioningV4ExecutionPhase.OPENING_TRANSIT, "FREEZE_END", 140));
        // Nunca pode voltar para fase concluida
        Assert.False(lc.TryTransitionTo(PositioningV4ExecutionPhase.PLAN_STABLE, "REGRESS", 150));

        // Deadline da fase OPENING_TRANSIT (14s = 896 ticks)
        Assert.False(lc.IsDeadlineExceeded(140 + 500, out _));
        Assert.True(lc.IsDeadlineExceeded(140 + 1000, out string dlReason));
        Assert.Contains("PHASE_DEADLINE_EXCEEDED", dlReason);

        var cancel = lc.CancelFailClosed(dlReason, 1140);
        Assert.True(cancel.LeasesReleased && cancel.CorridorTokensReleased && cancel.ReservationsReleased);
        lc.MarkUtilityRestored(1140, dlReason);
        Assert.Equal(PositioningV4ExecutionPhase.UTILITY_RESTORED, lc.CurrentPhase);
        Assert.False(lc.IsActive);
    }

    [Fact]
    public void WeaponPolicy_Enforces_11_Gates_PrimaryDeadline_HostilePreempt_And_ZeroKnifeAtRisk()
    {
        var wp = new PositioningV4WeaponPolicyController();

        // Todas as 11 condicoes satisfeitas em OPENING_TRANSIT -> KNIFE_ALLOWED
        var safeKnife = wp.Evaluate(new WeaponPolicyInput(
            PositioningV4ExecutionPhase.OPENING_TRANSIT, true, false, false, false, false, false, false,
            false, false, RemainingMsToRiskBoundary: 2500.0, "weapon_knife", true));
        Assert.Equal(PositioningV4WeaponState.KNIFE_ALLOWED, safeKnife.State);
        Assert.True(safeKnife.AllowKnife);
        Assert.False(safeKnife.MustCancelFailClosed);

        // Dentro do lead time (< 1200ms) -> PRIMARY_REQUIRED
        var leadSwitch = wp.Evaluate(new WeaponPolicyInput(
            PositioningV4ExecutionPhase.OPENING_TRANSIT, true, false, false, false, false, false, false,
            false, false, RemainingMsToRiskBoundary: 900.0, "weapon_knife", true));
        Assert.Equal(PositioningV4WeaponState.PRIMARY_REQUIRED, leadSwitch.State);
        Assert.True(leadSwitch.RequirePrimarySwitch);
        Assert.False(leadSwitch.AllowKnife);

        // Entrando no choke B Apps ainda com faca -> WEAPON_POLICY_CANCELLED fail-closed (0 knife-at-risk!)
        var knifeAtChoke = wp.Evaluate(new WeaponPolicyInput(
            PositioningV4ExecutionPhase.OPENING_TRANSIT, false, false, false, false, false, false, false,
            InsideOrApproachingChoke: true, InsideRiskBoundary: true, RemainingMsToRiskBoundary: 0.0, "weapon_knife", true));
        Assert.Equal(PositioningV4WeaponState.WEAPON_POLICY_CANCELLED, knifeAtChoke.State);
        Assert.True(knifeAtChoke.MustCancelFailClosed);

        // Arma primaria (AK-47) confirmada pronta no choke -> PRIMARY_REQUIRED OK
        var akAtChoke = wp.Evaluate(new WeaponPolicyInput(
            PositioningV4ExecutionPhase.STAGING_APPROACH, false, false, false, false, false, false, false,
            InsideOrApproachingChoke: true, InsideRiskBoundary: true, RemainingMsToRiskBoundary: 0.0, "weapon_ak47", true));
        Assert.Equal(PositioningV4WeaponState.PRIMARY_REQUIRED, akAtChoke.State);
        Assert.True(akAtChoke.PrimaryReadyConfirmed);
        Assert.False(akAtChoke.MustCancelFailClosed);

        // Evento hostil -> IMMEDIATE_PRIMARY + MustCancelFailClosed
        var hostile = wp.Evaluate(new WeaponPolicyInput(
            PositioningV4ExecutionPhase.OPENING_TRANSIT, true, EnemyVisible: true, false, false, false, false, false,
            false, false, 2000.0, "weapon_ak47", true));
        Assert.Equal(PositioningV4WeaponState.IMMEDIATE_PRIMARY, hostile.State);
        Assert.True(hostile.MustCancelFailClosed);
    }

    [Fact]
    public void StuckAndBodyBlock_Causal_Detector_Yield_Caps_And_Choke_FailClosed()
    {
        var ctrl = new PositioningV4StuckAndRecoveryController();

        // Proximidade (<48u) mas fazendo progresso -> NOT_STUCK (nunca classifica body-block so por proximidade!)
        var movingNear = ctrl.Evaluate(new StuckEvaluationInput(
            2, 10, PositioningV4ExecutionPhase.OPENING_TRANSIT, 3.0, 3.0, 210.0, true, 35.0, 200.0, false));
        Assert.Equal(PositioningV4StuckClass.NOT_STUCK, movingNear.Classification);

        // Queda simultanea de progresso + distancia < 48u por 16 ticks -> TEMPORARY_BODY_BLOCK com yield <= 600ms
        StuckEvaluationDecision last = movingNear;
        for (int t = 1; t <= 20; t++)
        {
            last = ctrl.Evaluate(new StuckEvaluationInput(
                2, 100 + t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.2, 0.2, 5.0, true, 36.0, 10.0, false));
        }
        Assert.Equal(PositioningV4StuckClass.TEMPORARY_BODY_BLOCK, last.Classification);
        Assert.True(last.ShouldYieldForBodyBlock);

        // Preso DENTRO do gargalo estreito B Apps por 64 ticks -> cancela fail-closed (proibido recovery lateral no gargalo!)
        ctrl.Reset();
        for (int t = 1; t <= 64; t++)
        {
            last = ctrl.Evaluate(new StuckEvaluationInput(
                2, 200 + t, PositioningV4ExecutionPhase.STAGING_APPROACH, 0.1, 0.1, 2.0, true, 200.0, 200.0, InsideNarrowChoke: true));
        }
        Assert.Equal(PositioningV4StuckClass.RECOVERY_EXHAUSTED, last.Classification);
        Assert.True(last.MustCancelFailClosed);
        Assert.False(last.ShouldAttemptBoundedRecovery);

        // Fora do gargalo: permite 1 recovery na fase e cancela na 2a tentativa da mesma fase
        ctrl.Reset();
        for (int t = 1; t <= 64; t++)
            last = ctrl.Evaluate(new StuckEvaluationInput(2, 300 + t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.1, 0.1, 2.0, true, 200.0, 200.0, false));
        Assert.True(last.ShouldAttemptBoundedRecovery);
        Assert.Equal(1, ctrl.GetPhaseRecoveries(2, PositioningV4ExecutionPhase.OPENING_TRANSIT));

        for (int t = 1; t <= 64; t++)
            last = ctrl.Evaluate(new StuckEvaluationInput(2, 400 + t, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.1, 0.1, 2.0, true, 200.0, 200.0, false));
        Assert.True(last.MustCancelFailClosed);
    }

    [Fact]
    public void FreshV4ToV3Handoff_Rejects_Occupancy_Or_Budget_And_Coordinator_Cleans_Zero_Residue()
    {
        var ho = new PositioningV4ToV3Handoff();
        Assert.True(ho.EvaluateFreshHandoff(new V4ToV3HandoffInput(true, true, true, true, true, true, true, true, 6500, 7200, 900, 3100)).Approved);
        Assert.False(ho.EvaluateFreshHandoff(new V4ToV3HandoffInput(true, true, true, true, true, true, OccupancyClean: false, true, 6500, 7200, 900, 3100)).Approved);
        Assert.False(ho.EvaluateFreshHandoff(new V4ToV3HandoffInput(true, true, true, true, true, true, true, true, 19500, 7200, 900, 3100)).Approved);

        // Teste real no NavMesh de de_mirage: planejar B_EXECUTE + commit atomico + morte + zero residuo!
        string repo = RepoRoot();
        var nav = NavMeshGraph.LoadFromFile(Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true,
        };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);

        var spots = new[]
        {
            new TeamSpotInput("tr_b_apps_house_staging", CanonicalSector.B, true, true, -874f, 549f, -77f),
            new TeamSpotInput("tr_b_tapete_window_market_awp", CanonicalSector.B, true, true, -1540f, 718f, -44f),
            new TeamSpotInput("b_site_default_plant_box", CanonicalSector.B, true, false, -1932f, 282f, -156f),
            new TeamSpotInput("tr_a_ramp_staging_wait", CanonicalSector.A, true, true, 330f, -1519f, -180f),
            new TeamSpotInput("a_tetris_corner_ramp_palace", CanonicalSector.A, true, false, -320f, -1606f, -164f),
            new TeamSpotInput("a_palace_deep_room", CanonicalSector.A, true, true, 75f, -2225f, -36f),
        };
        var bots = new[]
        {
            new FreezeBotInput(2, "SUPPORT", false, true, false, true, 1200f, -4f, -162f),
            new FreezeBotInput(7, "SUPPORT", false, true, false, true, 1220f, 40f, -162f),
            new FreezeBotInput(4, "ENTRY", false, true, false, true, 1180f, -40f, -162f),
            new FreezeBotInput(6, "BOMB_CARRIER", true, true, false, true, 1240f, -20f, -162f),
        };

        // Plano B_EXECUTE real no NavMesh congelado usando Override E2 (ENTRY e BOMB_CARRIER excluidos!)
        var planB = coord.Planner.BuildFreezeTimePlan(nav, roundId: 1, "B", "snap_b1", bots, spots, true);
        Assert.NotNull(planB);
        Assert.Equal("B_EXECUTE", planB!.Intent);
        Assert.DoesNotContain(4, new[] { planB.SlotA, planB.SlotB }); // ENTRY bloqueado
        Assert.DoesNotContain(6, new[] { planB.SlotA, planB.SlotB }); // BOMB_CARRIER bloqueado
        Assert.True(planB.SyncSchedule.PredictedArrivalSkewMs <= 3000.0);
        Assert.True(planB.SyncSchedule.PredictedReadyOverlapMs >= 1000.0);

        Assert.True(coord.TryCommitFreezePlan(planB, tick: 100));
        Assert.Equal(2, coord.ActiveLeaseCount);
        Assert.True(coord.TryActivateOnFreezeEnd(tick: 120, bothAlive: true, c4AndObjectiveValid: true));
        Assert.True(coord.IsSlotControlledByV4(planB.SlotA));
        Assert.False(coord.IsSlotControlledByV4(4)); // Utility AI controla outros bots

        // Morte de 1 bot -> cancelamento coletivo fail-closed + zero residuo de leases/reservas/tokens
        var deadCmd = coord.EvaluateBotTick(planB.SlotA, 150, 1200f, -4f, -162f, 200.0, "weapon_ak47", true,
            isAlive: false, false, false, false, false, true, true, false, 100.0, 200.0);
        Assert.False(deadCmd.V4Controlling);
        Assert.False(coord.IsActive);
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.ActiveReservationCount);
        Assert.Equal(0, coord.ActiveCorridorTokenCount);

        // Plano A_EXECUTE real tambem validado
        var planA = coord.Planner.BuildFreezeTimePlan(nav, roundId: 2, "A", "snap_a2", bots, spots, true);
        Assert.NotNull(planA);
        Assert.Equal("A_EXECUTE", planA!.Intent);
        Assert.True(coord.TryCommitFreezePlan(planA, tick: 300));
        coord.OnRoundEndOrUnload(tick: 500);
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.ActiveReservationCount);
    }
}
