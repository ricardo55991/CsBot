using System;
using System.Collections.Generic;

namespace CsBotManager;

/// <summary>Origem concreta da posicao usada na avaliacao de ocupacao (Marco 2B.10.17.9 §FASE A).</summary>
public enum OccupancyPositionSource
{
    UNKNOWN = 0,
    LIVE_PAWN_POSITION = 1,
    AUTHORITY_TICK_POSITION = 2,
    CANARY_SESSION_POSITION = 3
}

/// <summary>Classificacoes permitidas de ocupacao pos-grant (Marco 2B.10.17.9 §FASE B).</summary>
public enum SpotOccupancyClassification
{
    NO_EXTERNAL_OCCUPANT,
    SELF_OCCUPANCY_IGNORED,
    EXTERNAL_TRANSIENT_OCCUPANCY,
    EXTERNAL_PERSISTENT_OCCUPANCY,
    EXTERNAL_RESERVED_CONFLICT,
    EXTERNAL_TARGET_CONFLICT,
    OCCUPANT_POSITION_UNKNOWN
}

/// <summary>Entrada por slot vivo do mesmo time, independente de sessao Opening Canary.</summary>
public sealed record RuntimeSlotInput
{
    public int Slot { get; init; } = -1;
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string Team { get; init; } = string.Empty;
    public string ControllerId { get; init; } = string.Empty;
    public bool IsAlive { get; init; }
    public bool HasLivePawnPosition { get; init; }
    public float LiveX { get; init; }
    public float LiveY { get; init; }
    public float LiveZ { get; init; }
    public bool HasOpeningSession { get; init; }
    public bool HasMovementLease { get; init; }
    public string CurrentTargetSpot { get; init; } = string.Empty;
    public string CurrentRouteId { get; init; } = string.Empty;
}

/// <summary>Estado auditavel de um ocupante materializado no tick.</summary>
public sealed record RuntimeOccupantState
{
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public long ServerTick { get; init; }
    public int Slot { get; init; } = -1;
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string Team { get; init; } = string.Empty;
    public bool IsAlive { get; init; }
    public float PositionX { get; init; }
    public float PositionY { get; init; }
    public float PositionZ { get; init; }
    public OccupancyPositionSource PositionSource { get; init; } = OccupancyPositionSource.UNKNOWN;
    public string ControllerId { get; init; } = string.Empty;
    public string CurrentTargetSpot { get; init; } = string.Empty;
    public string CurrentRouteId { get; init; } = string.Empty;
    public string ReservationSpot { get; init; } = string.Empty;
    public int ReservationOwnerSlot { get; init; } = -1;
    public double DistanceToFrozenNeuralSpot { get; init; } = -1.0;
    public bool HasOpeningSession { get; init; }
    public bool HasMovementLease { get; init; }
    public bool IsNeuralGrantOwner { get; init; }
    public long FirstSeenTickInsideRadius { get; init; } = -1;
    public int PersistenceTicks { get; init; }

    public bool HasPosition => PositionSource != OccupancyPositionSource.UNKNOWN;
}

/// <summary>
/// Fonte unica de posicoes para ocupacao pos-grant. Materializa todos os slots vivos do
/// mesmo time, inclusive os que nao possuem sessao Opening Canary (Marco 2B.10.17.9 §FASE A).
/// </summary>
public sealed class PositioningV3RuntimeOccupancySnapshot
{
    public const string PositionLivePawn = "LIVE_PAWN_POSITION";
    public const string PositionAuthorityTick = "AUTHORITY_TICK_POSITION";
    public const string PositionCanarySession = "CANARY_SESSION_POSITION";
    public const string PositionUnknown = "UNKNOWN";

    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int ScoreRoundId { get; init; }
    public long ServerTick { get; init; }
    public string Team { get; init; } = string.Empty;
    public string SpotId { get; init; } = string.Empty;
    public float SpotX { get; init; }
    public float SpotY { get; init; }
    public float SpotZ { get; init; }
    public int OwnerSlot { get; init; } = -1;
    public IReadOnlyList<RuntimeOccupantState> Occupants { get; init; } = Array.Empty<RuntimeOccupantState>();

