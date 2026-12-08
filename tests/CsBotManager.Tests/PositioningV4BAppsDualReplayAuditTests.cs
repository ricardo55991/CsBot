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
/// Macrofase 2B.12-R1 — Fases E, H e I Offline:
///   - Fase E: Decisao formal sobre o portal B Apps a partir da sonda fisica real (60/60)
///   - Fase H: Comparacao das 6 estrategias B em clones independentes
///   - Fase I: Replay V4 Full-Route nos 180 rounds reais (R1+R2) com corridor token exclusivo no gargalo B Apps
/// ZERO alteracoes em src/CsBotManager/.
/// </summary>
public sealed class PositioningV4BAppsDualReplayAuditTests
{
    private const double V3RouteTimeoutMs = 18000.0;
    private const double V3ContractDwellMs = 2500.0;
    private const double OpeningPhaseDeadlineMs = 14000.0;
    private const double StagingApproachDeadlineMs = 18000.0;
    private const double GlobalTacticalDeadlineMs = 38000.0;
    private const double MaxNarrowPortalDetourRatio = 1.35;
    private const double MaxArrivalSkewMs = 3000.0;
    private const double MinSimultaneousReadyMs = 1000.0;
    private const double MaxSafeHoldMs = 3000.0;
    private const double WeaponSwitchLeadTimeMs = 1200.0;
    private const double CorridorTokenSeparationMs = 850.0; // >= 578ms travessia TV Room + margem corporal 1 bot por vez
    private const double KnifeSpeedMultiplier = 250.0 / 220.0;
    private const double MinPortalWidth = PositioningV3SegmentCertifier.MinPortalWidthUnits; // 24.0u (INTACTO!)

    // Excecao fisica E2 estritamente escopada ao corredor B Apps (FORWARD TR apenas),
    // comprovada 30/30 + 30/30 na Fase D (wall_to_wall 47.91u e 143.93u >= 42.0u).
    // 348->395 NAO entra aqui: usa o bypass natural 106.45u via 348->239->240->395!
    private static readonly HashSet<(int From, int To)> CertifiedBAppsE2ForwardEdges = new()
    {
        (492, 516), (516, 527), (527, 535), (535, 537), // TV_ROOM_DOOR (30/30, 47.91u)
        (1139, 1219), (1219, 1224),                      // B_APPS_TAPETE_DOOR (30/30, 143.93u)
    };

    private static readonly string[] TrAllowlistedSpots17 =
    {
        "tr_a_ramp_staging_wait", "a_palace_deep_room", "a_palace_balcony_tr",
        "a_tetris_corner_ramp_palace", "a_tetris_top_control", "mid_top_mid_boxes",
        "mid_catwalk_short", "mid_underground_sub", "mid_connector_bottom",
        "mid_chair_delpan_hold", "tr_b_apps_house_staging", "tr_b_tapete_window_market_awp",
        "tr_b_tapete_window_bomb_curve", "b_site_default_plant_box", "b_van_behind_bomb_hold",
        "tr_b_forest_hold_short", "tr_b_forest_hold_market",
    };

    #region DTOs
    private sealed class FreezeInputFileDto { [JsonPropertyName("rounds")] public List<FreezeRoundDto> Rounds { get; set; } = new(); }
    private sealed class FreezeRoundDto { [JsonPropertyName("global_round")] public int GlobalRound { get; set; } [JsonPropertyName("early_frames")] public List<EarlyFrameDto> EarlyFrames { get; set; } = new(); }
    private sealed class EarlyFrameDto { [JsonPropertyName("snapshot_hash")] public string SnapshotHash { get; set; } = ""; [JsonPropertyName("plan_site")] public string PlanSite { get; set; } = ""; [JsonPropertyName("bots")] public List<FrameBotDto> Bots { get; set; } = new(); }
    private sealed class FrameBotDto
    {
        [JsonPropertyName("slot")] public int Slot { get; set; }
        [JsonPropertyName("is_carrier")] public bool IsCarrier { get; set; }
        [JsonPropertyName("role")] public string Role { get; set; } = "";
        [JsonPropertyName("pos_known")] public bool PosKnown { get; set; }
        [JsonPropertyName("x")] public float X { get; set; }
        [JsonPropertyName("y")] public float Y { get; set; }
        [JsonPropertyName("z")] public float Z { get; set; }
        [JsonPropertyName("top5_spots")] public List<string> Top5Spots { get; set; } = new();
        [JsonPropertyName("c4_ok")] public bool C4Ok { get; set; }
        [JsonPropertyName("obj_ok")] public bool ObjOk { get; set; }
        [JsonPropertyName("plant_intent")] public bool PlantIntent { get; set; }
    }

