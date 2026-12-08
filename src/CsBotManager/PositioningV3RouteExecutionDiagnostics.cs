using System;
using System.Collections.Generic;

namespace CsBotManager;

public enum FallbackRootCauseCategory
{
    LEGITIMATE_COMBAT_FALLBACK,
    LEGITIMATE_DAMAGE_FALLBACK,
    LEGITIMATE_PLAN_CHANGE,
    LEGITIMATE_ROLE_CHANGE,
    LEGITIMATE_ROUND_END,
    SPOT_BECAME_OCCUPIED,
    ROUTE_INVALIDATED,
    QUEUE_OR_PORTAL_BLOCK,
    RECOVERY_TRIGGERED,
    TIMEOUT,
    PREMATURE_FALLBACK_DEFECT,
    DESTINATION_EVENT_MISSING,
    UNKNOWN
}

public enum ShutdownClassificationCategory
{
    ORCHESTRATOR_EXPECTED_TERMINATION,
    TELEMETRY_FLUSH_DEFECT,
    ROUND_END_HOOK_MISSING,
    PROCESS_CRASH,
    UNKNOWN
}

public sealed record CommitTriggerSnapshot
{
    public bool ContactAtGrant { get; init; }
    public bool DamageAtGrant { get; init; }
    public int DamageTickAtGrant { get; init; } = -1;
    public bool HostileUtilityAtGrant { get; init; }
    public int HostileUtilityTickAtGrant { get; init; } = -1;
    public bool CombatAtGrant { get; init; }
    public int PlanRevisionAtGrant { get; init; }
    public int RoleRevisionAtGrant { get; init; }
    public string RoleAtGrant { get; init; } = string.Empty;
    public bool OccupiedAtGrant { get; init; }
    public int FreezeEndTick { get; init; } = -1;
    public double ExpectedRouteDurationMs { get; init; }
    public double RoundTimeRemainingMs { get; init; }
    public double AvailableRouteTimeMs { get; init; }
    public double InitialNavDistance { get; init; } = -1.0;
    public float TargetX { get; init; }
    public float TargetY { get; init; }
    public float TargetZ { get; init; }
    public int TotalWaypoints { get; init; }
    public string UtilitySectorRaw { get; init; } = string.Empty;
    public CanonicalSector UtilitySectorCanonical { get; init; } = CanonicalSector.Unknown;
    public string FrozenUtilitySectorRaw { get; init; } = string.Empty;
    public CanonicalSector FrozenUtilitySectorCanonical { get; init; } = CanonicalSector.Unknown;
}

public sealed record PostGrantTriggerObservation
{
    public int Tick { get; init; }
    public bool HasContact { get; init; }
    public int LastDamageTick { get; init; } = -1;
    public bool TookDamageNow { get; init; }
    public int LastHostileUtilityTick { get; init; } = -1;
    public bool HostileUtilityNow { get; init; }
    public bool InCombatNow { get; init; }
    public int CurrentPlanRevision { get; init; }
    public string CurrentUtilitySector { get; init; } = string.Empty;
    public string CurrentUtilitySectorRaw { get; init; } = string.Empty;
    public CanonicalSector CurrentUtilitySectorCanonical { get; init; } = CanonicalSector.Unknown;
    public bool UtilitySectorObserved { get; init; }
    public int CurrentRoleRevision { get; init; }
    public string CurrentRole { get; init; } = string.Empty;
    public bool FrozenSpotOccupiedNow { get; init; }
    /// <summary>Classificacao de ocupacao por persistencia (Marco 2B.10.17.7 §FASE F). Default nao altera comportamento legado.</summary>
    public SpotOccupancyState SpotOccupancy { get; init; } = SpotOccupancyState.None;
    /// <summary>Decisao explicita de propriedade de ocupacao (Marco 2B.10.17.8). Default preserva o legado.</summary>
    public SpotOccupancyDecision OccupancyDecision { get; init; } = SpotOccupancyDecision.NO_OCCUPANT;
    public string OccupancyReason { get; init; } = string.Empty;
    public int OccupancyOwnerSlot { get; init; } = -1;
    public int OccupancyOccupantSlot { get; init; } = -1;
    public int OccupancyPersistenceTicks { get; init; }
    public double OccupancyOwnerDistanceUnits { get; init; } = -1.0;
    /// <summary>Classificacao completa de ocupacao do tick (Marco 2B.10.17.9 §FASE B).</summary>
    public SpotOccupancyClassification OccupancyClassification { get; init; } = SpotOccupancyClassification.NO_EXTERNAL_OCCUPANT;
    public bool OccupancyEvidenceComplete { get; init; }
    public int OccupancySnapshotLiveSlots { get; init; }
    public int OccupancySnapshotUnknownSlots { get; init; }
    public bool FrozenSpotReachableNow { get; init; } = true;
    public bool RecoveryTriggeredPostGrant { get; init; }
    public bool QueueTimeoutCritical { get; init; }
    public bool PortalInconsistent { get; init; }
    public bool KillSwitchActive { get; init; }
    public bool BotAlive { get; init; } = true;
    public bool RoundEnded { get; init; }
    public double ElapsedAuthoritySeconds { get; init; }
    public bool DwellStarted { get; init; }
    public bool LocalRecoveryActive { get; init; }
    public LocalRecoveryState LocalRecoveryState { get; init; } = LocalRecoveryState.NOT_STARTED;
    public int LocalRecoveryStartTick { get; init; } = -1;
    public double LocalRecoveryActiveDurationMs { get; init; }
    public int PostRecoveryBlockedDurationMs { get; init; }
    public RecoveryDetourEvaluation? LocalRecoveryDetourEvaluation { get; init; }
    public bool LocalRecoveryMainRouteProgressProven { get; init; }
}

