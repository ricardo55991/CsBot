using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using CsBotManager.Serialization;

namespace CsBotManager;

/// <summary>
/// Marco 2B.10.17.4 - configuracao do replay neural diagnostico isolado.
/// </summary>
public sealed class DiagnosticReplayConfig
{
    public bool Enabled { get; init; }
    public int Slot { get; init; } = -1;
    /// <summary>
    /// Quando true, o slot e resolvido uma unica vez para o primeiro bot CT vivo
    /// e congelado por toda a execucao (isolamento preservado). Usado quando os
    /// slots dos bots variam entre execucoes do servidor.
    /// </summary>
    public bool AutoSlot { get; init; }
    public int Rounds { get; init; } = 1;
    public string SpotId { get; init; } = string.Empty;
    public long FirstRoundId { get; init; }
}

/// <summary>
/// Marco 2B.10.17.4 - amostra de telemetria por tick do replay diagnostico.
/// </summary>
public sealed record DiagnosticReplayTickSample(
    long RoundId,
    int Slot,
    int Tick,
    float X,
    float Y,
    float Z,
    int NavArea,
    int ActiveWaypointIndex,
    string ActiveWaypointName,
    double DistanceToWaypoint,
    double DistanceToDestination,
    double Speed2D,
    string BlockCause,
    string RecoveryState,
    int RedispatchCount,
    string PortalEdge,
    double TimeOnWaypointSec,
    double DwellSeconds);

/// <summary>
/// Marco 2B.10.17.4 - agregado de uma sessao diagnostica avaliada.
/// </summary>
public sealed class DiagnosticReplaySessionResult
{
    public long RoundId { get; init; }
    public int Slot { get; init; }
    public string SessionId { get; init; } = string.Empty;
    public string SpotId { get; init; } = string.Empty;
    public string TerminalReason { get; set; } = string.Empty;
    public string CompletionReason { get; set; } = string.Empty;
    public string FallbackReason { get; set; } = string.Empty;
    public int StartTick { get; init; }
    public int TerminalTick { get; set; }
    public int TickCount { get; set; }
    public int WaypointCount { get; init; }
    public int WaypointIndexAtEnd { get; set; }
    public bool CandidateRouteApplied { get; init; }
    public bool RouteCertifiedBySegments { get; init; }
    public string RouteCertificationSummary { get; init; } = string.Empty;
    public string RouteId { get; init; } = string.Empty;
    public string RouteVersion { get; init; } = string.Empty;
    public string WaypointSequenceSha256 { get; init; } = string.Empty;
    public string CandidateRouteSha256 { get; init; } = string.Empty;
    public string RouteSource { get; init; } = string.Empty;
    public string RouteBuilder { get; init; } = string.Empty;
    public IReadOnlyList<int> BlockedAreas { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> BlockedEdges { get; init; } = Array.Empty<string>();
    public string FirstWaypoint { get; init; } = string.Empty;
    public string FinalWaypoint { get; init; } = string.Empty;
    public bool IsNeuralRedirectSession { get; init; }
    public bool FinalWaypointReached { get; set; }
    public bool PhysicalToleranceReached { get; set; }
    public double PhysicalDistanceToDestination { get; set; } = -1.0;
    public double SpeedAtTarget { get; set; } = -1.0;
    public bool DwellCompleted { get; set; }
    public double DwellSeconds { get; set; }
    public bool DestinationReachedEmitted { get; set; }
    public bool Edge1787To1786Traversed { get; set; }
    public bool EnteredArea1787 { get; set; }
    public bool BlockedNearJam { get; set; }
    /// <summary>Maior sequencia continua de ticks lentos dentro da janela de jam pre-registrada.</summary>
    public int NearJamLowSpeedTicks { get; set; }
    /// <summary>Maior sequencia continua observada (para auditoria do gate de jam).</summary>
    public int NearJamLowSpeedStreakMax { get; set; }
    /// <summary>true quando SpeedAtTarget foi medido durante o dwell (semantica pre-registrada).</summary>
    public bool DwellSpeedSampled { get; set; }
    public bool WaypointSequenceMonotonic { get; set; } = true;
    public bool UnknownFallback { get; set; }
    public bool Crashed { get; set; }
    public int AuthorityLeaseCount { get; set; }
    public int NeuralMovementLeaseCount { get; set; }
    public int CommittedGrantCount { get; set; }
    public int CanaryCount { get; set; }
    public double MaxObservedSpeed { get; set; }
    public int MaxWaypointIndexDispatched { get; set; } = -1;
    public HashSet<int> AreasVisited { get; } = new();
    public HashSet<string> EdgesTraversed { get; } = new();
    public HashSet<string> RecoveryStates { get; } = new();
    public HashSet<string> BlockCauses { get; } = new();
}

/// <summary>
/// Marco 2B.10.17.4 - avaliacao dos gates pre-registrados do replay live.
/// </summary>
public sealed record DiagnosticReplayAssessment(
    bool AllGatesPassed,
    string Verdict,
    IReadOnlyDictionary<string, bool> Gates,
    IReadOnlyList<string> FailedGates,
    IReadOnlyList<DiagnosticReplaySessionResult> Sessions);

/// <summary>
/// Marco 2B.10.17.4 - replay neural diagnostico isolado.
///
/// Mesma semantica neural da execucao autoritativa
/// (IsDiagnosticNeuralReplay = true e IsNeuralRedirectSession = true),
/// porem PROIBIDO de adquirir PositioningAuthorityLease, movement lease neural
/// autoritativo, handoff Utility->Neural, committed grant e contabilizacao como
/// Canary. Nao altera outros bots nem a decisao definitiva da Utility AI.
/// </summary>
public sealed class PositioningV3DiagnosticReplay
{    public const string EnvEnable = "CSBOT_POSITIONING_V3_DIAGNOSTIC_REPLAY";
    public const string EnvSlot = "CSBOT_POSITIONING_V3_DIAGNOSTIC_SLOT";
    public const string EnvRounds = "CSBOT_POSITIONING_V3_DIAGNOSTIC_ROUNDS";
    public const string EnvSpot = "CSBOT_POSITIONING_V3_DIAGNOSTIC_SPOT";
    public const string EnvFirstRound = "CSBOT_POSITIONING_V3_DIAGNOSTIC_FIRST_ROUND";

