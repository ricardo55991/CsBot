using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;

namespace CsBotManager;

public enum PositioningAuthorityMode
{
    Off,
    CtSingle
}

public sealed record PositioningAuthorityLease
{
    public string RunId { get; init; } = string.Empty;
    public int RoundId { get; init; }
    public string Team { get; init; } = "CT";
    public int BotSlot { get; init; }
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string UtilitySectorBefore { get; init; } = "UNKNOWN";
    public string UtilitySpotBefore { get; init; } = "UNKNOWN";
    public string NeuralSector { get; init; } = "UNKNOWN";
    public string NeuralSpot { get; init; } = "UNKNOWN";
    public float ConfidenceState { get; init; }
    public float ConfidenceSector { get; init; }
    public float ConfidenceSpot { get; init; }
    public int StabilityWindow { get; init; } = 5;
    public int GrantedTick { get; init; }
    public int? ReleasedTick { get; set; }
    public string ReleaseReason { get; set; } = string.Empty;
    public bool IsActive => ReleasedTick == null;
}

/// <summary>
/// MARCO 2B.10.2 — snapshot completo do candidato neural.
/// Substitui a passagem de confianças genéricas sem cabeça (Top1Probability/Top2Probability).
/// </summary>
public sealed record PositioningCanaryDiagnosticsSnapshot
{
    // §2 — brutos
    public float RawStateHeadConfidence { get; init; }
    public float RawSectorHeadConfidence { get; init; }
    public float RawSpotHeadConfidence { get; init; }

    // §3 — pós-máscara
    public float MaskedStateTop1Probability { get; init; }
    public float MaskedStateTop2Probability { get; init; }
    public float MaskedStateMargin { get; init; }
    public float MaskedSectorTop1Probability { get; init; }
    public float MaskedSectorTop2Probability { get; init; }
    public float MaskedSectorMargin { get; init; }
    public float MaskedSpotTop1Probability { get; init; }
    public float MaskedSpotTop2Probability { get; init; }
    public float MaskedSpotMargin { get; init; }
    public string ConfidenceSemantic { get; init; } = PositioningTransformerContract.ThresholdConfidenceSemantic;

    // §5 — coerência
    public string CanonicalSpotSector { get; init; } = PositioningSpotSemanticContract.UnknownSector;
    public bool SectorSpotCompatible { get; init; }
    public string SpotSectorCompatibilitySource { get; init; } = PositioningSpotSemanticContract.SectorSource;

    // §1 — relógio
    public int FreezeEndTick { get; init; } = -1;
    public int EvaluationTick { get; init; } = -1;
    public int FreezeEndRoundId { get; init; } = -1;
    /// <summary>2B.10.3.1 - instancia fisica admitida dona do relogio neural.</summary>
    public long FreezeEndRuntimeRoundInstanceId { get; init; }
    public double ElapsedPostFreezeMs { get; init; } = -1.0;
    public double GrantWindowRemainingMs { get; init; } = -1.0;

    // §7/§9 — gates dinâmicos reais
    public bool OpeningRouteActive { get; init; }
    public bool SafeToRedirectOpeningRoute { get; init; }
    public bool TookDamage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }
    public bool PlanChangedRecently { get; init; }
    public bool RoleChangedRecently { get; init; }
    public bool RoleCompatible { get; init; }
    public bool SpotReachable { get; init; }
    public bool RouteCertified { get; init; }
    public bool SafeRedirectPointPassed { get; init; }
    public bool DynamicContextKnown { get; init; }
    public double NavDistance { get; init; } = -1.0;

    // sessão de abertura / fila / portal / transição
    public string ExecutorState { get; init; } = "UNKNOWN";
    public int PortalEnterTick { get; init; } = -1;
    public bool PortalCleared { get; init; }
    public bool PortalTraversalPending { get; init; }
    public bool QueueWaitActive { get; init; }
    public bool QueueHoldCritical { get; init; }
    public int? PredecessorSlot { get; init; }
    public bool PortalOccupied { get; init; }
    public bool WaitingForScheduledRelease { get; init; }
    public string LastBlockCause { get; init; } = "UNKNOWN";
    public int BlockedDurationMs { get; init; }
    public bool RecoveryActive { get; init; }
    public bool StepTransitionActive { get; init; }
    public string RedirectRejectionReason { get; init; } = string.Empty;
}

public sealed record PositioningCanaryTelemetryEvent
{
    public string EventType { get; init; } = string.Empty;
    public string RunId { get; init; } = string.Empty;
    public int RoundId { get; init; }
    public int Tick { get; init; }

    // ---- 2B.10.3: identidade física de round (§1) ----
    public long RuntimeRoundInstanceId { get; init; }
    public long InternalRoundId { get; init; } = -1L;
    public int ScoreRoundId { get; init; } = -1;
    public string MatchPhase { get; init; } = string.Empty;
    public int RoundStartTick { get; init; } = -1;
    public int RoundEndTick { get; init; } = -1;

