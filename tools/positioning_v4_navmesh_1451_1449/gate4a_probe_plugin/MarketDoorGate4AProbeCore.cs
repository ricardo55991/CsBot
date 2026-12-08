using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CsBotManager;
using CsBotManager.PositioningV4.CtFullTeam;

namespace MarketDoorGate4AProbePlugin;

public sealed record Gate4AProfileSpec(
    string ProfileId,
    int Repetition,
    float StartX, float StartY, float StartZ,
    float StartYawDeg,
    float NominalSpeedU,
    bool SimulateDecelIntro,
    bool SimulateLateralCorrectionIntro,
    bool RequireContinuityTo1531);

public sealed record Gate4APawnSample(
    int Tick,
    int Slot,
    string MapId,
    int ActiveCtCount,
    double PosX, double PosY, double PosZ,
    double VelX, double VelY, double VelZ,
    double YawDeg,
    bool OnGround,
    bool IsDucking,
    int CurrentNavAreaId);

public sealed record Gate4ATickOutput(
    bool ApplySteering,
    double SteeringTargetX,
    double SteeringTargetY,
    double SteeringTargetZ,
    double TargetSpeedU,
    bool RunFinished,
    string RunClassification,
    string Reason);

public enum Gate4ASessionState
{
    OFF,
    ARMED,
    PREPARING,
    RUN_STARTED,
    FINALIZED,
    KILLED
}

/// <summary>
/// Core determinístico do plugin auxiliar do Gate 4A (Market Door Physical Probe).
/// - Default OFF;
/// - Restrito a de_mirage, 1 CT e Market Door PortalChain (1451->1449->1448->1445->1446 + continuidade 1531);
/// - Invoca exclusivamente o controlador real PositioningV4CtLocalEdgeTraversalController.EvaluateStep da CsBotManager.dll;
/// - Nunca replica FSM, nunca gera steering próprio, nunca altera EdgeState, nunca avança waypoint manualmente,
///   nunca teleporta após RUN_STARTED e nunca descarta falhas do denominador.
/// </summary>
public sealed class MarketDoorGate4AProbeCore
{
    public const string RequiredMapId = "de_mirage";
    public const int RequiredCtCount = 1;
    public const int MaxRunTicks = 320; // 5.0s @ 64Hz (bem abaixo de 18.0s e acima de 2.5s timeout local)
    public const double Continuity1531RadiusU = 68.0;

    private readonly string _outDir;
    private readonly PositioningV4CtEdgeProfileRegistry _registry;
    private readonly PositioningV4CtPortalChainProfile _chain;
    private readonly CtCertifiedPhaseRoute _marketDoorRoute;
    private readonly List<Gate4AProfileSpec> _profiles;

    private PositioningV4CtLocalEdgeTraversalController _controller = new();
    private int _profileIndex = -1;
    private int _currentWpIndex = 0;
    private int _runCounter = 0;
    private string _currentRunId = string.Empty;
    private int _runStartTick = -1;
    private int _lastTickSeen = -1;
    private int _previousNavArea = -1;
    private double _startZ = -164.0;
    private bool _portalChainConfirmedInRun = false;
    private bool _continuity1531Reached = false;
    private bool _structuralViolationInRun = false;
    private string _structuralViolationReason = string.Empty;
    private readonly List<int> _observedAreasInRun = new();
    private readonly HashSet<string> _seenRunIds = new();
    private readonly List<string> _tickBuffer = new();
    private readonly List<Dictionary<string, object?>> _completedRuns = new();

    public Gate4ASessionState State { get; private set; } = Gate4ASessionState.OFF;
    public bool IsDefaultOffVerified => true;
    public bool TeleportAllowedNow => State == Gate4ASessionState.PREPARING;
    public bool KillSwitchTriggered { get; private set; }
    public int TotalAttempted { get; private set; }
    public int ValidAttempts { get; private set; }
    public int InfrastructureAborts { get; private set; }
    public int StructuralFailures { get; private set; }
    public int InvalidEvidenceAfterStart { get; private set; }
    public int Successes { get; private set; }
    public int FlushCount { get; private set; }
    public int BufferedTickCount => _tickBuffer.Count;
    public int CurrentProfileIndex => _profileIndex;
    public int TotalProfiles => _profiles.Count;
    public Gate4AProfileSpec? CurrentProfile => (_profileIndex >= 0 && _profileIndex < _profiles.Count) ? _profiles[_profileIndex] : null;
    public IReadOnlyList<Dictionary<string, object?>> CompletedRuns => _completedRuns;

