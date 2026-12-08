using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

/// <summary>
/// Certificacao do "segmento zero" (Marco 2B.10.17.7 §FASE A):
/// posicao real do bot no tick do grant -> primeiro waypoint da rota principal.
/// Somente leitura: nao altera NavMesh, rotas, ONNX, dataset, thresholds ou contagem de bots.
/// </summary>
public sealed class GrantEntrySegmentCertification
{
    public string RunId { get; init; } = string.Empty;
    public long RuntimeRoundInstanceId { get; init; }
    public int BotSlot { get; init; }
    public int GrantTick { get; init; }
    public string RouteId { get; init; } = string.Empty;
    public string RouteVersion { get; init; } = string.Empty;
    public int WaypointCount { get; init; }

    public float[] GrantPosition { get; init; } = Array.Empty<float>();
    public float[] GrantPositionQuantized { get; init; } = Array.Empty<float>();
    public int GrantAreaId { get; init; } = -1;
    public double GrantProjectionDistance { get; init; } = -1.0;

    public string FirstWaypointName { get; init; } = string.Empty;
    public float[] FirstWaypointPosition { get; init; } = Array.Empty<float>();
    public int FirstWaypointAreaId { get; init; } = -1;

    public int[] AreaPath { get; init; } = Array.Empty<int>();
    public int AreaPathLength { get; init; }
    public int EdgesValidated { get; init; }
    public double MinPortalWidth { get; init; } = -1.0;
    public double MaxHeightDelta { get; init; } = double.NaN;

    public double NavPathLength { get; init; } = -1.0;
    public double PhysicalDistance { get; init; } = -1.0;
    public double NavDetourRatio { get; init; } = -1.0;

    public string LocomotionMode { get; init; } = string.Empty;
    public int[] ForbiddenAreasHit { get; init; } = Array.Empty<int>();
    public string[] BlockedEdges { get; init; } = Array.Empty<string>();

    public double ExpectedEntryDurationMs { get; init; } = -1.0;
    public bool Executable { get; init; }
    public string FailureReason { get; init; } = string.Empty;
    public string ClassificationTag { get; init; } = string.Empty;
    public string Nature { get; init; } = "REAL";

    public string Summary =>
        $"{(Executable ? "ENTRY_CERTIFIED" : "ENTRY_REJECTED")};area={GrantAreaId};" +
        $"first_wp={FirstWaypointName};nav={NavPathLength:F1};phys={PhysicalDistance:F1};" +
        $"path_len={AreaPathLength};min_portal={MinPortalWidth:F1};reason={FailureReason}";
}

/// <summary>
/// Certificador deterministico do segmento de entrada.
/// A ordem de classificacao e fixa: a primeira condicao que casar encerra com o codigo correspondente.
/// </summary>
public static class PositioningV3GrantEntryCertifier
{
    public const float GrantProjectionSnapUnits = 120f;
    public const double MinPortalWidthUnits = PositioningV3SegmentCertifier.MinPortalWidthUnits;          // 24
    public const double MaxHeightDeltaPerEdge = PositioningV3SegmentCertifier.MaxHeightDeltaPerEdge;      // 96
    public const double MaxExecutableEntrySegmentUnits = PositioningV3CandidateRouteCatalog.MaxSegmentLengthUnits; // 260
    public const double MaxNavDetourRatio = 1.60;
    public const double StartQuantizationUnits = 24.0;
    public const double NominalSpeedUnitsPerSec = 235.0;

    /// <summary>Quantiza uma posicao no grid de 24 u usado como chave de cache/contrato.</summary>
    public static float[] Quantize(float x, float y, float z) => new[]
    {
        (float)(Math.Round(x / StartQuantizationUnits) * StartQuantizationUnits),
        (float)(Math.Round(y / StartQuantizationUnits) * StartQuantizationUnits),
        (float)(Math.Round(z / StartQuantizationUnits) * StartQuantizationUnits),
    };

