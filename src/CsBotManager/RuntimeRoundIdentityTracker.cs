using System.Linq;

namespace CsBotManager;

/// <summary>Resultado do processamento de um <c>RoundStart</c> (contrato v2, MARCO 2B.10.3.1).</summary>
public enum RuntimeRoundStartOutcome
{
    /// <summary>Warmup: nenhum token é criado.</summary>
    WarmupNoToken,

    /// <summary>Token provisório criado. Nenhum ID canônico foi consumido.</summary>
    ProvisionalCreated,

    /// <summary>Callback duplicado do mesmo RoundStart físico: nada muda.</summary>
    DuplicateCallback,

    /// <summary>Restart confirmado: token/instância preservados e janela neural invalidada.</summary>
    RestartDetected,

    /// <summary>Identidade ambígua: token criado, autoridade neural bloqueada neste round.</summary>
    AmbiguousIdentity
}

/// <summary>Resultado do processamento de um <c>FreezeEnd</c> (contrato v2).</summary>
public enum RuntimeRoundFreezeOutcome
{
    /// <summary>Primeiro FreezeEnd canônico: RuntimeRoundInstanceId atribuído.</summary>
    Committed,

    /// <summary>FreezeEnd legítimo após restart: janela reaberta na MESMA instância, sem novo ID.</summary>
    WindowReopened,

    /// <summary>FreezeEnd duplicado: relógio preservado, nenhum ID consumido.</summary>
    DuplicateFreezeEnd,

    /// <summary>FreezeEnd sem token provisório ativo (fail-closed).</summary>
    NoActiveProvisional
}

/// <summary>Estado de admissão de um token provisório.</summary>
public enum ProvisionalAdmissionState
{
    PROVISIONAL,
    ADMITTED,
    REJECTED_STUB
}

/// <summary>Resultado do processamento de um <c>RoundEnd</c>.</summary>
public enum RuntimeRoundEndOutcome
{
    /// <summary>Instância admitida encerrada.</summary>
    AdmittedRoundEnded,

    /// <summary>Token sem FreezeEnd: stub rejeitado, nenhum ID e nenhuma contagem.</summary>
    RejectedStub,

    /// <summary>RoundEnd sem token ativo (violação de sequência).</summary>
    NoActiveProvisional
}

/// <summary>
/// Correlação imutável entre os três domínios de identidade (MARCO 2B.10.3.1 §7).
/// O gate neural usa <see cref="RuntimeRoundInstanceId"/>; o Opening Planner usa <see cref="ScoreRoundId"/>.
/// </summary>
public sealed record RoundCorrelation
{
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public long InternalRoundId { get; init; }
    public int ScoreRoundId { get; init; }
    public string Team { get; init; } = "CT";
    public int BotSlot { get; init; } = -1;
    public bool Complete =>
        !string.IsNullOrEmpty(RunId) &&
        RuntimeRoundInstanceId > 0 &&
        InternalRoundId > 0 &&
        ScoreRoundId > 0;
}

/// <summary>
/// Token provisório criado no RoundStart jogável. Nenhum ID canônico existe até o
/// primeiro FreezeEnd aceito (MARCO 2B.10.3.1 §2).
/// </summary>
public sealed class ProvisionalRoundToken
{
    public string RunId { get; init; } = string.Empty;
    public long InternalRoundId { get; init; }
    public int OfficialRoundNumber { get; init; }
    public int ScoreRoundId { get; init; }
    public int RoundStartTick { get; init; }
    public string MatchPhase { get; init; } = "LIVE";
    public bool TryBeginRoundAccepted { get; init; } = true;

    public bool FreezeEndAccepted { get; set; }
    public ProvisionalAdmissionState AdmissionState { get; set; } = ProvisionalAdmissionState.PROVISIONAL;
    public long? RuntimeRoundInstanceId { get; set; }

    public int FreezeEndTick { get; set; } = -1;
    public int RoundEndTick { get; set; } = -1;
    public bool RoundEndReceived { get; set; }
    public bool Closed { get; set; }
    public bool AdmissionClosed { get; set; }
    public bool AmbiguousIdentity { get; set; }
    public string SequenceReason { get; set; } = string.Empty;
    public List<string> Flags { get; } = new();
}

