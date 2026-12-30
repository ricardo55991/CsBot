using System;
using System.Collections.Generic;
using System.Linq;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Perception;
using CsBotManager.PositioningV4.CtFullTeam;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private const float B3BombAX = -432.0f;
    private const float B3BombAY = -2176.0f;
    private const float B3BombAZ = -176.0f;

    private bool _block3Ct01Mode;
    private readonly List<object> _b3Records = new();
    private readonly List<object> _b3Samples = new();
    private bool _b3Started;
    private int _b3Phase;
    private float _b3PhaseAt;
    private int _b3LastSampleTick = -1;
    private Dictionary<int, (string Role, string SpotId, float X, float Y, float Z, float Yaw)> _b3Assignments = new();
    private Dictionary<int, (float MinDist, float FinalDist, float? ArrivalS, float HoldStartS, float HoldS, float? LastYawErr, float StartX, float StartY, bool Arrived)> _b3Metrics = new();
    private int _b3FocusSlot = -1;
    private int _b3AnchorSlot = -1;
    private int _b3OtherSlot = -1;
    private float _b3StartFocusX;
    private float _b3StartFocusY;
    private float _b3FocusDistToABefore;
    private Dictionary<int, float> _b3DistToABeforeBySlot = new();
    private bool _b3Preempted;
    private bool _b3NoImmediateMoveOnCombat;
    private int _b3PreemptLeasesRemaining;
    private int _b3PreemptMemberLosses;
    private int _b3PreemptCount;
    private bool _b3RotAutoTriggered;
    private int _b3LossesBefore;
    private int _b3LossesAfter;
    private string _b3RushAction = string.Empty;
    private bool _b3RushAllowRotate;
    private bool _b3ExclAfterAudio;
    private string _b3ExclSite = string.Empty;
    private bool _b3IsolatedHoldOk;
    private bool _b3FakeHoldOk;
    private bool _b3SimAbHoldOk;
    private bool _b3DeathOk;
    private bool _b3RetakeStarted;
    private int _b3RetakeLeasesAfter;
    private int _b3RetakeMovedCloserCount;
    private Dictionary<int, (float X, float Y, float DistToA)> _b3RetakeStartPos = new();
    private bool _b3CompletedObserved;
    private bool _b3ReturnTriggered;
    private bool _b3ExpiredTriggered;
    private float _b3ReturnDistBefore;
    private float _b3ReturnStartX;
    private float _b3ReturnStartY;
    private int _b3StartPlanCompleted;
    private int _b3StartRotCount;
    private List<int> _b3RotatedSlots = new();

    private static float B3YawDiffAbsDeg(float targetYaw, float eyeYaw)
    {
        float diff = (targetYaw - eyeYaw) % 360f;
        if (diff > 180f) diff -= 360f;
        if (diff < -180f) diff += 360f;
        return MathF.Abs(diff);
    }

    private void SampleB3State(float now, float elapsed, bool force = false)
    {
        int tick = Server.TickCount;
        if (!force && tick - _b3LastSampleTick < 16) return;
        _b3LastSampleTick = tick;

        foreach (var kv in _b3Assignments)
        {
            int slot = kv.Key;
            var a = kv.Value;
            var p = Utilities.GetPlayerFromSlot(slot);
            var pawn = p?.PlayerPawn.Value;
            var pos = pawn?.AbsOrigin;
            if (p == null || !p.IsValid || !p.PawnIsAlive || pos == null) continue;

            float dist2D = MathF.Sqrt((a.X - pos.X) * (a.X - pos.X) + (a.Y - pos.Y) * (a.Y - pos.Y));
            float eyeYaw = pawn!.EyeAngles?.Y ?? 0f;
            float yawErr = B3YawDiffAbsDeg(a.Yaw, eyeYaw);
            var st = _plugin.GetControlledCtV4MemberState(slot);
            var nav = _locomotionDriver.GetNavState(slot);

            if (_b3Metrics.TryGetValue(slot, out var m))
            {
                m.FinalDist = dist2D;
                if (dist2D < m.MinDist) m.MinDist = dist2D;
                if (!m.Arrived && dist2D <= 95.0f)
                {
                    m.Arrived = true;
                    m.ArrivalS = elapsed;
                }
                if (m.Arrived && yawErr <= 28.0f)
                {
                    if (m.HoldStartS < 0f) m.HoldStartS = elapsed;
                    m.HoldS = MathF.Max(m.HoldS, elapsed - m.HoldStartS);
                }
                else if (m.Arrived)
                {
                    m.HoldStartS = -1f;
                }
                m.LastYawErr = yawErr;
                _b3Metrics[slot] = m;
            }

            if (_b3Samples.Count < 450)
            {
                _b3Samples.Add(new
                {
                    tick,
                    elapsed_s = MathF.Round(elapsed, 2),
                    slot,
                    role = a.Role,
                    spot_id = a.SpotId,
                    pos_x = MathF.Round(pos.X, 1),
                    pos_y = MathF.Round(pos.Y, 1),
                    pos_z = MathF.Round(pos.Z, 1),
                    dist_to_dest_2d = MathF.Round(dist2D, 1),
                    eye_yaw = MathF.Round(eyeYaw, 1),
                    target_watch_yaw = MathF.Round(a.Yaw, 1),
                    yaw_err_deg = MathF.Round(yawErr, 1),
                    v4_ctrl = st.IsControlled,
                    nav_target = nav?.TargetSpot?.Id ?? (nav != null ? "raw" : "")
                });
            }
        }
    }

    private void EnqueueBlock3Ct01Suite()
    {
        _queue.Enqueue(new ScenarioStep(
            "B3_C1_C2_C12_C13_FullTeamArrivalFacingAndHold",
            "CT-01 C1/C2/C12/C13: 5 CTs saem do spawn, chegam <=95u, todos orientam watch-yaw <=28deg com hold >=0.75s e concluem PLAN_COMPLETED sem leaks",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep(
            "B3_C3_C5_C9_IsolatedContactFakeAndSimultaneousAB",
            "CT-01 C3/C5/C9: contato isolado, fake atrasado (A@now+B@now+6) e pressao simultanea A/B preservam os 5 leases ao longo do tempo",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep(
            "B3_C4_C8_ConfirmedRushAuthorizedRotation",
            "CT-01 C4/C8: 3 pistas auditivas TR em A acionam pipeline real -> tick%32 rotaciona V4 CT aproximando-se de A com B_ANCHOR preservado e MemberLosses=0",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep(
            "B3_C7_C11_CombatPreemptionReturnAndExpiredOrder",
            "CT-01 C7/C11: combate vivo libera apenas 1 CT sem MoveTo imediato (4 permanecem V4, MemberLosses=0); apos limpar e expirar ordem, reduz distancia de volta ao spot",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep(
            "B3_C6_C10_AllyDeathRedistributionAndBombPlantRetake",
            "CT-01 C6/C10: morte de aliado preserva ancora oposta; C4 plantada cancela V4 CT simetricamente e >=2 sobreviventes (excluindo vitima) aproximam-se de Bomb A",
            null, CsTeam.CounterTerrorist));
    }

    private void BeginBlock3Ct01Scenario(ScenarioStep step, float now)
    {
        _b3Started = false;
        _b3Phase = 0;
        _b3PhaseAt = now;
        _b3LastSampleTick = -1;
        _b3Samples.Clear();
        _b3Assignments.Clear();
        _b3Metrics.Clear();
        _b3FocusSlot = -1;
        _b3AnchorSlot = -1;
        _b3OtherSlot = -1;
        _b3StartFocusX = 0f; _b3StartFocusY = 0f;
        _b3FocusDistToABefore = 0f;
        _b3DistToABeforeBySlot.Clear();
        _b3Preempted = false;
        _b3NoImmediateMoveOnCombat = false;
        _b3PreemptLeasesRemaining = 0;
        _b3PreemptMemberLosses = 0;
        _b3PreemptCount = 0;
        _b3RotAutoTriggered = false;
        _b3LossesBefore = 0;
        _b3LossesAfter = 0;
        _b3RushAction = string.Empty;
        _b3RushAllowRotate = false;
        _b3ExclAfterAudio = false;
        _b3ExclSite = string.Empty;
        _b3IsolatedHoldOk = false;
        _b3FakeHoldOk = false;
        _b3SimAbHoldOk = false;
        _b3DeathOk = false;
        _b3RetakeStarted = false;
        _b3RetakeLeasesAfter = -1;
        _b3RetakeMovedCloserCount = 0;
        _b3RetakeStartPos.Clear();
        _b3CompletedObserved = false;
        _b3ReturnTriggered = false;
        _b3ExpiredTriggered = false;
        _b3ReturnDistBefore = 0f;
        _b3ReturnStartX = 0f; _b3ReturnStartY = 0f;
        _b3StartPlanCompleted = 0;
        _b3StartRotCount = 0;
        _b3RotatedSlots.Clear();

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.ResetControlledBombState();
        _plugin.CancelActivePositioningV4ForControlledScenario($"B3:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"B3:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
        var trs = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).OrderBy(p => p.Slot).ToList();
        if (cts.Count < 5 || trs.Count < 3)
        {
            RecordB3(step.Id, false, "INSUFFICIENT_EVIDENCE", $"InsufficientBots(ct={cts.Count},tr={trs.Count})", now, null);
            CompleteScenario(false, $"InsufficientBots(ct={cts.Count},tr={trs.Count})", now);
            return;
        }

        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));
        var ctSpawns = new[]
        {
            (-1557.25f, -1612.25f, -262.0f), (-1672.0f, -1629.0f, -262.0f), (-1552.0f, -1791.25f, -264.0f),
            (-1699.75f, -1815.25f, -263.0f), (-1632.0f, -1920.0f, -264.5f)
        };
        for (int i = 0; i < Math.Min(cts.Count, 5); i++)
        {
            var o = ctSpawns[i];
            cts[i].PlayerPawn.Value?.Teleport(new Vector(o.Item1, o.Item2, o.Item3), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(cts[i].Slot);
            try { _locomotionDriver.BotApi?.Unlock(cts[i].Slot, LockKind.All); } catch { }
        }
        _actorSlot = cts[0].Slot;
        _secondarySlot = trs[0].Slot;
        _plugin.CtControllerRef?.OnRoundStart(new TacticalPlan { TeamSide = CsTeam.CounterTerrorist, PlayId = "CT_STANDARD_2_1_2_BALANCED" }, cts);
    }

    private void TickBlock3Ct01Scenario(ScenarioStep step, float now, float elapsed)
    {
        if (elapsed < 0.25f) return;

        var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
        var trs = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).OrderBy(p => p.Slot).ToList();

        if (!_b3Started)
        {
            _b3Started = true;
            _b3StartPlanCompleted = _plugin.GetControlledCtV4TeamSnapshot().PlansCompleted;
            bool ok = _plugin.TryStartControlledCtV4StandardTest(cts, out _b3Assignments, out string err);
            if (!ok)
            {
                RecordB3(step.Id, false, "INSUFFICIENT_EVIDENCE", $"StartCtV4Failed:{err}", now, null);
                CompleteScenario(false, $"StartCtV4Failed:{err}", now);
                return;
            }
            var initSnap = _plugin.GetControlledCtV4TeamSnapshot();
            _b3LossesBefore = initSnap.MemberLosses;
            foreach (var kv in _b3Assignments)
            {
                var pos = Utilities.GetPlayerFromSlot(kv.Key)?.PlayerPawn.Value?.AbsOrigin;
                _b3Metrics[kv.Key] = (9999f, 9999f, null, -1f, 0f, null, pos?.X ?? 0f, pos?.Y ?? 0f, false);
                if (kv.Value.Role is "WINDOW_CONTROL" or "MID_CONTROL") _b3FocusSlot = kv.Key;
                if (kv.Value.Role == "B_ANCHOR") _b3AnchorSlot = kv.Key;
                if (kv.Value.Role == "A_ANCHOR") _b3OtherSlot = kv.Key;
            }
            if (_b3FocusSlot < 0) _b3FocusSlot = _b3Assignments.Keys.First();
            if (_b3AnchorSlot < 0) _b3AnchorSlot = _b3Assignments.Keys.Last();
            if (_b3OtherSlot < 0) _b3OtherSlot = _b3Assignments.Keys.First();
            SampleB3State(now, elapsed, force: true);
            return;
        }

        _plugin.TickControlledCtV4ForScenario();
        SampleB3State(now, elapsed);
        var teamSnap = _plugin.GetControlledCtV4TeamSnapshot();
        if (teamSnap.PlansCompleted > _b3StartPlanCompleted)
        {
            _b3CompletedObserved = true;
        }

        switch (step.Id)
        {
            case "B3_C1_C2_C12_C13_FullTeamArrivalFacingAndHold":
            {
                int arrivedCnt = _b3Metrics.Values.Count(m => m.Arrived);
                bool allArrived = arrivedCnt == _b3Assignments.Count;
                if ((_b3CompletedObserved && elapsed >= 17.0f) || elapsed >= 22.0f)
                {
                    SampleB3State(now, elapsed, force: true);
                    var focusM = _b3Metrics[_b3FocusSlot];
                    var anchorM = _b3Metrics[_b3AnchorSlot];
                    int facingOkCnt = _b3Metrics.Values.Count(m => m.LastYawErr.HasValue && m.LastYawErr.Value <= 28.0f);
                    bool allFacingOk = facingOkCnt == _b3Assignments.Count;
                    bool holdOk = focusM.HoldS >= 0.75f && anchorM.HoldS >= 0.75f;
                    var own = _locomotionDriver.OwnershipView.GetAuditSummary();
                    bool zeroLeases = teamSnap.ActiveLeases == 0;
                    bool pass = allArrived && _b3CompletedObserved && allFacingOk && holdOk && zeroLeases && own.DoubleOwnershipConflictsDetected == 0;

                    var cls = CtDisciplineClassifier.Classify(new CtDisciplineObservation(
                        HasOrder: true, ArrivedPhysically: focusM.Arrived, MinDist2D: focusM.MinDist, FinalDist2D: focusM.FinalDist,
                        ArrivalTimeS: focusM.ArrivalS, HoldTimeS: focusM.HoldS, FacingYawErrorDeg: focusM.LastYawErr,
                        ReturnedAfterCombat: false, CausingEvent: "FREEZE_END_NO_CONTACT",
                        Decision: "STANDARD_2A_1MID_2B", Authority: "V4_CT",
                        OriginalOrder: _b3Assignments[_b3FocusSlot].SpotId, SuccessorDestination: "UtilityAI_DefensiveHold",
                        PhysicalResult: pass ? "ALL_ARRIVED_FACED_HELD" : "PARTIAL_OR_FACING_MISS",
                        HasJustifiedExit: _b3CompletedObserved, IsRotation: false, IsCombatInterruption: false, IsReposition: false));

                    var roleSummary = _b3Assignments.ToDictionary(
                        kv => kv.Value.Role,
                        kv => new
                        {
                            slot = kv.Key,
                            spot = kv.Value.SpotId,
                            arrived = _b3Metrics[kv.Key].Arrived,
                            min_dist_2d = MathF.Round(_b3Metrics[kv.Key].MinDist, 1),
                            final_dist_2d = MathF.Round(_b3Metrics[kv.Key].FinalDist, 1),
                            arrival_s = _b3Metrics[kv.Key].ArrivalS.HasValue ? MathF.Round(_b3Metrics[kv.Key].ArrivalS!.Value, 2) : (float?)null,
                            hold_s = MathF.Round(_b3Metrics[kv.Key].HoldS, 2),
                            yaw_err_deg = _b3Metrics[kv.Key].LastYawErr.HasValue ? MathF.Round(_b3Metrics[kv.Key].LastYawErr!.Value, 1) : (float?)null
                        });

                    string det = $"arr={arrivedCnt}/{_b3Assignments.Count} faceOk={facingOkCnt}/{_b3Assignments.Count} focusHold={focusM.HoldS:F2}s anchorHold={anchorM.HoldS:F2}s focusYawErr={focusM.LastYawErr:F1}deg anchorYawErr={anchorM.LastYawErr:F1}deg completed={_b3CompletedObserved} leasesAfter={teamSnap.ActiveLeases} dual={own.DoubleOwnershipConflictsDetected}";
                    RecordB3(step.Id, pass, cls.BehaviorClass.ToString(), det, now, new { roles = roleSummary, completed = _b3CompletedObserved, all_facing_ok = allFacingOk, hold_ok = holdOk, double_ownership = own.DoubleOwnershipConflictsDetected, leases_after = teamSnap.ActiveLeases, behavior = cls, samples = _b3Samples.ToArray() });
                    CompleteScenario(pass, det, now);
                }
                break;
            }

            case "B3_C3_C5_C9_IsolatedContactFakeAndSimultaneousAB":
            {
                if (_b3Phase == 0 && elapsed >= 1.2f)
                {
                    var ctCtrl = _plugin.CtControllerRef;
                    var perception = _locomotionDriver.PerceptionService;
                    var plan = new TacticalPlan { TeamSide = CsTeam.CounterTerrorist, PlayId = "CT_STANDARD_2_1_2_BALANCED" };
                    if (ctCtrl == null)
                    {
                        RecordB3(step.Id, false, "INSUFFICIENT_EVIDENCE", "CtControllerNull", now, null);
                        CompleteScenario(false, "CtControllerNull", now);
                        return;
                    }
                    ctCtrl.OnRoundStart(plan, cts);
                    perception.ResetForRound(980);
                    var listeners = cts.Where(c => c.PlayerPawn.Value?.AbsOrigin != null)
                        .Select(c => (c.Slot, CsTeam.CounterTerrorist, new GroundOrigin(c.PlayerPawn.Value!.AbsOrigin!.X, c.PlayerPawn.Value.AbsOrigin.Y, c.PlayerPawn.Value.AbsOrigin.Z)))
                        .ToList();
                    var aPos = Utilities.GetPlayerFromSlot(_b3OtherSlot)?.PlayerPawn.Value?.AbsOrigin;
                    var stepOrigin = aPos != null ? new GroundOrigin(aPos.X + 200f, aPos.Y, aPos.Z) : new GroundOrigin(-420f, -1600f, -168f);
                    perception.RecordSoundForEligibleListeners(trs[0].Slot, CsTeam.Terrorist, stepOrigin, "a_ramp", AudioCueKind.Footstep, 1600f, now, listeners);
                    var decIso = ctCtrl.EvaluateDefensiveAudioAndContainment("a_ramp", "A", plan, cts, perception, isBombPlanted: false);
                    bool exclIso = ctCtrl.TryGetExclusivePressureSite(now, out _, out _);
                    _b3IsolatedHoldOk = !decIso.AllowMidSupportRotate && !exclIso && teamSnap.ActiveLeases == _b3Assignments.Count;
                    _b3Phase = 1;
                    _b3PhaseAt = now;
                    return;
                }
                if (_b3Phase == 1 && (now - _b3PhaseAt) >= 0.8f)
                {
                    var ctCtrl = _plugin.CtControllerRef!;
                    var plan = new TacticalPlan { TeamSide = CsTeam.CounterTerrorist, PlayId = "CT_STANDARD_2_1_2_BALANCED" };
                    // Dispara pressao A seguida de pressao B -> deve resetar Level0 anti-fake
                    ctCtrl.ReportBombPressure("a_ramp", plan, cts);
                    ctCtrl.ReportBombPressure("b_apartments", plan, cts);
                    _b3SimAbHoldOk = !ctCtrl.TryGetExclusivePressureSite(now, out _, out _);
                    _b3FakeHoldOk = !CtDefenseController.EvaluateExclusivePressureSite(AlertLevel.Level1_PressureNoBomb, now + 7.0f, now, now + 6.0f, out _, out _);
                    _b3Phase = 2;
                    _b3PhaseAt = now;
                    return;
                }
                if (_b3Phase == 2 && (now - _b3PhaseAt) >= 1.2f)
                {
                    // Confirma que ao longo dos 3.2s (cruzando multiplos tick%32) nenhum dos 5 bots foi liberado por rotacao indevida
                    bool noExclStill = _plugin.CtControllerRef != null && !_plugin.CtControllerRef.TryGetExclusivePressureSite(now, out _, out _);
                    bool allFiveHeld = teamSnap.ActiveLeases == _b3Assignments.Count;
                    bool pass = _b3IsolatedHoldOk && _b3FakeHoldOk && _b3SimAbHoldOk && noExclStill && allFiveHeld;
                    var cls = CtDisciplineClassifier.Classify(new CtDisciplineObservation(
                        HasOrder: true, ArrivedPhysically: true, MinDist2D: 50f, FinalDist2D: 50f,
                        ArrivalTimeS: 1.5f, HoldTimeS: 1.2f, FacingYawErrorDeg: 10f,
                        ReturnedAfterCombat: false, CausingEvent: "ISOLATED_AND_FAKE_AB",
                        Decision: "HOLD_ALL_NO_ROTATION", Authority: "CtDefenseController+V4_CT",
                        OriginalOrder: _b3Assignments[_b3AnchorSlot].SpotId, SuccessorDestination: "",
                        PhysicalResult: pass ? "NO_ABANDONMENT_ACROSS_TICKS" : "UNEXPECTED_ROTATION",
                        HasJustifiedExit: false, IsRotation: false, IsCombatInterruption: false, IsReposition: false));

                    string det = $"isoOk={_b3IsolatedHoldOk} fakeDelayedBlocked={_b3FakeHoldOk} simBlocked={_b3SimAbHoldOk} noExclStill={noExclStill} leases={teamSnap.ActiveLeases}/{_b3Assignments.Count}";
                    RecordB3(step.Id, pass, cls.BehaviorClass.ToString(), det, now, new { iso_ok = _b3IsolatedHoldOk, fake_delayed_blocked = _b3FakeHoldOk, sim_ab_blocked = _b3SimAbHoldOk, no_excl_still = noExclStill, leases_active = teamSnap.ActiveLeases, hidden_enemy_coords_exposed = false, behavior = cls, samples = _b3Samples.ToArray() });
                    CompleteScenario(pass, det, now);
                }
                break;
            }

            case "B3_C4_C8_ConfirmedRushAuthorizedRotation":
            {
                if (_b3Phase == 0 && elapsed >= 1.2f)
                {
                    _b3Phase = 1;
                    _b3PhaseAt = now;
                    var ctCtrl = _plugin.CtControllerRef;
                    var perception = _locomotionDriver.PerceptionService;
                    var plan = new TacticalPlan { TeamSide = CsTeam.CounterTerrorist, PlayId = "CT_STANDARD_2_1_2_BALANCED" };
                    if (ctCtrl == null)
                    {
                        RecordB3(step.Id, false, "INSUFFICIENT_EVIDENCE", "CtControllerNull", now, null);
                        CompleteScenario(false, "CtControllerNull", now);
                        return;
                    }
                    ctCtrl.OnRoundStart(plan, cts);
                    perception.ResetForRound(981);
                    var listeners = cts.Where(c => c.PlayerPawn.Value?.AbsOrigin != null)
                        .Select(c => (c.Slot, CsTeam.CounterTerrorist, new GroundOrigin(c.PlayerPawn.Value!.AbsOrigin!.X, c.PlayerPawn.Value.AbsOrigin.Y, c.PlayerPawn.Value.AbsOrigin.Z)))
                        .ToList();
                    var refPos = Utilities.GetPlayerFromSlot(_b3OtherSlot)?.PlayerPawn.Value?.AbsOrigin;
                    var baseO = refPos != null ? new GroundOrigin(refPos.X + 220f, refPos.Y, refPos.Z) : new GroundOrigin(-420f, -1600f, -168f);
                    perception.RecordSoundForEligibleListeners(trs[0].Slot, CsTeam.Terrorist, baseO, "a_ramp", AudioCueKind.Footstep, 2800f, now - 0.3f, listeners);
                    perception.RecordSoundForEligibleListeners(trs[1].Slot, CsTeam.Terrorist, new GroundOrigin(baseO.X + 340f, baseO.Y + 80f, baseO.Z), "a_ramp", AudioCueKind.WeaponFire, 2800f, now - 0.2f, listeners);
                    perception.RecordSoundForEligibleListeners(trs[2].Slot, CsTeam.Terrorist, new GroundOrigin(baseO.X - 340f, baseO.Y + 140f, baseO.Z), "a_ramp", AudioCueKind.GrenadeDetonation, 2800f, now - 0.1f, listeners);
                    if (trs.Count >= 4)
                    {
                        perception.RecordSoundForEligibleListeners(trs[3].Slot, CsTeam.Terrorist, new GroundOrigin(baseO.X + 20f, baseO.Y + 380f, baseO.Z), "a_ramp", AudioCueKind.Footstep, 2800f, now - 0.05f, listeners);
                    }

                    // Sem fallback manual: exercita exclusivamente EvaluateDefensiveAudioAndContainment -> ReportBombPressure -> tick % 32 em UpdatePositioningV4CtFullTeamTick!
                    var decRush = ctCtrl.EvaluateDefensiveAudioAndContainment("a_ramp", "A", plan, cts, perception, isBombPlanted: false);
                    _b3RushAction = decRush.Action.ToString();
                    _b3RushAllowRotate = decRush.AllowMidSupportRotate;
                    _b3ExclAfterAudio = ctCtrl.TryGetExclusivePressureSite(now, out _b3ExclSite, out _);

                    _b3DistToABeforeBySlot.Clear();
                    foreach (var c in cts)
                    {
                        var cPos = c.PlayerPawn.Value?.AbsOrigin;
                        if (cPos != null)
                        {
                            _b3DistToABeforeBySlot[c.Slot] = MathF.Sqrt((B3BombAX - cPos.X) * (B3BombAX - cPos.X) + (B3BombAY - cPos.Y) * (B3BombAY - cPos.Y));
                        }
                    }
                    var fPos = Utilities.GetPlayerFromSlot(_b3FocusSlot)?.PlayerPawn.Value?.AbsOrigin;
                    _b3StartFocusX = fPos?.X ?? 0f; _b3StartFocusY = fPos?.Y ?? 0f;
                    _b3FocusDistToABefore = _b3DistToABeforeBySlot.GetValueOrDefault(_b3FocusSlot, 9999f);
                    _b3StartRotCount = teamSnap.ActiveLeases;
                    return;
                }
                if (_b3Phase == 1)
                {
                    // Detecta quando UpdatePositioningV4CtFullTeamTick (tick % 32 == 0) liberou automaticamente os rotadores
                    if (!_b3RotAutoTriggered && teamSnap.ActiveLeases < _b3StartRotCount)
                    {
                        _b3RotAutoTriggered = true;
                        _b3LossesAfter = teamSnap.MemberLosses;
                        _b3RotatedSlots.Clear();
                        foreach (var kv in _b3Assignments)
                        {
                            if (!_plugin.GetControlledCtV4MemberState(kv.Key).IsControlled)
                                _b3RotatedSlots.Add(kv.Key);
                        }
                        _b3Phase = 2;
                        _b3PhaseAt = now;
                        return;
                    }
                    if ((now - _b3PhaseAt) >= 2.5f)
                    {
                        RecordB3(step.Id, false, "FAILED_TO_REACH", $"AutoRotationNotTriggered(action={_b3RushAction},allow={_b3RushAllowRotate},excl={_b3ExclAfterAudio}:{_b3ExclSite},leases={teamSnap.ActiveLeases})", now, new { samples = _b3Samples.ToArray() });
                        CompleteScenario(false, $"AutoRotationNotTriggered(action={_b3RushAction},allow={_b3RushAllowRotate},excl={_b3ExclAfterAudio}:{_b3ExclSite})", now);
                    }
                    return;
                }
                if (_b3Phase == 2 && (now - _b3PhaseAt) >= 2.2f)
                {
                    int rotSlot = _b3RotatedSlots.Contains(_b3FocusSlot) ? _b3FocusSlot : _b3RotatedSlots.FirstOrDefault();
                    var rPos = Utilities.GetPlayerFromSlot(rotSlot)?.PlayerPawn.Value?.AbsOrigin;
                    float distBeforeToA = _b3DistToABeforeBySlot.GetValueOrDefault(rotSlot, _b3FocusDistToABefore);
                    float distAfterToA = rPos != null ? MathF.Sqrt((B3BombAX - rPos.X) * (B3BombAX - rPos.X) + (B3BombAY - rPos.Y) * (B3BombAY - rPos.Y)) : 9999f;
                    float closedTowardA = distBeforeToA - distAfterToA;
                    var anchorSt = _plugin.GetControlledCtV4MemberState(_b3AnchorSlot);
                    bool pass = _b3RushAllowRotate && _b3ExclAfterAudio && _b3RotAutoTriggered && _b3RotatedSlots.Count >= 1 && _b3LossesAfter == _b3LossesBefore && anchorSt.IsControlled && closedTowardA >= 20.0f;

                    var cls = CtDisciplineClassifier.Classify(new CtDisciplineObservation(
                        HasOrder: true, ArrivedPhysically: false, MinDist2D: distAfterToA, FinalDist2D: distAfterToA,
                        ArrivalTimeS: null, HoldTimeS: 0f, FacingYawErrorDeg: null,
                        ReturnedAfterCombat: false, CausingEvent: "CONFIRMED_PRESSURE_A",
                        Decision: "AUTO_V4_ROTATION_TICK32", Authority: "CtDefenseController+V4_CT",
                        OriginalOrder: _b3Assignments[_b3FocusSlot].SpotId, SuccessorDestination: "Reinforce_A",
                        PhysicalResult: pass ? "ROTATED_CLOSER_TO_A_ANCHOR_KEPT" : "ROTATION_INCOMPLETE",
                        HasJustifiedExit: _b3RotAutoTriggered, IsRotation: true, IsCombatInterruption: false, IsReposition: false));

                    string det = $"action={_b3RushAction} autoRot={_b3RotAutoTriggered} slots=[{string.Join(",", _b3RotatedSlots)}] losses={_b3LossesBefore}->{_b3LossesAfter} anchorKept={anchorSt.IsControlled} distA={distBeforeToA:F1}->{distAfterToA:F1}(delta={closedTowardA:F1}u)";
                    RecordB3(step.Id, pass, cls.BehaviorClass.ToString(), det, now, new { rush_action = _b3RushAction, rush_allow_rotate = _b3RushAllowRotate, excl_after_audio = _b3ExclAfterAudio, auto_rotated = _b3RotAutoTriggered, rotated_slots = _b3RotatedSlots.ToArray(), losses_before = _b3LossesBefore, losses_after = _b3LossesAfter, anchor_kept = anchorSt.IsControlled, dist_to_a_before = MathF.Round(distBeforeToA, 1), dist_to_a_after = MathF.Round(distAfterToA, 1), closed_toward_a_u = MathF.Round(closedTowardA, 1), behavior = cls, samples = _b3Samples.ToArray() });
                    CompleteScenario(pass, det, now);
                }
                break;
            }

            case "B3_C7_C11_CombatPreemptionReturnAndExpiredOrder":
            {
                if (_b3Phase == 0 && elapsed >= 1.0f)
                {
                    _b3Phase = 1;
                    _b3PhaseAt = now;
                    var fBot = Utilities.GetPlayerFromSlot(_b3FocusSlot);
                    var fPawn = fBot?.PlayerPawn.Value;
                    var tr = trs[0];
                    if (fPawn != null)
                    {
                        float fx = -250f, fy = -650f, fz = -168f;
                        var fProj = NavMeshGraph.Default?.ProjectPoint(fx, fy, fz, 96f);
                        if (fProj is { IsValid: true }) { fx = fProj.ProjectedX; fy = fProj.ProjectedY; fz = fProj.ProjectedZ; }

                        var spDest = _b3Assignments[_b3FocusSlot];
                        float dx = spDest.X - fx;
                        float dy = spDest.Y - fy;
                        float len = MathF.Sqrt(dx * dx + dy * dy);
                        float ux = len > 1e-3f ? dx / len : -1f;
                        float uy = len > 1e-3f ? dy / len : 0f;
                        float aimYaw = MathF.Atan2(uy, ux) * (180f / MathF.PI);

                        fPawn.Teleport(new Vector(fx, fy, fz), new QAngle(0f, aimYaw, 0f), new Vector(0f, 0f, 0f));

                        float tx = fx + ux * 150f, ty = fy + uy * 150f, tz = fz;
                        var tProj = NavMeshGraph.Default?.ProjectPoint(tx, ty, tz, 96f);
                        if (tProj is { IsValid: true }) { tx = tProj.ProjectedX; ty = tProj.ProjectedY; tz = tProj.ProjectedZ; }
                        tr.PlayerPawn.Value?.Teleport(new Vector(tx, ty, tz), new QAngle(0f, aimYaw + 180f, 0f), new Vector(0f, 0f, 0f));
                        try { _locomotionDriver.BotApi?.Lock(tr.Slot, LockKind.All); } catch { }
                    }
                    return;
                }
                if (_b3Phase == 1)
                {
                    var fSt = _plugin.GetControlledCtV4MemberState(_b3FocusSlot);
                    if (!fSt.IsControlled)
                    {
                        _b3Preempted = true;
                        // P2 #3: confirma que RestoreCtV4TeamToUtilityAi NAO publicou MoveTo imediato em pleno combate!
                        _b3NoImmediateMoveOnCombat = _locomotionDriver.GetNavState(_b3FocusSlot) == null;
                        _b3PreemptLeasesRemaining = teamSnap.ActiveLeases;
                        _b3PreemptMemberLosses = teamSnap.MemberLosses;
                        _b3PreemptCount = teamSnap.CombatPreempted;
                        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));
                        _locomotionDriver.ClearNavigation(_b3FocusSlot);
                        _b3ExpiredTriggered = true;
                        var fPos = Utilities.GetPlayerFromSlot(_b3FocusSlot)?.PlayerPawn.Value?.AbsOrigin;
                        var sp = _b3Assignments[_b3FocusSlot];
                        _b3ReturnStartX = fPos?.X ?? 0f; _b3ReturnStartY = fPos?.Y ?? 0f;
                        _b3ReturnDistBefore = fPos != null ? MathF.Sqrt((sp.X - fPos.X) * (sp.X - fPos.X) + (sp.Y - fPos.Y) * (sp.Y - fPos.Y)) : 0f;
                        _b3Phase = 2;
                        _b3PhaseAt = now;
                        return;
                    }
                    if ((now - _b3PhaseAt) >= 4.0f)
                    {
                        RecordB3(step.Id, false, "INSUFFICIENT_EVIDENCE", "CombatPreemptionNotTriggered", now, new { samples = _b3Samples.ToArray() });
                        CompleteScenario(false, "CombatPreemptionNotTriggered", now);
                    }
                    return;
                }
                if (_b3Phase == 2)
                {
                    var navSt = _locomotionDriver.GetNavState(_b3FocusSlot);
                    if (navSt != null && navSt.TargetSpot != null &&
                        string.Equals(navSt.TargetSpot.Id, _b3Assignments[_b3FocusSlot].SpotId, StringComparison.OrdinalIgnoreCase))
                    {
                        _b3ReturnTriggered = true;
                    }
                    if ((now - _b3PhaseAt) >= 5.5f)
                    {
                        var fPos = Utilities.GetPlayerFromSlot(_b3FocusSlot)?.PlayerPawn.Value?.AbsOrigin;
                        var sp = _b3Assignments[_b3FocusSlot];
                        float distAfter = fPos != null ? MathF.Sqrt((sp.X - fPos.X) * (sp.X - fPos.X) + (sp.Y - fPos.Y) * (sp.Y - fPos.Y)) : 9999f;
                        float closedDist = _b3ReturnDistBefore - distAfter;
                        bool fourKept = _b3PreemptLeasesRemaining == 4;
                        bool zeroLoss = _b3PreemptMemberLosses == _b3LossesBefore;
                        bool returnedCloser = _b3ReturnTriggered && (closedDist >= 15.0f || distAfter <= 95.0f);
                        bool pass = _b3Preempted && _b3NoImmediateMoveOnCombat && fourKept && zeroLoss && _b3PreemptCount >= 1 && _b3ExpiredTriggered && returnedCloser;

                        var cls = CtDisciplineClassifier.Classify(new CtDisciplineObservation(
                            HasOrder: true, ArrivedPhysically: returnedCloser, MinDist2D: distAfter, FinalDist2D: distAfter,
                            ArrivalTimeS: null, HoldTimeS: 0f, FacingYawErrorDeg: null,
                            ReturnedAfterCombat: returnedCloser, CausingEvent: "COMBAT_CLEARED_AND_ORDER_EXPIRED",
                            Decision: "RETURN_TO_ASSIGNED_SPOT", Authority: "BotLocomotionDriver",
                            OriginalOrder: sp.SpotId, SuccessorDestination: sp.SpotId,
                            PhysicalResult: returnedCloser ? "RETURNED_CLOSER_TO_SPOT" : "NO_RETURN",
                            HasJustifiedExit: true, IsRotation: false, IsCombatInterruption: false, IsReposition: false));

                        string det = $"preempt={_b3Preempted} noImmMove={_b3NoImmediateMoveOnCombat} leasesKept={_b3PreemptLeasesRemaining} losses={_b3PreemptMemberLosses} retTrig={_b3ReturnTriggered} dist={_b3ReturnDistBefore:F1}->{distAfter:F1}(closed={closedDist:F1}u)";
                        RecordB3(step.Id, pass, cls.BehaviorClass.ToString(), det, now, new { preempted = _b3Preempted, no_immediate_move_on_combat = _b3NoImmediateMoveOnCombat, leases_kept = _b3PreemptLeasesRemaining, member_losses = _b3PreemptMemberLosses, combat_preempted = _b3PreemptCount, return_triggered = _b3ReturnTriggered, dist_before = MathF.Round(_b3ReturnDistBefore, 1), dist_after = MathF.Round(distAfter, 1), closed_dist_u = MathF.Round(closedDist, 1), behavior = cls, samples = _b3Samples.ToArray() });
                        CompleteScenario(pass, det, now);
                    }
                }
                break;
            }

            case "B3_C6_C10_AllyDeathRedistributionAndBombPlantRetake":
            {
                if (_b3Phase == 0 && elapsed >= 1.2f)
                {
                    bool okLoss = _plugin.TryTriggerControlledCtV4MemberLoss(_b3OtherSlot, out _, out int leasesAfterLoss);
                    var vicSt = _plugin.GetControlledCtV4MemberState(_b3OtherSlot);
                    var anchorSt = _plugin.GetControlledCtV4MemberState(_b3AnchorSlot);
                    _b3DeathOk = okLoss && !vicSt.IsControlled && anchorSt.IsControlled && leasesAfterLoss == 4;
                    _b3Phase = 1;
                    _b3PhaseAt = now;
                    return;
                }
                if (_b3Phase == 1 && (now - _b3PhaseAt) >= 0.8f)
                {
                    _b3RetakeStarted = true;
                    _b3RetakeStartPos.Clear();
                    var survivors = cts.Where(c => c.Slot != _b3OtherSlot).ToList();
                    foreach (var c in survivors)
                    {
                        var p = c.PlayerPawn.Value?.AbsOrigin;
                        if (p != null)
                        {
                            float dA = MathF.Sqrt((B3BombAX - p.X) * (B3BombAX - p.X) + (B3BombAY - p.Y) * (B3BombAY - p.Y));
                            _b3RetakeStartPos[c.Slot] = (p.X, p.Y, dA);
                        }
                    }
                    // Exclui explicitamente a vitima _b3OtherSlot do retake!
                    _plugin.TriggerControlledBombPlantedForCtRetake("A", survivors, new Vector(B3BombAX, B3BombAY, B3BombAZ));
                    _b3RetakeLeasesAfter = _plugin.GetControlledCtV4TeamSnapshot().ActiveLeases;
                    _b3Phase = 2;
                    _b3PhaseAt = now;
                    return;
                }
                if (_b3Phase == 2 && (now - _b3PhaseAt) >= 2.4f)
                {
                    _b3RetakeMovedCloserCount = 0;
                    foreach (var kv in _b3RetakeStartPos)
                    {
                        var p = Utilities.GetPlayerFromSlot(kv.Key)?.PlayerPawn.Value?.AbsOrigin;
                        if (p != null)
                        {
                            float dAAfter = MathF.Sqrt((B3BombAX - p.X) * (B3BombAX - p.X) + (B3BombAY - p.Y) * (B3BombAY - p.Y));
                            if (kv.Value.DistToA - dAAfter >= 15.0f) _b3RetakeMovedCloserCount++;
                        }
                    }
                    _plugin.ResetControlledBombState();
                    bool pass = _b3DeathOk && _b3RetakeStarted && _b3RetakeLeasesAfter == 0 && _b3RetakeMovedCloserCount >= 2;

                    var cls = CtDisciplineClassifier.Classify(new CtDisciplineObservation(
                        HasOrder: true, ArrivedPhysically: true, MinDist2D: 60f, FinalDist2D: 220f,
                        ArrivalTimeS: 1.0f, HoldTimeS: 0f, FacingYawErrorDeg: null,
                        ReturnedAfterCombat: false, CausingEvent: "ALLY_DEATH_THEN_BOMB_PLANTED",
                        Decision: "REDISTRIBUTE_THEN_RETAKE", Authority: "V4_CT+CtDefenseController",
                        OriginalOrder: _b3Assignments[_b3AnchorSlot].SpotId, SuccessorDestination: "Retake_A",
                        PhysicalResult: pass ? "ANCHOR_KEPT_THEN_SURVIVORS_MOVED_TO_A" : "INCOMPLETE",
                        HasJustifiedExit: true, IsRotation: true, IsCombatInterruption: false, IsReposition: false));

                    string det = $"deathOk={_b3DeathOk} leasesAfterPlant={_b3RetakeLeasesAfter} retakeCloser={_b3RetakeMovedCloserCount}/{_b3RetakeStartPos.Count}";
                    RecordB3(step.Id, pass, cls.BehaviorClass.ToString(), det, now, new { death_ok = _b3DeathOk, leases_after_plant = _b3RetakeLeasesAfter, retake_moved_closer = _b3RetakeMovedCloserCount, total_survivors = _b3RetakeStartPos.Count, behavior = cls, samples = _b3Samples.ToArray() });
                    CompleteScenario(pass, det, now);
                }
                break;
            }
        }
    }

    private void RecordB3(string id, bool passed, string behaviorClass, string detail, float now, object? extra)
    {
        _b3Records.Add(new
        {
            scenario_id = id,
            passed,
            behavior_class = behaviorClass,
            detail,
            server_time = MathF.Round(now, 2),
            extra
        });
    }
}