    public string Team { get; init; } = "CT";
    public int BotSlot { get; init; }
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string UtilitySector { get; init; } = string.Empty;
    public string UtilitySpot { get; init; } = string.Empty;
    public string NeuralSector { get; init; } = string.Empty;
    public string NeuralSpot { get; init; } = string.Empty;

    // Legados mantidos para compatibilidade: espelham os valores BRUTOS por cabeça.
    public float ConfidenceState { get; init; }
    public float ConfidenceSector { get; init; }
    public float ConfidenceSpot { get; init; }
    public float Margin { get; init; }
    public float Top1Probability { get; init; }
    public float Top2Probability { get; init; }
    public int Top1Index { get; init; } = -1;
    public int Top2Index { get; init; } = -1;
    public string MarginSource { get; init; } = "MASKED_SOFTMAX";

    // §2/§3 — campos explícitos por cabeça
    public float RawStateHeadConfidence { get; init; }
    public float RawSectorHeadConfidence { get; init; }
    public float RawSpotHeadConfidence { get; init; }
    public float MaskedStateTop1Probability { get; init; }
    public float MaskedStateTop2Probability { get; init; }
    public float MaskedStateMargin { get; init; }
    public float MaskedSectorTop1Probability { get; init; }
    public float MaskedSectorTop2Probability { get; init; }
    public float MaskedSectorMargin { get; init; }
    public float MaskedSpotTop1Probability { get; init; }
    public float MaskedSpotTop2Probability { get; init; }
    public float MaskedSpotMargin { get; init; }
    public string ConfidenceSemantic { get; init; } = PositioningTransformerContract.ThresholdConfidenceSemantic;

    // §5
    public string CanonicalSpotSector { get; init; } = PositioningSpotSemanticContract.UnknownSector;
    public bool SectorSpotCompatible { get; init; }
    public string SpotSectorCompatibilitySource { get; init; } = PositioningSpotSemanticContract.SectorSource;

    // §1
    public int FreezeEndTick { get; init; } = -1;
    public int EvaluationTick { get; init; } = -1;
    public int FreezeEndRoundId { get; init; } = -1;
    /// <summary>2B.10.3.1 - instancia fisica admitida dona do relogio neural.</summary>
    public long FreezeEndRuntimeRoundInstanceId { get; init; }
    public double ElapsedPostFreezeMs { get; init; } = -1.0;
    public double GrantWindowRemainingMs { get; init; } = -1.0;

    // §7/§8/§9/§10
    public bool OpeningRouteActive { get; init; }
    public bool SafeToRedirectOpeningRoute { get; init; }
    public bool TookDamage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }
    public bool PlanChangedRecently { get; init; }
    public bool RoleChangedRecently { get; init; }
    public bool RoleCompatible { get; init; }
    public bool SpotReachable { get; init; }
    public bool RouteCertified { get; init; }
    public bool SafeRedirectPointPassed { get; init; }
    public bool DynamicContextKnown { get; init; }
    public double NavDistance { get; init; } = -1.0;

    public string ExecutorState { get; init; } = "UNKNOWN";
    public int PortalEnterTick { get; init; } = -1;
    public bool PortalCleared { get; init; }
    public bool PortalTraversalPending { get; init; }
    public bool QueueWaitActive { get; init; }
    public bool QueueHoldCritical { get; init; }
    public int? PredecessorSlot { get; init; }
    public bool PortalOccupied { get; init; }
    public bool WaitingForScheduledRelease { get; init; }
    public string LastBlockCause { get; init; } = "UNKNOWN";
    public int BlockedDurationMs { get; init; }
    public bool RecoveryActive { get; init; }
    public bool StepTransitionActive { get; init; }
    public string RedirectRejectionReason { get; init; } = string.Empty;

    // janela / contrato
    public int WindowSampleCount { get; init; }
    public int StableSectorCount { get; init; }
    public int StableSpotCount { get; init; }
    public string[] FailedGates { get; init; } = Array.Empty<string>();
    public string Reason { get; init; } = string.Empty;
    public string RouteId { get; init; } = string.Empty;
    public string LeaseId { get; init; } = string.Empty;
    public string SpotIndexContractStatus { get; init; } = string.Empty;
}

public sealed class PositioningOneBotCanaryController
{
    public PositioningAuthorityMode Mode { get; private set; }
    public bool Enabled { get; private set; }
    public int MaxActiveNeuralBots => 1;
    public int MaxActiveNeuralLeases => 1;

    private readonly HashSet<int> _roundGranted = new();
    private readonly Dictionary<int, PositioningAuthorityLease> _leasesByRound = new();
    private readonly List<PositioningCanaryTelemetryEvent> _events = new();
    private string _logFilePath = string.Empty;
    private SessionJsonlAsyncWriter? _logWriter;
    public string LogFilePath => _logFilePath;