/// <summary>
/// Instância física ADMITIDA de round. A chave é <see cref="RuntimeRoundInstanceId"/>,
/// monotônica 1..N e atribuída somente no primeiro FreezeEnd canônico.
/// </summary>
public sealed class RuntimeRoundInstanceState
{
    public long RuntimeRoundInstanceId { get; init; }
    public long InternalRoundId { get; init; }
    public int OfficialRoundNumber { get; init; }
    public int ScoreRoundId { get; init; }
    public int RoundStartTick { get; init; }
    public string MatchPhase { get; init; } = "LIVE";
    public bool AmbiguousIdentity { get; init; }
    public bool StartedAfterAutoSeal { get; init; }
    public int ScoreAtStartCt { get; init; }
    public int ScoreAtStartTr { get; init; }
    public List<string> Flags { get; } = new();

    public int FreezeEndTick { get; set; } = -1;
    public double FreezeEndServerTime { get; set; } = -1.0;
    public double GrantWindowDeadlineTime { get; set; } = -1.0;
    public bool WindowValid { get; set; } = true;
    public int DuplicateFreezeEndCount { get; set; }
    public int RoundEndTick { get; set; } = -1;
    public bool RoundEndReceived { get; set; }
    public bool Closed { get; set; }
    public bool AdmissionClosed { get; set; }

    public bool HasFreezeEnd => FreezeEndTick >= 0;

    public bool SequenceValid =>
        RoundStartTick >= 0 &&
        HasFreezeEnd &&
        FreezeEndTick > RoundStartTick &&
        RoundEndReceived &&
        RoundEndTick > FreezeEndTick;

    public string SequenceViolation
    {
        get
        {
            if (RoundStartTick < 0) return "ROUND_START_TICK_INVALID";
            if (!HasFreezeEnd) return "FREEZE_END_MISSING";
            if (FreezeEndTick <= RoundStartTick) return "FREEZE_END_BEFORE_ROUND_START";
            if (!RoundEndReceived) return "ROUND_END_MISSING";
            if (RoundEndTick <= FreezeEndTick) return "ROUND_END_BEFORE_FREEZE_END";
            return string.Empty;
        }
    }
}

/// <summary>
/// Identidade de round em dois estágios (MARCO 2B.10.3.1).
///
/// 1) <c>RoundStart</c> jogável cria apenas um <see cref="ProvisionalRoundToken"/>;
/// 2) o primeiro <c>FreezeEnd</c> canônico consome o próximo <c>RuntimeRoundInstanceId</c>;
/// 3) <c>RoundEnd</c> sem FreezeEnd marca <see cref="ProvisionalAdmissionState.REJECTED_STUB"/>,
///    não consome ID, não conta para a captura e não produz janela neural.
/// </summary>
public sealed class RuntimeRoundIdentityTracker
{
    private readonly List<RuntimeRoundInstanceState> _instances = new();
    private readonly List<ProvisionalRoundToken> _tokens = new();
    private readonly List<string> _violations = new();
    private ProvisionalRoundToken? _activeToken;
    private int _lastScoreSum;
    private bool _blockedUntilNewToken;
    private long _lastIssuedInstanceId;

    public long ActiveInstanceId => LinkedInstance?.RuntimeRoundInstanceId ?? 0L;
    public RuntimeRoundInstanceState? Active => LinkedInstance;
    public ProvisionalRoundToken? ActiveToken => _activeToken;

    public IReadOnlyList<RuntimeRoundInstanceState> Instances => _instances;
    public IReadOnlyList<ProvisionalRoundToken> Tokens => _tokens;
    public IReadOnlyList<string> Violations => _violations;

    /// <summary>Tokens provisórios observados (inclui stubs rejeitados).</summary>
    public int ProvisionalRoundsSeen => _tokens.Count;

    /// <summary>Instâncias canônicas admitidas (1..N).</summary>
    public int AdmittedRuntimeRounds => _instances.Count;

    /// <summary>Tokens rejeitados por RoundEnd antes de qualquer FreezeEnd.</summary>
    public int RejectedStubRounds => _tokens.Count(t => t.AdmissionState == ProvisionalAdmissionState.REJECTED_STUB);

