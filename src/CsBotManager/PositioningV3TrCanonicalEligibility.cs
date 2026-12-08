using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

/// <summary>
/// MACROFASE 2B.10.19.2 — FASE A: Entrada causal unica para elegibilidade TR_SINGLE,
/// compartilhada por Shadow e Autoridade sem duplicacao de predicados.
/// </summary>
public sealed record TrAuthorityEligibilityInput
{
    public string Team { get; init; } = "TR";
    public int ActiveNeuralLeasesInRound { get; init; }
    public bool RoundAlreadyGranted { get; init; }
    public bool RoundTerminalReleased { get; init; }
    public bool KillSwitchTripped { get; init; }
    public int MaxBotsPerRound { get; init; } = 1;

    public bool InferenceSuccess { get; init; } = true;
    public bool HasValidCandidate { get; init; } = true;
    public string DecodedStateName { get; init; } = "STAGING";

    public float StateConfidence { get; init; }
    public float SectorConfidence { get; init; }
    public float SpotConfidence { get; init; }
    public float JointMargin { get; init; }
    public int StabilityCount { get; init; }

    public int BotSlot { get; init; } = -1;
    public TrOffensiveRole ProjectedRole { get; init; } = TrOffensiveRole.UNKNOWN;
    public bool RoleUnambiguous { get; init; }
    public bool RoleCompatible { get; init; }

    public bool UtilitySectorKnown { get; init; }
    public bool SectorContextValid { get; init; }
    public string SectorRejectionReason { get; init; } = string.Empty;
    public CanonicalSector AllowedCanonicalSector { get; init; } = CanonicalSector.Unknown;

    public bool HasRestrictedCandidate { get; init; }
    public bool CandidateFromFilteredTopFive { get; init; }
    public int SelectedSpotIndex { get; init; } = -1;
    public string SelectedSpotId { get; init; } = string.Empty;
    public string SelectedSector { get; init; } = "UNKNOWN";
    public string RestrictedRejectionReason { get; init; } = string.Empty;
    public bool InAuthoritativeCanaryMask { get; init; }
    public bool SpotAuthorizedForTr { get; init; }

    public TrObjectiveContextSnapshot? ObjectiveContext { get; init; }
    public bool IsBombPlanted { get; init; }
    public string BombRevisionAtEvaluation { get; init; } = string.Empty;
    public string BombRevisionAtHandoff { get; init; } = string.Empty;
    public bool TargetBombsiteCommittedMatch { get; init; } = true;

    public bool SpotOccupied { get; init; }
    public bool SpotReachable { get; init; }
    public bool RouteCertified { get; init; }
    public bool EntryCertified { get; init; }
    public bool RouteParity { get; init; }

    public TrSafeRedirectEvaluation SafeRedirect { get; init; } = new();

    public bool HasContact { get; init; }
    public bool TookDamage { get; init; }
    public bool InCombat { get; init; }
    public bool HostileUtility { get; init; }
    public bool PlanStable { get; init; } = true;
    public bool RoleStable { get; init; } = true;

    public bool TeamDistributionApproved { get; init; }
    public bool ReservedByOther { get; init; }
    public bool ReservationAvailable { get; init; }
    public string ReservationRejectReason { get; init; } = string.Empty;

    public double? BudgetMarginMs { get; init; }
    public bool AllCausalFieldsKnown { get; init; } = true;

    public bool HasActiveMovementOwnerConflict { get; init; }
    public bool CanAcquireNeuralMovementLease { get; init; } = true;
    public string MovementLeaseRejectReason { get; init; } = string.Empty;
    public bool UtilityFallbackAvailable { get; init; } = true;
}

/// <summary>
/// Resultado canonico unico de elegibilidade TR_SINGLE emitido tanto no Shadow quanto na Autoridade.
/// </summary>
public sealed record TrAuthorityEligibilityEvaluation
{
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
    public bool RouteParityPassed { get; init; }
    public bool SafeRedirectPassed { get; init; }
    public bool TeamDistributionPassed { get; init; }
    public bool BudgetPassed { get; init; }
    public bool ReservationPassed { get; init; }
    public bool ContextKnown { get; init; }

    public bool Eligible { get; init; }
    public string PrimaryRejectionReason { get; init; } = string.Empty;
    public string[] AllRejectionReasons { get; init; } = Array.Empty<string>();

    public float StateConfidence { get; init; }
    public float SectorConfidence { get; init; }
    public float SpotConfidence { get; init; }
    public float JointMargin { get; init; }
    public int StabilityCount { get; init; }
    public double? BudgetMarginMs { get; init; }
}