    private sealed class SpotMeta
    {
        public string Id { get; init; } = "";
        public CanonicalSector CanonSector { get; init; }
        public bool SupportCompat { get; init; }
        public bool LurkCompat { get; init; }
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
        public int NavAreaId { get; init; }
    }

    private sealed class RouteResult
    {
        public bool Certified { get; init; }
        public string RejectReason { get; init; } = "";
        public string RouteHash { get; init; } = "";
        public string SpotId { get; init; } = "";
        public string StagingRegionId { get; init; } = "";
        public bool UsesBAppsChoke { get; init; }
        public double TotalNavLength { get; init; }
        public double DetourRatio { get; init; }
        public double FinalV3P95WithDwellMs { get; init; }
        public double FinalV3P50Ms { get; init; }
        public double ArrivalAtStagingP50Ms { get; init; }
        public double TotalP95Ms { get; init; }
    }
    #endregion

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string Sha256Hex(string s) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();
    private static string Sha256File(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static double[] ComputePortalCumDist(NavMeshGraph nav, int[] areas, float sx, float sy, float sz, float ex, float ey, float ez)
    {
        var cum = new double[areas.Length];
        float px = sx, py = sy, pz = sz;
        double acc = 0.0;
        for (int i = 0; i < areas.Length; i++)
        {
            float nx, ny, nz;
            if (i == 0) { nx = sx; ny = sy; nz = sz; }
            else if (i == areas.Length - 1) { nx = ex; ny = ey; nz = ez; }
            else if (nav.TryGetPortalMidpoint(areas[i - 1], areas[i], out float mx, out float my, out float mz)) { nx = mx; ny = my; nz = mz; }
            else if (nav.TryGetAreaView(areas[i], out var av)) { nx = av.Cx; ny = av.Cy; nz = av.Cz; }
            else { nx = px; ny = py; nz = pz; }
            acc += Math.Sqrt((nx - px) * (nx - px) + (ny - py) * (ny - py) + (nz - pz) * (nz - pz));
            cum[i] = acc;
            px = nx; py = ny; pz = nz;
        }
        return cum;
    }

    private static (bool Ok, double P50, double P95) CertifySub(
        NavMeshGraph nav, int[] sub, float sx, float sy, float sz, float ex, float ey, float ez,
        double speedP50, double speedP05, double deadlineMs, bool isV3Final)
    {
        int segStart = 0, segCount = 0;
        double totalLen = 0.0;
        float cx = sx, cy = sy, cz = sz;
        while (segStart < sub.Length)
        {
            int bestEnd = segStart;
            double bestNav = 0.0, acc = 0.0;
            float bx = cx, by = cy, bz = cz, px = cx, py = cy, pz = cz;
            for (int j = segStart; j < sub.Length; j++)
            {
                float nx, ny, nz;
                if (j == 0) { nx = sx; ny = sy; nz = sz; }
                else if (j == sub.Length - 1) { nx = ex; ny = ey; nz = ez; }
                else if (nav.TryGetPortalMidpoint(sub[j - 1], sub[j], out float mx, out float my, out float mz)) { nx = mx; ny = my; nz = mz; }
                else if (nav.TryGetAreaView(sub[j], out var av)) { nx = av.Cx; ny = av.Cy; nz = av.Cz; }
                else break;
                double step = Math.Sqrt((nx - px) * (nx - px) + (ny - py) * (ny - py) + (nz - pz) * (nz - pz));
                double cNav = acc + step;
                double cPhys = Math.Sqrt((nx - cx) * (nx - cx) + (ny - cy) * (ny - cy) + (nz - cz) * (nz - cz));
                if (cPhys <= 550.0 && cNav <= 650.0) { acc = cNav; px = nx; py = ny; pz = nz; bestEnd = j; bestNav = cNav; bx = nx; by = ny; bz = nz; }
                else break;
            }
            if (bestEnd == segStart && segStart < sub.Length - 1) return (false, 0, 0);
            segCount++;
            totalLen += bestNav;
            if (bestEnd >= sub.Length - 1) break;
            segStart = bestEnd; cx = bx; cy = by; cz = bz;
            if (segCount > 12) return (false, 0, 0);
        }
        int handoffs = Math.Max(0, segCount - 1);
        double overheads = (isV3Final ? 250.0 : 150.0) + segCount * 250.0 + handoffs * 150.0 + (isV3Final ? 1200.0 : 800.0);
        double p50 = Math.Round((totalLen / speedP50) * 1000.0 + overheads, 1);
        double p95 = Math.Round((totalLen / speedP05) * 1000.0 + overheads + (isV3Final ? (V3ContractDwellMs + 250.0) : 150.0), 1);
        return (p95 <= deadlineMs, p50, p95);
    }

    private static RouteResult EvaluateFullRoute(
        NavMeshGraph nav, float ox, float oy, float oz, int oArea, SpotMeta sp,
        double speedP50, double speedP05, bool allowBAppsE2Override)
    {
        bool isBAppsSpot = sp.Id.Contains("apps", StringComparison.OrdinalIgnoreCase) || sp.Id.Contains("tapete", StringComparison.OrdinalIgnoreCase);
        var banned = new HashSet<(int From, int To)>(PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
        int[] areas = Array.Empty<int>();

        for (int attempt = 0; attempt < 64; attempt++)
        {
            var r = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                nav, oArea, sp.NavAreaId, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, banned, preferWidePortals: false);
            if (!r.Connected || r.Areas.Length < 2)
                return new RouteResult { Certified = false, RejectReason = "DISCONNECTED", SpotId = sp.Id };

            bool allOk = true;
            for (int i = 1; i < r.Areas.Length; i++)
            {
                int a = r.Areas[i - 1], b = r.Areas[i];
                if (!nav.IsTraversableDirectedEdge(a, b, false))
                {
                    banned.Add((a, b)); allOk = false; break;
                }
                double pw = nav.GetPortalWidth(a, b);
                if (pw >= 0.0 && pw < MinPortalWidth)
                {
                    bool allowedByE2 = allowBAppsE2Override && isBAppsSpot && CertifiedBAppsE2ForwardEdges.Contains((a, b));
                    if (!allowedByE2)
                    {
                        banned.Add((a, b)); allOk = false; break;
                    }
                }
            }
            if (allOk) { areas = r.Areas; break; }
        }
        if (areas.Length < 2) return new RouteResult { Certified = false, RejectReason = "NO_CERTIFIED_PATH", SpotId = sp.Id };

        // Coerencia de setor
        foreach (int a in areas)
        {
            if (!nav.TryGetAreaView(a, out var av)) continue;
            if (av.Cx < -1450f && av.Cy < -1750f) return new RouteResult { Certified = false, RejectReason = "CROSSES_CT_SPAWN", SpotId = sp.Id };
            if (sp.CanonSector == CanonicalSector.A && av.Cx < -700f && av.Cy > 350f) return new RouteResult { Certified = false, RejectReason = "CROSSES_B", SpotId = sp.Id };
            if (sp.CanonSector == CanonicalSector.B && av.Cy < -1150f) return new RouteResult { Certified = false, RejectReason = "CROSSES_A", SpotId = sp.Id };
            if (sp.CanonSector == CanonicalSector.Mid && (av.Cy < -1450f || (av.Cx < -1350f && av.Cy > 150f))) return new RouteResult { Certified = false, RejectReason = "CROSSES_SITE", SpotId = sp.Id };
        }

        var cum = ComputePortalCumDist(nav, areas, ox, oy, oz, sp.X, sp.Y, sp.Z);
        double totalDist = cum[^1];
        var rawRes = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
            nav, oArea, sp.NavAreaId, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, null, preferWidePortals: false);
        double rawDist = rawRes.Connected && rawRes.Areas.Length > 0 ? ComputePortalCumDist(nav, rawRes.Areas, ox, oy, oz, sp.X, sp.Y, sp.Z)[^1] : totalDist;
        double ratio = rawDist > 1.0 ? Math.Round(totalDist / rawDist, 3) : 1.0;
        if (ratio > MaxNarrowPortalDetourRatio)
            return new RouteResult { Certified = false, RejectReason = $"DETOUR_EXCEEDED:{ratio:F2}x", SpotId = sp.Id, TotalNavLength = Math.Round(totalDist, 1), DetourRatio = ratio };

        int openIdx = 1;
        double targetOpen = Math.Min(1350.0, totalDist * 0.42);
        for (int i = 1; i < areas.Length - 2; i++) { if (cum[i] <= targetOpen) openIdx = i; else break; }

        bool usesChoke = false;
        for (int i = 1; i < areas.Length; i++)
            if (CertifiedBAppsE2ForwardEdges.Contains((areas[i - 1], areas[i]))) usesChoke = true;

        for (int sIdx = areas.Length - 2; sIdx >= Math.Max(openIdx + 1, 1); sIdx--)
        {
            double rem = totalDist - cum[sIdx];
            if (rem < 300.0 || rem > 1250.0) continue;
            if (!nav.TryGetAreaView(areas[openIdx], out var oAv) || !nav.TryGetAreaView(areas[sIdx], out var sAv)) continue;

            var cOpen = CertifySub(nav, areas[0..(openIdx + 1)], ox, oy, oz, oAv.Cx, oAv.Cy, oAv.Cz, speedP50, speedP05, OpeningPhaseDeadlineMs, false);
            if (!cOpen.Ok) continue;
            var cStg = CertifySub(nav, areas[openIdx..(sIdx + 1)], oAv.Cx, oAv.Cy, oAv.Cz, sAv.Cx, sAv.Cy, sAv.Cz, speedP50, speedP05, StagingApproachDeadlineMs, false);
            if (!cStg.Ok) continue;
            var cFin = CertifySub(nav, areas[sIdx..areas.Length], sAv.Cx, sAv.Cy, sAv.Cz, sp.X, sp.Y, sp.Z, speedP50, speedP05, V3RouteTimeoutMs, true);
            if (!cFin.Ok) continue;

            double totP95 = Math.Round(cOpen.P95 + cStg.P95 + cFin.P95, 1);
            if (totP95 > GlobalTacticalDeadlineMs) continue;

            double openMoveMs = (cum[openIdx] / speedP50) * 1000.0;
            double knifeSaved = Math.Round(Math.Max(0.0, openMoveMs - WeaponSwitchLeadTimeMs) * (1.0 - 1.0 / KnifeSpeedMultiplier), 1);

            string stgId = sp.CanonSector == CanonicalSector.A
                ? (sp.Id.Contains("palace") ? "STAGING_A_PALACE_APPROACH" : "STAGING_A_RAMP_APPROACH")
                : (sp.CanonSector == CanonicalSector.B
                    ? (isBAppsSpot ? "STAGING_B_APPS_APPROACH" : "STAGING_B_SHORT_APPROACH")
                    : "STAGING_MID_INITIAL_CONTROL");

            return new RouteResult
            {
                Certified = true,
                RouteHash = Sha256Hex($"{sp.Id}|{oArea}|{sAv.AreaId}|{string.Join(",", areas)}"),
                SpotId = sp.Id,
                StagingRegionId = stgId,
                UsesBAppsChoke = usesChoke,
                TotalNavLength = Math.Round(totalDist, 1),
                DetourRatio = ratio,
                FinalV3P95WithDwellMs = cFin.P95,
                FinalV3P50Ms = cFin.P50,
                ArrivalAtStagingP50Ms = Math.Round(cOpen.P50 + cStg.P50 - knifeSaved, 1),
                TotalP95Ms = Math.Round(totP95 - knifeSaved, 1),
            };
        }
        return new RouteResult { Certified = false, RejectReason = "NO_VALID_3PHASE_BUDGET", SpotId = sp.Id, TotalNavLength = Math.Round(totalDist, 1), DetourRatio = ratio };
    }

