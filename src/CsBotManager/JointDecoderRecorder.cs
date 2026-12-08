using System.Text.Json;

namespace CsBotManager;

/// <summary>
/// MARCO 2B.10.4 §2 — amostra completa de decodificação conjunta (Shadow diagnóstico).
/// Uma linha por candidato CT por batch. Persiste os VETORES COMPLETOS pós-máscara,
/// as máscaras aplicadas, a física por spot e as decisões dos DOIS decoders lado a lado.
/// </summary>
public sealed record JointDecoderSample
{
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public long InternalRoundId { get; init; }
    public int ScoreRoundId { get; init; }
    public string MatchPhase { get; init; } = "LIVE";
    public string CapturePhase { get; init; } = "ACTIVE";
    public int Tick { get; init; }
    public int EvaluationTick { get; init; }
    public double ElapsedPostFreezeMs { get; init; } = -1.0;
    public double GrantWindowRemainingMs { get; init; } = -1.0;

    public int BotSlot { get; init; }
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string Team { get; init; } = "CT";
    public string Role { get; init; } = "UNKNOWN";
    public long RoleIdx { get; init; } = -1;
    public long TeamIdx { get; init; } = -1;
    public long StageIdx { get; init; } = -1;
    public int RingBufferCount { get; init; }
    public double EffectiveHistoryHz { get; init; }
    public double TemporalVariance { get; init; }
    public double PositionX { get; init; }
    public double PositionY { get; init; }
    public double PositionZ { get; init; }

    public string UtilityState { get; init; } = "UNKNOWN";
    public string UtilitySector { get; init; } = "UNKNOWN";
    public string UtilitySpot { get; init; } = "UNKNOWN";
    public string UtilityPlanSite { get; init; } = "NONE";

    // Decoder independente (baseline preservado)
    public string NeuralState { get; init; } = "UNKNOWN";
    public string NeuralSector { get; init; } = "UNKNOWN";
    public string NeuralSpot { get; init; } = "UNKNOWN";
    public int NeuralSectorIndex { get; init; } = -1;
    public int NeuralSpotIndex { get; init; } = -1;
    public double SectorTop1Probability { get; init; }
    public double SectorTop2Probability { get; init; }
    public double SectorMargin { get; init; }
    public double SpotTop1Probability { get; init; }
    public double SpotTop2Probability { get; init; }
    public double SpotMargin { get; init; }

    // Vetores completos e máscaras
    public float[] StateProbabilities { get; init; } = Array.Empty<float>();
    public float[] SectorProbabilities { get; init; } = Array.Empty<float>();
    public float[] SpotProbabilities { get; init; } = Array.Empty<float>();
    public bool[] StateEligibilityMask { get; init; } = Array.Empty<bool>();
    public bool[] SectorEligibilityMask { get; init; } = Array.Empty<bool>();
    public bool[] SpotEligibilityMask { get; init; } = Array.Empty<bool>();
    public bool[] SpotCtAllowed { get; init; } = Array.Empty<bool>();
    public bool[] SpotReachable { get; init; } = Array.Empty<bool>();
    public bool[] SpotRouteCertified { get; init; } = Array.Empty<bool>();
    public bool[] SpotRoleCompatible { get; init; } = Array.Empty<bool>();
    public string[] SpotCanonicalSectors { get; init; } = Array.Empty<string>();

    // Vetores BRUTOS (antes de qualquer máscara) — §6 Q1
    public float[] RawSectorProbabilities { get; init; } = Array.Empty<float>();
    public float[] RawSpotProbabilities { get; init; } = Array.Empty<float>();
    public int RawSectorTop1Index { get; init; } = -1;
    public double RawSectorTop1Probability { get; init; }
    public int RawSpotTop1Index { get; init; } = -1;
    public double RawSpotTop1Probability { get; init; }

    // Decoder conjunto
    public bool JointSuccess { get; init; }
    public string JointReason { get; init; } = string.Empty;
    public int JointSelectedSpotIndex { get; init; } = -1;
    public string JointSelectedSpotId { get; init; } = string.Empty;
    public string JointSelectedSector { get; init; } = string.Empty;
    public double JointScore { get; init; }
    public double JointSecondScore { get; init; }
    public double JointMargin { get; init; }
    public double JointSelectedSectorProbability { get; init; }
    public double JointSelectedSpotProbability { get; init; }
    public double JointProbabilitySacrificeSector { get; init; }
    public double JointProbabilitySacrificeSpot { get; init; }
    public int JointEligibleCandidateCount { get; init; }
    public int JointPhysicallyBlockedCount { get; init; }
    public double JointAlpha { get; init; } = JointSectorSpotDecoder.DefaultAlpha;
    public double JointBeta { get; init; } = JointSectorSpotDecoder.DefaultBeta;

    // Reconciliação dos dois decoders
    public bool IndependentPairCompatible { get; init; }
    public int IndependentSpotJointRank { get; init; }
    public int FirstCoherentRank { get; init; }
    public int FirstCoherentSpotIndex { get; init; } = -1;
    public string FirstCoherentSpotId { get; init; } = string.Empty;
    public bool JointSectorMatchesIndependentSpot { get; init; }
    public bool JointSpotMatchesIndependentSpot { get; init; }

    // Contexto do gate (para auditoria causal)
    public bool CorrelationOk { get; init; }
    public bool SideValid { get; init; }
    public bool IndexValid { get; init; }
    public bool DynamicContextKnown { get; init; }
    public bool RoleCompatibleSelected { get; init; }
    public bool SpotReachableSelected { get; init; }
    public bool RouteCertifiedSelected { get; init; }
    public bool SpotCtAllowedSelected { get; init; }
    public string ExecutorState { get; init; } = "UNKNOWN";
}

/// <summary>
/// Stream diagnóstico: uma linha JSON por candidato.
/// Habilitado por <c>CSBOT_POSITIONING_JOINT_DECODER_STREAM=true</c>.
/// </summary>
public sealed class JointDecoderRecorder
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

    public JointDecoderRecorder(bool? enabled = null)
    {
        Enabled = enabled ?? string.Equals(
            Environment.GetEnvironmentVariable("CSBOT_POSITIONING_JOINT_DECODER_STREAM"),
            "true",
            StringComparison.OrdinalIgnoreCase);
    }

    public void ConfigureLogPath(string directory)
    {
        if (_configured || string.IsNullOrWhiteSpace(directory)) return;
        Directory.CreateDirectory(directory);
        _path = System.IO.Path.Combine(directory, "joint_decoder_input_v1.jsonl");
        _configured = true;
    }

    public void Record(JointDecoderSample sample)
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
