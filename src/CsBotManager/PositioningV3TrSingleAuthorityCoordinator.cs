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

// =====================================================================================
// MACROFASE 2B.10.19 — PRIMEIRO CANARY AUTORITATIVO TR_SINGLE
// Coordenador autoritativo especifico de TR, estruturalmente separado do CT_SINGLE.
// No maximo 1 bot TR neural por round (somente SUPPORT ou LURK), 0 CTs neurais,
// handoff transacional de 14 passos com revalidacao pre-liberacao de C4/BombRevision,
// fallbacks imediatos e escopo de reserva isolado por time.
// =====================================================================================

/// <summary>FASE C: Snapshot causal pre-handoff congelado antes da transacao TR_SINGLE.</summary>
public sealed record TrCausalPreHandoffSnapshot
{
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public int SnapshotTick { get; init; }
    public string Team { get; init; } = "TR";
    public int BotSlot { get; init; } = -1;
    public string PlayerPseudonym { get; init; } = string.Empty;

    public string RawRole { get; init; } = string.Empty;
    public TrOffensiveRole ProjectedRole { get; init; } = TrOffensiveRole.UNKNOWN;
    public bool RoleUnambiguous { get; init; }

    public string UtilitySector { get; init; } = "UNKNOWN";
    public string UtilitySectorRaw { get; init; } = string.Empty;
    public CanonicalSector UtilitySectorCanonical { get; init; } = CanonicalSector.Unknown;
    public string UtilitySpot { get; init; } = "UNKNOWN";

    public string NeuralSpot { get; init; } = string.Empty;
    public int NeuralSpotIndex { get; init; } = -1;
    public string NeuralSector { get; init; } = "UNKNOWN";
    public CanonicalSector NeuralSectorCanonical { get; init; } = CanonicalSector.Unknown;

    public string RouteId { get; init; } = string.Empty;
    public string RouteHash { get; init; } = string.Empty;
    public TrRouteRebindAudit? RouteRebind { get; init; }
    public string RouteVersion { get; init; } = string.Empty;
    public string CandidateRouteSha256 { get; init; } = string.Empty;
    public bool RouteCertified { get; init; }
    public bool EntryCertified { get; init; }
    public bool RouteParity { get; init; }

    public float StateConfidence { get; init; }
    public float SectorConfidence { get; init; }
    public float SpotConfidence { get; init; }
    public float JointMargin { get; init; }
    public int StabilityCount { get; init; }

    public TrSafeRedirectStatus SafeRedirectStatus { get; init; } = TrSafeRedirectStatus.TR_CONTEXT_UNKNOWN;
    public bool SafeRedirectSafe { get; init; }
    public bool TeamDistributionApproved { get; init; }

    public int C4CarrierSlot { get; init; } = -1;
    public bool CarrierIdentityKnown { get; init; }
    public bool IsCandidateCarrier { get; init; }
    public TrBombState BombState { get; init; } = TrBombState.UNKNOWN;
    public bool BombPositionKnown { get; init; }
    public float BombPosX { get; init; }
    public float BombPosY { get; init; }
    public float BombPosZ { get; init; }
    public bool PlantIntent { get; init; }
    public string TargetBombsite { get; init; } = "NONE";
    public bool TargetBombsiteKnown { get; init; }
    public string BombRevision { get; init; } = string.Empty;
    public int ObjectiveAuthorityOwnerSlot { get; init; } = -1;

    public int PlanRevision { get; init; } = -1;
    public int RoleRevision { get; init; } = -1;

    public bool HasContact { get; init; }
    public bool TookDamage { get; init; }
    public bool InCombat { get; init; }
    public bool HostileUtility { get; init; }

    public double? BudgetMarginMs { get; init; }
    public string BudgetMarginStatus { get; init; } = FiniteTelemetryNumber.StatusRouteNotPrepared;
    public double ExpectedRouteDurationMs { get; init; }
    public double AvailableRouteTimeMs { get; init; }
    public double RoundTimeRemainingMs { get; init; }
    public int FreezeEndTick { get; init; } = -1;

    public float TargetX { get; init; }
    public float TargetY { get; init; }
    public float TargetZ { get; init; }
    public double InitialNavDistance { get; init; } = -1.0;
    public int TotalWaypoints { get; init; }

    public string[] UnknownFields { get; init; } = Array.Empty<string>();
    public TrAuthorityEligibilityEvaluation? CanonicalEligibility { get; init; }

    // Macrofase 2B.10.25-R2 (Ajuste 6): 12 campos obrigatorios de telemetria runtime por decisao
    public int AttemptedRank { get; init; } = 1;
    public int SelectedRank { get; init; } = 1;
    public string Rank1RejectionReason { get; init; } = string.Empty;
    public string EntryCertificateHash { get; init; } = string.Empty;
    public Top5FourteenGatesResult? Gates14 { get; init; }
    public string PairLevel { get; init; } = "SINGLE_BOT_NO_PARTNER";
    public int? PartnerSlot { get; init; }
    public string PartnerSpot { get; init; } = string.Empty;
    public string SnapshotHash { get; init; } = string.Empty;
    public string AimQualityStatus { get; init; } = "AIM_QUALITY_NOT_INSTRUMENTED";

    public bool AllRequiredFieldsKnown =>
        !string.IsNullOrWhiteSpace(RunId)
        && RuntimeRoundInstanceId > 0
        && ScoreRoundId > 0
        && SnapshotTick >= 0
        && BotSlot > 0
        && !string.IsNullOrWhiteSpace(PlayerPseudonym)
        && !string.IsNullOrWhiteSpace(RawRole)
        && RoleUnambiguous
        && ProjectedRole != TrOffensiveRole.UNKNOWN
        && !string.IsNullOrWhiteSpace(UtilitySector)
        && !string.Equals(UtilitySector, "UNKNOWN", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(NeuralSpot)
        && !string.IsNullOrWhiteSpace(NeuralSector)
        && !string.Equals(NeuralSector, "UNKNOWN", StringComparison.OrdinalIgnoreCase)
        && !string.IsNullOrWhiteSpace(RouteId)
        && !string.IsNullOrWhiteSpace(RouteHash)
        && CarrierIdentityKnown
        && BombState != TrBombState.UNKNOWN
        && TargetBombsiteKnown
        && !string.IsNullOrWhiteSpace(TargetBombsite)
        && !string.IsNullOrWhiteSpace(BombRevision)
        && PlanRevision >= 0
        && RoleRevision >= 0
        && BudgetMarginMs.HasValue
        && double.IsFinite(BudgetMarginMs.Value)
        && (UnknownFields == null || UnknownFields.Length == 0);
}

public sealed record TrC4ObjectiveEvaluation
{
    public bool Blocked { get; init; }
    public string PrimaryReason { get; init; } = string.Empty;
    public string[] Reasons { get; init; } = Array.Empty<string>();
}

/// <summary>
/// FASE D: Gate fail-closed de C4 e contexto objetivo TR com os 8 codigos obrigatorios.
/// Aplicado antes do grant, na revalidacao antes de liberar a Utility, e pos-commit.
/// </summary>
public static class TrC4ObjectiveGate
{
    public const string ReasonCandidateCarriesC4 = "TR_CANDIDATE_CARRIES_C4";
    public const string ReasonCarrierUnknown = "TR_C4_CARRIER_UNKNOWN";
    public const string ReasonBombDropped = "TR_BOMB_DROPPED_RESPONSIBILITY";
    public const string ReasonPlantIntentActive = "TR_PLANT_INTENT_ACTIVE";
    public const string ReasonObjectiveAuthorityActive = "TR_OBJECTIVE_AUTHORITY_ACTIVE";
    public const string ReasonBombsiteCommitmentChanged = "TR_BOMBSITE_COMMITMENT_CHANGED";
    public const string ReasonBombRevisionChanged = "TR_BOMB_REVISION_CHANGED";
    public const string ReasonObjectiveContextUnknown = "TR_OBJECTIVE_CONTEXT_UNKNOWN";

    public static readonly string[] AllCanonicalReasonCodes =
    {
        ReasonCandidateCarriesC4,
        ReasonCarrierUnknown,
        ReasonBombDropped,
        ReasonPlantIntentActive,
        ReasonObjectiveAuthorityActive,
        ReasonBombsiteCommitmentChanged,
        ReasonBombRevisionChanged,
        ReasonObjectiveContextUnknown,
    };

    public static TrC4ObjectiveEvaluation EvaluatePreGrant(
        TrObjectiveContextSnapshot? snap,
        int candidateSlot,
        string decodedStateName)
    {
        if (snap == null)
        {
            return new TrC4ObjectiveEvaluation
            {
                Blocked = true,
                PrimaryReason = ReasonObjectiveContextUnknown,
                Reasons = new[] { ReasonObjectiveContextUnknown }
            };
        }

        var reasons = new List<string>();

        if (!snap.CarrierIdentityKnown || (snap.BombState == TrBombState.CARRIED_BY_TEAMMATE && snap.C4CarrierSlot < 0))
        {
            reasons.Add(ReasonCarrierUnknown);
        }

        if (snap.IsCandidateCarrier
            || snap.BombState == TrBombState.CARRIED_BY_CANDIDATE
            || (snap.C4CarrierSlot >= 0 && snap.C4CarrierSlot == candidateSlot))
        {
            reasons.Add(ReasonCandidateCarriesC4);
        }

        if (snap.BombState == TrBombState.DROPPED)
        {
            reasons.Add(ReasonBombDropped);
        }

        if (snap.PlantIntent || snap.BombState == TrBombState.PLANTED)
        {
            reasons.Add(ReasonPlantIntentActive);
        }

        if ((snap.ObjectiveAuthorityOwnerSlot >= 0 && snap.ObjectiveAuthorityOwnerSlot == candidateSlot)
            || TrCausalStateNames.IsExplicitlyBlocked(decodedStateName))
        {
            reasons.Add(ReasonObjectiveAuthorityActive);
        }

        if (snap.BombState == TrBombState.UNKNOWN
            || !snap.TargetBombsiteKnown
            || string.IsNullOrWhiteSpace(snap.TargetBombsite)
            || string.IsNullOrWhiteSpace(snap.BombRevision)
            || (snap.UnknownFields != null && snap.UnknownFields.Length > 0))
        {
            reasons.Add(ReasonObjectiveContextUnknown);
        }

        var distinct = reasons.Distinct(StringComparer.Ordinal).ToArray();
        return new TrC4ObjectiveEvaluation
        {
            Blocked = distinct.Length > 0,
            PrimaryReason = distinct.Length > 0 ? distinct[0] : string.Empty,
            Reasons = distinct
        };
    }

    public static TrC4ObjectiveEvaluation EvaluateRevalidation(
        TrCausalPreHandoffSnapshot frozen,
        TrObjectiveContextSnapshot? current,
        string currentDecodedStateName)
    {
        if (current == null)
        {
            return new TrC4ObjectiveEvaluation
            {
                Blocked = true,
                PrimaryReason = ReasonObjectiveContextUnknown,
                Reasons = new[] { ReasonObjectiveContextUnknown }
            };
        }

        var baseEval = EvaluatePreGrant(current, frozen.BotSlot, currentDecodedStateName);
        var reasons = new List<string>(baseEval.Reasons);

        if (!string.IsNullOrWhiteSpace(frozen.BombRevision)
            && !string.Equals(current.BombRevision, frozen.BombRevision, StringComparison.Ordinal))
        {
            reasons.Add(ReasonBombRevisionChanged);
        }

        if (frozen.TargetBombsiteKnown
            && (!current.TargetBombsiteKnown
                || !string.Equals(current.TargetBombsite, frozen.TargetBombsite, StringComparison.OrdinalIgnoreCase)))
        {
            reasons.Add(ReasonBombsiteCommitmentChanged);
        }

        var distinct = reasons.Distinct(StringComparer.Ordinal).ToArray();
        return new TrC4ObjectiveEvaluation
        {
            Blocked = distinct.Length > 0,
            PrimaryReason = distinct.Length > 0 ? distinct[0] : string.Empty,
            Reasons = distinct
        };
    }
}

public sealed class TrSingleHandoffTransaction
{
    public string TransactionId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public int BotSlot { get; init; } = -1;
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string Team { get; init; } = "TR";
    public string FrozenSpotId { get; init; } = string.Empty;
    public int FrozenSpotIndex { get; init; } = -1;
    public string FrozenSector { get; init; } = string.Empty;
    public AuthorityHandoffState State { get; set; } = AuthorityHandoffState.PREPARED;
    public TrCausalPreHandoffSnapshot FrozenSnapshot { get; init; } = new();
    public UtilityFallbackSnapshot FallbackSnapshot { get; init; } = new();
    public PreparedNeuralRoute? FrozenPreparedRoute { get; init; }
    public BoundNeuralSessionRoute? BoundRoute { get; set; }
    public bool RouteParity { get; set; }
    public string PositioningLeaseId { get; set; } = string.Empty;
    public string ReservationId { get; set; } = string.Empty;
    public string NeuralRouteId { get; set; } = string.Empty;
    public string FailureReason { get; set; } = string.Empty;
    public string RestorationOutcome { get; set; } = string.Empty;
    public bool UtilityReleased { get; set; }
    public bool UtilityRestored { get; set; }
    public int TicksWithoutMovementOwner { get; set; }
    public double MillisecondsWithoutMovementOwner { get; set; }
    public int OverlappingMovementOwners { get; set; }
    public List<string> StepTrace { get; } = new();
}

public sealed class TrSingleActiveGrantState
{
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public string Team { get; init; } = "TR";
    public int BotSlot { get; init; }
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string TransactionId { get; init; } = string.Empty;
    public string PositioningLeaseId { get; init; } = string.Empty;
    public string ReservationId { get; init; } = string.Empty;
    public AuthorityHandoffState TransactionState { get; set; } = AuthorityHandoffState.COMMITTED;
    public TrCausalPreHandoffSnapshot FrozenSnapshot { get; init; } = new();
    public PreparedNeuralRoute? FrozenPreparedRoute { get; init; }
    public BoundNeuralSessionRoute? BoundRoute { get; init; }
    public UtilityFallbackSnapshot FallbackSnapshot { get; init; } = new();
    public int GrantedTick { get; init; }
    public int RouteStartTick { get; init; }
    public bool PathCompletedObserved { get; set; }
    public int? PathCompletedTick { get; set; }
    public bool DwellStarted { get; set; }
    public int? DwellStartedTick { get; set; }
    public int DwellResetCount { get; set; }
    public bool DwellCompleted { get; set; }
    public double DwellDurationSeconds { get; set; }
    public bool FinalWaypointReached { get; set; }
    public bool PhysicalToleranceReached { get; set; }
    public bool DestinationReached { get; set; }
    public bool TerminalReleased { get; set; }
    public string TerminalOutcomeType { get; set; } = string.Empty;
    public int TerminalEventEmittedCount { get; set; }
    public int FallbackExecutedCount { get; set; }
    public int LeaseReleaseInvocationCount { get; set; }
    public int UtilityRestorationInvocationCount { get; set; }
    public int IgnoredUncorrelatedTerminalEvents { get; set; }
    public LocalRecoveryState LocalRecoveryState { get; set; } = LocalRecoveryState.NOT_STARTED;
    public bool LocalRecoveryActive { get; set; }
}

public sealed record TrSinglePostGrantObservation
{
    public int Tick { get; init; }
    public bool KillSwitchActive { get; init; }
    public bool BotAlive { get; init; } = true;
    public bool RoundEnded { get; init; }

