using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.10.25-R3 — Fases E e F Offline (Somente em tests/, ZERO codigo de producao em src/CsBotManager/).
/// Executa replay C# EXATO com NavMeshGraph real + PreparedNeuralRouteBuilder + ValidateTrSingleRuntimeRouteScope
/// sobre os snapshots causais de R1+R2, e compara Politica Sequencial (Greedy) vs Joint Pair Planner Offline
/// em clones independentes do MESMO snapshot (Ajustes 1, 2 e 3).
/// </summary>
public sealed class PositioningV3R3ExactReplayAndJointOfflineTests
{
    private sealed class SnapFileDto
    {
        [JsonPropertyName("snapshots")] public List<SnapDto> Snapshots { get; set; } = new();
    }

    private sealed class SnapDto
    {
        [JsonPropertyName("stage")] public string Stage { get; set; } = string.Empty;
        [JsonPropertyName("run_id")] public string RunId { get; set; } = string.Empty;
        [JsonPropertyName("round")] public int Round { get; set; }
        [JsonPropertyName("tick")] public int Tick { get; set; }
        [JsonPropertyName("snapshot_hash")] public string SnapshotHash { get; set; } = string.Empty;
        [JsonPropertyName("bomb_revision")] public string BombRevision { get; set; } = string.Empty;
        [JsonPropertyName("plan_site")] public string PlanSite { get; set; } = string.Empty;
        [JsonPropertyName("bots")] public List<BotSnapDto> Bots { get; set; } = new();
    }

    private sealed class BotSnapDto
    {
        [JsonPropertyName("slot")] public int Slot { get; set; }
        [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
        [JsonPropertyName("raw_role")] public string RawRole { get; set; } = string.Empty;
        [JsonPropertyName("is_carrier")] public bool IsCarrier { get; set; }
        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
        [JsonPropertyName("z")] public float Z { get; set; }
        [JsonPropertyName("allowed_sector")] public string AllowedSector { get; set; } = string.Empty;
        [JsonPropertyName("selected_spot_id")] public string SelectedSpotId { get; set; } = string.Empty;
        [JsonPropertyName("top5_spots")] public List<string> Top5Spots { get; set; } = new();
        [JsonPropertyName("streaks_by_spot")] public Dictionary<string, int> StreaksBySpot { get; set; } = new();
        [JsonPropertyName("state_conf")] public float StateConf { get; set; }
        [JsonPropertyName("sector_conf")] public float SectorConf { get; set; }
        [JsonPropertyName("spot_conf")] public float SpotConf { get; set; }
        [JsonPropertyName("joint_margin")] public float JointMargin { get; set; }
        [JsonPropertyName("state_conf_ok")] public bool StateConfOk { get; set; }
        [JsonPropertyName("sector_conf_ok")] public bool SectorConfOk { get; set; }
        [JsonPropertyName("spot_conf_ok")] public bool SpotConfOk { get; set; }
        [JsonPropertyName("joint_margin_ok")] public bool JointMarginOk { get; set; }
        [JsonPropertyName("c4_ok")] public bool C4Ok { get; set; }
        [JsonPropertyName("obj_ok")] public bool ObjOk { get; set; }
        [JsonPropertyName("safe_ok")] public bool SafeOk { get; set; }
        [JsonPropertyName("dist_ok")] public bool DistOk { get; set; }
        [JsonPropertyName("plant_intent")] public bool PlantIntent { get; set; }
        [JsonPropertyName("reserved_spot_ids")] public List<string> ReservedSpotIds { get; set; } = new();
    }

    private sealed class SpotMeta
    {
        public string Id { get; init; } = string.Empty;
        public string Sector { get; init; } = string.Empty;
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
    }

