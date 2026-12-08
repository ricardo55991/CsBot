using System;
using System.Collections.Generic;

namespace CsBotManager;

/// <summary>
/// Decisao explicita de ocupacao de um spot neural durante um grant ativo
/// (Marco 2B.10.17.8). Substitui a leitura do snapshot pre-grant de ocupacao
/// no caminho de grant ativo.
/// </summary>
public enum SpotOccupancyDecision
{
    /// <summary>Nenhum agente dentro do raio de ocupacao.</summary>
    NO_OCCUPANT,

    /// <summary>Apenas o proprio dono do grant esta dentro do raio. Nunca e conflito.</summary>
    SELF_OCCUPANCY_IGNORED,

    /// <summary>Aliado externo dentro do raio, mas com persistencia abaixo do limite.</summary>
    EXTERNAL_TRANSIENT_OCCUPANCY,

    /// <summary>Aliado externo dentro do raio com persistencia acima do limite. Conflito real.</summary>
    EXTERNAL_PERSISTENT_OCCUPANCY,

    /// <summary>Outro slot do mesmo round detem reserva ou destino identico ao spot. Conflito real.</summary>
    EXTERNAL_RESERVED_CONFLICT,

    /// <summary>Ocupante sem identidade confiavel. Fail-closed: tratado como conflito e auditado.</summary>
    OCCUPANT_IDENTITY_UNKNOWN
}

/// <summary>Identidade do dono legitimo do spot no round corrente.</summary>
public sealed record OccupancyOwnerIdentity
{
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int BotSlot { get; init; } = -1;
    public string TransactionId { get; init; } = string.Empty;
    public string ReservationId { get; init; } = string.Empty;
    public string SpotId { get; init; } = string.Empty;
    public int SpotIndex { get; init; } = -1;

    public bool IsIdentityResolved =>
        BotSlot >= 0 && RuntimeRoundInstanceId > 0 && !string.IsNullOrWhiteSpace(SpotId);
}

/// <summary>Identidade de um agente observado dentro do raio de ocupacao.</summary>
public sealed record OccupantIdentity
{
    public int Slot { get; init; } = -1;
    public string ControllerId { get; init; } = string.Empty;
    public string TargetSpotId { get; init; } = string.Empty;
    public string ReservationSpotId { get; init; } = string.Empty;
    public long RoundInstanceId { get; init; }
    public bool IsIdentityResolved { get; init; }
    public float X { get; init; }
    public float Y { get; init; }
    public float Z { get; init; }
    public double DistanceUnits { get; init; } = double.NaN;
    public double RadialVelocity { get; init; }
    public long FirstSeenTick { get; init; } = -1;
    public long CurrentTick { get; init; } = -1;
    public int PersistenceTicks { get; init; }
}

/// <summary>Resultado auditavel da avaliacao de ocupacao.</summary>
public sealed record SpotOccupancyDecisionResult
{
    public SpotOccupancyDecision Decision { get; init; } = SpotOccupancyDecision.NO_OCCUPANT;
    public string SpotId { get; init; } = string.Empty;
    public int OwnerSlot { get; init; } = -1;
    public int OccupantSlot { get; init; } = -1;
    public int PersistenceTicks { get; init; }
    public double OccupantDistanceUnits { get; init; } = -1.0;
    public string Reason { get; init; } = string.Empty;
    public string Nature { get; init; } = PositioningV3OccupancyOwnership.NatureReal;
}

/// <summary>
/// Avaliador puro e deterministico de propriedade de ocupacao de spot neural.
/// Nao altera estado, nao emite telemetria e nao depende de tempo de parede.
/// </summary>
public static class PositioningV3OccupancyOwnership
{
    public const string NatureReal = "REAL";

    /// <summary>Conflito real de ocupacao. Somente estes casos podem gerar SPOT_OCCUPIED.</summary>
    public static bool IsConflict(SpotOccupancyDecision decision) =>
        decision is SpotOccupancyDecision.EXTERNAL_PERSISTENT_OCCUPANCY
            or SpotOccupancyDecision.EXTERNAL_RESERVED_CONFLICT
            or SpotOccupancyDecision.OCCUPANT_IDENTITY_UNKNOWN;