    /// <summary>Instâncias admitidas e encerradas (base da contagem de debug/captura).</summary>
    public int AdmittedEndedCount => _instances.Count(i => i.Closed && i.RoundEndReceived);

    public long LastIssuedInstanceId => _lastIssuedInstanceId;

    public IReadOnlyList<long> AdmittedInstanceIds => _instances.Select(i => i.RuntimeRoundInstanceId).ToList();

    public RuntimeRoundInstanceState? Get(long instanceId) =>
        _instances.FirstOrDefault(i => i.RuntimeRoundInstanceId == instanceId);

    public RuntimeRoundInstanceState? LinkedInstance =>
        _activeToken?.RuntimeRoundInstanceId is long id ? Get(id) : null;

    /// <summary>
    /// Processa um RoundStart já validado por <c>RoundLifecycleManager.TryBeginRound</c>.
    /// Nunca consome <c>RuntimeRoundInstanceId</c>.
    /// </summary>
    public RuntimeRoundStartOutcome OnRoundStart(
        string runId,
        bool isWarmup,
        int ctScore,
        int trScore,
        int scoreRoundId,
        long internalRoundId,
        int officialRoundNumber,
        int tick,
        bool autoSealedPrevious,
        string autoSealedPreviousMatchPhase,
        IReadOnlyList<string>? extraRestartEvidence = null)
    {
        if (isWarmup)
        {
            return RuntimeRoundStartOutcome.WarmupNoToken;
        }

        // Callback duplicado do mesmo RoundStart físico.
        if (_activeToken != null && !_activeToken.Closed && Math.Abs(tick - _activeToken.RoundStartTick) <= 2)
        {
            return RuntimeRoundStartOutcome.DuplicateCallback;
        }

        bool scoreResetAfterProgress = ctScore == 0 && trScore == 0 && _lastScoreSum > 0;
        bool explicitRestart = extraRestartEvidence is { Count: > 0 };
        bool restartConfirmed = scoreResetAfterProgress || explicitRestart;

        if (restartConfirmed && _activeToken != null && !_activeToken.Closed)
        {
            // Mesma instância física: janela invalidada, nenhum ID novo.
            _activeToken.Flags.Add("RUNTIME_ROUND_RESTART_DETECTED");
            _activeToken.FreezeEndAccepted = false;
            var linkedRestart = LinkedInstance;
            if (linkedRestart != null)
            {
                linkedRestart.WindowValid = false;
                linkedRestart.Flags.Add("RUNTIME_ROUND_RESTART_DETECTED");
            }
            _lastScoreSum = ctScore + trScore;
            return RuntimeRoundStartOutcome.RestartDetected;
        }

        if (_activeToken != null && !_activeToken.Closed)
        {
            // Token anterior nunca recebeu RoundEnd: fecha para auditoria (não é stub, é perda de evento).
            _activeToken.Closed = true;
            _activeToken.RoundEndTick = tick;
            _activeToken.SequenceReason = "ROUND_STARTED_WITHOUT_ROUND_END";
            var linkedPrev = LinkedInstance;
            if (linkedPrev != null && !linkedPrev.Closed)
            {
                linkedPrev.Closed = true;
                linkedPrev.RoundEndTick = tick;
            }
            _violations.Add("TOKEN_CLOSED_WITHOUT_ROUND_END");
        }

        bool ambiguous = !restartConfirmed
            && autoSealedPrevious
            && string.Equals(autoSealedPreviousMatchPhase, "LIVE", StringComparison.OrdinalIgnoreCase)
            && ctScore == 0 && trScore == 0;

        var token = new ProvisionalRoundToken
        {
            RunId = runId,
            InternalRoundId = internalRoundId,
            OfficialRoundNumber = officialRoundNumber,
            ScoreRoundId = scoreRoundId,
            RoundStartTick = tick,
            MatchPhase = "LIVE",
            TryBeginRoundAccepted = true,
            AdmissionState = ProvisionalAdmissionState.PROVISIONAL,
            AmbiguousIdentity = ambiguous
        };

        if (ambiguous) token.Flags.Add("ROUND_IDENTITY_AMBIGUOUS");
        if (autoSealedPrevious && !ambiguous) token.Flags.Add("ROUND_STARTED_AFTER_AUTO_SEAL");

        _tokens.Add(token);
        _activeToken = token;
        _blockedUntilNewToken = false;
        _lastScoreSum = ctScore + trScore;

        return ambiguous ? RuntimeRoundStartOutcome.AmbiguousIdentity : RuntimeRoundStartOutcome.ProvisionalCreated;
    }