    public MarketDoorGate4AProbeCore(string outDir, IEnumerable<Gate4AProfileSpec>? customProfiles = null)
    {
        _outDir = outDir ?? throw new ArgumentNullException(nameof(outDir));
        _registry = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        _chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        _marketDoorRoute = BuildCanonicalMarketDoorRoute(_chain);
        _profiles = customProfiles != null ? customProfiles.ToList() : BuildCanonical22Profiles();
    }

    public static CtCertifiedPhaseRoute BuildCanonicalMarketDoorRoute(PositioningV4CtPortalChainProfile chain) =>
        new(
            "gate4a_market_door_continuity_1531",
            "B",
            "gate4a_market_door_1451_1446_1531_v1",
            new[] { 1535, 1451, 1449, 1448, 1445, 1446, 1531 },
            new[] { "1535->1451", "1451->1449", "1449->1448", "1448->1445", "1445->1446", "1446->1531" },
            new[]
            {
                new CtRouteWaypoint(chain.ExitTarget.X, chain.ExitTarget.Y, chain.ExitTarget.Z, chain.AnchorExitArea, true, false, chain.EntryArea, chain.ProfileKey, true),
                new CtRouteWaypoint(-1720f, -640f, -164f, 1531, false, true, 1446, null, false),
            },
            1, 220.0, 2.5, 18.0);

    public static List<Gate4AProfileSpec> BuildCanonical22Profiles()
    {
        var specs = new List<Gate4AProfileSpec>();
        var templates = new (string Id, float X, float Y, float Z, float Yaw, float Speed, bool Decel, bool LatCorr)[]
        {
            ("01_central_1535_to_1451", -1614f, -755f, -164f, 90f, 225f, false, false),
            ("02_lateral_left", -1622f, -735f, -164f, 95f, 220f, false, false),
            ("03_lateral_center", -1614f, -735f, -164f, 95f, 220f, false, false),
            ("04_lateral_right", -1606f, -735f, -164f, 100f, 220f, false, false),
            ("05_low_speed_110_140", -1614f, -735f, -164f, 95f, 128f, false, false),
            ("06_nominal_speed_215_250", -1614f, -735f, -164f, 95f, 232f, false, false),
            ("07_yaw_minus_15", -1614f, -735f, -164f, 80f, 220f, false, false),
            ("08_yaw_plus_15", -1614f, -735f, -164f, 110f, 220f, false, false),
            ("09_post_deceleration", -1614f, -745f, -164f, 95f, 215f, true, false),
            ("10_post_lateral_steering_correction", -1604f, -740f, -164f, 105f, 220f, false, true),
            ("11_continuity_1446_to_1531", -1614f, -740f, -164f, 95f, 225f, false, false),
        };
        for (int rep = 1; rep <= 2; rep++)
        {
            foreach (var t in templates)
            {
                specs.Add(new Gate4AProfileSpec(t.Id, rep, t.X, t.Y, t.Z, t.Yaw, t.Speed, t.Decel, t.LatCorr, true));
            }
        }
        return specs;
    }

    public bool Arm(string mapId, int activeCtCount, out string reason)
    {
        if (KillSwitchTriggered) { reason = "KILL_SWITCH_ACTIVE"; return false; }
        if (!string.Equals(mapId, RequiredMapId, StringComparison.OrdinalIgnoreCase))
        {
            reason = $"MAP_NOT_AUTHORIZED:{mapId}";
            return false;
        }
        if (activeCtCount != RequiredCtCount)
        {
            reason = $"CT_COUNT_NOT_AUTHORIZED:{activeCtCount}";
            return false;
        }
        Directory.CreateDirectory(_outDir);
        State = Gate4ASessionState.ARMED;
        _profileIndex = 0;
        reason = "ARMED_OK";
        return true;
    }

    public bool BeginPrepare(out string reason)
    {
        if (State != Gate4ASessionState.ARMED) { reason = $"INVALID_STATE_FOR_PREPARE:{State}"; return false; }
        if (_profileIndex < 0 || _profileIndex >= _profiles.Count) { reason = "NO_MORE_PROFILES"; return false; }
        State = Gate4ASessionState.PREPARING;
        reason = "PREPARING_OK";
        return true;
    }

