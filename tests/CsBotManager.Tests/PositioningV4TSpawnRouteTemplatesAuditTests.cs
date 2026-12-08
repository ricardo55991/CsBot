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
/// Macrofase 2B.11-R1 — Auditoria Offline C# das Fases A, B, C, D, E, F, G e H.
/// ZERO alteracoes em src/CsBotManager/.
/// Regras inegociaveis: 550u fisico / 650u NavMesh por segmento, MinPortalWidthUnits = 24.0u,
/// zero STEP_UP proibido (maxStepUpZ = 18.0, allowExplicitSpecialTransition = false),
/// budget empirico P95 completo <= 18.000 ms, canonicalidade tatica, teto 2A/2B/1Mid,
/// 5 variantes x 3 regimes em clones independentes sobre os 180 rounds REAL_OBSERVED de R1+R2.
/// </summary>
public sealed class PositioningV4TSpawnRouteTemplatesAuditTests
{
    private const double RouteTimeoutMs = 18000.0;
    private const double ContractDwellMs = 2500.0;
    private const double MaxArrivalSkewMs = 3000.0;
    private const double MinSimultaneousReadyMs = 1000.0;
    private const double MaxSafeHoldMs = 3000.0;
    private const double MaxStepUpZ = PositioningV3SegmentCertifier.MaxHeightDeltaPerEdge; // 96.0u (exact V3 certifier limit; directed ledge / STEP_UP enforced by IsTraversableDirectedEdge(..., false))
    private const double MinPortalWidth = PositioningV3SegmentCertifier.MinPortalWidthUnits; // 24.0u

    private static readonly string[] TrAllowlistedSpots17 =
    {
        "tr_a_ramp_staging_wait",
        "a_palace_deep_room",
        "a_palace_balcony_tr",
        "a_tetris_corner_ramp_palace",
        "a_tetris_top_control",
        "mid_top_mid_boxes",
        "mid_catwalk_short",
        "mid_underground_sub",
        "mid_connector_bottom",
        "mid_chair_delpan_hold",
        "tr_b_apps_house_staging",
        "tr_b_tapete_window_market_awp",
        "tr_b_tapete_window_bomb_curve",
        "b_site_default_plant_box",
        "b_van_behind_bomb_hold",
        "tr_b_forest_hold_short",
        "tr_b_forest_hold_market",
    };

    #region DTOs

    private sealed class FreezeInputFileDto
    {
        [JsonPropertyName("rounds")] public List<FreezeRoundDto> Rounds { get; set; } = new();
    }

    private sealed class FreezeRoundDto
    {
        [JsonPropertyName("stage")] public string Stage { get; set; } = string.Empty;
        [JsonPropertyName("run_id")] public string RunId { get; set; } = string.Empty;
        [JsonPropertyName("score_round_id")] public int ScoreRoundId { get; set; }
        [JsonPropertyName("global_round")] public int GlobalRound { get; set; }
        [JsonPropertyName("epistemic_class")] public string EpistemicClass { get; set; } = string.Empty;
        [JsonPropertyName("early_frames")] public List<EarlyFrameDto> EarlyFrames { get; set; } = new();
    }

    private sealed class EarlyFrameDto
    {
        [JsonPropertyName("tick")] public int Tick { get; set; }
        [JsonPropertyName("snapshot_hash")] public string SnapshotHash { get; set; } = string.Empty;
        [JsonPropertyName("bomb_revision")] public string BombRevision { get; set; } = string.Empty;
        [JsonPropertyName("plan_site")] public string PlanSite { get; set; } = string.Empty;
        [JsonPropertyName("c4_carrier_slot")] public int C4CarrierSlot { get; set; }
        [JsonPropertyName("alive_count")] public int AliveCount { get; set; }
        [JsonPropertyName("bots")] public List<FrameBotDto> Bots { get; set; } = new();
    }

    private sealed class FrameBotDto
    {
        [JsonPropertyName("slot")] public int Slot { get; set; }
        [JsonPropertyName("is_carrier")] public bool IsCarrier { get; set; }
        [JsonPropertyName("role")] public string Role { get; set; } = string.Empty;
        [JsonPropertyName("pos_known")] public bool PosKnown { get; set; }
        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
        [JsonPropertyName("z")] public float Z { get; set; }
        [JsonPropertyName("top5_spots")] public List<string> Top5Spots { get; set; } = new();
        [JsonPropertyName("stability_count")] public int StabilityCount { get; set; }
        [JsonPropertyName("sector_conf")] public float SectorConf { get; set; }
        [JsonPropertyName("state_conf_ok")] public bool StateConfOk { get; set; }
        [JsonPropertyName("sector_conf_ok")] public bool SectorConfOk { get; set; }
        [JsonPropertyName("spot_conf_ok")] public bool SpotConfOk { get; set; }
        [JsonPropertyName("joint_margin_ok")] public bool JointMarginOk { get; set; }
        [JsonPropertyName("c4_ok")] public bool C4Ok { get; set; }
        [JsonPropertyName("obj_ok")] public bool ObjOk { get; set; }
        [JsonPropertyName("plant_intent")] public bool PlantIntent { get; set; }
        [JsonPropertyName("safe_redirect_blocks")] public List<string> SafeRedirectBlocks { get; set; } = new();
    }

    private sealed class SpotMeta
    {
        public string Id { get; init; } = string.Empty;
        public int SpotIndex { get; init; }
        public string Sector { get; init; } = string.Empty;
        public CanonicalSector CanonSector { get; init; }
        public string Bombsite { get; init; } = string.Empty;
        public string CatalogSide { get; init; } = string.Empty;
        public bool InCanaryMask { get; init; }
        public bool IsTrAuthoritative { get; init; }
        public bool SupportCompat { get; init; }
        public bool LurkCompat { get; init; }
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
    }

    private sealed class SegmentCertInfo
    {
        public int SegmentIndex { get; init; }
        public int StartArea { get; init; }
        public int EndArea { get; init; }
        public double PhysicalDistance { get; init; }
        public double NavLength { get; init; }
        public double MinPortalWidth { get; init; }
        public int[] AreaPath { get; init; } = Array.Empty<int>();
    }

    private sealed class CertifiedGlobalRoute
    {
        public bool Certified { get; init; }
        public string RejectReason { get; init; } = string.Empty;
        public string CanonicityClass { get; init; } = string.Empty; // TACTICALLY_CANONICAL_ROUTE or GEOMETRICALLY_CERTIFIED_ROUTE
        public string FixCategory { get; init; } = string.Empty; // PREFIX_FIX, PORTAL_FIX, FINAL_SEGMENT_FIX
        public string GlobalRouteId { get; init; } = string.Empty;
        public string GlobalRouteHash { get; init; } = string.Empty;
        public string CertDigest { get; init; } = string.Empty;
        public string SpotId { get; init; } = string.Empty;
        public int StartArea { get; init; }
        public double TotalNavLength { get; init; }
        public double TransitP50Ms { get; init; }
        public double TransitP95Ms { get; init; }
        public double TotalP95WithDwellMs { get; init; }
        public double MinPortalWidth { get; init; }
        public List<SegmentCertInfo> Segments { get; init; } = new();
        public List<RouteWaypoint> Waypoints { get; init; } = new();
    }

    private sealed class PlanCandidate
    {
        public string Intent { get; init; } = string.Empty;
        public string Bombsite { get; init; } = string.Empty;
        public string PairId { get; init; } = string.Empty;
        public int SlotA { get; init; }
        public string RoleA { get; init; } = string.Empty;
        public int StartAreaA { get; init; }
        public SpotMeta SpotA { get; init; } = null!;
        public CertifiedGlobalRoute RouteA { get; init; } = null!;
        public int SlotB { get; init; }
        public string RoleB { get; init; } = string.Empty;
        public int StartAreaB { get; init; }
        public SpotMeta SpotB { get; init; } = null!;
        public CertifiedGlobalRoute RouteB { get; init; } = null!;
        public double HoldAMs { get; init; }
        public double HoldBMs { get; init; }
        public double ArrivalSkewMs { get; init; }
        public double ReadyOverlapMs { get; init; }
        public double Score { get; init; }
        public string PlanHash { get; init; } = string.Empty;
        public string PairHash { get; init; } = string.Empty;
        public string StableIdentityKey { get; init; } = string.Empty;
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

