using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

/// <summary>Estados do ciclo de vida de uma reserva de spot neural (Marco 2B.10.17.7 §FASE E).</summary>
public enum NeuralSpotReservationState
{
    CREATED,
    ACTIVE,
    RELEASED,
    ROLLED_BACK,
    EXPIRED,
    FAILED,
}

/// <summary>
/// Reserva transacional de um spot neural por um grant autoritativo.
/// Criada em CREATED antes de liberar a Utility e antes de iniciar a rota neural;
/// promovida a ACTIVE somente depois de a rota neural iniciar.
/// </summary>
public sealed record NeuralSpotReservation
{
    public string ReservationId { get; init; } = string.Empty;
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public int BotSlot { get; init; }
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string SpotId { get; init; } = string.Empty;
    public int SpotIndex { get; init; } = -1;
    public string Sector { get; init; } = string.Empty;
    public string TransactionId { get; init; } = string.Empty;
    public string LeaseId { get; init; } = string.Empty;
    public long CreatedTick { get; init; }
    public long ActivatedTick { get; init; } = -1;
    public long ExpiresAtTick { get; init; } = long.MaxValue;
    public string Role { get; init; } = string.Empty;
    public string RouteId { get; init; } = string.Empty;
    public int ObjectiveRevision { get; init; }
    public string C4Revision { get; init; } = string.Empty;
    public string LeaseOwner { get; init; } = string.Empty;
    public string ReservationOwner { get; init; } = string.Empty;
    public NeuralSpotReservationState State { get; init; } = NeuralSpotReservationState.CREATED;
    public string ReleaseReason { get; init; } = string.Empty;
    public long ReleaseTick { get; init; } = -1;
    public int RenewCount { get; init; }
}

/// <summary>
/// Registro em memoria das reservas de spot neural, com dono unico de liberacao e idempotencia.
/// Nao altera Utility, leases, NavMesh, ONNX, dataset ou thresholds.
/// </summary>
public sealed class PositioningV3NeuralSpotReservationRegistry
{
    private readonly object _gate = new();
    private readonly Dictionary<(long Round, string SpotId), NeuralSpotReservation> _byRoundSpot = new();
    private readonly List<NeuralSpotReservation> _history = new();
    private string _runId = string.Empty;

    public int ActiveCount
    {
        get { lock (_gate) { return _byRoundSpot.Count; } }
    }

    public IReadOnlyList<NeuralSpotReservation> History
    {
        get { lock (_gate) { return _history.ToArray(); } }
    }

    public void ResetRun(string runId)
    {
        lock (_gate)
        {
            _runId = runId ?? string.Empty;
            _byRoundSpot.Clear();
            _history.Clear();
        }
    }

    /// <summary>Pre-checagem somente leitura usada antes de iniciar a transacao (passo 5).</summary>
    public bool CanCreate(long runtimeRoundInstanceId, string spotId, int requestingSlot, out string failReason)
    {
        failReason = string.Empty;
        if (string.IsNullOrWhiteSpace(spotId))
        {
            failReason = "SPOT_ID_EMPTY";
            return false;
        }
        if (requestingSlot <= 0)
        {
            failReason = "INVALID_BOT_SLOT";
            return false;
        }
        lock (_gate)
        {
            if (_byRoundSpot.TryGetValue((runtimeRoundInstanceId, spotId), out var existing)
                && existing.State is NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)
            {
                if (existing.BotSlot != requestingSlot)
                {
                    failReason = $"SPOT_ALREADY_RESERVED_BY_SLOT_{existing.BotSlot}";
                    return false;
                }
                failReason = "SPOT_ALREADY_RESERVED_BY_SELF";
                return false;
            }
        }
        return true;
    }

    public bool TryCreate(NeuralSpotReservation requested, out NeuralSpotReservation created, out string failReason)
    {
        created = requested ?? new NeuralSpotReservation();
        failReason = string.Empty;
        if (requested == null)
        {
            failReason = "REQUEST_NULL";
            return false;
        }
        if (string.IsNullOrWhiteSpace(requested.SpotId))
        {
            failReason = "SPOT_ID_EMPTY";
            return false;
        }

        lock (_gate)
        {
            var key = (requested.RuntimeRoundInstanceId, requested.SpotId);
            if (_byRoundSpot.TryGetValue(key, out var existing)
                && existing.State is NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)
            {
                if (existing.BotSlot == requested.BotSlot && existing.State == NeuralSpotReservationState.CREATED)
                {
                    created = existing;   // idempotente para o mesmo dono
                    return true;
                }
                failReason = $"SPOT_ALREADY_RESERVED_BY_SLOT_{existing.BotSlot}";
                return false;
            }

            var reservation = requested with
            {
                ReservationId = string.IsNullOrWhiteSpace(requested.ReservationId)
                    ? $"nres_r{requested.RuntimeRoundInstanceId}_s{requested.BotSlot}"
                    : requested.ReservationId,
                LeaseOwner = string.IsNullOrWhiteSpace(requested.LeaseOwner) ? $"slot_{requested.BotSlot}" : requested.LeaseOwner,
                ReservationOwner = string.IsNullOrWhiteSpace(requested.ReservationOwner) ? $"slot_{requested.BotSlot}" : requested.ReservationOwner,
                State = NeuralSpotReservationState.CREATED,
                ActivatedTick = -1,
                ReleaseTick = -1,
                ReleaseReason = string.Empty,
                RenewCount = 0,
            };
            _byRoundSpot[key] = reservation;
            _history.Add(reservation);
            created = reservation;
            return true;
        }
    }

