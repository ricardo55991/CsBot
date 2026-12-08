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
        int[] Connections);

    private readonly Dictionary<int, AreaNode> _areas = new();
    private readonly List<AreaNode> _areaList = new();
    private readonly ConcurrentDictionary<(int From, int To), (bool Connected, double Length, int[] Path)> _pathCache = new();

    private static readonly Lazy<NavMeshGraph?> DefaultLazy = new(TryLoadDefaultInternal);

    public int AreaCount => _areas.Count;
    public int Version { get; }

    public const double DefaultStepUpLimitUnits = 18.0;
    public const double DefaultDisjointLedgeToleranceUnits = 6.0;
    public const double MaxOrdinaryDisjointLedgeStepUpUnits = DefaultStepUpLimitUnits + DefaultDisjointLedgeToleranceUnits; // 24.0u
    public const double MaxSharedPortalRampStepUpUnits = 96.0;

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

    public bool IsTraversableDirectedEdge(int fromAreaId, int toAreaId, bool allowExplicitSpecialTransition = false) =>
        EvaluateDirectedEdgeTraversability(fromAreaId, toAreaId, allowExplicitSpecialTransition).Traversable;

    public DirectedEdgeTraversabilityResult EvaluateDirectedEdgeTraversability(
        int fromAreaId,
        int toAreaId,
        bool allowExplicitSpecialTransition = false)
    {
        if (!_areas.TryGetValue(fromAreaId, out var uNode) || !_areas.TryGetValue(toAreaId, out var vNode))
        {
            return new DirectedEdgeTraversabilityResult(
                fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.InvalidAreaMissing,
                false, -1.0, double.NaN, double.NaN, double.NaN, "INVALID_AREA_MISSING");
        }

        double centroidDz = vNode.Cz - uNode.Cz;
        double portalWidth = GetPortalWidth(fromAreaId, toAreaId);
        var (planarGap, boundaryDz) = ComputeClosestBoundaryPair2D(uNode.Corners, vNode.Corners, centroidDz);

        // Descending drops or flat steps are always preserved regardless of portal_width < 0.
        if (boundaryDz <= 0.0 && centroidDz <= 0.0)
        {
            return portalWidth >= 0.0
                ? new DirectedEdgeTraversabilityResult(fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.ValidSharedPortal, true, portalWidth, planarGap, boundaryDz, centroidDz, "VALID_SHARED_PORTAL")
                : new DirectedEdgeTraversabilityResult(fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.ValidDescendingDrop, true, portalWidth, planarGap, boundaryDz, centroidDz, "VALID_DESCENDING_DROP");
        }

        if (boundaryDz <= 0.0)
        {
            return portalWidth >= 0.0
                ? new DirectedEdgeTraversabilityResult(fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.ValidSharedPortal, true, portalWidth, planarGap, boundaryDz, centroidDz, "VALID_SHARED_PORTAL_RAMP")
                : new DirectedEdgeTraversabilityResult(fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.ValidSmallStepDisjoint, true, portalWidth, planarGap, boundaryDz, centroidDz, "VALID_SMALL_STEP_DISJOINT");
        }

        if (portalWidth >= 0.0)
        {
            if (boundaryDz <= MaxSharedPortalRampStepUpUnits)
            {
                return new DirectedEdgeTraversabilityResult(
                    fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.ValidSharedPortal,
                    true, portalWidth, planarGap, boundaryDz, centroidDz, "VALID_SHARED_PORTAL_ASCENDING");
            }
            return new DirectedEdgeTraversabilityResult(
                fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.InvalidSharedPortalExcessiveStepUp,
                false, portalWidth, planarGap, boundaryDz, centroidDz, "INVALID_SHARED_PORTAL_EXCESSIVE_STEP_UP");
        }

        // Disjoint ascending ledge (portalWidth < 0 and boundaryDz > 0):
        // portal_width < 0 alone does NOT invalidate; requires ALL conditions (direction up, finite boundary step-up > 24.0u,
        // measured polygon boundary geometry, no shared portal, no explicit STEP_UP/JUMP/LADDER transition).
        if (allowExplicitSpecialTransition || CertifiedSpecialTransitionEdges.Contains((fromAreaId, toAreaId)))
        {
            return new DirectedEdgeTraversabilityResult(
                fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.ExplicitSpecialTransition,
                true, portalWidth, planarGap, boundaryDz, centroidDz, "EXPLICIT_SPECIAL_TRANSITION");
        }

        if (double.IsFinite(boundaryDz) && boundaryDz > MaxOrdinaryDisjointLedgeStepUpUnits)
        {
            return new DirectedEdgeTraversabilityResult(
                fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.UnclimbableDisjointLedgeUp,
                false, portalWidth, planarGap, boundaryDz, centroidDz, "UNCLIMBABLE_DISJOINT_LEDGE_UP");
        }

        return new DirectedEdgeTraversabilityResult(
            fromAreaId, toAreaId, DirectedEdgeTraversabilityStatus.ValidSmallStepDisjoint,
            true, portalWidth, planarGap, boundaryDz, centroidDz, "VALID_SMALL_STEP_DISJOINT");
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
                a.Connections ?? Array.Empty<int>());
            if (_areas.TryAdd(a.AreaId, node))
            {
                _areaList.Add(node);
            }
        }
    }

    public static NavMeshGraph? Default => DefaultLazy.Value;

    public static NavMeshGraph LoadFromFile(string path)
    {
        string json = File.ReadAllText(path);
        var dto = JsonSerializer.Deserialize<NavMeshGraphFileDto>(json)
            ?? throw new InvalidDataException($"Falha ao desserializar NavMesh graph: {path}");
        return new NavMeshGraph(dto);
    }

    private static NavMeshGraph? TryLoadDefaultInternal()
    {
        try
        {
            foreach (var candidate in EnumerateCandidatePaths())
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
            // fallback seguro caso o runtime não exponha diretório base
        }
        return null;
    }

    private static IEnumerable<string> EnumerateCandidatePaths()
    {
        string? asmDir = null;
        try
        {
            string loc = typeof(NavMeshGraph).Assembly.Location;
            if (!string.IsNullOrWhiteSpace(loc))
            {
                asmDir = Path.GetDirectoryName(loc);
            }
        }
        catch
        {
        }

        if (!string.IsNullOrWhiteSpace(asmDir))
        {
            yield return Path.Combine(asmDir, "MapProfiles", "de_mirage_nav_graph.json");
            yield return Path.Combine(asmDir, "de_mirage_nav_graph.json");
        }

        string? baseDir = AppContext.BaseDirectory;
        if (!string.IsNullOrWhiteSpace(baseDir))
        {
            yield return Path.Combine(baseDir, "MapProfiles", "de_mirage_nav_graph.json");
            yield return Path.Combine(baseDir, "de_mirage_nav_graph.json");
        }

        string cwd = Directory.GetCurrentDirectory();
        if (!string.IsNullOrWhiteSpace(cwd))
        {
            yield return Path.Combine(cwd, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        }

        // Caminho dedicado do servidor CS2 local e subpastas CounterStrikeSharp
        yield return @"H:\CS2_AI_Server\game\csgo\addons\counterstrikesharp\plugins\CsBotManager\MapProfiles\de_mirage_nav_graph.json";
        yield return @"c:\Users\ricar\OneDrive\Documentos\Dev\CsBot\src\CsBotManager\MapProfiles\de_mirage_nav_graph.json";

        string? rootWalk = !string.IsNullOrWhiteSpace(asmDir) ? asmDir : baseDir;
        if (!string.IsNullOrWhiteSpace(rootWalk))
        {
            var dir = new DirectoryInfo(rootWalk);
            for (int depth = 0; depth < 7 && dir != null; depth++, dir = dir.Parent)
            {
                yield return Path.Combine(dir.FullName, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
                yield return Path.Combine(dir.FullName, "MapProfiles", "de_mirage_nav_graph.json");
                yield return Path.Combine(dir.FullName, "csgo", "addons", "counterstrikesharp", "plugins", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
                yield return Path.Combine(dir.FullName, "addons", "counterstrikesharp", "plugins", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
            }
        }
    }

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
        if (areaA <= 0 || areaB <= 0 || !_areas.TryGetValue(areaA, out var a) || !_areas.TryGetValue(areaB, out var b))
        {
            return -1.0;
        }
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
            return false;
        }
        double sx = 0, sy = 0, sz = 0;
        foreach (var p in shared)
        {
            sx += p.X; sy += p.Y; sz += p.Z;
        }
        x = (float)(sx / shared.Count);
        y = (float)(sy / shared.Count);
        z = (float)(sz / shared.Count);
        return true;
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
        var pGoal = ProjectPoint(goalX, goalY, goalZ, 64f);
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
        return ComputeShortestAreaPath(startAreaId, goalAreaId, forbiddenAreas, maxStepUpZ, 0.0);
    }

    /// <summary>
    /// Marco 2B.10.17.4 - busca de caminho de areas que descarta edges cujo portal
    /// tem largura inferior a <paramref name="minPortalWidth"/>. Um portal mais estreito
    /// que o minimo pre-registrado nao e traversavel pelo locomotion executor, portanto
    /// nao pode compor nem a rota candidata nem a sua certificacao.
    /// Sem cache: a semantica depende do filtro de largura.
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
        bool allowExplicitSpecialTransition = false)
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
                return (true, Math.Round(bestG[goal], 2), stack.ToArray());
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
                if (!double.IsPositiveInfinity(maxStepUpZ) && (vNode.Cz - uNode.Cz) > maxStepUpZ)
                {
                    continue;
                }
                if (!IsTraversableDirectedEdge(u, v, allowExplicitSpecialTransition))
                {
                    continue;
                }
                if (minPortalWidth > 0.0 && GetPortalWidth(u, v) < minPortalWidth)
                {
                    continue;
                }
                double step = Dist3(uNode.Cx, uNode.Cy, uNode.Cz, vNode.Cx, vNode.Cy, vNode.Cz);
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