    public int LiveSlotCount { get; init; }
    public int PositionedSlotCount { get; init; }
    public int UnknownSlotCount { get; init; }
    public IReadOnlyList<int> UnknownSlots { get; init; } = Array.Empty<int>();
    public bool AllLiveSlotsPositioned => UnknownSlotCount == 0;

    public RuntimeOccupantState? OccupantFor(int slot)
    {
        for (int i = 0; i < Occupants.Count; i++)
        {
            if (Occupants[i].Slot == slot) return Occupants[i];
        }
        return null;
    }

    /// <summary>
    /// Materializa o snapshot do tick. Prioridade de posicao:
    /// LIVE_PAWN_POSITION &gt; AUTHORITY_TICK_POSITION &gt; CANARY_SESSION_POSITION &gt; UNKNOWN.
    /// Bots mortos e slots sem identidade nunca entram como ocupantes.
    /// </summary>
    public static PositioningV3RuntimeOccupancySnapshot Capture(
        string runId,
        long runtimeRoundInstanceId,
        int scoreRoundId,
        long serverTick,
        string team,
        string spotId,
        float spotX,
        float spotY,
        float spotZ,
        int ownerSlot,
        IReadOnlyList<RuntimeSlotInput>? slots,
        IReadOnlyList<NeuralSpotReservation>? reservations,
        IReadOnlyDictionary<int, (float X, float Y, float Z)>? authorityTickPositions = null,
        IReadOnlyDictionary<int, (float X, float Y, float Z)>? canarySessionPositions = null,
        PositioningV3OccupancyPersistenceMap? persistence = null)
    {
        var occupants = new List<RuntimeOccupantState>(slots?.Count ?? 0);
        var unknownSlots = new List<int>();
        int live = 0, positioned = 0;

        if (slots != null)
        {
            for (int i = 0; i < slots.Count; i++)
            {
                var s = slots[i];
                if (s == null) continue;
                if (s.Slot < 0) continue;
                if (!IsSameTeam(s.Team, team)) continue;
                if (!s.IsAlive) continue;

                live++;

                (bool ok, float x, float y, float z, OccupancyPositionSource src) pos =
                    ResolvePosition(s, authorityTickPositions, canarySessionPositions);
                if (!pos.ok || !IsFinite(pos.x) || !IsFinite(pos.y) || !IsFinite(pos.z))
                {
                    unknownSlots.Add(s.Slot);
                    occupants.Add(new RuntimeOccupantState
                    {
                        RunId = runId,
                        RuntimeRoundInstanceId = runtimeRoundInstanceId,
                        ScoreRoundId = scoreRoundId,
                        ServerTick = serverTick,
                        Slot = s.Slot,
                        PlayerPseudonym = s.PlayerPseudonym ?? string.Empty,
                        Team = s.Team ?? string.Empty,
                        IsAlive = true,
                        PositionSource = OccupancyPositionSource.UNKNOWN,
                        ControllerId = s.ControllerId ?? string.Empty,
                        CurrentTargetSpot = s.CurrentTargetSpot ?? string.Empty,
                        CurrentRouteId = s.CurrentRouteId ?? string.Empty,
                        DistanceToFrozenNeuralSpot = -1.0,
                        HasOpeningSession = s.HasOpeningSession,
                        HasMovementLease = s.HasMovementLease,
                        IsNeuralGrantOwner = s.Slot == ownerSlot
                    });
                    continue;
                }

                positioned++;
                double distance = Distance(pos.x, pos.y, pos.z, spotX, spotY, spotZ);
                bool inside = distance <= PositioningV3SpotOccupancyTracker.RadiusUnits;

                string reservationSpot = string.Empty;
                int reservationOwner = -1;
                if (reservations != null)
                {
                    for (int r = 0; r < reservations.Count; r++)
                    {
                        var rsv = reservations[r];
                        if (rsv == null) continue;
                        if (rsv.BotSlot != s.Slot) continue;
                        if (rsv.State is not (NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE)) continue;
                        reservationSpot = rsv.SpotId ?? string.Empty;
                        reservationOwner = rsv.BotSlot;
                        break;
                    }
                }

                int persistenceTicks = 0;
                long firstSeen = -1;
                if (persistence != null)
                {
                    persistenceTicks = persistence.Observe(
                        runtimeRoundInstanceId, spotId, s.Slot, inside, serverTick, out firstSeen);
                }

                occupants.Add(new RuntimeOccupantState
                {
                    RunId = runId,
                    RuntimeRoundInstanceId = runtimeRoundInstanceId,
                    ScoreRoundId = scoreRoundId,
                    ServerTick = serverTick,
                    Slot = s.Slot,
                    PlayerPseudonym = s.PlayerPseudonym ?? string.Empty,
                    Team = s.Team ?? string.Empty,
                    IsAlive = true,
                    PositionX = pos.x,
                    PositionY = pos.y,
                    PositionZ = pos.z,
                    PositionSource = pos.src,
                    ControllerId = s.ControllerId ?? string.Empty,
                    CurrentTargetSpot = s.CurrentTargetSpot ?? string.Empty,
                    CurrentRouteId = s.CurrentRouteId ?? string.Empty,
                    ReservationSpot = reservationSpot,
                    ReservationOwnerSlot = reservationOwner,
                    DistanceToFrozenNeuralSpot = distance,
                    HasOpeningSession = s.HasOpeningSession,
                    HasMovementLease = s.HasMovementLease,
                    IsNeuralGrantOwner = s.Slot == ownerSlot,
                    FirstSeenTickInsideRadius = firstSeen,
                    PersistenceTicks = persistenceTicks
                });
            }
        }

        unknownSlots.Sort();
        return new PositioningV3RuntimeOccupancySnapshot
        {
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundInstanceId,
            ScoreRoundId = scoreRoundId,
            ServerTick = serverTick,
            Team = team ?? string.Empty,
            SpotId = spotId ?? string.Empty,
            SpotX = spotX,
            SpotY = spotY,
            SpotZ = spotZ,
            OwnerSlot = ownerSlot,
            Occupants = occupants,
            LiveSlotCount = live,
            PositionedSlotCount = positioned,
            UnknownSlotCount = unknownSlots.Count,
            UnknownSlots = unknownSlots
        };
    }