/// <summary>
/// Unica funcao pura canonica que determina elegibilidade TR_SINGLE.
/// </summary>
public static class PositioningV3TrCanonicalEligibility
{
    public const float MinStateConfidence = 0.80f;
    public const float MinSectorConfidence = 0.35f;
    public const float MinSpotConfidence = 0.35f;
    public const float MinJointMargin = 0.30f;
    public const int RequiredStabilityCycles = 5;

    public static TrAuthorityEligibilityEvaluation EvaluateTrAuthorityEligibility(TrAuthorityEligibilityInput? input)
    {
        if (input == null)
        {
            return new TrAuthorityEligibilityEvaluation
            {
                Eligible = false,
                PrimaryRejectionReason = "CANDIDATE_INPUT_MISSING",
                AllRejectionReasons = new[] { "CANDIDATE_INPUT_MISSING" },
            };
        }

        var reasons = new List<string>();
        bool contextKnown = true;

        if (input.KillSwitchTripped)
            reasons.Add("KILL_SWITCH_TRIPPED");

        if (!string.Equals(input.Team, "TR", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(input.Team, "T", StringComparison.OrdinalIgnoreCase))
        {
            reasons.Add("CT_FORBIDDEN_IN_TR_SINGLE");
        }

        if (input.RoundAlreadyGranted)
            reasons.Add("ROUND_ALREADY_GRANTED");
        if (input.RoundTerminalReleased)
            reasons.Add("ROUND_TERMINAL_RELEASED");
        if (input.ActiveNeuralLeasesInRound >= input.MaxBotsPerRound)
            reasons.Add("MAX_ONE_BOT_PER_ROUND_EXCEEDED");

        if (!input.InferenceSuccess || !input.HasValidCandidate)
            reasons.Add(PositioningTransformerV3Service.NoValidCandidateCode);

        bool causalStateAllowed = !TrCausalStateNames.IsExplicitlyBlocked(input.DecodedStateName)
            && TrCausalStateNames.IsAllowed(input.DecodedStateName);
        if (TrCausalStateNames.IsExplicitlyBlocked(input.DecodedStateName))
            reasons.Add(TrC4ObjectiveGate.ReasonObjectiveAuthorityActive);
        else if (!TrCausalStateNames.IsAllowed(input.DecodedStateName))
            reasons.Add($"UNSUPPORTED_CAUSAL_STATE:{input.DecodedStateName}");

        // Role gate
        bool rolePassed = input.RoleUnambiguous
            && PositioningV3TrRoleContract.IsAuthorized(input.ProjectedRole)
            && input.RoleCompatible;
        if (!input.RoleUnambiguous || input.ProjectedRole == TrOffensiveRole.UNKNOWN)
            reasons.Add("UNKNOWN_ROLE_BLOCKED");
        else if (input.ProjectedRole == TrOffensiveRole.BOMB_CARRIER)
            reasons.Add("ROLE_NOT_AUTHORIZED:BOMB_CARRIER");
        else if (!PositioningV3TrRoleContract.IsAuthorized(input.ProjectedRole))
            reasons.Add($"ROLE_NOT_AUTHORIZED_FOR_FIRST_TR_SINGLE:{input.ProjectedRole}");
        else if (!input.RoleCompatible)
            reasons.Add("NEURAL_ROLE_INCOMPATIBLE");

        // C4 e Objetivo fail-closed
        int evalSlot = input.BotSlot >= 0
            ? input.BotSlot
            : (input.ObjectiveContext?.CandidateSlot ?? -1);
        var c4Eval = TrC4ObjectiveGate.EvaluatePreGrant(input.ObjectiveContext, evalSlot, input.DecodedStateName);
        var c4Set = new HashSet<string>(c4Eval.Reasons, StringComparer.Ordinal);
        if (input.IsBombPlanted)
            c4Set.Add(TrC4ObjectiveGate.ReasonPlantIntentActive);
        if (!string.Equals(input.BombRevisionAtEvaluation, input.BombRevisionAtHandoff, StringComparison.Ordinal))
            c4Set.Add(TrC4ObjectiveGate.ReasonBombRevisionChanged);
        if (!input.TargetBombsiteCommittedMatch)
            c4Set.Add(TrC4ObjectiveGate.ReasonBombsiteCommitmentChanged);

        bool c4Unknown = c4Set.Contains(TrC4ObjectiveGate.ReasonObjectiveContextUnknown)
            || c4Set.Contains(TrC4ObjectiveGate.ReasonCarrierUnknown);
        if (c4Unknown)
            contextKnown = false;

        bool c4Passed = !c4Set.Contains(TrC4ObjectiveGate.ReasonCandidateCarriesC4)
            && !c4Set.Contains(TrC4ObjectiveGate.ReasonCarrierUnknown)
            && !c4Set.Contains(TrC4ObjectiveGate.ReasonBombDropped)
            && !c4Set.Contains(TrC4ObjectiveGate.ReasonBombRevisionChanged);

        bool objectivePassed = !c4Set.Contains(TrC4ObjectiveGate.ReasonPlantIntentActive)
            && !c4Set.Contains(TrC4ObjectiveGate.ReasonObjectiveAuthorityActive)
            && !c4Set.Contains(TrC4ObjectiveGate.ReasonBombsiteCommitmentChanged)
            && !c4Set.Contains(TrC4ObjectiveGate.ReasonObjectiveContextUnknown)
            && causalStateAllowed
            && !input.IsBombPlanted;

        if (c4Eval.Blocked)
            reasons.Add(c4Eval.PrimaryReason);
        foreach (string extra in c4Set)
        {
            if (extra != c4Eval.PrimaryReason)
                reasons.Add(extra);
        }

        // Setor / Top-5 filtrado / Mask / Catalogo TR
        if (!input.UtilitySectorKnown || !input.SectorContextValid)
        {
            contextKnown = false;
            reasons.Add(string.IsNullOrWhiteSpace(input.SectorRejectionReason)
                ? "UTILITY_SECTOR_UNKNOWN"
                : input.SectorRejectionReason);
        }

        if (!input.HasRestrictedCandidate)
        {
            reasons.Add(string.IsNullOrWhiteSpace(input.RestrictedRejectionReason)
                ? "NO_CANDIDATE_IN_SECTOR_TOP5"
                : input.RestrictedRejectionReason);
        }
        else
        {
            if (!input.CandidateFromFilteredTopFive)
                reasons.Add("CANDIDATE_NOT_FROM_FILTERED_TOP5");

            if (CanonicalSectorNormalizer.NormalizeSpotSector(input.SelectedSpotId, input.SelectedSector)
                != input.AllowedCanonicalSector)
            {
                reasons.Add("SECTOR_NOT_PRESERVED");
            }

            if (!input.InAuthoritativeCanaryMask
                || input.SelectedSpotIndex < 0
                || input.SelectedSpotIndex >= PositioningTransformerV3Service.SpotCount
                || !PositioningTransformerV3Service.AuthoritativeCanaryMask[input.SelectedSpotIndex])
            {
                reasons.Add("OUTSIDE_AUTHORITATIVE_CANARY_MASK");
            }

            if (!input.SpotAuthorizedForTr
                || !PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(input.SelectedSpotIndex, input.SelectedSpotId))
            {
                reasons.Add("SPOT_NOT_TR_AUTHORITY_CANDIDATE");
            }
        }

        // Rota / Entrada / Paridade / Alcancavel
        bool routePassed = input.RouteCertified && input.SpotReachable;
        bool entryPassed = input.EntryCertified;
        bool routeParityPassed = input.RouteParity;

        if (!input.RouteCertified)
            reasons.Add("TR_ROUTE_NOT_CERTIFIED");
        if (!input.EntryCertified)
            reasons.Add("TR_ENTRY_NOT_CERTIFIED");
        if (!input.RouteParity)
            reasons.Add("TR_ROUTE_PARITY_FAILED");
        if (!input.SpotReachable)
            reasons.Add("TR_SPOT_UNREACHABLE");

        // Safe Redirect ofensivo
        bool safeRedirectPassed = input.SafeRedirect.CountsForRedirectGate && input.SafeRedirect.SafeToRedirect;
        if (!safeRedirectPassed)
        {
            string blockSuffix = input.SafeRedirect.BlockingReasons.Length > 0
                ? string.Join(",", input.SafeRedirect.BlockingReasons)
                : input.SafeRedirect.Status.ToString();
            reasons.Add($"TR_SAFE_REDIRECT_BLOCKED:{input.SafeRedirect.Status}:{blockSuffix}");
            if (input.SafeRedirect.Status is TrSafeRedirectStatus.TR_CONTEXT_UNKNOWN or TrSafeRedirectStatus.TR_OPENING_MISSING)
                contextKnown = false;
        }

        if (input.HasContact || input.TookDamage || input.InCombat || input.HostileUtility)
            reasons.Add("COMBAT_OR_THREAT_ACTIVE");
        if (!input.PlanStable)
            reasons.Add("PLAN_UNSTABLE");
        if (!input.RoleStable)
            reasons.Add("ROLE_UNSTABLE");

        bool teamDistributionPassed = input.TeamDistributionApproved;
        if (!teamDistributionPassed)
            reasons.Add("TR_TEAM_DISTRIBUTION_REJECTED");

        bool reservationPassed = !input.SpotOccupied && !input.ReservedByOther && input.ReservationAvailable;
        if (input.SpotOccupied)
            reasons.Add("NEURAL_SPOT_OCCUPIED");
        if (input.ReservedByOther)
            reasons.Add("TR_SPOT_RESERVED_BY_OTHER");
        if (!input.ReservationAvailable)
            reasons.Add(string.IsNullOrWhiteSpace(input.ReservationRejectReason) ? "TR_RESERVATION_UNAVAILABLE" : input.ReservationRejectReason);

        // Gates de confianca, margem e estabilidade congelados (0.80 / 0.35 / 0.35 / 0.30 / 5)
        bool stateConfPassed = float.IsFinite(input.StateConfidence) && input.StateConfidence >= MinStateConfidence;
        bool sectorConfPassed = float.IsFinite(input.SectorConfidence) && input.SectorConfidence >= MinSectorConfidence;
        bool spotConfPassed = float.IsFinite(input.SpotConfidence) && input.SpotConfidence >= MinSpotConfidence;
        bool jointMarginPassed = float.IsFinite(input.JointMargin) && input.JointMargin >= MinJointMargin;
        bool stabilityPassed = input.StabilityCount >= RequiredStabilityCycles;

        if (!stateConfPassed)
            reasons.Add("STATE_CONF_BELOW_THRESHOLD");
        if (!sectorConfPassed)
            reasons.Add("SECTOR_CONF_BELOW_THRESHOLD");
        if (!spotConfPassed)
            reasons.Add("SPOT_CONF_BELOW_THRESHOLD");
        if (!jointMarginPassed)
            reasons.Add("JOINT_MARGIN_BELOW_THRESHOLD");
        if (!stabilityPassed)
            reasons.Add($"STABILITY_BELOW_{RequiredStabilityCycles}_CYCLES");

        // Budget temporal
        bool budgetPassed = input.BudgetMarginMs.HasValue
            && double.IsFinite(input.BudgetMarginMs.Value)
            && input.BudgetMarginMs.Value >= 0.0;
        if (!budgetPassed)
            reasons.Add("POSITIONING_V3_TR_BUDGET_INSUFFICIENT");

        if (!input.AllCausalFieldsKnown)
        {
            contextKnown = false;
            reasons.Add("TR_CAUSAL_SNAPSHOT_INCOMPLETE");
        }

        if (input.HasActiveMovementOwnerConflict)
            reasons.Add("ACTIVE_MOVEMENT_OWNER_CONFLICT");

        if (!input.CanAcquireNeuralMovementLease)
        {
            reasons.Add(string.IsNullOrWhiteSpace(input.MovementLeaseRejectReason)
                ? "CANNOT_ACQUIRE_NEURAL_MOVEMENT_LEASE"
                : input.MovementLeaseRejectReason);
        }

        if (!input.UtilityFallbackAvailable)
            reasons.Add("UTILITY_FALLBACK_UNAVAILABLE");

        string[] distinctReasons = reasons.Distinct(StringComparer.Ordinal).ToArray();
        bool allBoolGates = stateConfPassed
            && sectorConfPassed
            && spotConfPassed
            && jointMarginPassed
            && stabilityPassed
            && rolePassed
            && c4Passed
            && objectivePassed
            && routePassed
            && entryPassed
            && routeParityPassed
            && safeRedirectPassed
            && teamDistributionPassed
            && budgetPassed
            && reservationPassed
            && contextKnown;

        bool eligible = distinctReasons.Length == 0 && allBoolGates;

        return new TrAuthorityEligibilityEvaluation
        {
            StateConfidencePassed = stateConfPassed,
            SectorConfidencePassed = sectorConfPassed,
            SpotConfidencePassed = spotConfPassed,
            JointMarginPassed = jointMarginPassed,
            StabilityPassed = stabilityPassed,
            RolePassed = rolePassed,
            C4Passed = c4Passed,
            ObjectivePassed = objectivePassed,
            RoutePassed = routePassed,
            EntryPassed = entryPassed,
            RouteParityPassed = routeParityPassed,
            SafeRedirectPassed = safeRedirectPassed,
            TeamDistributionPassed = teamDistributionPassed,
            BudgetPassed = budgetPassed,
            ReservationPassed = reservationPassed,
            ContextKnown = contextKnown,
            Eligible = eligible,
            PrimaryRejectionReason = distinctReasons.Length > 0 ? distinctReasons[0] : string.Empty,
            AllRejectionReasons = distinctReasons,
            StateConfidence = input.StateConfidence,
            SectorConfidence = input.SectorConfidence,
            SpotConfidence = input.SpotConfidence,
            JointMargin = input.JointMargin,
            StabilityCount = input.StabilityCount,
            BudgetMarginMs = FiniteTelemetryNumber.NormalizeDouble(input.BudgetMarginMs),
        };
    }
}