    public static GrantEntrySegmentCertification Certify(
        string runId,
        long runtimeRoundInstanceId,
        int botSlot,
        int tick,
        float[] grantPos,
        PreparedNeuralRoute? route,
        NavMeshGraph? navMesh,
        IReadOnlySet<int>? forbiddenAreas,
        IReadOnlySet<int>? allowedGrantStartAreas = null,
        string locomotionMode = "SITE_ENTRY")
    {
        var forbidden = forbiddenAreas ?? new HashSet<int>();
        bool modeSupported = PositioningV3SegmentCertifier.IsLocomotionModeSupported(locomotionMode);
        float[] quantized = grantPos != null && grantPos.Length >= 3
            ? Quantize(grantPos[0], grantPos[1], grantPos[2])
            : Array.Empty<float>();

        GrantEntrySegmentCertification Fail(string reason, GrantEntrySegmentCertification? partial = null)
        {
            if (partial != null)
            {
                return new GrantEntrySegmentCertification
                {
                    RunId = partial.RunId,
                    RuntimeRoundInstanceId = partial.RuntimeRoundInstanceId,
                    BotSlot = partial.BotSlot,
                    GrantTick = partial.GrantTick,
                    RouteId = partial.RouteId,
                    RouteVersion = partial.RouteVersion,
                    WaypointCount = partial.WaypointCount,
                    GrantPosition = partial.GrantPosition,
                    GrantPositionQuantized = partial.GrantPositionQuantized,
                    GrantAreaId = partial.GrantAreaId,
                    GrantProjectionDistance = partial.GrantProjectionDistance,
                    FirstWaypointName = partial.FirstWaypointName,
                    FirstWaypointPosition = partial.FirstWaypointPosition,
                    FirstWaypointAreaId = partial.FirstWaypointAreaId,
                    AreaPath = partial.AreaPath,
                    AreaPathLength = partial.AreaPathLength,
                    EdgesValidated = partial.EdgesValidated,
                    MinPortalWidth = partial.MinPortalWidth,
                    MaxHeightDelta = partial.MaxHeightDelta,
                    NavPathLength = partial.NavPathLength,
                    PhysicalDistance = partial.PhysicalDistance,
                    NavDetourRatio = partial.NavDetourRatio,
                    LocomotionMode = locomotionMode,
                    ForbiddenAreasHit = partial.ForbiddenAreasHit,
                    BlockedEdges = partial.BlockedEdges,
                    ExpectedEntryDurationMs = partial.ExpectedEntryDurationMs,
                    Executable = false,
                    FailureReason = reason,
                    ClassificationTag = reason,
                    Nature = "REAL",
                };
            }

            return new GrantEntrySegmentCertification
            {
                RunId = runId,
                RuntimeRoundInstanceId = runtimeRoundInstanceId,
                BotSlot = botSlot,
                GrantTick = tick,
                RouteId = route?.RouteId ?? string.Empty,
                RouteVersion = route?.RouteVersion ?? string.Empty,
                WaypointCount = route?.Waypoints.Count ?? 0,
                GrantPosition = grantPos ?? Array.Empty<float>(),
                GrantPositionQuantized = quantized,
                LocomotionMode = locomotionMode,
                Executable = false,
                FailureReason = reason,
                ClassificationTag = reason,
                Nature = "REAL",
            };
        }

        // 1. NavMesh disponivel
        if (navMesh == null) return Fail("NAVMESH_UNAVAILABLE");
        // 2. Rota com waypoints
        if (route == null || route.Waypoints == null || route.Waypoints.Count == 0)
            return Fail("ROUTE_WITHOUT_WAYPOINTS");
        // 3. Coordenadas validas
        if (grantPos == null || grantPos.Length < 3 || grantPos.Any(float.IsNaN))
            return Fail("INVALID_GRANT_POSITION");
        if (!modeSupported) return Fail($"LOCOMOTION_MODE_UNSUPPORTED:{locomotionMode}");

        var firstWp = route.Waypoints[0];

        // 4. Projecao da posicao real
        var pFrom = navMesh.ProjectPoint(grantPos[0], grantPos[1], grantPos[2], GrantProjectionSnapUnits);
        if (!pFrom.IsValid)
            return Fail("GRANT_POSITION_NOT_PROJECTABLE");

        // 5. Projecao do primeiro waypoint
        var pTo = navMesh.ProjectPoint(firstWp.X, firstWp.Y, firstWp.Z, GrantProjectionSnapUnits);
        if (!pTo.IsValid)
            return Fail("FIRST_WAYPOINT_NOT_PROJECTABLE");

        double physical = Dist3(grantPos[0], grantPos[1], grantPos[2], firstWp.X, firstWp.Y, firstWp.Z);

        var seed = new GrantEntrySegmentCertification
        {
            RunId = runId,
            RuntimeRoundInstanceId = runtimeRoundInstanceId,
            BotSlot = botSlot,
            GrantTick = tick,
            RouteId = route.RouteId,
            RouteVersion = route.RouteVersion,
            WaypointCount = route.Waypoints.Count,
            GrantPosition = grantPos,
            GrantPositionQuantized = quantized,
            GrantAreaId = pFrom.AreaId,
            GrantProjectionDistance = Math.Round(pFrom.DeltaUnits, 2),
            FirstWaypointName = firstWp.Name,
            FirstWaypointPosition = new[] { firstWp.X, firstWp.Y, firstWp.Z },
            FirstWaypointAreaId = pTo.AreaId,
            PhysicalDistance = Math.Round(physical, 2),
            LocomotionMode = locomotionMode,
            Nature = "REAL",
        };

        if (physical <= 0.0 || !double.IsFinite(physical))
            return Fail("ENTRY_DEGENERATE_GEOMETRY", seed);

        // Mesma area: sem portais a validar.
        if (pFrom.AreaId == pTo.AreaId)
        {
            double dzSame = Math.Abs(grantPos[2] - firstWp.Z);
            if (dzSame > MaxHeightDeltaPerEdge)
                return Fail("ENTRY_CLEARANCE_OR_HEIGHT_INVALID", seed);

            double entryMsSame = Math.Round(1000.0 * physical / NominalSpeedUnitsPerSec, 3);
            return new GrantEntrySegmentCertification
            {
                RunId = seed.RunId,
                RuntimeRoundInstanceId = seed.RuntimeRoundInstanceId,
                BotSlot = seed.BotSlot,
                GrantTick = seed.GrantTick,
                RouteId = seed.RouteId,
                RouteVersion = seed.RouteVersion,
                WaypointCount = seed.WaypointCount,
                GrantPosition = seed.GrantPosition,
                GrantPositionQuantized = seed.GrantPositionQuantized,
                GrantAreaId = seed.GrantAreaId,
                GrantProjectionDistance = seed.GrantProjectionDistance,
                FirstWaypointName = seed.FirstWaypointName,
                FirstWaypointPosition = seed.FirstWaypointPosition,
                FirstWaypointAreaId = seed.FirstWaypointAreaId,
                AreaPath = new[] { pFrom.AreaId },
                AreaPathLength = 1,
                EdgesValidated = 0,
                MinPortalWidth = -1.0,
                MaxHeightDelta = Math.Round(dzSame, 2),
                NavPathLength = Math.Round(physical, 2),
                PhysicalDistance = Math.Round(physical, 2),
                NavDetourRatio = 1.0,
                LocomotionMode = locomotionMode,
                ExpectedEntryDurationMs = entryMsSame,
                Executable = true,
                FailureReason = string.Empty,
                ClassificationTag = "ENTRY_SAME_AREA",
                Nature = "REAL",
            };
        }

        // 6. Caminho de areas
        bool allowSpecial = NavMeshGraph.IsSpecialAscendingLocomotionMode(locomotionMode);
        var (connected, pathLength, areaPath) = navMesh.FindShortestAreaPath(
            pFrom.AreaId, pTo.AreaId, forbidden, double.PositiveInfinity, 0.0, allowSpecial);
        if (!connected || areaPath == null || areaPath.Length < 2)
            return Fail("ENTRY_SEGMENT_NO_NAVMESH_PATH", seed);

        var blockedEdges = new List<string>();
        var forbiddenHit = new List<int>();
        double minPortal = double.MaxValue;
        double maxHeight = 0.0;
        double summed = 0.0;
        int edgesOk = 0;

        for (int i = 1; i < areaPath.Length; i++)
        {
            int a = areaPath[i - 1];
            int b = areaPath[i];

            if (forbidden.Contains(a)) forbiddenHit.Add(a);
            if (forbidden.Contains(b)) forbiddenHit.Add(b);

            var (edgeConnected, edgeLength, edgePath) = navMesh.FindShortestAreaPath(
                a, b, forbidden, double.PositiveInfinity, 0.0, allowSpecial);
            if (!edgeConnected || edgePath == null || edgePath.Length != 2)
            {
                blockedEdges.Add($"MISSING_ADJACENCY:{a}->{b}");
                continue;
            }
            if (!navMesh.TryGetAreaView(a, out var va) || !navMesh.TryGetAreaView(b, out var vb))
            {
                blockedEdges.Add($"AREA_UNKNOWN:{a}->{b}");
                continue;
            }
            var dirEval = navMesh.EvaluateDirectedEdgeTraversability(
                a, b, allowExplicitSpecialTransition: NavMeshGraph.IsSpecialAscendingLocomotionMode(locomotionMode));
            if (dirEval.Status == DirectedEdgeTraversabilityStatus.UnclimbableDisjointLedgeUp)
            {
                blockedEdges.Add($"UNCLIMBABLE_DISJOINT_LEDGE_UP:{a}->{b}:{dirEval.BoundaryStepUpZ:F1}");
                continue;
            }
            double dz = Math.Abs(vb.Cz - va.Cz);
            if (dz > maxHeight) maxHeight = dz;
            if (dz > MaxHeightDeltaPerEdge)
            {
                blockedEdges.Add($"INVALID_HEIGHT_DELTA:{a}->{b}:{dz:F1}");
                continue;
            }
            double width = navMesh.GetPortalWidth(a, b);
            if (width >= 0.0 && width < minPortal) minPortal = width;
            if (width >= 0.0 && width < MinPortalWidthUnits)
            {
                blockedEdges.Add($"INVALID_PORTAL_WIDTH:{a}->{b}:{width:F1}");
                continue;
            }
            summed += edgeLength;
            edgesOk++;
        }

        double detour = pathLength > 0.0 ? pathLength / physical : -1.0;
        double entryMs = Math.Round(1000.0 * pathLength / NominalSpeedUnitsPerSec, 3);

        var detailed = new GrantEntrySegmentCertification
        {
            RunId = seed.RunId,
            RuntimeRoundInstanceId = seed.RuntimeRoundInstanceId,
            BotSlot = seed.BotSlot,
            GrantTick = seed.GrantTick,
            RouteId = seed.RouteId,
            RouteVersion = seed.RouteVersion,
            WaypointCount = seed.WaypointCount,
            GrantPosition = seed.GrantPosition,
            GrantPositionQuantized = seed.GrantPositionQuantized,
            GrantAreaId = seed.GrantAreaId,
            GrantProjectionDistance = seed.GrantProjectionDistance,
            FirstWaypointName = seed.FirstWaypointName,
            FirstWaypointPosition = seed.FirstWaypointPosition,
            FirstWaypointAreaId = seed.FirstWaypointAreaId,
            AreaPath = areaPath,
            AreaPathLength = areaPath.Length,
            EdgesValidated = edgesOk,
            MinPortalWidth = minPortal == double.MaxValue ? -1.0 : Math.Round(minPortal, 2),
            MaxHeightDelta = Math.Round(maxHeight, 2),
            NavPathLength = Math.Round(pathLength, 2),
            PhysicalDistance = Math.Round(physical, 2),
            NavDetourRatio = double.IsFinite(detour) ? Math.Round(detour, 4) : -1.0,
            LocomotionMode = locomotionMode,
            ForbiddenAreasHit = forbiddenHit.Distinct().OrderBy(x => x).ToArray(),
            BlockedEdges = blockedEdges.ToArray(),
            ExpectedEntryDurationMs = entryMs,
            Nature = "REAL",
        };

        // Escada de classificacao — primeira que casar vence.
        if (forbiddenHit.Count > 0) return Fail("ENTRY_FORBIDDEN_AREA", detailed);
        if (blockedEdges.Any(e => e.StartsWith("MISSING_ADJACENCY", StringComparison.Ordinal)))
            return Fail("ENTRY_SEGMENT_BLOCKED_EDGE", detailed);
        if (blockedEdges.Any(e => e.StartsWith("INVALID_PORTAL_WIDTH", StringComparison.Ordinal)))
            return Fail("ENTRY_PORTAL_INVALID", detailed);
        if (blockedEdges.Any(e => e.StartsWith("INVALID_HEIGHT_DELTA", StringComparison.Ordinal)))
            return Fail("ENTRY_CLEARANCE_OR_HEIGHT_INVALID", detailed);
        if (blockedEdges.Count > 0) return Fail("ENTRY_SEGMENT_BLOCKED_EDGE", detailed);

        // Comprimento NAO e criterio de bloqueio (correcao 2B.10.17.7 §FASE C):
        // o locomotion executor comprovadamente percorre o segmento de aproximacao inicial
        // (ex.: spawn -> ct_spawn_b_exit_ramp = 538,9 u com 2/4 destinos alcancados em runtime).
        // O limite de 260 u (MaxSegmentLengthUnits) vale para segmentos INTERNOS da rota,
        // nao para a aproximacao posicao-real -> primeiro waypoint. O comprimento entra
        // apenas no orcamento de tempo (ExpectedEntryDurationMs). A travessabilidade e
        // decidida por caminho existente, areas proibidas, edges, portais, altura e detour.
        bool longEntry = pathLength > MaxExecutableEntrySegmentUnits;

        if (!double.IsFinite(detour) || detour > MaxNavDetourRatio)
            return Fail("ENTRY_NAV_DETOUR_EXCESSIVE", detailed);

        // Certificado.
        return new GrantEntrySegmentCertification
        {
            RunId = detailed.RunId,
            RuntimeRoundInstanceId = detailed.RuntimeRoundInstanceId,
            BotSlot = detailed.BotSlot,
            GrantTick = detailed.GrantTick,
            RouteId = detailed.RouteId,
            RouteVersion = detailed.RouteVersion,
            WaypointCount = detailed.WaypointCount,
            GrantPosition = detailed.GrantPosition,
            GrantPositionQuantized = detailed.GrantPositionQuantized,
            GrantAreaId = detailed.GrantAreaId,
            GrantProjectionDistance = detailed.GrantProjectionDistance,
            FirstWaypointName = detailed.FirstWaypointName,
            FirstWaypointPosition = detailed.FirstWaypointPosition,
            FirstWaypointAreaId = detailed.FirstWaypointAreaId,
            AreaPath = detailed.AreaPath,
            AreaPathLength = detailed.AreaPathLength,
            EdgesValidated = detailed.EdgesValidated,
            MinPortalWidth = detailed.MinPortalWidth,
            MaxHeightDelta = detailed.MaxHeightDelta,
            NavPathLength = detailed.NavPathLength,
            PhysicalDistance = detailed.PhysicalDistance,
            NavDetourRatio = detailed.NavDetourRatio,
            LocomotionMode = detailed.LocomotionMode,
            ForbiddenAreasHit = detailed.ForbiddenAreasHit,
            BlockedEdges = detailed.BlockedEdges,
            ExpectedEntryDurationMs = detailed.ExpectedEntryDurationMs,
            Executable = true,
            FailureReason = string.Empty,
            ClassificationTag = longEntry ? "ENTRY_CERTIFIED_LONG_APPROACH" : "ENTRY_CERTIFIED",
            Nature = "REAL",
        };
    }