    public bool StartRun(int startTick, double startZ, string mapId, int activeCtCount, out string reason)
    {
        if (KillSwitchTriggered) { reason = "KILL_SWITCH_ACTIVE"; return false; }
        if (State == Gate4ASessionState.RUN_STARTED) { reason = "DUPLICATE_START_REJECTED"; return false; }
        if (State != Gate4ASessionState.PREPARING && State != Gate4ASessionState.ARMED)
        {
            reason = $"START_WITHOUT_ARM_REJECTED:{State}";
            return false;
        }
        if (!string.Equals(mapId, RequiredMapId, StringComparison.OrdinalIgnoreCase))
        {
            RecordInfrastructureAbort($"MAP_MISMATCH:{mapId}");
            reason = $"MAP_MISMATCH:{mapId}";
            return false;
        }
        if (activeCtCount != RequiredCtCount)
        {
            RecordInfrastructureAbort($"CT_COUNT_MISMATCH:{activeCtCount}");
            reason = $"CT_COUNT_MISMATCH:{activeCtCount}";
            return false;
        }
        if (_profileIndex < 0 || _profileIndex >= _profiles.Count)
        {
            reason = "NO_PROFILE_AVAILABLE";
            return false;
        }

        _runCounter++;
        string rid = $"gate4a_r{_runCounter:D3}_{_profiles[_profileIndex].ProfileId}_rep{_profiles[_profileIndex].Repetition}";
        if (!_seenRunIds.Add(rid))
        {
            reason = $"DUPLICATE_RUN_ID:{rid}";
            return false;
        }

        _currentRunId = rid;
        _controller = new PositioningV4CtLocalEdgeTraversalController();
        _currentWpIndex = 0;
        _runStartTick = startTick;
        _lastTickSeen = startTick - 1;
        _previousNavArea = -1;
        _startZ = startZ;
        _portalChainConfirmedInRun = false;
        _continuity1531Reached = false;
        _structuralViolationInRun = false;
        _structuralViolationReason = string.Empty;
        _observedAreasInRun.Clear();
        _tickBuffer.Clear();

        TotalAttempted++;
        ValidAttempts++;
        State = Gate4ASessionState.RUN_STARTED;
        reason = "RUN_STARTED_OK";
        return true;
    }

    public bool AbortRun(string abortReason, out string classification)
    {
        if (State == Gate4ASessionState.RUN_STARTED)
        {
            // Errata 5: após RUN_STARTED, falha de infra/evidência vira INVALID_EVIDENCE_AFTER_START (nunca apagada!)
            InvalidEvidenceAfterStart++;
            classification = "INVALID_EVIDENCE_AFTER_START";
            CompleteAndFlushRun(classification, abortReason, _lastTickSeen);
            State = Gate4ASessionState.ARMED;
            return true;
        }
        if (State == Gate4ASessionState.PREPARING || State == Gate4ASessionState.ARMED)
        {
            RecordInfrastructureAbort(abortReason);
            classification = "INFRASTRUCTURE_ABORT";
            State = Gate4ASessionState.ARMED;
            return true;
        }
        classification = "NO_ACTIVE_RUN";
        return false;
    }

    public bool NextProfile(out string reason)
    {
        if (State == Gate4ASessionState.RUN_STARTED) { reason = "CANNOT_ADVANCE_DURING_RUN"; return false; }
        if (State != Gate4ASessionState.ARMED) { reason = $"INVALID_STATE:{State}"; return false; }
        _profileIndex++;
        if (_profileIndex >= _profiles.Count)
        {
            reason = "ALL_PROFILES_COMPLETE";
            return false;
        }
        reason = "NEXT_PROFILE_READY";
        return true;
    }

    public void TriggerKillSwitch(string reason)
    {
        KillSwitchTriggered = true;
        if (State == Gate4ASessionState.RUN_STARTED)
        {
            AbortRun($"KILL_SWITCH:{reason}", out _);
        }
        State = Gate4ASessionState.KILLED;
    }

    public bool FinalizeSession(out string reason)
    {
        if (State == Gate4ASessionState.RUN_STARTED)
        {
            AbortRun("FINALIZE_WHILE_RUNNING", out _);
        }
        FlushTickBuffer();
        State = Gate4ASessionState.FINALIZED;
        reason = "FINALIZED_OK";
        return true;
    }