    public TrObjectiveContextSnapshot? CurrentObjectiveSnapshot { get; init; }
    public string CurrentDecodedStateName { get; init; } = "STAGING";

    public bool HasContact { get; init; }
    public bool TookDamageNow { get; init; }
    public bool InCombatNow { get; init; }
    public bool HostileUtilityNow { get; init; }

    public int CurrentPlanRevision { get; init; }
    public int CurrentRoleRevision { get; init; }
    public TrOffensiveRole CurrentProjectedRole { get; init; } = TrOffensiveRole.SUPPORT;
    public CanonicalSector CurrentUtilitySectorCanonical { get; init; } = CanonicalSector.Unknown;
    public bool UtilitySectorObserved { get; init; } = true;

    public bool RouteValidNow { get; init; } = true;
    public bool EntryValidNow { get; init; } = true;

    public SpotOccupancyClassification OccupancyClassification { get; init; } = SpotOccupancyClassification.NO_EXTERNAL_OCCUPANT;
    public int OccupancyOwnerSlot { get; init; } = -1;
    public int OccupancyOccupantSlot { get; init; } = -1;
    public int OccupancyPersistenceTicks { get; init; }
    public double OccupancyDistanceUnits { get; init; } = -1.0;
    public bool OccupancyEvidenceComplete { get; init; } = true;
    public string OccupancyReason { get; init; } = string.Empty;
    /// <summary>Marco 2B.10.24E: ocupante fisicamente se afastando do spot (leaving).</summary>
    public bool OccupancyOccupantLeaving { get; init; }
    /// <summary>Marco 2B.10.24E: ocupante atravessando corredor em transito rapido (>100 u/s).</summary>
    public bool OccupancyOccupantFastTransit { get; init; }
    /// <summary>Marco 2B.10.24H: distancia fisica viva do proprietario ao spot congelado no mesmo snapshot causal (&lt; 0 = nao informada em chamadas legadas).</summary>
    public double OwnerPhysicalDistanceToTarget { get; init; } = -1.0;
    /// <summary>Marco 2B.10.24H: verdadeiro quando a distancia do proprietario no snapshot causal e ausente, stale ou invalida (fail-closed).</summary>
    public bool OwnerDistanceStale { get; init; }

    public double ElapsedAuthoritySeconds { get; init; }
    /// <summary>Marco 2B.10.24E: falso apenas antes de o movimento ser realmente possivel (stagger/freeze).</summary>
    public bool MovementPossibleNow { get; init; } = true;
    public bool QueueTimeoutCritical { get; init; }
    public bool PortalInconsistent { get; init; }
}

public sealed record TrSinglePostGrantDecision(bool ShouldFallback, string Reason, string TriggerField);

public sealed record TrPreCommitRevalidationResult(
    bool Valid,
    string Reason,
    TrObjectiveContextSnapshot? LatestObjectiveSnapshot,
    string LatestDecodedStateName);

public sealed record TrSingleAuthorityTelemetryEvent
{
    public TrRouteRebindAudit? RouteRebind { get; init; }
    public double? TraveledAtArrival { get; init; }
    public double? MovementDuringDwell { get; init; }
    public double? OfficialDetour { get; init; }
    public double? TotalPhysicalMovement { get; init; }
    public int? DwellResetCount { get; init; }
    public string TimestampUtc { get; init; } = DateTimeOffset.UtcNow.ToString("O");
    public string EventType { get; init; } = string.Empty;
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public string TransactionId { get; init; } = string.Empty;
    public string HandoffState { get; init; } = string.Empty;
    public string Team { get; init; } = "TR";
    public int BotSlot { get; init; } = -1;
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string RawRole { get; init; } = string.Empty;
    public string ProjectedRole { get; init; } = nameof(TrOffensiveRole.UNKNOWN);
    public string UtilitySector { get; init; } = string.Empty;
    public string UtilitySpot { get; init; } = string.Empty;
    public string NeuralSpot { get; init; } = string.Empty;
    public int NeuralSpotIndex { get; init; } = -1;
    public string NeuralSector { get; init; } = string.Empty;
    public string RouteId { get; init; } = string.Empty;
    public string RouteHash { get; init; } = string.Empty;
    public bool RouteCertified { get; init; }
    public bool EntryCertified { get; init; }
    public bool RouteParity { get; init; }
    public float? StateConfidence { get; init; }
    public float? SectorConfidence { get; init; }
    public float? SpotConfidence { get; init; }
    public float? JointMargin { get; init; }
    public int StabilityCount { get; init; }
    public string SafeRedirectStatus { get; init; } = string.Empty;
    public bool TeamDistributionApproved { get; init; }
    public int C4CarrierSlot { get; init; } = -1;
    public bool IsCandidateCarrier { get; init; }
    public string BombState { get; init; } = nameof(TrBombState.UNKNOWN);
    public bool PlantIntent { get; init; }
    public string TargetBombsite { get; init; } = "NONE";
    public string BombRevision { get; init; } = string.Empty;
    public int ObjectiveAuthorityOwnerSlot { get; init; } = -1;
    public int PlanRevision { get; init; }
    public int RoleRevision { get; init; }
    public double? BudgetMarginMs { get; init; }
    public string BudgetMarginStatus { get; init; } = FiniteTelemetryNumber.StatusUnavailable;
    public string LeaseId { get; init; } = string.Empty;
    public string ReservationId { get; init; } = string.Empty;
    public string ReservationState { get; init; } = string.Empty;
    public string ReservationTeam { get; init; } = "TR";
    public int GrantTick { get; init; } = -1;
    public int ReleaseTick { get; init; } = -1;
    public double? ElapsedAuthorityMs { get; init; }
    public string FallbackReason { get; init; } = string.Empty;
    public string FallbackTriggerField { get; init; } = string.Empty;
    public string RestorationOutcome { get; init; } = string.Empty;
    public bool UtilityRestored { get; init; }
    public string Readiness { get; init; } = "UNKNOWN";
    public string ArrivalStatus { get; init; } = string.Empty;
    public double? DetourRatio { get; init; }
    public double? InitialNavDistance { get; init; }
    public double? RemainingNavDistance { get; init; }
    public double? PhysicalDistanceToTarget { get; init; }
    public float? SpeedAtTarget { get; init; }
    public bool FinalWaypointReached { get; init; }
    public bool PhysicalToleranceReached { get; init; }
    public bool DwellStarted { get; init; }
    public bool DwellCompleted { get; init; }
    public double? DwellDurationSeconds { get; init; }
    public bool RouteTimeout { get; init; }
    public bool QueueTimeout { get; init; }
    public bool WrongSide { get; init; }
    public bool WrongSector { get; init; }
    public int TicksWithoutMovementOwner { get; init; }
    public double? MillisecondsWithoutMovementOwner { get; init; }
    public int OverlappingMovementOwners { get; init; }
    public int ResidueCount { get; init; }
    public string OccupancyClassification { get; init; } = string.Empty;
    public string OccupancyReason { get; init; } = string.Empty;
    public int OccupancyOwnerSlot { get; init; } = -1;
    public int OccupancyOccupantSlot { get; init; } = -1;
    public double? OccupancyDistanceUnits { get; init; }
    public int OccupancyPersistenceTicks { get; init; }
    public bool OccupancyEvidenceComplete { get; init; }
    public string[] HandoffSteps { get; init; } = Array.Empty<string>();
    public int? CandidatesCollected { get; init; }
    public int? CandidatesEvaluated { get; init; }
    public int? CandidatesRejected { get; init; }
    public int? CandidatesRemainingAfterRejection { get; init; }
    public int? WinningCandidateSlot { get; init; }
    public bool? BatchCompleted { get; init; }
    public string BatchAbortReason { get; init; } = string.Empty;
    public int? TelemetryErrors { get; init; }
    public bool? GrantAttempted { get; init; }
    public bool? GrantCommitted { get; init; }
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

    // Macrofase 2B.10.25-R2 (Ajuste 6): 12 campos obrigatorios de telemetria runtime por decisao
    public int AttemptedRank { get; init; } = 1;
    public int SelectedRank { get; init; } = 1;
    public string Rank1RejectionReason { get; init; } = string.Empty;
    public string CandidateSpot { get; init; } = string.Empty;
    public string CandidateRouteId { get; init; } = string.Empty;
    public string CandidateRouteHash { get; init; } = string.Empty;
    public string EntryCertificateHash { get; init; } = string.Empty;
    public Top5FourteenGatesResult? Gates14 { get; init; }
    public string PairLevel { get; init; } = "SINGLE_BOT_NO_PARTNER";
    public int? PartnerSlot { get; init; }
    public string PartnerSpot { get; init; } = string.Empty;
    public string SnapshotHash { get; init; } = string.Empty;
    public string AimQualityStatus { get; init; } = "AIM_QUALITY_NOT_INSTRUMENTED";
}

public sealed record TrCandidateBatchItem
{
    public TrCausalPreHandoffSnapshot Snapshot { get; init; } = new();
    public PositioningV3ShadowPrediction V3Pred { get; init; } = new();
    public PlanPreservingRerankReport RerankReport { get; init; } = new();
    public TrObjectiveContextSnapshot? ObjectiveSnapshot { get; init; }
    public TrSafeRedirectEvaluation SafeRedirect { get; init; } = new();
    public UtilityFallbackSnapshot FallbackSnapshot { get; init; } = new();
    public PreparedNeuralRoute? PreparedRoute { get; init; }
    public DiagnosticRouteParityResult? RouteParity { get; init; }
    public bool RoleCompatible { get; init; }
    public bool SpotOccupied { get; init; }
    public bool SpotReachable { get; init; }
    public bool PlanStable { get; init; }
    public bool RoleStable { get; init; }
    public float BotPosX { get; init; }
    public float BotPosY { get; init; }
    public float BotPosZ { get; init; }
    public object? Tag { get; init; }
}

public sealed record TrCandidateBatchEvaluation(
    TrCandidateBatchItem Item,
    string? RejectionReason);

public sealed record TrCandidateBatchReport(
    int CandidatesCollected,
    int CandidatesEvaluated,
    int CandidatesRejected,
    int CandidatesRemainingAfterRejection,
    int? WinningCandidateSlot,
    bool BatchCompleted,
    string BatchAbortReason,
    int TelemetryErrors,
    bool GrantAttempted,
    bool GrantCommitted,
    TrCandidateBatchItem? Winner,
    TrSingleHandoffTransaction? Transaction);

public sealed class PositioningV3TrSingleAuthorityLogger : IDisposable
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
    private long _telemetrySerializationRejected;
    private bool _disposed;
    public string OutputPath { get; }

    public long TelemetrySerializationRejected => Interlocked.Read(ref _telemetrySerializationRejected);
    public Func<TrSingleAuthorityTelemetryEvent, string>? SerializerOverride { get; set; }

    public PositioningV3TrSingleAuthorityLogger(string outputPath)
    {
        OutputPath = outputPath ?? throw new ArgumentNullException(nameof(outputPath));
        string? dir = Path.GetDirectoryName(OutputPath);
        if (!string.IsNullOrWhiteSpace(dir)) Directory.CreateDirectory(dir);
        _writerTask = Task.Run(WriteLoopAsync);
    }

    public static string SerializeMinimalDiagnostic(
        TrSingleAuthorityTelemetryEvent? ev,
        string failureReason,
        string[] nonFiniteFields,
        long rejectedCount)
    {
        var minimal = new
        {
            timestamp_utc = DateTimeOffset.UtcNow.ToString("O"),
            event_type = "TR_TELEMETRY_SERIALIZATION_DIAGNOSTIC",
            run_id = ev?.RunId ?? string.Empty,
            runtime_round_instance_id = ev?.RuntimeRoundInstanceId ?? 0L,
            score_round_id = ev?.ScoreRoundId ?? 0,
            bot_slot = ev?.BotSlot ?? -1,
            original_event_type = ev?.EventType ?? string.Empty,
            transaction_id = ev?.TransactionId ?? string.Empty,
            failure_reason = string.IsNullOrWhiteSpace(failureReason) ? "TELEMETRY_SERIALIZATION_FAILED" : failureReason,
            non_finite_fields = nonFiniteFields ?? Array.Empty<string>(),
            telemetry_serialization_rejected = rejectedCount
        };
        return JsonSerializer.Serialize(minimal, JsonOptions);
    }

    public bool TryEnqueue(TrSingleAuthorityTelemetryEvent? ev, out string? failureReason)
    {
        if (_disposed || ev == null)
        {
            failureReason = _disposed ? "LOGGER_DISPOSED" : "EVENT_NULL";
            return false;
        }

        if (!FiniteTelemetryNumber.TryValidateFiniteDto(ev, out string[] badFields))
        {
            long count = Interlocked.Increment(ref _telemetrySerializationRejected);
            failureReason = "NON_FINITE_FIELDS:" + string.Join(",", badFields);
            _queue.Enqueue(SerializeMinimalDiagnostic(ev, failureReason, badFields, count));
            _signal.Set();
            return false;
        }

        try
        {
            string json = SerializerOverride != null
                ? SerializerOverride(ev)
                : JsonSerializer.Serialize(ev, JsonOptions);
            _queue.Enqueue(json);
            _signal.Set();
            failureReason = null;
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or NotSupportedException)
        {
            long count = Interlocked.Increment(ref _telemetrySerializationRejected);
            failureReason = $"SERIALIZATION_EXCEPTION:{ex.GetType().Name}";
            _queue.Enqueue(SerializeMinimalDiagnostic(ev, failureReason, Array.Empty<string>(), count));
            _signal.Set();
            return false;
        }
    }

