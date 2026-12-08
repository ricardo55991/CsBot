using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace CsBotManager;

public enum AuthorityHandoffState
{
    PREPARED,
    UTILITY_RELEASE_STARTED,
    UTILITY_RELEASE_CONFIRMED,
    POSITIONING_LEASE_ACQUIRED,
    MOVEMENT_LEASE_ACQUIRED,
    NEURAL_ROUTE_STARTED,
    COMMITTED,
    ROLLED_BACK,
    FAILED_CLOSED
}

public enum TerminalRouteCandidateOutcome
{
    IgnoredUncorrelated,
    PathCompletedWaitingDwell,
    DestinationReachedAndReleased,
    FallbackExecuted
}

public sealed record UtilityFallbackSnapshot
{
    public string UtilitySector { get; init; } = "UNKNOWN";
    public string UtilitySectorRaw { get; init; } = string.Empty;
    public CanonicalSector UtilitySectorCanonical { get; init; } = CanonicalSector.Unknown;
    public string UtilitySpot { get; init; } = "UNKNOWN";
    public string Controller { get; init; } = "UTILITY_AI";
    public string RouteId { get; init; } = string.Empty;
    public int WaypointIndex { get; init; }
    public int TotalWaypoints { get; init; }
    public float PosX { get; init; }
    public float PosY { get; init; }
    public float PosZ { get; init; }
    public string PlanName { get; init; } = string.Empty;
    public string Role { get; init; } = "UNKNOWN";
    public int ScoreRoundId { get; init; }
    public string LeaseOwner { get; init; } = string.Empty;
    public string FallbackStrategy { get; init; } = "RESUME_OR_REPLAN";
    public bool RouteCanResumeSafely => !string.IsNullOrWhiteSpace(RouteId) && WaypointIndex >= 0 && WaypointIndex < TotalWaypoints;
}

public sealed class AuthorityHandoffTransaction
{
    public string TransactionId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public int BotSlot { get; init; }
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string FrozenSpotId { get; init; } = string.Empty;
    public int FrozenSpotIndex { get; init; } = -1;
    public string FrozenSector { get; init; } = string.Empty;
    public AuthorityHandoffState State { get; set; } = AuthorityHandoffState.PREPARED;
    public UtilityFallbackSnapshot FallbackSnapshot { get; init; } = new();
    public string FailureReason { get; set; } = string.Empty;
    public string RestorationOutcome { get; set; } = string.Empty;
    public int TicksWithoutMovementOwner { get; set; }
    public double MillisecondsWithoutMovementOwner { get; set; }
    public int OverlappingMovementOwners { get; set; }
    public double FirstInferenceAfterFreezeMs { get; init; }
    public double StabilityCompletedMs { get; init; }
    public double HandoffStartedMs { get; set; }
    public double HandoffCommittedMs { get; set; }
    public double GrantWindowRemainingMs { get; init; }
    public PreparedNeuralRoute? FrozenPreparedRoute { get; set; }
    public BoundNeuralSessionRoute? BoundRoute { get; set; }
    public bool RouteParity { get; set; }
    public string RouteVersion { get; set; } = string.Empty;
    public string WaypointSequenceSha256 { get; set; } = string.Empty;
    public string CandidateRouteSha256 { get; set; } = string.Empty;
    public int FrozenWaypointCount { get; set; }
}

public sealed class PositioningV3ActiveGrantState
{
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public int BotSlot { get; init; }
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string FrozenNeuralSpot { get; init; } = string.Empty;
    public string FrozenNeuralSector { get; init; } = string.Empty;
    public CanonicalSector NeuralSectorCanonical { get; init; } = CanonicalSector.Unknown;
    public string FrozenUtilitySector { get; init; } = string.Empty;
    public string FrozenUtilitySectorRaw { get; init; } = string.Empty;
    public CanonicalSector FrozenUtilitySectorCanonical { get; init; } = CanonicalSector.Unknown;
    public AuthorityHandoffState TransactionState { get; set; } = AuthorityHandoffState.COMMITTED;
    public string FrozenUtilitySpot { get; init; } = string.Empty;
    public string FrozenRouteId { get; init; } = string.Empty;
    public string TransactionId { get; init; } = string.Empty;
    public string PositioningLeaseId { get; init; } = string.Empty;
    public PreparedNeuralRoute? FrozenPreparedRoute { get; init; }
    public BoundNeuralSessionRoute? BoundRoute { get; init; }
    public bool RouteParity { get; init; }
    public string RouteVersion { get; init; } = string.Empty;
    public string WaypointSequenceSha256 { get; init; } = string.Empty;
    public string CandidateRouteSha256 { get; init; } = string.Empty;
    public int FrozenWaypointCount { get; init; }
    public int GrantedTick { get; init; }
    public double GrantedTime { get; init; }
    public int RouteStartTick { get; init; } = -1;
    public CommitTriggerSnapshot CommitSnapshot { get; init; } = new();
    public bool PathCompletedObserved { get; set; }
    public int? PathCompletedTick { get; set; }
    public bool DwellStarted { get; set; }
    public int? DwellStartedTick { get; set; }
    public int DwellResetCount { get; set; }
    public int IgnoredUncorrelatedTerminalEvents { get; set; }
    public bool DwellCompleted { get; set; }
    public double DwellDurationSeconds { get; set; }
    public bool FinalWaypointReached { get; set; }
    public bool PhysicalToleranceReached { get; set; }
    public bool DestinationReached { get; set; }
    public bool TerminalReleased { get; set; }
    public string TerminalOutcomeType { get; set; } = string.Empty;
    public FallbackRootCauseCategory RootCauseCategory { get; set; } = FallbackRootCauseCategory.UNKNOWN;
    public UtilityFallbackSnapshot FallbackSnapshot { get; init; } = new();

    // Micro-recovery neural controlado (Marco 2B.10.17.3)
    public LocalRecoveryState LocalRecoveryState { get; set; } = LocalRecoveryState.NOT_STARTED;
    public bool LocalRecoveryActive { get; set; }
    public int LocalRecoveryAttemptCount { get; set; }
    public int LocalRecoveryAllowedCount { get; set; }
    public int LocalRecoveryRejectedCount { get; set; }
    public bool LocalRecoveryCompleted { get; set; }
    public bool LocalRecoveryExhausted { get; set; }
    public bool LocalRecoveryUnsafe { get; set; }
    public string LocalRecoveryType { get; set; } = string.Empty;
    public string LocalRecoveryNodeName { get; set; } = string.Empty;
    public string LocalRecoveryResumedWaypoint { get; set; } = string.Empty;
    public int LocalRecoveryStartTick { get; set; } = -1;
    public int LocalRecoveryCompletionTick { get; set; } = -1;
    public int PreRecoveryBlockedDurationMs { get; set; }
    public double RecoveryActiveDurationMs { get; set; }
    public int PostRecoveryBlockedDurationMs { get; set; }
    public double ExpectedRecoveryNavDistance { get; set; } = -1.0;
    public double ActualRecoveryDistance { get; set; } = -1.0;
    public double RecoveryDetourRatio { get; set; } = -1.0;
    public double ProgressBeforeRecovery { get; set; }
    public double RemainingDistanceBeforeRecovery { get; set; } = -1.0;
    public double ProgressAfterRecovery { get; set; }
    public double RemainingDistanceAfterRecovery { get; set; } = -1.0;
    public bool RouteResumedAfterRecovery { get; set; }
    public string LocalRecoveryClassification { get; set; } = nameof(LocalRecoveryOutcomeClassification.UNKNOWN);
    public string LocalRecoveryFailureReason { get; set; } = string.Empty;

    // Contadores de proprietario unico e idempotencia
    public int TerminalEventEmittedCount { get; set; }
    public int FallbackExecutedCount { get; set; }
    public int LeaseReleaseInvocationCount { get; set; }
    public int UtilityRestorationInvocationCount { get; set; }
    public string TerminalOwner { get; set; } = string.Empty;
}

public interface IAuthorityHandoffBackend
{
    bool HasActiveMovementOwnerConflict(int botSlot);
    bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason);
    bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner);
    bool VerifyUtilityAccountingClosed(int roundId, int botSlot);
    bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId);
    bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId);
    bool AcquireNeuralMovementLeaseAndStartPreparedRoute(
        int roundId,
        int botSlot,
        string pseudo,
        PreparedNeuralRoute preparedRoute,
        int tick,
        out BoundNeuralSessionRoute? boundRoute,
        out string failureReason)
    {
        boundRoute = null;
        failureReason = string.Empty;
        if (preparedRoute == null || !preparedRoute.IsValidForBinding)
        {
            failureReason = "PREPARED_ROUTE_MISSING_OR_INVALID";
            return false;
        }
        if (!AcquireNeuralMovementLeaseAndStartRoute(roundId, botSlot, pseudo, preparedRoute.TargetSpotId, tick, out string legacyRouteId))
        {
            failureReason = "NEURAL_ROUTE_START_FAILED";
            return false;
        }
        bool matchesId = string.Equals(legacyRouteId, preparedRoute.RouteId, StringComparison.Ordinal)
            || string.Equals(legacyRouteId, preparedRoute.TargetSpotId, StringComparison.Ordinal);
        if (!matchesId)
        {
            failureReason = $"ROUTE_ID_MISMATCH:{legacyRouteId}";
            return false;
        }
        boundRoute = BoundNeuralSessionRoute.FromPrepared(preparedRoute, $"r{roundId}_CT_s{botSlot}_{tick}");
        return true;
    }
    bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason);
    bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason);
    bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason);
}

public sealed class PositioningV3AuthorityTelemetryEvent
{
    public string TimestampUtc { get; init; } = DateTimeOffset.UtcNow.ToString("O");
    public string EventType { get; init; } = string.Empty;
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public string TransactionId { get; init; } = string.Empty;
    public string HandoffState { get; init; } = string.Empty;
    public int BotSlot { get; init; } = -1;
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string UtilitySector { get; init; } = string.Empty;
    public string UtilitySpot { get; init; } = string.Empty;
    public string NeuralSpot { get; init; } = string.Empty;
    public string CanonicalNeuralSector { get; init; } = string.Empty;
    public int GlobalRank { get; init; } = -1;
    public float GlobalProbability { get; init; }
    public float SectorRenormProbability { get; init; }
    public float ProbabilitySacrifice { get; init; }
    public float StateConfidence { get; init; }
    public float SectorConfidence { get; init; }
    public float SpotConfidence { get; init; }
    public float JointMargin { get; init; }
    public int StabilityCount { get; init; }
    public string SafeRedirectStatus { get; init; } = string.Empty;
    public string OpeningSessionStatus { get; init; } = string.Empty;
    public string RouteId { get; init; } = string.Empty;
    public string LeaseId { get; init; } = string.Empty;
    public int GrantTick { get; init; } = -1;
    public int ReleaseTick { get; init; } = -1;
    public string FallbackReason { get; init; } = string.Empty;
    public string RestorationOutcome { get; init; } = string.Empty;
    public float PosX { get; init; }
    public float PosY { get; init; }
    public float PosZ { get; init; }
    public double DistanceToSpot { get; init; } = -1.0;
    public string Readiness { get; init; } = "UNKNOWN";
    public object? TeamDistributionBefore { get; init; }
    public object? TeamDistributionAfter { get; init; }
    public int TicksWithoutMovementOwner { get; init; }
    public double MillisecondsWithoutMovementOwner { get; init; }
    public int OverlappingMovementOwners { get; init; }
    public double FirstInferenceAfterFreezeMs { get; init; }
    public double StabilityCompletedMs { get; init; }
    public double HandoffStartedMs { get; init; }
    public double HandoffCommittedMs { get; init; }
    public double GrantWindowRemainingMs { get; init; }
    public string PlanConstraintStatus { get; init; } = string.Empty;

    // Telemetria forense 2B.10.17.1 (execucao de rota, dwell, triggers pos-grant e budget de tempo)
    public int RouteStartTick { get; init; } = -1;
    public double ElapsedAuthorityMs { get; init; }
    public string FallbackTriggerField { get; init; } = string.Empty;
    public string RootCauseCategory { get; init; } = string.Empty;
    public float TargetX { get; init; }
    public float TargetY { get; init; }
    public float TargetZ { get; init; }
    public double InitialNavDistance { get; init; } = -1.0;
    public double RemainingNavDistance { get; init; } = -1.0;
    public double PhysicalDistanceToTarget { get; init; } = -1.0;
    public float SpeedAtTarget { get; init; }
    public double ProgressRatio { get; init; }
    public int WaypointsCompleted { get; init; }
    public int TotalWaypoints { get; init; }
    public string PortalState { get; init; } = string.Empty;
    public string QueueState { get; init; } = string.Empty;
    public string RecoveryState { get; init; } = string.Empty;
    public bool Contact { get; init; }
    public bool Damage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }
    public bool PlanChanged { get; init; }
    public bool RoleChanged { get; init; }
    public bool SpotOccupied { get; init; }
    public bool RouteValid { get; init; } = true;
    public bool RouteTimeout { get; init; }
    public bool RoundEnded { get; init; }
    public bool DestinationEventObserved { get; init; }
    public bool FinalWaypointReached { get; init; }
    public bool PhysicalToleranceReached { get; init; }
    public bool DwellStarted { get; init; }
    public bool DwellCompleted { get; init; }
    public double DwellDurationSeconds { get; init; }
    public string ArrivalStatus { get; init; } = string.Empty;
    public double DetourRatio { get; init; } = -1.0;
    public int FreezeEndTick { get; init; } = -1;
    public double ExpectedRouteDurationMs { get; init; }
    public double RoundTimeRemainingMs { get; init; }
    public double AvailableRouteTimeMs { get; init; }
    public bool ContactAtGrant { get; init; }
    public bool DamageAtGrant { get; init; }
    public bool CombatAtGrant { get; init; }
    public int PlanRevisionAtGrant { get; init; }
    public int RoleRevisionAtGrant { get; init; }
    public bool OccupiedAtGrant { get; init; }
    public string UtilitySectorRaw { get; init; } = string.Empty;
    public string UtilitySectorCanonical { get; init; } = string.Empty;
    public string FrozenUtilitySectorRaw { get; init; } = string.Empty;
    public string FrozenUtilitySectorCanonical { get; init; } = string.Empty;
    public string NeuralSectorCanonical { get; init; } = string.Empty;

    // Telemetria forense 2B.10.17.3 (micro-recovery neural controlado)
    public string LocalRecoveryStateName { get; init; } = string.Empty;
    public string RecoveryType { get; init; } = string.Empty;
    public int RecoveryAttemptIndex { get; init; }
    public bool RecoveryAllowed { get; init; }
    public bool RecoveryRejected { get; init; }
    public bool RecoveryCompleted { get; init; }
    public bool RecoveryExhausted { get; init; }
    public string RecoveryClassification { get; init; } = string.Empty;
    public string RecoveryNodeName { get; init; } = string.Empty;
    public string ResumedWaypoint { get; init; } = string.Empty;
    public double ProgressBeforeRecovery { get; init; }
    public double ProgressAfterRecovery { get; init; }
    public double RemainingDistanceBefore { get; init; } = -1.0;
    public double RemainingDistanceAfter { get; init; } = -1.0;
    public bool RouteResumed { get; init; }
    public int BlockedDurationMs { get; init; }
    public int PreRecoveryBlockedDurationMs { get; init; }
    public double RecoveryDurationMs { get; init; }
    public int PostRecoveryBlockedDurationMs { get; init; }
    public double ExpectedRecoveryNavDistance { get; init; } = -1.0;
    public double ActualRecoveryDistance { get; init; } = -1.0;

    // Telemetria forense 2B.10.17.5 (origem da rota e paridade replay vs autoridade)
    public string NeuralSpotId { get; init; } = string.Empty;
    public string CandidateRouteId { get; init; } = string.Empty;
    public string CandidateRouteVersion { get; init; } = string.Empty;
    public string RouteVersion { get; init; } = string.Empty;
    public string CandidateRouteSha256 { get; init; } = string.Empty;
    public bool CandidateRouteApplied { get; init; }
    public string RouteSource { get; init; } = string.Empty;
    public string RouteBuilder { get; init; } = string.Empty;
    public string RouteCertificationSummary { get; init; } = string.Empty;
    public int WaypointCount { get; init; }
    public string WaypointSequenceSha256 { get; init; } = string.Empty;
    public string FirstWaypoint { get; init; } = string.Empty;
    public string FinalWaypoint { get; init; } = string.Empty;
    public IReadOnlyList<int>? BlockedAreas { get; init; }
    public IReadOnlyList<string>? BlockedEdges { get; init; }
    public string SessionRouteId { get; init; } = string.Empty;
    public int SessionWaypointCount { get; init; }
    public bool RouteParity { get; init; }
    public string RouteParityFailureReason { get; init; } = string.Empty;

    // Telemetria forense 2B.10.17.6 (admissao temporal, cache e ordenacao de ciclo)
    public double RouteBudgetMarginMs { get; init; }
    public bool Top5AlternativeUsed { get; init; }
    public string Top5OriginalRank1SpotId { get; init; } = string.Empty;
    public int CandidateOrderRankInCycle { get; init; }
    public int CycleEligibleCtCount { get; init; }
    public bool PreparedRouteCacheHit { get; init; }

    // Telemetria forense 2B.10.17.8 (propriedade de ocupacao de spot neural)
    public string OccupancyDecision { get; init; } = string.Empty;
    public int OccupancyOwnerSlot { get; init; } = -1;
    public int OccupancyOccupantSlot { get; init; } = -1;
    public int OccupancyPersistenceTicks { get; init; }
    public double OccupancyDistanceUnits { get; init; } = -1.0;
    public string OccupancyReason { get; init; } = string.Empty;

    // Telemetria forense 2B.10.17.9 (evidencia auditavel completa de ocupacao)
    public float OccupancyOccupantX { get; init; }
    public float OccupancyOccupantY { get; init; }
    public float OccupancyOccupantZ { get; init; }
    public string OccupancyPositionSource { get; init; } = string.Empty;
    public long OccupancyFirstSeenTick { get; init; } = -1;
    public long OccupancyCurrentTick { get; init; } = -1;
    public string OccupancyOccupantTargetSpot { get; init; } = string.Empty;
    public string OccupancyOccupantReservationSpot { get; init; } = string.Empty;
    public string OccupancyOccupantController { get; init; } = string.Empty;
    public int OccupancySnapshotLiveSlots { get; init; }
    public int OccupancySnapshotPositionedSlots { get; init; }
    public int OccupancySnapshotUnknownSlots { get; init; }
    public bool OccupancyEvidenceComplete { get; init; }
}