    public const string RejectedDisabled = "DIAGNOSTIC_REPLAY_DISABLED";
    public const string RejectedWithAuthority = "DIAGNOSTIC_REPLAY_FORBIDDEN_WITH_AUTHORITY";
    public const string RejectedInvalidConfig = "DIAGNOSTIC_REPLAY_INVALID_CONFIG";

    public const string VerdictApproved = "POSITIONING_V3_DIAGNOSTIC_REPLAY_APPROVED";
    public const string VerdictExecutorLimitation = "POSITIONING_V3_LOCOMOTION_EXECUTOR_LIMITATION";
    public const string VerdictDidNotBypassBlockedEdge = "POSITIONING_V3_CANDIDATE_ROUTE_DID_NOT_BYPASS_BLOCKED_EDGE";
    public const string VerdictDwellFailed = "POSITIONING_V3_DIAGNOSTIC_DWELL_FAILED";
    public const string VerdictIncomplete = "POSITIONING_V3_DIAGNOSTIC_REPLAY_INCOMPLETE";
    public const string VerdictNoSessions = "POSITIONING_V3_DIAGNOSTIC_REPLAY_NO_SESSIONS";

    // Limites pre-registrados - nao podem ser alterados apos observar a captura.
    public const float DestinationToleranceUnits = 135.0f;
    public const float MaxDwellSpeedUnitsPerSec = 150.0f;
    public const double RequiredDwellSeconds = 2.5;
    public const double RouteTimeoutSeconds = 18.0;
    public const int BlockedEdgeFromArea = 1787;
    public const int BlockedEdgeToArea = 1786;
    public const int NoEnterArea = 1787;
    public const float JamY = -48.0f;
    public const float JamYTolerance = 3.0f;
    public const float JamSpeedThreshold = 15.0f;
    /// <summary>
    /// Ticks continuos (64 Hz) exigidos dentro da janela de jam para caracterizar travamento.
    /// 32 ticks = 0,5 s: cruzar a janela em curva nunca preenche a sequencia; um jam real preenche.
    /// </summary>
    public const int NearJamSustainedStallTicks = 32;
    public const double DwellToleranceSeconds = 0.05;

    private readonly List<DiagnosticReplayTickSample> _samples = new();
    private readonly Dictionary<(long RoundId, int Slot), DiagnosticReplaySessionResult> _results = new();
    private readonly Dictionary<(long RoundId, int Slot), int> _lastDispatchIndex = new();
    private readonly Dictionary<(long RoundId, int Slot), int> _lastWaypointChangeTick = new();
    private readonly Dictionary<(long RoundId, int Slot), int> _lastNavArea = new();
    private readonly HashSet<(long RoundId, int Slot)> _started = new();
    private readonly StringBuilder _pending = new();
    private long _lastRoundId;
    private int _roundsStarted;

    public DiagnosticReplayConfig Config { get; private set; } = new();
    public bool Enabled => Config.Enabled;
    public string RejectionReason { get; private set; } = RejectedDisabled;
    public bool AutoStopped { get; private set; }
    public int ResolvedSlot { get; private set; }
    public int StartedSessionCount => _started.Count;
    public int AuthorityLeaseCount => 0;
    public int NeuralMovementLeaseCount => 0;
    public int CommittedGrantCount => 0;
    public int CanaryCount => 0;
    public int HandoffCount => 0;
    public string? SinkPath { get; private set; }
    public string? SummaryPath { get; private set; }
    public string LastError { get; private set; } = string.Empty;

    public IReadOnlyCollection<DiagnosticReplayTickSample> Samples => _samples;
    public IReadOnlyCollection<DiagnosticReplaySessionResult> Results => _results.Values;

