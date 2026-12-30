using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Perception;

public sealed record TradeAlertAssignment(
    long IncidentId,
    int TraderSlot,
    int VictimSlot,
    CsTeam Team,
    WorldAimPoint FrozenTargetPoint,
    bool BasedOnVictimVisualContact,
    string SectorId,
    long PlanVersion,
    float ExpiresAt);

/// <summary>
/// Serviço legítimo de reação a morte/dano de aliado (Item 03).
/// Nunca repassa a posição viva atualizada do assassino atrás de paredes nem usa Teleport de yaw.
/// </summary>
public sealed class LegitimateTradeAlertService
{
    public const float MaxTradeEtaDistanceUnits = 850.0f;
    public const float DefaultTradeWindowSeconds = 2.5f;

    private long _nextIncidentId;
    private readonly Dictionary<int, TradeAlertAssignment> _activeByTraderSlot = new();
    private readonly HashSet<int> _processedDeathVictimSlots = new();

    public void ResetRound()
    {
        _activeByTraderSlot.Clear();
        _processedDeathVictimSlots.Clear();
    }

    public TradeAlertAssignment? BuildTradeAlert(
        PerceptionAndIntelService intel,
        int victimSlot,
        CsTeam victimTeam,
        GroundOrigin victimGround,
        string victimSectorId,
        IEnumerable<(int Slot, CsTeam Team, GroundOrigin Origin, bool IsAlive, bool IsObjectiveLocked, bool IsCurrentlyInVisualDuel)> teammates,
        long planVersion,
        float now)
    {
        if (!_processedDeathVictimSlots.Add(victimSlot))
        {
            return null;
        }

        // Usa somente contato visual CONGELADO da própria vítima antes da morte, ou o setor do incidente.
        var frozenVisual = intel.GetMostRecentVisualContactByObserver(victimSlot, maxAgeSeconds: 2.5f, now);
        WorldAimPoint frozenPoint;
        bool hasVisual = false;
        string sector = victimSectorId;

        if (frozenVisual != null)
        {
            frozenPoint = frozenVisual.Value.AimPoint;
            hasVisual = true;
            if (!string.IsNullOrEmpty(frozenVisual.Value.SectorId))
            {
                sector = frozenVisual.Value.SectorId;
            }
        }
        else
        {
            // Sem contato visual da vítima (morte pelas costas/smoke): apenas local aproximado do incidente
            frozenPoint = new GroundOrigin(victimGround.X, victimGround.Y, victimGround.Z)
                .ToEnemyAimPoint(isDucked: false, preferHead: false);
            frozenPoint = frozenPoint with { Source = AimPointSource.SectorEntrance };
        }

        int bestSlot = -1;
        float bestDist = float.MaxValue;

        foreach (var mate in teammates)
        {
            if (!mate.IsAlive || mate.Team != victimTeam || mate.Slot == victimSlot) continue;
            if (mate.IsObjectiveLocked || mate.IsCurrentlyInVisualDuel) continue;

            float dx = mate.Origin.X - victimGround.X;
            float dy = mate.Origin.Y - victimGround.Y;
            float dz = mate.Origin.Z - victimGround.Z;
            float dist = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
            if (dist <= MaxTradeEtaDistanceUnits && dist < bestDist)
            {
                bestDist = dist;
                bestSlot = mate.Slot;
            }
        }

        if (bestSlot < 0)
        {
            return null;
        }

        long incidentId = Interlocked.Increment(ref _nextIncidentId);
        var assignment = new TradeAlertAssignment(
            incidentId,
            bestSlot,
            victimSlot,
            victimTeam,
            frozenPoint,
            hasVisual,
            sector,
            planVersion,
            now + DefaultTradeWindowSeconds);

        _activeByTraderSlot[bestSlot] = assignment;
        return assignment;
    }

    public TradeAlertAssignment? GetActiveTradeOrder(int slot, long currentPlanVersion, float now)
    {
        if (!_activeByTraderSlot.TryGetValue(slot, out var assignment))
            return null;

        if (now >= assignment.ExpiresAt || assignment.PlanVersion != currentPlanVersion)
        {
            _activeByTraderSlot.Remove(slot);
            return null;
        }

        return assignment;
    }
}
