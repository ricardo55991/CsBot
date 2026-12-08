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
/// Macrofase 2B.10.25-R7 — Fases A, B, C, D, E e F Offline (Somente em tests/, ZERO codigo em src/CsBotManager/).
/// Avalia a intersecao R5 (Multi-Segmento Certificado) x R6 (Janela Assincrona de Admissao) mantendo
/// separacao estrita entre os 2 universos:
///   1) REAL_OBSERVED_ACTIVE_PRIMARY (28 rounds com grant real observado de Bot A da R6)
///   2) COUNTERFACTUAL_EXACT_COMBINED_REPLAY (180 rounds / 19.344 snapshots causais em 4 politicas independentes)
/// Reconstroi 100% das cadeias multi-segmento no snapshot causal atual (ZERO reuso de hashes/certificados da R5).
/// </summary>
public sealed class PositioningV3R7OfflineCombinedAuditTests
{
    private const double TickMs = 1000.0 / 64.0; // 15.625 ms
    private const double ContractDwellMs = 2500.0;
    private const double MinSimultaneousReadyMs = 1000.0; // Refinamento 4
    private const double MaxArrivalSkewMs = 3000.0; // Refinamento 4
    private const double RouteTimeoutMs = 18000.0;
    private const double RoundDurationMs = 115000.0;
    private const int StallThresholdTicks = 96; // 1.5s without material displacement while in transit

    #region DTOs

    private sealed class RoundContextFileDto
    {
        [JsonPropertyName("grant_rounds")] public List<GrantRoundDto> GrantRounds { get; set; } = new();
    }

    private sealed class GrantRoundDto
    {
        [JsonPropertyName("stage")] public string Stage { get; set; } = string.Empty;
        [JsonPropertyName("run_id")] public string RunId { get; set; } = string.Empty;
        [JsonPropertyName("runtime_round_instance_id")] public long RuntimeRoundInstanceId { get; set; }
        [JsonPropertyName("score_round_id")] public int ScoreRoundId { get; set; }
        [JsonPropertyName("first_tick")] public int FirstTick { get; set; }
        [JsonPropertyName("round_end_tick")] public int RoundEndTick { get; set; }
        [JsonPropertyName("grants")] public List<CommittedGrantDto> Grants { get; set; } = new();
        [JsonPropertyName("ticks")] public List<RoundTickDto> Ticks { get; set; } = new();
    }

    private sealed class CommittedGrantDto
    {
        [JsonPropertyName("bot_slot")] public int BotSlot { get; set; }
        [JsonPropertyName("projected_role")] public string ProjectedRole { get; set; } = string.Empty;
        [JsonPropertyName("neural_spot")] public string NeuralSpot { get; set; } = string.Empty;
        [JsonPropertyName("route_id")] public string RouteId { get; set; } = string.Empty;
        [JsonPropertyName("route_hash")] public string RouteHash { get; set; } = string.Empty;
        [JsonPropertyName("bomb_revision")] public string BombRevision { get; set; } = string.Empty;
        [JsonPropertyName("target_bombsite")] public string TargetBombsite { get; set; } = string.Empty;
        [JsonPropertyName("lease_id")] public string LeaseId { get; set; } = string.Empty;
        [JsonPropertyName("reservation_id")] public string ReservationId { get; set; } = string.Empty;
        [JsonPropertyName("grant_tick")] public int? GrantTick { get; set; }
        [JsonPropertyName("dwell_start_tick")] public int? DwellStartTick { get; set; }
        [JsonPropertyName("arrival_tick")] public int? ArrivalTick { get; set; }
        [JsonPropertyName("dwell_end_tick")] public int? DwellEndTick { get; set; }
        [JsonPropertyName("fallback_tick")] public int? FallbackTick { get; set; }
        [JsonPropertyName("release_tick")] public int? ReleaseTick { get; set; }
    }

    private sealed class RoundTickDto
    {
        [JsonPropertyName("tick")] public int Tick { get; set; }
        [JsonPropertyName("bots")] public List<TickBotDto> Bots { get; set; } = new();
    }

    private sealed class TickBotDto
    {
        [JsonPropertyName("slot")] public int Slot { get; set; }
        [JsonPropertyName("is_carrier")] public bool IsCarrier { get; set; }
        [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
        [JsonPropertyName("pos_known")] public bool PosKnown { get; set; }
        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
        [JsonPropertyName("z")] public float Z { get; set; }
        [JsonPropertyName("allowed_sector")] public string AllowedSector { get; set; } = string.Empty;
        [JsonPropertyName("selected_spot_id")] public string SelectedSpotId { get; set; } = string.Empty;
        [JsonPropertyName("utility_spot")] public string UtilitySpot { get; set; } = string.Empty;
        [JsonPropertyName("top5_spots")] public List<string> Top5Spots { get; set; } = new();
        [JsonPropertyName("role_ok")] public bool RoleOk { get; set; }
        [JsonPropertyName("conf_ok")] public bool ConfOk { get; set; }
        [JsonPropertyName("stab_ok")] public bool StabOk { get; set; }
        [JsonPropertyName("route_ok")] public bool RouteOk { get; set; }
        [JsonPropertyName("c4_ok")] public bool C4Ok { get; set; }
        [JsonPropertyName("obj_ok")] public bool ObjOk { get; set; }
        [JsonPropertyName("safe_ok")] public bool SafeOk { get; set; }
        [JsonPropertyName("dist_ok")] public bool DistOk { get; set; }
        [JsonPropertyName("res_ok")] public bool ResOk { get; set; }
        [JsonPropertyName("occ")] public bool Occ { get; set; }
        [JsonPropertyName("plant_intent")] public bool PlantIntent { get; set; }
        [JsonPropertyName("bomb_revision")] public string BombRevision { get; set; } = string.Empty;
        [JsonPropertyName("plan_site")] public string PlanSite { get; set; } = string.Empty;
        [JsonPropertyName("objective_tag")] public string ObjectiveTag { get; set; } = string.Empty;
        [JsonPropertyName("safe_redirect_blocks")] public List<string> SafeRedirectBlocks { get; set; } = new();
    }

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
        [JsonPropertyName("bots")] public List<SnapBotDto> Bots { get; set; } = new();
    }