    // ---- 2B.10.3: binding da instância física de round ----
    private long _boundInstanceId;
    private long _boundInternalRoundId = -1L;
    private int _boundScoreRoundId = -1;
    private string _boundMatchPhase = string.Empty;
    private int _boundRoundStartTick = -1;
    private int _boundRoundEndTick = -1;

    /// <summary>
    /// 2B.10.3 — amarra a instância física de round corrente. Todo evento emitido
    /// passa a carregar RuntimeRoundInstanceId + InternalRoundId + ScoreRoundId + MatchPhase,
    /// permitindo auditoria sem depender de RoundId derivado de placar.
    /// </summary>
    public void BindRoundIdentity(long runtimeRoundInstanceId, long internalRoundId, int scoreRoundId, string matchPhase, int roundStartTick)
    {
        _boundInstanceId = runtimeRoundInstanceId;
        _boundInternalRoundId = internalRoundId;
        _boundScoreRoundId = scoreRoundId;
        _boundMatchPhase = matchPhase ?? string.Empty;
        _boundRoundStartTick = roundStartTick;
        _boundRoundEndTick = -1;
    }

    public void BindRoundEnd(long runtimeRoundInstanceId, int roundEndTick)
    {
        if (runtimeRoundInstanceId != _boundInstanceId) return;
        _boundRoundEndTick = roundEndTick;
    }

    public long BoundRuntimeRoundInstanceId => _boundInstanceId;
    /// <summary>
    /// 2B.10.3.1 - abre um token PROVISORIO. O ID canonico NAO e consumido aqui:
    /// _boundInstanceId permanece 0 ate o primeiro FreezeEnd canonico da instancia.
    /// </summary>
    public void BindProvisionalRound(long internalRoundId, int scoreRoundId, string matchPhase, int roundStartTick)
    {
        _boundInternalRoundId = internalRoundId;
        _boundScoreRoundId = scoreRoundId;
        _boundMatchPhase = matchPhase ?? string.Empty;
        _boundRoundStartTick = roundStartTick;
        _boundRoundEndTick = -1;
        _boundInstanceId = 0L;
    }

    /// <summary>2B.10.3.1 - encerramento de uma instancia fisica ADMITIDA.</summary>
    public void RecordRoundInstanceEnded(string runId, long runtimeRoundInstanceId, int scoreRoundId, int tick)
    {
        Write(new PositioningCanaryTelemetryEvent
        {
            EventType = "POSITIONING_ROUND_INSTANCE_ENDED",
            RunId = runId,
            RoundId = scoreRoundId,
            Tick = tick,
            Team = "CT",
            EvaluationTick = tick,
            RuntimeRoundInstanceId = runtimeRoundInstanceId,
            RoundEndTick = tick,
            Reason = "ADMITTED_ROUND_ENDED",
        });
    }

    /// <summary>2B.10.3.1 - stub rejeitado (RoundEnd sem FreezeEnd): nao consome ID canonico.</summary>
    public void RecordStubRejected(string runId, int scoreRoundId, int roundStartTick, int roundEndTick, int tick)
    {
        Write(new PositioningCanaryTelemetryEvent
        {
            EventType = "POSITIONING_PROVISIONAL_STUB_REJECTED",
            RunId = runId,
            RoundId = scoreRoundId,
            Tick = tick,
            Team = "CT",
            EvaluationTick = tick,
            RoundStartTick = roundStartTick,
            RoundEndTick = roundEndTick,
            Reason = "ROUND_ENDED_WITHOUT_FREEZE_END",
        });
    }

    public PositioningOneBotCanaryController(PositioningAuthorityMode? mode = null, bool? enabled = null)
    {
        Mode = mode ?? ParseModeFromEnv();
        Enabled = enabled ?? ParseEnabledFromEnv();
    }

    public void ConfigureLogPath(string logDirectory, string? sessionId = null)
    {
        Directory.CreateDirectory(logDirectory);
        string fileName = string.IsNullOrWhiteSpace(sessionId)
            ? "positioning_one_bot_canary.jsonl"
            : $"positioning_one_bot_canary_{sessionId}.jsonl";
        _logFilePath = Path.Combine(logDirectory, fileName);
        _logWriter?.Dispose();
        _logWriter = new SessionJsonlAsyncWriter(_logFilePath, append: !string.IsNullOrWhiteSpace(sessionId) ? false : true);
    }

    public void FlushLogWriter(TimeSpan timeout)
    {
        try { _logWriter?.Flush(timeout); } catch { }
    }

    public void DisposeLogWriter()
    {
        try { _logWriter?.Dispose(); } catch { }
        _logWriter = null;
    }

    public static PositioningAuthorityMode ParseModeFromEnv()
    {
        string raw = (Environment.GetEnvironmentVariable("CSBOT_POSITIONING_AUTHORITY_MODE") ?? "OFF").Trim().ToUpperInvariant();
        return raw == "CT_SINGLE" ? PositioningAuthorityMode.CtSingle : PositioningAuthorityMode.Off;
    }

