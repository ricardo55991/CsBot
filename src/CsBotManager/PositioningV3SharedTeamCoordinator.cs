using System;
using System.Collections.Generic;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace CsBotManager;

/// <summary>
/// Macrofase 2B.10.25 (Stage 1: TR_TWO_BOT) — Camada unificada de coordenação compartilhada
/// de reservas atômicas, alvos ativos (Neurais + Utility AI), anti-deadlock cross-route,
/// seleção alternativa Top-5 com identidade independente (14 gates) e paridade causal Shadow/Authority.
/// </summary>
public sealed record SharedTeamActiveTarget
{
    public long RuntimeRoundInstanceId { get; init; }
    public int BotSlot { get; init; }
    public string Team { get; init; } = "TR";
    public string ControllerType { get; init; } = "UTILITY_AI"; // NEURAL or UTILITY_AI
    public string SpotId { get; init; } = string.Empty;
    public string Sector { get; init; } = string.Empty;
    public string Role { get; init; } = string.Empty;
    public string RouteId { get; init; } = string.Empty;
    public string RouteHash { get; init; } = string.Empty;
    public int ObjectiveRevision { get; init; }
    public string C4Revision { get; init; } = string.Empty;
    public long UpdatedTick { get; init; }
    public IReadOnlyList<RouteWaypoint> ActiveRouteWaypoints { get; init; } = Array.Empty<RouteWaypoint>();
}

public sealed record SharedCoordinationCheckResult
{
    public bool Allowed { get; init; }
    public string PrimaryReason { get; init; } = string.Empty;
    public string[] Reasons { get; init; } = Array.Empty<string>();
    public bool DuplicateTargetConflict { get; init; }
    public bool ReservationConflict { get; init; }
    public bool PersistentOccupancyConflict { get; init; }
    public bool CrossRouteDeadlockConflict { get; init; }
    public int? ConflictingSlot { get; init; }
}

/// <summary>
/// Resultado individualizado dos 14 gates obrigatórios para cada candidato Top-5 (Rank-1..5),
/// preservando identidade completamente independente de rota, certificado e orçamento.
/// </summary>
public sealed record Top5FourteenGatesResult
{
    [JsonPropertyName("stability")] public bool Stability { get; init; }
    [JsonPropertyName("role")] public bool Role { get; init; }
    [JsonPropertyName("side")] public bool Side { get; init; }
    [JsonPropertyName("sector")] public bool Sector { get; init; }
    [JsonPropertyName("route")] public bool Route { get; init; }
    [JsonPropertyName("entry")] public bool Entry { get; init; }
    [JsonPropertyName("budget")] public bool Budget { get; init; }
    [JsonPropertyName("c4")] public bool C4 { get; init; }
    [JsonPropertyName("objective")] public bool Objective { get; init; }
    [JsonPropertyName("safe_redirect")] public bool SafeRedirect { get; init; }
    [JsonPropertyName("team_distribution")] public bool TeamDistribution { get; init; }
    [JsonPropertyName("reservation")] public bool Reservation { get; init; }
    [JsonPropertyName("occupancy")] public bool Occupancy { get; init; }
    [JsonPropertyName("cross_route_deadlock")] public bool CrossRouteDeadlock { get; init; }

    [JsonPropertyName("all_14_passed")]
    public bool AllPassed =>
        Stability && Role && Side && Sector && Route && Entry && Budget
        && C4 && Objective && SafeRedirect && TeamDistribution
        && Reservation && Occupancy && CrossRouteDeadlock;

    public string FirstFailureReason()
    {
        if (!Stability) return "ALT_GATE_STABILITY_FAILED";
        if (!Role) return "ALT_GATE_ROLE_FAILED";
        if (!Side) return "ALT_GATE_SIDE_FAILED";
        if (!Sector) return "ALT_GATE_SECTOR_FAILED";
        if (!Route) return "ALT_GATE_ROUTE_FAILED";
        if (!Entry) return "ALT_GATE_ENTRY_FAILED";
        if (!Budget) return "ALT_GATE_BUDGET_FAILED";
        if (!C4) return "ALT_GATE_C4_FAILED";
        if (!Objective) return "ALT_GATE_OBJECTIVE_FAILED";
        if (!SafeRedirect) return "ALT_GATE_SAFE_REDIRECT_FAILED";
        if (!TeamDistribution) return "ALT_GATE_TEAM_DISTRIBUTION_FAILED";
        if (!Reservation) return "ALT_GATE_RESERVATION_FAILED";
        if (!Occupancy) return "ALT_GATE_OCCUPANCY_FAILED";
        if (!CrossRouteDeadlock) return "ALT_GATE_CROSS_ROUTE_DEADLOCK_FAILED";
        return string.Empty;
    }
}

