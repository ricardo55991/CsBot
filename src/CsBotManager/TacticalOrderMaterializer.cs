#pragma warning disable CS8600, CS8602, CS8604, CS8620
using System;
using System.Collections.Generic;
using System.Linq;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Tactics;

namespace CsBotManager;

/// <summary>
/// P02: Avaliador puro de cobertura complementar para duplas CT/TR.
/// Pontua pares de spots por cobertura de setores distintos + possibilidade de trade - exposição conjunta - bloqueio mútuo.
/// Sem RayTrace vinculado, declara explicitamente VisibilityUnknown quando não há prova geométrica.
/// </summary>
public sealed record ComplementaryPairScore(
    string SpotAId,
    string SpotBId,
    int DistinctSectorsCovered,
    float TradePossibilityScore,
    float SharedExposurePenalty,
    float MutualBlockPenalty,
    float TotalScore,
    string VisibilityProofStatus);

public sealed record ComplementaryCoverageContext(
    string SiteCode,
    IReadOnlyList<string> PrioritySectors,
    IReadOnlyList<string>? AlreadyCoveredSectors = null,
    IReadOnlyList<string>? SmokedBlockedAccesses = null,
    bool BotAHasAwp = false,
    bool BotBHasAwp = false,
    bool IsRetake = false,
    IReadOnlyDictionary<string, string>? SpotAccessOverrides = null);

public sealed record ComplementaryPairSelectionResult(
    TacticalSpot SpotA,
    TacticalSpot SpotB,
    ComplementaryPairScore Score,
    ComplementaryPairScore? DefaultPairScore,
    bool SelectionChangedFromDefault,
    string Rationale);

public static class ComplementaryCoverageScorer
{
    public static string InferSpotAccessTag(TacticalSpot spot, string siteCode, IReadOnlyDictionary<string, string>? overrides = null)
    {
        if (overrides != null && overrides.TryGetValue(spot.Id, out var ov) && !string.IsNullOrWhiteSpace(ov))
            return ov;

        string id = (spot.Id ?? string.Empty).ToLowerInvariant();
        string sec = (spot.Sector ?? string.Empty).ToLowerInvariant();
        if (string.Equals(siteCode, "B", StringComparison.OrdinalIgnoreCase))
        {
            if (id.Contains("short") || id.Contains("cat") || id.Contains("pillar") || id.Contains("arch") || sec.Contains("short") || sec.Contains("curto"))
                return "Short";
            if (id.Contains("market") || id.Contains("kitchen") || id.Contains("door") || sec.Contains("market") || sec.Contains("mercado"))
                return "Market";
            if (id.Contains("app") || id.Contains("van") || id.Contains("bench") || id.Contains("forest") || id.Contains("balcony") || sec.Contains("app") || sec.Contains("tapete"))
                return "Apps";
            return string.IsNullOrWhiteSpace(spot.Sector) ? "Apps" : spot.Sector;
        }

        if (id.Contains("palace") || id.Contains("under") || id.Contains("balcony") || id.Contains("shadow") || sec.Contains("palace") || sec.Contains("palacio"))
            return "Palace";
        if (id.Contains("connector") || id.Contains("jungle") || sec.Contains("connector") || sec.Contains("jungle"))
            return "Connector";
        if (id.Contains("ramp") || id.Contains("ticket") || id.Contains("stairs") || id.Contains("triple") || id.Contains("default") || id.Contains("firebox") || sec.Contains("ramp") || sec.Contains("ticket"))
            return "Ramp";
        return string.IsNullOrWhiteSpace(spot.Sector) ? "Ramp" : spot.Sector;
    }

    public static bool IsLongSightlineSpot(TacticalSpot spot)
    {
        string id = (spot.Id ?? string.Empty).ToLowerInvariant();
        return id.Contains("ticket") || id.Contains("awp") || id.Contains("jungle") || id.Contains("window") || id.Contains("stairs") || id.Contains("market") || id.Contains("bench") || id.Contains("forest");
    }

    public static bool IsCloseAnchorSpot(TacticalSpot spot)
    {
        string id = (spot.Id ?? string.Empty).ToLowerInvariant();
        return id.Contains("palace_close") || id.Contains("firebox") || id.Contains("ninja") || id.Contains("van");
    }

    public static ComplementaryPairScore ScorePair(
        TacticalSpot spotA,
        TacticalSpot spotB,
        bool hasReliableVisibilityProof = false)
    {
        float dx = spotB.X - spotA.X;
        float dy = spotB.Y - spotA.Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);

        float radA = spotA.Yaw * (MathF.PI / 180f);
        float radB = spotB.Yaw * (MathF.PI / 180f);
        float dotLook = MathF.Cos(radA) * MathF.Cos(radB) + MathF.Sin(radA) * MathF.Sin(radB);

        int distinctSectors = !string.Equals(spotA.Sector, spotB.Sector, StringComparison.OrdinalIgnoreCase) || dotLook < 0.75f
            ? 2
            : 1;
        float tradeScore = (dist >= 160f && dist <= 720f) ? 1.0f : (dist > 720f ? 0.35f : 0.4f);
        float sharedExposure = dotLook > 0.85f && dist < 240f ? 0.9f : (dotLook > 0.85f ? 0.45f : 0.0f);
        float mutualBlock = dist < 110f ? 1.0f : 0.0f;

