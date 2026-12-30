using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.ML.OnnxRuntime;
using Microsoft.ML.OnnxRuntime.Tensors;

namespace CsBotManager;

/// <summary>
/// Configuração e flags de governança do adaptador ONNX V3 em Shadow Mode (Marco 2B.10.15).
/// </summary>
public sealed record PositioningV3AdapterConfig
{
    public const string EnvModelVersion = "CSBOT_POSITIONING_MODEL_VERSION";
    public const string EnvV3ShadowEnabled = "CSBOT_POSITIONING_V3_SHADOW_ENABLED";
    public const string EnvV3AuthorityEnabled = "CSBOT_POSITIONING_V3_AUTHORITY_ENABLED";
    public const string EnvTrAuthorityEnabled = "CSBOT_POSITIONING_V3_TR_AUTHORITY_ENABLED";
    public const string EnvAuthorityMode = "CSBOT_POSITIONING_AUTHORITY_MODE";

    public string ActiveModelVersion { get; init; } = "V2";
    public bool V3ShadowEnabled { get; init; } = true;
    public bool RawAuthorityEnvRequested { get; init; }
    public bool AuthorityModeCtSingle { get; init; }
    public bool V3AuthorityEnabled => RawAuthorityEnvRequested && AuthorityModeCtSingle;

    public bool RawTrAuthorityEnvRequested { get; init; }
    public bool AuthorityModeTrSingle { get; init; }
    /// <summary>
    /// Macrofase 2B.10.25 Stage 1: modo TR_TWO_BOT (máximo 2 bots TR coordenados; CT permanece 100% Utility AI).
    /// </summary>
    public bool AuthorityModeTrTwoBot { get; init; }
    /// <summary>
    /// Exclusao mutua estrutural CT vs TR: autoridade TR_SINGLE nunca coexiste com CT_SINGLE.
    /// </summary>
    public bool TrSingleAuthorityEnabled => RawTrAuthorityEnvRequested && AuthorityModeTrSingle && !V3AuthorityEnabled;
    public bool TrTwoBotAuthorityEnabled => RawTrAuthorityEnvRequested && AuthorityModeTrTwoBot && !V3AuthorityEnabled;
    public bool TrAuthorityEnabled => TrSingleAuthorityEnabled || TrTwoBotAuthorityEnabled;
    public int MaxTrAuthorityBotsPerRound => TrTwoBotAuthorityEnabled ? 2 : (TrSingleAuthorityEnabled ? 1 : 0);

    public static PositioningV3AdapterConfig FromEnvironment(Func<string, string?>? getEnv = null)
    {
        getEnv ??= Environment.GetEnvironmentVariable;
        string rawVersion = (getEnv(EnvModelVersion) ?? string.Empty).Trim();
        string version = string.Equals(rawVersion, "V3", StringComparison.OrdinalIgnoreCase) ? "V3" : "V2";

        string rawShadow = (getEnv(EnvV3ShadowEnabled) ?? string.Empty).Trim();
        bool shadowEnabled = string.IsNullOrEmpty(rawShadow)
            ? true
            : string.Equals(rawShadow, "1", StringComparison.OrdinalIgnoreCase)
              || string.Equals(rawShadow, "true", StringComparison.OrdinalIgnoreCase)
              || string.Equals(rawShadow, "yes", StringComparison.OrdinalIgnoreCase);

        string rawAuth = (getEnv(EnvV3AuthorityEnabled) ?? string.Empty).Trim();
        bool authRequested = string.Equals(rawAuth, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawAuth, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawAuth, "yes", StringComparison.OrdinalIgnoreCase);

        string rawTrAuth = (getEnv(EnvTrAuthorityEnabled) ?? string.Empty).Trim();
        bool trAuthRequested = string.Equals(rawTrAuth, "1", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawTrAuth, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(rawTrAuth, "yes", StringComparison.OrdinalIgnoreCase);

        string rawMode = (getEnv(EnvAuthorityMode) ?? string.Empty).Trim();
        bool ctSingleMode = string.Equals(rawMode, "CT_SINGLE", StringComparison.OrdinalIgnoreCase);
        bool trSingleMode = string.Equals(rawMode, "TR_SINGLE", StringComparison.OrdinalIgnoreCase);
        bool trTwoBotMode = string.Equals(rawMode, "TR_TWO_BOT", StringComparison.OrdinalIgnoreCase);

        return new PositioningV3AdapterConfig
        {
            ActiveModelVersion = version,
            V3ShadowEnabled = shadowEnabled,
            RawAuthorityEnvRequested = authRequested,
            AuthorityModeCtSingle = ctSingleMode,
            RawTrAuthorityEnvRequested = trAuthRequested,
            AuthorityModeTrSingle = trSingleMode,
            AuthorityModeTrTwoBot = trTwoBotMode,
        };
    }
}

public sealed class PositioningV3TopSpotCandidate
{
    public int Rank { get; init; }
    public int SpotIndex { get; init; } = -1;
    public string SpotId { get; init; } = "NEURAL_NO_VALID_CANDIDATE";
    public string Sector { get; init; } = "UNKNOWN";
    public float JointScore { get; init; }
    public float MaskedProbability { get; init; }
    public float RawProbability { get; init; }
    public bool InAuthoritativeCanaryMask { get; init; }
}

public sealed class PositioningV3ShadowPrediction
{
    public bool InputValid { get; init; }
    public bool InferenceSuccess { get; init; }
    public bool HasValidCandidate { get; init; }
    public bool OnnxHasValidCandidate { get; init; }
    public bool FallbackToUtility { get; init; } = true;
    public string FallbackReason { get; init; } = string.Empty;
    public string RejectionReason { get; init; } = string.Empty;
    public double LatencyMs { get; init; }

    // Head 1: Causal State (7 classes canônicas, apenas 4 elegíveis ao decoded argmax)
    public int RawStateId { get; init; } = -1;
    public string RawStateName { get; init; } = "FALLBACK";
    public float[] RawStateProbabilities { get; init; } = Array.Empty<float>();
    public bool RawStateIsUnsupported { get; init; }
    public float UnsupportedRawStateMass { get; init; }
    public int DecodedStateId { get; init; } = -1;
    public string DecodedStateName { get; init; } = "FALLBACK";
    public float[] MaskedStateProbabilities { get; init; } = Array.Empty<float>();
    public float DecodedStateConfidence { get; init; }
    public float DecodedStateMargin { get; init; }
    public bool WouldTriggerUnsupportedStateFallbackIfAuthoritative { get; init; }

