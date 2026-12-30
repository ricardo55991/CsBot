using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Utility;

public sealed record UtilityValueDecision(
    bool ShouldThrow,
    float UtilityScore,
    string UtilityKind,
    string TargetSectorId,
    string Reason);

public sealed record PendingUtilityAssignment(
    string ReservationId,
    int ThrowerSlot,
    CsTeam Team,
    string UtilityKind,
    string TargetSectorId,
    int ReassignAttempts,
    float AssignedAt);

/// <summary>
/// Avalia valor contextual real de Smoke/Flash/Molotov/HE/Decoy (Item 21)
/// e garante reatribuição controlada se o lançador morrer antes de soltar a granada.
/// </summary>
public sealed class UtilityPlayScheduler
{
    private readonly object _gate = new();
    private readonly Dictionary<int, PendingUtilityAssignment> _pendingBySlot = new();

    public void ResetForRound()
    {
        lock (_gate)
        {
            _pendingBySlot.Clear();
        }
    }

    public static UtilityValueDecision EvaluatePlayValue(
        string utilityKind,
        string sectorId,
        CsTeam team,
        bool isAttackExecutePhase,
        bool hasConfirmedEnemyPressureInSector,
        float roundTimeRemaining,
        IReadOnlyList<ActiveUtilityEffect> activeEffects,
        float now,
        bool isBombPlanted = false,
        bool isDefuseThreatConfirmed = false,
        float bombTimeRemaining = -1f,
        bool isThrowerInSafePostPlantPosition = true)
    {
        string kind = UtilityLifecycleTracker.NormalizeUtilityKind(utilityKind);
        if (string.IsNullOrEmpty(kind) || string.IsNullOrEmpty(sectorId))
        {
            return new UtilityValueDecision(false, 0f, kind, sectorId, "MissingKindOrSector");
        }

        // Nunca gastar utilitária redundante em setor já coberto pelo mesmo efeito ativo
        bool duplicateActive = activeEffects.Any(e =>
            e.ExpectedExpiresAt > now &&
            string.Equals(e.UtilityKind, kind, StringComparison.OrdinalIgnoreCase) &&
            string.Equals(e.SectorId, sectorId, StringComparison.OrdinalIgnoreCase));
        if (duplicateActive)
        {
            return new UtilityValueDecision(false, 0f, kind, sectorId, "DuplicateActiveEffectInSector");
        }

        string molReason = string.Empty;
        float score = kind switch
        {
            "smoke" => ComputeSmokeScore(team, isAttackExecutePhase, hasConfirmedEnemyPressureInSector, roundTimeRemaining),
            "molotov" => ComputeMolotovScore(team, isAttackExecutePhase, hasConfirmedEnemyPressureInSector, activeEffects, sectorId, now, isBombPlanted, isDefuseThreatConfirmed, bombTimeRemaining, isThrowerInSafePostPlantPosition, out molReason),
            "flashbang" => (isAttackExecutePhase || hasConfirmedEnemyPressureInSector) ? 0.80f : 0.25f,
            "hegrenade" => hasConfirmedEnemyPressureInSector ? 0.85f : 0.15f, // HE só com informação real de inimigo
            "decoy" => (!isAttackExecutePhase && roundTimeRemaining > 40f) ? 0.35f : 0.05f,
            _ => 0f
        };

        bool ok = score >= 0.55f;
        string reason = !string.IsNullOrEmpty(molReason) ? molReason : (ok ? "PositiveUtilityValue" : $"LowValue({score:F2})");
        return new UtilityValueDecision(ok, score, kind, sectorId, reason);
    }

    private static float ComputeSmokeScore(CsTeam team, bool isAttackExecutePhase, bool enemyPressure, float roundTimeRemaining)
    {
        if (team == CsTeam.Terrorist)
        {
            if (isAttackExecutePhase) return 0.92f;
            return roundTimeRemaining <= 25f ? 0.70f : 0.30f;
        }
        if (enemyPressure) return 0.88f;
        return roundTimeRemaining > 75f ? 0.65f : 0.35f;
    }

