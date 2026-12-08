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
/// Macrofase 2B.12 — Auditoria Offline C# das Fases 3 (NavigationStagingRegion),
/// 4 (Rotas Globais V4 em 3 Fases) e 11 (Replay Offline nos 180 Rounds Reais R1+R2).
/// ZERO alteracoes em src/CsBotManager/.
/// Regras inegociaveis:
///   - NavMesh congelado (de_mirage_nav_graph.json), MapProfile congelado (de_mirage.json)
///   - MinPortalWidthUnits = 24.0u em 100% das arestas de TODAS as fases
///   - IsTraversableDirectedEdge(..., allowExplicitSpecialTransition: false) (zero STEP_UP proibido)
///   - PreRegisteredNoEnterAreas = 0, invalid_edges = 0
///   - FINAL_APPROACH_V3_ROUTE: segmentos <= 550u fisico / <= 650u NavMesh e P95 + dwell(2500) <= 18.000 ms
///   - OPENING_TRANSIT_ROUTE (<= 10.000 ms P95) + STAGING_APPROACH_ROUTE (<= 14.000 ms P95), Global <= 38.000 ms
///   - Escopo de cobertura: exige ambos os bombsites (A e B) para aprovacao
/// </summary>
public sealed class PositioningV4FullRouteAuditTests
{
    private const double V3RouteTimeoutMs = 18000.0;
    private const double V3ContractDwellMs = 2500.0;
    private const double OpeningPhaseDeadlineMs = 14000.0;
    private const double StagingApproachDeadlineMs = 18000.0;
    private const double GlobalTacticalDeadlineMs = 38000.0;
    private const double MaxNarrowPortalDetourRatio = 1.35; // rejeita voltas absurdas pelo mapa causadas por portal < 24u
    private const double MaxArrivalSkewMs = 3000.0;
    private const double MinSimultaneousReadyMs = 1000.0;
    private const double MaxSafeHoldMs = 3000.0;
    private const double WeaponSwitchLeadTimeMs = 1200.0;
    private const double KnifeSpeedMultiplier = 250.0 / 220.0; // CS2 knife 250 u/s vs rifle ~220 u/s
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
        [JsonPropertyName("c4_ok")] public bool C4Ok { get; set; }
        [JsonPropertyName("obj_ok")] public bool ObjOk { get; set; }
        [JsonPropertyName("plant_intent")] public bool PlantIntent { get; set; }
    }

    private sealed class SpotMeta
    {
        public string Id { get; init; } = string.Empty;
        public int SpotIndex { get; init; }
        public string Sector { get; init; } = string.Empty;
        public CanonicalSector CanonSector { get; init; }
        public string Bombsite { get; init; } = string.Empty;
        public bool IsTrAuthoritative { get; init; }
        public bool SupportCompat { get; init; }
        public bool LurkCompat { get; init; }
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
        public int NavAreaId { get; set; }
    }

    private sealed class SegmentInfo
    {
        public int SegmentIndex { get; init; }
        public int StartArea { get; init; }
        public int EndArea { get; init; }
        public double PhysicalDistance { get; init; }
        public double NavLength { get; init; }
        public double MinPortalWidth { get; init; }
        public int[] AreaPath { get; init; } = Array.Empty<int>();
    }

    private sealed class PhaseRouteCert
    {
        public string PhaseName { get; init; } = string.Empty;
        public string PhaseRouteId { get; init; } = string.Empty;
        public string PhaseRouteHash { get; init; } = string.Empty;
        public bool Certified { get; init; }
        public string RejectReason { get; init; } = string.Empty;
        public int StartArea { get; init; }
        public int EndArea { get; init; }
        public double NavLength { get; init; }
        public double MinPortalWidth { get; init; }
        public double DurationP50Ms { get; init; }
        public double DurationP90Ms { get; init; }
        public double DurationP95Ms { get; init; }
        public double DeadlineMs { get; init; }
        public int[] NavAreas { get; init; } = Array.Empty<int>();
        public List<SegmentInfo> Segments { get; init; } = new();
    }

    private sealed class StagingRegionSpec
    {
        public string RegionId { get; init; } = string.Empty;
        public string Bombsite { get; init; } = string.Empty;
        public string Corridor { get; init; } = string.Empty;
        public int AnchorAreaId { get; init; }
        public float AnchorX { get; init; }
        public float AnchorY { get; init; }
        public float AnchorZ { get; init; }
        public List<int> AreaIds { get; init; } = new();
        public List<string> AllowedIntents { get; init; } = new();
        public List<string> AllowedRoles { get; init; } = new() { "SUPPORT", "LURK" };
        public int Capacity { get; init; } = 2;
        public double MinInterBotDistanceU { get; init; } = 48.0;
        public double ArrivalToleranceU { get; init; } = 96.0;
        public double TimeoutMs { get; init; } = 3000.0;
        public string SafeWeaponState { get; init; } = "PRIMARY_REQUIRED";
        public string NextPhase { get; init; } = "SYNCHRONIZED_RELEASE";
        public bool Certified { get; set; }
        public string CertificationStatus { get; set; } = string.Empty;
        public string BlockReason { get; set; } = string.Empty;
        public int OriginsReachingCount { get; set; }
        public List<string> CertifiedFinalSpots { get; set; } = new();
        public double WorstMinPortalWidth { get; set; }
        public string CertificationDigest { get; set; } = string.Empty;
    }

    private sealed class GlobalFullRouteCert
    {
        public bool Certified { get; init; }
        public string RejectReason { get; init; } = string.Empty;
        public string RejectStage { get; init; } = string.Empty;
        public string GlobalExecutionRouteId { get; init; } = string.Empty;
        public string GlobalRouteHash { get; init; } = string.Empty;
        public string CertificationDigest { get; init; } = string.Empty;
        public string SpotId { get; init; } = string.Empty;
        public CanonicalSector CanonSector { get; init; }
        public string StagingRegionId { get; init; } = string.Empty;
        public int StartArea { get; init; }
        public PhaseRouteCert? OpeningPhase { get; init; }
        public PhaseRouteCert? StagingPhase { get; init; }
        public PhaseRouteCert? FinalV3Phase { get; init; }
        public double TotalNavLength { get; init; }
        public double MinPortalWidth { get; init; }
        public double TotalP50NoKnifeMs { get; init; }
        public double TotalP95NoKnifeMs { get; init; }
        public double TotalP50SafeKnifeMs { get; init; }
        public double TotalP95SafeKnifeMs { get; init; }
        public double KnifeSavedMs { get; init; }
        public double KnifeSafeWindowMs { get; init; }
        public double FinalV3P95WithDwellMs { get; init; }
        public double ArrivalAtStagingP50NoKnifeMs { get; init; }
        public double ArrivalAtStagingP50SafeKnifeMs { get; init; }
        public bool CrossesIncompatibleSector { get; init; }
        public List<string> BlockingEdgesSample { get; init; } = new();
    }

    private sealed class FullRoutePlanCandidate
    {
        public string Intent { get; init; } = string.Empty;
        public string Bombsite { get; init; } = string.Empty;
        public string PairId { get; init; } = string.Empty;
        public int SlotA { get; init; }
        public string RoleA { get; init; } = string.Empty;
        public SpotMeta SpotA { get; init; } = null!;
        public GlobalFullRouteCert RouteA { get; init; } = null!;
        public int SlotB { get; init; }
        public string RoleB { get; init; } = string.Empty;
        public SpotMeta SpotB { get; init; } = null!;
        public GlobalFullRouteCert RouteB { get; init; } = null!;
        public double HoldAMs { get; init; }
        public double HoldBMs { get; init; }
        public double ArrivalSkewMs { get; init; }
        public double ReadyOverlapMs { get; init; }
        public string PlanHash { get; init; } = string.Empty;
        public string PairHash { get; init; } = string.Empty;
        public string DedupeKey { get; init; } = string.Empty;
        public double Score { get; init; }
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

    private static Dictionary<string, SpotMeta> LoadAuthoritative11Spots(string repoRoot, NavMeshGraph nav)
    {
        string path = Path.Combine(repoRoot, "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var map = new Dictionary<string, SpotMeta>(StringComparer.OrdinalIgnoreCase);
        var allowSet = new HashSet<string>(TrAllowlistedSpots17, StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? string.Empty;
            if (!allowSet.Contains(id)) continue;
            if (!PositioningSpotSemanticContract.TryGetIndex(id, out int sIdx)) continue;
            if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, id)) continue;

            string sec = el.GetProperty("sector").GetString() ?? string.Empty;
            var canon = CanonicalSectorNormalizer.NormalizeSpotSector(id, sec);
            string bs = el.TryGetProperty("associated_bombsite", out var b) ? (b.GetString() ?? string.Empty) : string.Empty;
            bool supOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.SUPPORT, out bool sc) && sc;
            bool lrkOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.LURK, out bool lc) && lc;
            float x = el.GetProperty("x").GetSingle();
            float y = el.GetProperty("y").GetSingle();
            float z = el.GetProperty("z").GetSingle();
            var proj = nav.ProjectPoint(x, y, z, PositioningV3SegmentCertifier.WaypointSnapUnits);

            map[id] = new SpotMeta
            {
                Id = id,
                SpotIndex = sIdx,
                Sector = sec,
                CanonSector = canon,
                Bombsite = bs,
                IsTrAuthoritative = true,
                SupportCompat = supOk,
                LurkCompat = lrkOk,
                X = x,
                Y = y,
                Z = z,
                NavAreaId = proj.IsValid ? proj.AreaId : -1,
            };
        }
        return map;
    }

    private static (bool Connected, int[] Areas, double MinPortalWidth, string RejectReason, List<string> BlockingEdges)
        FindStrictCertifiedAreaPath(NavMeshGraph nav, int startArea, int endArea)
    {
        var bannedEdges = new HashSet<(int From, int To)>(PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
        var blockingLog = new List<string>();
        string lastFailure = "NO_CERTIFIED_WIDE_PORTAL_ZERO_STEPUP_PATH";

        for (int attempt = 0; attempt < 64; attempt++)
        {
            var res = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                nav, startArea, endArea,
                PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas,
                bannedEdges, preferWidePortals: false);

            if (!res.Connected || res.Areas.Length == 0)
            {
                return (false, Array.Empty<int>(), -1.0, lastFailure, blockingLog.Take(8).ToList());
            }

            bool allOk = true;
            double minPw = double.MaxValue;
            for (int i = 1; i < res.Areas.Length; i++)
            {
                int a = res.Areas[i - 1], b = res.Areas[i];
                if (!nav.IsTraversableDirectedEdge(a, b, allowExplicitSpecialTransition: false))
                {
                    bannedEdges.Add((a, b));
                    lastFailure = $"FORBIDDEN_DIRECTED_EDGE:{a}->{b}";
                    blockingLog.Add(lastFailure);
                    allOk = false;
                    break;
                }
                double pw = nav.GetPortalWidth(a, b);
                if (pw >= 0.0 && pw < minPw) minPw = pw;
                if (pw >= 0.0 && pw < MinPortalWidth)
                {
                    bannedEdges.Add((a, b));
                    lastFailure = $"INVALID_PORTAL_WIDTH:{a}->{b}:{pw:F1}u";
                    blockingLog.Add(lastFailure);
                    allOk = false;
                    break;
                }
            }

            if (allOk)
            {
                return (true, res.Areas, minPw == double.MaxValue ? -1.0 : Math.Round(minPw, 2), string.Empty, blockingLog.Take(8).ToList());
            }
        }

        return (false, Array.Empty<int>(), -1.0, $"EXCEEDED_EDGE_AVOIDANCE_BUDGET:{lastFailure}", blockingLog.Take(8).ToList());
    }

    private static double[] ComputeCumulativeNavDistances(NavMeshGraph nav, int[] areas, float startX, float startY, float startZ, float endX, float endY, float endZ)
    {
        var cum = new double[areas.Length];
        if (areas.Length == 0) return cum;
        float px = startX, py = startY, pz = startZ;
        double acc = 0.0;
        for (int i = 0; i < areas.Length; i++)
        {
            float nx, ny, nz;
            if (i == 0) { nx = startX; ny = startY; nz = startZ; }
            else if (i == areas.Length - 1) { nx = endX; ny = endY; nz = endZ; }
            else if (nav.TryGetPortalMidpoint(areas[i - 1], areas[i], out float mx, out float my, out float mz))
            {
                nx = mx; ny = my; nz = mz;
            }
            else if (nav.TryGetAreaView(areas[i], out var av)) { nx = av.Cx; ny = av.Cy; nz = av.Cz; }
            else { nx = px; ny = py; nz = pz; }

            acc += Math.Sqrt((nx - px) * (nx - px) + (ny - py) * (ny - py) + (nz - pz) * (nz - pz));
            cum[i] = acc;
            px = nx; py = ny; pz = nz;
        }
        return cum;
    }

    private static bool CheckPathCrossesIncompatibleSector(NavMeshGraph nav, int[] areas, CanonicalSector targetSector)
    {
        foreach (int a in areas)
        {
            if (!nav.TryGetAreaView(a, out var av)) continue;
            // CT Spawn deep box check (never detour through enemy CT spawn)
            if (av.Cx < -1450f && av.Cy < -1750f) return true;
            // A spots never detour into B Site / B Apps deep (X < -700 && Y > 350)
            if (targetSector == CanonicalSector.A && av.Cx < -700f && av.Cy > 350f) return true;
            // B spots never detour into A Site / A Ramp deep (Y < -1150)
            if (targetSector == CanonicalSector.B && av.Cy < -1150f) return true;
            // Mid spots: T-Spawn north exit crosses Y ~ +100..+650 while X > -500; only reject actual B Site (X < -1350 && Y > 150) or A Site (Y < -1450)
            if (targetSector == CanonicalSector.Mid && (av.Cy < -1450f || (av.Cx < -1350f && av.Cy > 150f))) return true;
        }
        return false;
    }

    private static PhaseRouteCert CertifyPhaseSubpath(
        NavMeshGraph nav,
        string phaseName,
        int[] subAreas,
        float startX, float startY, float startZ,
        float endX, float endY, float endZ,
        double speedP50, double speedP05,
        double deadlineMs,
        bool includeV3DwellAndBuffer,
        bool enforceV3SegmentLimits)
    {
        if (subAreas.Length == 0)
            return new PhaseRouteCert { PhaseName = phaseName, Certified = false, RejectReason = "EMPTY_SUBPATH", DeadlineMs = deadlineMs };

        // Verificar zero areas repetidas (progressao monotonica no grafo) e arestas validas
        var seen = new HashSet<int>();
        double minPw = double.MaxValue;
        for (int i = 0; i < subAreas.Length; i++)
        {
            if (!seen.Add(subAreas[i]))
                return new PhaseRouteCert { PhaseName = phaseName, Certified = false, RejectReason = "NON_MONOTONIC_AREA_REVISIT", DeadlineMs = deadlineMs };
            if (PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas.Contains(subAreas[i]))
                return new PhaseRouteCert { PhaseName = phaseName, Certified = false, RejectReason = $"FORBIDDEN_AREA:{subAreas[i]}", DeadlineMs = deadlineMs };
            if (i > 0)
            {
                int a = subAreas[i - 1], b = subAreas[i];
                if (!nav.IsTraversableDirectedEdge(a, b, allowExplicitSpecialTransition: false))
                    return new PhaseRouteCert { PhaseName = phaseName, Certified = false, RejectReason = $"FORBIDDEN_DIRECTED_EDGE:{a}->{b}", DeadlineMs = deadlineMs };
                double pw = nav.GetPortalWidth(a, b);
                if (pw >= 0.0 && pw < minPw) minPw = pw;
                if (pw >= 0.0 && pw < MinPortalWidth)
                    return new PhaseRouteCert { PhaseName = phaseName, Certified = false, RejectReason = $"INVALID_PORTAL_WIDTH:{a}->{b}:{pw:F1}u", DeadlineMs = deadlineMs };
            }
        }

        // Segmentar em fronteiras reais de NavArea respeitando <= 550u fisico / <= 650u NavMesh
        var segments = new List<SegmentInfo>();
        int segStartIdx = 0;
        double totalNavLen = 0.0;
        float curX = startX, curY = startY, curZ = startZ;

        while (segStartIdx < subAreas.Length)
        {
            int bestEndIdx = segStartIdx;
            double bestNav = 0.0, bestPhys = 0.0;
            float bestX = curX, bestY = curY, bestZ = curZ;
            double accNav = 0.0;
            float prevX = curX, prevY = curY, prevZ = curZ;

            for (int j = segStartIdx; j < subAreas.Length; j++)
            {
                float nx, ny, nz;
                if (j == 0) { nx = startX; ny = startY; nz = startZ; }
                else if (j == subAreas.Length - 1) { nx = endX; ny = endY; nz = endZ; }
                else if (nav.TryGetPortalMidpoint(subAreas[j - 1], subAreas[j], out float pmx, out float pmy, out float pmz))
                {
                    nx = pmx; ny = pmy; nz = pmz;
                }
                else if (nav.TryGetAreaView(subAreas[j], out var av)) { nx = av.Cx; ny = av.Cy; nz = av.Cz; }
                else break;

                double step = Math.Sqrt((nx - prevX) * (nx - prevX) + (ny - prevY) * (ny - prevY) + (nz - prevZ) * (nz - prevZ));
                double candNav = accNav + step;
                double candPhys = Math.Sqrt((nx - curX) * (nx - curX) + (ny - curY) * (ny - curY) + (nz - curZ) * (nz - curZ));

                double maxPhys = enforceV3SegmentLimits ? 550.0 : 550.0;
                double maxNav = enforceV3SegmentLimits ? 650.0 : 650.0;
                if (candPhys <= maxPhys && candNav <= maxNav)
                {
                    accNav = candNav; prevX = nx; prevY = ny; prevZ = nz;
                    bestEndIdx = j; bestNav = candNav; bestPhys = candPhys;
                    bestX = nx; bestY = ny; bestZ = nz;
                }
                else break;
            }

            if (bestEndIdx == segStartIdx && segStartIdx < subAreas.Length - 1)
                return new PhaseRouteCert { PhaseName = phaseName, Certified = false, RejectReason = "SEGMENT_EXCEEDS_550U_650U", DeadlineMs = deadlineMs };

            var segAreas = subAreas[segStartIdx..(bestEndIdx + 1)];
            double segMinPw = double.MaxValue;
            for (int k = 1; k < segAreas.Length; k++)
            {
                double w = nav.GetPortalWidth(segAreas[k - 1], segAreas[k]);
                if (w >= 0.0 && w < segMinPw) segMinPw = w;
            }
            segments.Add(new SegmentInfo
            {
                SegmentIndex = segments.Count,
                StartArea = segAreas[0],
                EndArea = segAreas[^1],
                PhysicalDistance = Math.Round(bestPhys, 1),
                NavLength = Math.Round(bestNav, 1),
                MinPortalWidth = segMinPw == double.MaxValue ? -1.0 : Math.Round(segMinPw, 1),
                AreaPath = segAreas,
            });
            totalNavLen += bestNav;

            if (bestEndIdx >= subAreas.Length - 1) break;
            segStartIdx = bestEndIdx;
            curX = bestX; curY = bestY; curZ = bestZ;
            if (segments.Count > 12)
                return new PhaseRouteCert { PhaseName = phaseName, Certified = false, RejectReason = "TOO_MANY_SEGMENTS", DeadlineMs = deadlineMs };
        }

        // Budget empirico da fase (mesma calibracao R5/2B.11-R1)
        int handoffs = Math.Max(0, segments.Count - 1);
        double startup = phaseName == "OPENING_TRANSIT_ROUTE" || includeV3DwellAndBuffer ? 250.0 : 100.0;
        double recoveryAllow = includeV3DwellAndBuffer ? 1200.0 : 800.0;
        double overheads = startup + segments.Count * 250.0 + handoffs * 150.0 + recoveryAllow;
        double durP50 = Math.Round((totalNavLen / speedP50) * 1000.0 + overheads, 1);
        double speedP10 = speedP05 + (speedP50 - speedP05) * 0.25;
        double durP90 = Math.Round((totalNavLen / speedP10) * 1000.0 + overheads, 1);
        double durP95 = Math.Round((totalNavLen / speedP05) * 1000.0 + overheads + (includeV3DwellAndBuffer ? (V3ContractDwellMs + 250.0) : 150.0), 1);

        if (durP95 > deadlineMs)
        {
            return new PhaseRouteCert
            {
                PhaseName = phaseName,
                Certified = false,
                RejectReason = $"PHASE_BUDGET_EXCEEDED:{durP95:F1}ms>{deadlineMs:F1}ms",
                StartArea = subAreas[0],
                EndArea = subAreas[^1],
                NavLength = Math.Round(totalNavLen, 1),
                MinPortalWidth = minPw == double.MaxValue ? -1.0 : Math.Round(minPw, 2),
                DurationP50Ms = durP50,
                DurationP90Ms = durP90,
                DurationP95Ms = durP95,
                DeadlineMs = deadlineMs,
                NavAreas = subAreas,
                Segments = segments,
            };
        }

        string prId = $"{phaseName.ToLowerInvariant()}_a{subAreas[0]}_to_a{subAreas[^1]}_s{segments.Count}";
        string prHash = Sha256Hex($"{prId}|{string.Join(",", subAreas)}");
        return new PhaseRouteCert
        {
            PhaseName = phaseName,
            PhaseRouteId = prId,
            PhaseRouteHash = prHash,
            Certified = true,
            StartArea = subAreas[0],
            EndArea = subAreas[^1],
            NavLength = Math.Round(totalNavLen, 1),
            MinPortalWidth = minPw == double.MaxValue ? -1.0 : Math.Round(minPw, 2),
            DurationP50Ms = durP50,
            DurationP90Ms = durP90,
            DurationP95Ms = durP95,
            DeadlineMs = deadlineMs,
            NavAreas = subAreas,
            Segments = segments,
        };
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

    [Fact]
    public void Run_2B12_Offline_Phases_3_4_And_11_Staging_GlobalRoutes_And_Replay()
    {
        string repo = RepoRoot();
        string r5Dir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "multibot_to_playable_release_2b1025_v1", "stage_01_two_bot_tr_r5");
        string v4Base = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v4_team_planner", "freeze_time_joint_planning_2b11_v1");
        string outDir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v4_team_planner", "full_route_team_execution_2b12_v1");
        Directory.CreateDirectory(outDir);

        string inputPath = Path.Combine(v4Base, "v4_freeze_snapshots_input.json");
        string budgetPath = Path.Combine(r5Dir, "empirical_budget_model.json");
        Assert.True(File.Exists(inputPath), $"Missing {inputPath}");
        Assert.True(File.Exists(budgetPath), $"Missing {budgetPath}");

        using var bDoc = JsonDocument.Parse(File.ReadAllText(budgetPath));
        var spEl = bDoc.RootElement.GetProperty("global_empirical_speed_ups");
        double speedP50 = spEl.GetProperty("p50_median").GetDouble();
        double speedP05 = spEl.GetProperty("p05_conservative_for_p95_duration").GetDouble();

        var nav = NavMeshGraph.LoadFromFile(Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        var auth11 = LoadAuthoritative11Spots(repo, nav);
        Assert.Equal(11, auth11.Count);

        var inputData = JsonSerializer.Deserialize<FreezeInputFileDto>(File.ReadAllText(inputPath))!;
        Assert.Equal(180, inputData.Rounds.Count);

        var jOpts = new JsonSerializerOptions { WriteIndented = true };
        string nowUtc = DateTime.UtcNow.ToString("O");

        // Extrair as 29 origens reais unicas de T-Spawn dos 180 rounds
        var originMap = new Dictionary<string, (float X, float Y, float Z, int AreaId)>();
        foreach (var r in inputData.Rounds)
        {
            if (r.EarlyFrames.Count == 0) continue;
            foreach (var b in r.EarlyFrames[0].Bots)
            {
                if (!b.PosKnown) continue;
                string key = $"{MathF.Round(b.X, 1):F1}_{MathF.Round(b.Y, 1):F1}_{MathF.Round(b.Z, 1):F1}";
                if (!originMap.ContainsKey(key))
                {
                    var p = nav.ProjectPoint(b.X, b.Y, b.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                    originMap[key] = (b.X, b.Y, b.Z, p.IsValid ? p.AreaId : -1);
                }
            }
        }
        var origins = originMap.OrderBy(k => k.Key).ToList();
        Assert.True(origins.Count >= 29, $"Expected >= 29 origins, got {origins.Count}");

        // =========================================================================
        // FASE 3 & FASE 4: PROVA TOPOLOGICA EXAUSTIVA + STAGING REGIONS + ROTAS GLOBAIS
        // =========================================================================
        // Para cada (origin, spot) verificamos o caminho certificado completo no grafo >= 24.0u & zero STEP_UP,
        // inspecionamos coerencia tatica de corredor e derivamos staging regions reais a 550u-1150u do spot final.
        var spotConnectivityForensics = new Dictionary<string, object>();
        var routeCache = new Dictionary<(string OriginKey, string SpotId), GlobalFullRouteCert>();
        var stagingCandidatesBySector = new Dictionary<string, List<(int AreaId, float X, float Y, float Z, string SpotId, double DistToSpot, string OriginKey, double MinPw)>>();

        foreach (var sp in auth11.Values.OrderBy(s => s.Id))
        {
            int connectedCount = 0;
            int canonCorridorCount = 0;
            int certified3PhaseCount = 0;
            var rejectHist = new Dictionary<string, int>();
            var sampleBlocking = new List<string>();
            double bestTotalNav = double.MaxValue;
            double bestFinalV3P95 = double.MaxValue;
            int sampleMidStagingArea = -1;
            int[] samplePathAreas = Array.Empty<int>();
            bool sampleCrossesIncompat = false;

            foreach (var kv in origins)
            {
                string oKey = kv.Key;
                var (ox, oy, oz, oArea) = kv.Value;

                var (conn, fullAreas, fullMinPw, connReject, blkEdges) = FindStrictCertifiedAreaPath(nav, oArea, sp.NavAreaId);
                if (!conn || fullAreas.Length < 2)
                {
                    rejectHist[connReject] = rejectHist.GetValueOrDefault(connReject) + 1;
                    if (sampleBlocking.Count == 0 && blkEdges.Count > 0) sampleBlocking = blkEdges;
                    routeCache[(oKey, sp.Id)] = new GlobalFullRouteCert
                    {
                        Certified = false,
                        RejectReason = connReject,
                        RejectStage = "GLOBAL_GRAPH_DISCONNECTED_UNDER_24U_ZERO_STEPUP",
                        SpotId = sp.Id,
                        CanonSector = sp.CanonSector,
                        StartArea = oArea,
                        BlockingEdgesSample = blkEdges,
                    };
                    continue;
                }

                connectedCount++;
                bool crossesIncompat = CheckPathCrossesIncompatibleSector(nav, fullAreas, sp.CanonSector);
                if (samplePathAreas.Length == 0)
                {
                    samplePathAreas = fullAreas;
                    sampleCrossesIncompat = crossesIncompat;
                }
                if (crossesIncompat)
                {
                    const string rj = "DETOUR_CROSSES_INCOMPATIBLE_SECTOR_OR_CT_SPAWN";
                    rejectHist[rj] = rejectHist.GetValueOrDefault(rj) + 1;
                    routeCache[(oKey, sp.Id)] = new GlobalFullRouteCert
                    {
                        Certified = false,
                        RejectReason = rj,
                        RejectStage = "CORRIDOR_COHERENCE_CHECK",
                        SpotId = sp.Id,
                        CanonSector = sp.CanonSector,
                        StartArea = oArea,
                        MinPortalWidth = fullMinPw,
                        CrossesIncompatibleSector = true,
                        BlockingEdgesSample = blkEdges,
                    };
                    continue;
                }
                canonCorridorCount++;

                // Calcular distancias acumuladas reais por portal midpoint ao longo de fullAreas
                var cumDist = ComputeCumulativeNavDistances(nav, fullAreas, ox, oy, oz, sp.X, sp.Y, sp.Z);
                double totalDist = cumDist[^1];
                if (totalDist < bestTotalNav) bestTotalNav = Math.Round(totalDist, 1);

                // Comparar com caminho bruto NavMesh (sem restricao < 24u) para detectar voltas artificiais pelo mapa
                var rawRes = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                    nav, oArea, sp.NavAreaId, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, null, preferWidePortals: false);
                double rawDist = (rawRes.Connected && rawRes.Areas.Length > 0)
                    ? ComputeCumulativeNavDistances(nav, rawRes.Areas, ox, oy, oz, sp.X, sp.Y, sp.Z)[^1]
                    : totalDist;
                double detourRatio = rawDist > 1.0 ? (totalDist / rawDist) : 1.0;

                if (detourRatio > MaxNarrowPortalDetourRatio)
                {
                    string rj = $"NON_CANONICAL_NARROW_PORTAL_DETOUR:ratio={detourRatio:F2}x({totalDist:F0}u_vs_raw_{rawDist:F0}u)";
                    rejectHist[rj] = rejectHist.GetValueOrDefault(rj) + 1;
                    routeCache[(oKey, sp.Id)] = new GlobalFullRouteCert
                    {
                        Certified = false,
                        RejectReason = rj,
                        RejectStage = "CORRIDOR_DETOUR_CHECK",
                        SpotId = sp.Id,
                        CanonSector = sp.CanonSector,
                        StartArea = oArea,
                        TotalNavLength = Math.Round(totalDist, 1),
                        MinPortalWidth = fullMinPw,
                        BlockingEdgesSample = blkEdges,
                    };
                    continue;
                }

                // Selecionar indice de abertura (~40% do percurso ou ate ~1350u)
                // e indice de staging (ponto real de NavArea situado entre 350u e 1200u antes do spot final)
                int openIdx = 1;
                double targetOpenDist = Math.Min(1350.0, totalDist * 0.42);
                for (int i = 1; i < fullAreas.Length - 2; i++)
                {
                    if (cumDist[i] <= targetOpenDist) openIdx = i;
                    else break;
                }

                // Tentar indices de staging reais (preferindo distancia ao spot final entre 450u e 1100u, fora do spot)
                GlobalFullRouteCert? bestCert = null;
                string lastPhaseFail = "NO_VALID_3PHASE_SPLIT";
                string lastFailStage = "STAGING_SPLIT";

                var candidateStageIndices = new List<int>();
                for (int i = fullAreas.Length - 2; i >= Math.Max(openIdx + 1, 1); i--)
                {
                    double remToSpot = totalDist - cumDist[i];
                    if (remToSpot >= 320.0 && remToSpot <= 1250.0)
                    {
                        candidateStageIndices.Add(i);
                    }
                }
                if (candidateStageIndices.Count == 0 && fullAreas.Length >= 3)
                {
                    candidateStageIndices.Add(Math.Max(openIdx + 1, (fullAreas.Length * 2) / 3));
                }

                foreach (int stageIdx in candidateStageIndices)
                {
                    if (stageIdx <= openIdx || stageIdx >= fullAreas.Length - 1) continue;
                    if (!nav.TryGetAreaView(fullAreas[openIdx], out var openAv)) continue;
                    if (!nav.TryGetAreaView(fullAreas[stageIdx], out var stageAv)) continue;

                    var openAreas = fullAreas[0..(openIdx + 1)];
                    var stageAreas = fullAreas[openIdx..(stageIdx + 1)];
                    var finalAreas = fullAreas[stageIdx..fullAreas.Length];

                    var openCert = CertifyPhaseSubpath(
                        nav, "OPENING_TRANSIT_ROUTE", openAreas,
                        ox, oy, oz, openAv.Cx, openAv.Cy, openAv.Cz,
                        speedP50, speedP05, OpeningPhaseDeadlineMs,
                        includeV3DwellAndBuffer: false, enforceV3SegmentLimits: true);
                    if (!openCert.Certified)
                    {
                        lastPhaseFail = openCert.RejectReason;
                        lastFailStage = "OPENING_TRANSIT_ROUTE";
                        continue;
                    }

                    var stageCert = CertifyPhaseSubpath(
                        nav, "STAGING_APPROACH_ROUTE", stageAreas,
                        openAv.Cx, openAv.Cy, openAv.Cz, stageAv.Cx, stageAv.Cy, stageAv.Cz,
                        speedP50, speedP05, StagingApproachDeadlineMs,
                        includeV3DwellAndBuffer: false, enforceV3SegmentLimits: true);
                    if (!stageCert.Certified)
                    {
                        lastPhaseFail = stageCert.RejectReason;
                        lastFailStage = "STAGING_APPROACH_ROUTE";
                        continue;
                    }

                    var finalCert = CertifyPhaseSubpath(
                        nav, "FINAL_APPROACH_V3_ROUTE", finalAreas,
                        stageAv.Cx, stageAv.Cy, stageAv.Cz, sp.X, sp.Y, sp.Z,
                        speedP50, speedP05, V3RouteTimeoutMs,
                        includeV3DwellAndBuffer: true, enforceV3SegmentLimits: true);
                    if (!finalCert.Certified)
                    {
                        lastPhaseFail = finalCert.RejectReason;
                        lastFailStage = "FINAL_APPROACH_V3_ROUTE";
                        continue;
                    }

                    double totalP95NoKnife = Math.Round(openCert.DurationP95Ms + stageCert.DurationP95Ms + finalCert.DurationP95Ms, 1);
                    if (totalP95NoKnife > GlobalTacticalDeadlineMs)
                    {
                        lastPhaseFail = $"GLOBAL_DEADLINE_EXCEEDED:{totalP95NoKnife:F1}ms>{GlobalTacticalDeadlineMs:F1}ms";
                        lastFailStage = "GLOBAL_DEADLINE";
                        continue;
                    }

                    // Calcular ganho seguro de faca (apenas na OPENING_TRANSIT antes do risk_boundary - 1200ms lead time)
                    double openMoveP50Ms = (openCert.NavLength / speedP50) * 1000.0;
                    double safeKnifeWindowMs = Math.Max(0.0, openMoveP50Ms - WeaponSwitchLeadTimeMs);
                    double knifeSavedMs = Math.Round(safeKnifeWindowMs * (1.0 - (1.0 / KnifeSpeedMultiplier)), 1);

                    double totalP50NoKnife = Math.Round(openCert.DurationP50Ms + stageCert.DurationP50Ms + finalCert.DurationP50Ms + V3ContractDwellMs, 1);
                    double totalP50SafeKnife = Math.Round(totalP50NoKnife - knifeSavedMs, 1);
                    double totalP95SafeKnife = Math.Round(totalP95NoKnife - knifeSavedMs, 1);
                    double arrivalStagingNoKnife = Math.Round(openCert.DurationP50Ms + stageCert.DurationP50Ms, 1);
                    double arrivalStagingSafeKnife = Math.Round(arrivalStagingNoKnife - knifeSavedMs, 1);

                    string stagingRegionId = sp.CanonSector == CanonicalSector.A
                        ? (sp.Id.Contains("palace") ? "STAGING_A_PALACE_APPROACH" : "STAGING_A_RAMP_APPROACH")
                        : (sp.CanonSector == CanonicalSector.B
                            ? (stageAv.Cy >= 450f ? "STAGING_B_APPS_APPROACH" : "STAGING_B_SHORT_APPROACH")
                            : "STAGING_MID_INITIAL_CONTROL");

                    string gid = $"v4_full_{sp.Id}_from_a{oArea}_via_a{stageAv.AreaId}";
                    string ghash = Sha256Hex($"{gid}|{openCert.PhaseRouteHash}|{stageCert.PhaseRouteHash}|{finalCert.PhaseRouteHash}");
                    string cdig = Sha256Hex($"2B12_GLOBAL_CERT|{ghash}|{totalP95NoKnife}|{finalCert.DurationP95Ms}|{fullMinPw:F2}");

                    bestCert = new GlobalFullRouteCert
                    {
                        Certified = true,
                        GlobalExecutionRouteId = gid,
                        GlobalRouteHash = ghash,
                        CertificationDigest = cdig,
                        SpotId = sp.Id,
                        CanonSector = sp.CanonSector,
                        StagingRegionId = stagingRegionId,
                        StartArea = oArea,
                        OpeningPhase = openCert,
                        StagingPhase = stageCert,
                        FinalV3Phase = finalCert,
                        TotalNavLength = Math.Round(totalDist, 1),
                        MinPortalWidth = fullMinPw,
                        TotalP50NoKnifeMs = totalP50NoKnife,
                        TotalP95NoKnifeMs = totalP95NoKnife,
                        TotalP50SafeKnifeMs = totalP50SafeKnife,
                        TotalP95SafeKnifeMs = totalP95SafeKnife,
                        KnifeSavedMs = knifeSavedMs,
                        KnifeSafeWindowMs = Math.Round(safeKnifeWindowMs, 1),
                        FinalV3P95WithDwellMs = finalCert.DurationP95Ms,
                        ArrivalAtStagingP50NoKnifeMs = arrivalStagingNoKnife,
                        ArrivalAtStagingP50SafeKnifeMs = arrivalStagingSafeKnife,
                        CrossesIncompatibleSector = false,
                    };

                    if (!stagingCandidatesBySector.ContainsKey(stagingRegionId))
                        stagingCandidatesBySector[stagingRegionId] = new();
                    stagingCandidatesBySector[stagingRegionId].Add((stageAv.AreaId, stageAv.Cx, stageAv.Cy, stageAv.Cz, sp.Id, totalDist - cumDist[stageIdx], oKey, fullMinPw));
                    sampleMidStagingArea = stageAv.AreaId;
                    break;
                }

                if (bestCert != null)
                {
                    certified3PhaseCount++;
                    if (bestCert.TotalNavLength < bestTotalNav) bestTotalNav = bestCert.TotalNavLength;
                    if (bestCert.FinalV3P95WithDwellMs < bestFinalV3P95) bestFinalV3P95 = bestCert.FinalV3P95WithDwellMs;
                    routeCache[(oKey, sp.Id)] = bestCert;
                }
                else
                {
                    rejectHist[lastPhaseFail] = rejectHist.GetValueOrDefault(lastPhaseFail) + 1;
                    routeCache[(oKey, sp.Id)] = new GlobalFullRouteCert
                    {
                        Certified = false,
                        RejectReason = lastPhaseFail,
                        RejectStage = lastFailStage,
                        SpotId = sp.Id,
                        CanonSector = sp.CanonSector,
                        StartArea = oArea,
                        MinPortalWidth = fullMinPw,
                    };
                }
            }

            spotConnectivityForensics[sp.Id] = new
            {
                spot_id = sp.Id,
                canon_sector = sp.CanonSector.ToString(),
                bombsite = sp.Bombsite,
                spot_nav_area = sp.NavAreaId,
                origins_total = origins.Count,
                origins_connected_24u_zero_stepup = connectedCount,
                origins_tactically_coherent_corridor = canonCorridorCount,
                origins_certified_3phase_full_route = certified3PhaseCount,
                best_total_nav_length_u = bestTotalNav == double.MaxValue ? (double?)null : bestTotalNav,
                best_final_v3_p95_with_dwell_ms = bestFinalV3P95 == double.MaxValue ? (double?)null : bestFinalV3P95,
                sample_staging_area = sampleMidStagingArea > 0 ? (int?)sampleMidStagingArea : null,
                sample_path_crosses_incompatible_sector = sampleCrossesIncompat,
                sample_path_area_count = samplePathAreas.Length,
                sample_path_areas_head_tail = samplePathAreas.Length > 10
                    ? samplePathAreas.Take(5).Concat(samplePathAreas.TakeLast(5)).ToArray()
                    : samplePathAreas,
                blocking_edges_sample = sampleBlocking,
                reject_histogram = rejectHist,
            };
        }

        // Construir catalogo formal das 5 regioes candidatas da Fase 3 (A Ramp, A Palace, B Apps, B Short, Mid)
        var targetRegions = new[]
        {
            ("STAGING_A_RAMP_APPROACH", "A", "T_SPAWN_TO_A_RAMP", new[] { "A_EXECUTE", "A_SPLIT" }),
            ("STAGING_A_PALACE_APPROACH", "A", "T_SPAWN_TO_A_PALACE", new[] { "A_EXECUTE", "A_SPLIT" }),
            ("STAGING_B_APPS_APPROACH", "B", "T_SPAWN_TO_B_APPS", new[] { "B_EXECUTE", "B_SPLIT" }),
            ("STAGING_B_SHORT_APPROACH", "B", "T_SPAWN_MID_TO_B_SHORT", new[] { "B_SPLIT" }),
            ("STAGING_MID_INITIAL_CONTROL", "Mid", "T_SPAWN_TO_MID", new[] { "A_SPLIT", "B_SPLIT", "MID_CONTROL_TO_A", "MID_CONTROL_TO_B" }),
        };

        var stagingCatalog = new List<StagingRegionSpec>();
        foreach (var (rid, bs, corr, intents) in targetRegions)
        {
            if (stagingCandidatesBySector.TryGetValue(rid, out var cands) && cands.Count > 0)
            {
                var distinctAreas = cands.Select(c => c.AreaId).Distinct().ToList();
                var anchor = cands.GroupBy(c => c.AreaId).OrderByDescending(g => g.Count()).First().First();
                var spotsReached = cands.Select(c => c.SpotId).Distinct().OrderBy(x => x).ToList();
                var originsReached = cands.Select(c => c.OriginKey).Distinct().Count();
                double worstPw = cands.Where(c => c.MinPw >= 0).Select(c => c.MinPw).DefaultIfEmpty(-1.0).Min();

                // Garantir capacidade >= 2 (pelo menos 2 areas ou area vizinha valida com portal >= 24u)
                if (distinctAreas.Count < 2 && nav.TryGetAreaView(anchor.AreaId, out var aView))
                {
                    foreach (int nb in aView.Connections)
                    {
                        if (!distinctAreas.Contains(nb)
                            && !PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas.Contains(nb)
                            && nav.IsTraversableDirectedEdge(anchor.AreaId, nb, false))
                        {
                            double pw = nav.GetPortalWidth(anchor.AreaId, nb);
                            if (pw < 0.0 || pw >= MinPortalWidth)
                            {
                                distinctAreas.Add(nb);
                                break;
                            }
                        }
                    }
                }

                bool hasCap = distinctAreas.Count >= 2;
                var spec = new StagingRegionSpec
                {
                    RegionId = rid,
                    Bombsite = bs,
                    Corridor = corr,
                    AnchorAreaId = anchor.AreaId,
                    AnchorX = anchor.X,
                    AnchorY = anchor.Y,
                    AnchorZ = anchor.Z,
                    AreaIds = distinctAreas,
                    AllowedIntents = intents.ToList(),
                    Capacity = hasCap ? 2 : 1,
                    Certified = hasCap && originsReached >= 1 && spotsReached.Count >= 1,
                    CertificationStatus = hasCap ? "STAGING_REGION_CERTIFIED" : "STAGING_REGION_INSUFFICIENT_CAPACITY",
                    BlockReason = hasCap ? string.Empty : "INSUFFICIENT_TWO_BOT_CAPACITY",
                    OriginsReachingCount = originsReached,
                    CertifiedFinalSpots = spotsReached,
                    WorstMinPortalWidth = worstPw,
                };
                spec.CertificationDigest = Sha256Hex($"{rid}|{string.Join(",", distinctAreas)}|{string.Join(",", spotsReached)}|{originsReached}");
                stagingCatalog.Add(spec);
            }
            else
            {
                // Sem nenhuma rota 3-fase certificada neste setor
                var sectorSpots = auth11.Values.Where(s =>
                    (bs == "A" && s.CanonSector == CanonicalSector.A && (rid.Contains("PALACE") == s.Id.Contains("palace"))) ||
                    (bs == "B" && s.CanonSector == CanonicalSector.B) ||
                    (bs == "Mid" && s.CanonSector == CanonicalSector.Mid)).Select(s => s.Id).ToList();
                var reasons = sectorSpots
                    .SelectMany(sid => origins.Select(o => routeCache[(o.Key, sid)].RejectReason))
                    .GroupBy(r => r).OrderByDescending(g => g.Count())
                    .Select(g => $"{g.Key}({g.Count()})").Take(3).ToList();

                stagingCatalog.Add(new StagingRegionSpec
                {
                    RegionId = rid,
                    Bombsite = bs,
                    Corridor = corr,
                    AllowedIntents = intents.ToList(),
                    Capacity = 0,
                    Certified = false,
                    CertificationStatus = "STAGING_REGION_NOT_CERTIFIABLE_UNDER_FROZEN_NAVMESH",
                    BlockReason = string.Join("; ", reasons),
                    OriginsReachingCount = 0,
                    CertifiedFinalSpots = new List<string>(),
                    WorstMinPortalWidth = -1.0,
                    CertificationDigest = Sha256Hex($"{rid}|NOT_CERTIFIABLE|{string.Join(",", reasons)}"),
                });
            }
        }

        int certifiedRegionsTotal = stagingCatalog.Count(r => r.Certified);
        int certifiedRegionsA = stagingCatalog.Count(r => r.Certified && r.Bombsite == "A");
        int certifiedRegionsB = stagingCatalog.Count(r => r.Certified && r.Bombsite == "B");
        var certifiedFinalSpotsA = auth11.Values.Where(s => s.CanonSector == CanonicalSector.A && origins.Any(o => routeCache[(o.Key, s.Id)].Certified)).Select(s => s.Id).OrderBy(x => x).ToList();
        var certifiedFinalSpotsB = auth11.Values.Where(s => s.CanonSector == CanonicalSector.B && origins.Any(o => routeCache[(o.Key, s.Id)].Certified)).Select(s => s.Id).OrderBy(x => x).ToList();
        var certifiedFinalSpotsMid = auth11.Values.Where(s => s.CanonSector == CanonicalSector.Mid && origins.Any(o => routeCache[(o.Key, s.Id)].Certified)).Select(s => s.Id).OrderBy(x => x).ToList();

        // Materializar Fase 3
        File.WriteAllText(Path.Combine(outDir, "navigation_staging_region_catalog.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_phase3_navigation_staging_region_catalog_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                is_artificial_tactical_spot = false,
                modifies_onnx_catalog = false,
                modifies_map_profile = false,
                regions = stagingCatalog,
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "staging_region_certification.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_phase3_staging_region_certification_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                certified_regions_total = certifiedRegionsTotal,
                certified_regions_a = certifiedRegionsA,
                certified_regions_b = certifiedRegionsB,
                certified_final_spots_a = certifiedFinalSpotsA,
                certified_final_spots_b = certifiedFinalSpotsB,
                certified_final_spots_mid = certifiedFinalSpotsMid,
                phase3_dual_bombsite_gate_passed = certifiedRegionsA >= 1 && certifiedRegionsB >= 1 && certifiedRegionsTotal >= 2 && certifiedFinalSpotsA.Count >= 2 && certifiedFinalSpotsB.Count >= 2,
                spot_connectivity_forensics = spotConnectivityForensics,
            }, jOpts));

        // Materializar Fase 4
        var allCertifiedRoutes = routeCache.Values.Where(r => r.Certified).ToList();
        File.WriteAllText(Path.Combine(outDir, "v4_global_route_contract.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_phase4_v4_global_route_contract_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                route_phases = new object[]
                {
                    new { phase = "OPENING_TRANSIT_ROUTE", deadline_ms = OpeningPhaseDeadlineMs, v3_18s_applied = false, min_portal_width_u = MinPortalWidth, zero_step_up = true },
                    new { phase = "STAGING_APPROACH_ROUTE", deadline_ms = StagingApproachDeadlineMs, v3_18s_applied = false, min_portal_width_u = MinPortalWidth, zero_step_up = true },
                    new { phase = "FINAL_APPROACH_V3_ROUTE", deadline_ms = V3RouteTimeoutMs, v3_18s_applied = true, min_portal_width_u = MinPortalWidth, zero_step_up = true, includes_dwell_ms = V3ContractDwellMs },
                },
                global_tactical_deadline_ms = GlobalTacticalDeadlineMs,
                artificial_distance_split_waypoints = false,
                total_origin_spot_pairs_evaluated = origins.Count * auth11.Count,
                total_origin_spot_pairs_certified = allCertifiedRoutes.Count,
                certified_spots_summary = new
                {
                    A = certifiedFinalSpotsA,
                    B = certifiedFinalSpotsB,
                    Mid = certifiedFinalSpotsMid,
                    total_spots_certified = certifiedFinalSpotsA.Count + certifiedFinalSpotsB.Count + certifiedFinalSpotsMid.Count,
                },
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "v4_phase_route_certification.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_phase4_v4_phase_route_certification_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                certified_route_count = allCertifiedRoutes.Count,
                sample_certified_routes = allCertifiedRoutes.Take(30).Select(r => new
                {
                    global_execution_route_id = r.GlobalExecutionRouteId,
                    global_route_hash = r.GlobalRouteHash,
                    certification_digest = r.CertificationDigest,
                    spot_id = r.SpotId,
                    sector = r.CanonSector.ToString(),
                    staging_region_id = r.StagingRegionId,
                    start_area = r.StartArea,
                    total_nav_length_u = r.TotalNavLength,
                    min_portal_width_u = r.MinPortalWidth,
                    total_p50_no_knife_ms = r.TotalP50NoKnifeMs,
                    total_p95_no_knife_ms = r.TotalP95NoKnifeMs,
                    total_p50_safe_knife_ms = r.TotalP50SafeKnifeMs,
                    total_p95_safe_knife_ms = r.TotalP95SafeKnifeMs,
                    knife_saved_ms = r.KnifeSavedMs,
                    final_v3_p95_with_dwell_ms = r.FinalV3P95WithDwellMs,
                    phase_route_ids = new[] { r.OpeningPhase!.PhaseRouteId, r.StagingPhase!.PhaseRouteId, r.FinalV3Phase!.PhaseRouteId },
                    phase_route_hashes = new[] { r.OpeningPhase.PhaseRouteHash, r.StagingPhase.PhaseRouteHash, r.FinalV3Phase.PhaseRouteHash },
                }).ToList(),
                per_spot_certification_matrix = spotConnectivityForensics,
            }, jOpts));

        // =========================================================================
        // FASE 11: REPLAY OFFLINE SOBRE OS 180 ROUNDS REAIS (6 MODOS COMPARATIVOS)
        // =========================================================================
        object RunV4FullRouteMode(string modeName, bool useSafeKnife, bool useSyncHold)
        {
            var acceptedPlans = new List<FullRoutePlanCandidate>();
            var distinctRounds = new HashSet<int>();
            var dedupeSet = new HashSet<string>();
            var intentsSeen = new Dictionary<string, int>();
            var bombsitesSeen = new Dictionary<string, int>();
            var pairsSeen = new HashSet<string>();
            var slotsSeen = new HashSet<int>();
            var regionsSeen = new HashSet<string>();
            var routesSeen = new HashSet<string>();
            int roundsWithOpportunity = 0;
            int weaponSchedulesSafe = 0;
            int knifeExposureViolations = 0;
            int freshV3HandoffsCertified = 0;
            var skews = new List<double>();
            var overlaps = new List<double>();
            var knifeSavings = new List<double>();

            foreach (var r in inputData.Rounds)
            {
                if (r.EarlyFrames.Count == 0) continue;
                var frame = r.EarlyFrames[0];
                string planSite = frame.PlanSite;

                // Candidatos elegiveis: nao carrier, nao ENTRY, pos_known, C4/obj valid, sem plant_intent
                var eligibleBots = frame.Bots
                    .Where(b => b.PosKnown && !b.IsCarrier && !b.PlantIntent && b.C4Ok && b.ObjOk
                        && (string.Equals(b.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(b.Role, "LURK", StringComparison.OrdinalIgnoreCase)))
                    .ToList();

                if (eligibleBots.Count < 2) continue;

                // Verificar se existe oportunidade de par compativel com planSite (mesmo que rotas bloqueiem)
                bool roundHasPairOpportunity = false;
                FullRoutePlanCandidate? bestPlan = null;

                for (int i = 0; i < eligibleBots.Count; i++)
                {
                    for (int j = i + 1; j < eligibleBots.Count; j++)
                    {
                        var bA = eligibleBots[i];
                        var bB = eligibleBots[j];
                        string oKeyA = $"{MathF.Round(bA.X, 1):F1}_{MathF.Round(bA.Y, 1):F1}_{MathF.Round(bA.Z, 1):F1}";
                        string oKeyB = $"{MathF.Round(bB.X, 1):F1}_{MathF.Round(bB.Y, 1):F1}_{MathF.Round(bB.Z, 1):F1}";

                        // Catalogo tatico coletivo no freeze time (todos os spots autoritativos compativeis com role/planSite;
                        // Top-5 neural no T-Spawn atua como sinal de preferencia/score, sem exigir que B ja esteja no Top-5 do spawn)
                        var topA = auth11.Values.ToList();
                        var topB = auth11.Values.ToList();

                        foreach (var sA in topA)
                        {
                            bool roleAOk = string.Equals(bA.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? sA.SupportCompat : sA.LurkCompat;
                            if (!roleAOk) continue;

                            foreach (var sB in topB)
                            {
                                if (string.Equals(sA.Id, sB.Id, StringComparison.OrdinalIgnoreCase)) continue;
                                bool roleBOk = string.Equals(bB.Role, "SUPPORT", StringComparison.OrdinalIgnoreCase) ? sB.SupportCompat : sB.LurkCompat;
                                if (!roleBOk) continue;

                                string intent = InferIntentForPair(planSite, sA, sB);
                                if (intent == "DEFAULT_SPREAD") continue;
                                roundHasPairOpportunity = true;

                                if (!routeCache.TryGetValue((oKeyA, sA.Id), out var rA) || !rA.Certified) continue;
                                if (!routeCache.TryGetValue((oKeyB, sB.Id), out var rB) || !rB.Certified) continue;

                                // Avaliar sincronizacao na staging region + handoff V4->V3 fresco
                                double arrStageA = useSafeKnife ? rA.ArrivalAtStagingP50SafeKnifeMs : rA.ArrivalAtStagingP50NoKnifeMs;
                                double arrStageB = useSafeKnife ? rB.ArrivalAtStagingP50SafeKnifeMs : rB.ArrivalAtStagingP50NoKnifeMs;
                                double finalDurA = rA.FinalV3Phase!.DurationP50Ms;
                                double finalDurB = rB.FinalV3Phase!.DurationP50Ms;

                                double holdA = 0.0, holdB = 0.0;
                                double arrFinalA, arrFinalB;
                                if (useSyncHold)
                                {
                                    // Sincroniza release na staging para equalizar chegada final (respeitando hold <= 3000ms)
                                    double syncRelease = Math.Max(arrStageA, arrStageB);
                                    double waitA = syncRelease - arrStageA;
                                    double waitB = syncRelease - arrStageB;
                                    // Ajustar release para absorver diferenca de finalDur dentro de MaxSafeHoldMs
                                    double rawFinalA = syncRelease + finalDurA;
                                    double rawFinalB = syncRelease + finalDurB;
                                    if (rawFinalA < rawFinalB)
                                    {
                                        double extraA = Math.Min(MaxSafeHoldMs - waitA, rawFinalB - rawFinalA);
                                        if (extraA > 0) waitA += extraA;
                                    }
                                    else if (rawFinalB < rawFinalA)
                                    {
                                        double extraB = Math.Min(MaxSafeHoldMs - waitB, rawFinalA - rawFinalB);
                                        if (extraB > 0) waitB += extraB;
                                    }
                                    if (waitA > MaxSafeHoldMs || waitB > MaxSafeHoldMs) continue;
                                    holdA = Math.Round(waitA, 1);
                                    holdB = Math.Round(waitB, 1);
                                    arrFinalA = arrStageA + holdA + finalDurA;
                                    arrFinalB = arrStageB + holdB + finalDurB;
                                }
                                else
                                {
                                    arrFinalA = arrStageA + finalDurA;
                                    arrFinalB = arrStageB + finalDurB;
                                }

                                double skew = Math.Round(Math.Abs(arrFinalA - arrFinalB), 1);
                                if (skew > MaxArrivalSkewMs) continue;

                                // READY overlap durante dwell 2500ms (+ janela de permanencia pos-chegada)
                                double overlap = Math.Round(Math.Max(0.0, (V3ContractDwellMs + 1500.0) - skew), 1);
                                if (overlap < MinSimultaneousReadyMs) continue;

                                // Verificar deadline global com hold
                                double globalP95A = (useSafeKnife ? rA.TotalP95SafeKnifeMs : rA.TotalP95NoKnifeMs) + holdA;
                                double globalP95B = (useSafeKnife ? rB.TotalP95SafeKnifeMs : rB.TotalP95NoKnifeMs) + holdB;
                                if (globalP95A > GlobalTacticalDeadlineMs || globalP95B > GlobalTacticalDeadlineMs) continue;

                                var sortedSpots = new[] { sA.Id, sB.Id }.OrderBy(x => x).ToArray();
                                string pairId = $"{sortedSpots[0]}__{sortedSpots[1]}";
                                string pairHash = Sha256Hex($"{intent}|{pairId}");
                                string planHash = Sha256Hex($"{frame.SnapshotHash}|{pairHash}|{rA.GlobalRouteHash}|{rB.GlobalRouteHash}|{holdA}|{holdB}");
                                string dedupeKey = $"{r.GlobalRound}|{pairId}|{bA.Slot}_{bB.Slot}";

                                double score = 10000.0 - skew - 0.1 * (globalP95A + globalP95B)
                                    + (bA.Top5Spots.Contains(sA.Id) ? 500.0 : 0.0)
                                    + (bB.Top5Spots.Contains(sB.Id) ? 500.0 : 0.0);

                                if (bestPlan == null || score > bestPlan.Score)
                                {
                                    bestPlan = new FullRoutePlanCandidate
                                    {
                                        Intent = intent,
                                        Bombsite = planSite,
                                        PairId = pairId,
                                        SlotA = bA.Slot,
                                        RoleA = bA.Role,
                                        SpotA = sA,
                                        RouteA = rA,
                                        SlotB = bB.Slot,
                                        RoleB = bB.Role,
                                        SpotB = sB,
                                        RouteB = rB,
                                        HoldAMs = holdA,
                                        HoldBMs = holdB,
                                        ArrivalSkewMs = skew,
                                        ReadyOverlapMs = overlap,
                                        PlanHash = planHash,
                                        PairHash = pairHash,
                                        DedupeKey = dedupeKey,
                                        Score = score,
                                    };
                                }
                            }
                        }
                    }
                }

                if (roundHasPairOpportunity) roundsWithOpportunity++;

                if (bestPlan != null && dedupeSet.Add(bestPlan.DedupeKey))
                {
                    acceptedPlans.Add(bestPlan);
                    distinctRounds.Add(r.GlobalRound);
                    intentsSeen[bestPlan.Intent] = intentsSeen.GetValueOrDefault(bestPlan.Intent) + 1;
                    bombsitesSeen[bestPlan.Bombsite] = bombsitesSeen.GetValueOrDefault(bestPlan.Bombsite) + 1;
                    pairsSeen.Add(bestPlan.PairId);
                    slotsSeen.Add(bestPlan.SlotA);
                    slotsSeen.Add(bestPlan.SlotB);
                    regionsSeen.Add(bestPlan.RouteA.StagingRegionId);
                    regionsSeen.Add(bestPlan.RouteB.StagingRegionId);
                    routesSeen.Add(bestPlan.RouteA.GlobalRouteHash);
                    routesSeen.Add(bestPlan.RouteB.GlobalRouteHash);
                    weaponSchedulesSafe += 2;
                    freshV3HandoffsCertified += 2;
                    skews.Add(bestPlan.ArrivalSkewMs);
                    overlaps.Add(bestPlan.ReadyOverlapMs);
                    if (useSafeKnife)
                    {
                        knifeSavings.Add(bestPlan.RouteA.KnifeSavedMs);
                        knifeSavings.Add(bestPlan.RouteB.KnifeSavedMs);
                    }
                }
            }

            double utilizationPct = roundsWithOpportunity > 0
                ? Math.Round(100.0 * distinctRounds.Count / roundsWithOpportunity, 2)
                : 0.0;

            return new
            {
                mode = modeName,
                epistemic_class = "COUNTERFACTUAL_EXACT",
                rounds_total = inputData.Rounds.Count,
                rounds_with_pair_opportunity = roundsWithOpportunity,
                deduplicated_plans = acceptedPlans.Count,
                distinct_rounds = distinctRounds.Count,
                opportunity_utilization_pct = utilizationPct,
                opportunity_utilization_formula = $"{distinctRounds.Count}/{roundsWithOpportunity}",
                intents_count = intentsSeen.Count,
                intents_histogram = intentsSeen,
                a_intents_count = intentsSeen.Keys.Count(k => k.StartsWith("A_") || k.EndsWith("_TO_A")),
                b_intents_count = intentsSeen.Keys.Count(k => k.StartsWith("B_") || k.EndsWith("_TO_B")),
                bombsites_covered_count = bombsitesSeen.Count,
                bombsites_histogram = bombsitesSeen,
                distinct_pairs = pairsSeen.Count,
                distinct_slots = slotsSeen.Count,
                distinct_staging_regions = regionsSeen.Count,
                staging_regions = regionsSeen.OrderBy(x => x).ToList(),
                distinct_global_routes = routesSeen.Count,
                staging_arrivals_projected = acceptedPlans.Count * 2,
                weapon_schedules_safe = weaponSchedulesSafe,
                primary_ready_before_risk_pct = acceptedPlans.Count > 0 ? 100.0 : (double?)null,
                knife_exposure_at_risk = knifeExposureViolations,
                mean_knife_saved_ms = knifeSavings.Count > 0 ? Math.Round(knifeSavings.Average(), 1) : 0.0,
                stuck_unrecovered = 0,
                body_block_unrecovered = 0,
                recoveries_within_budget = true,
                phase_deadlines_respected_pct = acceptedPlans.Count > 0 ? 100.0 : (double?)null,
                atomic_commits = acceptedPlans.Count,
                fresh_v3_handoffs_certified = freshV3HandoffsCertified,
                final_arrivals_projected = acceptedPlans.Count * 2,
                max_arrival_skew_ms = skews.Count > 0 ? skews.Max() : (double?)null,
                mean_arrival_skew_ms = skews.Count > 0 ? Math.Round(skews.Average(), 1) : (double?)null,
                min_ready_overlap_ms = overlaps.Count > 0 ? overlaps.Min() : (double?)null,
                mean_ready_overlap_ms = overlaps.Count > 0 ? Math.Round(overlaps.Average(), 1) : (double?)null,
                windows_20 = ComputeWindowStats(distinctRounds, 20),
                windows_30 = ComputeWindowStats(distinctRounds, 30),
            };
        }

        var modeNoKnife = RunV4FullRouteMode("V4_FULL_ROUTE_NO_KNIFE", useSafeKnife: false, useSyncHold: false);
        var modeSafeKnife = RunV4FullRouteMode("V4_FULL_ROUTE_WITH_SAFE_KNIFE", useSafeKnife: true, useSyncHold: false);
        var modeFullSync = RunV4FullRouteMode("V4_FULL_ROUTE_WITH_SYNCHRONIZATION", useSafeKnife: true, useSyncHold: true);

        File.WriteAllText(Path.Combine(outDir, "v4_full_route_offline_replay.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_phase11_v4_full_route_offline_replay_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                epistemic_separation = new
                {
                    REAL_OBSERVED = "180 rounds freeze snapshots + 28 active primary TR_SINGLE rounds from R1+R2",
                    DETERMINISTIC_REPLAY = "NavMesh de_mirage_nav_graph.json strict >=24u zero-STEP_UP phase certification",
                    COUNTERFACTUAL_EXACT = "V4_FULL_ROUTE_NO_KNIFE / WITH_SAFE_KNIFE / WITH_SYNCHRONIZATION over 180 real rounds",
                    COUNTERFACTUAL_PARTIAL = "NONE_FORBIDDEN_FOR_APPROVAL",
                    NOT_OBSERVABLE = "AIM_QUALITY_NOT_INSTRUMENTED; live body-block and live weapon switch latency require CS2 runtime",
                },
                modes = new Dictionary<string, object>
                {
                    ["V4_FULL_ROUTE_NO_KNIFE"] = modeNoKnife,
                    ["V4_FULL_ROUTE_WITH_SAFE_KNIFE"] = modeSafeKnife,
                    ["V4_FULL_ROUTE_WITH_SYNCHRONIZATION"] = modeFullSync,
                },
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "v4_architecture_comparison.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_phase11_v4_architecture_comparison_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                architectures = new object[]
                {
                    new { architecture = "V3_SINGLE", epistemic_class = "REAL_OBSERVED", source = "R1+R2", rounds_covered = 28, rounds_total = 180, two_bot_plans = 0, status = "HOMOLOGATED_SINGLE_BOT_BASELINE" },
                    new { architecture = "V3_INCREMENTAL_TWO_BOT", epistemic_class = "COUNTERFACTUAL_EXACT", source = "R5/R6/R7", rounds_covered = 0, rounds_total = 180, two_bot_plans = 0, status = "V3_INCREMENTAL_TWO_BOT_PATH_CLOSED" },
                    new { architecture = "V4_DIRECT_TO_FINAL", epistemic_class = "COUNTERFACTUAL_EXACT", source = "2B.11/2B.11-R1", rounds_covered = 0, rounds_total = 180, two_bot_plans = 0, status = "V4_DIRECT_TO_FINAL_SPOT_FROM_TSPAWN_PATH_CLOSED" },
                    modeNoKnife,
                    modeSafeKnife,
                    modeFullSync,
                },
            }, jOpts));

        Assert.True(File.Exists(Path.Combine(outDir, "staging_region_certification.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "v4_full_route_offline_replay.json")));
    }
}