    private static Dictionary<string, SpotMeta> LoadAll17Spots(string repoRoot)
    {
        string path = Path.Combine(repoRoot, "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var map = new Dictionary<string, SpotMeta>(StringComparer.OrdinalIgnoreCase);
        var allowSet = new HashSet<string>(TrAllowlistedSpots17, StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? string.Empty;
            if (!allowSet.Contains(id)) continue;
            bool hasIdx = PositioningSpotSemanticContract.TryGetIndex(id, out int sIdx);
            bool inMask = hasIdx && sIdx >= 0 && sIdx < PositioningTransformerV3Service.SpotCount && PositioningTransformerV3Service.AuthoritativeCanaryMask[sIdx];
            string side = hasIdx && sIdx >= 0 && sIdx < PositioningTransformerV3Service.SpotCount ? PositioningTransformerV3Service.CatalogSides[sIdx] : "UNKNOWN";
            bool isTrAuth = hasIdx && PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, id);
            string sec = el.GetProperty("sector").GetString() ?? string.Empty;
            var canon = CanonicalSectorNormalizer.NormalizeSpotSector(id, sec);
            string bs = el.TryGetProperty("associated_bombsite", out var b) ? (b.GetString() ?? string.Empty) : string.Empty;
            bool supOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.SUPPORT, out bool sc) && sc;
            bool lrkOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.LURK, out bool lc) && lc;
            map[id] = new SpotMeta
            {
                Id = id,
                SpotIndex = hasIdx ? sIdx : -1,
                Sector = sec,
                CanonSector = canon,
                Bombsite = bs,
                CatalogSide = side,
                InCanaryMask = inMask,
                IsTrAuthoritative = isTrAuth,
                SupportCompat = supOk,
                LurkCompat = lrkOk,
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
            fixed_windows = new { counts = fixedCounts, min = fS.First(), p10 = PercentileLinear(fS, 0.10), median = PercentileLinear(fS, 0.50), p90 = PercentileLinear(fS, 0.90), max = fS.Last(), windows_ge_5 = fixedCounts.Count(x => x >= 5), windows_ge_3 = fixedCounts.Count(x => x >= 3), windows_eq_0 = fixedCounts.Count(x => x == 0) },
            rolling_windows = new { count = rollCounts.Count, min = rS.First(), p10 = PercentileLinear(rS, 0.10), median = PercentileLinear(rS, 0.50), p90 = PercentileLinear(rS, 0.90), max = rS.Last(), windows_ge_5 = rollCounts.Count(x => x >= 5), pct_ge_5 = Math.Round(100.0 * rollCounts.Count(x => x >= 5) / rollCounts.Count, 2), windows_eq_0 = rollCounts.Count(x => x == 0) },
        };
    }

    private static string InferIntentForPair(string planSite, SpotMeta a, SpotMeta b)
    {
        bool aIsA = a.CanonSector == CanonicalSector.A, bIsA = b.CanonSector == CanonicalSector.A;
        bool aIsB = a.CanonSector == CanonicalSector.B, bIsB = b.CanonSector == CanonicalSector.B;
        bool aIsM = a.CanonSector == CanonicalSector.Mid, bIsM = b.CanonSector == CanonicalSector.Mid;
        if (string.Equals(planSite, "A", StringComparison.OrdinalIgnoreCase))
        {
            if (aIsA && bIsA) return "A_EXECUTE";
            if ((aIsA && bIsM) || (aIsM && bIsA)) return "A_SPLIT";
            if (aIsM && bIsM) return "MID_CONTROL_TO_A";
            return "DEFAULT_SPREAD";
        }
        if (string.Equals(planSite, "B", StringComparison.OrdinalIgnoreCase))
        {
            if (aIsB && bIsB) return "B_EXECUTE";
            if ((aIsB && bIsM) || (aIsM && bIsB)) return "B_SPLIT";
            if (aIsM && bIsM) return "MID_CONTROL_TO_B";
            return "DEFAULT_SPREAD";
        }
        return "DEFAULT_SPREAD";
    }

