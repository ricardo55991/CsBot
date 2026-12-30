using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;

namespace CsBotManager.Tactics;

public enum HumanClaimScope
{
    SingleRound = 1,
    StickyMatch = 2
}

public sealed record FormationSeat(
    string SeatId,
    ResolvedSite Site,
    CtFormationRole FormationRole,
    BotRole DefaultBotRole,
    string InitialSpotId,
    string ExecuteSpotId,
    string FallbackSpotId,
    string TargetAreaLabel);

public sealed record RealRosterMember(
    int Slot,
    bool IsHuman,
    bool IsAlive,
    CsTeam Team,
    string Name,
    float PosX,
    float PosY,
    float PosZ,
    bool HasAwp,
    bool HasC4,
    BotRole? AssignedRole);

public sealed record HumanSeatClaim(
    int HumanSlot,
    ulong HumanSteamId,
    ResolvedSite Site,
    string SectorIdOrSpotHint,
    HumanClaimScope Scope,
    CsTeam BoundTeam,
    string BoundMapName);

public sealed record SeatAllocationEntry(
    FormationSeat Seat,
    RealRosterMember? Occupant,
    bool IsHumanOccupied,
    bool IsUnfilledGap);

public sealed record SeatAllocationResult(
    bool IsValid,
    IReadOnlyList<SeatAllocationEntry> Entries,
    IReadOnlyList<FormationSeat> UnfilledSeats,
    string FailureReason);

/// <summary>
/// Separates abstract formation seats from real active players (Item 11).
/// Reserves explicit human claims first, then computes minimum-cost matching
/// across real bots only (O(5!) = 120), reporting declared gaps instead of
/// synthesizing fake slots (list.Count + 1 or 10 + i).
/// </summary>
public static class FormationSeatAllocator
{
    public static IReadOnlyList<FormationSeat> DefaultCt212Seats { get; } = new List<FormationSeat>
    {
        new("ct_a1_anchor", ResolvedSite.A, CtFormationRole.A1_Anchor, BotRole.Anchor,
            "a_default_plant_headshot", "a_firebox_ninja_hold", "ct_a_stairs_cross", "Bombsite A"),
        new("ct_a2_support", ResolvedSite.A, CtFormationRole.A2_Support, BotRole.Rotator,
            "ct_a_stairs_cross", "ct_a_jungle_support", "ct_spawn_safe", "Bombsite A"),
        new("ct_mid_ctrl", ResolvedSite.Mid, CtFormationRole.Mid_Controller, BotRole.AWPer,
            "mid_window_right_deep", "mid_window_left_awp", "ct_jungle_safe", "Mid"),
        new("ct_b1_anchor", ResolvedSite.B, CtFormationRole.B1_Anchor, BotRole.EntryFragger,
            "b_van_behind_apps_hold", "b_van_behind_bomb_hold", "ct_b_bench_deep", "Bombsite B"),
        new("ct_b2_support", ResolvedSite.B, CtFormationRole.B2_Support, BotRole.Rotator,
            "b_short_pillar_hold_apps", "b_site_default_plant_box", "ct_b_market_window", "Bombsite B")
    };

