using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager.PositioningV4.CtFullTeam;

public sealed record CtRouteWaypoint(
    float X, float Y, float Z, int AreaId, bool IsPortalMidpoint, bool IsFinalSpot,
    int SourceAreaId = 0, CtEdgeProfileKey? ProfileKey = null, bool IsProfiledEdgeStep = false);

public sealed record CtCertifiedPhaseRoute(
    string SpotId,
    string Sector,
    string CtPhaseRouteHash,
    int[] OrderedNavAreas,
    string[] PortalSequence,
    CtRouteWaypoint[] Waypoints,
    int DefensiveStagingWaypointIndex,
    double NavMeshLengthU,
    double EstimatedP95Seconds,
    double RouteDeadlineSeconds);

/// <summary>
/// Navegador full-route waypoint-a-waypoint e portal-a-portal para CT full-team.
/// Reutiliza NavMeshGraph e MinPortalWidthUnits=24.0u sem aplicar overrides exclusivos de TR (B Apps).
/// Nunca permite steering direto para o spot final enquanto houver waypoints intermediários pendentes.
/// </summary>
public static class PositioningV4CtRouteNavigator
{
    public const double FrozenMaxRouteDeadlineSeconds = 18.0;
    public const double IntermediateAdvanceRadius2D = 48.0;
    public const double FinalSpotArrivalRadius2D = 72.0;

    public static CtCertifiedPhaseRoute? BuildOfflineDeterministicRoute(
        float startX, float startY, float startZ,
        CtSpotInput spot)
    {
        if (spot == null) return null;
        double dist2D = Math.Sqrt((spot.X - startX) * (spot.X - startX) + (spot.Y - startY) * (spot.Y - startY));
        double p95 = spot.EstimatedTimeS > 0 ? spot.EstimatedTimeS : (dist2D / 215.0 + 0.6);
        if (p95 > FrozenMaxRouteDeadlineSeconds) return null;

        float midX = (float)((startX + spot.X) * 0.5);
        float midY = (float)((startY + spot.Y) * 0.5);
        float midZ = (float)((startZ + spot.Z) * 0.5);
        var wps = new[]
        {
            new CtRouteWaypoint(midX, midY, midZ, 1001, IsPortalMidpoint: true, IsFinalSpot: false, SourceAreaId: 1000),
            new CtRouteWaypoint((float)spot.X, (float)spot.Y, (float)spot.Z, 1002, IsPortalMidpoint: false, IsFinalSpot: true, SourceAreaId: 1001),
        };
        string h = CtHashUtil.Sha256Hex($"ct_route|{spot.SpotId}|{dist2D:F1}|1001->1002");
        return new CtCertifiedPhaseRoute(
            spot.SpotId, spot.CanonicalSector, h,
            new[] { 1001, 1002 }, new[] { "1001->1002" }, wps,
            DefensiveStagingWaypointIndex: 0,
            NavMeshLengthU: dist2D, EstimatedP95Seconds: p95, RouteDeadlineSeconds: FrozenMaxRouteDeadlineSeconds);
    }

    public static CtCertifiedPhaseRoute? BuildAndCertify(
        NavMeshGraph? nav,
        float startX, float startY, float startZ,
        CtSpotInput spot)
    {
        if (spot == null) return null;
        var reg = PositioningV4CtEdgeProfileRegistry.GetCachedForMap(PositioningV4CtEdgeProfileRegistry.MirageMapId);
        var res = PositioningV4CtPhysicalRouteCertifier.Certify(
            nav, reg,
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            startX, startY, startZ, spot);
        return res.PrimaryRoute;
    }