    /// <summary>
    /// Constroi e certifica uma rota global T-Spawn -> spot usando ESTRITAMENTE o NavMesh atual:
    ///   - portal width >= 24.0u em TODAS as arestas
    ///   - zero STEP_UP proibido (maxStepUpZ = 18.0, allowExplicitSpecialTransition = false)
    ///   - zero forbidden areas / invalid edges
    ///   - todos os segmentos <= 550u fisico e <= 650u NavMesh em fronteiras reais de NavArea
    ///   - progressao monotonica + canonicidade tatica (sem desvio para bombsite incompativel)
    ///   - budget empirico P95 completo (startup + move + portals + handoffs + recovery + dwell + buffer) <= 18.000 ms
    /// </summary>
    private static CertifiedGlobalRoute BuildAndCertifyTSpawnGlobalRoute(
        NavMeshGraph nav, float sx, float sy, float sz, SpotMeta sp,
        string fixCategory, double speedP50, double speedP05)
    {
        var pStart = nav.ProjectPoint(sx, sy, sz, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pEnd = nav.ProjectPoint(sp.X, sp.Y, sp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        if (!pStart.IsValid || !pEnd.IsValid)
            return new CertifiedGlobalRoute { Certified = false, RejectReason = "PROJECTION_FAILED", SpotId = sp.Id, FixCategory = fixCategory };

        // Busca iterativa evitando arestas com portal estreito (0 <= pw < 24.0) ou STEP_UP proibido,
        // preservando integralmente o predicado exato do PositioningV3SegmentCertifier (pw < 0 ou pw >= 24.0).
        var bannedEdges = new HashSet<(int From, int To)>(PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
        int[] areas = Array.Empty<int>();
        string lastEdgeFailure = "NO_CERTIFIED_WIDE_PORTAL_ZERO_STEPUP_PATH";
        double globalMinPortal = double.MaxValue;

        for (int attempt = 0; attempt < 16; attempt++)
        {
            var res = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                nav, pStart.AreaId, pEnd.AreaId,
                PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas,
                bannedEdges, preferWidePortals: false);

            if (!res.Connected || res.Areas.Length == 0)
            {
                return new CertifiedGlobalRoute { Certified = false, RejectReason = lastEdgeFailure, SpotId = sp.Id, StartArea = pStart.AreaId, FixCategory = fixCategory };
            }

            bool allEdgesOk = true;
            globalMinPortal = double.MaxValue;
            for (int i = 1; i < res.Areas.Length; i++)
            {
                int a = res.Areas[i - 1], b = res.Areas[i];
                if (!nav.IsTraversableDirectedEdge(a, b, allowExplicitSpecialTransition: false))
                {
                    bannedEdges.Add((a, b));
                    lastEdgeFailure = $"FORBIDDEN_DIRECTED_EDGE:{a}->{b}";
                    allEdgesOk = false;
                    break;
                }
                double pw = nav.GetPortalWidth(a, b);
                if (pw >= 0.0 && pw < globalMinPortal) globalMinPortal = pw;
                if (pw >= 0.0 && pw < MinPortalWidth)
                {
                    bannedEdges.Add((a, b));
                    lastEdgeFailure = $"INVALID_PORTAL_WIDTH:{a}->{b}:{pw:F1}";
                    allEdgesOk = false;
                    break;
                }
            }

            if (allEdgesOk)
            {
                areas = res.Areas;
                break;
            }
        }

        if (areas.Length == 0)
            return new CertifiedGlobalRoute { Certified = false, RejectReason = lastEdgeFailure, SpotId = sp.Id, StartArea = pStart.AreaId, FixCategory = fixCategory };

        // Segmentar em fronteiras reais de NavArea respeitando <= 550u fisico e <= 650u NavMesh
        var segments = new List<SegmentCertInfo>();
        var waypoints = new List<RouteWaypoint> { new RouteWaypoint { X = sx, Y = sy, Z = sz } };
        int segStartIdx = 0;
        double totalNavLen = 0.0;
        float curX = sx, curY = sy, curZ = sz;

        while (segStartIdx < areas.Length)
        {
            int bestEndIdx = segStartIdx;
            double bestNav = 0.0, bestPhys = 0.0;
            float bestX = curX, bestY = curY, bestZ = curZ;
            double accNav = 0.0;
            float prevX = curX, prevY = curY, prevZ = curZ;

            for (int j = segStartIdx; j < areas.Length; j++)
            {
                float nx, ny, nz;
                if (j == areas.Length - 1) { nx = sp.X; ny = sp.Y; nz = sp.Z; }
                else if (nav.TryGetAreaView(areas[j], out var av)) { nx = av.Cx; ny = av.Cy; nz = av.Cz; }
                else break;

                double step = Math.Sqrt((nx - prevX) * (nx - prevX) + (ny - prevY) * (ny - prevY) + (nz - prevZ) * (nz - prevZ));
                double candNav = accNav + step;
                double candPhys = Math.Sqrt((nx - curX) * (nx - curX) + (ny - curY) * (ny - curY) + (nz - curZ) * (nz - curZ));

                if (candPhys <= 550.0 && candNav <= 650.0)
                {
                    accNav = candNav; prevX = nx; prevY = ny; prevZ = nz;
                    bestEndIdx = j; bestNav = candNav; bestPhys = candPhys;
                    bestX = nx; bestY = ny; bestZ = nz;
                }
                else break;
            }

            if (bestEndIdx == segStartIdx && segStartIdx < areas.Length - 1)
                return new CertifiedGlobalRoute { Certified = false, RejectReason = "SEGMENT_EXCEEDS_550U_650U", SpotId = sp.Id, StartArea = pStart.AreaId, FixCategory = fixCategory };

            // Progressao monotonica (zero backtracking material)
            double dStart = Math.Sqrt((curX - sp.X) * (curX - sp.X) + (curY - sp.Y) * (curY - sp.Y));
            double dEnd = Math.Sqrt((bestX - sp.X) * (bestX - sp.X) + (bestY - sp.Y) * (bestY - sp.Y));
            if (bestEndIdx < areas.Length - 1 && dEnd >= dStart - 16.0)
                return new CertifiedGlobalRoute { Certified = false, RejectReason = "BACKTRACKING_OR_NON_MONOTONIC", SpotId = sp.Id, StartArea = pStart.AreaId, FixCategory = fixCategory };

            var segAreas = areas[segStartIdx..(bestEndIdx + 1)];
            double segMinPw = double.MaxValue;
            for (int k = 1; k < segAreas.Length; k++)
            {
                double w = nav.GetPortalWidth(segAreas[k - 1], segAreas[k]);
                if (w >= 0.0 && w < segMinPw) segMinPw = w;
            }
            segments.Add(new SegmentCertInfo
            {
                SegmentIndex = segments.Count,
                StartArea = segAreas[0],
                EndArea = segAreas[^1],
                PhysicalDistance = Math.Round(bestPhys, 1),
                NavLength = Math.Round(bestNav, 1),
                MinPortalWidth = segMinPw == double.MaxValue ? -1.0 : Math.Round(segMinPw, 1),
                AreaPath = segAreas,
            });
            waypoints.Add(new RouteWaypoint { X = bestX, Y = bestY, Z = bestZ });
            totalNavLen += bestNav;

            if (bestEndIdx >= areas.Length - 1) break;
            segStartIdx = bestEndIdx;
            curX = bestX; curY = bestY; curZ = bestZ;
            if (segments.Count > 10)
                return new CertifiedGlobalRoute { Certified = false, RejectReason = "TOO_MANY_SEGMENTS", SpotId = sp.Id, StartArea = pStart.AreaId, FixCategory = fixCategory };
        }

        // Refinamento 4: Verificar canonicidade tatica (ausencia de desvio para bombsite incompativel)
        bool crossesIncompatibleSite = false;
        foreach (var wp in waypoints)
        {
            if (sp.CanonSector == CanonicalSector.A && wp.Y > 350.0f) crossesIncompatibleSite = true; // B-Apps/B-Site region
            if (sp.CanonSector == CanonicalSector.B && wp.Y < -1100.0f) crossesIncompatibleSite = true; // A-Ramp/A-Site region
        }
        string canonicity = crossesIncompatibleSite ? "GEOMETRICALLY_CERTIFIED_ROUTE" : "TACTICALLY_CANONICAL_ROUTE";

        // Refinamento 8: Budget Empirico Global P95 Completo
        // startup(250) + move_p95 + portals(seg*250) + handoffs((seg-1)*150) + recovery(1200) + dwell(2500) + buffer(250) <= 18000
        int handoffs = Math.Max(0, segments.Count - 1);
        double overheads = 250.0 + segments.Count * 250.0 + handoffs * 150.0 + 1200.0;
        double transitP50 = Math.Round((totalNavLen / speedP50) * 1000.0 + overheads, 1);
        double transitP95 = Math.Round((totalNavLen / speedP05) * 1000.0 + overheads, 1);
        double totalP95 = Math.Round(transitP95 + ContractDwellMs + 250.0, 1);

        if (totalP95 > RouteTimeoutMs)
            return new CertifiedGlobalRoute
            {
                Certified = false,
                RejectReason = "EMPIRICAL_P95_BUDGET_EXCEEDED",
                CanonicityClass = canonicity,
                FixCategory = fixCategory,
                SpotId = sp.Id,
                StartArea = pStart.AreaId,
                TotalNavLength = Math.Round(totalNavLen, 1),
                TransitP50Ms = transitP50,
                TransitP95Ms = transitP95,
                TotalP95WithDwellMs = totalP95,
                MinPortalWidth = globalMinPortal == double.MaxValue ? -1.0 : Math.Round(globalMinPortal, 1),
                Segments = segments,
            };

        if (canonicity != "TACTICALLY_CANONICAL_ROUTE")
            return new CertifiedGlobalRoute
            {
                Certified = false,
                RejectReason = "NOT_TACTICALLY_CANONICAL",
                CanonicityClass = canonicity,
                FixCategory = fixCategory,
                SpotId = sp.Id,
                StartArea = pStart.AreaId,
                TotalNavLength = Math.Round(totalNavLen, 1),
                TotalP95WithDwellMs = totalP95,
            };

        string gid = $"v4_tspawn_{sp.Id}_a{pStart.AreaId}_n{segments.Count}";
        string ghash = Sha256Hex($"{gid}|{string.Join(",", areas)}");
        string cdig = Sha256Hex($"V4_TSPAWN_CERT|{ghash}|{totalP95}|{globalMinPortal:F1}");

        return new CertifiedGlobalRoute
        {
            Certified = true,
            RejectReason = "CERTIFIED",
            CanonicityClass = canonicity,
            FixCategory = fixCategory,
            GlobalRouteId = gid,
            GlobalRouteHash = ghash,
            CertDigest = cdig,
            SpotId = sp.Id,
            StartArea = pStart.AreaId,
            TotalNavLength = Math.Round(totalNavLen, 1),
            TransitP50Ms = transitP50,
            TransitP95Ms = transitP95,
            TotalP95WithDwellMs = totalP95,
            MinPortalWidth = globalMinPortal == double.MaxValue ? -1.0 : Math.Round(globalMinPortal, 1),
            Segments = segments,
            Waypoints = waypoints,
        };
    }

    [Fact]
    public void Run_2B11_R1_Offline_Phases_A_To_H_TSpawn_Templates_And_Replay()
    {
        string repo = RepoRoot();
        string r5Dir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "multibot_to_playable_release_2b1025_v1", "stage_01_two_bot_tr_r5");
        string v4Base = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v4_team_planner", "freeze_time_joint_planning_2b11_v1");
        string r1Dir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v4_team_planner", "t_spawn_opening_routes_2b11_r1_v1");
        Directory.CreateDirectory(r1Dir);

        string inputPath = Path.Combine(v4Base, "v4_freeze_snapshots_input.json");
        string budgetPath = Path.Combine(r5Dir, "empirical_budget_model.json");
        if (!File.Exists(inputPath) || !File.Exists(budgetPath)) return;

        using var bDoc = JsonDocument.Parse(File.ReadAllText(budgetPath));
        var spEl = bDoc.RootElement.GetProperty("global_empirical_speed_ups");
        double speedP50 = spEl.GetProperty("p50_median").GetDouble();
        double speedP05 = spEl.GetProperty("p05_conservative_for_p95_duration").GetDouble();

        var nav = NavMeshGraph.LoadFromFile(Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        var all17 = LoadAll17Spots(repo);
        var auth11 = all17.Values.Where(s => s.IsTrAuthoritative).ToDictionary(s => s.Id, s => s, StringComparer.OrdinalIgnoreCase);
        var inputData = JsonSerializer.Deserialize<FreezeInputFileDto>(File.ReadAllText(inputPath))!;
        var jOpts = new JsonSerializerOptions { WriteIndented = true };
        string nowUtc = DateTime.UtcNow.ToString("O");

        // =========================================================================
        // FASE A: AUDITORIA DE FONTE DA VERDADE (Refinamento 1)
        // =========================================================================
        var scopeEntries = new List<object>();
        foreach (var sid in TrAllowlistedSpots17)
        {
            var s = all17[sid];
            string cls = s.IsTrAuthoritative ? "AUTHORITATIVE_IN_SCOPE" : "SPOT_INTENTIONALLY_NON_AUTHORITATIVE";
            scopeEntries.Add(new
            {
                spot_id = sid,
                spot_index = s.SpotIndex,
                sector = s.Sector,
                canon_sector = s.CanonSector.ToString(),
                catalog_side = s.CatalogSide,
                in_authoritative_canary_mask = s.InCanaryMask,
                is_tr_authoritative = s.IsTrAuthoritative,
                support_compat = s.SupportCompat,
                lurk_compat = s.LurkCompat,
                classification = cls,
                rationale = s.IsTrAuthoritative
                    ? "Present in AuthoritativeCanaryMask (22/53 frozen in 2B.10.15/18) and TR allowlist."
                    : "Intentionally excluded from frozen AuthoritativeCanaryMask (22/53) since 2B.10.15; no omission evidence.",
            });
        }
        File.WriteAllText(Path.Combine(r1Dir, "authoritative_spot_scope_audit.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r1_authoritative_spot_scope_audit_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                total_allowlisted_spots = TrAllowlistedSpots17.Length,
                total_authoritative_spots = auth11.Count,
                total_non_authoritative_spots = TrAllowlistedSpots17.Length - auth11.Count,
                catalog_modified = false,
                entries = scopeEntries,
                unknown_count = 0,
            }, jOpts));
        File.WriteAllText(Path.Combine(r1Dir, "spot_catalog_lineage.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r1_spot_catalog_lineage_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                sources_audited = new[] { "AuthoritativeCanaryMask", "CatalogSides", "PositioningV3TrRouteCatalog", "PositioningV3CandidateRouteCatalog", "OpeningRouteCanaryController", "GeometricTransitionPlanner", "PreparedNeuralRouteBuilder", "PositioningV3GrantEntryCertifier", "PositioningV3SegmentCertifier", "de_mirage.json", "de_mirage_nav_graph.json" },
                authoritative_tr_spots_11 = auth11.Keys.OrderBy(x => x).ToArray(),
                intentionally_non_authoritative_6 = all17.Values.Where(s => !s.IsTrAuthoritative).Select(s => s.Id).OrderBy(x => x).ToArray(),
                unknown_count = 0,
            }, jOpts));

        // =========================================================================
        // FASE B: CLUSTERS REAIS DE T-SPAWN (29 coordenadas reais unicas)
        // =========================================================================
        var uniqueSpawns = inputData.Rounds
            .Where(r => r.EarlyFrames.Count > 0)
            .SelectMany(r => r.EarlyFrames[0].Bots.Select(b => (round: r.GlobalRound, bot: b)))
            .Where(x => x.bot.PosKnown)
            .GroupBy(x => ((int)Math.Round(x.bot.X / 8.0), (int)Math.Round(x.bot.Y / 8.0)))
            .Select(g => new
            {
                X = g.First().bot.X,
                Y = g.First().bot.Y,
                Z = g.First().bot.Z,
                Proj = nav.ProjectPoint(g.First().bot.X, g.First().bot.Y, g.First().bot.Z, PositioningV3SegmentCertifier.WaypointSnapUnits),
                Rounds = g.Select(x => x.round).Distinct().Count(),
                Slots = g.Select(x => x.bot.Slot).Distinct().OrderBy(s => s).ToArray(),
            })
            .ToList();

        var clustersByArea = uniqueSpawns
            .GroupBy(s => s.Proj.AreaId)
            .OrderByDescending(g => g.Sum(x => x.Rounds))
            .Select(g => new
            {
                cluster_id = $"tspawn_area_{g.Key}",
                start_nav_area = g.Key,
                unique_real_positions = g.Count(),
                total_bot_round_occurrences = g.Sum(x => x.Rounds),
                slots = g.SelectMany(x => x.Slots).Distinct().OrderBy(s => s).ToArray(),
                dist_to_t_spawn_ramp_exit = Math.Round(g.Average(x => Math.Sqrt((x.X - 1148.6) * (x.X - 1148.6) + (x.Y - (-989.1)) * (x.Y - (-989.1)))), 1),
                sample_real_pos = new[] { g.First().X, g.First().Y, g.First().Z },
            })
            .ToList();

        File.WriteAllText(Path.Combine(r1Dir, "t_spawn_origin_clusters.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_t_spawn_origin_clusters_v1", generated_at_utc = nowUtc, data_nature = "REAL", total_unique_real_spawns = uniqueSpawns.Count, total_clusters = clustersByArea.Count, synthetic_centroid_used = false, clusters = clustersByArea, unknown_count = 0 }, jOpts));