public sealed record TrTop5AlternativeAuditRecord
{
    [JsonPropertyName("spot_id")] public string SpotId { get; init; } = string.Empty;
    [JsonPropertyName("spot_index")] public int SpotIndex { get; init; } = -1;
    [JsonPropertyName("original_rank")] public int OriginalRank { get; init; }
    [JsonPropertyName("spot_specific_stability_streak")] public int SpotSpecificStabilityStreak { get; init; }
    [JsonPropertyName("route_id")] public string RouteId { get; init; } = string.Empty;
    [JsonPropertyName("route_hash")] public string RouteHash { get; init; } = string.Empty;
    [JsonPropertyName("entry_certificate_hash")] public string EntryCertificateHash { get; init; } = string.Empty;
    [JsonPropertyName("snapshot_hash")] public string SnapshotHash { get; init; } = string.Empty;
    [JsonPropertyName("budget_margin_ms")] public double BudgetMarginMs { get; init; } = double.NaN;
    [JsonPropertyName("rank1_rejection_reason")] public string Rank1RejectionReason { get; init; } = string.Empty;
    [JsonPropertyName("gates_14")] public Top5FourteenGatesResult Gates14 { get; init; } = new();
    [JsonPropertyName("final_decision")] public string FinalDecision { get; init; } = "REJECTED_FAIL_CLOSED";
}

public sealed record TrTop5CandidateEvaluationInput
{
    public int OriginalRank { get; init; }
    public int SpotIndex { get; init; } = -1;
    public string SpotId { get; init; } = string.Empty;
    public string Sector { get; init; } = string.Empty;
    public int SpotSpecificStabilityStreak { get; init; }
    public string RouteId { get; init; } = string.Empty;
    public string RouteHash { get; init; } = string.Empty;
    public string EntryCertificateHash { get; init; } = string.Empty;
    public double BudgetMarginMs { get; init; } = double.NaN;
    public Top5FourteenGatesResult Gates14 { get; init; } = new();
    public PreparedNeuralRoute? PreparedRoute { get; init; }
}

public sealed record TrTop5SelectionOutcome
{
    public bool Selected { get; init; }
    public bool UsedAlternativeFailover { get; init; }
    public TrTop5CandidateEvaluationInput? SelectedCandidate { get; init; }
    public string Rank1RejectionReason { get; init; } = string.Empty;
    public string FinalDecision { get; init; } = "FAIL_CLOSED_TO_UTILITY";
    public IReadOnlyList<TrTop5AlternativeAuditRecord> AuditTrail { get; init; } = Array.Empty<TrTop5AlternativeAuditRecord>();
}

/// <summary>
/// Snapshot causal determinístico de paridade Shadow vs Authority sobre o MESMO tick/snapshot.
/// </summary>
public sealed record CausalParitySnapshot
{
    [JsonPropertyName("snapshot_hash")] public string SnapshotHash { get; init; } = string.Empty;
    [JsonPropertyName("objective_revision")] public int ObjectiveRevision { get; init; }
    [JsonPropertyName("c4_revision")] public string C4Revision { get; init; } = string.Empty;
    [JsonPropertyName("candidates")] public string[] Candidates { get; init; } = Array.Empty<string>();
    [JsonPropertyName("ranking")] public string[] Ranking { get; init; } = Array.Empty<string>();
    [JsonPropertyName("winner")] public string[] Winner { get; init; } = Array.Empty<string>();
    [JsonPropertyName("rejection_reasons")] public Dictionary<string, string> RejectionReasons { get; init; } = new(StringComparer.Ordinal);
    [JsonPropertyName("reservations")] public string[] Reservations { get; init; } = Array.Empty<string>();
    [JsonPropertyName("active_targets")] public string[] ActiveTargets { get; init; } = Array.Empty<string>();
}

public sealed record CausalParityComparison
{
    public bool SameCausalSnapshot { get; init; }
    public bool FullParity { get; init; }
    public string[] MismatchedFields { get; init; } = Array.Empty<string>();
}

