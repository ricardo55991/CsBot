using System;
using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;

namespace CsBotManager;

/// <summary>
/// Marco 2B.10.18 - telemetria Shadow TR_SINGLE (somente leitura causal).
/// Nunca concede autoridade: authority_enabled/grant_issued/lease_issued sao sempre false.
/// </summary>
public sealed record PositioningV3TrShadowTelemetryRecord
{
    public string TimestampUtc { get; init; } = DateTimeOffset.UtcNow.ToString("O");
    public string RunId { get; init; } = string.Empty;
    public long PredictionCycle { get; init; }
    public int Tick { get; init; }
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public string Map { get; init; } = "de_mirage";
    public int Slot { get; init; }
    public string PlayerSlot { get; init; } = string.Empty;
    public string Team { get; init; } = "TR";

    public bool TrShadowEnabled { get; init; } = true;
    public bool V3AuthorityEnabled { get; init; }
    public bool TrAuthorityRequestedByEnv { get; init; }
    public bool AuthorityEnabled { get; init; }
    public bool GrantIssued { get; init; }
    public bool LeaseIssued { get; init; }
    public bool DestinationOverwritten { get; init; }

    public bool PositionKnown { get; init; }
    public float PosX { get; init; }
    public float PosY { get; init; }
    public float PosZ { get; init; }

    public string DecodedStateName { get; init; } = string.Empty;
    public float StateConfidence { get; init; }
    public float SectorConfidence { get; init; }
    public float SpotConfidence { get; init; }
    public float JointScoreMargin { get; init; }
    public int StabilityCount { get; init; }

    public bool UtilityDecisionAvailable { get; init; }
    public string UtilitySector { get; init; } = "UNKNOWN";
    public string UtilitySpot { get; init; } = "UNKNOWN";
    public string UtilityPlanSite { get; init; } = "NONE";
    public string UtilityRole { get; init; } = "UNKNOWN";
    public string UtilityDecisionSource { get; init; } = string.Empty;
    public string RoundPhase { get; init; } = string.Empty;

    public string TrRole { get; init; } = nameof(TrOffensiveRole.UNKNOWN);
    public bool TrRoleUnambiguous { get; init; }
    public bool TrRoleAuthorized { get; init; }
    public string TrRoleSource { get; init; } = string.Empty;

    public int C4CarrierSlot { get; init; } = -1;
    public bool IsCandidateCarrier { get; init; }
    public bool CarrierIdentityKnown { get; init; }
    public string BombState { get; init; } = nameof(TrBombState.UNKNOWN);
    public bool BombPositionKnown { get; init; }
    public float BombPosX { get; init; }
    public float BombPosY { get; init; }
    public float BombPosZ { get; init; }
    public bool PlantIntent { get; init; }
    public string TargetBombsite { get; init; } = "NONE";
    public string BombRevision { get; init; } = string.Empty;
    public int ObjectiveAuthorityOwnerSlot { get; init; } = -1;
    public bool ObjectiveContextComplete { get; init; }
    public bool ObjectiveContextBlocked { get; init; }
    public string ObjectiveContextTag { get; init; } = string.Empty;

    public int SelectedSpotIndex { get; init; } = -1;
    public string SelectedSpotId { get; init; } = string.Empty;
    public string SelectedSector { get; init; } = string.Empty;
    public bool InAuthoritativeCanaryMask { get; init; }
    public bool TrAllowlisted { get; init; }
    public bool CandidateFromFilteredTopFive { get; init; }
    public bool RouteCertified { get; init; }
    public bool EntryCertified { get; init; }
    public bool SpotReachable { get; init; }
    public bool SpotOccupied { get; init; }
    public bool SectorContextValid { get; init; }
    public string AllowedSector { get; init; } = "UNKNOWN";

    public string TrSafeRedirectStatus { get; init; } = "TR_CONTEXT_UNKNOWN";
    public bool TrSafeRedirectSafe { get; init; }
    public string[] TrSafeRedirectBlocks { get; init; } = Array.Empty<string>();

    public bool DistributionApproved { get; init; }
    public string[] DistributionRejections { get; init; } = Array.Empty<string>();
    public int DistributionAliveTrCount { get; init; }
    public int DistributionCandidateSectorCount { get; init; }

    public bool ReservationAvailable { get; init; }
    public string[] ReservedSpotIds { get; init; } = Array.Empty<string>();

    public bool WouldBeEligible { get; init; }
    public string[] FailedRequirements { get; init; } = Array.Empty<string>();
    public bool CanonicalEligible { get; init; }
    public string CanonicalPrimaryRejectionReason { get; init; } = string.Empty;
    public string[] CanonicalAllRejectionReasons { get; init; } = Array.Empty<string>();
    public bool StateConfidencePassed { get; init; }
    public bool SectorConfidencePassed { get; init; }
    public bool SpotConfidencePassed { get; init; }
    public bool JointMarginPassed { get; init; }
    public bool StabilityPassed { get; init; }
    public bool RolePassed { get; init; }
    public bool C4Passed { get; init; }
    public bool ObjectivePassed { get; init; }
    public bool RoutePassed { get; init; }
    public bool EntryPassed { get; init; }
    public bool SafeRedirectPassed { get; init; }
    public bool TeamDistributionPassed { get; init; }
    public bool BudgetPassed { get; init; }