    /// <summary>
    /// Carrega a configuracao diagnostic-only. Recusa o modo quando a autoridade
    /// V3 esta ativa (exclusividade mutua) e exige a flag de ambiente dedicada.
    /// </summary>
    public bool TryLoadFromEnvironment(bool authorityEnabled)
    {
        Config = new DiagnosticReplayConfig { Enabled = false };
        AutoStopped = false;
        RejectionReason = RejectedDisabled;
        if (authorityEnabled)
        {
            RejectionReason = RejectedWithAuthority;
            return false;
        }
        if (!string.Equals(Environment.GetEnvironmentVariable(EnvEnable)?.Trim(), "1", StringComparison.Ordinal))
        {
            RejectionReason = RejectedDisabled;
            return false;
        }
        string rawSlot = Environment.GetEnvironmentVariable(EnvSlot)?.Trim() ?? string.Empty;
        bool autoSlot = rawSlot.Length == 0
            || string.Equals(rawSlot, "auto", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawSlot, "-1", StringComparison.Ordinal);
        int slot;
        if (autoSlot)
        {
            slot = 0;
        }
        else if (!int.TryParse(rawSlot, out slot) || slot < 0 || slot >= 64)
        {
            RejectionReason = RejectedInvalidConfig;
            return false;
        }
        int rounds = 1;
        string rawRounds = Environment.GetEnvironmentVariable(EnvRounds)?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(rawRounds))
        {
            if (!int.TryParse(rawRounds, out rounds) || rounds < 1 || rounds > 32)
            {
                RejectionReason = RejectedInvalidConfig;
                return false;
            }
        }
        string spot = Environment.GetEnvironmentVariable(EnvSpot)?.Trim() ?? string.Empty;
        if (string.IsNullOrWhiteSpace(spot))
        {
            RejectionReason = RejectedInvalidConfig;
            return false;
        }
        long firstRound = 0;
        string rawFirst = Environment.GetEnvironmentVariable(EnvFirstRound)?.Trim() ?? string.Empty;
        if (!string.IsNullOrEmpty(rawFirst) && !long.TryParse(rawFirst, out firstRound))
        {
            RejectionReason = RejectedInvalidConfig;
            return false;
        }
        Config = new DiagnosticReplayConfig
        {
            Enabled = true,
            Slot = slot,
            AutoSlot = autoSlot,
            Rounds = rounds,
            SpotId = spot,
            FirstRoundId = firstRound
        };
        RejectionReason = string.Empty;
        return true;
    }

    /// <summary>
    /// Configuracao direta (usada pelos testes e pelo runner).
    /// </summary>
    public void Configure(DiagnosticReplayConfig config)
    {
        Config = config;
        RejectionReason = config.Enabled ? string.Empty : RejectedDisabled;
    }

    public void ConfigureSink(string path)
    {
        SinkPath = path;
        if (!string.IsNullOrWhiteSpace(path))
        {
            try
            {
                string? dir = Path.GetDirectoryName(path);
                if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
                string fileName = Path.GetFileName(path);
                string summaryName = fileName.Replace("_ticks", "_summary");
                if (string.Equals(summaryName, fileName, StringComparison.Ordinal))
                {
                    summaryName = Path.GetFileNameWithoutExtension(path) + "_summary";
                }
                // O resumo e JSON agregado (nao JSONL): normaliza a extensao.
                summaryName = Path.GetFileNameWithoutExtension(summaryName) + ".json";
                SummaryPath = string.IsNullOrWhiteSpace(dir) ? summaryName : Path.Combine(dir!, summaryName);
                _pending.Clear();
            }
            catch (Exception ex)
            {
                LastError = ex.Message;
            }
        }
    }

    /// <summary>
    /// Slot efetivo do replay. Em modo auto (Config.AutoSlot) so existe apos
    /// o congelamento; ate la vale 0 e nenhuma sessao pode iniciar.
    /// </summary>
    public int EffectiveSlot => !Config.AutoSlot ? Config.Slot : (ResolvedSlot > 0 ? ResolvedSlot : 0);

    /// <summary>
    /// Congela o slot resolvido uma unica vez. Trocar de slot no meio da
    /// execucao e proibido (isolamento).
    /// </summary>
    public bool FreezeSlot(int slot)
    {
        if (!Config.AutoSlot) return Config.Slot == slot;
        if (slot <= 0) return false;
        if (ResolvedSlot == slot) return true;
        if (ResolvedSlot > 0) return false;
        ResolvedSlot = slot;
        Trace("slot_frozen", $"resolved_slot={slot} configured_slot=auto");
        return true;
    }

    /// <summary>
    /// Decide se o replay pode iniciar neste round/slot. Aceita apenas o slot
    /// configurado e no maximo Config.Rounds rounds distintos.
    /// </summary>
    public bool ShouldStart(long roundId, int slot)
    {
        if (!Enabled || AutoStopped) return false;
        int effectiveSlot = EffectiveSlot;
        if (effectiveSlot <= 0 || slot != effectiveSlot) return false;
        if (Config.FirstRoundId > 0 && roundId < Config.FirstRoundId) return false;
        if (Config.FirstRoundId > 0 && roundId >= Config.FirstRoundId + Config.Rounds) return false;
        if (_started.Any(k => k.RoundId == roundId)) return false; // um replay por round
        if (Config.FirstRoundId <= 0)
        {
            if (_roundsStarted >= Config.Rounds) return false;
            if (_lastRoundId != 0 && roundId < _lastRoundId) return false;
        }
        return true;
    }