    /// <summary>
    /// Precedencia: (1) remove o proprio dono; (2) sem externos no raio devolve
    /// SELF_OCCUPANCY_IGNORED ou NO_OCCUPANT; (3) reserva/destino conflitante;
    /// (4) identidade desconhecida; (5) persistente vence; (6) transitorio.
    /// </summary>
    public static SpotOccupancyDecisionResult Evaluate(
        OccupancyOwnerIdentity owner,
        IReadOnlyList<OccupantIdentity>? occupants,
        IReadOnlyList<NeuralSpotReservation>? roundReservations,
        double radiusUnits,
        int persistenceTicks)
    {
        string spotId = owner?.SpotId ?? string.Empty;
        int ownerSlot = owner?.BotSlot ?? -1;
        long ownerRound = owner?.RuntimeRoundInstanceId ?? 0;
        double radius = radiusUnits > 0.0 ? radiusUnits : PositioningV3SpotOccupancyTracker.RadiusUnits;
        int persistenceLimit = persistenceTicks > 0 ? persistenceTicks : PositioningV3SpotOccupancyTracker.PersistenceTicks;

        if (string.IsNullOrWhiteSpace(spotId))
        {
            return new SpotOccupancyDecisionResult
            {
                Decision = SpotOccupancyDecision.NO_OCCUPANT,
                SpotId = spotId,
                OwnerSlot = ownerSlot,
                Reason = "SPOT_ID_UNRESOLVED"
            };
        }

        bool selfInside = false;
        var externals = new List<OccupantIdentity>(4);

        if (occupants != null)
        {
            for (int i = 0; i < occupants.Count; i++)
            {
                var o = occupants[i];
                if (o == null) continue;

                bool isSelf = ownerSlot >= 0 && o.Slot == ownerSlot && o.RoundInstanceId == ownerRound;
                if (isSelf)
                {
                    // Regra 1: presenca do proprio dono nunca conflita nem incrementa persistencia.
                    if (IsInsideRadius(o, radius)) selfInside = true;
                    continue;
                }

                if (!IsInsideRadius(o, radius)) continue;
                externals.Add(o);
            }
        }

        if (externals.Count == 0)
        {
            return new SpotOccupancyDecisionResult
            {
                Decision = selfInside
                    ? SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED
                    : SpotOccupancyDecision.NO_OCCUPANT,
                SpotId = spotId,
                OwnerSlot = ownerSlot,
                OccupantSlot = selfInside ? ownerSlot : -1,
                PersistenceTicks = 0,
                OccupantDistanceUnits = selfInside ? ClosestSelfDistance(occupants, ownerSlot, ownerRound) : -1.0,
                Reason = selfInside ? "OWNER_ONLY_OCCUPANT" : "NO_OCCUPANT_IN_RADIUS"
            };
        }

        // Regra 3a: reserva de outro slot no mesmo round para o mesmo spot.
        OccupantIdentity? reservedConflict = FindReservedConflict(externals, roundReservations, spotId, ownerSlot, ownerRound);
        if (reservedConflict != null)
        {
            return Build(reservedConflict, SpotOccupancyDecision.EXTERNAL_RESERVED_CONFLICT,
                "EXTERNAL_RESERVATION_OR_DESTINATION_CONFLICT", spotId, ownerSlot);
        }

        // Regra 3b: qualquer externo sem identidade confiavel -> fail-closed auditado.
        for (int i = 0; i < externals.Count; i++)
        {
            if (!externals[i].IsIdentityResolved)
            {
                return Build(externals[i], SpotOccupancyDecision.OCCUPANT_IDENTITY_UNKNOWN,
                    "OCCUPANT_IDENTITY_UNRESOLVED", spotId, ownerSlot);
            }
        }

        // Regra 3c/3d: persistente vence transitorio.
        OccupantIdentity chosen = externals[0];
        for (int i = 1; i < externals.Count; i++)
        {
            var c = externals[i];
            if (c.PersistenceTicks > chosen.PersistenceTicks) chosen = c;
            else if (c.PersistenceTicks == chosen.PersistenceTicks && c.DistanceUnits < chosen.DistanceUnits) chosen = c;
        }

        if (chosen.PersistenceTicks < persistenceLimit)
        {
            return Build(chosen, SpotOccupancyDecision.EXTERNAL_TRANSIENT_OCCUPANCY,
                "EXTERNAL_TRANSIENT_BELOW_PERSISTENCE", spotId, ownerSlot);
        }

        return Build(chosen, SpotOccupancyDecision.EXTERNAL_PERSISTENT_OCCUPANCY,
            "EXTERNAL_PERSISTENT_AT_OR_ABOVE_PERSISTENCE", spotId, ownerSlot);
    }