    /// <summary>
    /// Processa um FreezeEnd. O PRIMEIRO FreezeEnd aceito de um token consome o próximo
    /// <c>RuntimeRoundInstanceId</c>; duplicados nunca incrementam nem reescrevem o relógio.
    /// </summary>
    public RuntimeRoundFreezeOutcome OnFreezeEnd(int tick, double serverTime, double grantWindowSeconds = 6.0)
    {
        if (_activeToken == null || _activeToken.Closed)
        {
            _blockedUntilNewToken = true;
            _violations.Add("FREEZE_END_WITHOUT_PROVISIONAL_ROUND");
            return RuntimeRoundFreezeOutcome.NoActiveProvisional;
        }

        var linked = LinkedInstance;

        if (_activeToken.FreezeEndAccepted && linked != null && linked.HasFreezeEnd)
        {
            linked.DuplicateFreezeEndCount++;
            linked.Flags.Add("DUPLICATE_FREEZE_END_EVENT");
            _activeToken.Flags.Add("DUPLICATE_FREEZE_END_EVENT");
            return RuntimeRoundFreezeOutcome.DuplicateFreezeEnd;
        }

        if (linked != null)
        {
            // FreezeEnd legítimo após restart: reabre a janela na MESMA instância.
            linked.FreezeEndTick = tick;
            linked.FreezeEndServerTime = serverTime;
            linked.GrantWindowDeadlineTime = serverTime + grantWindowSeconds;
            linked.WindowValid = true;
            _activeToken.FreezeEndAccepted = true;
            _activeToken.FreezeEndTick = tick;
            return RuntimeRoundFreezeOutcome.WindowReopened;
        }

        // COMMIT: primeiro FreezeEnd canônico desta instância física.
        long instanceId = _lastIssuedInstanceId + 1;
        var instance = new RuntimeRoundInstanceState
        {
            RuntimeRoundInstanceId = instanceId,
            InternalRoundId = _activeToken.InternalRoundId,
            OfficialRoundNumber = _activeToken.OfficialRoundNumber,
            ScoreRoundId = _activeToken.ScoreRoundId,
            RoundStartTick = _activeToken.RoundStartTick,
            MatchPhase = _activeToken.MatchPhase,
            AmbiguousIdentity = _activeToken.AmbiguousIdentity,
            StartedAfterAutoSeal = _activeToken.Flags.Contains("ROUND_STARTED_AFTER_AUTO_SEAL"),
            FreezeEndTick = tick,
            FreezeEndServerTime = serverTime,
            GrantWindowDeadlineTime = serverTime + grantWindowSeconds,
            WindowValid = true
        };
        foreach (var flag in _activeToken.Flags) instance.Flags.Add(flag);

        _instances.Add(instance);
        _lastIssuedInstanceId = instanceId;
        _activeToken.FreezeEndAccepted = true;
        _activeToken.FreezeEndTick = tick;
        _activeToken.RuntimeRoundInstanceId = instanceId;
        _activeToken.AdmissionState = ProvisionalAdmissionState.ADMITTED;
        return RuntimeRoundFreezeOutcome.Committed;
    }

