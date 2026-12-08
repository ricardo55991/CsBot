using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager.PositioningV4.CtFullTeam;

public enum CtTeamEgressState
{
    EGRESS_CLOSED,
    EGRESS_MEMBER_QUEUED,
    EGRESS_MEMBER_RELEASED,
    EGRESS_MEMBER_IN_FUNNEL,
    EGRESS_MEMBER_DIVERGED,
    EGRESS_MEMBER_CLEARED,
    EGRESS_FAILED,
}

public sealed class CtEgressMemberEntry
{
    public int Slot { get; init; }
    public int QueuePosition { get; set; }
    public string TargetSector { get; init; } = string.Empty;
    public double EstimatedArrivalS { get; init; }
    public double MarginToDeadlineS { get; init; }
    public double StartX { get; set; }
    public double StartY { get; set; }
    public bool StartRecorded { get; set; }
    public CtTeamEgressState State { get; set; } = CtTeamEgressState.EGRESS_MEMBER_QUEUED;
    public int ReleasedTick { get; set; }
    public double MaxDisplacementFromStartU { get; set; }
}

/// <summary>
/// Controlador de Egress Global Team-Level do CT Spawn (Stage 2-SCOPE-R1 Fase C).
/// A unidade de exclusão é o funil físico compartilhado (2352/2354), NÃO o corredor lógico A/Mid/B.
/// FunnelCapacity = 1: no máximo 1 membro simultaneamente em {EGRESS_MEMBER_RELEASED, EGRESS_MEMBER_IN_FUNNEL}.
/// </summary>
public sealed class PositioningV4CtTeamSpawnEgressController
{
    public const int FunnelCapacity = 1;
    public const double FunnelClearDistanceU = 96.0;
    public const double MinLongitudinalSeparationU = 72.0;
    public const double MinProgressSpeedU = 22.0;
    public static readonly IReadOnlySet<int> SharedFunnelAreas = new HashSet<int> { 2352, 2354 };

    private readonly List<CtEgressMemberEntry> _queue = new();
    private readonly Dictionary<int, CtEgressMemberEntry> _bySlot = new();

    public int EgressCapacityViolations { get; private set; }
    public int SimultaneousFunnelOccupancyViolations { get; private set; }
    public int EgressMembersDiverged { get; private set; }
    public int EgressMembersCleared { get; private set; }
    public int EgressHoldTicks { get; private set; }
    public int EgressFailures { get; private set; }

    public IReadOnlyList<CtEgressMemberEntry> Queue => _queue;

    public int CurrentFunnelOccupancy =>
        _queue.Count(m => m.State is CtTeamEgressState.EGRESS_MEMBER_RELEASED or CtTeamEgressState.EGRESS_MEMBER_IN_FUNNEL);

    public void InitializeForPlan(PositioningV4CtFullTeamPlan plan, int startTick)
    {
        Reset();
        if (plan?.Members == null || plan.Members.Count == 0) return;

        // Ordem global por:
        // 1) menor margem restante até 18.0s; 2) maior duração certificada;
        // 3) responsabilidade tática; 4) maior distância física; 5) slot como desempate.
        var ordered = plan.Members
            .OrderBy(m => Math.Round(PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds - m.EstimatedArrivalS, 2))
            .ThenByDescending(m => Math.Round(m.EstimatedArrivalS, 2))
            .ThenBy(m => (int)m.Role)
            .ThenByDescending(m => m.CertifiedRoute?.NavMeshLengthU ?? 0.0)
            .ThenBy(m => m.Slot)
            .ToList();

        for (int i = 0; i < ordered.Count; i++)
        {
            var m = ordered[i];
            var entry = new CtEgressMemberEntry
            {
                Slot = m.Slot,
                QueuePosition = i,
                TargetSector = m.TargetSector,
                EstimatedArrivalS = m.EstimatedArrivalS,
                MarginToDeadlineS = Math.Round(PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds - m.EstimatedArrivalS, 2),
                State = i < FunnelCapacity ? CtTeamEgressState.EGRESS_MEMBER_RELEASED : CtTeamEgressState.EGRESS_MEMBER_QUEUED,
                ReleasedTick = i < FunnelCapacity ? startTick : 0,
            };
            _queue.Add(entry);
            _bySlot[m.Slot] = entry;
        }
    }

    public CtTeamEgressState GetMemberState(int slot) =>
        _bySlot.TryGetValue(slot, out var e) ? e.State : CtTeamEgressState.EGRESS_CLOSED;

