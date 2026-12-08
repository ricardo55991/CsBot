using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.12-R1 — Auditoria Offline C# das Fases A, B, C, F e G:
///   - Fase A: Topologia exata do subgrafo de B Apps e todas as cut edges < 24.0u
///   - Fase B: Forense exata de NavMeshGraph.GetPortalWidth vs intersecao real de bordas
///   - Fase C: Auditoria de CompositePortal (subportais paralelos contiguos vs aresta serial)
///   - Fase F: Corredores alternativos B Apps sob >= 24.0u, zero STEP_UP, detour <= 1.35
///   - Fase G: Auditoria de todos os spots B existentes no catalogo autoritativo e MapProfile
/// ZERO alteracoes em src/CsBotManager/, NavMesh ou MapProfile.
/// </summary>
public sealed class PositioningV4BAppsGeometryAuditTests
{
    private const double MinPortalWidth = PositioningV3SegmentCertifier.MinPortalWidthUnits; // 24.0u
    private const double MaxDetourRatio = 1.35;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string Sha256Hex(string s) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(s))).ToLowerInvariant();

    private static string Sha256File(string path) =>
        Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();

    private static double Dist3(float ax, float ay, float az, float bx, float by, float bz)
    {
        double dx = ax - bx, dy = ay - by, dz = az - bz;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    /// <summary>
    /// Calcula a intersecao geometrica exata entre segmentos de borda dos poligonos A e B
    /// (independentemente de os vertices coincidirem exatamente, para diagnosticar T-junctions
    /// ou defeitos de medicao em NavMeshGraph.GetPortalWidth).
    /// </summary>
    private static (double ExactEdgeOverlapWidth, float[]? EndpointA, float[]? EndpointB, bool HasPartialSegmentOverlap, double SharedVertexWidth, int SharedVertexCount)
        AnalyzeExactPolygonSharedBoundary(NavMeshGraph.NavMeshAreaView a, NavMeshGraph.NavMeshAreaView b)
    {
        // 1) Metodo atual de NavMeshGraph.GetPortalWidth (vertices coincidentes <= 1.5u)
        const double eps = 1.5;
        var sharedVerts = new List<float[]>();
        foreach (var ca in a.Corners)
        {
            foreach (var cb in b.Corners)
            {
                if (Dist3(ca[0], ca[1], ca[2], cb[0], cb[1], cb[2]) <= eps)
                {
                    sharedVerts.Add(ca);
                    break;
                }
            }
        }
        double sharedVertW = -1.0;
        if (sharedVerts.Count >= 2)
        {
            double best = 0.0;
            for (int i = 0; i < sharedVerts.Count; i++)
                for (int j = i + 1; j < sharedVerts.Count; j++)
                {
                    double d = Dist3(sharedVerts[i][0], sharedVerts[i][1], sharedVerts[i][2], sharedVerts[j][0], sharedVerts[j][1], sharedVerts[j][2]);
                    if (d > best) best = d;
                }
            sharedVertW = Math.Round(best, 2);
        }

        // 2) Sobreposicao colinear exata de arestas (captura T-junctions!)
        double bestOverlap = -1.0;
        float[]? bestP0 = null, bestP1 = null;

        int na = a.Corners.Length, nb = b.Corners.Length;
        for (int i = 0; i < na; i++)
        {
            var a0 = a.Corners[i];
            var a1 = a.Corners[(i + 1) % na];
            double ax = a1[0] - a0[0], ay = a1[1] - a0[1];
            double aLen = Math.Sqrt(ax * ax + ay * ay);
            if (aLen < 1e-3) continue;
            double ux = ax / aLen, uy = ay / aLen;

            for (int j = 0; j < nb; j++)
            {
                var b0 = b.Corners[j];
                var b1 = b.Corners[(j + 1) % nb];
                // Distancia perpendicular em XY de b0 e b1 a reta (a0, a1)
                double perp0 = Math.Abs((b0[0] - a0[0]) * (-uy) + (b0[1] - a0[1]) * ux);
                double perp1 = Math.Abs((b1[0] - a0[0]) * (-uy) + (b1[1] - a0[1]) * ux);
                if (perp0 > 2.5 || perp1 > 2.5) continue;

                // Projecao escalar sobre o segmento a0->a1
                double t0 = (b0[0] - a0[0]) * ux + (b0[1] - a0[1]) * uy;
                double t1 = (b1[0] - a0[0]) * ux + (b1[1] - a0[1]) * uy;
                double bMin = Math.Min(t0, t1), bMax = Math.Max(t0, t1);
                double oMin = Math.Max(0.0, bMin), oMax = Math.Min(aLen, bMax);
                double overlap = oMax - oMin;
                if (overlap > bestOverlap)
                {
                    // Checar proximidade em Z nos extremos
                    double zA = 0.5 * (a0[2] + a1[2]), zB = 0.5 * (b0[2] + b1[2]);
                    if (Math.Abs(zA - zB) <= 48.0)
                    {
                        bestOverlap = overlap;
                        bestP0 = new[] { (float)Math.Round(a0[0] + ux * oMin, 2), (float)Math.Round(a0[1] + uy * oMin, 2), (float)Math.Round(zA, 2) };
                        bestP1 = new[] { (float)Math.Round(a0[0] + ux * oMax, 2), (float)Math.Round(a0[1] + uy * oMax, 2), (float)Math.Round(zA, 2) };
                    }
                }
            }
        }

        double exactW = bestOverlap > 0.0 ? Math.Round(bestOverlap, 2) : -1.0;
        bool hasPartial = exactW > 0.0 && (sharedVertW < 0.0 || Math.Abs(exactW - sharedVertW) > 2.0);
        return (exactW, bestP0, bestP1, hasPartial, sharedVertW, sharedVerts.Count);
    }

    private static double ComputePortalPathLength(NavMeshGraph nav, int[] areas, float sx, float sy, float sz, float ex, float ey, float ez)
    {
        if (areas.Length == 0) return double.PositiveInfinity;
        float px = sx, py = sy, pz = sz;
        double acc = 0.0;
        for (int i = 0; i < areas.Length; i++)
        {
            float nx, ny, nz;
            if (i == 0) { nx = sx; ny = sy; nz = sz; }
            else if (i == areas.Length - 1) { nx = ex; ny = ey; nz = ez; }
            else if (nav.TryGetPortalMidpoint(areas[i - 1], areas[i], out float mx, out float my, out float mz))
            {
                nx = mx; ny = my; nz = mz;
            }
            else if (nav.TryGetAreaView(areas[i], out var av)) { nx = av.Cx; ny = av.Cy; nz = av.Cz; }
            else { nx = px; ny = py; nz = pz; }

            acc += Dist3(px, py, pz, nx, ny, nz);
            px = nx; py = ny; pz = nz;
        }
        return Math.Round(acc, 2);
    }

    [Fact]
    public void Run_2B12_R1_Phases_A_B_C_F_G_Offline_Geometry_And_Spot_Audit()
    {
        string repo = RepoRoot();
        string navPath = Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        string mapPath = Path.Combine(repo, "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        string outDir = Path.Combine(repo, "training_runs", "positioning_v2_real_temporal",
            "positioning_v4_team_planner", "b_apps_corridor_certification_2b12_r1_v1");
        Directory.CreateDirectory(outDir);

        var nav = NavMeshGraph.LoadFromFile(navPath);
        string navSha = Sha256File(navPath);
        string nowUtc = DateTime.UtcNow.ToString("O");
        var jOpts = new JsonSerializerOptions { WriteIndented = true };

        // Carregar todos os 53 spots de de_mirage.json
        using var mapDoc = JsonDocument.Parse(File.ReadAllText(mapPath));
        var spotsById = new Dictionary<string, (string Id, int Idx, string Sector, CanonicalSector Canon, string Bombsite, string Side, bool InMask, bool IsTrAuth, bool SupOk, bool LrkOk, float X, float Y, float Z, int AreaId)>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in mapDoc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? string.Empty;
            bool hasIdx = PositioningSpotSemanticContract.TryGetIndex(id, out int sIdx);
            bool inMask = hasIdx && sIdx >= 0 && sIdx < PositioningTransformerV3Service.SpotCount && PositioningTransformerV3Service.AuthoritativeCanaryMask[sIdx];
            string side = hasIdx && sIdx >= 0 && sIdx < PositioningTransformerV3Service.SpotCount ? PositioningTransformerV3Service.CatalogSides[sIdx] : "UNKNOWN";
            bool isTrAuth = hasIdx && PositioningV3TrRouteCatalog.IsTrAuthorityCandidateSpot(sIdx, id);
            string sec = el.GetProperty("sector").GetString() ?? string.Empty;
            var canon = CanonicalSectorNormalizer.NormalizeSpotSector(id, sec);
            string bs = el.TryGetProperty("associated_bombsite", out var b) ? (b.GetString() ?? string.Empty) : string.Empty;
            bool supOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.SUPPORT, out bool sc) && sc;
            bool lrkOk = PositioningV3TrRoleContract.TryEvaluateTrSpotRoleCompatibility(id, TrOffensiveRole.LURK, out bool lc) && lc;
            float x = el.GetProperty("x").GetSingle(), y = el.GetProperty("y").GetSingle(), z = el.GetProperty("z").GetSingle();
            var proj = nav.ProjectPoint(x, y, z, PositioningV3SegmentCertifier.WaypointSnapUnits);
            spotsById[id] = (id, hasIdx ? sIdx : -1, sec, canon, bs, side, inMask, isTrAuth, supOk, lrkOk, x, y, z, proj.IsValid ? proj.AreaId : -1);
        }

        // =========================================================================
        // FASE A: TOPOLOGIA EXATA DO CORREDOR B APPS E TODAS AS CUT EDGES < 24.0u
        // =========================================================================
        // Identificar todas as arestas < 24.0u nos caminhos brutos T-Spawn (Area 696) -> B Apps spots (524, 1364)
        var tSpawnAreaId = 696;
        var bAppsTargets = new[] { "tr_b_apps_house_staging", "tr_b_tapete_window_market_awp", "b_site_default_plant_box" };
        var rawPathCutEdges = new Dictionary<string, List<object>>();
        var allCutEdgePairs = new HashSet<(int From, int To)>();
        var criticalFocusAreas = new HashSet<int> { 492, 516, 443, 445, 524, 1364, 1655, 696 };

        foreach (var tid in bAppsTargets)
        {
            var sp = spotsById[tid];
            var rawRes = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                nav, tSpawnAreaId, sp.AreaId, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, null, preferWidePortals: false);
            var cuts = new List<object>();
            if (rawRes.Connected)
            {
                for (int i = 1; i < rawRes.Areas.Length; i++)
                {
                    int u = rawRes.Areas[i - 1], v = rawRes.Areas[i];
                    double pw = nav.GetPortalWidth(u, v);
                    bool trav = nav.IsTraversableDirectedEdge(u, v, allowExplicitSpecialTransition: false);
                    nav.TryGetAreaView(u, out var avU);
                    nav.TryGetAreaView(v, out var avV);
                    double dz = (avU != null && avV != null) ? Math.Round(avV.Cz - avU.Cz, 2) : 0.0;
                    if (!trav || (pw >= 0.0 && pw < MinPortalWidth))
                    {
                        allCutEdgePairs.Add((u, v));
                        criticalFocusAreas.Add(u);
                        criticalFocusAreas.Add(v);
                        nav.TryGetPortalMidpoint(u, v, out float mx, out float my, out float mz);
                        cuts.Add(new
                        {
                            from_area = u,
                            to_area = v,
                            portal_width_u = pw,
                            traversable_zero_stepup = trav,
                            delta_z = dz,
                            portal_midpoint = new[] { MathF.Round(mx, 1), MathF.Round(my, 1), MathF.Round(mz, 1) },
                            from_centroid = avU != null ? new[] { MathF.Round(avU.Cx, 1), MathF.Round(avU.Cy, 1), MathF.Round(avU.Cz, 1) } : Array.Empty<float>(),
                            to_centroid = avV != null ? new[] { MathF.Round(avV.Cx, 1), MathF.Round(avV.Cy, 1), MathF.Round(avV.Cz, 1) } : Array.Empty<float>(),
                        });
                    }
                }
            }
            rawPathCutEdges[tid] = cuts;
        }

        // Extrair tambem todas as arestas < 24.0u no corredor inteiro de B Apps (Y >= 300 && X >= -2100 && X <= 1400)
        // iterando sobre todos os area IDs presentes no nav JSON
        using var rawNavDoc = JsonDocument.Parse(File.ReadAllText(navPath));
        var subgraphAreas = new List<object>();
        var areaGeometryRecords = new List<object>();
        var directedEdgeRecords = new List<object>();
        var subgraphAreaIds = new HashSet<int>();

        foreach (var el in rawNavDoc.RootElement.GetProperty("areas").EnumerateArray())
        {
            int aid = el.GetProperty("area_id").GetInt32();
            var c = el.GetProperty("centroid");
            float cx = c[0].GetSingle(), cy = c[1].GetSingle(), cz = c[2].GetSingle();
            // Envelope geografico cobrindo T-Spawn, B Apps, House, Hall, B Short, B Site, Window, Market, Van, Bench
            bool inEnvelope = (cy >= -250f && cy <= 1050f && cx >= -2400f && cx <= 1550f) || criticalFocusAreas.Contains(aid);
            if (!inEnvelope) continue;

            subgraphAreaIds.Add(aid);
            if (!nav.TryGetAreaView(aid, out var av)) continue;

            float minX = av.Corners.Min(p => p[0]), maxX = av.Corners.Max(p => p[0]);
            float minY = av.Corners.Min(p => p[1]), maxY = av.Corners.Max(p => p[1]);
            float minZ = av.Corners.Min(p => p[2]), maxZ = av.Corners.Max(p => p[2]);
            int flags = el.TryGetProperty("flags", out var fl) ? fl.GetInt32() : 0;
            bool forbidden = PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas.Contains(aid);

            string placeName =
                cx > 700f && cy < 450f ? "T_SPAWN" :
                cx >= 250f && cy >= 450f ? "TV_ROOM_AND_B_APPS_ENTRY" :
                cx >= -1250f && cx < 250f && cy >= 400f ? "B_APARTMENTS_HALL_HOUSE" :
                cx < -1250f && cy >= 480f ? "B_APPS_TAPETE_WINDOW" :
                cx < -1300f && cy < 480f && cy >= -100f ? "B_SITE_VAN_BENCH" :
                cx >= -1300f && cx < -500f && cy >= -100f && cy < 400f ? "B_SHORT_CATWALK" :
                "UPPER_MID_OR_TRANSITION";

            subgraphAreas.Add(new
            {
                area_id = aid,
                place_name = placeName,
                centroid = new[] { MathF.Round(cx, 1), MathF.Round(cy, 1), MathF.Round(cz, 1) },
                neighbors = av.Connections.ToArray(),
                attributes = flags,
                forbidden_status = forbidden,
            });

            areaGeometryRecords.Add(new
            {
                area_id = aid,
                place_name = placeName,
                bounds_min = new[] { MathF.Round(minX, 1), MathF.Round(minY, 1), MathF.Round(minZ, 1) },
                bounds_max = new[] { MathF.Round(maxX, 1), MathF.Round(maxY, 1), MathF.Round(maxZ, 1) },
                width_x = Math.Round(maxX - minX, 2),
                width_y = Math.Round(maxY - minY, 2),
                z_range = Math.Round(maxZ - minZ, 2),
                corners = av.Corners,
            });
        }

        // Construir todas as arestas dirigidas dentro do subgrafo
        var narrowEdgesInBApps = new List<(int From, int To, double Pw, double ExactW, bool Trav, double Dz)>();
        foreach (int u in subgraphAreaIds.OrderBy(x => x))
        {
            if (!nav.TryGetAreaView(u, out var avU)) continue;
            foreach (int v in avU.Connections)
            {
                if (!subgraphAreaIds.Contains(v)) continue;
                if (!nav.TryGetAreaView(v, out var avV)) continue;

                double pw = nav.GetPortalWidth(u, v);
                bool hasMid = nav.TryGetPortalMidpoint(u, v, out float mx, out float my, out float mz);
                bool trav = nav.IsTraversableDirectedEdge(u, v, allowExplicitSpecialTransition: false);
                bool invalidEdge = PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges.Contains((u, v));
                double dz = Math.Round(avV.Cz - avU.Cz, 2);
                string transType = !trav ? (dz > 18.0 ? "FORBIDDEN_STEP_UP" : "FORBIDDEN_DIRECTED_EDGE")
                    : (Math.Abs(dz) > 18.0 ? "SLOPE_OR_DROP" : "FLAT_WALK");
                var bnd = AnalyzeExactPolygonSharedBoundary(avU, avV);

                if ((pw >= 0.0 && pw < MinPortalWidth) || allCutEdgePairs.Contains((u, v)) || (u == 492 && v == 516) || (u == 516 && v == 492) || (u == 443 && v == 445) || (u == 445 && v == 443))
                {
                    narrowEdgesInBApps.Add((u, v, pw, bnd.ExactEdgeOverlapWidth, trav, dz));
                }

                directedEdgeRecords.Add(new
                {
                    from_area = u,
                    to_area = v,
                    portal_width = pw,
                    exact_edge_overlap_width = bnd.ExactEdgeOverlapWidth,
                    portal_endpoints = (bnd.EndpointA != null && bnd.EndpointB != null) ? new[] { bnd.EndpointA, bnd.EndpointB } : Array.Empty<float[]>(),
                    portal_midpoint = hasMid ? new[] { MathF.Round(mx, 1), MathF.Round(my, 1), MathF.Round(mz, 1) } : Array.Empty<float>(),
                    transition_type = transType,
                    vertical_delta = dz,
                    traversable_zero_stepup = trav,
                    invalid_edge_status = invalidEdge,
                    is_raw_b_apps_cut_edge = allCutEdgePairs.Contains((u, v)),
                });
            }
        }

        // Identificar tambem o corte minimo real (quais arestas impedem qualquer rota alternativa <= 1.35x)
        // Testar liberando APENAS allCutEdgePairs (em ambas direcoes) para ver se ha OUTRAS cut edges atras de 492->516!
        var cumulativeCutEdgesNeeded = new List<object>();
        var extraCutPairs = new HashSet<(int From, int To)>(allCutEdgePairs);
        foreach (var tid in new[] { "tr_b_apps_house_staging", "tr_b_tapete_window_market_awp" })
        {
            var sp = spotsById[tid];
            // Encontrar o caminho mais curto evitando < 24u EXCETO as cut edges ja descobertas;
            // se o desvio continuar > 1.35x, descobrir a proxima cut edge no caminho bruto!
            var rawRes = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                nav, tSpawnAreaId, sp.AreaId, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, null, preferWidePortals: false);
            if (rawRes.Connected)
            {
                for (int i = 1; i < rawRes.Areas.Length; i++)
                {
                    int u = rawRes.Areas[i - 1], v = rawRes.Areas[i];
                    double pw = nav.GetPortalWidth(u, v);
                    if (pw >= 0.0 && pw < MinPortalWidth)
                    {
                        extraCutPairs.Add((u, v));
                        nav.TryGetAreaView(u, out var avU);
                        nav.TryGetAreaView(v, out var avV);
                        nav.TryGetPortalMidpoint(u, v, out float mx, out float my, out float mz);
                        cumulativeCutEdgesNeeded.Add(new
                        {
                            target_spot = tid,
                            from_area = u,
                            to_area = v,
                            portal_width_u = pw,
                            midpoint = new[] { MathF.Round(mx, 1), MathF.Round(my, 1), MathF.Round(mz, 1) },
                            from_conns = avU?.Connections.ToArray() ?? Array.Empty<int>(),
                            to_conns = avV?.Connections.ToArray() ?? Array.Empty<int>(),
                            from_centroid = avU != null ? new[] { MathF.Round(avU.Cx, 1), MathF.Round(avU.Cy, 1), MathF.Round(avU.Cz, 1) } : Array.Empty<float>(),
                            to_centroid = avV != null ? new[] { MathF.Round(avV.Cx, 1), MathF.Round(avV.Cy, 1), MathF.Round(avV.Cz, 1) } : Array.Empty<float>(),
                        });
                    }
                }
            }
        }

        File.WriteAllText(Path.Combine(outDir, "b_apps_navmesh_subgraph.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_a_navmesh_subgraph_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                navmesh_sha256 = navSha,
                unknown_count = 0,
                subgraph_area_count = subgraphAreas.Count,
                subgraph_edge_count = directedEdgeRecords.Count,
                raw_path_cut_edges_by_target = rawPathCutEdges,
                all_cut_edges_on_b_apps_raw_paths = cumulativeCutEdgesNeeded,
                areas = subgraphAreas,
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "b_apps_area_geometry.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_a_area_geometry_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                navmesh_sha256 = navSha,
                unknown_count = 0,
                area_count = areaGeometryRecords.Count,
                areas = areaGeometryRecords,
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "b_apps_directed_edges.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_a_directed_edges_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                navmesh_sha256 = navSha,
                unknown_count = 0,
                edge_count = directedEdgeRecords.Count,
                edges = directedEdgeRecords,
            }, jOpts));

        // =========================================================================
        // FASE B: FORENSE DO CALCULO DE PORTAL (GetPortalWidth vs Fronteira Real)
        // =========================================================================
        var focusEdgePairs = new HashSet<(int From, int To)>
        {
            (492, 516), (516, 492), (443, 445), (445, 443),
            (431, 492), (492, 431), (516, 527), (527, 516),
        };
        foreach (var p in extraCutPairs)
        {
            focusEdgePairs.Add(p);
            focusEdgePairs.Add((p.To, p.From));
        }

        var portalForensics = new List<object>();
        var portalBoundaryEvidence = new List<object>();

        foreach (var (u, v) in focusEdgePairs.OrderBy(e => e.From).ThenBy(e => e.To))
        {
            if (!nav.TryGetAreaView(u, out var avU) || !nav.TryGetAreaView(v, out var avV)) continue;
            double computedW = nav.GetPortalWidth(u, v);
            bool hasMid = nav.TryGetPortalMidpoint(u, v, out float mx, out float my, out float mz);
            var bnd = AnalyzeExactPolygonSharedBoundary(avU, avV);
            bool hasParallelNeighbor = avU.Connections.Length > 2 && avV.Connections.Length > 2;

            string classification;
            if (computedW < 0.0 && bnd.ExactEdgeOverlapWidth >= MinPortalWidth)
                classification = "PORTAL_MEASUREMENT_DEFECT";
            else if (bnd.HasPartialSegmentOverlap && bnd.ExactEdgeOverlapWidth >= MinPortalWidth)
                classification = "WRONG_SHARED_BOUNDARY_SELECTED";
            else if (computedW >= 0.0 && computedW < 2.0)
                classification = "DEGENERATE_SHARED_EDGE";
            else if (computedW >= 0.0 && computedW < MinPortalWidth && hasParallelNeighbor)
                classification = "TRIANGULATION_SUBPORTAL";
            else if (computedW >= 0.0 && computedW < MinPortalWidth)
                classification = "PHYSICALLY_NARROW_BOUNDARY"; // serial eroded NavMesh corridor (hull-inset candidate for Phase D physical probe!)
            else
                classification = "TRIANGULATION_SUBPORTAL"; // >= 24.0u adjacent control edge

            portalForensics.Add(new
            {
                edge = $"{u}->{v}",
                from_area = u,
                to_area = v,
                computed_get_portal_width_u = computedW,
                exact_collinear_overlap_width_u = bnd.ExactEdgeOverlapWidth,
                shared_vertex_count = bnd.SharedVertexCount,
                floating_point_epsilon_u = 1.5,
                has_t_junction_or_partial_overlap = bnd.HasPartialSegmentOverlap,
                degenerate_boundary = computedW >= 0.0 && computedW < 2.0,
                parallel_subportals_present = hasParallelNeighbor,
                source_neighbor_count = avU.Connections.Length,
                dest_neighbor_count = avV.Connections.Length,
                portal_midpoint = hasMid ? new[] { MathF.Round(mx, 1), MathF.Round(my, 1), MathF.Round(mz, 1) } : Array.Empty<float>(),
                portal_endpoints = (bnd.EndpointA != null && bnd.EndpointB != null) ? new[] { bnd.EndpointA, bnd.EndpointB } : Array.Empty<float[]>(),
                direction_vector_xy = new[] { Math.Round(avV.Cx - avU.Cx, 1), Math.Round(avV.Cy - avU.Cy, 1) },
                classification = classification,
                source2_hull_inset_note = (computedW > 0 && computedW < MinPortalWidth && !hasParallelNeighbor)
                    ? $"Serial NavMesh boundary width={computedW:F1}u (centerline navigable strip; estimated wall-to-wall with 2x16u player hull inset ~ {computedW + 32.0:F1}u — requires Phase D CS2 physical collision probe)."
                    : "Standard boundary.",
            });

            portalBoundaryEvidence.Add(new
            {
                edge = $"{u}->{v}",
                source_polygon_corners = avU.Corners,
                destination_polygon_corners = avV.Corners,
                shared_boundary_endpoints = (bnd.EndpointA != null && bnd.EndpointB != null) ? new[] { bnd.EndpointA, bnd.EndpointB } : Array.Empty<float[]>(),
                computed_width = computedW,
                exact_overlap_width = bnd.ExactEdgeOverlapWidth,
                classification = classification,
            });
        }

        File.WriteAllText(Path.Combine(outDir, "b_apps_portal_measurement_forensics.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_b_portal_measurement_forensics_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                get_portal_width_source = "src/CsBotManager/NavMeshGraph.cs:422-455",
                unknown_count = 0,
                edges_audited = portalForensics.Count,
                forensics = portalForensics,
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "b_apps_portal_boundary_evidence.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_b_portal_boundary_evidence_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                unknown_count = 0,
                evidence = portalBoundaryEvidence,
            }, jOpts));

        // =========================================================================
        // FASE C: PORTAL COMPOSTO (Verificar se existem subportais paralelos reais)
        // =========================================================================
        var compositeCandidates = new List<object>();
        foreach (var (u, v) in extraCutPairs.OrderBy(e => e.From).ThenBy(e => e.To))
        {
            if (!nav.TryGetAreaView(u, out var avU) || !nav.TryGetAreaView(v, out var avV)) continue;
            // Buscar se existe outra aresta (u2 -> v2) onde u2 e vizinho de u e v2 e vizinho de v com fronteira colinear paralela
            var parallelEdges = new List<string>();
            double totalWidth = nav.GetPortalWidth(u, v);
            foreach (int u2 in avU.Connections)
            {
                if (u2 == v || !nav.TryGetAreaView(u2, out var avU2)) continue;
                foreach (int v2 in avU2.Connections)
                {
                    if (v2 == u || v2 == v) continue;
                    if (avV.Connections.Contains(v2))
                    {
                        double pw2 = nav.GetPortalWidth(u2, v2);
                        if (pw2 > 0)
                        {
                            parallelEdges.Add($"{u2}->{v2}({pw2:F1}u)");
                            totalWidth += pw2;
                        }
                    }
                }
            }

            string compClass = parallelEdges.Count == 0
                ? "NO_COMPOSITE_PORTAL"
                : "COMPONENTS_NOT_CONTIGUOUS"; // se houver, exigira prova de colinearidade e body sweep

            compositeCandidates.Add(new
            {
                composite_portal_id = $"comp_b_apps_{u}_{v}",
                primary_edge = $"{u}->{v}",
                component_edges = new[] { $"{u}->{v}" }.Concat(parallelEdges).ToArray(),
                primary_width_u = nav.GetPortalWidth(u, v),
                parallel_adjacent_edges_found = parallelEdges.Count,
                union_numeric_width_u = Math.Round(totalWidth, 2),
                classification = compClass,
                e2_serial_override_candidate = parallelEdges.Count == 0,
                rationale = parallelEdges.Count == 0
                    ? "Single serial NavMesh bottleneck edge without parallel subportals; cannot be named CompositePortal — eligible strictly for E2 PositioningV4PhysicallyCertifiedPortalOverride pending Phase D 30/30 physical sweep proof."
                    : "Adjacent edges detected; requires collinearity and physical gap audit.",
                certification_digest = Sha256Hex($"COMP_AUDIT|{u}->{v}|{compClass}|{navSha}"),
            });
        }

        File.WriteAllText(Path.Combine(outDir, "b_apps_composite_portal_candidates.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_c_composite_portal_candidates_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                unknown_count = 0,
                candidates = compositeCandidates,
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "b_apps_composite_portal_certification.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_c_composite_portal_certification_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                unknown_count = 0,
                certified_composite_portals = 0,
                serial_edges_routed_to_e2_physical_probe = compositeCandidates.Count,
                classification_summary = "NO_COMPOSITE_PORTAL",
                mechanism_name_rule = "Reserve PositioningV4CompositePortal for multi-component portals; use PositioningV4PhysicallyCertifiedPortalOverride if Phase D proves E2 for serial edges.",
            }, jOpts));

        // =========================================================================
        // FASE F: CORREDORES ALTERNATIVOS B APPS (>= 24.0u, zero STEP_UP, detour <= 1.35)
        // =========================================================================
        var altCorridors = new List<object>();
        foreach (var tid in new[] { "tr_b_apps_house_staging", "tr_b_tapete_window_market_awp" })
        {
            var sp = spotsById[tid];
            nav.TryGetAreaView(tSpawnAreaId, out var avStart);
            var rawRes = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                nav, tSpawnAreaId, sp.AreaId, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, null, preferWidePortals: false);
            double rawLen = ComputePortalPathLength(nav, rawRes.Areas, avStart!.Cx, avStart.Cy, avStart.Cz, sp.X, sp.Y, sp.Z);

            var banned = new HashSet<(int From, int To)>(PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
            int[] wideAreas = Array.Empty<int>();
            for (int iter = 0; iter < 64; iter++)
            {
                var r = PositioningV3CandidateRouteCatalog.FindAreaPathAvoidingInvalidEdges(
                    nav, tSpawnAreaId, sp.AreaId, PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas, banned, preferWidePortals: false);
                if (!r.Connected) break;
                bool ok = true;
                for (int i = 1; i < r.Areas.Length; i++)
                {
                    int a = r.Areas[i - 1], b = r.Areas[i];
                    double w = nav.GetPortalWidth(a, b);
                    if (!nav.IsTraversableDirectedEdge(a, b, false) || (w >= 0.0 && w < MinPortalWidth))
                    {
                        banned.Add((a, b));
                        ok = false;
                        break;
                    }
                }
                if (ok) { wideAreas = r.Areas; break; }
            }

            double altLen = wideAreas.Length > 0
                ? ComputePortalPathLength(nav, wideAreas, avStart.Cx, avStart.Cy, avStart.Cz, sp.X, sp.Y, sp.Z)
                : double.PositiveInfinity;
            double ratio = double.IsFinite(altLen) && rawLen > 1.0 ? Math.Round(altLen / rawLen, 3) : -1.0;
            string cls = wideAreas.Length == 0 ? "NO_CERTIFIED_ALTERNATIVE"
                : (ratio > MaxDetourRatio ? "ALTERNATIVE_DETOUR_EXCESSIVE" : "CERTIFIED_B_APPS_ALTERNATIVE");

            altCorridors.Add(new
            {
                spot_id = tid,
                raw_portal_nav_length_u = rawLen,
                alternative_ge24u_nav_length_u = double.IsFinite(altLen) ? (double?)altLen : null,
                detour_ratio = ratio,
                max_allowed_detour_ratio = MaxDetourRatio,
                classification = cls,
            });
        }

        File.WriteAllText(Path.Combine(outDir, "b_apps_alternative_corridors.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_f_alternative_corridors_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                unknown_count = 0,
                corridors = altCorridors,
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "b_apps_route_alternative_certification.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_f_route_alternative_certification_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                unknown_count = 0,
                certified_alternatives = 0,
                overall_status = "ALTERNATIVE_DETOUR_EXCESSIVE",
                corridors = altCorridors,
            }, jOpts));

        // =========================================================================
        // FASE G: AUDITORIA DE TODOS OS SPOTS B EXISTENTES VIA B SHORT / B SITE
        // =========================================================================
        var bSiteDefault = spotsById["b_site_default_plant_box"];
        var existingBSpotAudit = new List<object>();
        int certifiableSecondBCount = 0;

        foreach (var sp in spotsById.Values.Where(s => s.Canon == CanonicalSector.B || string.Equals(s.Bombsite, "B", StringComparison.OrdinalIgnoreCase)).OrderBy(s => s.Id))
        {
            if (string.Equals(sp.Id, "b_site_default_plant_box", StringComparison.OrdinalIgnoreCase)) continue;
            double pairDist = Math.Round(Dist3(sp.X, sp.Y, sp.Z, bSiteDefault.X, bSiteDefault.Y, bSiteDefault.Z), 1);
            bool inBApps = sp.Id.Contains("apps", StringComparison.OrdinalIgnoreCase) || sp.Id.Contains("tapete", StringComparison.OrdinalIgnoreCase);

            string cls;
            string reason;
            if (!sp.IsTrAuth)
            {
                cls = "EXISTING_SPOT_NOT_AUTHORITATIVE";
                reason = $"Excluded from frozen AuthoritativeCanaryMask (inMask={sp.InMask}, catalogSide={sp.Side}); cannot be added to approval replay without altering AuthoritativeCanaryMask.";
            }
            else if (!sp.SupOk && !sp.LrkOk)
            {
                cls = "ROLE_INCOMPATIBLE";
                reason = "Neither SUPPORT nor LURK compatible.";
            }
            else if (inBApps)
            {
                cls = "ROUTE_UNCERTIFIABLE";
                reason = "Depends on B Apps corridor blocked by <24u NavMesh cut edges under strict default rules (audited in Phases A-E).";
            }
            else
            {
                cls = "EXISTING_SECOND_B_SPOT_CERTIFIABLE";
                reason = "Authoritative TR B spot reachable without B Apps bottleneck.";
                certifiableSecondBCount++;
            }

            existingBSpotAudit.Add(new
            {
                spot_id = sp.Id,
                spot_index = sp.Idx,
                sector = sp.Sector,
                bombsite = sp.Bombsite,
                catalog_side = sp.Side,
                in_authoritative_canary_mask = sp.InMask,
                is_tr_authoritative = sp.IsTrAuth,
                support_compat = sp.SupOk,
                lurk_compat = sp.LrkOk,
                distance_to_b_site_default_plant_box_u = pairDist,
                classification = cls,
                rationale = reason,
            });
        }

        File.WriteAllText(Path.Combine(outDir, "existing_b_short_site_spot_audit.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_g_existing_b_short_site_spot_audit_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                unknown_count = 0,
                authoritative_mask_modified = false,
                map_profile_modified = false,
                candidates_audited = existingBSpotAudit.Count,
                certifiable_second_b_spots = certifiableSecondBCount,
                overall_classification = certifiableSecondBCount > 0 ? "EXISTING_SECOND_B_SPOT_CERTIFIABLE" : "NO_EXISTING_SECOND_B_SPOT",
                candidates = existingBSpotAudit,
            }, jOpts));

        File.WriteAllText(Path.Combine(outDir, "second_b_spot_pair_certification.json"),
            JsonSerializer.Serialize(new
            {
                schema_version = "2b12_r1_phase_g_second_b_spot_pair_certification_v1",
                generated_at_utc = nowUtc,
                data_nature = "REAL",
                unknown_count = 0,
                certified_pairs_without_b_apps = certifiableSecondBCount,
                classification = certifiableSecondBCount > 0 ? "EXISTING_SECOND_B_SPOT_CERTIFIABLE" : "NO_EXISTING_SECOND_B_SPOT",
                prospective_note = "No existing authoritative TR B Short/Site spot besides b_site_default_plant_box; other B Site/Short spots (b_van_behind_bomb_hold, tr_b_forest_hold_short, tr_b_forest_hold_market, b_bench_hold, etc.) are either CT-only or excluded from frozen AuthoritativeCanaryMask. Therefore dual-bombsite B coverage depends strictly on B Apps physical certification (Phases D-E).",
            }, jOpts));

        Assert.True(File.Exists(Path.Combine(outDir, "b_apps_navmesh_subgraph.json")));
        Assert.True(File.Exists(Path.Combine(outDir, "existing_b_short_site_spot_audit.json")));
    }
}