    /// <summary>Rotulo textual da origem, exatamente como exigido no contrato de telemetria.</summary>
    public static string SourceLabel(OccupancyPositionSource source) => source switch
    {
        OccupancyPositionSource.LIVE_PAWN_POSITION => PositionLivePawn,
        OccupancyPositionSource.AUTHORITY_TICK_POSITION => PositionAuthorityTick,
        OccupancyPositionSource.CANARY_SESSION_POSITION => PositionCanarySession,
        _ => PositionUnknown
    };

    private static (bool, float, float, float, OccupancyPositionSource) ResolvePosition(
        RuntimeSlotInput slot,
        IReadOnlyDictionary<int, (float X, float Y, float Z)>? authorityTickPositions,
        IReadOnlyDictionary<int, (float X, float Y, float Z)>? canarySessionPositions)
    {
        if (slot.HasLivePawnPosition && IsFinite(slot.LiveX) && IsFinite(slot.LiveY) && IsFinite(slot.LiveZ))
        {
            return (true, slot.LiveX, slot.LiveY, slot.LiveZ, OccupancyPositionSource.LIVE_PAWN_POSITION);
        }
        if (authorityTickPositions != null
            && authorityTickPositions.TryGetValue(slot.Slot, out var auth)
            && IsFinite(auth.X) && IsFinite(auth.Y) && IsFinite(auth.Z))
        {
            return (true, auth.X, auth.Y, auth.Z, OccupancyPositionSource.AUTHORITY_TICK_POSITION);
        }
        if (canarySessionPositions != null
            && canarySessionPositions.TryGetValue(slot.Slot, out var sess)
            && IsFinite(sess.X) && IsFinite(sess.Y) && IsFinite(sess.Z))
        {
            return (true, sess.X, sess.Y, sess.Z, OccupancyPositionSource.CANARY_SESSION_POSITION);
        }
        return (false, 0f, 0f, 0f, OccupancyPositionSource.UNKNOWN);
    }

    private static bool IsSameTeam(string? a, string? b) =>
        string.IsNullOrWhiteSpace(b)
            ? true
            : string.Equals(a ?? string.Empty, b, StringComparison.OrdinalIgnoreCase);

