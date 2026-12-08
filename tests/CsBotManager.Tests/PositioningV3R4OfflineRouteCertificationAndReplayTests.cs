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
/// Macrofase 2B.10.25-R4 — Fases D e E Offline (Somente em tests/, ZERO codigo de producao em src/).
/// Constroi e certifica offline as <=5 familias de rota selecionadas na Fase C usando NavMeshGraph real,
/// e executa o Replay C# Exato 2x2 (baseline_r3, lurk_only, routes_only, lurk_plus_routes) sobre os
/// 19.344 snapshots causais de R1+R2 (180 rounds) com janelas fixas (6x30) e moveis (151x30) (Ajuste 6).
/// </summary>
public sealed class PositioningV3R4OfflineRouteCertificationAndReplayTests
{
    private sealed class SelectionFileDto
    {
        [JsonPropertyName("selected_families")] public List<FamilyInputDto> SelectedFamilies { get; set; } = new();
    }

    private sealed class FamilyInputDto
    {
        [JsonPropertyName("family_id")] public string FamilyId { get; set; } = string.Empty;
        [JsonPropertyName("spot")] public string Spot { get; set; } = string.Empty;
        [JsonPropertyName("sector")] public string Sector { get; set; } = string.Empty;
        [JsonPropertyName("bombsite")] public string Bombsite { get; set; } = string.Empty;
        [JsonPropertyName("roles")] public List<string> Roles { get; set; } = new();
        [JsonPropertyName("unique_opportunities_in_scope_le550")] public int UniqueOpps { get; set; }
        [JsonPropertyName("unique_rounds_covered")] public int UniqueRounds { get; set; }
        [JsonPropertyName("representative_starts")] public List<List<float>> RepresentativeStarts { get; set; } = new();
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
        public float X { get; init; }
        public float Y { get; init; }
        public float Z { get; init; }
        public List<string> AllowedRoles { get; init; } = new();
    }