public sealed class PositioningV3SharedTeamCoordinator
{
    public const double PersistentOccupancyRadiusUnits = 180.0;
    public const double CrossRouteProximityThresholdUnits = 42.0;

    private readonly object _gate = new();
    private readonly Dictionary<(long Round, int Slot), SharedTeamActiveTarget> _activeTargets = new();
    private readonly List<TrTop5AlternativeAuditRecord> _alternativeAuditHistory = new();

    public string Team { get; }
    public PositioningV3NeuralSpotReservationRegistry Reservations { get; }

    public int ObservedPersistentOccupancyCount { get; private set; }
    public int CommittedDuplicateTargetCount { get; private set; }
    public int GrantCommittedDespiteKnownPersistentOccupancyCount { get; private set; }
    public int UnresolvedReservationConflictCount { get; private set; }
    public int CrossRouteDeadlockRejectedCount { get; private set; }

    public PositioningV3SharedTeamCoordinator(string team, PositioningV3NeuralSpotReservationRegistry reservations)
    {
        Team = string.IsNullOrWhiteSpace(team) ? "TR" : team.Trim().ToUpperInvariant();
        Reservations = reservations ?? throw new ArgumentNullException(nameof(reservations));
    }

    public IReadOnlyList<TrTop5AlternativeAuditRecord> AlternativeAuditHistory
    {
        get { lock (_gate) { return _alternativeAuditHistory.ToArray(); } }
    }

    public void ResetRun(string runId)
    {
        lock (_gate)
        {
            _activeTargets.Clear();
            _alternativeAuditHistory.Clear();
            ObservedPersistentOccupancyCount = 0;
            CommittedDuplicateTargetCount = 0;
            GrantCommittedDespiteKnownPersistentOccupancyCount = 0;
            UnresolvedReservationConflictCount = 0;
            CrossRouteDeadlockRejectedCount = 0;
        }
    }

    public void ResetRound(long runtimeRoundInstanceId, long tick, string reason = "ROUND_END")
    {
        lock (_gate)
        {
            var keys = _activeTargets.Keys.Where(k => k.Round == runtimeRoundInstanceId).ToList();
            foreach (var k in keys) _activeTargets.Remove(k);
        }
        Reservations.ReleaseAllForRound(runtimeRoundInstanceId, tick, reason);
    }

    public void RecordObservedPersistentOccupancy()
    {
        lock (_gate) { ObservedPersistentOccupancyCount++; }
    }

    public void UpsertActiveTarget(SharedTeamActiveTarget target)
    {
        if (target == null || target.BotSlot <= 0 || string.IsNullOrWhiteSpace(target.SpotId)) return;
        lock (_gate)
        {
            _activeTargets[(target.RuntimeRoundInstanceId, target.BotSlot)] = target;
        }
    }

    public void ClearActiveTarget(long runtimeRoundInstanceId, int botSlot)
    {
        lock (_gate)
        {
            _activeTargets.Remove((runtimeRoundInstanceId, botSlot));
        }
    }

    public int ReleaseSlotState(long runtimeRoundInstanceId, int botSlot, long tick, string reason)
    {
        ClearActiveTarget(runtimeRoundInstanceId, botSlot);
        return Reservations.ReleaseAllForOwnerSlot(runtimeRoundInstanceId, botSlot, tick, reason);
    }

    public int ExpireAndSynchronizeLifecycle(
        long runtimeRoundInstanceId,
        long currentTick,
        int currentObjectiveRevision,
        string currentC4Revision,
        IReadOnlySet<int>? aliveSlots = null)
    {
        int released = Reservations.ExpireStaleReservations(runtimeRoundInstanceId, currentTick);
        released += Reservations.InvalidateOnRevisionChange(
            runtimeRoundInstanceId, currentObjectiveRevision, currentC4Revision, currentTick, "REVISION_CHANGED");

        if (aliveSlots != null)
        {
            List<int> deadTargetSlots;
            lock (_gate)
            {
                deadTargetSlots = _activeTargets.Keys
                    .Where(k => k.Round == runtimeRoundInstanceId && !aliveSlots.Contains(k.Slot))
                    .Select(k => k.Slot)
                    .ToList();
            }
            foreach (int slot in deadTargetSlots)
            {
                released += ReleaseSlotState(runtimeRoundInstanceId, slot, currentTick, "OWNER_DEAD");
            }
            foreach (var res in Reservations.Snapshot(runtimeRoundInstanceId))
            {
                if ((res.State is NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)
                    && !aliveSlots.Contains(res.BotSlot))
                {
                    released += ReleaseSlotState(runtimeRoundInstanceId, res.BotSlot, currentTick, "OWNER_DEAD");
                }
            }
        }
        return released;
    }