    /// <summary>
    /// Avalia se o bot está autorizado a mover (RELEASED/IN_FUNNEL/DIVERGED/CLEARED) ou deve permanecer em hold seguro (QUEUED).
    /// Nunca libera apenas por tempo; respeita estritamente FunnelCapacity = 1.
    /// </summary>
    public bool EvaluateMember(
        int slot,
        int tick,
        double x, double y,
        int currentNavAreaId,
        int waypointIdx,
        double speed2D,
        IReadOnlyDictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)> liveBotStates,
        out string reason)
    {
        if (currentNavAreaId <= 0)
        {
            reason = "OFFLINE_NO_NAVMESH_BYPASS";
            return true;
        }

        if (!_bySlot.TryGetValue(slot, out var me))
        {
            reason = "EGRESS_NOT_TRACKED";
            return true;
        }

        if (!me.StartRecorded)
        {
            me.StartX = x;
            me.StartY = y;
            me.StartRecorded = true;
        }

        if (me.State is CtTeamEgressState.EGRESS_MEMBER_DIVERGED or CtTeamEgressState.EGRESS_MEMBER_CLEARED)
        {
            reason = "EGRESS_CLEARED_CORRIDOR_OWNERSHIP";
            return true;
        }

        // Atualizar progresso se este bot é o ocupante atual do funil
        if (me.State is CtTeamEgressState.EGRESS_MEMBER_RELEASED or CtTeamEgressState.EGRESS_MEMBER_IN_FUNNEL)
        {
            me.State = CtTeamEgressState.EGRESS_MEMBER_IN_FUNNEL;
            double disp = Math.Sqrt((x - me.StartX) * (x - me.StartX) + (y - me.StartY) * (y - me.StartY));
            if (disp > me.MaxDisplacementFromStartU) me.MaxDisplacementFromStartU = disp;

            bool leftFunnelArea = currentNavAreaId > 0 && !SharedFunnelAreas.Contains(currentNavAreaId);
            bool reachedDivergence = (leftFunnelArea && disp >= FunnelClearDistanceU) ||
                                     (leftFunnelArea && waypointIdx >= 2) ||
                                     (currentNavAreaId <= 0 && waypointIdx >= 1); // modo unitário offline sem NavMesh

            if (reachedDivergence)
            {
                me.State = CtTeamEgressState.EGRESS_MEMBER_DIVERGED;
                EgressMembersDiverged++;
                me.State = CtTeamEgressState.EGRESS_MEMBER_CLEARED;
                EgressMembersCleared++;
                TryReleaseNextQueued(tick, liveBotStates);
                reason = "EGRESS_DIVERGED_AND_CLEARED";
                return true;
            }

            reason = "EGRESS_IN_FUNNEL_ACTIVE";
            return true;
        }

        // Estado EGRESS_MEMBER_QUEUED: só libera se ocupação do funil < FunnelCapacity E é o próximo da fila global
        TryReleaseNextQueued(tick, liveBotStates);
        if (me.State is CtTeamEgressState.EGRESS_MEMBER_RELEASED or CtTeamEgressState.EGRESS_MEMBER_IN_FUNNEL)
        {
            reason = "EGRESS_RELEASED_FROM_QUEUE";
            return true;
        }

        EgressHoldTicks++;
        reason = $"EGRESS_HOLD_QUEUED_POS{me.QueuePosition}";
        return false;
    }

    private void TryReleaseNextQueued(
        int tick,
        IReadOnlyDictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)> liveBotStates)
    {
        int occ = CurrentFunnelOccupancy;
        if (occ > FunnelCapacity)
        {
            EgressCapacityViolations++;
            SimultaneousFunnelOccupancyViolations++;
            return;
        }
        if (occ >= FunnelCapacity) return;

        var next = _queue.FirstOrDefault(m => m.State == CtTeamEgressState.EGRESS_MEMBER_QUEUED);
        if (next == null) return;

        // Verificar separação mínima em relação ao último membro que divergiu (se disponível)
        var lastCleared = _queue.LastOrDefault(m => m.QueuePosition < next.QueuePosition && m.State == CtTeamEgressState.EGRESS_MEMBER_CLEARED);
        if (lastCleared != null && liveBotStates.TryGetValue(lastCleared.Slot, out var prevSt) && next.StartRecorded)
        {
            double sep = Math.Sqrt((prevSt.X - next.StartX) * (prevSt.X - next.StartX) + (prevSt.Y - next.StartY) * (prevSt.Y - next.StartY));
            bool offlineNoNav = prevSt.NavAreaId <= 0 && prevSt.WaypointIdx >= 1;
            if (!offlineNoNav && (sep < MinLongitudinalSeparationU || prevSt.IsBacktracking))
                return;
        }

        next.State = CtTeamEgressState.EGRESS_MEMBER_RELEASED;
        next.ReleasedTick = tick;
    }

    public void OnMemberRemoved(int slot, int tick)
    {
        if (_bySlot.TryGetValue(slot, out var entry))
        {
            entry.State = CtTeamEgressState.EGRESS_FAILED;
            _bySlot.Remove(slot);
            _queue.Remove(entry);
            // Recalcular posições da fila e liberar próximo se o funil ficou vago
            for (int i = 0; i < _queue.Count; i++)
                _queue[i].QueuePosition = i;
            if (CurrentFunnelOccupancy < FunnelCapacity)
            {
                var next = _queue.FirstOrDefault(m => m.State == CtTeamEgressState.EGRESS_MEMBER_QUEUED);
                if (next != null)
                {
                    next.State = CtTeamEgressState.EGRESS_MEMBER_RELEASED;
                    next.ReleasedTick = tick;
                }
            }
        }
    }

    public void Reset()
    {
        _queue.Clear();
        _bySlot.Clear();
    }
}