    /// <summary>CREATED -> ACTIVE. Somente apos a rota neural iniciar (passo 13).</summary>
    public bool TryActivate(long runtimeRoundInstanceId, string spotId, int ownerSlot, long tick)
    {
        lock (_gate)
        {
            var key = (runtimeRoundInstanceId, spotId);
            if (!_byRoundSpot.TryGetValue(key, out var cur)) return false;
            if (cur.BotSlot != ownerSlot) return false;
            if (cur.State == NeuralSpotReservationState.ACTIVE) return true;
            if (cur.State != NeuralSpotReservationState.CREATED) return false;
            var next = cur with { State = NeuralSpotReservationState.ACTIVE, ActivatedTick = tick };
            _byRoundSpot[key] = next;
            _history.Add(next);
            return true;
        }
    }

    /// <summary>True quando o spot esta reservado por OUTRO slot. Nunca conflita com o proprio dono.</summary>
    public bool IsReservedByOther(long runtimeRoundInstanceId, string spotId, int requestingSlot)
    {
        if (string.IsNullOrWhiteSpace(spotId)) return false;
        lock (_gate)
        {
            if (!_byRoundSpot.TryGetValue((runtimeRoundInstanceId, spotId), out var r)) return false;
            if (r.State is NeuralSpotReservationState.RELEASED
                or NeuralSpotReservationState.ROLLED_BACK
                or NeuralSpotReservationState.EXPIRED
                or NeuralSpotReservationState.FAILED)
            {
                return false;
            }
            return r.BotSlot != requestingSlot;
        }
    }

    public bool TryRenew(long runtimeRoundInstanceId, string spotId, int ownerSlot, long tick)
    {
        lock (_gate)
        {
            var key = (runtimeRoundInstanceId, spotId);
            if (!_byRoundSpot.TryGetValue(key, out var cur)) return false;
            if (cur.BotSlot != ownerSlot) return false;
            if (cur.State is not (NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)) return false;
            if (tick > cur.ExpiresAtTick) return false;
            var next = cur with { RenewCount = cur.RenewCount + 1 };
            _byRoundSpot[key] = next;
            _history.Add(next);
            return true;
        }
    }

    /// <summary>
    /// Liberacao idempotente com dono unico. Devolve alreadyReleased = true e NAO
    /// produz um segundo evento terminal quando ja liberada.
    /// </summary>
    public bool Release(
        long runtimeRoundInstanceId,
        string spotId,
        int ownerSlot,
        long tick,
        string reason,
        out NeuralSpotReservation released,
        out bool alreadyReleased)
    {
        released = new NeuralSpotReservation();
        alreadyReleased = false;
        if (string.IsNullOrWhiteSpace(spotId)) return false;

        lock (_gate)
        {
            var key = (runtimeRoundInstanceId, spotId);
            if (!_byRoundSpot.TryGetValue(key, out var cur))
            {
                alreadyReleased = true;
                return false;
            }
            if (cur.BotSlot != ownerSlot) return false;

            if (cur.State is NeuralSpotReservationState.RELEASED
                or NeuralSpotReservationState.ROLLED_BACK
                or NeuralSpotReservationState.EXPIRED)
            {
                released = cur;
                alreadyReleased = true;
                return false;
            }

            var next = cur with
            {
                State = reason != null && reason.StartsWith("ROLLBACK", StringComparison.OrdinalIgnoreCase)
                    ? NeuralSpotReservationState.ROLLED_BACK
                    : NeuralSpotReservationState.RELEASED,
                ReleaseReason = reason ?? string.Empty,
                ReleaseTick = tick,
            };
            _byRoundSpot[key] = next;
            _history.Add(next);
            released = next;
            return true;
        }
    }

