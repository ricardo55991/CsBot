using System;

namespace CsBotManager;

public enum LocalRecoveryState
{
    NOT_STARTED,
    PRECHECK,
    ACTIVE_TO_RECOVERY_NODE,
    AWAITING_MAIN_ROUTE_PROGRESS,
    COMPLETED,
    REJECTED,
    EXHAUSTED,
    UNSAFE
}

public enum LocalRecoveryDecisionStatus
{
    NEURAL_LOCAL_RECOVERY_ALLOWED,
    NEURAL_LOCAL_RECOVERY_EXHAUSTED,
    NEURAL_RECOVERY_UNSAFE,
    NEURAL_RECOVERY_CONTEXT_UNKNOWN
}

public enum LocalRecoveryOutcomeClassification
{
    LOCAL_RECOVERY_SUCCESS,
    LOCAL_RECOVERY_EXHAUSTED,
    LOCAL_RECOVERY_UNSAFE,
    TERMINAL_FALLBACK_REQUIRED,
    UNKNOWN
}

public sealed record RecoveryDetourEvaluation(
    bool IsValid,
    double ActualRecoveryDistance,
    double ExpectedRecoveryNavDistance,
    double DetourRatio,
    string FailureReason);

public sealed record LocalRecoveryPreCheckInput
{
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public int BotSlot { get; init; } = -1;
    public string RecoveryType { get; init; } = string.Empty;
    public int RecoveryAttemptIndex { get; init; }
    public int RecoveryStartTick { get; init; }
    public int PreRecoveryBlockedDurationMs { get; init; }
    public string OriginalNeuralSpot { get; init; } = string.Empty;
    public string OriginalRouteId { get; init; } = string.Empty;
    public string CurrentWaypointName { get; init; } = string.Empty;
    public string RecoveryNavMeshNodeName { get; init; } = string.Empty;
    public bool RecoveryNodeValid { get; init; }
    public bool RouteCertified { get; init; }
    public bool DestinationReachable { get; init; }
    public CanonicalSector CurrentUtilitySectorCanonical { get; init; } = CanonicalSector.Unknown;
    public CanonicalSector FrozenUtilitySectorCanonical { get; init; } = CanonicalSector.Unknown;
    public bool DynamicContextKnown { get; init; }
    public bool HasContact { get; init; }
    public int LastDamageTick { get; init; } = -1;
    public int LastHostileUtilityTick { get; init; } = -1;
    public int GrantTick { get; init; } = -1;
    public bool InCombat { get; init; }
    public int CurrentPlanRevision { get; init; }
    public int PlanRevisionAtGrant { get; init; }
    public int CurrentRoleRevision { get; init; }
    public int RoleRevisionAtGrant { get; init; }
    public string CurrentRole { get; init; } = string.Empty;
    public string RoleAtGrant { get; init; } = string.Empty;
    public bool SpotOccupied { get; init; }
    public bool PortalInconsistent { get; init; }
    public bool QueueTimeoutCritical { get; init; }
    public double RemainingRouteBudgetMs { get; init; }
    public bool RouteValid { get; init; } = true;
    public bool RoundEnded { get; init; }
    public bool KillSwitchActive { get; init; }
    public bool DwellStarted { get; init; }
    public double ExpectedStartToNodeNavDistance { get; init; }
    public double ExpectedNodeToOrigWaypointNavDistance { get; init; }
}

public sealed record LocalRecoveryPreCheckResult
{
    public LocalRecoveryDecisionStatus DecisionStatus { get; init; }
    public LocalRecoveryOutcomeClassification OutcomeClassification { get; init; }
    public LocalRecoveryState ResultState { get; init; }
    public bool Allowed { get; init; }
    public string FallbackReason { get; init; } = string.Empty;
    public string TriggerField { get; init; } = string.Empty;
    public double ExpectedRecoveryNavDistance { get; init; }
}