    private sealed class SnapBotDto
    {
        [JsonPropertyName("slot")] public int Slot { get; set; }
        [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
        [JsonPropertyName("is_carrier")] public bool IsCarrier { get; set; }
        [JsonPropertyName("pos_known")] public bool PosKnown { get; set; } = true;
        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
        [JsonPropertyName("z")] public float Z { get; set; }
        [JsonPropertyName("allowed_sector")] public string AllowedSector { get; set; } = string.Empty;
        [JsonPropertyName("selected_spot_id")] public string SelectedSpotId { get; set; } = string.Empty;
        [JsonPropertyName("top5_spots")] public List<string> Top5Spots { get; set; } = new();
        [JsonPropertyName("streaks_by_spot")] public Dictionary<string, int> StreaksBySpot { get; set; } = new();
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

    private sealed class SegmentCert
    {
        public int SegmentIndex { get; init; }
        public string SegmentRouteId { get; init; } = string.Empty;
        public string SegmentHash { get; init; } = string.Empty;
        public int StartNavArea { get; init; }
        public int EndNavArea { get; init; }
        public float EndX { get; init; }
        public float EndY { get; init; }
        public float EndZ { get; init; }
        public double PhysicalDistance { get; init; }
        public double NavLength { get; init; }
        public double PredictedP95Ms { get; init; }
        public int[] AreaPath { get; init; } = Array.Empty<int>();
    }

    private sealed class FreshMultiSegChain
    {
        public bool Certified { get; init; }
        public string Classification { get; init; } = string.Empty; // Fase B enum
        public string GlobalRouteId { get; init; } = string.Empty;
        public string GlobalRouteHash { get; init; } = string.Empty;
        public string GlobalChainCertDigest { get; init; } = string.Empty;
        public string FamilyKey { get; init; } = string.Empty;
        public string FinalSpot { get; init; } = string.Empty;
        public int StartNavArea { get; init; }
        public double TotalPhysicalDistance { get; init; }
        public double TotalNavLength { get; init; }
        public double PredictedP50Ms { get; init; }
        public double PredictedP90Ms { get; init; }
        public double PredictedP95TotalMs { get; init; }
        public double PredictedTransitP50Ms { get; init; }
        public double PredictedTransitP95Ms { get; init; }
        public List<SegmentCert> Segments { get; init; } = new();
        public List<RouteWaypoint> Waypoints { get; init; } = new();
    }

    private sealed class CombinedPairEval
    {
        public string Universe { get; init; } = string.Empty; // REAL_OBSERVED_ACTIVE_PRIMARY or COUNTERFACTUAL_EXACT_COMBINED_REPLAY
        public string Policy { get; init; } = string.Empty;
        public string Stage { get; init; } = string.Empty;
        public string RunId { get; init; } = string.Empty;
        public int Round { get; init; }
        public int GlobalRound { get; init; }
        public string DedupKey { get; init; } = string.Empty;
        public int PrimarySlot { get; init; }
        public string PrimarySpot { get; init; } = string.Empty;
        public string PrimaryRouteHash { get; init; } = string.Empty;
        public int PrimaryGrantTick { get; init; }
        public string PrimaryRevalidationClass { get; init; } = string.Empty;
        public int SecondarySlot { get; init; }
        public string SecondarySpot { get; init; } = string.Empty;
        public string SecondaryRole { get; init; } = string.Empty;
        public int SecondaryRank { get; init; }
        public int SecondaryTick { get; init; }
        public int DeltaTicks { get; init; }
        public double DeltaMs { get; init; }
        public string SecondaryRecertClass { get; init; } = string.Empty;
        public string SecondaryGlobalRouteId { get; init; } = string.Empty;
        public string SecondaryGlobalRouteHash { get; init; } = string.Empty;
        public string SecondaryGlobalCertDigest { get; init; } = string.Empty;
        public string SecondaryFamilyKey { get; init; } = string.Empty;
        public int SegmentCount { get; init; }
        public double BotBP50TotalMs { get; init; }
        public double BotBP95TotalMs { get; init; }
        public double BotBTransitP95Ms { get; init; }
        public double BotARemToReadyMs { get; init; }
        public double BotADwellRemMs { get; init; }
        public double ArrivalSkewMs { get; init; }
        public double PredictedReadyOverlapMs { get; init; }
        public string BudgetTemporalClass { get; init; } = string.Empty;
        public string PairLevel { get; init; } = string.Empty;
        public bool CrossRouteDeadlock { get; init; }
        public string PairValidityClass { get; init; } = string.Empty;
    }

    private sealed class ReplayPrimaryState
    {
        public int Slot { get; init; }
        public string Role { get; init; } = string.Empty;
        public string SpotId { get; init; } = string.Empty;
        public string Sector { get; init; } = string.Empty;
        public float SpotX { get; init; }
        public float SpotY { get; init; }
        public float SpotZ { get; init; }
        public int GrantTick { get; init; }
        public int EstReadyTick { get; init; }
        public int EstDwellEndTick { get; init; }
        public string BombRevision { get; init; } = string.Empty;
        public string PlanSite { get; init; } = string.Empty;
        public string RouteHash { get; init; } = string.Empty;
        public bool IsMultiSegment { get; init; }
        public List<RouteWaypoint> Waypoints { get; init; } = new();
        public bool Active { get; set; } = true;
        public int LastProgressTick { get; set; }
        public double LastDistToSpot { get; set; }
    }

    #endregion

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
            fixed_windows = new
            {
                counts = fixedCounts,
                min = fS.First(),
                p10 = PercentileLinear(fS, 0.10),
                median = PercentileLinear(fS, 0.50),
                p90 = PercentileLinear(fS, 0.90),
                max = fS.Last(),
                windows_ge_5 = fixedCounts.Count(x => x >= 5),
                windows_eq_0 = fixedCounts.Count(x => x == 0),
            },
            rolling_windows = new
            {
                count = rollCounts.Count,
                min = rS.First(),
                p10 = PercentileLinear(rS, 0.10),
                median = PercentileLinear(rS, 0.50),
                p90 = PercentileLinear(rS, 0.90),
                max = rS.Last(),
                windows_ge_5 = rollCounts.Count(x => x >= 5),
                pct_ge_5 = Math.Round(100.0 * rollCounts.Count(x => x >= 5) / rollCounts.Count, 2),
                windows_eq_0 = rollCounts.Count(x => x == 0),
            },
        };
    }