public sealed record PostGrantTriggerDecision(
    bool ShouldFallback,
    string Reason,
    string TriggerField,
    FallbackRootCauseCategory Category);

public sealed record RouteExecutionTelemetrySnapshot
{
    public double? TraveledAtArrival { get; init; }
    public double? MovementDuringDwell { get; init; }
    public double? TotalPhysicalMovement { get; init; }
    public int? DwellResetCount { get; init; }
    public int RouteStartTick { get; init; } = -1;
    public float PosX { get; init; }
    public float PosY { get; init; }
    public float PosZ { get; init; }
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
    public string PortalState { get; init; } = "NONE";
    public string QueueState { get; init; } = "NONE";
    public string RecoveryState { get; init; } = "INACTIVE";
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
    public double TraveledDistance { get; init; }
    public double ExpectedDistance { get; init; }
    public string FallbackTriggerField { get; init; } = string.Empty;
    public int PreRecoveryBlockedDurationMs { get; init; }
    public double RecoveryActiveDurationMs { get; init; }
    public int PostRecoveryBlockedDurationMs { get; init; }
    public string LocalRecoveryStateName { get; init; } = nameof(LocalRecoveryState.NOT_STARTED);
    public double RecoveryDetourRatio { get; init; } = -1.0;
    public double ExpectedRecoveryNavDistance { get; init; } = -1.0;
    public double ActualRecoveryDistance { get; init; } = -1.0;

    // ---- Evidencia de ocupacao pos-grant (Marco 2B.10.17.9 §FASE C) ----
    public string OccupancyDecision { get; init; } = string.Empty;
    public string OccupancyReason { get; init; } = string.Empty;
    public int OccupancyOwnerSlot { get; init; } = -1;
    public int OccupancyOccupantSlot { get; init; } = -1;
    public float OccupancyOccupantX { get; init; }
    public float OccupancyOccupantY { get; init; }
    public float OccupancyOccupantZ { get; init; }
    public string OccupancyPositionSource { get; init; } = string.Empty;
    public double OccupancyDistanceUnits { get; init; } = -1.0;
    public long OccupancyFirstSeenTick { get; init; } = -1;
    public long OccupancyCurrentTick { get; init; } = -1;
    public int OccupancyPersistenceTicks { get; init; }
    public string OccupancyOccupantTargetSpot { get; init; } = string.Empty;
    public string OccupancyOccupantReservationSpot { get; init; } = string.Empty;
    public string OccupancyOccupantController { get; init; } = string.Empty;
    public int OccupancySnapshotLiveSlots { get; init; }
    public int OccupancySnapshotPositionedSlots { get; init; }
    public int OccupancySnapshotUnknownSlots { get; init; }
    public bool OccupancyEvidenceComplete { get; init; }

