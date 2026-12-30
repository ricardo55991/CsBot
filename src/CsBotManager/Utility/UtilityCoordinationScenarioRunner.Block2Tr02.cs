using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _block2Tr02Mode;
    private readonly List<object> _b2Records = new();
    private bool _b2Started;
    private int _b2Stage;
    private int _b2StageStartTick;
    private string _b2PlanId = string.Empty;
    private float _b2StartAx, _b2StartAy;
    private bool _b2SawPreempt, _b2SawHoldOk, _b2SawResume, _b2SawHandoff, _b2PlanCompleted;
    private bool _b2SawAdaptReplan, _b2ReplanDispatched;
    private string _b2ReplanAction = "NONE";
    private string _b2OriginalDecisionId = string.Empty;
    private string _b2AfterDecisionId = string.Empty;
    private int _b2ReplanRev;
    private bool _b2SupportContinued, _b2CoverMoved;
    private float _b2CoverStartX, _b2CoverStartY;
    private float _b2SupportStartX, _b2SupportStartY;
    private bool _b2ZeroDualOwner = true;

    private void EnqueueBlock2Tr02Suite()
    {
        _queue.Enqueue(new ScenarioStep("B2_CYCLE_PREEMPT_RESUME_COMPLETE",
            "Bloco 2 C1/C2/C14/C15: PLANO -> CONTATO (190t) -> PREEMPCAO -> RETOMADA -> EXECUCAO -> PLAN_COMPLETED",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS",
            "Bloco 2 C9/C12: PLANO -> CONTATO (2 inimigos setor alvo) -> ADAPT_OR_REPLAN -> NOVA DECISAO -> PROGRESSO FISICO",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B2_T1_T6_SUPPORT_AND_C4_COVER",
            "Bloco 2 C5/C7: Suporte sem trade avanca fisicamente e portador C4 proximo ao site executa ProtectC4Cover",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B2_T4_T5_OTHER_SECTOR_AND_SPACED_FIGHTS",
            "Bloco 2 C3/C10/C11: Inimigos em outro setor + audio ocluido/velho, 3 duelos espacados e lock utilitaria H-TR-02",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B2_C16_PARTNER_DEATH_AND_INVIABLE_ABORT",
            "Bloco 2 C13/C16: Morte de parceiro adapta/aborta e 3v2 inviavel encerra fail-closed com 0 leases",
            null, CsTeam.Terrorist));
    }

    private void BeginBlock2Tr02Scenario(ScenarioStep step, float now)
    {
        _b2Started = false;
        _b2Stage = 0;
        _b2StageStartTick = 0;
        _b2PlanId = string.Empty;
        _b2StartAx = _b2StartAy = 0f;
        _b2SawPreempt = _b2SawHoldOk = _b2SawResume = _b2SawHandoff = _b2PlanCompleted = false;
        _b2SawAdaptReplan = _b2ReplanDispatched = false;
        _b2ReplanAction = "NONE";
        _b2OriginalDecisionId = _b2AfterDecisionId = string.Empty;
        _b2ReplanRev = 0;
        _b2SupportContinued = _b2CoverMoved = false;
        _b2CoverStartX = _b2CoverStartY = _b2SupportStartX = _b2SupportStartY = 0f;
        _b2ZeroDualOwner = true;

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.CancelActivePositioningV4ForControlledScenario($"B2:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"B2:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var trs = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist)
            .OrderBy(p => p.Slot)
            .ToList();
        if (trs.Count < 3)
        {
            RecordB2(step.Id, false, $"InsufficientTrBots(tr={trs.Count})", "BLOCKED", now, null);
            CompleteScenario(false, $"InsufficientTrBots(tr={trs.Count})", now);
            return;
        }

        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f));
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));

        var trNoC4 = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
        var botA = trNoC4.Count >= 2 ? trNoC4[0] : trs[0];
        var botB = trNoC4.Count >= 2 ? trNoC4[1] : trs[1];
        _actorSlot = botA.Slot;
        _secondarySlot = botB.Slot;

        var nav = NavMeshGraph.Default;
        if (nav != null && nav.TryGetAreaView(743, out var av743) && nav.TryGetAreaView(783, out var av783))
        {
            if (step.Id == "B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS")
            {
                botA.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -211.0f, -164.0f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1240.0f, -150.0f, -164.0f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
            }
            else if (step.Id == "B2_CYCLE_PREEMPT_RESUME_COMPLETE")
            {
                if (nav.TryGetAreaView(1868, out var av1868))
                {
                    // Cadeia plana, aberta e larga (1868->1705->1674, minDim=192u, z=-164.0) longe dos bots estacionados
                    botA.PlayerPawn.Value?.Teleport(new Vector(av1868.Cx - 24f, av1868.Cy - 24f, av1868.Cz + 4f), new QAngle(0f, -60f, 0f), new Vector(0f, 0f, 0f));
                    botB.PlayerPawn.Value?.Teleport(new Vector(av1868.Cx + 24f, av1868.Cy + 24f, av1868.Cz + 4f), new QAngle(0f, -60f, 0f), new Vector(0f, 0f, 0f));
                }
            }
            else if (step.Id == "B2_T1_T6_SUPPORT_AND_C4_COVER")
            {
                if (nav.TryGetAreaView(722, out var av722) && nav.TryGetAreaView(723, out var av723))
                {
                    botA.PlayerPawn.Value?.Teleport(new Vector(av722.Cx, av722.Cy, av722.Cz + 4f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                    botB.PlayerPawn.Value?.Teleport(new Vector(av723.Cx + 12f, av723.Cy - 18f, av723.Cz + 4f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                }
            }
            else
            {
                botA.PlayerPawn.Value?.Teleport(new Vector(av743.Cx, av743.Cy, av743.Cz + 4f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(av743.Cx + 42f, av743.Cy - 18f, av743.Cz + 4f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
            }
        }
    }

    private static V4TacticalContinuityContext B2BaseCtx(
        PositioningV4ExecutionPhase selfPhase = PositioningV4ExecutionPhase.OPENING_TRANSIT) => new(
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
        SelfIsEntry: true,
        SelfIsTrader: false,
        PartnerAlive: true,
        PartnerCanTrade: true,
        C4InTransit: true,
        C4NearTargetSite: false,
        C4Planted: false,
        C4DroppedUnsecured: false,
        RoundTimeRemainingSeconds: 85f,
        RemainingRouteEtaSeconds: 6.0,
        TeamSmokeCount: 2,
        TeamFlashCount: 2,
        HasPrimaryFirearm: true,
        ActiveStrategyIntent: "B_EXECUTE",
        SelfPhase: selfPhase,
        PartnerPhase: selfPhase,
        TeamPhysicalProgressRatio: 0.35);

    private static PositioningV4TeamPlan BuildShortControlledPlan(NavMeshGraph nav, int slotA, int slotB, int tick, string tag)
    {
        PositioningV4PhaseRoute MakeR(string phaseTag, int[] areas, double dlMs)
        {
            nav.TryGetAreaView(areas[^1], out var endAv);
            return new PositioningV4PhaseRoute(
                phaseTag, $"{tag}_{phaseTag}", $"h_{tag}_{phaseTag}", areas,
                new[] { new PositioningV4Waypoint(endAv.Cx, endAv.Cy, endAv.Cz, areas[^1], phaseTag) },
                350, 2000, 3000, dlMs);
        }

        var openR = MakeR("OPENING_TRANSIT_ROUTE", new[] { 743, 783 }, 14000);
        var stgR = MakeR("STAGING_APPROACH_ROUTE", new[] { 783, 789 }, 18000);
        var finR = MakeR("FINAL_APPROACH_V3_ROUTE", new[] { 789 }, 18000);
        var gA = new PositioningV4GlobalRoute(true, "", $"ga_{tag}", $"gha_{tag}", $"cda_{tag}", "b2_spot_a", CanonicalSector.B, "b2_stg", false, Array.Empty<string>(), 700, 1.0, openR, stgR, finR, 3000, 8000, 0);
        var gB = new PositioningV4GlobalRoute(true, "", $"gb_{tag}", $"ghb_{tag}", $"cdb_{tag}", "b2_spot_b", CanonicalSector.B, "b2_stg", false, Array.Empty<string>(), 700, 1.0, openR, stgR, finR, 3000, 8000, 0);
        var sched = new SynchronizationSchedule(true, "B2_SYNC", 0, 0, 0, 0, 3000, 0);
        return new PositioningV4TeamPlan($"b2_{tag}_{tick}", $"ph_{tag}_{tick}", $"pair_{tag}", $"snap_{tag}", 99, "B", "B_EXECUTE", slotA, "SUPPORT", gA, slotB, "LURK", gB, sched);
    }

    private void TickBlock2Tr02Scenario(ScenarioStep step, float now, float elapsed)
    {
        if (elapsed < 0.25f) return;
        var nav = NavMeshGraph.Default;
        var coord = _plugin.GetControlledTrV4Coordinator();
        var a = Utilities.GetPlayerFromSlot(_actorSlot);
        var b = Utilities.GetPlayerFromSlot(_secondarySlot);
        if (nav == null || coord == null || a == null || b == null || a.PlayerPawn.Value?.AbsOrigin == null || b.PlayerPawn.Value?.AbsOrigin == null)
        {
            RecordB2(step.Id, false, "MissingNavCoordOrBots", "BLOCKED", now, null);
            CompleteScenario(false, "MissingNavCoordOrBots", now);
            return;
        }

        int tick = Server.TickCount;
        var pa = a.PlayerPawn.Value!.AbsOrigin!;
        var pb = b.PlayerPawn.Value!.AbsOrigin!;
        int areaA = nav.ProjectPoint(pa.X, pa.Y, pa.Z, PositioningV3SegmentCertifier.WaypointSnapUnits).AreaId;
        int areaB = nav.ProjectPoint(pb.X, pb.Y, pb.Z, PositioningV3SegmentCertifier.WaypointSnapUnits).AreaId;
        if (_locomotionDriver.OwnershipView.OwnershipConflictsDetected > 0) _b2ZeroDualOwner = false;

        switch (step.Id)
        {
            case "B2_CYCLE_PREEMPT_RESUME_COMPLETE":
            {
                if (!_b2Started)
                {
                    _b2Started = true;
                    _b2StartAx = pa.X; _b2StartAy = pa.Y;
                    var plan = BuildShortControlledPlan(nav, a.Slot, b.Slot, tick, "cycle_complete");
                    nav.TryGetAreaView(1705, out var av1705c);
                    nav.TryGetAreaView(1674, out var av1674c);
                    var flatOpen = new PositioningV4PhaseRoute(
                        "OPENING_TRANSIT_ROUTE", "flat_cycle_open", "h_fc_open", new[] { 1868, 1705 },
                        new[] { new PositioningV4Waypoint(av1705c.Cx, av1705c.Cy, av1705c.Cz, 1705, "OPENING_TRANSIT_ROUTE") },
                        180, 1000, 2000, 14000);
                    var flatStg = new PositioningV4PhaseRoute(
                        "STAGING_APPROACH_ROUTE", "flat_cycle_stg", "h_fc_stg", new[] { 1705, 1674 },
                        new[] { new PositioningV4Waypoint(av1674c.Cx, av1674c.Cy, av1674c.Cz, 1674, "STAGING_APPROACH_ROUTE") },
                        220, 1200, 2500, 18000);
                    var flatFinA = new PositioningV4PhaseRoute(
                        "FINAL_APPROACH_V3_ROUTE", "flat_cycle_finA", "h_fc_finA", new[] { 1674 },
                        new[] { new PositioningV4Waypoint(av1674c.Cx - 24f, av1674c.Cy - 24f, av1674c.Cz, 1674, "FINAL_APPROACH_V3_ROUTE") },
                        100, 1000, 2000, 18000);
                    var flatFinB = new PositioningV4PhaseRoute(
                        "FINAL_APPROACH_V3_ROUTE", "flat_cycle_finB", "h_fc_finB", new[] { 1674 },
                        new[] { new PositioningV4Waypoint(av1674c.Cx + 24f, av1674c.Cy + 24f, av1674c.Cz, 1674, "FINAL_APPROACH_V3_ROUTE") },
                        100, 1000, 2000, 18000);
                    plan = plan with
                    {
                        RouteA = plan.RouteA with { OpeningRoute = flatOpen, StagingRoute = flatStg, FinalV3Route = flatFinA },
                        RouteB = plan.RouteB with { OpeningRoute = flatOpen, StagingRoute = flatStg, FinalV3Route = flatFinB },
                    };
                    _b2PlanId = plan.PlanId;
                    if (!coord.TryCommitFreezePlan(plan, tick) || !coord.TryActivateOnFreezeEnd(tick, true, true))
                    {
                        RecordB2(step.Id, false, "PlanCommitOrActivateFailed", "BLOCKED", now, null);
                        CompleteScenario(false, "PlanCommitOrActivateFailed", now);
                        return;
                    }
                    _b2Stage = 1;
                    _b2StageStartTick = tick;
                    return;
                }

                if (_b2Stage == 1)
                {
                    // Stage 1: caminhada inicial fisica (0.5s) em OPENING_TRANSIT com velocidade real
                    double spA = RealSpeed2D(a), spB = RealSpeed2D(b);
                    var cA = coord.EvaluateBotTick(a.Slot, tick, pa.X, pa.Y, pa.Z, spA, "weapon_ak47", true, true, false, false, false, false, true, true, false, 90, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: B2BaseCtx());
                    var cB = coord.EvaluateBotTick(b.Slot, tick, pb.X, pb.Y, pb.Z, spB, "weapon_ak47", true, true, false, false, false, false, true, true, false, 90, 0, nav: nav, currentNavAreaId: areaB, activeWeaponHandle: 2, nextPrimaryAttackTick: tick - 10, continuityContext: B2BaseCtx());
                    ApplyB2Move(a, cA, tick);
                    ApplyB2Move(b, cB, tick);
                    if (tick - _b2StageStartTick >= 24)
                    {
                        _b2Stage = 2;
                        _b2StageStartTick = tick;
                    }
                    return;
                }

                if (_b2Stage == 2)
                {
                    // Stage 2: Duelo legitimo de 190 ticks -> BotA preemptado, BotB em hold dentro do novo teto (sem TEAM_HOLD_TIMEOUT!)
                    double spB = RealSpeed2D(b);
                    var cA = coord.EvaluateBotTick(a.Slot, tick, pa.X, pa.Y, pa.Z, RealSpeed2D(a), "weapon_ak47", true, true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: B2BaseCtx() with { SelfEnemyVisible = true });
                    var cB = coord.EvaluateBotTick(b.Slot, tick, pb.X, pb.Y, pb.Z, spB, "weapon_ak47", true, true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaB, activeWeaponHandle: 2, nextPrimaryAttackTick: tick - 10, continuityContext: B2BaseCtx());
                    if (cA.SuspendedSelfOnly) _b2SawPreempt = true;
                    if (cB.V4Controlling && cB.ContinuityDecision == V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD) _b2SawHoldOk = true;
                    if (a.PlayerPawn.Value?.Bot != null) a.PlayerPawn.Value.Bot.IsStopping = true;
                    ApplyB2Move(b, cB, tick);
                    if (!coord.IsActive)
                    {
                        RecordB2(step.Id, false, $"PlanAbortedDuringDuel(reason={coord.Lifecycle?.Cancellation?.Reason})", "TEAM_HOLD_ABORT", now, null);
                        CompleteScenario(false, $"PlanAbortedDuringDuel({coord.Lifecycle?.Cancellation?.Reason})", now);
                        return;
                    }
                    if (tick - _b2StageStartTick >= 190)
                    {
                        _b2Stage = 3;
                        _b2StageStartTick = tick;
                    }
                    return;
                }

                if (_b2Stage == 3)
                {
                    // Stage 3: Ameaca cessa -> aguarda histerese >= 48t e retoma + caminha fisicamente ate PLAN_COMPLETED
                    double spA = RealSpeed2D(a), spB = RealSpeed2D(b);
                    var cA = coord.EvaluateBotTick(a.Slot, tick, pa.X, pa.Y, pa.Z, spA, "weapon_ak47", true, true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: B2BaseCtx(coord.BotA?.Phase ?? PositioningV4ExecutionPhase.OPENING_TRANSIT));
                    var cB = coord.EvaluateBotTick(b.Slot, tick, pb.X, pb.Y, pb.Z, spB, "weapon_ak47", true, true, false, false, false, false, true, true, false, 120, 0, nav: nav, currentNavAreaId: areaB, activeWeaponHandle: 2, nextPrimaryAttackTick: tick - 10, continuityContext: B2BaseCtx(coord.BotB?.Phase ?? PositioningV4ExecutionPhase.OPENING_TRANSIT));
                    if (cA.ResumedFromPreemption) _b2SawResume = true;
                    var curPh = coord.Lifecycle?.CurrentPhase;
                    if (curPh is PositioningV4ExecutionPhase.FINAL_APPROACH_V3
                        or PositioningV4ExecutionPhase.READY_ON_SPOT
                        or PositioningV4ExecutionPhase.PLAN_COMPLETED)
                        _b2SawHandoff = true;
                    if (cA.Reason == "V4_PLAN_COMPLETED" || cB.Reason == "V4_PLAN_COMPLETED" || coord.Lifecycle?.CurrentPhase == PositioningV4ExecutionPhase.PLAN_COMPLETED)
                    {
                        _b2PlanCompleted = true;
                    }
                    else
                    {
                        ApplyB2Move(a, cA, tick);
                        ApplyB2Move(b, cB, tick);
                    }

                    if (_b2PlanCompleted || !coord.IsActive || elapsed >= 28.0f)
                    {
                        float movedA = MathF.Sqrt((pa.X - _b2StartAx) * (pa.X - _b2StartAx) + (pa.Y - _b2StartAy) * (pa.Y - _b2StartAy));
                        var preCleanPhase = coord.Lifecycle?.CurrentPhase;
                        string preCleanCancel = coord.Lifecycle?.Cancellation?.Reason ?? string.Empty;
                        int preCleanPausedTicks = coord.Lifecycle?.PausedPhaseTicks ?? 0;
                        bool zeroLeases = coord.ActiveLeaseCount == 0 && coord.NativeSuppressionLease.ActiveLeaseCount == 0 && coord.WeaponAuthority.ActiveLeaseCount == 0;
                        bool pass = _b2SawPreempt && _b2SawHoldOk && _b2SawResume && _b2SawHandoff && _b2PlanCompleted && movedA >= 20.0f && zeroLeases && _b2ZeroDualOwner;
                        coord.CancelAndRestoreUtilityAi("B2_CLEANUP", tick);
                        string det = $"plan={_b2PlanId} preempt={_b2SawPreempt} holdOk={_b2SawHoldOk} resume={_b2SawResume} handoff={_b2SawHandoff} completed={_b2PlanCompleted} movedA={movedA:F1}u zeroLeases={zeroLeases} dualOk={_b2ZeroDualOwner} lastPhase={preCleanPhase} cancel={preCleanCancel}";
                        RecordB2(step.Id, pass, det, pass ? "FULL_CYCLE_PLAN_COMPLETED" : "CYCLE_INCOMPLETE", now, new
                        {
                            plan_id = _b2PlanId, preempt = _b2SawPreempt, hold_ok = _b2SawHoldOk, resume = _b2SawResume,
                            handoff = _b2SawHandoff, completed = _b2PlanCompleted, moved_a_u = MathF.Round(movedA, 1),
                            zero_leases = zeroLeases, zero_dual_owner = _b2ZeroDualOwner,
                            last_phase = preCleanPhase?.ToString() ?? "NULL",
                            cancel_reason = preCleanCancel,
                            paused_phase_ticks = preCleanPausedTicks,
                        });
                        CompleteScenario(pass, det, now);
                    }
                    return;
                }
                return;
            }

            case "B2_CYCLE_ADAPT_OR_REPLAN_PROGRESS":
            {
                if (!_b2Started)
                {
                    _b2Started = true;
                    _b2OriginalDecisionId = $"dec_b2_tac05_{tick}";
                    _plugin.EnsureControlledTrMacroPlan("A", _b2OriginalDecisionId);
                    bool ok = _plugin.TryStartControlledTrV4Scenario(a, b, "A", "a_tetris_corner_ramp_palace", "tr_a_ramp_staging_wait", out _b2PlanId, out _, out string err);
                    if (!ok)
                    {
                        RecordB2(step.Id, false, $"StartTrV4Failed:{err}", "BLOCKED", now, null);
                        CompleteScenario(false, $"StartTrV4Failed:{err}", now);
                        return;
                    }
                    _b2Stage = 1;
                    _b2StageStartTick = tick;
                    return;
                }
                if (_b2Stage == 1)
                {
                    _plugin.TickControlledTrV4ForScenario();
                    if (tick - _b2StageStartTick >= 16)
                    {
                        var multiCtx = B2BaseCtx(PositioningV4ExecutionPhase.STAGING_APPROACH) with
                        {
                            AliveTrAllies = 4,
                            ConfirmedEnemiesInTargetSector = 2,
                            TotalRecentlyConfirmedEnemies = 2,
                            ThreatDistanceUnits = 520f,
                            C4NearTargetSite = false,
                            RoundTimeRemainingSeconds = 60f,
                        };
                        var cmd = coord.EvaluateBotTick(a.Slot, tick, pa.X, pa.Y, pa.Z, RealSpeed2D(a), "weapon_ak47", true, true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: multiCtx);
                        _b2SawAdaptReplan = cmd.ContinuityDecision == V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN && cmd.TriggerMacroReplan && !coord.IsActive;
                        foreach (var pbSlot in new[] { a, b })
                        {
                            _locomotionDriver.ClearNavigation(pbSlot.Slot);
                            if (pbSlot.PlayerPawn.Value?.Bot != null) pbSlot.PlayerPawn.Value.Bot.IsStopping = false;
                        }
                        var trAlive = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.Terrorist).ToList();
                        var outcome = _plugin.DispatchControlledTrMacroReplan(trAlive, "A", cmd.Reason, confirmedCurrentSite: 2, confirmedOtherSite: 0, c4Available: true, roundTimeRemaining: 60f);
                        if (outcome != null && outcome.Dispatched)
                        {
                            _b2ReplanDispatched = true;
                            _b2ReplanAction = outcome.Action.ToString();
                            _b2ReplanRev = outcome.NewTacticRevision;
                            _b2AfterDecisionId = _plugin.GetControlledTrMacroPlan()?.DecisionId ?? string.Empty;
                        }
                        _b2StartAx = pa.X; _b2StartAy = pa.Y;
                        _b2Stage = 2;
                        _b2StageStartTick = tick;
                    }
                    return;
                }
                if (_b2Stage == 2)
                {
                    float moved = MathF.Sqrt((pa.X - _b2StartAx) * (pa.X - _b2StartAx) + (pa.Y - _b2StartAy) * (pa.Y - _b2StartAy));
                    if (moved >= 40.0f || elapsed >= 8.0f)
                    {
                        bool tac05Ok = _b2OriginalDecisionId == _b2AfterDecisionId && !string.IsNullOrEmpty(_b2OriginalDecisionId);
                        bool zeroLeases = coord.ActiveLeaseCount == 0 && coord.NativeSuppressionLease.ActiveLeaseCount == 0;
                        bool pass = _b2SawAdaptReplan && _b2ReplanDispatched && tac05Ok && moved >= 40.0f && zeroLeases;
                        string det = $"adaptReplan={_b2SawAdaptReplan} dispatched={_b2ReplanDispatched} action={_b2ReplanAction} rev={_b2ReplanRev} tac05Ok={tac05Ok} moved={moved:F1}u zeroLeases={zeroLeases}";
                        RecordB2(step.Id, pass, det, pass ? "ADAPT_REPLAN_PHYSICAL_PROGRESS" : "REPLAN_FAILED", now, new
                        {
                            adapt_replan = _b2SawAdaptReplan, dispatched = _b2ReplanDispatched, action = _b2ReplanAction,
                            new_rev = _b2ReplanRev, tac05_preserved = tac05Ok, moved_u = MathF.Round(moved, 1), zero_leases = zeroLeases,
                        });
                        CompleteScenario(pass, det, now);
                    }
                    return;
                }
                return;
            }

            case "B2_T1_T6_SUPPORT_AND_C4_COVER":
            {
                if (!_b2Started)
                {
                    _b2Started = true;
                    var plan = BuildShortControlledPlan(nav, a.Slot, b.Slot, tick, "t1_t6_cover");
                    nav.TryGetAreaView(724, out var av724);
                    var flatStg = new PositioningV4PhaseRoute(
                        "STAGING_APPROACH_ROUTE", "flat_stg", "h_flat_stg", new[] { 723, 722, 724 },
                        new[] { new PositioningV4Waypoint(av724.Cx, av724.Cy, av724.Cz, 724, "STAGING_APPROACH_ROUTE") },
                        200, 1500, 2500, 18000);
                    plan = plan with
                    {
                        RouteA = plan.RouteA with { StagingRoute = flatStg },
                        RouteB = plan.RouteB with { StagingRoute = flatStg },
                    };
                    if (!coord.TryCommitFreezePlan(plan, tick) || !coord.TryActivateOnFreezeEnd(tick, true, true))
                    {
                        RecordB2(step.Id, false, "CommitOrActivateFailed", "BLOCKED", now, null);
                        CompleteScenario(false, "CommitOrActivateFailed", now);
                        return;
                    }
                    coord.BotA!.Phase = PositioningV4ExecutionPhase.STAGING_APPROACH;
                    coord.BotA.NavAreaIndex = 1; // em 722 com 723 plana atras (61.0u, dz=-1.3u)
                    coord.BotB!.Phase = PositioningV4ExecutionPhase.STAGING_APPROACH;
                    coord.BotB.NavAreaIndex = 0; // em 723 avancando para 722->724
                    _b2CoverStartX = pa.X; _b2CoverStartY = pa.Y;
                    _b2SupportStartX = pb.X; _b2SupportStartY = pb.Y;
                    _b2Stage = 1;
                    return;
                }
                var c4Ctx = B2BaseCtx(PositioningV4ExecutionPhase.STAGING_APPROACH) with
                {
                    C4NearTargetSite = true, SelfCarryingC4 = true, PartnerEnemyVisible = true, PartnerCanTrade = false, RoundTimeRemainingSeconds = 45f
                };
                var supCtx = B2BaseCtx(PositioningV4ExecutionPhase.STAGING_APPROACH) with
                {
                    PartnerEnemyVisible = true, PartnerCanTrade = false, PartnerInActiveCombat = true
                };
                var cA = coord.EvaluateBotTick(a.Slot, tick, pa.X, pa.Y, pa.Z, RealSpeed2D(a), "weapon_ak47", true, true, false, false, false, false, true, true, false, 600, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: c4Ctx);
                var cB = coord.EvaluateBotTick(b.Slot, tick, pb.X, pb.Y, pb.Z, RealSpeed2D(b), "weapon_ak47", true, true, false, false, false, false, true, true, false, 600, 0, nav: nav, currentNavAreaId: areaB, activeWeaponHandle: 2, nextPrimaryAttackTick: tick - 10, continuityContext: supCtx);
                if (cB.ContinuityDecision == V4TacticalContinuityDecisionKind.CONTINUE_PLAN && cB.PartnerAction == V4PartnerTacticalAction.ContinueSupport && !cB.HoldStop)
                    _b2SupportContinued = true;
                ApplyB2Move(a, cA, tick);
                ApplyB2Move(b, cB, tick);

                float movedCover = MathF.Sqrt((pa.X - _b2CoverStartX) * (pa.X - _b2CoverStartX) + (pa.Y - _b2CoverStartY) * (pa.Y - _b2CoverStartY));
                float movedSup = MathF.Sqrt((pb.X - _b2SupportStartX) * (pb.X - _b2SupportStartX) + (pb.Y - _b2SupportStartY) * (pb.Y - _b2SupportStartY));
                bool coverActionOk = cA.PartnerAction == V4PartnerTacticalAction.ProtectC4Cover;
                if (movedCover >= 20.0f && coverActionOk) _b2CoverMoved = true;

                if ((_b2SupportContinued && _b2CoverMoved && movedSup >= 35.0f) || elapsed >= 6.0f)
                {
                    bool pass = _b2SupportContinued && _b2CoverMoved && movedSup >= 35.0f && coverActionOk;
                    coord.CancelAndRestoreUtilityAi("B2_T1_T6_DONE", tick);
                    string det = $"supportContinued={_b2SupportContinued} movedSup={movedSup:F1}u coverAction={cA.PartnerAction} coverActionOk={coverActionOk} movedCover={movedCover:F1}u";
                    RecordB2(step.Id, pass, det, pass ? "SUPPORT_AND_C4_COVER_VERIFIED" : "T1_T6_FAILED", now, new { _b2SupportContinued, movedSup, movedCover, coverAction = cA.PartnerAction.ToString(), coverActionOk });
                    CompleteScenario(pass, det, now);
                }
                return;
            }

            case "B2_T4_T5_OTHER_SECTOR_AND_SPACED_FIGHTS":
            {
                var plan = BuildShortControlledPlan(nav, a.Slot, b.Slot, tick, "t4_t5");
                if (!coord.TryCommitFreezePlan(plan, tick) || !coord.TryActivateOnFreezeEnd(tick, true, true))
                {
                    RecordB2(step.Id, false, "CommitOrActivateFailed", "BLOCKED", now, null);
                    CompleteScenario(false, "CommitOrActivateFailed", now);
                    return;
                }

                // T4: 2 inimigos em outro setor -> CONTINUE_PLAN (verificacao deterministica do coordenador + lock live H-TR-02)
                var otherCtx = B2BaseCtx() with { ConfirmedEnemiesInTargetSector = 0, ConfirmedEnemiesInOtherSectors = 2, TotalRecentlyConfirmedEnemies = 2, ThreatDistanceUnits = 700f };
                var cOther = coord.EvaluateBotTick(a.Slot, tick, pa.X, pa.Y, pa.Z, RealSpeed2D(a), "weapon_ak47", true, true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: otherCtx);
                bool t4Ok = cOther.ContinuityDecision == V4TacticalContinuityDecisionKind.CONTINUE_PLAN
                    && !PositioningV4TacticalContinuityEvaluator.IsCriticalSoundActionable(1.2f, 250f, false, 300f)
                    && !PositioningV4TacticalContinuityEvaluator.IsCriticalSoundActionable(0.2f, 250f, true, 1200f);

                // T5: 3 duelos espacados (> 320t) + H-TR-02 utility lineup lock durante preempcao (sem bloquear trade/anti-flash)
                bool utilLockedDuringPreempt = false;
                bool generalLockUnaffected = false;
                string lockReason = string.Empty;
                int[] fights = { tick + 10, tick + 410, tick + 810 };
                bool t5Ok = true;
                foreach (int ft in fights)
                {
                    var cf = coord.EvaluateBotTick(a.Slot, ft, pa.X, pa.Y, pa.Z, 0, "weapon_ak47", true, true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: ft - 5, continuityContext: B2BaseCtx() with { SelfEnemyVisible = true });
                    if (cf.ContinuityDecision != V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION) t5Ok = false;
                    if (!utilLockedDuringPreempt)
                    {
                        utilLockedDuringPreempt = _locomotionDriver.UtilityTaskCoordinator.IsSlotLockedForUtilityLineup(a.Slot, out lockReason);
                        generalLockUnaffected = !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(a.Slot, out _);
                    }
                    var cr = coord.EvaluateBotTick(a.Slot, ft + 60, pa.X + 60f, pa.Y, pa.Z, 0, "weapon_ak47", true, true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: ft + 50, continuityContext: B2BaseCtx());
                    if (!cr.ResumedFromPreemption) t5Ok = false;
                }
                bool lockOk = utilLockedDuringPreempt && generalLockUnaffected && lockReason.Contains("PositioningV4PlanMember", StringComparison.Ordinal);
                coord.CancelAndRestoreUtilityAi("B2_T4_T5_DONE", tick + 900);
                bool unlockedAfter = !_locomotionDriver.UtilityTaskCoordinator.IsSlotLockedForUtilityLineup(a.Slot, out _);
                bool pass = t4Ok && t5Ok && lockOk && unlockedAfter;
                string det = $"[COORDINATOR+LIVE_LOCK] t4Ok={t4Ok} t5Ok={t5Ok} lockOk={lockOk}({lockReason}) generalLockUnaffected={generalLockUnaffected} unlockedAfter={unlockedAfter}";
                RecordB2(step.Id, pass, det, pass ? "T4_T5_HTR02_VERIFIED" : "T4_T5_FAILED", now, new { t4Ok, t5Ok, lockOk, lockReason, generalLockUnaffected, unlockedAfter });
                CompleteScenario(pass, det, now);
                return;
            }

            case "B2_C16_PARTNER_DEATH_AND_INVIABLE_ABORT":
            {
                var p1 = BuildShortControlledPlan(nav, a.Slot, b.Slot, tick, "c16_adapt");
                if (!coord.TryCommitFreezePlan(p1, tick) || !coord.TryActivateOnFreezeEnd(tick, true, true))
                {
                    RecordB2(step.Id, false, "CommitOrActivateP1Failed", "BLOCKED", now, null);
                    CompleteScenario(false, "CommitOrActivateP1Failed", now);
                    return;
                }
                var cAdapt = coord.EvaluateBotTick(a.Slot, tick, pa.X, pa.Y, pa.Z, 0, "weapon_ak47", true, true, false, false, false, false, true, true, false, 9999, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 5, continuityContext: B2BaseCtx() with { PartnerAlive = false, AliveTrAllies = 3, RoundTimeRemainingSeconds = 55f });
                bool adaptOk = cAdapt.ContinuityDecision == V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN && cAdapt.TriggerMacroReplan && coord.ActiveLeaseCount == 0;

                var p2 = BuildShortControlledPlan(nav, a.Slot, b.Slot, tick + 10, "c13_abort");
                if (!coord.TryCommitFreezePlan(p2, tick + 10) || !coord.TryActivateOnFreezeEnd(tick + 10, true, true))
                {
                    RecordB2(step.Id, false, "CommitOrActivateP2Failed", "BLOCKED", now, null);
                    CompleteScenario(false, "CommitOrActivateP2Failed", now);
                    return;
                }
                var cAbort = coord.EvaluateBotTick(a.Slot, tick + 10, pa.X, pa.Y, pa.Z, 0, "weapon_ak47", true, true, true, true, false, false, true, true, false, 9999, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick + 5, continuityContext: B2BaseCtx() with { ConfirmedEnemiesInTargetSector = 3, AliveTrAllies = 2, RoundTimeRemainingSeconds = 55f });
                bool abortOk = cAbort.ContinuityDecision == V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT && !cAbort.TriggerMacroReplan && coord.ActiveLeaseCount == 0 && coord.NativeSuppressionLease.ActiveLeaseCount == 0;

                bool pass = adaptOk && abortOk;
                string det = $"adaptOk={adaptOk} abortOk={abortOk} leases={coord.ActiveLeaseCount}";
                RecordB2(step.Id, pass, det, pass ? "PARTNER_DEATH_AND_ABORT_VERIFIED" : "C16_FAILED", now, new { adaptOk, abortOk, leases = coord.ActiveLeaseCount });
                CompleteScenario(pass, det, now);
                return;
            }
        }
    }

    private static double RealSpeed2D(CCSPlayerController bot)
    {
        var v = bot.PlayerPawn.Value?.AbsVelocity;
        return v != null ? Math.Sqrt(v.X * v.X + v.Y * v.Y) : 0.0;
    }

    private static void ApplyB2Move(CCSPlayerController bot, V4BotTickCommand cmd, int tick)
    {
        var pb = bot.PlayerPawn.Value?.Bot;
        if (pb == null) return;
        if (!cmd.V4Controlling) return;
        if (cmd.HoldStop)
        {
            pb.IsStopping = true;
            return;
        }
        pb.IsStopping = false;
        NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
            bot, pb, bot.Slot, tick,
            cmd.TargetX, cmd.TargetY, cmd.TargetZ,
            forceRepath: cmd.RequestStepUpJump,
            isolateExternalBotState: true,
            applyStepUpJumpImpulse: cmd.RequestStepUpJump,
            useInternalNavSteerFallback: !cmd.DisableInternalNavSteerFallback);
    }

    private void RecordB2(string id, bool pass, string detail, string classification, float now, object? extra)
    {
        _b2Records.Add(new
        {
            id,
            passed = pass,
            classification,
            detail,
            timestamp = now,
            data_nature = "CONTROLLED_SERVER_SCENARIO",
            extra,
        });
    }
}