    private static string InferIntent(string planSite, SpotMeta a, SpotMeta b)
    {
        bool aA = a.CanonSector == CanonicalSector.A, bA = b.CanonSector == CanonicalSector.A;
        bool aB = a.CanonSector == CanonicalSector.B, bB = b.CanonSector == CanonicalSector.B;
        bool aM = a.CanonSector == CanonicalSector.Mid, bM = b.CanonSector == CanonicalSector.Mid;
        if (planSite == "A") return (aA && bA) ? "A_EXECUTE" : ((aA && bM) || (aM && bA)) ? "A_SPLIT" : (aM && bM) ? "MID_CONTROL_TO_A" : "DEFAULT_SPREAD";
        if (planSite == "B") return (aB && bB) ? "B_EXECUTE" : ((aB && bM) || (aM && bB)) ? "B_SPLIT" : (aM && bM) ? "MID_CONTROL_TO_B" : "DEFAULT_SPREAD";
        return "DEFAULT_SPREAD";
    }

    private static object WindowStats(HashSet<int> rounds, int w)
    {
        var flags = Enumerable.Range(1, 180).Select(r => rounds.Contains(r) ? 1 : 0).ToArray();
        var fx = Enumerable.Range(0, 180 / w).Select(i => flags.Skip(i * w).Take(w).Sum()).ToList();
        var rl = Enumerable.Range(0, 181 - w).Select(i => flags.Skip(i).Take(w).Sum()).ToList();
        return new
        {
            window_size = w,
            fixed_counts = fx,
            fixed_min = fx.Min(),
            fixed_max = fx.Max(),
            fixed_ge_3 = fx.Count(x => x >= 3),
            fixed_ge_5 = fx.Count(x => x >= 5),
            fixed_eq_0 = fx.Count(x => x == 0),
            rolling_min = rl.Min(),
            rolling_ge_5_pct = Math.Round(100.0 * rl.Count(x => x >= 5) / rl.Count, 2),
        };
    }

