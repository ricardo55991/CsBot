using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager.PositioningV4.CtFullTeam;

public sealed record CtSpawnDepartureCorridorKey(
    string MapId,
    string NavMeshSha256,
    int InitialAreaId,
    string FirstDirectedEdge,
    string FirstPortal,
    string CorridorFamily,
    string RoutePrefixDigest);

public sealed record CtSpawnDepartureAssignment(
    int Slot,
    int DepartureOrder,
    int DepartureWave,
    int CorridorQueueIndex,
    int EarliestReleaseTick,
    CtSpawnDepartureCorridorKey CorridorKey,
    string SharedDepartureCorridor,
    int? PredecessorSlot,
    double RequiredSeparationUnits);

/// <summary>
/// Escalonador de saída CT Spawn em dois níveis (Stage 2-R2.2 Fase E):
/// Nível 1: prioridade global (maior duração certificada -> responsabilidade mais distante -> role -> slot).
/// Nível 2: fila sequencial exclusiva por CtSpawnDepartureCorridorKey.
/// Dois bots com o mesmo CtSpawnDepartureCorridorKey NUNCA são liberados simultaneamente (nem na Wave 0).
/// Corredores fisicamente distintos paralelizam normalmente.
/// </summary>
public sealed class PositioningV4CtSpawnDepartureScheduler
{
    public const double DefaultRequiredSeparationUnits = 76.0;
    public const double MinPredecessorProgressSpeedU = 22.0;
    public static readonly IReadOnlySet<int> InitialCtSpawnCorridorAreas = new HashSet<int> { 2352, 2354 };

    private readonly Dictionary<int, CtSpawnDepartureAssignment> _assignments = new();
    private readonly HashSet<int> _releasedSlots = new();
    private readonly HashSet<int> _removedSlots = new();

    public int WaveReleases { get; private set; }
    public int HoldTicksIssued { get; private set; }
    public int SpawnDynamicCollisionsPrevented { get; private set; }
    public int SameCorridorSimultaneousReleases { get; private set; }
    public IReadOnlyDictionary<int, CtSpawnDepartureAssignment> Assignments => _assignments;

    public static CtSpawnDepartureCorridorKey BuildCorridorKey(string mapId, PositioningV4CtMemberPlan m)
    {
        var areas = m.CertifiedRoute?.OrderedNavAreas;
        int initArea = (areas != null && areas.Length > 0) ? areas[0] : 2352;
        string firstEdge = (areas != null && areas.Length >= 2) ? $"{areas[0]}->{areas[1]}" : $"{initArea}->{initArea}";
        var portals = m.CertifiedRoute?.PortalSequence;
        string firstPortal = (portals != null && portals.Length > 0) ? portals[0] : firstEdge;
        string family = ResolveSharedCorridor(m.TargetSector);
        string prefix = (areas != null && areas.Length > 0)
            ? CtHashUtil.Sha256Hex($"{mapId}|{family}|{string.Join(",", areas.Take(Math.Min(3, areas.Length)))}")
            : CtHashUtil.Sha256Hex($"{mapId}|{family}|{firstEdge}");

        return new CtSpawnDepartureCorridorKey(
            MapId: mapId,
            NavMeshSha256: PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            InitialAreaId: initArea,
            FirstDirectedEdge: firstEdge,
            FirstPortal: firstPortal,
            CorridorFamily: family,
            RoutePrefixDigest: prefix);
    }

    public void BuildSchedule(PositioningV4CtFullTeamPlan plan, int startTick)
    {
        Reset();
        if (plan?.Members == null || plan.Members.Count == 0) return;

        // Nível 1: prioridade global determinística
        var ordered = plan.Members
            .OrderByDescending(m => Math.Round(m.EstimatedArrivalS, 2))
            .ThenByDescending(m => SectorDistanceRank(m.TargetSector))
            .ThenBy(m => (int)m.Role)
            .ThenBy(m => m.Slot)
            .ToList();

        // Nível 2: fila por CtSpawnDepartureCorridorKey (apenas qIdx == 0 de cada corredor sai imediatamente!)
        var queueCountByCorridor = new Dictionary<CtSpawnDepartureCorridorKey, int>();
        var lastSlotByCorridor = new Dictionary<CtSpawnDepartureCorridorKey, int>();

        for (int i = 0; i < ordered.Count; i++)
        {
            var m = ordered[i];
            var key = BuildCorridorKey(plan.MapId, m);
            int qIdx = queueCountByCorridor.GetValueOrDefault(key, 0);
            queueCountByCorridor[key] = qIdx + 1;

            int? predSlot = qIdx > 0 && lastSlotByCorridor.TryGetValue(key, out int prev) ? prev : null;
            int wave = Math.Min(2, qIdx);
            int earliestTick = startTick + (qIdx * 10);

            _assignments[m.Slot] = new CtSpawnDepartureAssignment(
                Slot: m.Slot,
                DepartureOrder: i,
                DepartureWave: wave,
                CorridorQueueIndex: qIdx,
                EarliestReleaseTick: earliestTick,
                CorridorKey: key,
                SharedDepartureCorridor: key.CorridorFamily,
                PredecessorSlot: predSlot,
                RequiredSeparationUnits: DefaultRequiredSeparationUnits);

            if (qIdx == 0)
            {
                _releasedSlots.Add(m.Slot);
                WaveReleases++;
            }
            lastSlotByCorridor[key] = m.Slot;
        }
    }