    public Gate4ATickOutput Tick(Gate4APawnSample sample)
    {
        if (KillSwitchTriggered || State != Gate4ASessionState.RUN_STARTED)
            return new(false, 0, 0, 0, 0, false, "NOT_RUNNING", $"STATE_{State}");

        // Guardas de integridade durante RUN_STARTED
        if (!string.Equals(sample.MapId, RequiredMapId, StringComparison.OrdinalIgnoreCase) || sample.ActiveCtCount != RequiredCtCount)
        {
            AbortRun($"SCOPE_VIOLATION_MID_RUN:map={sample.MapId},ct={sample.ActiveCtCount}", out string cls);
            return new(false, 0, 0, 0, 0, true, cls, "SCOPE_VIOLATION_MID_RUN");
        }
        if (sample.Tick <= _lastTickSeen)
        {
            AbortRun($"NON_MONOTONIC_TICK:{sample.Tick}<={_lastTickSeen}", out string cls);
            return new(false, 0, 0, 0, 0, true, cls, "NON_MONOTONIC_TICK");
        }
        _lastTickSeen = sample.Tick;

        var prof = _profiles[_profileIndex];
        double speed2D = Math.Sqrt(sample.VelX * sample.VelX + sample.VelY * sample.VelY);
        double elapsedTotal = (sample.Tick - _runStartTick) / 64.0;
        double remainingDeadline = Math.Max(0.0, 18.0 - elapsedTotal);

        // Invocar EXCLUSIVAMENTE o controlador real da CsBotManager.dll (sem replicar FSM, sem alterar estado!)
        int wpBefore = _currentWpIndex;
        var dec = _controller.EvaluateStep(
            slot: sample.Slot,
            planHash: _currentRunId,
            activeRoute: _marketDoorRoute,
            alternativeRoute: null,
            registry: _registry,
            mapId: PositioningV4CtEdgeProfileRegistry.MirageMapId,
            navMeshSha256: PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            evidenceDigest: PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            tick: sample.Tick,
            curX: sample.PosX,
            curY: sample.PosY,
            curZ: sample.PosZ,
            currentNavAreaId: sample.CurrentNavAreaId,
            speed2D: speed2D,
            remainingDeadlineSeconds: remainingDeadline,
            waypointIndex: ref _currentWpIndex);

        var st = _controller.GetSlotState(sample.Slot);
        double elapsedLocal = st != null ? (sample.Tick - st.EdgeEnteredTick) / 64.0 : 0.0;
        double distToAnchor = Math.Sqrt(
            (_chain.ExitTarget.X - sample.PosX) * (_chain.ExitTarget.X - sample.PosX) +
            (_chain.ExitTarget.Y - sample.PosY) * (_chain.ExitTarget.Y - sample.PosY));
        double maxObs = st != null && !double.IsInfinity(st.MaxSignedDistObserved) ? st.MaxSignedDistObserved : dec.SignedPortalDist;
        double backtrack = maxObs > 0.0 ? Math.Max(0.0, maxObs - dec.SignedPortalDist) : 0.0;
        int highestIdx = st?.HighestChainSeqIndexObserved ?? -1;
        int expectedIdx = Math.Clamp(highestIdx + 1, 0, _chain.AllowedAreaSequence.Count - 1);

        // Detecção real de jump/crouch (nunca ocultar!)
        bool jumpDetected = (!sample.OnGround && sample.VelZ > 65.0) || ((sample.PosZ - _startZ) > 14.0);
        bool crouchDetected = sample.IsDucking;

        if (sample.CurrentNavAreaId > 0 && (_observedAreasInRun.Count == 0 || _observedAreasInRun[^1] != sample.CurrentNavAreaId))
            _observedAreasInRun.Add(sample.CurrentNavAreaId);

        // Registrar todos os 27 campos obrigatórios por tick
        var tickRec = new Dictionary<string, object?>
        {
            ["run_id"] = _currentRunId,
            ["tick"] = sample.Tick,
            ["slot"] = sample.Slot,
            ["position"] = new[] { Math.Round(sample.PosX, 2), Math.Round(sample.PosY, 2), Math.Round(sample.PosZ, 2) },
            ["velocity"] = new[] { Math.Round(sample.VelX, 2), Math.Round(sample.VelY, 2), Math.Round(sample.VelZ, 2) },
            ["speed_2d"] = Math.Round(speed2D, 2),
            ["yaw"] = Math.Round(sample.YawDeg, 2),
            ["current_nav_area"] = sample.CurrentNavAreaId,
            ["previous_nav_area"] = _previousNavArea,
            ["expected_chain_index"] = expectedIdx,
            ["highest_chain_index"] = highestIdx,
            ["PortalPlaneCrossed"] = st?.PortalPlaneCrossed ?? false,
            ["PendingOffChainDeviation"] = st?.PendingOffChainDeviation ?? false,
            ["signed_progress"] = Math.Round(dec.SignedPortalDist, 3),
            ["lateral_offset"] = Math.Round(dec.LateralOffset, 3),
            ["backtrack"] = Math.Round(backtrack, 3),
            ["distance_to_anchor"] = Math.Round(distToAnchor, 2),
            ["steering_target"] = new[] { Math.Round(dec.SteeringTarget.X, 2), Math.Round(dec.SteeringTarget.Y, 2), Math.Round(dec.SteeringTarget.Z, 2) },
            ["fsm_state"] = st?.PortalChainState.ToString() ?? "NONE",
            ["LocalRecoveryStep"] = st?.LocalRecoveryStep ?? 0,
            ["reason"] = dec.Reason,
            ["waypoint_index"] = _currentWpIndex,
            ["elapsed_local"] = Math.Round(elapsedLocal, 4),
            ["elapsed_total"] = Math.Round(elapsedTotal, 4),
            ["jump_detected"] = jumpDetected,
            ["crouch_detected"] = crouchDetected,
            ["edge_state"] = dec.EdgeState.ToString(),
        };
        _tickBuffer.Add(JsonSerializer.Serialize(tickRec));
        _previousNavArea = sample.CurrentNavAreaId;

        // Auditoria de violações estruturais em tempo real (nunca descartar nem mascarar!)
        if (!_structuralViolationInRun)
        {
            if (sample.CurrentNavAreaId == 1435 || sample.CurrentNavAreaId == 1459)
                MarkStructuralFailure($"OFF_CHAIN_AREA_{sample.CurrentNavAreaId}");
            else if (jumpDetected)
                MarkStructuralFailure("JUMP_DETECTED");
            else if (crouchDetected)
                MarkStructuralFailure("CROUCH_DETECTED");
            else if (Math.Abs(dec.SteeringTarget.X - (-1614.0)) < 0.5 && Math.Abs(dec.SteeringTarget.Y - (-620.0)) < 0.5)
                MarkStructuralFailure("LEGACY_EXIT_TARGET_STEERING");
            else if (dec.EdgeState == CtLocalEdgeState.EDGE_CONFIRMED && wpBefore == 0 && sample.CurrentNavAreaId != 1446)
                MarkStructuralFailure($"CONFIRMED_OUTSIDE_1446:{sample.CurrentNavAreaId}");
            else if (dec.EdgeFailed)
                MarkStructuralFailure($"EDGE_FAILED:{dec.Reason}");
        }

        if (dec.EdgeState == CtLocalEdgeState.EDGE_CONFIRMED && wpBefore == 0 && sample.CurrentNavAreaId == 1446)
            _portalChainConfirmedInRun = true;

        // Verificar continuidade natural 1446 -> 1531 após confirmação da PortalChain
        if (_portalChainConfirmedInRun)
        {
            var wp1531 = _marketDoorRoute.Waypoints[1];
            double dist1531 = Math.Sqrt((wp1531.X - sample.PosX) * (wp1531.X - sample.PosX) + (wp1531.Y - sample.PosY) * (wp1531.Y - sample.PosY));
            if (sample.CurrentNavAreaId == 1531 || dist1531 <= Continuity1531RadiusU)
                _continuity1531Reached = true;
        }

        int runTicks = sample.Tick - _runStartTick;
        bool timedOut = runTicks >= MaxRunTicks;
        bool doneSuccess = _portalChainConfirmedInRun && (!prof.RequireContinuityTo1531 || _continuity1531Reached) && !_structuralViolationInRun;

        if (_structuralViolationInRun || timedOut || doneSuccess)
        {
            string finalCls;
            string finalReason;
            if (_structuralViolationInRun)
            {
                StructuralFailures++;
                finalCls = "STRUCTURAL_FAILURE";
                finalReason = _structuralViolationReason;
            }
            else if (timedOut)
            {
                StructuralFailures++;
                finalCls = "STRUCTURAL_FAILURE";
                finalReason = _portalChainConfirmedInRun ? "CONTINUITY_1531_TIMEOUT" : "PORTAL_CHAIN_RUN_TIMEOUT";
            }
            else
            {
                Successes++;
                finalCls = "SUCCESS";
                finalReason = "CONFIRMED_1446_AND_CONTINUITY_1531";
            }

            bool flushed = CompleteAndFlushRun(finalCls, finalReason, sample.Tick);
            if (!flushed)
            {
                // Se falhar flush após RUN_STARTED -> INVALID_EVIDENCE_AFTER_START!
                if (finalCls == "SUCCESS") Successes--;
                else if (finalCls == "STRUCTURAL_FAILURE") StructuralFailures--;
                InvalidEvidenceAfterStart++;
                State = Gate4ASessionState.ARMED;
                return new(false, 0, 0, 0, 0, true, "INVALID_EVIDENCE_AFTER_START", "TELEMETRY_FLUSH_FAILED");
            }
            State = Gate4ASessionState.ARMED;
            return new(false, dec.SteeringTarget.X, dec.SteeringTarget.Y, dec.SteeringTarget.Z, 0, true, finalCls, finalReason);
        }

        // Velocidade controlada do perfil (apenas perfil de aproximação, direção 100% do SteeringTarget do controlador!)
        double targetSpeed = prof.NominalSpeedU;
        if (prof.SimulateDecelIntro && runTicks < 12)
            targetSpeed = Math.Max(120.0, prof.NominalSpeedU * 0.65);

        return new(true, dec.SteeringTarget.X, dec.SteeringTarget.Y, dec.SteeringTarget.Z, targetSpeed, false, "RUNNING", dec.Reason);
    }