    /// <summary>
    /// Processa RoundEnd. RoundEnd sem FreezeEnd rejeita o token como stub: nenhum ID,
    /// nenhuma contagem, nenhuma amostra.
    /// </summary>
    public RuntimeRoundEndOutcome OnRoundEnd(int tick, int ctScore, int trScore)
    {
        if (_activeToken == null || _activeToken.Closed)
        {
            _violations.Add("ROUND_END_WITHOUT_PROVISIONAL_ROUND");
            return RuntimeRoundEndOutcome.NoActiveProvisional;
        }

        _activeToken.RoundEndReceived = true;
        _activeToken.RoundEndTick = tick;
        _activeToken.Closed = true;
        _lastScoreSum = ctScore + trScore;

        var linked = LinkedInstance;
        if (linked == null)
        {
            _activeToken.AdmissionState = ProvisionalAdmissionState.REJECTED_STUB;
            _activeToken.SequenceReason = "ROUND_ENDED_WITHOUT_FREEZE_END";
            _activeToken.Flags.Add("ROUND_ENDED_WITHOUT_FREEZE_END");
            _violations.Add("ROUND_ENDED_WITHOUT_FREEZE_END");
            return RuntimeRoundEndOutcome.RejectedStub;
        }

        linked.RoundEndReceived = true;
        linked.RoundEndTick = tick;
        linked.Closed = true;

        string violation = linked.SequenceViolation;
        if (!string.IsNullOrEmpty(violation))
        {
            _violations.Add($"INSTANCE_{linked.RuntimeRoundInstanceId}_{violation}");
        }
        return RuntimeRoundEndOutcome.AdmittedRoundEnded;
    }

    /// <summary>Marca a instância como fora da admissão neural (após o selo do alvo).</summary>
    public void MarkAdmissionClosed(long instanceId)
    {
        var instance = Get(instanceId);
        if (instance != null) instance.AdmissionClosed = true;
        if (_activeToken != null && _activeToken.RuntimeRoundInstanceId == instanceId)
        {
            _activeToken.AdmissionClosed = true;
        }
    }

    /// <summary>True quando um FreezeEnd chegou sem token e a avaliação deve falhar fechada.</summary>
    public bool IsBlockedUntilNewInstance => _blockedUntilNewToken;

    /// <summary>True quando a instância ativa está bloqueada para autoridade neural.</summary>
    public bool IsNeuralBlocked =>
        _activeToken == null || _activeToken.Closed || _activeToken.AmbiguousIdentity
        || LinkedInstance == null || !LinkedInstance.WindowValid || _blockedUntilNewToken;

    /// <summary>Motivo canônico de bloqueio neural.</summary>
    public string NeuralBlockReason
    {
        get
        {
            if (_activeToken == null || _activeToken.Closed) return "NO_ACTIVE_PROVISIONAL_ROUND";
            if (_activeToken.AmbiguousIdentity) return "ROUND_IDENTITY_AMBIGUOUS";
            if (LinkedInstance == null) return "RUNTIME_ROUND_NOT_COMMITTED";
            if (!LinkedInstance.WindowValid) return "NEURAL_WINDOW_INVALIDATED";
            if (_blockedUntilNewToken) return "FREEZE_END_WITHOUT_PROVISIONAL_ROUND";
            return string.Empty;
        }
    }

    /// <summary>Instâncias admitidas com violação de sequência.</summary>
    public IReadOnlyList<RuntimeRoundInstanceState> SequenceViolations =>
        _instances.Where(i => i.Closed && !string.IsNullOrEmpty(i.SequenceViolation)).ToList();

    /// <summary>Correlação explícita entre identidade neural e identidade de Opening Route.</summary>
    public RoundCorrelation BuildCorrelation(string runId, string team, int botSlot)
    {
        var instance = LinkedInstance;
        return new RoundCorrelation
        {
            RunId = runId,
            RuntimeRoundInstanceId = instance?.RuntimeRoundInstanceId ?? 0L,
            InternalRoundId = instance?.InternalRoundId ?? _activeToken?.InternalRoundId ?? 0L,
            ScoreRoundId = instance?.ScoreRoundId ?? _activeToken?.ScoreRoundId ?? 0,
            Team = team,
            BotSlot = botSlot
        };
    }

    /// <summary>Reset defensivo: nenhum estado neural de instâncias anteriores sobrevive.</summary>
    public void ResetNeuralStateOfPreviousInstance(long currentInstanceId, Action<long> resetAction)
    {
        foreach (var instance in _instances.Where(i => i.RuntimeRoundInstanceId != currentInstanceId))
        {
            resetAction(instance.RuntimeRoundInstanceId);
        }
    }
}