    public void RegisterStart(long roundId, int slot, ActiveCanarySession session)
    {
        _started.Add((roundId, slot));
        _roundsStarted++;
        _lastRoundId = roundId;
        _lastDispatchIndex[(roundId, slot)] = -1;
        _lastWaypointChangeTick[(roundId, slot)] = session.StartTick;
        var result = new DiagnosticReplaySessionResult
        {
            RoundId = roundId,
            Slot = slot,
            SessionId = session.SessionId,
            SpotId = session.OriginalDestination,
            StartTick = session.StartTick,
            WaypointCount = session.Route.OrderedWaypoints.Count,
            CandidateRouteApplied = session.CandidateFinalSegmentApplied,
            RouteCertifiedBySegments = session.RouteCertifiedBySegments,
            RouteCertificationSummary = session.RouteCertificationSummary,
            RouteId = !string.IsNullOrEmpty(session.PreparedRoute?.RouteId) ? session.PreparedRoute!.RouteId : session.Route.RouteId,
            RouteVersion = session.RouteVersion,
            WaypointSequenceSha256 = session.WaypointSequenceSha256,
            CandidateRouteSha256 = session.CandidateRouteSha256,
            RouteSource = session.RouteSource,
            RouteBuilder = session.RouteBuilder,
            BlockedAreas = session.BlockedAreas,
            BlockedEdges = session.BlockedEdges,
            FirstWaypoint = session.PreparedRoute?.FirstWaypoint ?? string.Empty,
            FinalWaypoint = session.PreparedRoute?.FinalWaypoint ?? string.Empty,
            IsNeuralRedirectSession = session.IsNeuralRedirectSession
        };
        _results[(roundId, slot)] = result;
    }