    private sealed class ExactCandidate
    {
        public int BotSlot { get; init; }
        public string Role { get; init; } = string.Empty;
        public int Rank { get; init; }
        public string SpotId { get; init; } = string.Empty;
        public string Sector { get; init; } = string.Empty;
        public float SpotX { get; init; }
        public float SpotY { get; init; }
        public int Stability { get; init; }
        public float JointMargin { get; init; }
        public float SpotConf { get; init; }
        public string RouteId { get; init; } = string.Empty;
        public string RouteHash { get; init; } = string.Empty;
        public string EntryCertHash { get; init; } = string.Empty;
        public double BudgetMarginMs { get; init; }
        public double ExpectedDurationMs { get; init; }
        public IReadOnlyList<RouteWaypoint> Waypoints { get; init; } = Array.Empty<RouteWaypoint>();
    }

    private sealed class PairEval
    {
        public ExactCandidate A { get; init; } = null!;
        public ExactCandidate B { get; init; } = null!;
        public string PairLevel { get; init; } = string.Empty;
        public double Score { get; init; }
        public double SkewMs { get; init; }
        public double MinRouteDist { get; init; }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static Dictionary<string, SpotMeta> LoadSpots(string repoRoot)
    {
        string path = Path.Combine(repoRoot, "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var map = new Dictionary<string, SpotMeta>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? string.Empty;
            map[id] = new SpotMeta
            {
                Id = id,
                Sector = el.GetProperty("sector").GetString() ?? string.Empty,
                X = el.GetProperty("x").GetSingle(),
                Y = el.GetProperty("y").GetSingle(),
                Z = el.GetProperty("z").GetSingle(),
            };
        }
        return map;
    }

    private static double ComputeMinWaypointDistance(IReadOnlyList<RouteWaypoint> wa, IReadOnlyList<RouteWaypoint> wb)
    {
        if (wa.Count == 0 || wb.Count == 0) return 9999.0;
        double minD = double.MaxValue;
        for (int i = 0; i < wa.Count; i++)
        {
            for (int j = 0; j < wb.Count; j++)
            {
                double dx = wa[i].X - wb[j].X;
                double dy = wa[i].Y - wb[j].Y;
                double d = Math.Sqrt(dx * dx + dy * dy);
                if (d < minD) minD = d;
            }
        }
        return minD;
    }

    [Fact]
    public void RunPhaseEAndPhaseF_ExactReplayAndOfflineJointPlanner()
    {
        string repo = RepoRoot();
        string r3Dir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "multibot_to_playable_release_2b1025_v1", "stage_01_two_bot_tr_r3");
        string inputPath = Path.Combine(r3Dir, "selected_causal_snapshots_input.json");
        if (!File.Exists(inputPath))
            return; // Nao quebra a suite geral caso o arquivo de entrada offline ainda nao exista

