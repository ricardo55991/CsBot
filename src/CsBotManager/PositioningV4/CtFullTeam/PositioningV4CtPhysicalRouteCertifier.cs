using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager.PositioningV4.CtFullTeam;

public enum CtPhysicalRouteCertificationStatus
{
    CERTIFIED_DIRECT,
    CERTIFIED_WITH_EDGE_PROFILES,
    CERTIFIED_ALTERNATIVE_PATH,
    REJECTED_SPECIAL_MOVEMENT,
    REJECTED_PHYSICAL_EDGE,
    REJECTED_DEADLINE,
    REJECTED_MISSING_EVIDENCE,
}

public sealed record CtPhysicalRouteCertificationResult(
    CtPhysicalRouteCertificationStatus Status,
    CtCertifiedPhaseRoute? PrimaryRoute,
    CtCertifiedPhaseRoute? AlternativeRoute,
    int ProfiledEdgeCount,
    int ForbiddenEdgeRejections,
    int ProfileMismatchCount,
    string Reason);

/// <summary>
/// Certificador de rota física CT V4 (Stage 2-R2).
/// Separa validade topológica, portal width, validade física da aresta, validade direcional,
/// disponibilidade de perfil, exigência de movimento especial, envelope de tempo (<= 18.0s)
/// e compatibilidade do spot final. Não modifica NavMesh nem afeta TR/V3/CT baseline.
/// </summary>
public static class PositioningV4CtPhysicalRouteCertifier
{
    public const double MaxWalkableStepUpZUnits = 29.0; // Exclui parapeitos/janelas >= 30u (ex.: B Kitchen Window +40u)