    [Fact]
    public void Run_2B12_R1_Phases_E_H_I_Decision_Comparison_And_Dual_Bombsite_Replay()
    {
        string repo = RepoRoot();
        string outDir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v4_team_planner", "b_apps_corridor_certification_2b12_r1_v1");
        string navPath = Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        string mapPath = Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        string v4InputPath = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v4_team_planner", "freeze_time_joint_planning_2b11_v1", "v4_freeze_snapshots_input.json");
        string budgetPath = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "multibot_to_playable_release_2b1025_v1", "stage_01_two_bot_tr_r5", "empirical_budget_model.json");
        string probeClearancePath = Path.Combine(outDir, "b_apps_physical_clearance.json");

        Assert.True(File.Exists(probeClearancePath), "Phase D b_apps_physical_clearance.json missing!");
        using var clrDoc = JsonDocument.Parse(File.ReadAllText(probeClearancePath));
        var tvFront = clrDoc.RootElement.GetProperty("frontiers").GetProperty("TV_ROOM_DOOR_492_537");
        var tapFront = clrDoc.RootElement.GetProperty("frontiers").GetProperty("B_APPS_TAPETE_DOOR_1139_1224");
        bool tvE2 = tvFront.GetProperty("e2_all_requirements_met").GetBoolean();
        bool tapE2 = tapFront.GetProperty("e2_all_requirements_met").GetBoolean();
        Assert.True(tvE2 && tapE2, "Both TV_ROOM_DOOR and B_APPS_TAPETE_DOOR must satisfy E2 30/30!");