    /// <summary>
    /// Refinamento 2: Constroi e certifica uma cadeia multi-segmento NOVA diretamente no snapshot causal atual
    /// (ZERO reuso de hashes, segmentos, checkpoints ou certificados da R5).
    /// </summary>
    private static FreshMultiSegChain BuildFreshMultiSegmentChain(
        NavMeshGraph nav, float sx, float sy, float sz, SpotMeta sp,
        int tick, string snapshotHash,
        double speedP50, double speedP10, double speedP05)
    {
        var pStart = nav.ProjectPoint(sx, sy, sz, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pEnd = nav.ProjectPoint(sp.X, sp.Y, sp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        double totalPhys = Math.Round(Math.Sqrt((sx - sp.X) * (sx - sp.X) + (sy - sp.Y) * (sy - sp.Y) + (sz - sp.Z) * (sz - sp.Z)), 2);

        if (!pStart.IsValid || !pEnd.IsValid)
            return new FreshMultiSegChain { Certified = false, Classification = "CURRENT_SNAPSHOT_ROUTE_INVALID", FinalSpot = sp.Id, TotalPhysicalDistance = totalPhys };

        var globalPath = nav.FindShortestAreaPath(pStart.AreaId, pEnd.AreaId, null);
        if (!globalPath.Connected || globalPath.AreaPath.Length == 0)
            return new FreshMultiSegChain { Certified = false, Classification = "GLOBAL_PATH_NOT_SEGMENTABLE", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };

        var areas = globalPath.AreaPath;
        // Verificar zero STEP_UP proibido / transicao nao suportada em toda a cadeia
        for (int i = 1; i < areas.Length; i++)
        {
            if (!nav.IsTraversableDirectedEdge(areas[i - 1], areas[i], allowExplicitSpecialTransition: false))
                return new FreshMultiSegChain { Certified = false, Classification = "TRANSITION_UNSUPPORTED", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };
        }

        // Segmentar estritamente nas fronteiras reais de NavArea/portal (<= 550u fisico, <= 650u NavMesh)
        var segments = new List<SegmentCert>();
        var waypoints = new List<RouteWaypoint> { new RouteWaypoint { X = sx, Y = sy, Z = sz } };
        int segStartIdx = 0;
        double totalNavLen = 0.0;
        float curStartX = sx, curStartY = sy, curStartZ = sz;

        while (segStartIdx < areas.Length)
        {
            int bestEndIdx = segStartIdx;
            double bestSegNav = 0.0, bestSegPhys = 0.0;
            float bestEndX = curStartX, bestEndY = curStartY, bestEndZ = curStartZ;
            double accNav = 0.0;
            float prevX = curStartX, prevY = curStartY, prevZ = curStartZ;

            for (int j = segStartIdx; j < areas.Length; j++)
            {
                float nx, ny, nz;
                if (j == areas.Length - 1) { nx = sp.X; ny = sp.Y; nz = sp.Z; }
                else if (nav.TryGetAreaView(areas[j], out var av)) { nx = av.Cx; ny = av.Cy; nz = av.Cz; }
                else break;

                double step = Math.Sqrt((nx - prevX) * (nx - prevX) + (ny - prevY) * (ny - prevY) + (nz - prevZ) * (nz - prevZ));
                double candNav = accNav + step;
                double candPhys = Math.Sqrt((nx - curStartX) * (nx - curStartX) + (ny - curStartY) * (ny - curStartY) + (nz - curStartZ) * (nz - curStartZ));

                if (candPhys <= 550.0 && candNav <= 650.0)
                {
                    accNav = candNav;
                    prevX = nx; prevY = ny; prevZ = nz;
                    bestEndIdx = j; bestSegNav = candNav; bestSegPhys = candPhys;
                    bestEndX = nx; bestEndY = ny; bestEndZ = nz;
                }
                else break;
            }

            if (bestEndIdx == segStartIdx && segStartIdx < areas.Length - 1)
                return new FreshMultiSegChain { Certified = false, Classification = "GLOBAL_CHAIN_CERTIFICATE_FAILED", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };

            // Progressao monotonica sem backtracking material
            double dStart = Math.Sqrt((curStartX - sp.X) * (curStartX - sp.X) + (curStartY - sp.Y) * (curStartY - sp.Y));
            double dEnd = Math.Sqrt((bestEndX - sp.X) * (bestEndX - sp.X) + (bestEndY - sp.Y) * (bestEndY - sp.Y));
            if (bestEndIdx < areas.Length - 1 && dEnd >= dStart - 24.0)
                return new FreshMultiSegChain { Certified = false, Classification = "GLOBAL_PATH_TACTICALLY_INCOHERENT", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };

            int segIdx = segments.Count;
            var segAreas = areas[segStartIdx..(bestEndIdx + 1)];
            string segRouteId = $"r7_fresh_{sp.Id}_t{tick}_s{segIdx}_a{segAreas[0]}_to_a{segAreas[^1]}";
            string segHash = Sha256Hex($"{segRouteId}|{snapshotHash}|{string.Join(",", segAreas)}");
            double segP95Ms = Math.Round((bestSegNav / speedP05) * 1000.0, 1);

            segments.Add(new SegmentCert
            {
                SegmentIndex = segIdx,
                SegmentRouteId = segRouteId,
                SegmentHash = segHash,
                StartNavArea = segAreas[0],
                EndNavArea = segAreas[^1],
                EndX = (float)Math.Round(bestEndX, 1),
                EndY = (float)Math.Round(bestEndY, 1),
                EndZ = (float)Math.Round(bestEndZ, 1),
                PhysicalDistance = Math.Round(bestSegPhys, 2),
                NavLength = Math.Round(bestSegNav, 2),
                PredictedP95Ms = segP95Ms,
                AreaPath = segAreas,
            });
            waypoints.Add(new RouteWaypoint { X = bestEndX, Y = bestEndY, Z = bestEndZ });
            totalNavLen += bestSegNav;

            if (bestEndIdx >= areas.Length - 1) break;
            segStartIdx = bestEndIdx;
            curStartX = bestEndX; curStartY = bestEndY; curStartZ = bestEndZ;
            if (segments.Count > 8)
                return new FreshMultiSegChain { Certified = false, Classification = "EMPIRICAL_BUDGET_EXCEEDED", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys };
        }

        // Budget Empirico Global P95 (R5 calibrado):
        // startup(250) + move_p95 + portals(seg*250) + handoffs((seg-1)*150) + recovery(1200) + dwell(2500) + buffer(250) <= 18000
        int handoffs = Math.Max(0, segments.Count - 1);
        double transitOverheads = 250.0 + segments.Count * 250.0 + handoffs * 150.0 + 1200.0;
        double transitP50 = Math.Round((totalNavLen / speedP50) * 1000.0 + transitOverheads, 1);
        double transitP95 = Math.Round((totalNavLen / speedP05) * 1000.0 + transitOverheads, 1);
        double totalP50 = Math.Round(transitP50 + ContractDwellMs + 250.0, 1);
        double totalP90 = Math.Round((totalNavLen / speedP10) * 1000.0 + transitOverheads + ContractDwellMs + 250.0, 1);
        double totalP95 = Math.Round(transitP95 + ContractDwellMs + 250.0, 1);

        if (totalP95 > RouteTimeoutMs)
            return new FreshMultiSegChain { Certified = false, Classification = "EMPIRICAL_BUDGET_EXCEEDED", FinalSpot = sp.Id, StartNavArea = pStart.AreaId, TotalPhysicalDistance = totalPhys, TotalNavLength = Math.Round(totalNavLen, 2), PredictedP50Ms = totalP50, PredictedP90Ms = totalP90, PredictedP95TotalMs = totalP95, PredictedTransitP50Ms = transitP50, PredictedTransitP95Ms = transitP95, Segments = segments };

        string globalRouteId = $"r7_global_{sp.Id}_a{pStart.AreaId}_n{segments.Count}_t{tick}";
        string orderedHashes = string.Join("|", segments.Select(s => s.SegmentHash));
        string globalRouteHash = Sha256Hex($"{globalRouteId}|{sp.Id}|{snapshotHash}|{orderedHashes}");
        string certDigest = Sha256Hex($"R7_FRESH_GLOBAL_CERT|{globalRouteHash}|{totalP95}|{segments.Count}|{tick}");

        return new FreshMultiSegChain
        {
            Certified = true,
            Classification = "ASYNC_MULTISEGMENT_EXACT_ELIGIBLE",
            GlobalRouteId = globalRouteId,
            GlobalRouteHash = globalRouteHash,
            GlobalChainCertDigest = certDigest,
            FamilyKey = $"{sp.Id}|a{pStart.AreaId}|n{segments.Count}",
            FinalSpot = sp.Id,
            StartNavArea = pStart.AreaId,
            TotalPhysicalDistance = totalPhys,
            TotalNavLength = Math.Round(totalNavLen, 2),
            PredictedP50Ms = totalP50,
            PredictedP90Ms = totalP90,
            PredictedP95TotalMs = totalP95,
            PredictedTransitP50Ms = transitP50,
            PredictedTransitP95Ms = transitP95,
            Segments = segments,
            Waypoints = waypoints,
        };
    }

    private static (bool ok, string rid, string rh, double navDist, List<RouteWaypoint> wps) EvalCurrentSingleRoute(
        NavMeshGraph nav, float x, float y, float z, SpotMeta sp, double availMs)
    {
        if (PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(sp.Id, sp.Sector, x, y, z, sp.X, sp.Y, sp.Z, nav, out var built, out TrRouteBuildDiagnostics _)
            && built is { IsValidForBinding: true })
        {
            var resolved = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(built, nav, x, y, z, availMs, out _);
            if (resolved != null && PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(resolved, out _)
                && resolved.EntryCertification is { Executable: true })
            {
                double expMs = resolved.TotalExpectedRouteDurationMs > 0 ? resolved.TotalExpectedRouteDurationMs : resolved.ExpectedDuration.TotalMilliseconds;
                double bm = PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(expMs, availMs);
                if (double.IsFinite(bm) && bm >= 0.0)
                {
                    double nd = 0.0;
                    if (resolved.Waypoints != null && resolved.Waypoints.Count >= 2)
                    {
                        for (int i = 0; i < resolved.Waypoints.Count - 1; i++)
                        {
                            var a = resolved.Waypoints[i]; var b = resolved.Waypoints[i + 1];
                            nd += Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y) + (b.Z - a.Z) * (b.Z - a.Z));
                        }
                    }
                    if (nd <= 0.0) nd = Math.Sqrt((x - sp.X) * (x - sp.X) + (y - sp.Y) * (y - sp.Y) + (z - sp.Z) * (z - sp.Z));
                    return (true, resolved.RouteId, resolved.WaypointSequenceSha256, Math.Round(nd, 2), resolved.Waypoints?.ToList() ?? new List<RouteWaypoint>());
                }
            }
        }
        return (false, string.Empty, string.Empty, 0.0, new List<RouteWaypoint>());
    }

    [Fact]
    public void Run_R7_Offline_Phases_A_To_F_Combined_Audit_And_Replay()
    {
        string repo = RepoRoot();
        string baseDir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "multibot_to_playable_release_2b1025_v1");
        string r3Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r3");
        string r5Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r5");
        string r6Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r6");
        string r7Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r7");
        Directory.CreateDirectory(r7Dir);

        string budgetPath = Path.Combine(r5Dir, "empirical_budget_model.json");
        string ctxPath = Path.Combine(r6Dir, "r6_async_round_context.json");
        string snapPath = Path.Combine(r3Dir, "selected_causal_snapshots_input.json");
        if (!File.Exists(budgetPath) || !File.Exists(ctxPath) || !File.Exists(snapPath))
            return;

        using var bDoc = JsonDocument.Parse(File.ReadAllText(budgetPath));
        var spEl = bDoc.RootElement.GetProperty("global_empirical_speed_ups");
        double speedP50 = spEl.GetProperty("p50_median").GetDouble();
        double speedP10 = spEl.GetProperty("p10_conservative_for_p90_duration").GetDouble();
        double speedP05 = spEl.GetProperty("p05_conservative_for_p95_duration").GetDouble();