    public IReadOnlyList<SharedTeamActiveTarget> SnapshotActiveTargets(long runtimeRoundInstanceId)
    {
        lock (_gate)
        {
            return _activeTargets
                .Where(kv => kv.Key.Round == runtimeRoundInstanceId)
                .Select(kv => kv.Value)
                .OrderBy(t => t.BotSlot)
                .ToArray();
        }
    }

    public IReadOnlyCollection<string> GetReservedSpotIdsForOther(long runtimeRoundInstanceId, int requestingSlot)
    {
        return Reservations.GetActiveReservedSpotIdsForOther(runtimeRoundInstanceId, requestingSlot);
    }

    /// <summary>
    /// Verificação atômica pré-commit: garante NO_DUPLICATE_TARGET, NO_SAME_SPOT_RESERVATION,
    /// NO_CAUSAL_OCCUPANCY_INTERSECTION e NO_CROSS_ROUTE_DEADLOCK.
    /// </summary>
    public SharedCoordinationCheckResult EvaluatePreCommit(
        long runtimeRoundInstanceId,
        int candidateSlot,
        string candidateSpotId,
        bool knownPersistentOccupancy,
        IReadOnlyList<RouteWaypoint>? candidateWaypoints = null,
        IReadOnlySet<int>? utilityDisplaceableSlots = null)
    {
        var reasons = new List<string>();
        bool dupTarget = false;
        bool resConflict = false;
        bool occConflict = false;
        bool deadlockConflict = false;
        int? conflictingSlot = null;

        if (string.IsNullOrWhiteSpace(candidateSpotId))
        {
            return new SharedCoordinationCheckResult
            {
                Allowed = false,
                PrimaryReason = "EMPTY_CANDIDATE_SPOT",
                Reasons = new[] { "EMPTY_CANDIDATE_SPOT" }
            };
        }

        if (Reservations.IsReservedByOther(runtimeRoundInstanceId, candidateSpotId, candidateSlot))
        {
            resConflict = true;
            reasons.Add("SPOT_RESERVED_BY_OTHER_NEURAL_BOT");
        }

        lock (_gate)
        {
            foreach (var kv in _activeTargets)
            {
                if (kv.Key.Round != runtimeRoundInstanceId || kv.Key.Slot == candidateSlot) continue;
                var other = kv.Value;
                bool isOtherNeural = string.Equals(other.ControllerType, "NEURAL", StringComparison.OrdinalIgnoreCase);
                bool canDisplaceUtility = !isOtherNeural
                    && utilityDisplaceableSlots != null
                    && utilityDisplaceableSlots.Contains(other.BotSlot);

                if (string.Equals(other.SpotId, candidateSpotId, StringComparison.OrdinalIgnoreCase) && !canDisplaceUtility)
                {
                    dupTarget = true;
                    conflictingSlot ??= other.BotSlot;
                    reasons.Add($"DUPLICATE_ACTIVE_TARGET_SLOT_{other.BotSlot}");
                }

                if (isOtherNeural
                    && candidateWaypoints != null && candidateWaypoints.Count >= 2
                    && other.ActiveRouteWaypoints != null && other.ActiveRouteWaypoints.Count >= 2
                    && HasCrossRouteDeadlock(candidateWaypoints, other.ActiveRouteWaypoints))
                {
                    deadlockConflict = true;
                    conflictingSlot ??= other.BotSlot;
                    CrossRouteDeadlockRejectedCount++;
                    reasons.Add($"CROSS_ROUTE_DEADLOCK_SLOT_{other.BotSlot}");
                }
            }
        }

        if (knownPersistentOccupancy)
        {
            occConflict = true;
            RecordObservedPersistentOccupancy();
            reasons.Add("KNOWN_PERSISTENT_TEAMMATE_OCCUPANCY");
        }

        var distinct = reasons.Distinct(StringComparer.Ordinal).ToArray();
        return new SharedCoordinationCheckResult
        {
            Allowed = distinct.Length == 0,
            PrimaryReason = distinct.Length > 0 ? distinct[0] : string.Empty,
            Reasons = distinct,
            DuplicateTargetConflict = dupTarget,
            ReservationConflict = resConflict,
            PersistentOccupancyConflict = occConflict,
            CrossRouteDeadlockConflict = deadlockConflict,
            ConflictingSlot = conflictingSlot,
        };
    }

