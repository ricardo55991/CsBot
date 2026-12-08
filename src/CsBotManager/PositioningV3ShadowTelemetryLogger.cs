using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace CsBotManager;

/// <summary>
/// Registro estruturado lado a lado (V2 baseline + V3 Shadow + Utility AI), Macrofase 2B.10.15 Fase 9.
/// </summary>
public sealed class PositioningV3ShadowTelemetryRecord
{
    public string TimestampUtc { get; init; } = DateTimeOffset.UtcNow.ToString("O");
    public string RunId { get; init; } = string.Empty;
    public long PredictionCycle { get; init; }
    public int BatchIndex { get; init; }
    public int BatchCount { get; init; }
    public int BatchSize { get; init; }
    public int Tick { get; init; }
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public bool RoundIdentityValid { get; init; }
    public string Map { get; init; } = "de_mirage";
    public int Slot { get; init; }
    public string PlayerSlot { get; init; } = string.Empty;
    public string Team { get; init; } = string.Empty;
    public string ActiveModelVersionConfig { get; init; } = "V2";
    public bool V3ShadowEnabled { get; init; } = true;
    public bool V3AuthorityEnabled { get; init; } = false;
    public string V2ModelSha256 { get; init; } = string.Empty;
    public string V3OnnxSha256 { get; init; } = string.Empty;
    public string V3ExternalDataSha256 { get; init; } = string.Empty;

    public object? V2Output { get; init; }
    public object? V3RawOutput { get; init; }
    public object? V3MaskedOutput { get; init; }
    public object? V3DecodedOutput { get; init; }
    public object? CausalState { get; init; }
    public PositioningV3TopSpotCandidate[] SpotTop5 { get; init; } = Array.Empty<PositioningV3TopSpotCandidate>();
    public object? Probabilities { get; init; }
    public object? Margins { get; init; }
    public bool HasValidCandidate { get; init; }
    public bool InputValid { get; init; }
    public bool InferenceSuccess { get; init; }
    public object? Masks { get; init; }
    public string RejectionReason { get; init; } = string.Empty;
    public double LatencyMs { get; init; }
    public double V2LatencyMs { get; init; }
    public object? FormationMetadata { get; init; }
    public object? UtilityDecision { get; init; }
    public object? RestrictedRerank { get; init; }
    public object? SafeRedirect { get; init; }
    public object? CtSingleContract { get; init; }
    public bool ForcedEmptyMaskApplied { get; init; }

    public int Grants { get; init; } = 0;
    public int Leases { get; init; } = 0;
    public bool DestinationOverwritten { get; init; } = false;
}