    public static CtPhysicalRouteCertificationResult Certify(
        NavMeshGraph? nav,
        PositioningV4CtEdgeProfileRegistry registry,
        string mapId,
        string navMeshSha256,
        string evidenceDigest,
        float startX, float startY, float startZ,
        CtSpotInput spot)
    {
        if (!spot.RouteCertified)
            return new(CtPhysicalRouteCertificationStatus.REJECTED_MISSING_EVIDENCE, null, null, 0, 0, 0, "SPOT_NOT_CERTIFIED");

        if (!registry.IsContextValid(mapId, navMeshSha256, evidenceDigest))
            return new(CtPhysicalRouteCertificationStatus.REJECTED_MISSING_EVIDENCE, null, null, 0, 0, 1, "PROFILE_CONTEXT_HASH_MISMATCH");

        if (spot.EstimatedTimeS > PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds)
            return new(CtPhysicalRouteCertificationStatus.REJECTED_DEADLINE, null, null, 0, 0, 0, "ESTIMATED_TIME_EXCEEDS_18S");

        // Modo offline determinístico (testes unitários sem NavMeshGraph carregado)
        if (nav == null)
        {
            var offlineRoute = PositioningV4CtRouteNavigator.BuildOfflineDeterministicRoute(startX, startY, startZ, spot);
            if (offlineRoute == null)
                return new(CtPhysicalRouteCertificationStatus.REJECTED_DEADLINE, null, null, 0, 0, 0, "OFFLINE_DEADLINE_EXCEEDED");
            return new(CtPhysicalRouteCertificationStatus.CERTIFIED_DIRECT, offlineRoute, null, 0, 0, 0, "CERTIFIED_OFFLINE_DIRECT");
        }

        var pStart = nav.ProjectPoint(startX, startY, startZ, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pEnd = nav.ProjectPoint((float)spot.X, (float)spot.Y, (float)spot.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        if (!pStart.IsValid || !pEnd.IsValid)
            return new(CtPhysicalRouteCertificationStatus.REJECTED_PHYSICAL_EDGE, null, null, 0, 0, 0, "NAVMESH_PROJECTION_FAILED");

        if (registry.IsAreaForbiddenForCtV4(mapId, navMeshSha256, evidenceDigest, pEnd.AreaId))
            return new(CtPhysicalRouteCertificationStatus.REJECTED_SPECIAL_MOVEMENT, null, null, 0, 1, 0, "GOAL_AREA_FORBIDDEN_FOR_CT_V4");

        int forbiddenRejections = 0;
        var areas = FindPhysicallyCertifiedAreaPath(
            nav, registry, mapId, navMeshSha256, evidenceDigest,
            pStart.AreaId, pEnd.AreaId,
            extraBannedEdges: null,
            out forbiddenRejections);

        if (areas == null || areas.Length == 0)
            return new(CtPhysicalRouteCertificationStatus.REJECTED_PHYSICAL_EDGE, null, null, 0, forbiddenRejections, 0, "NO_PHYSICALLY_CERTIFIED_PATH");

        var primary = BuildRouteFromAreas(nav, registry, mapId, navMeshSha256, evidenceDigest, startX, startY, startZ, spot, areas, out int profiledEdges, out bool supersededLegacyRejected);
        if (supersededLegacyRejected)
            return new(CtPhysicalRouteCertificationStatus.REJECTED_PHYSICAL_EDGE, null, null, profiledEdges, forbiddenRejections, 0, "LEGACY_1451_1449_SUPERSEDED_BY_PORTAL_CHAIN");
        if (primary == null)
            return new(CtPhysicalRouteCertificationStatus.REJECTED_DEADLINE, null, null, profiledEdges, forbiddenRejections, 0, "ROUTE_EXCEEDS_FROZEN_18S");

        // Pré-certificar rota alternativa caso a rota primária use alguma aresta perfilada
        CtCertifiedPhaseRoute? altRoute = null;
        if (profiledEdges > 0)
        {
            var bannedProfiled = new HashSet<(int, int)>();
            for (int i = 1; i < areas.Length; i++)
            {
                if (registry.TryMatchPortalChainAt(mapId, navMeshSha256, evidenceDigest, areas, i - 1, out var pc, out _) && pc != null)
                {
                    bannedProfiled.Add((areas[i - 1], areas[i]));
                }
                else if (registry.TryGetProfile(mapId, navMeshSha256, evidenceDigest, areas[i - 1], areas[i], out var prof, out _) && prof != null)
                {
                    bannedProfiled.Add((areas[i - 1], areas[i]));
                }
            }
            var altAreas = FindPhysicallyCertifiedAreaPath(
                nav, registry, mapId, navMeshSha256, evidenceDigest,
                pStart.AreaId, pEnd.AreaId, bannedProfiled, out _);
            if (altAreas != null && altAreas.Length > 0)
            {
                altRoute = BuildRouteFromAreas(nav, registry, mapId, navMeshSha256, evidenceDigest, startX, startY, startZ, spot, altAreas, out _, out _);
            }
        }

        var status = forbiddenRejections > 0
            ? CtPhysicalRouteCertificationStatus.CERTIFIED_ALTERNATIVE_PATH
            : (profiledEdges > 0
                ? CtPhysicalRouteCertificationStatus.CERTIFIED_WITH_EDGE_PROFILES
                : CtPhysicalRouteCertificationStatus.CERTIFIED_DIRECT);

        return new(status, primary, altRoute, profiledEdges, forbiddenRejections, 0, status.ToString());
    }

    private static CtCertifiedPhaseRoute? BuildRouteFromAreas(
        NavMeshGraph nav,
        PositioningV4CtEdgeProfileRegistry registry,
        string mapId, string navSha, string evDigest,
        float startX, float startY, float startZ,
        CtSpotInput spot,
        int[] areas,
        out int profiledEdges,
        out bool supersededLegacyRejected)
    {
        profiledEdges = 0;
        supersededLegacyRejected = false;
        var portals = new List<string>();
        var rawPoints = new List<CtRouteWaypoint>();
        double totalDist = 0.0;
        float stepX = startX, stepY = startY, stepZ = startZ;
        float lastWpX = startX, lastWpY = startY;

        for (int i = 1; i < areas.Length; i++)
        {
            int a = areas[i - 1];
            int b = areas[i];

            // Gate 3A.3: PortalChain tem precedência estrita sobre single-edge quando a rota contém exatamente a cadeia declarada
            // (ex.: Market Door 1451 -> 1449 -> 1448 -> 1445 -> 1446). Impede dupla ativação com o antigo 1451->1449 EXIT_PULL_THROUGH.
            if (registry.TryMatchPortalChainAt(mapId, navSha, evDigest, areas, i - 1, out var chain, out _) && chain != null)
            {
                profiledEdges++;
                int seqLen = chain.AllowedAreaSequence.Count;
                for (int k = 1; k < seqLen; k++)
                {
                    portals.Add($"{chain.AllowedAreaSequence[k - 1]}->{chain.AllowedAreaSequence[k]}");
                }
                var midCross = chain.CrossingTargets[^1];
                double d1 = Math.Sqrt((chain.AlignmentTarget.X - stepX) * (chain.AlignmentTarget.X - stepX) + (chain.AlignmentTarget.Y - stepY) * (chain.AlignmentTarget.Y - stepY));
                double d2 = Math.Sqrt((midCross.X - chain.AlignmentTarget.X) * (midCross.X - chain.AlignmentTarget.X) + (midCross.Y - chain.AlignmentTarget.Y) * (midCross.Y - chain.AlignmentTarget.Y));
                double d3 = Math.Sqrt((chain.ExitTarget.X - midCross.X) * (chain.ExitTarget.X - midCross.X) + (chain.ExitTarget.Y - midCross.Y) * (chain.ExitTarget.Y - midCross.Y));
                totalDist += d1 + d2 + d3;
                stepX = chain.ExitTarget.X; stepY = chain.ExitTarget.Y; stepZ = chain.ExitTarget.Z;
                rawPoints.Add(new CtRouteWaypoint(
                    chain.ExitTarget.X, chain.ExitTarget.Y, chain.ExitTarget.Z,
                    chain.AnchorExitArea, IsPortalMidpoint: true, IsFinalSpot: false,
                    SourceAreaId: chain.EntryArea, ProfileKey: chain.ProfileKey, IsProfiledEdgeStep: true));
                lastWpX = chain.ExitTarget.X; lastWpY = chain.ExitTarget.Y;
                i += seqLen - 2; // Avança sobre todos os slivers intermediários (1449, 1448, 1445) diretamente até AnchorExitArea (1446)
                continue;
            }

            // Gate 3A-R1 (Defeito Crítico #1 - defesa em profundidade no certificador):
            // Se a rota contém 1451->1449 sem a PortalChain completa 1451->1449->1448->1445->1446,
            // rejeitar fail-closed sem emitir waypoint legado nem sintetizar PortalChain parcial.
            if (PositioningV4CtEdgeProfileRegistry.IsSupersededLegacyEdge(a, b))
            {
                supersededLegacyRejected = true;
                return null;
            }

            portals.Add($"{a}->{b}");

            if (registry.TryGetProfile(mapId, navSha, evDigest, a, b, out var prof, out _) && prof != null && !prof.IsForbiddenForCtV4)
            {
                profiledEdges++;
                // Stage 2-R2.1 (Fase B): emitir EXATAMENTE 1 único passo externo CtProfiledEdgeTraversalStep
                // (nunca 3 sub-waypoints separados Entry/Crossing/Exit com o mesmo ProfileKey!)
                double d1 = Math.Sqrt((prof.EntryTarget.X - stepX) * (prof.EntryTarget.X - stepX) + (prof.EntryTarget.Y - stepY) * (prof.EntryTarget.Y - stepY));
                double d2 = Math.Sqrt((prof.CrossingTarget.X - prof.EntryTarget.X) * (prof.CrossingTarget.X - prof.EntryTarget.X) + (prof.CrossingTarget.Y - prof.EntryTarget.Y) * (prof.CrossingTarget.Y - prof.EntryTarget.Y));
                double d3 = Math.Sqrt((prof.ExitTarget.X - prof.CrossingTarget.X) * (prof.ExitTarget.X - prof.CrossingTarget.X) + (prof.ExitTarget.Y - prof.CrossingTarget.Y) * (prof.ExitTarget.Y - prof.CrossingTarget.Y));
                totalDist += d1 + d2 + d3;
                stepX = prof.ExitTarget.X; stepY = prof.ExitTarget.Y; stepZ = prof.ExitTarget.Z;
                rawPoints.Add(new CtRouteWaypoint(
                    prof.CrossingTarget.X, prof.CrossingTarget.Y, prof.CrossingTarget.Z,
                    b, IsPortalMidpoint: true, IsFinalSpot: false,
                    SourceAreaId: a, ProfileKey: prof.Key, IsProfiledEdgeStep: true));
                lastWpX = prof.ExitTarget.X; lastWpY = prof.ExitTarget.Y;
                continue;
            }

            float nx, ny, nz;
            if (nav.TryGetPortalMidpoint(a, b, out float mx, out float my, out float mz))
            {
                nx = mx; ny = my; nz = mz;
            }
            else if (nav.TryGetAreaView(b, out var av))
            {
                nx = av.Cx; ny = av.Cy; nz = av.Cz;
            }
            else
            {
                continue;
            }

            double stepDist = Math.Sqrt((nx - stepX) * (nx - stepX) + (ny - stepY) * (ny - stepY));
            totalDist += stepDist;
            stepX = nx; stepY = ny; stepZ = nz;

            double distFromLast = Math.Sqrt((nx - lastWpX) * (nx - lastWpX) + (ny - lastWpY) * (ny - lastWpY));
            if (rawPoints.Count == 0 || distFromLast >= 24.0 || i == areas.Length - 1)
            {
                rawPoints.Add(new CtRouteWaypoint(nx, ny, nz, b, IsPortalMidpoint: true, IsFinalSpot: false, SourceAreaId: a, ProfileKey: null));
                lastWpX = nx; lastWpY = ny;
            }
        }

        double lastLeg = Math.Sqrt((spot.X - stepX) * (spot.X - stepX) + (spot.Y - stepY) * (spot.Y - stepY));
        totalDist += lastLeg;
        double p95Seconds = (totalDist / 215.0) + 0.6;
        if (p95Seconds > PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds)
            return null;

        rawPoints.Add(new CtRouteWaypoint((float)spot.X, (float)spot.Y, (float)spot.Z, areas[^1], IsPortalMidpoint: false, IsFinalSpot: true, SourceAreaId: areas[^1], ProfileKey: null));
        int stagingIdx = Math.Max(0, rawPoints.Count - 2);
        string routeHash = CtHashUtil.Sha256Hex($"ct_r2_route|{spot.SpotId}|{string.Join(",", areas)}|{totalDist:F1}|{profiledEdges}");

        return new CtCertifiedPhaseRoute(
            SpotId: spot.SpotId,
            Sector: spot.CanonicalSector,
            CtPhaseRouteHash: routeHash,
            OrderedNavAreas: areas,
            PortalSequence: portals.ToArray(),
            Waypoints: rawPoints.ToArray(),
            DefensiveStagingWaypointIndex: stagingIdx,
            NavMeshLengthU: Math.Round(totalDist, 1),
            EstimatedP95Seconds: Math.Round(p95Seconds, 2),
            RouteDeadlineSeconds: PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds);
    }

    private static int[]? FindPhysicallyCertifiedAreaPath(
        NavMeshGraph nav,
        PositioningV4CtEdgeProfileRegistry registry,
        string mapId, string navSha, string evDigest,
        int startAreaId,
        int goalAreaId,
        IReadOnlySet<(int From, int To)>? extraBannedEdges,
        out int forbiddenEdgeRejections)
    {
        forbiddenEdgeRejections = 0;
        if (startAreaId <= 0 || goalAreaId <= 0) return null;
        if (!nav.TryGetAreaView(startAreaId, out _) || !nav.TryGetAreaView(goalAreaId, out var goalView)) return null;
        if (PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas.Contains(goalAreaId)) return null;
        if (startAreaId == goalAreaId) return new[] { startAreaId };

        var pq = new PriorityQueue<int, double>();
        var bestG = new Dictionary<int, double> { [startAreaId] = 0.0 };
        var parent = new Dictionary<int, int>();
        pq.Enqueue(startAreaId, 0.0);

        while (pq.Count > 0)
        {
            int u = pq.Dequeue();
            if (u == goalAreaId)
            {
                var path = new List<int>();
                int cur = goalAreaId;
                while (cur != startAreaId)
                {
                    path.Add(cur);
                    cur = parent[cur];
                }
                path.Add(startAreaId);
                path.Reverse();
                return path.ToArray();
            }

            if (!bestG.TryGetValue(u, out double g) || !nav.TryGetAreaView(u, out var uView))
                continue;

            foreach (int v in uView.Connections)
            {
                if (PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas.Contains(v)) continue;
                if (PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges.Contains((u, v))) continue;
                if (extraBannedEdges != null && extraBannedEdges.Contains((u, v))) continue;

                // 1. Exclusão exclusiva CT V4 de arestas/áreas proibidas (ex.: B Kitchen Window 1733)
                if (registry.IsEdgeForbiddenForCtV4(mapId, navSha, evDigest, u, v))
                {
                    forbiddenEdgeRejections++;
                    continue;
                }

                // 2. Validade topológica + portal width >= 24u (sem movimento especial)
                if (!nav.IsTraversableDirectedEdge(u, v, allowExplicitSpecialTransition: false)) continue;
                double pw = nav.GetPortalWidth(u, v);
                if (pw >= 0.0 && pw < PositioningV3SegmentCertifier.MinPortalWidthUnits) continue;
                if (!nav.TryGetAreaView(v, out var vView)) continue;

                // 3. Proibição física de degrau/parapeito >= 30u (exige jump não autorizado)
                double dz = vView.Cz - uView.Cz;
                if (dz > MaxWalkableStepUpZUnits)
                {
                    forbiddenEdgeRejections++;
                    continue;
                }

                double step = Math.Sqrt(
                    (vView.Cx - uView.Cx) * (vView.Cx - uView.Cx) +
                    (vView.Cy - uView.Cy) * (vView.Cy - uView.Cy));
                double ng = g + step;
                if (!bestG.TryGetValue(v, out double prevG) || ng < prevG)
                {
                    bestG[v] = ng;
                    parent[v] = u;
                    double h = Math.Sqrt(
                        (goalView.Cx - vView.Cx) * (goalView.Cx - vView.Cx) +
                        (goalView.Cy - vView.Cy) * (goalView.Cy - vView.Cy));
                    pq.Enqueue(v, ng + h);
                }
            }
        }
        return null;
    }
}