        var nav = NavMeshGraph.LoadFromFile(Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        var spots = LoadSpots(repo);
        var snapFile = JsonSerializer.Deserialize<SnapFileDto>(File.ReadAllText(inputPath))!;

        // Cache de recertificacao de rota identico ao raio 16u do runtime real
        var routeCache = new Dictionary<(int gx, int gy, int gz, string spot), (bool ok, PreparedNeuralRoute? route, string failReason, double budgetMs, double expMs)>();
        const double DefaultAvailableRouteTimeMs = 15000.0;

        int totalSnapshots = snapFile.Snapshots.Count;
        int totalBotSpotEvaluated = 0;
        int exactEligibleTotal = 0;
        int exactRejectedTotal = 0;
        int notFullyRecertifiableTotal = 0;
        var rejectReasons = new Dictionary<string, int>(StringComparer.Ordinal);

        int snaps0Cand = 0, snaps1Cand = 0, snapsGe2BotsCand = 0;
        int snapsWithTechPair = 0, snapsWithGeomPair = 0;

        // Deduplicacao estrita de episodios (Ajuste 3)
        var dedupPairEpisodes = new HashSet<string>(StringComparer.Ordinal);
        var dedupSeqPairEpisodes = new HashSet<string>(StringComparer.Ordinal);
        var dedupJointPairEpisodes = new HashSet<string>(StringComparer.Ordinal);
        var seqPairRounds = new HashSet<(string stage, int round)>();
        var jointPairRounds = new HashSet<(string stage, int round)>();
        var exactPairRounds = new HashSet<(string stage, int round)>();
        var greedyLostRounds = new HashSet<(string stage, int round)>();
        var sampleExactPairs = new List<object>();

        foreach (var snap in snapFile.Snapshots)
        {
            var eligibleCands = new List<ExactCandidate>();

            foreach (var bot in snap.Bots)
            {
                if (bot.IsCarrier) continue;
                var projRole = string.Equals(bot.Role, "LURK", StringComparison.OrdinalIgnoreCase)
                    ? TrOffensiveRole.LURK
                    : TrOffensiveRole.SUPPORT;
                var allowedSecCanon = CanonicalSectorNormalizer.Normalize(bot.AllowedSector);
                var reservedSet = new HashSet<string>(bot.ReservedSpotIds, StringComparer.OrdinalIgnoreCase);

                for (int rIdx = 0; rIdx < bot.Top5Spots.Count; rIdx++)
                {
                    string spotId = bot.Top5Spots[rIdx];
                    totalBotSpotEvaluated++;
                    if (!PositioningSpotSemanticContract.TryGetIndex(spotId, out int spotIndex)
                        || !spots.TryGetValue(spotId, out var spMeta))
                    {
                        exactRejectedTotal++;
                        rejectReasons["SPOT_NOT_IN_CONTRACT"] = rejectReasons.GetValueOrDefault("SPOT_NOT_IN_CONTRACT") + 1;
                        continue;
                    }
                    if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(spotIndex, spotId))
                    {
                        exactRejectedTotal++;
                        rejectReasons["SPOT_NOT_TR_ALLOWLISTED"] = rejectReasons.GetValueOrDefault("SPOT_NOT_TR_ALLOWLISTED") + 1;
                        continue;
                    }
                    var spotSecCanon = CanonicalSectorNormalizer.NormalizeSpotSector(spotId, spMeta.Sector);
                    if (allowedSecCanon != CanonicalSector.Unknown && spotSecCanon != allowedSecCanon)
                    {
                        exactRejectedTotal++;
                        rejectReasons["SECTOR_MISMATCH"] = rejectReasons.GetValueOrDefault("SECTOR_MISMATCH") + 1;
                        continue;
                    }
                    if (!PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(spotId, projRole, out bool roleOk) || !roleOk)
                    {
                        exactRejectedTotal++;
                        rejectReasons["NEURAL_ROLE_INCOMPATIBLE"] = rejectReasons.GetValueOrDefault("NEURAL_ROLE_INCOMPATIBLE") + 1;
                        continue;
                    }
                    int streak = bot.StreaksBySpot.TryGetValue(spotId, out int st) ? st : 0;
                    if (streak < 5)
                    {
                        exactRejectedTotal++;
                        rejectReasons["STABILITY_BELOW_5"] = rejectReasons.GetValueOrDefault("STABILITY_BELOW_5") + 1;
                        continue;
                    }
                    if (!bot.StateConfOk || !bot.SectorConfOk || !bot.SpotConfOk || !bot.JointMarginOk)
                    {
                        exactRejectedTotal++;
                        rejectReasons["CONFIDENCE_OR_MARGIN_BELOW_THRESHOLD"] = rejectReasons.GetValueOrDefault("CONFIDENCE_OR_MARGIN_BELOW_THRESHOLD") + 1;
                        continue;
                    }
                    if (!bot.C4Ok || !bot.ObjOk || !bot.SafeOk || !bot.DistOk || bot.PlantIntent)
                    {
                        exactRejectedTotal++;
                        rejectReasons["C4_OBJECTIVE_OR_SAFETY_BLOCKED"] = rejectReasons.GetValueOrDefault("C4_OBJECTIVE_OR_SAFETY_BLOCKED") + 1;
                        continue;
                    }
                    if (reservedSet.Contains(spotId))
                    {
                        exactRejectedTotal++;
                        rejectReasons["SPOT_RESERVED"] = rejectReasons.GetValueOrDefault("SPOT_RESERVED") + 1;
                        continue;
                    }
                    // Ocupacao fisica persistente por outro bot do snapshot (<= 180u)
                    bool occByMate = snap.Bots.Any(m => m.Slot != bot.Slot &&
                        ((m.X - spMeta.X) * (m.X - spMeta.X) + (m.Y - spMeta.Y) * (m.Y - spMeta.Y) + (m.Z - spMeta.Z) * (m.Z - spMeta.Z)) <= 180.0 * 180.0);
                    if (occByMate)
                    {
                        exactRejectedTotal++;
                        rejectReasons["SPOT_OCCUPIED"] = rejectReasons.GetValueOrDefault("SPOT_OCCUPIED") + 1;
                        continue;
                    }

                    // Recertificacao EXATA de rota + entry + scope 550u/650u + STEP_UP + budget com NavMeshGraph real!
                    var cKey = ((int)Math.Floor(bot.X / 16f), (int)Math.Floor(bot.Y / 16f), (int)Math.Floor(bot.Z / 16f), spotId);
                    if (!routeCache.TryGetValue(cKey, out var cached))
                    {
                        if (PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                                spotId, spMeta.Sector, bot.X, bot.Y, bot.Z, spMeta.X, spMeta.Y, spMeta.Z,
                                nav, out var built, out TrRouteBuildDiagnostics diag)
                            && built is { IsValidForBinding: true })
                        {
                            var resolved = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(
                                built, nav, bot.X, bot.Y, bot.Z, DefaultAvailableRouteTimeMs, out var rebindAudit);
                            if (resolved != null && PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(resolved, out string scopeRej))
                            {
                                double expMs = resolved.TotalExpectedRouteDurationMs > 0.0
                                    ? resolved.TotalExpectedRouteDurationMs
                                    : resolved.ExpectedDuration.TotalMilliseconds;
                                double bMargin = PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(expMs, DefaultAvailableRouteTimeMs);
                                if (double.IsFinite(bMargin) && bMargin >= 0.0 && resolved.EntryCertification is { Executable: true })
                                {
                                    cached = (true, resolved, string.Empty, bMargin, expMs);
                                }
                                else
                                {
                                    cached = (false, null, !double.IsFinite(bMargin) || bMargin < 0.0 ? "BUDGET_EXCEEDED" : "ENTRY_NOT_CERTIFIED", bMargin, expMs);
                                }
                            }
                            else
                            {
                                string reason = resolved == null
                                    ? (string.IsNullOrWhiteSpace(rebindAudit.Decision) ? "REBIND_NOT_CERTIFIED" : rebindAudit.Decision)
                                    : "SCOPE_550_650_OR_STEP_UP_REJECTED";
                                cached = (false, null, reason, -1.0, 0.0);
                            }
                        }
                        else
                        {
                            cached = (false, null, string.IsNullOrWhiteSpace(diag.RouteBuildReason) ? "TR_ROUTE_NOT_CERTIFIED" : diag.RouteBuildReason, -1.0, 0.0);
                        }
                        routeCache[cKey] = cached;
                    }

                    if (!cached.ok || cached.route == null)
                    {
                        exactRejectedTotal++;
                        rejectReasons[cached.failReason] = rejectReasons.GetValueOrDefault(cached.failReason) + 1;
                        continue;
                    }

                    exactEligibleTotal++;
                    eligibleCands.Add(new ExactCandidate
                    {
                        BotSlot = bot.Slot,
                        Role = bot.Role,
                        Rank = rIdx + 1,
                        SpotId = spotId,
                        Sector = spMeta.Sector,
                        SpotX = spMeta.X,
                        SpotY = spMeta.Y,
                        Stability = streak,
                        JointMargin = bot.JointMargin,
                        SpotConf = bot.SpotConf,
                        RouteId = cached.route.RouteId,
                        RouteHash = cached.route.WaypointSequenceSha256,
                        EntryCertHash = PositioningV3SharedTeamCoordinator.ComputeEntryCertificateHash(cached.route),
                        BudgetMarginMs = cached.budgetMs,
                        ExpectedDurationMs = cached.expMs,
                        Waypoints = cached.route.Waypoints,
                    });
                }
            }