    internal static bool IsFinite(float v) => !float.IsNaN(v) && !float.IsInfinity(v);

    internal static double Distance(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        double dx = x2 - x1, dy = y2 - y1, dz = z2 - z1;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}

/// <summary>
/// Persistencia de ocupacao por (round, spot, slot): ticks consecutivos dentro do raio.
/// Nunca reaproveita posicao ou contagem de outro round (Marco 2B.10.17.9 §FASE A).
/// </summary>
public sealed class PositioningV3OccupancyPersistenceMap
{
    private readonly object _gate = new();
    private readonly Dictionary<(long Round, string SpotId, int Slot), long> _firstSeen = new();
    private readonly Dictionary<(long Round, string SpotId, int Slot), List<(double Distance, float X, float Y, long Tick)>> _motionHistory = new();

    /// <summary>
    /// Marco 2B.10.24E / 2B.10.24H: observa deslocamento e tendencia radial de um ocupante externo no TR
    /// com historico deslizante causal (janela ate 32 ticks) e deteccao imediata de reversao radial,
    /// distinguindo travessia rapida/saindo de ocupacao persistente real (sem alterar Observe do CT).
    /// </summary>
    public void ObserveMotion(
        long runtimeRoundId,
        string spotId,
        int slot,
        bool inside,
        double distance,
        float x,
        float y,
        long tick,
        out bool isLeavingSpot,
        out double speed2DUnitsPerSec)
    {
        isLeavingSpot = false;
        speed2DUnitsPerSec = 0.0;
        if (string.IsNullOrWhiteSpace(spotId) || slot < 0 || !double.IsFinite(distance)) return;
        var key = (runtimeRoundId, spotId, slot);
        lock (_gate)
        {
            if (!inside)
            {
                _motionHistory.Remove(key);
                return;
            }
            if (!_motionHistory.TryGetValue(key, out var hist))
            {
                hist = new List<(double Distance, float X, float Y, long Tick)>(34);
                _motionHistory[key] = hist;
            }

            if (hist.Count > 0)
            {
                var prev = hist[^1];
                // Seleciona ancora longa (ate 32t) e ancora recente (~12..20t, fallback >0t)
                // para distinguir degrau/curva rapida de parada ou reversao radial genuina.
                var anchor32 = hist[0];
                var anchor16 = hist[0];
                bool foundAnchor32 = false;
                bool foundAnchor16 = false;
                for (int i = 0; i < hist.Count; i++)
                {
                    long dt = tick - hist[i].Tick;
                    if (dt > 0 && dt <= 32)
                    {
                        if (!foundAnchor32)
                        {
                            anchor32 = hist[i];
                            foundAnchor32 = true;
                        }
                        if (dt >= 12)
                        {
                            anchor16 = hist[i];
                            foundAnchor16 = true;
                        }
                        else if (!foundAnchor16)
                        {
                            anchor16 = hist[i];
                        }
                    }
                }

                long dt32 = Math.Max(0L, tick - anchor32.Tick);
                long dt16 = Math.Max(0L, tick - anchor16.Tick);
                double speed32 = dt32 > 0
                    ? Math.Sqrt((x - anchor32.X) * (double)(x - anchor32.X) + (y - anchor32.Y) * (double)(y - anchor32.Y)) / (dt32 / 64.0)
                    : 0.0;
                double speed16 = dt16 > 0
                    ? Math.Sqrt((x - anchor16.X) * (double)(x - anchor16.X) + (y - anchor16.Y) * (double)(y - anchor16.Y)) / (dt16 / 64.0)
                    : 0.0;

                if (dt32 > 0 || dt16 > 0)
                {
                    // Se parou recentemente (< 50 u/s numa janela >= 12t), rebaixamento imediato.
                    speed2DUnitsPerSec = (dt16 >= 12 && speed16 < 50.0)
                        ? speed16
                        : Math.Max(speed16, speed32);

                    bool radialIncreasing = distance > (anchor16.Distance + 8.0)
                        || distance > (anchor32.Distance + 8.0);
                    bool noRecentReversal = distance >= (prev.Distance - 6.0)
                        && (!foundAnchor16 || distance >= (anchor16.Distance - 6.0));
                    isLeavingSpot = radialIncreasing
                        && noRecentReversal
                        && speed2DUnitsPerSec >= PositioningV3TrSingleAuthorityCoordinator.FastTransitMinSpeedUnitsPerSec;
                }
            }

            hist.Add((distance, x, y, tick));
            while (hist.Count > 2 && (tick - hist[0].Tick) > 32)
            {
                hist.RemoveAt(0);
            }
        }
    }