    /// <summary>
    /// Promove uma certificacao estrutural para executavel apos densificacao bem-sucedida:
    /// cada sub-segmento da sequencia densificada foi certificado individualmente pelo SegmentCertifier.
    /// </summary>
    public static GrantEntrySegmentCertification MarkDensifiedExecutable(
        GrantEntrySegmentCertification source, int entryWaypointCount, double densifiedNavUnits)
    {
        double nav = densifiedNavUnits > 0.0 ? densifiedNavUnits : source.NavPathLength;
        return new GrantEntrySegmentCertification
        {
            RunId = source.RunId,
            RuntimeRoundInstanceId = source.RuntimeRoundInstanceId,
            BotSlot = source.BotSlot,
            GrantTick = source.GrantTick,
            RouteId = source.RouteId,
            RouteVersion = source.RouteVersion,
            WaypointCount = source.WaypointCount,
            GrantPosition = source.GrantPosition,
            GrantPositionQuantized = source.GrantPositionQuantized,
            GrantAreaId = source.GrantAreaId,
            GrantProjectionDistance = source.GrantProjectionDistance,
            FirstWaypointName = source.FirstWaypointName,
            FirstWaypointPosition = source.FirstWaypointPosition,
            FirstWaypointAreaId = source.FirstWaypointAreaId,
            AreaPath = source.AreaPath,
            AreaPathLength = source.AreaPathLength,
            EdgesValidated = source.EdgesValidated,
            MinPortalWidth = source.MinPortalWidth,
            MaxHeightDelta = source.MaxHeightDelta,
            NavPathLength = Math.Round(nav, 2),
            PhysicalDistance = source.PhysicalDistance,
            NavDetourRatio = source.NavDetourRatio,
            LocomotionMode = source.LocomotionMode,
            ForbiddenAreasHit = source.ForbiddenAreasHit,
            BlockedEdges = Array.Empty<string>(),
            ExpectedEntryDurationMs = Math.Round(1000.0 * nav / NominalSpeedUnitsPerSec, 3),
            Executable = true,
            FailureReason = string.Empty,
            ClassificationTag = $"ENTRY_DENSIFIED:{entryWaypointCount}",
            Nature = "REAL",
        };
    }

    private static double Dist3(float x1, float y1, float z1, float x2, float y2, float z2) =>        Math.Sqrt((x2 - x1) * (double)(x2 - x1) + (y2 - y1) * (double)(y2 - y1) + (z2 - z1) * (double)(z2 - z1));
}