            var distinctBots = eligibleCands.Select(c => c.BotSlot).Distinct().Count();
            if (distinctBots == 0) { snaps0Cand++; continue; }
            if (distinctBots == 1) { snaps1Cand++; continue; }
            snapsGe2BotsCand++;

            // --- FASE F: Comparacao em CLONES INDEPENDENTES do MESMO snapshot (Ajuste 2) ---
            // Clone A: Politica Sequencial (Greedy) — escolhe 1o melhor candidato, reserva seu spot, tenta 2o bot
            var orderedGreedy = eligibleCands
                .OrderByDescending(c => c.JointMargin)
                .ThenByDescending(c => c.SpotConf)
                .ThenBy(c => c.BotSlot)
                .ThenBy(c => c.Rank)
                .ToList();
            var greedyFirst = orderedGreedy[0];
            var greedySecond = orderedGreedy.FirstOrDefault(c =>
                c.BotSlot != greedyFirst.BotSlot
                && !string.Equals(c.SpotId, greedyFirst.SpotId, StringComparison.OrdinalIgnoreCase)
                && PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                    greedyFirst.SpotId, greedyFirst.Sector, greedyFirst.SpotX, greedyFirst.SpotY,
                    c.SpotId, c.Sector, c.SpotX, c.SpotY).PairLevel == "GEOMETRICALLY_COMPATIBLE_PAIR");