    public int Observe(long runtimeRoundId, string spotId, int slot, bool inside, long tick, out long firstSeenTick)
    {
        firstSeenTick = -1;
        if (string.IsNullOrWhiteSpace(spotId) || slot < 0) return 0;
        var key = (runtimeRoundId, spotId, slot);
        lock (_gate)
        {
            if (!inside)
            {
                _firstSeen.Remove(key);
                return 0;
            }
            if (!_firstSeen.TryGetValue(key, out long first))
            {
                _firstSeen[key] = tick;
                firstSeenTick = tick;
                return 0;
            }
            firstSeenTick = first;
            return (int)Math.Max(0L, tick - first);
        }
    }

    public void ClearRound(long runtimeRoundId)
    {
        lock (_gate)
        {
            var keys = new List<(long, string, int)>();
            foreach (var k in _firstSeen.Keys)
            {
                if (k.Round == runtimeRoundId) keys.Add(k);
            }
            foreach (var k in keys) _firstSeen.Remove(k);

            var mkeys = new List<(long, string, int)>();
            foreach (var k in _motionHistory.Keys)
            {
                if (k.Round == runtimeRoundId) mkeys.Add(k);
            }
            foreach (var k in mkeys) _motionHistory.Remove(k);
        }
    }

    public void ClearAll()
    {
        lock (_gate) { _firstSeen.Clear(); _motionHistory.Clear(); }
    }

    public int Count
    {
        get { lock (_gate) { return _firstSeen.Count; } }
    }
}

/// <summary>Resultado auditavel da decisao de ocupacao (Marco 2B.10.17.9 §FASE B/C).</summary>
public sealed record RuntimeOccupancyDecision
{
    public SpotOccupancyClassification Classification { get; init; } = SpotOccupancyClassification.NO_EXTERNAL_OCCUPANT;
    public string SpotId { get; init; } = string.Empty;
    public int OwnerSlot { get; init; } = -1;
    public int OccupantSlot { get; init; } = -1;
    public float OccupantX { get; init; }
    public float OccupantY { get; init; }
    public float OccupantZ { get; init; }
    public OccupancyPositionSource PositionSource { get; init; } = OccupancyPositionSource.UNKNOWN;
    public double DistanceUnits { get; init; } = -1.0;
    public long FirstSeenTick { get; init; } = -1;
    public long CurrentTick { get; init; } = -1;
    public int PersistenceTicks { get; init; }
    public string OccupantTargetSpot { get; init; } = string.Empty;
    public string OccupantReservationSpot { get; init; } = string.Empty;
    public string OccupantControllerId { get; init; } = string.Empty;
    public int LiveSlotCount { get; init; }
    public int PositionedSlotCount { get; init; }
    public int UnknownSlotCount { get; init; }
    public bool EvidenceComplete { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string Nature { get; init; } = "REAL";

    public string PositionSourceLabel => PositioningV3RuntimeOccupancySnapshot.SourceLabel(PositionSource);
    public bool IsExternalConflict => PositioningV3RuntimeOccupancyEvaluator.IsExternalConflict(Classification);
}

/// <summary>
/// Avaliador unico de ocupacao pos-grant. Puro e deterministico: nao altera estado,
/// nao emite telemetria e nao depende de tempo de parede.
/// </summary>
public static class PositioningV3RuntimeOccupancyEvaluator
{
    public static bool IsExternalConflict(SpotOccupancyClassification c) =>
        c is SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY
            or SpotOccupancyClassification.EXTERNAL_RESERVED_CONFLICT
            or SpotOccupancyClassification.EXTERNAL_TARGET_CONFLICT;

    /// <summary>Somente conflitos externos podem produzir SPOT_OCCUPIED.</summary>
    public static bool IsSpotOccupiedReason(SpotOccupancyClassification c) => IsExternalConflict(c);