    /// <summary>Copia o snapshot anexando a evidencia de ocupacao do tick (Marco 2B.10.17.9 §FASE C).</summary>
    public RouteExecutionTelemetrySnapshot WithOccupancy(RuntimeOccupancyDecision? decision)
    {
        if (decision == null) return this;
        return this with
        {
            OccupancyDecision = decision.Classification.ToString(),
            OccupancyReason = decision.Reason,
            OccupancyOwnerSlot = decision.OwnerSlot,
            OccupancyOccupantSlot = decision.OccupantSlot,
            OccupancyOccupantX = decision.OccupantX,
            OccupancyOccupantY = decision.OccupantY,
            OccupancyOccupantZ = decision.OccupantZ,
            OccupancyPositionSource = decision.PositionSourceLabel,
            OccupancyDistanceUnits = decision.DistanceUnits,
            OccupancyFirstSeenTick = decision.FirstSeenTick,
            OccupancyCurrentTick = decision.CurrentTick,
            OccupancyPersistenceTicks = decision.PersistenceTicks,
            OccupancyOccupantTargetSpot = decision.OccupantTargetSpot,
            OccupancyOccupantReservationSpot = decision.OccupantReservationSpot,
            OccupancyOccupantController = decision.OccupantControllerId,
            OccupancySnapshotLiveSlots = decision.LiveSlotCount,
            OccupancySnapshotPositionedSlots = decision.PositionedSlotCount,
            OccupancySnapshotUnknownSlots = decision.UnknownSlotCount,
            OccupancyEvidenceComplete = decision.EvidenceComplete
        };
    }
}

public sealed record CtSingleRunMetricsInput
{
    public bool RunStarted { get; init; }
    public bool MatchCompleted { get; init; }
    public bool RoundsExact { get; init; }
    public bool MaxOneGrantPerRound { get; init; }
    public int WrongSideCount { get; init; }
    public int WrongSectorCount { get; init; }
    public int UnsupportedStateCount { get; init; }
    public int MismatchCount { get; init; }
    public int OutsideCanaryMaskCount { get; init; }
    public int UnsafeRedirectCount { get; init; }
    public int OverlapCount { get; init; }
    public int MaxTicksWithoutOwner { get; init; }
    public int AccountingResidue { get; init; }
    public int UnauthorizedOverwrites { get; init; }
    public int FallbackFailedCount { get; init; }
    public bool AllGrantsClosedAtEnd { get; init; }

    public int CommittedGrants { get; init; }
    public int DistinctGrantRounds { get; init; }
    public int MinGrantsRequired { get; init; } = 1;
    public int DestinationReachedCount { get; init; }
    public int ReadinessEvaluatedCount { get; init; }
    public int ReadinessReadyCount { get; init; }
    public double? OnTimeRate { get; init; }
    public double? MeanDetour { get; init; }
    public int RouteAbortCount { get; init; }
    public int QueueTimeoutCount { get; init; }
    public int UnknownFallbackCount { get; init; }
    public int PrematureFallbackCount { get; init; }
    public ShutdownClassificationCategory ShutdownClassification { get; init; } = ShutdownClassificationCategory.ORCHESTRATOR_EXPECTED_TERMINATION;
}

public sealed record CtSingleGateEvaluationResult
{
    public bool SafetyGatesPassed { get; init; }
    public bool ExecutionGatesPassed { get; init; }
    public bool OverallPassed { get; init; }
    public string Verdict { get; init; } = string.Empty;
    public IReadOnlyList<string> MissingExecutionMetrics { get; init; } = Array.Empty<string>();
    public IReadOnlyDictionary<string, bool> SafetyGates { get; init; } = new Dictionary<string, bool>();
    public IReadOnlyDictionary<string, bool> ExecutionGates { get; init; } = new Dictionary<string, bool>();
}

public static class PositioningV3CtSingleGateEvaluator
{
    public const double MinDestinationReachedRate = 0.80;
    public const double RequiredReadinessRate = 1.00;
    public const double MinOnTimeRate = 0.70;
    public const double MaxMeanDetour = 1.20;
    public const double MaxRouteAbortRate = 0.10;
    public const double MaxQueueTimeoutRate = 0.10;

