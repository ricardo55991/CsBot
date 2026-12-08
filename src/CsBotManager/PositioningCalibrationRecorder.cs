using System.Text.Json;

namespace CsBotManager;

/// <summary>
/// Amostra completa de um candidato CT avaliado pelo Positioning Transformer em Shadow.
/// Uma linha por candidato por batch (nunca deduplicada): é a base da calibração do 2B.10.3.
/// </summary>
public sealed record PositioningCalibrationSample
{
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public long InternalRoundId { get; init; }
    public int ScoreRoundId { get; init; }
    public string MatchPhase { get; init; } = "LIVE";
    public int RoundStartTick { get; init; } = -1;
    public int FreezeEndTick { get; init; } = -1;
    public int RoundEndTick { get; init; } = -1;
    public string CapturePhase { get; init; } = "ACTIVE"; // FREEZE | ACTIVE | POST_PLANT | OTHER
    public int Tick { get; init; }
    public int EvaluationTick { get; init; }
    public double ElapsedPostFreezeMs { get; init; } = -1.0;
    public double GrantWindowRemainingMs { get; init; } = -1.0;

    public int BotSlot { get; init; }
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string Team { get; init; } = "CT";
    public string Role { get; init; } = "UNKNOWN";
    public string UtilityState { get; init; } = "UNKNOWN";
    public string UtilitySector { get; init; } = "UNKNOWN";
    public string UtilitySpot { get; init; } = "UNKNOWN";
    public string UtilityPlanSite { get; init; } = "NONE";

    public string NeuralState { get; init; } = "UNKNOWN";
    public string NeuralSector { get; init; } = "UNKNOWN";
    public string NeuralSpot { get; init; } = "UNKNOWN";
    public string NeuralTransition { get; init; } = "UNKNOWN";
    public string NeuralExitTrigger { get; init; } = "UNKNOWN";
    public long StageIdx { get; init; } = -1;
    public long TeamIdx { get; init; } = -1;
    public long RoleIdx { get; init; } = -1;
    public int RingBufferCount { get; init; }
    public double EffectiveHistoryHz { get; init; }
    public double TemporalVariance { get; init; }

    public double RawStateHeadConfidence { get; init; }
    public double RawSectorHeadConfidence { get; init; }
    public double RawSpotHeadConfidence { get; init; }
    public double MaskedStateTop1Probability { get; init; }
    public double MaskedStateTop2Probability { get; init; }
    public double MaskedStateMargin { get; init; }
    public double MaskedSectorTop1Probability { get; init; }
    public double MaskedSectorTop2Probability { get; init; }
    public double MaskedSectorMargin { get; init; }
    public double MaskedSpotTop1Probability { get; init; }
    public double MaskedSpotTop2Probability { get; init; }
    public double MaskedSpotMargin { get; init; }
    public int MaskedSpotTop1Index { get; init; } = -1;
    public int MaskedSpotTop2Index { get; init; } = -1;

    public string CanonicalSpotSector { get; init; } = "UNKNOWN";
    public bool SectorSpotCompatible { get; init; }
    public string SpotSectorCompatibilitySource { get; init; } = string.Empty;
    public bool SpotCtAllowed { get; init; }
    public bool IndexValid { get; init; }
    public bool SideValid { get; init; }
    public bool CorrelationOk { get; init; }

    public int WindowSampleCount { get; init; }
    public int StableSectorCount { get; init; }
    public int StableSpotCount { get; init; }
    public string[] WindowSectorSequence { get; init; } = Array.Empty<string>();
    public string[] WindowSpotSequence { get; init; } = Array.Empty<string>();

    public string GateStatus { get; init; } = "INELIGIBLE";
    public string GateReason { get; init; } = string.Empty;
    public string[] FailedGates { get; init; } = Array.Empty<string>();
    public bool TeamDistributionAccepted { get; init; }
    public string TeamDistributionClass { get; init; } = "UNKNOWN";

    public bool OpeningRouteActive { get; init; }
    public bool SafeToRedirectOpeningRoute { get; init; }
    public bool TookDamage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }
    public bool PlanChangedRecently { get; init; }
    public bool RoleChangedRecently { get; init; }
    public bool RoleCompatible { get; init; }
    public bool RoleKnown { get; init; }
    public bool SpotReachable { get; init; }
    public bool RouteCertified { get; init; }
    public bool SafeRedirectPointPassed { get; init; }
    public bool DynamicContextKnown { get; init; }
    public bool UtilityContextAvailable { get; init; }
    public bool QueueHoldCritical { get; init; }
    public bool PortalTraversalActive { get; init; }
    public bool RecoveryActive { get; init; }
    public double NavDistance { get; init; } = -1.0;
    public string ExecutorState { get; init; } = "UNKNOWN";

    public bool StateConfidencePass { get; init; }
    public bool SectorConfidencePass { get; init; }
    public bool SpotConfidencePass { get; init; }
    public bool MarginPass { get; init; }
    public bool NonConfidenceEligibleLiteral { get; init; }
    public bool NonConfidenceEligibleNoConfidence { get; init; }
    public bool ConfidenceOnlyBlocked { get; init; }
    public bool AllConfidencePass { get; init; }
    public string[] FailedNonConfidenceGates { get; init; } = Array.Empty<string>();
    public string[] FailedConfidenceFamilies { get; init; } = Array.Empty<string>();

    public double ThresholdState { get; init; }
    public double ThresholdSector { get; init; }
    public double ThresholdSpot { get; init; }
    public double ThresholdMargin { get; init; }
}

/// <summary>
/// Stream de calibração: uma linha JSON por candidato avaliado.
/// Habilitado por <c>CSBOT_POSITIONING_CALIBRATION_STREAM=true</c>.
/// </summary>
public sealed class PositioningCalibrationRecorder
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false
    };

    private readonly object _lock = new();
    private string _path = string.Empty;
    private bool _configured;
    private long _count;

    public bool Enabled { get; }
    public long Count => Interlocked.Read(ref _count);
    public string Path => _path;
    public string LastError { get; private set; } = string.Empty;

    public PositioningCalibrationRecorder(bool? enabled = null)
    {
        Enabled = enabled ?? string.Equals(
            Environment.GetEnvironmentVariable("CSBOT_POSITIONING_CALIBRATION_STREAM"),
            "true",
            StringComparison.OrdinalIgnoreCase);
    }

    public void ConfigureLogPath(string directory)
    {
        if (_configured || string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        _path = System.IO.Path.Combine(directory, "positioning_canary_calibration.jsonl");
        _configured = true;
    }

    public void Record(PositioningCalibrationSample sample)
    {
        if (!Enabled) return;
        try
        {
            string line = JsonSerializer.Serialize(sample, Options);
            lock (_lock)
            {
                if (string.IsNullOrEmpty(_path))
                {
                    ConfigureLogPath(AppContext.BaseDirectory);
                }
                File.AppendAllText(_path, line + Environment.NewLine);
                Interlocked.Increment(ref _count);
            }
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
        }
    }
}