    public static RuntimeOccupancyDecision Evaluate(
        PositioningV3RuntimeOccupancySnapshot snapshot,
        int ownerSlot,
        long ownerRound,
        string ownerReservationSpot,
        double radiusUnits = PositioningV3SpotOccupancyTracker.RadiusUnits,
        int persistenceTicks = PositioningV3SpotOccupancyTracker.PersistenceTicks,
        bool ignoreExternalsWhenOwnerInsideWithReservation = true)
    {
        double radius = radiusUnits > 0.0 ? radiusUnits : PositioningV3SpotOccupancyTracker.RadiusUnits;
        int persistenceLimit = persistenceTicks > 0 ? persistenceTicks : PositioningV3SpotOccupancyTracker.PersistenceTicks;

        if (snapshot == null)
        {
            return new RuntimeOccupancyDecision
            {
                Classification = SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN,
                Reason = "SNAPSHOT_MISSING",
                EvidenceComplete = false
            };
        }

        var baseDecision = new RuntimeOccupancyDecision
        {
            SpotId = snapshot.SpotId,
            OwnerSlot = ownerSlot,
            CurrentTick = snapshot.ServerTick,
            LiveSlotCount = snapshot.LiveSlotCount,
            PositionedSlotCount = snapshot.PositionedSlotCount,
            UnknownSlotCount = snapshot.UnknownSlotCount
        };

        // Regra 1: slot vivo sem posicao -> contexto desconhecido, nunca SPOT_OCCUPIED.
        if (snapshot.UnknownSlotCount > 0)
        {
            return baseDecision with
            {
                Classification = SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN,
                EvidenceComplete = false,
                Reason = "LIVE_SLOT_WITHOUT_POSITION:slots=" + string.Join(",", snapshot.UnknownSlots)
            };
        }

        RuntimeOccupantState? owner = null;
        var externals = new List<RuntimeOccupantState>(snapshot.Occupants.Count);
        for (int i = 0; i < snapshot.Occupants.Count; i++)
        {
            var o = snapshot.Occupants[i];
            if (o == null || !o.IsAlive) continue;
            if (o.Slot == ownerSlot && o.RuntimeRoundInstanceId == ownerRound) owner = o;
            else externals.Add(o);
        }

        bool ownerInside = owner != null && owner.DistanceToFrozenNeuralSpot >= 0.0
                           && owner.DistanceToFrozenNeuralSpot <= radius;
        bool ownerReservationConfirmed = owner != null
            && (owner.ReservationOwnerSlot == ownerSlot
                && string.Equals(owner.ReservationSpot, snapshot.SpotId, StringComparison.OrdinalIgnoreCase)
                || string.IsNullOrEmpty(owner.ReservationSpot)
                || string.Equals(ownerReservationSpot, snapshot.SpotId, StringComparison.OrdinalIgnoreCase));

        if (ignoreExternalsWhenOwnerInsideWithReservation && ownerInside && ownerReservationConfirmed)
        {
            return baseDecision with
            {
                Classification = SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED,
                Reason = "OWNER_IS_THE_ONLY_TRUSTED_OWNER_IN_RADIUS",
                OccupantSlot = ownerSlot,
                OccupantX = owner!.PositionX,
                OccupantY = owner.PositionY,
                OccupantZ = owner.PositionZ,
                DistanceUnits = owner.DistanceToFrozenNeuralSpot,
                PositionSource = owner.PositionSource,
                PersistenceTicks = 0,
                FirstSeenTick = -1,
                EvidenceComplete = true
            };
        }

        var inRadius = new List<RuntimeOccupantState>();
        for (int i = 0; i < externals.Count; i++)
        {
            double d = externals[i].DistanceToFrozenNeuralSpot;
            if (d >= 0.0 && d <= radius) inRadius.Add(externals[i]);
        }

        if (inRadius.Count == 0)
        {
            if (ownerInside)
            {
                return baseDecision with
                {
                    Classification = SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED,
                    Reason = "OWNER_ONLY_OCCUPANT_NO_RESERVATION_CONFLICT",
                    OccupantSlot = ownerSlot,
                    OccupantX = owner!.PositionX,
                    OccupantY = owner.PositionY,
                    OccupantZ = owner.PositionZ,
                    PositionSource = owner.PositionSource,
                    DistanceUnits = owner.DistanceToFrozenNeuralSpot,
                    PersistenceTicks = 0,
                    EvidenceComplete = true
                };
            }
            return baseDecision with
            {
                Classification = SpotOccupancyClassification.NO_EXTERNAL_OCCUPANT,
                Reason = "NO_ALIVE_TEAM_SLOT_INSIDE_RADIUS",
                EvidenceComplete = true
            };
        }

        // Reserva de outro slot no mesmo round para o mesmo spot: conflito mesmo antes dos 15 ticks.
        RuntimeOccupantState? reserved = null;
        for (int i = 0; i < inRadius.Count; i++)
        {
            var o = inRadius[i];
            if (string.Equals(o.ReservationSpot, snapshot.SpotId, StringComparison.OrdinalIgnoreCase)
                && o.ReservationOwnerSlot != ownerSlot)
            {
                reserved = o;
                break;
            }
        }
        if (reserved != null)
        {
            return Conflict(baseDecision, reserved, SpotOccupancyClassification.EXTERNAL_RESERVED_CONFLICT,
                "OTHER_SLOT_RESERVATION_ON_FROZEN_SPOT");
        }

        // Target explicito de outro slot para o mesmo spot: conflito de destino.
        RuntimeOccupantState? targeted = null;
        for (int i = 0; i < inRadius.Count; i++)
        {
            var o = inRadius[i];
            if (string.Equals(o.CurrentTargetSpot, snapshot.SpotId, StringComparison.OrdinalIgnoreCase))
            {
                targeted = o;
                break;
            }
        }
        if (targeted != null)
        {
            return Conflict(baseDecision, targeted, SpotOccupancyClassification.EXTERNAL_TARGET_CONFLICT,
                "OTHER_SLOT_TARGET_ON_FROZEN_SPOT");
        }

        RuntimeOccupantState chosen = inRadius[0];
        for (int i = 1; i < inRadius.Count; i++)
        {
            var c = inRadius[i];
            if (c.PersistenceTicks > chosen.PersistenceTicks) chosen = c;
            else if (c.PersistenceTicks == chosen.PersistenceTicks && c.DistanceToFrozenNeuralSpot < chosen.DistanceToFrozenNeuralSpot) chosen = c;
        }

        if (chosen.PersistenceTicks < persistenceLimit)
        {
            return Conflict(baseDecision, chosen, SpotOccupancyClassification.EXTERNAL_TRANSIENT_OCCUPANCY,
                "EXTERNAL_BELOW_PERSISTENCE_LIMIT");
        }

        return Conflict(baseDecision, chosen, SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            "EXTERNAL_AT_OR_ABOVE_PERSISTENCE_LIMIT");
    }