public sealed class PositioningV3CtSingleAuthorityLogger : IDisposable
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
    private bool _disposed;
    public string OutputPath { get; }

    public PositioningV3CtSingleAuthorityLogger(string outputPath)
    {
        OutputPath = outputPath ?? throw new ArgumentNullException(nameof(outputPath));
        string? dir = Path.GetDirectoryName(OutputPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        _writerTask = Task.Run(WriteLoopAsync);
    }

    public void Enqueue(PositioningV3AuthorityTelemetryEvent ev)
    {
        if (_disposed || ev == null) return;
        _queue.Enqueue(JsonSerializer.Serialize(ev, JsonOptions));
        _signal.Set();
    }

    private async Task WriteLoopAsync()
    {
        try
        {
            await using var writer = new StreamWriter(OutputPath, append: true, new UTF8Encoding(false)) { AutoFlush = false };
            while (!_cts.IsCancellationRequested || !_queue.IsEmpty)
            {
                int n = 0;
                while (_queue.TryDequeue(out string? line))
                {
                    await writer.WriteLineAsync(line);
                    n++;
                }
                if (n > 0) await writer.FlushAsync();
                if (_cts.IsCancellationRequested && _queue.IsEmpty) break;
                _signal.WaitOne(100);
            }
            await writer.FlushAsync();
        }
        catch { }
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

/// <summary>
/// Controlador transacional do primeiro Canary autoritativo Positioning V3 CT_SINGLE (Macrofase 2B.10.17).
/// </summary>
public sealed class PositioningV3CtSingleAuthorityCoordinator
{
    // Thresholds e orçamento congelados antes da execução (§1 e §10)
    public const float MinStateConfidence = 0.80f;
    public const float MinSectorConfidence = 0.35f;
    public const float MinSpotConfidence = 0.35f;
    public const float MinJointMargin = 0.30f;
    public const int RequiredStabilityCycles = 5;
    public const double GrantDeadlinePostFreezeMs = 6000.0;
    public const double MinHandoffSafetyBufferMs = 250.0;
    public const double RouteTimeoutSeconds = 18.0;
    public const double QueueTimeoutSeconds = 6.0;
    public const double DestinationDwellSeconds = 2.5;
    public const double DestinationRadiusUnits = 135.0;
    public const float PreRegisteredMaxDwellSpeedUnitsPerSec = 150.0f;
    /// <summary>Tolerancia de deriva entre a posicao certificada e a posicao no commit (mesma celula de cache).</summary>
    public const double GrantEntryStartDriftToleranceUnits = 24.0;

    private readonly object _gate = new();
    private readonly Dictionary<(long RoundId, int Slot), (string StateName, string SpotId, int Streak)> _stability = new();
    private readonly Dictionary<(long RoundId, int Slot), (string StateName, Dictionary<string, int> StreaksBySpot)> _spotStabilityByRoundSlot = new();
    private readonly Dictionary<long, double> _firstInferenceMsByRound = new();
    private readonly Dictionary<long, PositioningV3ActiveGrantState> _grantsByRound = new();
    private readonly HashSet<long> _terminalReleasedRounds = new();
    private readonly List<PositioningV3AuthorityTelemetryEvent> _inMemoryEvents = new();
    private PositioningV3CtSingleAuthorityLogger? _logger;
    private int _txSeq;

    public bool KillSwitchTripped { get; private set; }
    public PositioningV3NeuralSpotReservationRegistry SpotReservations { get; } = new();
    public int GrantAttemptCount { get; private set; }
    public int CommittedGrantCount { get; private set; }
    public int RolledBackHandoffCount { get; private set; }
    public int FallbackSuccessCount { get; private set; }
    public int FallbackFailureCount { get; private set; }
    public int DestinationChangeBlockedCount { get; private set; }
    public int OverlappingMovementOwnersCount { get; private set; }
    public int BindingFailureCount { get; private set; }
    public IReadOnlyList<PositioningV3AuthorityTelemetryEvent> Events => _inMemoryEvents;

    public void AttachLogger(PositioningV3CtSingleAuthorityLogger? logger)
    {
        lock (_gate) { _logger = logger; }
    }

    public PositioningV3ActiveGrantState? GetGrantForRound(long runtimeRoundId)
    {
        lock (_gate)
        {
            return _grantsByRound.TryGetValue(runtimeRoundId, out var g) ? g : null;
        }
    }

    public PositioningV3ActiveGrantState? GetActiveGrant(long runtimeRoundId)
    {
        lock (_gate)
        {
            return _grantsByRound.TryGetValue(runtimeRoundId, out var g) && !g.TerminalReleased ? g : null;
        }
    }

    public bool TryBlockDestinationChange(
        string runId,
        long runtimeRoundId,
        int scoreRoundId,
        int botSlot,
        string requestedSpotId,
        int tick)
    {
        lock (_gate)
        {
            if (_grantsByRound.TryGetValue(runtimeRoundId, out var g) && !g.TerminalReleased && g.BotSlot == botSlot)
            {
                if (!string.Equals(g.FrozenNeuralSpot, requestedSpotId, StringComparison.OrdinalIgnoreCase))
                {
                    DestinationChangeBlockedCount++;
                    Emit(new PositioningV3AuthorityTelemetryEvent
                    {
                        EventType = "NEURAL_DESTINATION_CHANGE_BLOCKED",
                        RunId = runId,
                        RuntimeRoundInstanceId = runtimeRoundId,
                        ScoreRoundId = scoreRoundId,
                        TransactionId = g.TransactionId,
                        HandoffState = nameof(AuthorityHandoffState.COMMITTED),
                        BotSlot = botSlot,
                        PlayerPseudonym = g.PlayerPseudonym,
                        UtilitySector = g.FrozenUtilitySector,
                        UtilitySpot = g.FrozenUtilitySpot,
                        NeuralSpot = g.FrozenNeuralSpot,
                        CanonicalNeuralSector = g.FrozenNeuralSector,
                        LeaseId = g.PositioningLeaseId,
                        FallbackReason = $"BLOCKED_CHANGE_TO:{requestedSpotId}",
                        GrantTick = g.GrantedTick,
                        ReleaseTick = tick
                    });
                }
                return true;
            }
            return false;
        }
    }

    public int UpdateAndGetStabilityStreak(long runtimeRoundId, int slot, string stateName, string spotId)
    {
        lock (_gate)
        {
            var key = (runtimeRoundId, slot);
            if (string.IsNullOrEmpty(spotId) || spotId == PositioningTransformerV3Service.NoValidCandidateCode)
            {
                _stability.Remove(key);
                return 0;
            }
            if (_stability.TryGetValue(key, out var prev) &&
                string.Equals(prev.StateName, stateName, StringComparison.Ordinal) &&
                string.Equals(prev.SpotId, spotId, StringComparison.Ordinal))
            {
                int next = prev.Streak + 1;
                _stability[key] = (stateName, spotId, next);
                return next;
            }
            _stability[key] = (stateName, spotId, 1);
            return 1;
        }
    }

    public static double ComputeRouteBudgetMarginMs(double expectedRouteDurationMs, double availableRouteTimeMs)
    {
        if (expectedRouteDurationMs <= 0.0 || availableRouteTimeMs <= 0.0)
            return double.NegativeInfinity;
        if (!double.IsFinite(expectedRouteDurationMs) || !double.IsFinite(availableRouteTimeMs))
            return double.NegativeInfinity;
        double dwellMs = DestinationDwellSeconds * 1000.0;
        return Math.Round(availableRouteTimeMs - (expectedRouteDurationMs + dwellMs + MinHandoffSafetyBufferMs), 3);
    }

    /// <summary>
    /// Margem contra o teto fixo de rota (18 s), consumindo o TotalExpectedRouteDurationMs uma unica vez.
    /// BudgetMarginMs = 18000 - 2500 (dwell) - 250 (buffer) - total. Marco 2B.10.17.7 §3.2.
    /// </summary>
    public static double ComputeTotalRouteBudgetMarginMs(double totalExpectedRouteDurationMs)
    {
        if (!double.IsFinite(totalExpectedRouteDurationMs) || totalExpectedRouteDurationMs <= 0.0)
            return double.NegativeInfinity;
        return Math.Round(
            RouteTimeoutSeconds * 1000.0
            - DestinationDwellSeconds * 1000.0
            - MinHandoffSafetyBufferMs
            - totalExpectedRouteDurationMs, 3);
    }

    /// <summary>
    /// Rastreia estabilidade continua (>= RequiredStabilityCycles = 5) para cada spot sobrevivente
    /// no Top-5 setorial em (runtimeRoundId, slot), sem reduzir o limiar de 5 ciclos.
    /// </summary>
    public IReadOnlyDictionary<string, int> UpdateAndGetStabilityStreaksForTop5(
        long runtimeRoundId,
        int slot,
        string stateName,
        IReadOnlyList<string> survivingSpotIds)
    {
        lock (_gate)
        {
            var key = (runtimeRoundId, slot);
            if (string.IsNullOrWhiteSpace(stateName) || survivingSpotIds == null || survivingSpotIds.Count == 0)
            {
                _spotStabilityByRoundSlot.Remove(key);
                return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }

            Dictionary<string, int>? prevMap = null;
            if (_spotStabilityByRoundSlot.TryGetValue(key, out var existing) &&
                string.Equals(existing.StateName, stateName, StringComparison.Ordinal))
            {
                prevMap = existing.StreaksBySpot;
            }

            var nextMap = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (string rawSpot in survivingSpotIds)
            {
                if (string.IsNullOrWhiteSpace(rawSpot) || rawSpot == PositioningTransformerV3Service.NoValidCandidateCode)
                    continue;
                int next = prevMap != null && prevMap.TryGetValue(rawSpot, out int p) ? p + 1 : 1;
                nextMap[rawSpot] = next;
            }

            _spotStabilityByRoundSlot[key] = (stateName, nextMap);
            return new Dictionary<string, int>(nextMap, StringComparer.OrdinalIgnoreCase);
        }
    }

    public string? ValidatePreConditionsReadOnly(
        long runtimeRoundId, int botSlot, string team, PositioningV3ShadowPrediction v3Pred,
        PlanPreservingRerankReport rerank, SafeRedirectEvaluation safeRedirect,
        bool roleCompatible, bool spotOccupied, bool spotReserved, bool routeCertified, bool spotReachable,
        bool hasContact, bool tookDamage, bool hostileUtility, bool inCombat,
        bool planStable, bool roleStable, bool teamDistributionApproved,
        int streak, double remainingMs, IAuthorityHandoffBackend backend, int scoreRoundId,
        CommitTriggerSnapshot commitSnapshot) =>
        ValidatePreConditions(
            runtimeRoundId, botSlot, team, v3Pred, rerank, safeRedirect,
            roleCompatible, spotOccupied, spotReserved, routeCertified, spotReachable,
            hasContact, tookDamage, hostileUtility, inCombat,
            planStable, roleStable, teamDistributionApproved,
            streak, remainingMs, backend, scoreRoundId, commitSnapshot);

    public void EmitCycleNonSelectedAudit(
        string runId,
        long runtimeRoundId,
        int scoreRoundId,
        double elapsedPostFreezeMs,
        int botSlot,
        string pseudo,
        PositioningV3ShadowPrediction v3Pred,
        PlanPreservingRerankReport rerank,
        SafeRedirectEvaluation safeRedirect,
        UtilityFallbackSnapshot fallbackSnapshot,
        float posX,
        float posY,
        float posZ,
        double distToSpot,
        object? distBefore,
        object? distAfter,
        CommitTriggerSnapshot? commitSnapshot,
        int streak,
        string rejectionReason,
        bool top5AlternativeUsed = false,
        string? top5OriginalRank1SpotId = null,
        int candidateOrderRankInCycle = 0,
        int cycleEligibleCtCount = 0,
        bool preparedRouteCacheHit = false,
        bool requireEntryCertification = false)
    {
        var effSnap = commitSnapshot ?? new CommitTriggerSnapshot();
        var cand = rerank.SectorMaskedTop5;
        double remainingMs = Math.Max(0.0, GrantDeadlinePostFreezeMs - elapsedPostFreezeMs);
        double firstInfMs;
        string txId;
        lock (_gate)
        {
            _txSeq++;
            txId = $"tx_r{runtimeRoundId}_s{botSlot}_{_txSeq}";
            if (!_firstInferenceMsByRound.ContainsKey(runtimeRoundId))
                _firstInferenceMsByRound[runtimeRoundId] = elapsedPostFreezeMs;
            firstInfMs = _firstInferenceMsByRound[runtimeRoundId];
        }
        double marginMs = ComputeRouteBudgetMarginMs(effSnap.ExpectedRouteDurationMs, effSnap.AvailableRouteTimeMs);
        double logMarginMs = double.IsFinite(marginMs) ? marginMs : 0.0;
        float secConf = v3Pred.RawNextSectorId >= 0 && v3Pred.RawNextSectorId < v3Pred.RawNextSectorProbabilities.Length
            ? v3Pred.RawNextSectorProbabilities[v3Pred.RawNextSectorId] : 0f;
        string origRank1 = !string.IsNullOrWhiteSpace(top5OriginalRank1SpotId)
            ? top5OriginalRank1SpotId!
            : cand.SelectedSpotId;

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "AUTHORITY_CANDIDATE",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = scoreRoundId,
            TransactionId = txId,
            HandoffState = nameof(AuthorityHandoffState.PREPARED),
            BotSlot = botSlot,
            PlayerPseudonym = pseudo,
            UtilitySector = fallbackSnapshot.UtilitySector,
            UtilitySpot = fallbackSnapshot.UtilitySpot,
            NeuralSpot = cand.SelectedSpotId,
            NeuralSpotId = cand.SelectedSpotId,
            CanonicalNeuralSector = cand.SelectedSector,
            GlobalRank = cand.GlobalRank,
            GlobalProbability = cand.GlobalProbability,
            SectorRenormProbability = cand.SectorRenormalizedProbability,
            ProbabilitySacrifice = cand.SacrificeVsGlobalTop1,
            StateConfidence = v3Pred.DecodedStateConfidence,
            SectorConfidence = secConf,
            SpotConfidence = v3Pred.DecodedSpotMaskedProbability,
            JointMargin = v3Pred.JointScoreMargin,
            StabilityCount = streak,
            SafeRedirectStatus = safeRedirect.ShadowEventTag,
            OpeningSessionStatus = safeRedirect.Status.ToString(),
            PosX = posX,
            PosY = posY,
            PosZ = posZ,
            DistanceToSpot = distToSpot,
            TeamDistributionBefore = distBefore,
            TeamDistributionAfter = distAfter,
            FirstInferenceAfterFreezeMs = firstInfMs,
            GrantWindowRemainingMs = remainingMs,
            PlanConstraintStatus = rerank.SectorResolution.PlanConstraintStatus,
            ExpectedRouteDurationMs = effSnap.ExpectedRouteDurationMs,
            RoundTimeRemainingMs = effSnap.RoundTimeRemainingMs,
            AvailableRouteTimeMs = effSnap.AvailableRouteTimeMs,
            RouteBudgetMarginMs = logMarginMs,
            Top5AlternativeUsed = top5AlternativeUsed,
            Top5OriginalRank1SpotId = origRank1,
            CandidateOrderRankInCycle = candidateOrderRankInCycle,
            CycleEligibleCtCount = cycleEligibleCtCount,
            PreparedRouteCacheHit = preparedRouteCacheHit,
        });

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "AUTHORITY_REJECTED",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = scoreRoundId,
            TransactionId = txId,
            HandoffState = nameof(AuthorityHandoffState.FAILED_CLOSED),
            BotSlot = botSlot,
            PlayerPseudonym = pseudo,
            UtilitySector = fallbackSnapshot.UtilitySector,
            UtilitySpot = fallbackSnapshot.UtilitySpot,
            NeuralSpot = cand.SelectedSpotId,
            NeuralSpotId = cand.SelectedSpotId,
            CanonicalNeuralSector = cand.SelectedSector,
            GlobalRank = cand.GlobalRank,
            GlobalProbability = cand.GlobalProbability,
            SectorRenormProbability = cand.SectorRenormalizedProbability,
            ProbabilitySacrifice = cand.SacrificeVsGlobalTop1,
            StateConfidence = v3Pred.DecodedStateConfidence,
            SectorConfidence = secConf,
            SpotConfidence = v3Pred.DecodedSpotMaskedProbability,
            JointMargin = v3Pred.JointScoreMargin,
            FallbackReason = string.IsNullOrWhiteSpace(rejectionReason) ? "OTHER_CONCRETE_REASON" : rejectionReason,
            StabilityCount = streak,
            SafeRedirectStatus = safeRedirect.ShadowEventTag,
            OpeningSessionStatus = safeRedirect.Status.ToString(),
            FirstInferenceAfterFreezeMs = firstInfMs,
            GrantWindowRemainingMs = remainingMs,
            PlanConstraintStatus = rerank.SectorResolution.PlanConstraintStatus,
            PosX = posX,
            PosY = posY,
            PosZ = posZ,
            DistanceToSpot = distToSpot,
            ExpectedRouteDurationMs = effSnap.ExpectedRouteDurationMs,
            RoundTimeRemainingMs = effSnap.RoundTimeRemainingMs,
            AvailableRouteTimeMs = effSnap.AvailableRouteTimeMs,
            RouteBudgetMarginMs = logMarginMs,
            Top5AlternativeUsed = top5AlternativeUsed,
            Top5OriginalRank1SpotId = origRank1,
            CandidateOrderRankInCycle = candidateOrderRankInCycle,
            CycleEligibleCtCount = cycleEligibleCtCount,
            PreparedRouteCacheHit = preparedRouteCacheHit,
        });
    }

    public void TripKillSwitch(
        string runId,
        long runtimeRoundId,
        int tick,
        string reason,
        IAuthorityHandoffBackend? backend = null)
    {
        PositioningV3ActiveGrantState? activeToRelease = null;
        lock (_gate)
        {
            KillSwitchTripped = true;
            if (runtimeRoundId > 0 && _grantsByRound.TryGetValue(runtimeRoundId, out var g) && !g.TerminalReleased)
            {
                activeToRelease = g;
            }
            else
            {
                activeToRelease = _grantsByRound.Values.FirstOrDefault(x => !x.TerminalReleased);
            }
        }

        if (activeToRelease != null && backend != null)
        {
            ExecuteImmediateFallback(runId, activeToRelease.RuntimeRoundInstanceId, tick, $"KILL_SWITCH:{reason}", backend);
        }

        lock (_gate)
        {
            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "KILL_SWITCH_APPLIED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = activeToRelease?.ScoreRoundId ?? 0,
                BotSlot = activeToRelease?.BotSlot ?? -1,
                PlayerPseudonym = activeToRelease?.PlayerPseudonym ?? string.Empty,
                FallbackReason = reason,
                ReleaseTick = tick
            });
        }
    }

    public AuthorityHandoffTransaction TryExecuteTransactionalGrant(
        string runId,
        long runtimeRoundId,
        int scoreRoundId,
        int tick,
        double elapsedPostFreezeMs,
        int botSlot,
        string pseudo,
        string team,
        PositioningV3ShadowPrediction v3Pred,
        PlanPreservingRerankReport rerank,
        SafeRedirectEvaluation safeRedirect,
        UtilityFallbackSnapshot fallbackSnapshot,
        bool roleCompatible,
        bool spotOccupied,
        bool spotReserved,
        bool routeCertified,
        bool spotReachable,
        bool hasContact,
        bool tookDamage,
        bool hostileUtility,
        bool inCombat,
        bool planStable,
        bool roleStable,
        bool teamDistributionApproved,
        float posX,
        float posY,
        float posZ,
        double distToSpot,
        object? distBefore,
        object? distAfter,
        IAuthorityHandoffBackend backend,
        Func<bool>? contextStillValidPreCommit = null,
        CommitTriggerSnapshot? commitSnapshot = null,
        PreparedNeuralRoute? preparedRoute = null,
        DiagnosticRouteParityResult? routeParity = null,
        bool requirePreparedCandidateRoute = false,
        int? precomputedStabilityOverride = null,
        bool top5AlternativeUsed = false,
        string? top5OriginalRank1SpotId = null,
        int candidateOrderRankInCycle = 0,
        int cycleEligibleCtCount = 0,
        bool preparedRouteCacheHit = false,
        bool requireEntryCertification = false)
    {
        var effSnap = commitSnapshot ?? new CommitTriggerSnapshot();
        var cand = rerank.SectorMaskedTop5;
        int streak;
        double firstInfMs;
        double remainingMs = Math.Max(0.0, GrantDeadlinePostFreezeMs - elapsedPostFreezeMs);
        double routeMarginRaw = ComputeRouteBudgetMarginMs(effSnap.ExpectedRouteDurationMs, effSnap.AvailableRouteTimeMs);
        double logMarginMs = double.IsFinite(routeMarginRaw) ? routeMarginRaw : 0.0;
        string origRank1 = !string.IsNullOrWhiteSpace(top5OriginalRank1SpotId)
            ? top5OriginalRank1SpotId!
            : cand.SelectedSpotId;
        string txId;

        lock (_gate)
        {
            _txSeq++;
            txId = $"tx_r{runtimeRoundId}_s{botSlot}_{_txSeq}";
            if (!_firstInferenceMsByRound.ContainsKey(runtimeRoundId))
                _firstInferenceMsByRound[runtimeRoundId] = elapsedPostFreezeMs;
            firstInfMs = _firstInferenceMsByRound[runtimeRoundId];

            streak = precomputedStabilityOverride ?? UpdateAndGetStabilityStreak(
                runtimeRoundId,
                botSlot,
                v3Pred.DecodedStateName,
                cand.HasCandidate ? cand.SelectedSpotId : string.Empty);
        }

        // Emite AUTHORITY_CANDIDATE antes do handoff
        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "AUTHORITY_CANDIDATE",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = scoreRoundId,
            TransactionId = txId,
            HandoffState = nameof(AuthorityHandoffState.PREPARED),
            BotSlot = botSlot,
            PlayerPseudonym = pseudo,
            UtilitySector = fallbackSnapshot.UtilitySector,
            UtilitySpot = fallbackSnapshot.UtilitySpot,
            NeuralSpot = cand.SelectedSpotId,
            NeuralSpotId = cand.SelectedSpotId,
            CanonicalNeuralSector = cand.SelectedSector,
            GlobalRank = cand.GlobalRank,
            GlobalProbability = cand.GlobalProbability,
            SectorRenormProbability = cand.SectorRenormalizedProbability,
            ProbabilitySacrifice = cand.SacrificeVsGlobalTop1,
            StateConfidence = v3Pred.DecodedStateConfidence,
            SectorConfidence = v3Pred.RawNextSectorId >= 0 && v3Pred.RawNextSectorId < v3Pred.RawNextSectorProbabilities.Length
                ? v3Pred.RawNextSectorProbabilities[v3Pred.RawNextSectorId] : 0f,
            SpotConfidence = v3Pred.DecodedSpotMaskedProbability,
            JointMargin = v3Pred.JointScoreMargin,
            StabilityCount = streak,
            SafeRedirectStatus = safeRedirect.ShadowEventTag,
            OpeningSessionStatus = safeRedirect.Status.ToString(),
            PosX = posX,
            PosY = posY,
            PosZ = posZ,
            DistanceToSpot = distToSpot,
            TeamDistributionBefore = distBefore,
            TeamDistributionAfter = distAfter,
            FirstInferenceAfterFreezeMs = firstInfMs,
            GrantWindowRemainingMs = remainingMs,
            PlanConstraintStatus = rerank.SectorResolution.PlanConstraintStatus,
            ExpectedRouteDurationMs = effSnap.ExpectedRouteDurationMs,
            RoundTimeRemainingMs = effSnap.RoundTimeRemainingMs,
            AvailableRouteTimeMs = effSnap.AvailableRouteTimeMs,
            RouteBudgetMarginMs = logMarginMs,
            Top5AlternativeUsed = top5AlternativeUsed,
            Top5OriginalRank1SpotId = origRank1,
            CandidateOrderRankInCycle = candidateOrderRankInCycle,
            CycleEligibleCtCount = cycleEligibleCtCount,
            PreparedRouteCacheHit = preparedRouteCacheHit
        });

        string? reject = ValidatePreConditions(
            runtimeRoundId, botSlot, team, v3Pred, rerank, safeRedirect,
            roleCompatible, spotOccupied, spotReserved, routeCertified, spotReachable,
            hasContact, tookDamage, hostileUtility, inCombat, planStable, roleStable,
            teamDistributionApproved, streak, remainingMs, backend, scoreRoundId, effSnap);

        if (reject != null)
        {
            var failedTx = new AuthorityHandoffTransaction
            {
                TransactionId = txId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = scoreRoundId,
                BotSlot = botSlot,
                PlayerPseudonym = pseudo,
                FrozenSpotId = cand.SelectedSpotId,
                FrozenSpotIndex = cand.SelectedSpotIndex,
                FrozenSector = cand.SelectedSector,
                State = AuthorityHandoffState.FAILED_CLOSED,
                FallbackSnapshot = fallbackSnapshot,
                FailureReason = reject,
                FirstInferenceAfterFreezeMs = firstInfMs,
                GrantWindowRemainingMs = remainingMs
            };
            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "AUTHORITY_REJECTED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = scoreRoundId,
                TransactionId = txId,
                HandoffState = nameof(AuthorityHandoffState.FAILED_CLOSED),
                BotSlot = botSlot,
                PlayerPseudonym = pseudo,
                UtilitySector = fallbackSnapshot.UtilitySector,
                UtilitySpot = fallbackSnapshot.UtilitySpot,
                NeuralSpot = cand.SelectedSpotId,
                NeuralSpotId = cand.SelectedSpotId,
                CanonicalNeuralSector = cand.SelectedSector,
                FallbackReason = reject,
                StabilityCount = streak,
                SafeRedirectStatus = safeRedirect.ShadowEventTag,
                OpeningSessionStatus = safeRedirect.Status.ToString(),
                FirstInferenceAfterFreezeMs = firstInfMs,
                GrantWindowRemainingMs = remainingMs,
                PlanConstraintStatus = rerank.SectorResolution.PlanConstraintStatus,
                PosX = posX,
                PosY = posY,
                PosZ = posZ,
                DistanceToSpot = distToSpot,
                ExpectedRouteDurationMs = effSnap.ExpectedRouteDurationMs,
                RoundTimeRemainingMs = effSnap.RoundTimeRemainingMs,
                AvailableRouteTimeMs = effSnap.AvailableRouteTimeMs,
                RouteBudgetMarginMs = logMarginMs,
                Top5AlternativeUsed = top5AlternativeUsed,
                Top5OriginalRank1SpotId = origRank1,
                CandidateOrderRankInCycle = candidateOrderRankInCycle,
                CycleEligibleCtCount = cycleEligibleCtCount,
                PreparedRouteCacheHit = preparedRouteCacheHit
            });
            return failedTx;
        }

        // Gate obrigatorio de rota preparada e paridade antes de liberar Utility.
        if (requirePreparedCandidateRoute)
        {
            string? prepReject = null;
            if (preparedRoute == null || !preparedRoute.IsValidForBinding)
            {
                prepReject = "MISSING_OR_INVALID_PREPARED_CANDIDATE_ROUTE";
            }
            else if (!string.Equals(preparedRoute.TargetSpotId, cand.SelectedSpotId, StringComparison.OrdinalIgnoreCase))
            {
                prepReject = $"PREPARED_ROUTE_SPOT_MISMATCH:{preparedRoute.TargetSpotId}!={cand.SelectedSpotId}";
            }
            else if (routeParity == null || !routeParity.RouteParity)
            {
                prepReject = "ROUTE_PARITY_FAILED:" + (routeParity?.FailureReason ?? "PARITY_NOT_EVALUATED");
            }

            if (prepReject != null)
            {
                lock (_gate) { BindingFailureCount++; }
                var failedTx = new AuthorityHandoffTransaction
                {
                    TransactionId = txId,
                    RuntimeRoundInstanceId = runtimeRoundId,
                    ScoreRoundId = scoreRoundId,
                    BotSlot = botSlot,
                    PlayerPseudonym = pseudo,
                    FrozenSpotId = cand.SelectedSpotId,
                    FrozenSpotIndex = cand.SelectedSpotIndex,
                    FrozenSector = cand.SelectedSector,
                    State = AuthorityHandoffState.FAILED_CLOSED,
                    FallbackSnapshot = fallbackSnapshot,
                    FailureReason = prepReject,
                    FirstInferenceAfterFreezeMs = firstInfMs,
                    GrantWindowRemainingMs = remainingMs,
                    FrozenPreparedRoute = preparedRoute,
                    RouteParity = routeParity?.RouteParity ?? false,
                };
                EmitRouteLifecycleEvent(
                    "AUTHORITY_ROUTE_BINDING_FAILED",
                    runId, runtimeRoundId, scoreRoundId, txId,
                    nameof(AuthorityHandoffState.FAILED_CLOSED),
                    botSlot, pseudo, cand.SelectedSpotId, cand.SelectedSector,
                    preparedRoute, boundRoute: null, routeParity,
                    leaseId: string.Empty, tick: tick, fallbackReason: prepReject);
                return failedTx;
            }
        }

        // Congela o objeto de rota preparada NA transacao antes de liberar Utility.
        var tx = new AuthorityHandoffTransaction
        {
            TransactionId = txId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = scoreRoundId,
            BotSlot = botSlot,
            PlayerPseudonym = pseudo,
            FrozenSpotId = cand.SelectedSpotId,
            FrozenSpotIndex = cand.SelectedSpotIndex,
            FrozenSector = cand.SelectedSector,
            State = AuthorityHandoffState.PREPARED,
            FallbackSnapshot = fallbackSnapshot,
            FirstInferenceAfterFreezeMs = firstInfMs,
            StabilityCompletedMs = elapsedPostFreezeMs,
            HandoffStartedMs = elapsedPostFreezeMs,
            GrantWindowRemainingMs = remainingMs,
            FrozenPreparedRoute = preparedRoute,
            RouteParity = routeParity?.RouteParity ?? false,
            RouteVersion = preparedRoute?.RouteVersion ?? string.Empty,
            WaypointSequenceSha256 = preparedRoute?.WaypointSequenceSha256 ?? string.Empty,
            CandidateRouteSha256 = preparedRoute?.CandidateRouteSha256 ?? string.Empty,
            FrozenWaypointCount = preparedRoute?.Waypoints.Count ?? effSnap.TotalWaypoints,
        };

        if (preparedRoute != null)
        {
            // Evento obrigatorio 1: AUTHORITY_CANDIDATE_ROUTE_SELECTED (antes de liberar Utility)
            EmitRouteLifecycleEvent(
                "AUTHORITY_CANDIDATE_ROUTE_SELECTED",
                runId, runtimeRoundId, scoreRoundId, txId,
                nameof(AuthorityHandoffState.PREPARED),
                botSlot, pseudo, cand.SelectedSpotId, cand.SelectedSector,
                preparedRoute, boundRoute: null, routeParity,
                leaseId: string.Empty, tick: tick);

            // Evento obrigatorio 2: AUTHORITY_HANDOFF_ROUTE_PREPARED (antes de liberar Utility)
            EmitRouteLifecycleEvent(
                "AUTHORITY_HANDOFF_ROUTE_PREPARED",
                runId, runtimeRoundId, scoreRoundId, txId,
                nameof(AuthorityHandoffState.PREPARED),
                botSlot, pseudo, cand.SelectedSpotId, cand.SelectedSector,
                preparedRoute, boundRoute: null, routeParity,
                leaseId: string.Empty, tick: tick);
        }

        // Gate de entrada (Marco 2B.10.17.7 §FASE A): o segmento posicao-real -> primeiro waypoint
        // precisa estar certificado pela posicao real do ciclo de avaliacao.
        if (requireEntryCertification && preparedRoute != null)
        {
            var entryCert = preparedRoute.EntryCertification;
            string? entryReject = null;
            if (entryCert == null || !entryCert.Executable)
            {
                entryReject = "GRANT_ENTRY_SEGMENT_NOT_CERTIFIED:" +
                    (entryCert?.FailureReason ?? "ENTRY_CERTIFICATION_MISSING");
            }
            else if (entryCert.GrantPosition != null && entryCert.GrantPosition.Length >= 3)
            {
                double dx = posX - entryCert.GrantPosition[0];
                double dy = posY - entryCert.GrantPosition[1];
                double dz = posZ - entryCert.GrantPosition[2];
                double drift = Math.Sqrt(dx * dx + dy * dy + dz * dz);
                if (drift > GrantEntryStartDriftToleranceUnits)
                {
                    entryReject = $"GRANT_ENTRY_START_DRIFT:{drift:F1}>{GrantEntryStartDriftToleranceUnits:F1}";
                }
            }

            if (entryReject != null)
            {
                lock (_gate) { BindingFailureCount++; }
                var entryFailedTx = new AuthorityHandoffTransaction
                {
                    TransactionId = txId,
                    RuntimeRoundInstanceId = runtimeRoundId,
                    ScoreRoundId = scoreRoundId,
                    BotSlot = botSlot,
                    PlayerPseudonym = pseudo,
                    FrozenSpotId = cand.SelectedSpotId,
                    FrozenSpotIndex = cand.SelectedSpotIndex,
                    FrozenSector = cand.SelectedSector,
                    State = AuthorityHandoffState.FAILED_CLOSED,
                    FallbackSnapshot = fallbackSnapshot,
                    FailureReason = entryReject,
                    FirstInferenceAfterFreezeMs = firstInfMs,
                    GrantWindowRemainingMs = remainingMs
                };
                Emit(new PositioningV3AuthorityTelemetryEvent
                {
                    EventType = "AUTHORITY_REJECTED",
                    RunId = runId,
                    RuntimeRoundInstanceId = runtimeRoundId,
                    ScoreRoundId = scoreRoundId,
                    TransactionId = txId,
                    HandoffState = nameof(AuthorityHandoffState.FAILED_CLOSED),
                    BotSlot = botSlot,
                    PlayerPseudonym = pseudo,
                    UtilitySector = fallbackSnapshot.UtilitySector,
                    UtilitySpot = fallbackSnapshot.UtilitySpot,
                    NeuralSpot = cand.SelectedSpotId,
                    NeuralSpotId = cand.SelectedSpotId,
                    CanonicalNeuralSector = cand.SelectedSector,
                    FallbackReason = entryReject,
                    StabilityCount = streak,
                    PosX = posX,
                    PosY = posY,
                    PosZ = posZ,
                    DistanceToSpot = distToSpot,
                    ExpectedRouteDurationMs = effSnap.ExpectedRouteDurationMs,
                    AvailableRouteTimeMs = effSnap.AvailableRouteTimeMs,
                    RouteBudgetMarginMs = logMarginMs,
                    FirstInferenceAfterFreezeMs = firstInfMs,
                    GrantWindowRemainingMs = remainingMs
                });
                return entryFailedTx;
            }
        }

        lock (_gate) { GrantAttemptCount++; }

        bool posLeaseAcquired = false;
        bool movLeaseAcquired = false;
        string posLeaseId = string.Empty;
        string neuralRouteId = string.Empty;
        BoundNeuralSessionRoute? boundRoute = null;

        try
        {
            if (KillSwitchTripped)
                return RollbackTx(tx, runId, tick, "KILL_SWITCH_DURING_HANDOFF", false, false, backend);

            tx.State = AuthorityHandoffState.UTILITY_RELEASE_STARTED;
            if (!backend.ReleaseUtilityRouteAndLease(scoreRoundId, botSlot, tick, "NEURAL_SAFE_REDIRECT", out int ticksNoOwner, out double msNoOwner))
                return RollbackTx(tx, runId, tick, "UTILITY_RELEASE_FAILED", false, false, backend);

            tx.TicksWithoutMovementOwner = ticksNoOwner;
            tx.MillisecondsWithoutMovementOwner = msNoOwner;

            if (!backend.VerifyUtilityAccountingClosed(scoreRoundId, botSlot))
                return RollbackTx(tx, runId, tick, "UTILITY_ACCOUNTING_NOT_CLOSED", false, false, backend);

            tx.State = AuthorityHandoffState.UTILITY_RELEASE_CONFIRMED;
            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "UTILITY_ROUTE_RELEASED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = scoreRoundId,
                TransactionId = txId,
                HandoffState = nameof(AuthorityHandoffState.UTILITY_RELEASE_CONFIRMED),
                BotSlot = botSlot,
                PlayerPseudonym = pseudo,
                UtilitySector = fallbackSnapshot.UtilitySector,
                UtilitySpot = fallbackSnapshot.UtilitySpot,
                TicksWithoutMovementOwner = ticksNoOwner,
                MillisecondsWithoutMovementOwner = msNoOwner
            });

            if (KillSwitchTripped)
                return RollbackTx(tx, runId, tick, "KILL_SWITCH_DURING_HANDOFF", false, false, backend);
            if (contextStillValidPreCommit != null && !contextStillValidPreCommit())
                return RollbackTx(tx, runId, tick, "CONTEXT_CHANGED_DURING_HANDOFF", false, false, backend);
            if (backend.HasActiveMovementOwnerConflict(botSlot))
            {
                lock (_gate) { OverlappingMovementOwnersCount++; }
                tx.OverlappingMovementOwners++;
                return RollbackTx(tx, runId, tick, "POSITIONING_LEASE_ACQUIRE_FAILED", false, false, backend);
            }

            if (!backend.AcquirePositioningLease(
                    runId, runtimeRoundId, tick, botSlot, pseudo,
                    fallbackSnapshot.UtilitySector, fallbackSnapshot.UtilitySpot,
                    cand.SelectedSector, cand.SelectedSpotId, out posLeaseId))
            {
                return RollbackTx(tx, runId, tick, "POSITIONING_LEASE_ACQUIRE_FAILED", false, false, backend);
            }
            posLeaseAcquired = true;
            tx.State = AuthorityHandoffState.POSITIONING_LEASE_ACQUIRED;

            // Passo 8 (Marco 2B.10.17.7 §4.1): reserva criada em CREATED antes de liberar a Utility.
            var reservationRequest = new NeuralSpotReservation
            {
                ReservationId = $"nres_r{runtimeRoundId}_s{botSlot}",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = scoreRoundId,
                BotSlot = botSlot,
                PlayerPseudonym = pseudo,
                SpotId = cand.SelectedSpotId,
                SpotIndex = cand.SelectedSpotIndex,
                Sector = cand.SelectedSector,
                TransactionId = txId,
                LeaseId = posLeaseId,
                CreatedTick = tick,
                ExpiresAtTick = long.MaxValue,
                State = NeuralSpotReservationState.CREATED,
            };
            if (!SpotReservations.TryCreate(reservationRequest, out var createdReservation, out string resFail))
            {
                return RollbackTx(tx, runId, tick,
                    "NEURAL_SPOT_RESERVATION_FAILED:" + resFail, posLeaseAcquired, movLeaseAcquired, backend);
            }
            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "NEURAL_SPOT_RESERVATION_CREATED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = scoreRoundId,
                TransactionId = txId,
                HandoffState = nameof(AuthorityHandoffState.POSITIONING_LEASE_ACQUIRED),
                BotSlot = botSlot,
                PlayerPseudonym = pseudo,
                NeuralSpot = cand.SelectedSpotId,
                NeuralSpotId = cand.SelectedSpotId,
                CanonicalNeuralSector = cand.SelectedSector,
                LeaseId = posLeaseId,
                GrantTick = tick,
                FallbackReason = createdReservation.ReservationId
            });

            if (preparedRoute != null)
            {
                if (!backend.AcquireNeuralMovementLeaseAndStartPreparedRoute(
                        scoreRoundId, botSlot, pseudo, preparedRoute, tick,
                        out boundRoute, out string bindFail) || boundRoute == null)
                {
                    string reasonCode = string.IsNullOrWhiteSpace(bindFail) ? "NEURAL_ROUTE_START_FAILED" : bindFail;
                    lock (_gate) { BindingFailureCount++; }
                    EmitRouteLifecycleEvent(
                        "AUTHORITY_ROUTE_BINDING_FAILED",
                        runId, runtimeRoundId, scoreRoundId, txId,
                        nameof(AuthorityHandoffState.ROLLED_BACK),
                        botSlot, pseudo, cand.SelectedSpotId, cand.SelectedSector,
                        preparedRoute, boundRoute, routeParity,
                        posLeaseId, tick, reasonCode);
                    return RollbackTx(tx, runId, tick, "AUTHORITY_ROUTE_BINDING_FAILED:" + reasonCode, posLeaseAcquired, movLeaseAcquired, backend);
                }

                movLeaseAcquired = true;
                var bindCheck = DiagnosticRouteParity.VerifyBoundSession(preparedRoute, boundRoute);
                bool fourFieldMatch = string.Equals(boundRoute.RouteId, preparedRoute.RouteId, StringComparison.Ordinal)
                    && string.Equals(boundRoute.RouteVersion, preparedRoute.RouteVersion, StringComparison.Ordinal)
                    && string.Equals(boundRoute.WaypointSequenceSha256, preparedRoute.WaypointSequenceSha256, StringComparison.Ordinal)
                    && boundRoute.WaypointCount == preparedRoute.Waypoints.Count;
                if (!bindCheck.RouteParity || !fourFieldMatch)
                {
                    string mismatch = !bindCheck.RouteParity ? bindCheck.FailureReason : "FOUR_FIELD_INVARIANT_MISMATCH";
                    lock (_gate) { BindingFailureCount++; }
                    EmitRouteLifecycleEvent(
                        "AUTHORITY_ROUTE_BINDING_FAILED",
                        runId, runtimeRoundId, scoreRoundId, txId,
                        nameof(AuthorityHandoffState.ROLLED_BACK),
                        botSlot, pseudo, cand.SelectedSpotId, cand.SelectedSector,
                        preparedRoute, boundRoute, bindCheck,
                        posLeaseId, tick, mismatch);
                    return RollbackTx(tx, runId, tick, "SESSION_BINDING_MISMATCH:" + mismatch, posLeaseAcquired, movLeaseAcquired, backend);
                }

                neuralRouteId = boundRoute.RouteId;
                tx.BoundRoute = boundRoute;
                tx.State = AuthorityHandoffState.MOVEMENT_LEASE_ACQUIRED;

                // Evento obrigatorio 3: AUTHORITY_NEURAL_SESSION_ROUTE_BOUND
                EmitRouteLifecycleEvent(
                    "AUTHORITY_NEURAL_SESSION_ROUTE_BOUND",
                    runId, runtimeRoundId, scoreRoundId, txId,
                    nameof(AuthorityHandoffState.MOVEMENT_LEASE_ACQUIRED),
                    botSlot, pseudo, cand.SelectedSpotId, cand.SelectedSector,
                    preparedRoute, boundRoute, routeParity,
                    posLeaseId, tick);
            }
            else
            {
                if (!backend.AcquireNeuralMovementLeaseAndStartRoute(scoreRoundId, botSlot, pseudo, cand.SelectedSpotId, tick, out neuralRouteId))
                {
                    return RollbackTx(tx, runId, tick, "NEURAL_ROUTE_START_FAILED", posLeaseAcquired, movLeaseAcquired, backend);
                }
                movLeaseAcquired = true;
                tx.State = AuthorityHandoffState.MOVEMENT_LEASE_ACQUIRED;
            }
            tx.State = AuthorityHandoffState.NEURAL_ROUTE_STARTED;

            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "NEURAL_ROUTE_STARTED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = scoreRoundId,
                TransactionId = txId,
                HandoffState = nameof(AuthorityHandoffState.NEURAL_ROUTE_STARTED),
                BotSlot = botSlot,
                PlayerPseudonym = pseudo,
                NeuralSpot = cand.SelectedSpotId,
                NeuralSpotId = cand.SelectedSpotId,
                CanonicalNeuralSector = cand.SelectedSector,
                RouteId = neuralRouteId,
                CandidateRouteId = preparedRoute?.RouteId ?? neuralRouteId,
                RouteVersion = preparedRoute?.RouteVersion ?? string.Empty,
                CandidateRouteVersion = preparedRoute?.RouteVersion ?? string.Empty,
                WaypointSequenceSha256 = preparedRoute?.WaypointSequenceSha256 ?? string.Empty,
                CandidateRouteSha256 = preparedRoute?.CandidateRouteSha256 ?? string.Empty,
                CandidateRouteApplied = preparedRoute?.CandidateRouteApplied ?? false,
                WaypointCount = preparedRoute?.Waypoints.Count ?? effSnap.TotalWaypoints,
                SessionRouteId = boundRoute?.RouteId ?? string.Empty,
                SessionWaypointCount = boundRoute?.WaypointCount ?? 0,
                LeaseId = posLeaseId,
                GrantTick = tick
            });

            if (KillSwitchTripped)
                return RollbackTx(tx, runId, tick, "KILL_SWITCH_DURING_HANDOFF", posLeaseAcquired, movLeaseAcquired, backend);

            // Passo 13: CREATED -> ACTIVE somente apos a rota neural iniciar.
            if (!SpotReservations.TryActivate(runtimeRoundId, cand.SelectedSpotId, botSlot, tick))
            {
                return RollbackTx(tx, runId, tick,
                    "NEURAL_RESERVATION_ACTIVATION_FAILED", posLeaseAcquired, movLeaseAcquired, backend);
            }

            tx.State = AuthorityHandoffState.COMMITTED;
            tx.HandoffCommittedMs = elapsedPostFreezeMs;

            CanonicalSector frozenUtilCanon = effSnap.FrozenUtilitySectorCanonical != CanonicalSector.Unknown
                ? effSnap.FrozenUtilitySectorCanonical
                : (fallbackSnapshot.UtilitySectorCanonical != CanonicalSector.Unknown
                    ? fallbackSnapshot.UtilitySectorCanonical
                    : CanonicalSectorNormalizer.NormalizeSpotSector(fallbackSnapshot.UtilitySpot, fallbackSnapshot.UtilitySector));
            string frozenUtilRaw = !string.IsNullOrWhiteSpace(effSnap.FrozenUtilitySectorRaw)
                ? effSnap.FrozenUtilitySectorRaw
                : (!string.IsNullOrWhiteSpace(fallbackSnapshot.UtilitySectorRaw)
                    ? fallbackSnapshot.UtilitySectorRaw
                    : fallbackSnapshot.UtilitySector);
            CanonicalSector neuralSecCanon = CanonicalSectorNormalizer.NormalizeSpotSector(cand.SelectedSpotId, cand.SelectedSector);
            string frozenUtilCanonStr = CanonicalSectorNormalizer.ToCanonicalString(frozenUtilCanon);
            string neuralSecCanonStr = CanonicalSectorNormalizer.ToCanonicalString(neuralSecCanon);
            int boundWaypointCount = preparedRoute?.Waypoints.Count ?? effSnap.TotalWaypoints;

            lock (_gate)
            {
                CommittedGrantCount++;
                _grantsByRound[runtimeRoundId] = new PositioningV3ActiveGrantState
                {
                    RuntimeRoundInstanceId = runtimeRoundId,
                    ScoreRoundId = scoreRoundId,
                    BotSlot = botSlot,
                    PlayerPseudonym = pseudo,
                    FrozenNeuralSpot = cand.SelectedSpotId,
                    FrozenNeuralSector = neuralSecCanon != CanonicalSector.Unknown ? neuralSecCanonStr : cand.SelectedSector,
                    NeuralSectorCanonical = neuralSecCanon,
                    FrozenUtilitySector = frozenUtilCanon != CanonicalSector.Unknown ? frozenUtilCanonStr : fallbackSnapshot.UtilitySector,
                    FrozenUtilitySectorRaw = frozenUtilRaw,
                    FrozenUtilitySectorCanonical = frozenUtilCanon,
                    TransactionState = AuthorityHandoffState.COMMITTED,
                    FrozenUtilitySpot = fallbackSnapshot.UtilitySpot,
                    FrozenRouteId = neuralRouteId,
                    TransactionId = txId,
                    PositioningLeaseId = posLeaseId,
                    FrozenPreparedRoute = preparedRoute,
                    BoundRoute = boundRoute,
                    RouteParity = routeParity?.RouteParity ?? false,
                    RouteVersion = preparedRoute?.RouteVersion ?? string.Empty,
                    WaypointSequenceSha256 = preparedRoute?.WaypointSequenceSha256 ?? string.Empty,
                    CandidateRouteSha256 = preparedRoute?.CandidateRouteSha256 ?? string.Empty,
                    FrozenWaypointCount = boundWaypointCount,
                    GrantedTick = tick,
                    RouteStartTick = tick,
                    CommitSnapshot = effSnap with
                    {
                        TotalWaypoints = boundWaypointCount,
                        UtilitySectorRaw = !string.IsNullOrWhiteSpace(effSnap.UtilitySectorRaw) ? effSnap.UtilitySectorRaw : frozenUtilRaw,
                        UtilitySectorCanonical = effSnap.UtilitySectorCanonical != CanonicalSector.Unknown ? effSnap.UtilitySectorCanonical : frozenUtilCanon,
                        FrozenUtilitySectorRaw = frozenUtilRaw,
                        FrozenUtilitySectorCanonical = frozenUtilCanon
                    },
                    FallbackSnapshot = fallbackSnapshot
                };
            }

            // Evento obrigatorio 4: AUTHORITY_GRANTED emitido SOMENTE apos COMMITTED (§6)
            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "AUTHORITY_GRANTED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = scoreRoundId,
                TransactionId = txId,
                HandoffState = nameof(AuthorityHandoffState.COMMITTED),
                BotSlot = botSlot,
                PlayerPseudonym = pseudo,
                UtilitySector = frozenUtilCanon != CanonicalSector.Unknown ? frozenUtilCanonStr : fallbackSnapshot.UtilitySector,
                UtilitySectorRaw = frozenUtilRaw,
                UtilitySectorCanonical = frozenUtilCanonStr,
                FrozenUtilitySectorRaw = frozenUtilRaw,
                FrozenUtilitySectorCanonical = frozenUtilCanonStr,
                NeuralSectorCanonical = neuralSecCanonStr,
                UtilitySpot = fallbackSnapshot.UtilitySpot,
                NeuralSpot = cand.SelectedSpotId,
                NeuralSpotId = cand.SelectedSpotId,
                CanonicalNeuralSector = neuralSecCanon != CanonicalSector.Unknown ? neuralSecCanonStr : cand.SelectedSector,
                GlobalRank = cand.GlobalRank,
                GlobalProbability = cand.GlobalProbability,
                SectorRenormProbability = cand.SectorRenormalizedProbability,
                ProbabilitySacrifice = cand.SacrificeVsGlobalTop1,
                StateConfidence = v3Pred.DecodedStateConfidence,
                SectorConfidence = v3Pred.RawNextSectorId >= 0 && v3Pred.RawNextSectorId < v3Pred.RawNextSectorProbabilities.Length
                    ? v3Pred.RawNextSectorProbabilities[v3Pred.RawNextSectorId] : 0f,
                SpotConfidence = v3Pred.DecodedSpotMaskedProbability,
                JointMargin = v3Pred.JointScoreMargin,
                StabilityCount = streak,
                SafeRedirectStatus = safeRedirect.ShadowEventTag,
                OpeningSessionStatus = safeRedirect.Status.ToString(),
                RouteId = neuralRouteId,
                CandidateRouteId = preparedRoute?.RouteId ?? neuralRouteId,
                CandidateRouteVersion = preparedRoute?.RouteVersion ?? string.Empty,
                RouteVersion = preparedRoute?.RouteVersion ?? string.Empty,
                CandidateRouteSha256 = preparedRoute?.CandidateRouteSha256 ?? string.Empty,
                CandidateRouteApplied = preparedRoute?.CandidateRouteApplied ?? false,
                RouteSource = preparedRoute?.RouteSource ?? string.Empty,
                RouteBuilder = preparedRoute?.RouteBuilder ?? string.Empty,
                RouteCertificationSummary = preparedRoute?.RouteCertificationSummary ?? string.Empty,
                WaypointCount = boundWaypointCount,
                WaypointSequenceSha256 = preparedRoute?.WaypointSequenceSha256 ?? string.Empty,
                FirstWaypoint = preparedRoute?.FirstWaypoint ?? string.Empty,
                FinalWaypoint = preparedRoute?.FinalWaypoint ?? string.Empty,
                BlockedAreas = preparedRoute?.BlockedAreas,
                BlockedEdges = preparedRoute?.BlockedEdges,
                SessionRouteId = boundRoute?.RouteId ?? neuralRouteId,
                SessionWaypointCount = boundRoute?.WaypointCount ?? boundWaypointCount,
                RouteParity = routeParity?.RouteParity ?? false,
                RouteParityFailureReason = routeParity?.FailureReason ?? string.Empty,
                LeaseId = posLeaseId,
                GrantTick = tick,
                RouteStartTick = tick,
                PosX = posX,
                PosY = posY,
                PosZ = posZ,
                TargetX = effSnap.TargetX,
                TargetY = effSnap.TargetY,
                TargetZ = effSnap.TargetZ,
                InitialNavDistance = effSnap.InitialNavDistance >= 0 ? effSnap.InitialNavDistance : distToSpot,
                TotalWaypoints = boundWaypointCount,
                DistanceToSpot = distToSpot,
                TeamDistributionBefore = distBefore,
                TeamDistributionAfter = distAfter,
                TicksWithoutMovementOwner = tx.TicksWithoutMovementOwner,
                MillisecondsWithoutMovementOwner = tx.MillisecondsWithoutMovementOwner,
                OverlappingMovementOwners = tx.OverlappingMovementOwners,
                FirstInferenceAfterFreezeMs = tx.FirstInferenceAfterFreezeMs,
                StabilityCompletedMs = tx.StabilityCompletedMs,
                HandoffStartedMs = tx.HandoffStartedMs,
                HandoffCommittedMs = tx.HandoffCommittedMs,
                GrantWindowRemainingMs = tx.GrantWindowRemainingMs,
                PlanConstraintStatus = rerank.SectorResolution.PlanConstraintStatus,
                FreezeEndTick = effSnap.FreezeEndTick,
                ExpectedRouteDurationMs = effSnap.ExpectedRouteDurationMs,
                RoundTimeRemainingMs = effSnap.RoundTimeRemainingMs,
                AvailableRouteTimeMs = effSnap.AvailableRouteTimeMs,
                ContactAtGrant = effSnap.ContactAtGrant,
                DamageAtGrant = effSnap.DamageAtGrant,
                CombatAtGrant = effSnap.CombatAtGrant,
                PlanRevisionAtGrant = effSnap.PlanRevisionAtGrant,
                RoleRevisionAtGrant = effSnap.RoleRevisionAtGrant,
                OccupiedAtGrant = effSnap.OccupiedAtGrant,
                RouteBudgetMarginMs = logMarginMs,
                Top5AlternativeUsed = top5AlternativeUsed,
                Top5OriginalRank1SpotId = origRank1,
                CandidateOrderRankInCycle = candidateOrderRankInCycle,
                CycleEligibleCtCount = cycleEligibleCtCount,
                PreparedRouteCacheHit = preparedRouteCacheHit
            });

            return tx;
        }
        catch (Exception ex)
        {
            return RollbackTx(tx, runId, tick, $"EXCEPTION_DURING_HANDOFF:{ex.GetType().Name}", posLeaseAcquired, movLeaseAcquired, backend);
        }
    }

    private void EmitRouteLifecycleEvent(
        string eventType,
        string runId,
        long runtimeRoundId,
        int scoreRoundId,
        string txId,
        string handoffState,
        int botSlot,
        string pseudo,
        string neuralSpot,
        string canonicalNeuralSector,
        PreparedNeuralRoute? prepared,
        BoundNeuralSessionRoute? boundRoute,
        DiagnosticRouteParityResult? parity,
        string leaseId,
        int tick,
        string fallbackReason = "")
    {
        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = eventType,
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = scoreRoundId,
            TransactionId = txId,
            HandoffState = handoffState,
            BotSlot = botSlot,
            PlayerPseudonym = pseudo,
            NeuralSpot = neuralSpot,
            NeuralSpotId = neuralSpot,
            CanonicalNeuralSector = canonicalNeuralSector,
            RouteId = prepared?.RouteId ?? boundRoute?.RouteId ?? string.Empty,
            CandidateRouteId = prepared?.RouteId ?? boundRoute?.RouteId ?? string.Empty,
            CandidateRouteVersion = prepared?.RouteVersion ?? boundRoute?.RouteVersion ?? string.Empty,
            RouteVersion = prepared?.RouteVersion ?? boundRoute?.RouteVersion ?? string.Empty,
            CandidateRouteSha256 = prepared?.CandidateRouteSha256 ?? boundRoute?.CandidateRouteSha256 ?? string.Empty,
            CandidateRouteApplied = prepared?.CandidateRouteApplied ?? boundRoute?.CandidateRouteApplied ?? false,
            RouteSource = prepared?.RouteSource ?? boundRoute?.RouteSource ?? string.Empty,
            RouteBuilder = prepared?.RouteBuilder ?? boundRoute?.RouteBuilder ?? string.Empty,
            RouteCertificationSummary = prepared?.RouteCertificationSummary ?? boundRoute?.RouteCertificationSummary ?? string.Empty,
            WaypointCount = prepared?.Waypoints.Count ?? boundRoute?.WaypointCount ?? 0,
            TotalWaypoints = prepared?.Waypoints.Count ?? boundRoute?.WaypointCount ?? 0,
            WaypointSequenceSha256 = prepared?.WaypointSequenceSha256 ?? boundRoute?.WaypointSequenceSha256 ?? string.Empty,
            FirstWaypoint = prepared?.FirstWaypoint ?? boundRoute?.FirstWaypoint ?? string.Empty,
            FinalWaypoint = prepared?.FinalWaypoint ?? boundRoute?.FinalWaypoint ?? string.Empty,
            BlockedAreas = prepared?.BlockedAreas ?? boundRoute?.BlockedAreas,
            BlockedEdges = prepared?.BlockedEdges ?? boundRoute?.BlockedEdges,
            SessionRouteId = boundRoute?.RouteId ?? string.Empty,
            SessionWaypointCount = boundRoute?.WaypointCount ?? 0,
            RouteParity = parity?.RouteParity ?? false,
            RouteParityFailureReason = parity?.FailureReason ?? string.Empty,
            LeaseId = leaseId,
            GrantTick = tick,
            FallbackReason = fallbackReason,
        });
    }

    public PostGrantTriggerDecision EvaluatePostGrantTrigger(PositioningV3ActiveGrantState grant, PostGrantTriggerObservation obs) =>
        PositioningV3CtSingleGateEvaluator.EvaluatePostGrantTrigger(grant, obs);

    public bool RecordNeuralDwellStarted(
        string runId,
        long runtimeRoundId,
        int tick,
        RouteExecutionTelemetrySnapshot? routeSnapshot = null)
    {
        PositioningV3ActiveGrantState? grant;
        lock (_gate)
        {
            if (!_grantsByRound.TryGetValue(runtimeRoundId, out grant) || grant.TerminalReleased || grant.DwellStarted)
                return false;
            grant.DwellStarted = true;
            grant.DwellStartedTick = tick;
            if (routeSnapshot != null)
            {
                grant.FinalWaypointReached |= routeSnapshot.FinalWaypointReached;
                grant.PhysicalToleranceReached |= routeSnapshot.PhysicalToleranceReached;
            }
        }

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "DESTINATION_DWELL_STARTED",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = grant.ScoreRoundId,
            TransactionId = grant.TransactionId,
            HandoffState = nameof(AuthorityHandoffState.COMMITTED),
            BotSlot = grant.BotSlot,
            PlayerPseudonym = grant.PlayerPseudonym,
            UtilitySector = grant.FrozenUtilitySector,
            UtilitySpot = grant.FrozenUtilitySpot,
            UtilitySectorRaw = grant.FrozenUtilitySectorRaw,
            UtilitySectorCanonical = CanonicalSectorNormalizer.ToCanonicalString(grant.FrozenUtilitySectorCanonical),
            FrozenUtilitySectorRaw = grant.FrozenUtilitySectorRaw,
            FrozenUtilitySectorCanonical = CanonicalSectorNormalizer.ToCanonicalString(grant.FrozenUtilitySectorCanonical),
            NeuralSectorCanonical = CanonicalSectorNormalizer.ToCanonicalString(grant.NeuralSectorCanonical),
            NeuralSpot = grant.FrozenNeuralSpot,
            CanonicalNeuralSector = grant.FrozenNeuralSector,
            RouteId = grant.FrozenRouteId,
            LeaseId = grant.PositioningLeaseId,
            GrantTick = grant.GrantedTick,
            RouteStartTick = grant.RouteStartTick,
            ElapsedAuthorityMs = Math.Round(Math.Max(0.0, (tick - grant.GrantedTick) * (1000.0 / 64.0)), 2),
            PosX = routeSnapshot?.PosX ?? 0f,
            PosY = routeSnapshot?.PosY ?? 0f,
            PosZ = routeSnapshot?.PosZ ?? 0f,
            TargetX = routeSnapshot?.TargetX ?? grant.CommitSnapshot.TargetX,
            TargetY = routeSnapshot?.TargetY ?? grant.CommitSnapshot.TargetY,
            TargetZ = routeSnapshot?.TargetZ ?? grant.CommitSnapshot.TargetZ,
            RemainingNavDistance = routeSnapshot?.RemainingNavDistance ?? -1.0,
            PhysicalDistanceToTarget = routeSnapshot?.PhysicalDistanceToTarget ?? -1.0,
            SpeedAtTarget = routeSnapshot?.SpeedAtTarget ?? 0f,
            FinalWaypointReached = routeSnapshot?.FinalWaypointReached ?? false,
            PhysicalToleranceReached = routeSnapshot?.PhysicalToleranceReached ?? false,
            DwellStarted = true,
            DwellCompleted = false,
            DwellDurationSeconds = 0.0
        });
        return true;
    }

    public bool RecordNeuralDwellReset(
        string runId,
        long runtimeRoundId,
        int tick,
        double physDist,
        float speed,
        string resetReason)
    {
        PositioningV3ActiveGrantState? grant;
        lock (_gate)
        {
            if (!_grantsByRound.TryGetValue(runtimeRoundId, out grant) || grant.TerminalReleased || !grant.DwellStarted)
                return false;
            grant.DwellStarted = false;
            grant.DwellStartedTick = null;
            grant.DwellCompleted = false;
            grant.DwellDurationSeconds = 0.0;
            grant.DwellResetCount++;
        }

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "DESTINATION_DWELL_RESET",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = grant.ScoreRoundId,
            TransactionId = grant.TransactionId,
            HandoffState = nameof(AuthorityHandoffState.COMMITTED),
            BotSlot = grant.BotSlot,
            PlayerPseudonym = grant.PlayerPseudonym,
            NeuralSpot = grant.FrozenNeuralSpot,
            CanonicalNeuralSector = grant.FrozenNeuralSector,
            FallbackReason = resetReason,
            PhysicalDistanceToTarget = physDist,
            SpeedAtTarget = speed,
            DwellStarted = false,
            DwellCompleted = false,
            DwellDurationSeconds = 0.0
        });
        return true;
    }

    public LocalRecoveryPreCheckResult TryBeginLocalRecovery(
        string runId,
        long runtimeRoundId,
        LocalRecoveryPreCheckInput preCheck,
        double progressBefore,
        double remainingDistanceBefore,
        IAuthorityHandoffBackend? backend = null,
        bool executeFallbackOnReject = true)
    {
        if (preCheck == null)
        {
            return new LocalRecoveryPreCheckResult
            {
                DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN,
                OutcomeClassification = LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                ResultState = LocalRecoveryState.UNSAFE,
                Allowed = false,
                FallbackReason = "NEURAL_RECOVERY_CONTEXT_UNKNOWN",
                TriggerField = "precheck_input"
            };
        }

        PositioningV3ActiveGrantState? grant;
        lock (_gate)
        {
            if (!_grantsByRound.TryGetValue(runtimeRoundId, out grant) ||
                grant.TerminalReleased ||
                grant.TransactionState != AuthorityHandoffState.COMMITTED)
            {
                return new LocalRecoveryPreCheckResult
                {
                    DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN,
                    OutcomeClassification = LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                    ResultState = LocalRecoveryState.REJECTED,
                    Allowed = false,
                    FallbackReason = "NO_ACTIVE_GRANT_FOR_RECOVERY",
                    TriggerField = "grant_state"
                };
            }

            if (preCheck.BotSlot != grant.BotSlot ||
                preCheck.ScoreRoundId != grant.ScoreRoundId ||
                !string.Equals(preCheck.OriginalNeuralSpot, grant.FrozenNeuralSpot, StringComparison.OrdinalIgnoreCase))
            {
                return new LocalRecoveryPreCheckResult
                {
                    DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                    OutcomeClassification = LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                    ResultState = LocalRecoveryState.REJECTED,
                    Allowed = false,
                    FallbackReason = "RECOVERY_GRANT_CORRELATION_MISMATCH",
                    TriggerField = "correlation"
                };
            }
        }

        // Usa os limites congelados do grant para revisoes/setor/dwell quando o caller nao informou mais especificamente
        var normalizedInput = preCheck with
        {
            GrantTick = preCheck.GrantTick >= 0 ? preCheck.GrantTick : grant.GrantedTick,
            PlanRevisionAtGrant = preCheck.PlanRevisionAtGrant > 0 ? preCheck.PlanRevisionAtGrant : grant.CommitSnapshot.PlanRevisionAtGrant,
            RoleRevisionAtGrant = preCheck.RoleRevisionAtGrant > 0 ? preCheck.RoleRevisionAtGrant : grant.CommitSnapshot.RoleRevisionAtGrant,
            RoleAtGrant = !string.IsNullOrWhiteSpace(preCheck.RoleAtGrant) ? preCheck.RoleAtGrant : grant.CommitSnapshot.RoleAtGrant,
            FrozenUtilitySectorCanonical = preCheck.FrozenUtilitySectorCanonical != CanonicalSector.Unknown
                ? preCheck.FrozenUtilitySectorCanonical
                : grant.FrozenUtilitySectorCanonical,
            DwellStarted = preCheck.DwellStarted || grant.DwellStarted,
            KillSwitchActive = preCheck.KillSwitchActive || KillSwitchTripped
        };

        var res = PositioningV3LocalRecoveryPolicy.EvaluatePreCheck(normalizedInput);

        if (res.Allowed)
        {
            lock (_gate)
            {
                grant.LocalRecoveryState = LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE;
                grant.LocalRecoveryActive = true;
                grant.LocalRecoveryAttemptCount = Math.Max(grant.LocalRecoveryAttemptCount, normalizedInput.RecoveryAttemptIndex);
                grant.LocalRecoveryAllowedCount++;
                grant.LocalRecoveryType = normalizedInput.RecoveryType;
                grant.LocalRecoveryNodeName = normalizedInput.RecoveryNavMeshNodeName;
                grant.LocalRecoveryStartTick = normalizedInput.RecoveryStartTick;
                grant.PreRecoveryBlockedDurationMs = normalizedInput.PreRecoveryBlockedDurationMs;
                grant.ExpectedRecoveryNavDistance = res.ExpectedRecoveryNavDistance;
                grant.ProgressBeforeRecovery = Math.Round(progressBefore, 3);
                grant.RemainingDistanceBeforeRecovery = Math.Round(remainingDistanceBefore, 1);
                grant.LocalRecoveryFailureReason = string.Empty;
            }

            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "NEURAL_LOCAL_RECOVERY_STARTED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = grant.ScoreRoundId,
                TransactionId = grant.TransactionId,
                HandoffState = nameof(AuthorityHandoffState.COMMITTED),
                BotSlot = grant.BotSlot,
                PlayerPseudonym = grant.PlayerPseudonym,
                UtilitySector = grant.FrozenUtilitySector,
                UtilitySpot = grant.FrozenUtilitySpot,
                NeuralSpot = grant.FrozenNeuralSpot,
                CanonicalNeuralSector = grant.FrozenNeuralSector,
                RouteId = grant.FrozenRouteId,
                LeaseId = grant.PositioningLeaseId,
                GrantTick = grant.GrantedTick,
                RouteStartTick = grant.RouteStartTick,
                LocalRecoveryStateName = nameof(LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE),
                RecoveryState = nameof(LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE),
                RecoveryType = normalizedInput.RecoveryType,
                RecoveryAttemptIndex = grant.LocalRecoveryAttemptCount,
                RecoveryAllowed = true,
                RecoveryNodeName = normalizedInput.RecoveryNavMeshNodeName,
                ProgressBeforeRecovery = grant.ProgressBeforeRecovery,
                RemainingDistanceBefore = grant.RemainingDistanceBeforeRecovery,
                BlockedDurationMs = normalizedInput.PreRecoveryBlockedDurationMs,
                PreRecoveryBlockedDurationMs = normalizedInput.PreRecoveryBlockedDurationMs,
                ExpectedRecoveryNavDistance = res.ExpectedRecoveryNavDistance
            });

            return res;
        }

        string rejEventType = res.DecisionStatus switch
        {
            LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_EXHAUSTED => "NEURAL_LOCAL_RECOVERY_EXHAUSTED",
            LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN => "NEURAL_RECOVERY_CONTEXT_UNKNOWN",
            _ => "NEURAL_RECOVERY_UNSAFE"
        };

        lock (_gate)
        {
            grant.LocalRecoveryState = res.ResultState;
            grant.LocalRecoveryActive = false;
            grant.LocalRecoveryAttemptCount = Math.Max(grant.LocalRecoveryAttemptCount, normalizedInput.RecoveryAttemptIndex);
            grant.LocalRecoveryRejectedCount++;
            grant.PreRecoveryBlockedDurationMs = normalizedInput.PreRecoveryBlockedDurationMs;
            grant.LocalRecoveryExhausted |= res.DecisionStatus == LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_EXHAUSTED;
            grant.LocalRecoveryUnsafe |= res.DecisionStatus == LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE ||
                                         res.DecisionStatus == LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN;
            grant.LocalRecoveryClassification = res.OutcomeClassification.ToString();
            grant.LocalRecoveryFailureReason = res.FallbackReason;
            if (grant.ProgressBeforeRecovery == 0.0)
            {
                grant.ProgressBeforeRecovery = Math.Round(progressBefore, 3);
                grant.RemainingDistanceBeforeRecovery = Math.Round(remainingDistanceBefore, 1);
            }
        }

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = rejEventType,
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = grant.ScoreRoundId,
            TransactionId = grant.TransactionId,
            HandoffState = nameof(AuthorityHandoffState.COMMITTED),
            BotSlot = grant.BotSlot,
            PlayerPseudonym = grant.PlayerPseudonym,
            UtilitySector = grant.FrozenUtilitySector,
            UtilitySpot = grant.FrozenUtilitySpot,
            NeuralSpot = grant.FrozenNeuralSpot,
            CanonicalNeuralSector = grant.FrozenNeuralSector,
            RouteId = grant.FrozenRouteId,
            LeaseId = grant.PositioningLeaseId,
            LocalRecoveryStateName = res.ResultState.ToString(),
            RecoveryState = res.ResultState.ToString(),
            RecoveryType = normalizedInput.RecoveryType,
            RecoveryAttemptIndex = grant.LocalRecoveryAttemptCount,
            RecoveryAllowed = false,
            RecoveryRejected = true,
            RecoveryExhausted = grant.LocalRecoveryExhausted,
            RecoveryClassification = res.OutcomeClassification.ToString(),
            RecoveryNodeName = normalizedInput.RecoveryNavMeshNodeName,
            FallbackReason = res.FallbackReason,
            FallbackTriggerField = res.TriggerField,
            BlockedDurationMs = normalizedInput.PreRecoveryBlockedDurationMs,
            PreRecoveryBlockedDurationMs = normalizedInput.PreRecoveryBlockedDurationMs
        });

        if (executeFallbackOnReject && backend != null)
        {
            ExecuteImmediateFallback(
                runId,
                runtimeRoundId,
                normalizedInput.RecoveryStartTick,
                res.FallbackReason,
                backend,
                isDestinationReached: false,
                routeSnapshot: null,
                triggerField: res.TriggerField,
                postGrantPlanRevisionChanged: normalizedInput.CurrentPlanRevision > normalizedInput.PlanRevisionAtGrant ||
                                              normalizedInput.CurrentUtilitySectorCanonical != normalizedInput.FrozenUtilitySectorCanonical,
                postGrantRoleRevisionChanged: normalizedInput.CurrentRoleRevision > normalizedInput.RoleRevisionAtGrant);
        }

        return res;
    }

    public bool MarkRecoveryNodeReachedAwaitingMainProgress(
        string runId,
        long runtimeRoundId,
        int tick,
        double actualRecoveryDistance,
        double recoveryActiveDurationMs)
    {
        PositioningV3ActiveGrantState? grant;
        lock (_gate)
        {
            if (!_grantsByRound.TryGetValue(runtimeRoundId, out grant) ||
                grant.TerminalReleased ||
                !grant.LocalRecoveryActive ||
                grant.LocalRecoveryState != LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE)
            {
                return false;
            }

            grant.LocalRecoveryState = LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS;
            grant.RecoveryActiveDurationMs = Math.Round(Math.Max(0.0, recoveryActiveDurationMs), 2);
            grant.ActualRecoveryDistance = Math.Round(Math.Max(0.0, actualRecoveryDistance), 3);
        }

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "NEURAL_LOCAL_RECOVERY_AWAITING_MAIN_PROGRESS",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = grant.ScoreRoundId,
            TransactionId = grant.TransactionId,
            HandoffState = nameof(AuthorityHandoffState.COMMITTED),
            BotSlot = grant.BotSlot,
            NeuralSpot = grant.FrozenNeuralSpot,
            CanonicalNeuralSector = grant.FrozenNeuralSector,
            RouteId = grant.FrozenRouteId,
            LeaseId = grant.PositioningLeaseId,
            LocalRecoveryStateName = nameof(LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS),
            RecoveryState = nameof(LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS),
            RecoveryType = grant.LocalRecoveryType,
            RecoveryAttemptIndex = grant.LocalRecoveryAttemptCount,
            RecoveryAllowed = true,
            RecoveryNodeName = grant.LocalRecoveryNodeName,
            RecoveryDurationMs = grant.RecoveryActiveDurationMs,
            ActualRecoveryDistance = grant.ActualRecoveryDistance,
            ExpectedRecoveryNavDistance = grant.ExpectedRecoveryNavDistance
        });
        return true;
    }

    public ActiveRecoveryProgressEvaluation TryCompleteLocalRecovery(
        string runId,
        long runtimeRoundId,
        int tick,
        string resumedWaypointName,
        RecoveryDetourEvaluation detourEval,
        double activeDurationMs,
        double progressAfter,
        double remainingDistanceAfter,
        int postRecoveryBlockedDurationMs = 0,
        IAuthorityHandoffBackend? backend = null,
        bool executeFallbackOnFailure = true)
    {
        PositioningV3ActiveGrantState? grant;
        lock (_gate)
        {
            if (!_grantsByRound.TryGetValue(runtimeRoundId, out grant) || grant.TerminalReleased)
            {
                return new ActiveRecoveryProgressEvaluation
                {
                    ShouldContinue = false,
                    Completed = false,
                    NextState = LocalRecoveryState.REJECTED,
                    DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN,
                    OutcomeClassification = LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                    FailureReason = "NO_ACTIVE_GRANT_FOR_RECOVERY",
                    TriggerField = "grant_state"
                };
            }
        }

        var eval = PositioningV3LocalRecoveryPolicy.EvaluateActiveRecoveryProgress(
            LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS,
            activeDurationMs,
            detourEval,
            mainRouteProgressProven: true,
            postRecoveryBlockedDurationMs: postRecoveryBlockedDurationMs);

        if (!eval.Completed)
        {
            lock (_gate)
            {
                grant.LocalRecoveryState = eval.NextState;
                grant.LocalRecoveryActive = false;
                grant.RecoveryActiveDurationMs = Math.Round(Math.Max(0.0, activeDurationMs), 2);
                grant.PostRecoveryBlockedDurationMs = postRecoveryBlockedDurationMs;
                grant.RecoveryDetourRatio = eval.DetourRatio;
                grant.ExpectedRecoveryNavDistance = eval.ExpectedRecoveryNavDistance;
                grant.ActualRecoveryDistance = detourEval.ActualRecoveryDistance;
                grant.LocalRecoveryExhausted |= eval.DecisionStatus == LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_EXHAUSTED;
                grant.LocalRecoveryUnsafe |= eval.DecisionStatus == LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE;
                grant.LocalRecoveryClassification = eval.OutcomeClassification.ToString();
                grant.LocalRecoveryFailureReason = eval.FailureReason;
            }

            if (executeFallbackOnFailure && backend != null)
            {
                ExecuteImmediateFallback(
                    runId,
                    runtimeRoundId,
                    tick,
                    eval.FailureReason,
                    backend,
                    isDestinationReached: false,
                    routeSnapshot: null,
                    triggerField: eval.TriggerField);
            }

            return eval;
        }

        lock (_gate)
        {
            grant.LocalRecoveryState = LocalRecoveryState.COMPLETED;
            grant.LocalRecoveryActive = false;
            grant.LocalRecoveryCompleted = true;
            grant.LocalRecoveryCompletionTick = tick;
            grant.RecoveryActiveDurationMs = Math.Round(Math.Max(0.0, activeDurationMs), 2);
            grant.ActualRecoveryDistance = detourEval.ActualRecoveryDistance;
            grant.ExpectedRecoveryNavDistance = detourEval.ExpectedRecoveryNavDistance;
            grant.RecoveryDetourRatio = detourEval.DetourRatio;
            grant.LocalRecoveryResumedWaypoint = resumedWaypointName ?? string.Empty;
            grant.ProgressAfterRecovery = Math.Round(progressAfter, 3);
            grant.RemainingDistanceAfterRecovery = Math.Round(remainingDistanceAfter, 1);
            grant.RouteResumedAfterRecovery = true;
            grant.LocalRecoveryClassification = nameof(LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_SUCCESS);
        }

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "NEURAL_LOCAL_RECOVERY_COMPLETED",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = grant.ScoreRoundId,
            TransactionId = grant.TransactionId,
            HandoffState = nameof(AuthorityHandoffState.COMMITTED),
            BotSlot = grant.BotSlot,
            PlayerPseudonym = grant.PlayerPseudonym,
            UtilitySector = grant.FrozenUtilitySector,
            UtilitySpot = grant.FrozenUtilitySpot,
            NeuralSpot = grant.FrozenNeuralSpot,
            CanonicalNeuralSector = grant.FrozenNeuralSector,
            RouteId = grant.FrozenRouteId,
            LeaseId = grant.PositioningLeaseId,
            GrantTick = grant.GrantedTick,
            RouteStartTick = grant.RouteStartTick,
            LocalRecoveryStateName = nameof(LocalRecoveryState.COMPLETED),
            RecoveryState = nameof(LocalRecoveryState.COMPLETED),
            RecoveryType = grant.LocalRecoveryType,
            RecoveryAttemptIndex = grant.LocalRecoveryAttemptCount,
            RecoveryAllowed = true,
            RecoveryCompleted = true,
            RecoveryClassification = nameof(LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_SUCCESS),
            RecoveryNodeName = grant.LocalRecoveryNodeName,
            ResumedWaypoint = grant.LocalRecoveryResumedWaypoint,
            ProgressBeforeRecovery = grant.ProgressBeforeRecovery,
            ProgressAfterRecovery = grant.ProgressAfterRecovery,
            RemainingDistanceBefore = grant.RemainingDistanceBeforeRecovery,
            RemainingDistanceAfter = grant.RemainingDistanceAfterRecovery,
            RouteResumed = true,
            PreRecoveryBlockedDurationMs = grant.PreRecoveryBlockedDurationMs,
            RecoveryDurationMs = grant.RecoveryActiveDurationMs,
            ExpectedRecoveryNavDistance = grant.ExpectedRecoveryNavDistance,
            ActualRecoveryDistance = grant.ActualRecoveryDistance,
            DetourRatio = grant.RecoveryDetourRatio
        });

        return eval;
    }

    public TerminalRouteCandidateOutcome HandleTerminalRouteEvent(
        string runId,
        long runtimeRoundId,
        int sessionScoreRoundId,
        int sessionSlot,
        bool isNeuralRedirectSession,
        string? sessionDestination,
        string eventType,
        string concreteReason,
        int tick,
        double physicalDistanceToTarget,
        float speedAtTarget,
        bool dwellCompleted,
        IAuthorityHandoffBackend backend,
        RouteExecutionTelemetrySnapshot? routeSnapshot = null,
        string? triggerField = null,
        bool postGrantPlanRevisionChanged = true,
        bool postGrantRoleRevisionChanged = true)
    {
        PositioningV3ActiveGrantState? grant;
        string mismatchReason = string.Empty;
        lock (_gate)
        {
            if (!_grantsByRound.TryGetValue(runtimeRoundId, out grant))
            {
                mismatchReason = "NO_GRANT_FOR_RUNTIME_ROUND";
            }
            else if (grant.TerminalReleased || grant.TransactionState != AuthorityHandoffState.COMMITTED)
            {
                mismatchReason = grant.TerminalReleased ? "GRANT_ALREADY_RELEASED" : $"GRANT_STATE_NOT_COMMITTED:{grant.TransactionState}";
            }
            else if (!isNeuralRedirectSession)
            {
                mismatchReason = "NON_NEURAL_SESSION_IGNORED";
            }
            else if (sessionSlot != grant.BotSlot)
            {
                mismatchReason = $"SLOT_MISMATCH:session={sessionSlot}_grant={grant.BotSlot}";
            }
            else if (sessionScoreRoundId != grant.ScoreRoundId)
            {
                mismatchReason = $"ROUND_MISMATCH:session={sessionScoreRoundId}_grant={grant.ScoreRoundId}";
            }
            else if (!string.Equals(sessionDestination, grant.FrozenNeuralSpot, StringComparison.OrdinalIgnoreCase))
            {
                mismatchReason = $"DESTINATION_MISMATCH:session={sessionDestination}_grant={grant.FrozenNeuralSpot}";
            }

            if (!string.IsNullOrEmpty(mismatchReason))
            {
                if (grant != null) grant.IgnoredUncorrelatedTerminalEvents++;
            }
        }

        if (!string.IsNullOrEmpty(mismatchReason))
        {
            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "UNCORRELATED_TERMINAL_EVENT_IGNORED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = sessionScoreRoundId,
                BotSlot = sessionSlot,
                NeuralSpot = sessionDestination ?? string.Empty,
                FallbackReason = $"{eventType}:{mismatchReason}",
                ReleaseTick = tick
            });
            return TerminalRouteCandidateOutcome.IgnoredUncorrelated;
        }

        bool isCompletedCandidate = string.Equals(eventType, "COMPLETED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, "ROUTE_PATH_COMPLETED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, "DESTINATION_REACHED", StringComparison.OrdinalIgnoreCase);

        if (isCompletedCandidate)
        {
            lock (_gate)
            {
                if (!grant!.PathCompletedObserved)
                {
                    grant.PathCompletedObserved = true;
                    grant.PathCompletedTick = tick;
                }
            }

            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "ROUTE_PATH_COMPLETED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = grant!.ScoreRoundId,
                TransactionId = grant.TransactionId,
                HandoffState = nameof(AuthorityHandoffState.COMMITTED),
                BotSlot = grant.BotSlot,
                PlayerPseudonym = grant.PlayerPseudonym,
                NeuralSpot = grant.FrozenNeuralSpot,
                CanonicalNeuralSector = grant.FrozenNeuralSector,
                GrantTick = grant.GrantedTick,
                RouteStartTick = grant.RouteStartTick,
                ReleaseTick = tick,
                PhysicalDistanceToTarget = physicalDistanceToTarget,
                SpeedAtTarget = speedAtTarget,
                DwellStarted = grant.DwellStarted,
                DwellCompleted = dwellCompleted && grant.DwellStarted
            });

            bool withinPhysicalTolerance = physicalDistanceToTarget >= 0.0 && physicalDistanceToTarget <= DestinationRadiusUnits;
            bool speedCompatible = speedAtTarget <= PreRegisteredMaxDwellSpeedUnitsPerSec;
            double dwellElapsedSec = routeSnapshot?.DwellDurationSeconds ?? grant.DwellDurationSeconds;

            if (!grant.DwellStarted && withinPhysicalTolerance && speedCompatible)
            {
                RecordNeuralDwellStarted(runId, runtimeRoundId, tick, routeSnapshot);
            }

            bool readyToEmitReached = grant.DwellStarted
                && dwellCompleted
                && dwellElapsedSec >= DestinationDwellSeconds
                && withinPhysicalTolerance
                && speedCompatible;

            if (!readyToEmitReached)
            {
                // Mantem o grant COMMITTED ativo ate o dwell de 2,5s concluir dentro da tolerancia
                return TerminalRouteCandidateOutcome.PathCompletedWaitingDwell;
            }

            var reachedSnap = (routeSnapshot ?? new RouteExecutionTelemetrySnapshot()) with
            {
                PhysicalDistanceToTarget = physicalDistanceToTarget,
                SpeedAtTarget = speedAtTarget,
                PhysicalToleranceReached = true,
                DwellStarted = true,
                DwellCompleted = true,
                DwellDurationSeconds = Math.Max(dwellElapsedSec, DestinationDwellSeconds),
                DestinationEventObserved = true,
                ProgressRatio = 1.0
            };

            ExecuteImmediateFallback(
                runId,
                runtimeRoundId,
                tick,
                string.IsNullOrWhiteSpace(concreteReason) ? "ROUTE_COMPLETED" : concreteReason,
                backend,
                isDestinationReached: true,
                routeSnapshot: reachedSnap,
                triggerField: "dwell_completed",
                postGrantPlanRevisionChanged: postGrantPlanRevisionChanged,
                postGrantRoleRevisionChanged: postGrantRoleRevisionChanged);
            return TerminalRouteCandidateOutcome.DestinationReachedAndReleased;
        }

        ExecuteImmediateFallback(
            runId,
            runtimeRoundId,
            tick,
            concreteReason,
            backend,
            isDestinationReached: false,
            routeSnapshot: routeSnapshot,
            triggerField: triggerField,
            postGrantPlanRevisionChanged: postGrantPlanRevisionChanged,
            postGrantRoleRevisionChanged: postGrantRoleRevisionChanged);
        return TerminalRouteCandidateOutcome.FallbackExecuted;
    }

    public void RecordRoundEndObserved(string runId, long runtimeRoundId, int scoreRoundId, int tick)
    {
        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "ROUND_END_OBSERVED",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = scoreRoundId,
            ReleaseTick = tick,
            RoundEnded = true
        });
    }

    public bool ExecuteImmediateFallback(
        string runId,
        long runtimeRoundId,
        int tick,
        string reason,
        IAuthorityHandoffBackend backend,
        bool isDestinationReached = false,
        RouteExecutionTelemetrySnapshot? routeSnapshot = null,
        string? triggerField = null,
        bool postGrantPlanRevisionChanged = true,
        bool postGrantRoleRevisionChanged = true)
    {
        string concreteReason = isDestinationReached
            ? (string.IsNullOrWhiteSpace(reason) ? "ROUTE_COMPLETED" : reason)
            : (string.IsNullOrWhiteSpace(reason) ? "UNKNOWN" : reason);

        var rootCategory = PositioningV3CtSingleGateEvaluator.ClassifyFallbackReason(
            concreteReason, triggerField, routeSnapshot, isDestinationReached,
            postGrantPlanRevisionChanged, postGrantRoleRevisionChanged);

        PositioningV3ActiveGrantState? grant;
        lock (_gate)
        {
            if (!_grantsByRound.TryGetValue(runtimeRoundId, out grant) || grant.TerminalReleased)
                return false;
            grant.TerminalReleased = true;
            grant.TerminalOwner = isDestinationReached ? "DESTINATION_REACHED" : "COORDINATOR_OR_TERMINAL";
            grant.TerminalEventEmittedCount++;
            if (!isDestinationReached)
            {
                grant.FallbackExecutedCount++;
            }
            grant.LeaseReleaseInvocationCount++;
            grant.UtilityRestorationInvocationCount++;

            // Dono unico da liberacao da reserva no caminho terminal (destino ou fallback).
            SpotReservations.Release(
                runtimeRoundId, grant.FrozenNeuralSpot, grant.BotSlot, tick,
                isDestinationReached ? "DESTINATION_REACHED" : "FALLBACK:" + concreteReason,
                out _, out _);

            if (isDestinationReached)
            {
                grant.DestinationReached = true;
                grant.DwellCompleted = true;
                grant.DwellStarted = true;
                grant.FinalWaypointReached |= routeSnapshot?.FinalWaypointReached ?? false;
                grant.PhysicalToleranceReached |= routeSnapshot?.PhysicalToleranceReached ?? false;
                grant.DwellDurationSeconds = routeSnapshot?.DwellDurationSeconds ?? DestinationDwellSeconds;
                grant.TerminalOutcomeType = "NEURAL_DESTINATION_REACHED";
            }
            else
            {
                grant.TerminalOutcomeType = "AUTHORITY_FALLBACK";
                if (grant.LocalRecoveryActive ||
                    grant.LocalRecoveryAttemptCount > 0 ||
                    grant.LocalRecoveryState != LocalRecoveryState.NOT_STARTED)
                {
                    grant.LocalRecoveryActive = false;
                    if (grant.LocalRecoveryCompletionTick < 0 &&
                        grant.LocalRecoveryStartTick >= 0 &&
                        tick >= grant.LocalRecoveryStartTick &&
                        grant.RecoveryActiveDurationMs <= 0.0)
                    {
                        grant.RecoveryActiveDurationMs = Math.Round((tick - grant.LocalRecoveryStartTick) * (1000.0 / 64.0), 2);
                    }
                    if (grant.LocalRecoveryState != LocalRecoveryState.COMPLETED &&
                        string.Equals(grant.LocalRecoveryClassification, nameof(LocalRecoveryOutcomeClassification.UNKNOWN), StringComparison.OrdinalIgnoreCase))
                    {
                        if (concreteReason.Contains("EXHAUSTED", StringComparison.OrdinalIgnoreCase))
                        {
                            grant.LocalRecoveryState = LocalRecoveryState.EXHAUSTED;
                            grant.LocalRecoveryExhausted = true;
                            grant.LocalRecoveryClassification = nameof(LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_EXHAUSTED);
                        }
                        else if (concreteReason.Contains("DETOUR", StringComparison.OrdinalIgnoreCase) ||
                                 concreteReason.Contains("DURATION", StringComparison.OrdinalIgnoreCase) ||
                                 concreteReason.Contains("UNSAFE", StringComparison.OrdinalIgnoreCase))
                        {
                            grant.LocalRecoveryState = LocalRecoveryState.UNSAFE;
                            grant.LocalRecoveryUnsafe = true;
                            grant.LocalRecoveryClassification = nameof(LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_UNSAFE);
                        }
                        else
                        {
                            grant.LocalRecoveryState = LocalRecoveryState.REJECTED;
                            grant.LocalRecoveryClassification = nameof(LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED);
                        }
                        grant.LocalRecoveryFailureReason = concreteReason;
                    }
                    if (routeSnapshot != null)
                    {
                        grant.PreRecoveryBlockedDurationMs = Math.Max(grant.PreRecoveryBlockedDurationMs, routeSnapshot.PreRecoveryBlockedDurationMs);
                        grant.PostRecoveryBlockedDurationMs = Math.Max(grant.PostRecoveryBlockedDurationMs, routeSnapshot.PostRecoveryBlockedDurationMs);
                    }
                }
            }
            grant.RootCauseCategory = rootCategory;
            _terminalReleasedRounds.Add(runtimeRoundId);
        }

        backend.ReleasePositioningAndNeuralMovementLease(runId, runtimeRoundId, grant.ScoreRoundId, grant.BotSlot, tick, concreteReason);
        string restorationOutcome = RestoreUtilityFromSnapshot(runId, runtimeRoundId, grant.TransactionId, grant.FallbackSnapshot, tick, backend);

        double elapsedAuthMs = Math.Round(Math.Max(0.0, (tick - grant.GrantedTick) * (1000.0 / 64.0)), 2);
        var snap = routeSnapshot ?? new RouteExecutionTelemetrySnapshot
        {
            RouteStartTick = grant.RouteStartTick,
            TargetX = grant.CommitSnapshot.TargetX,
            TargetY = grant.CommitSnapshot.TargetY,
            TargetZ = grant.CommitSnapshot.TargetZ,
            InitialNavDistance = grant.CommitSnapshot.InitialNavDistance,
            TotalWaypoints = grant.CommitSnapshot.TotalWaypoints,
            ProgressRatio = isDestinationReached ? 1.0 : 0.0,
            DestinationEventObserved = isDestinationReached,
            FinalWaypointReached = grant.FinalWaypointReached,
            PhysicalToleranceReached = grant.PhysicalToleranceReached,
            DwellStarted = grant.DwellStarted,
            DwellCompleted = grant.DwellCompleted,
            DwellDurationSeconds = grant.DwellDurationSeconds,
        };

        if (isDestinationReached)
        {
            Emit(new PositioningV3AuthorityTelemetryEvent
            {
                EventType = "DESTINATION_DWELL_COMPLETED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = grant.ScoreRoundId,
                TransactionId = grant.TransactionId,
                HandoffState = nameof(AuthorityHandoffState.COMMITTED),
                BotSlot = grant.BotSlot,
                PlayerPseudonym = grant.PlayerPseudonym,
                NeuralSpot = grant.FrozenNeuralSpot,
                CanonicalNeuralSector = grant.FrozenNeuralSector,
                RouteId = grant.FrozenRouteId,
                LeaseId = grant.PositioningLeaseId,
                GrantTick = grant.GrantedTick,
                ReleaseTick = tick,
                PhysicalDistanceToTarget = snap.PhysicalDistanceToTarget,
                SpeedAtTarget = snap.SpeedAtTarget,
                DwellStarted = true,
                DwellCompleted = true,
                DwellDurationSeconds = snap.DwellDurationSeconds > 0 ? snap.DwellDurationSeconds : grant.DwellDurationSeconds
            });
        }

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = isDestinationReached ? "NEURAL_DESTINATION_REACHED" : "AUTHORITY_FALLBACK",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = grant.ScoreRoundId,
            TransactionId = grant.TransactionId,
            HandoffState = nameof(AuthorityHandoffState.COMMITTED),
            BotSlot = grant.BotSlot,
            PlayerPseudonym = grant.PlayerPseudonym,
            UtilitySector = grant.FrozenUtilitySector,
            UtilitySpot = grant.FrozenUtilitySpot,
            UtilitySectorRaw = grant.FrozenUtilitySectorRaw,
            UtilitySectorCanonical = CanonicalSectorNormalizer.ToCanonicalString(grant.FrozenUtilitySectorCanonical),
            FrozenUtilitySectorRaw = grant.FrozenUtilitySectorRaw,
            FrozenUtilitySectorCanonical = CanonicalSectorNormalizer.ToCanonicalString(grant.FrozenUtilitySectorCanonical),
            NeuralSectorCanonical = CanonicalSectorNormalizer.ToCanonicalString(grant.NeuralSectorCanonical),
            NeuralSpot = grant.FrozenNeuralSpot,
            CanonicalNeuralSector = grant.FrozenNeuralSector,
            RouteId = grant.FrozenRouteId,
            LeaseId = grant.PositioningLeaseId,
            GrantTick = grant.GrantedTick,
            RouteStartTick = snap.RouteStartTick >= 0 ? snap.RouteStartTick : grant.RouteStartTick,
            ReleaseTick = tick,
            ElapsedAuthorityMs = elapsedAuthMs,
            FallbackReason = concreteReason,
            FallbackTriggerField = triggerField ?? snap.FallbackTriggerField,
            RootCauseCategory = rootCategory.ToString(),
            RestorationOutcome = restorationOutcome,
            Readiness = isDestinationReached ? "READY_ON_SPOT" : "FALLBACK_TO_UTILITY",
            PosX = snap.PosX,
            PosY = snap.PosY,
            PosZ = snap.PosZ,
            TargetX = snap.TargetX != 0f || snap.TargetY != 0f ? snap.TargetX : grant.CommitSnapshot.TargetX,
            TargetY = snap.TargetY != 0f || snap.TargetX != 0f ? snap.TargetY : grant.CommitSnapshot.TargetY,
            TargetZ = snap.TargetZ != 0f || snap.TargetX != 0f ? snap.TargetZ : grant.CommitSnapshot.TargetZ,
            InitialNavDistance = snap.InitialNavDistance >= 0 ? snap.InitialNavDistance : grant.CommitSnapshot.InitialNavDistance,
            RemainingNavDistance = snap.RemainingNavDistance,
            PhysicalDistanceToTarget = snap.PhysicalDistanceToTarget,
            SpeedAtTarget = snap.SpeedAtTarget,
            ProgressRatio = snap.ProgressRatio,
            WaypointsCompleted = snap.WaypointsCompleted,
            TotalWaypoints = snap.TotalWaypoints > 0 ? snap.TotalWaypoints : grant.FrozenWaypointCount,
            WaypointCount = grant.FrozenWaypointCount > 0 ? grant.FrozenWaypointCount : snap.TotalWaypoints,
            NeuralSpotId = grant.FrozenNeuralSpot,
            CandidateRouteId = grant.FrozenPreparedRoute?.RouteId ?? grant.FrozenRouteId,
            CandidateRouteVersion = grant.RouteVersion,
            RouteVersion = grant.RouteVersion,
            CandidateRouteSha256 = grant.CandidateRouteSha256,
            WaypointSequenceSha256 = grant.WaypointSequenceSha256,
            CandidateRouteApplied = grant.FrozenPreparedRoute?.CandidateRouteApplied ?? false,
            RouteSource = grant.FrozenPreparedRoute?.RouteSource ?? string.Empty,
            RouteBuilder = grant.FrozenPreparedRoute?.RouteBuilder ?? string.Empty,
            RouteCertificationSummary = grant.FrozenPreparedRoute?.RouteCertificationSummary ?? string.Empty,
            SessionRouteId = grant.BoundRoute?.RouteId ?? grant.FrozenRouteId,
            SessionWaypointCount = grant.BoundRoute?.WaypointCount ?? grant.FrozenWaypointCount,
            RouteParity = grant.RouteParity,
            PortalState = snap.PortalState,
            QueueState = snap.QueueState,
            RecoveryState = snap.RecoveryState,
            Contact = snap.Contact,
            Damage = snap.Damage,
            HostileUtility = snap.HostileUtility,
            InCombat = snap.InCombat,
            PlanChanged = snap.PlanChanged,
            RoleChanged = snap.RoleChanged,
            SpotOccupied = snap.SpotOccupied,
            RouteValid = snap.RouteValid,
            RouteTimeout = snap.RouteTimeout,
            OccupancyDecision = snap.OccupancyDecision,
            OccupancyReason = snap.OccupancyReason,
            OccupancyOwnerSlot = snap.OccupancyOwnerSlot,
            OccupancyOccupantSlot = snap.OccupancyOccupantSlot,
            OccupancyOccupantX = snap.OccupancyOccupantX,
            OccupancyOccupantY = snap.OccupancyOccupantY,
            OccupancyOccupantZ = snap.OccupancyOccupantZ,
            OccupancyPositionSource = snap.OccupancyPositionSource,
            OccupancyDistanceUnits = snap.OccupancyDistanceUnits,
            OccupancyFirstSeenTick = snap.OccupancyFirstSeenTick,
            OccupancyCurrentTick = snap.OccupancyCurrentTick,
            OccupancyPersistenceTicks = snap.OccupancyPersistenceTicks,
            OccupancyOccupantTargetSpot = snap.OccupancyOccupantTargetSpot,
            OccupancyOccupantReservationSpot = snap.OccupancyOccupantReservationSpot,
            OccupancyOccupantController = snap.OccupancyOccupantController,
            OccupancySnapshotLiveSlots = snap.OccupancySnapshotLiveSlots,
            OccupancySnapshotPositionedSlots = snap.OccupancySnapshotPositionedSlots,
            OccupancySnapshotUnknownSlots = snap.OccupancySnapshotUnknownSlots,
            OccupancyEvidenceComplete = snap.OccupancyEvidenceComplete,
            RoundEnded = snap.RoundEnded,
            DestinationEventObserved = isDestinationReached || snap.DestinationEventObserved,
            FinalWaypointReached = isDestinationReached ? (snap.FinalWaypointReached || grant.FinalWaypointReached || !snap.PhysicalToleranceReached) : snap.FinalWaypointReached,
            PhysicalToleranceReached = snap.PhysicalToleranceReached || grant.PhysicalToleranceReached,
            DwellStarted = isDestinationReached || snap.DwellStarted || grant.DwellStarted,
            DwellCompleted = isDestinationReached || snap.DwellCompleted || grant.DwellCompleted,
            DwellDurationSeconds = snap.DwellDurationSeconds > 0 ? snap.DwellDurationSeconds : grant.DwellDurationSeconds,
            ArrivalStatus = snap.ArrivalStatus,
            DetourRatio = snap.DetourRatio,
            FreezeEndTick = grant.CommitSnapshot.FreezeEndTick,
            ExpectedRouteDurationMs = grant.CommitSnapshot.ExpectedRouteDurationMs,
            RoundTimeRemainingMs = grant.CommitSnapshot.RoundTimeRemainingMs,
            AvailableRouteTimeMs = grant.CommitSnapshot.AvailableRouteTimeMs,
            LocalRecoveryStateName = grant.LocalRecoveryState.ToString(),
            RecoveryType = grant.LocalRecoveryType,
            RecoveryAttemptIndex = grant.LocalRecoveryAttemptCount,
            RecoveryAllowed = grant.LocalRecoveryAllowedCount > 0,
            RecoveryRejected = grant.LocalRecoveryRejectedCount > 0,
            RecoveryCompleted = grant.LocalRecoveryCompleted,
            RecoveryExhausted = grant.LocalRecoveryExhausted,
            RecoveryClassification = grant.LocalRecoveryClassification,
            RecoveryNodeName = grant.LocalRecoveryNodeName,
            ResumedWaypoint = grant.LocalRecoveryResumedWaypoint,
            ProgressBeforeRecovery = grant.ProgressBeforeRecovery,
            ProgressAfterRecovery = grant.ProgressAfterRecovery,
            RemainingDistanceBefore = grant.RemainingDistanceBeforeRecovery,
            RemainingDistanceAfter = grant.RemainingDistanceAfterRecovery,
            RouteResumed = grant.RouteResumedAfterRecovery,
            PreRecoveryBlockedDurationMs = grant.PreRecoveryBlockedDurationMs,
            RecoveryDurationMs = grant.RecoveryActiveDurationMs,
            PostRecoveryBlockedDurationMs = grant.PostRecoveryBlockedDurationMs,
            ExpectedRecoveryNavDistance = grant.ExpectedRecoveryNavDistance,
            ActualRecoveryDistance = grant.ActualRecoveryDistance
        });

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "AUTHORITY_RELEASED",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = grant.ScoreRoundId,
            TransactionId = grant.TransactionId,
            BotSlot = grant.BotSlot,
            PlayerPseudonym = grant.PlayerPseudonym,
            LeaseId = grant.PositioningLeaseId,
            GrantTick = grant.GrantedTick,
            ReleaseTick = tick,
            ElapsedAuthorityMs = elapsedAuthMs,
            FallbackReason = concreteReason,
            RootCauseCategory = rootCategory.ToString(),
            RestorationOutcome = restorationOutcome,
            OccupancyDecision = snap.OccupancyDecision,
            OccupancyReason = snap.OccupancyReason,
            OccupancyOwnerSlot = snap.OccupancyOwnerSlot,
            OccupancyOccupantSlot = snap.OccupancyOccupantSlot,
            OccupancyOccupantX = snap.OccupancyOccupantX,
            OccupancyOccupantY = snap.OccupancyOccupantY,
            OccupancyOccupantZ = snap.OccupancyOccupantZ,
            OccupancyPositionSource = snap.OccupancyPositionSource,
            OccupancyDistanceUnits = snap.OccupancyDistanceUnits,
            OccupancyFirstSeenTick = snap.OccupancyFirstSeenTick,
            OccupancyCurrentTick = snap.OccupancyCurrentTick,
            OccupancyPersistenceTicks = snap.OccupancyPersistenceTicks,
            OccupancyOccupantTargetSpot = snap.OccupancyOccupantTargetSpot,
            OccupancyOccupantReservationSpot = snap.OccupancyOccupantReservationSpot,
            OccupancyOccupantController = snap.OccupancyOccupantController,
            OccupancySnapshotLiveSlots = snap.OccupancySnapshotLiveSlots,
            OccupancySnapshotPositionedSlots = snap.OccupancySnapshotPositionedSlots,
            OccupancySnapshotUnknownSlots = snap.OccupancySnapshotUnknownSlots,
            OccupancyEvidenceComplete = snap.OccupancyEvidenceComplete
        });

        return restorationOutcome != "UTILITY_FALLBACK_FAILED";
    }

    public void CloseAllLeasesOnRoundEnd(string runId, long runtimeRoundId, int tick, IAuthorityHandoffBackend backend)
    {
        SpotReservations.ReleaseAllForRound(runtimeRoundId, tick, "ROUND_END");
        ExecuteImmediateFallback(runId, runtimeRoundId, tick, "ROUND_END", backend, isDestinationReached: false,
            routeSnapshot: new RouteExecutionTelemetrySnapshot { RoundEnded = true, RouteValid = true },
            triggerField: "round_ended");
    }

    private string? ValidatePreConditions(
        long runtimeRoundId, int botSlot, string team, PositioningV3ShadowPrediction v3Pred,
        PlanPreservingRerankReport rerank, SafeRedirectEvaluation safeRedirect,
        bool roleCompatible, bool spotOccupied, bool spotReserved, bool routeCertified, bool spotReachable,
        bool hasContact, bool tookDamage, bool hostileUtility, bool inCombat,
        bool planStable, bool roleStable, bool teamDistributionApproved,
        int streak, double remainingMs, IAuthorityHandoffBackend backend, int scoreRoundId,
        CommitTriggerSnapshot commitSnapshot)
    {
        if (KillSwitchTripped) return "KILL_SWITCH_TRIPPED";
        if (!string.Equals(team, "CT", StringComparison.OrdinalIgnoreCase)) return "TR_FORBIDDEN_IN_CT_SINGLE";

        lock (_gate)
        {
            if (_grantsByRound.ContainsKey(runtimeRoundId)) return "ROUND_ALREADY_GRANTED";
            if (_terminalReleasedRounds.Contains(runtimeRoundId)) return "ROUND_TERMINAL_RELEASED";
        }

        if (remainingMs < MinHandoffSafetyBufferMs) return "GRANT_WINDOW_INSUFFICIENT_FOR_HANDOFF";
        if (commitSnapshot.ExpectedRouteDurationMs > 0.0 && commitSnapshot.AvailableRouteTimeMs > 0.0)
        {
            double dwellMs = DestinationDwellSeconds * 1000.0;
            if (!PositioningV3CtSingleGateEvaluator.IsRouteBudgetSufficient(
                    commitSnapshot.ExpectedRouteDurationMs,
                    dwellMs,
                    MinHandoffSafetyBufferMs,
                    commitSnapshot.AvailableRouteTimeMs))
            {
                return "POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT";
            }
        }
        if (!v3Pred.InferenceSuccess || !v3Pred.HasValidCandidate) return PositioningTransformerV3Service.NoValidCandidateCode;
        if (v3Pred.DecodedStateId < 0 || v3Pred.DecodedStateId > 3) return "UNSUPPORTED_CAUSAL_STATE";
        if (!rerank.SectorResolution.ContextValid) return rerank.SectorResolution.RejectionReason;

        var cand = rerank.SectorMaskedTop5;
        if (!cand.HasCandidate) return string.IsNullOrEmpty(cand.RejectionReason) ? "NO_CANDIDATE_IN_SECTOR_TOP5" : cand.RejectionReason;
        if (!string.Equals(cand.SelectedSector, rerank.SectorResolution.AllowedSector, StringComparison.OrdinalIgnoreCase))
            return "SECTOR_NOT_PRESERVED";
        if (cand.SelectedSpotIndex < 0 || !PositioningTransformerV3Service.AuthoritativeCanaryMask[cand.SelectedSpotIndex])
            return "OUTSIDE_AUTHORITATIVE_CANARY_MASK";
        if (!roleCompatible) return "NEURAL_ROLE_INCOMPATIBLE";
        if (spotOccupied) return "NEURAL_SPOT_OCCUPIED";
        if (spotReserved) return "NEURAL_SPOT_RESERVED";
        if (!routeCertified) return "NEURAL_ROUTE_NOT_CERTIFIED";
        if (!spotReachable) return "NEURAL_SPOT_UNREACHABLE";
        if (!safeRedirect.CountsForRedirectGate) return $"SAFE_REDIRECT_BLOCKED:{safeRedirect.Status}";
        if (hasContact || tookDamage || hostileUtility || inCombat) return "COMBAT_OR_THREAT_ACTIVE";
        if (!planStable) return "PLAN_UNSTABLE";
        if (!roleStable) return "ROLE_UNSTABLE";
        if (!teamDistributionApproved) return "TEAM_DISTRIBUTION_REJECTED";

        float secConf = v3Pred.RawNextSectorId >= 0 && v3Pred.RawNextSectorId < v3Pred.RawNextSectorProbabilities.Length
            ? v3Pred.RawNextSectorProbabilities[v3Pred.RawNextSectorId] : 0f;
        if (v3Pred.DecodedStateConfidence < MinStateConfidence) return "STATE_CONF_BELOW_THRESHOLD";
        if (secConf < MinSectorConfidence) return "SECTOR_CONF_BELOW_THRESHOLD";
        if (v3Pred.DecodedSpotMaskedProbability < MinSpotConfidence) return "SPOT_CONF_BELOW_THRESHOLD";
        if (v3Pred.JointScoreMargin < MinJointMargin) return "JOINT_MARGIN_BELOW_THRESHOLD";
        if (streak < RequiredStabilityCycles) return $"STABILITY_BELOW_{RequiredStabilityCycles}_CYCLES";

        if (!backend.CanAcquireNeuralMovementLease(scoreRoundId, botSlot, out string? leaseReason))
            return string.IsNullOrEmpty(leaseReason) ? "CANNOT_ACQUIRE_NEURAL_MOVEMENT_LEASE" : leaseReason;

        return null;
    }

    private AuthorityHandoffTransaction RollbackTx(
        AuthorityHandoffTransaction tx,
        string runId,
        int tick,
        string reason,
        bool posLeaseAcquired,
        bool movLeaseAcquired,
        IAuthorityHandoffBackend backend)
    {
        tx.State = AuthorityHandoffState.ROLLED_BACK;
        tx.FailureReason = reason;
        lock (_gate) { RolledBackHandoffCount++; }

        SpotReservations.Release(
            tx.RuntimeRoundInstanceId, tx.FrozenSpotId, tx.BotSlot, tick,
            "ROLLBACK:" + reason, out _, out _);

        if (posLeaseAcquired || movLeaseAcquired)
        {
            backend.ReleasePositioningAndNeuralMovementLease(runId, tx.RuntimeRoundInstanceId, tx.ScoreRoundId, tx.BotSlot, tick, reason);
        }

        string restOutcome = RestoreUtilityFromSnapshot(runId, tx.RuntimeRoundInstanceId, tx.TransactionId, tx.FallbackSnapshot, tick, backend);
        tx.RestorationOutcome = restOutcome;

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = "AUTHORITY_HANDOFF_ROLLED_BACK",
            RunId = runId,
            RuntimeRoundInstanceId = tx.RuntimeRoundInstanceId,
            ScoreRoundId = tx.ScoreRoundId,
            TransactionId = tx.TransactionId,
            HandoffState = nameof(AuthorityHandoffState.ROLLED_BACK),
            BotSlot = tx.BotSlot,
            PlayerPseudonym = tx.PlayerPseudonym,
            UtilitySector = tx.FallbackSnapshot.UtilitySector,
            UtilitySpot = tx.FallbackSnapshot.UtilitySpot,
            NeuralSpot = tx.FrozenSpotId,
            CanonicalNeuralSector = tx.FrozenSector,
            ReleaseTick = tick,
            FallbackReason = reason,
            RestorationOutcome = restOutcome,
            TicksWithoutMovementOwner = tx.TicksWithoutMovementOwner,
            MillisecondsWithoutMovementOwner = tx.MillisecondsWithoutMovementOwner,
            OverlappingMovementOwners = tx.OverlappingMovementOwners
        });

        return tx;
    }

    private string RestoreUtilityFromSnapshot(
        string runId,
        long runtimeRoundId,
        string txId,
        UtilityFallbackSnapshot snap,
        int tick,
        IAuthorityHandoffBackend backend)
    {
        string evOutcome;
        if (snap.RouteCanResumeSafely && backend.ResumeUtilityRoute(snap, tick, out _))
        {
            evOutcome = "UTILITY_ROUTE_RESUMED";
            lock (_gate) { FallbackSuccessCount++; }
        }
        else if (backend.ReplanUtilityFromCurrentPosition(snap, tick, out _))
        {
            evOutcome = "UTILITY_ROUTE_REPLANNED";
            lock (_gate) { FallbackSuccessCount++; }
        }
        else
        {
            evOutcome = "UTILITY_FALLBACK_FAILED";
            lock (_gate)
            {
                FallbackFailureCount++;
                KillSwitchTripped = true; // UTILITY_FALLBACK_FAILED é gate vermelho e aciona kill switch V3
            }
        }

        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = evOutcome,
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = snap.ScoreRoundId,
            TransactionId = txId,
            BotSlot = snap.BotSlotSafe(),
            UtilitySector = snap.UtilitySector,
            UtilitySpot = snap.UtilitySpot,
            ReleaseTick = tick,
            RestorationOutcome = evOutcome
        });

        return evOutcome;
    }

    private void Emit(PositioningV3AuthorityTelemetryEvent ev)
    {
        lock (_gate)
        {
            _inMemoryEvents.Add(ev);
            _logger?.Enqueue(ev);
        }
    }

    /// <summary>
    /// Emite um evento de auditoria da decisao de propriedade de ocupacao (Marco 2B.10.17.8).
    /// Nao altera estado, nao cria lease, nao conta grant e nao dispara fallback.
    /// </summary>
    public void EmitOccupancyAudit(
        string eventType,
        string runId,
        long runtimeRoundId,
        int scoreRoundId,
        string txId,
        int botSlot,
        string pseudo,
        string neuralSpot,
        SpotOccupancyDecisionResult decision,
        int tick)
    {
        if (string.IsNullOrWhiteSpace(eventType)) return;
        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = eventType,
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = scoreRoundId,
            TransactionId = txId ?? string.Empty,
            HandoffState = "OCCUPANCY_AUDIT",
            BotSlot = botSlot,
            PlayerPseudonym = pseudo ?? string.Empty,
            NeuralSpot = neuralSpot ?? string.Empty,
            NeuralSpotId = neuralSpot ?? string.Empty,
            OccupancyDecision = decision?.Decision.ToString() ?? string.Empty,
            OccupancyOwnerSlot = decision?.OwnerSlot ?? -1,
            OccupancyOccupantSlot = decision?.OccupantSlot ?? -1,
            OccupancyPersistenceTicks = decision?.PersistenceTicks ?? 0,
            OccupancyDistanceUnits = decision?.OccupantDistanceUnits ?? -1.0,
            OccupancyReason = decision?.Reason ?? string.Empty,
            GrantTick = tick
        });
    }

    /// <summary>
    /// Marco 2B.10.17.9 §FASE C: auditoria de ocupacao com evidencia completa do ocupante.
    /// Canal exclusivo de eventos NAO-terminais (auto-ocupacao, identidade/posicao desconhecida).
    /// </summary>
    public void EmitRuntimeOccupancyAudit(
        string eventType,
        string runId,
        long runtimeRoundId,
        int scoreRoundId,
        string txId,
        int botSlot,
        string pseudo,
        string neuralSpot,
        RuntimeOccupancyDecision decision,
        int tick)
    {
        if (string.IsNullOrWhiteSpace(eventType) || decision == null) return;
        Emit(new PositioningV3AuthorityTelemetryEvent
        {
            EventType = eventType,
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ScoreRoundId = scoreRoundId,
            TransactionId = txId ?? string.Empty,
            HandoffState = "OCCUPANCY_AUDIT",
            BotSlot = botSlot,
            PlayerPseudonym = pseudo ?? string.Empty,
            NeuralSpot = neuralSpot ?? string.Empty,
            NeuralSpotId = neuralSpot ?? string.Empty,
            OccupancyDecision = decision.Classification.ToString(),
            OccupancyReason = decision.Reason,
            OccupancyOwnerSlot = decision.OwnerSlot,
            OccupancyOccupantSlot = decision.OccupantSlot,
            OccupancyPersistenceTicks = decision.PersistenceTicks,
            OccupancyDistanceUnits = decision.DistanceUnits,
            OccupancyOccupantX = decision.OccupantX,
            OccupancyOccupantY = decision.OccupantY,
            OccupancyOccupantZ = decision.OccupantZ,
            OccupancyPositionSource = decision.PositionSourceLabel,
            OccupancyFirstSeenTick = decision.FirstSeenTick,
            OccupancyCurrentTick = decision.CurrentTick,
            OccupancyOccupantTargetSpot = decision.OccupantTargetSpot,
            OccupancyOccupantReservationSpot = decision.OccupantReservationSpot,
            OccupancyOccupantController = decision.OccupantControllerId,
            OccupancySnapshotLiveSlots = decision.LiveSlotCount,
            OccupancySnapshotPositionedSlots = decision.PositionedSlotCount,
            OccupancySnapshotUnknownSlots = decision.UnknownSlotCount,
            OccupancyEvidenceComplete = decision.EvidenceComplete,
            GrantTick = tick
        });
    }
}

internal static class UtilitySnapshotExtensions
{
    public static int BotSlotSafe(this UtilityFallbackSnapshot snap) =>
        int.TryParse(snap.LeaseOwner.Replace("slot_", "", StringComparison.OrdinalIgnoreCase), out int s) ? s : -1;
}