    public static PostGrantTriggerDecision EvaluatePostGrantTrigger(
        PositioningV3ActiveGrantState grant,
        PostGrantTriggerObservation obs)
    {
        if (grant == null) throw new ArgumentNullException(nameof(grant));
        if (obs == null) throw new ArgumentNullException(nameof(obs));

        if (obs.KillSwitchActive)
        {
            return new(true, "KILL_SWITCH", "kill_switch", FallbackRootCauseCategory.LEGITIMATE_PLAN_CHANGE);
        }
        if (!obs.BotAlive)
        {
            return new(true, "DEATH", "bot_alive", FallbackRootCauseCategory.LEGITIMATE_COMBAT_FALLBACK);
        }
        if (obs.RoundEnded)
        {
            return new(true, "ROUND_END", "round_ended", FallbackRootCauseCategory.LEGITIMATE_ROUND_END);
        }

        // Eventos anteriores ou no proprio tick de commit nao podem derrubar o grant como "mudanca pos-grant"
        bool postGrantTick = obs.Tick > grant.GrantedTick;

        if (postGrantTick && obs.HasContact && !grant.CommitSnapshot.ContactAtGrant)
        {
            return new(true, "CONTACT", "contact", FallbackRootCauseCategory.LEGITIMATE_COMBAT_FALLBACK);
        }

        bool damageAfterGrant = obs.LastDamageTick > grant.GrantedTick
            || (postGrantTick && obs.TookDamageNow && !grant.CommitSnapshot.DamageAtGrant);
        if (damageAfterGrant)
        {
            return new(true, "DAMAGE", "damage", FallbackRootCauseCategory.LEGITIMATE_DAMAGE_FALLBACK);
        }

        bool hostileUtilAfterGrant = obs.LastHostileUtilityTick > grant.GrantedTick
            || (postGrantTick && obs.HostileUtilityNow && !grant.CommitSnapshot.HostileUtilityAtGrant);
        if (hostileUtilAfterGrant)
        {
            return new(true, "HOSTILE_UTILITY", "hostile_utility", FallbackRootCauseCategory.LEGITIMATE_DAMAGE_FALLBACK);
        }

        if (postGrantTick && obs.InCombatNow && !grant.CommitSnapshot.CombatAtGrant)
        {
            return new(true, "COMBAT", "in_combat", FallbackRootCauseCategory.LEGITIMATE_COMBAT_FALLBACK);
        }

        bool planRevChanged = obs.CurrentPlanRevision > grant.CommitSnapshot.PlanRevisionAtGrant;
        bool sectorInputProvided = obs.UtilitySectorObserved
            || obs.CurrentUtilitySectorCanonical != CanonicalSector.Unknown
            || !string.IsNullOrWhiteSpace(obs.CurrentUtilitySector)
            || !string.IsNullOrWhiteSpace(obs.CurrentUtilitySectorRaw);
        if (sectorInputProvided)
        {
            CanonicalSector curCanon = obs.CurrentUtilitySectorCanonical != CanonicalSector.Unknown
                ? obs.CurrentUtilitySectorCanonical
                : CanonicalSectorNormalizer.Normalize(!string.IsNullOrWhiteSpace(obs.CurrentUtilitySectorRaw)
                    ? obs.CurrentUtilitySectorRaw
                    : obs.CurrentUtilitySector);
            CanonicalSector frozenCanon = grant.FrozenUtilitySectorCanonical != CanonicalSector.Unknown
                ? grant.FrozenUtilitySectorCanonical
                : CanonicalSectorNormalizer.Normalize(grant.FrozenUtilitySector);
            var secEval = CanonicalSectorNormalizer.EvaluateSectorChange(curCanon, frozenCanon);
            if (secEval.IsDynamicContextUnknown)
            {
                return new(true, "DYNAMIC_CONTEXT_UNKNOWN", "canonical_utility_sector", FallbackRootCauseCategory.ROUTE_INVALIDATED);
            }
            if (secEval.SectorChanged)
            {
                return new(true, "PLAN_CHANGED", "canonical_utility_sector", FallbackRootCauseCategory.LEGITIMATE_PLAN_CHANGE);
            }
        }
        if (planRevChanged)
        {
            return new(true, "PLAN_CHANGED", "plan_revision", FallbackRootCauseCategory.LEGITIMATE_PLAN_CHANGE);
        }

        bool roleRevChanged = obs.CurrentRoleRevision > grant.CommitSnapshot.RoleRevisionAtGrant;
        bool roleChanged = !string.IsNullOrWhiteSpace(obs.CurrentRole)
            && !string.IsNullOrWhiteSpace(grant.CommitSnapshot.RoleAtGrant)
            && !string.Equals(obs.CurrentRole, grant.CommitSnapshot.RoleAtGrant, StringComparison.OrdinalIgnoreCase);
        if (roleRevChanged || roleChanged)
        {
            return new(true, "ROLE_CHANGED", "role_revision", FallbackRootCauseCategory.LEGITIMATE_ROLE_CHANGE);
        }

        // Marco 2B.10.17.9 §FASE B: contexto de ocupacao incompleto nunca pode ser rotulado
        // SPOT_OCCUPIED. Quando algum slot vivo do time nao tem posicao materializada, o
        // fallback sai com razao propria e evidencia explicita.
        if (postGrantTick
            && obs.OccupancyClassification == SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN
            && !grant.CommitSnapshot.OccupiedAtGrant)
        {
            return new(true, "OCCUPANCY_CONTEXT_UNKNOWN", "occupancy_context_unknown",
                FallbackRootCauseCategory.ROUTE_INVALIDATED);
        }

        // SPOT_OCCUPIED exige classificacao de conflito externo completa (nunca auto-ocupacao,
        // nunca passagem transitoria, nunca posicao desconhecida). Quando o produtor nao
        // informa classificacao (valor default), a decisao legada por identidade permanece
        // autoritativa para nao alterar o comportamento de consumidores anteriores.
        bool occupancyIsExternalConflict = obs.OccupancyClassification != SpotOccupancyClassification.NO_EXTERNAL_OCCUPANT
            ? PositioningV3RuntimeOccupancyEvaluator.IsSpotOccupiedReason(obs.OccupancyClassification)
            : PositioningV3OccupancyOwnership.IsConflict(obs.OccupancyDecision);
        if (postGrantTick && obs.FrozenSpotOccupiedNow && !grant.CommitSnapshot.OccupiedAtGrant
            && occupancyIsExternalConflict
            && obs.SpotOccupancy is not SpotOccupancyState.TransientPassThrough
            && obs.SpotOccupancy is not SpotOccupancyState.OwnReservationOnly)
        {
            return new(true, "SPOT_OCCUPIED", "spot_occupied", FallbackRootCauseCategory.SPOT_BECAME_OCCUPIED);
        }

        if (!obs.FrozenSpotReachableNow)
        {
            return new(true, "PATH_INVALID", "route_valid", FallbackRootCauseCategory.ROUTE_INVALIDATED);
        }

        if (obs.PortalInconsistent)
        {
            return new(true, "PORTAL_INCONSISTENT", "portal_state", FallbackRootCauseCategory.QUEUE_OR_PORTAL_BLOCK);
        }

        if (obs.QueueTimeoutCritical)
        {
            return new(true, "QUEUE_TIMEOUT", "queue_state", FallbackRootCauseCategory.QUEUE_OR_PORTAL_BLOCK);
        }

        if (obs.LocalRecoveryActive || grant.LocalRecoveryActive)
        {
            LocalRecoveryState activeState = obs.LocalRecoveryState != LocalRecoveryState.NOT_STARTED
                ? obs.LocalRecoveryState
                : grant.LocalRecoveryState;
            if (activeState == LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE ||
                activeState == LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS)
            {
                double activeDurationMs = obs.LocalRecoveryActiveDurationMs > 0.0
                    ? obs.LocalRecoveryActiveDurationMs
                    : (grant.LocalRecoveryStartTick >= 0 && obs.Tick >= grant.LocalRecoveryStartTick
                        ? Math.Round((obs.Tick - grant.LocalRecoveryStartTick) * (1000.0 / 64.0), 2)
                        : grant.RecoveryActiveDurationMs);
                RecoveryDetourEvaluation detourEval = obs.LocalRecoveryDetourEvaluation
                    ?? new RecoveryDetourEvaluation(
                        true,
                        0.0,
                        grant.ExpectedRecoveryNavDistance > 0 ? grant.ExpectedRecoveryNavDistance : 1.0,
                        grant.RecoveryDetourRatio >= 0 ? grant.RecoveryDetourRatio : 0.0,
                        string.Empty);

                var recEval = PositioningV3LocalRecoveryPolicy.EvaluateActiveRecoveryProgress(
                    activeState,
                    activeDurationMs,
                    detourEval,
                    obs.LocalRecoveryMainRouteProgressProven,
                    obs.PostRecoveryBlockedDurationMs);

                if (!recEval.ShouldContinue && !recEval.Completed)
                {
                    return new(
                        true,
                        string.IsNullOrWhiteSpace(recEval.FailureReason) ? "NEURAL_RECOVERY_UNSAFE" : recEval.FailureReason,
                        string.IsNullOrWhiteSpace(recEval.TriggerField) ? "recovery_state" : recEval.TriggerField,
                        FallbackRootCauseCategory.RECOVERY_TRIGGERED);
                }
            }
        }
        else if (postGrantTick && obs.RecoveryTriggeredPostGrant)
        {
            return new(true, "RECOVERY", "recovery_state", FallbackRootCauseCategory.RECOVERY_TRIGGERED);
        }

        if (!obs.DwellStarted && obs.ElapsedAuthoritySeconds > PositioningV3CtSingleAuthorityCoordinator.RouteTimeoutSeconds)
        {
            return new(true, "ROUTE_TIMEOUT", "route_timeout", FallbackRootCauseCategory.TIMEOUT);
        }

        return new(false, string.Empty, string.Empty, FallbackRootCauseCategory.UNKNOWN);
    }

