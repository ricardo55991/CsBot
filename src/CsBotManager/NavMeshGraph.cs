using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace CsBotManager;

public sealed class NavMeshAreaDto
{
    [JsonPropertyName("area_id")] public int AreaId { get; init; }
    [JsonPropertyName("hull_index")] public int HullIndex { get; init; }
    [JsonPropertyName("flags")] public uint Flags { get; init; }
    [JsonPropertyName("centroid")] public float[] Centroid { get; init; } = Array.Empty<float>();
    [JsonPropertyName("corners")] public float[][] Corners { get; init; } = Array.Empty<float[]>();
    [JsonPropertyName("connections")] public int[] Connections { get; init; } = Array.Empty<int>();
}

public sealed class NavMeshGraphFileDto
{
    [JsonPropertyName("version")] public int Version { get; init; }
    [JsonPropertyName("sub_version")] public int SubVersion { get; init; }
    [JsonPropertyName("area_count")] public int AreaCount { get; init; }
    [JsonPropertyName("ladder_count")] public int LadderCount { get; init; }
    [JsonPropertyName("areas")] public List<NavMeshAreaDto> Areas { get; init; } = new();
}

public sealed record NavMeshProjectionResult(
    int AreaId,
    float ProjectedX,
    float ProjectedY,
    float ProjectedZ,
    float DeltaUnits,
    bool WithinMaxSnap)
{
    public bool IsValid => AreaId > 0 && WithinMaxSnap;
}

public enum DirectedEdgeTraversabilityStatus
{
    ValidSharedPortal,
    ValidDescendingDrop,
    ValidSmallStepDisjoint,
    ExplicitSpecialTransition,
    UnclimbableDisjointLedgeUp,
    InvalidSharedPortalExcessiveStepUp,
    InvalidAreaMissing
}

public sealed record DirectedEdgeTraversabilityResult(
    int FromAreaId,
    int ToAreaId,
    DirectedEdgeTraversabilityStatus Status,
    bool Traversable,
    double PortalWidthUnits,
    double PlanarGapUnits,
    double BoundaryStepUpZ,
    double CentroidDeltaZ,
    string ReasonCode);

public sealed class NavMeshGraph
{
    private sealed record AreaNode(
        int AreaId,
        float Cx,
        float Cy,
        float Cz,
        float[][] Corners,
        int[] Connections,
        uint Flags = 0);

    private readonly struct CachedDirectedEdge
    {
        public readonly DirectedEdgeTraversabilityStatus Status;
        public readonly bool Traversable;
        public readonly string ReasonCode;
        public readonly DirectedEdgeTraversabilityStatus StatusWithSpecial;
        public readonly bool TraversableWithSpecial;
        public readonly string ReasonCodeWithSpecial;
        public readonly double PortalWidthUnits;
        public readonly double PlanarGapUnits;
        public readonly double BoundaryStepUpZ;
        public readonly double CentroidDeltaZ;

        public CachedDirectedEdge(
            DirectedEdgeTraversabilityStatus status,
            bool traversable,
            string reasonCode,
            DirectedEdgeTraversabilityStatus statusWithSpecial,
            bool traversableWithSpecial,
            string reasonCodeWithSpecial,
            double portalWidthUnits,
            double planarGapUnits,
            double boundaryStepUpZ,
            double centroidDeltaZ)
        {
            Status = status;
            Traversable = traversable;
            ReasonCode = reasonCode;
            StatusWithSpecial = statusWithSpecial;
            TraversableWithSpecial = traversableWithSpecial;
            ReasonCodeWithSpecial = reasonCodeWithSpecial;
            PortalWidthUnits = portalWidthUnits;
            PlanarGapUnits = planarGapUnits;
            BoundaryStepUpZ = boundaryStepUpZ;
            CentroidDeltaZ = centroidDeltaZ;
        }
    }

    private readonly Dictionary<int, AreaNode> _areas = new();
    private readonly List<AreaNode> _areaList = new();
    private readonly Dictionary<(int From, int To), CachedDirectedEdge> _directedEdgeCache = new();
    private readonly ConcurrentDictionary<(int From, int To), (bool Connected, double Length, int[] Path)> _pathCache = new();
    private readonly ConcurrentDictionary<(int From, int To, int MaxStepUpTenths, int MinWidthTenths), (bool Connected, double Length, int[] Path)> _filteredPathCache = new();
    private const int MaxFilteredPathCacheEntries = 16384;

    private static readonly object DefaultGraphLock = new();
    private static volatile NavMeshGraph? _defaultGraph;
    private static string? _defaultProbedSearchDir;
    private static bool _defaultProbedOnce;

    public int AreaCount => _areas.Count;
    public int Version { get; }

    public const uint NavFlagCrouch = 0x10000u;
    public const double DefaultStepUpLimitUnits = 18.0;
    public const double DefaultDisjointLedgeToleranceUnits = 6.0;
    public const double MaxOrdinaryDisjointLedgeStepUpUnits = DefaultStepUpLimitUnits + DefaultDisjointLedgeToleranceUnits; // 24.0u
    public const double MaxSharedPortalRampStepUpUnits = 96.0;
    public const double CrouchAreaSoftPenaltyUnits = 650.0;
    public const double NarrowSliverPortalPenaltyUnits = 120.0;

    public bool TryGetAreaInfo(float x, float y, float z, out int areaId, out uint flags)
    {
        var proj = ProjectPoint(x, y, z, 48f);
        if (proj.AreaId > 0 && proj.WithinMaxSnap && _areas.TryGetValue(proj.AreaId, out var node))
        {
            areaId = node.AreaId;
            flags = node.Flags;
            return true;
        }
        areaId = -1;
        flags = 0u;
        return false;
    }

    public bool IsPointInCrouchNavArea(float x, float y, float z, float maxSnapUnits = 48f)
    {
        var proj = ProjectPoint(x, y, z, maxSnapUnits);
        return proj.AreaId > 0 && proj.WithinMaxSnap &&
               _areas.TryGetValue(proj.AreaId, out var node) &&
               (node.Flags & NavFlagCrouch) != 0u;
    }

    public bool TryGetWidestWalkableEscapePoint(
        float x, float y, float z,
        float goalX, float goalY,
        out float escX, out float escY, out float escZ)
    {
        escX = goalX;
        escY = goalY;
        escZ = z;
        var pStart = ProjectPoint(x, y, z, 72f);
        if (pStart.AreaId <= 0 || !_areas.TryGetValue(pStart.AreaId, out var startNode))
        {
            return false;
        }

        var visited = new HashSet<int> { pStart.AreaId };
        var queue = new Queue<(int Id, int Depth)>();
        queue.Enqueue((pStart.AreaId, 0));
        int maxDepth = (startNode.Flags & NavFlagCrouch) != 0u ? 4 : 2;

        double bestScore = double.NegativeInfinity;
        AreaNode? bestNode = null;
        float startGoalDist = MathF.Sqrt((goalX - x) * (goalX - x) + (goalY - y) * (goalY - y));

        while (queue.Count > 0)
        {
            var (curId, depth) = queue.Dequeue();
            if (depth >= maxDepth || !_areas.TryGetValue(curId, out var curNode)) continue;

            foreach (int nid in curNode.Connections)
            {
                if (!visited.Add(nid) || !_areas.TryGetValue(nid, out var nb)) continue;
                double dz = nb.Cz - curNode.Cz;
                if (dz > 20.0 || dz < -48.0) continue;
                if (!IsTraversableDirectedEdge(curId, nid, allowExplicitSpecialTransition: false)) continue;

                queue.Enqueue((nid, depth + 1));

                if ((nb.Flags & NavFlagCrouch) != 0u || nb.Corners.Length < 3) continue;
                float minX = float.PositiveInfinity, maxX = float.NegativeInfinity;
                float minY = float.PositiveInfinity, maxY = float.NegativeInfinity;
                foreach (var c in nb.Corners)
                {
                    if (c.Length < 2) continue;
                    if (c[0] < minX) minX = c[0];
                    if (c[0] > maxX) maxX = c[0];
                    if (c[1] < minY) minY = c[1];
                    if (c[1] > maxY) maxY = c[1];
                }
                float w = Math.Max(0f, maxX - minX);
                float h = Math.Max(0f, maxY - minY);
                float minDim = MathF.Min(w, h);
                float distFromStart = MathF.Sqrt((nb.Cx - x) * (nb.Cx - x) + (nb.Cy - y) * (nb.Cy - y));
                if (distFromStart < 42.0f || minDim < 24.0f) continue;

                float goalDist = MathF.Sqrt((goalX - nb.Cx) * (goalX - nb.Cx) + (goalY - nb.Cy) * (goalY - nb.Cy));
                float progressTowardGoal = startGoalDist - goalDist;
                double wideBonus = Math.Min(minDim, 120.0) * 1.5 + (minDim >= 32.0f ? 80.0 : 0.0);
                double score = wideBonus + progressTowardGoal * 0.45 - distFromStart * 0.15;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestNode = nb;
                }
            }
        }