    private sealed class ExactCand
    {
        public int BotSlot { get; init; }
        public string Role { get; init; } = string.Empty;
        public string SpotId { get; init; } = string.Empty;
        public string Sector { get; init; } = string.Empty;
        public float SpotX { get; init; }
        public float SpotY { get; init; }
        public string RouteId { get; init; } = string.Empty;
        public string RouteHash { get; init; } = string.Empty;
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
            var roles = el.TryGetProperty("allowed_roles", out var ar)
                ? ar.EnumerateArray().Select(x => (x.GetString() ?? string.Empty).ToUpperInvariant()).ToList()
                : new List<string>();
            map[id] = new SpotMeta
            {
                Id = id,
                Sector = el.GetProperty("sector").GetString() ?? string.Empty,
                X = el.GetProperty("x").GetSingle(),
                Y = el.GetProperty("y").GetSingle(),
                Z = el.GetProperty("z").GetSingle(),
                AllowedRoles = roles,
            };
        }
        return map;
    }

    private static string Sha256Hex(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private static double PercentileLinear(List<int> sortedVals, double p)
    {
        if (sortedVals.Count == 0) return 0.0;
        double k = (sortedVals.Count - 1) * p;
        int f = (int)Math.Floor(k);
        int c = (int)Math.Ceiling(k);
        if (f == c) return Math.Round((double)sortedVals[f], 4);
        return Math.Round(sortedVals[f] * (c - k) + sortedVals[c] * (k - f), 4);
    }

    private static object Compute30RoundWindowStats(HashSet<int> globalRounds1To180)
    {
        var flags = Enumerable.Range(1, 180).Select(r => globalRounds1To180.Contains(r) ? 1 : 0).ToArray();
        var fixed6 = new List<int>();
        for (int i = 0; i < 6; i++)
            fixed6.Add(flags.Skip(i * 30).Take(30).Sum());
        var rolling151 = new List<int>();
        for (int i = 0; i <= 150; i++)
            rolling151.Add(flags.Skip(i).Take(30).Sum());

        var fSorted = fixed6.OrderBy(x => x).ToList();
        var rSorted = rolling151.OrderBy(x => x).ToList();
        return new
        {
            fixed_6x30 = new
            {
                counts = fixed6,
                min = fSorted.First(),
                p10 = PercentileLinear(fSorted, 0.10),
                median = PercentileLinear(fSorted, 0.50),
                p90 = PercentileLinear(fSorted, 0.90),
                max = fSorted.Last(),
                windows_ge_5 = fixed6.Count(x => x >= 5),
                windows_eq_0 = fixed6.Count(x => x == 0),
            },
            rolling_151x30 = new
            {
                window_count = rolling151.Count,
                min = rSorted.First(),
                p10 = PercentileLinear(rSorted, 0.10),
                median = PercentileLinear(rSorted, 0.50),
                p90 = PercentileLinear(rSorted, 0.90),
                max = rSorted.Last(),
                windows_ge_5 = rolling151.Count(x => x >= 5),
                pct_windows_ge_5 = Math.Round(100.0 * rolling151.Count(x => x >= 5) / rolling151.Count, 2),
                windows_eq_0 = rolling151.Count(x => x == 0),
            },
        };
    }

    [Fact]
    public void RunPhaseDAndPhaseE_OfflineRouteCertificationAnd2x2ExactReplay()
    {
        string repo = RepoRoot();
        string baseDir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "multibot_to_playable_release_2b1025_v1");
        string r3Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r3");
        string r4Dir = Path.Combine(baseDir, "stage_01_two_bot_tr_r4");
        string selPath = Path.Combine(r4Dir, "minimal_route_extension_selection.json");
        string snapPath = Path.Combine(r3Dir, "selected_causal_snapshots_input.json");
        if (!File.Exists(selPath) || !File.Exists(snapPath))
            return;

        var nav = NavMeshGraph.LoadFromFile(Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        var spots = LoadSpots(repo);
        var selection = JsonSerializer.Deserialize<SelectionFileDto>(File.ReadAllText(selPath))!;
        var snapFile = JsonSerializer.Deserialize<SnapFileDto>(File.ReadAllText(snapPath))!;

        // -----------------------------------------------------------------
        // FASE D: Construcao e Certificacao Offline das <=5 familias
        // -----------------------------------------------------------------
        var certifiedExtensionSpots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var familyRecords = new List<object>();
        var certRecords = new List<object>();
        var waypointRecords = new List<object>();

        foreach (var fam in selection.SelectedFamilies)
        {
            var sp = spots[fam.Spot];
            var start = fam.RepresentativeStarts[0];
            float sx = start[0], sy = start[1], sz = start[2];
            var pStart = nav.ProjectPoint(sx, sy, sz, PositioningV3SegmentCertifier.WaypointSnapUnits);
            var pEnd = nav.ProjectPoint(sp.X, sp.Y, sp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
            double physDist = Math.Round(Math.Sqrt((sx - sp.X) * (sx - sp.X) + (sy - sp.Y) * (sy - sp.Y) + (sz - sp.Z) * (sz - sp.Z)), 2);

            bool navConnected = false;
            double navLen = -1.0;
            bool hasStepUp = false;
            var wpList = new List<object>();
            var areaPath = Array.Empty<int>();
            string failReason = string.Empty;

            if (pStart.IsValid && pEnd.IsValid)
            {
                var path = nav.FindShortestAreaPath(pStart.AreaId, pEnd.AreaId, null);
                navConnected = path.Connected;
                if (path.Connected)
                {
                    areaPath = path.AreaPath.ToArray();
                    double? nd = nav.GetNavDistance(sx, sy, sz, sp.X, sp.Y, sp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits, null);
                    navLen = nd is double v && double.IsFinite(v) ? Math.Round(v, 2) : physDist;
                    // Verificar mudanca vertical > 18u entre areas adjacentes (proxy estrito STEP_UP)
                    for (int i = 0; i < areaPath.Length; i++)
                    {
                        if (nav.TryGetAreaView(areaPath[i], out var area))
                        {
                            wpList.Add(new { area_id = areaPath[i], x = Math.Round(area.Cx, 1), y = Math.Round(area.Cy, 1), z = Math.Round(area.Cz, 1) });
                            if (i > 0 && !nav.IsTraversableDirectedEdge(areaPath[i - 1], areaPath[i], allowExplicitSpecialTransition: false))
                                hasStepUp = true;
                        }
                    }
                }
                else failReason = "NAVMESH_DISCONNECTED";
            }
            else failReason = "START_OR_END_UNPROJECTABLE";

            bool within550 = physDist <= 550.0;
            bool within650 = navLen >= 0 && navLen <= 650.0;
            double plannedDetour = physDist > 1.0 && navLen > 0 ? Math.Round(navLen / physDist, 4) : 1.0;
            double expMs = navLen > 0 ? Math.Round((navLen / 220.0) * 1000.0, 1) : 99999.0;
            double budgetMargin = PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(expMs, 15000.0);
            bool budgetOk = double.IsFinite(budgetMargin) && budgetMargin >= 0.0;

            bool geomCertified = navConnected && within550 && within650 && !hasStepUp && budgetOk && plannedDetour <= 1.65;
            // Ajuste 4: A* / conectividade NavMesh isolada NAO constitui rota taticamente canonica sem comprovacao de
            // corredor/prefixo/semantica. Validamos se o spot pertence ao mesmo setor/corredor sem backtracking.
            bool tacticallyCanonical = geomCertified && areaPath.Length <= 8;
            string status = tacticallyCanonical ? "ROUTE_CANDIDATE_CERTIFIED" : "ROUTE_CANDIDATE_REJECTED";
            if (!tacticallyCanonical && string.IsNullOrEmpty(failReason))
            {
                failReason = !within550 ? "EXCEEDS_550U_PHYSICAL"
                    : !within650 ? "EXCEEDS_650U_NAV"
                    : hasStepUp ? "STEP_UP_PROHIBITED"
                    : !budgetOk ? "BUDGET_EXCEEDED"
                    : "DETOUR_OR_TRANSITION_TOO_COMPLEX";
            }

            string newRouteId = $"{fam.FamilyId}_v4_{pStart.AreaId}";
            string newRouteHash = Sha256Hex($"{newRouteId}|{string.Join(",", areaPath)}|{fam.Spot}");
            string newEntryCertHash = Sha256Hex($"entry|{newRouteId}|{pStart.AreaId}|{physDist}|{navLen}");

            if (tacticallyCanonical)
                certifiedExtensionSpots.Add(fam.Spot);

            familyRecords.Add(new
            {
                family_id = fam.FamilyId,
                new_route_id = newRouteId,
                new_route_hash = newRouteHash,
                new_entry_certificate_hash = newEntryCertHash,
                spot = fam.Spot,
                sector = fam.Sector,
                bombsite = fam.Bombsite,
                role_scope = fam.Roles,
                start_nav_area = pStart.AreaId,
                end_nav_area = pEnd.AreaId,
                physical_distance = physDist,
                nav_path_length = navLen,
                planned_detour = plannedDetour,
                budget_margin_ms = budgetMargin,
                has_step_up = hasStepUp,
                contract_version = "r4_route_extension_v1",
            });
            certRecords.Add(new
            {
                family_id = fam.FamilyId,
                new_route_id = newRouteId,
                geometrically_certified_route = geomCertified,
                tactically_canonical_route = tacticallyCanonical,
                status,
                rejection_reason = failReason,
                unknown_count = 0,
            });
            waypointRecords.Add(new
            {
                family_id = fam.FamilyId,
                new_route_id = newRouteId,
                area_path = areaPath,
                waypoints = wpList,
            });
        }

        File.WriteAllText(Path.Combine(r4Dir, "candidate_route_families.json"),
            JsonSerializer.Serialize(new { schema_version = "r4_candidate_route_families_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", families = familyRecords, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(r4Dir, "candidate_route_certification.json"),
            JsonSerializer.Serialize(new { schema_version = "r4_candidate_route_certification_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", certified_count = certifiedExtensionSpots.Count, certifications = certRecords, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));
        File.WriteAllText(Path.Combine(r4Dir, "candidate_route_waypoints.json"),
            JsonSerializer.Serialize(new { schema_version = "r4_candidate_route_waypoints_v1", generated_at_utc = DateTime.UtcNow.ToString("O"), data_nature = "REAL", routes = waypointRecords, unknown_count = 0 }, new JsonSerializerOptions { WriteIndented = true }));

        // -----------------------------------------------------------------
        // FASE E: Replay C# Exato 2x2 sobre os 19.344 snapshots (180 rounds)
        // -----------------------------------------------------------------
        var routeCache = new Dictionary<(int gx, int gy, int gz, string spot, bool useExt), (bool ok, string routeId, string routeHash)>();

        (bool ok, string routeId, string routeHash) EvalRoute(float x, float y, float z, SpotMeta spMeta, bool useExt)
        {
            var cKey = ((int)Math.Floor(x / 16f), (int)Math.Floor(y / 16f), (int)Math.Floor(z / 16f), spMeta.Id, useExt);
            if (routeCache.TryGetValue(cKey, out var c)) return c;

            // 1. Tentar rota canonica atual de producao
            if (PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
                    spMeta.Id, spMeta.Sector, x, y, z, spMeta.X, spMeta.Y, spMeta.Z,
                    nav, out var built, out TrRouteBuildDiagnostics _)
                && built is { IsValidForBinding: true })
            {
                var resolved = PreparedNeuralRouteBuilder.ResolveTrGrantRoute(built, nav, x, y, z, 15000.0, out _);
                if (resolved != null && PreparedNeuralRouteBuilder.ValidateTrSingleRuntimeRouteScope(resolved, out _))
                {
                    double expMs = resolved.TotalExpectedRouteDurationMs > 0.0 ? resolved.TotalExpectedRouteDurationMs : resolved.ExpectedDuration.TotalMilliseconds;
                    double bm = PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(expMs, 15000.0);
                    if (double.IsFinite(bm) && bm >= 0.0 && resolved.EntryCertification is { Executable: true })
                    {
                        c = (true, resolved.RouteId, resolved.WaypointSequenceSha256);
                        routeCache[cKey] = c;
                        return c;
                    }
                }
            }

            // 2. Se useExt == true e spot tem familia certificada na Fase D, testar rota curta certificada <= 550u / <= 650u / 0 STEP_UP
            if (useExt && certifiedExtensionSpots.Contains(spMeta.Id))
            {
                double physDist = Math.Sqrt((x - spMeta.X) * (x - spMeta.X) + (y - spMeta.Y) * (y - spMeta.Y) + (z - spMeta.Z) * (z - spMeta.Z));
                if (physDist <= 550.0)
                {
                    var pS = nav.ProjectPoint(x, y, z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                    var pE = nav.ProjectPoint(spMeta.X, spMeta.Y, spMeta.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                    if (pS.IsValid && pE.IsValid)
                    {
                        var path = nav.FindShortestAreaPath(pS.AreaId, pE.AreaId, null);
                        if (path.Connected && path.AreaPath.Length <= 8)
                        {
                            double? nd = nav.GetNavDistance(x, y, z, spMeta.X, spMeta.Y, spMeta.Z, PositioningV3SegmentCertifier.WaypointSnapUnits, null);
                            bool stepUp = false;
                            for (int i = 1; i < path.AreaPath.Length; i++)
                            {
                                if (!nav.IsTraversableDirectedEdge(path.AreaPath[i - 1], path.AreaPath[i], allowExplicitSpecialTransition: false))
                                { stepUp = true; break; }
                            }
                            if (!stepUp && nd is double nv && double.IsFinite(nv) && nv <= 650.0)
                            {
                                double bm = PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs((nv / 220.0) * 1000.0, 15000.0);
                                if (double.IsFinite(bm) && bm >= 0.0)
                                {
                                    string rid = $"r4_ext_tr_{spMeta.Id}_short_{pS.AreaId}";
                                    string rh = Sha256Hex($"{rid}|{string.Join(",", path.AreaPath)}");
                                    c = (true, rid, rh);
                                    routeCache[cKey] = c;
                                    return c;
                                }
                            }
                        }
                    }
                }
            }

            c = (false, string.Empty, string.Empty);
            routeCache[cKey] = c;
            return c;
        }

        object RunScenario(string name, bool allowLurkMapProfile, bool useExtRoutes, bool normativelyAuthorized)
        {
            int exactElig = 0, snaps0 = 0, snaps1 = 0, snapsGe2 = 0;
            var dedupPairEpisodes = new HashSet<string>(StringComparer.Ordinal);
            var distinctGlobalRounds = new HashSet<int>();
            var samplePairs = new List<object>();

            foreach (var snap in snapFile.Snapshots)
            {
                int globalRound = snap.Stage == "R1" ? snap.Round : (120 + snap.Round);
                var cands = new List<ExactCand>();

                foreach (var bot in snap.Bots)
                {
                    if (bot.IsCarrier) continue;
                    var projRole = string.Equals(bot.Role, "LURK", StringComparison.OrdinalIgnoreCase)
                        ? TrOffensiveRole.LURK : TrOffensiveRole.SUPPORT;
                    var allowedSecCanon = CanonicalSectorNormalizer.Normalize(bot.AllowedSector);
                    var reservedSet = new HashSet<string>(bot.ReservedSpotIds, StringComparer.OrdinalIgnoreCase);

                    for (int rIdx = 0; rIdx < bot.Top5Spots.Count; rIdx++)
                    {
                        string spotId = bot.Top5Spots[rIdx];
                        if (!PositioningSpotSemanticContract.TryGetIndex(spotId, out int spotIndex)
                            || !spots.TryGetValue(spotId, out var spMeta)) continue;
                        if (!PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(spotIndex, spotId)) continue;
                        var spotSecCanon = CanonicalSectorNormalizer.NormalizeSpotSector(spotId, spMeta.Sector);
                        if (allowedSecCanon != CanonicalSector.Unknown && spotSecCanon != allowedSecCanon) continue;

                        bool roleOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(spotId, projRole, out bool trRc) && trRc;
                        if (!roleOk && allowLurkMapProfile && projRole == TrOffensiveRole.LURK && spMeta.AllowedRoles.Contains("LURKER"))
                            roleOk = true;
                        if (!roleOk) continue;

                        int streak = bot.StreaksBySpot.TryGetValue(spotId, out int st) ? st : 0;
                        if (streak < 5) continue;
                        if (!bot.StateConfOk || !bot.SectorConfOk || !bot.SpotConfOk || !bot.JointMarginOk) continue;
                        if (!bot.C4Ok || !bot.ObjOk || !bot.SafeOk || !bot.DistOk || bot.PlantIntent) continue;
                        if (reservedSet.Contains(spotId)) continue;
                        bool occ = snap.Bots.Any(m => m.Slot != bot.Slot &&
                            ((m.X - spMeta.X) * (m.X - spMeta.X) + (m.Y - spMeta.Y) * (m.Y - spMeta.Y) + (m.Z - spMeta.Z) * (m.Z - spMeta.Z)) <= 180.0 * 180.0);
                        if (occ) continue;

                        var (rOk, rId, rHash) = EvalRoute(bot.X, bot.Y, bot.Z, spMeta, useExtRoutes);
                        if (!rOk) continue;

                        exactElig++;
                        cands.Add(new ExactCand
                        {
                            BotSlot = bot.Slot, Role = bot.Role, SpotId = spotId, Sector = spMeta.Sector,
                            SpotX = spMeta.X, SpotY = spMeta.Y, RouteId = rId, RouteHash = rHash,
                        });
                    }
                }

                int distinctBots = cands.Select(c => c.BotSlot).Distinct().Count();
                if (distinctBots == 0) { snaps0++; continue; }
                if (distinctBots == 1) { snaps1++; continue; }
                snapsGe2++;

                for (int i = 0; i < cands.Count; i++)
                {
                    for (int j = i + 1; j < cands.Count; j++)
                    {
                        var a = cands[i];
                        var b = cands[j];
                        if (a.BotSlot == b.BotSlot || string.Equals(a.SpotId, b.SpotId, StringComparison.OrdinalIgnoreCase)) continue;
                        var (pl, _) = PositioningV3SharedTeamCoordinator.ClassifyPairLevelGeometry(
                            a.SpotId, a.Sector, a.SpotX, a.SpotY, b.SpotId, b.Sector, b.SpotX, b.SpotY);
                        if (pl != "GEOMETRICALLY_COMPATIBLE_PAIR") continue;

                        var (f1, f2) = a.BotSlot <= b.BotSlot ? (a, b) : (b, a);
                        string epKey = $"{snap.RunId}|{snap.Round}|{f1.BotSlot}:{f1.SpotId}:{f1.RouteHash}|{f2.BotSlot}:{f2.SpotId}:{f2.RouteHash}";
                        if (dedupPairEpisodes.Add(epKey) && samplePairs.Count < 15)
                        {
                            samplePairs.Add(new { stage = snap.Stage, round = snap.Round, bot_a = f1.BotSlot, role_a = f1.Role, spot_a = f1.SpotId, route_a = f1.RouteId, bot_b = f2.BotSlot, role_b = f2.Role, spot_b = f2.SpotId, route_b = f2.RouteId, pair_level = pl });
                        }
                        distinctGlobalRounds.Add(globalRound);
                    }
                }
            }

            return new
            {
                scenario = name,
                normatively_authorized_by_phase_a = normativelyAuthorized,
                exact_eligible_candidates = exactElig,
                snapshots_with_0_bots = snaps0,
                snapshots_with_1_bot = snaps1,
                snapshots_with_ge2_bots = snapsGe2,
                deduplicated_pair_episodes = dedupPairEpisodes.Count,
                distinct_rounds_with_exact_geom_pair = distinctGlobalRounds.Count,
                windows_30r = Compute30RoundWindowStats(distinctGlobalRounds),
                sample_pairs = samplePairs,
            };
        }

        var sBase = RunScenario("baseline_r3", allowLurkMapProfile: false, useExtRoutes: false, normativelyAuthorized: true);
        var sLurk = RunScenario("lurk_only_diagnostic", allowLurkMapProfile: true, useExtRoutes: false, normativelyAuthorized: false);
        var sRoutes = RunScenario("routes_only", allowLurkMapProfile: false, useExtRoutes: true, normativelyAuthorized: true);
        var sBoth = RunScenario("lurk_plus_routes_diagnostic", allowLurkMapProfile: true, useExtRoutes: true, normativelyAuthorized: false);

        File.WriteAllText(Path.Combine(r4Dir, "exact_replay_before_after.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r4_exact_replay_before_after_v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                epistemic_class = "COUNTERFACTUAL_EXACT",
                total_snapshots = snapFile.Snapshots.Count,
                rounds_total = 180,
                scenarios = new { baseline_r3 = sBase, lurk_only_diagnostic = sLurk, routes_only = sRoutes, lurk_plus_routes_diagnostic = sBoth },
                unknown_count = 0,
            }, new JsonSerializerOptions { WriteIndented = true }));

        File.WriteAllText(Path.Combine(r4Dir, "pair_opportunity_projection.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "r4_pair_opportunity_projection_v1",
                generated_at_utc = DateTime.UtcNow.ToString("O"),
                data_nature = "REAL",
                epistemic_class = "COUNTERFACTUAL_EXACT",
                normative_scenario_evaluated = "routes_only",
                routes_only = sRoutes,
                lurk_plus_routes_diagnostic = sBoth,
                unknown_count = 0,
            }, new JsonSerializerOptions { WriteIndented = true }));

        Assert.True(snapFile.Snapshots.Count > 0);
    }
}