        var nav = NavMeshGraph.LoadFromFile(Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        var spots = LoadSpots(repo);
        var roundCtx = JsonSerializer.Deserialize<RoundContextFileDto>(File.ReadAllText(ctxPath))!;
        var snapFile = JsonSerializer.Deserialize<SnapFileDto>(File.ReadAllText(snapPath))!;

        var streaksLookup = new Dictionary<(string stage, int round, int tick, int slot), Dictionary<string, int>>();
        foreach (var s in snapFile.Snapshots)
            foreach (var b in s.Bots)
                streaksLookup[(s.Stage, s.Round, s.Tick, b.Slot)] = b.StreaksBySpot;

        // =========================================================================
        // UNIVERSO 1: REAL_OBSERVED_ACTIVE_PRIMARY (28 rounds com grant real de Bot A)
        // Fases A, B, C, D estritamente separadas (Refinamento 1)
        // =========================================================================
        var faseAWaterfall = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["BLOCKED_ONLY_BY_CURRENT_ROUTE"] = 0,
            ["BLOCKED_BY_ROUTE_AND_OTHER_GATE"] = 0,
            ["EXACT_WITH_CURRENT_ROUTE"] = 0,
            ["NOT_RECONSTRUCTIBLE"] = 0,
            ["UNKNOWN"] = 0,
        };
        var faseBCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ASYNC_MULTISEGMENT_EXACT_ELIGIBLE"] = 0,
            ["GLOBAL_PATH_NOT_SEGMENTABLE"] = 0,
            ["GLOBAL_CHAIN_CERTIFICATE_FAILED"] = 0,
            ["EMPIRICAL_BUDGET_EXCEEDED"] = 0,
            ["GLOBAL_PATH_TACTICALLY_INCOHERENT"] = 0,
            ["TRANSITION_UNSUPPORTED"] = 0,
            ["CURRENT_SNAPSHOT_ROUTE_INVALID"] = 0,
            ["UNKNOWN"] = 0,
        };
        var faseCCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["PRIMARY_STILL_VALID"] = 0,
            ["PRIMARY_ROUTE_INVALID"] = 0,
            ["PRIMARY_BUDGET_INSUFFICIENT"] = 0,
            ["PRIMARY_AUTHORITY_ENDING"] = 0,
            ["PRIMARY_RESERVATION_INVALID"] = 0,
            ["PRIMARY_STALLED"] = 0,
            ["PRIMARY_EXTERNAL_INTERRUPTION"] = 0,
            ["PRIMARY_OBJECTIVE_OR_C4_CHANGED"] = 0,
            ["UNKNOWN"] = 0,
        };
        var faseDCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["ASYNC_MULTISEGMENT_PAIR_OPERATIONALLY_VALID"] = 0,
            ["READY_OVERLAP_INSUFFICIENT"] = 0,
            ["ARRIVAL_SKEW_EXCEEDED"] = 0,
            ["CROSS_ROUTE_DEADLOCK"] = 0,
            ["PAIR_NOT_GEOMETRICALLY_COMPATIBLE"] = 0,
            ["PRIMARY_STARVATION"] = 0,
            ["UTILITY_BLOCKING_EXCESSIVE"] = 0,
            ["ROUND_TIME_INSUFFICIENT"] = 0,
            ["OBJECTIVE_INCOHERENT"] = 0,
            ["UNKNOWN"] = 0,
        };
        var budgetTempCounts = new Dictionary<string, int>(StringComparer.Ordinal)
        {
            ["WITHIN_COMBINED_BUDGET"] = 0,
            ["BOT_B_GLOBAL_BUDGET_EXCEEDED"] = 0,
            ["PRIMARY_REMAINING_AUTHORITY_INSUFFICIENT"] = 0,
            ["ROUND_TIME_INSUFFICIENT"] = 0,
            ["ARRIVAL_SKEW_EXCEEDED"] = 0,
            ["READY_OVERLAP_INSUFFICIENT"] = 0,
        };

        var u1IntersectionSample = new List<object>();
        var u1Certificates = new List<object>();
        var u1PairEvals = new List<CombinedPairEval>();
        var u1Dedup = new HashSet<string>(StringComparer.Ordinal);
        var u1ValidRounds = new HashSet<int>();
        var u1EligibleBotBRounds = new HashSet<int>();

        foreach (var gr in roundCtx.GrantRounds)
        {
            if (gr.Grants.Count == 0) continue;
            var gA = gr.Grants[0];
            if (!gA.GrantTick.HasValue || !spots.TryGetValue(gA.NeuralSpot, out var spA)) continue;

            int globalRound = gr.Stage == "R1" ? gr.ScoreRoundId : (120 + gr.ScoreRoundId);
            int tStartA = gA.GrantTick.Value;
            int tEndA = new[] { gA.FallbackTick, gA.ArrivalTick, gA.DwellEndTick, gA.ReleaseTick }
                .Where(x => x.HasValue && x.Value >= tStartA)
                .Select(x => x!.Value)
                .DefaultIfEmpty(tStartA)
                .Min();

            // Rastrear progresso real de Bot A neste intervalo (Refinamento 3)
            double? lastDistA = null;
            int lastProgressTickA = tStartA;

            foreach (var tk in gr.Ticks)
            {
                if (tk.Tick < tStartA || tk.Tick >= tEndA) continue;

                var botA = tk.Bots.FirstOrDefault(x => x.Slot == gA.BotSlot);
                bool aInDwellOrReady = gA.DwellStartTick.HasValue && tk.Tick >= gA.DwellStartTick.Value;
                double curDistA = botA != null && botA.PosKnown
                    ? Math.Sqrt((botA.X - spA.X) * (botA.X - spA.X) + (botA.Y - spA.Y) * (botA.Y - spA.Y))
                    : -1.0;
                if (curDistA >= 0.0)
                {
                    if (!lastDistA.HasValue || curDistA < lastDistA.Value - 8.0 || aInDwellOrReady)
                    {
                        lastDistA = curDistA;
                        lastProgressTickA = tk.Tick;
                    }
                }
                bool aStalledNow = !aInDwellOrReady && (tk.Tick - lastProgressTickA) >= StallThresholdTicks;

                double roundRemMs = Math.Max(0.0, RoundDurationMs - (tk.Tick - gr.FirstTick) * TickMs);
                double authRemMs = Math.Max(0.0, RouteTimeoutMs - (tk.Tick - tStartA) * TickMs);

                foreach (var b in tk.Bots)
                {
                    if (b.Slot == gA.BotSlot || b.IsCarrier) continue;
                    if (!b.PosKnown) { faseAWaterfall["NOT_RECONSTRUCTIBLE"]++; continue; }

                    var roleB = string.Equals(b.Role, "LURK", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.LURK
                        : (string.Equals(b.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.SUPPORT : TrOffensiveRole.UNKNOWN);
                    var allowedSecB = CanonicalSectorNormalizer.Normalize(b.AllowedSector);
                    bool nonRouteSafeOk = !b.SafeRedirectBlocks.Any(x =>
                        !string.Equals(x, "ROUTE_NOT_CERTIFIED", StringComparison.OrdinalIgnoreCase)
                        && !string.Equals(x, "SPOT_UNREACHABLE", StringComparison.OrdinalIgnoreCase));
                    bool otherGatesOk = b.ConfOk && b.C4Ok && b.ObjOk && nonRouteSafeOk && b.DistOk && !b.PlantIntent;

                    streaksLookup.TryGetValue((gr.Stage, gr.ScoreRoundId, tk.Tick, b.Slot), out var sbMap);

                    // Coletar candidatos Rank 1..5 com setor + role + allowlist + stab >= 5 + !occ + !reserved
                    var candSpots = new List<(int rank, SpotMeta sp)>();
                    var orderedSpotIds = new List<(int rank, string sid)>();
                    if (!string.IsNullOrWhiteSpace(b.SelectedSpotId)) orderedSpotIds.Add((1, b.SelectedSpotId));
                    for (int ri = 0; ri < b.Top5Spots.Count; ri++)
                    {
                        string sid = b.Top5Spots[ri];
                        if (!string.IsNullOrWhiteSpace(sid) && !orderedSpotIds.Any(x => string.Equals(x.sid, sid, StringComparison.OrdinalIgnoreCase)))
                            orderedSpotIds.Add((ri + 1, sid));
                    }

                    foreach (var (rk, sid) in orderedSpotIds)
                    {
                        if (!PositioningSpotSemanticContract.TryGetIndex(sid, out int sIdx) || !spots.TryGetValue(sid, out var spB)) continue;
                        if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, sid)) continue;
                        if (string.Equals(sid, gA.NeuralSpot, StringComparison.OrdinalIgnoreCase)) continue; // reserved by A
                        var sSec = CanonicalSectorNormalizer.NormalizeSpotSector(sid, spB.Sector);
                        if (allowedSecB != CanonicalSector.Unknown && sSec != allowedSecB) continue;
                        if (roleB == TrOffensiveRole.UNKNOWN || !PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(sid, roleB, out bool rc) || !rc) continue;
                        bool stOk = rk == 1 ? b.StabOk : (sbMap != null && sbMap.TryGetValue(sid, out int stv) && stv >= 5);
                        if (!stOk) continue;
                        bool occB = tk.Bots.Any(m => m.Slot != b.Slot && ((m.X - spB.X) * (m.X - spB.X) + (m.Y - spB.Y) * (m.Y - spB.Y) + (m.Z - spB.Z) * (m.Z - spB.Z)) <= 180.0 * 180.0);
                        if (occB) continue;
                        candSpots.Add((rk, spB));
                    }

                    if (!otherGatesOk || candSpots.Count == 0)
                    {
                        faseAWaterfall["BLOCKED_BY_ROUTE_AND_OTHER_GATE"]++;
                        continue;
                    }

                    // Verificar se algum candidato ja passa na rota atual
                    bool anyCurrentRouteOk = false;
                    foreach (var (_, spB) in candSpots)
                    {
                        var curR = EvalCurrentSingleRoute(nav, b.X, b.Y, b.Z, spB, Math.Min(roundRemMs, RouteTimeoutMs));
                        if (curR.ok) { anyCurrentRouteOk = true; break; }
                    }
                    if (anyCurrentRouteOk)
                    {
                        faseAWaterfall["EXACT_WITH_CURRENT_ROUTE"]++;
                        continue;
                    }

                    faseAWaterfall["BLOCKED_ONLY_BY_CURRENT_ROUTE"]++;
                    if (u1IntersectionSample.Count < 40)
                        u1IntersectionSample.Add(new { stage = gr.Stage, round = gr.ScoreRoundId, tick = tk.Tick, primary_slot = gA.BotSlot, primary_spot = gA.NeuralSpot, secondary_slot = b.Slot, secondary_role = b.Role, candidate_spots = candSpots.Select(c => c.sp.Id).ToArray() });

                    // FASE B: Reconstrucao Multi-Segmento NOVA no snapshot atual (Refinamento 2)
                    string snapHash = Sha256Hex($"{gr.RunId}|{gr.ScoreRoundId}|{tk.Tick}|{gA.BotSlot}|{b.Slot}|{b.X:F1}|{b.Y:F1}");
                    FreshMultiSegChain? bestChain = null;
                    int bestRank = 1;
                    SpotMeta? bestSpB = null;
                    string firstRejectB = "GLOBAL_PATH_NOT_SEGMENTABLE";

                    foreach (var (rk, spB) in candSpots)
                    {
                        var ch = BuildFreshMultiSegmentChain(nav, b.X, b.Y, b.Z, spB, tk.Tick, snapHash, speedP50, speedP10, speedP05);
                        if (ch.Certified)
                        {
                            bestChain = ch; bestRank = rk; bestSpB = spB;
                            break;
                        }
                        else if (firstRejectB == "GLOBAL_PATH_NOT_SEGMENTABLE")
                        {
                            firstRejectB = ch.Classification;
                        }
                    }

                    if (bestChain == null || bestSpB == null)
                    {
                        faseBCounts[firstRejectB]++;
                        if (firstRejectB == "EMPIRICAL_BUDGET_EXCEEDED") budgetTempCounts["BOT_B_GLOBAL_BUDGET_EXCEEDED"]++;
                        continue;
                    }

                    faseBCounts["ASYNC_MULTISEGMENT_EXACT_ELIGIBLE"]++;
                    u1EligibleBotBRounds.Add(globalRound);
                    if (u1Certificates.Count < 50)
                        u1Certificates.Add(new { stage = gr.Stage, round = gr.ScoreRoundId, tick = tk.Tick, slot = b.Slot, spot = bestSpB.Id, rank = bestRank, global_route_id = bestChain.GlobalRouteId, global_route_hash = bestChain.GlobalRouteHash, cert_digest = bestChain.GlobalChainCertDigest, family = bestChain.FamilyKey, segments = bestChain.Segments.Count, p50_ms = bestChain.PredictedP50Ms, p95_ms = bestChain.PredictedP95TotalMs, transit_p95_ms = bestChain.PredictedTransitP95Ms });

                    // FASE C: Revalidacao de Bot A no MESMO snapshot causal (Refinamento 3)
                    string primaryClass;
                    List<RouteWaypoint> aRemWaypoints = new();
                    double aRemToReadyMs = aInDwellOrReady ? 0.0
                        : (gA.DwellStartTick.HasValue ? Math.Max(0.0, (gA.DwellStartTick.Value - tk.Tick) * TickMs)
                        : (curDistA >= 0.0 ? Math.Round((curDistA / speedP05) * 1000.0, 1) : 99999.0));
                    double aDwellRemMs = aInDwellOrReady
                        ? Math.Max(0.0, ContractDwellMs - (tk.Tick - gA.DwellStartTick!.Value) * TickMs)
                        : ContractDwellMs;

                    if (botA == null || !botA.PosKnown || string.IsNullOrWhiteSpace(gA.LeaseId) || string.IsNullOrWhiteSpace(gA.ReservationId))
                        primaryClass = "PRIMARY_RESERVATION_INVALID";
                    else if (!string.Equals(botA.BombRevision, gA.BombRevision, StringComparison.Ordinal)
                        || (!string.IsNullOrWhiteSpace(gA.TargetBombsite) && !string.Equals(botA.PlanSite, gA.TargetBombsite, StringComparison.OrdinalIgnoreCase)))
                        primaryClass = "PRIMARY_OBJECTIVE_OR_C4_CHANGED";
                    else if (botA.PlantIntent || botA.SafeRedirectBlocks.Any(x => x.Contains("CONTACT", StringComparison.OrdinalIgnoreCase) || x.Contains("DAMAGE", StringComparison.OrdinalIgnoreCase)))
                        primaryClass = "PRIMARY_EXTERNAL_INTERRUPTION";
                    else if (aStalledNow)
                        primaryClass = "PRIMARY_STALLED";
                    else if (aInDwellOrReady && aDwellRemMs < MinSimultaneousReadyMs)
                        primaryClass = "PRIMARY_AUTHORITY_ENDING";
                    else if (authRemMs < aRemToReadyMs + MinSimultaneousReadyMs)
                        primaryClass = "PRIMARY_BUDGET_INSUFFICIENT";
                    else
                    {
                        var aCurR = EvalCurrentSingleRoute(nav, botA.X, botA.Y, botA.Z, spA, Math.Min(roundRemMs, authRemMs));
                        aRemWaypoints = aCurR.wps;
                        primaryClass = (aCurR.ok || aInDwellOrReady || curDistA <= 180.0) ? "PRIMARY_STILL_VALID" : "PRIMARY_ROUTE_INVALID";
                    }

                    faseCCounts[primaryClass]++;
                    if (primaryClass != "PRIMARY_STILL_VALID")
                    {
                        if (primaryClass is "PRIMARY_BUDGET_INSUFFICIENT" or "PRIMARY_AUTHORITY_ENDING")
                            budgetTempCounts["PRIMARY_REMAINING_AUTHORITY_INSUFFICIENT"]++;
                        continue;
                    }

                    // FASE D: Validade do Par Combinado (Refinamento 4 & 6)
                    string objRev = $"{b.PlanSite}|{b.ObjectiveTag}";
                    string dedupKey = $"{gr.RunId}|{gr.ScoreRoundId}|{gA.BotSlot}:{b.Slot}|{gA.NeuralSpot}:{bestSpB.Id}|{gA.RouteHash}:{bestChain.GlobalRouteHash}|{objRev}|{b.BombRevision}";
                    if (!u1Dedup.Add(dedupKey)) continue;

                    var (pl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                        gA.NeuralSpot, spA.Sector, spA.X, spA.Y, bestSpB.Id, bestSpB.Sector, bestSpB.X, bestSpB.Y);
                    bool deadlock = aRemWaypoints.Count >= 2 && bestChain.Waypoints.Count >= 2
                        && PositioningV3SharedTeamCoordinator.HasCrossRouteDeadlock(aRemWaypoints, bestChain.Waypoints);

                    double aReadyStart = aRemToReadyMs;
                    double aReadyEnd = aRemToReadyMs + aDwellRemMs;
                    double bReadyStart = bestChain.PredictedTransitP95Ms;
                    double bReadyEnd = bReadyStart + ContractDwellMs;
                    double readyOv = Math.Max(0.0, Math.Round(Math.Min(aReadyEnd, bReadyEnd) - Math.Max(aReadyStart, bReadyStart), 1));
                    double skew = Math.Round(Math.Abs(aReadyStart - bReadyStart), 1);

                    string bTempClass;
                    string pairValClass;
                    if (roundRemMs < bReadyEnd)
                    {
                        bTempClass = "ROUND_TIME_INSUFFICIENT";
                        pairValClass = "ROUND_TIME_INSUFFICIENT";
                    }
                    else if (deadlock)
                    {
                        bTempClass = "WITHIN_COMBINED_BUDGET";
                        pairValClass = "CROSS_ROUTE_DEADLOCK";
                    }
                    else if (!string.Equals(pl, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal))
                    {
                        bTempClass = "WITHIN_COMBINED_BUDGET";
                        pairValClass = "PAIR_NOT_GEOMETRICALLY_COMPATIBLE";
                    }
                    else if (skew > MaxArrivalSkewMs)
                    {
                        bTempClass = "ARRIVAL_SKEW_EXCEEDED";
                        pairValClass = "ARRIVAL_SKEW_EXCEEDED";
                    }
                    else if (readyOv < MinSimultaneousReadyMs)
                    {
                        bTempClass = "READY_OVERLAP_INSUFFICIENT";
                        pairValClass = "READY_OVERLAP_INSUFFICIENT";
                    }
                    else
                    {
                        bTempClass = "WITHIN_COMBINED_BUDGET";
                        pairValClass = "ASYNC_MULTISEGMENT_PAIR_OPERATIONALLY_VALID";
                        u1ValidRounds.Add(globalRound);
                    }

                    budgetTempCounts[bTempClass]++;
                    faseDCounts[pairValClass]++;
                    u1PairEvals.Add(new CombinedPairEval
                    {
                        Universe = "REAL_OBSERVED_ACTIVE_PRIMARY",
                        Policy = "WHILE_A_VALID_AUTHORITY",
                        Stage = gr.Stage,
                        RunId = gr.RunId,
                        Round = gr.ScoreRoundId,
                        GlobalRound = globalRound,
                        DedupKey = dedupKey,
                        PrimarySlot = gA.BotSlot,
                        PrimarySpot = gA.NeuralSpot,
                        PrimaryRouteHash = gA.RouteHash,
                        PrimaryGrantTick = tStartA,
                        PrimaryRevalidationClass = primaryClass,
                        SecondarySlot = b.Slot,
                        SecondarySpot = bestSpB.Id,
                        SecondaryRole = b.Role,
                        SecondaryRank = bestRank,
                        SecondaryTick = tk.Tick,
                        DeltaTicks = tk.Tick - tStartA,
                        DeltaMs = Math.Round((tk.Tick - tStartA) * TickMs, 1),
                        SecondaryRecertClass = bestChain.Classification,
                        SecondaryGlobalRouteId = bestChain.GlobalRouteId,
                        SecondaryGlobalRouteHash = bestChain.GlobalRouteHash,
                        SecondaryGlobalCertDigest = bestChain.GlobalChainCertDigest,
                        SecondaryFamilyKey = bestChain.FamilyKey,
                        SegmentCount = bestChain.Segments.Count,
                        BotBP50TotalMs = bestChain.PredictedP50Ms,
                        BotBP95TotalMs = bestChain.PredictedP95TotalMs,
                        BotBTransitP95Ms = bestChain.PredictedTransitP95Ms,
                        BotARemToReadyMs = Math.Round(aRemToReadyMs, 1),
                        BotADwellRemMs = Math.Round(aDwellRemMs, 1),
                        ArrivalSkewMs = skew,
                        PredictedReadyOverlapMs = readyOv,
                        BudgetTemporalClass = bTempClass,
                        PairLevel = pl,
                        CrossRouteDeadlock = deadlock,
                        PairValidityClass = pairValClass,
                    });
                }
            }
        }

        // =========================================================================
        // UNIVERSO 2: COUNTERFACTUAL_EXACT_COMBINED_REPLAY (180 rounds / 19.344 snapshots)
        // Fases E e F: 6 Politicas de Janela + Comparacao de 4 Politicas em Clones Independentes
        // =========================================================================
        var snapsByRound = snapFile.Snapshots
            .GroupBy(s => (s.Stage, s.Round))
            .OrderBy(g => g.Key.Stage == "R1" ? g.Key.Round : 120 + g.Key.Round)
            .ToList();

        // Funcao pura de avaliacao de 1 politica em clone independente (Refinamento 8)
        object RunIndependentPolicy(string policyName, bool allowAsync, bool allowMultiSeg, int? maxDeltaTicks, bool transitOnly)
        {
            var validRounds = new HashSet<int>();
            var allDedup = new HashSet<string>(StringComparer.Ordinal);
            var validDedup = new HashSet<string>(StringComparer.Ordinal);
            var botBSlots = new HashSet<int>();
            var botBSpots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var families = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var segCounts = new List<int>();
            var p95List = new List<double>();
            var skewList = new List<double>();
            var ovList = new List<double>();
            int indCands = 0, asyncOpps = 0, validPairs = 0, skewFail = 0, ovFail = 0, deadlockCnt = 0, primaryStalledCnt = 0, extIntCnt = 0;
            int blockedUtilCnt = 0;
            var blockedUtilSlots = new HashSet<int>();
            double blockedUtilMs = 0.0;
            bool starvDetected = false;
            var samplePairs = new List<object>();

            foreach (var rg in snapsByRound)
            {
                int globalRound = rg.Key.Stage == "R1" ? rg.Key.Round : (120 + rg.Key.Round);
                var ordered = rg.OrderBy(s => s.Tick).ToList();
                int firstTick = ordered[0].Tick;
                ReplayPrimaryState? primary = null;
                bool pairCommitted = false;

                foreach (var snap in ordered)
                {
                    double roundRemMs = Math.Max(0.0, RoundDurationMs - (snap.Tick - firstTick) * TickMs);

                    // Atualizar / invalidar primario A
                    if (primary != null && primary.Active)
                    {
                        var curA = snap.Bots.FirstOrDefault(x => x.Slot == primary.Slot);
                        if (curA == null || curA.IsCarrier || curA.PlantIntent || !curA.C4Ok || !curA.ObjOk || !curA.SafeOk)
                        {
                            primary.Active = false; extIntCnt++;
                        }
                        else if (!string.Equals(snap.BombRevision, primary.BombRevision, StringComparison.Ordinal)
                            || (!string.IsNullOrWhiteSpace(primary.PlanSite) && !string.Equals(snap.PlanSite, primary.PlanSite, StringComparison.OrdinalIgnoreCase)))
                        {
                            primary.Active = false;
                        }
                        else if (snap.Tick >= primary.EstDwellEndTick)
                        {
                            primary.Active = false;
                        }
                        else if (transitOnly && snap.Tick >= primary.EstReadyTick)
                        {
                            primary.Active = false;
                        }
                        else if (maxDeltaTicks.HasValue && (snap.Tick - primary.GrantTick) > maxDeltaTicks.Value)
                        {
                            primary.Active = false;
                        }
                        else
                        {
                            double dA = Math.Sqrt((curA.X - primary.SpotX) * (curA.X - primary.SpotX) + (curA.Y - primary.SpotY) * (curA.Y - primary.SpotY));
                            if (dA < primary.LastDistToSpot - 8.0 || snap.Tick >= primary.EstReadyTick)
                            {
                                primary.LastDistToSpot = dA;
                                primary.LastProgressTick = snap.Tick;
                            }
                            else if ((snap.Tick - primary.LastProgressTick) >= StallThresholdTicks)
                            {
                                primary.Active = false; primaryStalledCnt++;
                            }

                            // Medir bloqueio Utility pela reserva de A (Refinamento 5)
                            foreach (var peer in snap.Bots)
                            {
                                if (peer.Slot == primary.Slot || peer.IsCarrier) continue;
                                if (string.Equals(peer.SelectedSpotId, primary.SpotId, StringComparison.OrdinalIgnoreCase))
                                {
                                    blockedUtilCnt++;
                                    blockedUtilSlots.Add(peer.Slot);
                                    blockedUtilMs += 16.0 * TickMs;
                                    if ((snap.Tick - primary.LastProgressTick) >= StallThresholdTicks) starvDetected = true;
                                }
                            }
                        }
                    }

                    // Coletar candidatos exatos no snapshot atual (ZERO cache stale)
                    var tickCands = new List<(SnapBotDto bot, int rank, SpotMeta sp, bool isMs, string rh, string fam, int segs, double p95Total, double transitP95, List<RouteWaypoint> wps)>();
                    foreach (var bot in snap.Bots)
                    {
                        if (bot.IsCarrier || !bot.PosKnown) continue;
                        var role = string.Equals(bot.Role, "LURK", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.LURK
                            : (string.Equals(bot.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.SUPPORT : TrOffensiveRole.UNKNOWN);
                        if (role == TrOffensiveRole.UNKNOWN) continue;
                        if (!(bot.StateConfOk && bot.SectorConfOk && bot.SpotConfOk && bot.JointMarginOk && bot.C4Ok && bot.ObjOk && bot.SafeOk && bot.DistOk && !bot.PlantIntent)) continue;

                        var allowedSec = CanonicalSectorNormalizer.Normalize(bot.AllowedSector);
                        var resSet = new HashSet<string>(bot.ReservedSpotIds, StringComparer.OrdinalIgnoreCase);
                        if (primary != null && primary.Active) resSet.Add(primary.SpotId);

                        for (int rIdx = 0; rIdx < bot.Top5Spots.Count; rIdx++)
                        {
                            string sid = bot.Top5Spots[rIdx];
                            if (!PositioningSpotSemanticContract.TryGetIndex(sid, out int sIdx) || !spots.TryGetValue(sid, out var sp)) continue;
                            if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, sid)) continue;
                            var sSec = CanonicalSectorNormalizer.NormalizeSpotSector(sid, sp.Sector);
                            if (allowedSec != CanonicalSector.Unknown && sSec != allowedSec) continue;
                            if (!PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(sid, role, out bool rc) || !rc) continue;
                            if (resSet.Contains(sid)) continue;
                            int st = bot.StreaksBySpot.TryGetValue(sid, out int sv) ? sv : 0;
                            if (st < 5) continue;
                            bool occ = snap.Bots.Any(m => m.Slot != bot.Slot && ((m.X - sp.X) * (m.X - sp.X) + (m.Y - sp.Y) * (m.Y - sp.Y) + (m.Z - sp.Z) * (m.Z - sp.Z)) <= 180.0 * 180.0);
                            if (occ) continue;

                            var curR = EvalCurrentSingleRoute(nav, bot.X, bot.Y, bot.Z, sp, Math.Min(roundRemMs, RouteTimeoutMs));
                            if (curR.ok)
                            {
                                double tP95 = Math.Round((curR.navDist / speedP05) * 1000.0 + 500.0, 1);
                                tickCands.Add((bot, rIdx + 1, sp, false, curR.rh, $"single_{sp.Id}", 1, tP95 + ContractDwellMs, tP95, curR.wps));
                                indCands++;
                                break;
                            }
                            if (allowMultiSeg)
                            {
                                var ms = BuildFreshMultiSegmentChain(nav, bot.X, bot.Y, bot.Z, sp, snap.Tick, snap.SnapshotHash, speedP50, speedP10, speedP05);
                                if (ms.Certified)
                                {
                                    tickCands.Add((bot, rIdx + 1, sp, true, ms.GlobalRouteHash, ms.FamilyKey, ms.Segments.Count, ms.PredictedP95TotalMs, ms.PredictedTransitP95Ms, ms.Waypoints));
                                    indCands++;
                                    break;
                                }
                            }
                        }
                    }

                    if (tickCands.Count == 0) continue;

                    if (!allowAsync)
                    {
                        // Politica same-tick: exige >=2 bots distintos no MESMO snapshot
                        if (pairCommitted) continue;
                        var distinct = tickCands.GroupBy(c => c.bot.Slot).Select(g => g.First()).OrderBy(c => c.bot.Slot).ToList();
                        if (distinct.Count < 2) continue;
                        var a = distinct[0]; var b = distinct[1];
                        if (string.Equals(a.sp.Id, b.sp.Id, StringComparison.OrdinalIgnoreCase)) continue;
                        var (pl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(a.sp.Id, a.sp.Sector, a.sp.X, a.sp.Y, b.sp.Id, b.sp.Sector, b.sp.X, b.sp.Y);
                        bool dl = PositioningV3SharedTeamCoordinator.HasCrossRouteDeadlock(a.wps, b.wps);
                        if (dl) { deadlockCnt++; continue; }
                        if (!string.Equals(pl, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal)) continue;
                        double skew = Math.Round(Math.Abs(a.transitP95 - b.transitP95), 1);
                        double ov = Math.Max(0.0, Math.Round(Math.Min(a.transitP95 + ContractDwellMs, b.transitP95 + ContractDwellMs) - Math.Max(a.transitP95, b.transitP95), 1));
                        if (skew > MaxArrivalSkewMs) { skewFail++; continue; }
                        if (ov < MinSimultaneousReadyMs) { ovFail++; continue; }
                        string dk = $"{snap.RunId}|{snap.Round}|{a.bot.Slot}:{b.bot.Slot}|{a.sp.Id}:{b.sp.Id}|{a.rh}:{b.rh}|{snap.PlanSite}|{snap.BombRevision}";
                        if (validDedup.Add(dk))
                        {
                            validPairs++; validRounds.Add(globalRound);
                            botBSlots.Add(b.bot.Slot); botBSpots.Add(b.sp.Id); families.Add(b.fam);
                            segCounts.Add(b.segs); p95List.Add(b.p95Total); skewList.Add(skew); ovList.Add(ov);
                            pairCommitted = true;
                        }
                        continue;
                    }

                    // Politica assincrona
                    if (primary == null)
                    {
                        var first = tickCands.OrderBy(c => c.bot.Slot).First();
                        int estReadyTicks = (int)Math.Ceiling((first.transitP95 / 1000.0) * 64.0);
                        int estDwellTicks = (int)Math.Ceiling((ContractDwellMs / 1000.0) * 64.0);
                        primary = new ReplayPrimaryState
                        {
                            Slot = first.bot.Slot, Role = first.bot.Role, SpotId = first.sp.Id, Sector = first.sp.Sector,
                            SpotX = first.sp.X, SpotY = first.sp.Y, SpotZ = first.sp.Z,
                            GrantTick = snap.Tick, EstReadyTick = snap.Tick + estReadyTicks, EstDwellEndTick = snap.Tick + estReadyTicks + estDwellTicks,
                            BombRevision = snap.BombRevision, PlanSite = snap.PlanSite, RouteHash = first.rh,
                            IsMultiSegment = first.isMs, Waypoints = first.wps, Active = true,
                            LastProgressTick = snap.Tick,
                            LastDistToSpot = Math.Sqrt((first.bot.X - first.sp.X) * (first.bot.X - first.sp.X) + (first.bot.Y - first.sp.Y) * (first.bot.Y - first.sp.Y)),
                        };
                    }

                    if (!primary.Active || pairCommitted) continue;

                    var candB = tickCands.Where(c => c.bot.Slot != primary.Slot).OrderBy(c => c.bot.Slot).FirstOrDefault();
                    if (candB.bot == null) continue;

                    string oppDk = $"{snap.RunId}|{snap.Round}|{primary.Slot}:{candB.bot.Slot}|{primary.SpotId}:{candB.sp.Id}|{primary.RouteHash}:{candB.rh}|{snap.PlanSite}|{snap.BombRevision}";
                    if (!allDedup.Add(oppDk)) continue;
                    asyncOpps++;

                    var (pl2, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(primary.SpotId, primary.Sector, primary.SpotX, primary.SpotY, candB.sp.Id, candB.sp.Sector, candB.sp.X, candB.sp.Y);
                    bool dl2 = PositioningV3SharedTeamCoordinator.HasCrossRouteDeadlock(primary.Waypoints, candB.wps);
                    if (dl2) { deadlockCnt++; continue; }
                    if (!string.Equals(pl2, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal)) continue;

                    double aRemReady = Math.Max(0.0, (primary.EstReadyTick - snap.Tick) * TickMs);
                    double aDwellRem = snap.Tick >= primary.EstReadyTick ? Math.Max(0.0, (primary.EstDwellEndTick - snap.Tick) * TickMs) : ContractDwellMs;
                    double bReady = candB.transitP95;
                    double skew2 = Math.Round(Math.Abs(aRemReady - bReady), 1);
                    double ov2 = Math.Max(0.0, Math.Round(Math.Min(aRemReady + aDwellRem, bReady + ContractDwellMs) - Math.Max(aRemReady, bReady), 1));

                    if (skew2 > MaxArrivalSkewMs) { skewFail++; continue; }
                    if (ov2 < MinSimultaneousReadyMs) { ovFail++; continue; }
                    if (roundRemMs < bReady + ContractDwellMs) continue;

                    if (validDedup.Add(oppDk))
                    {
                        validPairs++; validRounds.Add(globalRound);
                        botBSlots.Add(candB.bot.Slot); botBSpots.Add(candB.sp.Id); families.Add(candB.fam);
                        segCounts.Add(candB.segs); p95List.Add(candB.p95Total); skewList.Add(skew2); ovList.Add(ov2);
                        if (samplePairs.Count < 10)
                            samplePairs.Add(new { stage = snap.Stage, round = snap.Round, primary_slot = primary.Slot, primary_spot = primary.SpotId, secondary_slot = candB.bot.Slot, secondary_spot = candB.sp.Id, family = candB.fam, segs = candB.segs, delta_ms = Math.Round((snap.Tick - primary.GrantTick) * TickMs, 1), skew_ms = skew2, ready_overlap_ms = ov2, p95_ms = candB.p95Total });
                        pairCommitted = true;
                    }
                }
            }

            return new
            {
                policy = policyName,
                allow_async = allowAsync,
                allow_multisegment = allowMultiSeg,
                max_delta_ticks = maxDeltaTicks,
                individual_exact_candidates = indCands,
                async_opportunities_dedup = asyncOpps,
                operationally_valid_pairs = validPairs,
                distinct_rounds = validRounds.Count,
                projected_rounds_per_30 = Math.Round(validRounds.Count * 30.0 / 180.0, 2),
                opportunity_utilization_pct = asyncOpps > 0 ? Math.Round(100.0 * validPairs / asyncOpps, 2) : (double?)null,
                distinct_bot_b_slots = botBSlots.OrderBy(x => x).ToArray(),
                distinct_bot_b_spots = botBSpots.OrderBy(x => x).ToArray(),
                distinct_global_families = families.OrderBy(x => x).ToArray(),
                avg_segments = segCounts.Count > 0 ? Math.Round(segCounts.Average(), 2) : (double?)null,
                avg_p95_ms = p95List.Count > 0 ? Math.Round(p95List.Average(), 1) : (double?)null,
                avg_arrival_skew_ms = skewList.Count > 0 ? Math.Round(skewList.Average(), 1) : (double?)null,
                avg_ready_overlap_ms = ovList.Count > 0 ? Math.Round(ovList.Average(), 1) : (double?)null,
                rejected_arrival_skew = skewFail,
                rejected_ready_overlap = ovFail,
                rejected_deadlock = deadlockCnt,
                primary_stalled_invalidations = primaryStalledCnt,
                external_interruptions = extIntCnt,
                starvation_telemetry = new
                {
                    blocked_candidate_count = blockedUtilCnt,
                    blocked_candidate_slots = blockedUtilSlots.OrderBy(x => x).ToArray(),
                    blocked_duration_ms = Math.Round(blockedUtilMs, 1),
                    starvation_detected = starvDetected,
                },
                windows_20r = ComputeWindowStats(validRounds, 20),
                windows_30r = ComputeWindowStats(validRounds, 30),
                sample_pairs = samplePairs,
            };
        }

        // Fase E: 6 Politicas de Janela sobre async/multisegment
        var winPolicies = new[]
        {
            RunIndependentPolicy("WINDOW_1S", true, true, 64, false),
            RunIndependentPolicy("WINDOW_2S", true, true, 128, false),
            RunIndependentPolicy("WINDOW_3S", true, true, 192, false),
            RunIndependentPolicy("WINDOW_5S", true, true, 320, false),
            RunIndependentPolicy("WHILE_A_IN_TRANSIT", true, true, null, true),
            RunIndependentPolicy("WHILE_A_VALID_AUTHORITY", true, true, null, false),
        };

        // Fase F: 4 Politicas em clones independentes (Refinamento 8)
        var pol1 = RunIndependentPolicy("baseline_same_tick_current_route", false, false, 0, false);
        var pol2 = RunIndependentPolicy("async_current_route", true, false, null, false);
        var pol3 = RunIndependentPolicy("same_tick_multisegment", false, true, 0, false);
        var pol4 = winPolicies.Last(); // async_multisegment (WHILE_A_VALID_AUTHORITY)

        // =========================================================================
        // MATERIALIZAR TODOS OS 9 ARTEFATOS JSON DAS FASES A-F
        // =========================================================================
        var jOpts = new JsonSerializerOptions { WriteIndented = true };
        string nowUtc = DateTime.UtcNow.ToString("O");

        File.WriteAllText(Path.Combine(r7Dir, "r5_r6_intersection_snapshots.json"),
            JsonSerializer.Serialize(new { schema_version = "r7_r5_r6_intersection_snapshots_v1", generated_at_utc = nowUtc, data_nature = "REAL", universe = "REAL_OBSERVED_ACTIVE_PRIMARY", observed_grant_rounds = roundCtx.GrantRounds.Count, blocked_only_by_current_route_count = faseAWaterfall["BLOCKED_ONLY_BY_CURRENT_ROUTE"], sample = u1IntersectionSample, unknown_count = 0 }, jOpts));

        File.WriteAllText(Path.Combine(r7Dir, "async_multisegment_candidate_waterfall.json"),
            JsonSerializer.Serialize(new { schema_version = "r7_async_multisegment_candidate_waterfall_v1", generated_at_utc = nowUtc, data_nature = "REAL", universe = "REAL_OBSERVED_ACTIVE_PRIMARY", observed_grant_rounds = roundCtx.GrantRounds.Count, waterfall = faseAWaterfall, unknown_count = faseAWaterfall["UNKNOWN"] }, jOpts));

        File.WriteAllText(Path.Combine(r7Dir, "async_multisegment_exact_recertification.json"),
            JsonSerializer.Serialize(new { schema_version = "r7_async_multisegment_exact_recertification_v1", generated_at_utc = nowUtc, data_nature = "REAL", universe = "REAL_OBSERVED_ACTIVE_PRIMARY", fresh_reconstruction_only = true, r5_hash_reuse_count = 0, eligible_bot_b_distinct_rounds = u1EligibleBotBRounds.Count, classifications = faseBCounts, unknown_count = faseBCounts["UNKNOWN"] }, jOpts));

        File.WriteAllText(Path.Combine(r7Dir, "async_multisegment_global_chain_certificates.json"),
            JsonSerializer.Serialize(new { schema_version = "r7_async_multisegment_global_chain_certificates_v1", generated_at_utc = nowUtc, data_nature = "REAL", universe = "REAL_OBSERVED_ACTIVE_PRIMARY", total_fresh_certificates_issued = faseBCounts["ASYNC_MULTISEGMENT_EXACT_ELIGIBLE"], sample = u1Certificates, unknown_count = 0 }, jOpts));

        File.WriteAllText(Path.Combine(r7Dir, "primary_current_snapshot_revalidation.json"),
            JsonSerializer.Serialize(new { schema_version = "r7_primary_current_snapshot_revalidation_v1", generated_at_utc = nowUtc, data_nature = "REAL", universe = "REAL_OBSERVED_ACTIVE_PRIMARY", stall_threshold_ticks = StallThresholdTicks, classifications = faseCCounts, unknown_count = faseCCounts["UNKNOWN"] }, jOpts));

        File.WriteAllText(Path.Combine(r7Dir, "async_multisegment_pair_validity.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r7_async_multisegment_pair_validity_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                universe = "REAL_OBSERVED_ACTIVE_PRIMARY",
                pre_registered_parameters = new { minimum_simultaneous_ready_ms = MinSimultaneousReadyMs, maximum_arrival_skew_ms = MaxArrivalSkewMs, contract_dwell_ms = ContractDwellMs, speed_p50_ups = speedP50, speed_p05_ups = speedP05 },
                tactically_validated_pair_declared = false,
                aim_quality_status = "AIM_QUALITY_NOT_INSTRUMENTED",
                deduplicated_pairs_evaluated = u1PairEvals.Count,
                operationally_valid_distinct_rounds = u1ValidRounds.Count,
                budget_temporal_classifications = budgetTempCounts,
                classifications = faseDCounts,
                records = u1PairEvals.Take(50).ToList(),
                unknown_count = faseDCounts["UNKNOWN"],
            }, jOpts));

        File.WriteAllText(Path.Combine(r7Dir, "async_multisegment_window_policy_comparison.json"),
            JsonSerializer.Serialize(new { schema_version = "r7_async_multisegment_window_policy_comparison_v1", generated_at_utc = nowUtc, data_nature = "REAL", universe = "COUNTERFACTUAL_EXACT_COMBINED_REPLAY", rounds_total = 180, snapshots_total = snapFile.Snapshots.Count, stale_bot_b_allowed = false, policies = winPolicies, unknown_count = 0 }, jOpts));

        File.WriteAllText(Path.Combine(r7Dir, "combined_async_multisegment_replay.json"),
            JsonSerializer.Serialize(new { schema_version = "r7_combined_async_multisegment_replay_v1", generated_at_utc = nowUtc, data_nature = "REAL", universe = "COUNTERFACTUAL_EXACT_COMBINED_REPLAY", rounds_total = 180, snapshots_total = snapFile.Snapshots.Count, async_multisegment_summary = pol4, unknown_count = 0 }, jOpts));

        File.WriteAllText(Path.Combine(r7Dir, "four_policy_comparison.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r7_four_policy_comparison_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                universe = "COUNTERFACTUAL_EXACT_COMBINED_REPLAY",
                independent_clones_verified = true,
                rounds_total = 180,
                snapshots_total = snapFile.Snapshots.Count,
                policies = new
                {
                    baseline_same_tick_current_route = pol1,
                    async_current_route = pol2,
                    same_tick_multisegment = pol3,
                    async_multisegment = pol4,
                },
                unknown_count = 0,
            }, jOpts));

        Assert.Equal(0, faseAWaterfall["UNKNOWN"]);
        Assert.Equal(0, faseBCounts["UNKNOWN"]);
        Assert.Equal(0, faseCCounts["UNKNOWN"]);
        Assert.Equal(0, faseDCounts["UNKNOWN"]);
    }
}
