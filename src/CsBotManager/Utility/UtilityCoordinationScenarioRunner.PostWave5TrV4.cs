using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _postWave5TrV4Mode;
    private readonly List<object> _pw5Records = new();
    private bool _pw5Started;
    private int _pw5UnrecoveredBefore;
    private int _pw5InitialNavIdx;
    private int _pw5MaxNavIdx;
    private string _pw5PlanId = string.Empty;
    private int _pw5BlockerSlot = -1;
    private bool _pw5Crossed;
    private float _pw5StartX;
    private float _pw5StartY;
    private float _pw5StartZ;
    private float _pw5MaxZ = -9999f;
    private bool _pw5SawRecovery;
    private int _pw5Stage;

    private void EnqueuePostWave5TrV4Suite()
    {
        _queue.Enqueue(new ScenarioStep("PW5_NAV_783_789",
            "MOV-RC1: R07 s9 (743->783->789) sem avanco prematuro dentro de area 743",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("PW5_NAV_757_981",
            "MOV-RC1: R08 s2 (760->757->981) sem avanco prematuro dentro de area 760",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("PW5_NAV_960_962_SANDWICH",
            "MOV-RC3: R12 s8 (960->962) em sanduiche quina+aliado desengata sem esgotar budget",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("PW5_NAV_1468_1496_NO_STEPUP",
            "MOV-RC2: R16 s7 (1468->1496) certifier V4 rejeita STEP_UP +56u (rota escadas pura ou rejeicao)",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("PW5_TR_LOCAL_PREEMPT_AND_RESUME",
            "Continuidade TR: contato isolado preempta apenas 1 slot, parceiro permanece ativo, retoma apos histerese com 0 leases orfaos",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("PW5_TR_MULTI_ENEMY_ADAPT_OR_ABORT",
            "Continuidade TR: multiplos inimigos confirmados disparam ADAPT_OR_REPLAN/COLLECTIVE_ABORT limpando 100% dos leases",
            null, CsTeam.Terrorist));
    }

    private void BeginPostWave5TrV4Scenario(ScenarioStep step, float now)
    {
        _pw5Started = false;
        _pw5UnrecoveredBefore = 0;
        _pw5InitialNavIdx = 0;
        _pw5MaxNavIdx = 0;
        _pw5PlanId = string.Empty;
        _pw5BlockerSlot = -1;
        _pw5Crossed = false;
        _pw5StartX = 0f;
        _pw5StartY = 0f;
        _pw5StartZ = 0f;
        _pw5MaxZ = -9999f;
        _pw5SawRecovery = false;
        _pw5Stage = 0;

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.CancelActivePositioningV4ForControlledScenario($"PW5:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"PW5:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var trs = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist)
            .OrderBy(p => p.Slot)
            .ToList();
        if (trs.Count < 3)
        {
            RecordPw5(step.Id, false, $"InsufficientTrBots(tr={trs.Count})", "BLOCKED", now, null);
            CompleteScenario(false, $"InsufficientTrBots(tr={trs.Count})", now);
            return;
        }

        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f));
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));

        var trNoC4 = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
        var botA = trNoC4.Count >= 3 ? trNoC4[0] : trs[0];
        var botB = trNoC4.Count >= 3 ? trNoC4[1] : trs[1];
        var blocker = trNoC4.Count >= 3 ? trNoC4[2] : trs[2];
        _actorSlot = botA.Slot;
        _secondarySlot = botB.Slot;

        switch (step.Id)
        {
            case "PW5_NAV_783_789":
                // Exata posicao onde R07 s9 avancava prematuramente de 743->783 para 783->789 ainda em area 743
                botA.PlayerPawn.Value?.Teleport(new Vector(1114.4f, 250.0f, -240.8f), new QAngle(0f, 58f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "PW5_NAV_757_981":
                // Exata posicao onde R08 s2 avancava prematuramente de 760->757 para 757->981 ainda em area 760
                botA.PlayerPawn.Value?.Teleport(new Vector(1232.7f, -340.6f, -164.6f), new QAngle(0f, -45f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "PW5_NAV_960_962_SANDWICH":
                // R12 s8 (QA-02): exata quina (750.1,-1146.8,-258.2) + aliado bloqueador atras no centroide de area 960
                // em (765,-1110,-255.5): |dx|=14.9u, |dy|=36.8u >= 32u (folga +4.8u entre AABBs 32x32, dist2D=39.7u < 48u).
                botA.PlayerPawn.Value?.Teleport(new Vector(750.1f, -1146.8f, -258.2f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -211.0f, -164.0f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                blocker.PlayerPawn.Value?.Teleport(new Vector(765.0f, -1110.0f, -255.5f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                if (blocker.PlayerPawn.Value?.Bot != null) blocker.PlayerPawn.Value.Bot.IsStopping = true;
                _pw5BlockerSlot = blocker.Slot;
                break;
            case "PW5_NAV_1468_1496_NO_STEPUP":
            case "PW5_TR_LOCAL_PREEMPT_AND_RESUME":
            case "PW5_TR_MULTI_ENEMY_ADAPT_OR_ABORT":
                botA.PlayerPawn.Value?.Teleport(new Vector(1142.5f, 212.6f, -188.9f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
        }
    }

    private void TickPostWave5TrV4Scenario(ScenarioStep step, float now, float elapsed)
    {
        if (_pw5BlockerSlot >= 0)
        {
            var blk = Utilities.GetPlayerFromSlot(_pw5BlockerSlot);
            var blkPawn = blk?.PlayerPawn.Value;
            if (blkPawn != null && blkPawn.IsValid)
            {
                if (blkPawn.Bot != null) blkPawn.Bot.IsStopping = true;
                blkPawn.Teleport(null, null, new Vector(0f, 0f, blkPawn.AbsVelocity?.Z ?? 0f));
            }
        }

        if (elapsed < 0.25f) return;

        // Cenario de certifier puro (MOV-RC2)
        if (step.Id == "PW5_NAV_1468_1496_NO_STEPUP")
        {
            var nav = NavMeshGraph.Default;
            var coord = _plugin.GetControlledTrV4Coordinator();
            if (nav == null || coord == null)
            {
                RecordPw5(step.Id, false, "NavOrCoordinatorMissing", "BLOCKED", now, null);
                CompleteScenario(false, "NavOrCoordinatorMissing", now);
                return;
            }
            var route = coord.Planner.Certifier.BuildAndCertify(nav, 1216f, -211f, -164f,
                "a_palace_deep_room", CanonicalSector.A, 90.0f, -2244.6f, -40.0f, "A_EXECUTE", true, _actorSlot);
            bool hasSpecial = false;
            if (route.Certified)
            {
                var all = (route.OpeningRoute?.NavAreas ?? Array.Empty<int>())
                    .Concat(route.StagingRoute?.NavAreas ?? Array.Empty<int>())
                    .Concat(route.FinalV3Route?.NavAreas ?? Array.Empty<int>())
                    .ToArray();
                for (int i = 1; i < all.Length; i++)
                {
                    var e = nav.EvaluateDirectedEdgeTraversability(all[i - 1], all[i], allowExplicitSpecialTransition: false);
                    if (e.Status == DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition)
                    {
                        hasSpecial = true;
                        break;
                    }
                }
            }
            // Recovery fallback tambem nao pode selecionar cliff ascendente +56u (1468->1496)
            var cliffRoute = new PositioningV4PhaseRoute("FINAL_APPROACH_V3_ROUTE", "cliff", "hcliff", new[] { 1468, 1496 },
                new[] { new PositioningV4Waypoint(-13.5f, -1761f, -108f, 1496, "FINAL_APPROACH_V3_ROUTE") }, 80, 500, 1000, 18000);
            var rec = coord.CorridorSteering.SelectTopologicalRecoveryNode(nav, cliffRoute, 0, 0, -20.0f, -1740.5f, -168.0f, (_, _, _, _, _, _) => false);
            bool pass = !hasSpecial && rec.TargetAreaId != 1496;
            string det = $"certified={route.Certified} reason={route.RejectReason} hasSpecialStepUp={hasSpecial} recTargetArea={rec.TargetAreaId} recStrategy={rec.NodeStrategy}";
            RecordPw5(step.Id, pass, det, pass ? "ZERO_STEP_UP_VERIFIED" : "STEP_UP_LEAK", now, new { route.Certified, route.RejectReason, hasSpecial, recTargetArea = rec.TargetAreaId, rec.NodeStrategy });
            CompleteScenario(pass, det, now);
            return;
        }

        var a = Utilities.GetPlayerFromSlot(_actorSlot);
        var b = Utilities.GetPlayerFromSlot(_secondarySlot);
        if (a == null || b == null)
        {
            RecordPw5(step.Id, false, "ActorMissing", "BLOCKED", now, null);
            CompleteScenario(false, "ActorMissing", now);
            return;
        }

        // Cenarios fisicos de continuidade tatica TR (usam o coordenador real com leases reais)
        if (step.Id == "PW5_TR_LOCAL_PREEMPT_AND_RESUME" || step.Id == "PW5_TR_MULTI_ENEMY_ADAPT_OR_ABORT")
        {
            if (!_pw5Started)
            {
                _pw5Started = true;
                bool ok = _plugin.TryStartControlledTrV4Scenario(a, b, "B", "tr_b_apps_house_staging", "tr_b_tapete_window_market_awp", out _pw5PlanId, out _, out string err);
                if (!ok)
                {
                    RecordPw5(step.Id, false, $"StartTrV4Failed:{err}", "BLOCKED", now, null);
                    CompleteScenario(false, $"StartTrV4Failed:{err}", now);
                    return;
                }
                _pw5Stage = 1;
                return;
            }
            var coord = _plugin.GetControlledTrV4Coordinator()!;
            var nav = NavMeshGraph.Default;
            int tick = Server.TickCount;
            var pa = a.PlayerPawn.Value!.AbsOrigin!;
            var pb = b.PlayerPawn.Value!.AbsOrigin!;
            int areaA = nav?.ProjectPoint(pa.X, pa.Y, pa.Z, PositioningV3SegmentCertifier.WaypointSnapUnits).AreaId ?? -1;
            int areaB = nav?.ProjectPoint(pb.X, pb.Y, pb.Z, PositioningV3SegmentCertifier.WaypointSnapUnits).AreaId ?? -1;

            if (step.Id == "PW5_TR_LOCAL_PREEMPT_AND_RESUME")
            {
                var baseCtx = new V4TacticalContinuityContext(5, 0, 0, false, false, false, false, false, 99f, 0, false, false, 9999f, true, false, true, true, true, false, false, false, 80f, 10.0, 2, 2, true, "B_EXECUTE", PositioningV4ExecutionPhase.OPENING_TRANSIT, PositioningV4ExecutionPhase.OPENING_TRANSIT, 0.25);
                if (_pw5Stage == 1)
                {
                    // Ticket 1: contato isolado para SlotA
                    var c1 = coord.EvaluateBotTick(_actorSlot, tick, pa.X, pa.Y, pa.Z, 0, "weapon_ak47", true, true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: baseCtx with { SelfEnemyVisible = true });
                    var c2 = coord.EvaluateBotTick(_actorSlot, tick + 1, pa.X, pa.Y, pa.Z, 0, "weapon_ak47", true, true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: baseCtx with { SelfEnemyVisible = true });
                    bool preemptOk = c1.SuspendedSelfOnly && c1.JustSuspendedThisTick && !c2.JustSuspendedThisTick && coord.IsActive && coord.NativeSuppressionLease.ActiveLeaseCount == 1 && coord.WeaponAuthority.ActiveLeaseCount == 1;
                    // Tick 2: apos histerese >= 48 ticks, SlotA retoma
                    var cResume = coord.EvaluateBotTick(_actorSlot, tick + 60, pa.X, pa.Y, pa.Z, 0, "weapon_ak47", true, true, false, false, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: baseCtx);
                    bool resumeOk = cResume.V4Controlling && cResume.ResumedFromPreemption && coord.NativeSuppressionLease.ActiveLeaseCount == 2 && coord.WeaponAuthority.ActiveLeaseCount == 2;
                    coord.CancelAndRestoreUtilityAi("PW5_DONE", tick + 61);
                    bool zeroLeases = coord.NativeSuppressionLease.ActiveLeaseCount == 0 && coord.WeaponAuthority.ActiveLeaseCount == 0;
                    bool pass = preemptOk && resumeOk && zeroLeases;
                    string det = $"preemptOk={preemptOk} resumeOk={resumeOk} zeroLeases={zeroLeases} plan={_pw5PlanId}";
                    RecordPw5(step.Id, pass, det, pass ? "LOCAL_PREEMPT_AND_RESUME_VERIFIED" : "CONTINUITY_FAILED", now, new { preemptOk, resumeOk, zeroLeases, areaA, areaB });
                    CompleteScenario(pass, det, now);
                    return;
                }
            }
            else
            {
                var multiCtx = new V4TacticalContinuityContext(4, 2, 2, true, false, true, false, false, 99f, 0, false, false, 500f, true, false, true, true, true, false, false, false, 55f, 10.0, 2, 2, true, "B_EXECUTE", PositioningV4ExecutionPhase.STAGING_APPROACH, PositioningV4ExecutionPhase.STAGING_APPROACH, 0.45);
                var cmd = coord.EvaluateBotTick(_actorSlot, tick, pa.X, pa.Y, pa.Z, 0, "weapon_ak47", true, true, true, true, false, false, true, true, false, 150, 0, nav: nav, currentNavAreaId: areaA, activeWeaponHandle: 1, nextPrimaryAttackTick: tick - 10, continuityContext: multiCtx);
                bool pass = !cmd.V4Controlling && cmd.ContinuityDecision == V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN && !coord.IsActive && coord.NativeSuppressionLease.ActiveLeaseCount == 0 && coord.WeaponAuthority.ActiveLeaseCount == 0;
                string det = $"decision={cmd.ContinuityDecision} reason={cmd.Reason} activeAfter={coord.IsActive} suppLeases={coord.NativeSuppressionLease.ActiveLeaseCount} wpLeases={coord.WeaponAuthority.ActiveLeaseCount}";
                RecordPw5(step.Id, pass, det, pass ? "MULTI_ENEMY_REPLAN_VERIFIED" : "MULTI_ENEMY_FAILED", now, new { cmd.ContinuityDecision, cmd.Reason, activeAfter = coord.IsActive });
                CompleteScenario(pass, det, now);
                return;
            }
        }

        // Cenarios fisicos de navegacao (PW5_NAV_783_789, PW5_NAV_757_981, PW5_NAV_960_962_SANDWICH)
        if (!_pw5Started)
        {
            _pw5Started = true;
            var (site, spotA, spotB) = step.Id switch
            {
                "PW5_NAV_783_789" => ("B", "tr_b_apps_house_staging", "tr_b_tapete_window_market_awp"),
                "PW5_NAV_757_981" => ("A", "a_tetris_corner_ramp_palace", "tr_a_ramp_staging_wait"),
                _ => ("A", "a_tetris_corner_ramp_palace", "tr_a_ramp_staging_wait"),
            };
            _pw5UnrecoveredBefore = _plugin.GetControlledTrV4BotState(_actorSlot).UnrecoveredStuck;
            bool ok = _plugin.TryStartControlledTrV4Scenario(a, b, site, spotA, spotB, out _pw5PlanId, out _, out string err);
            if (!ok)
            {
                RecordPw5(step.Id, false, $"StartTrV4Failed:{err}", "BLOCKED", now, null);
                CompleteScenario(false, $"StartTrV4Failed:{err}", now);
                return;
            }
            var st0 = _plugin.GetControlledTrV4BotState(_actorSlot);
            _pw5InitialNavIdx = st0.NavAreaIdx;
            _pw5MaxNavIdx = st0.NavAreaIdx;
            var p0 = a.PlayerPawn.Value?.AbsOrigin;
            _pw5StartX = p0?.X ?? 0f;
            _pw5StartY = p0?.Y ?? 0f;
            _pw5StartZ = p0?.Z ?? 0f;
            _pw5MaxZ = _pw5StartZ;
            return;
        }

        _plugin.TickControlledTrV4ForScenario();
        var st = _plugin.GetControlledTrV4BotState(_actorSlot);
        if (st.NavAreaIdx > _pw5MaxNavIdx) _pw5MaxNavIdx = st.NavAreaIdx;
        if (st.ActiveRecoveryUntilTick >= Server.TickCount) _pw5SawRecovery = true;
        var pos = a.PlayerPawn.Value?.AbsOrigin;
        if (pos != null && pos.Z > _pw5MaxZ) _pw5MaxZ = pos.Z;

        bool exhausted = st.UnrecoveredStuck > _pw5UnrecoveredBefore
            || st.LastReason.Contains("EXHAUSTED", StringComparison.OrdinalIgnoreCase);

        bool crossed = step.Id switch
        {
            "PW5_NAV_783_789" => st.CurrentNavArea == 783 || st.CurrentNavArea == 789 || (pos != null && pos.Y >= 262.0f),
            "PW5_NAV_757_981" => st.CurrentNavArea == 757 || st.CurrentNavArea == 981 || (pos != null && pos.Y <= -380.0f),
            "PW5_NAV_960_962_SANDWICH" => st.CurrentNavArea == 962 || st.CurrentNavArea == 1068 || st.CurrentNavArea == 2534 || (pos != null && MathF.Sqrt((pos.X - _pw5StartX) * (pos.X - _pw5StartX) + (pos.Y - _pw5StartY) * (pos.Y - _pw5StartY)) >= 32.0f),
            _ => false,
        };
        if (crossed) _pw5Crossed = true;

        bool noSkyLoop = (_pw5MaxZ - _pw5StartZ) <= 45.0f;

        if (_pw5Crossed || exhausted || elapsed >= 12.0f)
        {
            if (_pw5BlockerSlot >= 0)
            {
                var blkDone = Utilities.GetPlayerFromSlot(_pw5BlockerSlot)?.PlayerPawn.Value?.Bot;
                if (blkDone != null) blkDone.IsStopping = false;
            }
            bool pass = !exhausted && _pw5Crossed && noSkyLoop;
            string cls = pass ? "CROSSING_OR_DISENGAGE_CONFIRMED" : (exhausted ? "V4_RECOVERY_BUDGET_EXHAUSTED" : "TIMEOUT_NOT_CROSSED");
            float moved = pos != null ? MathF.Sqrt((pos.X - _pw5StartX) * (pos.X - _pw5StartX) + (pos.Y - _pw5StartY) * (pos.Y - _pw5StartY)) : 0f;
            string det = $"class={cls} plan={_pw5PlanId} crossed={_pw5Crossed} moved={moved:F1}u navIdx={_pw5InitialNavIdx}->{_pw5MaxNavIdx} curArea={st.CurrentNavArea} pos=({pos?.X:F1},{pos?.Y:F1},{pos?.Z:F1}) maxDz={_pw5MaxZ - _pw5StartZ:F1} sawRec={_pw5SawRecovery} unrecDelta={st.UnrecoveredStuck - _pw5UnrecoveredBefore} lastReason={st.LastReason}";
            RecordPw5(step.Id, pass, det, cls, now, new
            {
                classification = cls,
                plan_id = _pw5PlanId,
                start_pos = new[] { MathF.Round(_pw5StartX, 1), MathF.Round(_pw5StartY, 1), MathF.Round(_pw5StartZ, 1) },
                final_pos = pos != null ? new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) } : null,
                moved_2d = MathF.Round(moved, 1),
                initial_nav_idx = _pw5InitialNavIdx,
                max_nav_idx = _pw5MaxNavIdx,
                current_area = st.CurrentNavArea,
                saw_recovery = _pw5SawRecovery,
                exhausted,
                unrec_delta = st.UnrecoveredStuck - _pw5UnrecoveredBefore,
                last_reason = st.LastReason,
            });
            CompleteScenario(pass, det, now);
        }
    }

    private void RecordPw5(string id, bool pass, string detail, string classification, float now, object? extra)
    {
        _pw5Records.Add(new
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