    public static bool ParseEnabledFromEnv()
    {
        string raw = (Environment.GetEnvironmentVariable("CSBOT_POSITIONING_AUTHORITY_ENABLED") ?? "false").Trim().ToLowerInvariant();
        return raw is "true" or "1" or "yes";
    }

    public void SetKillSwitch(bool enabled, string runId, int roundId, int tick)
    {
        Enabled = enabled;
        if (!Enabled && _leasesByRound.TryGetValue(roundId, out var active) && active.IsActive)
        {
            ReleaseLease(runId, roundId, active.BotSlot, tick, "KILL_SWITCH_DISABLED");
        }
    }

    public PositioningAuthorityLease? GetActiveLease(int roundId) =>
        _leasesByRound.TryGetValue(roundId, out var l) && l.IsActive ? l : null;

    public PositioningAuthorityLease? GetLeaseForRound(int roundId) =>
        _leasesByRound.TryGetValue(roundId, out var l) ? l : null;

    public bool HasGrantedForRound(int roundId) => _roundGranted.Contains(roundId);

    public int ActiveLeaseCount => _leasesByRound.Values.Count(l => l.IsActive);

    public IReadOnlyList<PositioningCanaryTelemetryEvent> Events => _events;

    /// <summary>§1 — evento estruturado POSITIONING_GRANT_WINDOW_OPENED.</summary>
    public void RecordGrantWindowOpened(
        string runId, int roundId, int freezeEndTick, double freezeEndServerTime,
        double grantWindowDeadlineTime, string spotIndexContractStatus)
    {
        var ev = new PositioningCanaryTelemetryEvent
        {
            EventType = "POSITIONING_GRANT_WINDOW_OPENED",
            RunId = runId,
            RoundId = roundId,
            Tick = freezeEndTick,
            Team = "CT",
            FreezeEndTick = freezeEndTick,
            FreezeEndRoundId = roundId,
            EvaluationTick = freezeEndTick,
            ElapsedPostFreezeMs = 0.0,
            GrantWindowRemainingMs = Math.Round(Math.Max(0.0, grantWindowDeadlineTime - freezeEndServerTime) * 1000.0, 3),
            Reason = "GRANT_WINDOW_OPENED",
            SpotIndexContractStatus = spotIndexContractStatus,
        };
        Write(ev);
    }

    /// <summary>
    /// §1 — segundo FreezeEnd para um RoundId já registrado (colisão de RoundId).
    /// O relógio do round não é reescrito; o conflito é materializado em telemetria.
    /// </summary>
    public void RecordGrantWindowDuplicateFreezeEnd(
        string runId, int roundId, int tick, int previousFreezeEndTick, string spotIndexContractStatus)
    {
        Write(new PositioningCanaryTelemetryEvent
        {
            EventType = "POSITIONING_GRANT_WINDOW_DUPLICATE_FREEZE_END",
            RunId = runId,
            RoundId = roundId,
            Tick = tick,
            Team = "CT",
            FreezeEndTick = previousFreezeEndTick,
            FreezeEndRoundId = roundId,
            EvaluationTick = tick,
            ElapsedPostFreezeMs = -1.0,
            GrantWindowRemainingMs = -1.0,
            Reason = "DUPLICATE_FREEZE_END_SAME_ROUND_ID",
            SpotIndexContractStatus = spotIndexContractStatus,
        });
    }

    /// <summary>§6 — falha do contrato de índices bloqueia o canary.</summary>
    public void RecordSpotIndexContractFailure(string runId, string status, string[] mismatches)
    {
        Write(new PositioningCanaryTelemetryEvent
        {
            EventType = "POSITIONING_SPOT_INDEX_CONTRACT_FAILED",
            RunId = runId,
            Reason = status,
            SpotIndexContractStatus = status,
            FailedGates = mismatches ?? Array.Empty<string>(),
        });
    }

    /// <summary>
    /// 2B.10.3 §1 — FreezeEnd recebido sem instância física de round ativa.
    /// Fail-closed: nenhuma janela é aberta e o bloqueio é materializado.
    /// </summary>
    public void RecordFreezeEndWithoutRuntimeRound(
        string runId, int scoreRoundId, int tick, string spotIndexContractStatus,
        string classification = "FREEZE_END_WITHOUT_PROVISIONAL_ROUND")
    {
        Write(new PositioningCanaryTelemetryEvent
        {
            EventType = "POSITIONING_FREEZE_END_WITHOUT_RUNTIME_ROUND",
            RunId = runId,
            RoundId = scoreRoundId,
            Tick = tick,
            Team = "CT",
            EvaluationTick = tick,
            Reason = classification,
            SpotIndexContractStatus = spotIndexContractStatus,
        });
    }