    private static CtCertifiedPhaseRoute? LegacyUnusedKeepBelow(
        NavMeshGraph? nav,
        float startX, float startY, float startZ,
        CtSpotInput spot)
    {
        if (spot == null) return null;
        if (nav == null) return BuildOfflineDeterministicRoute(startX, startY, startZ, spot);

        var pStart = nav.ProjectPoint(startX, startY, startZ, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pEnd = nav.ProjectPoint((float)spot.X, (float)spot.Y, (float)spot.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        if (!pStart.IsValid || !pEnd.IsValid) return null;

        // Busca A* no NavMeshGraph respeitando IsTraversableDirectedEdge(false) e portais >= 24.0u
        // (tratando portalWidth < 0 como rampa/escada sem aresta 2D colinear, idêntico ao PositioningV3SegmentCertifier)
        var areas = FindCertifiedCtAreaPath(
            nav,
            pStart.AreaId,
            pEnd.AreaId,
            PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas,
            PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges);
        if (areas == null || areas.Length == 0)
            return null;

        var portals = new List<string>();
        var rawPoints = new List<CtRouteWaypoint>();
        double totalDist = 0.0;
        float stepX = startX, stepY = startY, stepZ = startZ;
        float lastWpX = startX, lastWpY = startY, lastWpZ = startZ;

        for (int i = 1; i < areas.Length; i++)
        {
            int a = areas[i - 1];
            int b = areas[i];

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
            portals.Add($"{a}->{b}");

            double distFromLastWp = Math.Sqrt((nx - lastWpX) * (nx - lastWpX) + (ny - lastWpY) * (ny - lastWpY));
            // Emitir todos os portais intermediários (dedupe mínimo de 24u) para nunca cortar quinas/paredes de portas
            if (rawPoints.Count == 0 || distFromLastWp >= 24.0 || i == areas.Length - 1)
            {
                rawPoints.Add(new CtRouteWaypoint(nx, ny, nz, b, IsPortalMidpoint: true, IsFinalSpot: false));
                lastWpX = nx; lastWpY = ny; lastWpZ = nz;
            }
        }

        double lastLeg = Math.Sqrt((spot.X - stepX) * (spot.X - stepX) + (spot.Y - stepY) * (spot.Y - stepY));
        totalDist += lastLeg;
        double p95Seconds = (totalDist / 215.0) + 0.6;
        if (p95Seconds > FrozenMaxRouteDeadlineSeconds)
            return null; // Preserva estritamente o limite congelado de 18.0s

        rawPoints.Add(new CtRouteWaypoint((float)spot.X, (float)spot.Y, (float)spot.Z, areas[^1], IsPortalMidpoint: false, IsFinalSpot: true));
        int stagingIdx = Math.Max(0, rawPoints.Count - 2);
        string routeHash = CtHashUtil.Sha256Hex($"ct_route|{spot.SpotId}|{string.Join(",", areas)}|{totalDist:F1}");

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
            RouteDeadlineSeconds: FrozenMaxRouteDeadlineSeconds);
    }

    /// <summary>
    /// Avança o índice de waypoint conforme o bot alcança o waypoint intermediário atual.
    /// Proíbe pular diretamente para o spot final enquanto houver waypoints intermediários pendentes.
    /// </summary>
    public static CtRouteWaypoint ResolveNextSteeringTarget(
        CtCertifiedPhaseRoute route,
        double currentX,
        double currentY,
        ref int waypointIndex,
        int currentNavAreaId = 0)
    {
        if (route.Waypoints.Length == 0)
            throw new InvalidOperationException("CT_ROUTE_HAS_NO_WAYPOINTS");

        waypointIndex = Math.Clamp(waypointIndex, 0, route.Waypoints.Length - 1);

        // Se o bot já cruzou fisicamente para uma nav area adiante na rota certificada, avança para o próximo portal sem voltar
        if (currentNavAreaId > 0 && waypointIndex < route.Waypoints.Length - 1)
        {
            for (int k = route.Waypoints.Length - 2; k >= waypointIndex; k--)
            {
                if (route.Waypoints[k].AreaId == currentNavAreaId)
                {
                    waypointIndex = Math.Min(k + 1, route.Waypoints.Length - 1);
                    break;
                }
            }
        }

        while (waypointIndex < route.Waypoints.Length - 1)
        {
            var wp = route.Waypoints[waypointIndex];
            double d = Math.Sqrt((wp.X - currentX) * (wp.X - currentX) + (wp.Y - currentY) * (wp.Y - currentY));
            if (d <= IntermediateAdvanceRadius2D)
            {
                waypointIndex++;
            }
            else
            {
                break;
            }
        }
        return route.Waypoints[waypointIndex];
    }

    private static int[]? FindCertifiedCtAreaPath(
        NavMeshGraph nav,
        int startAreaId,
        int goalAreaId,
        IReadOnlySet<int>? forbiddenAreas,
        IReadOnlySet<(int From, int To)>? invalidEdges)
    {
        if (startAreaId <= 0 || goalAreaId <= 0) return null;
        if (!nav.TryGetAreaView(startAreaId, out _) || !nav.TryGetAreaView(goalAreaId, out var goalView)) return null;
        if (forbiddenAreas != null && forbiddenAreas.Contains(goalAreaId)) return null;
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
                if (forbiddenAreas != null && forbiddenAreas.Contains(v)) continue;
                if (invalidEdges != null && invalidEdges.Contains((u, v))) continue;
                if (!nav.IsTraversableDirectedEdge(u, v, allowExplicitSpecialTransition: false)) continue;
                double pw = nav.GetPortalWidth(u, v);
                if (pw >= 0.0 && pw < PositioningV3SegmentCertifier.MinPortalWidthUnits) continue;
                if (!nav.TryGetAreaView(v, out var vView)) continue;

                double step = Math.Sqrt(
                    (vView.Cx - uView.Cx) * (vView.Cx - uView.Cx) +
                    (vView.Cy - uView.Cy) * (vView.Cy - uView.Cy) +
                    (vView.Cz - uView.Cz) * (vView.Cz - uView.Cz));
                double ng = g + step;
                if (!bestG.TryGetValue(v, out double prevG) || ng < prevG)
                {
                    bestG[v] = ng;
                    parent[v] = u;
                    double h = Math.Sqrt(
                        (goalView.Cx - vView.Cx) * (goalView.Cx - vView.Cx) +
                        (goalView.Cy - vView.Cy) * (goalView.Cy - vView.Cy) +
                        (goalView.Cz - vView.Cz) * (goalView.Cz - vView.Cz));
                    pq.Enqueue(v, ng + h);
                }
            }
        }
        return null;
    }
}