        float total = distinctSectors * 1.5f + tradeScore - sharedExposure - mutualBlock;
        string visStatus = hasReliableVisibilityProof ? "VerifiedByGeometry" : "VisibilityUnknown";
        return new ComplementaryPairScore(spotA.Id, spotB.Id, distinctSectors, tradeScore, sharedExposure, mutualBlock, MathF.Round(total, 3), visStatus);
    }

    public static ComplementaryPairScore ScorePairContextual(
        TacticalSpot spotA,
        TacticalSpot spotB,
        ComplementaryCoverageContext ctx,
        bool hasReliableVisibilityProof = false)
    {
        var baseScore = ScorePair(spotA, spotB, hasReliableVisibilityProof);
        string tagA = InferSpotAccessTag(spotA, ctx.SiteCode, ctx.SpotAccessOverrides);
        string tagB = InferSpotAccessTag(spotB, ctx.SiteCode, ctx.SpotAccessOverrides);

        float dx = spotB.X - spotA.X;
        float dy = spotB.Y - spotA.Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        float radA = spotA.Yaw * (MathF.PI / 180f);
        float radB = spotB.Yaw * (MathF.PI / 180f);
        float dotLook = MathF.Cos(radA) * MathF.Cos(radB) + MathF.Sin(radA) * MathF.Sin(radB);

        float bonus = 0f;
        float penalty = 0f;

        var prioritySet = new HashSet<string>(ctx.PrioritySectors ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var coveredSet = new HashSet<string>(ctx.AlreadyCoveredSectors ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);
        var smokedSet = new HashSet<string>(ctx.SmokedBlockedAccesses ?? Array.Empty<string>(), StringComparer.OrdinalIgnoreCase);

        bool distinctAccess = !string.Equals(tagA, tagB, StringComparison.OrdinalIgnoreCase);
        int distinctCount = distinctAccess || dotLook < 0.75f ? 2 : 1;
        if (!distinctAccess)
        {
            penalty += 1.2f;
        }

        // Recompensa cobrir acessos prioritários ainda não cobertos por humano/aliado
        var coveredByPair = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { tagA, tagB };
        foreach (string sec in coveredByPair)
        {
            if (prioritySet.Contains(sec) && !coveredSet.Contains(sec) && !smokedSet.Contains(sec))
                bonus += 2.0f;
            if (coveredSet.Contains(sec))
                penalty += 0.75f;
        }

        // Smoke bloqueando acesso (ex.: Apps B smokado): evita desperdiçar os 2 no mesmo acesso bloqueado e preserva Curto/Short
        bool aSmoked = smokedSet.Contains(tagA);
        bool bSmoked = smokedSet.Contains(tagB);
        if (smokedSet.Count > 0)
        {
            if (aSmoked && bSmoked) penalty += 2.2f;
            else if (!aSmoked && !bSmoked) bonus += 1.4f;
            else bonus += 0.7f;
        }

        // Rota de recuo / bloqueio mútuo
        float extraMutualBlock = dist < 110f ? 1.3f : 0f;
        float extraSharedExp = (dotLook > 0.85f && dist < 240f) ? 0.6f : (!distinctAccess && dotLook > 0.65f ? 0.4f : 0f);

        // Afinidade de AWP com linha longa vs posição fechada
        if (ctx.BotAHasAwp)
            bonus += IsLongSightlineSpot(spotA) ? 1.25f : (IsCloseAnchorSpot(spotA) ? -0.90f : 0f);
        if (ctx.BotBHasAwp)
            bonus += IsLongSightlineSpot(spotB) ? 1.25f : (IsCloseAnchorSpot(spotB) ? -0.90f : 0f);

        // Retake: prefere ângulos convergentes distintos com trade curto-médio [160, 620]
        if (ctx.IsRetake)
        {
            if (distinctAccess && dist >= 160f && dist <= 620f) bonus += 1.1f;
            if (dist > 720f) penalty += 0.6f;
        }

        float total = distinctCount * 1.5f + baseScore.TradePossibilityScore + bonus - baseScore.SharedExposurePenalty - extraSharedExp - baseScore.MutualBlockPenalty - extraMutualBlock - penalty;
        return new ComplementaryPairScore(
            spotA.Id,
            spotB.Id,
            distinctCount,
            baseScore.TradePossibilityScore,
            MathF.Round(baseScore.SharedExposurePenalty + extraSharedExp, 3),
            MathF.Round(baseScore.MutualBlockPenalty + extraMutualBlock, 3),
            MathF.Round(total, 3),
            baseScore.VisibilityProofStatus);
    }

    public static ComplementaryPairSelectionResult? SelectBestComplementaryPair(
        IReadOnlyList<TacticalSpot> candidateSpots,
        ComplementaryCoverageContext ctx,
        bool hasReliableVisibilityProof = false)
    {
        if (candidateSpots == null || candidateSpots.Count < 2)
            return null;

        var unique = candidateSpots
            .Where(s => s != null && !string.IsNullOrWhiteSpace(s.Id))
            .GroupBy(s => s.Id, StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .ToList();
        if (unique.Count < 2)
            return null;

        var defaultScore = ScorePairContextual(unique[0], unique[1], ctx, hasReliableVisibilityProof);
        TacticalSpot bestA = unique[0];
        TacticalSpot bestB = unique[1];
        ComplementaryPairScore bestScore = defaultScore;

        const float TieEps = 1e-4f;
        for (int i = 0; i < unique.Count; i++)
        {
            for (int j = 0; j < unique.Count; j++)
            {
                if (i == j) continue;
                var sc = ScorePairContextual(unique[i], unique[j], ctx, hasReliableVisibilityProof);
                bool strictlyBetter = sc.TotalScore > bestScore.TotalScore + TieEps;
                bool deterministicTie = MathF.Abs(sc.TotalScore - bestScore.TotalScore) <= TieEps &&
                    (string.Compare(sc.SpotAId, bestScore.SpotAId, StringComparison.OrdinalIgnoreCase) < 0 ||
                     (string.Equals(sc.SpotAId, bestScore.SpotAId, StringComparison.OrdinalIgnoreCase) &&
                      string.Compare(sc.SpotBId, bestScore.SpotBId, StringComparison.OrdinalIgnoreCase) < 0));

                if (strictlyBetter || deterministicTie)
                {
                    bestA = unique[i];
                    bestB = unique[j];
                    bestScore = sc;
                }
            }
        }

        bool changed = !string.Equals(bestA.Id, unique[0].Id, StringComparison.OrdinalIgnoreCase) ||
                       !string.Equals(bestB.Id, unique[1].Id, StringComparison.OrdinalIgnoreCase);
        string rationale = changed
            ? $"SwitchedToOptimalPair({defaultScore.TotalScore:F2}->{bestScore.TotalScore:F2})"
            : $"KeptDefaultPair({bestScore.TotalScore:F2})";
        return new ComplementaryPairSelectionResult(bestA, bestB, bestScore, defaultScore, changed, rationale);
    }
}

public static class TacticalOrderMaterializer
{
	public static Dictionary<string, BotTacticalOrder> MaterializeTacticalOrders(string tacticId, CsTeam side, IReadOnlyDictionary<BotRole, int>? roleAssignments, MapProfileManager? mapProfile)
	{
		//IL_000c: Unknown result type (might be due to invalid IL or missing references)
		//IL_000e: Invalid comparison between Unknown and I4
		Dictionary<string, BotTacticalOrder> dictionary = new Dictionary<string, BotTacticalOrder>(StringComparer.OrdinalIgnoreCase);
		bool flag = (int)side == 3;
		string text = tacticId.ToLowerInvariant().Trim();
		if (flag)
		{
			if (text.Contains("anti-split b") || (text.Contains("b") && text.Contains("underpass")))
			{
				dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
				{
					TargetArea = "Mid Window",
					RoleAction = "Sniper window overwatch on Top Mid to Underpass",
					StagingSpotId = "ct_mid_window_deep_awp",
					ExecuteSpotId = "ct_mid_window_crouch",
					Stance = EngagementStance.PASSIVE_HOLD,
					FallbackSpotId = "ct_spawn_safe"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite B",
					RoleAction = "Early Van contest against Apartments B",
					StagingSpotId = "ct_b_van_peek",
					ExecuteSpotId = "ct_b_short_corner",
					Stance = EngagementStance.AGGRESSIVE_POKE,
					FallbackSpotId = "ct_b_bench_deep"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite B",
					RoleAction = "Crossfire Short/Catwalk and Market window",
					StagingSpotId = "ct_b_short_corner",
					ExecuteSpotId = "ct_b_site_default_crouch",
					Stance = EngagementStance.JIGGLE_INFO,
					FallbackSpotId = "ct_b_market_window"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite A",
					RoleAction = "Solo passive anchor on Ticket/Stairs",
					StagingSpotId = "ct_a_ticket_passive",
					ExecuteSpotId = "ct_a_stairs_cross",
					Stance = EngagementStance.PASSIVE_HOLD,
					FallbackSpotId = "ct_spawn_safe"
				};
			}
			else if (text.Contains("meio") || text.Contains("mid") || text.Contains("connector"))
			{
				dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
				{
					TargetArea = "Mid Window",
					RoleAction = "Hold sniper line on Top Mid",
					StagingSpotId = "ct_mid_window_deep_awp",
					ExecuteSpotId = "ct_mid_window_crouch",
					Stance = EngagementStance.PASSIVE_HOLD,
					FallbackSpotId = "ct_jungle_safe"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
				{
					TargetArea = "Connector",
					RoleAction = "Aggressive contest in Connector/Short",
					StagingSpotId = "ct_mid_connector_headshot",
					ExecuteSpotId = "ct_mid_short_catwalk",
					Stance = EngagementStance.AGGRESSIVE_POKE,
					FallbackSpotId = "ct_a_stairs_cross"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite A",
					RoleAction = "Support Connector and hold A Ramp",
					StagingSpotId = "ct_a_stairs_cross",
					ExecuteSpotId = "ct_a_ticket_passive",
					Stance = EngagementStance.JIGGLE_INFO,
					FallbackSpotId = "ct_spawn_safe"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite B",
					RoleAction = "Anchor B Site and watch Van",
					StagingSpotId = "ct_b_van_peek",
					ExecuteSpotId = "ct_b_site_default_crouch",
					Stance = EngagementStance.JIGGLE_INFO,
					FallbackSpotId = "ct_b_bench_deep"
				};
			}
			else if (text.Contains("stack a") || (text.Contains("a") && text.Contains("retake b")))
			{
				dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite A",
					RoleAction = "Ticket sniper covering A Ramp",
					StagingSpotId = "ct_a_ticket_passive",
					ExecuteSpotId = "ct_a_triple_jiggle",
					Stance = EngagementStance.PASSIVE_HOLD,
					FallbackSpotId = "ct_spawn_safe"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite A",
					RoleAction = "Close Palace and Ramp contest",
					StagingSpotId = "ct_a_palace_close_poke",
					ExecuteSpotId = "ct_a_firebox_oneanddone",
					Stance = EngagementStance.AGGRESSIVE_POKE,
					FallbackSpotId = "ct_a_ninja_hide"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite A",
					RoleAction = "Jungle support and stairs crossfire",
					StagingSpotId = "ct_a_stairs_cross",
					ExecuteSpotId = "ct_a_jungle_support",
					Stance = EngagementStance.JIGGLE_INFO,
					FallbackSpotId = "ct_jungle_safe"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite B",
					RoleAction = "Deep anchor info on B bench for retake",
					StagingSpotId = "ct_b_bench_deep",
					ExecuteSpotId = "ct_b_site_default_crouch",
					Stance = EngagementStance.PASSIVE_HOLD,
					FallbackSpotId = "ct_b_market_window"
				};
			}
			else
			{
				dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
				{
					TargetArea = "Mid Window",
					RoleAction = "Window sniper overwatch",
					StagingSpotId = "ct_mid_window_crouch",
					ExecuteSpotId = "ct_mid_window_deep_awp",
					Stance = EngagementStance.PASSIVE_HOLD,
					FallbackSpotId = "ct_jungle_safe"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite A",
					RoleAction = "A Ramp and Palace contest",
					StagingSpotId = "ct_a_palace_close_poke",
					ExecuteSpotId = "ct_a_stairs_cross",
					Stance = EngagementStance.AGGRESSIVE_POKE,
					FallbackSpotId = "ct_a_ticket_passive"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
				{
					TargetArea = "Connector",
					RoleAction = "Connector/Short rotation pivot",
					StagingSpotId = "ct_mid_connector_headshot",
					ExecuteSpotId = "ct_a_stairs_cross",
					Stance = EngagementStance.JIGGLE_INFO,
					FallbackSpotId = "ct_spawn_safe"
				};
				dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
				{
					TargetArea = "Bombsite B",
					RoleAction = "Anchor B Site and watch Apartments",
					StagingSpotId = "ct_b_van_peek",
					ExecuteSpotId = "ct_b_site_default_crouch",
					Stance = EngagementStance.JIGGLE_INFO,
					FallbackSpotId = "ct_b_bench_deep"
				};
			}
		}
		else if (text.Contains("fake a"))
		{
			dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
			{
				TargetArea = "Ramp A",
				RoleAction = "Fake pressure on A Ramp with sniper line",
				StagingSpotId = "tr_staging_a_ramp",
				ExecuteSpotId = "tr_exec_a_triple_clear",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_t_roof",
				IsNoiseGroup = true
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
			{
				TargetArea = "Palace",
				RoleAction = "Fake Palace presence with sounds/flashes",
				StagingSpotId = "tr_staging_palace_room",
				ExecuteSpotId = "tr_exec_a_site_default",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_t_roof",
				IsNoiseGroup = true
			};
			dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
			{
				TargetArea = "Bombsite B",
				RoleAction = "Fast push Apartments B into site during A fake",
				StagingSpotId = "tr_staging_b_apartments_kitchen",
				ExecuteSpotId = "tr_exec_b_site_plant",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_b_apartments_house"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
			{
				TargetArea = "Bombsite B",
				RoleAction = "Advance Apartments B with C4 and plant at B Site",
				StagingSpotId = "tr_staging_b_apartments_kitchen",
				ExecuteSpotId = "tr_exec_b_site_plant",
				Stance = EngagementStance.JIGGLE_INFO,
				FallbackSpotId = "tr_staging_b_apartments_house"
			};
		}
		else if (text.Contains("fake b"))
		{
			dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
			{
				TargetArea = "Apartments B",
				RoleAction = "Fake pressure on Apartments B",
				StagingSpotId = "tr_staging_b_apartments_house",
				ExecuteSpotId = "tr_exec_b_van_clear",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_spawn_safe",
				IsNoiseGroup = true
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
			{
				TargetArea = "Underpass",
				RoleAction = "Fake Underpass noise and push towards Catwalk",
				StagingSpotId = "tr_staging_underpass_top",
				ExecuteSpotId = "tr_exec_b_market_push",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_t_roof",
				IsNoiseGroup = true
			};
			dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
			{
				TargetArea = "Palace",
				RoleAction = "Infiltrate Palace into A Site during B fake",
				StagingSpotId = "tr_staging_palace_room",
				ExecuteSpotId = "tr_exec_a_site_default",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_t_roof"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
			{
				TargetArea = "Ramp A",
				RoleAction = "Advance Ramp A with C4 and plant at A Default",
				StagingSpotId = "tr_staging_a_ramp",
				ExecuteSpotId = "tr_exec_a_site_default",
				Stance = EngagementStance.JIGGLE_INFO,
				FallbackSpotId = "tr_staging_t_roof"
			};
		}
		else if (text.Contains("execução b") || text.Contains("rush b") || text.Contains("tapete"))
		{
			dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
			{
				TargetArea = "Apartments B",
				RoleAction = "Cover Apartments B and long angle on Van",
				StagingSpotId = "tr_staging_b_apartments_house",
				ExecuteSpotId = "tr_exec_b_van_clear",
				Stance = EngagementStance.PASSIVE_HOLD,
				FallbackSpotId = "tr_spawn_safe"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
			{
				TargetArea = "Bombsite B",
				RoleAction = "Fast push through Apartments onto Van and Site",
				StagingSpotId = "tr_staging_b_apartments_kitchen",
				ExecuteSpotId = "tr_exec_b_site_plant",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_b_apartments_house"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
			{
				TargetArea = "Bombsite B",
				RoleAction = "Follow entry, secure site and plant C4",
				StagingSpotId = "tr_staging_b_apartments_kitchen",
				ExecuteSpotId = "tr_exec_b_site_plant",
				Stance = EngagementStance.JIGGLE_INFO,
				FallbackSpotId = "tr_staging_b_apartments_house"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
			{
				TargetArea = "Underpass",
				RoleAction = "Lurk Underpass to cut CT Window/Short rotations",
				StagingSpotId = "tr_staging_underpass_top",
				ExecuteSpotId = "tr_exec_b_market_push",
				Stance = EngagementStance.PASSIVE_HOLD,
				FallbackSpotId = "tr_staging_t_roof"
			};
		}
		else if (text.Contains("split b"))
		{
			dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
			{
				TargetArea = "Top Mid",
				RoleAction = "Sniper pin on Mid Window",
				StagingSpotId = "tr_staging_top_mid_boxes",
				ExecuteSpotId = "tr_exec_b_site_plant",
				Stance = EngagementStance.PASSIVE_HOLD,
				FallbackSpotId = "tr_spawn_safe"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
			{
				TargetArea = "Catwalk / Short",
				RoleAction = "Push Short/Catwalk into Bombsite B",
				StagingSpotId = "tr_staging_underpass_top",
				ExecuteSpotId = "tr_exec_b_site_plant",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_top_mid_boxes"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
			{
				TargetArea = "Apartments B",
				RoleAction = "Advance Apartments with C4 into B Site",
				StagingSpotId = "tr_staging_b_apartments_kitchen",
				ExecuteSpotId = "tr_exec_b_site_plant",
				Stance = EngagementStance.JIGGLE_INFO,
				FallbackSpotId = "tr_staging_b_apartments_house"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
			{
				TargetArea = "Underpass",
				RoleAction = "Underpass control and flank cover",
				StagingSpotId = "tr_staging_underpass_top",
				ExecuteSpotId = "tr_exec_b_market_push",
				Stance = EngagementStance.JIGGLE_INFO,
				FallbackSpotId = "tr_staging_t_roof"
			};
		}
		else if (text.Contains("split a"))
		{
			dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
			{
				TargetArea = "Top Mid",
				RoleAction = "Overwatch Top Mid into Connector",
				StagingSpotId = "tr_staging_top_mid_boxes",
				ExecuteSpotId = "tr_exec_mid_connector_push",
				Stance = EngagementStance.PASSIVE_HOLD,
				FallbackSpotId = "tr_spawn_safe"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
			{
				TargetArea = "Palace",
				RoleAction = "Entry Palace onto A Default",
				StagingSpotId = "tr_staging_palace_room",
				ExecuteSpotId = "tr_exec_a_site_default",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_t_roof"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
			{
				TargetArea = "Ramp A",
				RoleAction = "Advance Ramp A with C4 for plant",
				StagingSpotId = "tr_staging_a_ramp",
				ExecuteSpotId = "tr_exec_a_site_default",
				Stance = EngagementStance.JIGGLE_INFO,
				FallbackSpotId = "tr_staging_t_roof"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
			{
				TargetArea = "Connector",
				RoleAction = "Push Underpass to Connector to pinch A Site",
				StagingSpotId = "tr_staging_underpass_top",
				ExecuteSpotId = "tr_exec_mid_connector_push",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_top_mid_boxes"
			};
		}
		else
		{
			dictionary[RoleManager.GetOrderKey(BotRole.AWPer)] = new BotTacticalOrder
			{
				TargetArea = "Ramp A",
				RoleAction = "Sniper line on Ticket and CT from Ramp",
				StagingSpotId = "tr_staging_a_ramp",
				ExecuteSpotId = "tr_exec_a_triple_clear",
				Stance = EngagementStance.PASSIVE_HOLD,
				FallbackSpotId = "tr_staging_t_roof"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.EntryFragger)] = new BotTacticalOrder
			{
				TargetArea = "Palace",
				RoleAction = "Entry A Site from Palace room",
				StagingSpotId = "tr_staging_palace_room",
				ExecuteSpotId = "tr_exec_a_site_default",
				Stance = EngagementStance.AGGRESSIVE_POKE,
				FallbackSpotId = "tr_staging_t_roof"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Rotator)] = new BotTacticalOrder
			{
				TargetArea = "Ramp A",
				RoleAction = "Advance Ramp A with C4 and plant at Default",
				StagingSpotId = "tr_staging_a_ramp",
				ExecuteSpotId = "tr_exec_a_site_default",
				Stance = EngagementStance.JIGGLE_INFO,
				FallbackSpotId = "tr_staging_t_roof"
			};
			dictionary[RoleManager.GetOrderKey(BotRole.Anchor)] = new BotTacticalOrder
			{
				TargetArea = "Top Mid",
				RoleAction = "Lurk Mid/T Roof to cut CT pushes",
				StagingSpotId = "tr_staging_top_mid_boxes",
				ExecuteSpotId = "tr_exec_a_stairs_clear",
				Stance = EngagementStance.PASSIVE_HOLD,
				FallbackSpotId = "tr_spawn_safe"
			};
		}
		if (mapProfile != null)
		{
			foreach (KeyValuePair<string, BotTacticalOrder> item in dictionary)
			{
				BotTacticalOrder value = item.Value;
				if (!string.IsNullOrEmpty(value.StagingSpotId) && mapProfile.GetSpotById(value.StagingSpotId) == null)
				{
					value.StagingSpotId = (flag ? "ct_spawn_safe" : "tr_spawn_safe");
				}
				if (!string.IsNullOrEmpty(value.ExecuteSpotId) && mapProfile.GetSpotById(value.ExecuteSpotId) == null)
				{
					value.ExecuteSpotId = value.StagingSpotId;
				}
			}
		}
		return dictionary;
	}

	public sealed record CtTeamCompositionMember(
		int Slot,
		bool IsHuman,
		bool IsAlive,
		string Name,
		float PosX,
		float PosY,
		float PosZ,
		bool HasAwp = false,
		BotRole? AssignedRole = null,
		string? ObservedSector = null);

	public sealed record CtHumanAllocationSummary(
		int HumanSlot,
		string AssignedSite,
		string Source,
		bool IsAlive);

	public sealed record CtTeamCompositionResult(
		bool IsValid,
		string TacticId,
		IReadOnlyList<CtFormationAssignment> BotAssignments,
		CtHumanAllocationSummary? HumanAllocation,
		IReadOnlyList<string> UnfilledSeatIds,
		string ValidationDetail);

	public static IReadOnlyList<FormationSeat> GetCtTemplateSeatsForTactic(string? tacticId, string? tacticName)
	{
		string id = (tacticId ?? string.Empty).ToUpperInvariant();
		if (HumanCtPositionPolicy.IsStackOrGambleTactic(tacticId, tacticName, out string stackSite))
		{
			if (stackSite == "B")
			{
				return new List<FormationSeat>
				{
					new("ct_stack_b1", ResolvedSite.B, CtFormationRole.B1_Anchor, BotRole.Anchor,
						"b_van_behind_apps_hold", "b_van_behind_bomb_hold", "ct_b_bench_deep", "Bombsite B"),
					new("ct_stack_b2", ResolvedSite.B, CtFormationRole.B2_Support, BotRole.Rotator,
						"b_short_pillar_hold_apps", "b_site_default_plant_box", "ct_b_market_window", "Bombsite B"),
					new("ct_stack_b3", ResolvedSite.B, CtFormationRole.B2_Support, BotRole.EntryFragger,
						"ct_b_market_window", "ct_b_bench_deep", "ct_b_market_door", "Bombsite B"),
					new("ct_stack_mid", ResolvedSite.Mid, CtFormationRole.Mid_Controller, BotRole.AWPer,
						"mid_window_right_deep", "mid_window_left_awp", "ct_jungle_safe", "Mid"),
					new("ct_stack_a1", ResolvedSite.A, CtFormationRole.A1_Anchor, BotRole.Anchor,
						"a_default_plant_headshot", "a_firebox_ninja_hold", "ct_a_stairs_cross", "Bombsite A")
				};
			}
			return new List<FormationSeat>
			{
				new("ct_stack_a1", ResolvedSite.A, CtFormationRole.A1_Anchor, BotRole.Anchor,
					"a_default_plant_headshot", "a_firebox_ninja_hold", "ct_a_stairs_cross", "Bombsite A"),
				new("ct_stack_a2", ResolvedSite.A, CtFormationRole.A2_Support, BotRole.Rotator,
					"ct_a_stairs_cross", "ct_a_jungle_support", "ct_spawn_safe", "Bombsite A"),
				new("ct_stack_a3", ResolvedSite.A, CtFormationRole.A2_Support, BotRole.EntryFragger,
					"ct_a_palace_close_poke", "ct_a_ticket_passive", "ct_jungle_safe", "Bombsite A"),
				new("ct_stack_mid", ResolvedSite.Mid, CtFormationRole.Mid_Controller, BotRole.AWPer,
					"mid_window_right_deep", "mid_window_left_awp", "ct_jungle_safe", "Mid"),
				new("ct_stack_b1", ResolvedSite.B, CtFormationRole.B1_Anchor, BotRole.Anchor,
					"b_van_behind_apps_hold", "b_van_behind_bomb_hold", "ct_b_bench_deep", "Bombsite B")
			};
		}

		if (id.Contains("MID_AGGRESSIVE_DOMINANCE") || id.Contains("1_3_1") || id.Contains("1_2_2"))
		{
			return new List<FormationSeat>
			{
				new("ct_mid_dom_a1", ResolvedSite.A, CtFormationRole.A1_Anchor, BotRole.Anchor,
					"a_default_plant_headshot", "a_firebox_ninja_hold", "ct_a_stairs_cross", "Bombsite A"),
				new("ct_mid_dom_m1", ResolvedSite.Mid, CtFormationRole.Mid_Controller, BotRole.AWPer,
					"mid_window_right_deep", "mid_window_left_awp", "ct_jungle_safe", "Mid"),
				new("ct_mid_dom_m2", ResolvedSite.Mid, CtFormationRole.A2_Support, BotRole.Rotator,
					"ct_a_stairs_cross", "ct_a_jungle_support", "ct_spawn_safe", "Mid"),
				new("ct_mid_dom_b1", ResolvedSite.B, CtFormationRole.B1_Anchor, BotRole.Anchor,
					"b_van_behind_apps_hold", "b_van_behind_bomb_hold", "ct_b_bench_deep", "Bombsite B"),
				new("ct_mid_dom_b2", ResolvedSite.B, CtFormationRole.B2_Support, BotRole.Rotator,
					"b_short_pillar_hold_apps", "b_site_default_plant_box", "ct_b_market_window", "Bombsite B")
			};
		}

		return FormationSeatAllocator.DefaultCt212Seats;
	}

	private static ResolvedSite ParseSiteHint(string? raw)
	{
		if (string.IsNullOrWhiteSpace(raw)) return ResolvedSite.Unknown;
		string norm = raw.Trim();
		if (norm.Equals("A", StringComparison.OrdinalIgnoreCase)) return ResolvedSite.A;
		if (norm.Equals("B", StringComparison.OrdinalIgnoreCase)) return ResolvedSite.B;
		if (norm.Equals("Mid", StringComparison.OrdinalIgnoreCase) || norm.Equals("Middle", StringComparison.OrdinalIgnoreCase))
			return ResolvedSite.Mid;
		if (HumanCtPositionPolicy.TryResolveOption(norm, out var opt) && !string.IsNullOrEmpty(opt.CanonicalSector))
		{
			return opt.CanonicalSector switch
			{
				"A" => ResolvedSite.A,
				"B" => ResolvedSite.B,
				"Mid" => ResolvedSite.Mid,
				_ => ResolvedSite.Unknown
			};
		}
		return MapSiteResolver.Resolve(norm, null).Site;
	}

	private static string ToSiteLabel(ResolvedSite site) => site switch
	{
		ResolvedSite.A => "A",
		ResolvedSite.B => "B",
		_ => "Mid"
	};

	/// <summary>
	/// V3-T1: Resolve composição real CT (bots + humano vivo) preservando táticas não-2-1-2 (stack/mid dominance),
	/// sem modificar o otimizador/poda de T2 em FormationSeatAllocator.
	/// Matching exato de custo estritamente não-negativo sobre todas as permutações (até 5! = 120).
	/// </summary>
	public static CtTeamCompositionResult ResolveCtTeamComposition(
		string? tacticId,
		string? tacticName,
		IReadOnlyList<CtTeamCompositionMember> members,
		IReadOnlyList<HumanSeatClaim>? humanClaims = null,
		string activeMapName = "de_mirage")
	{
		string resolvedTacticId = string.IsNullOrWhiteSpace(tacticId) ? "CT_STANDARD_2_1_2_BALANCED" : tacticId!;
		var templateSeats = GetCtTemplateSeatsForTactic(resolvedTacticId, tacticName);
		bool isStackTactic = HumanCtPositionPolicy.IsStackOrGambleTactic(resolvedTacticId, tacticName, out string stackSiteStr);

		var aliveHumans = (members ?? Array.Empty<CtTeamCompositionMember>())
			.Where(m => m.Slot >= 0 && m.IsHuman && m.IsAlive)
			.GroupBy(m => m.Slot)
			.Select(g => g.First())
			.OrderBy(m => m.Slot)
			.ToList();

		var aliveBots = (members ?? Array.Empty<CtTeamCompositionMember>())
			.Where(m => m.Slot >= 0 && !m.IsHuman && m.IsAlive)
			.GroupBy(m => m.Slot)
			.Select(g => g.First())
			.OrderBy(m => m.Slot)
			.ToList();

		var takenSeatIds = new HashSet<string>(StringComparer.Ordinal);
		CtHumanAllocationSummary? humanAlloc = null;
		ResolvedSite humanSite = ResolvedSite.Unknown;

		if (aliveHumans.Count > 0)
		{
			var human = aliveHumans[0];
			ResolvedSite desiredSite = ResolvedSite.Unknown;
			string source = "FallbackSeat";

			if (isStackTactic)
			{
				desiredSite = stackSiteStr == "B" ? ResolvedSite.B : ResolvedSite.A;
				source = "StackTacticOverride";
			}
			else
			{
				var validClaim = (humanClaims ?? Array.Empty<HumanSeatClaim>())
					.FirstOrDefault(c => c.HumanSlot == human.Slot &&
					                     (c.Scope != HumanClaimScope.StickyMatch ||
					                      (c.BoundTeam == CsTeam.CounterTerrorist &&
					                       (string.IsNullOrEmpty(c.BoundMapName) ||
					                        string.Equals(c.BoundMapName, activeMapName, StringComparison.OrdinalIgnoreCase)))));
				if (validClaim != null && validClaim.Site != ResolvedSite.Unknown)
				{
					desiredSite = validClaim.Site;
					source = validClaim.Scope == HumanClaimScope.StickyMatch ? "StickyHumanClaim" : "RoundHumanClaim";
				}
				else
				{
					var obs = ParseSiteHint(human.ObservedSector);
					if (obs != ResolvedSite.Unknown)
					{
						desiredSite = obs;
						source = "ObservedHumanSector";
					}
				}
			}

			FormationSeat? humanSeat = desiredSite != ResolvedSite.Unknown
				? templateSeats.FirstOrDefault(s => !takenSeatIds.Contains(s.SeatId) && s.Site == desiredSite)
				: null;
			humanSeat ??= templateSeats.FirstOrDefault(s => s.Site == ResolvedSite.Mid)
			              ?? templateSeats.FirstOrDefault(s => s.FormationRole is CtFormationRole.A2_Support or CtFormationRole.B2_Support)
			              ?? templateSeats[0];

			takenSeatIds.Add(humanSeat.SeatId);
			humanSite = humanSeat.Site;
			humanAlloc = new CtHumanAllocationSummary(human.Slot, ToSiteLabel(humanSeat.Site), source, IsAlive: true);
		}

		var freeSeats = templateSeats.Where(s => !takenSeatIds.Contains(s.SeatId)).ToList();

		// Prioriza cobertura crítica de A e B quando há menos bots do que vagas livres
		int assignCount = Math.Min(aliveBots.Count, freeSeats.Count);
		var prioritizedFreeSeats = freeSeats
			.Select((seat, idx) =>
			{
				int prio = 50 + idx;
				if (!isStackTactic)
				{
					if (seat.FormationRole == CtFormationRole.A1_Anchor && humanSite != ResolvedSite.A) prio = 0;
					else if (seat.FormationRole == CtFormationRole.B1_Anchor && humanSite != ResolvedSite.B) prio = 1;
					else if (seat.Site == ResolvedSite.A && humanSite != ResolvedSite.A) prio = 2;
					else if (seat.Site == ResolvedSite.B && humanSite != ResolvedSite.B) prio = 3;
					else if (seat.FormationRole == CtFormationRole.Mid_Controller) prio = 4;
					else prio = 10 + idx;
				}
				return (Seat: seat, Priority: prio);
			})
			.OrderBy(x => x.Priority)
			.Select(x => x.Seat)
			.ToList();

		var selectedSeats = prioritizedFreeSeats.Take(assignCount).ToList();
		var unfilledSeatIds = prioritizedFreeSeats.Skip(assignCount).Select(s => s.SeatId).ToList();

		// Matching exato (sem poda para não herdar defeito latente de T2) com custos estritamente não-negativos
		var bestPerm = new int[assignCount];
		if (assignCount > 0)
		{
			var botsToAssign = aliveBots.Take(assignCount).ToList();
			var costMatrix = new float[assignCount, assignCount];
			for (int bi = 0; bi < assignCount; bi++)
			{
				var bot = botsToAssign[bi];
				for (int si = 0; si < assignCount; si++)
				{
					var seat = selectedSeats[si];
					float c = 0f;
					if (bot.HasAwp)
					{
						c += seat.FormationRole == CtFormationRole.Mid_Controller ? 0f : 100f;
					}
					else if (seat.FormationRole == CtFormationRole.Mid_Controller && bot.AssignedRole != BotRole.AWPer)
					{
						c += 60f;
					}
					if (bot.AssignedRole.HasValue && bot.AssignedRole.Value != seat.DefaultBotRole)
					{
						c += 20f;
					}
					costMatrix[bi, si] = c;
				}
			}

			float bestCost = float.MaxValue;
			var curPerm = new int[assignCount];
			var used = new bool[assignCount];
			void Enumerate(int bi, float acc)
			{
				if (bi == assignCount)
				{
					if (acc < bestCost)
					{
						bestCost = acc;
						Array.Copy(curPerm, bestPerm, assignCount);
					}
					return;
				}
				for (int si = 0; si < assignCount; si++)
				{
					if (used[si]) continue;
					used[si] = true;
					curPerm[bi] = si;
					Enumerate(bi + 1, acc + costMatrix[bi, si]);
					used[si] = false;
				}
			}
			Enumerate(0, 0f);
		}

		var botAssignments = new List<CtFormationAssignment>(assignCount);
		for (int bi = 0; bi < assignCount; bi++)
		{
			var bot = aliveBots[bi];
			var seat = selectedSeats[bestPerm[bi]];
			botAssignments.Add(new CtFormationAssignment
			{
				Slot = bot.Slot,
				FormationRole = seat.FormationRole,
				AssignedSite = ToSiteLabel(seat.Site),
				InitialSpot = seat.InitialSpotId,
				ExecuteSpot = seat.ExecuteSpotId,
				RotationPolicy = "HoldUntilTrigger",
				HoldMinimumDuration = seat.Site == ResolvedSite.Mid ? 15f : 20f,
				RotationTrigger = "None"
			});
		}

		bool uniqueSlots = botAssignments.Select(a => a.Slot).Distinct().Count() == botAssignments.Count;
		bool humanNotDuplicated = humanAlloc == null || botAssignments.All(a => a.Slot != humanAlloc.HumanSlot);
		bool uniqueSpots = botAssignments.Select(a => a.InitialSpot).Distinct(StringComparer.OrdinalIgnoreCase).Count() == botAssignments.Count;
		bool coversA = isStackTactic || botAssignments.Any(a => a.AssignedSite == "A") || (humanAlloc?.AssignedSite == "A");
		bool coversB = isStackTactic || botAssignments.Any(a => a.AssignedSite == "B") || (humanAlloc?.AssignedSite == "B");
		int totalAlive = aliveBots.Count + (humanAlloc != null ? 1 : 0);
		bool minCoverageOk = totalAlive < 2 || (coversA && coversB);
		bool allBotsHaveRole = botAssignments.Count == Math.Min(aliveBots.Count, freeSeats.Count);

		bool valid = uniqueSlots && humanNotDuplicated && uniqueSpots && minCoverageOk && allBotsHaveRole;
		string detail = valid
			? $"ok(tactic={resolvedTacticId},bots={botAssignments.Count},human={humanAlloc?.AssignedSite ?? "none"},unfilled={unfilledSeatIds.Count})"
			: $"invalid(uniqueSlots={uniqueSlots},humanNotDup={humanNotDuplicated},uniqueSpots={uniqueSpots},coversA={coversA},coversB={coversB},allBots={allBotsHaveRole})";

		return new CtTeamCompositionResult(valid, resolvedTacticId, botAssignments, humanAlloc, unfilledSeatIds, detail);
	}

	private static bool HasAwpWeapon(CCSPlayerController bot)
	{
		try
		{
			var weapons = bot.PlayerPawn.Value?.WeaponServices?.MyWeapons;
			if (weapons == null) return false;
			foreach (var handle in weapons)
			{
				var dn = handle.Value?.DesignerName;
				if (!string.IsNullOrEmpty(dn) && dn.Contains("awp", StringComparison.OrdinalIgnoreCase))
					return true;
			}
		}
		catch { }
		return false;
	}

	public static bool MaterializeCtStandard212Formation(
		TacticalPlan plan,
		IReadOnlyList<CCSPlayerController>? ctBots,
		MapProfileManager? mapProfile,
		MatchTelemetryLogger? logger,
		string decisionId,
		IReadOnlyList<CCSPlayerController>? ctHumans = null,
		IReadOnlyList<HumanSeatClaim>? humanClaims = null)
	{
		if (plan == null)
		{
			return false;
		}
		plan.CtFormationAssignments.Clear();
		string value = ((!string.IsNullOrEmpty(plan.CurrentTactic)) ? plan.CurrentTactic : (plan.TacticName ?? "Defesa Padrão 2-1-2"));
		string tacticId = !string.IsNullOrEmpty(plan.SelectedTactic) ? plan.SelectedTactic : "CT_STANDARD_2_1_2_BALANCED";

		List<CtFormationAssignment> list2;
		CtHumanAllocationSummary? humanAlloc = null;
		bool validWithHuman = false;
		bool hasRealBots = ctBots != null && ctBots.Count > 0;
		if (hasRealBots)
		{
			var members = new List<CtTeamCompositionMember>();
			foreach (var b in ctBots!)
			{
				if ((CEntityInstance)(object)b == (CEntityInstance)null || !((CEntityInstance)b).IsValid || !b.IsBot) continue;
				var pos = b.PlayerPawn.Value?.AbsOrigin;
				members.Add(new CtTeamCompositionMember(
					b.Slot, IsHuman: false, IsAlive: b.PawnIsAlive, b.PlayerName,
					pos?.X ?? 0f, pos?.Y ?? 0f, pos?.Z ?? 0f,
					HasAwp: HasAwpWeapon(b), AssignedRole: null, ObservedSector: null));
			}
			if (ctHumans != null)
			{
				foreach (var h in ctHumans)
				{
					if ((CEntityInstance)(object)h == (CEntityInstance)null || !((CEntityInstance)h).IsValid || h.IsBot || h.Team != CsTeam.CounterTerrorist) continue;
					var pos = h.PlayerPawn.Value?.AbsOrigin;
					string? obsSector = pos != null ? CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(pos.X, pos.Y, pos.Z).AssociatedBomb : null;
					members.Add(new CtTeamCompositionMember(
						h.Slot, IsHuman: true, IsAlive: h.PawnIsAlive, h.PlayerName,
						pos?.X ?? 0f, pos?.Y ?? 0f, pos?.Z ?? 0f,
						HasAwp: false, AssignedRole: null, ObservedSector: obsSector));
				}
			}

			var comp = ResolveCtTeamComposition(tacticId, value, members, humanClaims, mapProfile?.CurrentProfile?.MapName ?? "de_mirage");
			list2 = comp.BotAssignments.ToList();
			humanAlloc = comp.HumanAllocation;
			validWithHuman = comp.IsValid;
		}
		else
		{
			List<int> list = new List<int> { 2, 3, 6, 7, 9 };
			list2 = new List<CtFormationAssignment>
			{
				new CtFormationAssignment { Slot = list[0], FormationRole = CtFormationRole.A1_Anchor, AssignedSite = "A", InitialSpot = "ct_a_ticket_passive", ExecuteSpot = "ct_a_firebox_oneanddone", RotationPolicy = "HoldUntilTrigger", HoldMinimumDuration = 20f, RotationTrigger = "None" },
				new CtFormationAssignment { Slot = list[1], FormationRole = CtFormationRole.A2_Support, AssignedSite = "A", InitialSpot = "ct_a_palace_close_poke", ExecuteSpot = "ct_a_stairs_cross", RotationPolicy = "HoldUntilTrigger", HoldMinimumDuration = 20f, RotationTrigger = "None" },
				new CtFormationAssignment { Slot = list[2], FormationRole = CtFormationRole.Mid_Controller, AssignedSite = "Mid", InitialSpot = "ct_mid_window_crouch", ExecuteSpot = "ct_mid_window_deep_awp", RotationPolicy = "HoldUntilTrigger", HoldMinimumDuration = 15f, RotationTrigger = "None" },
				new CtFormationAssignment { Slot = list[3], FormationRole = CtFormationRole.B1_Anchor, AssignedSite = "B", InitialSpot = "ct_b_van_peek", ExecuteSpot = "ct_b_site_default_crouch", RotationPolicy = "HoldUntilTrigger", HoldMinimumDuration = 20f, RotationTrigger = "None" },
				new CtFormationAssignment { Slot = list[4], FormationRole = CtFormationRole.B2_Support, AssignedSite = "B", InitialSpot = "ct_b_short_corner", ExecuteSpot = "ct_b_bench_deep", RotationPolicy = "HoldUntilTrigger", HoldMinimumDuration = 20f, RotationTrigger = "None" }
			};
		}
		int num = list2.Count((CtFormationAssignment a) => a.AssignedSite == "A");
		int num2 = list2.Count((CtFormationAssignment a) => a.AssignedSite == "Mid");
		int num3 = list2.Count((CtFormationAssignment a) => a.AssignedSite == "B");
		int num4 = (from a in list2
			where a.AssignedSite == "A"
			select a.InitialSpot).Distinct().Count();
		int num5 = (from a in list2
			where a.AssignedSite == "B"
			select a.InitialSpot).Distinct().Count();
		bool flag = hasRealBots
			? validWithHuman
			: (num == 2 && num2 == 1 && num3 == 2 && num4 == 2 && num5 == 2);
		if (!hasRealBots)
		{
			foreach (CtFormationAssignment item in list2.Where((CtFormationAssignment a) => a.AssignedSite == "B"))
			{
				if (item.ExecuteSpot.Contains("mid", StringComparison.OrdinalIgnoreCase) || item.ExecuteSpot.Contains("ct_a_", StringComparison.OrdinalIgnoreCase))
				{
					flag = false;
				}
			}
		}
		if (flag)
		{
			TrackerMetricsAggregator.RecordCtFormation(isValid: true);
			// P3A: Avalia e aplica a melhor dupla complementar de spots CT A e CT B sem alegar oclusão não comprovada
			if (mapProfile != null)
			{
				var usedByOtherBots = new HashSet<string>(list2.Select(x => x.InitialSpot), StringComparer.OrdinalIgnoreCase);
				var awpSlots = new HashSet<int>();
				if (ctBots != null)
				{
					foreach (var b in ctBots)
					{
						if ((CEntityInstance)(object)b != (CEntityInstance)null && ((CEntityInstance)b).IsValid && HasAwpWeapon(b))
							awpSlots.Add(b.Slot);
					}
				}

				foreach (string siteCode in new[] { "A", "B" })
				{
					var pair = list2.Where(x => x.AssignedSite == siteCode).Take(2).ToList();
					if (pair.Count == 2)
					{
						var sa = mapProfile.GetSpotById(pair[0].InitialSpot);
						var sb = mapProfile.GetSpotById(pair[1].InitialSpot);
						var pool = new List<TacticalSpot>();
						if (sa != null) pool.Add(sa);
						if (sb != null) pool.Add(sb);
						string sectorFilter = siteCode == "A" ? "Bombsite A" : "Bombsite B";
						foreach (var cand in mapProfile.GetSpotsForSector(sectorFilter, "CT"))
						{
							if (cand == null || string.IsNullOrWhiteSpace(cand.Id)) continue;
							if (pool.Any(p => string.Equals(p.Id, cand.Id, StringComparison.OrdinalIgnoreCase))) continue;
							if (usedByOtherBots.Contains(cand.Id) && !string.Equals(cand.Id, pair[0].InitialSpot, StringComparison.OrdinalIgnoreCase) && !string.Equals(cand.Id, pair[1].InitialSpot, StringComparison.OrdinalIgnoreCase))
								continue;
							pool.Add(cand);
						}

						if (pool.Count >= 2)
						{
							var priorities = siteCode == "A" ? new[] { "Ramp", "Palace" } : new[] { "Apps", "Short" };
							var alreadyCovered = (humanAlloc != null && string.Equals(humanAlloc.AssignedSite, siteCode, StringComparison.OrdinalIgnoreCase))
								? new[] { priorities[0] }
								: Array.Empty<string>();
							var ctx = new ComplementaryCoverageContext(
								SiteCode: siteCode,
								PrioritySectors: priorities,
								AlreadyCoveredSectors: alreadyCovered,
								BotAHasAwp: awpSlots.Contains(pair[0].Slot),
								BotBHasAwp: awpSlots.Contains(pair[1].Slot));

							var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(pool, ctx, hasReliableVisibilityProof: false);
							if (sel != null)
							{
								if (sel.SelectionChangedFromDefault)
								{
									usedByOtherBots.Remove(pair[0].InitialSpot);
									usedByOtherBots.Remove(pair[1].InitialSpot);
									pair[0].InitialSpot = sel.SpotA.Id;
									pair[1].InitialSpot = sel.SpotB.Id;
									usedByOtherBots.Add(sel.SpotA.Id);
									usedByOtherBots.Add(sel.SpotB.Id);
								}
								var sc = sel.Score;
								logger?.LogEvent("CT_COMPLEMENTARY_COVERAGE", $"site={siteCode} spots={sc.SpotAId},{sc.SpotBId} distinct={sc.DistinctSectorsCovered} trade={sc.TradePossibilityScore:F2} sharedExp={sc.SharedExposurePenalty:F2} block={sc.MutualBlockPenalty:F2} score={sc.TotalScore:F2} changed={sel.SelectionChangedFromDefault} vis={sc.VisibilityProofStatus}");
							}
						}
					}
				}
			}
			foreach (CtFormationAssignment item2 in list2)
			{
				plan.CtFormationAssignments[item2.Slot] = item2;
				logger?.LogEvent("CT_FORMATION_MATERIALIZED", $"tacticId=\"{value}\" slot={item2.Slot} formationRole={item2.FormationRole} assignedSite={item2.AssignedSite} spotId={item2.InitialSpot} executeSpotId={item2.ExecuteSpot} rotationPolicy={item2.RotationPolicy} humanSlot={(humanAlloc != null ? humanAlloc.HumanSlot.ToString() : "none")} humanSite={humanAlloc?.AssignedSite ?? "none"}");
			}
			return true;
		}
		TrackerMetricsAggregator.RecordCtFormation(isValid: false);
		logger?.LogEvent("CT_FORMATION_INVALID", $"tacticId=\"{value}\" aDefenders={num} midControllers={num2} bDefenders={num3} distinctBSpots={num5} applyingFallback=2-1-2");
		foreach (CtFormationAssignment item3 in list2)
		{
			plan.CtFormationAssignments[item3.Slot] = item3;
		}
		return false;
	}

	public static bool MaterializeCt212Orders(
		TacticalPlan plan,
		IReadOnlyList<CCSPlayerController>? ctBots,
		MapProfileManager? mapProfile,
		MatchTelemetryLogger? logger = null,
		IReadOnlyList<CCSPlayerController>? ctHumans = null,
		IReadOnlyList<HumanSeatClaim>? humanClaims = null)
	{
		if (plan == null) return false;

		string tacticId = !string.IsNullOrEmpty(plan.SelectedTactic)
			? plan.SelectedTactic
			: (!string.IsNullOrEmpty(plan.PlayId) ? plan.PlayId : plan.TacticName);

		bool isStrict212Family =
			tacticId.Equals("CT_STANDARD_2_1_2_BALANCED", StringComparison.OrdinalIgnoreCase) ||
			tacticId.Equals("CT_2_1_2_HEAVY_ANCHOR_B", StringComparison.OrdinalIgnoreCase) ||
			tacticId.Equals("CT_2_1_2_HEAVY_PALACE_RAMP_A", StringComparison.OrdinalIgnoreCase) ||
			tacticId.Equals("CT_RETAKE_PASSIVE_SETUP", StringComparison.OrdinalIgnoreCase);

		int realBotCount = ctBots?.Count(b => b != null && b.IsValid && b.IsBot) ?? 5;
		bool hasAliveHuman = (ctHumans?.Any(h => h != null && h.IsValid && !h.IsBot && h.PawnIsAlive && h.Team == CsTeam.CounterTerrorist) ?? false)
		                     || (humanClaims?.Count > 0);

		if (plan.CtFormationAssignments.Count < Math.Min(5, realBotCount) || hasAliveHuman)
		{
			bool ok = MaterializeCtStandard212Formation(plan, ctBots, mapProfile, logger, plan.DecisionId, ctHumans, humanClaims);
			foreach (var kvp in plan.CtFormationAssignments)
			{
				var a = kvp.Value;
				string targetArea = a.AssignedSite switch { "A" => "Bombsite A", "B" => "Bombsite B", _ => "Middle" };
				plan.BotOrders[$"slot_{a.Slot}"] = new BotTacticalOrder
				{
					TargetArea = targetArea,
					RoleAction = $"Hold {a.AssignedSite} ({a.FormationRole}) at {a.InitialSpot}",
					StagingSpotId = a.InitialSpot,
					ExecuteSpotId = a.ExecuteSpot,
					FallbackSpotId = a.AssignedSite == "B" ? "ct_b_market_door" : "ct_jungle_safe",
					Stance = a.FormationRole == CtFormationRole.Mid_Controller ? EngagementStance.JIGGLE_INFO : EngagementStance.PASSIVE_HOLD,
					HoldSiteLocked = true,
					RequiredUtilities = new List<string> { "smoke", "flashbang", "incgrenade" }
				};
			}
			return ok;
		}

		// Reatribui apenas para os bots reais sem sintetizar slots 10 + i (Item 11)
		if (ctBots != null && ctBots.Count > 0)
		{
			var realSlots = ctBots.Where(b => b != null && b.IsValid && b.IsBot).Select(b => b.Slot).Distinct().OrderBy(s => s).ToList();
			var existingAssignments = plan.CtFormationAssignments.Values.ToList();
			plan.CtFormationAssignments.Clear();

			int assignCount = Math.Min(realSlots.Count, existingAssignments.Count);
			for (int i = 0; i < assignCount; i++)
			{
				int targetSlot = realSlots[i];
				existingAssignments[i].Slot = targetSlot;
				plan.CtFormationAssignments[targetSlot] = existingAssignments[i];

				string targetArea = existingAssignments[i].AssignedSite switch
				{
					"A" => "Bombsite A",
					"B" => "Bombsite B",
					_ => "Middle"
				};

				plan.BotOrders[$"slot_{targetSlot}"] = new BotTacticalOrder
				{
					TargetArea = targetArea,
					RoleAction = $"Hold {existingAssignments[i].AssignedSite} ({existingAssignments[i].FormationRole}) at {existingAssignments[i].InitialSpot}",
					StagingSpotId = existingAssignments[i].InitialSpot,
					ExecuteSpotId = existingAssignments[i].ExecuteSpot,
					FallbackSpotId = existingAssignments[i].AssignedSite == "B" ? "ct_b_market_door" : "ct_jungle_safe",
					Stance = existingAssignments[i].FormationRole == CtFormationRole.Mid_Controller
						? EngagementStance.JIGGLE_INFO
						: EngagementStance.PASSIVE_HOLD,
					HoldSiteLocked = true,
					RequiredUtilities = new List<string> { "smoke", "flashbang", "incgrenade" }
				};
			}
		}

		var assignments = plan.CtFormationAssignments.Values.ToList();
		int aCount = assignments.Count(a => a.AssignedSite == "A");
		int midCount = assignments.Count(a => a.AssignedSite == "Mid");
		int bCount = assignments.Count(a => a.AssignedSite == "B");
		int distinctSpots = assignments.Select(a => a.InitialSpot).Distinct(StringComparer.OrdinalIgnoreCase).Count();

		bool isValid;
		if (isStrict212Family && realBotCount >= 5)
		{
			int distinctASpots = assignments.Where(a => a.AssignedSite == "A").Select(a => a.InitialSpot).Distinct(StringComparer.OrdinalIgnoreCase).Count();
			int distinctBSpots = assignments.Where(a => a.AssignedSite == "B").Select(a => a.InitialSpot).Distinct(StringComparer.OrdinalIgnoreCase).Count();
			isValid = aCount == 2 && midCount == 1 && bCount == 2 && distinctASpots == 2 && distinctBSpots == 2;
		}
		else if (realBotCount < 5)
		{
			// Quando há um humano no time (4 bots), 4 atribuições reais distintas são válidas (a 5ª vaga é do humano)
			isValid = assignments.Count == realBotCount && distinctSpots == assignments.Count;
		}
		else
		{
			// Formações especiais (CT_MID_AGGRESSIVE_DOMINANCE 1-3-1, CT_ECO_STACK_GAMBLE_A/B 3-1-1):
			// exige 5 atribuições com 5 spots distintos sem impor 2-1-2
			isValid = assignments.Count == 5 && distinctSpots == 5 && aCount >= 1 && bCount >= 1;
		}

		if (isValid)
		{
			TrackerMetricsAggregator.RecordCtFormation(isValid: true);
			foreach (var item in assignments)
			{
				logger?.LogEvent("CT_FORMATION_MATERIALIZED", $"tacticId=\"{tacticId}\" slot={item.Slot} formationRole={item.FormationRole} assignedSite={item.AssignedSite} spotId={item.InitialSpot} executeSpotId={item.ExecuteSpot} rotationPolicy={item.RotationPolicy}");
			}
			return true;
		}

		// Se falhar validação estrita na família 2-1-2, aplica fallback 2-1-2 padrão
		return MaterializeCtStandard212Formation(plan, ctBots, mapProfile, logger, plan.DecisionId, ctHumans, humanClaims);
	}

	public static void MaterializeTrOrders(TacticalPlan plan, IReadOnlyList<CCSPlayerController>? trBots, int carrierSlot, MapProfileManager? mapProfile, long currentTick)
	{
		if (plan == null) return;

		string[] canonicalKeys = { "AWPer", "EntryFragger", "Rotator", "Anchor_1", "Anchor_2" };
		var distinctOrders = new List<(string Key, BotTacticalOrder Order)>();

		foreach (var key in canonicalKeys)
		{
			if (plan.BotOrders.TryGetValue(key, out var ord))
			{
				distinctOrders.Add((key, ord));
			}
		}

		// Garante chaves legadas de RoleManager ("bot_awper", "bot_entry", "bot_rotator", "bot_anchor")
		if (plan.BotOrders.TryGetValue("AWPer", out var awpOrd))
			plan.BotOrders[RoleManager.GetOrderKey(BotRole.AWPer)] = awpOrd;
		if (plan.BotOrders.TryGetValue("EntryFragger", out var entryOrd))
			plan.BotOrders[RoleManager.GetOrderKey(BotRole.EntryFragger)] = entryOrd;
		if (plan.BotOrders.TryGetValue("Rotator", out var rotOrd))
		{
			rotOrd.HasBomb = true;
			rotOrd.IsNoiseGroup = false; // Regra inviolável: portador da C4 nunca entra em grupo de ruído!
			plan.BotOrders[RoleManager.GetOrderKey(BotRole.Rotator)] = rotOrd;
		}
		if (plan.BotOrders.TryGetValue("Anchor_1", out var anc1Ord))
			plan.BotOrders[RoleManager.GetOrderKey(BotRole.Anchor)] = anc1Ord;

		// Atribui as 5 ordens distintas individualmente aos 5 bots TR vivos por slot ("slot_{bot.Slot}"),
		// mesmo que 2 bots tenham BotRole.Rotator!
		var slots = trBots != null && trBots.Count > 0
			? trBots.Where(b => b != null && b.IsValid).Select(b => b.Slot).OrderBy(s => s).ToList()
			: new List<int> { 0, 1, 2, 3, 4 };

		while (slots.Count < 5)
		{
			int nextSlot = slots.Count == 0 ? 0 : slots.Max() + 1;
			slots.Add(nextSlot);
		}

		int effectiveCarrierSlot = carrierSlot >= 0 && slots.Contains(carrierSlot) ? carrierSlot : slots[0];
		var nonCarrierSlots = slots.Where(s => s != effectiveCarrierSlot).ToList();

		if (plan.FakeContext != null)
		{
			plan.FakeContext.BombCarrierSlot = effectiveCarrierSlot;
			plan.FakeContext.RealGroupSlots.Clear();
			plan.FakeContext.FakeGroupSlots.Clear();
		}

		// 1) Portador da C4 recebe SEMPRE a ordem "Rotator" (com HasBomb=true e IsNoiseGroup=false)
		var carrierOrder = distinctOrders.FirstOrDefault(o => o.Key == "Rotator").Order
			?? distinctOrders.FirstOrDefault(o => !o.Order.IsNoiseGroup).Order;

		if (carrierOrder != null)
		{
			var clonedCarrierOrder = CloneOrder(carrierOrder);
			clonedCarrierOrder.HasBomb = true;
			clonedCarrierOrder.IsNoiseGroup = false;
			plan.BotOrders[$"slot_{effectiveCarrierSlot}"] = clonedCarrierOrder;
			plan.FakeContext?.RealGroupSlots.Add(effectiveCarrierSlot);
		}

		// 2) Os outros 4 bots TR recebem individualmente as 4 ordens restantes ("AWPer", "EntryFragger", "Anchor_1", "Anchor_2")
		var remainingOrders = distinctOrders.Where(o => o.Key != "Rotator").Select(o => o.Order).ToList();
		for (int i = 0; i < nonCarrierSlots.Count && i < remainingOrders.Count; i++)
		{
			int botSlot = nonCarrierSlots[i];
			var clonedOrder = CloneOrder(remainingOrders[i]);
			clonedOrder.HasBomb = false;
			plan.BotOrders[$"slot_{botSlot}"] = clonedOrder;

			if (plan.FakeContext != null)
			{
				if (clonedOrder.IsNoiseGroup)
					plan.FakeContext.FakeGroupSlots.Add(botSlot);
				else
					plan.FakeContext.RealGroupSlots.Add(botSlot);
			}
		}
	}

	private static BotTacticalOrder CloneOrder(BotTacticalOrder src)
	{
		return new BotTacticalOrder
		{
			TargetArea = src.TargetArea,
			RoleAction = src.RoleAction,
			StagingSpotId = src.StagingSpotId,
			ExecuteSpotId = src.ExecuteSpotId,
			FallbackSpotId = src.FallbackSpotId,
			Stance = src.Stance,
			AggressionLevel = src.AggressionLevel,
			MidRoundAction = src.MidRoundAction,
			HoldSiteLocked = src.HoldSiteLocked,
			IsNoiseGroup = src.IsNoiseGroup,
			HasBomb = src.HasBomb,
			IsWatchingFlank = src.IsWatchingFlank,
			RequiredUtilities = new List<string>(src.RequiredUtilities)
		};
	}

	public static bool ValidateAndRepairOrders(TacticalPlan plan, CsTeam team, MapProfileManager? mapProfile, MatchTelemetryLogger? logger, string decisionId)
	{
		//IL_0014: Unknown result type (might be due to invalid IL or missing references)
		//IL_001c: Unknown result type (might be due to invalid IL or missing references)
		//IL_00b9: Unknown result type (might be due to invalid IL or missing references)
		//IL_00bb: Invalid comparison between Unknown and I4
		//IL_01c5: Unknown result type (might be due to invalid IL or missing references)
		//IL_01c7: Invalid comparison between Unknown and I4
		//IL_01fe: Unknown result type (might be due to invalid IL or missing references)
		//IL_0345: Unknown result type (might be due to invalid IL or missing references)
		//IL_0347: Invalid comparison between Unknown and I4
		if (plan == null)
		{
			return false;
		}
		plan.Team = team;
		plan.TeamSide = team;
		plan.DecisionId = decisionId;
		string text = ((!string.IsNullOrEmpty(plan.CurrentTactic)) ? plan.CurrentTactic : (plan.TacticName ?? string.Empty));
		bool flag = text.Contains("Fake A", StringComparison.OrdinalIgnoreCase);
		bool flag2 = text.Contains("Fake B", StringComparison.OrdinalIgnoreCase);
		string text2;
		if (flag)
		{
			text2 = "B";
		}
		else if (flag2)
		{
			text2 = "A";
		}
		else if (text.Contains(" B", StringComparison.OrdinalIgnoreCase))
		{
			text2 = "B";
		}
		else
		{
			text2 = (text.Contains(" A", StringComparison.OrdinalIgnoreCase) ? "A" : "Mid");
		}
		if ((int)team == 2)
		{
			if (flag)
			{
				plan.SetFakeExecution("A", "B", 12f, plan.CompletedAtTick, "MaterializedFakeAtoB", decisionId);
			}
			else if (flag2)
			{
				plan.SetFakeExecution("B", "A", 12f, plan.CompletedAtTick, "MaterializedFakeBtoA", decisionId);
			}
			else if (text2 == "B")
			{
				plan.RealTargetSite = "B";
				plan.CurrentTargetSite = "B";
				plan.FakeTargetSite = string.Empty;
				plan.BombObjectiveState.CommitMaterializedSite(decisionId, text, BombsiteTarget.None, BombsiteTarget.B, plan.CompletedAtTick, "MaterializedDirectB");
			}
			else
			{
				plan.RealTargetSite = "A";
				plan.CurrentTargetSite = "A";
				plan.FakeTargetSite = string.Empty;
				plan.BombObjectiveState.CommitMaterializedSite(decisionId, text, BombsiteTarget.None, BombsiteTarget.A, plan.CompletedAtTick, "MaterializedDirectA");
			}
		}
		if ((int)team == 3 && (text.Contains("2-1-2", StringComparison.OrdinalIgnoreCase) || text.Contains("Padrão", StringComparison.OrdinalIgnoreCase)))
		{
			MaterializeCtStandard212Formation(plan, null, mapProfile, logger, decisionId);
		}
		Dictionary<string, BotTacticalOrder> dictionary = MaterializeTacticalOrders(text, team, null, mapProfile);
		bool result = false;
		BotRole[] array = new BotRole[4]
		{
			BotRole.AWPer,
			BotRole.EntryFragger,
			BotRole.Rotator,
			BotRole.Anchor
		};
		BotRole[] array2 = array;
		foreach (BotRole botRole in array2)
		{
			string orderKey = RoleManager.GetOrderKey(botRole);
			if (!plan.BotOrders.TryGetValue(orderKey, out BotTacticalOrder value))
			{
				if (dictionary.TryGetValue(orderKey, out var value2))
				{
					plan.BotOrders[orderKey] = value2;
					result = true;
					logger?.LogEvent("LLM_ORDER_REPAIRED", $"decisionId={decisionId} tacticId=\"{text}\" role={botRole} originalLlmOrder=MISSING materializedOrder=\"{value2.TargetArea}:{value2.StagingSpotId}\" repairReason=OrderMissingInPlan");
				}
				continue;
			}
			bool flag3 = false;
			string value3 = string.Empty;
			bool flag4 = botRole == BotRole.Anchor;
			bool flag5 = (int)team == 2 && botRole == BotRole.Rotator;
			if (text2 == "B")
			{
				if (((botRole == BotRole.EntryFragger) | flag5) && (value.TargetArea.Contains("Mid", StringComparison.OrdinalIgnoreCase) || value.StagingSpotId.Contains("mid", StringComparison.OrdinalIgnoreCase) || value.StagingSpotId.Contains("ramp", StringComparison.OrdinalIgnoreCase)))
				{
					flag3 = true;
					value3 = $"Role {botRole} assigned to Mid/Ramp during Bombsite B tactic";
				}
			}
			else if (text2 == "A" && ((botRole == BotRole.EntryFragger) | flag5) && (value.TargetArea.Contains("Mid", StringComparison.OrdinalIgnoreCase) || value.StagingSpotId.Contains("apartments", StringComparison.OrdinalIgnoreCase) || value.StagingSpotId.Contains("van", StringComparison.OrdinalIgnoreCase)))
			{
				flag3 = true;
				value3 = $"Role {botRole} assigned to Mid/B-Apartments during Bombsite A tactic";
			}
			if (mapProfile != null)
			{
				if (!string.IsNullOrEmpty(value.StagingSpotId) && mapProfile.GetSpotById(value.StagingSpotId) == null)
				{
					flag3 = true;
					value3 = "Staging spot '" + value.StagingSpotId + "' does not exist in map profile";
				}
				if (!string.IsNullOrEmpty(value.ExecuteSpotId) && mapProfile.GetSpotById(value.ExecuteSpotId) == null)
				{
					flag3 = true;
					value3 = "Execute spot '" + value.ExecuteSpotId + "' does not exist in map profile";
				}
			}
			if (flag3 && dictionary.TryGetValue(orderKey, out var value4))
			{
				string value5 = $"{value.TargetArea}:{value.StagingSpotId}->{value.ExecuteSpotId}";
				value.TargetArea = value4.TargetArea;
				value.StagingSpotId = value4.StagingSpotId;
				value.ExecuteSpotId = value4.ExecuteSpotId;
				value.RoleAction = value4.RoleAction;
				value.Stance = value4.Stance;
				value.FallbackSpotId = value4.FallbackSpotId;
				result = true;
				string value6 = $"{value4.TargetArea}:{value4.StagingSpotId}->{value4.ExecuteSpotId}";
				logger?.LogEvent("LLM_ORDER_REPAIRED", $"decisionId={decisionId} tacticId=\"{text}\" role={botRole} originalLlmOrder=\"{value5}\" materializedOrder=\"{value6}\" repairReason=\"{value3}\"");
			}
		}
		return result;
	}

	public static MaterializedRetakePlan MaterializeCtRetakeOrders(string site, Vector bombPos, IReadOnlyList<CCSPlayerController> aliveCtBots, MapProfileManager? mapProfile = null)
	{
		List<(int, Vector, bool, bool)> list = new List<(int, Vector, bool, bool)>();
		if (aliveCtBots != null)
		{
			foreach (CCSPlayerController aliveCtBot in aliveCtBots)
			{
				if ((CEntityInstance)(object)aliveCtBot == (CEntityInstance)null || !((CEntityInstance)aliveCtBot).IsValid)
				{
					continue;
				}
				Vector item = null;
				bool item2 = false;
				bool item3 = false;
				try
				{
					CCSPlayerPawn value = aliveCtBot.PlayerPawn.Value;
					if ((CEntityInstance)(object)value != (CEntityInstance)null)
					{
						item = ((CBaseEntity)value).AbsOrigin;
						item2 = CtRetakeAndDefuseBrain.HasDefuser(aliveCtBot);
						CPlayer_WeaponServices weaponServices = ((CBasePlayerPawn)value).WeaponServices;
						NetworkedVector<CHandle<CBasePlayerWeapon>> val = ((weaponServices != null) ? weaponServices.MyWeapons : null);
						if (val != null && ((IEnumerable<CHandle<CBasePlayerWeapon>>)val).Any((CHandle<CBasePlayerWeapon> w) =>
						{
							CBasePlayerWeapon value2 = w.Value;
							return value2 != null && ((CEntityInstance)value2).DesignerName?.Contains("awp", StringComparison.OrdinalIgnoreCase) == true;
						}))
						{
							item3 = true;
						}
					}
				}
				catch
				{
				}
				list.Add((aliveCtBot.Slot, item, item2, item3));
			}
		}
		return MaterializeCtRetakeOrdersDeterministic(site, bombPos, list, mapProfile);
	}

	public static MaterializedRetakePlan MaterializeCtRetakeOrdersDeterministic(string site, Vector bombPos, IReadOnlyList<(int Slot, Vector? Position, bool HasDefuser, bool HasAwp)> aliveBotsInfo, MapProfileManager? mapProfile = null)
	{
		//IL_0206: Unknown result type (might be due to invalid IL or missing references)
		//IL_01e1: Unknown result type (might be due to invalid IL or missing references)
		//IL_0210: Expected Obj, but got Unknown
		string text = site?.Trim().ToUpperInvariant() ?? "A";
		if (text != "A" && text != "B")
		{
			text = "A";
		}
		Dictionary<int, BotTacticalOrder> dictionary = new Dictionary<int, BotTacticalOrder>();
		Dictionary<int, string> dictionary2 = new Dictionary<int, string>();
		List<string> list = new List<string>();
		if (aliveBotsInfo == null || aliveBotsInfo.Count == 0)
		{
			return new MaterializedRetakePlan
			{
				PlantedSite = ((!(text == "B")) ? BombsiteTarget.A : BombsiteTarget.B),
				BombPosition = bombPos,
				OrdersBySlot = dictionary,
				RoleBySlot = dictionary2,
				MaterializedSpotIds = list
			};
		}
		(int Slot, Vector Position, bool HasDefuser, bool HasAwp) defuserCandidate = aliveBotsInfo.OrderByDescending(((int Slot, Vector Position, bool HasDefuser, bool HasAwp) b) => b.HasDefuser ? 2 : 0).ThenBy(((int Slot, Vector Position, bool HasDefuser, bool HasAwp) b) =>
		{
			if (b.Position == null)
			{
				return float.MaxValue;
			}
			float num2 = b.Position.X - bombPos.X;
			float num3 = b.Position.Y - bombPos.Y;
			return num2 * num2 + num3 * num3;
		}).First();
		dictionary2[defuserCandidate.Slot] = "Defuser";
		List<(int, Vector, bool, bool)> list2 = aliveBotsInfo.Where(((int Slot, Vector Position, bool HasDefuser, bool HasAwp) b) => b.Slot != defuserCandidate.Slot).ToList();
		(int, Vector, bool, bool) tuple = list2.FirstOrDefault(((int Slot, Vector Position, bool HasDefuser, bool HasAwp) b) => b.HasAwp);
		var (num, val, flag, flag2) = tuple;
		if (num != 0 || val != null || flag || flag2)
		{
			dictionary2[tuple.Item1] = "AWPer";
			list2.Remove(tuple);
		}
		Vector entryChokepoint = ((text == "A") ? new Vector((float?)(-820f), (float?)(-840f), (float?)(-160f)) : new Vector((float?)(-1300f), (float?)(-100f), (float?)(-160f)));
		List<(int, Vector, bool, bool)> list3 = list2.OrderBy(((int Slot, Vector Position, bool HasDefuser, bool HasAwp) b) =>
		{
			if (b.Position == null)
			{
				return float.MaxValue;
			}
			float num2 = b.Position.X - entryChokepoint.X;
			float num3 = b.Position.Y - entryChokepoint.Y;
			return num2 * num2 + num3 * num3;
		}).ToList();
		if (list3.Count > 0)
		{
			dictionary2[list3[0].Item1] = "EntryFragger";
		}
		if (list3.Count > 1)
		{
			dictionary2[list3[1].Item1] = "Rotator";
		}
		if (list3.Count > 2)
		{
			dictionary2[list3[2].Item1] = "Anchor";
		}
		if (list3.Count > 3)
		{
			dictionary2[list3[3].Item1] = "Support";
		}
		foreach (var item in aliveBotsInfo)
		{
			string text2 = (dictionary2.TryGetValue(item.Slot, out var value) ? value : "Rotator");
			EngagementStance engagementStance = EngagementStance.AGGRESSIVE_POKE;
			string text3 = "ct_spawn_default";
			string text4;
			string text5;
			string roleAction;
			if (text == "A")
			{
				switch (text2)
				{
				case "Defuser":
					text4 = "ct_retake_a_ticket";
					text5 = "ct_retake_a_defuse_cover";
					roleAction = "Retake Defuser: advance to C4 and secure defuse under cover";
					engagementStance = EngagementStance.AGGRESSIVE_POKE;
					text3 = "ct_retake_a_ticket";
					break;
				case "EntryFragger":
					text4 = "ct_retake_a_connector";
					text5 = "ct_retake_a_defuse_cover";
					roleAction = "Retake PrimaryEntry: breach via Connector and clear site";
					engagementStance = EngagementStance.AGGRESSIVE_POKE;
					text3 = "ct_retake_a_connector";
					break;
				case "AWPer":
					text4 = "ct_retake_a_jungle";
					text5 = "ct_retake_a_stairs";
					roleAction = "Retake AWPer: long angle cover from Jungle/Stairs";
					engagementStance = EngagementStance.PASSIVE_HOLD;
					text3 = "ct_retake_a_jungle";
					break;
				case "Rotator":
					text4 = "ct_retake_a_stairs";
					text5 = "ct_retake_a_defuse_cover";
					roleAction = "Retake SecondaryEntry: support Stairs/Connector trade";
					engagementStance = EngagementStance.AGGRESSIVE_POKE;
					text3 = "ct_retake_a_stairs";
					break;
				default:
					text4 = "ct_retake_a_ticket";
					text5 = "ct_retake_a_stairs";
					roleAction = "Retake Cover/FlankBlock: watch Palace/Ramp flank";
					engagementStance = EngagementStance.PASSIVE_HOLD;
					text3 = "ct_retake_a_ticket";
					break;
				}
			}
			else
			{
				switch (text2)
				{
				case "Defuser":
					text4 = "ct_retake_b_entry";
					text5 = "ct_retake_b_defuse_cover";
					roleAction = "Retake Defuser: push B site and initiate defuse";
					engagementStance = EngagementStance.AGGRESSIVE_POKE;
					text3 = "ct_retake_b_entry";
					break;
				case "EntryFragger":
					text4 = "ct_retake_b_short";
					text5 = "ct_retake_b_entry";
					roleAction = "Retake PrimaryEntry: contest Short/Catwalk into site";
					engagementStance = EngagementStance.AGGRESSIVE_POKE;
					text3 = "ct_retake_b_short";
					break;
				case "AWPer":
					text4 = "ct_retake_b_awp_cover";
					text5 = "ct_retake_b_market";
					roleAction = "Retake AWPer: sniper line from Market window/door";
					engagementStance = EngagementStance.PASSIVE_HOLD;
					text3 = "ct_retake_b_awp_cover";
					break;
				case "Rotator":
					text4 = "ct_retake_b_market";
					text5 = "ct_retake_b_entry";
					roleAction = "Retake SecondaryEntry: flood from Market into site";
					engagementStance = EngagementStance.AGGRESSIVE_POKE;
					text3 = "ct_retake_b_market";
					break;
				default:
					text4 = "ct_retake_b_market";
					text5 = "ct_retake_b_short";
					roleAction = "Retake Cover/FlankBlock: hold Apartments push";
					engagementStance = EngagementStance.PASSIVE_HOLD;
					text3 = "ct_retake_b_market";
					break;
				}
			}
			if (text4.StartsWith("tr_", StringComparison.OrdinalIgnoreCase) || text5.StartsWith("tr_", StringComparison.OrdinalIgnoreCase))
			{
				throw new InvalidOperationException("CROSS_TEAM_WAYPOINT_IN_RETAKE: staging=" + text4 + ", execute=" + text5);
			}
			dictionary[item.Slot] = new BotTacticalOrder
			{
				TargetArea = "Bombsite " + text,
				RoleAction = roleAction,
				StagingSpotId = text4,
				ExecuteSpotId = text5,
				Stance = engagementStance,
				FallbackSpotId = text3
			};
			if (!list.Contains(text4))
			{
				list.Add(text4);
			}
			if (!list.Contains(text5))
			{
				list.Add(text5);
			}
		}
		return new MaterializedRetakePlan
		{
			PlantedSite = ((!(text == "B")) ? BombsiteTarget.A : BombsiteTarget.B),
			BombPosition = bombPos,
			OrdersBySlot = dictionary,
			RoleBySlot = dictionary2,
			MaterializedSpotIds = list
		};
	}
}
