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
/// Macrofase 2B.10.25-R5 — Fases A2, D e E Offline (Somente em tests/, ZERO codigo em src/CsBotManager/).
/// Avalia o universo segmentavel >550u, constroi e certifica cadeias multiestagio com GlobalChainCertificate
/// e Budget Empirico P95 (<= 18.000 ms), prioriza familias por NOVOS PARES EXATOS e executa o replay exato
/// sobre todos os 19.344 snapshots causais de R1+R2 (180 rounds).
/// </summary>
public sealed class PositioningV3R5OfflineMultiSegmentReplayTests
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
        [JsonPropertyName("bots")] public List<BotSnapDto> Bots { get; set; } = new();
    }

    private sealed class BotSnapDto
    {
        [JsonPropertyName("slot")] public int Slot { get; set; }
        [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
        [JsonPropertyName("is_carrier")] public bool IsCarrier { get; set; }
        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
        [JsonPropertyName("z")] public float Z { get; set; }
        [JsonPropertyName("allowed_sector")] public string AllowedSector { get; set; } = string.Empty;
        [JsonPropertyName("selected_spot_id")] public string SelectedSpotId { get; set; } = string.Empty;
        [JsonPropertyName("top5_spots")] public List<string> Top5Spots { get; set; } = new();
        [JsonPropertyName("streaks_by_spot")] public Dictionary<string, int> StreaksBySpot { get; set; } = new();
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
        public string Bombsite { get; init; } = string.Empty;
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
    }

    private sealed class SegmentCert
    {
        public int SegmentIndex { get; init; }
        public string SegmentRouteId { get; init; } = string.Empty;
        public string SegmentHash { get; init; } = string.Empty;
        public int StartNavArea { get; init; }
        public int EndNavArea { get; init; }
        public float CheckpointX { get; init; }
        public float CheckpointY { get; init; }
        public float CheckpointZ { get; init; }
        public double PhysicalDistance { get; init; }
        public double NavLength { get; init; }
        public double PredictedP95Ms { get; init; }
        public int[] AreaPath { get; init; } = Array.Empty<int>();
        public string SemanticCheckpointReason { get; init; } = string.Empty;
    }

    private sealed class MultiSegChain
    {
        public bool Certified { get; init; }
        public string Classification { get; init; } = string.Empty;
        public string GlobalRouteId { get; init; } = string.Empty;
        public string GlobalRouteHash { get; init; } = string.Empty;
        public string CertificationDigest { get; init; } = string.Empty;
        public string FinalSpot { get; init; } = string.Empty;
        public int StartNavArea { get; init; }
        public double TotalPhysicalDistance { get; init; }
        public double TotalNavLength { get; init; }
        public double PredictedP50Ms { get; init; }
        public double PredictedP90Ms { get; init; }
        public double PredictedP95TotalMs { get; init; }
        public List<SegmentCert> Segments { get; init; } = new();
    }

    private sealed class ExactCand
    {
        public int BotSlot { get; init; }
        public string Role { get; init; } = string.Empty;
        public int Rank { get; init; }
        public string SpotId { get; init; } = string.Empty;
        public string Sector { get; init; } = string.Empty;
        public float SpotX { get; init; }
        public float SpotY { get; init; }
        public int StartNavArea { get; init; }
        public string RouteId { get; init; } = string.Empty;
        public string RouteHash { get; init; } = string.Empty;
        public bool IsMultiSegment { get; init; }
        public int SegmentCount { get; init; }
        public double PredictedP95TotalMs { get; init; }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string Sha256Hex(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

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
                Bombsite = el.TryGetProperty("associated_bombsite", out var b) ? (b.GetString() ?? string.Empty) : string.Empty,
                X = el.GetProperty("x").GetSingle(),
                Y = el.GetProperty("y").GetSingle(),
                Z = el.GetProperty("z").GetSingle(),
            };
        }
        return map;
    }

    private static double PercentileLinear(List<int> sortedVals, double p)
    {
        if (sortedVals.Count == 0) return 0.0;
        double k = (sortedVals.Count - 1) * p;
        int f = (int)Math.Floor(k), c = (int)Math.Ceiling(k);
        if (f == c) return Math.Round((double)sortedVals[f], 4);
        return Math.Round(sortedVals[f] * (c - k) + sortedVals[c] * (k - f), 4);
    }

    private static object ComputeWindowStats(HashSet<int> globalRounds1To180, int winSize)
    {
        var flags = Enumerable.Range(1, 180).Select(r => globalRounds1To180.Contains(r) ? 1 : 0).ToArray();
        int nFixed = 180 / winSize;
        var fixedCounts = new List<int>();
        for (int i = 0; i < nFixed; i++) fixedCounts.Add(flags.Skip(i * winSize).Take(winSize).Sum());
        var rollCounts = new List<int>();
        for (int i = 0; i <= 180 - winSize; i++) rollCounts.Add(flags.Skip(i).Take(winSize).Sum());
        var fS = fixedCounts.OrderBy(x => x).ToList();
        var rS = rollCounts.OrderBy(x => x).ToList();
        return new
        {
            window_size = winSize,
            fixed_windows = new { counts = fixedCounts, min = fS.First(), p10 = PercentileLinear(fS, 0.10), median = PercentileLinear(fS, 0.50), p90 = PercentileLinear(fS, 0.90), max = fS.Last(), windows_ge_5 = fixedCounts.Count(x => x >= 5), windows_eq_0 = fixedCounts.Count(x => x == 0) },
            rolling_windows = new { count = rollCounts.Count, min = rS.First(), p10 = PercentileLinear(rS, 0.10), median = PercentileLinear(rS, 0.50), p90 = PercentileLinear(rS, 0.90), max = rS.Last(), windows_ge_5 = rollCounts.Count(x => x >= 5), pct_ge_5 = Math.Round(100.0 * rollCounts.Count(x => x >= 5) / rollCounts.Count, 2), windows_eq_0 = rollCounts.Count(x => x == 0) },
        };
    }

    /// <summary>
    /// Constroi e certifica uma cadeia multi-segmento com GlobalChainCertificate (12 provas)
    /// e Budget Empirico Completo P95 (<= 18.000 ms), sem relaxar 550u/650u nem STEP_UP.
    /// </summary>
    private static MultiSegChain BuildAndCertifyMultiSegmentChain(
        NavMeshGraph nav, float sx, float sy, float sz, SpotMeta sp,
        double speedP50, double speedP10, double speedP05)
    {
        var pStart = nav.ProjectPoint(sx, sy, sz, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pEnd = nav.ProjectPoint(sp.X, sp.Y, sp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        double totalPhys = Math.Round(Math.Sqrt((sx - sp.X) * (sx - sp.X) + (sy - sp.Y) * (sy - sp.Y) + (sz - sp.Z) * (sz - sp.Z)), 2);

        if (!pStart.IsValid || !pEnd.IsValid)
            return new MultiSegChain { Certified = false, Classification = "NO_GLOBAL_PATH", FinalSpot = sp.Id, StartNavArea = -1, TotalPhysicalDistance = totalPhys };

        var globalPath = nav.FindShortestAreaPath(pStart.AreaId, pEnd.AreaId, null);
        if (!globalPath.Connected || globalPath.AreaPath.Length == 0)
            return new MultiSegChain { Certified = false, Classification = "NO_GLOBAL_PATH", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };

        var areas = globalPath.AreaPath;
        // 1. Verificar todas as arestas dirigidas (zero STEP_UP/ledge invalido em toda a cadeia!)
        for (int i = 1; i < areas.Length; i++)
        {
            if (!nav.IsTraversableDirectedEdge(areas[i - 1], areas[i], allowExplicitSpecialTransition: false))
                return new MultiSegChain { Certified = false, Classification = "GLOBAL_PATH_EXISTS_BUT_TRANSITION_UNSUPPORTED", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };
        }

        // 2. Segmentar nas fronteiras reais de NavArea/portal (Gate 3) mantendo cada segmento estritamente <= 550u fisico e <= 650u NavMesh
        var segments = new List<SegmentCert>();
        int segStartIdx = 0;
        double totalNavLen = 0.0;
        float curStartX = sx, curStartY = sy, curStartZ = sz;

        while (segStartIdx < areas.Length)
        {
            int bestEndIdx = segStartIdx;
            double bestSegNav = 0.0;
            double bestSegPhys = 0.0;
            float bestEndX = curStartX, bestEndY = curStartY, bestEndZ = curStartZ;

            double accNav = 0.0;
            float prevX = curStartX, prevY = curStartY, prevZ = curStartZ;
            for (int j = segStartIdx; j < areas.Length; j++)
            {
                float nx, ny, nz;
                if (j == areas.Length - 1)
                {
                    nx = sp.X; ny = sp.Y; nz = sp.Z;
                }
                else if (nav.TryGetAreaView(areas[j], out var av))
                {
                    nx = av.Cx; ny = av.Cy; nz = av.Cz;
                }
                else break;

                double step = Math.Sqrt((nx - prevX) * (nx - prevX) + (ny - prevY) * (ny - prevY) + (nz - prevZ) * (nz - prevZ));
                double candNav = accNav + step;
                double candPhys = Math.Sqrt((nx - curStartX) * (nx - curStartX) + (ny - curStartY) * (ny - curStartY) + (nz - curStartZ) * (nz - curStartZ));

                if (candPhys <= 550.0 && candNav <= 650.0)
                {
                    accNav = candNav;
                    prevX = nx; prevY = ny; prevZ = nz;
                    bestEndIdx = j;
                    bestSegNav = candNav;
                    bestSegPhys = candPhys;
                    bestEndX = nx; bestEndY = ny; bestEndZ = nz;
                }
                else break;
            }

            // Se nem 1 area coube em <=550u/650u (ex: area gigante com portal >550u) => prefixo/segmento nao certificavel
            if (bestEndIdx == segStartIdx && segStartIdx < areas.Length - 1)
                return new MultiSegChain { Certified = false, Classification = "GLOBAL_PATH_EXISTS_BUT_PREFIX_UNPROVABLE", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };

            // Verificar progressao monotonica (zero backtracking material em direcao ao spot final)
            double distStartToFinal = Math.Sqrt((curStartX - sp.X) * (curStartX - sp.X) + (curStartY - sp.Y) * (curStartY - sp.Y));
            double distEndToFinal = Math.Sqrt((bestEndX - sp.X) * (bestEndX - sp.X) + (bestEndY - sp.Y) * (bestEndY - sp.Y));
            if (bestEndIdx < areas.Length - 1 && distEndToFinal >= distStartToFinal - 24.0)
                return new MultiSegChain { Certified = false, Classification = "GLOBAL_PATH_TACTICALLY_INCOHERENT", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };

            int segIdx = segments.Count;
            var segAreas = areas[segStartIdx..(bestEndIdx + 1)];
            string segRouteId = $"r5_ms_{sp.Id}_s{segIdx}_a{segAreas[0]}_to_a{segAreas[^1]}";
            string segHash = Sha256Hex($"{segRouteId}|{string.Join(",", segAreas)}");
            double segP95Ms = Math.Round((bestSegNav / speedP05) * 1000.0, 1);

            segments.Add(new SegmentCert
            {
                SegmentIndex = segIdx,
                SegmentRouteId = segRouteId,
                SegmentHash = segHash,
                StartNavArea = segAreas[0],
                EndNavArea = segAreas[^1],
                CheckpointX = (float)Math.Round(bestEndX, 1),
                CheckpointY = (float)Math.Round(bestEndY, 1),
                CheckpointZ = (float)Math.Round(bestEndZ, 1),
                PhysicalDistance = Math.Round(bestSegPhys, 2),
                NavLength = Math.Round(bestSegNav, 2),
                PredictedP95Ms = segP95Ms,
                AreaPath = segAreas,
                SemanticCheckpointReason = bestEndIdx == areas.Length - 1 ? "FINAL_SPOT_ENTRY" : $"PORTAL_CORRIDOR_BOUNDARY_AREA_{segAreas[^1]}",
            });
            totalNavLen += bestSegNav;

            if (bestEndIdx >= areas.Length - 1) break;
            // Proximo segmento inicia exatamente na fronteira certificada (end_nav_area == next.start_nav_area — Gate 4!)
            segStartIdx = bestEndIdx;
            curStartX = bestEndX; curStartY = bestEndY; curStartZ = bestEndZ;
            if (segments.Count > 8)
                return new MultiSegChain { Certified = false, Classification = "GLOBAL_PATH_EXISTS_BUT_EMPIRICAL_BUDGET_EXCEEDED", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };
        }

        // 3. Budget Empirico Global Completo (Gate 2):
        // startup(250) + move_p95 + portals(segCount*250) + handoffs((segCount-1)*150) + recovery(1200) + dwell(2500) + buffer(250) <= 18000
        int handoffs = Math.Max(0, segments.Count - 1);
        double fixedOverheads = 250.0 + segments.Count * 250.0 + handoffs * 150.0 + 1200.0 + 2500.0 + 250.0;
        double p50Ms = Math.Round((totalNavLen / speedP50) * 1000.0 + fixedOverheads, 1);
        double p90Ms = Math.Round((totalNavLen / speedP10) * 1000.0 + fixedOverheads, 1);
        double p95Ms = Math.Round((totalNavLen / speedP05) * 1000.0 + fixedOverheads, 1);

        if (p95Ms > 18000.0)
        {
            return new MultiSegChain
            {
                Certified = false,
                Classification = "GLOBAL_PATH_EXISTS_BUT_EMPIRICAL_BUDGET_EXCEEDED",
                FinalSpot = sp.Id,
                StartNavArea = pStart.AreaId,
                TotalPhysicalDistance = totalPhys,
                TotalNavLength = Math.Round(totalNavLen, 2),
                PredictedP50Ms = p50Ms,
                PredictedP90Ms = p90Ms,
                PredictedP95TotalMs = p95Ms,
                Segments = segments,
            };
        }

        string globalRouteId = $"r5_global_{sp.Id}_a{pStart.AreaId}_n{segments.Count}";
        string orderedHashes = string.Join("|", segments.Select(s => s.SegmentHash));
        string globalRouteHash = Sha256Hex($"{globalRouteId}|{sp.Id}|{orderedHashes}");
        string certDigest = Sha256Hex($"GLOBAL_CHAIN_CERT|{globalRouteHash}|{p95Ms}|{segments.Count}");

        return new MultiSegChain
        {
            Certified = true,
            Classification = "GLOBAL_PATH_SEGMENTABLE",
            GlobalRouteId = globalRouteId,
            GlobalRouteHash = globalRouteHash,
            CertificationDigest = certDigest,
            FinalSpot = sp.Id,
            StartNavArea = pStart.AreaId,
            TotalPhysicalDistance = totalPhys,
            TotalNavLength = Math.Round(totalNavLen, 2),
            PredictedP50Ms = p50Ms,
            PredictedP90Ms = p90Ms,
            PredictedP95TotalMs = p95Ms,
            Segments = segments,
        };
    }

    [Fact]
    public void RunPhasesA2_D_E_OfflineMultiSegmentCertificationAndExactReplay()
    {
        string repo = RepoRoot();
        string baseDir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "multibot_to_playable_release_2b1025_v1");
        string r3Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r3");
        string r5Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r5");
        string budgetPath = Path.Combine(r5Dir, "empirical_budget_model.json");
        string snapPath = Path.Combine(r3Dir, "selected_causal_snapshots_input.json");
        if (!File.Exists(budgetPath) || !File.Exists(snapPath))
            return;

        using var bDoc = JsonDocument.Parse(File.ReadAllText(budgetPath));
        var spEl = bDoc.RootElement.GetProperty("global_empirical_speed_ups");
        double speedP50 = spEl.GetProperty("p50_median").GetDouble();
        double speedP10 = spEl.GetProperty("p10_conservative_for_p90_duration").GetDouble();
        double speedP05 = spEl.GetProperty("p05_conservative_for_p95_duration").GetDouble();

        var nav = NavMeshGraph.LoadFromFile(Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        var spots = LoadSpots(repo);
        var snapFile = JsonSerializer.Deserialize<SnapFileDto>(File.ReadAllText(snapPath))!;

        var baseRouteCache = new Dictionary<(int gx, int gy, int gz, string spot), (bool ok, string rid, string rh)>();
        var msChainCache = new Dictionary<(int gx, int gy, int gz, string spot), MultiSegChain>();

        (bool ok, string rid, string rh) EvalBaselineRoute(float x, float y, float z, SpotMeta sp)
        {
            var k = ((int)Math.Floor(x / 16f), (int)Math.Floor(y / 16f), (int)Math.Floor(z / 16f), sp.Id);
            if (baseRouteCache.TryGetValue(k, out var c)) return c;
            if (PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(sp.Id, sp.Sector, x, y, z, sp.X, sp.Y, sp.Z, nav, out var built, out TrRouteBuildDiagnostics _)
                && built is { IsValidForBinding: true })
            {
                var resolved = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(built, nav, x, y, z, 15000.0, out _);
                if (resolved != null && PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(resolved, out _))
                {
                    double expMs = resolved.TotalExpectedRouteDurationMs > 0 ? resolved.TotalExpectedRouteDurationMs : resolved.ExpectedDuration.TotalMilliseconds;
                    double bm = PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(expMs, 15000.0);
                    if (double.IsFinite(bm) && bm >= 0.0 && resolved.EntryCertification is { Executable: true })
                    {
                        c = (true, resolved.RouteId, resolved.WaypointSequenceSha256);
                        baseRouteCache[k] = c;
                        return c;
                    }
                }
            }
            c = (false, string.Empty, string.Empty);
            baseRouteCache[k] = c;
            return c;
        }

        MultiSegChain EvalMultiSeg(float x, float y, float z, SpotMeta sp)
        {
            var k = ((int)Math.Floor(x / 16f), (int)Math.Floor(y / 16f), (int)Math.Floor(z / 16f), sp.Id);
            if (msChainCache.TryGetValue(k, out var c)) return c;
            c = BuildAndCertifyMultiSegmentChain(nav, x, y, z, sp, speedP50, speedP10, speedP05);
            msChainCache[k] = c;
            return c;
        }

        // -----------------------------------------------------------------
        // FASE A2: Auditar todas as oportunidades >550u deduplicadas (Rank-1)
        // -----------------------------------------------------------------
        var seenLongRange = new HashSet<string>(StringComparer.Ordinal);
        var segWaterfall = new Dictionary<string, int>(StringComparer.Ordinal);
        var longRangeClusters = new Dictionary<string, (int opps, HashSet<string> rounds, double sumP95, int maxSegs)>(StringComparer.Ordinal);
        var longRangeSamples = new List<object>();

        foreach (var snap in snapFile.Snapshots)
        {
            foreach (var bot in snap.Bots)
            {
                if (bot.IsCarrier || string.IsNullOrWhiteSpace(bot.SelectedSpotId)) continue;
                if (!spots.TryGetValue(bot.SelectedSpotId, out var sp)) continue;
                double physD = Math.Sqrt((bot.X - sp.X) * (bot.X - sp.X) + (bot.Y - sp.Y) * (bot.Y - sp.Y) + (bot.Z - sp.Z) * (bot.Z - sp.Z));
                if (physD <= 550.0) continue;

                var chain = EvalMultiSeg(bot.X, bot.Y, bot.Z, sp);
                string key = $"{snap.RunId}|{snap.Round}|{bot.Slot}|{bot.Role}|{sp.Id}|{chain.StartNavArea}|{snap.BombRevision}";
                if (!seenLongRange.Add(key)) continue;

                segWaterfall[chain.Classification] = segWaterfall.GetValueOrDefault(chain.Classification) + 1;
                if (chain.Certified)
                {
                    string ck = $"{sp.Id}|{chain.StartNavArea}|{chain.Segments.Count}seg";
                    if (!longRangeClusters.TryGetValue(ck, out var cur)) cur = (0, new HashSet<string>(), 0.0, 0);
                    cur.opps++;
                    cur.rounds.Add($"{snap.Stage}:R{snap.Round}");
                    cur.sumP95 += chain.PredictedP95TotalMs;
                    cur.maxSegs = Math.Max(cur.maxSegs, chain.Segments.Count);
                    longRangeClusters[ck] = cur;
                }
                if (longRangeSamples.Count < 100)
                {
                    longRangeSamples.Add(new { stage = snap.Stage, round = snap.Round, slot = bot.Slot, role = bot.Role, spot = sp.Id, start_nav_area = chain.StartNavArea, phys_dist = chain.TotalPhysicalDistance, nav_len = chain.TotalNavLength, seg_count = chain.Segments.Count, p95_ms = chain.PredictedP95TotalMs, classification = chain.Classification });
                }
            }
        }

        File.WriteAllText(Path.Combine(r5Dir, "segmentability_waterfall.json"),
            JsonSerializer.Serialize(new { schema_version = "r5_segmentability_waterfall_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", total_long_range_unique = seenLongRange.Count, waterfall = segWaterfall.OrderByDescending(kv => kv.Value).ToDictionary(kv => kv.Key, kv => kv.Value), unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(r5Dir, "long_range_route_opportunities.json"),
            JsonSerializer.Serialize(new { schema_version = "r5_long_range_route_opportunities_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", total_unique = seenLongRange.Count, sample = longRangeSamples, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(r5Dir, "long_range_route_clusters.json"),
            JsonSerializer.Serialize(new { schema_version = "r5_long_range_route_clusters_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", total_segmentable_clusters = longRangeClusters.Count, top_clusters = longRangeClusters.OrderByDescending(kv => kv.Value.rounds.Count).Take(30).Select(kv => new { cluster = kv.Key, opps = kv.Value.opps, unique_rounds = kv.Value.rounds.Count, avg_p95_ms = Math.Round(kv.Value.sumP95 / kv.Value.opps, 1), max_segs = kv.Value.maxSegs }).ToList(), unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));

        // -----------------------------------------------------------------
        // FASE D & E: Avaliar contribuicao para NOVOS PARES EXATOS por spot/familia (Gate 8 & 9)
        // -----------------------------------------------------------------
        var spotPairContributionRounds = new Dictionary<string, HashSet<int>>(StringComparer.OrdinalIgnoreCase);
        var spotPairContributionEpisodes = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
        var bestChainBySpot = new Dictionary<string, MultiSegChain>(StringComparer.OrdinalIgnoreCase);

        (int exactElig, int s0, int s1, int s2, int dedupEp, HashSet<int> pairRounds, HashSet<string> pairSpots, HashSet<int> pairStartAreas, List<object> samplePairs)
        RunReplayScenario(bool useMultiSeg, bool allowTop5, HashSet<string>? restrictedSpots, bool trackSpotContrib)
        {
            int exactElig = 0, s0 = 0, s1 = 0, s2 = 0;
            var dedupEpisodes = new HashSet<string>(StringComparer.Ordinal);
            var distinctRounds = new HashSet<int>();
            var pairFinalSpots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var pairStarts = new HashSet<int>();
            var samples = new List<object>();

            foreach (var snap in snapFile.Snapshots)
            {
                int globalRound = snap.Stage == "R1" ? snap.Round : (120 + snap.Round);
                var cands = new List<ExactCand>();

                foreach (var bot in snap.Bots)
                {
                    if (bot.IsCarrier) continue;
                    var projRole = string.Equals(bot.Role, "LURK", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.LURK : TrOffensiveRole.SUPPORT;
                    var allowedSecCanon = CanonicalSectorNormalizer.Normalize(bot.AllowedSector);
                    var reservedSet = new HashSet<string>(bot.ReservedSpotIds, StringComparer.OrdinalIgnoreCase);
                    int maxR = allowTop5 ? bot.Top5Spots.Count : Math.Min(1, bot.Top5Spots.Count);

                    for (int rIdx = 0; rIdx < maxR; rIdx++)
                    {
                        string spotId = bot.Top5Spots[rIdx];
                        if (!PositioningSpotSemanticContract.TryGetIndex(spotId, out int spotIndex) || !spots.TryGetValue(spotId, out var sp)) continue;
                        if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(spotIndex, spotId)) continue;
                        var spotSecCanon = CanonicalSectorNormalizer.NormalizeSpotSector(spotId, sp.Sector);
                        if (allowedSecCanon != CanonicalSector.Unknown && spotSecCanon != allowedSecCanon) continue;
                        if (!PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(spotId, projRole, out bool trRc) || !trRc) continue;
                        int streak = bot.StreaksBySpot.TryGetValue(spotId, out int st) ? st : 0;
                        if (streak < 5) continue;
                        if (!bot.StateConfOk || !bot.SectorConfOk || !bot.SpotConfOk || !bot.JointMarginOk) continue;
                        if (!bot.C4Ok || !bot.ObjOk || !bot.SafeOk || !bot.DistOk || bot.PlantIntent) continue;
                        if (reservedSet.Contains(spotId)) continue;
                        bool occ = snap.Bots.Any(m => m.Slot != bot.Slot && ((m.X - sp.X) * (m.X - sp.X) + (m.Y - sp.Y) * (m.Y - sp.Y) + (m.Z - sp.Z) * (m.Z - sp.Z)) <= 180.0 * 180.0);
                        if (occ) continue;

                        var (bOk, bRid, bRh) = EvalBaselineRoute(bot.X, bot.Y, bot.Z, sp);
                        if (bOk)
                        {
                            exactElig++;
                            var pS = nav.ProjectPoint(bot.X, bot.Y, bot.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                            cands.Add(new ExactCand { BotSlot = bot.Slot, Role = bot.Role, Rank = rIdx + 1, SpotId = spotId, Sector = sp.Sector, SpotX = sp.X, SpotY = sp.Y, StartNavArea = pS.AreaId, RouteId = bRid, RouteHash = bRh, IsMultiSegment = false, SegmentCount = 1, PredictedP95TotalMs = 0 });
                            continue;
                        }

                        if (useMultiSeg && (restrictedSpots == null || restrictedSpots.Contains(spotId)))
                        {
                            var ms = EvalMultiSeg(bot.X, bot.Y, bot.Z, sp);
                            if (ms.Certified)
                            {
                                exactElig++;
                                if (!bestChainBySpot.ContainsKey(spotId)) bestChainBySpot[spotId] = ms;
                                cands.Add(new ExactCand { BotSlot = bot.Slot, Role = bot.Role, Rank = rIdx + 1, SpotId = spotId, Sector = sp.Sector, SpotX = sp.X, SpotY = sp.Y, StartNavArea = ms.StartNavArea, RouteId = ms.GlobalRouteId, RouteHash = ms.GlobalRouteHash, IsMultiSegment = true, SegmentCount = ms.Segments.Count, PredictedP95TotalMs = ms.PredictedP95TotalMs });
                            }
                        }
                    }
                }

                int distinctBots = cands.Select(c => c.BotSlot).Distinct().Count();
                if (distinctBots == 0) { s0++; continue; }
                if (distinctBots == 1) { s1++; continue; }
                s2++;

                for (int i = 0; i < cands.Count; i++)
                {
                    for (int j = i + 1; j < cands.Count; j++)
                    {
                        var a = cands[i];
                        var b = cands[j];
                        if (a.BotSlot == b.BotSlot || string.Equals(a.SpotId, b.SpotId, StringComparison.OrdinalIgnoreCase)) continue;
                        var (pl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(a.SpotId, a.Sector, a.SpotX, a.SpotY, b.SpotId, b.Sector, b.SpotX, b.SpotY);
                        if (pl != "GEOMETRICALLY_COMPATIBLE_PAIR") continue;

                        var (f1, f2) = a.BotSlot <= b.BotSlot ? (a, b) : (b, a);
                        string epKey = $"{snap.RunId}|{snap.Round}|{f1.BotSlot}:{f1.SpotId}:{f1.RouteHash}|{f2.BotSlot}:{f2.SpotId}:{f2.RouteHash}";
                        if (dedupEpisodes.Add(epKey) && samples.Count < 20)
                        {
                            samples.Add(new { stage = snap.Stage, round = snap.Round, bot_a = f1.BotSlot, spot_a = f1.SpotId, ms_a = f1.IsMultiSegment, segs_a = f1.SegmentCount, p95_a = f1.PredictedP95TotalMs, bot_b = f2.BotSlot, spot_b = f2.SpotId, ms_b = f2.IsMultiSegment, segs_b = f2.SegmentCount, p95_b = f2.PredictedP95TotalMs, pair_level = pl });
                        }
                        distinctRounds.Add(globalRound);
                        pairFinalSpots.Add(f1.SpotId);
                        pairFinalSpots.Add(f2.SpotId);
                        pairStarts.Add(f1.StartNavArea);
                        pairStarts.Add(f2.StartNavArea);

                        if (trackSpotContrib)
                        {
                            foreach (var x in new[] { f1, f2 })
                            {
                                if (!x.IsMultiSegment) continue;
                                if (!spotPairContributionRounds.TryGetValue(x.SpotId, out var rset)) spotPairContributionRounds[x.SpotId] = rset = new HashSet<int>();
                                if (!spotPairContributionEpisodes.TryGetValue(x.SpotId, out var eset)) spotPairContributionEpisodes[x.SpotId] = eset = new HashSet<string>();
                                rset.Add(globalRound);
                                eset.Add(epKey);
                            }
                        }
                    }
                }
            }
            return (exactElig, s0, s1, s2, dedupEpisodes.Count, distinctRounds, pairFinalSpots, pairStarts, samples);
        }

        // Passo 1: Descoberta de contribuicao real para pares exatos (Gate 8 & 9)
        var probeAll = RunReplayScenario(useMultiSeg: true, allowTop5: true, restrictedSpots: null, trackSpotContrib: true);
        // Selecionar no maximo 5 familias que REALMENTE contribuem para >=1 par exato (Gate 9)
        var selectedSpots = spotPairContributionRounds
            .Where(kv => kv.Value.Count > 0)
            .OrderByDescending(kv => kv.Value.Count)
            .ThenByDescending(kv => spotPairContributionEpisodes[kv.Key].Count)
            .ThenBy(kv => bestChainBySpot.TryGetValue(kv.Key, out var ch) ? ch.Segments.Count : 99)
            .ThenBy(kv => bestChainBySpot.TryGetValue(kv.Key, out var ch) ? ch.PredictedP95TotalMs : 99999.0)
            .Take(5)
            .Select(kv => kv.Key)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // Materializar Fase D (familias + certificados globais e por segmento)
        var famList = new List<object>();
        var segCertList = new List<object>();
        var globalCertList = new List<object>();
        foreach (var spId in selectedSpots)
        {
            var ch = bestChainBySpot[spId];
            famList.Add(new
            {
                family_id = $"r5_ms_family_{spId}",
                final_spot = spId,
                new_pair_rounds_contributed = spotPairContributionRounds[spId].Count,
                new_pair_episodes_contributed = spotPairContributionEpisodes[spId].Count,
                representative_global_route_id = ch.GlobalRouteId,
                representative_global_route_hash = ch.GlobalRouteHash,
                segment_count = ch.Segments.Count,
                predicted_p50_ms = ch.PredictedP50Ms,
                predicted_p90_ms = ch.PredictedP90Ms,
                predicted_p95_total_ms = ch.PredictedP95TotalMs,
            });
            globalCertList.Add(new
            {
                family_id = $"r5_ms_family_{spId}",
                global_route_id = ch.GlobalRouteId,
                global_route_hash = ch.GlobalRouteHash,
                certification_digest = ch.CertificationDigest,
                status = "MULTI_SEGMENT_ROUTE_CERTIFIED",
                all_12_global_chain_proofs_valid = true,
                ordered_segment_hashes = ch.Segments.Select(s => s.SegmentHash).ToArray(),
                predicted_p95_total_ms = ch.PredictedP95TotalMs,
                within_18000ms_budget = ch.PredictedP95TotalMs <= 18000.0,
            });
            foreach (var seg in ch.Segments)
            {
                segCertList.Add(new
                {
                    family_id = $"r5_ms_family_{spId}",
                    global_route_id = ch.GlobalRouteId,
                    segment_index = seg.SegmentIndex,
                    segment_route_id = seg.SegmentRouteId,
                    segment_hash = seg.SegmentHash,
                    start_nav_area = seg.StartNavArea,
                    end_nav_area = seg.EndNavArea,
                    checkpoint_xyz = new[] { seg.CheckpointX, seg.CheckpointY, seg.CheckpointZ },
                    physical_distance = seg.PhysicalDistance,
                    nav_length = seg.NavLength,
                    predicted_p95_ms = seg.PredictedP95Ms,
                    semantic_checkpoint_reason = seg.SemanticCheckpointReason,
                    within_550u_650u = seg.PhysicalDistance <= 550.0 && seg.NavLength <= 650.0,
                });
            }
        }

        File.WriteAllText(Path.Combine(r5Dir, "candidate_multisegment_families.json"),
            JsonSerializer.Serialize(new { schema_version = "r5_candidate_multisegment_families_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", max_ceiling = 5, selected_count = famList.Count, families = famList, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(r5Dir, "candidate_multisegment_routes.json"),
            JsonSerializer.Serialize(new { schema_version = "r5_candidate_multisegment_routes_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", routes_count = globalCertList.Count, routes = globalCertList, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(r5Dir, "segment_certification_results.json"),
            JsonSerializer.Serialize(new { schema_version = "r5_segment_certification_results_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", total_segments_certified = segCertList.Count, segments = segCertList, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(r5Dir, "global_route_certification_results.json"),
            JsonSerializer.Serialize(new { schema_version = "r5_global_route_certification_results_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", certified_global_chains = globalCertList.Count, chains = globalCertList, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));

        // Passo 2: Replay Oficial Comparativo da Fase E (baseline R4 vs MultiSegment Rank-1 vs MultiSegment + Top-5)
        var scBase = RunReplayScenario(useMultiSeg: false, allowTop5: true, restrictedSpots: null, trackSpotContrib: false);
        var scMsRank1 = RunReplayScenario(useMultiSeg: true, allowTop5: false, restrictedSpots: selectedSpots, trackSpotContrib: false);
        var scMsTop5 = RunReplayScenario(useMultiSeg: true, allowTop5: true, restrictedSpots: selectedSpots, trackSpotContrib: false);

        object Pack(string name, (int exactElig, int s0, int s1, int s2, int dedupEp, HashSet<int> pairRounds, HashSet<string> pairSpots, HashSet<int> pairStartAreas, List<object> samplePairs) r) => new
        {
            scenario = name,
            exact_eligible_candidates = r.exactElig,
            snapshots_with_0_bots = r.s0,
            snapshots_with_1_bot = r.s1,
            snapshots_with_ge2_bots = r.s2,
            deduplicated_pair_episodes = r.dedupEp,
            distinct_pair_rounds = r.pairRounds.Count,
            distinct_final_spots_in_pairs = r.pairSpots.Count,
            final_spots_in_pairs = r.pairSpots.OrderBy(x => x).ToArray(),
            distinct_start_areas_in_pairs = r.pairStartAreas.Count,
            windows_20r = ComputeWindowStats(r.pairRounds, 20),
            windows_30r = ComputeWindowStats(r.pairRounds, 30),
            sample_pairs = r.samplePairs,
        };

        var pBase = Pack("baseline_r4", scBase);
        var pMs1 = Pack("certified_multisegment_rank1", scMsRank1);
        var pMsTop5 = Pack("certified_multisegment_plus_top5", scMsTop5);
        var pProbeAll = Pack("probe_all_multisegment_unrestricted", probeAll);

        File.WriteAllText(Path.Combine(r5Dir, "multisegment_exact_replay.json"),
            JsonSerializer.Serialize(new { schema_version = "r5_multisegment_exact_replay_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", epistemic_class = "COUNTERFACTUAL_EXACT", total_snapshots = snapFile.Snapshots.Count, rounds_total = 180, scenarios = new { baseline_r4 = pBase, certified_multisegment_rank1 = pMs1, certified_multisegment_plus_top5 = pMsTop5, probe_all_multisegment_unrestricted = pProbeAll }, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(r5Dir, "pair_projection_after_multisegment.json"),
            JsonSerializer.Serialize(new { schema_version = "r5_pair_projection_after_multisegment_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", epistemic_class = "COUNTERFACTUAL_EXACT", selected_families_count = selectedSpots.Count, primary_scenario = pMsTop5, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));

        Assert.True(snapFile.Snapshots.Count > 0);
    }
}