    private void MarkStructuralFailure(string reason)
    {
        _structuralViolationInRun = true;
        _structuralViolationReason = reason;
    }

    private void RecordInfrastructureAbort(string reason)
    {
        TotalAttempted++;
        InfrastructureAborts++;
        var rec = new Dictionary<string, object?>
        {
            ["run_id"] = $"infra_abort_{TotalAttempted:D3}",
            ["profile_id"] = CurrentProfile?.ProfileId ?? "NONE",
            ["classification"] = "INFRASTRUCTURE_ABORT",
            ["reason"] = reason,
            ["tick_start"] = -1,
            ["tick_end"] = -1,
        };
        _completedRuns.Add(rec);
        try
        {
            Directory.CreateDirectory(_outDir);
            File.AppendAllText(Path.Combine(_outDir, "market_door_runs.jsonl"), JsonSerializer.Serialize(rec) + "\n");
        }
        catch { /* tracked in caller */ }
    }

    private bool CompleteAndFlushRun(string classification, string reason, int endTick)
    {
        var prof = CurrentProfile;
        var expectedSlivers = new[] { 1449, 1448, 1445 };
        var unobserved = expectedSlivers.Where(a => !_observedAreasInRun.Contains(a)).ToArray();
        var rec = new Dictionary<string, object?>
        {
            ["run_id"] = _currentRunId,
            ["profile_id"] = prof?.ProfileId ?? "NONE",
            ["repetition"] = prof?.Repetition ?? 0,
            ["start_pos"] = prof != null ? new[] { prof.StartX, prof.StartY, prof.StartZ } : null,
            ["tick_start"] = _runStartTick,
            ["tick_end"] = endTick,
            ["elapsed_s"] = Math.Round(Math.Max(0, endTick - _runStartTick) / 64.0, 4),
            ["observed_areas"] = _observedAreasInRun.ToArray(),
            ["unobserved_intermediate_areas"] = unobserved,
            ["confirmed_in_1446"] = _portalChainConfirmedInRun,
            ["continuity_1531_reached"] = _continuity1531Reached,
            ["classification"] = classification,
            ["reason"] = reason,
        };
        _completedRuns.Add(rec);
        try
        {
            bool okTicks = FlushTickBuffer();
            if (!okTicks) return false;
            File.AppendAllText(Path.Combine(_outDir, "market_door_runs.jsonl"), JsonSerializer.Serialize(rec) + "\n");
            return true;
        }
        catch
        {
            return false;
        }
    }

    public bool FlushTickBuffer()
    {
        if (_tickBuffer.Count == 0) return true;
        try
        {
            Directory.CreateDirectory(_outDir);
            File.AppendAllLines(Path.Combine(_outDir, "portal_chain_tick_trace.jsonl"), _tickBuffer);
            _tickBuffer.Clear();
            FlushCount++;
            return true;
        }
        catch
        {
            return false;
        }
    }
}