    private static RuntimeOccupancyDecision Conflict(
        RuntimeOccupancyDecision baseDecision,
        RuntimeOccupantState occupant,
        SpotOccupancyClassification classification,
        string reason) => baseDecision with
        {
            Classification = classification,
            OccupantSlot = occupant.Slot,
            OccupantX = occupant.PositionX,
            OccupantY = occupant.PositionY,
            OccupantZ = occupant.PositionZ,
            PositionSource = occupant.PositionSource,
            DistanceUnits = occupant.DistanceToFrozenNeuralSpot,
            FirstSeenTick = occupant.FirstSeenTickInsideRadius,
            PersistenceTicks = occupant.PersistenceTicks,
            OccupantTargetSpot = occupant.CurrentTargetSpot,
            OccupantReservationSpot = occupant.ReservationSpot,
            OccupantControllerId = occupant.ControllerId,
            EvidenceComplete = occupant.HasPosition
                              && occupant.DistanceToFrozenNeuralSpot >= 0.0
                              && PositioningV3RuntimeOccupancySnapshot.IsFinite(occupant.PositionX)
                              && PositioningV3RuntimeOccupancySnapshot.IsFinite(occupant.PositionY)
                              && PositioningV3RuntimeOccupancySnapshot.IsFinite(occupant.PositionZ),
            Reason = reason
        };
}