    public static SeatAllocationResult AllocateCtSeats(
        IReadOnlyList<FormationSeat> templateSeats,
        IReadOnlyList<RealRosterMember> realTeamMembers,
        IReadOnlyList<HumanSeatClaim> humanClaims,
        string activeMapName,
        Func<RealRosterMember, FormationSeat, float>? travelCostFn = null,
        IReadOnlyDictionary<int, IReadOnlySet<ResolvedSite>>? allowedSitesByBotSlot = null)
    {
        if (templateSeats == null || templateSeats.Count == 0)
        {
            return new SeatAllocationResult(false, Array.Empty<SeatAllocationEntry>(), Array.Empty<FormationSeat>(), "EmptyTemplateSeats");
        }

        var uniqueReal = realTeamMembers
            .Where(m => m.Slot >= 0 && m.Team == CsTeam.CounterTerrorist && m.IsAlive)
            .GroupBy(m => m.Slot)
            .Select(g => g.First())
            .ToList();

        var claimedBySlot = new Dictionary<int, FormationSeat>();
        var takenSeatIds = new HashSet<string>(StringComparer.Ordinal);
        var humanSlotsAssigned = new HashSet<int>();

        // 1. Reserva primeiro reivindicações humanas explícitas e válidas para este time/mapa
        foreach (var claim in humanClaims)
        {
            if (humanSlotsAssigned.Contains(claim.HumanSlot)) continue;
            var human = uniqueReal.FirstOrDefault(m => m.IsHuman && m.Slot == claim.HumanSlot);
            if (human == null) continue;
            if (claim.Scope == HumanClaimScope.StickyMatch &&
                (claim.BoundTeam != human.Team ||
                 (!string.IsNullOrEmpty(claim.BoundMapName) && !string.Equals(claim.BoundMapName, activeMapName, StringComparison.OrdinalIgnoreCase))))
            {
                continue; // Reivindicação fixa invalidada por troca de lado ou mapa
            }

            FormationSeat? matchingSeat = null;
            if (!string.IsNullOrWhiteSpace(claim.SectorIdOrSpotHint))
            {
                matchingSeat = templateSeats.FirstOrDefault(s =>
                    !takenSeatIds.Contains(s.SeatId) &&
                    s.Site == claim.Site &&
                    (s.SeatId.Contains(claim.SectorIdOrSpotHint, StringComparison.OrdinalIgnoreCase) ||
                     s.InitialSpotId.Contains(claim.SectorIdOrSpotHint, StringComparison.OrdinalIgnoreCase)));
            }

            matchingSeat ??= templateSeats.FirstOrDefault(s =>
                !takenSeatIds.Contains(s.SeatId) &&
                s.Site == claim.Site);

            if (matchingSeat != null)
            {
                claimedBySlot[human.Slot] = matchingSeat;
                takenSeatIds.Add(matchingSeat.SeatId);
                humanSlotsAssigned.Add(human.Slot);
            }
        }

        // Humanos no time que não fizeram call específica ainda assim NÃO viram slots fictícios:
        // se houver um humano sem call num time de 4 bots + 1 humano, o assento restante vira lacuna declarada.
        var botsToAssign = uniqueReal
            .Where(m => !m.IsHuman)
            .OrderBy(m => m.Slot)
            .Take(templateSeats.Count)
            .ToList();

        var freeSeats = templateSeats
            .Where(s => !takenSeatIds.Contains(s.SeatId))
            .OrderBy(s => s.SeatId, StringComparer.Ordinal)
            .ToList();

        var entries = new List<SeatAllocationEntry>();
        foreach (var kvp in claimedBySlot.OrderBy(x => x.Key))
        {
            var hMember = uniqueReal.First(m => m.Slot == kvp.Key);
            entries.Add(new SeatAllocationEntry(kvp.Value, hMember, IsHumanOccupied: true, IsUnfilledGap: false));
        }

        // 2. Matching exato de custo mínimo entre bots reais e assentos livres.
        // Corrige defeito T2: custos negativos (ex: bônus -120f de AWP no Mid) invalidavam a poda
        // ingênua `accCost >= bestCost`. Para CS2 (freeSeats <= 7; até 5! = 120 permutações), usa-se
        // busca exaustiva determinística; para tamanhos maiores, usa-se limite inferior admissível.
        int k = Math.Min(botsToAssign.Count, freeSeats.Count);
        var bestPerm = new int[k];
        if (k > 0)
        {
            var costMatrix = new float[botsToAssign.Count, freeSeats.Count];
            var rowMin = new float[botsToAssign.Count];
            for (int bi = 0; bi < botsToAssign.Count; bi++)
            {
                var bot = botsToAssign[bi];
                IReadOnlySet<ResolvedSite>? allowed = null;
                bool hasRestriction = allowedSitesByBotSlot != null && allowedSitesByBotSlot.TryGetValue(bot.Slot, out allowed);
                float minInRow = float.PositiveInfinity;

                for (int si = 0; si < freeSeats.Count; si++)
                {
                    var seat = freeSeats[si];
                    float cost = (hasRestriction && allowed != null && !allowed.Contains(seat.Site))
                        ? float.PositiveInfinity
                        : ComputeAssignmentCost(bot, seat, travelCostFn);
                    costMatrix[bi, si] = cost;
                    if (cost < minInRow) minInRow = cost;
                }
                rowMin[bi] = minInRow;
            }

            // Limite inferior matematicamente válido (soma dos mínimos das linhas restantes)
            bool useExhaustive = freeSeats.Count <= 7;
            var suffixMin = new float[k + 1];
            for (int bi = k - 1; bi >= 0; bi--)
            {
                suffixMin[bi] = suffixMin[bi + 1] + rowMin[bi];
            }

            const float TieEpsilon = 1e-5f;
            float bestCost = float.PositiveInfinity;
            bool foundSolution = false;
            var curPerm = new int[k];
            var usedSeatIdx = new bool[freeSeats.Count];

            void Search(int botIdx, float accCost)
            {
                if (!useExhaustive && foundSolution && (accCost + suffixMin[botIdx]) > bestCost + TieEpsilon)
                {
                    return;
                }

                if (botIdx == k)
                {
                    if (!foundSolution || accCost < bestCost - TieEpsilon ||
                        (MathF.Abs(accCost - bestCost) <= TieEpsilon && IsLexicographicallySmaller(curPerm, bestPerm, freeSeats)))
                    {
                        foundSolution = true;
                        bestCost = accCost;
                        Array.Copy(curPerm, bestPerm, k);
                    }
                    return;
                }

                for (int si = 0; si < freeSeats.Count; si++)
                {
                    if (usedSeatIdx[si]) continue;
                    float edgeCost = costMatrix[botIdx, si];
                    if (float.IsPositiveInfinity(edgeCost)) continue;
                    usedSeatIdx[si] = true;
                    curPerm[botIdx] = si;
                    Search(botIdx + 1, accCost + edgeCost);
                    usedSeatIdx[si] = false;
                }
            }

            Search(0, 0f);

            if (!foundSolution)
            {
                return new SeatAllocationResult(false, entries, freeSeats, "NoFeasibleSeatAssignment");
            }

            var assignedFreeIndices = new HashSet<int>();
            for (int bi = 0; bi < k; bi++)
            {
                int si = bestPerm[bi];
                assignedFreeIndices.Add(si);
                entries.Add(new SeatAllocationEntry(freeSeats[si], botsToAssign[bi], IsHumanOccupied: false, IsUnfilledGap: false));
            }

            for (int si = 0; si < freeSeats.Count; si++)
            {
                if (!assignedFreeIndices.Contains(si))
                {
                    entries.Add(new SeatAllocationEntry(freeSeats[si], Occupant: null, IsHumanOccupied: false, IsUnfilledGap: true));
                }
            }
        }
        else
        {
            foreach (var fs in freeSeats)
            {
                entries.Add(new SeatAllocationEntry(fs, Occupant: null, IsHumanOccupied: false, IsUnfilledGap: true));
            }
        }

        // 3. Validação atômica de invariantes: zero dono duplicado, zero assento duplicado, zero spot duplicado entre bots ocupados
        var occupiedEntries = entries.Where(e => !e.IsUnfilledGap && e.Occupant != null).ToList();
        bool uniqueOwners = occupiedEntries.Select(e => e.Occupant!.Slot).Distinct().Count() == occupiedEntries.Count;
        bool uniqueSeats = entries.Select(e => e.Seat.SeatId).Distinct(StringComparer.Ordinal).Count() == entries.Count;
        bool uniqueSpots = occupiedEntries.Select(e => e.Seat.InitialSpotId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == occupiedEntries.Count;

        if (!uniqueOwners || !uniqueSeats || !uniqueSpots)
        {
            return new SeatAllocationResult(false, entries, Array.Empty<FormationSeat>(),
                $"InvariantViolation(owners={uniqueOwners},seats={uniqueSeats},spots={uniqueSpots})");
        }

        var unfilled = entries.Where(e => e.IsUnfilledGap).Select(e => e.Seat).ToList();
        return new SeatAllocationResult(true, entries, unfilled, string.Empty);
    }

    private static bool IsLexicographicallySmaller(int[] candidate, int[] currentBest, IReadOnlyList<FormationSeat> freeSeats)
    {
        for (int i = 0; i < candidate.Length; i++)
        {
            int cmp = string.Compare(freeSeats[candidate[i]].SeatId, freeSeats[currentBest[i]].SeatId, StringComparison.Ordinal);
            if (cmp != 0) return cmp < 0;
        }
        return false;
    }

    public static float ComputeAssignmentCost(
        RealRosterMember bot,
        FormationSeat seat,
        Func<RealRosterMember, FormationSeat, float>? travelCostFn)
    {
        float cost = travelCostFn != null ? travelCostFn(bot, seat) : 0f;

        // Afinidade de arma e role real
        if (bot.HasAwp)
        {
            cost += seat.FormationRole == CtFormationRole.Mid_Controller ? -120f : 220f;
        }
        else if (seat.FormationRole == CtFormationRole.Mid_Controller && bot.AssignedRole != BotRole.AWPer)
        {
            cost += 80f;
        }

        if (bot.AssignedRole.HasValue && bot.AssignedRole.Value != seat.DefaultBotRole)
        {
            cost += 25f;
        }

        return cost;
    }
}