    public static FallbackRootCauseCategory ClassifyFallbackReason(
        string? reason,
        string? triggerField,
        RouteExecutionTelemetrySnapshot? routeSnapshot,
        bool isDestinationReached,
        bool postGrantPlanRevisionChanged = true,
        bool postGrantRoleRevisionChanged = true)
    {
        if (isDestinationReached)
        {
            return FallbackRootCauseCategory.LEGITIMATE_ROUND_END;
        }

        if (routeSnapshot != null
            && (routeSnapshot.FinalWaypointReached || routeSnapshot.PhysicalToleranceReached)
            && routeSnapshot.DwellCompleted
            && !routeSnapshot.DestinationEventObserved)
        {
            return FallbackRootCauseCategory.DESTINATION_EVENT_MISSING;
        }

        if (string.IsNullOrWhiteSpace(reason))
        {
            return FallbackRootCauseCategory.UNKNOWN;
        }

        string r = reason.Trim().ToUpperInvariant();
        if (r == "UNKNOWN" || r == "UNSPECIFIED" || r == "NONE")
        {
            return FallbackRootCauseCategory.UNKNOWN;
        }

        if (r.Contains("UTILITY_PLAN_CHANGED", StringComparison.Ordinal) || r == "CANARY_ABORTED:UTILITY_PLAN_CHANGED")
        {
            return postGrantPlanRevisionChanged
                ? FallbackRootCauseCategory.LEGITIMATE_PLAN_CHANGE
                : FallbackRootCauseCategory.PREMATURE_FALLBACK_DEFECT;
        }

        if (r.Contains("ROLE_IMMUTABLE", StringComparison.Ordinal) || r == "ROLE_CHANGED")
        {
            return postGrantRoleRevisionChanged
                ? FallbackRootCauseCategory.LEGITIMATE_ROLE_CHANGE
                : FallbackRootCauseCategory.PREMATURE_FALLBACK_DEFECT;
        }

        if (r.Contains("PLAN_CHANGED", StringComparison.Ordinal) || r.Contains("SECTOR_IMMUTABLE", StringComparison.Ordinal) || r.Contains("KILL_SWITCH", StringComparison.Ordinal))
        {
            return FallbackRootCauseCategory.LEGITIMATE_PLAN_CHANGE;
        }

        if (r.Contains("COMBAT", StringComparison.Ordinal) || r.Contains("CONTACT", StringComparison.Ordinal) || r == "DEATH" || r == "PLAYER_DEATH")
        {
            return FallbackRootCauseCategory.LEGITIMATE_COMBAT_FALLBACK;
        }

        if (r.Contains("DAMAGE", StringComparison.Ordinal) || r.Contains("HOSTILE_UTILITY", StringComparison.Ordinal))
        {
            return FallbackRootCauseCategory.LEGITIMATE_DAMAGE_FALLBACK;
        }

        if (r.Contains("ROUND_END", StringComparison.Ordinal) || r.Contains("CAPTURE_ENDED", StringComparison.Ordinal) || r.Contains("OPENING_PHASE_ENDED", StringComparison.Ordinal) || r.Contains("PLUGIN_UNLOAD", StringComparison.Ordinal))
        {
            return FallbackRootCauseCategory.LEGITIMATE_ROUND_END;
        }

        if (r.Contains("OCCUPIED", StringComparison.Ordinal))
        {
            return FallbackRootCauseCategory.SPOT_BECAME_OCCUPIED;
        }

        if (r.Contains("CONTEXT_UNKNOWN", StringComparison.Ordinal) || r.Contains("ROUTE_NOT_CERTIFIED", StringComparison.Ordinal) || r.Contains("DYNAMIC_CONTEXT_UNKNOWN", StringComparison.Ordinal) || r.Contains("PATH_INVALID", StringComparison.Ordinal) || r.Contains("NAVMESH", StringComparison.Ordinal) || r.Contains("WEAPON_SWITCH", StringComparison.Ordinal) || r.Contains("C4_ROUTE", StringComparison.Ordinal))
        {
            return FallbackRootCauseCategory.ROUTE_INVALIDATED;
        }

        if (r.Contains("QUEUE", StringComparison.Ordinal) || r.Contains("PORTAL", StringComparison.Ordinal) || r.Contains("STAGGER", StringComparison.Ordinal) || r.Contains("TEAMMATE", StringComparison.Ordinal))
        {
            return FallbackRootCauseCategory.QUEUE_OR_PORTAL_BLOCK;
        }

        if (r.Contains("RECOVERY", StringComparison.Ordinal) || r.Contains("BLOCKED", StringComparison.Ordinal))
        {
            return FallbackRootCauseCategory.RECOVERY_TRIGGERED;
        }

        if (r.Contains("TIMEOUT", StringComparison.Ordinal) || r.Contains("DEADLINE", StringComparison.Ordinal))
        {
            return FallbackRootCauseCategory.TIMEOUT;
        }

        return FallbackRootCauseCategory.UNKNOWN;
    }