        if (bestNode == null) return false;
        escX = bestNode.Cx;
        escY = bestNode.Cy;
        escZ = bestNode.Cz;
        return true;
    }

    // Provenance:
    // - (1737, 1733): Mirage B Market Window ledge (Marco 2B.10.17.4, verified passable 7/7 real CT sessions).
    // - (1427, 1477), (1468, 1496), (1478, 1520), (1536, 1532), (1497, 1529), (1530, 1529):
    //   Mirage A Palace explicit STEP_UP box steps (GeometricTransitionPlanner.BuildTrAPalaceTransitions).
    private static readonly HashSet<(int From, int To)> CertifiedSpecialTransitionEdges = new()
    {
        (1737, 1733),
        (1427, 1477),
        (1468, 1496),
        (1478, 1520),
        (1536, 1532),
        (1497, 1529),
        (1530, 1529),
    };

    public static bool IsSpecialAscendingLocomotionMode(string? mode) =>
        string.Equals(mode, "STEP_UP", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mode, "JUMP", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mode, "LADDER", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mode, "VENT_ENTRY", StringComparison.OrdinalIgnoreCase)
        || string.Equals(mode, "VENT_EXIT", StringComparison.OrdinalIgnoreCase);

    public bool IsTraversableDirectedEdge(int fromAreaId, int toAreaId, bool allowExplicitSpecialTransition = false)
    {
        if (_directedEdgeCache.TryGetValue((fromAreaId, toAreaId), out var edge))
        {
            return allowExplicitSpecialTransition ? edge.TraversableWithSpecial : edge.Traversable;
        }
        return EvaluateDirectedEdgeTraversability(fromAreaId, toAreaId, allowExplicitSpecialTransition).Traversable;
    }

    public DirectedEdgeTraversabilityResult EvaluateDirectedEdgeTraversability(
        int fromAreaId,
        int toAreaId,
        bool allowExplicitSpecialTransition = false)
    {
        if (_directedEdgeCache.TryGetValue((fromAreaId, toAreaId), out var edge))
        {
            return allowExplicitSpecialTransition
                ? new DirectedEdgeTraversabilityResult(
                    fromAreaId, toAreaId, edge.StatusWithSpecial, edge.TraversableWithSpecial,
                    edge.PortalWidthUnits, edge.PlanarGapUnits, edge.BoundaryStepUpZ, edge.CentroidDeltaZ, edge.ReasonCodeWithSpecial)
                : new DirectedEdgeTraversabilityResult(
                    fromAreaId, toAreaId, edge.Status, edge.Traversable,
                    edge.PortalWidthUnits, edge.PlanarGapUnits, edge.BoundaryStepUpZ, edge.CentroidDeltaZ, edge.ReasonCode);
        }

        if (!_areas.TryGetValue(fromAreaId, out var uNode) || !_areas.TryGetValue(toAreaId, out var vNode))
        {
            return new DirectedEdgeTraversabilityResult(
                fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.InvalidAreaMissing,
                false, -1.0, double.NaN, double.NaN, double.NaN, "INVALID_AREA_MISSING");
        }

        var computed = ComputeDirectedEdgeData(fromAreaId, toAreaId, uNode, vNode);
        return allowExplicitSpecialTransition
            ? new DirectedEdgeTraversabilityResult(
                fromAreaId, toAreaId, computed.StatusWithSpecial, computed.TraversableWithSpecial,
                computed.PortalWidthUnits, computed.PlanarGapUnits, computed.BoundaryStepUpZ, computed.CentroidDeltaZ, computed.ReasonCodeWithSpecial)
            : new DirectedEdgeTraversabilityResult(
                fromAreaId, toAreaId, computed.Status, computed.Traversable,
                computed.PortalWidthUnits, computed.PlanarGapUnits, computed.BoundaryStepUpZ, computed.CentroidDeltaZ, computed.ReasonCode);
    }

    private CachedDirectedEdge ComputeDirectedEdgeData(int fromAreaId, int toAreaId, AreaNode uNode, AreaNode vNode)
    {
        double centroidDz = vNode.Cz - uNode.Cz;
        double portalWidth = ComputePortalWidthUncached(uNode, vNode);
        var (planarGap, boundaryDz) = ComputeClosestBoundaryPair2D(uNode.Corners, vNode.Corners, centroidDz);

        if (boundaryDz <= 0.0 && centroidDz <= 0.0)
        {
            var st = portalWidth >= 0.0 ? DirectedEdgeTraversabilityStatus.ValidSharedPortal : DirectedEdgeTraversabilityStatus.ValidDescendingDrop;
            string rc = portalWidth >= 0.0 ? "VALID_SHARED_PORTAL" : "VALID_DESCENDING_DROP";
            return new CachedDirectedEdge(st, true, rc, st, true, rc, portalWidth, planarGap, boundaryDz, centroidDz);
        }

        if (boundaryDz <= 0.0)
        {
            var st = portalWidth >= 0.0 ? DirectedEdgeTraversabilityStatus.ValidSharedPortal : DirectedEdgeTraversabilityStatus.ValidSmallStepDisjoint;
            string rc = portalWidth >= 0.0 ? "VALID_SHARED_PORTAL_RAMP" : "VALID_SMALL_STEP_DISJOINT";
            return new CachedDirectedEdge(st, true, rc, st, true, rc, portalWidth, planarGap, boundaryDz, centroidDz);
        }

        if (portalWidth >= 0.0)
        {
            if (boundaryDz <= MaxSharedPortalRampStepUpUnits)
            {
                return new CachedDirectedEdge(
                    DirectedEdgeTraversabilityStatus.ValidSharedPortal, true, "VALID_SHARED_PORTAL_ASCENDING",
                    DirectedEdgeTraversabilityStatus.ValidSharedPortal, true, "VALID_SHARED_PORTAL_ASCENDING",
                    portalWidth, planarGap, boundaryDz, centroidDz);
            }
            return new CachedDirectedEdge(
                DirectedEdgeTraversabilityStatus.InvalidSharedPortalExcessiveStepUp, false, "INVALID_SHARED_PORTAL_EXCESSIVE_STEP_UP",
                DirectedEdgeTraversabilityStatus.InvalidSharedPortalExcessiveStepUp, false, "INVALID_SHARED_PORTAL_EXCESSIVE_STEP_UP",
                portalWidth, planarGap, boundaryDz, centroidDz);
        }

        bool isCertifiedSpecial = CertifiedSpecialTransitionEdges.Contains((fromAreaId, toAreaId));
        bool unclimbable = double.IsFinite(boundaryDz) && boundaryDz > MaxOrdinaryDisjointLedgeStepUpUnits;

        var normalSt = isCertifiedSpecial
            ? DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition
            : (unclimbable ? DirectedEdgeTraversabilityStatus.UnclimbableDisjointLedgeUp : DirectedEdgeTraversabilityStatus.ValidSmallStepDisjoint);
        bool normalTrav = isCertifiedSpecial || !unclimbable;
        string normalRc = isCertifiedSpecial
            ? "EXPLICIT_SPECIAL_TRANSITION"
            : (unclimbable ? "UNCLIMBABLE_DISJOINT_LEDGE_UP" : "VALID_SMALL_STEP_DISJOINT");

        return new CachedDirectedEdge(
            normalSt, normalTrav, normalRc,
            DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition, true, "EXPLICIT_SPECIAL_TRANSITION",
            portalWidth, planarGap, boundaryDz, centroidDz);
    }

    private static (double PlanarGapUnits, double BoundaryStepUpZ) ComputeClosestBoundaryPair2D(
        float[][] cornersU,
        float[][] cornersV,
        double fallbackDz)
    {
        if (cornersU.Length < 2 || cornersV.Length < 2)
        {
            return (0.0, fallbackDz);
        }

        double minGap = double.PositiveInfinity;
        var nearCandidates = new List<(double Gap, double Dz)>();

        for (int i = 0; i < cornersU.Length; i++)
        {
            var a1 = cornersU[i];
            var a2 = cornersU[(i + 1) % cornersU.Length];
            if (a1.Length < 3 || a2.Length < 3) continue;

            for (int j = 0; j < cornersV.Length; j++)
            {
                var b1 = cornersV[j];
                var b2 = cornersV[(j + 1) % cornersV.Length];
                if (b1.Length < 3 || b2.Length < 3) continue;

                var (gap, dz) = ClosestSegmentPair2D(a1, a2, b1, b2);
                nearCandidates.Add((gap, dz));
                if (gap < minGap) minGap = gap;
            }
        }

        if (nearCandidates.Count == 0 || !double.IsFinite(minGap))
        {
            return (0.0, fallbackDz);
        }

        double chosenGap = minGap;
        double chosenDz = fallbackDz;
        double bestAbsDz = double.PositiveInfinity;
        foreach (var c in nearCandidates)
        {
            if (c.Gap <= minGap + 2.0)
            {
                double absDz = Math.Abs(c.Dz);
                if (absDz < bestAbsDz)
                {
                    bestAbsDz = absDz;
                    chosenDz = c.Dz;
                    chosenGap = c.Gap;
                }
            }
        }

        return (Math.Round(chosenGap, 3), Math.Round(chosenDz, 3));
    }

    private static (double Gap2D, double DeltaZ) ClosestSegmentPair2D(float[] a1, float[] a2, float[] b1, float[] b2)
    {
        double bestGap = double.PositiveInfinity;
        double bestDz = b1[2] - a1[2];

        void Consider(double gap, double az, double bz)
        {
            if (gap < bestGap - 1e-6 || (Math.Abs(gap - bestGap) <= 1e-6 && Math.Abs(bz - az) < Math.Abs(bestDz)))
            {
                bestGap = gap;
                bestDz = bz - az;
            }
        }

        ConsiderPointOnSeg(a1, b1, b2, isPinA: true, Consider);
        ConsiderPointOnSeg(a2, b1, b2, isPinA: true, Consider);
        ConsiderPointOnSeg(b1, a1, a2, isPinA: false, Consider);
        ConsiderPointOnSeg(b2, a1, a2, isPinA: false, Consider);

        double x1 = a1[0], y1 = a1[1], x2 = a2[0], y2 = a2[1];
        double x3 = b1[0], y3 = b1[1], x4 = b2[0], y4 = b2[1];
        double denom = (x1 - x2) * (y3 - y4) - (y1 - y2) * (x3 - x4);
        if (Math.Abs(denom) > 1e-6)
        {
            double t = ((x1 - x3) * (y3 - y4) - (y1 - y3) * (x3 - x4)) / denom;
            double u = -((x1 - x2) * (y1 - y3) - (y1 - y2) * (x1 - x3)) / denom;
            if (t >= 0.0 && t <= 1.0 && u >= 0.0 && u <= 1.0)
            {
                double za = a1[2] + t * (a2[2] - a1[2]);
                double zb = b1[2] + u * (b2[2] - b1[2]);
                Consider(0.0, za, zb);
            }
        }

        return (bestGap, bestDz);
    }

    private static void ConsiderPointOnSeg(
        float[] p, float[] s1, float[] s2, bool isPinA, Action<double, double, double> consider)
    {
        double dx = s2[0] - s1[0];
        double dy = s2[1] - s1[1];
        double lenSq = dx * dx + dy * dy;
        double t = lenSq <= 1e-6 ? 0.0 : Math.Clamp(((p[0] - s1[0]) * dx + (p[1] - s1[1]) * dy) / lenSq, 0.0, 1.0);
        double qx = s1[0] + t * dx;
        double qy = s1[1] + t * dy;
        double qz = s1[2] + t * (s2[2] - s1[2]);
        double gap = Math.Sqrt((p[0] - qx) * (p[0] - qx) + (p[1] - qy) * (p[1] - qy));
        if (isPinA) consider(gap, p[2], qz);
        else consider(gap, qz, p[2]);
    }

    /// <summary>
    /// MOV-RC2: Retorna o ponto geometrico na borda de toAreaId mais proximo de fromAreaId
    /// (ex.: pe real de escada/rampa disjunta como 510->573) preservando o Z da borda real.
    /// Reutilizavel em qualquer mapa sem hardcodes.
    /// </summary>
    public bool TryGetClosestBoundaryBridgePoint(
        int fromAreaId,
        int toAreaId,
        out float bx,
        out float by,
        out float bz)
    {
        bx = 0f;
        by = 0f;
        bz = 0f;
        if (!_areas.TryGetValue(fromAreaId, out var uNode) || !_areas.TryGetValue(toAreaId, out var vNode))
            return false;
        if (uNode.Corners.Length < 2 || vNode.Corners.Length < 2)
            return false;

        double bestGap = double.PositiveInfinity;
        double bestAbsDz = double.PositiveInfinity;
        float bestX = 0f, bestY = 0f, bestZ = 0f;
        bool found = false;

        void CheckVertexOnSeg(float[] pt, float[] s1, float[] s2, bool ptIsInTo)
        {
            if (pt.Length < 3 || s1.Length < 3 || s2.Length < 3) return;
            double dx = s2[0] - s1[0];
            double dy = s2[1] - s1[1];
            double lenSq = dx * dx + dy * dy;
            double t = lenSq <= 1e-6 ? 0.0 : Math.Clamp(((pt[0] - s1[0]) * dx + (pt[1] - s1[1]) * dy) / lenSq, 0.0, 1.0);
            double qx = s1[0] + t * dx;
            double qy = s1[1] + t * dy;
            double qz = s1[2] + t * (s2[2] - s1[2]);
            double gap = Math.Sqrt((pt[0] - qx) * (pt[0] - qx) + (pt[1] - qy) * (pt[1] - qy));
            double absDz = Math.Abs(pt[2] - qz);
            if (!found || gap < bestGap - 1.5 || (Math.Abs(gap - bestGap) <= 1.5 && absDz < bestAbsDz))
            {
                found = true;
                bestGap = gap;
                bestAbsDz = absDz;
                if (ptIsInTo)
                {
                    bestX = pt[0]; bestY = pt[1]; bestZ = pt[2];
                }
                else
                {
                    bestX = (float)qx; bestY = (float)qy; bestZ = (float)qz;
                }
            }
        }

        for (int i = 0; i < uNode.Corners.Length; i++)
        {
            var a1 = uNode.Corners[i];
            var a2 = uNode.Corners[(i + 1) % uNode.Corners.Length];
            for (int j = 0; j < vNode.Corners.Length; j++)
            {
                var b1 = vNode.Corners[j];
                var b2 = vNode.Corners[(j + 1) % vNode.Corners.Length];
                CheckVertexOnSeg(b1, a1, a2, ptIsInTo: true);
                CheckVertexOnSeg(a1, b1, b2, ptIsInTo: false);
            }
        }
        bx = bestX;
        by = bestY;
        bz = bestZ;
        return found;
    }

    private NavMeshGraph(NavMeshGraphFileDto dto)
    {
        Version = dto.Version;
        foreach (var a in dto.Areas)
        {
            if (a.HullIndex != 0 || a.Centroid.Length < 3 || a.Corners.Length < 3)
            {
                continue;
            }
            var node = new AreaNode(
                a.AreaId,
                a.Centroid[0],
                a.Centroid[1],
                a.Centroid[2],
                a.Corners,
                a.Connections ?? Array.Empty<int>(),
                a.Flags);
            if (_areas.TryAdd(a.AreaId, node))
            {
                _areaList.Add(node);
            }
        }
        // PERF-02: pré-computa tabela imutável de arestas dirigidas 1x no load (zero alocação no loop interno do A*).
        foreach (var uNode in _areaList)
        {
            foreach (int vId in uNode.Connections)
            {
                if (_areas.TryGetValue(vId, out var vNode))
                {
                    _directedEdgeCache[(uNode.AreaId, vId)] = ComputeDirectedEdgeData(uNode.AreaId, vId, uNode, vNode);
                }
            }
        }
    }

    public static NavMeshGraph? Default
    {
        get
        {
            var cached = _defaultGraph;
            if (cached != null) return cached;

            string? curDir = CsBotManager.Domain.Maps.NavGraphFileLocator.RegisteredSearchDirectory;
            lock (DefaultGraphLock)
            {
                if (_defaultGraph != null) return _defaultGraph;
                if (_defaultProbedOnce && string.Equals(_defaultProbedSearchDir, curDir, StringComparison.OrdinalIgnoreCase))
                {
                    return null;
                }
                _defaultProbedOnce = true;
                _defaultProbedSearchDir = curDir;
                _defaultGraph = TryLoadDefaultInternal();
                return _defaultGraph;
            }
        }
    }

    public static NavMeshGraph LoadFromFile(string path)
    {
        string json = File.ReadAllText(path);
        var dto = JsonSerializer.Deserialize<NavMeshGraphFileDto>(json)
            ?? throw new InvalidDataException($"Falha ao desserializar NavMesh graph: {path}");
        return new NavMeshGraph(dto);
    }

    public static NavMeshGraph? TryLoadForMap(string mapName, string? explicitDir = null)
    {
        try
        {
            foreach (var candidate in CsBotManager.Domain.Maps.NavGraphFileLocator.EnumerateCandidatePaths(mapName, explicitDir))
            {
                if (string.IsNullOrWhiteSpace(candidate) || !File.Exists(candidate))
                {
                    continue;
                }
                try
                {
                    return LoadFromFile(candidate);
                }
                catch
                {
                    // tenta próximo caminho candidato
                }
            }
        }
        catch
        {
        }
        return null;
    }

    private static NavMeshGraph? TryLoadDefaultInternal()
    {
        return TryLoadForMap("de_mirage");
    }

    private static IEnumerable<string> EnumerateCandidatePaths() =>
        CsBotManager.Domain.Maps.NavGraphFileLocator.EnumerateCandidatePaths("de_mirage");

    // MARCO 2B.10.17.4 §B — acesso somente-leitura para certificacao por segmento (edges + portais).
    // Nao altera ProjectPoint, FindShortestAreaPath nem qualquer caminho do planner.
    public sealed record NavMeshAreaView(
        int AreaId,
        float Cx,
        float Cy,
        float Cz,
        float[][] Corners,
        int[] Connections);

    public bool TryGetAreaView(int areaId, out NavMeshAreaView view)
    {
        if (_areas.TryGetValue(areaId, out var node))
        {
            view = new NavMeshAreaView(node.AreaId, node.Cx, node.Cy, node.Cz, node.Corners, node.Connections);
            return true;
        }
        view = null!;
        return false;
    }

    public IReadOnlyCollection<int> AreaIds => _areas.Keys;

    /// <summary>Largura do portal (aresta compartilhada) entre duas areas. Somente leitura.</summary>
    public double GetPortalWidth(int areaA, int areaB)
    {
        if (areaA <= 0 || areaB <= 0) return -1.0;
        if (_directedEdgeCache.TryGetValue((areaA, areaB), out var edge))
        {
            return edge.PortalWidthUnits;
        }
        if (!_areas.TryGetValue(areaA, out var a) || !_areas.TryGetValue(areaB, out var b))
        {
            return -1.0;
        }
        return ComputePortalWidthUncached(a, b);
    }

    private static double ComputePortalWidthUncached(AreaNode a, AreaNode b)
    {
        const double sharedEpsilon = 1.5;
        var shared = new List<(float X, float Y, float Z)>();
        foreach (var ca in a.Corners)
        {
            foreach (var cb in b.Corners)
            {
                if (Dist3(ca[0], ca[1], ca[2], cb[0], cb[1], cb[2]) <= sharedEpsilon)
                {
                    shared.Add((ca[0], ca[1], ca[2]));
                    break;
                }
            }
        }
        if (shared.Count < 2)
        {
            return -1.0;
        }
        double best = 0.0;
        for (int i = 0; i < shared.Count; i++)
        {
            for (int j = i + 1; j < shared.Count; j++)
            {
                double d = Dist3(shared[i].X, shared[i].Y, shared[i].Z, shared[j].X, shared[j].Y, shared[j].Z);
                if (d > best) best = d;
            }
        }
        return Math.Round(best, 2);
    }

    /// <summary>
    /// Ponto medio da aresta compartilhada (portal) entre duas areas. Usado para materializar
    /// waypoints de portal na rota candidata (Marco 2B.10.17.4 §B). Somente leitura.
    /// </summary>
    public bool TryGetPortalMidpoint(int areaA, int areaB, out float x, out float y, out float z)
    {
        x = y = z = 0f;
        if (areaA <= 0 || areaB <= 0 || !_areas.TryGetValue(areaA, out var a) || !_areas.TryGetValue(areaB, out var b))
        {
            return false;
        }
        const double sharedEpsilon = 1.5;
        double sx = 0, sy = 0, sz = 0;
        int count = 0;
        var caList = a.Corners;
        var cbList = b.Corners;
        for (int i = 0; i < caList.Length; i++)
        {
            var ca = caList[i];
            for (int j = 0; j < cbList.Length; j++)
            {
                var cb = cbList[j];
                if (Dist3(ca[0], ca[1], ca[2], cb[0], cb[1], cb[2]) <= sharedEpsilon)
                {
                    sx += ca[0]; sy += ca[1]; sz += ca[2];
                    count++;
                    break;
                }
            }
        }
        if (count < 2)
        {
            return false;
        }
        x = (float)(sx / count);
        y = (float)(sy / count);
        z = (float)(sz / count);
        return true;
    }

    /// <summary>
    /// Retorna os dois extremos mais distantes da aresta compartilhada (portal) entre duas areas.
    /// Zero alocacao em heap; usado por PositioningV4 (M1) para selecionar ponto lateral alternativo seguro.
    /// </summary>
    public bool TryGetPortalSegment(
        int areaA, int areaB,
        out float x0, out float y0, out float z0,
        out float x1, out float y1, out float z1)
    {
        x0 = y0 = z0 = x1 = y1 = z1 = 0f;
        if (areaA <= 0 || areaB <= 0 || !_areas.TryGetValue(areaA, out var a) || !_areas.TryGetValue(areaB, out var b))
        {
            return false;
        }
        const double sharedEpsilon = 1.5;
        var caList = a.Corners;
        var cbList = b.Corners;
        Span<float> sx = stackalloc float[16];
        Span<float> sy = stackalloc float[16];
        Span<float> sz = stackalloc float[16];
        int count = 0;

        for (int i = 0; i < caList.Length && count < sx.Length; i++)
        {
            var ca = caList[i];
            for (int j = 0; j < cbList.Length; j++)
            {
                var cb = cbList[j];
                if (Dist3(ca[0], ca[1], ca[2], cb[0], cb[1], cb[2]) <= sharedEpsilon)
                {
                    sx[count] = ca[0];
                    sy[count] = ca[1];
                    sz[count] = ca[2];
                    count++;
                    break;
                }
            }
        }

        if (count < 2)
        {
            return false;
        }

        double bestDistSq2D = 0.0;
        int bestI = -1, bestJ = -1;
        for (int i = 0; i < count; i++)
        {
            for (int j = i + 1; j < count; j++)
            {
                double dx = sx[i] - sx[j];
                double dy = sy[i] - sy[j];
                double dSq2D = dx * dx + dy * dy;
                if (double.IsFinite(dSq2D) && dSq2D > bestDistSq2D)
                {
                    bestDistSq2D = dSq2D;
                    bestI = i;
                    bestJ = j;
                }
            }
        }

        if (bestI < 0 || !double.IsFinite(bestDistSq2D) || bestDistSq2D <= 1e-6)
        {
            return false;
        }

        x0 = sx[bestI]; y0 = sy[bestI]; z0 = sz[bestI];
        x1 = sx[bestJ]; y1 = sy[bestJ]; z1 = sz[bestJ];
        return float.IsFinite(x0) && float.IsFinite(y0) && float.IsFinite(z0)
            && float.IsFinite(x1) && float.IsFinite(y1) && float.IsFinite(z1);
    }

    public NavMeshProjectionResult ProjectPoint(float x, float y, float z, float maxSnapUnits = 32f)
    {
        if (float.IsNaN(x) || float.IsNaN(y) || float.IsNaN(z) || _areaList.Count == 0)
        {
            return new NavMeshProjectionResult(0, x, y, z, float.PositiveInfinity, false);
        }

        AreaNode? bestArea = null;
        float bestPx = x, bestPy = y, bestPz = z;
        double bestDist = double.MaxValue;

        foreach (var a in _areaList)
        {
            if (Math.Abs(x - a.Cx) > 650f || Math.Abs(y - a.Cy) > 650f)
            {
                continue;
            }
            var (px, py, pz, d) = ProjectOntoArea(x, y, z, a.Corners);
            if (d < bestDist)
            {
                bestDist = d;
                bestArea = a;
                bestPx = px;
                bestPy = py;
                bestPz = pz;
            }
        }

        if (bestArea == null)
        {
            foreach (var a in _areaList)
            {
                var (px, py, pz, d) = ProjectOntoArea(x, y, z, a.Corners);
                if (d < bestDist)
                {
                    bestDist = d;
                    bestArea = a;
                    bestPx = px;
                    bestPy = py;
                    bestPz = pz;
                }
            }
        }

        if (bestArea == null)
        {
            return new NavMeshProjectionResult(0, x, y, z, float.PositiveInfinity, false);
        }

        float delta = MathF.Round((float)bestDist, 2);
        return new NavMeshProjectionResult(
            bestArea.AreaId,
            MathF.Round(bestPx, 2),
            MathF.Round(bestPy, 2),
            MathF.Round(bestPz, 2),
            delta,
            delta <= maxSnapUnits);
    }

    public bool TryGetNextSteerTargetAlongPath(
        float x, float y, float z,
        float goalX, float goalY, float goalZ,
        out float steerX, out float steerY)
    {
        steerX = goalX;
        steerY = goalY;
        var pStart = ProjectPoint(x, y, z, 64f);
        var pGoal = ProjectPointCached(goalX, goalY, goalZ, 64f);
        if (pStart.AreaId <= 0 || pGoal.AreaId <= 0 || pStart.AreaId == pGoal.AreaId)
        {
            return false;
        }
        var (connected, _, areaPath) = FindShortestAreaPath(pStart.AreaId, pGoal.AreaId);
        if (!connected || areaPath.Length < 2)
        {
            return false;
        }

        // MARCO 2B.10.17.4 §E - steering por PORTAL POINTS, nunca por centroide.
        // O centroide da proxima area pode estar fora do corredor executavel: a reta
        // posicao -> centroide atravessa geometry estatica e o executor fica travado
        // empurrando a parede (jam real observado em 1493 -> 1494, 146u do waypoint
        // ct_spawn_b_exit_ramp com speed_2d ~10 u/s e STATIC_OBSTACLE).
        // O ponto medio da aresta compartilhada pertence as duas areas convexas, portanto
        // posicao -> portal -> proximo portal permanece sempre dentro do NavMesh.
        bool hasPortal = false;
        float lastPortalX = goalX;
        float lastPortalY = goalY;
        for (int i = 1; i < areaPath.Length; i++)
        {
            if (!TryGetPortalMidpoint(areaPath[i - 1], areaPath[i], out float mx, out float my, out _))
            {
                continue;
            }
            hasPortal = true;
            lastPortalX = mx;
            lastPortalY = my;
            float pdx = mx - x;
            float pdy = my - y;
            if ((pdx * pdx + pdy * pdy) >= (42f * 42f))
            {
                steerX = mx;
                steerY = my;
                return true;
            }
        }
        if (hasPortal)
        {
            // Nenhum portal alem do lookahead: seguir o ultimo portal da sequencia.
            steerX = lastPortalX;
            steerY = lastPortalY;
            return true;
        }

        // Fallback legado (par sem aresta compartilhada geometrica): centroide da proxima area.
        for (int i = 1; i < areaPath.Length; i++)
        {
            if (_areas.TryGetValue(areaPath[i], out var node))
            {
                float dx = node.Cx - x;
                float dy = node.Cy - y;
                if ((dx * dx + dy * dy) >= (42f * 42f))
                {
                    steerX = node.Cx;
                    steerY = node.Cy;
                    return true;
                }
            }
        }
        return false;
    }

    public bool TryGetWalkableSteerTargetAlongPath(
        float x, float y, float z,
        float goalX, float goalY, float goalZ,
        out float steerX, out float steerY)
    {
        return TryGetWalkableSteerTargetAlongPath(x, y, z, goalX, goalY, goalZ, out steerX, out steerY, out _);
    }

    public bool TryGetWalkableSteerTargetAlongPath(
        float x, float y, float z,
        float goalX, float goalY, float goalZ,
        out float steerX, out float steerY, out float steerZ)
    {
        return TryGetWalkableSteerTargetAlongPath(x, y, z, goalX, goalY, goalZ, out steerX, out steerY, out steerZ, out _);
    }

    public bool TryGetWalkableSteerTargetAlongPath(
        float x, float y, float z,
        float goalX, float goalY, float goalZ,
        out float steerX, out float steerY, out float steerZ,
        out bool requiresNativeSpecialHandling)
    {
        steerX = goalX;
        steerY = goalY;
        steerZ = goalZ;
        requiresNativeSpecialHandling = false;
        var pStart = ProjectPoint(x, y, z, 64f);
        var pGoal = ProjectPointCached(goalX, goalY, goalZ, 64f);
        if (pStart.AreaId <= 0 || pGoal.AreaId <= 0 || pStart.AreaId == pGoal.AreaId)
        {
            if (pStart.AreaId > 0 && _areas.TryGetValue(pStart.AreaId, out var startOnlyNode) && startOnlyNode.Flags != 0)
            {
                requiresNativeSpecialHandling = true;
            }
            return false;
        }

        if (_areas.TryGetValue(pStart.AreaId, out var startNode) && startNode.Flags != 0)
        {
            requiresNativeSpecialHandling = true;
        }

        var (connected, _, areaPath) = FindShortestAreaPath(
            pStart.AreaId,
            pGoal.AreaId,
            forbiddenAreas: null,
            maxStepUpZ: 18.0,
            minPortalWidth: 36.0);
        if (!connected || areaPath.Length < 2)
        {
            var fallbackKey = (pStart.AreaId, pGoal.AreaId, -180, -1);
            if (_filteredPathCache.TryGetValue(fallbackKey, out var cachedFb))
            {
                (connected, _, areaPath) = cachedFb;
            }
            else
            {
                var fb = ComputeShortestAreaPath(pStart.AreaId, pGoal.AreaId, null, 18.0, 0.0, false, penalizeNarrowSlivers: true);
                if (!fb.Connected || fb.Path.Length < 2)
                {
                    fb = ComputeShortestAreaPath(pStart.AreaId, pGoal.AreaId, null, 24.0, 0.0, false, penalizeNarrowSlivers: true);
                }
                if (!fb.Connected || fb.Path.Length < 2)
                {
                    fb = ComputeShortestAreaPath(pStart.AreaId, pGoal.AreaId, null, double.PositiveInfinity, 0.0, false, penalizeNarrowSlivers: true);
                }
                if (_filteredPathCache.Count < MaxFilteredPathCacheEntries)
                {
                    _filteredPathCache.TryAdd(fallbackKey, fb);
                }
                (connected, _, areaPath) = fb;
            }
            if (!connected || areaPath.Length < 2)
            {
                return false;
            }
        }

        int checkAreaLimit = Math.Min(4, areaPath.Length);
        for (int i = 0; i < checkAreaLimit; i++)
        {
            if (_areas.TryGetValue(areaPath[i], out var node) && node.Flags != 0)
            {
                requiresNativeSpecialHandling = true;
                break;
            }
        }
        if (!requiresNativeSpecialHandling)
        {
            int checkEdgeLimit = Math.Min(3, areaPath.Length - 1);
            for (int i = 1; i <= checkEdgeLimit; i++)
            {
                double w = GetPortalWidth(areaPath[i - 1], areaPath[i]);
                if (w > 0.0 && w < 24.0)
                {
                    requiresNativeSpecialHandling = true;
                    break;
                }
            }
        }

        bool hasPortal = false;
        float lastPortalX = goalX;
        float lastPortalY = goalY;
        float lastPortalZ = goalZ;
        for (int i = 1; i < areaPath.Length; i++)
        {
            if (!TryGetPortalMidpoint(areaPath[i - 1], areaPath[i], out float mx, out float my, out float mz))
            {
                continue;
            }
            hasPortal = true;
            lastPortalX = mx;
            lastPortalY = my;
            lastPortalZ = mz;
            float pdx = mx - x;
            float pdy = my - y;
            if ((pdx * pdx + pdy * pdy) >= (38f * 38f))
            {
                steerX = mx;
                steerY = my;
                steerZ = mz;
                return true;
            }
        }
        if (hasPortal)
        {
            steerX = lastPortalX;
            steerY = lastPortalY;
            steerZ = lastPortalZ;
            return true;
        }

        return false;
    }

    public (bool Connected, double PathLength, int[] AreaPath) FindShortestAreaPath(int startAreaId, int goalAreaId)
    {
        if (startAreaId <= 0 || goalAreaId <= 0 || !_areas.ContainsKey(startAreaId) || !_areas.ContainsKey(goalAreaId))
        {
            return (false, double.PositiveInfinity, Array.Empty<int>());
        }
        if (startAreaId == goalAreaId)
        {
            return (true, 0.0, new[] { startAreaId });
        }

        return _pathCache.GetOrAdd((startAreaId, goalAreaId), k => ComputeShortestAreaPath(k.From, k.To, null, double.PositiveInfinity, 0.0));
    }

    public (bool Connected, double PathLength, int[] AreaPath) FindShortestAreaPath(
        int startAreaId,
        int goalAreaId,
        IReadOnlySet<int>? forbiddenAreas,
        double maxStepUpZ = double.PositiveInfinity)
    {
        if ((forbiddenAreas == null || forbiddenAreas.Count == 0) && double.IsPositiveInfinity(maxStepUpZ))
        {
            return FindShortestAreaPath(startAreaId, goalAreaId);
        }
        if (startAreaId <= 0 || goalAreaId <= 0 || !_areas.ContainsKey(startAreaId) || !_areas.ContainsKey(goalAreaId))
        {
            return (false, double.PositiveInfinity, Array.Empty<int>());
        }
        if (forbiddenAreas != null && forbiddenAreas.Contains(goalAreaId))
        {
            return (false, double.PositiveInfinity, Array.Empty<int>());
        }
        if (startAreaId == goalAreaId)
        {
            return (true, 0.0, new[] { startAreaId });
        }
        if (forbiddenAreas == null || forbiddenAreas.Count == 0)
        {
            int maxStepKey = double.IsPositiveInfinity(maxStepUpZ) ? int.MaxValue : (int)Math.Round(maxStepUpZ * 10.0);
            var key = (startAreaId, goalAreaId, maxStepKey, 0);
            if (_filteredPathCache.TryGetValue(key, out var cached))
            {
                return cached;
            }
            var computed = ComputeShortestAreaPath(startAreaId, goalAreaId, null, maxStepUpZ, 0.0);
            if (_filteredPathCache.Count < MaxFilteredPathCacheEntries)
            {
                _filteredPathCache.TryAdd(key, computed);
            }
            return computed;
        }
        return ComputeShortestAreaPath(startAreaId, goalAreaId, forbiddenAreas, maxStepUpZ, 0.0);
    }

    /// <summary>
    /// Marco 2B.10.17.4 - busca de caminho de areas que descarta edges cujo portal
    /// tem largura inferior a <paramref name="minPortalWidth"/>. Um portal mais estreito
    /// que o minimo pre-registrado nao e traversavel pelo locomotion executor, portanto
    /// nao pode compor nem a rota candidata nem a sua certificacao.
    /// Com cache determinístico quando forbiddenAreas está vazio (elimina spikes de A* em 64Hz).
    /// </summary>
    public (bool Connected, double PathLength, int[] AreaPath) FindShortestAreaPath(
        int startAreaId,
        int goalAreaId,
        IReadOnlySet<int>? forbiddenAreas,
        double maxStepUpZ,
        double minPortalWidth)
    {
        if (minPortalWidth <= 0.0)
        {
            return FindShortestAreaPath(startAreaId, goalAreaId, forbiddenAreas, maxStepUpZ);
        }
        if (startAreaId <= 0 || goalAreaId <= 0 || !_areas.ContainsKey(startAreaId) || !_areas.ContainsKey(goalAreaId))
        {
            return (false, double.PositiveInfinity, Array.Empty<int>());
        }
        if (forbiddenAreas != null && forbiddenAreas.Contains(goalAreaId))
        {
            return (false, double.PositiveInfinity, Array.Empty<int>());
        }
        if (startAreaId == goalAreaId)
        {
            return (true, 0.0, new[] { startAreaId });
        }
        if (forbiddenAreas == null || forbiddenAreas.Count == 0)
        {
            int maxStepKey = double.IsPositiveInfinity(maxStepUpZ) ? int.MaxValue : (int)Math.Round(maxStepUpZ * 10.0);
            int minWidthKey = (int)Math.Round(minPortalWidth * 10.0);
            var key = (startAreaId, goalAreaId, maxStepKey, minWidthKey);
            if (_filteredPathCache.TryGetValue(key, out var cached))
            {
                return cached;
            }
            var computed = ComputeShortestAreaPath(startAreaId, goalAreaId, null, maxStepUpZ, minPortalWidth);
            if (_filteredPathCache.Count < MaxFilteredPathCacheEntries)
            {
                _filteredPathCache.TryAdd(key, computed);
            }
            return computed;
        }
        return ComputeShortestAreaPath(startAreaId, goalAreaId, forbiddenAreas, maxStepUpZ, minPortalWidth);
    }

    /// <summary>
    /// Marco 2B.10.17.4 - prefere um caminho cujos portais respeitem a largura minima
    /// pre-registrada. Se nao existir caminho assim, recai no caminho sem filtro (o
    /// comportamento anterior), deixando a checagem estatica decidir. Isso evita negar
    /// corredores legitimos cuja navmesh e triangulada em arestas curtas.
    /// </summary>
    public (bool Connected, double PathLength, int[] AreaPath) FindShortestAreaPathPreferringWidePortals(
        int startAreaId,
        int goalAreaId,
        IReadOnlySet<int>? forbiddenAreas,
        double maxStepUpZ,
        double minPortalWidth)
    {
        var wide = FindShortestAreaPath(startAreaId, goalAreaId, forbiddenAreas, maxStepUpZ, minPortalWidth);
        if (wide.Connected)
        {
            return wide;
        }
        return FindShortestAreaPath(startAreaId, goalAreaId, forbiddenAreas, maxStepUpZ);
    }

    public (bool Connected, double PathLength, int[] AreaPath) FindShortestAreaPath(
        int startAreaId,
        int goalAreaId,
        IReadOnlySet<int>? forbiddenAreas,
        double maxStepUpZ,
        double minPortalWidth,
        bool allowExplicitSpecialTransition)
    {
        if (startAreaId <= 0 || goalAreaId <= 0 || !_areas.ContainsKey(startAreaId) || !_areas.ContainsKey(goalAreaId))
        {
            return (false, double.PositiveInfinity, Array.Empty<int>());
        }
        if (forbiddenAreas != null && forbiddenAreas.Contains(goalAreaId))
        {
            return (false, double.PositiveInfinity, Array.Empty<int>());
        }
        if (startAreaId == goalAreaId)
        {
            return (true, 0.0, new[] { startAreaId });
        }
        return ComputeShortestAreaPath(startAreaId, goalAreaId, forbiddenAreas, maxStepUpZ, minPortalWidth, allowExplicitSpecialTransition);
    }

    private (bool Connected, double Length, int[] Path) ComputeShortestAreaPath(
        int start,
        int goal,
        IReadOnlySet<int>? forbiddenAreas,
        double maxStepUpZ,
        double minPortalWidth,
        bool allowExplicitSpecialTransition = false,
        bool penalizeNarrowSlivers = false)
    {
        var goalNode = _areas[goal];
        var pq = new PriorityQueue<int, double>();
        var bestG = new Dictionary<int, double> { [start] = 0.0 };
        var parent = new Dictionary<int, int>();
        pq.Enqueue(start, 0.0);

        while (pq.Count > 0)
        {
            int u = pq.Dequeue();
            if (u == goal)
            {
                var stack = new List<int>();
                int cur = goal;
                while (cur != start)
                {
                    stack.Add(cur);
                    cur = parent[cur];
                }
                stack.Add(start);
                stack.Reverse();
                double geomLength = 0.0;
                for (int i = 0; i < stack.Count - 1; i++)
                {
                    var a = _areas[stack[i]];
                    var b = _areas[stack[i + 1]];
                    geomLength += Dist3(a.Cx, a.Cy, a.Cz, b.Cx, b.Cy, b.Cz);
                }
                return (true, Math.Round(geomLength, 2), stack.ToArray());
            }

            if (!bestG.TryGetValue(u, out double g))
            {
                continue;
            }
            var uNode = _areas[u];
            foreach (int v in uNode.Connections)
            {
                if (forbiddenAreas != null && forbiddenAreas.Contains(v))
                {
                    continue;
                }
                if (!_areas.TryGetValue(v, out var vNode))
                {
                    continue;
                }
                bool edgeTrav;
                DirectedEdgeTraversabilityStatus edgeStatus;
                double boundaryStepUpZ;
                double portalW;
                if (_directedEdgeCache.TryGetValue((u, v), out var cachedEdge))
                {
                    edgeTrav = allowExplicitSpecialTransition ? cachedEdge.TraversableWithSpecial : cachedEdge.Traversable;
                    edgeStatus = allowExplicitSpecialTransition ? cachedEdge.StatusWithSpecial : cachedEdge.Status;
                    boundaryStepUpZ = cachedEdge.BoundaryStepUpZ;
                    portalW = cachedEdge.PortalWidthUnits;
                }
                else
                {
                    var fallbackEdge = ComputeDirectedEdgeData(u, v, uNode, vNode);
                    edgeTrav = allowExplicitSpecialTransition ? fallbackEdge.TraversableWithSpecial : fallbackEdge.Traversable;
                    edgeStatus = allowExplicitSpecialTransition ? fallbackEdge.StatusWithSpecial : fallbackEdge.Status;
                    boundaryStepUpZ = fallbackEdge.BoundaryStepUpZ;
                    portalW = fallbackEdge.PortalWidthUnits;
                }
                if (!edgeTrav)
                {
                    continue;
                }
                if (!double.IsPositiveInfinity(maxStepUpZ))
                {
                    bool stepBlocked = edgeStatus == DirectedEdgeTraversabilityStatus.ValidSharedPortal
                        ? boundaryStepUpZ > maxStepUpZ
                        : ((vNode.Cz - uNode.Cz) > maxStepUpZ || boundaryStepUpZ > maxStepUpZ);
                    if (stepBlocked)
                    {
                        continue;
                    }
                }
                if (minPortalWidth > 0.0 && portalW < minPortalWidth)
                {
                    continue;
                }
                double step = Dist3(uNode.Cx, uNode.Cy, uNode.Cz, vNode.Cx, vNode.Cy, vNode.Cz);
                // Penalidade suave para túneis/dutos de agachar (ex.: Vents CT flags=0x10000) e slivers estreitos (ex.: Area 1449),
                // preservando saída quando o bot já nasce/entra em uma área com flag != 0 ou quando o próprio destino é o objetivo.
                if (vNode.Flags != 0 && v != goal && !(u == start && uNode.Flags != 0))
                {
                    step += CrouchAreaSoftPenaltyUnits;
                }
                else if (penalizeNarrowSlivers && portalW > 0.0 && portalW < 20.0 && v != goal)
                {
                    step += NarrowSliverPortalPenaltyUnits;
                }
                double ng = g + step;
                if (!bestG.TryGetValue(v, out double prevG) || ng < prevG)
                {
                    bestG[v] = ng;
                    parent[v] = u;
                    double h = Dist3(vNode.Cx, vNode.Cy, vNode.Cz, goalNode.Cx, goalNode.Cy, goalNode.Cz);
                    pq.Enqueue(v, ng + h);
                }
            }
        }

        return (false, double.PositiveInfinity, Array.Empty<int>());
    }

    public double? GetNavDistance(
        float x1, float y1, float z1,
        float x2, float y2, float z2,
        float maxSnapUnits = 96f,
        IReadOnlySet<int>? forbiddenAreas = null,
        double maxStepUpZ = double.PositiveInfinity)
    {
        var p1 = ProjectPoint(x1, y1, z1, maxSnapUnits);
        var p2 = ProjectPoint(x2, y2, z2, maxSnapUnits);
        if (p1.AreaId <= 0 || p2.AreaId <= 0 || !p1.WithinMaxSnap || !p2.WithinMaxSnap)
        {
            return null;
        }

        if (p1.AreaId == p2.AreaId)
        {
            return Dist3(p1.ProjectedX, p1.ProjectedY, p1.ProjectedZ, p2.ProjectedX, p2.ProjectedY, p2.ProjectedZ);
        }

        var (connected, length, path) = FindShortestAreaPath(p1.AreaId, p2.AreaId, forbiddenAreas, maxStepUpZ);
        if (!connected || path.Length == 0)
        {
            return null;
        }

        if (path.Length == 2)
        {
            // Áreas diretamente conectadas por portal: distância euclidiana projetada é suave e contínua
            return Dist3(p1.ProjectedX, p1.ProjectedY, p1.ProjectedZ, p2.ProjectedX, p2.ProjectedY, p2.ProjectedZ);
        }

        // Soma suave do próximo centroide até o penúltimo centroide + extremos projetados
        var second = _areas[path[1]];
        var penult = _areas[path[^2]];
        double startToSecond = Dist3(p1.ProjectedX, p1.ProjectedY, p1.ProjectedZ, second.Cx, second.Cy, second.Cz);
        double penultToGoal = Dist3(penult.Cx, penult.Cy, penult.Cz, p2.ProjectedX, p2.ProjectedY, p2.ProjectedZ);

        var firstNode = _areas[path[0]];
        var lastNode = _areas[path[^1]];
        double firstEdge = Dist3(firstNode.Cx, firstNode.Cy, firstNode.Cz, second.Cx, second.Cy, second.Cz);
        double lastEdge = Dist3(penult.Cx, penult.Cy, penult.Cz, lastNode.Cx, lastNode.Cy, lastNode.Cz);
        double middle = Math.Max(0.0, length - firstEdge - lastEdge);
        return Math.Round(startToSecond + middle + penultToGoal, 2);
    }

    public float EstimatePathTravelTimeSeconds(
        float fromX, float fromY, float fromZ,
        float toX, float toY, float toZ,
        float speedUnitsPerSec = 220f)
    {
        float speed = MathF.Max(100f, speedUnitsPerSec);
        double? navDist = GetNavDistance(fromX, fromY, fromZ, toX, toY, toZ);
        if (navDist.HasValue && navDist.Value >= 0)
        {
            return (float)(navDist.Value / speed);
        }
        float dx = toX - fromX;
        float dy = toY - fromY;
        float dz = toZ - fromZ;
        float euclid = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        return (euclid * 1.25f) / speed;
    }

    // MARCO 2B.10.4 §3 — resolução em lote de alcançabilidade para N alvos a partir de UMA origem.
    // Projeta a origem uma única vez e reaproveita as projeções estáticas dos alvos (spots não se movem).
    // Não altera GetNavDistance nem qualquer caminho usado pelo Opening Route Planner.
    private readonly ConcurrentDictionary<(int, int, int), NavMeshProjectionResult> _staticProjectionCache = new();

    public NavMeshProjectionResult ProjectPointCached(float x, float y, float z, float maxSnapUnits = 96f)
    {
        var key = ((int)MathF.Round(x * 2f), (int)MathF.Round(y * 2f), (int)MathF.Round(z * 2f));
        if (_staticProjectionCache.TryGetValue(key, out var cached))
        {
            return cached with { WithinMaxSnap = cached.DeltaUnits <= maxSnapUnits };
        }
        var projected = ProjectPoint(x, y, z, maxSnapUnits);
        if (_staticProjectionCache.Count < 8192)
        {
            _staticProjectionCache.TryAdd(key, projected with { WithinMaxSnap = projected.DeltaUnits <= 96f });
        }
        return projected;
    }

    /// <summary>
    /// Preenche <paramref name="output"/> com a distância de navegação da origem para cada alvo.
    /// <c>-1</c> indica alvo não alcançável (projeção ou conectividade falharam). Retorna o número de alcançáveis.
    /// </summary>
    public int GetNavDistanceBatch(
        float fromX, float fromY, float fromZ,
        IReadOnlyList<(float X, float Y, float Z)> targets,
        float[] output,
        float maxSnapUnits = 120f,
        IReadOnlySet<int>? forbiddenAreas = null,
        double maxStepUpZ = double.PositiveInfinity)
    {
        if (targets == null || output == null) return 0;
        int n = Math.Min(targets.Count, output.Length);
        for (int i = 0; i < n; i++) output[i] = -1f;

        var p1 = ProjectPoint(fromX, fromY, fromZ, maxSnapUnits);
        if (!p1.IsValid) return 0;

        int reachable = 0;
        for (int i = 0; i < n; i++)
        {
            var t = targets[i];
            var p2 = ProjectPointCached(t.X, t.Y, t.Z, maxSnapUnits);
            if (!p2.IsValid) continue;

            if (p1.AreaId == p2.AreaId)
            {
                output[i] = (float)Math.Round(Dist3(p1.ProjectedX, p1.ProjectedY, p1.ProjectedZ, p2.ProjectedX, p2.ProjectedY, p2.ProjectedZ), 2);
                reachable++;
                continue;
            }

            var (connected, length, path) = FindShortestAreaPath(p1.AreaId, p2.AreaId, forbiddenAreas, maxStepUpZ);
            if (!connected || path.Length == 0) continue;

            if (path.Length == 2)
            {
                output[i] = (float)Math.Round(Dist3(p1.ProjectedX, p1.ProjectedY, p1.ProjectedZ, p2.ProjectedX, p2.ProjectedY, p2.ProjectedZ), 2);
                reachable++;
                continue;
            }

            var second = _areas[path[1]];
            var penult = _areas[path[^2]];
            double startToSecond = Dist3(p1.ProjectedX, p1.ProjectedY, p1.ProjectedZ, second.Cx, second.Cy, second.Cz);
            double penultToGoal = Dist3(penult.Cx, penult.Cy, penult.Cz, p2.ProjectedX, p2.ProjectedY, p2.ProjectedZ);
            var firstNode = _areas[path[0]];
            var lastNode = _areas[path[^1]];
            double firstEdge = Dist3(firstNode.Cx, firstNode.Cy, firstNode.Cz, second.Cx, second.Cy, second.Cz);
            double lastEdge = Dist3(penult.Cx, penult.Cy, penult.Cz, lastNode.Cx, lastNode.Cy, lastNode.Cz);
            double middle = Math.Max(0.0, length - firstEdge - lastEdge);
            output[i] = (float)Math.Round(startToSecond + middle + penultToGoal, 2);
            reachable++;
        }
        return reachable;
    }

    public (float X, float Y, float Z) GetNextSteerTarget(
        float x1, float y1, float z1,
        float x2, float y2, float z2,
        float minLookaheadUnits = 72f,
        IReadOnlySet<int>? forbiddenAreas = null,
        double maxStepUpZ = double.PositiveInfinity)
    {
        var p1 = ProjectPoint(x1, y1, z1, 140f);
        var p2 = ProjectPoint(x2, y2, z2, 140f);
        if (p1.AreaId <= 0 || p2.AreaId <= 0 || p1.AreaId == p2.AreaId)
        {
            return (x2, y2, z2);
        }

        var (connected, _, path) = FindShortestAreaPath(p1.AreaId, p2.AreaId, forbiddenAreas, maxStepUpZ);
        if (!connected || path.Length == 0)
        {
            return (x2, y2, z2);
        }

        double alongPathDist2D = 0.0;
        double prevStepX = x1;
        double prevStepY = y1;
        (float X, float Y, float Z)? firstSafeSteer = null;

        for (int i = 1; i < path.Length; i++)
        {
            if (!_areas.TryGetValue(path[i], out var nextArea)) continue;
            if (_areas.TryGetValue(path[i - 1], out var prevArea))
            {
                // Calcula o ponto no portal (borda da área seguinte mais próxima da posição atual / área anterior)
                float refX = i == 1 ? p1.ProjectedX : prevArea.Cx;
                float refY = i == 1 ? p1.ProjectedY : prevArea.Cy;
                float refZ = i == 1 ? p1.ProjectedZ : prevArea.Cz;
                var (portalX, portalY, portalZ, _) = ProjectOntoArea(refX, refY, refZ, nextArea.Corners);
                float steerX = 0.72f * portalX + 0.28f * nextArea.Cx;
                float steerY = 0.72f * portalY + 0.28f * nextArea.Cy;
                float steerZ = 0.72f * portalZ + 0.28f * nextArea.Cz;

                if (i > 1 && firstSafeSteer.HasValue && (steerZ - z1) > MaxOrdinaryDisjointLedgeStepUpUnits)
                {
                    return firstSafeSteer.Value;
                }

                alongPathDist2D += Math.Sqrt((steerX - prevStepX) * (steerX - prevStepX) + (steerY - prevStepY) * (steerY - prevStepY));
                prevStepX = steerX;
                prevStepY = steerY;
                firstSafeSteer ??= (steerX, steerY, steerZ);

                if (alongPathDist2D >= minLookaheadUnits)
                {
                    return (steerX, steerY, steerZ);
                }
            }

            if (i < path.Length - 1)
            {
                if (i > 1 && firstSafeSteer.HasValue && (nextArea.Cz - z1) > MaxOrdinaryDisjointLedgeStepUpUnits)
                {
                    return firstSafeSteer.Value;
                }
                double stepC = Math.Sqrt((nextArea.Cx - prevStepX) * (nextArea.Cx - prevStepX) + (nextArea.Cy - prevStepY) * (nextArea.Cy - prevStepY));
                alongPathDist2D += stepC;
                prevStepX = nextArea.Cx;
                prevStepY = nextArea.Cy;
                firstSafeSteer ??= (nextArea.Cx, nextArea.Cy, nextArea.Cz);
                if (alongPathDist2D >= minLookaheadUnits)
                {
                    return (nextArea.Cx, nextArea.Cy, nextArea.Cz);
                }
            }
        }

        if (firstSafeSteer.HasValue)
        {
            return firstSafeSteer.Value;
        }

        return (x2, y2, z2);
    }

    private static (float Px, float Py, float Pz, double Dist) ProjectOntoArea(float px, float py, float pz, float[][] corners)
    {
        float minZ = float.MaxValue, maxZ = float.MinValue;
        double sumZ = 0;
        for (int i = 0; i < corners.Length; i++)
        {
            float cz = corners[i][2];
            if (cz < minZ) minZ = cz;
            if (cz > maxZ) maxZ = cz;
            sumZ += cz;
        }
        float avgZ = (float)(sumZ / corners.Length);

        if (PointInPolygon2D(px, py, corners))
        {
            if (Math.Abs(pz - avgZ) <= 96f || (pz >= minZ - 48f && pz <= maxZ + 96f))
            {
                float projZ = Math.Abs(pz - avgZ) <= 64f ? Math.Clamp(pz, minZ, maxZ) : avgZ;
                return (px, py, projZ, Math.Abs(pz - projZ));
            }
        }

        float bestX = corners[0][0], bestY = corners[0][1], bestZ = corners[0][2];
        double bestDist = double.MaxValue;
        for (int i = 0; i < corners.Length; i++)
        {
            var a = corners[i];
            var b = corners[(i + 1) % corners.Length];
            var (qx, qy, qz) = ClosestPointOnSegment(px, py, a[0], a[1], a[2], b[0], b[1], b[2]);
            double d = Dist3(px, py, pz, qx, qy, qz);
            if (d < bestDist)
            {
                bestDist = d;
                bestX = qx;
                bestY = qy;
                bestZ = qz;
            }
        }
        return (bestX, bestY, bestZ, bestDist);
    }

    private static bool PointInPolygon2D(float px, float py, float[][] corners)
    {
        bool inside = false;
        int n = corners.Length;
        int j = n - 1;
        for (int i = 0; i < n; i++)
        {
            float xi = corners[i][0], yi = corners[i][1];
            float xj = corners[j][0], yj = corners[j][1];
            float denom = Math.Abs(yj - yi) > 1e-6f ? (yj - yi) : 1e-6f;
            if (((yi > py) != (yj > py)) && (px < (xj - xi) * (py - yi) / denom + xi))
            {
                inside = !inside;
            }
            j = i;
        }
        return inside;
    }

    private static (float X, float Y, float Z) ClosestPointOnSegment(
        float px, float py, float ax, float ay, float az, float bx, float by, float bz)
    {
        float abx = bx - ax;
        float aby = by - ay;
        float denom = abx * abx + aby * aby;
        if (denom < 1e-6f) return (ax, ay, az);
        float t = Math.Clamp(((px - ax) * abx + (py - ay) * aby) / denom, 0f, 1f);
        return (ax + t * abx, ay + t * aby, az + t * (bz - az));
    }

    private static double Dist3(double x1, double y1, double z1, double x2, double y2, double z2)
    {
        double dx = x2 - x1;
        double dy = y2 - y1;
        double dz = z2 - z1;
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