    /// <summary>
    /// Commit atômico de reserva + alvo neural ativo sob lock único (SINGLE_RESERVATION_OWNER).
    /// </summary>
    public bool TryAtomicReserveAndCommitTarget(
        NeuralSpotReservation requestedReservation,
        SharedTeamActiveTarget neuralTarget,
        bool knownPersistentOccupancy,
        out NeuralSpotReservation createdReservation,
        out string failReason)
    {
        createdReservation = new NeuralSpotReservation();
        failReason = string.Empty;
        if (requestedReservation == null || neuralTarget == null)
        {
            failReason = "NULL_RESERVATION_OR_TARGET";
            return false;
        }

        lock (_gate)
        {
            var check = EvaluatePreCommit(
                requestedReservation.RuntimeRoundInstanceId,
                requestedReservation.BotSlot,
                requestedReservation.SpotId,
                knownPersistentOccupancy,
                neuralTarget.ActiveRouteWaypoints);
            if (!check.Allowed)
            {
                failReason = check.PrimaryReason;
                return false;
            }

            if (!Reservations.TryCreate(requestedReservation, out createdReservation, out failReason))
            {
                return false;
            }

            _activeTargets[(neuralTarget.RuntimeRoundInstanceId, neuralTarget.BotSlot)] = neuralTarget with
            {
                ControllerType = "NEURAL",
            };
            return true;
        }
    }

    /// <summary>
    /// Failover Top-5 (Rank-1 -> Rank-2..5) exigindo revalidação completa dos 14 gates
    /// e identidade de rota/certificado/orçamento estritamente independente do Rank-1.
    /// </summary>
    public TrTop5SelectionOutcome SelectFromTop5WithIndependentIdentity(
        string snapshotHash,
        IReadOnlyList<TrTop5CandidateEvaluationInput> rankedCandidates,
        string rank1RejectionReason)
    {
        var trail = new List<TrTop5AlternativeAuditRecord>();
        if (rankedCandidates == null || rankedCandidates.Count == 0)
        {
            return new TrTop5SelectionOutcome
            {
                Selected = false,
                UsedAlternativeFailover = false,
                Rank1RejectionReason = rank1RejectionReason ?? string.Empty,
                FinalDecision = "FAIL_CLOSED_TO_UTILITY",
                AuditTrail = trail,
            };
        }

        var rank1 = rankedCandidates[0];
        string effRank1Rej = !string.IsNullOrWhiteSpace(rank1RejectionReason)
            ? rank1RejectionReason
            : rank1.Gates14.FirstFailureReason();

        foreach (var cand in rankedCandidates)
        {
            bool isAlt = cand.OriginalRank > 1;
            bool independentIdentity = true;
            if (isAlt)
            {
                // Nunca herdar route_hash ou entry_certificate_hash do Rank-1 se o spot mudou
                if (!string.Equals(cand.SpotId, rank1.SpotId, StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(rank1.RouteHash)
                        && string.Equals(cand.RouteHash, rank1.RouteHash, StringComparison.Ordinal))
                    {
                        independentIdentity = false;
                    }
                    if (!string.IsNullOrWhiteSpace(rank1.EntryCertificateHash)
                        && string.Equals(cand.EntryCertificateHash, rank1.EntryCertificateHash, StringComparison.Ordinal))
                    {
                        independentIdentity = false;
                    }
                }
                if (string.IsNullOrWhiteSpace(cand.RouteId)
                    || string.IsNullOrWhiteSpace(cand.RouteHash)
                    || string.IsNullOrWhiteSpace(cand.EntryCertificateHash)
                    || !double.IsFinite(cand.BudgetMarginMs))
                {
                    independentIdentity = false;
                }
            }

            bool approved = cand.Gates14.AllPassed && independentIdentity;
            string decision = approved
                ? (isAlt ? "SELECTED_ALTERNATIVE_CERTIFIED" : "SELECTED_RANK1_CERTIFIED")
                : (!independentIdentity ? "REJECTED_INHERITED_OR_MISSING_ROUTE_IDENTITY" : $"REJECTED:{cand.Gates14.FirstFailureReason()}");

            var rec = new TrTop5AlternativeAuditRecord
            {
                SpotId = cand.SpotId,
                SpotIndex = cand.SpotIndex,
                OriginalRank = cand.OriginalRank,
                SpotSpecificStabilityStreak = cand.SpotSpecificStabilityStreak,
                RouteId = cand.RouteId,
                RouteHash = cand.RouteHash,
                EntryCertificateHash = cand.EntryCertificateHash,
                SnapshotHash = snapshotHash ?? string.Empty,
                BudgetMarginMs = double.IsFinite(cand.BudgetMarginMs) ? Math.Round(cand.BudgetMarginMs, 3) : -999999.0,
                Rank1RejectionReason = isAlt ? effRank1Rej : string.Empty,
                Gates14 = cand.Gates14,
                FinalDecision = decision,
            };
            trail.Add(rec);
            lock (_gate) { _alternativeAuditHistory.Add(rec); }

            if (approved)
            {
                return new TrTop5SelectionOutcome
                {
                    Selected = true,
                    UsedAlternativeFailover = isAlt,
                    SelectedCandidate = cand,
                    Rank1RejectionReason = isAlt ? effRank1Rej : string.Empty,
                    FinalDecision = decision,
                    AuditTrail = trail,
                };
            }
        }

        return new TrTop5SelectionOutcome
        {
            Selected = false,
            UsedAlternativeFailover = false,
            Rank1RejectionReason = effRank1Rej,
            FinalDecision = "FAIL_CLOSED_TO_UTILITY",
            AuditTrail = trail,
        };
    }