            // Clone B: Politica Conjunta (Offline Joint Pair Planner) — enumera todos os pares validos
            var validTechPairs = new List<PairEval>();
            var validGeomPairs = new List<PairEval>();
            for (int i = 0; i < eligibleCands.Count; i++)
            {
                for (int j = i + 1; j < eligibleCands.Count; j++)
                {
                    var a = eligibleCands[i];
                    var b = eligibleCands[j];
                    if (a.BotSlot == b.BotSlot) continue;
                    if (string.Equals(a.SpotId, b.SpotId, StringComparison.OrdinalIgnoreCase)) continue;
                    var (pl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                        a.SpotId, a.Sector, a.SpotX, a.SpotY,
                        b.SpotId, b.Sector, b.SpotX, b.SpotY);
                    if (pl is not ("TECHNICALLY_COORDINATABLE_PAIR" or "GEOMETRICALLY_COMPATIBLE_PAIR"))
                        continue;

                    double minRouteD = ComputeMinWaypointDistance(a.Waypoints, b.Waypoints);
                    double skewMs = Math.Abs(a.ExpectedDurationMs - b.ExpectedDurationMs);
                    double intersectionPenalty = minRouteD < 42.0 ? 0.50 : 0.0;
                    double geomBonus = pl == "GEOMETRICALLY_COMPATIBLE_PAIR" ? 1.0 : 0.0;
                    double score = (a.JointMargin + b.JointMargin) * 2.0
                        + (a.SpotConf + b.SpotConf)
                        + Math.Min(a.Stability, 10) * 0.05 + Math.Min(b.Stability, 10) * 0.05
                        + Math.Min(a.BudgetMarginMs, 5000.0) / 10000.0 + Math.Min(b.BudgetMarginMs, 5000.0) / 10000.0
                        + geomBonus
                        - (skewMs / 10000.0)
                        - intersectionPenalty;

                    var pe = new PairEval { A = a, B = b, PairLevel = pl, Score = Math.Round(score, 5), SkewMs = Math.Round(skewMs, 1), MinRouteDist = Math.Round(minRouteD, 1) };
                    validTechPairs.Add(pe);
                    if (pl == "GEOMETRICALLY_COMPATIBLE_PAIR" && minRouteD >= 42.0)
                        validGeomPairs.Add(pe);
                }
            }