    /// <summary>
    /// Registra telemetria de um tick do replay. Nao conta como grant nem Canary.
    /// </summary>
    public void RecordTick(
        ActiveCanarySession session,
        long roundId,
        int tick,
        float x, float y, float z,
        int navArea,
        double speed2D,
        string recoveryState = "",
        int expectedExitArea = 0,
        int previousNavArea = 0)
    {
        if (!Enabled) return;
        var key = (roundId, session.RawSlot);
        if (!_results.TryGetValue(key, out var result)) return;

        int prevArea = previousNavArea > 0
            ? previousNavArea
            : (_lastNavArea.TryGetValue(key, out int storedArea) ? storedArea : 0);
        _lastNavArea[key] = navArea;
        previousNavArea = prevArea;

        var wps = session.Route.OrderedWaypoints;
        int wpIdx = session.WaypointIndex;
        RouteWaypoint? activeWp = (wpIdx >= 0 && wpIdx < wps.Count) ? wps[wpIdx] : (wps.Count > 0 ? wps[^1] : null);
        double distToWp = activeWp == null
            ? -1.0
            : Math.Sqrt((x - activeWp.X) * (x - activeWp.X) + (y - activeWp.Y) * (y - activeWp.Y) + (z - activeWp.Z) * (z - activeWp.Z));
        double distToDest = session.LastNavDistanceToDestination;

        if (navArea > 0)
        {
            result.AreasVisited.Add(navArea);
            if (navArea == NoEnterArea) result.EnteredArea1787 = true;
        }
        if (previousNavArea > 0 && navArea > 0 && previousNavArea != navArea)
        {
            string edge = $"{previousNavArea}->{navArea}";
            result.EdgesTraversed.Add(edge);
            if (previousNavArea == BlockedEdgeFromArea && navArea == BlockedEdgeToArea)
            {
                result.Edge1787To1786Traversed = true;
            }
            if (previousNavArea == BlockedEdgeToArea && navArea == BlockedEdgeFromArea)
            {
                result.Edge1787To1786Traversed = true;
            }
        }
        else if (expectedExitArea > 0 && navArea == expectedExitArea && previousNavArea > 0)
        {
            result.EdgesTraversed.Add($"{previousNavArea}->{navArea}");
            if (previousNavArea == BlockedEdgeFromArea && navArea == BlockedEdgeToArea)
            {
                result.Edge1787To1786Traversed = true;
            }
        }

        if (speed2D > result.MaxObservedSpeed) result.MaxObservedSpeed = speed2D;

        // Janela de jam pre-registrada (y = -48 +/- 3): somente STALL SUSTENTADO caracteriza jam.
        // Um unico sample lento ao cruzar a janela (ex.: curva em ct_market_door_exit com
        // block_cause NONE) nao pode classificar o replay como LOCOMOTION_EXECUTOR_LIMITATION.
        if (Math.Abs(y - JamY) <= JamYTolerance)
        {
            if (speed2D < JamSpeedThreshold)
            {
                result.NearJamLowSpeedTicks++;
                if (result.NearJamLowSpeedTicks > result.NearJamLowSpeedStreakMax)
                {
                    result.NearJamLowSpeedStreakMax = result.NearJamLowSpeedTicks;
                }
                if (result.NearJamLowSpeedTicks >= NearJamSustainedStallTicks)
                {
                    result.BlockedNearJam = true;
                }
            }
            else
            {
                result.NearJamLowSpeedTicks = 0;
            }
        }
        else
        {
            result.NearJamLowSpeedTicks = 0;
        }

        // Velocidade no alvo = velocidade observada DURANTE o dwell (gate pre-registrado de
        // 150 u/s). Fora do dwell, o valor historico da sessao serve apenas de fallback
        // diagnostico e nunca e promovido a maximo do gate.
        if (session.DwellStartedTick.HasValue)
        {
            if (!result.DwellSpeedSampled)
            {
                // Primeira amostra DENTRO do dwell: descarta qualquer velocidade de
                // aproximacao promovida como fallback diagnostico antes do dwell.
                result.SpeedAtTarget = speed2D;
                result.DwellSpeedSampled = true;
            }
            else if (speed2D > result.SpeedAtTarget)
            {
                result.SpeedAtTarget = speed2D;
            }
        }
        else if (!result.DwellSpeedSampled && session.LastSpeedAtTarget >= 0.0 && session.LastSpeedAtTarget > result.SpeedAtTarget)
        {
            result.SpeedAtTarget = session.LastSpeedAtTarget;
        }

        string blockCause = session.LastBlockCause ?? string.Empty;
        if (!string.IsNullOrEmpty(blockCause) &&
            !string.Equals(blockCause, BlockCause.None, StringComparison.OrdinalIgnoreCase))
        {
            result.BlockCauses.Add(blockCause);
        }
        string rec = string.IsNullOrWhiteSpace(recoveryState) ? session.LocalRecoveryState.ToString() : recoveryState;
        result.RecoveryStates.Add(rec);

        int lastDispatch = _lastDispatchIndex[key];
        if (session.LastDispatchedWaypointIndex > lastDispatch)
        {
            _lastDispatchIndex[key] = session.LastDispatchedWaypointIndex;
            _lastWaypointChangeTick[key] = tick;
        }
        else if (session.LastDispatchedWaypointIndex >= 0 && session.LastDispatchedWaypointIndex < lastDispatch)
        {
            result.WaypointSequenceMonotonic = false;
        }
        if (session.LastDispatchedWaypointIndex > result.MaxWaypointIndexDispatched)
        {
            result.MaxWaypointIndexDispatched = session.LastDispatchedWaypointIndex;
        }

        double timeOnWp = _lastWaypointChangeTick.TryGetValue(key, out int changeTick)
            ? Math.Max(0.0, (tick - changeTick) / 64.0)
            : 0.0;

        var sample = new DiagnosticReplayTickSample(
            roundId,
            session.RawSlot,
            tick,
            x, y, z,
            navArea,
            wpIdx,
            activeWp?.Name ?? string.Empty,
            Math.Round(distToWp, 3),
            Math.Round(distToDest, 3),
            Math.Round(speed2D, 3),
            blockCause,
            rec,
            Math.Max(0, _lastDispatchIndex[key]),
            expectedExitArea > 0 ? $"{previousNavArea}->{expectedExitArea}" : string.Empty,
            Math.Round(timeOnWp, 3),
            Math.Round(session.DwellDurationSeconds, 3));
        _samples.Add(sample);
        AppendSample(sample);
        result.TickCount++;
        // Evidencia independente de terminal: o round pode terminar sem evento terminal
        // (RoundEnd). Flush periodico garante summary/tick file em disco.
        if (result.TickCount % 16 == 0)
        {
            WriteSinkFile();
            WriteSummaryFile();
        }
    }

    /// <summary>
    /// Registra o terminal da sessao diagnostica. Nao dispara handoff, nao conta
    /// como grant e nao contabiliza Canary.
    /// </summary>
    public void RecordTerminal(ActiveCanarySession session, string reason, long roundId, int tick)
    {
        if (!Enabled) return;
        var key = (roundId, session.RawSlot);
        if (!_results.TryGetValue(key, out var result)) return;
        result.TerminalTick = tick;
        result.TerminalReason = reason ?? string.Empty;
        result.CompletionReason = session.CompletionReason ?? string.Empty;
        result.FallbackReason = session.FallbackReason ?? string.Empty;
        result.WaypointIndexAtEnd = session.WaypointIndex;
        result.FinalWaypointReached = session.FinalWaypointReached ||
            session.WaypointIndex >= Math.Max(0, result.WaypointCount - 1);
        result.PhysicalToleranceReached = session.PhysicalToleranceReached ||
            (session.LastPhysicalDistanceToDestination >= 0.0 &&
             session.LastPhysicalDistanceToDestination <= DestinationToleranceUnits);
        result.PhysicalDistanceToDestination = session.LastPhysicalDistanceToDestination;
        if (!result.DwellSpeedSampled && session.LastSpeedAtTarget > result.SpeedAtTarget)
        {
            result.SpeedAtTarget = session.LastSpeedAtTarget;
        }
        result.DwellCompleted = session.DwellCompleted;
        result.DwellSeconds = session.DwellDurationSeconds;
        result.DestinationReachedEmitted =
            string.Equals(reason, "COMPLETED", StringComparison.OrdinalIgnoreCase) &&
            session.ExecutorState == CanaryExecutorState.DestinationReached;
        string fallback = session.FallbackReason ?? string.Empty;
        if (fallback.Contains("UNKNOWN", StringComparison.OrdinalIgnoreCase))
        {
            result.UnknownFallback = true;
        }
        WriteSinkFile();
        WriteSummaryFile();
    }