    /// <summary>
    /// Detecta deadlock cross-route entre dois bots do mesmo time cujas rotas se cruzam em sentidos opostos.
    /// </summary>
    public static bool HasCrossRouteDeadlock(
        IReadOnlyList<RouteWaypoint> routeA,
        IReadOnlyList<RouteWaypoint> routeB)
    {
        if (routeA == null || routeB == null || routeA.Count < 2 || routeB.Count < 2) return false;
        for (int i = 0; i < routeA.Count - 1; i++)
        {
            var a1 = routeA[i];
            var a2 = routeA[i + 1];
            double ax = a2.X - a1.X, ay = a2.Y - a1.Y;
            double aLen = Math.Sqrt(ax * ax + ay * ay);
            if (aLen < 1.0) continue;

            for (int j = 0; j < routeB.Count - 1; j++)
            {
                var b1 = routeB[j];
                var b2 = routeB[j + 1];
                if (Math.Abs(((a1.Z + a2.Z) * 0.5) - ((b1.Z + b2.Z) * 0.5)) > 64.0) continue;

                double bx = b2.X - b1.X, by = b2.Y - b1.Y;
                double bLen = Math.Sqrt(bx * bx + by * by);
                if (bLen < 1.0) continue;

                double cos = (ax * bx + ay * by) / (aLen * bLen);
                if (cos > -0.5) continue; // Apenas fluxos head-on / opostos (>= 120 deg)

                if (SegmentsIntersectOrClose2D(a1.X, a1.Y, a2.X, a2.Y, b1.X, b1.Y, b2.X, b2.Y, CrossRouteProximityThresholdUnits))
                {
                    return true;
                }
            }
        }
        return false;
    }

    private static bool SegmentsIntersectOrClose2D(
        double ax1, double ay1, double ax2, double ay2,
        double bx1, double by1, double bx2, double by2,
        double threshold)
    {
        if (ProperIntersect2D(ax1, ay1, ax2, ay2, bx1, by1, bx2, by2)) return true;
        double d1 = PointToSegmentDist2D(ax1, ay1, bx1, by1, bx2, by2);
        double d2 = PointToSegmentDist2D(ax2, ay2, bx1, by1, bx2, by2);
        double d3 = PointToSegmentDist2D(bx1, by1, ax1, ay1, ax2, ay2);
        double d4 = PointToSegmentDist2D(bx2, by2, ax1, ay1, ax2, ay2);
        return Math.Min(Math.Min(d1, d2), Math.Min(d3, d4)) <= threshold;
    }