    private static float ComputeMolotovScore(
        CsTeam team,
        bool isAttackExecutePhase,
        bool enemyPressure,
        IReadOnlyList<ActiveUtilityEffect> activeEffects,
        string sectorId,
        float now,
        bool isBombPlanted,
        bool isDefuseThreatConfirmed,
        float bombTimeRemaining,
        bool isThrowerInSafePostPlantPosition,
        out string reason)
    {
        // Molotov reativa/delay vale muito quando há pressão real ou ameaça de defuse
        bool smokeAlreadyBlocking = activeEffects.Any(e =>
            e.ExpectedExpiresAt > now &&
            e.UtilityKind == "smoke" &&
            string.Equals(e.SectorId, sectorId, StringComparison.OrdinalIgnoreCase));

        if (team == CsTeam.Terrorist && isBombPlanted)
        {
            if (isDefuseThreatConfirmed)
            {
                reason = "DefuseThreatConfirmed_MolotovDeny";
                return 0.95f;
            }
            if (!isThrowerInSafePostPlantPosition)
            {
                reason = "PostPlantUnsafePosition_KeepFirearm";
                return 0.35f;
            }
            if (enemyPressure)
            {
                reason = smokeAlreadyBlocking ? "PostPlantEnemyPressureOverSmoke" : "PostPlantEnemyPressure";
                return smokeAlreadyBlocking ? 0.82f : 0.90f;
            }
            if (bombTimeRemaining >= 0f && bombTimeRemaining <= 10.5f)
            {
                reason = $"PostPlantFinalDelayWindow(bomb={bombTimeRemaining:F1}s)";
                return 0.72f;
            }
            reason = "PreserveMolotovForPostPlantDefuse";
            return 0.28f;
        }

        if (enemyPressure)
        {
            reason = smokeAlreadyBlocking ? "EnemyPressureOverSmoke" : "EnemyPressureConfirmed";
            return smokeAlreadyBlocking ? 0.82f : 0.90f;
        }
        if (team == CsTeam.Terrorist && isAttackExecutePhase)
        {
            reason = "ExecuteSiteClearMolotov";
            return 0.68f;
        }
        reason = team == CsTeam.Terrorist ? "PreserveMolotovNoPressure" : "PreserveCtMolotovNoPressure";
        return team == CsTeam.Terrorist ? 0.25f : 0.25f;
    }

    public void TrackPending(PendingUtilityAssignment assignment)
    {
        lock (_gate)
        {
            _pendingBySlot[assignment.ThrowerSlot] = assignment;
        }
    }

    public bool TryPeekPending(int throwerSlot, out PendingUtilityAssignment? assignment)
    {
        lock (_gate)
        {
            return _pendingBySlot.TryGetValue(throwerSlot, out assignment);
        }
    }

    public void MarkReleased(int throwerSlot)
    {
        lock (_gate)
        {
            _pendingBySlot.Remove(throwerSlot);
        }
    }

    public PendingUtilityAssignment? OnThrowerDiedAndReassign(
        int deadSlot,
        UtilityLifecycleTracker tracker,
        Func<string, CsTeam, int?> selectFallbackSlot,
        float now)
    {
        PendingUtilityAssignment? prev;
        lock (_gate)
        {
            if (!_pendingBySlot.TryGetValue(deadSlot, out prev)) return null;
            _pendingBySlot.Remove(deadSlot);
        }

        tracker.CancelReservation(prev.ReservationId, "ThrowerDiedBeforeRelease");
        if (prev.ReassignAttempts >= 2) return null;

        int? nextSlot = selectFallbackSlot(prev.UtilityKind, prev.Team);
        if (!nextSlot.HasValue || nextSlot.Value == deadSlot) return null;

        var newRes = tracker.TryClaimReservation(nextSlot.Value, prev.Team, prev.UtilityKind, prev.TargetSectorId, now);
        if (newRes == null) return null;

        var reassigned = new PendingUtilityAssignment(
            newRes.ReservationId,
            nextSlot.Value,
            prev.Team,
            prev.UtilityKind,
            prev.TargetSectorId,
            prev.ReassignAttempts + 1,
            now);

        lock (_gate)
        {
            _pendingBySlot[nextSlot.Value] = reassigned;
        }
        return reassigned;
    }
}