    /// <summary>Libera todas as reservas de um round no fim do round. Nunca vaza entre rounds.</summary>
    public int ReleaseAllForRound(long runtimeRoundInstanceId, long tick, string reason)
    {
        int releasedCount = 0;
        lock (_gate)
        {
            var keys = _byRoundSpot.Keys.Where(k => k.Round == runtimeRoundInstanceId).ToList();
            foreach (var key in keys)
            {
                var cur = _byRoundSpot[key];
                if (cur.State is NeuralSpotReservationState.RELEASED
                    or NeuralSpotReservationState.ROLLED_BACK
                    or NeuralSpotReservationState.EXPIRED)
                {
                    continue;
                }
                var next = cur with
                {
                    State = NeuralSpotReservationState.RELEASED,
                    ReleaseReason = reason ?? "ROUND_END",
                    ReleaseTick = tick,
                };
                _byRoundSpot[key] = next;
                _history.Add(next);
                releasedCount++;
            }
            // Remove entradas encerradas do round para impedir qualquer leitura futura.
            foreach (var key in keys) _byRoundSpot.Remove(key);
        }
        return releasedCount;
    }

    public IReadOnlyList<NeuralSpotReservation> Snapshot(long runtimeRoundInstanceId)
    {
        lock (_gate)
        {
            return _byRoundSpot
                .Where(kv => kv.Key.Round == runtimeRoundInstanceId)
                .Select(kv => kv.Value)
                .ToArray();
        }
    }

    public int ExpireStaleReservations(long runtimeRoundInstanceId, long currentTick)
    {
        int expiredCount = 0;
        lock (_gate)
        {
            var keys = _byRoundSpot.Keys.Where(k => k.Round == runtimeRoundInstanceId).ToList();
            foreach (var key in keys)
            {
                var cur = _byRoundSpot[key];
                if (cur.State is not (NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE))
                    continue;
                if (currentTick <= cur.ExpiresAtTick)
                    continue;
                var next = cur with
                {
                    State = NeuralSpotReservationState.EXPIRED,
                    ReleaseReason = "RESERVATION_EXPIRED",
                    ReleaseTick = currentTick,
                };
                _byRoundSpot[key] = next;
                _history.Add(next);
                expiredCount++;
            }
        }
        return expiredCount;
    }

    public int ReleaseAllForOwnerSlot(long runtimeRoundInstanceId, int ownerSlot, long tick, string reason)
    {
        int releasedCount = 0;
        lock (_gate)
        {
            var keys = _byRoundSpot
                .Where(kv => kv.Key.Round == runtimeRoundInstanceId && kv.Value.BotSlot == ownerSlot)
                .Select(kv => kv.Key)
                .ToList();
            foreach (var key in keys)
            {
                var cur = _byRoundSpot[key];
                if (cur.State is not (NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE))
                    continue;
                var next = cur with
                {
                    State = NeuralSpotReservationState.RELEASED,
                    ReleaseReason = reason ?? "OWNER_RELEASED",
                    ReleaseTick = tick,
                };
                _byRoundSpot[key] = next;
                _history.Add(next);
                releasedCount++;
            }
        }
        return releasedCount;
    }

    public int InvalidateOnRevisionChange(
        long runtimeRoundInstanceId,
        int currentObjectiveRevision,
        string currentC4Revision,
        long tick,
        string reason)
    {
        int releasedCount = 0;
        lock (_gate)
        {
            var keys = _byRoundSpot.Keys.Where(k => k.Round == runtimeRoundInstanceId).ToList();
            foreach (var key in keys)
            {
                var cur = _byRoundSpot[key];
                if (cur.State is not (NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE))
                    continue;
                bool objChanged = cur.ObjectiveRevision > 0 && currentObjectiveRevision > 0 && cur.ObjectiveRevision != currentObjectiveRevision;
                bool c4Changed = !string.IsNullOrWhiteSpace(cur.C4Revision)
                    && !string.IsNullOrWhiteSpace(currentC4Revision)
                    && !string.Equals(cur.C4Revision, currentC4Revision, StringComparison.Ordinal);
                if (!objChanged && !c4Changed) continue;
                var next = cur with
                {
                    State = NeuralSpotReservationState.RELEASED,
                    ReleaseReason = objChanged ? "OBJECTIVE_REVISION_CHANGED" : "C4_REVISION_CHANGED",
                    ReleaseTick = tick,
                };
                _byRoundSpot[key] = next;
                _history.Add(next);
                releasedCount++;
            }
        }
        return releasedCount;
    }

    public IReadOnlyCollection<string> GetActiveReservedSpotIdsForOther(long runtimeRoundInstanceId, int requestingSlot)
    {
        lock (_gate)
        {
            return _byRoundSpot
                .Where(kv => kv.Key.Round == runtimeRoundInstanceId
                    && kv.Value.BotSlot != requestingSlot
                    && kv.Value.State is NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)
                .Select(kv => kv.Value.SpotId)
                .ToArray();
        }
    }
}