public sealed record ActiveRecoveryProgressEvaluation
{
    public bool ShouldContinue { get; init; }
    public bool Completed { get; init; }
    public LocalRecoveryState NextState { get; init; }
    public LocalRecoveryDecisionStatus DecisionStatus { get; init; }
    public LocalRecoveryOutcomeClassification OutcomeClassification { get; init; }
    public string FailureReason { get; init; } = string.Empty;
    public string TriggerField { get; init; } = string.Empty;
    public double DetourRatio { get; init; } = -1.0;
    public double ExpectedRecoveryNavDistance { get; init; } = -1.0;
}

/// <summary>
/// Política pré-registrada e fail-closed de micro-recovery neural controlado para CT_SINGLE (Marco 2B.10.17.3).
/// </summary>
public static class PositioningV3LocalRecoveryPolicy
{
    public const string AllowedRecoveryType = "RECOVERY_NAVMESH_NEXT_NODE";

    // Limites congelados antes do short3 (§2).
    // Nota de auditoria: o controller legado utilizava 1 tentativa (RecoveryAttempted) e staticBlockLimitMs = 900ms;
    // esta política preserva o limite de 1 tentativa e aplica o limite mais estrito de 800ms antes do fallback.
    public const int MaxLocalRecoveryAttemptsPerGrant = 1;
    public const double MaxLocalRecoveryDurationMs = 1500.0;
    public const double MaxLocalRecoveryNavDetourRatio = 1.20;
    public const int MaxBlockedDurationBeforeTerminalFallbackMs = 800;
    public const double MainRouteRecoveryResumeMinProgressUnits = 12.0;

    public const int PreExistingControllerMaxAttempts = 1;
    public const int PreExistingControllerStaticBlockLimitMs = 900;

    /// <summary>
    /// Calcula detourRatio exclusivamente sobre o caminho da recuperação:
    /// actual_recovery_distance / (nav(recovery_start -> recovery_node) + nav(recovery_node -> orig_main_waypoint)).
    /// Nunca utiliza a distância da rota completa como denominador.
    /// </summary>
    public static RecoveryDetourEvaluation ComputeRecoveryDetourRatio(
        double actualRecoveryDistance,
        double navDistStartToNode,
        double navDistNodeToOrigWaypoint)
    {
        if (!double.IsFinite(actualRecoveryDistance) ||
            !double.IsFinite(navDistStartToNode) ||
            !double.IsFinite(navDistNodeToOrigWaypoint))
        {
            return new RecoveryDetourEvaluation(
                false,
                double.IsFinite(actualRecoveryDistance) ? actualRecoveryDistance : -1.0,
                -1.0,
                -1.0,
                "NEURAL_RECOVERY_DETOUR_NON_FINITE");
        }

        if (actualRecoveryDistance < 0.0)
        {
            return new RecoveryDetourEvaluation(false, actualRecoveryDistance, -1.0, -1.0, "NEURAL_RECOVERY_NEGATIVE_ACTUAL_DISTANCE");
        }

        if (navDistStartToNode < 0.0 || navDistNodeToOrigWaypoint < 0.0)
        {
            return new RecoveryDetourEvaluation(false, actualRecoveryDistance, -1.0, -1.0, "NEURAL_RECOVERY_NO_NAVMESH_PATH");
        }

        double expectedRecoveryNavDist = navDistStartToNode + navDistNodeToOrigWaypoint;
        if (!double.IsFinite(expectedRecoveryNavDist) || expectedRecoveryNavDist <= 1e-3)
        {
            return new RecoveryDetourEvaluation(
                false,
                Math.Round(actualRecoveryDistance, 3),
                0.0,
                -1.0,
                "NEURAL_RECOVERY_ZERO_EXPECTED_DISTANCE");
        }

        double ratio = actualRecoveryDistance / expectedRecoveryNavDist;
        if (!double.IsFinite(ratio))
        {
            return new RecoveryDetourEvaluation(false, Math.Round(actualRecoveryDistance, 3), Math.Round(expectedRecoveryNavDist, 3), -1.0, "NEURAL_RECOVERY_DETOUR_NON_FINITE");
        }

        return new RecoveryDetourEvaluation(
            true,
            Math.Round(actualRecoveryDistance, 3),
            Math.Round(expectedRecoveryNavDist, 3),
            Math.Round(ratio, 4),
            string.Empty);
    }