/// <summary>
/// Writer JSONL assíncrono e thread-safe para <c>positioning_v3_shadow_telemetry.jsonl</c>.
/// </summary>
public sealed class PositioningV3ShadowTelemetryLogger : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    private readonly ConcurrentQueue<string> _queue = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _writerTask;
    private readonly string _outputPath;
    private bool _disposed;
    private long _enqueuedCount;
    private long _writtenCount;

    public string OutputPath => _outputPath;
    public long EnqueuedCount => Interlocked.Read(ref _enqueuedCount);
    public long WrittenCount => Interlocked.Read(ref _writtenCount);

    public PositioningV3ShadowTelemetryLogger(string outputPath)
    {
        _outputPath = outputPath ?? throw new ArgumentNullException(nameof(outputPath));
        string? dir = Path.GetDirectoryName(_outputPath);
        if (!string.IsNullOrWhiteSpace(dir))
            Directory.CreateDirectory(dir);
        _writerTask = Task.Run(WriterLoopAsync);
    }

    public void Enqueue(PositioningV3ShadowTelemetryRecord record)
    {
        if (_disposed || record == null) return;
        string json = JsonSerializer.Serialize(record, JsonOptions);
        _queue.Enqueue(json);
        Interlocked.Increment(ref _enqueuedCount);
        _signal.Set();
    }

    public static PositioningV3ShadowTelemetryRecord BuildRecord(
        string runId,
        long predictionCycle,
        int batchIndex,
        int batchCount,
        int batchSize,
        int tick,
        long runtimeRoundInstanceId,
        int scoreRoundId,
        bool roundIdentityValid,
        string map,
        int slot,
        string playerSlot,
        string team,
        PositioningV3AdapterConfig config,
        string v2Sha256,
        string v3OnnxSha256,
        string v3ExternalDataSha256,
        PositioningShadowPrediction? v2Pred,
        PositioningV3ShadowPrediction v3Pred,
        object? formationMetadata,
        object? utilityDecision,
        object? restrictedRerank = null,
        object? safeRedirect = null,
        object? ctSingleContract = null,
        bool forcedEmptyMaskApplied = false)
    {
        return new PositioningV3ShadowTelemetryRecord
        {
            TimestampUtc = DateTimeOffset.UtcNow.ToString("O"),
            RunId = runId,
            PredictionCycle = predictionCycle,
            BatchIndex = batchIndex,
            BatchCount = batchCount,
            BatchSize = batchSize,
            Tick = tick,
            RuntimeRoundInstanceId = runtimeRoundInstanceId,
            ScoreRoundId = scoreRoundId,
            RoundIdentityValid = roundIdentityValid,
            Map = map,
            Slot = slot,
            PlayerSlot = playerSlot,
            Team = team,
            ActiveModelVersionConfig = config.ActiveModelVersion,
            V3ShadowEnabled = config.V3ShadowEnabled,
            V3AuthorityEnabled = false,
            V2ModelSha256 = v2Sha256,
            V3OnnxSha256 = v3OnnxSha256,
            V3ExternalDataSha256 = v3ExternalDataSha256,
            V2Output = v2Pred == null ? null : new
            {
                input_valid = v2Pred.InputValid,
                inference_success = v2Pred.InferenceSuccess,
                state = v2Pred.FinalState?.ToString() ?? "FALLBACK",
                sector = v2Pred.NextSector?.ToString() ?? "FALLBACK",
                spot = v2Pred.SelectedSpotId is int v2SpotIdx && PositioningSpotSemanticContract.TryGetCanonicalId(v2SpotIdx, out string v2SpotName)
                    ? v2SpotName
                    : (v2Pred.MaskedSpotTop1Index >= 0 && PositioningSpotSemanticContract.TryGetCanonicalId(v2Pred.MaskedSpotTop1Index, out string v2MaskName)
                        ? v2MaskName
                        : "FALLBACK"),
                spot_id_raw = v2Pred.SelectedSpotId,
                spot_index = v2Pred.SelectedSpotId ?? v2Pred.MaskedSpotTop1Index,
                top1_prob = v2Pred.MaskedSpotTop1Probability,
                spot_margin = v2Pred.MaskedSpotMargin,
                state_conf = v2Pred.MaskedStateTop1Probability,
                sector_conf = v2Pred.MaskedSectorTop1Probability,
                fallback_reason = v2Pred.FallbackReason,
                latency_ms = v2Pred.LatencyMs
            },
            V3RawOutput = new
            {
                state_id = v3Pred.RawStateId,
                state_name = v3Pred.RawStateName,
                sector_transition_id = v3Pred.RawSectorTransitionId,
                sector_transition_name = v3Pred.RawSectorTransitionName,
                next_sector_id = v3Pred.RawNextSectorId,
                next_sector_name = v3Pred.RawNextSectorName,
                spot_top1_index = v3Pred.RawSpotTop1Index,
                spot_top1_id = v3Pred.RawSpotTop1Id,
                spot_top1_prob = v3Pred.RawSpotTop1Probability,
                spot_top5 = v3Pred.RawSpotTop5,
                transition_id = v3Pred.TransitionId,
                transition_name = v3Pred.TransitionName,
                exit_trigger_id = v3Pred.ExitTriggerId,
                exit_trigger_name = v3Pred.ExitTriggerName,
                confidence_by_head = v3Pred.ConfidenceByHead
            },
            V3MaskedOutput = new
            {
                state_id = v3Pred.DecodedStateId,
                state_name = v3Pred.DecodedStateName,
                spot_top1_index = v3Pred.MaskedSpotTop1Index,
                spot_top1_id = v3Pred.MaskedSpotTop1Id,
                spot_top1_prob = v3Pred.MaskedSpotTop1Probability,
                eligible_spot_count = v3Pred.EffectiveEligibleCount
            },
            V3DecodedOutput = new
            {
                state_id = v3Pred.DecodedStateId,
                state_name = v3Pred.DecodedStateName,
                sector_id = v3Pred.DecodedSectorId,
                sector_name = v3Pred.DecodedSectorName,
                spot_index = v3Pred.DecodedSpotIndex,
                spot_id = v3Pred.DecodedSpotId,
                selected_in_canary_mask = v3Pred.SelectedSpotInAuthoritativeCanaryMask,
                fallback_to_utility = true
            },
            CausalState = new
            {
                raw_state_id = v3Pred.RawStateId,
                raw_state_name = v3Pred.RawStateName,
                decoded_state_id = v3Pred.DecodedStateId,
                decoded_state_name = v3Pred.DecodedStateName,
                raw_probabilities = v3Pred.RawStateProbabilities,
                masked_probabilities = v3Pred.MaskedStateProbabilities,
                raw_is_unsupported = v3Pred.RawStateIsUnsupported,
                unsupported_raw_mass = v3Pred.UnsupportedRawStateMass,
                candidate_mask = PositioningTransformerV3Service.CausalStateCandidateMask
            },
            SpotTop5 = v3Pred.DecodedSpotTop5,
            Probabilities = new
            {
                decoded_state_conf = v3Pred.DecodedStateConfidence,
                raw_next_sector_top1_prob = v3Pred.RawNextSectorId >= 0 && v3Pred.RawNextSectorId < v3Pred.RawNextSectorProbabilities.Length
                    ? v3Pred.RawNextSectorProbabilities[v3Pred.RawNextSectorId]
                    : 0f,
                decoded_spot_masked_prob = v3Pred.DecodedSpotMaskedProbability,
                decoded_spot_raw_prob = v3Pred.DecodedSpotRawProbability,
                raw_spot_top1_prob = v3Pred.RawSpotTop1Probability,
                masked_spot_top1_prob = v3Pred.MaskedSpotTop1Probability,
                raw_next_sector_probs = v3Pred.RawNextSectorProbabilities
            },
            Margins = new
            {
                state_margin = v3Pred.DecodedStateMargin,
                raw_next_sector_margin = v3Pred.RawNextSectorMargin,
                spot_masked_margin = v3Pred.MaskedSpotMargin,
                joint_score_margin = v3Pred.JointScoreMargin
            },
            HasValidCandidate = v3Pred.HasValidCandidate,
            InputValid = v3Pred.InputValid,
            InferenceSuccess = v3Pred.InferenceSuccess,
            Masks = new
            {
                team_side_eligible_count = v3Pred.TeamSideEligibleCount,
                runtime_eligible_count = v3Pred.RuntimeEligibleCount,
                contextual_structural_eligible_count = v3Pred.ContextualStructuralEligibleCount,
                effective_eligible_count = v3Pred.EffectiveEligibleCount,
                authoritative_canary_eligible_count = v3Pred.AuthoritativeCanaryEligibleCount,
                selected_in_authoritative_canary_mask = v3Pred.SelectedSpotInAuthoritativeCanaryMask
            },
            RejectionReason = v3Pred.RejectionReason,
            LatencyMs = v3Pred.LatencyMs,
            V2LatencyMs = v2Pred?.LatencyMs ?? 0.0,
            FormationMetadata = formationMetadata,
            UtilityDecision = utilityDecision,
            RestrictedRerank = restrictedRerank,
            SafeRedirect = safeRedirect,
            CtSingleContract = ctSingleContract,
            ForcedEmptyMaskApplied = forcedEmptyMaskApplied,
            Grants = 0,
            Leases = 0,
            DestinationOverwritten = false
        };
    }

    private async Task WriterLoopAsync()
    {
        try
        {
            await using var writer = new StreamWriter(_outputPath, append: true, new UTF8Encoding(false))
            {
                AutoFlush = false
            };

            while (!_cts.IsCancellationRequested || !_queue.IsEmpty)
            {
                int drained = 0;
                while (_queue.TryDequeue(out string? line))
                {
                    await writer.WriteLineAsync(line);
                    Interlocked.Increment(ref _writtenCount);
                    drained++;
                }
                if (drained > 0)
                    await writer.FlushAsync();

                if (_cts.IsCancellationRequested && _queue.IsEmpty) break;
                _signal.WaitOne(100);
            }
            await writer.FlushAsync();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"[CsBotManager][PositioningV3Shadow] Telemetry writer error: {ex.Message}");
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _cts.Cancel();
        _signal.Set();
        try { _writerTask.Wait(TimeSpan.FromSeconds(5)); } catch { }
        _signal.Dispose();
        _cts.Dispose();
    }
}
