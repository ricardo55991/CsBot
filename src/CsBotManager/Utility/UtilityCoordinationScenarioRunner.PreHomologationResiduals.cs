using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Telemetry;

namespace CsBotManager.Utility;

public sealed partial class UtilityCoordinationScenarioRunner
{
    private bool _preHomologationMode;
    private readonly List<object> _phRecords = new();
    private bool _phStarted;
    private bool _phDone;
    private int _phTickStart;
    private string _phTaskId = string.Empty;
    private int _phActorSlot = -1;
    private int _phWindowSlot = -1;
    private float _phWindowYawAtArrival;
    private float _phWindowYawMinErr = 999f;
    private int _phWindowHoldTicks;
    private int _phWindowArrivalTick = -1;
    private int _phWindowCompletedTick = -1;
    private bool _phWindowSawComplete;
    private PositioningV4CtFullTeamPlan? _phCtPlan;
    private PositioningV4CtFullTeamExecutionCoordinator? _phCtCoord;
    private int _phCtPhase;
    private int _phCtArrivalTick;
    private bool _phCtStayedActiveAtArrival;

    private void EnqueuePreHomologationResidualSuite()
    {
        _queue.Enqueue(new ScenarioStep("PH_UTL01_TrMolotov_OpenLane_BallisticFireVerified",
            "UTL-01: molotov TR em corredor aberto com solver balístico e verificação física de detonação/fogo", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("PH_UTL01_TrMolotov_WallObstruction_FailClosed",
            "UTL-01: molotov TR obstruída em B Apartments rejeitada fail-closed pela checagem parabólica de 6 segmentos", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("PH_UTL02_CtIncendiary_RushDenial_FireVerified",
            "UTL-02: incendiária CT contra rush a partir de posição aterrada segura com verificação física", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("PH_CT01_WindowControl_FullDwellFacingAndHeld",
            "CT-01: WINDOW_CONTROL (último CT) recebe dwell completo de 64 ticks, gira até yawErr<=28° e atinge held=true", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("PH_OBS01_IntentStage_CausalChainObserved",
            "OBS-01: estágio dedicado INTENT emitido no decision_trace_audit_*.jsonl com correlation_id", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("PH_PERF10_MarkerWindow_JsonlGenerated",
            "PERF-10: gatilho gera janela [-5s,+5s] válida em UTF-8 sem BOM com detects_client_hud_color=false", null, CsTeam.CounterTerrorist));
    }

    private void RecordPh(string id, bool passed, string summary, float now, object details)
    {
        _phRecords.Add(new
        {
            scenario_id = id,
            passed,
            summary,
            server_time = MathF.Round(now, 3),
            tick = Server.TickCount,
            data_nature = "CONTROLLED_SERVER_SCENARIO",
            details
        });
    }

    private void BeginPreHomologationScenario(ScenarioStep step, float now)
    {
        _phStarted = false;
        _phDone = false;
        _phTickStart = Server.TickCount;
        _phTaskId = string.Empty;
        _phActorSlot = -1;
        _phWindowSlot = -1;
        _phWindowYawAtArrival = 0f;
        _phWindowYawMinErr = 999f;
        _phWindowHoldTicks = 0;
        _phWindowArrivalTick = -1;
        _phWindowCompletedTick = -1;
        _phWindowSawComplete = false;
        _phCtPlan = null;
        _phCtCoord = null;
        _phCtPhase = 0;
        _phCtArrivalTick = -1;
        _phCtStayedActiveAtArrival = false;

        _plugin.CancelActivePositioningV4ForControlledScenario($"PH:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"BeginPH_{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
        _locomotionDriver.UtilityLifecycle.ResetForRound(990);

        var allBots = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.PlayerPawn.Value != null)
            .OrderBy(p => p.Slot)
            .ToList();
        var trBots = allBots.Where(p => p.Team == CsTeam.Terrorist).ToList();
        var ctBots = allBots.Where(p => p.Team == CsTeam.CounterTerrorist).ToList();

        // Estaciona todos longe e travados para isolamento físico limpo
        int ci = 0, ti = 0;
        foreach (var b in allBots)
        {
            _locomotionDriver.ClearNavigation(b.Slot);
            var pb = b.PlayerPawn.Value?.Bot;
            if (pb != null) pb.IsStopping = true;
            if (b.Team == CsTeam.CounterTerrorist)
            {
                b.PlayerPawn.Value?.Teleport(new Vector(-1700f - (ci * 50f), -2250f, -250f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                ci++;
            }
            else
            {
                b.PlayerPawn.Value?.Teleport(new Vector(1200f - (ti * 50f), 100f, -168f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                ti++;
            }
            try { _locomotionDriver.BotApi?.Lock(b.Slot, LockKind.All); } catch { }
        }

        if (step.Id == "PH_UTL01_TrMolotov_OpenLane_BallisticFireVerified")
        {
            var actor = trBots[0];
            _phActorSlot = actor.Slot;
            actor.RemoveWeapons();
            actor.GiveNamedItem("weapon_knife");
            actor.GiveNamedItem("weapon_ak47");
            actor.GiveNamedItem("weapon_molotov");
            // Mesma posição aberta aterrada verificada em B4_05 mirando a_ramp (~721u, sem teto)
            actor.PlayerPawn.Value?.Teleport(new Vector(-632.7f, -2183.1f, -180.0f), new QAngle(0f, 40f, 0f), new Vector(0f, 0f, 0f));
            try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
        }
        else if (step.Id == "PH_UTL01_TrMolotov_WallObstruction_FailClosed")
        {
            var actor = trBots[0];
            _phActorSlot = actor.Slot;
            actor.RemoveWeapons();
            actor.GiveNamedItem("weapon_knife");
            actor.GiveNamedItem("weapon_ak47");
            actor.GiveNamedItem("weapon_molotov");
            // Coordenada real de B Apartments de utask_4_15 que falhava na checagem de 140u
            actor.PlayerPawn.Value?.Teleport(new Vector(-935.9f, 571.7f, -81.6f), new QAngle(0f, -143.8f, 0f), new Vector(0f, 0f, 0f));
            try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
        }
        else if (step.Id == "PH_UTL02_CtIncendiary_RushDenial_FireVerified")
        {
            var actor = ctBots[0];
            _phActorSlot = actor.Slot;
            actor.RemoveWeapons();
            actor.GiveNamedItem("weapon_knife");
            actor.GiveNamedItem("weapon_m4a1_silencer");
            actor.GiveNamedItem("weapon_incgrenade");
            actor.PlayerPawn.Value?.Teleport(new Vector(-632.7f, -2183.1f, -180.0f), new QAngle(0f, 40f, 0f), new Vector(0f, 0f, 0f));
            try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
        }
        else if (step.Id == "PH_CT01_WindowControl_FullDwellFacingAndHeld")
        {
            if (ctBots.Count < 5)
            {
                RecordPh(step.Id, false, $"Need5CtBots(got={ctBots.Count})", now, new { ct_count = ctBots.Count });
                CompleteScenario(false, "Need5CtBots", now);
                return;
            }
            var flags = new PositioningV4CtFeatureFlags
            {
                PositioningV4CtFullTeamEnabled = true,
                PositioningV4CtFiveBotEnabled = true,
                PositioningV4CtRotationEnabled = true,
                PositioningV4CtShadowOnlyEnabled = false
            };
            var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
            var candSpots = new List<CtSpotInput>
            {
                new("a_triple_box_hold", "A", -432, -2176, -176, 35, 8.0, true),
                new("ct_retake_a_ticket_hold_ramp", "A", -1012, -2485, -168, 22, 7.0, true),
                new("mid_connector_top_hold_underpass", "Mid", -520.1, -1034.8, -168, 130.5, 11.0, true),
                new("ct_b_site_market_crossfire_1868", "B", -2080, -544, -164, 81.8, 11.6, true),
                new("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -164, 15, 9.5, true),
            };
            var freezeBots = ctBots.Take(5).Select(b =>
            {
                var o = b.PlayerPawn.Value?.AbsOrigin;
                return new CtFreezeBotInput(b.Slot, true, true, o?.X ?? 0, o?.Y ?? 0, o?.Z ?? 0);
            }).ToList();
            var plan = coord.Planner.BuildFreezeTimePlan(
                901, Server.MapName ?? "de_mirage",
                CtHashUtil.Sha256Hex($"ph_ct01|{Server.TickCount}"),
                freezeBots, candSpots, flags,
                targetParticipants: 5,
                forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
                nav: null,
                enforceCertifiedActiveScope: false);
            if (plan == null)
            {
                RecordPh(step.Id, false, "CtPlanBuildFailed", now, new { cand_count = candSpots.Count });
                CompleteScenario(false, "CtPlanBuildFailed", now);
                return;
            }
            _phCtPlan = plan;
            var winMember = plan.Members.FirstOrDefault(m => m.Role == CtRoleType.WINDOW_CONTROL);
            if (winMember == null)
            {
                RecordPh(step.Id, false, "WindowControlMemberMissing", now, new { });
                CompleteScenario(false, "WindowControlMemberMissing", now);
                return;
            }
            _phWindowSlot = winMember.Slot;

            // Posiciona 4 outros CTs nos seus spots finais e WINDOW_CONTROL 70u deslocado olhando +62° errado
            foreach (var m in plan.Members)
            {
                var bot = ctBots.FirstOrDefault(b => b.Slot == m.Slot);
                if (bot?.PlayerPawn.Value == null) continue;
                try { _locomotionDriver.BotApi?.Unlock(m.Slot, LockKind.All); } catch { }
                if (m.Slot == _phWindowSlot)
                {
                    float wrongYaw = (float)m.WatchIntent.ExpectedWatchYaw + 62.0f;
                    bot.PlayerPawn.Value.Teleport(new Vector((float)m.TargetX + 50f, (float)m.TargetY - 40f, (float)m.TargetZ), new QAngle(0f, wrongYaw, 0f), new Vector(0f, 0f, 0f));
                }
                else
                {
                    bot.PlayerPawn.Value.Teleport(new Vector((float)m.TargetX, (float)m.TargetY, (float)m.TargetZ), new QAngle(0f, (float)m.WatchIntent.ExpectedWatchYaw, 0f), new Vector(0f, 0f, 0f));
                }
            }
        }
    }

    private void TickPreHomologationScenario(ScenarioStep step, float now, float elapsed)
    {
        if (_phDone) return;

        switch (step.Id)
        {
            case "PH_UTL01_TrMolotov_OpenLane_BallisticFireVerified":
            {
                if (!_phStarted)
                {
                    if (elapsed < 0.25f) return;
                    _phStarted = true;
                    UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget("a_ramp", "molotov", out float mx, out float my, out float mz, out _);
                    bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        _phActorSlot, 46, mx, my, mz, "TrExecuteMolotov", out _phTaskId, out var cat, out string det);
                    if (!ok)
                    {
                        _phDone = true;
                        RecordPh(step.Id, false, $"EnqueueFailed({cat}:{det})", now, new { cat = cat.ToString(), det });
                        CompleteScenario(false, $"EnqueueFailed:{det}", now);
                    }
                    return;
                }
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_phTaskId);
                if ((tr != null && (tr.FinalStage == "Cancelled" || tr.DetonationConfirmed)) || elapsed >= 8.0f)
                {
                    _phDone = true;
                    bool threw = tr?.GrenadeThrownConfirmed == true;
                    bool det = tr?.DetonationConfirmed == true;
                    bool eff = tr?.TacticalEffectVerified == true;
                    float err = tr?.LandingError2D ?? -1f;
                    bool pass = threw && det && eff;
                    string s = $"threw={threw} det={det} eff={eff} err2D={err:F1}u pitch={tr?.ReleasePitch:F2} detail={tr?.TacticalEffectDetail} stage={tr?.FinalStage} cat={tr?.CancelOrRejectCategory}:{tr?.CancelOrRejectDetail}";
                    RecordPh(step.Id, pass, s, now, new { threw, det, eff, err2d = err, release_pitch = tr?.ReleasePitch, eff_detail = tr?.TacticalEffectDetail, stage = tr?.FinalStage });
                    CompleteScenario(pass, s, now);
                }
                break;
            }

            case "PH_UTL01_TrMolotov_WallObstruction_FailClosed":
            {
                if (elapsed < 0.25f) return;
                _phDone = true;
                UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget("b_van", "molotov", out float mx, out float my, out float mz, out _);
                bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    _phActorSlot, 46, mx, my, mz, "TrExecuteMolotov", out _phTaskId, out var cat, out string det);
                bool pass = !ok && (det == "CONTEXTUAL_THROW_WALL_OBSTRUCTION" || det == "OUT_OF_BALLISTIC_RANGE");
                string s = $"enq={ok} cat={cat} det={det}";
                RecordPh(step.Id, pass, s, now, new { enqueued = ok, cat = cat.ToString(), det });
                CompleteScenario(pass, s, now);
                break;
            }

            case "PH_UTL02_CtIncendiary_RushDenial_FireVerified":
            {
                if (!_phStarted)
                {
                    if (elapsed < 0.25f) return;
                    _phStarted = true;
                    UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget("a_ramp", "molotov", out float mx, out float my, out float mz, out _);
                    bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                        _phActorSlot, 48, mx, my, mz, "CtAudioContainUtility", out _phTaskId, out var cat, out string det);
                    if (!ok)
                    {
                        _phDone = true;
                        RecordPh(step.Id, false, $"EnqueueFailed({cat}:{det})", now, new { cat = cat.ToString(), det });
                        CompleteScenario(false, $"EnqueueFailed:{det}", now);
                    }
                    return;
                }
                var tr = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_phTaskId);
                if ((tr != null && (tr.FinalStage == "Cancelled" || tr.DetonationConfirmed)) || elapsed >= 8.0f)
                {
                    _phDone = true;
                    bool threw = tr?.GrenadeThrownConfirmed == true;
                    bool det = tr?.DetonationConfirmed == true;
                    bool eff = tr?.TacticalEffectVerified == true;
                    float err = tr?.LandingError2D ?? -1f;
                    bool pass = threw && det && eff;
                    string s = $"threw={threw} det={det} eff={eff} err2D={err:F1}u pitch={tr?.ReleasePitch:F2} detail={tr?.TacticalEffectDetail} stage={tr?.FinalStage} cat={tr?.CancelOrRejectCategory}:{tr?.CancelOrRejectDetail}";
                    RecordPh(step.Id, pass, s, now, new { threw, det, eff, err2d = err, release_pitch = tr?.ReleasePitch, eff_detail = tr?.TacticalEffectDetail, stage = tr?.FinalStage });
                    CompleteScenario(pass, s, now);
                }
                break;
            }

            case "PH_CT01_WindowControl_FullDwellFacingAndHeld":
            {
                if (_phCtPlan == null) return;
                var winBot = Utilities.GetPlayerFromSlot(_phWindowSlot);
                var winPawn = winBot?.PlayerPawn.Value;
                if (winBot == null || !winBot.IsValid || winPawn == null)
                {
                    _phDone = true;
                    RecordPh(step.Id, false, "WindowBotInvalid", now, new { });
                    CompleteScenario(false, "WindowBotInvalid", now);
                    return;
                }
                var winMember = _phCtPlan.Members.First(m => m.Slot == _phWindowSlot);
                float expectedYaw = (float)winMember.WatchIntent.ExpectedWatchYaw;

                if (_phCtPhase == 0)
                {
                    var flags = new PositioningV4CtFeatureFlags
                    {
                        PositioningV4CtFullTeamEnabled = true,
                        PositioningV4CtFiveBotEnabled = true,
                        PositioningV4CtRotationEnabled = true,
                        PositioningV4CtShadowOnlyEnabled = false
                    };
                    _phCtCoord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
                    if (!_phCtCoord.TryCommitFreezePlan(_phCtPlan, _phTickStart))
                    {
                        _phDone = true;
                        RecordPh(step.Id, false, "CommitFailed", now, new { });
                        CompleteScenario(false, "CommitFailed", now);
                        return;
                    }
                    // 4 colegas chegam antes (t+10); WINDOW_CONTROL ainda em trânsito até t+80
                    foreach (var m in _phCtPlan.Members.Where(x => x.Slot != _phWindowSlot))
                    {
                        var wp0 = m.CertifiedRoute!.Waypoints[0];
                        _phCtCoord.EvaluateBotTick(m.Slot, _phTickStart + 5, wp0.X, wp0.Y, wp0.Z, "weapon_m4a1_silencer", true, false, false, false);
                        _phCtCoord.EvaluateBotTick(m.Slot, _phTickStart + 10, m.TargetX, m.TargetY, m.TargetZ, "weapon_m4a1_silencer", true, false, false, false);
                    }
                    var winWp0 = winMember.CertifiedRoute!.Waypoints[0];
                    _phCtCoord.EvaluateBotTick(_phWindowSlot, _phTickStart + 5, winWp0.X, winWp0.Y, winWp0.Z, "weapon_m4a1_silencer", true, false, false, false);

                    // Fixa WINDOW_CONTROL no spot final com yaw inicial errado (+62°) e zera velocidade antes de entrar em hold real
                    float wrongYaw = expectedYaw + 62.0f;
                    winPawn.Teleport(new Vector((float)winMember.TargetX, (float)winMember.TargetY, (float)winMember.TargetZ), new QAngle(0f, wrongYaw, 0f), new Vector(0f, 0f, 0f));
                    _phWindowYawAtArrival = wrongYaw;
                    _phCtArrivalTick = Server.TickCount;
                    var atArrival = _phCtCoord.EvaluateBotTick(_phWindowSlot, _phTickStart + 80, winMember.TargetX, winMember.TargetY, winMember.TargetZ, "weapon_m4a1_silencer", true, false, false, false);
                    _phCtStayedActiveAtArrival = atArrival.V4Controlling && atArrival.Phase == CtExecutionPhase.DEFENSIVE_HOLD;
                    _phWindowHoldTicks = 0;
                    _phCtPhase = 1;
                    return;
                }

                // Fase 1: 1 tick real do servidor CS2 por chamada! Chama ApplyDefensiveWatchLookIfEligible real e lê EyeAngles.Y real do engine.
                _phWindowHoldTicks++;
                var org = winPawn.AbsOrigin;
                if (org != null && winPawn.Bot != null)
                {
                    winPawn.Bot.IsStopping = true;
                    var (wLx, wLy, wLz) = MovementArbitrator.ComputeWatchLookPoint(org.X, org.Y, org.Z, expectedYaw, 0f, 400.0f);
                    _locomotionDriver.Arbitrator.ApplyDefensiveWatchLookIfEligible(
                        _phWindowSlot, now, winBot, wLx, wLy, wLz, lookDuration: 0.35f, lookTolerance: 6.0f);
                    float realYaw = winPawn.EyeAngles?.Y ?? _phWindowYawAtArrival;
                    float realErr = MathF.Abs(NormalizeDeg180(expectedYaw - realYaw));
                    if (realErr < _phWindowYawMinErr) _phWindowYawMinErr = realErr;
                }

                int coordTick = _phTickStart + 80 + _phWindowHoldTicks;
                var cmd = _phCtCoord!.EvaluateBotTick(_phWindowSlot, coordTick, winMember.TargetX, winMember.TargetY, winMember.TargetZ, "weapon_m4a1_silencer", true, false, false, false);
                if (cmd.Phase == CtExecutionPhase.PLAN_COMPLETED || _phWindowHoldTicks >= 80)
                {
                    _phDone = true;
                    _phWindowSawComplete = cmd.Phase == CtExecutionPhase.PLAN_COMPLETED;
                    _phWindowCompletedTick = coordTick;
                    int dwellTicks = coordTick - (_phTickStart + 80);
                    float finalYaw = winPawn.EyeAngles?.Y ?? _phWindowYawAtArrival;
                    bool pass = _phCtStayedActiveAtArrival && _phWindowSawComplete && dwellTicks >= 64 && _phWindowYawMinErr <= 28.0f && _phCtCoord.ActiveLeaseCount == 0;
                    string s = $"stayedActive={_phCtStayedActiveAtArrival} completed={_phWindowSawComplete} dwellTicks={dwellTicks} startYaw={_phWindowYawAtArrival:F1} finalYaw={finalYaw:F1} minYawErr={_phWindowYawMinErr:F1}deg leasesAfter={_phCtCoord.ActiveLeaseCount}";
                    RecordPh(step.Id, pass, s, now, new { stayed_active = _phCtStayedActiveAtArrival, completed = _phWindowSawComplete, dwell_ticks = dwellTicks, start_yaw = _phWindowYawAtArrival, final_yaw = finalYaw, expected_yaw = expectedYaw, min_yaw_err = _phWindowYawMinErr, leases_after = _phCtCoord.ActiveLeaseCount, real_engine_look = true });
                    CompleteScenario(pass, s, now);
                }
                break;
            }

            case "PH_OBS01_IntentStage_CausalChainObserved":
            {
                if (elapsed < 0.35f) return;
                _phDone = true;
                var audit = _plugin.DecisionTraceAudit;
                if (audit == null)
                {
                    RecordPh(step.Id, false, "DecisionTraceAuditNull", now, new { });
                    CompleteScenario(false, "DecisionTraceAuditNull", now);
                    return;
                }
                // Publica uma cadeia real via UtilityTaskCoordinator (se houver) + Arbitrator.OnIntentTrace
                var arb = _locomotionDriver.Arbitrator;
                arb.BeginTick(Server.TickCount, now, isFreezeTime: false);
                arb.PublishIntent(new MovementIntent
                {
                    BotSlot = Utilities.GetPlayers().FirstOrDefault(p => p != null && p.IsValid && p.IsBot)?.Slot ?? 1,
                    BotName = "ObsProbe",
                    Source = MovementIntentSource.TacticalNavigation,
                    Kind = MovementCommandKind.HoldStop,
                    Reason = "PH_OBS01_Probe",
                    GameTick = Server.TickCount,
                    CurrentTime = now,
                    InternalRoundId = 1,
                    IsStopping = true
                });
                arb.CloseCollectionWindow();
                arb.ResolveAllIntents(Server.TickCount, now);
                audit.Flush(1500);
                string fp = audit.FilePath;
                int intentCount = 0, badLines = 0, missingCorr = 0;
                bool hasBom = false;
                if (File.Exists(fp))
                {
                    byte[] raw = ReadAllBytesShared(fp);
                    hasBom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                    foreach (var ln in System.Text.Encoding.UTF8.GetString(raw).Split('\n'))
                    {
                        if (string.IsNullOrWhiteSpace(ln)) continue;
                        try
                        {
                            using var doc = JsonDocument.Parse(ln);
                            if (doc.RootElement.TryGetProperty("stage", out var st) && st.GetString() == "INTENT")
                            {
                                intentCount++;
                                if (!doc.RootElement.TryGetProperty("correlation_id", out var ci) || string.IsNullOrWhiteSpace(ci.GetString()))
                                    missingCorr++;
                            }
                        }
                        catch { badLines++; }
                    }
                }
                bool pass = intentCount > 0 && missingCorr == 0 && badLines == 0 && !hasBom && audit.WriteErrorCount == 0;
                string s = $"intentCount={intentCount} missingCorr={missingCorr} badLines={badLines} hasBom={hasBom} writeErr={audit.WriteErrorCount}";
                RecordPh(step.Id, pass, s, now, new { file = Path.GetFileName(fp), intent_count = intentCount, missing_corr = missingCorr, bad_lines = badLines, has_bom = hasBom, write_errors = audit.WriteErrorCount });
                CompleteScenario(pass, s, now);
                break;
            }

            case "PH_PERF10_MarkerWindow_JsonlGenerated":
            {
                if (elapsed < 0.25f) return;
                _phDone = true;
                var buf = _plugin.Perf10LatencyBuffer;
                if (buf == null)
                {
                    RecordPh(step.Id, false, "Perf10BufferNull", now, new { });
                    CompleteScenario(false, "Perf10BufferNull", now);
                    return;
                }
                string markerId = $"ph_probe_{Server.TickCount}";
                int writtenBefore = buf.WindowsWritten;
                bool triggered = buf.TriggerAlertWindow(markerId, "CONTROLLED_SCENARIO_PROBE", DateTime.UtcNow.Ticks, 1, Server.TickCount, "prehomologation_probe", flushImmediately: true);
                var swWait = System.Diagnostics.Stopwatch.StartNew();
                while (buf.WindowsWritten <= writtenBefore && swWait.ElapsedMilliseconds < 1500)
                {
                    System.Threading.Thread.Sleep(15);
                }
                string fp = buf.FilePath;
                bool found = false, hasBom = false, detectsHud = true;
                int preCount = 0;
                if (File.Exists(fp))
                {
                    byte[] raw = ReadAllBytesShared(fp);
                    hasBom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                    foreach (var ln in System.Text.Encoding.UTF8.GetString(raw).Split('\n'))
                    {
                        if (string.IsNullOrWhiteSpace(ln)) continue;
                        using var doc = JsonDocument.Parse(ln);
                        if (doc.RootElement.TryGetProperty("marker_id", out var mk) && mk.GetString() == markerId)
                        {
                            found = true;
                            detectsHud = doc.RootElement.TryGetProperty("detects_client_hud_color", out var dh) && dh.GetBoolean();
                            preCount = doc.RootElement.TryGetProperty("pre_count", out var pc) ? pc.GetInt32() : 0;
                        }
                    }
                }
                bool pass = triggered && found && preCount > 0 && !hasBom && !detectsHud && buf.WriteErrors == 0;
                string s = $"triggered={triggered} found={found} preCount={preCount} hasBom={hasBom} detectsHud={detectsHud} writeErr={buf.WriteErrors}";
                RecordPh(step.Id, pass, s, now, new { file = Path.GetFileName(fp), triggered, found, pre_count = preCount, has_bom = hasBom, detects_client_hud_color = detectsHud, write_errors = buf.WriteErrors });
                CompleteScenario(pass, s, now);
                break;
            }
        }
    }

    private static byte[] ReadAllBytesShared(string path)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var ms = new MemoryStream();
        fs.CopyTo(ms);
        return ms.ToArray();
    }

    private static float NormalizeDeg180(float angle)
    {
        float a = angle % 360f;
        if (a > 180f) a -= 360f;
        if (a < -180f) a += 360f;
        return a;
    }
}