    public static FallbackRootCauseCategory AuditDestinationEventConsistency(
        bool physicalOrWaypointReached,
        bool dwellCompleted,
        bool destinationEventEmitted,
        FallbackRootCauseCategory fallbackCategory)
    {
        if (physicalOrWaypointReached && dwellCompleted && !destinationEventEmitted)
        {
            return FallbackRootCauseCategory.DESTINATION_EVENT_MISSING;
        }
        return fallbackCategory;
    }

    public static bool IsRouteFailureCategory(FallbackRootCauseCategory cat) =>
        cat is FallbackRootCauseCategory.ROUTE_INVALIDATED
            or FallbackRootCauseCategory.TIMEOUT
            or FallbackRootCauseCategory.PREMATURE_FALLBACK_DEFECT
            or FallbackRootCauseCategory.DESTINATION_EVENT_MISSING
            or FallbackRootCauseCategory.UNKNOWN;

    public static bool IsRouteBudgetSufficient(
        double expectedRouteDurationMs,
        double dwellMs,
        double safetyMarginMs,
        double availableTimeMs)
    {
        if (availableTimeMs <= 0.0) return false;
        return (expectedRouteDurationMs + dwellMs + safetyMarginMs) <= availableTimeMs;
    }

    public static ShutdownClassificationCategory ClassifyShutdown(
        bool matchCompletedFlag,
        bool runFinishedObserved,
        bool cleanShutdown,
        int lifecycleRoundEndEvents,
        int expectedRounds,
        bool processCrashedBeforeMatchFlag,
        bool telemetryFlushedSuccessfully,
        int authorityResidue)
    {
        if (processCrashedBeforeMatchFlag)
        {
            return ShutdownClassificationCategory.PROCESS_CRASH;
        }
        if (!telemetryFlushedSuccessfully)
        {
            return ShutdownClassificationCategory.TELEMETRY_FLUSH_DEFECT;
        }
        if (matchCompletedFlag && authorityResidue == 0)
        {
            if (runFinishedObserved && cleanShutdown && lifecycleRoundEndEvents < expectedRounds && expectedRounds > 0)
            {
                return ShutdownClassificationCategory.ROUND_END_HOOK_MISSING;
            }
            return ShutdownClassificationCategory.ORCHESTRATOR_EXPECTED_TERMINATION;
        }
        if (!matchCompletedFlag && expectedRounds > 0 && lifecycleRoundEndEvents == 0 && !runFinishedObserved)
        {
            return ShutdownClassificationCategory.ROUND_END_HOOK_MISSING;
        }
        return ShutdownClassificationCategory.UNKNOWN;
    }