    public bool IsReleased(int slot) => _releasedSlots.Contains(slot);

    public bool EvaluateRelease(
        int slot,
        int currentTick,
        double slotX, double slotY,
        IReadOnlyDictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)> liveBotStates,
        out string reason)
    {
        if (_releasedSlots.Contains(slot))
        {
            reason = "ALREADY_RELEASED";
            return true;
        }

        if (!_assignments.TryGetValue(slot, out var asgn))
        {
            _releasedSlots.Add(slot);
            reason = "NO_SCHEDULE_DEFAULT_RELEASE";
            return true;
        }

        if (asgn.CorridorQueueIndex == 0 || asgn.PredecessorSlot == null)
        {
            _releasedSlots.Add(slot);
            WaveReleases++;
            reason = "CORRIDOR_HEAD_RELEASED";
            return true;
        }

        int pred = asgn.PredecessorSlot.Value;
        // Se o predecessor foi removido, só libera se o corredor físico inicial não estiver ocupado por outro bot do mesmo corredor
        if (_removedSlots.Contains(pred) || !liveBotStates.TryGetValue(pred, out var pState))
        {
            if (IsCorridorOccupiedByAnotherBot(slot, asgn.CorridorKey, liveBotStates))
            {
                HoldTicksIssued++;
                SpawnDynamicCollisionsPrevented++;
                reason = "HOLD_CORRIDOR_OCCUPIED_AFTER_PREDECESSOR_LOSS";
                return false;
            }
            _releasedSlots.Add(slot);
            WaveReleases++;
            reason = "PREDECESSOR_REMOVED_CORRIDOR_FREE";
            return true;
        }

        // Condições cumulativas obrigatórias (NUNCA liberar por timeout se corredor ocupado ou predecessor travado/recuando!):
        bool leftInitialRegion = pState.NavAreaId > 0 && !InitialCtSpawnCorridorAreas.Contains(pState.NavAreaId);
        bool crossedFirstPortal = pState.WaypointIdx >= 1;
        double sep = Math.Sqrt((pState.X - slotX) * (pState.X - slotX) + (pState.Y - slotY) * (pState.Y - slotY));
        bool separationClear = sep >= asgn.RequiredSeparationUnits;
        bool predNotStalled = pState.Speed2D >= MinPredecessorProgressSpeedU || leftInitialRegion || (crossedFirstPortal && pState.NavAreaId <= 0);
        bool predNotBacktracking = !pState.IsBacktracking;
        bool corridorFree = !IsCorridorOccupiedByAnotherBot(slot, asgn.CorridorKey, liveBotStates);

        if (currentTick >= asgn.EarliestReleaseTick &&
            (leftInitialRegion || crossedFirstPortal) &&
            separationClear &&
            predNotStalled &&
            predNotBacktracking &&
            corridorFree)
        {
            _releasedSlots.Add(slot);
            WaveReleases++;
            reason = leftInitialRegion ? "PREDECESSOR_LEFT_CORRIDOR_CLEAR" : "PREDECESSOR_CROSSED_PORTAL_CLEAR";
            return true;
        }

        HoldTicksIssued++;
        SpawnDynamicCollisionsPrevented++;
        reason = !predNotStalled ? "HOLD_PREDECESSOR_STALLED"
               : (!corridorFree ? "HOLD_CORRIDOR_OCCUPIED" : $"HOLD_SAME_CORRIDOR_Q{asgn.CorridorQueueIndex}");
        return false;
    }

    private bool IsCorridorOccupiedByAnotherBot(
        int selfSlot,
        CtSpawnDepartureCorridorKey key,
        IReadOnlyDictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)> liveBotStates)
    {
        foreach (var kv in _assignments)
        {
            if (kv.Key == selfSlot || _removedSlots.Contains(kv.Key)) continue;
            if (!Equals(kv.Value.CorridorKey, key)) continue;
            if (!_releasedSlots.Contains(kv.Key)) continue;
            if (liveBotStates.TryGetValue(kv.Key, out var st) &&
                (st.NavAreaId == key.InitialAreaId || InitialCtSpawnCorridorAreas.Contains(st.NavAreaId)) &&
                st.WaypointIdx == 0)
            {
                return true;
            }
        }
        return false;
    }

    public void OnMemberRemoved(int removedSlot)
    {
        _removedSlots.Add(removedSlot);
        foreach (var kv in _assignments.ToList())
        {
            if (kv.Value.PredecessorSlot == removedSlot && !_releasedSlots.Contains(kv.Key))
            {
                int? grandPred = _assignments.TryGetValue(removedSlot, out var remAsgn) ? remAsgn.PredecessorSlot : null;
                _assignments[kv.Key] = kv.Value with { PredecessorSlot = grandPred };
            }
        }
    }

    public void Reset()
    {
        _assignments.Clear();
        _releasedSlots.Clear();
        _removedSlots.Clear();
    }

    private static int SectorDistanceRank(string sector) => sector.ToUpperInvariant() switch
    {
        "B" => 3,
        "MID" => 2,
        _ => 1,
    };

    private static string ResolveSharedCorridor(string sector) => sector.ToUpperInvariant() switch
    {
        "B" => "CT_SPAWN_MARKET_CORRIDOR",
        "MID" => "CT_SPAWN_MID_CORRIDOR",
        _ => "CT_SPAWN_A_CORRIDOR",
    };
}