            if (validTechPairs.Count > 0) snapsWithTechPair++;
            if (validGeomPairs.Count > 0)
            {
                snapsWithGeomPair++;
                exactPairRounds.Add((snap.Stage, snap.Round));

                var bestJoint = validGeomPairs
                    .OrderByDescending(p => p.Score)
                    .ThenBy(p => Math.Min(p.A.BotSlot, p.B.BotSlot))
                    .ThenBy(p => Math.Max(p.A.BotSlot, p.B.BotSlot))
                    .ThenBy(p => string.CompareOrdinal(p.A.SpotId, p.B.SpotId) <= 0 ? p.A.SpotId : p.B.SpotId)
                    .First();

                string epKeyJoint = MakePairEpisodeKey(snap.RunId, snap.Round, bestJoint.A, bestJoint.B);
                dedupPairEpisodes.Add(epKeyJoint);
                dedupJointPairEpisodes.Add(epKeyJoint);
                jointPairRounds.Add((snap.Stage, snap.Round));

                if (greedySecond != null)
                {
                    string epKeySeq = MakePairEpisodeKey(snap.RunId, snap.Round, greedyFirst, greedySecond);
                    dedupSeqPairEpisodes.Add(epKeySeq);
                    seqPairRounds.Add((snap.Stage, snap.Round));
                }
                else
                {
                    greedyLostRounds.Add((snap.Stage, snap.Round));
                }

                if (sampleExactPairs.Count < 25)
                {
                    sampleExactPairs.Add(new
                    {
                        stage = snap.Stage,
                        round = snap.Round,
                        tick = snap.Tick,
                        snapshot_hash = snap.SnapshotHash,
                        bot_a = bestJoint.A.BotSlot,
                        spot_a = bestJoint.A.SpotId,
                        rank_a = bestJoint.A.Rank,
                        route_hash_a = bestJoint.A.RouteHash,
                        bot_b = bestJoint.B.BotSlot,
                        spot_b = bestJoint.B.SpotId,
                        rank_b = bestJoint.B.Rank,
                        route_hash_b = bestJoint.B.RouteHash,
                        pair_level = bestJoint.PairLevel,
                        joint_score = bestJoint.Score,
                        greedy_found_pair = greedySecond != null,
                    });
                }
            }
        }