    private static bool ProperIntersect2D(
        double ax1, double ay1, double ax2, double ay2,
        double bx1, double by1, double bx2, double by2)
    {
        double o1 = Cross2D(ax1, ay1, ax2, ay2, bx1, by1);
        double o2 = Cross2D(ax1, ay1, ax2, ay2, bx2, by2);
        double o3 = Cross2D(bx1, by1, bx2, by2, ax1, ay1);
        double o4 = Cross2D(bx1, by1, bx2, by2, ax2, ay2);
        return ((o1 > 0 && o2 < 0) || (o1 < 0 && o2 > 0))
            && ((o3 > 0 && o4 < 0) || (o3 < 0 && o4 > 0));
    }

    private static double Cross2D(double x1, double y1, double x2, double y2, double x3, double y3)
        => (x2 - x1) * (y3 - y1) - (y2 - y1) * (x3 - x1);

    private static double PointToSegmentDist2D(double px, double py, double x1, double y1, double x2, double y2)
    {
        double dx = x2 - x1, dy = y2 - y1;
        double len2 = dx * dx + dy * dy;
        if (len2 < 1e-6) return Math.Sqrt((px - x1) * (px - x1) + (py - y1) * (py - y1));
        double t = Math.Clamp(((px - x1) * dx + (py - y1) * dy) / len2, 0.0, 1.0);
        double cx = x1 + t * dx, cy = y1 + t * dy;
        return Math.Sqrt((px - cx) * (px - cx) + (py - cy) * (py - cy));
    }