    public static LocalRecoveryPreCheckResult EvaluatePreCheck(LocalRecoveryPreCheckInput input)
    {
        if (input == null)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.UNSAFE,
                "NEURAL_RECOVERY_CONTEXT_UNKNOWN",
                "precheck_input");
        }

        if (input.KillSwitchActive)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.UNSAFE,
                "KILL_SWITCH_TRIPPED",
                "kill_switch");
        }

        if (input.RoundEnded)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "ROUND_ENDED",
                "round_ended");
        }

        if (input.DwellStarted)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "NEURAL_RECOVERY_FORBIDDEN_DURING_DWELL",
                "dwell_started");
        }

        if (input.RecoveryAttemptIndex > MaxLocalRecoveryAttemptsPerGrant)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_EXHAUSTED,
                LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_EXHAUSTED,
                LocalRecoveryState.EXHAUSTED,
                "NEURAL_LOCAL_RECOVERY_EXHAUSTED",
                "recovery_attempts");
        }

        if (!input.DynamicContextKnown ||
            input.CurrentUtilitySectorCanonical == CanonicalSector.Unknown ||
            input.FrozenUtilitySectorCanonical == CanonicalSector.Unknown)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_CONTEXT_UNKNOWN,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.UNSAFE,
                "NEURAL_RECOVERY_CONTEXT_UNKNOWN",
                "dynamic_context");
        }

        if (input.CurrentPlanRevision > input.PlanRevisionAtGrant ||
            input.CurrentUtilitySectorCanonical != input.FrozenUtilitySectorCanonical)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "PLAN_CHANGED",
                input.CurrentPlanRevision > input.PlanRevisionAtGrant ? "plan_revision" : "canonical_utility_sector");
        }

        bool roleChanged = input.CurrentRoleRevision > input.RoleRevisionAtGrant
            || (!string.IsNullOrWhiteSpace(input.CurrentRole)
                && !string.IsNullOrWhiteSpace(input.RoleAtGrant)
                && !string.Equals(input.CurrentRole, input.RoleAtGrant, StringComparison.OrdinalIgnoreCase));
        if (roleChanged)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "ROLE_CHANGED",
                "role_revision");
        }

        if (!input.RouteCertified)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.UNSAFE,
                "NEURAL_ROUTE_NOT_CERTIFIED",
                "route_certification");
        }

        if (!input.RouteValid || !input.DestinationReachable)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.UNSAFE,
                "PATH_INVALID",
                "reachability");
        }

        if (input.HasContact)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "COMBAT_CONTACT_POST_GRANT",
                "contact");
        }

        if (input.LastDamageTick > input.GrantTick && input.GrantTick >= 0)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "DAMAGE_POST_GRANT",
                "damage");
        }

        if (input.LastHostileUtilityTick > input.GrantTick && input.GrantTick >= 0)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "HOSTILE_UTILITY_POST_GRANT",
                "hostile_utility");
        }

        if (input.InCombat)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "COMBAT_POST_GRANT",
                "in_combat");
        }

        if (input.SpotOccupied)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "SPOT_OCCUPIED",
                "spot_occupied");
        }

        if (input.PortalInconsistent)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "PORTAL_INCONSISTENT",
                "portal_state");
        }

        if (input.QueueTimeoutCritical)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.TERMINAL_FALLBACK_REQUIRED,
                LocalRecoveryState.REJECTED,
                "QUEUE_TIMEOUT",
                "queue_state");
        }

        if (!string.Equals(input.RecoveryType, AllowedRecoveryType, StringComparison.Ordinal) ||
            !input.RecoveryNodeValid ||
            string.IsNullOrWhiteSpace(input.RecoveryNavMeshNodeName))
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_UNSAFE,
                LocalRecoveryState.UNSAFE,
                "NEURAL_RECOVERY_UNSAFE_TYPE",
                "recovery_type");
        }

        if (input.PreRecoveryBlockedDurationMs > MaxBlockedDurationBeforeTerminalFallbackMs)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_EXHAUSTED,
                LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_EXHAUSTED,
                LocalRecoveryState.EXHAUSTED,
                "NEURAL_LOCAL_RECOVERY_EXHAUSTED",
                "pre_recovery_blocked_duration_ms");
        }

        if (input.RemainingRouteBudgetMs < MaxLocalRecoveryDurationMs)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_UNSAFE,
                LocalRecoveryState.UNSAFE,
                "NEURAL_RECOVERY_INSUFFICIENT_ROUTE_BUDGET",
                "remaining_route_budget_ms");
        }

        var detourCheck = ComputeRecoveryDetourRatio(
            0.0,
            input.ExpectedStartToNodeNavDistance,
            input.ExpectedNodeToOrigWaypointNavDistance);
        if (!detourCheck.IsValid)
        {
            return Reject(
                LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_UNSAFE,
                LocalRecoveryState.UNSAFE,
                detourCheck.FailureReason,
                "expected_recovery_nav_distance");
        }

        return new LocalRecoveryPreCheckResult
        {
            DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_ALLOWED,
            OutcomeClassification = LocalRecoveryOutcomeClassification.UNKNOWN,
            ResultState = LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE,
            Allowed = true,
            FallbackReason = string.Empty,
            TriggerField = string.Empty,
            ExpectedRecoveryNavDistance = detourCheck.ExpectedRecoveryNavDistance
        };
    }

    public static ActiveRecoveryProgressEvaluation EvaluateActiveRecoveryProgress(
        LocalRecoveryState currentState,
        double recoveryActiveDurationMs,
        RecoveryDetourEvaluation detourEval,
        bool mainRouteProgressProven,
        int postRecoveryBlockedDurationMs)
    {
        if (currentState != LocalRecoveryState.ACTIVE_TO_RECOVERY_NODE &&
            currentState != LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS)
        {
            return new ActiveRecoveryProgressEvaluation
            {
                ShouldContinue = false,
                Completed = currentState == LocalRecoveryState.COMPLETED,
                NextState = currentState,
                DecisionStatus = currentState == LocalRecoveryState.COMPLETED
                    ? LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_ALLOWED
                    : (currentState == LocalRecoveryState.EXHAUSTED
                        ? LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_EXHAUSTED
                        : LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE),
                OutcomeClassification = currentState == LocalRecoveryState.COMPLETED
                    ? LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_SUCCESS
                    : (currentState == LocalRecoveryState.EXHAUSTED
                        ? LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_EXHAUSTED
                        : LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_UNSAFE),
                FailureReason = currentState == LocalRecoveryState.COMPLETED ? string.Empty : $"INVALID_ACTIVE_RECOVERY_STATE:{currentState}",
                TriggerField = "recovery_state",
                DetourRatio = detourEval.DetourRatio,
                ExpectedRecoveryNavDistance = detourEval.ExpectedRecoveryNavDistance
            };
        }

        if (!detourEval.IsValid)
        {
            return new ActiveRecoveryProgressEvaluation
            {
                ShouldContinue = false,
                Completed = false,
                NextState = LocalRecoveryState.UNSAFE,
                DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                OutcomeClassification = LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_UNSAFE,
                FailureReason = detourEval.FailureReason,
                TriggerField = "recovery_detour_ratio",
                DetourRatio = detourEval.DetourRatio,
                ExpectedRecoveryNavDistance = detourEval.ExpectedRecoveryNavDistance
            };
        }

        if (detourEval.DetourRatio > MaxLocalRecoveryNavDetourRatio)
        {
            return new ActiveRecoveryProgressEvaluation
            {
                ShouldContinue = false,
                Completed = false,
                NextState = LocalRecoveryState.UNSAFE,
                DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                OutcomeClassification = LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_UNSAFE,
                FailureReason = "NEURAL_RECOVERY_DETOUR_EXCEEDED",
                TriggerField = "recovery_detour_ratio",
                DetourRatio = detourEval.DetourRatio,
                ExpectedRecoveryNavDistance = detourEval.ExpectedRecoveryNavDistance
            };
        }

        if (!double.IsFinite(recoveryActiveDurationMs) || recoveryActiveDurationMs > MaxLocalRecoveryDurationMs)
        {
            return new ActiveRecoveryProgressEvaluation
            {
                ShouldContinue = false,
                Completed = false,
                NextState = LocalRecoveryState.EXHAUSTED,
                DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_RECOVERY_UNSAFE,
                OutcomeClassification = LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_UNSAFE,
                FailureReason = "NEURAL_RECOVERY_DURATION_EXCEEDED",
                TriggerField = "recovery_active_duration_ms",
                DetourRatio = detourEval.DetourRatio,
                ExpectedRecoveryNavDistance = detourEval.ExpectedRecoveryNavDistance
            };
        }

        if (postRecoveryBlockedDurationMs > MaxBlockedDurationBeforeTerminalFallbackMs)
        {
            return new ActiveRecoveryProgressEvaluation
            {
                ShouldContinue = false,
                Completed = false,
                NextState = LocalRecoveryState.EXHAUSTED,
                DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_EXHAUSTED,
                OutcomeClassification = LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_EXHAUSTED,
                FailureReason = "NEURAL_LOCAL_RECOVERY_EXHAUSTED",
                TriggerField = "post_recovery_blocked_duration_ms",
                DetourRatio = detourEval.DetourRatio,
                ExpectedRecoveryNavDistance = detourEval.ExpectedRecoveryNavDistance
            };
        }

        if (currentState == LocalRecoveryState.AWAITING_MAIN_ROUTE_PROGRESS && mainRouteProgressProven)
        {
            return new ActiveRecoveryProgressEvaluation
            {
                ShouldContinue = false,
                Completed = true,
                NextState = LocalRecoveryState.COMPLETED,
                DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_ALLOWED,
                OutcomeClassification = LocalRecoveryOutcomeClassification.LOCAL_RECOVERY_SUCCESS,
                FailureReason = string.Empty,
                TriggerField = string.Empty,
                DetourRatio = detourEval.DetourRatio,
                ExpectedRecoveryNavDistance = detourEval.ExpectedRecoveryNavDistance
            };
        }

        return new ActiveRecoveryProgressEvaluation
        {
            ShouldContinue = true,
            Completed = false,
            NextState = currentState,
            DecisionStatus = LocalRecoveryDecisionStatus.NEURAL_LOCAL_RECOVERY_ALLOWED,
            OutcomeClassification = LocalRecoveryOutcomeClassification.UNKNOWN,
            FailureReason = string.Empty,
            TriggerField = string.Empty,
            DetourRatio = detourEval.DetourRatio,
            ExpectedRecoveryNavDistance = detourEval.ExpectedRecoveryNavDistance
        };
    }

    private static LocalRecoveryPreCheckResult Reject(
        LocalRecoveryDecisionStatus status,
        LocalRecoveryOutcomeClassification classification,
        LocalRecoveryState state,
        string fallbackReason,
        string triggerField) => new()
    {
        DecisionStatus = status,
        OutcomeClassification = classification,
        ResultState = state,
        Allowed = false,
        FallbackReason = fallbackReason,
        TriggerField = triggerField,
        ExpectedRecoveryNavDistance = -1.0
    };
}