    // Head 2 & 3: Sector Transition (2) e Next Sector (5)
    public int RawSectorTransitionId { get; init; } = -1;
    public string RawSectorTransitionName { get; init; } = "UNKNOWN";
    public float[] SectorTransitionProbabilities { get; init; } = Array.Empty<float>();

    public int RawNextSectorId { get; init; } = -1;
    public string RawNextSectorName { get; init; } = "UNKNOWN";
    public float[] RawNextSectorProbabilities { get; init; } = Array.Empty<float>();
    public float RawNextSectorMargin { get; init; }

    public int DecodedSectorId { get; init; } = -1;
    public string DecodedSectorName { get; init; } = "NEURAL_NO_VALID_CANDIDATE";

    // Head 4: Spot (53 classes) — bruto, mascarado e joint-decoded
    public int RawSpotTop1Index { get; init; } = -1;
    public string RawSpotTop1Id { get; init; } = "UNKNOWN";
    public float RawSpotTop1Probability { get; init; }
    public float[] RawSpotProbabilities { get; init; } = Array.Empty<float>();

    public int MaskedSpotTop1Index { get; init; } = -1;
    public string MaskedSpotTop1Id { get; init; } = "NEURAL_NO_VALID_CANDIDATE";
    public float MaskedSpotTop1Probability { get; init; }
    public float MaskedSpotMargin { get; init; }
    public float[] MaskedSpotProbabilities { get; init; } = Array.Empty<float>();

    public int DecodedSpotIndex { get; init; } = -1;
    public string DecodedSpotId { get; init; } = "NEURAL_NO_VALID_CANDIDATE";
    public float DecodedSpotJointScore { get; init; }
    public float DecodedSpotMaskedProbability { get; init; }
    public float DecodedSpotRawProbability { get; init; }
    public float JointScoreMargin { get; init; }
    public PositioningV3TopSpotCandidate[] DecodedSpotTop5 { get; init; } = Array.Empty<PositioningV3TopSpotCandidate>();
    public PositioningV3TopSpotCandidate[] RawSpotTop5 { get; init; } = Array.Empty<PositioningV3TopSpotCandidate>();

    // Head 5 & 6: Transition (7) e Exit Trigger (8) + ConfidenceByHead (6)
    public int TransitionId { get; init; } = -1;
    public string TransitionName { get; init; } = "UNKNOWN";
    public int ExitTriggerId { get; init; } = -1;
    public string ExitTriggerName { get; init; } = "UNKNOWN";
    public float[] ConfidenceByHead { get; init; } = Array.Empty<float>();

    // Máscaras aplicadas e telemetria AuthoritativeCanaryMask
    public bool[] TeamSideMask { get; init; } = Array.Empty<bool>();
    public bool[] RuntimeCandidateMask { get; init; } = Array.Empty<bool>();
    public bool[] ContextualStructuralMask { get; init; } = Array.Empty<bool>();
    public bool[] EffectiveCandidateMask { get; init; } = Array.Empty<bool>();
    public int TeamSideEligibleCount { get; init; }
    public int RuntimeEligibleCount { get; init; }
    public int ContextualStructuralEligibleCount { get; init; }
    public int EffectiveEligibleCount { get; init; }
    public int AuthoritativeCanaryEligibleCount { get; init; }
    public bool SelectedSpotInAuthoritativeCanaryMask { get; init; }

    // Contadores estritos de Shadow-only
    public bool DestinationOverwritten => false;
    public bool UtilityOverwritten => false;
    public bool AuthorityGranted => false;
    public int GrantsIssued => 0;
    public int LeasesAcquired => 0;
}

/// <summary>
/// Adaptador dedicado do modelo ONNX Positioning V3 (8 inputs / 14 outputs),
/// estritamente isolado do V2 e restrito a Shadow Mode na Macrofase 2B.10.15.
/// </summary>
public sealed class PositioningTransformerV3Service : IDisposable
{
    public const string DefaultModelFileName = "de_mirage_positioning_hybrid_v3_candidate.onnx";
    public const string DefaultExternalDataFileName = "positioning_transformer_hybrid_v3_candidate.onnx.data";
    public const string ExpectedOnnxSha256 = "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a";
    public const string ExpectedExternalDataSha256 = "35b043842a7f45c8eaac50b8a20def7030badeff378eb91908c59076e4a6a594";
    public const string NoValidCandidateCode = "NEURAL_NO_VALID_CANDIDATE";

    public const int ExpectedInputCount = 8;
    public const int ExpectedOutputCount = 14;
    public const int CausalStateCount = 7;
    public const int SectorCount = 5;
    public const int SpotCount = PositioningTransformerContract.CandidateSpotCount; // 53

    public static readonly string[] ExpectedInputNamesV3 =
    {
        "self_history",
        "teammates",
        "temporal_mask",
        "teammate_mask",
        "candidate_mask",
        "team_idx",
        "role_idx",
        "stage_idx"
    };

    public static readonly string[] ExpectedOutputNamesV3 =
    {
        "state_logits",
        "state_id",
        "sector_transition_logits",
        "next_sector_logits",
        "next_sector_id",
        "spot_logits_raw",
        "spot_logits_masked",
        "selected_spot_id",
        "has_valid_candidate",
        "transition_logits",
        "transition_id",
        "exit_trigger_logits",
        "exit_trigger_id",
        "confidence_by_head"
    };

    public static readonly string[] CausalStateNames =
    {
        "TRANSIT",
        "CLEARANCE",
        "STAGING",
        "HOLD",
        "OBJECTIVE",
        "RETAKE",
        "SAVE"
    };

    public static readonly bool[] CausalStateCandidateMask =
    {
        true,   // TRANSIT
        true,   // CLEARANCE
        true,   // STAGING
        true,   // HOLD
        false,  // OBJECTIVE (support=0 / bloqueado de decoded argmax)
        false,  // RETAKE (support=0 / bloqueado de decoded argmax)
        false   // SAVE (support=0 / bloqueado de decoded argmax)
    };

    public static readonly string[] SectorTransitionNames = { "NO_TRANSITION", "TRANSITION_OCCURS" };
    public static readonly string[] NextSectorNames = { "A", "B", "MID", "CT", "T" };
    public static readonly string[] TransitionNames = { "ADVANCE", "HOLD", "FALLBACK", "ROTATE", "CONVERGE", "COVER", "LURK" };
    public static readonly string[] ExitTriggerNames =
    {
        "TIME",
        "CONTACT",
        "FIRST_KILL",
        "TEAMMATE_DEATH",
        "BOMB_SPOTTED",
        "BOMB_PLANTED",
        "UTILITY_EXPIRED",
        "TACTIC_REVISION"
    };