    /// <summary>
    /// 2B.10.3 §1 — identidade de round ambígua: instância criada, autoridade neural
    /// bloqueada no round. Não é restart, não é reutilização de janela.
    /// </summary>
    public void RecordRoundIdentityAmbiguous(string runId, long instanceId, int scoreRoundId, int tick, string reason)
    {
        Write(new PositioningCanaryTelemetryEvent
        {
            EventType = "POSITIONING_ROUND_IDENTITY_AMBIGUOUS",
            RunId = runId,
            RoundId = scoreRoundId,
            Tick = tick,
            Team = "CT",
            EvaluationTick = tick,
            RuntimeRoundInstanceId = instanceId,
            Reason = reason,
        });
    }

    /// <summary>
    /// 2B.10.3 §1 — restart confirmado na mesma instância física: janela invalidada.
    /// </summary>
    public void RecordRuntimeRoundRestart(string runId, long instanceId, int scoreRoundId, int tick)
    {
        Write(new PositioningCanaryTelemetryEvent
        {
            EventType = "POSITIONING_RUNTIME_ROUND_RESTART_DETECTED",
            RunId = runId,
            RoundId = scoreRoundId,
            Tick = tick,
            Team = "CT",
            EvaluationTick = tick,
            RuntimeRoundInstanceId = instanceId,
            Reason = "RUNTIME_ROUND_RESTART_DETECTED",
        });
    }