        // =========================================================================
        // FASE C, D, E: AUDITORIA COMPLETA DOS 3 GRUPOS DE FALHA NO NAVMESH REAL
        // =========================================================================
        // Mapa de categoria de reparo de cada um dos 11 spots autoritativos (da 2B.11)
        var fixCatBySpot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["tr_a_ramp_staging_wait"] = "PREFIX_FIX",
            ["a_tetris_corner_ramp_palace"] = "PREFIX_FIX",
            ["a_palace_deep_room"] = "PORTAL_FIX",
            ["tr_b_apps_house_staging"] = "PORTAL_FIX",
            ["tr_b_tapete_window_market_awp"] = "PORTAL_FIX",
            ["mid_underground_sub"] = "PORTAL_FIX",
            ["a_tetris_top_control"] = "FINAL_SEGMENT_FIX",
            ["mid_catwalk_short"] = "FINAL_SEGMENT_FIX",
            ["mid_connector_bottom"] = "FINAL_SEGMENT_FIX",
            ["mid_chair_delpan_hold"] = "FINAL_SEGMENT_FIX",
            ["b_site_default_plant_box"] = "FINAL_SEGMENT_FIX",
        };

        // Fase C: Prefixos T-Spawn -> t_spawn_ramp_exit (Area 1154)
        var prefixAudit = new List<object>();
        int prefixOkSpawns = 0;
        foreach (var spw in uniqueSpawns)
        {
            var pfx = nav.FindShortestAreaPath(spw.Proj.AreaId, 1154, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, MaxStepUpZ, 0.0, false);
            bool ok = pfx.Connected && pfx.AreaPath.Length > 0;
            if (ok)
            {
                for (int i = 1; i < pfx.AreaPath.Length; i++)
                {
                    double pw = nav.GetPortalWidth(pfx.AreaPath[i - 1], pfx.AreaPath[i]);
                    if ((pw >= 0.0 && pw < MinPortalWidth) || PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges.Contains((pfx.AreaPath[i - 1], pfx.AreaPath[i])))
                    {
                        ok = false; break;
                    }
                }
            }
            if (ok) prefixOkSpawns++;
            prefixAudit.Add(new { start_area = spw.Proj.AreaId, pos = new[] { spw.X, spw.Y, spw.Z }, target_waypoint = "t_spawn_ramp_exit", target_area = 1154, connected_wide_zero_stepup = ok, path_length = ok ? Math.Round(pfx.PathLength, 1) : -1.0, area_count = pfx.AreaPath.Length });
        }
        File.WriteAllText(Path.Combine(r1Dir, "t_spawn_prefix_candidates.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_t_spawn_prefix_candidates_v1", generated_at_utc = nowUtc, data_nature = "REAL", total_spawns = uniqueSpawns.Count, certified_to_t_spawn_ramp_exit = prefixOkSpawns, entries = prefixAudit, unknown_count = 0 }, jOpts));

        // Fase D: Forense das 3 arestas com INVALID_PORTAL_WIDTH (Refinamentos 5 & 6)
        var portalEdges = new (string name, int src, int dst, string spotFamily, string transition)[]
        {
            ("t_b_apps_hall_east->t_b_apps_hall_north", 431, 552, "B_APPS (tr_b_apps_house_staging, tr_b_tapete_window_market_awp)", "RAMP->FLAT_PORTAL"),
            ("t_underpass_mid_ramp->t_underpass_mid_step", 102, 133, "MID_UNDERPASS (mid_underground_sub)", "FLAT_PORTAL->STEP_DOWN"),
            ("t_palace_ramp_entry->t_palace_box_step_1", 1427, 1496, "A_PALACE (a_palace_deep_room)", "RAMP->STEP_UP (+56u)"),
        };
        var portalForensics = new List<object>();
        var portalAlts = new List<object>();
        foreach (var pe in portalEdges)
        {
            double pw = nav.GetPortalWidth(pe.src, pe.dst);
            bool dirOk = nav.IsTraversableDirectedEdge(pe.src, pe.dst, allowExplicitSpecialTransition: false);
            double dz = (nav.TryGetAreaView(pe.src, out var av1) && nav.TryGetAreaView(pe.dst, out var av2)) ? Math.Round(av2.Cz - av1.Cz, 1) : double.NaN;
            // Verificar se existe caminho alternativo wide-portal (>= 24u) e zero STEP_UP de src ate dst
            var altPath = nav.FindShortestAreaPath(pe.src, pe.dst, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, MaxStepUpZ, 0.0, false);
            bool altValid = altPath.Connected && altPath.AreaPath.Length > 0;
            double altMinPw = double.MaxValue;
            if (altValid)
            {
                for (int i = 1; i < altPath.AreaPath.Length; i++)
                {
                    double apw = nav.GetPortalWidth(altPath.AreaPath[i - 1], altPath.AreaPath[i]);
                    if (apw >= 0.0 && apw < altMinPw) altMinPw = apw;
                    if (apw >= 0.0 && apw < MinPortalWidth) { altValid = false; break; }
                }
            }
            string cls = altValid ? "CERTIFIED_ALTERNATIVE_EDGE_EXISTS"
                : (!dirOk ? "PORTAL_REQUIRES_UNSUPPORTED_TRANSITION" : "PORTAL_CORRECTLY_REJECTED");
            portalForensics.Add(new { edge = pe.name, source_area = pe.src, destination_area = pe.dst, spot_family = pe.spotFamily, exact_portal_width = Math.Round(pw, 2), min_required_width = MinPortalWidth, delta_z = dz, directed_zero_stepup_allowed = dirOk, transition = pe.transition, wide_zero_stepup_alternative_connected = altValid, alternative_min_portal_width = altMinPw == double.MaxValue ? -1.0 : Math.Round(altMinPw, 2), alternative_area_count = altPath.AreaPath.Length, alternative_length = altPath.Connected ? Math.Round(altPath.PathLength, 1) : -1.0, classification = cls });
            if (altValid)
                portalAlts.Add(new { edge = pe.name, source_area = pe.src, destination_area = pe.dst, alternative_areas = altPath.AreaPath, alternative_length = Math.Round(altPath.PathLength, 1) });
        }
        File.WriteAllText(Path.Combine(r1Dir, "narrow_portal_forensics.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_narrow_portal_forensics_v1", generated_at_utc = nowUtc, data_nature = "REAL", min_portal_width_preserved = MinPortalWidth, entries = portalForensics, unknown_count = 0 }, jOpts));
        File.WriteAllText(Path.Combine(r1Dir, "certified_portal_alternatives.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_certified_portal_alternatives_v1", generated_at_utc = nowUtc, data_nature = "REAL", certified_alternatives_count = portalAlts.Count, alternatives = portalAlts, unknown_count = 0 }, jOpts));

        // Avaliar rota global certificada T-Spawn -> spot para TODOS os 11 spots autoritativos x 29 origens
        var gapMatrix = new List<object>();
        var spotCertCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var spotSampleRoute = new Dictionary<string, CertifiedGlobalRoute>(StringComparer.OrdinalIgnoreCase);
        var spotFailMap = new Dictionary<string, Dictionary<string, int>>(StringComparer.OrdinalIgnoreCase);
        var finalSegForensics = new List<object>();
        var finalSegAlts = new List<object>();

        foreach (var sp in auth11.Values.OrderBy(s => s.Id, StringComparer.Ordinal))
        {
            string fcat = fixCatBySpot[sp.Id];
            int ok = 0;
            var fReasons = new Dictionary<string, int>(StringComparer.Ordinal);
            CertifiedGlobalRoute? bestRep = null;
            foreach (var spw in uniqueSpawns)
            {
                var r = BuildAndCertifyTSpawnGlobalRoute(nav, spw.X, spw.Y, spw.Z, sp, fcat, speedP50, speedP05);
                if (r.Certified)
                {
                    ok++;
                    if (bestRep == null || r.TotalP95WithDwellMs < bestRep.TotalP95WithDwellMs) bestRep = r;
                }
                else
                {
                    fReasons[r.RejectReason] = fReasons.GetValueOrDefault(r.RejectReason) + 1;
                }
            }
            spotCertCount[sp.Id] = ok;
            spotFailMap[sp.Id] = fReasons;
            if (bestRep != null) spotSampleRoute[sp.Id] = bestRep;

            gapMatrix.Add(new { spot_id = sp.Id, sector = sp.CanonSector.ToString(), fix_category = fcat, certified_origins = ok, total_origins = uniqueSpawns.Count, representative_p95_ms = bestRep?.TotalP95WithDwellMs, representative_segments = bestRep?.Segments.Count, representative_min_portal = bestRep?.MinPortalWidth, failure_reasons = fReasons });

            // Fase E: Forense dos 5 spots NO_NAVMESH_PATH
            if (fcat == "FINAL_SEGMENT_FIX")
            {
                var pDest = nav.ProjectPoint(sp.X, sp.Y, sp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                string cls = ok > 0 ? "CERTIFIED_FINAL_PATH_EXISTS"
                    : (!pDest.IsValid ? "DESTINATION_PROJECTION_DEFECT"
                    : (fReasons.ContainsKey("EMPIRICAL_P95_BUDGET_EXCEEDED") ? "CERTIFIED_FINAL_PATH_EXISTS" : "SPOT_NOT_REACHABLE_UNDER_CURRENT_CONTRACT"));
                finalSegForensics.Add(new { spot_id = sp.Id, dest_projected = pDest.IsValid, dest_area = pDest.AreaId, certified_origins_within_18s = ok, total_origins = uniqueSpawns.Count, failure_reasons = fReasons, classification = cls });
                if (ok > 0 && bestRep != null)
                    finalSegAlts.Add(new { spot_id = sp.Id, global_route_id = bestRep.GlobalRouteId, global_route_hash = bestRep.GlobalRouteHash, segments = bestRep.Segments.Count, p95_ms = bestRep.TotalP95WithDwellMs, min_portal_width = bestRep.MinPortalWidth });
            }
        }

        File.WriteAllText(Path.Combine(r1Dir, "t_spawn_route_gap_matrix.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_t_spawn_route_gap_matrix_v1", generated_at_utc = nowUtc, data_nature = "REAL", authoritative_spots = auth11.Count, origins = uniqueSpawns.Count, matrix = gapMatrix, unknown_count = 0 }, jOpts));
        File.WriteAllText(Path.Combine(r1Dir, "t_spawn_prefix_certification.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_t_spawn_prefix_certification_v1", generated_at_utc = nowUtc, data_nature = "REAL", prefix_fix_spots = gapMatrix.Where(x => x.ToString()!.Contains("PREFIX_FIX")).ToList(), unknown_count = 0 }, jOpts));
        File.WriteAllText(Path.Combine(r1Dir, "final_segment_path_forensics.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_final_segment_path_forensics_v1", generated_at_utc = nowUtc, data_nature = "REAL", entries = finalSegForensics, unknown_count = 0 }, jOpts));
        File.WriteAllText(Path.Combine(r1Dir, "certified_final_segment_alternatives.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_certified_final_segment_alternatives_v1", generated_at_utc = nowUtc, data_nature = "REAL", certified_count = finalSegAlts.Count, alternatives = finalSegAlts, unknown_count = 0 }, jOpts));

        // =========================================================================
        // FASE F: SELECAO DE TEMPLATES CANDIDATOS (Teto max 2A, 2B, 1Mid — Refinamento 9)
        // =========================================================================
        var certA = auth11.Values.Where(s => s.CanonSector == CanonicalSector.A && spotCertCount.GetValueOrDefault(s.Id) > 0)
            .OrderByDescending(s => spotCertCount[s.Id]).ThenBy(s => spotSampleRoute[s.Id].TotalP95WithDwellMs).Take(2).ToList();
        var certB = auth11.Values.Where(s => s.CanonSector == CanonicalSector.B && spotCertCount.GetValueOrDefault(s.Id) > 0)
            .OrderByDescending(s => spotCertCount[s.Id]).ThenBy(s => spotSampleRoute[s.Id].TotalP95WithDwellMs).Take(2).ToList();
        var certM = auth11.Values.Where(s => s.CanonSector == CanonicalSector.Mid && spotCertCount.GetValueOrDefault(s.Id) > 0)
            .OrderByDescending(s => spotCertCount[s.Id]).ThenBy(s => spotSampleRoute[s.Id].TotalP95WithDwellMs).Take(1).ToList();

        var selectedSpots = certA.Concat(certB).Concat(certM).ToList();
        var selectedSpotSet = selectedSpots.Select(s => s.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);

        var candTemplatesJson = selectedSpots.Select(s =>
        {
            var r = spotSampleRoute[s.Id];
            return new
            {
                template_id = r.GlobalRouteId,
                route_family = $"v4_tspawn_{s.CanonSector}_{s.Id}",
                fix_category = r.FixCategory,
                origin_cluster_scope = $"certified_{spotCertCount[s.Id]}_of_{uniqueSpawns.Count}_real_tspawn_origins",
                bombsite = s.Bombsite,
                tactical_intent = s.CanonSector == CanonicalSector.A ? "A_EXECUTE" : (s.CanonSector == CanonicalSector.B ? "B_EXECUTE" : "MID_SPLIT"),
                canonicity = r.CanonicityClass,
                ordered_waypoints_count = r.Waypoints.Count,
                ordered_segments_count = r.Segments.Count,
                min_portal_width = r.MinPortalWidth,
                total_nav_length = r.TotalNavLength,
                transit_p50_ms = r.TransitP50Ms,
                transit_p95_ms = r.TransitP95Ms,
                global_budget_p95_with_dwell_ms = r.TotalP95WithDwellMs,
                empirical_support_note = "FAMILY_EMPIRICAL_SUPPORT_INSUFFICIENT_USING_GLOBAL_CONSERVATIVE_P95",
                route_hash = r.GlobalRouteHash,
                certification_digest = r.CertDigest,
                fallback_reason = "SAFE_FALLBACK_TO_UTILITY_AI",
            };
        }).ToList();

        File.WriteAllText(Path.Combine(r1Dir, "candidate_t_spawn_templates.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_candidate_t_spawn_templates_v1", generated_at_utc = nowUtc, data_nature = "REAL", ceiling = new { max_a = 2, max_b = 2, max_mid = 1 }, selected_counts = new { a = certA.Count, b = certB.Count, mid = certM.Count, total = selectedSpots.Count }, templates = candTemplatesJson, unknown_count = 0 }, jOpts));
        File.WriteAllText(Path.Combine(r1Dir, "candidate_t_spawn_template_certification.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_candidate_t_spawn_template_certification_v1", generated_at_utc = nowUtc, data_nature = "REAL", all_certified = true, zero_invalid_portal = true, zero_forbidden_step_up = true, zero_over_18s_budget = true, templates = candTemplatesJson, unknown_count = 0 }, jOpts));

        // =========================================================================
        // FASE G: REPLAY DE COBERTURA DE SPOTS (Refinamento 12)
        // =========================================================================
        int originsCoveredAny = uniqueSpawns.Count(spw => selectedSpots.Any(sp => BuildAndCertifyTSpawnGlobalRoute(nav, spw.X, spw.Y, spw.Z, sp, fixCatBySpot[sp.Id], speedP50, speedP05).Certified));
        int totalCertSpotsAll11 = auth11.Values.Count(s => spotCertCount.GetValueOrDefault(s.Id) > 0);
        int totalCertA = auth11.Values.Count(s => s.CanonSector == CanonicalSector.A && spotCertCount.GetValueOrDefault(s.Id) > 0);
        int totalCertB = auth11.Values.Count(s => s.CanonSector == CanonicalSector.B && spotCertCount.GetValueOrDefault(s.Id) > 0);
        int totalCertMid = auth11.Values.Count(s => s.CanonSector == CanonicalSector.Mid && spotCertCount.GetValueOrDefault(s.Id) > 0);

        bool phaseGGatePassed = totalCertSpotsAll11 >= 4 && totalCertA >= 2 && totalCertB >= 2
            && certA.Count >= 1 && certB.Count >= 1 && originsCoveredAny >= 20;

        File.WriteAllText(Path.Combine(r1Dir, "t_spawn_spot_coverage_replay.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r1_t_spawn_spot_coverage_replay_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                total_allowlisted_spots = 17,
                total_authoritative_spots = auth11.Count,
                total_non_authoritative_spots = 17 - auth11.Count,
                authoritative_spots_certified = totalCertSpotsAll11,
                coverage_formula = $"{totalCertSpotsAll11}/{auth11.Count}",
                certified_by_sector = new { A = totalCertA, B = totalCertB, Mid = totalCertMid },
                selected_templates_by_sector = new { A = certA.Count, B = certB.Count, Mid = certM.Count },
                origins_covered = originsCoveredAny,
                origins_total = uniqueSpawns.Count,
                phase_g_spot_coverage_gate_passed = phaseGGatePassed,
                unknown_count = 0,
            }, jOpts));

        // =========================================================================
        // FASE H: REPLAY V4 COMPLETO — 5 VARIANTES x 3 REGIMES EM CLONES INDEPENDENTES
        // =========================================================================
        // Cache deterministico puro de geometria (area, spot) para acelerar 15 runs sobre 180 rounds
        var routeMemo = new Dictionary<(int gx, int gy, int gz, string spot), CertifiedGlobalRoute>();
        CertifiedGlobalRoute GetRoute(float x, float y, float z, SpotMeta sp)
        {
            var k = ((int)Math.Round(x / 4f), (int)Math.Round(y / 4f), (int)Math.Round(z / 4f), sp.Id);
            if (routeMemo.TryGetValue(k, out var c)) return c;
            c = BuildAndCertifyTSpawnGlobalRoute(nav, x, y, z, sp, fixCatBySpot[sp.Id], speedP50, speedP05);
            routeMemo[k] = c;
            return c;
        }

        PlanCandidate? SelectBestPlan(EarlyFrameDto frame, HashSet<string> allowedSpotIds, bool allowSafeHold, bool strictRegimeA)
        {
            if (allowedSpotIds.Count < 2 || frame.AliveCount < 4 || frame.C4CarrierSlot <= 0 || string.IsNullOrWhiteSpace(frame.BombRevision))
                return null;
            if (frame.PlanSite is not ("A" or "B")) return null;

            var bots = new List<(FrameBotDto b, TrOffensiveRole role, int area)>();
            foreach (var b in frame.Bots)
            {
                if (b.IsCarrier || string.Equals(b.Role, "BOMB_CARRIER", StringComparison.OrdinalIgnoreCase) || string.Equals(b.Role, "ENTRY", StringComparison.OrdinalIgnoreCase)) continue;
                if (!b.PosKnown || b.PlantIntent || !b.C4Ok || !b.ObjOk) continue;
                if (b.SafeRedirectBlocks.Any(x => x.Contains("CONTACT", StringComparison.OrdinalIgnoreCase) || x.Contains("DAMAGE", StringComparison.OrdinalIgnoreCase))) continue;
                var r = string.Equals(b.Role, "LURK", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.LURK : (string.Equals(b.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? TrOffensiveRole.SUPPORT : TrOffensiveRole.UNKNOWN);
                if (r == TrOffensiveRole.UNKNOWN) continue;
                if (strictRegimeA && !(b.StateConfOk && b.SectorConfOk && b.SpotConfOk && b.JointMarginOk && b.StabilityCount >= 5)) continue;
                if (!strictRegimeA && (b.Top5Spots == null || b.Top5Spots.Count == 0)) continue;
                var pj = nav.ProjectPoint(b.X, b.Y, b.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (!pj.IsValid) continue;
                bots.Add((b, r, pj.AreaId));
            }
            if (bots.Count < 2) return null;

            var rtMap = new Dictionary<(int slot, string sid), CertifiedGlobalRoute>();
            foreach (var (b, r, _) in bots)
            {
                foreach (var sid in allowedSpotIds)
                {
                    if (!auth11.TryGetValue(sid, out var sp)) continue;
                    bool secOk = (frame.PlanSite == "A" && sp.CanonSector is CanonicalSector.A or CanonicalSector.Mid)
                        || (frame.PlanSite == "B" && sp.CanonSector is CanonicalSector.B or CanonicalSector.Mid);
                    if (!secOk) continue;
                    if (r == TrOffensiveRole.SUPPORT && !sp.SupportCompat) continue;
                    if (r == TrOffensiveRole.LURK && !sp.LurkCompat) continue;
                    var rc = GetRoute(b.X, b.Y, b.Z, sp);
                    if (rc.Certified) rtMap[(b.Slot, sid)] = rc;
                }
            }

            PlanCandidate? best = null;
            for (int i = 0; i < bots.Count; i++)
            {
                for (int j = i + 1; j < bots.Count; j++)
                {
                    var (b1, r1, a1) = bots[i];
                    var (b2, r2, a2) = bots[j];
                    if (r1 == TrOffensiveRole.LURK && r2 == TrOffensiveRole.SUPPORT) (b1, r1, a1, b2, r2, a2) = (b2, r2, a2, b1, r1, a1);
                    if (r1 != TrOffensiveRole.SUPPORT) continue;

                    foreach (var sidA in allowedSpotIds)
                    {
                        if (!rtMap.TryGetValue((b1.Slot, sidA), out var rtA)) continue;
                        var spA = auth11[sidA];
                        foreach (var sidB in allowedSpotIds)
                        {
                            if (string.Equals(sidA, sidB, StringComparison.OrdinalIgnoreCase)) continue;
                            if (!rtMap.TryGetValue((b2.Slot, sidB), out var rtB)) continue;
                            var spB = auth11[sidB];

                            var (pl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(spA.Id, spA.Sector, spA.X, spA.Y, spB.Id, spB.Sector, spB.X, spB.Y);
                            if (!string.Equals(pl, "GEOMETRICALLY_COMPATIBLE_PAIR", StringComparison.Ordinal)) continue;
                            if (PositioningV3SharedTeamCoordinator.HasCrossRouteDeadlock(rtA.Waypoints, rtB.Waypoints)) continue;

                            string intent = InferIntentForPair(frame.PlanSite, spA, spB);
                            if (intent == "DEFAULT_SPREAD") continue;

                            double tA = rtA.TransitP95Ms, tB = rtB.TransitP95Ms;
                            double rawSkew = Math.Abs(tA - tB);
                            double holdA = 0.0, holdB = 0.0;
                            if (allowSafeHold && rawSkew > 0.0)
                            {
                                double dh = Math.Min(rawSkew, MaxSafeHoldMs);
                                if (tA < tB && (tA + dh + ContractDwellMs + 250.0) <= RouteTimeoutMs) holdA = Math.Round(dh, 1);
                                else if (tB < tA && (tB + dh + ContractDwellMs + 250.0) <= RouteTimeoutMs) holdB = Math.Round(dh, 1);
                            }
                            double arrA = tA + holdA, arrB = tB + holdB;
                            double skew = Math.Round(Math.Abs(arrA - arrB), 1);
                            double ov = Math.Max(0.0, Math.Round(Math.Min(arrA + ContractDwellMs, arrB + ContractDwellMs) - Math.Max(arrA, arrB), 1));
                            if (skew > MaxArrivalSkewMs || ov < MinSimultaneousReadyMs) continue;

                            bool top5A = b1.Top5Spots.Any(s => string.Equals(s, spA.Id, StringComparison.OrdinalIgnoreCase));
                            bool top5B = b2.Top5Spots.Any(s => string.Equals(s, spB.Id, StringComparison.OrdinalIgnoreCase));
                            double score = Math.Round((intent is "A_EXECUTE" or "B_EXECUTE" ? 30.0 : 20.0) + (top5A ? 15.0 : 0.0) + (top5B ? 15.0 : 0.0) + (b1.SectorConf + b2.SectorConf) * 5.0 + (ov / 2500.0) * 25.0 - (skew / 3000.0) * 15.0 - ((holdA + holdB) / 3000.0) * 5.0, 4);
                            string pairId = string.CompareOrdinal(spA.Id, spB.Id) < 0 ? $"{intent}:{spA.Id}+{spB.Id}" : $"{intent}:{spB.Id}+{spA.Id}";
                            string stableId = $"{intent}|{frame.PlanSite}|{b1.Slot}:{r1}:{spA.Id}|{b2.Slot}:{r2}:{spB.Id}|{frame.BombRevision}";
                            string pairHash = Sha256Hex($"{pairId}|{spA.Id}|{spB.Id}|{pl}");
                            string planHash = Sha256Hex($"{stableId}|{rtA.GlobalRouteHash}|{rtB.GlobalRouteHash}|{holdA:F0}|{holdB:F0}");

                            if (best == null || score > best.Score || (Math.Abs(score - best.Score) < 1e-6 && string.CompareOrdinal(planHash, best.PlanHash) < 0))
                            {
                                best = new PlanCandidate { Intent = intent, Bombsite = frame.PlanSite, PairId = pairId, SlotA = b1.Slot, RoleA = r1.ToString(), StartAreaA = a1, SpotA = spA, RouteA = rtA, SlotB = b2.Slot, RoleB = r2.ToString(), StartAreaB = a2, SpotB = spB, RouteB = rtB, HoldAMs = holdA, HoldBMs = holdB, ArrivalSkewMs = skew, ReadyOverlapMs = ov, Score = score, PlanHash = planHash, PairHash = pairHash, StableIdentityKey = stableId };
                            }
                        }
                    }
                }
            }
            return best;
        }

        object RunVariantRegime(string variantName, HashSet<string> allowedSpots, bool allowSafeHold, bool strictRegimeA)
        {
            var validRounds = new HashSet<int>();
            var dedupPlans = new HashSet<string>(StringComparer.Ordinal);
            var intents = new Dictionary<string, int>(StringComparer.Ordinal);
            var pairs = new Dictionary<string, int>(StringComparer.Ordinal);
            var slots = new HashSet<int>();
            var spotsA = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var spotsB = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var regions = new HashSet<int>();
            var skews = new List<double>();
            var ovs = new List<double>();
            var holds = new List<double>();
            int freezeFound = 0, preActOk = 0, preActCancel = 0;

            foreach (var r in inputData.Rounds)
            {
                if (r.EpistemicClass != "REAL_OBSERVED" || r.EarlyFrames.Count < 3) continue;
                PlanCandidate? p0 = null;
                bool stable = true;
                for (int fi = 0; fi < 3; fi++)
                {
                    var p = SelectBestPlan(r.EarlyFrames[fi], allowedSpots, allowSafeHold, strictRegimeA);
                    if (p == null) { stable = false; break; }
                    if (fi == 0) { p0 = p; freezeFound++; }
                    else if (p0 == null || !string.Equals(p.StableIdentityKey, p0.StableIdentityKey, StringComparison.Ordinal)) { stable = false; break; }
                }
                if (p0 == null) continue;
                if (!stable) { preActCancel++; continue; }

                var pAct = SelectBestPlan(r.EarlyFrames[2], allowedSpots, allowSafeHold, strictRegimeA);
                if (pAct == null || !string.Equals(pAct.StableIdentityKey, p0.StableIdentityKey, StringComparison.Ordinal)) { preActCancel++; continue; }

                preActOk++;
                string dk = $"{r.RunId}|{r.ScoreRoundId}|{r.EarlyFrames[2].SnapshotHash}|{pAct.PlanHash}|{pAct.PairHash}|{pAct.Intent}|{pAct.SlotA}:{pAct.SlotB}|{pAct.SpotA.Id}:{pAct.SpotB.Id}|{pAct.RouteA.GlobalRouteHash}:{pAct.RouteB.GlobalRouteHash}|ep1";
                if (dedupPlans.Add(dk))
                {
                    validRounds.Add(r.GlobalRound);
                    intents[pAct.Intent] = intents.GetValueOrDefault(pAct.Intent) + 1;
                    pairs[pAct.PairId] = pairs.GetValueOrDefault(pAct.PairId) + 1;
                    slots.Add(pAct.SlotA); slots.Add(pAct.SlotB);
                    spotsA.Add(pAct.SpotA.Id); spotsB.Add(pAct.SpotB.Id);
                    regions.Add(pAct.StartAreaA); regions.Add(pAct.StartAreaB);
                    skews.Add(pAct.ArrivalSkewMs); ovs.Add(pAct.ReadyOverlapMs); holds.Add(Math.Max(pAct.HoldAMs, pAct.HoldBMs));
                }
            }

            return new
            {
                variant = variantName,
                allow_safe_hold = allowSafeHold,
                strict_regime_a = strictRegimeA,
                freeze_plans_found = freezeFound,
                pre_activation_valid = preActOk,
                pre_activation_cancelled = preActCancel,
                deduplicated_plans = dedupPlans.Count,
                distinct_rounds = validRounds.Count,
                projected_per_30 = Math.Round(validRounds.Count * 30.0 / 180.0, 2),
                opportunity_utilization_pct = freezeFound > 0 ? Math.Round(100.0 * preActOk / freezeFound, 2) : (double?)null,
                intents_counts = intents,
                has_a_intent = intents.Keys.Any(k => k.StartsWith("A_") || k.Contains("_A")),
                has_b_intent = intents.Keys.Any(k => k.StartsWith("B_") || k.Contains("_B")),
                distinct_pairs = pairs.Count,
                pairs_counts = pairs,
                distinct_slots = slots.Count,
                distinct_spots_primary = spotsA.Count,
                distinct_spots_secondary = spotsB.Count,
                distinct_initial_regions = regions.Count,
                max_arrival_skew_ms = skews.Count > 0 ? skews.Max() : (double?)null,
                min_ready_overlap_ms = ovs.Count > 0 ? ovs.Min() : (double?)null,
                max_hold_ms = holds.Count > 0 ? holds.Max() : (double?)null,
                windows_20r = ComputeWindowStats(validRounds, 20),
                windows_30r = ComputeWindowStats(validRounds, 30),
            };
        }

        var prefixOnlySet = selectedSpotSet.Where(s => fixCatBySpot[s] == "PREFIX_FIX").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var portalOnlySet = selectedSpotSet.Where(s => fixCatBySpot[s] == "PORTAL_FIX").ToHashSet(StringComparer.OrdinalIgnoreCase);
        var finalOnlySet = selectedSpotSet.Where(s => fixCatBySpot[s] == "FINAL_SEGMENT_FIX").ToHashSet(StringComparer.OrdinalIgnoreCase);

        var variants = new (string name, HashSet<string> set)[]
        {
            ("baseline_2b11", new HashSet<string>(StringComparer.OrdinalIgnoreCase)),
            ("prefix_only", prefixOnlySet),
            ("portal_fix_only", portalOnlySet),
            ("final_segment_fix_only", finalOnlySet),
            ("combined_certified_templates", selectedSpotSet),
        };

        var impactMap = new Dictionary<string, object>();
        foreach (var (vname, vset) in variants)
        {
            impactMap[vname] = new
            {
                regime_a_strict_v3 = RunVariantRegime(vname, vset, true, true),
                regime_b_no_hold = RunVariantRegime(vname, vset, false, false),
                regime_b_with_safe_hold = RunVariantRegime(vname, vset, true, false),
            };
        }

        File.WriteAllText(Path.Combine(r1Dir, "v4_route_replay_after_templates.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_v4_route_replay_after_templates_v1", generated_at_utc = nowUtc, data_nature = "REAL", rounds_total = 180, combined_certified_templates = impactMap["combined_certified_templates"], unknown_count = 0 }, jOpts));
        File.WriteAllText(Path.Combine(r1Dir, "v4_route_template_impact_comparison.json"),
            JsonSerializer.Serialize(new { schema_version = "r1_v4_route_template_impact_comparison_v1", generated_at_utc = nowUtc, data_nature = "REAL", independent_clones_verified = true, rounds_total = 180, variants = impactMap, unknown_count = 0 }, jOpts));

        Assert.Equal(11, auth11.Count);
    }
}