    // Contrato canônico de mirage_spot_catalog_v3.json (53 spots).
    public static readonly string[] CatalogSides =
    {
        "ANY", "ANY", "ANY", "ANY", "TR",  "CT",  "ANY", "CT",  "CT",  "CT",
        "CT",  "CT",  "CT",  "TR",  "TR",  "TR",  "TR",  "CT",  "CT",  "CT",
        "CT",  "CT",  "CT",  "CT",  "CT",  "CT",  "CT",  "ANY", "ANY", "TR",
        "TR",  "ANY", "CT",  "CT",  "ANY", "TR",  "ANY", "ANY", "TR",  "TR",
        "CT",  "CT",  "CT",  "CT",  "ANY", "ANY", "ANY", "ANY", "ANY", "TR",
        "CT",  "CT",  "CT"
    };

    // Macro-setores canônicos de mirage_spot_catalog_v3.json (53 spots).
    public static readonly string[] CatalogMacros =
    {
        "B",   "B",   "B",   "B",   "B",   "B",   "B",   "B",   "B",   "B",
        "B",   "B",   "B",   "B",   "B",   "B",   "B",   "CT",  "A",   "A",
        "A",   "A",   "A",   "CT",  "A",   "A",   "A",   "A",   "A",   "A",
        "A",   "A",   "MID", "MID", "MID", "MID", "MID", "MID", "B",   "B",
        "B",   "B",   "B",   "MID", "MID", "MID", "A",   "A",   "A",   "A",
        "A",   "MID", "A"
    };

    // Máscara de treino supervisionado (51/53; índices 15 e 16 false).
    public static readonly bool[] SupervisedSpotMask =
    {
        true, true, true, true, true, true, true, true, true, true,
        true, true, true, true, true, false, false, true, true, true,
        true, true, true, true, true, true, true, true, true, true,
        true, true, true, true, true, true, true, true, true, true,
        true, true, true, true, true, true, true, true, true, true,
        true, true, true
    };

    // AuthoritativeCanaryMask canônica (22/53 spots) — estritamente TELEMETRIA em Shadow 2B.10.15.
    public static readonly bool[] AuthoritativeCanaryMask =
    {
        true,  true,  false, false, false, true,  true,  false, false, false,
        false, false, false, true,  false, false, false, false, false, false,
        false, false, false, false, false, false, false, true,  true,  false,
        true,  true,  true,  false, true,  false, true,  true,  true,  true,
        false, true,  true,  false, true,  true,  true,  true,  false, true,
        false, false, false
    };

    private readonly object _loadLock = new();
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private readonly object _metricsLock = new();
    private readonly List<double> _latenciesMs = new();

    private InferenceSession? _session;
    private bool _disposed;
    private long _totalInferences;
    private long _failureCount;
    private long _noValidCandidateCount;
    private long _unsupportedRawStateCount;

    public PositioningV3AdapterConfig Config { get; }
    public string LoadedModelPath { get; private set; } = string.Empty;
    public string LoadedExternalDataPath { get; private set; } = string.Empty;
    public string LoadedModelSha256 { get; private set; } = string.Empty;
    public string LoadedExternalDataSha256 { get; private set; } = string.Empty;
    public string LastLoadError { get; private set; } = string.Empty;
    public bool WarmupStarted { get; private set; }
    public bool WarmupSuccess { get; private set; }
    public double WarmupDurationMs { get; private set; }
    public IReadOnlyList<string> InputNames { get; private set; } = Array.Empty<string>();
    public IReadOnlyList<string> OutputNames { get; private set; } = Array.Empty<string>();
    public bool IsLoaded => _session != null && WarmupSuccess && !_disposed;
    public long TotalInferences => Interlocked.Read(ref _totalInferences);
    public long FailureCount => Interlocked.Read(ref _failureCount);
    public long NoValidCandidateCount => Interlocked.Read(ref _noValidCandidateCount);
    public long UnsupportedRawStateCount => Interlocked.Read(ref _unsupportedRawStateCount);
    public long AuthorityLeasesIssued => 0L;
    public long AuthorityGrantsIssued => 0L;

    public PositioningTransformerV3Service(PositioningV3AdapterConfig? config = null)
    {
        Config = config ?? PositioningV3AdapterConfig.FromEnvironment();
    }