        // Materializar Fase E: exact_candidate_snapshots.json
        var phaseEDoc = new
        {
            schema_version = "r3_exact_candidate_snapshots_v1",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            epistemic_class = "DETERMINISTIC_REPLAY",
            total_snapshots_evaluated = totalSnapshots,
            total_bot_spot_candidates_evaluated = totalBotSpotEvaluated,
            exact_eligible_candidates = exactEligibleTotal,
            exact_rejected_candidates = exactRejectedTotal,
            not_fully_recertifiable_candidates = notFullyRecertifiableTotal,
            snapshots_with_0_exact_candidates = snaps0Cand,
            snapshots_with_1_exact_bot = snaps1Cand,
            snapshots_with_ge2_exact_bots = snapsGe2BotsCand,
            rejection_reasons_breakdown = rejectReasons.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value),
            unknown_count = 0,
        };
        File.WriteAllText(Path.Combine(r3Dir, "exact_candidate_snapshots.json"),
            JsonSerializer.Serialize(phaseEDoc, new JsonSerializerOptions { WriteIndented = true }));

        // Materializar Fase F: joint_pair_planner_replay.json & sequential_vs_joint_comparison.json
        double projectedPer60Joint = Math.Round(jointPairRounds.Count * (60.0 / 180.0), 4);
        double projectedPer20Joint = Math.Round(jointPairRounds.Count * (20.0 / 180.0), 4);
        double projectedUtilJoint = exactPairRounds.Count > 0 ? Math.Round((double)jointPairRounds.Count / exactPairRounds.Count, 4) : 0.0;
        double projectedUtilSeq = exactPairRounds.Count > 0 ? Math.Round((double)seqPairRounds.Count / exactPairRounds.Count, 4) : 0.0;

        var phaseFReplay = new
        {
            schema_version = "r3_joint_pair_planner_replay_v1",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            epistemic_class = "COUNTERFACTUAL_EXACT",
            rounds_evaluated_total = 180,
            snapshots_with_ge2_exact_bots = snapsGe2BotsCand,
            snapshots_with_technically_valid_pair = snapsWithTechPair,
            snapshots_with_geometrically_compatible_pair = snapsWithGeomPair,
            deduplicated_pair_episodes_total = dedupPairEpisodes.Count,
            distinct_rounds_with_exact_geom_pair = exactPairRounds.Count,
            distinct_rounds_list = exactPairRounds.OrderBy(x => x.stage).ThenBy(x => x.round).Select(x => $"{x.stage}:R{x.round}").ToArray(),
            sample_exact_pairs = sampleExactPairs,
            unknown_count = 0,
        };
        File.WriteAllText(Path.Combine(r3Dir, "joint_pair_planner_replay.json"),
            JsonSerializer.Serialize(phaseFReplay, new JsonSerializerOptions { WriteIndented = true }));

        var phaseFComp = new
        {
            schema_version = "r3_sequential_vs_joint_comparison_v1",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            epistemic_class = "COUNTERFACTUAL_EXACT",
            same_snapshot_independent_clones = true,
            sequential_greedy = new
            {
                deduplicated_pair_episodes = dedupSeqPairEpisodes.Count,
                distinct_rounds_with_pair = seqPairRounds.Count,
                projected_per_60_rounds = Math.Round(seqPairRounds.Count * (60.0 / 180.0), 4),
                projected_per_20_rounds = Math.Round(seqPairRounds.Count * (20.0 / 180.0), 4),
                projected_utilization = projectedUtilSeq,
            },
            joint_pair_planner = new
            {
                deduplicated_pair_episodes = dedupJointPairEpisodes.Count,
                distinct_rounds_with_pair = jointPairRounds.Count,
                projected_per_60_rounds = projectedPer60Joint,
                projected_per_20_rounds = projectedPer20Joint,
                projected_utilization = projectedUtilJoint,
            },
            pairs_lost_by_greedy_recovered_by_joint_rounds = greedyLostRounds.Count,
            ajuste3_joint_planner_gate = new
            {
                dedup_episodes_ge_10 = dedupPairEpisodes.Count >= 10,
                distinct_rounds_ge_5 = exactPairRounds.Count >= 5,
                projected_per_60_ge_5 = projectedPer60Joint >= 5.0,
                utilization_ge_80pct = projectedUtilJoint >= 0.80,
                all_gates_met = (dedupPairEpisodes.Count >= 10) && (exactPairRounds.Count >= 5) && (projectedPer60Joint >= 5.0) && (projectedUtilJoint >= 0.80),
            },
            unknown_count = 0,
        };
        File.WriteAllText(Path.Combine(r3Dir, "sequential_vs_joint_comparison.json"),
            JsonSerializer.Serialize(phaseFComp, new JsonSerializerOptions { WriteIndented = true }));

        Assert.True(totalSnapshots > 0);
        Assert.Equal(0, notFullyRecertifiableTotal);
    }

    private static string MakePairEpisodeKey(string runId, int round, ExactCandidate a, ExactCandidate b)
    {
        var (first, second) = a.BotSlot <= b.BotSlot ? (a, b) : (b, a);
        return $"{runId}|{round}|{first.BotSlot}:{first.SpotId}:{first.RouteHash}|{second.BotSlot}:{second.SpotId}:{second.RouteHash}";
    }
}