    public static string ComputeCausalSnapshotHash(
        long runtimeRoundId,
        long tick,
        int objectiveRevision,
        string c4Revision,
        IEnumerable<string> candidateKeys)
    {
        var sb = new StringBuilder();
        sb.Append(runtimeRoundId).Append('|')
          .Append(tick).Append('|')
          .Append(objectiveRevision).Append('|')
          .Append(c4Revision ?? string.Empty).Append('|');
        foreach (var k in candidateKeys.OrderBy(x => x, StringComparer.Ordinal))
        {
            sb.Append(k).Append(';');
        }
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    public static string ComputeEntryCertificateHash(PreparedNeuralRoute? route)
    {
        if (route?.EntryCertification == null) return string.Empty;
        var ec = route.EntryCertification;
        string raw = $"{route.RouteId}|{route.WaypointSequenceSha256}|{ec.Executable}|{ec.FirstWaypointAreaId}|{ec.FailureReason}|{route.ExpectedDistance:F2}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }

    /// <summary>
    /// Audita paridade Shadow vs Authority estritamente sobre o MESMO snapshot_hash nos 9 campos obrigatórios.
    /// </summary>
    public static CausalParityComparison EvaluateShadowAuthorityParity(
        CausalParitySnapshot shadow,
        CausalParitySnapshot authority)
    {
        if (shadow == null || authority == null
            || string.IsNullOrWhiteSpace(shadow.SnapshotHash)
            || !string.Equals(shadow.SnapshotHash, authority.SnapshotHash, StringComparison.Ordinal))
        {
            return new CausalParityComparison
            {
                SameCausalSnapshot = false,
                FullParity = false,
                MismatchedFields = new[] { "snapshot_hash" },
            };
        }

        var mismatches = new List<string>();
        if (shadow.ObjectiveRevision != authority.ObjectiveRevision) mismatches.Add("objective_revision");
        if (!string.Equals(shadow.C4Revision, authority.C4Revision, StringComparison.Ordinal)) mismatches.Add("c4_revision");
        if (!shadow.Candidates.SequenceEqual(authority.Candidates, StringComparer.Ordinal)) mismatches.Add("candidates");
        if (!shadow.Ranking.SequenceEqual(authority.Ranking, StringComparer.Ordinal)) mismatches.Add("ranking");
        if (!shadow.Winner.SequenceEqual(authority.Winner, StringComparer.Ordinal)) mismatches.Add("winner");
        if (!DictionariesEqual(shadow.RejectionReasons, authority.RejectionReasons)) mismatches.Add("rejection_reasons");
        if (!shadow.Reservations.SequenceEqual(authority.Reservations, StringComparer.Ordinal)) mismatches.Add("reservations");
        if (!shadow.ActiveTargets.SequenceEqual(authority.ActiveTargets, StringComparer.Ordinal)) mismatches.Add("active_targets");

        return new CausalParityComparison
        {
            SameCausalSnapshot = true,
            FullParity = mismatches.Count == 0,
            MismatchedFields = mismatches.ToArray(),
        };
    }

    private static bool DictionariesEqual(Dictionary<string, string> a, Dictionary<string, string> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var kv in a)
        {
            if (!b.TryGetValue(kv.Key, out var val) || !string.Equals(kv.Value, val, StringComparison.Ordinal))
                return false;
        }
        return true;
    }

    public const double MaxSameSiteTradeDistanceUnits = 1450.0;

    /// <summary>
    /// Macrofase 2B.10.25-R2 (Ajuste 1): Classificador deterministico de validade geometrica do par.
    /// Retorna exclusivamente TECHNICALLY_COORDINATABLE_PAIR, GEOMETRICALLY_COMPATIBLE_PAIR ou motivo de rejeicao.
    /// Nunca declara TACTICALLY_VALIDATED_PAIR sem instrumentacao de yaw/pitch/watch-arc/LOS.
    /// </summary>
    public static (string PairLevel, string Classification) ClassifyPairLevelGeometry(
        string spotA, string sectorA, float ax, float ay,
        string spotB, string sectorB, float bx, float by)
    {
        if (string.IsNullOrWhiteSpace(spotA) || string.IsNullOrWhiteSpace(spotB))
            return ("SINGLE_BOT_NO_PARTNER", "SINGLE_BOT_NO_PARTNER");
        if (string.Equals(spotA, spotB, StringComparison.OrdinalIgnoreCase))
            return ("REJECTED", "DUPLICATE_SPOT");

        double dx = ax - bx;
        double dy = ay - by;
        double d2d = Math.Sqrt(dx * dx + dy * dy);
        if (d2d < CrossRouteProximityThresholdUnits)
            return ("REJECTED", "CROSS_ROUTE_CONFLICT");
        if (d2d < PersistentOccupancyRadiusUnits)
            return ("REJECTED", "REDUNDANT_PAIR");

        string secA = NormalizeCanonicalSectorTag(sectorA);
        string secB = NormalizeCanonicalSectorTag(sectorB);
        bool sameSite = string.Equals(secA, secB, StringComparison.OrdinalIgnoreCase);
        bool oppositeSites = (secA == "A" && secB == "B") || (secA == "B" && secB == "A");

        if (sameSite && d2d > MaxSameSiteTradeDistanceUnits)
            return ("REJECTED", "TRADE_DISTANCE_INVALID");
        if (oppositeSites)
            return ("TECHNICALLY_COORDINATABLE_PAIR", "OBJECTIVE_INCOHERENT");

        return ("GEOMETRICALLY_COMPATIBLE_PAIR", "GEOMETRICALLY_COMPATIBLE_PAIR");
    }

    public bool TryGetActiveNeuralPartnerForRound(long runtimeRoundInstanceId, int candidateSlot, out SharedTeamActiveTarget? partner)
    {
        lock (_gate)
        {
            partner = _activeTargets.Values
                .Where(t => t.RuntimeRoundInstanceId == runtimeRoundInstanceId
                    && t.BotSlot != candidateSlot
                    && string.Equals(t.ControllerType, "NEURAL", StringComparison.OrdinalIgnoreCase))
                .OrderBy(t => t.BotSlot)
                .FirstOrDefault();
            return partner != null;
        }
    }

    public static string ComputeSnapshotHash(
        long runtimeRoundInstanceId,
        int tick,
        int planRevision,
        string bombRevision,
        IReadOnlyList<string> items)
    {
        string joined = items == null || items.Count == 0 ? string.Empty : string.Join("|", items);
        string payload = $"{runtimeRoundInstanceId}|{tick}|{planRevision}|{bombRevision ?? string.Empty}|{joined}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(payload))).ToLowerInvariant();
    }

    private static string NormalizeCanonicalSectorTag(string? sec)
    {
        if (string.IsNullOrWhiteSpace(sec)) return "UNKNOWN";
        string u = sec.Trim().ToUpperInvariant();
        if (u is "A" or "B" or "MID") return u;
        if (u.Contains("PAL") || u.Contains("RAMPA") || u.Contains("BOMBSITE A")) return "A";
        if (u.Contains("APART") || u.Contains("BOMBSITE B")) return "B";
        return "MID";
    }
}