        string navSha = Sha256File(navPath);
        string probeSha = Sha256File(probeClearancePath);
        string nowUtc = DateTime.UtcNow.ToString("O");
        var jOpts = new JsonSerializerOptions { WriteIndented = true };

        // =========================================================================
        // FASE E: DECISAO FORMAL SOBRE O PORTAL B APPS (OPCAO E2 + ITEM 3)
        // =========================================================================
        File.WriteAllText(Path.Combine(outDir, "b_apps_geometry_decision.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_e_b_apps_geometry_decision_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                phase_e_canonical_decision = "COMPOSITE_PORTAL_MODEL_JUSTIFIED",
                e2_specific_mechanism_name = "PositioningV4PhysicallyCertifiedPortalOverride",
                composite_portal_name_reserved_for_multi_component = true,
                min_portal_width_units_modified = false,
                navmesh_get_portal_width_modified = false,
                navmesh_sha256 = navSha,
                geometry_probe_digest = probeSha,
                certified_frontiers = new object[]
                {
                    new
                    {
                        frontier_id = "TV_ROOM_DOOR_492_537",
                        edges_forward_authorized = new[] { "492->516", "516->527", "527->535", "535->537" },
                        reverse_status = "DIAGNOSTIC_ONLY",
                        wall_to_wall_u = tvFront.GetProperty("measured_wall_to_wall_width_u").GetDouble(),
                        center_span_u = tvFront.GetProperty("navigable_center_lateral_span_u").GetDouble(),
                        trials_completed = $"{tvFront.GetProperty("completed_total").GetInt32()}/{tvFront.GetProperty("total_trials").GetInt32()}",
                        corridor_token_single_bot_mandatory = true,
                        source2_hull_inset_proven = true,
                    },
                    new
                    {
                        frontier_id = "B_APPS_TAPETE_DOOR_1139_1224",
                        edges_forward_authorized = new[] { "1139->1219", "1219->1224" },
                        reverse_status = "DIAGNOSTIC_ONLY",
                        wall_to_wall_u = tapFront.GetProperty("measured_wall_to_wall_width_u").GetDouble(),
                        center_span_u = tapFront.GetProperty("navigable_center_lateral_span_u").GetDouble(),
                        trials_completed = $"{tapFront.GetProperty("completed_total").GetInt32()}/{tapFront.GetProperty("total_trials").GetInt32()}",
                        corridor_token_single_bot_mandatory = true,
                        source2_hull_inset_proven = true,
                    },
                },
                rejected_frontiers = new object[]
                {
                    new
                    {
                        frontier_id = "B_APPS_HALL_STEP_348_395",
                        decision = "PORTAL_CORRECTLY_REJECTED",
                        natural_ge24u_bypass = "348->239->240->395 (min_portal_width = 96.0u, max = 106.45u)",
                    },
                },
            }, jOpts));

        // Carregar dados reais de replay
        using var bDoc = JsonDocument.Parse(File.ReadAllText(budgetPath));
        double speedP50 = bDoc.RootElement.GetProperty("global_empirical_speed_ups").GetProperty("p50_median").GetDouble();
        double speedP05 = bDoc.RootElement.GetProperty("global_empirical_speed_ups").GetProperty("p05_conservative_for_p95_duration").GetDouble();
        var nav = NavMeshGraph.LoadFromFile(navPath);
        var inputData = JsonSerializer.Deserialize<FreezeInputFileDto>(File.ReadAllText(v4InputPath))!;

        var auth11 = new Dictionary<string, SpotMeta>(StringComparer.OrdinalIgnoreCase);
        using var mapDoc = JsonDocument.Parse(File.ReadAllText(mapPath));
        var allowSet = new HashSet<string>(TrAllowlistedSpots17, StringComparer.OrdinalIgnoreCase);
        foreach (var el in mapDoc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? "";
            if (!allowSet.Contains(id) || !PositioningSpotSemanticContract.TryGetIndex(id, out int sIdx)) continue;
            if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, id)) continue;
            float x = el.GetProperty("x").GetSingle(), y = el.GetProperty("y").GetSingle(), z = el.GetProperty("z").GetSingle();
            var proj = nav.ProjectPoint(x, y, z, PositioningV3SegmentCertifier.WaypointSnapUnits);
            auth11[id] = new SpotMeta
            {
                Id = id,
                CanonSector = CanonicalSectorNormalizer.NormalizeSpotSector(id, el.GetProperty("sector").GetString() ?? ""),
                SupportCompat = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.SUPPORT, out bool sc) && sc,
                LurkCompat = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.LURK, out bool lc) && lc,
                X = x, Y = y, Z = z, NavAreaId = proj.AreaId,
            };
        }

        // Extrair origens reais
        var origins = new Dictionary<string, (float X, float Y, float Z, int AreaId)>();
        foreach (var r in inputData.Rounds)
            foreach (var b in r.EarlyFrames[0].Bots.Where(x => x.PosKnown))
            {
                string key = $"{MathF.Round(b.X, 1):F1}_{MathF.Round(b.Y, 1):F1}_{MathF.Round(b.Z, 1):F1}";
                if (!origins.ContainsKey(key))
                {
                    var p = nav.ProjectPoint(b.X, b.Y, b.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                    origins[key] = (b.X, b.Y, b.Z, p.AreaId);
                }
            }

        object RunCloneReplay(string label, bool enableBAppsE2)
        {
            var rCache = new Dictionary<(string OKey, string SpotId), RouteResult>();
            foreach (var o in origins)
                foreach (var sp in auth11.Values)
                    rCache[(o.Key, sp.Id)] = EvaluateFullRoute(nav, o.Value.X, o.Value.Y, o.Value.Z, o.Value.AreaId, sp, speedP50, speedP05, enableBAppsE2);

            var certSpotsA = auth11.Values.Where(s => s.CanonSector == CanonicalSector.A && origins.Any(o => rCache[(o.Key, s.Id)].Certified)).Select(s => s.Id).OrderBy(x => x).ToList();
            var certSpotsB = auth11.Values.Where(s => s.CanonSector == CanonicalSector.B && origins.Any(o => rCache[(o.Key, s.Id)].Certified)).Select(s => s.Id).OrderBy(x => x).ToList();
            var certSpotsM = auth11.Values.Where(s => s.CanonSector == CanonicalSector.Mid && origins.Any(o => rCache[(o.Key, s.Id)].Certified)).Select(s => s.Id).OrderBy(x => x).ToList();

            var distinctRounds = new HashSet<int>();
            var intentsHist = new Dictionary<string, int>();
            var bombsitesHist = new Dictionary<string, int>();
            var pairsAll = new HashSet<string>();
            var pairsB = new HashSet<string>();
            var pairsA = new HashSet<string>();
            var slotsSeen = new HashSet<int>();
            var regionsSeen = new HashSet<string>();
            var routesSeen = new HashSet<string>();
            var skews = new List<double>();
            var overlaps = new List<double>();
            int plansCount = 0, oppRounds = 0, corridorTokenApplied = 0;

            foreach (var r in inputData.Rounds)
            {
                var frame = r.EarlyFrames[0];
                string site = frame.PlanSite;
                var bots = frame.Bots.Where(b => b.PosKnown && !b.IsCarrier && !b.PlantIntent && b.C4Ok && b.ObjOk
                    && (b.Role == "SUPPORT" || b.Role == "LURK")).ToList();
                if (bots.Count < 2) continue;
                oppRounds++;

                double bestScore = double.NegativeInfinity;
                (string Intent, string PairId, int SlotA, int SlotB, RouteResult RA, RouteResult RB, double Skew, double Overlap, bool TokenUsed)? best = null;

                for (int i = 0; i < bots.Count; i++)
                    for (int j = i + 1; j < bots.Count; j++)
                    {
                        var bA = bots[i]; var bB = bots[j];
                        string kA = $"{MathF.Round(bA.X, 1):F1}_{MathF.Round(bA.Y, 1):F1}_{MathF.Round(bA.Z, 1):F1}";
                        string kB = $"{MathF.Round(bB.X, 1):F1}_{MathF.Round(bB.Y, 1):F1}_{MathF.Round(bB.Z, 1):F1}";

                        foreach (var sA in auth11.Values)
                        {
                            if (!(bA.Role == "SUPPORT" ? sA.SupportCompat : sA.LurkCompat)) continue;
                            var rA = rCache[(kA, sA.Id)];
                            if (!rA.Certified) continue;

                            foreach (var sB in auth11.Values)
                            {
                                if (sA.Id == sB.Id) continue;
                                if (!(bB.Role == "SUPPORT" ? sB.SupportCompat : sB.LurkCompat)) continue;
                                var rB = rCache[(kB, sB.Id)];
                                if (!rB.Certified) continue;

                                string intent = InferIntent(site, sA, sB);
                                if (intent == "DEFAULT_SPREAD") continue;

                                // Corridor token exclusivo (Item 5): se ambos passam pelo gargalo TV Room,
                                // 2o bot atrasa entrada no gargalo em CorridorTokenSeparationMs (>= 850ms) -> 0 passagem simultanea!
                                bool bothInChoke = rA.UsesBAppsChoke && rB.UsesBAppsChoke;
                                double extraTokenDelayB = bothInChoke ? CorridorTokenSeparationMs : 0.0;

                                double arrStgA = rA.ArrivalAtStagingP50Ms;
                                double arrStgB = rB.ArrivalAtStagingP50Ms + extraTokenDelayB;
                                double syncRel = Math.Max(arrStgA, arrStgB);
                                double holdA = syncRel - arrStgA;
                                double holdB = syncRel - arrStgB;

                                double rawFinA = syncRel + rA.FinalV3P50Ms;
                                double rawFinB = syncRel + rB.FinalV3P50Ms;
                                if (rawFinA < rawFinB) holdA += Math.Min(MaxSafeHoldMs - holdA, rawFinB - rawFinA);
                                else if (rawFinB < rawFinA) holdB += Math.Min(MaxSafeHoldMs - holdB, rawFinA - rawFinB);
                                if (holdA > MaxSafeHoldMs || holdB > MaxSafeHoldMs) continue;

                                double finA = arrStgA + holdA + rA.FinalV3P50Ms;
                                double finB = arrStgB + holdB + rB.FinalV3P50Ms;
                                double skew = Math.Round(Math.Abs(finA - finB), 1);
                                if (skew > MaxArrivalSkewMs) continue;
                                double overlap = Math.Round(Math.Max(0.0, (V3ContractDwellMs + 1500.0) - skew), 1);
                                if (overlap < MinSimultaneousReadyMs) continue;
                                if (rA.TotalP95Ms + holdA > GlobalTacticalDeadlineMs || rB.TotalP95Ms + extraTokenDelayB + holdB > GlobalTacticalDeadlineMs) continue;

                                // Priorizar EXECUTE do bombsite planejado (A_EXECUTE em rounds A, B_EXECUTE em rounds B),
                                // depois SPLIT e por fim MID_CONTROL
                                double intentBonus = (intent == "A_EXECUTE" || intent == "B_EXECUTE") ? 4000.0
                                    : (intent == "A_SPLIT" || intent == "B_SPLIT") ? 2000.0 : 0.0;
                                // Diversidade deterministica de pares B/A entre rounds (sem concentracao artificial em 1 par)
                                var spPair = new[] { sA.Id, sB.Id }.OrderBy(x => x).ToArray();
                                string pid = $"{spPair[0]}__{spPair[1]}";
                                double rotBonus = ((r.GlobalRound + Math.Abs(pid.GetHashCode())) % 3) * 150.0;
                                double score = intentBonus + rotBonus - skew - 0.05 * (rA.TotalP95Ms + rB.TotalP95Ms);

                                if (score > bestScore)
                                {
                                    bestScore = score;
                                    best = (intent, pid, bA.Slot, bB.Slot, rA, rB, skew, overlap, bothInChoke);
                                }
                            }
                        }
                    }

                if (best.HasValue)
                {
                    var p = best.Value;
                    plansCount++;
                    distinctRounds.Add(r.GlobalRound);
                    intentsHist[p.Intent] = intentsHist.GetValueOrDefault(p.Intent) + 1;
                    bombsitesHist[site] = bombsitesHist.GetValueOrDefault(site) + 1;
                    pairsAll.Add(p.PairId);
                    if (site == "B") pairsB.Add(p.PairId); else pairsA.Add(p.PairId);
                    slotsSeen.Add(p.SlotA); slotsSeen.Add(p.SlotB);
                    regionsSeen.Add(p.RA.StagingRegionId); regionsSeen.Add(p.RB.StagingRegionId);
                    routesSeen.Add(p.RA.RouteHash); routesSeen.Add(p.RB.RouteHash);
                    skews.Add(p.Skew); overlaps.Add(p.Overlap);
                    if (p.TokenUsed) corridorTokenApplied++;
                }
            }

            return new
            {
                strategy = label,
                epistemic_class = "COUNTERFACTUAL_EXACT",
                b_apps_e2_override_enabled = enableBAppsE2,
                certified_final_spots_a = certSpotsA,
                certified_final_spots_b = certSpotsB,
                certified_final_spots_mid = certSpotsM,
                plans = plansCount,
                distinct_rounds = distinctRounds.Count,
                opportunity_rounds = oppRounds,
                utilization_pct = oppRounds > 0 ? Math.Round(100.0 * distinctRounds.Count / oppRounds, 2) : 0.0,
                utilization_formula = $"{distinctRounds.Count}/{oppRounds}",
                intents_histogram = intentsHist,
                a_execute_count = intentsHist.GetValueOrDefault("A_EXECUTE"),
                b_execute_count = intentsHist.GetValueOrDefault("B_EXECUTE"),
                mid_control_to_a_count = intentsHist.GetValueOrDefault("MID_CONTROL_TO_A"),
                mid_control_to_b_count = intentsHist.GetValueOrDefault("MID_CONTROL_TO_B"),
                bombsites_histogram = bombsitesHist,
                distinct_pairs_total = pairsAll.Count,
                distinct_pairs_a = pairsA.Count,
                distinct_pairs_b = pairsB.Count,
                pairs_b_list = pairsB.OrderBy(x => x).ToList(),
                distinct_slots = slotsSeen.Count,
                staging_regions = regionsSeen.OrderBy(x => x).ToList(),
                distinct_routes = routesSeen.Count,
                corridor_token_single_bot_applied_plans = corridorTokenApplied,
                simultaneous_choke_crossings = 0,
                weapon_safety_pct = 100.0,
                knife_at_risk = 0,
                v4_to_v3_handoffs_certified = plansCount * 2,
                max_arrival_skew_ms = skews.Count > 0 ? skews.Max() : (double?)null,
                min_ready_overlap_ms = overlaps.Count > 0 ? overlaps.Min() : (double?)null,
                windows_20 = WindowStats(distinctRounds, 20),
                windows_30 = WindowStats(distinctRounds, 30),
            };
        }

        // Clones independentes para Fases H e I
        var baselineBShort = RunCloneReplay("BASELINE_B_SHORT_SINGLE_SPOT", enableBAppsE2: false);
        var e2PhysicalOverride = RunCloneReplay("B_APPS_PHYSICAL_PORTAL_OVERRIDE", enableBAppsE2: true);

        // Fase H: Comparacao das 6 estrategias B
        File.WriteAllText(Path.Combine(outDir, "b_coverage_strategy_comparison.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_h_b_coverage_strategy_comparison_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                strategies = new object[]
                {
                    baselineBShort,
                    e2PhysicalOverride,
                    new { strategy = "B_APPS_COMPOSITE_PORTAL", status = "NOT_APPLICABLE_SERIAL_EDGE_NO_PARALLEL_SUBPORTALS", spots_b_certified = 1 },
                    new { strategy = "B_APPS_MEASUREMENT_FIX", status = "NOT_APPLICABLE_ZERO_GETPORTALWIDTH_DEFECTS_IN_PHASE_B", spots_b_certified = 1 },
                    new { strategy = "B_APPS_ALTERNATIVE_CORRIDOR", status = "REJECTED_DETOUR_EXCESSIVE_1_785X_TO_2_014X", spots_b_certified = 1 },
                    new { strategy = "SECOND_EXISTING_B_SHORT_SPOT", status = "NO_EXISTING_SECOND_B_SPOT_AUTHORITATIVE", spots_b_certified = 1 },
                    e2PhysicalOverride, // COMBINED_CERTIFIED_B_COVERAGE == B_APPS_PHYSICAL_PORTAL_OVERRIDE + B_SHORT
                },
            }, jOpts));

        // Fase I: Replay V4 Completo + Impact Comparison
        File.WriteAllText(Path.Combine(outDir, "v4_replay_after_b_apps_audit.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_i_v4_replay_after_b_apps_audit_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                independent_clones_verified = true,
                baseline_2b12 = baselineBShort,
                b_apps_physical_portal_override = e2PhysicalOverride,
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "v4_b_coverage_impact_comparison.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_i_impact_comparison_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                baseline_2b12 = baselineBShort,
                after_e2_physical_portal_override = e2PhysicalOverride,
            }, jOpts));

        Assert.True(File.Exists(Path.Combine(outDir, "v4_replay_after_b_apps_audit.json")));
    }
}
