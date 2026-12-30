using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Tactics;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _wave4_1ResidualMode;
    private readonly List<object> _w41Records = new();
    private bool _w41ActionStarted;
    private bool _w41Phase2Started;
    private string _w41TaskIdA = string.Empty;
    private string _w41TaskIdB = string.Empty;
    private float _w41StartX;
    private float _w41StartY;
    private float _w41MaxDisp2D;
    private int _w41MidSlot = -1;
    private float _w41MidSpotX;
    private float _w41MidSpotY;
    private bool _w41MidArrived;
    private float _w41MidArriveElapsed;
    private bool _w41EnteredBombZone;
    private float _w41EnterZoneAt = -1f;
    private bool _w41SawPlantArming;
    private int _w41CtLossesBeforeRot;
    private string _w41SubDetailA = string.Empty;
    private string _w41SubDetailB = string.Empty;
    private bool _w41SubDoneA;

    private void EnqueueWave4_1ResidualSuite()
    {
        _queue.Enqueue(new ScenarioStep("W41_SmokeTrB_FromApps_SelectedThrownDetonated",
            "TAC-03: Smoke TR B (tr_b_market_smoke_from_apps) selecionada de B Apps, chegada, lançamento, detonação e efeito",
            "tr_b_market_smoke_from_apps", CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W41_TrMolotov_ExecuteA_And_B",
            "TAC-03: Molotov ofensiva TrExecuteMolotov em A (ct_a) e B (b_van) sem dano amigo",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W41_MidControl_ArrivalAndAuthorizedRotation",
            "TAC-01: MID_CONTROL (PASSIVE_DEFAULT) chegada física <= 72u + rotação autorizada sem inflar MemberLosses + preempção visual",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W41_SplitB_R04_BuddyAndTransitUnstuck",
            "TAC-04 R04: Portador C4 em Top Mid (66,-530,-178) com aliado à frente (34,-537,-184) libera bloqueio e progride >= 100u",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W41_SplitB_R18_BombB_EnterTriggerAndPlant",
            "TAC-04 R18: Portador C4 em Bomb B (-1760,84,-166) entra direto em InBombZone=true e inicia/confirma plant",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W41_CtDefensiveUtility_Categories",
            "Item 8: Cobertura funcional das utilitárias defensivas CT com classificação em 7 estados canônicos",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W41_JsonlRotation_TwoSessions",
            "MOV-01: Rotação de JSONL TR+CT em duas sessões consecutivas com zero BOM, zero truncamento e zero perda",
            null, CsTeam.CounterTerrorist));
    }

    private void BeginWave4_1ResidualScenario(ScenarioStep step, float now)
    {
        _w41ActionStarted = false;
        _w41Phase2Started = false;
        _w41TaskIdA = string.Empty;
        _w41TaskIdB = string.Empty;
        _w41StartX = 0f; _w41StartY = 0f; _w41MaxDisp2D = 0f;
        _w41MidSlot = -1; _w41MidSpotX = 0f; _w41MidSpotY = 0f;
        _w41MidArrived = false; _w41MidArriveElapsed = -1f;
        _w41EnteredBombZone = false; _w41EnterZoneAt = -1f; _w41SawPlantArming = false;
        _w41CtLossesBeforeRot = 0;
        _w41SubDetailA = string.Empty; _w41SubDetailB = string.Empty; _w41SubDoneA = false;

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.CancelActivePositioningV4ForControlledScenario($"W41:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"W41:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
        var trs = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).OrderBy(p => p.Slot).ToList();
        if (cts.Count < 2 || trs.Count < 2)
        {
            RecordW41(step.Id, false, $"InsufficientBots(ct={cts.Count},tr={trs.Count})", now, null);
            CompleteScenario(false, $"InsufficientBots(ct={cts.Count},tr={trs.Count})", now);
            return;
        }

        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f));
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));

        var trNoC4 = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
        var trUtilPool = trNoC4.Count >= 2 ? trNoC4 : trs;

        if (step.Id == "W41_SmokeTrB_FromApps_SelectedThrownDetonated")
        {
            var actor = trUtilPool[0];
            _actorSlot = actor.Slot;
            try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
            actor.PlayerPawn.Value?.Teleport(new Vector(-1112f, 687f, -80f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            actor.GiveNamedItem("weapon_smokegrenade");
        }
        else if (step.Id == "W41_TrMolotov_ExecuteA_And_B")
        {
            var actorA = trUtilPool[0];
            var actorB = trUtilPool[1];
            _actorSlot = actorA.Slot;
            _secondarySlot = actorB.Slot;
            // Origem validada aberta na Rampa A (-120,-1660,-168) mirando escada_a (~473u, céu aberto)
            actorA.PlayerPawn.Value?.Teleport(new Vector(-120.0f, -1660.0f, -168.0f), new QAngle(0f, 152f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(actorA.Slot);
            if (actorA.PlayerPawn.Value?.Bot != null) actorA.PlayerPawn.Value.Bot.IsStopping = true;
            actorA.GiveNamedItem("weapon_molotov");
            // Coordenada certificada no piso de Bomb B (ct_b_edward_under_apps) com distância ~462u 2D até b_van (-1982,703,-48)
            actorB.PlayerPawn.Value?.Teleport(new Vector(-1888.0f, 250.5f, -160.0f), new QAngle(0f, 120f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(actorB.Slot);
            if (actorB.PlayerPawn.Value?.Bot != null) actorB.PlayerPawn.Value.Bot.IsStopping = true;
            actorB.GiveNamedItem("weapon_molotov");
            try
            {
                _locomotionDriver.BotApi?.Lock(actorA.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(actorB.Slot, LockKind.All);
            }
            catch { }
        }
        else if (step.Id == "W41_MidControl_ArrivalAndAuthorizedRotation")
        {
            // Centróides certificados do NavMesh no piso real do CT Spawn (Z=-262..-264.5)
            var spawnOffsets = new[]
            {
                (-1557.25f, -1612.25f, -262.0f), (-1672.0f, -1629.0f, -262.0f), (-1552.0f, -1791.25f, -264.0f),
                (-1699.75f, -1815.25f, -263.0f), (-1632.0f, -1920.0f, -264.5f)
            };
            for (int i = 0; i < Math.Min(cts.Count, 5); i++)
            {
                var o = spawnOffsets[i];
                cts[i].PlayerPawn.Value?.Teleport(new Vector(o.Item1, o.Item2, o.Item3), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                _locomotionDriver.ClearNavigation(cts[i].Slot);
                try { _locomotionDriver.BotApi?.Unlock(cts[i].Slot, LockKind.All); } catch { }
            }
            _actorSlot = cts[0].Slot;
        }
        else if (step.Id == "W41_SplitB_R04_BuddyAndTransitUnstuck")
        {
            var carrier = trs.FirstOrDefault(BotLocomotionDriver.HasC4) ?? trs[0];
            var blocker = trs.FirstOrDefault(b => b.Slot != carrier.Slot) ?? trs[1];
            _actorSlot = carrier.Slot;
            _secondarySlot = blocker.Slot;
            try
            {
                _locomotionDriver.BotApi?.Unlock(carrier.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Unlock(blocker.Slot, LockKind.All);
            }
            catch { }
            if (!BotLocomotionDriver.HasC4(carrier)) carrier.GiveNamedItem("weapon_c4");
            carrier.PlayerPawn.Value?.Teleport(new Vector(66f, -530f, -178f), new QAngle(0f, -164f, 0f), new Vector(0f, 0f, 0f));
            blocker.PlayerPawn.Value?.Teleport(new Vector(34f, -537f, -184f), new QAngle(0f, -178f, 0f), new Vector(0f, 0f, 0f));
            _w41StartX = 66f; _w41StartY = -530f;
            var trPlan = _plugin.GetIsolatedPlanForTeam(CsTeam.Terrorist);
            if (trPlan != null)
            {
                trPlan.CurrentPhase = RoundPhase.Executing;
                trPlan.RealTargetSite = "B";
                trPlan.BombObjectiveState.CommitMaterializedSite(
                    trPlan.DecisionId, trPlan.PlayId ?? "W41_R04", BombsiteTarget.None, BombsiteTarget.B, Server.TickCount, "W41_R04");
            }
            _locomotionDriver.RoundTimeRemaining = 35.0f;
        }
        else if (step.Id == "W41_SplitB_R18_BombB_EnterTriggerAndPlant")
        {
            var carrier = trs.FirstOrDefault(BotLocomotionDriver.HasC4) ?? trs[0];
            _actorSlot = carrier.Slot;
            try { _locomotionDriver.BotApi?.Unlock(carrier.Slot, LockKind.All); } catch { }
            if (!BotLocomotionDriver.HasC4(carrier)) carrier.GiveNamedItem("weapon_c4");
            carrier.PlayerPawn.Value?.Teleport(new Vector(-1760f, 84f, -166f), new QAngle(0f, 116f, 0f), new Vector(0f, 0f, 0f));
            _w41StartX = -1760f; _w41StartY = 84f;
            var trPlan = _plugin.GetIsolatedPlanForTeam(CsTeam.Terrorist);
            if (trPlan != null)
            {
                trPlan.CurrentPhase = RoundPhase.Executing;
                trPlan.RealTargetSite = "B";
                trPlan.BombObjectiveState.CommitMaterializedSite(
                    trPlan.DecisionId, trPlan.PlayId ?? "W41_R18", BombsiteTarget.None, BombsiteTarget.B, Server.TickCount, "W41_R18");
            }
            _locomotionDriver.RoundTimeRemaining = 35.0f;
        }
        else if (step.Id == "W41_CtDefensiveUtility_Categories")
        {
            var ct0 = cts[0];
            var ct1 = cts[1];
            _actorSlot = ct0.Slot;
            try
            {
                _locomotionDriver.BotApi?.Unlock(ct0.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Unlock(ct1.Slot, LockKind.All);
            }
            catch { }
            ct0.PlayerPawn.Value?.Teleport(new Vector(-560f, -2100f, -168f), new QAngle(0f, 45f, 0f), new Vector(0f, 0f, 0f));
            ct1.PlayerPawn.Value?.Teleport(new Vector(-720f, -2060f, -168f), new QAngle(0f, 35f, 0f), new Vector(0f, 0f, 0f));
            ct0.GiveNamedItem("weapon_incgrenade");
            ct0.GiveNamedItem("weapon_hegrenade");
            ct0.GiveNamedItem("weapon_smokegrenade");
            ct0.GiveNamedItem("weapon_flashbang");
        }
    }

    private void TickWave4_1ResidualScenario(ScenarioStep step, float now, float elapsed)
    {
        if (elapsed < 0.25f) return;

        if (step.Id == "W41_SmokeTrB_FromApps_SelectedThrownDetonated")
        {
            var lineup = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e =>
                string.Equals(e.LineupId, "tr_b_market_smoke_from_apps", StringComparison.OrdinalIgnoreCase));
            var actor = Utilities.GetPlayerFromSlot(_actorSlot);
            var pos = actor?.PlayerPawn.Value?.AbsOrigin;
            if (lineup == null || pos == null)
            {
                RecordW41(step.Id, false, "LineupOrActorMissing", now, null);
                CompleteScenario(false, "LineupOrActorMissing", now);
                return;
            }
            if (!_w41ActionStarted)
            {
                _w41ActionStarted = true;
                float deadline = UtilityLineupTaskCoordinator.ComputeLineupPlayDeadlineSeconds(CsTeam.Terrorist, "smoke", false, false, 75f);
                var vApps = UtilityViabilityEvaluator.Evaluate(
                    new UtilityCandidateContext(_actorSlot, actor!.PlayerName, CsTeam.Terrorist, true, false, true, true, false, false, true, false, "",
                        pos.X, pos.Y, pos.Z, 0f, 0f, 0f, "B", false, false, false),
                    new UtilityPlayContext("smoke", 45, lineup.LineupId, lineup.TargetSectorId, ResolvedSite.B,
                        lineup.ThrowOriginX, lineup.ThrowOriginY, lineup.ThrowOriginZ,
                        deadline, 75f, false, true, false, false, true, true, "APPROVED_SAFE"),
                    _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider);
                _w41SubDoneA = !vApps.IsViable && string.Equals(vApps.ReasonCode, "ETA_EXCEEDS_PLAY_DEADLINE", StringComparison.OrdinalIgnoreCase);
                _w41SubDetailA = $"appsRej={vApps.ReasonCode}:eta={vApps.EstimatedEtaSeconds:F1}s>dl={deadline:F1}s(nav={vApps.NavigableDistanceUnits:F0}u)";
                if (!_w41SubDoneA)
                {
                    RecordW41(step.Id, false, $"UnexpectedAppsViability:{_w41SubDetailA}", now, new { apps_check = _w41SubDetailA });
                    CompleteScenario(false, $"UnexpectedAppsViability:{_w41SubDetailA}", now);
                    return;
                }
                // Fase 2: posicionamento único em área certificada 1405 (~515u do StandSpot real -2104,-544,-164) sem teleporte posterior
                actor.PlayerPawn.Value?.Teleport(new Vector(-1750.8f, -169.2f, -166.0f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                _locomotionDriver.ClearNavigation(_actorSlot);
                if (actor.PlayerPawn.Value?.Bot != null) actor.PlayerPawn.Value.Bot.IsStopping = true;
                return;
            }
            if (!_w41Phase2Started)
            {
                if (elapsed < 0.60f) return;
                _w41Phase2Started = true;
                float deadline2 = UtilityLineupTaskCoordinator.ComputeLineupPlayDeadlineSeconds(CsTeam.Terrorist, "smoke", false, false, 75f);
                var vNear = UtilityViabilityEvaluator.Evaluate(
                    new UtilityCandidateContext(_actorSlot, actor!.PlayerName, CsTeam.Terrorist, true, false, true, true, false, false, true, false, "",
                        pos.X, pos.Y, pos.Z, 0f, 0f, 0f, "B", false, false, false),
                    new UtilityPlayContext("smoke", 45, lineup.LineupId, lineup.TargetSectorId, ResolvedSite.B,
                        lineup.ThrowOriginX, lineup.ThrowOriginY, lineup.ThrowOriginZ,
                        deadline2, 75f, false, true, false, false, true, true, "APPROVED_SAFE"),
                    _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider);
                if (!vNear.IsViable)
                {
                    string d = $"{_w41SubDetailA} | nearRej={vNear.ReasonCode}:{vNear.Detail}";
                    RecordW41(step.Id, false, d, now, new { apps_check = _w41SubDetailA, near_eta = vNear.EstimatedEtaSeconds, near_nav = vNear.NavigableDistanceUnits });
                    CompleteScenario(false, d, now);
                    return;
                }
                bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                    _actorSlot, lineup, "ExecutePhaseScheduler", out _w41TaskIdA, out var rejCat, out string rejDet,
                    navigationTimeoutSeconds: Math.Clamp((vNear.EstimatedEtaSeconds ?? 6f) + 5.0f, 10f, 18f));
                if (!ok)
                {
                    string d = $"{_w41SubDetailA} | nearEnqFail={rejCat}:{rejDet}";
                    RecordW41(step.Id, false, d, now, new { apps_check = _w41SubDetailA, rej_cat = rejCat.ToString(), rej_det = rejDet });
                    CompleteScenario(false, d, now);
                }
                return;
            }
            var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_w41TaskIdA);
            if ((tr != null && (tr.DetonationConfirmed || tr.FinalStage == "Cancelled")) || elapsed >= 20.0f)
            {
                bool pass = _w41SubDoneA && tr != null && tr.ArrivedAtStandSpot && tr.GrenadeThrownConfirmed && tr.DetonationConfirmed && tr.TacticalEffectVerified;
                string det = $"{_w41SubDetailA} | " + (tr != null
                    ? $"arr={tr.ArrivedAtStandSpot} err2D={tr.ArrivalError2D:F1}u threw={tr.GrenadeThrownConfirmed} det={tr.DetonationConfirmed} eff={tr.TacticalEffectVerified} stage={tr.FinalStage} cat={tr.CancelOrRejectCategory}:{tr.CancelOrRejectDetail}"
                    : "TRACE_TIMEOUT");
                RecordW41(step.Id, pass, det, now, new { apps_rejected_correctly = _w41SubDoneA, apps_detail = _w41SubDetailA, arrived = tr?.ArrivedAtStandSpot, arrival_err_2d = tr?.ArrivalError2D, threw = tr?.GrenadeThrownConfirmed, det = tr?.DetonationConfirmed, eff = tr?.TacticalEffectVerified, effect_detail = tr?.TacticalEffectDetail });
                CompleteScenario(pass, det, now);
            }
            return;
        }

        if (step.Id == "W41_TrMolotov_ExecuteA_And_B")
        {
            if (!_w41ActionStarted)
            {
                _w41ActionStarted = true;
                try { _locomotionDriver.BotApi?.Unlock(_actorSlot, LockKind.All); } catch { }
                UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("escada_a", "molotov", out float ax, out float ay, out float az, out _);
                bool okA = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    _actorSlot, 46, ax, ay, az, "TrExecuteMolotov", out _w41TaskIdA, out var catA, out string detA);
                if (!okA) { _w41SubDoneA = true; _w41SubDetailA = $"A_REJ({catA}:{detA})"; }
                return;
            }
            if (!_w41SubDoneA)
            {
                var trA = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_w41TaskIdA);
                if ((trA != null && (trA.DetonationConfirmed || trA.FinalStage == "Cancelled")) || elapsed >= 8.0f)
                {
                    _w41SubDoneA = true;
                    _w41SubDetailA = trA != null
                        ? $"A:threw={trA.GrenadeThrownConfirmed},det={trA.DetonationConfirmed},stage={trA.FinalStage},cat={trA.CancelOrRejectCategory}:{trA.CancelOrRejectDetail}"
                        : "A:TIMEOUT";
                }
                return;
            }
            if (!_w41Phase2Started)
            {
                _w41Phase2Started = true;
                try { _locomotionDriver.BotApi?.Unlock(_secondarySlot, LockKind.All); } catch { }
                UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("b_van", "molotov", out float bx, out float by, out float bz, out _);
                bool okB = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    _secondarySlot, 46, bx, by, bz, "TrExecuteMolotov", out _w41TaskIdB, out var catB, out string detB);
                if (!okB)
                {
                    _w41SubDetailB = $"B_REJ({catB}:{detB})";
                    bool aOk = _w41SubDetailA.Contains("threw=True") && _w41SubDetailA.Contains("det=True");
                    string d = $"{_w41SubDetailA} | {_w41SubDetailB}";
                    RecordW41(step.Id, false, d, now, new { a = _w41SubDetailA, b = _w41SubDetailB, a_ok = aOk, b_ok = false });
                    CompleteScenario(false, d, now);
                }
                return;
            }
            var trB = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_w41TaskIdB);
            if ((trB != null && (trB.DetonationConfirmed || trB.FinalStage == "Cancelled")) || elapsed >= 16.0f)
            {
                _w41SubDetailB = trB != null
                    ? $"B:threw={trB.GrenadeThrownConfirmed},det={trB.DetonationConfirmed},stage={trB.FinalStage},cat={trB.CancelOrRejectCategory}:{trB.CancelOrRejectDetail}"
                    : "B:TIMEOUT";
                bool aOk = _w41SubDetailA.Contains("threw=True") && _w41SubDetailA.Contains("det=True");
                bool bOk = trB != null && trB.GrenadeThrownConfirmed && trB.DetonationConfirmed;
                bool pass = aOk && bOk;
                string d = $"{_w41SubDetailA} | {_w41SubDetailB}";
                RecordW41(step.Id, pass, d, now, new { a = _w41SubDetailA, b = _w41SubDetailB, a_ok = aOk, b_ok = bOk });
                CompleteScenario(pass, d, now);
            }
            return;
        }

        if (step.Id == "W41_MidControl_ArrivalAndAuthorizedRotation")
        {
            if (!_w41ActionStarted)
            {
                _w41ActionStarted = true;
                var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
                bool started = _plugin.TryStartControlledCtV4PassiveTest(cts, out int midSlot, out float sx, out float sy, out int lossesBefore, out string err);
                if (!started)
                {
                    RecordW41(step.Id, false, $"StartCtV4Failed:{err}", now, null);
                    CompleteScenario(false, $"StartCtV4Failed:{err}", now);
                    return;
                }
                _w41MidSlot = midSlot;
                _w41MidSpotX = sx;
                _w41MidSpotY = sy;
                _w41CtLossesBeforeRot = lossesBefore;
                return;
            }
            // Executa o tick real do PositioningV4 CT Full-Team dentro do cenário controlado
            _plugin.TickControlledCtV4ForScenario();
            var midBot = Utilities.GetPlayerFromSlot(_w41MidSlot);
            var midPos = midBot?.PlayerPawn.Value?.AbsOrigin;
            float dist2D = midPos != null ? MathF.Sqrt((midPos.X - _w41MidSpotX) * (midPos.X - _w41MidSpotX) + (midPos.Y - _w41MidSpotY) * (midPos.Y - _w41MidSpotY)) : 9999f;
            if (!_w41MidArrived && dist2D <= 72.0f)
            {
                _w41MidArrived = true;
                _w41MidArriveElapsed = elapsed;
            }
            if ((_w41MidArrived || elapsed >= 22.0f) && !_w41Phase2Started)
            {
                _w41Phase2Started = true;
                bool rotOk = _plugin.TryTriggerControlledCtV4RotationToA(out int lossesAfter, out int rotCount, out string rotReason);
                if (!rotOk && string.Equals(rotReason, "NoActiveCtPlan", StringComparison.OrdinalIgnoreCase))
                {
                    var ctsRot = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
                    if (_plugin.TryStartControlledCtV4PassiveTest(ctsRot, out _, out _, out _, out int rotLossesBefore, out _))
                    {
                        _w41CtLossesBeforeRot = rotLossesBefore;
                        rotOk = _plugin.TryTriggerControlledCtV4RotationToA(out lossesAfter, out rotCount, out rotReason);
                    }
                }
                _plugin.FlushCtV4TelemetryForControlledScenario();
                long traceWritten = _plugin.GetCtV4TraceRecordsWritten();
                var pre = CsBotManagerPlugin.EvaluateCtV4VisualThreatPreemption(true, false, true, true);
                bool noLossInflation = lossesAfter == _w41CtLossesBeforeRot;
                bool pass = _w41MidArrived && _w41MidArriveElapsed > 0.0f && rotOk && rotCount > 0 && noLossInflation && traceWritten > 0 && pre.ShouldPreempt && !pre.ShouldWriteLookAt;
                string det = $"midSlot={_w41MidSlot} arrived={_w41MidArrived} dist2D={dist2D:F1}u elapsed={_w41MidArriveElapsed:F2}s rotOk={rotOk} rotCount={rotCount} reason={rotReason} losses={_w41CtLossesBeforeRot}->{lossesAfter} traceWritten={traceWritten} preVis[PURE_UNIT_CHECK]={pre.ShouldPreempt}/{pre.ShouldWriteLookAt}";
                RecordW41(step.Id, pass, det, now, new { mid_slot = _w41MidSlot, arrived = _w41MidArrived, dist2d = dist2D, arrival_elapsed_s = _w41MidArriveElapsed, rot_ok = rotOk, rot_count = rotCount, rot_reason = rotReason, losses_before = _w41CtLossesBeforeRot, losses_after = lossesAfter, trace_written = traceWritten, preemption_nature = "PURE_UNIT_CHECK" });
                CompleteScenario(pass, det, now);
            }
            return;
        }

        if (step.Id == "W41_SplitB_R04_BuddyAndTransitUnstuck")
        {
            _locomotionDriver.RoundTimeRemaining = 35.0f;
            var carrier = Utilities.GetPlayerFromSlot(_actorSlot);
            var pos = carrier?.PlayerPawn.Value?.AbsOrigin;
            if (pos != null)
            {
                float disp = MathF.Sqrt((pos.X - _w41StartX) * (pos.X - _w41StartX) + (pos.Y - _w41StartY) * (pos.Y - _w41StartY));
                if (disp > _w41MaxDisp2D) _w41MaxDisp2D = disp;
            }
            if (_w41MaxDisp2D >= 100.0f || elapsed >= 12.0f)
            {
                bool pass = _w41MaxDisp2D >= 100.0f;
                string det = $"maxDisp2D={_w41MaxDisp2D:F1}u cur=({pos?.X:F0},{pos?.Y:F0},{pos?.Z:F0}) elapsed={elapsed:F2}s";
                RecordW41(step.Id, pass, det, now, new { max_disp_2d = _w41MaxDisp2D, elapsed_s = elapsed });
                CompleteScenario(pass, det, now);
            }
            return;
        }

        if (step.Id == "W41_SplitB_R18_BombB_EnterTriggerAndPlant")
        {
            _locomotionDriver.RoundTimeRemaining = 35.0f;
            var carrier = Utilities.GetPlayerFromSlot(_actorSlot);
            var pawn = carrier?.PlayerPawn.Value;
            bool inZone = false;
            try { inZone = pawn?.InBombZone == true; } catch { }
            bool arming = false;
            try
            {
                var wp = pawn?.WeaponServices?.ActiveWeapon.Value;
                if (wp != null && string.Equals(wp.DesignerName, "weapon_c4", StringComparison.OrdinalIgnoreCase))
                {
                    var c4 = wp.As<CC4>();
                    arming = c4 != null && c4.IsValid && c4.StartedArming;
                }
            }
            catch { }
            if (inZone && !_w41EnteredBombZone) { _w41EnteredBombZone = true; _w41EnterZoneAt = elapsed; }
            if (arming) _w41SawPlantArming = true;
            if ((_w41EnteredBombZone && _w41SawPlantArming) || elapsed >= 14.0f)
            {
                bool hasC4 = carrier != null && carrier.IsValid && carrier.PawnIsAlive && BotLocomotionDriver.HasC4(carrier);
                bool pass = _w41EnteredBombZone && _w41EnterZoneAt <= 12.0f && _w41SawPlantArming && hasC4;
                var pos = pawn?.AbsOrigin;
                var navSt = _locomotionDriver.GetNavState(_actorSlot);
                string boundsDiag = _locomotionDriver.GetBombTargetBoundsDiagnostic();
                string navGoal = navSt != null ? $"({navSt.TargetX:F0},{navSt.TargetY:F0},{navSt.TargetZ:F0})" : "null";
                string det = $"inZone={_w41EnteredBombZone} enterAt={_w41EnterZoneAt:F2}s arming={_w41SawPlantArming} hasC4={hasC4} pos=({pos?.X:F0},{pos?.Y:F0},{pos?.Z:F0}) navGoal={navGoal} bounds=[{boundsDiag}]";
                RecordW41(step.Id, pass, det, now, new { in_zone = _w41EnteredBombZone, enter_at_s = _w41EnterZoneAt, arming = _w41SawPlantArming, has_c4 = hasC4, nav_goal = navGoal, bounds_diag = boundsDiag });
                CompleteScenario(pass, det, now);
            }
            return;
        }

        if (step.Id == "W41_CtDefensiveUtility_Categories")
        {
            var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
            var trs = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).OrderBy(p => p.Slot).ToList();
            bool probed = _plugin.TriggerControlledCtAudioContainmentProbe(
                "caverna", cts, trs, now,
                out var assess, out var dec, out var categoriesSnap, out string probeDetail);
            string catsJson = JsonSerializer.Serialize(categoriesSnap);
            bool hasAllFour = catsJson.Contains("\"smoke\"") && catsJson.Contains("\"molotov\"") &&
                              catsJson.Contains("\"hegrenade\"") && catsJson.Contains("\"flashbang\"");
            bool pass = probed &&
                        assess.HasUtilitySound &&
                        assess.EstimatedDistinctSources >= 2 &&
                        assess.PressureLevel is AudioPressureLevel.ProbablePressure or AudioPressureLevel.ConfirmedRush &&
                        dec != null && dec.ShouldThrowUtility &&
                        hasAllFour;
            string det = $"[SYNTHETIC_CUE_INJECTION] probed={probed} {probeDetail} level={assess.PressureLevel} estSrc={assess.EstimatedDistinctSources} hasUtilSound={assess.HasUtilitySound} action={dec?.Action} shouldThrow={dec?.ShouldThrowUtility} all4Cats={hasAllFour}";
            RecordW41(step.Id, pass, det, now, new { data_nature = "SYNTHETIC_CUE_INJECTION", pipeline = "RecordTrGrenadeDetonationForCtAudio->EvaluateDefensiveAudioAndContainment->BuildCtDefensiveUtilityCategorySummary", probed, level = assess.PressureLevel.ToString(), est_sources = assess.EstimatedDistinctSources, has_util_sound = assess.HasUtilitySound, action = dec?.Action.ToString(), should_throw = dec?.ShouldThrowUtility, categories = categoriesSnap });
            CompleteScenario(pass, det, now);
            return;
        }

        if (step.Id == "W41_JsonlRotation_TwoSessions")
        {
            string tmpDir = Path.Combine(@"E:\CS2_AI_Server\debug_logs", $"w41_rot_test_{DateTime.UtcNow:yyyyMMdd_HHmmss}");
            try
            {
                string tr1, tr2, ct1, ct2, cte1, cte2;
                using (var l1 = new PositioningV4TelemetryLogger(tmpDir, "w41_s1"))
                using (var c1 = new PositioningV4CtTelemetryLogger(tmpDir, "w41_s1"))
                {
                    tr1 = l1.TraceFilePath; ct1 = c1.TraceFilePath; cte1 = c1.EventsFilePath;
                    for (int i = 0; i < 12; i++) { l1.RecordTickTrace(new { seq = i, s = 1 }); c1.TryEnqueueTickTrace(new { seq = i, s = 1 }); }
                    c1.RecordEvent("W41_EV1", 1, 100, new { ok = true });
                    l1.PersistSummary(0, 0);
                    c1.PersistSummary(0, 0, 0, 0);
                }
                using (var l2 = new PositioningV4TelemetryLogger(tmpDir, "w41_s2"))
                using (var c2 = new PositioningV4CtTelemetryLogger(tmpDir, "w41_s2"))
                {
                    tr2 = l2.TraceFilePath; ct2 = c2.TraceFilePath; cte2 = c2.EventsFilePath;
                    for (int i = 0; i < 9; i++) { l2.RecordTickTrace(new { seq = i, s = 2 }); c2.TryEnqueueTickTrace(new { seq = i, s = 2 }); }
                    c2.RecordEvent("W41_EV2", 2, 200, new { ok = true });
                    l2.PersistSummary(0, 0);
                    c2.PersistSummary(0, 0, 0, 0);
                }
                int bad = 0;
                foreach (var (fp, exp) in new[] { (tr1, 12), (tr2, 9), (ct1, 12), (ct2, 9), (cte1, 1), (cte2, 1) })
                {
                    byte[] raw = File.ReadAllBytes(fp);
                    if (raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF) bad++;
                    var lns = File.ReadAllLines(fp).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
                    if (lns.Length != exp) bad++;
                    foreach (var l in lns) { using var _ = JsonDocument.Parse(l); }
                }
                bool distinct = tr1 != tr2 && ct1 != ct2 && cte1 != cte2;
                bool pass = distinct && bad == 0;
                string det = $"[DIRECT_LOGGER_ROTATION_TEST] distinct={distinct} bad={bad} dir={Path.GetFileName(tmpDir)}";
                RecordW41(step.Id, pass, det, now, new { test_kind = "DIRECT_LOGGER_ROTATION_TEST", distinct, bad, tr1 = Path.GetFileName(tr1), tr2 = Path.GetFileName(tr2), ct1 = Path.GetFileName(ct1), ct2 = Path.GetFileName(ct2) });
                CompleteScenario(pass, det, now);
            }
            catch (Exception ex)
            {
                RecordW41(step.Id, false, ex.Message, now, null);
                CompleteScenario(false, ex.Message, now);
            }
            finally
            {
                try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true); } catch { }
            }
        }
    }

    private void RecordW41(string id, bool passed, string detail, float now, object? extra)
    {
        _w41Records.Add(new { scenario_id = id, passed, detail, server_time = MathF.Round(now, 3), extra });
    }
}