    public string RouteBuildStatus { get; init; } = string.Empty;
    public string RouteBuildReason { get; init; } = string.Empty;
    public string FinalSegmentStatus { get; init; } = string.Empty;
    public string FinalSegmentReason { get; init; } = string.Empty;
    public int EntryArea { get; init; } = -1;
    public int TargetArea { get; init; } = -1;
    public bool SameArea { get; init; }
    public double DirectSegmentDistance { get; init; } = -1.0;
    public bool DirectSegmentCertified { get; init; }
    public bool BudgetFits { get; init; }
    public int WaypointCount { get; init; }
    public string RouteHash { get; init; } = string.Empty;
    public TrRouteRebindAudit? RouteRebind { get; init; }

    public string RoleManagerRawRole { get; init; } = string.Empty;
    public string ProjectedOffensiveRole { get; init; } = nameof(TrOffensiveRole.UNKNOWN);
    public string[] Top5Spots { get; init; } = Array.Empty<string>();
    public string Top5RejectionReason { get; init; } = string.Empty;
    public bool SideMaskEligible { get; init; }
    public bool RouteAvailable { get; init; }
    public bool RoleGatePassed { get; init; }
    public bool C4GatePassed { get; init; }
    public string RoleFunnelClassification { get; init; } = string.Empty;
}

public sealed class PositioningV3TrShadowTelemetryLogger : IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        WriteIndented = false,
    };

    private readonly ConcurrentQueue<string> _queue = new();
    private readonly AutoResetEvent _signal = new(false);
    private readonly CancellationTokenSource _cts = new();
    private readonly Task _writerTask;
    private readonly string _outputPath;
    private bool _disposed;
    private long _enqueued;
    private long _written;

    public PositioningV3TrShadowTelemetryLogger(string outputPath)
    {
        _outputPath = outputPath;
        string? dir = System.IO.Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrWhiteSpace(dir)) System.IO.Directory.CreateDirectory(dir);
        _writerTask = Task.Run(WriterLoop);
    }

    public string OutputPath => _outputPath;
    public long EnqueuedCount => Interlocked.Read(ref _enqueued);
    public long WrittenCount => Interlocked.Read(ref _written);
    public int PendingCount => _queue.Count;

    public static bool IsEnabledByEnv()
    {
        string raw = (Environment.GetEnvironmentVariable(PositioningV3TrSingleAuthorityContract.TrShadowEnvFlag)
                      ?? "false").Trim();
        return string.Equals(raw, "true", StringComparison.OrdinalIgnoreCase) || raw == "1";
    }

    public void Enqueue(PositioningV3TrShadowTelemetryRecord record)
    {
        if (_disposed || record == null) return;
        try
        {
            string line = JsonSerializer.Serialize(record, JsonOptions);
            _queue.Enqueue(line);
            Interlocked.Increment(ref _enqueued);
            _signal.Set();
        }
        catch
        {
            // Telemetria nunca pode derrubar o ciclo de shadow.
        }
    }

    private void WriterLoop()
    {
        var token = _cts.Token;
        var batch = new StringBuilder(8192);
        while (!token.IsCancellationRequested)
        {
            try
            {
                _signal.WaitOne(250);
                if (_queue.IsEmpty) continue;
                batch.Clear();
                int n = 0;
                while (_queue.TryDequeue(out string? line))
                {
                    batch.Append(line).Append('\n');
                    n++;
                    if (n >= 512) break;
                }
                if (n == 0) continue;
                System.IO.File.AppendAllText(_outputPath, batch.ToString(), Encoding.UTF8);
                Interlocked.Add(ref _written, n);
            }
            catch
            {
                // Falha de I/O nao interrompe o plugin.
            }
        }
        FlushPending();
    }

    private void FlushPending()
    {
        if (_queue.IsEmpty) return;
        var batch = new StringBuilder(8192);
        int n = 0;
        while (_queue.TryDequeue(out string? line))
        {
            batch.Append(line).Append('\n');
            n++;
        }
        if (n == 0) return;
        try
        {
            System.IO.File.AppendAllText(_outputPath, batch.ToString(), Encoding.UTF8);
            Interlocked.Add(ref _written, n);
        }
        catch
        {
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            _cts.Cancel();
            _signal.Set();
            _writerTask.Wait(1500);
        }
        catch
        {
        }
        FlushPending();
        _signal.Dispose();
        _cts.Dispose();
    }
}