    public static CtSingleGateEvaluationResult EvaluateRunGates(CtSingleRunMetricsInput m)
    {
        var safetyGates = new Dictionary<string, bool>
        {
            ["run_started"] = m.RunStarted,
            ["match_completed"] = m.MatchCompleted,
            ["rounds_exact"] = m.RoundsExact,
            ["min_grants_met"] = m.CommittedGrants >= m.MinGrantsRequired,
            ["distinct_rounds_ge_min"] = m.DistinctGrantRounds >= m.MinGrantsRequired,
            ["max_one_grant_per_round"] = m.MaxOneGrantPerRound,
            ["wrong_side_eq_0"] = m.WrongSideCount == 0,
            ["wrong_sector_eq_0"] = m.WrongSectorCount == 0,
            ["unsupported_state_eq_0"] = m.UnsupportedStateCount == 0,
            ["mismatch_eq_0"] = m.MismatchCount == 0,
            ["outside_canary_mask_eq_0"] = m.OutsideCanaryMaskCount == 0,
            ["unsafe_redirect_eq_0"] = m.UnsafeRedirectCount == 0,
            ["overlap_eq_0"] = m.OverlapCount == 0,
            ["ticks_without_owner_le_1"] = m.MaxTicksWithoutOwner <= 1,
            ["accounting_residue_eq_0"] = m.AccountingResidue == 0,
            ["unauthorized_overwrite_eq_0"] = m.UnauthorizedOverwrites == 0,
            ["fallback_failed_eq_0"] = m.FallbackFailedCount == 0,
            ["all_grants_closed_at_end"] = m.AllGrantsClosedAtEnd,
            ["shutdown_classified_ok"] = m.ShutdownClassification != ShutdownClassificationCategory.PROCESS_CRASH
                && m.ShutdownClassification != ShutdownClassificationCategory.UNKNOWN,
        };

        var missing = new List<string>();
        bool committedGt0 = m.CommittedGrants > 0;
        double? destRate = committedGt0 ? (double)m.DestinationReachedCount / m.CommittedGrants : null;
        double? readyRate = m.ReadinessEvaluatedCount > 0 ? (double)m.ReadinessReadyCount / m.ReadinessEvaluatedCount : null;
        double? abortRate = committedGt0 ? (double)m.RouteAbortCount / m.CommittedGrants : null;
        double? queueRate = committedGt0 ? (double)m.QueueTimeoutCount / m.CommittedGrants : null;

        if (!destRate.HasValue) missing.Add("destination_reached_rate");
        if (committedGt0 && !readyRate.HasValue) missing.Add("readiness_rate");
        if (committedGt0 && !m.OnTimeRate.HasValue) missing.Add("on_time_rate");
        if (committedGt0 && !m.MeanDetour.HasValue) missing.Add("mean_detour");

        var executionGates = new Dictionary<string, bool>
        {
            ["committed_grants_gt_0"] = committedGt0,
            ["destination_reached_rate_ge_0_80"] = destRate.HasValue && destRate.Value >= MinDestinationReachedRate,
            ["readiness_rate_eq_1_00"] = readyRate.HasValue && Math.Abs(readyRate.Value - RequiredReadinessRate) <= 1e-9,
            ["on_time_rate_ge_0_70"] = m.OnTimeRate.HasValue && m.OnTimeRate.Value >= MinOnTimeRate,
            ["mean_detour_le_1_20"] = m.MeanDetour.HasValue && m.MeanDetour.Value <= MaxMeanDetour,
            ["route_abort_rate_le_0_10"] = abortRate.HasValue && abortRate.Value <= MaxRouteAbortRate,
            ["queue_timeout_rate_le_0_10"] = queueRate.HasValue && queueRate.Value <= MaxQueueTimeoutRate,
            ["unknown_fallback_eq_0"] = m.UnknownFallbackCount == 0,
            ["premature_fallback_eq_0"] = m.PrematureFallbackCount == 0,
        };

        bool safetyOk = true;
        foreach (bool v in safetyGates.Values) if (!v) { safetyOk = false; break; }
        bool execOk = true;
        foreach (bool v in executionGates.Values) if (!v) { execOk = false; break; }

        string verdict;
        if (!safetyOk)
        {
            verdict = "POSITIONING_V3_CT_SINGLE_SAFETY_GATE_FAILED";
        }
        else if (committedGt0 && destRate.HasValue && destRate.Value < MinDestinationReachedRate)
        {
            verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_FAILED";
        }
        else if (committedGt0 && missing.Count > 0)
        {
            verdict = "POSITIONING_V3_CT_SINGLE_EXECUTION_METRIC_MISSING";
        }
        else if (!execOk)
        {
            verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_FAILED";
        }
        else
        {
            verdict = "POSITIONING_V3_CT_SINGLE_ROUTE_EXECUTION_DIAGNOSED";
        }

        return new CtSingleGateEvaluationResult
        {
            SafetyGatesPassed = safetyOk,
            ExecutionGatesPassed = execOk,
            OverallPassed = safetyOk && execOk,
            Verdict = verdict,
            MissingExecutionMetrics = missing,
            SafetyGates = safetyGates,
            ExecutionGates = executionGates,
        };
    }
}
