using System;
using System.Collections.Generic;

namespace CsBotManager;

/// <summary>Classificacao de ocupacao pos-grant de um spot neural (§FASE F).</summary>
public enum SpotOccupancyState
{
    None,
    TransientPassThrough,
    PersistentConflict,
    OwnReservationOnly,
    ReservedAllyConflict,
    Intermittent,
}

/// <summary>
/// Rastreia ocupacao de spot por tick, distinguindo travessia transitoria de conflito
/// real persistente. Nunca altera comportamento de Utility ou leases.
/// </summary>
public sealed class PositioningV3SpotOccupancyTracker
{
    public const double RadiusUnits = 180.0;
    public const int PersistenceTicks = 15;
    public const int IntermittentWindowTicks = 64;

    private sealed class Track
    {
        public long FirstSeenTick = -1;
        public double LastDistance = double.NaN;
        public double RadialVelocityAway = 0.0;
        public int EntryCount;
        public long LastEntryTick = -1;
        public bool Inside;
    }

    private readonly object _gate = new();
    private readonly Dictionary<(long Round, string SpotId, int Slot), Track> _tracks = new();

    public void ClearRound(long runtimeRoundInstanceId)
    {
        lock (_gate)
        {
            var keys = new List<(long, string, int)>();
            foreach (var k in _tracks.Keys)
            {
                if (k.Round == runtimeRoundInstanceId) keys.Add(k);
            }
            foreach (var k in keys) _tracks.Remove(k);
        }
    }

    public void ResetAll()
    {
        lock (_gate) { _tracks.Clear(); }
    }

    /// <summary>
    /// Observa todos os aliados em relacao ao spot e devolve a classificacao agregada.
    /// O proprio dono nunca gera conflito. Conflito real persistente prevalece.
    /// </summary>
    public SpotOccupancyState Observe(
        long runtimeRoundInstanceId,
        string spotId,
        int ownerSlot,
        IReadOnlyList<(int Slot, float X, float Y, float Z, string TargetSpotId)> mates,
        float spotX,
        float spotY,
        float spotZ,
        long tick)
    {
        if (string.IsNullOrWhiteSpace(spotId)) return SpotOccupancyState.None;

        bool sawTransient = false;
        bool sawIntermittent = false;
        bool sawPersistent = false;
        bool sawReservedAlly = false;
        bool sawOwnPresence = false;

        lock (_gate)
        {
            foreach (var mate in mates)
            {
                if (mate.Slot == ownerSlot)
                {
                    // Presenca do proprio dono no raio nao e conflito.
                    double dOwn = Dist3(mate.X, mate.Y, mate.Z, spotX, spotY, spotZ);
                    if (dOwn <= RadiusUnits) sawOwnPresence = true;
                    continue;
                }

                double dist = Dist3(mate.X, mate.Y, mate.Z, spotX, spotY, spotZ);
                var key = (runtimeRoundInstanceId, spotId, mate.Slot);
                if (!_tracks.TryGetValue(key, out var tr))
                {
                    tr = new Track();
                    _tracks[key] = tr;
                }

                double radialVel = 0.0;
                if (!double.IsNaN(tr.LastDistance) && dist > tr.LastDistance)
                {
                    radialVel = dist - tr.LastDistance;   // aproximacao negativa, afastamento positiva
                }
                tr.RadialVelocityAway = radialVel;
                tr.LastDistance = dist;

                bool inside = dist <= RadiusUnits;
                if (inside && !tr.Inside)
                {
                    tr.EntryCount++;
                    tr.LastEntryTick = tick;
                    if (tr.FirstSeenTick < 0) tr.FirstSeenTick = tick;
                }
                if (!inside) tr.FirstSeenTick = -1;
                tr.Inside = inside;

                if (!inside) continue;

                bool targetIsSpot = !string.IsNullOrWhiteSpace(mate.TargetSpotId)
                    && string.Equals(mate.TargetSpotId, spotId, StringComparison.OrdinalIgnoreCase);
                if (targetIsSpot)
                {
                    sawReservedAlly = true;
                    continue;
                }

                long insideTicks = tr.FirstSeenTick >= 0 ? tick - tr.FirstSeenTick : 0;
                bool intermittent = tr.EntryCount >= 2
                    && tr.LastEntryTick >= 0
                    && (tick - tr.LastEntryTick) <= IntermittentWindowTicks;

                if (insideTicks >= PersistenceTicks || intermittent)
                {
                    if (intermittent && insideTicks < PersistenceTicks) sawIntermittent = true;
                    else sawPersistent = true;
                }
                else if (radialVel > 0.0)
                {
                    sawTransient = true;
                }
                else
                {
                    // Parado dentro do raio sem destino no spot: trata como persistente parcial.
                    sawPersistent |= insideTicks >= PersistenceTicks;
                }
            }
        }

        if (sawPersistent) return SpotOccupancyState.PersistentConflict;
        if (sawIntermittent) return SpotOccupancyState.Intermittent;
        if (sawReservedAlly) return SpotOccupancyState.ReservedAllyConflict;
        if (sawTransient) return SpotOccupancyState.TransientPassThrough;
        if (sawOwnPresence) return SpotOccupancyState.OwnReservationOnly;
        return SpotOccupancyState.None;
    }

    private static double Dist3(float x1, float y1, float z1, float x2, float y2, float z2) =>
        Math.Sqrt((x2 - x1) * (double)(x2 - x1) + (y2 - y1) * (double)(y2 - y1) + (z2 - z1) * (double)(z2 - z1));
}