    public bool CanGrantCandidate(
        string runId,
        int roundId,
        int tick,
        int botSlot,
        string pseudo,
        string team,
        bool isAlive,
        bool hasC4,
        bool isFreezeTime,
        bool hasContact,
        bool tookDamage,
        bool hostileUtility,
        bool inCombat,
        bool withinGrantWindow,
        bool planAvailable,
        bool utilityDecisionAvailable,
        string utilitySector,
        string utilitySpot,
        string neuralSector,
        string neuralSpot,
        float confState,
        float confSector,
        float confSpot,
        float margin,
        ShadowEligibilityEvaluation gateEval,
        TeamDistributionEvaluation teamDistEval,
        bool spotReachable,
        bool spotOccupiedByOtherCt,
        out string rejectionReason,
        bool shouldEmitRejection = false,
        float top1Prob = 0f,
        float top2Prob = 0f,
        int top1Idx = -1,
        int top2Idx = -1,
        string marginSource = "MASKED_SOFTMAX",
        PositioningCanaryDiagnosticsSnapshot? diagnostics = null)
    {
        rejectionReason = string.Empty;
        if (!Enabled || Mode != PositioningAuthorityMode.CtSingle)
        {
            rejectionReason = "KILL_SWITCH_OR_MODE_OFF";
            return false;
        }
        if (!string.Equals(team, "CT", StringComparison.OrdinalIgnoreCase))
        {
            rejectionReason = "TR_NOT_AUTHORIZED_IN_CT_SINGLE";
            return false;
        }
        if (_roundGranted.Contains(roundId) || ActiveLeaseCount >= MaxActiveNeuralLeases)
        {
            rejectionReason = "ROUND_ALREADY_GRANTED_OR_MAX_LEASE";
            return false;
        }
        if (gateEval.Status != "ELIGIBLE_FOR_FUTURE_CANARY")
        {
            rejectionReason = string.IsNullOrWhiteSpace(gateEval.Reason) ? "NEURAL_AUTHORITY_INELIGIBLE" : gateEval.Reason;
            if (shouldEmitRejection)
            {
                EmitEvent("NEURAL_AUTHORITY_REJECTED", runId, roundId, tick, team, botSlot, pseudo, utilitySector, utilitySpot, neuralSector, neuralSpot, confState, confSector, confSpot, margin, gateEval, "GATE_INELIGIBLE", top1Prob: top1Prob, top2Prob: top2Prob, top1Idx: top1Idx, top2Idx: top2Idx, marginSource: marginSource, diagnostics: diagnostics);
            }
            return false;
        }
        if (!withinGrantWindow)
        {
            rejectionReason = "NEURAL_GRANT_WINDOW_EXPIRED";
            if (shouldEmitRejection)
            {
                EmitEvent("NEURAL_AUTHORITY_REJECTED", runId, roundId, tick, team, botSlot, pseudo, utilitySector, utilitySpot, neuralSector, neuralSpot, confState, confSector, confSpot, margin, gateEval, "NEURAL_GRANT_WINDOW_EXPIRED", top1Prob: top1Prob, top2Prob: top2Prob, top1Idx: top1Idx, top2Idx: top2Idx, marginSource: marginSource, diagnostics: diagnostics);
            }
            return false;
        }
        if (!isAlive || hasC4 || isFreezeTime || hasContact || tookDamage || hostileUtility || inCombat || !planAvailable || !utilityDecisionAvailable)
        {
            rejectionReason = "NEURAL_DYNAMIC_CONTEXT_INELIGIBLE";
            return false;
        }
        if (!teamDistEval.Accepted)
        {
            rejectionReason = string.IsNullOrWhiteSpace(teamDistEval.Reason) ? "TEAM_DISTRIBUTION_GATE_REJECTED" : teamDistEval.Reason;
            if (shouldEmitRejection)
            {
                EmitEvent("NEURAL_AUTHORITY_REJECTED", runId, roundId, tick, team, botSlot, pseudo, utilitySector, utilitySpot, neuralSector, neuralSpot, confState, confSector, confSpot, margin, gateEval, "TEAM_DISTRIBUTION_GATE_REJECTED", top1Prob: top1Prob, top2Prob: top2Prob, top1Idx: top1Idx, top2Idx: top2Idx, marginSource: marginSource, diagnostics: diagnostics);
            }
            return false;
        }
        if (neuralSector == "T" || !OpeningRouteCanaryAllowlist.IsAllowlisted("CT", neuralSpot))
        {
            rejectionReason = "NEURAL_SPOT_NOT_CT_ALLOWED";
            if (shouldEmitRejection)
            {
                EmitEvent("NEURAL_AUTHORITY_REJECTED", runId, roundId, tick, team, botSlot, pseudo, utilitySector, utilitySpot, neuralSector, neuralSpot, confState, confSector, confSpot, margin, gateEval, "NEURAL_SPOT_NOT_CT_ALLOWED", top1Prob: top1Prob, top2Prob: top2Prob, top1Idx: top1Idx, top2Idx: top2Idx, marginSource: marginSource, diagnostics: diagnostics);
            }
            return false;
        }
        if (spotOccupiedByOtherCt)
        {
            rejectionReason = "NEURAL_SPOT_OCCUPIED";
            if (shouldEmitRejection)
            {
                EmitEvent("NEURAL_AUTHORITY_REJECTED", runId, roundId, tick, team, botSlot, pseudo, utilitySector, utilitySpot, neuralSector, neuralSpot, confState, confSector, confSpot, margin, gateEval, "NEURAL_SPOT_OCCUPIED", top1Prob: top1Prob, top2Prob: top2Prob, top1Idx: top1Idx, top2Idx: top2Idx, marginSource: marginSource, diagnostics: diagnostics);
            }
            return false;
        }
        if (!spotReachable)
        {
            rejectionReason = "NEURAL_SPOT_UNREACHABLE";
            if (shouldEmitRejection)
            {
                EmitEvent("NEURAL_AUTHORITY_REJECTED", runId, roundId, tick, team, botSlot, pseudo, utilitySector, utilitySpot, neuralSector, neuralSpot, confState, confSector, confSpot, margin, gateEval, "NEURAL_SPOT_UNREACHABLE", top1Prob: top1Prob, top2Prob: top2Prob, top1Idx: top1Idx, top2Idx: top2Idx, marginSource: marginSource, diagnostics: diagnostics);
            }
            return false;
        }
        if (string.Equals(Environment.GetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE"), "true", StringComparison.OrdinalIgnoreCase))
        {
            rejectionReason = "DIAGNOSTIC_LEASE_BLOCKED";
            if (shouldEmitRejection)
            {
                EmitEvent("NEURAL_AUTHORITY_REJECTED", runId, roundId, tick, team, botSlot, pseudo, utilitySector, utilitySpot, neuralSector, neuralSpot, confState, confSector, confSpot, margin, gateEval, "DIAGNOSTIC_LEASE_BLOCKED", top1Prob: top1Prob, top2Prob: top2Prob, top1Idx: top1Idx, top2Idx: top2Idx, marginSource: marginSource, diagnostics: diagnostics);
            }
            return false;
        }
        return true;
    }

    public PositioningAuthorityLease GrantAuthority(
        string runId,
        int roundId,
        int tick,
        int botSlot,
        string pseudo,
        string utilitySectorBefore,
        string utilitySpotBefore,
        string neuralSector,
        string neuralSpot,
        float confState,
        float confSector,
        float confSpot,
        float margin,
        ShadowEligibilityEvaluation gateEval,
        PositioningCanaryDiagnosticsSnapshot? diagnostics = null)
    {
        if (_roundGranted.Contains(roundId))
            throw new InvalidOperationException($"Neural authority already granted in round {roundId}");

        var lease = new PositioningAuthorityLease
        {
            RunId = runId,
            RoundId = roundId,
            Team = "CT",
            BotSlot = botSlot,
            PlayerPseudonym = pseudo,
            UtilitySectorBefore = utilitySectorBefore,
            UtilitySpotBefore = utilitySpotBefore,
            NeuralSector = neuralSector,
            NeuralSpot = neuralSpot,
            ConfidenceState = confState,
            ConfidenceSector = confSector,
            ConfidenceSpot = confSpot,
            StabilityWindow = 5,
            GrantedTick = tick,
        };
        _roundGranted.Add(roundId);
        _leasesByRound[roundId] = lease;
        EmitEvent("NEURAL_AUTHORITY_GRANTED", runId, roundId, tick, "CT", botSlot, pseudo, utilitySectorBefore,
            utilitySpotBefore, neuralSector, neuralSpot, confState, confSector, confSpot, margin, gateEval, "GRANTED",
            routeId: neuralSpot, leaseId: $"nlease_r{roundId}_s{botSlot}_{tick}", diagnostics: diagnostics);
        return lease;
    }

    public void RecordRouteStarted(string runId, int roundId, int tick, PositioningAuthorityLease lease, string routeId)
    {
        EmitEvent("NEURAL_ROUTE_STARTED", runId, roundId, tick, "CT", lease.BotSlot, lease.PlayerPseudonym,
            lease.UtilitySectorBefore, lease.UtilitySpotBefore, lease.NeuralSector, lease.NeuralSpot,
            lease.ConfidenceState, lease.ConfidenceSector, lease.ConfidenceSpot, 0f, new ShadowEligibilityEvaluation(),
            "ROUTE_STARTED", routeId: routeId, leaseId: $"nlease_r{roundId}_s{lease.BotSlot}_{lease.GrantedTick}");
    }

    public bool ReleaseLease(string runId, int roundId, int botSlot, int tick, string reason)
    {
        if (!_leasesByRound.TryGetValue(roundId, out var lease) || !lease.IsActive || lease.BotSlot != botSlot)
            return false;
        lease.ReleasedTick = tick;
        lease.ReleaseReason = reason;
        string evType = reason == "DESTINATION_REACHED" ? "NEURAL_DESTINATION_REACHED" : (reason is "ROUND_END" or "AUTHORITY_RELEASED" ? "NEURAL_AUTHORITY_RELEASED" : "NEURAL_FALLBACK");
        EmitEvent(evType, runId, roundId, tick, "CT", lease.BotSlot, lease.PlayerPseudonym, lease.UtilitySectorBefore,
            lease.UtilitySpotBefore, lease.NeuralSector, lease.NeuralSpot, lease.ConfidenceState,
            lease.ConfidenceSector, lease.ConfidenceSpot, 0f, new ShadowEligibilityEvaluation(), reason,
            routeId: lease.NeuralSpot, leaseId: $"nlease_r{roundId}_s{lease.BotSlot}_{lease.GrantedTick}");
        if (evType == "NEURAL_DESTINATION_REACHED")
        {
            EmitEvent("NEURAL_AUTHORITY_RELEASED", runId, roundId, tick, "CT", lease.BotSlot, lease.PlayerPseudonym,
                lease.UtilitySectorBefore, lease.UtilitySpotBefore, lease.NeuralSector, lease.NeuralSpot,
                lease.ConfidenceState, lease.ConfidenceSector, lease.ConfidenceSpot, 0f, new ShadowEligibilityEvaluation(),
                "DESTINATION_REACHED", routeId: lease.NeuralSpot, leaseId: $"nlease_r{roundId}_s{lease.BotSlot}_{lease.GrantedTick}");
        }
        return true;
    }

    private void EmitEvent(
        string eventType,
        string runId,
        int roundId,
        int tick,
        string team,
        int botSlot,
        string pseudo,
        string uSec,
        string uSpot,
        string nSec,
        string nSpot,
        float cState,
        float cSec,
        float cSpot,
        float margin,
        ShadowEligibilityEvaluation gateEval,
        string reason,
        string routeId = "",
        string leaseId = "",
        float top1Prob = 0f,
        float top2Prob = 0f,
        int top1Idx = -1,
        int top2Idx = -1,
        string marginSource = "MASKED_SOFTMAX",
        PositioningCanaryDiagnosticsSnapshot? diagnostics = null)
    {
        var d = diagnostics ?? new PositioningCanaryDiagnosticsSnapshot();
        var ev = new PositioningCanaryTelemetryEvent
        {
            EventType = eventType,
            RunId = runId,
            RoundId = roundId,
            Tick = tick,
            Team = team,
            BotSlot = botSlot,
            PlayerPseudonym = pseudo,
            UtilitySector = uSec,
            UtilitySpot = uSpot,
            NeuralSector = nSec,
            NeuralSpot = nSpot,
            ConfidenceState = cState,
            ConfidenceSector = cSec,
            ConfidenceSpot = cSpot,
            Margin = margin,
            Top1Probability = top1Prob,
            Top2Probability = top2Prob,
            Top1Index = top1Idx,
            Top2Index = top2Idx,
            MarginSource = marginSource,

            RawStateHeadConfidence = d.RawStateHeadConfidence != 0f ? d.RawStateHeadConfidence : cState,
            RawSectorHeadConfidence = d.RawSectorHeadConfidence != 0f ? d.RawSectorHeadConfidence : cSec,
            RawSpotHeadConfidence = d.RawSpotHeadConfidence != 0f ? d.RawSpotHeadConfidence : cSpot,
            MaskedStateTop1Probability = d.MaskedStateTop1Probability,
            MaskedStateTop2Probability = d.MaskedStateTop2Probability,
            MaskedStateMargin = d.MaskedStateMargin,
            MaskedSectorTop1Probability = d.MaskedSectorTop1Probability,
            MaskedSectorTop2Probability = d.MaskedSectorTop2Probability,
            MaskedSectorMargin = d.MaskedSectorMargin,
            MaskedSpotTop1Probability = d.MaskedSpotTop1Probability != 0f ? d.MaskedSpotTop1Probability : top1Prob,
            MaskedSpotTop2Probability = d.MaskedSpotTop2Probability != 0f ? d.MaskedSpotTop2Probability : top2Prob,
            MaskedSpotMargin = d.MaskedSpotMargin != 0f ? d.MaskedSpotMargin : margin,
            ConfidenceSemantic = d.ConfidenceSemantic,
            CanonicalSpotSector = d.CanonicalSpotSector,
            SectorSpotCompatible = d.SectorSpotCompatible,
            SpotSectorCompatibilitySource = d.SpotSectorCompatibilitySource,
            FreezeEndTick = d.FreezeEndTick,
            EvaluationTick = d.EvaluationTick,
            FreezeEndRoundId = d.FreezeEndRoundId,
            FreezeEndRuntimeRoundInstanceId = d.FreezeEndRuntimeRoundInstanceId,
            ElapsedPostFreezeMs = d.ElapsedPostFreezeMs,
            GrantWindowRemainingMs = d.GrantWindowRemainingMs,
            OpeningRouteActive = d.OpeningRouteActive,
            SafeToRedirectOpeningRoute = d.SafeToRedirectOpeningRoute,
            TookDamage = d.TookDamage,
            HostileUtility = d.HostileUtility,
            InCombat = d.InCombat,
            PlanChangedRecently = d.PlanChangedRecently,
            RoleChangedRecently = d.RoleChangedRecently,
            RoleCompatible = d.RoleCompatible,
            SpotReachable = d.SpotReachable,
            RouteCertified = d.RouteCertified,
            SafeRedirectPointPassed = d.SafeRedirectPointPassed,
            DynamicContextKnown = d.DynamicContextKnown,
            NavDistance = d.NavDistance,
            ExecutorState = d.ExecutorState,
            PortalEnterTick = d.PortalEnterTick,
            PortalCleared = d.PortalCleared,
            PortalTraversalPending = d.PortalTraversalPending,
            QueueWaitActive = d.QueueWaitActive,
            QueueHoldCritical = d.QueueHoldCritical,
            PredecessorSlot = d.PredecessorSlot,
            PortalOccupied = d.PortalOccupied,
            WaitingForScheduledRelease = d.WaitingForScheduledRelease,
            LastBlockCause = d.LastBlockCause,
            BlockedDurationMs = d.BlockedDurationMs,
            RecoveryActive = d.RecoveryActive,
            StepTransitionActive = d.StepTransitionActive,
            RedirectRejectionReason = d.RedirectRejectionReason,

            WindowSampleCount = gateEval.WindowSampleCount,
            StableSectorCount = gateEval.StableSectorCount,
            StableSpotCount = gateEval.StableSpotCount,
            FailedGates = gateEval.FailedGates,
            Reason = reason,
            RouteId = routeId,
            LeaseId = leaseId,
        };
        Write(ev);
    }

    private void Write(PositioningCanaryTelemetryEvent ev)
    {
        // 2B.10.3 §1 — enriquece TODO evento com a identidade física de round.
        if (_boundInstanceId > 0)
        {
            ev = ev with
            {
                RuntimeRoundInstanceId = ev.RuntimeRoundInstanceId > 0 ? ev.RuntimeRoundInstanceId : _boundInstanceId,
                InternalRoundId = ev.InternalRoundId > 0 ? ev.InternalRoundId : _boundInternalRoundId,
                ScoreRoundId = ev.ScoreRoundId > 0 ? ev.ScoreRoundId : _boundScoreRoundId,
                MatchPhase = string.IsNullOrEmpty(ev.MatchPhase) ? _boundMatchPhase : ev.MatchPhase,
                RoundStartTick = ev.RoundStartTick >= 0 ? ev.RoundStartTick : _boundRoundStartTick,
                RoundEndTick = ev.RoundEndTick >= 0 ? ev.RoundEndTick : _boundRoundEndTick,
            };
        }

        _events.Add(ev);
        var writer = _logWriter;
        if (writer != null)
        {
            try { writer.EnqueueLine(JsonSerializer.Serialize(ev)); } catch { }
        }
        else if (!string.IsNullOrEmpty(_logFilePath))
        {
            try { File.AppendAllText(_logFilePath, JsonSerializer.Serialize(ev) + "\n", new System.Text.UTF8Encoding(false)); } catch { }
        }
    }
}
