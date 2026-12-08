using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager.PositioningV4.FiveVFive;
using CsBotManager.PositioningV4.GlobalRound;

namespace CsBotManager.PositioningV4.Information;

/// <summary>
/// Fonte de verdade de informacao tatica isolada por time, com expiracao, confianca e resolucao de contradicoes.
/// </summary>
public sealed class PositioningV4TeamInformationModel
{
    private readonly Dictionary<FiveVFiveTeamSide, List<TeamInfoItem>> _store = new()
    {
        [FiveVFiveTeamSide.TR] = new(),
        [FiveVFiveTeamSide.CT] = new(),
    };

    public int CrossTeamReadBlocks { get; private set; }
    public int InvalidConfidenceRejections { get; private set; }
    public int ContradictionsResolved { get; private set; }

    public bool TryPublish(TeamInfoItem item, out string reason)
    {
        if (item == null || double.IsNaN(item.Confidence) || item.Confidence < 0.0 || item.Confidence > 1.0)
        {
            InvalidConfidenceRejections++;
            reason = "INVALID_CONFIDENCE";
            return false;
        }
        if (item.ExpiryTick <= item.Tick)
        {
            reason = "INVALID_EXPIRY_TICK";
            return false;
        }

        var list = _store[item.Team];
        if (item.Type == InfoType.AREA_CLEARED)
        {
            int removed = list.RemoveAll(x => x.AreaId == item.AreaId && x.Type is InfoType.ENEMY_SEEN or InfoType.AREA_CONTACT && x.Tick <= item.Tick);
            if (removed > 0) ContradictionsResolved += removed;
        }
        else if (item.Type is InfoType.ENEMY_SEEN or InfoType.AREA_CONTACT)
        {
            int removed = list.RemoveAll(x => x.AreaId == item.AreaId && x.Type == InfoType.AREA_CLEARED && x.Tick <= item.Tick);
            if (removed > 0) ContradictionsResolved += removed;
        }

        list.Add(item);
        reason = "INFO_PUBLISHED";
        return true;
    }

    public IReadOnlyList<TeamInfoItem> QueryActiveInfo(
        FiveVFiveTeamSide requesterTeam,
        FiveVFiveTeamSide targetTeamStore,
        int currentTick,
        out string reason)
    {
        if (requesterTeam != targetTeamStore)
        {
            CrossTeamReadBlocks++;
            reason = "CROSS_TEAM_INFORMATION_ACCESS_FORBIDDEN";
            return Array.Empty<TeamInfoItem>();
        }

        var active = _store[targetTeamStore]
            .Where(i => i.ExpiryTick > currentTick)
            .OrderByDescending(i => i.Tick)
            .ToList();
        reason = "INFO_QUERY_OK";
        return active;
    }

    public void Reset()
    {
        _store[FiveVFiveTeamSide.TR].Clear();
        _store[FiveVFiveTeamSide.CT].Clear();
    }
}