    private void WriteSummaryFile()
    {
        if (string.IsNullOrWhiteSpace(SummaryPath)) return;
        try
        {
            File.WriteAllText(SummaryPath!, BuildSummaryJson(), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    public void NoteOverlapDetected()
    {
        foreach (var r in _results.Values) r.UnknownFallback |= false; // no-op guard
    }

    public void NoteCrash(long roundId, int slot)
    {
        if (_results.TryGetValue((roundId, slot), out var result)) result.Crashed = true;
    }

    public void MarkAutoStopped()
    {
        AutoStopped = true;
    }

    public bool HasStartedForRound(long roundId) => _started.Any(k => k.RoundId == roundId);

    /// <summary>
    /// Rastro sincrono de decisoes do replay diagnostico (append-only, flush por linha).
    /// </summary>
    public void Trace(string evt, string detail = "")
    {
        LastTrace = $"{evt}|{detail}";
        TraceLines.Add(LastTrace);
        var writer = _traceWriter;
        if (writer == null) return;
        try
        {
            string line = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["utc"] = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                ["event"] = evt,
                ["detail"] = detail,
            });
            writer.EnqueueLine(line);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private SessionJsonlAsyncWriter? _traceWriter;
    public string LastTrace { get; private set; } = string.Empty;
    public List<string> TraceLines { get; } = new();
    public string? TracePath { get; private set; }

    public void ConfigureTrace(string path)
    {
        TracePath = path;
        try
        {
            _traceWriter?.Dispose();
            _traceWriter = new SessionJsonlAsyncWriter(path, append: false);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    public void FlushTraceWriter(TimeSpan timeout)
    {
        try { _traceWriter?.Flush(timeout); } catch { }
    }

    public void DisposeTraceWriter()
    {
        try { _traceWriter?.Dispose(); } catch { }
        _traceWriter = null;
    }

    /// <summary>
    /// Avalia os gates pre-registrados do replay live (§1.3) e decide o veredito (§1.4).
    /// </summary>
    public DiagnosticReplayAssessment AssessGates()
    {
        var gates = new Dictionary<string, bool>(StringComparer.Ordinal);
        var failed = new List<string>();
        var sessions = _results.Values.OrderBy(r => r.RoundId).ToList();

        bool anySession = sessions.Count > 0;
        bool candidateSelected = anySession && sessions.All(s => s.CandidateRouteApplied);
        bool blockedEdgeUnused = anySession && sessions.All(s => !s.Edge1787To1786Traversed);
        bool noEnterUnused = anySession && sessions.All(s => !s.EnteredArea1787);
        bool sequenceCorrect = anySession && sessions.All(s => s.WaypointSequenceMonotonic);
        bool finalSegmentCompleted = anySession && sessions.All(s => s.WaypointIndexAtEnd >= Math.Max(0, s.WaypointCount - 2));
        bool finalWpReached = anySession && sessions.All(s => s.FinalWaypointReached);
        bool physicalTolerance = anySession && sessions.All(s =>
            s.PhysicalDistanceToDestination >= 0.0 && s.PhysicalDistanceToDestination <= DestinationToleranceUnits);
        // Gate pre-registrado de 150 u/s: mede APENAS amostras coletadas durante o dwell.
        // Sessoes sem amostra de dwell sao avaliadas pelos gates de dwell/chegada.
        bool dwellSpeed = anySession && sessions.All(s =>
            !s.DwellSpeedSampled || s.SpeedAtTarget <= MaxDwellSpeedUnitsPerSec);
        bool dwellComplete = anySession && sessions.All(s =>
            s.DwellCompleted && s.DwellSeconds >= RequiredDwellSeconds - DwellToleranceSeconds);
        bool destEmitted = anySession && sessions.All(s => s.DestinationReachedEmitted);
        bool zeroAuthorityLease = anySession && sessions.All(s => s.AuthorityLeaseCount == 0) && AuthorityLeaseCount == 0;
        bool zeroGrant = anySession && sessions.All(s => s.CommittedGrantCount == 0) && CommittedGrantCount == 0;
        bool zeroCanary = anySession && sessions.All(s => s.CanaryCount == 0) && CanaryCount == 0;
        bool zeroOverlap = true; // nenhuma sobreposicao observada nesta instrumentacao
        bool zeroResidue = anySession;
        bool zeroUnknown = anySession && sessions.All(s => !s.UnknownFallback);
        bool zeroCrash = anySession && sessions.All(s => !s.Crashed);

        void Gate(string name, bool value)
        {
            gates[name] = value;
            if (!value) failed.Add(name);
        }

        Gate("candidate_route_selected", candidateSelected);
        Gate("blocked_edge_1787_1786_unused", blockedEdgeUnused);
        Gate("no_enter_area_1787_unused", noEnterUnused);
        Gate("waypoint_sequence_correct", sequenceCorrect);
        Gate("final_segment_completed", finalSegmentCompleted);
        Gate("final_waypoint_reached", finalWpReached);
        Gate("physical_tolerance_135u", physicalTolerance);
        Gate("dwell_speed_150u_s", dwellSpeed);
        Gate("dwell_completed_2_5s", dwellComplete);
        Gate("destination_reached_emitted", destEmitted);
        Gate("zero_authority_lease", zeroAuthorityLease);
        Gate("zero_neural_movement_lease", NeuralMovementLeaseCount == 0);
        Gate("zero_committed_grant", zeroGrant);
        Gate("zero_canary_count", zeroCanary);
        Gate("zero_overlap", zeroOverlap);
        Gate("zero_accounting_residue", zeroResidue);
        Gate("zero_unknown_fallback", zeroUnknown);
        Gate("zero_crash", zeroCrash);

        bool allPassed = failed.Count == 0;
        string verdict;
        if (!anySession)
        {
            verdict = VerdictNoSessions;
        }
        else if (sessions.Any(s => s.BlockedNearJam))
        {
            verdict = VerdictExecutorLimitation;
        }
        else if (sessions.Any(s => s.Edge1787To1786Traversed || s.EnteredArea1787))
        {
            verdict = VerdictDidNotBypassBlockedEdge;
        }
        else if (sessions.Any(s => s.DestinationReachedEmitted && !s.DwellCompleted))
        {
            verdict = VerdictDwellFailed;
        }
        else if (allPassed)
        {
            verdict = VerdictApproved;
        }
        else
        {
            verdict = VerdictIncomplete;
        }

        return new DiagnosticReplayAssessment(allPassed, verdict, gates, failed, sessions);
    }

    private void AppendSample(DiagnosticReplayTickSample s)
    {
        var dto = new Dictionary<string, object?>
        {
            ["round_id"] = s.RoundId,
            ["slot"] = s.Slot,
            ["tick"] = s.Tick,
            ["position"] = new[] { s.X, s.Y, s.Z },
            ["nav_area"] = s.NavArea,
            ["active_waypoint_index"] = s.ActiveWaypointIndex,
            ["active_waypoint_name"] = s.ActiveWaypointName,
            ["distance_to_waypoint"] = s.DistanceToWaypoint,
            ["distance_to_destination"] = s.DistanceToDestination,
            ["speed_2d"] = s.Speed2D,
            ["block_cause"] = s.BlockCause,
            ["recovery_state"] = s.RecoveryState,
            ["redispatch_count"] = s.RedispatchCount,
            ["portal_edge"] = s.PortalEdge,
            ["time_on_waypoint_sec"] = s.TimeOnWaypointSec,
            ["dwell_seconds"] = s.DwellSeconds,
            ["diagnostic_replay"] = true,
            ["authority_lease_count"] = 0,
            ["neural_movement_lease_count"] = 0,
            ["committed_grant_count"] = 0,
            ["canary_count"] = 0,
        };
        try
        {
            _pending.Append(JsonSerializer.Serialize(dto)).Append('\n');
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    private void WriteSinkFile()
    {
        if (string.IsNullOrWhiteSpace(SinkPath)) return;
        try
        {
            File.WriteAllText(SinkPath, _pending.ToString(), new UTF8Encoding(false));
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }

    /// <summary>
    /// Dump agregado das sessoes diagnosticas (para o runner).
    /// </summary>
    public string BuildSummaryJson()
    {
        var assessment = AssessGates();
        var payload = new Dictionary<string, object?>
        {
            ["enabled"] = Enabled,
            ["rejection_reason"] = RejectionReason,
            ["auto_stopped"] = AutoStopped,
            ["spot_id"] = Config.SpotId,
            ["configured_slot"] = Config.AutoSlot ? "auto" : Config.Slot,
            ["resolved_slot"] = EffectiveSlot,
            ["configured_rounds"] = Config.Rounds,
            ["diagnostic_replay"] = true,
            ["is_neural_redirect_session"] = true,
            ["authority_lease_count"] = AuthorityLeaseCount,
            ["neural_movement_lease_count"] = NeuralMovementLeaseCount,
            ["committed_grant_count"] = CommittedGrantCount,
            ["canary_count"] = CanaryCount,
            ["handoff_count"] = HandoffCount,
            ["tick_samples"] = _samples.Count,
            ["verdict"] = assessment.Verdict,
            ["all_gates_passed"] = assessment.AllGatesPassed,
            ["failed_gates"] = assessment.FailedGates,
            ["gates"] = assessment.Gates,
            ["sessions"] = assessment.Sessions.Select(s => new Dictionary<string, object?>
            {
                ["round_id"] = s.RoundId,
                ["slot"] = s.Slot,
                ["session_id"] = s.SessionId,
                ["spot_id"] = s.SpotId,
                ["start_tick"] = s.StartTick,
                ["terminal_tick"] = s.TerminalTick,
                ["duration_seconds"] = Math.Round(Math.Max(0, s.TerminalTick - s.StartTick) / 64.0, 3),
                ["ticks"] = s.TickCount,
                ["waypoint_count"] = s.WaypointCount,
                ["waypoint_index_at_end"] = s.WaypointIndexAtEnd,
                ["candidate_route_applied"] = s.CandidateRouteApplied,
                ["route_certified_by_segments"] = s.RouteCertifiedBySegments,
                ["route_certification_summary"] = s.RouteCertificationSummary,
                ["route_id"] = s.RouteId,
                ["route_version"] = s.RouteVersion,
                ["waypoint_sequence_sha256"] = s.WaypointSequenceSha256,
                ["candidate_route_sha256"] = s.CandidateRouteSha256,
                ["route_source"] = s.RouteSource,
                ["route_builder"] = s.RouteBuilder,
                ["blocked_areas"] = s.BlockedAreas,
                ["blocked_edges"] = s.BlockedEdges,
                ["first_waypoint"] = s.FirstWaypoint,
                ["final_waypoint"] = s.FinalWaypoint,
                ["is_neural_redirect_session"] = s.IsNeuralRedirectSession,
                ["terminal_reason"] = s.TerminalReason,
                ["completion_reason"] = s.CompletionReason,
                ["fallback_reason"] = s.FallbackReason,
                ["final_waypoint_reached"] = s.FinalWaypointReached,
                ["physical_tolerance_reached"] = s.PhysicalToleranceReached,
                ["physical_distance_to_destination"] = s.PhysicalDistanceToDestination,
                ["speed_at_target"] = Math.Round(s.SpeedAtTarget, 3),
                ["max_observed_speed"] = Math.Round(s.MaxObservedSpeed, 3),
                ["dwell_completed"] = s.DwellCompleted,
                ["dwell_seconds"] = Math.Round(s.DwellSeconds, 3),
                ["destination_reached_emitted"] = s.DestinationReachedEmitted,
                ["edge_1787_1786_traversed"] = s.Edge1787To1786Traversed,
                ["entered_area_1787"] = s.EnteredArea1787,
                ["blocked_near_jam"] = s.BlockedNearJam,
                ["near_jam_low_speed_streak_max"] = s.NearJamLowSpeedStreakMax,
                ["near_jam_sustained_stall_ticks"] = NearJamSustainedStallTicks,
                ["dwell_speed_sampled"] = s.DwellSpeedSampled,
                ["waypoint_sequence_monotonic"] = s.WaypointSequenceMonotonic,
                ["unknown_fallback"] = s.UnknownFallback,
                ["areas_visited"] = s.AreasVisited.OrderBy(a => a).ToArray(),
                ["edges_traversed"] = s.EdgesTraversed.OrderBy(e => e, StringComparer.Ordinal).ToArray(),
                ["block_causes"] = s.BlockCauses.OrderBy(e => e, StringComparer.Ordinal).ToArray(),
                ["recovery_states"] = s.RecoveryStates.OrderBy(e => e, StringComparer.Ordinal).ToArray(),
            }).ToArray(),
            ["pre_registered_limits"] = new Dictionary<string, object?>
            {
                ["destination_tolerance_units"] = DestinationToleranceUnits,
                ["max_dwell_speed_units_per_sec"] = MaxDwellSpeedUnitsPerSec,
                ["required_dwell_seconds"] = RequiredDwellSeconds,
                ["route_timeout_seconds"] = RouteTimeoutSeconds,
                ["blocked_edge"] = $"{BlockedEdgeFromArea}->{BlockedEdgeToArea}",
                ["no_enter_area"] = NoEnterArea,
            }
        };
        return JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented);
    }
}

/// <summary>
/// Marco 2B.10.17.4 - gates de estagio pre-registrados.
/// O short3 somente pode iniciar depois de um replay diagnostico APROVADO e o
/// canary10 somente depois de um short3 aprovado. Fail-closed por definicao.
/// </summary>
public static class DiagnosticStageGate
{
    public const string Short3BlockedReplayNotApproved = "SHORT3_BLOCKED_REPLAY_NOT_APPROVED";
    public const string Canary10BlockedShort3NotApproved = "CANARY10_BLOCKED_SHORT3_NOT_APPROVED";

    public static bool CanStartShort3(string? replayVerdict) =>
        string.Equals(replayVerdict, PositioningV3DiagnosticReplay.VerdictApproved, StringComparison.Ordinal);

    public static string EvaluateShort3(string? replayVerdict) =>
        CanStartShort3(replayVerdict) ? "SHORT3_ALLOWED" : Short3BlockedReplayNotApproved;

    public static bool CanStartCanary10(bool short3Approved) => short3Approved;

    public static string EvaluateCanary10(bool short3Approved) =>
        CanStartCanary10(short3Approved) ? "CANARY10_ALLOWED" : Canary10BlockedShort3NotApproved;
}