    public void Enqueue(TrSingleAuthorityTelemetryEvent ev)
    {
        TryEnqueue(ev, out _);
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

public sealed class PositioningV3TrSingleAuthorityCoordinator
{
    // Thresholds e limites congelados (guardrails inviolaveis 2B.10.18 -> 2B.10.19)
    public const int MaxBotsPerRound = 1;
    public const float MinStateConfidence = 0.80f;
    public const float MinSectorConfidence = 0.35f;
    public const float MinSpotConfidence = 0.35f;
    public const float MinJointMargin = 0.30f;
    public const int RequiredStabilityCycles = 5;
    public const double RouteTimeoutSeconds = 18.0;
    public const double QueueTimeoutSeconds = 6.0;
    public const double DestinationDwellSeconds = 2.5;
    public const double DestinationRadiusUnits = 135.0;
    public const float PreRegisteredMaxDwellSpeedUnitsPerSec = 150.0f;
    public const double MinHandoffSafetyBufferMs = 250.0;
    public const int ExternalOccupancyPersistenceTicks = 15;
    public const double ExternalOccupancyRadiusUnits = 180.0;
    /// <summary>Marco 2B.10.24E: janela causal de 1.0s para ocupante em transito rapido fora do nucleo.</summary>
    public const int TransientOccupancyCausalWindowTicks = 64;
    /// <summary>Marco 2B.10.24H: janela de travessia em corredor estreito quando dono esta longe (&gt; 135u).</summary>
    public const int TransientCrossingPersistenceTicks = 96;
    /// <summary>Marco 2B.10.24H: teto absoluto fail-closed para isencao OccupancyOccupantLeaving (2.50s).</summary>
    public const int MaxTransientOccupancyOverrideTicks = 160;
    /// <summary>Marco 2B.10.24E: raio do nucleo fisico do spot onde ocupante estacionario bloqueia no limite padrao.</summary>
    public const double CoreStationaryOccupancyRadiusUnits = 96.0;
    public const double FastTransitMinSpeedUnitsPerSec = 100.0;
    public const double GrantEntryStartDriftToleranceUnits = 24.0;

    private readonly object _gate = new();
    private readonly Dictionary<(long RoundId, int Slot), (string StateName, Dictionary<string, int> StreaksBySpot)> _spotStability = new();
    private readonly Dictionary<long, TrSingleActiveGrantState> _grantsByRound = new();
    private readonly Dictionary<(long RoundId, int Slot), TrSingleActiveGrantState> _grantsByRoundAndSlot = new();
    private readonly HashSet<long> _terminalReleasedRounds = new();
    private readonly HashSet<(long RoundId, int Slot)> _terminalReleasedSlots = new();
    private readonly List<TrSingleAuthorityTelemetryEvent> _recordedEvents = new();
    private PositioningV3TrSingleAuthorityLogger? _logger;
    private int _txSeq;

    public PositioningV3TrSingleAuthorityCoordinator(
        PositioningV3TrSingleAuthorityLogger? logger = null,
        PositioningV3TrReservationScope? reservationScope = null,
        int maxBotsPerRound = 1)
    {
        _logger = logger;
        SpotReservations = reservationScope ?? new PositioningV3TrReservationScope();
        MaxBotsPerRoundConfigured = Math.Clamp(maxBotsPerRound, 1, 2); // Stage 1: exclusivamente 1 (TR_SINGLE) ou 2 (TR_TWO_BOT)
        SharedCoordinator = new PositioningV3SharedTeamCoordinator("TR", SpotReservations.Registry);
    }

    public PositioningV3TrReservationScope SpotReservations { get; }
    public PositioningV3SharedTeamCoordinator SharedCoordinator { get; }
    public int MaxBotsPerRoundConfigured { get; set; } = 1;
    public bool KillSwitchTripped { get; private set; }
    public int GrantAttemptCount { get; private set; }
    public int CommittedGrantCount { get; private set; }
    public int RolledBackHandoffCount { get; private set; }
    public int FallbackExecutedCount { get; private set; }
    public int FallbackRestorationSuccessCount { get; private set; }
    public int FallbackRestorationFailureCount { get; private set; }
    public int DestinationReachedCount { get; private set; }
    public int OverlappingMovementOwnersCount { get; private set; }
    public int BindingFailureCount { get; private set; }
    public int TelemetrySerializationErrorCount { get; private set; }
    public int CompletedBatchCount { get; private set; }
    public int IncompleteBatchCount { get; private set; }
    public int HiddenLaterWinnerCount { get; private set; }

    public int ActiveGrantCount
    {
        get
        {
            lock (_gate)
            {
                return _grantsByRoundAndSlot.Values.Count(g => !g.TerminalReleased);
            }
        }
    }

    public IReadOnlyList<TrSingleActiveGrantState> GetActiveGrantsForRound(long runtimeRoundId)
    {
        lock (_gate)
        {
            return _grantsByRoundAndSlot.Values
                .Where(g => g.RuntimeRoundInstanceId == runtimeRoundId && !g.TerminalReleased)
                .OrderBy(g => g.BotSlot)
                .ToArray();
        }
    }

    public TrSingleActiveGrantState? GetActiveGrantForSlot(long runtimeRoundId, int botSlot)
    {
        lock (_gate)
        {
            return _grantsByRoundAndSlot.TryGetValue((runtimeRoundId, botSlot), out var g) && !g.TerminalReleased ? g : null;
        }
    }

    public int CountGrantsInRound(long runtimeRoundId)
    {
        lock (_gate)
        {
            return _grantsByRoundAndSlot.Values.Count(g => g.RuntimeRoundInstanceId == runtimeRoundId);
        }
    }

    public int LiveReservationCount(long runtimeRoundId) =>
        SpotReservations.Registry.Snapshot(runtimeRoundId)
            .Count(r => r.State is NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE);

    public IReadOnlyList<TrSingleAuthorityTelemetryEvent> RecordedEvents
    {
        get { lock (_gate) { return _recordedEvents.ToArray(); } }
    }

    public void AttachLogger(PositioningV3TrSingleAuthorityLogger? logger)
    {
        lock (_gate) { _logger = logger; }
    }

    public void ResetRun(string runId)
    {
        lock (_gate)
        {
            _spotStability.Clear();
            _grantsByRound.Clear();
            _grantsByRoundAndSlot.Clear();
            _terminalReleasedRounds.Clear();
            _terminalReleasedSlots.Clear();
            _recordedEvents.Clear();
            TelemetrySerializationErrorCount = 0;
            CompletedBatchCount = 0;
            IncompleteBatchCount = 0;
            HiddenLaterWinnerCount = 0;
            SpotReservations.Registry.ResetRun(runId);
            SharedCoordinator.ResetRun(runId);
        }
    }

    public TrSingleActiveGrantState? GetGrantForRound(long runtimeRoundId)
    {
        lock (_gate)
        {
            return _grantsByRound.TryGetValue(runtimeRoundId, out var g) ? g : null;
        }
    }

    public TrSingleActiveGrantState? GetActiveGrant(long runtimeRoundId)
    {
        lock (_gate)
        {
            return _grantsByRound.TryGetValue(runtimeRoundId, out var g) && !g.TerminalReleased ? g : null;
        }
    }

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
                _spotStability.Remove(key);
                return new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            }

            var nextStreaks = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (_spotStability.TryGetValue(key, out var prev)
                && string.Equals(prev.StateName, stateName, StringComparison.Ordinal))
            {
                foreach (var sid in survivingSpotIds)
                {
                    if (string.IsNullOrWhiteSpace(sid)
                        || string.Equals(sid, PositioningTransformerV3Service.NoValidCandidateCode, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    int count = prev.StreaksBySpot.TryGetValue(sid, out int prevCount) ? prevCount + 1 : 1;
                    nextStreaks[sid] = count;
                }
            }
            else
            {
                foreach (var sid in survivingSpotIds)
                {
                    if (string.IsNullOrWhiteSpace(sid)
                        || string.Equals(sid, PositioningTransformerV3Service.NoValidCandidateCode, StringComparison.Ordinal))
                    {
                        continue;
                    }
                    nextStreaks[sid] = 1;
                }
            }

            _spotStability[key] = (stateName, nextStreaks);
            return nextStreaks;
        }
    }

    public static double ComputeTotalRouteBudgetMarginMs(double expectedRouteDurationMs, double availableRouteTimeMs)
    {
        if (!double.IsFinite(expectedRouteDurationMs) || expectedRouteDurationMs <= 0.0)
            return double.NegativeInfinity;
        if (!double.IsFinite(availableRouteTimeMs) || availableRouteTimeMs <= 0.0)
            return double.NegativeInfinity;
        double effectiveAvailable = Math.Min(availableRouteTimeMs, RouteTimeoutSeconds * 1000.0);
        return Math.Round(effectiveAvailable - (expectedRouteDurationMs + DestinationDwellSeconds * 1000.0 + MinHandoffSafetyBufferMs), 3);
    }

    /// <summary>
    /// FASE A + E + D: Avalia elegibilidade pelo predicado canonico unico compartilhado com o Shadow TR.
    /// </summary>
    public TrAuthorityEligibilityEvaluation EvaluateCanonicalEligibility(
        string team,
        TrCausalPreHandoffSnapshot? snapshot,
        PositioningV3ShadowPrediction v3Pred,
        PlanPreservingRerankReport rerank,
        TrObjectiveContextSnapshot? objectiveSnapshot,
        TrSafeRedirectEvaluation safeRedirect,
        bool roleCompatible,
        bool spotOccupied,
        bool routeParity,
        bool spotReachable,
        bool planStable,
        bool roleStable,
        IAuthorityHandoffBackend backend)
    {
        if (snapshot == null)
        {
            return PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(new TrAuthorityEligibilityInput
            {
                Team = team,
                KillSwitchTripped = KillSwitchTripped,
                ObjectiveContext = null,
            });
        }

        bool roundAlreadyGranted;
        bool roundTerminalReleased;
        int activeGrantsInRound;
        int configuredMax = Math.Clamp(MaxBotsPerRoundConfigured, 1, 2);
        lock (_gate)
        {
            activeGrantsInRound = _grantsByRoundAndSlot.Values.Count(g => g.RuntimeRoundInstanceId == snapshot.RuntimeRoundInstanceId && !g.TerminalReleased);
            int totalGrantsInRound = _grantsByRoundAndSlot.Values.Count(g => g.RuntimeRoundInstanceId == snapshot.RuntimeRoundInstanceId);
            bool slotAlreadyGranted = _grantsByRoundAndSlot.ContainsKey((snapshot.RuntimeRoundInstanceId, snapshot.BotSlot));
            bool slotTerminalReleased = _terminalReleasedSlots.Contains((snapshot.RuntimeRoundInstanceId, snapshot.BotSlot));
            if (configuredMax == 1)
            {
                roundAlreadyGranted = _grantsByRound.ContainsKey(snapshot.RuntimeRoundInstanceId);
                roundTerminalReleased = _terminalReleasedRounds.Contains(snapshot.RuntimeRoundInstanceId);
            }
            else
            {
                roundAlreadyGranted = slotAlreadyGranted || totalGrantsInRound >= configuredMax;
                roundTerminalReleased = slotTerminalReleased;
            }
        }

        var cand = rerank.SectorMaskedTop5;
        // Macrofase 2B.10.25-R2 (TOP5_ONLY_FIX): Em TR_TWO_BOT (configuredMax > 1), quando o seletor Top-5
        // escolheu um candidato alternativo (snapshot.NeuralSpot != Rank-1) com identidade propria,
        // NAO sobrescrever com rerank.SectorMaskedTop5 (Rank-1 original).
        bool useSnapshotAlternative = configuredMax > 1
            && !string.IsNullOrWhiteSpace(snapshot.NeuralSpot)
            && snapshot.NeuralSpotIndex >= 0
            && (!cand.HasCandidate || !string.Equals(snapshot.NeuralSpot, cand.SelectedSpotId, StringComparison.OrdinalIgnoreCase));

        bool hasCand = useSnapshotAlternative || cand.HasCandidate;
        int effSpotIndex = useSnapshotAlternative ? snapshot.NeuralSpotIndex : cand.SelectedSpotIndex;
        string effSpotId = useSnapshotAlternative ? snapshot.NeuralSpot : cand.SelectedSpotId;
        string effSector = useSnapshotAlternative ? snapshot.NeuralSector : cand.SelectedSector;

        bool inCanaryMask = hasCand
            && effSpotIndex >= 0
            && effSpotIndex < PositioningTransformerV3Service.SpotCount
            && PositioningTransformerV3Service.AuthoritativeCanaryMask[effSpotIndex];
        bool spotAuthTr = hasCand && PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(effSpotIndex, effSpotId);

        bool reservedByOther = hasCand && SpotReservations.IsReservedByOther(snapshot.RuntimeRoundInstanceId, effSpotId, snapshot.BotSlot);
        string resReason = string.Empty;
        bool resAvailable = !hasCand || SpotReservations.Registry.CanCreate(snapshot.RuntimeRoundInstanceId, effSpotId, snapshot.BotSlot, out resReason);

        float secConf = v3Pred.RawNextSectorId >= 0 && v3Pred.RawNextSectorId < v3Pred.RawNextSectorProbabilities.Length
            ? v3Pred.RawNextSectorProbabilities[v3Pred.RawNextSectorId]
            : snapshot.SectorConfidence;

        bool activeConflict = backend.HasActiveMovementOwnerConflict(snapshot.BotSlot);
        string? leaseFail = string.Empty;
        bool canAcquireLease = backend.CanAcquireNeuralMovementLease(snapshot.ScoreRoundId, snapshot.BotSlot, out leaseFail);

        string evalBombRev = !string.IsNullOrWhiteSpace(objectiveSnapshot?.BombRevision)
            ? objectiveSnapshot.BombRevision
            : snapshot.BombRevision;

        return PositioningV3TrCanonicalEligibility.EvaluateTrAuthorityEligibility(new TrAuthorityEligibilityInput
        {
            Team = team,
            ActiveNeuralLeasesInRound = configuredMax == 1
                ? ((roundAlreadyGranted || roundTerminalReleased) ? MaxBotsPerRound : 0)
                : activeGrantsInRound,
            RoundAlreadyGranted = roundAlreadyGranted,
            RoundTerminalReleased = roundTerminalReleased,
            KillSwitchTripped = KillSwitchTripped,
            MaxBotsPerRound = configuredMax,
            InferenceSuccess = v3Pred.InferenceSuccess,
            HasValidCandidate = v3Pred.HasValidCandidate,
            DecodedStateName = v3Pred.DecodedStateName,
            StateConfidence = v3Pred.DecodedStateConfidence,
            SectorConfidence = secConf,
            SpotConfidence = v3Pred.DecodedSpotMaskedProbability,
            JointMargin = v3Pred.JointScoreMargin,
            StabilityCount = snapshot.StabilityCount,
            BotSlot = snapshot.BotSlot,
            ProjectedRole = snapshot.ProjectedRole,
            RoleUnambiguous = snapshot.RoleUnambiguous,
            RoleCompatible = roleCompatible,
            UtilitySectorKnown = rerank.SectorResolution.ContextValid,
            SectorContextValid = rerank.SectorResolution.ContextValid,
            SectorRejectionReason = rerank.SectorResolution.RejectionReason,
            AllowedCanonicalSector = CanonicalSectorNormalizer.Normalize(rerank.SectorResolution.AllowedSector),
            HasRestrictedCandidate = hasCand,
            CandidateFromFilteredTopFive = hasCand,
            SelectedSpotIndex = effSpotIndex,
            SelectedSpotId = effSpotId,
            SelectedSector = effSector,
            RestrictedRejectionReason = useSnapshotAlternative ? string.Empty : (cand.RejectionReason ?? string.Empty),
            InAuthoritativeCanaryMask = inCanaryMask,
            SpotAuthorizedForTr = spotAuthTr,
            ObjectiveContext = objectiveSnapshot,
            IsBombPlanted = objectiveSnapshot?.BombState == TrBombState.PLANTED,
            BombRevisionAtEvaluation = evalBombRev,
            BombRevisionAtHandoff = snapshot.BombRevision,
            TargetBombsiteCommittedMatch = string.IsNullOrWhiteSpace(objectiveSnapshot?.TargetBombsite)
                || string.Equals(objectiveSnapshot.TargetBombsite, snapshot.TargetBombsite, StringComparison.OrdinalIgnoreCase),
            SpotOccupied = spotOccupied,
            SpotReachable = spotReachable,
            RouteCertified = snapshot.RouteCertified,
            EntryCertified = snapshot.EntryCertified,
            RouteParity = routeParity && snapshot.RouteParity,
            SafeRedirect = safeRedirect,
            HasContact = snapshot.HasContact,
            TookDamage = snapshot.TookDamage,
            InCombat = snapshot.InCombat,
            HostileUtility = snapshot.HostileUtility,
            PlanStable = planStable,
            RoleStable = roleStable,
            TeamDistributionApproved = snapshot.TeamDistributionApproved,
            ReservedByOther = reservedByOther,
            ReservationAvailable = resAvailable,
            ReservationRejectReason = resReason,
            BudgetMarginMs = snapshot.BudgetMarginMs,
            AllCausalFieldsKnown = snapshot.AllRequiredFieldsKnown,
            HasActiveMovementOwnerConflict = activeConflict,
            CanAcquireNeuralMovementLease = canAcquireLease,
            MovementLeaseRejectReason = leaseFail ?? string.Empty,
            UtilityFallbackAvailable = true,
        });
    }

    /// <summary>FASE E + D: Pre-validacao rigorosa delegando ao predicado canonico unico.</summary>
    public string? ValidatePreConditionsReadOnly(
        string team,
        TrCausalPreHandoffSnapshot snapshot,
        PositioningV3ShadowPrediction v3Pred,
        PlanPreservingRerankReport rerank,
        TrObjectiveContextSnapshot? objectiveSnapshot,
        TrSafeRedirectEvaluation safeRedirect,
        bool roleCompatible,
        bool spotOccupied,
        bool routeParity,
        bool spotReachable,
        bool planStable,
        bool roleStable,
        IAuthorityHandoffBackend backend)
    {
        var eval = EvaluateCanonicalEligibility(
            team, snapshot, v3Pred, rerank, objectiveSnapshot, safeRedirect,
            roleCompatible, spotOccupied, routeParity, spotReachable, planStable, roleStable, backend);
        return eval.Eligible ? null : eval.PrimaryRejectionReason;
    }

    /// <summary>
    /// FASE F: Handoff Transacional de 14 passos exatos, com revalidacao obrigatoria
    /// de C4/BombRevision ANTES de liberar a Utility (passo 9) e rollback integral em qualquer falha.
    /// </summary>
    public TrSingleHandoffTransaction TryExecuteTransactionalGrant(
        string team,
        TrCausalPreHandoffSnapshot snapshot,
        PositioningV3ShadowPrediction v3Pred,
        PlanPreservingRerankReport rerank,
        TrObjectiveContextSnapshot? objectiveSnapshot,
        TrSafeRedirectEvaluation safeRedirect,
        UtilityFallbackSnapshot fallbackSnapshot,
        PreparedNeuralRoute? preparedRoute,
        DiagnosticRouteParityResult? routeParity,
        bool roleCompatible,
        bool spotOccupied,
        bool spotReachable,
        bool planStable,
        bool roleStable,
        float botPosX,
        float botPosY,
        float botPosZ,
        IAuthorityHandoffBackend backend,
        Func<TrCausalPreHandoffSnapshot, TrPreCommitRevalidationResult>? revalidateBeforeUtilityRelease = null)
    {
        string txId = $"trtx_r{snapshot.RuntimeRoundInstanceId}_s{snapshot.BotSlot}_{Interlocked.Increment(ref _txSeq)}";

        if (snapshot.RouteRebind?.Decision is PreparedNeuralRouteBuilder.RebindNotCertified or PreparedNeuralRouteBuilder.RebindBudgetExceeded)
            return FailClosedBeforeTransaction(txId, snapshot, fallbackSnapshot, preparedRoute, routeParity, snapshot.RouteRebind.Decision);

        var canonEval = snapshot.CanonicalEligibility ?? EvaluateCanonicalEligibility(
            team: team,
            snapshot: snapshot,
            v3Pred: v3Pred,
            rerank: rerank,
            objectiveSnapshot: objectiveSnapshot,
            safeRedirect: safeRedirect,
            roleCompatible: roleCompatible,
            spotOccupied: spotOccupied,
            routeParity: routeParity?.RouteParity ?? false,
            spotReachable: spotReachable,
            planStable: planStable,
            roleStable: roleStable,
            backend: backend);
        snapshot = snapshot with { CanonicalEligibility = canonEval };

        // Passo 1 & Passo 2: rota preparada e certificada + entrada certificada pela posicao real + deriva <= 24 u
        string? prepReject = ValidatePreparedRouteAndEntry(preparedRoute, routeParity, botPosX, botPosY, botPosZ);
        if (prepReject != null)
        {
            lock (_gate) { BindingFailureCount++; }
            return FailClosedBeforeTransaction(txId, snapshot, fallbackSnapshot, preparedRoute, routeParity, prepReject);
        }

        // Passos 3, 4, 5: validar snapshot completo, leases disponiveis e reserva TR (predicado canonico unico)
        string? preReject = canonEval.Eligible ? null : canonEval.PrimaryRejectionReason;
        if (preReject != null)
        {
            return FailClosedBeforeTransaction(txId, snapshot, fallbackSnapshot, preparedRoute, routeParity, preReject);
        }

        // Passo 6: Iniciar transacao
        var tx = new TrSingleHandoffTransaction
        {
            TransactionId = txId,
            RuntimeRoundInstanceId = snapshot.RuntimeRoundInstanceId,
            ScoreRoundId = snapshot.ScoreRoundId,
            BotSlot = snapshot.BotSlot,
            PlayerPseudonym = snapshot.PlayerPseudonym,
            Team = "TR",
            FrozenSpotId = snapshot.NeuralSpot,
            FrozenSpotIndex = snapshot.NeuralSpotIndex,
            FrozenSector = snapshot.NeuralSector,
            State = AuthorityHandoffState.PREPARED,
            FrozenSnapshot = snapshot,
            FallbackSnapshot = fallbackSnapshot,
            FrozenPreparedRoute = preparedRoute,
            RouteParity = routeParity?.RouteParity ?? false,
        };
        tx.StepTrace.Add("1_ROUTE_PREPARED_AND_CERTIFIED");
        tx.StepTrace.Add("2_ENTRY_CERTIFIED");
        tx.StepTrace.Add("3_FALLBACK_AND_CAUSAL_SNAPSHOT_CAPTURED");
        tx.StepTrace.Add("4_LEASES_VALIDATED");
        tx.StepTrace.Add("5_RESERVATION_VALIDATED");
        tx.StepTrace.Add("6_TRANSACTION_STARTED");

        lock (_gate) { GrantAttemptCount++; }
        if (!EmitLifecycle("TR_AUTHORITY_HANDOFF_STARTED", snapshot, txId, AuthorityHandoffState.PREPARED, snapshot.SnapshotTick))
        {
            return FailClosedBeforeTransaction(
                txId,
                snapshot,
                fallbackSnapshot,
                preparedRoute,
                routeParity,
                "TELEMETRY_EVIDENCE_SERIALIZATION_FAILED");
        }

        bool posLeaseAcquired = false;
        bool reservationCreated = false;
        bool movLeaseAcquired = false;
        bool utilityReleased = false;

        try
        {
            if (KillSwitchTripped)
                return RollbackTx(tx, snapshot.SnapshotTick, "KILL_SWITCH_DURING_HANDOFF", posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);

            // Passo 7: Adquirir PositioningLease
            if (!backend.AcquirePositioningLease(
                    snapshot.RunId,
                    snapshot.RuntimeRoundInstanceId,
                    snapshot.SnapshotTick,
                    snapshot.BotSlot,
                    snapshot.PlayerPseudonym,
                    fallbackSnapshot.UtilitySector,
                    fallbackSnapshot.UtilitySpot,
                    snapshot.NeuralSector,
                    snapshot.NeuralSpot,
                    out string posLeaseId) || string.IsNullOrWhiteSpace(posLeaseId))
            {
                return RollbackTx(tx, snapshot.SnapshotTick, "POSITIONING_LEASE_ACQUIRE_FAILED", posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
            }
            posLeaseAcquired = true;
            tx.PositioningLeaseId = posLeaseId;
            tx.State = AuthorityHandoffState.POSITIONING_LEASE_ACQUIRED;
            tx.StepTrace.Add("7_POSITIONING_LEASE_ACQUIRED");

            // Passo 8: Criar reserva em CREATED (ANTES de liberar Utility e ANTES de iniciar movimento)
            if (!SpotReservations.TryReserve(
                    snapshot.RuntimeRoundInstanceId,
                    snapshot.ScoreRoundId,
                    snapshot.BotSlot,
                    snapshot.NeuralSpot,
                    snapshot.NeuralSpotIndex,
                    snapshot.NeuralSector,
                    out var createdReservation,
                    out string resFailReason))
            {
                return RollbackTx(tx, snapshot.SnapshotTick,
                    "TR_RESERVATION_CREATE_FAILED:" + resFailReason, posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
            }
            reservationCreated = true;
            tx.ReservationId = createdReservation.ReservationId;
            tx.StepTrace.Add("8_RESERVATION_CREATED");
            Emit(BuildBaseEvent("TR_SPOT_RESERVATION_CREATED", snapshot, txId, AuthorityHandoffState.POSITIONING_LEASE_ACQUIRED, snapshot.SnapshotTick) with
            {
                LeaseId = posLeaseId,
                ReservationId = createdReservation.ReservationId,
                ReservationState = nameof(NeuralSpotReservationState.CREATED),
                HandoffSteps = tx.StepTrace.ToArray()
            });

            // Revalidacao obrigatoria de snapshot + BombRevision + C4 ANTES de liberar a Utility (passo 9)
            if (KillSwitchTripped)
                return RollbackTx(tx, snapshot.SnapshotTick, "KILL_SWITCH_BEFORE_UTILITY_RELEASE", posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);

            if (revalidateBeforeUtilityRelease != null)
            {
                var reval = revalidateBeforeUtilityRelease(snapshot);
                if (!reval.Valid)
                {
                    string reason = string.IsNullOrWhiteSpace(reval.Reason) ? "PRE_RELEASE_REVALIDATION_FAILED" : reval.Reason;
                    return RollbackTx(tx, snapshot.SnapshotTick, reason, posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
                }
                if (reval.LatestObjectiveSnapshot != null)
                {
                    var objReval = TrC4ObjectiveGate.EvaluateRevalidation(snapshot, reval.LatestObjectiveSnapshot, reval.LatestDecodedStateName);
                    if (objReval.Blocked)
                    {
                        return RollbackTx(tx, snapshot.SnapshotTick, objReval.PrimaryReason, posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
                    }
                }
            }
            else
            {
                var selfObjCheck = TrC4ObjectiveGate.EvaluateRevalidation(snapshot, objectiveSnapshot, v3Pred.DecodedStateName);
                if (selfObjCheck.Blocked)
                {
                    return RollbackTx(tx, snapshot.SnapshotTick, selfObjCheck.PrimaryReason, posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
                }
            }
            tx.StepTrace.Add("8B_PRE_UTILITY_RELEASE_REVALIDATED");

            // Passo 9: Liberar movement lease da Utility
            tx.State = AuthorityHandoffState.UTILITY_RELEASE_STARTED;
            if (!backend.ReleaseUtilityRouteAndLease(
                    snapshot.ScoreRoundId,
                    snapshot.BotSlot,
                    snapshot.SnapshotTick,
                    "TR_NEURAL_SAFE_REDIRECT",
                    out int ticksNoOwner,
                    out double msNoOwner))
            {
                return RollbackTx(tx, snapshot.SnapshotTick, "UTILITY_RELEASE_FAILED", posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
            }
            utilityReleased = true;
            tx.UtilityReleased = true;
            tx.TicksWithoutMovementOwner = ticksNoOwner;
            tx.MillisecondsWithoutMovementOwner = msNoOwner;
            tx.State = AuthorityHandoffState.UTILITY_RELEASE_CONFIRMED;
            tx.StepTrace.Add("9_UTILITY_LEASE_RELEASED");

            // Passo 10: Fechar e verificar contabilidade da Utility
            if (!backend.VerifyUtilityAccountingClosed(snapshot.ScoreRoundId, snapshot.BotSlot))
            {
                return RollbackTx(tx, snapshot.SnapshotTick, "UTILITY_ACCOUNTING_NOT_CLOSED", posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
            }
            tx.StepTrace.Add("10_UTILITY_ACCOUNTING_VERIFIED_CLOSED");

            if (backend.HasActiveMovementOwnerConflict(snapshot.BotSlot))
            {
                lock (_gate) { OverlappingMovementOwnersCount++; }
                tx.OverlappingMovementOwners++;
                return RollbackTx(tx, snapshot.SnapshotTick, "MOVEMENT_OWNER_OVERLAP", posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
            }

            // Passos 11 & 12: Adquirir neural movement lease e iniciar rota neural preparada com DiagnosticRouteParity
            string bindFail = string.Empty;
            if (preparedRoute == null
                || !backend.AcquireNeuralMovementLeaseAndStartPreparedRoute(
                    snapshot.ScoreRoundId,
                    snapshot.BotSlot,
                    snapshot.PlayerPseudonym,
                    preparedRoute,
                    snapshot.SnapshotTick,
                    out var boundRoute,
                    out bindFail)
                || boundRoute == null)
            {
                lock (_gate) { BindingFailureCount++; }
                string reason = string.IsNullOrWhiteSpace(bindFail) ? "NEURAL_ROUTE_START_FAILED" : bindFail;
                return RollbackTx(tx, snapshot.SnapshotTick, reason, posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
            }
            movLeaseAcquired = true;
            tx.BoundRoute = boundRoute;
            tx.NeuralRouteId = boundRoute.RouteId;
            tx.State = AuthorityHandoffState.MOVEMENT_LEASE_ACQUIRED;
            tx.StepTrace.Add("11_NEURAL_MOVEMENT_LEASE_ACQUIRED");

            var bindCheck = DiagnosticRouteParity.VerifyBoundSession(preparedRoute, boundRoute);
            bool fourFieldMatch = string.Equals(boundRoute.RouteId, preparedRoute.RouteId, StringComparison.Ordinal)
                && string.Equals(boundRoute.RouteVersion, preparedRoute.RouteVersion, StringComparison.Ordinal)
                && string.Equals(boundRoute.WaypointSequenceSha256, preparedRoute.WaypointSequenceSha256, StringComparison.Ordinal)
                && boundRoute.WaypointCount == preparedRoute.Waypoints.Count;
            if (!bindCheck.RouteParity || !fourFieldMatch)
            {
                lock (_gate) { BindingFailureCount++; }
                string mismatch = !bindCheck.RouteParity ? bindCheck.FailureReason : "SESSION_BINDING_FOUR_FIELD_MISMATCH";
                return RollbackTx(tx, snapshot.SnapshotTick, "ROUTE_PARITY_MISMATCH:" + mismatch, posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
            }
            tx.RouteParity = true;
            tx.State = AuthorityHandoffState.NEURAL_ROUTE_STARTED;
            tx.StepTrace.Add("12_NEURAL_PREPARED_ROUTE_STARTED");

            // Passo 13: Promover reserva CREATED -> ACTIVE
            if (!SpotReservations.Registry.TryActivate(snapshot.RuntimeRoundInstanceId, snapshot.NeuralSpot, snapshot.BotSlot, snapshot.SnapshotTick))
            {
                return RollbackTx(tx, snapshot.SnapshotTick, "RESERVATION_ACTIVATION_FAILED", posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
            }
            tx.StepTrace.Add("13_RESERVATION_ACTIVATED");

            // Passo 14: COMMIT
            TrSingleActiveGrantState committedGrant;
            lock (_gate)
            {
                int maxAllowed = Math.Clamp(MaxBotsPerRoundConfigured, 1, 2);
                int roundTotal = _grantsByRoundAndSlot.Values.Count(g => g.RuntimeRoundInstanceId == snapshot.RuntimeRoundInstanceId);
                bool slotAlreadyGranted = _grantsByRoundAndSlot.ContainsKey((snapshot.RuntimeRoundInstanceId, snapshot.BotSlot));
                if (slotAlreadyGranted || roundTotal >= maxAllowed)
                {
                    return RollbackTx(tx, snapshot.SnapshotTick, "ROUND_ALREADY_GRANTED_RACE", posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
                }
                CommittedGrantCount++;
                tx.State = AuthorityHandoffState.COMMITTED;
                tx.StepTrace.Add("14_COMMITTED");

                committedGrant = new TrSingleActiveGrantState
                {
                    RunId = snapshot.RunId,
                    RuntimeRoundInstanceId = snapshot.RuntimeRoundInstanceId,
                    ScoreRoundId = snapshot.ScoreRoundId,
                    Team = "TR",
                    BotSlot = snapshot.BotSlot,
                    PlayerPseudonym = snapshot.PlayerPseudonym,
                    TransactionId = txId,
                    PositioningLeaseId = posLeaseId,
                    ReservationId = createdReservation.ReservationId,
                    TransactionState = AuthorityHandoffState.COMMITTED,
                    FrozenSnapshot = snapshot,
                    FrozenPreparedRoute = preparedRoute,
                    BoundRoute = boundRoute,
                    FallbackSnapshot = fallbackSnapshot,
                    GrantedTick = snapshot.SnapshotTick,
                    RouteStartTick = snapshot.SnapshotTick
                };
                _grantsByRoundAndSlot[(snapshot.RuntimeRoundInstanceId, snapshot.BotSlot)] = committedGrant;
                _grantsByRound.TryAdd(snapshot.RuntimeRoundInstanceId, committedGrant);
            }

            SharedCoordinator.UpsertActiveTarget(new SharedTeamActiveTarget
            {
                RuntimeRoundInstanceId = snapshot.RuntimeRoundInstanceId,
                BotSlot = snapshot.BotSlot,
                Team = "TR",
                ControllerType = "NEURAL",
                SpotId = snapshot.NeuralSpot,
                Sector = snapshot.NeuralSector,
                Role = snapshot.ProjectedRole.ToString(),
                RouteId = preparedRoute.RouteId,
                RouteHash = preparedRoute.WaypointSequenceSha256,
                ObjectiveRevision = snapshot.PlanRevision,
                C4Revision = snapshot.BombRevision,
                UpdatedTick = snapshot.SnapshotTick,
                ActiveRouteWaypoints = preparedRoute.Waypoints,
            });

            Emit(BuildBaseEvent("TR_AUTHORITY_GRANT_COMMITTED", snapshot, txId, AuthorityHandoffState.COMMITTED, snapshot.SnapshotTick) with
            {
                LeaseId = posLeaseId,
                ReservationId = createdReservation.ReservationId,
                ReservationState = nameof(NeuralSpotReservationState.ACTIVE),
                TicksWithoutMovementOwner = tx.TicksWithoutMovementOwner,
                MillisecondsWithoutMovementOwner = FiniteTelemetryNumber.NormalizeDouble(tx.MillisecondsWithoutMovementOwner),
                OverlappingMovementOwners = tx.OverlappingMovementOwners,
                InitialNavDistance = FiniteTelemetryNumber.NormalizeDouble(snapshot.InitialNavDistance),
                HandoffSteps = tx.StepTrace.ToArray()
            });

            return tx;
        }
        catch (Exception ex)
        {
            return RollbackTx(tx, snapshot.SnapshotTick, $"HANDOFF_EXCEPTION:{ex.GetType().Name}", posLeaseAcquired, reservationCreated, movLeaseAcquired, utilityReleased, backend);
        }
    }

    /// <summary>FASE G: Avalia todos os gatilhos de fallback pos-grant de forma fail-closed.</summary>
    public TrSinglePostGrantDecision EvaluatePostGrantTrigger(TrSingleActiveGrantState grant, TrSinglePostGrantObservation obs)
    {
        if (grant == null || grant.TerminalReleased)
            return new TrSinglePostGrantDecision(false, string.Empty, string.Empty);

        if (obs.KillSwitchActive || KillSwitchTripped)
            return new TrSinglePostGrantDecision(true, "KILL_SWITCH_TRIGGERED", "kill_switch");
        if (!obs.BotAlive)
            return new TrSinglePostGrantDecision(true, "BOT_DEAD", "bot_alive");
        if (obs.RoundEnded)
            return new TrSinglePostGrantDecision(true, "ROUND_END", "round_ended");

        // Gate fail-closed C4/Objetivo pos-grant (revisao de bomba, bombsite, carrier, plant intent, Dropped, Unknown)
        var objEval = TrC4ObjectiveGate.EvaluateRevalidation(
            grant.FrozenSnapshot,
            obs.CurrentObjectiveSnapshot,
            obs.CurrentDecodedStateName);
        if (objEval.Blocked)
            return new TrSinglePostGrantDecision(true, objEval.PrimaryReason, "c4_objective_context");

        if (obs.HasContact)
            return new TrSinglePostGrantDecision(true, "CONTACT_DETECTED", "contact");
        if (obs.TookDamageNow)
            return new TrSinglePostGrantDecision(true, "DAMAGE_TAKEN", "damage");
        if (obs.InCombatNow)
            return new TrSinglePostGrantDecision(true, "IN_COMBAT", "in_combat");
        if (obs.HostileUtilityNow)
            return new TrSinglePostGrantDecision(true, "HOSTILE_UTILITY_THREAT", "hostile_utility");

        if (obs.CurrentPlanRevision > grant.FrozenSnapshot.PlanRevision)
            return new TrSinglePostGrantDecision(true, "PLAN_REVISION_CHANGED", "plan_revision");

        if (obs.UtilitySectorObserved
            && grant.FrozenSnapshot.UtilitySectorCanonical != CanonicalSector.Unknown
            && CanonicalSectorNormalizer.EvaluateSectorChange(
                obs.CurrentUtilitySectorCanonical,
                grant.FrozenSnapshot.UtilitySectorCanonical).IsDynamicContextUnknown)
        {
            return new TrSinglePostGrantDecision(true, "PLAN_REVISION_CHANGED", "utility_sector");
        }

        if (obs.CurrentRoleRevision > grant.FrozenSnapshot.RoleRevision
            || !PositioningV3TrRoleContract.IsAuthorized(obs.CurrentProjectedRole))
        {
            return new TrSinglePostGrantDecision(true, "ROLE_REVISION_CHANGED", "role_revision");
        }

        if (!obs.RouteValidNow || !obs.EntryValidNow)
            return new TrSinglePostGrantDecision(true, "ROUTE_OR_ENTRY_INVALIDATED", "route_valid");

        // Ocupacao externa persistente auditavel — NUNCA dispara por auto-ocupacao (SELF_OCCUPANCY_IGNORED).
        // Marco 2B.10.24E + 2B.10.24H:
        // - Reserva/target externo ou evidencia incompleta bloqueiam imediatamente.
        // - Quando OwnerPhysicalDistanceToTarget e stale ou nao-finita, permanece estritamente fail-closed (15t).
        // - Quando proprietario entrou na zona final (<= 135u), volta a politica normal (15t).
        // - OccupancyOccupantLeaving tem precedencia sobre persistence >= 96 ate saida/perda/reversao/teto 160t.
        // - Se ocupante parar (<100 u/s) ou voltar, reverte imediatamente ao limite normal (15t).
        if (obs.OccupancyClassification != SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED
            && PositioningV3RuntimeOccupancyEvaluator.IsExternalConflict(obs.OccupancyClassification)
            && obs.OccupancyOccupantSlot >= 0
            && obs.OccupancyOccupantSlot != grant.BotSlot
            && double.IsFinite(obs.OccupancyDistanceUnits)
            && obs.OccupancyDistanceUnits >= 0.0
            && obs.OccupancyDistanceUnits <= ExternalOccupancyRadiusUnits)
        {
            bool isReservedOrTarget = obs.OccupancyClassification is SpotOccupancyClassification.EXTERNAL_RESERVED_CONFLICT
                or SpotOccupancyClassification.EXTERNAL_TARGET_CONFLICT;
            if (isReservedOrTarget || !obs.OccupancyEvidenceComplete)
            {
                return new TrSinglePostGrantDecision(true, "SPOT_OCCUPIED", "spot_occupied");
            }

            bool ownerDistMissingOrInvalid = obs.OwnerDistanceStale || !double.IsFinite(obs.OwnerPhysicalDistanceToTarget);
            bool ownerDistProvided = !ownerDistMissingOrInvalid && obs.OwnerPhysicalDistanceToTarget >= 0.0;
            bool ownerInFinalApproach = ownerDistProvided && obs.OwnerPhysicalDistanceToTarget <= DestinationRadiusUnits;

            if (ownerDistMissingOrInvalid || ownerInFinalApproach)
            {
                if (obs.OccupancyPersistenceTicks >= ExternalOccupancyPersistenceTicks)
                {
                    return new TrSinglePostGrantDecision(true, "SPOT_OCCUPIED", "spot_occupied");
                }
            }
            else if (obs.OccupancyOccupantLeaving && obs.OccupancyOccupantFastTransit
                && (ownerDistProvided || obs.OccupancyDistanceUnits > CoreStationaryOccupancyRadiusUnits))
            {
                if (obs.OccupancyPersistenceTicks >= MaxTransientOccupancyOverrideTicks)
                {
                    return new TrSinglePostGrantDecision(true, "SPOT_OCCUPIED", "spot_occupied");
                }
            }
            else if (obs.OccupancyOccupantFastTransit)
            {
                int requiredPersistence = ownerDistProvided
                    ? TransientCrossingPersistenceTicks
                    : (obs.OccupancyDistanceUnits > CoreStationaryOccupancyRadiusUnits
                        ? TransientOccupancyCausalWindowTicks
                        : ExternalOccupancyPersistenceTicks);
                if (obs.OccupancyPersistenceTicks >= requiredPersistence)
                {
                    return new TrSinglePostGrantDecision(true, "SPOT_OCCUPIED", "spot_occupied");
                }
            }
            else if (obs.OccupancyPersistenceTicks >= ExternalOccupancyPersistenceTicks)
            {
                return new TrSinglePostGrantDecision(true, "SPOT_OCCUPIED", "spot_occupied");
            }
        }

        if (obs.MovementPossibleNow && obs.ElapsedAuthoritySeconds >= RouteTimeoutSeconds)
            return new TrSinglePostGrantDecision(true, "ROUTE_TIMEOUT", "route_timeout");
        if (obs.QueueTimeoutCritical)
            return new TrSinglePostGrantDecision(true, "QUEUE_TIMEOUT", "queue_state");
        if (obs.PortalInconsistent)
            return new TrSinglePostGrantDecision(true, "PORTAL_INCONSISTENT", "portal_state");

        return new TrSinglePostGrantDecision(false, string.Empty, string.Empty);
    }

    public bool RecordNeuralDwellStarted(
        string runId,
        long runtimeRoundId,
        int tick,
        RouteExecutionTelemetrySnapshot? routeSnapshot = null)
    {
        TrSingleActiveGrantState? grant;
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

        Emit(BuildBaseEvent("TR_DESTINATION_DWELL_STARTED", grant.FrozenSnapshot, grant.TransactionId, AuthorityHandoffState.COMMITTED, tick) with
        {
            LeaseId = grant.PositioningLeaseId,
            ReservationId = grant.ReservationId,
            ReservationState = nameof(NeuralSpotReservationState.ACTIVE),
            PhysicalDistanceToTarget = FiniteTelemetryNumber.NormalizeDouble(routeSnapshot?.PhysicalDistanceToTarget),
            RemainingNavDistance = FiniteTelemetryNumber.NormalizeDouble(routeSnapshot?.RemainingNavDistance),
            SpeedAtTarget = FiniteTelemetryNumber.NormalizeFloat(routeSnapshot?.SpeedAtTarget),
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
        TrSingleActiveGrantState? grant;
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

        Emit(BuildBaseEvent("TR_DESTINATION_DWELL_RESET", grant.FrozenSnapshot, grant.TransactionId, AuthorityHandoffState.COMMITTED, tick) with
        {
            LeaseId = grant.PositioningLeaseId,
            ReservationId = grant.ReservationId,
            ReservationState = nameof(NeuralSpotReservationState.ACTIVE),
            FallbackReason = resetReason,
            PhysicalDistanceToTarget = FiniteTelemetryNumber.NormalizeDouble(physDist),
            SpeedAtTarget = FiniteTelemetryNumber.NormalizeFloat(speed),
            DwellStarted = false,
            DwellCompleted = false,
            DwellDurationSeconds = 0.0
        });
        return true;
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
        bool sessionIsFinished = true)
    {
        TrSingleActiveGrantState? grant;
        string mismatch = string.Empty;
        lock (_gate)
        {
            bool found = Math.Clamp(MaxBotsPerRoundConfigured, 1, 2) > 1
                ? _grantsByRoundAndSlot.TryGetValue((runtimeRoundId, sessionSlot), out grant)
                : _grantsByRound.TryGetValue(runtimeRoundId, out grant);
            if (!found || grant == null)
                mismatch = "NO_GRANT_FOR_RUNTIME_ROUND";
            else if (grant.TerminalReleased || grant.TransactionState != AuthorityHandoffState.COMMITTED)
                mismatch = grant.TerminalReleased ? "GRANT_ALREADY_RELEASED" : $"GRANT_NOT_COMMITTED:{grant.TransactionState}";
            else if (!isNeuralRedirectSession)
                mismatch = "NON_NEURAL_SESSION_IGNORED";
            else if (sessionSlot != grant.BotSlot)
                mismatch = $"SLOT_MISMATCH:session={sessionSlot}_grant={grant.BotSlot}";
            else if (sessionScoreRoundId != grant.ScoreRoundId)
                mismatch = $"ROUND_MISMATCH:session={sessionScoreRoundId}_grant={grant.ScoreRoundId}";
            else if (!string.Equals(sessionDestination, grant.FrozenSnapshot.NeuralSpot, StringComparison.OrdinalIgnoreCase))
                mismatch = $"DESTINATION_MISMATCH:session={sessionDestination}_grant={grant.FrozenSnapshot.NeuralSpot}";

            if (!string.IsNullOrEmpty(mismatch) && grant != null)
                grant.IgnoredUncorrelatedTerminalEvents++;
        }

        if (!string.IsNullOrEmpty(mismatch))
        {
            Emit(new TrSingleAuthorityTelemetryEvent
            {
                EventType = "TR_UNCORRELATED_TERMINAL_EVENT_IGNORED",
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundId,
                ScoreRoundId = sessionScoreRoundId,
                BotSlot = sessionSlot,
                NeuralSpot = sessionDestination ?? string.Empty,
                FallbackReason = $"{eventType}:{mismatch}",
                ReleaseTick = tick
            });
            return TerminalRouteCandidateOutcome.IgnoredUncorrelated;
        }

        bool isCompletedCandidate = string.Equals(eventType, "COMPLETED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, "ROUTE_PATH_COMPLETED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(eventType, "DESTINATION_REACHED", StringComparison.OrdinalIgnoreCase);

        if (isCompletedCandidate)
        {
            bool withinPhysicalTol = physicalDistanceToTarget >= 0.0 && physicalDistanceToTarget <= DestinationRadiusUnits;
            bool speedCompatible = speedAtTarget <= PreRegisteredMaxDwellSpeedUnitsPerSec;
            double dwellElapsedSec = routeSnapshot?.DwellDurationSeconds ?? grant!.DwellDurationSeconds;

            if (!grant!.DwellStarted && withinPhysicalTol && speedCompatible && !sessionIsFinished)
            {
                RecordNeuralDwellStarted(runId, runtimeRoundId, tick, routeSnapshot);
            }

            bool readyToEmitReached = grant.DwellStarted
                && dwellCompleted
                && dwellElapsedSec >= DestinationDwellSeconds
                && withinPhysicalTol
                && speedCompatible;

            if (!readyToEmitReached)
            {
                if (sessionIsFinished)
                {
                    // Sessao finalizou prematuramente sem dwell completo -> fallback imediato (nunca concede destination reached)
                    ExecuteImmediateFallbackForSlot(
                        runId,
                        runtimeRoundId,
                        grant.BotSlot,
                        tick,
                        "DWELL_INCOMPLETE_ON_TERMINAL",
                        backend,
                        isDestinationReached: false,
                        routeSnapshot: routeSnapshot,
                        triggerField: "dwell_completed");
                    return TerminalRouteCandidateOutcome.FallbackExecuted;
                }
                return TerminalRouteCandidateOutcome.PathCompletedWaitingDwell;
            }

            var reachedSnap = (routeSnapshot ?? new RouteExecutionTelemetrySnapshot()) with
            {
                PhysicalDistanceToTarget = physicalDistanceToTarget,
                SpeedAtTarget = speedAtTarget,
                PhysicalToleranceReached = true,
                FinalWaypointReached = true,
                DwellStarted = true,
                DwellCompleted = true,
                DwellDurationSeconds = Math.Max(dwellElapsedSec, DestinationDwellSeconds),
                DestinationEventObserved = true,
                ProgressRatio = 1.0
            };

            ExecuteImmediateFallbackForSlot(
                runId,
                runtimeRoundId,
                grant.BotSlot,
                tick,
                string.IsNullOrWhiteSpace(concreteReason) ? "ROUTE_COMPLETED" : concreteReason,
                backend,
                isDestinationReached: true,
                routeSnapshot: reachedSnap,
                triggerField: "dwell_completed");
            return TerminalRouteCandidateOutcome.DestinationReachedAndReleased;
        }

        ExecuteImmediateFallbackForSlot(
            runId,
            runtimeRoundId,
            grant!.BotSlot,
            tick,
            concreteReason,
            backend,
            isDestinationReached: false,
            routeSnapshot: routeSnapshot,
            triggerField: triggerField ?? "executor_terminal");
        return TerminalRouteCandidateOutcome.FallbackExecuted;
    }

    public bool ExecuteImmediateFallback(
        string runId,
        long runtimeRoundId,
        int tick,
        string reason,
        IAuthorityHandoffBackend backend,
        bool isDestinationReached = false,
        RouteExecutionTelemetrySnapshot? routeSnapshot = null,
        string? triggerField = null)
    {
        var active = GetActiveGrant(runtimeRoundId);
        if (active == null) return false;
        return ExecuteImmediateFallbackForSlot(
            runId, runtimeRoundId, active.BotSlot, tick, reason, backend,
            isDestinationReached, routeSnapshot, triggerField);
    }

    public bool ExecuteImmediateFallbackForSlot(
        string runId,
        long runtimeRoundId,
        int botSlot,
        int tick,
        string reason,
        IAuthorityHandoffBackend backend,
        bool isDestinationReached = false,
        RouteExecutionTelemetrySnapshot? routeSnapshot = null,
        string? triggerField = null)
    {
        string concreteReason = isDestinationReached
            ? (string.IsNullOrWhiteSpace(reason) ? "ROUTE_COMPLETED" : reason)
            : (string.IsNullOrWhiteSpace(reason) ? "TR_FALLBACK_UNSPECIFIED" : reason);

        TrSingleActiveGrantState? grant;
        lock (_gate)
        {
            if (!_grantsByRoundAndSlot.TryGetValue((runtimeRoundId, botSlot), out grant) || grant.TerminalReleased)
                return false;

            grant.TerminalReleased = true;
            grant.TerminalEventEmittedCount++;
            grant.LeaseReleaseInvocationCount++;
            grant.UtilityRestorationInvocationCount++;

            if (isDestinationReached)
            {
                grant.DestinationReached = true;
                grant.DwellStarted = true;
                grant.DwellCompleted = true;
                grant.FinalWaypointReached |= routeSnapshot?.FinalWaypointReached ?? true;
                grant.PhysicalToleranceReached |= routeSnapshot?.PhysicalToleranceReached ?? true;
                grant.DwellDurationSeconds = routeSnapshot?.DwellDurationSeconds ?? DestinationDwellSeconds;
                grant.TerminalOutcomeType = "TR_DESTINATION_REACHED";
                DestinationReachedCount++;
            }
            else
            {
                grant.TerminalOutcomeType = "TR_AUTHORITY_FALLBACK";
                grant.FallbackExecutedCount++;
                FallbackExecutedCount++;
            }

            _terminalReleasedSlots.Add((runtimeRoundId, botSlot));
            if (Math.Clamp(MaxBotsPerRoundConfigured, 1, 2) == 1)
            {
                _terminalReleasedRounds.Add(runtimeRoundId);
            }
        }

        SharedCoordinator.ClearActiveTarget(runtimeRoundId, grant.BotSlot);
        SpotReservations.Release(
            runtimeRoundId,
            grant.FrozenSnapshot.NeuralSpot,
            grant.BotSlot,
            tick,
            isDestinationReached ? "DESTINATION_REACHED" : "FALLBACK:" + concreteReason);

        backend.ReleasePositioningAndNeuralMovementLease(
            runId, runtimeRoundId, grant.ScoreRoundId, grant.BotSlot, tick, concreteReason);

        var (restOutcome, utilRestored) = RestoreUtility(grant.FallbackSnapshot, tick, backend, concreteReason);
        lock (_gate)
        {
            if (!isDestinationReached)
            {
                if (utilRestored) FallbackRestorationSuccessCount++;
                else FallbackRestorationFailureCount++;
            }
        }

        double elapsedAuthMs = Math.Round(Math.Max(0.0, (tick - grant.GrantedTick) * (1000.0 / 64.0)), 2);
        var snap = routeSnapshot ?? new RouteExecutionTelemetrySnapshot
        {
            RouteStartTick = grant.RouteStartTick,
            InitialNavDistance = grant.FrozenSnapshot.InitialNavDistance,
            DwellStarted = grant.DwellStarted,
            DwellCompleted = grant.DwellCompleted,
            DwellDurationSeconds = grant.DwellDurationSeconds,
            PhysicalToleranceReached = grant.PhysicalToleranceReached,
            FinalWaypointReached = grant.FinalWaypointReached
        };

        if (isDestinationReached)
        {
            Emit(BuildBaseEvent("TR_DESTINATION_REACHED", grant.FrozenSnapshot, grant.TransactionId, AuthorityHandoffState.COMMITTED, tick) with
            {
                LeaseId = grant.PositioningLeaseId,
                ReservationId = grant.ReservationId,
                ReservationState = nameof(NeuralSpotReservationState.RELEASED),
                ReleaseTick = tick,
                ElapsedAuthorityMs = FiniteTelemetryNumber.NormalizeDouble(elapsedAuthMs),
                FallbackReason = concreteReason,
                FallbackTriggerField = triggerField ?? "dwell_completed",
                RestorationOutcome = restOutcome,
                UtilityRestored = utilRestored,
                Readiness = "READY_ON_SPOT",
                ArrivalStatus = string.IsNullOrWhiteSpace(snap.ArrivalStatus) ? "ON_TIME" : snap.ArrivalStatus,
                DetourRatio = FiniteTelemetryNumber.NormalizeDouble(snap.DetourRatio),
                OfficialDetour = snap.DetourRatio >= 0.0 ? FiniteTelemetryNumber.NormalizeDouble(snap.DetourRatio) : null,
                TraveledAtArrival = snap.TraveledAtArrival,
                MovementDuringDwell = snap.MovementDuringDwell,
                TotalPhysicalMovement = snap.TotalPhysicalMovement,
                DwellResetCount = snap.DwellResetCount,
                InitialNavDistance = FiniteTelemetryNumber.NormalizeDouble(snap.InitialNavDistance >= 0 ? snap.InitialNavDistance : grant.FrozenSnapshot.InitialNavDistance),
                RemainingNavDistance = FiniteTelemetryNumber.NormalizeDouble(snap.RemainingNavDistance),
                PhysicalDistanceToTarget = FiniteTelemetryNumber.NormalizeDouble(snap.PhysicalDistanceToTarget),
                SpeedAtTarget = FiniteTelemetryNumber.NormalizeFloat(snap.SpeedAtTarget),
                FinalWaypointReached = snap.FinalWaypointReached || grant.FinalWaypointReached,
                PhysicalToleranceReached = snap.PhysicalToleranceReached || grant.PhysicalToleranceReached,
                DwellStarted = true,
                DwellCompleted = true,
                DwellDurationSeconds = FiniteTelemetryNumber.NormalizeDouble(Math.Max(snap.DwellDurationSeconds, grant.DwellDurationSeconds)),
                ResidueCount = ActiveGrantCount + LiveReservationCount(runtimeRoundId)
            });
        }
        else
        {
            bool isOccupied = string.Equals(concreteReason, "SPOT_OCCUPIED", StringComparison.OrdinalIgnoreCase);
            bool isTimeout = string.Equals(concreteReason, "ROUTE_TIMEOUT", StringComparison.OrdinalIgnoreCase);
            bool isQueueTimeout = string.Equals(concreteReason, "QUEUE_TIMEOUT", StringComparison.OrdinalIgnoreCase);
            Emit(BuildBaseEvent("TR_AUTHORITY_FALLBACK", grant.FrozenSnapshot, grant.TransactionId, AuthorityHandoffState.COMMITTED, tick) with
            {
                LeaseId = grant.PositioningLeaseId,
                ReservationId = grant.ReservationId,
                ReservationState = nameof(NeuralSpotReservationState.RELEASED),
                ReleaseTick = tick,
                ElapsedAuthorityMs = FiniteTelemetryNumber.NormalizeDouble(elapsedAuthMs),
                FallbackReason = concreteReason,
                FallbackTriggerField = triggerField ?? snap.FallbackTriggerField,
                RestorationOutcome = restOutcome,
                UtilityRestored = utilRestored,
                Readiness = "FALLBACK_TO_UTILITY",
                ArrivalStatus = snap.ArrivalStatus,
                DetourRatio = FiniteTelemetryNumber.NormalizeDouble(snap.DetourRatio),
                TraveledAtArrival = snap.TraveledAtArrival,
                MovementDuringDwell = snap.MovementDuringDwell,
                TotalPhysicalMovement = snap.TotalPhysicalMovement,
                DwellResetCount = snap.DwellResetCount,
                InitialNavDistance = FiniteTelemetryNumber.NormalizeDouble(snap.InitialNavDistance >= 0 ? snap.InitialNavDistance : grant.FrozenSnapshot.InitialNavDistance),
                RemainingNavDistance = FiniteTelemetryNumber.NormalizeDouble(snap.RemainingNavDistance),
                PhysicalDistanceToTarget = FiniteTelemetryNumber.NormalizeDouble(snap.PhysicalDistanceToTarget),
                SpeedAtTarget = FiniteTelemetryNumber.NormalizeFloat(snap.SpeedAtTarget),
                FinalWaypointReached = snap.FinalWaypointReached,
                PhysicalToleranceReached = snap.PhysicalToleranceReached,
                DwellStarted = grant.DwellStarted || snap.DwellStarted,
                DwellCompleted = grant.DwellCompleted || snap.DwellCompleted,
                DwellDurationSeconds = FiniteTelemetryNumber.NormalizeDouble(snap.DwellDurationSeconds > 0 ? snap.DwellDurationSeconds : grant.DwellDurationSeconds),
                RouteTimeout = isTimeout || snap.RouteTimeout,
                QueueTimeout = isQueueTimeout,
                OccupancyClassification = isOccupied || !string.IsNullOrEmpty(snap.OccupancyDecision)
                    ? (string.IsNullOrEmpty(snap.OccupancyDecision) ? nameof(SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY) : snap.OccupancyDecision)
                    : string.Empty,
                OccupancyReason = snap.OccupancyReason,
                OccupancyOwnerSlot = snap.OccupancyOwnerSlot,
                OccupancyOccupantSlot = snap.OccupancyOccupantSlot,
                OccupancyDistanceUnits = FiniteTelemetryNumber.NormalizeDouble(snap.OccupancyDistanceUnits),
                OccupancyPersistenceTicks = snap.OccupancyPersistenceTicks,
                OccupancyEvidenceComplete = snap.OccupancyEvidenceComplete,
                ResidueCount = ActiveGrantCount + LiveReservationCount(runtimeRoundId)
            });
        }

        Emit(BuildBaseEvent("TR_AUTHORITY_RELEASED", grant.FrozenSnapshot, grant.TransactionId, AuthorityHandoffState.COMMITTED, tick) with
        {
            LeaseId = grant.PositioningLeaseId,
            ReservationId = grant.ReservationId,
            ReservationState = nameof(NeuralSpotReservationState.RELEASED),
            ReleaseTick = tick,
            ElapsedAuthorityMs = FiniteTelemetryNumber.NormalizeDouble(elapsedAuthMs),
            FallbackReason = concreteReason,
            RestorationOutcome = restOutcome,
            UtilityRestored = utilRestored,
            ResidueCount = ActiveGrantCount + LiveReservationCount(runtimeRoundId)
        });

        return utilRestored;
    }

    public void CloseAllLeasesOnRoundEnd(string runId, long runtimeRoundId, int tick, IAuthorityHandoffBackend backend)
    {
        var activeGrants = GetActiveGrantsForRound(runtimeRoundId);
        foreach (var g in activeGrants)
        {
            ExecuteImmediateFallbackForSlot(
                runId,
                runtimeRoundId,
                g.BotSlot,
                tick,
                "ROUND_END",
                backend,
                isDestinationReached: false,
                routeSnapshot: new RouteExecutionTelemetrySnapshot { RoundEnded = true, RouteValid = true },
                triggerField: "round_ended");
        }
        SharedCoordinator.ResetRound(runtimeRoundId, tick, "ROUND_END");
        SpotReservations.ClearRound(runtimeRoundId);
    }

    public void TripKillSwitch(string runId, long runtimeRoundId, int tick, string reason, IAuthorityHandoffBackend backend)
    {
        KillSwitchTripped = true;
        if (runtimeRoundId > 0)
        {
            var activeGrants = GetActiveGrantsForRound(runtimeRoundId);
            foreach (var g in activeGrants)
            {
                ExecuteImmediateFallbackForSlot(
                    runId,
                    runtimeRoundId,
                    g.BotSlot,
                    tick,
                    string.IsNullOrWhiteSpace(reason) ? "KILL_SWITCH_TRIPPED" : reason,
                    backend,
                    isDestinationReached: false,
                    routeSnapshot: new RouteExecutionTelemetrySnapshot { RouteValid = true },
                    triggerField: "kill_switch");
            }
            SharedCoordinator.ResetRound(runtimeRoundId, tick, "KILL_SWITCH_TRIPPED");
            SpotReservations.ClearRound(runtimeRoundId);
        }
        Emit(new TrSingleAuthorityTelemetryEvent
        {
            EventType = "TR_AUTHORITY_KILL_SWITCH_TRIPPED",
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundId,
            ReleaseTick = tick,
            FallbackReason = string.IsNullOrWhiteSpace(reason) ? "KILL_SWITCH_TRIPPED" : reason
        });
    }

    /// <summary>
    /// Registra auditoria causal quando um candidato TR nao recebe grant no ciclo.
    /// Tambem garante visibilidade do funil (role, C4, rota, entrada, safe_redirect, distribuicao).
    /// Nunca lanca excecao nem interrompe o lote se a serializacao de telemetria falhar.
    /// </summary>
    public bool EmitCycleRejectionAudit(
        TrCausalPreHandoffSnapshot snapshot,
        string rejectionReason,
        int tick)
    {
        string reason = string.IsNullOrWhiteSpace(rejectionReason) ? "TR_PRECONDITION_FAILED" : rejectionReason;
        return Emit(BuildBaseEvent("TR_AUTHORITY_REJECTED", snapshot, string.Empty, AuthorityHandoffState.FAILED_CLOSED, tick) with
        {
            FallbackReason = reason,
            WrongSide = string.Equals(reason, "CT_FORBIDDEN_IN_TR_SINGLE", StringComparison.Ordinal)
        });
    }

    private bool EmitBatchSummary(
        string runId,
        long runtimeRoundInstanceId,
        int scoreRoundId,
        int tick,
        TrCandidateBatchReport report) =>
        Emit(new TrSingleAuthorityTelemetryEvent
        {
            EventType = "TR_CANDIDATE_BATCH_SUMMARY",
            RunId = runId ?? string.Empty,
            RuntimeRoundInstanceId = runtimeRoundInstanceId,
            ScoreRoundId = scoreRoundId,
            Team = "TR",
            GrantTick = tick,
            BudgetMarginStatus = FiniteTelemetryNumber.StatusNotApplicable,
            CandidatesCollected = report.CandidatesCollected,
            CandidatesEvaluated = report.CandidatesEvaluated,
            CandidatesRejected = report.CandidatesRejected,
            CandidatesRemainingAfterRejection = report.CandidatesRemainingAfterRejection,
            WinningCandidateSlot = report.WinningCandidateSlot,
            BatchCompleted = report.BatchCompleted,
            BatchAbortReason = report.BatchAbortReason,
            TelemetryErrors = report.TelemetryErrors,
            GrantAttempted = report.GrantAttempted,
            GrantCommitted = report.GrantCommitted
        });

    /// <summary>
    /// MACROFASE 2B.10.19.1 — FASE C: Processa integralmente o lote de candidatos TR no ciclo,
    /// garantindo que nenhum candidato inicial rejeitado ou com falha de telemetria impeca
    /// a avaliacao e possivel grant de um candidato posterior elegivel.
    /// </summary>
    public TrCandidateBatchReport ProcessCandidateBatch(
        string runId,
        long runtimeRoundInstanceId,
        int scoreRoundId,
        int tick,
        IReadOnlyList<TrCandidateBatchItem> candidates,
        IAuthorityHandoffBackend backend,
        bool roundEnded,
        bool globalContextUnsafe,
        Func<TrCandidateBatchItem, TrSingleHandoffTransaction?> executeGrant,
        string team = "TR")
    {
        int collected = candidates?.Count ?? 0;

        int maxBotsInRound = Math.Clamp(MaxBotsPerRoundConfigured, 1, 2);
        int grantsAlreadyInRound = CountGrantsInRound(runtimeRoundInstanceId);
        string? earlyAbortReason = null;
        if (KillSwitchTripped)
            earlyAbortReason = "KILL_SWITCH_ACTIVE";
        else if (roundEnded)
            earlyAbortReason = "ROUND_ENDED";
        else if (globalContextUnsafe)
            earlyAbortReason = "GLOBAL_CONTEXT_UNSAFE";
        else if (grantsAlreadyInRound >= maxBotsInRound)
            earlyAbortReason = "ROUND_ALREADY_GRANTED";

        if (earlyAbortReason != null)
        {
            lock (_gate) { CompletedBatchCount++; }
            var abortReport = new TrCandidateBatchReport(
                CandidatesCollected: collected,
                CandidatesEvaluated: 0,
                CandidatesRejected: 0,
                CandidatesRemainingAfterRejection: 0,
                WinningCandidateSlot: null,
                BatchCompleted: true,
                BatchAbortReason: earlyAbortReason,
                TelemetryErrors: 0,
                GrantAttempted: false,
                GrantCommitted: false,
                Winner: null,
                Transaction: null);
            EmitBatchSummary(runId, runtimeRoundInstanceId, scoreRoundId, tick, abortReport);
            return abortReport;
        }

        var evaluations = new List<TrCandidateBatchEvaluation>(collected);
        int evaluated = 0;
        if (candidates != null)
        {
            foreach (var cand in candidates)
            {
                evaluated++;
                var canonEval = EvaluateCanonicalEligibility(
                    team: team,
                    snapshot: cand.Snapshot,
                    v3Pred: cand.V3Pred,
                    rerank: cand.RerankReport,
                    objectiveSnapshot: cand.ObjectiveSnapshot,
                    safeRedirect: cand.SafeRedirect,
                    roleCompatible: cand.RoleCompatible,
                    spotOccupied: cand.SpotOccupied,
                    routeParity: cand.RouteParity?.RouteParity ?? false,
                    spotReachable: cand.SpotReachable,
                    planStable: cand.PlanStable,
                    roleStable: cand.RoleStable,
                    backend: backend);
                var enrichedCand = cand with { Snapshot = cand.Snapshot with { CanonicalEligibility = canonEval } };
                string? rej = canonEval.Eligible ? null : canonEval.PrimaryRejectionReason;
                if (cand.PreparedRoute == null && cand.Snapshot.RouteRebind is { } rebind)
                    rej = rebind.Decision;
                if (rej == null && enrichedCand.PreparedRoute == null)
                    rej = "TR_PREPARED_ROUTE_MISSING_OR_INVALID";

                evaluations.Add(new TrCandidateBatchEvaluation(enrichedCand, rej));
            }
        }

        var eligible = evaluations
            .Where(e => e.RejectionReason == null && e.Item.PreparedRoute != null)
            .ToList();

        var orderedEligible = eligible
            .OrderByDescending(e => e.Item.Snapshot.JointMargin)
            .ThenByDescending(e => e.Item.Snapshot.SpotConfidence)
            .ThenBy(e => e.Item.Snapshot.BotSlot)
            .ToList();

        int remainingBudget = Math.Max(0, maxBotsInRound - grantsAlreadyInRound);
        var selectedWinners = new List<TrCandidateBatchEvaluation>();
        var selectedSlots = new HashSet<int>();
        var claimedSpotsInBatch = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var ev in orderedEligible)
        {
            if (selectedWinners.Count >= remainingBudget) break;
            string spotId = ev.Item.Snapshot.NeuralSpot;
            if (claimedSpotsInBatch.Contains(spotId)) continue;

            var coordCheck = SharedCoordinator.EvaluatePreCommit(
                runtimeRoundInstanceId,
                ev.Item.Snapshot.BotSlot,
                spotId,
                knownPersistentOccupancy: ev.Item.SpotOccupied,
                candidateWaypoints: ev.Item.PreparedRoute?.Waypoints);
            if (!coordCheck.Allowed) continue;

            selectedWinners.Add(ev);
            selectedSlots.Add(ev.Item.Snapshot.BotSlot);
            claimedSpotsInBatch.Add(spotId);
        }

        var winnerEval = selectedWinners.FirstOrDefault();

        int rejectedCount = evaluations.Count(e => e.RejectionReason != null);
        int remainingAfterRejection = eligible.Count;
        int telemetryErrors = 0;

        foreach (var ev in evaluations)
        {
            if (selectedSlots.Contains(ev.Item.Snapshot.BotSlot))
                continue;
            string auditReason = ev.RejectionReason ?? "LOST_BY_CANDIDATE_ORDER";
            if (!EmitCycleRejectionAudit(ev.Item.Snapshot, auditReason, tick))
            {
                telemetryErrors++;
            }
        }

        bool grantAttempted = false;
        bool grantCommitted = false;
        TrSingleHandoffTransaction? tx = null;
        foreach (var w in selectedWinners)
        {
            grantAttempted = true;
            var curTx = executeGrant(w.Item);
            if (tx == null) tx = curTx;
            if (curTx?.State == AuthorityHandoffState.COMMITTED)
            {
                grantCommitted = true;
            }
            if (string.Equals(curTx?.FailureReason, "TELEMETRY_EVIDENCE_SERIALIZATION_FAILED", StringComparison.Ordinal))
            {
                telemetryErrors++;
            }
        }

        bool batchCompleted = evaluated == collected;
        lock (_gate)
        {
            if (batchCompleted) CompletedBatchCount++;
            else IncompleteBatchCount++;
        }

        var report = new TrCandidateBatchReport(
            CandidatesCollected: collected,
            CandidatesEvaluated: evaluated,
            CandidatesRejected: rejectedCount,
            CandidatesRemainingAfterRejection: remainingAfterRejection,
            WinningCandidateSlot: winnerEval?.Item.Snapshot.BotSlot,
            BatchCompleted: batchCompleted,
            BatchAbortReason: string.Empty,
            TelemetryErrors: telemetryErrors,
            GrantAttempted: grantAttempted,
            GrantCommitted: grantCommitted,
            Winner: winnerEval?.Item,
            Transaction: tx);

        if (collected > 0)
        {
            EmitBatchSummary(runId, runtimeRoundInstanceId, scoreRoundId, tick, report);
        }

        return report;
    }

    private static string? ValidatePreparedRouteAndEntry(
        PreparedNeuralRoute? preparedRoute,
        DiagnosticRouteParityResult? routeParity,
        float botPosX,
        float botPosY,
        float botPosZ)
    {
        if (preparedRoute == null || !preparedRoute.IsValidForBinding)
            return "TR_PREPARED_ROUTE_MISSING_OR_INVALID";
        if (preparedRoute.SegmentCertification == null
            || !preparedRoute.SegmentCertification.AllCertified
            || !preparedRoute.SegmentCertification.FinalSegmentCertified)
            return "TR_ROUTE_NOT_CERTIFIED";
        if (preparedRoute.EntryCertification == null || !preparedRoute.EntryCertification.Executable)
            return "TR_ENTRY_SEGMENT_NOT_CERTIFIED";
        if (routeParity == null || !routeParity.RouteParity)
            return "TR_ROUTE_PARITY_FAILED:" + (routeParity?.FailureReason ?? "MISSING");

        if (preparedRoute.EntryCertification.GrantPosition != null && preparedRoute.EntryCertification.GrantPosition.Length >= 3)
        {
            double dx = botPosX - preparedRoute.EntryCertification.GrantPosition[0];
            double dy = botPosY - preparedRoute.EntryCertification.GrantPosition[1];
            double dz = botPosZ - preparedRoute.EntryCertification.GrantPosition[2];
            double drift = Math.Sqrt(dx * dx + dy * dy + dz * dz);
            if (drift > GrantEntryStartDriftToleranceUnits)
                return $"TR_ENTRY_START_DRIFT:{drift:F1}>{GrantEntryStartDriftToleranceUnits:F1}";
        }
        return null;
    }

    private TrSingleHandoffTransaction FailClosedBeforeTransaction(
        string txId,
        TrCausalPreHandoffSnapshot snapshot,
        UtilityFallbackSnapshot fallbackSnapshot,
        PreparedNeuralRoute? preparedRoute,
        DiagnosticRouteParityResult? routeParity,
        string reason)
    {
        var tx = new TrSingleHandoffTransaction
        {
            TransactionId = txId,
            RuntimeRoundInstanceId = snapshot.RuntimeRoundInstanceId,
            ScoreRoundId = snapshot.ScoreRoundId,
            BotSlot = snapshot.BotSlot,
            PlayerPseudonym = snapshot.PlayerPseudonym,
            Team = "TR",
            FrozenSpotId = snapshot.NeuralSpot,
            FrozenSpotIndex = snapshot.NeuralSpotIndex,
            FrozenSector = snapshot.NeuralSector,
            State = AuthorityHandoffState.FAILED_CLOSED,
            FrozenSnapshot = snapshot,
            FallbackSnapshot = fallbackSnapshot,
            FrozenPreparedRoute = preparedRoute,
            RouteParity = routeParity?.RouteParity ?? false,
            FailureReason = reason
        };

        Emit(BuildBaseEvent("TR_AUTHORITY_REJECTED", snapshot, txId, AuthorityHandoffState.FAILED_CLOSED, snapshot.SnapshotTick) with
        {
            FallbackReason = reason,
            WrongSide = string.Equals(reason, "CT_FORBIDDEN_IN_TR_SINGLE", StringComparison.Ordinal)
        });
        return tx;
    }

    private TrSingleHandoffTransaction RollbackTx(
        TrSingleHandoffTransaction tx,
        int tick,
        string reason,
        bool posLeaseAcquired,
        bool reservationCreated,
        bool movLeaseAcquired,
        bool utilityReleased,
        IAuthorityHandoffBackend backend)
    {
        tx.State = AuthorityHandoffState.ROLLED_BACK;
        tx.FailureReason = reason;
        tx.StepTrace.Add("ROLLBACK:" + reason);
        lock (_gate) { RolledBackHandoffCount++; }

        if (reservationCreated)
        {
            SpotReservations.Release(
                tx.RuntimeRoundInstanceId,
                tx.FrozenSpotId,
                tx.BotSlot,
                tick,
                "ROLLBACK:" + reason);
        }

        if (posLeaseAcquired || movLeaseAcquired)
        {
            backend.ReleasePositioningAndNeuralMovementLease(
                tx.FrozenSnapshot.RunId,
                tx.RuntimeRoundInstanceId,
                tx.ScoreRoundId,
                tx.BotSlot,
                tick,
                "ROLLBACK:" + reason);
        }

        if (utilityReleased)
        {
            var (restOutcome, restored) = RestoreUtility(tx.FallbackSnapshot, tick, backend, reason);
            tx.RestorationOutcome = restOutcome;
            tx.UtilityRestored = restored;
        }
        else
        {
            tx.RestorationOutcome = "UTILITY_NEVER_RELEASED_STILL_ACTIVE";
            tx.UtilityRestored = true;
        }

        Emit(BuildBaseEvent("TR_AUTHORITY_HANDOFF_ROLLED_BACK", tx.FrozenSnapshot, tx.TransactionId, AuthorityHandoffState.ROLLED_BACK, tick) with
        {
            LeaseId = tx.PositioningLeaseId,
            ReservationId = tx.ReservationId,
            ReservationState = reservationCreated ? nameof(NeuralSpotReservationState.ROLLED_BACK) : string.Empty,
            ReleaseTick = tick,
            FallbackReason = reason,
            RestorationOutcome = tx.RestorationOutcome,
            UtilityRestored = tx.UtilityRestored,
            OverlappingMovementOwners = tx.OverlappingMovementOwners,
            ResidueCount = ActiveGrantCount + LiveReservationCount(tx.RuntimeRoundInstanceId),
            HandoffSteps = tx.StepTrace.ToArray()
        });

        return tx;
    }

    private static (string Outcome, bool Restored) RestoreUtility(
        UtilityFallbackSnapshot fallbackSnapshot,
        int tick,
        IAuthorityHandoffBackend backend,
        string triggerReason)
    {
        if (fallbackSnapshot.RouteCanResumeSafely && backend.ResumeUtilityRoute(fallbackSnapshot, tick, out string resumeOut))
        {
            return (string.IsNullOrWhiteSpace(resumeOut) ? "UTILITY_ROUTE_RESUMED" : resumeOut, true);
        }
        if (backend.ReplanUtilityFromCurrentPosition(fallbackSnapshot, tick, out string replanOut))
        {
            return (string.IsNullOrWhiteSpace(replanOut) ? "UTILITY_ROUTE_REPLANNED" : replanOut, true);
        }
        bool benignTermination = triggerReason.StartsWith("BOT_DEAD", StringComparison.OrdinalIgnoreCase)
            || triggerReason.StartsWith("ROUND_END", StringComparison.OrdinalIgnoreCase);
        return (benignTermination ? "TERMINAL_NO_UTILITY_NEEDED" : "UTILITY_FALLBACK_FAILED", benignTermination);
    }

    private bool EmitLifecycle(
        string eventType,
        TrCausalPreHandoffSnapshot s,
        string txId,
        AuthorityHandoffState state,
        int tick) =>
        Emit(BuildBaseEvent(eventType, s, txId, state, tick));

    private static TrSingleAuthorityTelemetryEvent BuildBaseEvent(
        string eventType,
        TrCausalPreHandoffSnapshot s,
        string txId,
        AuthorityHandoffState state,
        int tick)
    {
        bool hasPreparedRoute = !string.IsNullOrWhiteSpace(s.RouteId)
            && !string.Equals(s.BudgetMarginStatus, FiniteTelemetryNumber.StatusRouteNotPrepared, StringComparison.Ordinal);
        var (normBudget, autoStatus) = FiniteTelemetryNumber.NormalizeBudgetMargin(s.BudgetMarginMs, hasPreparedRoute);
        string effStatus = !string.IsNullOrWhiteSpace(s.BudgetMarginStatus)
            ? (normBudget.HasValue
                ? FiniteTelemetryNumber.StatusFinite
                : (s.BudgetMarginStatus == FiniteTelemetryNumber.StatusRouteNotPrepared
                   || s.BudgetMarginStatus == FiniteTelemetryNumber.StatusNotApplicable
                   || s.BudgetMarginStatus == FiniteTelemetryNumber.StatusUnavailable
                    ? s.BudgetMarginStatus
                    : autoStatus))
            : autoStatus;

        var ce = s.CanonicalEligibility;
        return new()
        {
            EventType = eventType,
            RunId = s.RunId,
            RuntimeRoundInstanceId = s.RuntimeRoundInstanceId,
            ScoreRoundId = s.ScoreRoundId,
            TransactionId = txId,
            HandoffState = state.ToString(),
            Team = "TR",
            BotSlot = s.BotSlot,
            PlayerPseudonym = s.PlayerPseudonym,
            RawRole = s.RawRole,
            ProjectedRole = s.ProjectedRole.ToString(),
            UtilitySector = s.UtilitySector,
            UtilitySpot = s.UtilitySpot,
            NeuralSpot = s.NeuralSpot,
            NeuralSpotIndex = s.NeuralSpotIndex,
            NeuralSector = s.NeuralSector,
            RouteId = s.RouteId,
            RouteHash = s.RouteHash,
            RouteRebind = s.RouteRebind,
            RouteCertified = s.RouteCertified,
            EntryCertified = s.EntryCertified,
            RouteParity = s.RouteParity,
            StateConfidence = FiniteTelemetryNumber.NormalizeFloat(s.StateConfidence),
            SectorConfidence = FiniteTelemetryNumber.NormalizeFloat(s.SectorConfidence),
            SpotConfidence = FiniteTelemetryNumber.NormalizeFloat(s.SpotConfidence),
            JointMargin = FiniteTelemetryNumber.NormalizeFloat(s.JointMargin),
            StabilityCount = s.StabilityCount,
            SafeRedirectStatus = s.SafeRedirectStatus.ToString(),
            TeamDistributionApproved = s.TeamDistributionApproved,
            C4CarrierSlot = s.C4CarrierSlot,
            IsCandidateCarrier = s.IsCandidateCarrier,
            BombState = s.BombState.ToString(),
            PlantIntent = s.PlantIntent,
            TargetBombsite = s.TargetBombsite,
            BombRevision = s.BombRevision,
            ObjectiveAuthorityOwnerSlot = s.ObjectiveAuthorityOwnerSlot,
            PlanRevision = s.PlanRevision,
            RoleRevision = s.RoleRevision,
            BudgetMarginMs = normBudget,
            BudgetMarginStatus = effStatus,
            GrantTick = tick,
            ReservationTeam = PositioningV3TrReservationScope.Team,
            CanonicalEligible = ce?.Eligible ?? false,
            CanonicalPrimaryRejectionReason = ce?.PrimaryRejectionReason ?? string.Empty,
            CanonicalAllRejectionReasons = ce?.AllRejectionReasons ?? Array.Empty<string>(),
            StateConfidencePassed = ce?.StateConfidencePassed ?? false,
            SectorConfidencePassed = ce?.SectorConfidencePassed ?? false,
            SpotConfidencePassed = ce?.SpotConfidencePassed ?? false,
            JointMarginPassed = ce?.JointMarginPassed ?? false,
            StabilityPassed = ce?.StabilityPassed ?? false,
            RolePassed = ce?.RolePassed ?? false,
            C4Passed = ce?.C4Passed ?? false,
            ObjectivePassed = ce?.ObjectivePassed ?? false,
            RoutePassed = ce?.RoutePassed ?? false,
            EntryPassed = ce?.EntryPassed ?? false,
            SafeRedirectPassed = ce?.SafeRedirectPassed ?? false,
            TeamDistributionPassed = ce?.TeamDistributionPassed ?? false,
            BudgetPassed = ce?.BudgetPassed ?? false,
            AttemptedRank = s.AttemptedRank,
            SelectedRank = s.SelectedRank,
            Rank1RejectionReason = s.Rank1RejectionReason,
            CandidateSpot = s.NeuralSpot,
            CandidateRouteId = s.RouteId,
            CandidateRouteHash = s.RouteHash,
            EntryCertificateHash = s.EntryCertificateHash,
            Gates14 = s.Gates14,
            PairLevel = s.PairLevel,
            PartnerSlot = s.PartnerSlot,
            PartnerSpot = s.PartnerSpot,
            SnapshotHash = s.SnapshotHash,
            AimQualityStatus = string.IsNullOrWhiteSpace(s.AimQualityStatus) ? "AIM_QUALITY_NOT_INSTRUMENTED" : s.AimQualityStatus
        };
    }

    private bool Emit(TrSingleAuthorityTelemetryEvent ev)
    {
        bool ok;
        lock (_gate)
        {
            if (_logger != null)
            {
                ok = _logger.TryEnqueue(ev, out _);
            }
            else
            {
                ok = FiniteTelemetryNumber.TryValidateFiniteDto(ev, out _);
            }

            if (ok)
            {
                _recordedEvents.Add(ev);
            }
            else
            {
                TelemetrySerializationErrorCount++;
            }
        }
        return ok;
    }
}