    /// <summary>Mapeia a decisao para o estado legado usado pela telemetria de execucao de rota.</summary>
    public static SpotOccupancyState ToLegacyState(SpotOccupancyDecision decision) => decision switch
    {
        SpotOccupancyDecision.NO_OCCUPANT => SpotOccupancyState.None,
        SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED => SpotOccupancyState.OwnReservationOnly,
        SpotOccupancyDecision.EXTERNAL_TRANSIENT_OCCUPANCY => SpotOccupancyState.TransientPassThrough,
        SpotOccupancyDecision.EXTERNAL_RESERVED_CONFLICT => SpotOccupancyState.ReservedAllyConflict,
        SpotOccupancyDecision.EXTERNAL_PERSISTENT_OCCUPANCY => SpotOccupancyState.PersistentConflict,
        SpotOccupancyDecision.OCCUPANT_IDENTITY_UNKNOWN => SpotOccupancyState.PersistentConflict,
        _ => SpotOccupancyState.None
    };

    private static SpotOccupancyDecisionResult Build(
        OccupantIdentity occupant,
        SpotOccupancyDecision decision,
        string reason,
        string spotId,
        int ownerSlot) => new()
        {
            Decision = decision,
            SpotId = spotId,
            OwnerSlot = ownerSlot,
            OccupantSlot = occupant.Slot,
            PersistenceTicks = occupant.PersistenceTicks,
            OccupantDistanceUnits = occupant.DistanceUnits,
            Reason = reason
        };

    private static OccupantIdentity? FindReservedConflict(
        IReadOnlyList<OccupantIdentity> externals,
        IReadOnlyList<NeuralSpotReservation>? reservations,
        string spotId,
        int ownerSlot,
        long ownerRound)
    {
        // Destino/reserva declarada pelo proprio ocupante externo.
        for (int i = 0; i < externals.Count; i++)
        {
            var o = externals[i];
            if (!string.IsNullOrWhiteSpace(o.TargetSpotId)
                && string.Equals(o.TargetSpotId, spotId, StringComparison.OrdinalIgnoreCase))
            {
                return o;
            }
            if (!string.IsNullOrWhiteSpace(o.ReservationSpotId)
                && string.Equals(o.ReservationSpotId, spotId, StringComparison.OrdinalIgnoreCase))
            {
                return o;
            }
        }

        if (reservations == null || reservations.Count == 0) return null;

        for (int i = 0; i < reservations.Count; i++)
        {
            var r = reservations[i];
            if (r == null) continue;
            if (!IsLiveReservation(r.State)) continue;
            if (r.RuntimeRoundInstanceId != ownerRound) continue;
            if (r.BotSlot == ownerSlot) continue;
            if (!string.Equals(r.SpotId, spotId, StringComparison.OrdinalIgnoreCase)) continue;

            // Reserva de outro slot: localiza o ocupante correspondente para auditoria.
            for (int j = 0; j < externals.Count; j++)
            {
                if (externals[j].Slot == r.BotSlot) return externals[j];
            }

            return new OccupantIdentity
            {
                Slot = r.BotSlot,
                ReservationSpotId = r.SpotId,
                RoundInstanceId = r.RuntimeRoundInstanceId,
                IsIdentityResolved = true,
                DistanceUnits = -1.0,
                PersistenceTicks = 0
            };
        }

        return null;
    }

    private static bool IsLiveReservation(NeuralSpotReservationState state) =>
        state is NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE;

    private static bool IsInsideRadius(OccupantIdentity occupant, double radius)
    {
        double d = occupant.DistanceUnits;
        if (double.IsNaN(d)) return true;   // distancia desconhecida: nao descarta (fail-closed)
        if (d < 0.0) return false;          // sentinela de "nao aplicavel"
        return d <= radius;
    }

    private static double ClosestSelfDistance(IReadOnlyList<OccupantIdentity>? occupants, int ownerSlot, long ownerRound)
    {
        double best = -1.0;
        if (occupants == null) return best;
        for (int i = 0; i < occupants.Count; i++)
        {
            var o = occupants[i];
            if (o == null) continue;
            if (o.Slot != ownerSlot || o.RoundInstanceId != ownerRound) continue;
            if (double.IsNaN(o.DistanceUnits) || o.DistanceUnits < 0.0) continue;
            if (best < 0.0 || o.DistanceUnits < best) best = o.DistanceUnits;
        }
        return best;
    }
}