    public bool LoadModel(
        string modelPath,
        string? expectedModelSha256 = ExpectedOnnxSha256,
        string? expectedExternalDataSha256 = ExpectedExternalDataSha256,
        string externalDataFileName = DefaultExternalDataFileName)
    {
        lock (_loadLock)
        {
            if (_disposed) return false;
            WarmupStarted = false;
            WarmupSuccess = false;
            WarmupDurationMs = 0.0;
            LastLoadError = string.Empty;
            _session?.Dispose();
            _session = null;
            LoadedModelPath = string.Empty;
            LoadedExternalDataPath = string.Empty;
            LoadedModelSha256 = string.Empty;
            LoadedExternalDataSha256 = string.Empty;

            if (string.IsNullOrWhiteSpace(modelPath) || !File.Exists(modelPath))
            {
                LastLoadError = "MODEL_FILE_MISSING";
                return false;
            }

            string dir = Path.GetDirectoryName(Path.GetFullPath(modelPath)) ?? string.Empty;
            string extPath = Path.Combine(dir, externalDataFileName);
            if (!File.Exists(extPath))
            {
                LastLoadError = "EXTERNAL_DATA_MISSING";
                return false;
            }

            try
            {
                string modelSha = ComputeFileSha256(modelPath);
                string extSha = ComputeFileSha256(extPath);
                if (!string.IsNullOrWhiteSpace(expectedModelSha256) &&
                    !string.Equals(modelSha, expectedModelSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    LastLoadError = "ONNX_SHA256_MISMATCH";
                    return false;
                }
                if (!string.IsNullOrWhiteSpace(expectedExternalDataSha256) &&
                    !string.Equals(extSha, expectedExternalDataSha256.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    LastLoadError = "EXTERNAL_DATA_SHA256_MISMATCH";
                    return false;
                }

                var opts = new SessionOptions
                {
                    InterOpNumThreads = 1,
                    IntraOpNumThreads = 1,
                    GraphOptimizationLevel = GraphOptimizationLevel.ORT_ENABLE_EXTENDED
                };
                opts.AddSessionConfigEntry("session.intra_op.allow_spinning", "0");
                opts.AddSessionConfigEntry("session.inter_op.allow_spinning", "0");
                var session = new InferenceSession(modelPath, opts);
                var inNames = session.InputMetadata.Keys.ToArray();
                var outNames = session.OutputMetadata.Keys.ToArray();

                if (inNames.Length != ExpectedInputCount ||
                    !ExpectedInputNamesV3.All(n => session.InputMetadata.ContainsKey(n)))
                {
                    session.Dispose();
                    LastLoadError = $"INPUT_CONTRACT_MISMATCH:{inNames.Length}";
                    return false;
                }
                if (outNames.Length != ExpectedOutputCount ||
                    !ExpectedOutputNamesV3.All(n => session.OutputMetadata.ContainsKey(n)))
                {
                    session.Dispose();
                    LastLoadError = $"OUTPUT_CONTRACT_MISMATCH:{outNames.Length}";
                    return false;
                }

                _session = session;
                InputNames = inNames;
                OutputNames = outNames;
                LoadedModelPath = Path.GetFullPath(modelPath);
                LoadedExternalDataPath = extPath;
                LoadedModelSha256 = modelSha;
                LoadedExternalDataSha256 = extSha;

                WarmupStarted = true;
                var sw = Stopwatch.StartNew();
                var warmInput = CreateWarmupInput();
                var warmPreds = RunSessionLocked(warmInput);
                sw.Stop();
                WarmupDurationMs = sw.Elapsed.TotalMilliseconds;
                WarmupSuccess = warmPreds.Length == 1 && warmPreds[0].InferenceSuccess;
                if (!WarmupSuccess)
                {
                    _session.Dispose();
                    _session = null;
                    LastLoadError = "WARMUP_FAILED";
                    return false;
                }
                return true;
            }
            catch (Exception ex)
            {
                _session?.Dispose();
                _session = null;
                LastLoadError = $"LOAD_EXCEPTION:{ex.GetType().Name}:{ex.Message}";
                return false;
            }
        }
    }

    public PositioningV3ShadowPrediction[] PredictShadowBatch(
        PositioningShadowInferenceInput input,
        bool[]? contextualStructuralMaskOverride = null,
        bool[]? forcedEmptyRows = null)
    {
        int b = Math.Max(1, input?.BatchSize ?? 1);
        PositioningV3ShadowPrediction[] MakeFailureBatch(string reason, bool inputValid, double latMs = 0.0)
        {
            Interlocked.Increment(ref _failureCount);
            var arr = new PositioningV3ShadowPrediction[b];
            for (int i = 0; i < b; i++)
            {
                arr[i] = new PositioningV3ShadowPrediction
                {
                    InputValid = inputValid,
                    InferenceSuccess = false,
                    HasValidCandidate = false,
                    OnnxHasValidCandidate = false,
                    FallbackToUtility = true,
                    FallbackReason = reason,
                    RejectionReason = reason,
                    LatencyMs = latMs,
                    RawStateName = "FALLBACK",
                    DecodedStateName = "FALLBACK",
                    DecodedSpotId = NoValidCandidateCode,
                    DecodedSectorName = NoValidCandidateCode
                };
            }
            return arr;
        }

        if (_disposed || _session == null || !WarmupSuccess)
            return MakeFailureBatch(string.IsNullOrEmpty(LastLoadError) ? "V3_MODEL_NOT_LOADED" : LastLoadError, false);

        var (valid, err) = ValidateInput(input!);
        if (!valid)
            return MakeFailureBatch(err, false);

        bool acquired = false;
        try
        {
            acquired = _sessionGate.Wait(200);
            if (!acquired)
                return MakeFailureBatch("V3_SESSION_TIMEOUT", true);

            if (_session == null || _disposed)
                return MakeFailureBatch("V3_MODEL_NOT_LOADED", true);

            Interlocked.Increment(ref _totalInferences);
            long t0 = Stopwatch.GetTimestamp();
            var preds = RunSessionLocked(input!, contextualStructuralMaskOverride, forcedEmptyRows);
            double latMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
            lock (_metricsLock)
            {
                _latenciesMs.Add(latMs);
            }
            for (int i = 0; i < preds.Length; i++)
            {
                if (!preds[i].HasValidCandidate) Interlocked.Increment(ref _noValidCandidateCount);
                if (preds[i].RawStateIsUnsupported) Interlocked.Increment(ref _unsupportedRawStateCount);
            }
            return preds;
        }
        catch (Exception ex)
        {
            return MakeFailureBatch($"V3_ONNX_EXCEPTION:{ex.GetType().Name}", true);
        }
        finally
        {
            if (acquired) _sessionGate.Release();
        }
    }

    public static (bool IsValid, string Reason) ValidateInput(PositioningShadowInferenceInput input)
    {
        if (input == null) return (false, "V3_INPUT_NULL");
        if (!string.Equals(input.MapName, "de_mirage", StringComparison.OrdinalIgnoreCase))
            return (false, "V3_NON_MIRAGE_MAP_SKIPPED");
        if (input.HasRoundBoundaryCrossing)
            return (false, "V3_ROUND_BOUNDARY_CROSSING");
        int b = input.BatchSize;
        if (b <= 0) return (false, "V3_EMPTY_BATCH");

        if (input.SelfHistory.Length != b * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.FeatureCount)
            return (false, "V3_SELF_HISTORY_SHAPE");
        if (input.Teammates.Length != b * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots * PositioningTransformerContract.FeatureCount)
            return (false, "V3_TEAMMATES_SHAPE");
        if (input.TemporalMask.Length != b * PositioningTransformerContract.SequenceLength)
            return (false, "V3_TEMPORAL_MASK_SHAPE");
        if (input.TeammateMask.Length != b * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots)
            return (false, "V3_TEAMMATE_MASK_SHAPE");
        if (input.CandidateMask.Length != b * SpotCount)
            return (false, "V3_CANDIDATE_MASK_SHAPE");
        if (input.TeamIdx.Length != b || input.RoleIdx.Length != b || input.StageIdx.Length != b)
            return (false, "V3_CONTEXT_IDX_SHAPE");

        for (int i = 0; i < input.SelfHistory.Length; i++)
        {
            if (!float.IsFinite(input.SelfHistory[i])) return (false, "V3_NON_FINITE_SELF_HISTORY");
        }
        for (int i = 0; i < input.Teammates.Length; i++)
        {
            if (!float.IsFinite(input.Teammates[i])) return (false, "V3_NON_FINITE_TEAMMATES");
        }
        return (true, string.Empty);
    }

    public static bool[] BuildTeamSideMask(long teamIdx)
    {
        var mask = new bool[SpotCount];
        for (int s = 0; s < SpotCount; s++)
        {
            string side = CatalogSides[s];
            mask[s] = teamIdx switch
            {
                0 => side == "CT" || side == "ANY",
                1 => side == "TR" || side == "ANY",
                _ => true
            };
        }
        return mask;
    }

    public static bool[] BuildContextualStructuralMask(bool[]? structuralOverride = null)
    {
        var mask = new bool[SpotCount];
        for (int s = 0; s < SpotCount; s++)
        {
            bool structural = !string.Equals(CatalogMacros[s], "DYNAMIC", StringComparison.OrdinalIgnoreCase);
            if (structuralOverride != null && structuralOverride.Length == SpotCount)
            {
                structural = structural && structuralOverride[s];
            }
            mask[s] = structural;
        }
        return mask;
    }

    public static int CanonicalSectorIndexOfSpot(int spotIndex)
    {
        if (spotIndex < 0 || spotIndex >= SpotCount) return -1;
        if (!PositioningSpotSemanticContract.TryGetNeuralSectorByIndex(spotIndex, out string sec))
            sec = CatalogMacros[spotIndex];
        return MapSectorNameToIndex(sec);
    }

    public static int MapSectorNameToIndex(string sector) =>
        CanonicalSectorNormalizer.ToSectorHeadIndex(CanonicalSectorNormalizer.Normalize(sector));

    public static PositioningV3ShadowPrediction DecodeRowForTest(
        float[] stateLogits7,
        float[] nextSectorLogits5,
        float[] spotLogitsRaw53,
        float[] spotLogitsMasked53,
        bool[] teamSideMask53,
        bool[] runtimeCandidateMask53,
        bool[] contextualStructuralMask53,
        bool onnxHasValidCandidate,
        double latencyMs = 0.0)
    {
        var effMask = new bool[SpotCount];
        for (int s = 0; s < SpotCount; s++)
            effMask[s] = teamSideMask53[s] && runtimeCandidateMask53[s] && contextualStructuralMask53[s];

        return DecodeSingleRow(
            row: 0,
            batchSize: 1,
            stateLogits: stateLogits7,
            sectorTransitionLogits: new float[2],
            nextSectorLogits: nextSectorLogits5,
            spotLogitsRaw: spotLogitsRaw53,
            spotLogitsMasked: spotLogitsMasked53,
            onnxHasValidCandidate: onnxHasValidCandidate,
            transitionLogits: new float[7],
            exitTriggerLogits: new float[8],
            confidenceByHead: new float[6],
            teamSideMask: teamSideMask53,
            runtimeMask: runtimeCandidateMask53,
            structuralMask: contextualStructuralMask53,
            effectiveMask: effMask,
            latencyMs: latencyMs);
    }

    private PositioningV3ShadowPrediction[] RunSessionLocked(
        PositioningShadowInferenceInput input,
        bool[]? contextualStructuralMaskOverride = null,
        bool[]? forcedEmptyRows = null)
    {
        int b = input.BatchSize;
        var teamSideMasks = new bool[b][];
        var runtimeMasks = new bool[b][];
        var structuralMasks = new bool[b][];
        var effectiveMasks = new bool[b][];
        var flatEffectiveMask = new bool[b * SpotCount];

        var baseStructural = BuildContextualStructuralMask(contextualStructuralMaskOverride);
        for (int r = 0; r < b; r++)
        {
            long tIdx = input.TeamIdx.Length > r ? input.TeamIdx[r] : 2L;
            bool forceEmpty = forcedEmptyRows != null && r < forcedEmptyRows.Length && forcedEmptyRows[r];
            teamSideMasks[r] = BuildTeamSideMask(tIdx);
            runtimeMasks[r] = new bool[SpotCount];
            structuralMasks[r] = (bool[])baseStructural.Clone();
            effectiveMasks[r] = new bool[SpotCount];
            for (int s = 0; s < SpotCount; s++)
            {
                bool rt = !forceEmpty && input.CandidateMask[r * SpotCount + s];
                runtimeMasks[r][s] = rt;
                bool eff = !forceEmpty && teamSideMasks[r][s] && rt && structuralMasks[r][s];
                effectiveMasks[r][s] = eff;
                flatEffectiveMask[r * SpotCount + s] = eff;
            }
        }

        var selfTensor = new DenseTensor<float>(input.SelfHistory, new[] { b, PositioningTransformerContract.SequenceLength, PositioningTransformerContract.FeatureCount });
        var tmTensor = new DenseTensor<float>(input.Teammates, new[] { b, PositioningTransformerContract.SequenceLength, PositioningTransformerContract.TeammateSlots, PositioningTransformerContract.FeatureCount });
        var tMaskTensor = new DenseTensor<float>(input.TemporalMask, new[] { b, PositioningTransformerContract.SequenceLength });
        var tmMaskTensor = new DenseTensor<float>(input.TeammateMask, new[] { b, PositioningTransformerContract.SequenceLength, PositioningTransformerContract.TeammateSlots });
        var candTensor = new DenseTensor<bool>(flatEffectiveMask, new[] { b, SpotCount });
        var teamTensor = new DenseTensor<long>(input.TeamIdx, new[] { b });
        var roleTensor = new DenseTensor<long>(input.RoleIdx, new[] { b });
        var stageTensor = new DenseTensor<long>(input.StageIdx, new[] { b });

        var inputs = new List<NamedOnnxValue>(ExpectedInputCount)
        {
            NamedOnnxValue.CreateFromTensor("self_history", selfTensor),
            NamedOnnxValue.CreateFromTensor("teammates", tmTensor),
            NamedOnnxValue.CreateFromTensor("temporal_mask", tMaskTensor),
            NamedOnnxValue.CreateFromTensor("teammate_mask", tmMaskTensor),
            NamedOnnxValue.CreateFromTensor("candidate_mask", candTensor),
            NamedOnnxValue.CreateFromTensor("team_idx", teamTensor),
            NamedOnnxValue.CreateFromTensor("role_idx", roleTensor),
            NamedOnnxValue.CreateFromTensor("stage_idx", stageTensor)
        };

        long t0 = Stopwatch.GetTimestamp();
        using var results = _session!.Run(inputs);
        double latMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;

        var byName = results.ToDictionary(r => r.Name, r => r, StringComparer.Ordinal);
        if (!byName.TryGetValue("has_valid_candidate", out var hasValidVal))
            throw new InvalidOperationException("ONNX V3 output 'has_valid_candidate' missing.");

        var stateLogits = byName["state_logits"].AsEnumerable<float>().ToArray();
        var secTransLogits = byName["sector_transition_logits"].AsEnumerable<float>().ToArray();
        var nextSecLogits = byName["next_sector_logits"].AsEnumerable<float>().ToArray();
        var spotRawLogits = byName["spot_logits_raw"].AsEnumerable<float>().ToArray();
        var spotMaskedLogits = byName["spot_logits_masked"].AsEnumerable<float>().ToArray();
        var hasValidCand = hasValidVal.AsEnumerable<bool>().ToArray();
        var transLogits = byName["transition_logits"].AsEnumerable<float>().ToArray();
        var exitTrigLogits = byName["exit_trigger_logits"].AsEnumerable<float>().ToArray();
        var confByHead = byName["confidence_by_head"].AsEnumerable<float>().ToArray();

        var preds = new PositioningV3ShadowPrediction[b];
        for (int r = 0; r < b; r++)
        {
            preds[r] = DecodeSingleRow(
                row: r,
                batchSize: b,
                stateLogits: stateLogits,
                sectorTransitionLogits: secTransLogits,
                nextSectorLogits: nextSecLogits,
                spotLogitsRaw: spotRawLogits,
                spotLogitsMasked: spotMaskedLogits,
                onnxHasValidCandidate: r < hasValidCand.Length && hasValidCand[r],
                transitionLogits: transLogits,
                exitTriggerLogits: exitTrigLogits,
                confidenceByHead: confByHead,
                teamSideMask: teamSideMasks[r],
                runtimeMask: runtimeMasks[r],
                structuralMask: structuralMasks[r],
                effectiveMask: effectiveMasks[r],
                latencyMs: latMs);
        }
        return preds;
    }

    private static PositioningV3ShadowPrediction DecodeSingleRow(
        int row,
        int batchSize,
        float[] stateLogits,
        float[] sectorTransitionLogits,
        float[] nextSectorLogits,
        float[] spotLogitsRaw,
        float[] spotLogitsMasked,
        bool onnxHasValidCandidate,
        float[] transitionLogits,
        float[] exitTriggerLogits,
        float[] confidenceByHead,
        bool[] teamSideMask,
        bool[] runtimeMask,
        bool[] structuralMask,
        bool[] effectiveMask,
        double latencyMs)
    {
        _ = batchSize;

        // 1. Causal State: bruto 7 vs mascarado 4 (OBJECTIVE=4, RETAKE=5, SAVE=6 bloqueados)
        var rawStateProbs = ComputeSoftmaxSlice(stateLogits, row * CausalStateCount, CausalStateCount, null);
        int rawStateId = Argmax(rawStateProbs);
        bool rawUnsupported = rawStateId >= 4;
        float unsupportedMass = 0f;
        for (int i = 4; i < CausalStateCount; i++) unsupportedMass += rawStateProbs[i];

        var maskedStateProbs = ComputeSoftmaxSlice(stateLogits, row * CausalStateCount, CausalStateCount, CausalStateCandidateMask);
        int decStateId = ArgmaxTop2(maskedStateProbs, CausalStateCandidateMask, out float decStateConf, out _, out float decStateMargin);

        // 2. Sector Transition & Next Sector
        var secTransProbs = ComputeSoftmaxSlice(sectorTransitionLogits, row * 2, 2, null);
        int rawSecTransId = Argmax(secTransProbs);

        var rawNextSecProbs = ComputeSoftmaxSlice(nextSectorLogits, row * SectorCount, SectorCount, null);
        int rawNextSecId = ArgmaxTop2(rawNextSecProbs, null, out _, out _, out float rawNextSecMargin);

        // 3. Transition & Exit Trigger & ConfidenceByHead
        var transProbs = ComputeSoftmaxSlice(transitionLogits, row * 7, 7, null);
        int transId = Argmax(transProbs);
        var exitProbs = ComputeSoftmaxSlice(exitTriggerLogits, row * 8, 8, null);
        int exitId = Argmax(exitProbs);
        var confSlice = new float[6];
        Array.Copy(confidenceByHead, row * 6, confSlice, 0, Math.Min(6, confidenceByHead.Length - row * 6));

        // 4. Spot Raw & Masked
        var rawSpotProbs = ComputeSoftmaxSlice(spotLogitsRaw, row * SpotCount, SpotCount, null);
        int rawSpotTop1 = Argmax(rawSpotProbs);

        var logpSpotRaw = ComputeLogSoftmaxSlice(spotLogitsRaw, row * SpotCount, SpotCount);
        var logpSec = ComputeLogSoftmaxSlice(nextSectorLogits, row * SectorCount, SectorCount);

        bool anyEffective = false;
        int sideCnt = 0, rtCnt = 0, stCnt = 0, effCnt = 0, canCnt = 0;
        for (int s = 0; s < SpotCount; s++)
        {
            if (teamSideMask[s]) sideCnt++;
            if (runtimeMask[s]) rtCnt++;
            if (structuralMask[s]) stCnt++;
            if (effectiveMask[s])
            {
                effCnt++;
                anyEffective = true;
            }
            if (effectiveMask[s] && AuthoritativeCanaryMask[s]) canCnt++;
        }

        bool hasValidCandidate = onnxHasValidCandidate && anyEffective;
        var maskedSpotProbs = hasValidCandidate
            ? ComputeSoftmaxSlice(spotLogitsMasked, row * SpotCount, SpotCount, effectiveMask)
            : new float[SpotCount];

        float maskedTop1Prob = 0f;
        float maskedSpotMargin = 0f;
        int maskedSpotTop1 = -1;
        if (hasValidCandidate)
        {
            maskedSpotTop1 = ArgmaxTop2(maskedSpotProbs, effectiveMask, out maskedTop1Prob, out _, out maskedSpotMargin);
        }

        // 5. Joint Decoder setor-spot sobre effectiveMask (fail-closed se !hasValidCandidate)
        var rawTop5 = BuildRawSpotTop5(rawSpotProbs);
        int decSpotIdx = -1;
        string decSpotId = NoValidCandidateCode;
        int decSectorId = -1;
        string decSectorName = NoValidCandidateCode;
        float decJointScore = float.NegativeInfinity;
        float decMaskedProb = 0f;
        float decRawProb = 0f;
        float jointMargin = 0f;
        bool inCanary = false;
        var decTop5 = Array.Empty<PositioningV3TopSpotCandidate>();
        string rejectionReason = rawUnsupported ? "UNSUPPORTED_RAW_CAUSAL_STATE_OBSERVED" : string.Empty;

        if (hasValidCandidate)
        {
            var ranked = new List<PositioningV3TopSpotCandidate>(effCnt);
            for (int s = 0; s < SpotCount; s++)
            {
                if (!effectiveMask[s]) continue;
                int secIdx = CanonicalSectorIndexOfSpot(s);
                double secLp = (secIdx >= 0 && secIdx < SectorCount) ? logpSec[secIdx] : -20.0;
                double jScore = logpSpotRaw[s] + secLp;
                PositioningSpotSemanticContract.TryGetCanonicalId(s, out string sid);
                string secName = (secIdx >= 0 && secIdx < NextSectorNames.Length) ? NextSectorNames[secIdx] : CatalogMacros[s];
                ranked.Add(new PositioningV3TopSpotCandidate
                {
                    SpotIndex = s,
                    SpotId = sid,
                    Sector = secName,
                    JointScore = (float)jScore,
                    MaskedProbability = maskedSpotProbs[s],
                    RawProbability = rawSpotProbs[s],
                    InAuthoritativeCanaryMask = AuthoritativeCanaryMask[s]
                });
            }
            ranked.Sort((a, b) => b.JointScore.CompareTo(a.JointScore));
            if (ranked.Count > 0)
            {
                var best = ranked[0];
                decSpotIdx = best.SpotIndex;
                decSpotId = best.SpotId;
                decSectorName = best.Sector;
                decSectorId = MapSectorNameToIndex(best.Sector);
                decJointScore = best.JointScore;
                decMaskedProb = best.MaskedProbability;
                decRawProb = best.RawProbability;
                inCanary = best.InAuthoritativeCanaryMask;
                jointMargin = ranked.Count > 1 ? (ranked[0].JointScore - ranked[1].JointScore) : 1.0f;

                int topK = Math.Min(5, ranked.Count);
                decTop5 = new PositioningV3TopSpotCandidate[topK];
                for (int k = 0; k < topK; k++)
                {
                    decTop5[k] = new PositioningV3TopSpotCandidate
                    {
                        Rank = k + 1,
                        SpotIndex = ranked[k].SpotIndex,
                        SpotId = ranked[k].SpotId,
                        Sector = ranked[k].Sector,
                        JointScore = ranked[k].JointScore,
                        MaskedProbability = ranked[k].MaskedProbability,
                        RawProbability = ranked[k].RawProbability,
                        InAuthoritativeCanaryMask = ranked[k].InAuthoritativeCanaryMask
                    };
                }
            }
            else
            {
                hasValidCandidate = false;
                rejectionReason = NoValidCandidateCode;
            }
        }
        else
        {
            rejectionReason = NoValidCandidateCode;
        }

        string rawSpotId = PositioningSpotSemanticContract.TryGetCanonicalId(rawSpotTop1, out var rsId) ? rsId : "UNKNOWN";
        string maskedSpotId = (maskedSpotTop1 >= 0 && PositioningSpotSemanticContract.TryGetCanonicalId(maskedSpotTop1, out var msId))
            ? msId
            : NoValidCandidateCode;

        return new PositioningV3ShadowPrediction
        {
            InputValid = true,
            InferenceSuccess = true,
            HasValidCandidate = hasValidCandidate,
            OnnxHasValidCandidate = onnxHasValidCandidate,
            FallbackToUtility = true,
            FallbackReason = hasValidCandidate ? "SHADOW_ONLY_UTILITY_ACTIVE" : NoValidCandidateCode,
            RejectionReason = rejectionReason,
            LatencyMs = latencyMs,

            RawStateId = rawStateId,
            RawStateName = (rawStateId >= 0 && rawStateId < CausalStateNames.Length) ? CausalStateNames[rawStateId] : "UNKNOWN",
            RawStateProbabilities = rawStateProbs,
            RawStateIsUnsupported = rawUnsupported,
            UnsupportedRawStateMass = unsupportedMass,
            DecodedStateId = decStateId,
            DecodedStateName = (decStateId >= 0 && decStateId < CausalStateNames.Length) ? CausalStateNames[decStateId] : "FALLBACK",
            MaskedStateProbabilities = maskedStateProbs,
            DecodedStateConfidence = decStateConf,
            DecodedStateMargin = decStateMargin,
            WouldTriggerUnsupportedStateFallbackIfAuthoritative = rawUnsupported,

            RawSectorTransitionId = rawSecTransId,
            RawSectorTransitionName = (rawSecTransId >= 0 && rawSecTransId < SectorTransitionNames.Length) ? SectorTransitionNames[rawSecTransId] : "UNKNOWN",
            SectorTransitionProbabilities = secTransProbs,

            RawNextSectorId = rawNextSecId,
            RawNextSectorName = (rawNextSecId >= 0 && rawNextSecId < NextSectorNames.Length) ? NextSectorNames[rawNextSecId] : "UNKNOWN",
            RawNextSectorProbabilities = rawNextSecProbs,
            RawNextSectorMargin = rawNextSecMargin,

            DecodedSectorId = decSectorId,
            DecodedSectorName = decSectorName,

            RawSpotTop1Index = rawSpotTop1,
            RawSpotTop1Id = rawSpotId,
            RawSpotTop1Probability = rawSpotTop1 >= 0 ? rawSpotProbs[rawSpotTop1] : 0f,
            RawSpotProbabilities = rawSpotProbs,

            MaskedSpotTop1Index = maskedSpotTop1,
            MaskedSpotTop1Id = maskedSpotId,
            MaskedSpotTop1Probability = maskedTop1Prob,
            MaskedSpotMargin = maskedSpotMargin,
            MaskedSpotProbabilities = maskedSpotProbs,

            DecodedSpotIndex = decSpotIdx,
            DecodedSpotId = decSpotId,
            DecodedSpotJointScore = decJointScore,
            DecodedSpotMaskedProbability = decMaskedProb,
            DecodedSpotRawProbability = decRawProb,
            JointScoreMargin = jointMargin,
            DecodedSpotTop5 = decTop5,
            RawSpotTop5 = rawTop5,

            TransitionId = transId,
            TransitionName = (transId >= 0 && transId < TransitionNames.Length) ? TransitionNames[transId] : "UNKNOWN",
            ExitTriggerId = exitId,
            ExitTriggerName = (exitId >= 0 && exitId < ExitTriggerNames.Length) ? ExitTriggerNames[exitId] : "UNKNOWN",
            ConfidenceByHead = confSlice,

            TeamSideMask = teamSideMask,
            RuntimeCandidateMask = runtimeMask,
            ContextualStructuralMask = structuralMask,
            EffectiveCandidateMask = effectiveMask,
            TeamSideEligibleCount = sideCnt,
            RuntimeEligibleCount = rtCnt,
            ContextualStructuralEligibleCount = stCnt,
            EffectiveEligibleCount = effCnt,
            AuthoritativeCanaryEligibleCount = canCnt,
            SelectedSpotInAuthoritativeCanaryMask = inCanary
        };
    }

    private static PositioningV3TopSpotCandidate[] BuildRawSpotTop5(float[] rawSpotProbs)
    {
        var items = new List<PositioningV3TopSpotCandidate>(SpotCount);
        for (int s = 0; s < SpotCount; s++)
        {
            PositioningSpotSemanticContract.TryGetCanonicalId(s, out string sid);
            int secIdx = CanonicalSectorIndexOfSpot(s);
            string secName = (secIdx >= 0 && secIdx < NextSectorNames.Length) ? NextSectorNames[secIdx] : CatalogMacros[s];
            items.Add(new PositioningV3TopSpotCandidate
            {
                SpotIndex = s,
                SpotId = sid,
                Sector = secName,
                RawProbability = rawSpotProbs[s],
                MaskedProbability = 0f,
                JointScore = 0f,
                InAuthoritativeCanaryMask = AuthoritativeCanaryMask[s]
            });
        }
        items.Sort((a, b) => b.RawProbability.CompareTo(a.RawProbability));
        int k = Math.Min(5, items.Count);
        var res = new PositioningV3TopSpotCandidate[k];
        for (int i = 0; i < k; i++)
        {
            res[i] = new PositioningV3TopSpotCandidate
            {
                Rank = i + 1,
                SpotIndex = items[i].SpotIndex,
                SpotId = items[i].SpotId,
                Sector = items[i].Sector,
                RawProbability = items[i].RawProbability,
                InAuthoritativeCanaryMask = items[i].InAuthoritativeCanaryMask
            };
        }
        return res;
    }

    private static double[] ComputeLogSoftmaxSlice(float[] logits, int offset, int count)
    {
        var outArr = new double[count];
        double maxV = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            double v = logits[offset + i];
            if (double.IsFinite(v) && v > maxV) maxV = v;
        }
        if (double.IsNegativeInfinity(maxV))
        {
            double uniform = -Math.Log(count);
            Array.Fill(outArr, uniform);
            return outArr;
        }
        double sumExp = 0.0;
        for (int i = 0; i < count; i++)
        {
            double v = logits[offset + i];
            if (double.IsFinite(v)) sumExp += Math.Exp(v - maxV);
        }
        double logZ = Math.Log(sumExp + 1e-12);
        for (int i = 0; i < count; i++)
        {
            double v = logits[offset + i];
            outArr[i] = double.IsFinite(v) ? (v - maxV - logZ) : -100.0;
        }
        return outArr;
    }

    private static float[] ComputeSoftmaxSlice(float[] logits, int offset, int count, bool[]? mask)
    {
        var probs = new float[count];
        double maxV = double.NegativeInfinity;
        for (int i = 0; i < count; i++)
        {
            if (mask != null && !mask[i]) continue;
            double v = logits[offset + i];
            if (double.IsFinite(v) && v > maxV) maxV = v;
        }
        if (double.IsNegativeInfinity(maxV)) return probs;

        double sum = 0.0;
        for (int i = 0; i < count; i++)
        {
            if (mask != null && !mask[i]) continue;
            double v = logits[offset + i];
            if (!double.IsFinite(v)) continue;
            double e = Math.Exp(v - maxV);
            probs[i] = (float)e;
            sum += e;
        }
        if (sum > 0.0)
        {
            for (int i = 0; i < count; i++)
            {
                if (mask == null || mask[i]) probs[i] = (float)(probs[i] / sum);
            }
        }
        return probs;
    }

    private static int Argmax(float[] arr)
    {
        int best = -1;
        float bestVal = float.NegativeInfinity;
        for (int i = 0; i < arr.Length; i++)
        {
            if (arr[i] > bestVal)
            {
                bestVal = arr[i];
                best = i;
            }
        }
        return best;
    }

    private static int ArgmaxTop2(float[] arr, bool[]? mask, out float top1, out float top2, out float margin)
    {
        int best = -1;
        top1 = 0f;
        top2 = 0f;
        float bestVal = float.NegativeInfinity;
        float secVal = float.NegativeInfinity;
        for (int i = 0; i < arr.Length; i++)
        {
            if (mask != null && !mask[i]) continue;
            float v = arr[i];
            if (v > bestVal)
            {
                secVal = bestVal;
                bestVal = v;
                best = i;
            }
            else if (v > secVal)
            {
                secVal = v;
            }
        }
        if (best < 0)
        {
            margin = 0f;
            return -1;
        }
        top1 = bestVal;
        top2 = float.IsNegativeInfinity(secVal) ? 0f : secVal;
        margin = float.IsNegativeInfinity(secVal) ? 1.0f : (bestVal - secVal);
        return best;
    }

    private static PositioningShadowInferenceInput CreateWarmupInput()
    {
        var cand = new bool[SpotCount];
        Array.Fill(cand, true);
        return new PositioningShadowInferenceInput
        {
            BatchSize = 1,
            MapName = "de_mirage",
            RoundId = 1,
            SelfHistory = new float[PositioningTransformerContract.SequenceLength * PositioningTransformerContract.FeatureCount],
            Teammates = new float[PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots * PositioningTransformerContract.FeatureCount],
            TemporalMask = Enumerable.Repeat(1.0f, PositioningTransformerContract.SequenceLength).ToArray(),
            TeammateMask = Enumerable.Repeat(1.0f, PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots).ToArray(),
            CandidateMask = cand,
            TeamIdx = new[] { 0L },
            RoleIdx = new[] { 0L },
            StageIdx = new[] { 0L },
            ObjectiveEligible = new[] { false },
            RetakeEligible = new[] { false },
            PlayerAlive = new[] { true }
        };
    }

    public static string ComputeFileSha256(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    public (double P50, double P95, double P99) GetLatencyPercentilesMs()
    {
        lock (_metricsLock)
        {
            if (_latenciesMs.Count == 0) return (0.0, 0.0, 0.0);
            var sorted = _latenciesMs.OrderBy(x => x).ToArray();
            return (
                Percentile(sorted, 0.50),
                Percentile(sorted, 0.95),
                Percentile(sorted, 0.99));
        }
    }

    private static double Percentile(double[] sorted, double p)
    {
        if (sorted.Length == 0) return 0.0;
        double idx = p * (sorted.Length - 1);
        int lo = (int)Math.Floor(idx);
        int hi = Math.Min(sorted.Length - 1, lo + 1);
        double frac = idx - lo;
        return sorted[lo] * (1.0 - frac) + sorted[hi] * frac;
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        lock (_loadLock)
        {
            _session?.Dispose();
            _session = null;
        }
        _sessionGate.Dispose();
    }
}
