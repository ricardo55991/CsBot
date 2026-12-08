using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

/// <summary>
/// Resultado de certificacao de UM segmento entre dois waypoints consecutivos (Marco 2B.10.17.4 §B).
/// A certificacao valida todos os edges e portais do caminho de areas intermediario,
/// e nao apenas a adjacency direta entre a area inicial e a final (correcao obrigatoria 3).
/// </summary>
public sealed class SegmentCertificationResult
{
    public int SegmentIndex { get; init; }
    public string FromName { get; init; } = string.Empty;
    public string ToName { get; init; } = string.Empty;
    public float[] From { get; init; } = Array.Empty<float>();
    public float[] To { get; init; } = Array.Empty<float>();
    public int FromArea { get; init; }
    public int ToArea { get; init; }
    public bool BothProjected { get; init; }
    public int AreaPathLength { get; init; }
    public int EdgesValidated { get; init; }
    public bool AllEdgesAdjacent { get; init; }
    public bool AdjacencyOrPortalValid { get; init; }
    public double MinPortalWidth { get; init; } = -1.0;
    public double MaxHeightDelta { get; init; } = double.NaN;
    public double NavPathLength { get; init; } = -1.0;
    public double PhysicalDistance { get; init; } = -1.0;
    public string LocomotionMode { get; init; } = string.Empty;
    public bool LocomotionModeSupported { get; init; }
    public bool IsFinalSegment { get; init; }
    public bool TargetOnWalkableNavMesh { get; init; }
    public bool Certified { get; init; }
    public string FailureReason { get; init; } = string.Empty;
    public string[] EdgeFailures { get; init; } = Array.Empty<string>();
}

/// <summary>Relatorio agregado de certificacao de uma rota inteira.</summary>
public sealed class RouteCertificationReport
{
    public string TargetSpotId { get; init; } = string.Empty;
    public string RouteId { get; init; } = string.Empty;
    public int WaypointCount { get; init; }
    public IReadOnlyList<SegmentCertificationResult> Segments { get; init; } = Array.Empty<SegmentCertificationResult>();
    public bool AllCertified { get; init; }
    public string FirstFailure { get; init; } = string.Empty;
    public bool FinalSegmentCertified { get; init; }

    public string[] FailureReasons => Segments
        .Where(s => !s.Certified)
        .Select(s => s.FailureReason)
        .Where(r => !string.IsNullOrWhiteSpace(r))
        .Distinct()
        .ToArray();
}

/// <summary>
/// Certificacao executavel por segmento (Marco 2B.10.17.4 §B).
/// Substitui a nocao fraca de "spot/rota allowlisted" como prova de executabilidade.
/// Somente leitura: nao altera NavMesh, rotas historicas, ONNX, dataset ou as 53 classes.
/// </summary>
public static class PositioningV3SegmentCertifier
{
    public const float WaypointSnapUnits = 120f;
    public const double MaxHeightDeltaPerEdge = 96.0;
    public const double MinPortalWidthUnits = 24.0;

    public static readonly IReadOnlySet<string> SupportedLocomotionModes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "FLAT_PORTAL",
        "SITE_ENTRY",
        "DOORWAY",
        "NARROW_PASSAGE",
        "RAMP",
        "STEP_UP",
        "STEP_DOWN",
    };

    public static bool IsLocomotionModeSupported(string mode) =>
        string.IsNullOrWhiteSpace(mode) || SupportedLocomotionModes.Contains(mode);

    public static RouteCertificationReport CertifyRoute(
        string targetSpotId,
        IReadOnlyList<RouteWaypoint> waypoints,
        NavMeshGraph? navMesh,
        IReadOnlySet<int>? forbiddenAreas,
        string routeId = "",
        string locomotionMode = "SITE_ENTRY",
        IReadOnlyList<RouteTransitionWaypoint>? transitionWaypoints = null)
    {
        if (waypoints == null || waypoints.Count < 2)
        {
            return new RouteCertificationReport
            {
                TargetSpotId = targetSpotId,
                RouteId = routeId,
                WaypointCount = waypoints?.Count ?? 0,
                AllCertified = false,
                FinalSegmentCertified = false,
                FirstFailure = "INSUFFICIENT_WAYPOINTS",
            };
        }

        var segments = new List<SegmentCertificationResult>(waypoints.Count - 1);
        for (int i = 0; i < waypoints.Count - 1; i++)
        {
            var a = waypoints[i];
            var b = waypoints[i + 1];
            bool isFinal = i == waypoints.Count - 2;
            string segMode = locomotionMode;
            if (transitionWaypoints != null && i + 1 < transitionWaypoints.Count)
            {
                var t1 = transitionWaypoints[i].TransitionType;
                var t2 = transitionWaypoints[i + 1].TransitionType;
                if (t1 is TransitionWaypointType.STEP_UP or TransitionWaypointType.VENT_ENTRY or TransitionWaypointType.VENT_EXIT
                    || t2 is TransitionWaypointType.STEP_UP or TransitionWaypointType.VENT_ENTRY or TransitionWaypointType.VENT_EXIT)
                {
                    segMode = "STEP_UP";
                }
            }
            segments.Add(CertifySegment(
                i,
                a.Name, new[] { a.X, a.Y, a.Z },
                b.Name, new[] { b.X, b.Y, b.Z },
                navMesh, forbiddenAreas, isFinal, segMode));
        }

        var firstFailure = segments.FirstOrDefault(s => !s.Certified);
        return new RouteCertificationReport
        {
            TargetSpotId = targetSpotId,
            RouteId = routeId,
            WaypointCount = waypoints.Count,
            Segments = segments,
            AllCertified = segments.All(s => s.Certified),
            FinalSegmentCertified = segments.Count > 0 && segments[^1].Certified,
            FirstFailure = firstFailure == null
                ? string.Empty
                : $"{firstFailure.FromName}->{firstFailure.ToName}:{firstFailure.FailureReason}",
        };
    }

    public static SegmentCertificationResult CertifySegment(
        int segmentIndex,
        string fromName,
        float[] from,
        string toName,
        float[] to,
        NavMeshGraph? navMesh,
        IReadOnlySet<int>? forbiddenAreas,
        bool isFinalSegment,
        string locomotionMode)
    {
        bool modeSupported = IsLocomotionModeSupported(locomotionMode);
        double physical = Distance(from, to);

        SegmentCertificationResult Fail(string reason, params string[] edgeFailures) => new()
        {
            SegmentIndex = segmentIndex,
            FromName = fromName,
            ToName = toName,
            From = from,
            To = to,
            BothProjected = false,
            LocomotionMode = locomotionMode,
            LocomotionModeSupported = modeSupported,
            IsFinalSegment = isFinalSegment,
            PhysicalDistance = Math.Round(physical, 2),
            Certified = false,
            FailureReason = reason,
            EdgeFailures = edgeFailures,
        };

        if (from == null || to == null || from.Length < 3 || to.Length < 3)
        {
            return Fail("INVALID_COORDINATES");
        }
        if (from.Any(float.IsNaN) || to.Any(float.IsNaN))
        {
            return Fail("NAN_COORDINATE");
        }
        if (!modeSupported)
        {
            return Fail($"LOCOMOTION_MODE_UNSUPPORTED:{locomotionMode}");
        }
        if (navMesh == null)
        {
            return Fail("NAVMESH_UNAVAILABLE");
        }

        var pFrom = navMesh.ProjectPoint(from[0], from[1], from[2], WaypointSnapUnits);
        var pTo = navMesh.ProjectPoint(to[0], to[1], to[2], WaypointSnapUnits);
        bool bothProjected = pFrom.AreaId > 0 && pTo.AreaId > 0 && pFrom.WithinMaxSnap && pTo.WithinMaxSnap;
        if (!bothProjected)
        {
            return new SegmentCertificationResult
            {
                SegmentIndex = segmentIndex,
                FromName = fromName,
                ToName = toName,
                From = from,
                To = to,
                FromArea = pFrom.AreaId,
                ToArea = pTo.AreaId,
                BothProjected = false,
                LocomotionMode = locomotionMode,
                LocomotionModeSupported = modeSupported,
                IsFinalSegment = isFinalSegment,
                PhysicalDistance = Math.Round(physical, 2),
                Certified = false,
                FailureReason = $"WAYPOINT_NOT_PROJECTABLE:{fromName}->{toName}",
            };
        }

        bool targetWalkable = isFinalSegment
            ? (pTo.AreaId > 0 && pTo.WithinMaxSnap)
            : true;

        // Mesma area: sem edges a validar.
        if (pFrom.AreaId == pTo.AreaId)
        {
            double dzSame = Math.Abs(from[2] - to[2]);
            bool okSame = dzSame <= MaxHeightDeltaPerEdge && targetWalkable;
            return new SegmentCertificationResult
            {
                SegmentIndex = segmentIndex,
                FromName = fromName,
                ToName = toName,
                From = from,
                To = to,
                FromArea = pFrom.AreaId,
                ToArea = pTo.AreaId,
                BothProjected = true,
                AreaPathLength = 1,
                EdgesValidated = 0,
                AllEdgesAdjacent = true,
                AdjacencyOrPortalValid = true,
                MinPortalWidth = -1.0,
                MaxHeightDelta = Math.Round(dzSame, 2),
                NavPathLength = Math.Round(physical, 2),
                PhysicalDistance = Math.Round(physical, 2),
                LocomotionMode = locomotionMode,
                LocomotionModeSupported = modeSupported,
                IsFinalSegment = isFinalSegment,
                TargetOnWalkableNavMesh = targetWalkable,
                Certified = okSame,
                FailureReason = okSame ? string.Empty : "INVALID_HEIGHT_DELTA",
            };
        }

        bool allowSpecial = NavMeshGraph.IsSpecialAscendingLocomotionMode(locomotionMode);
        var (connected, pathLength, areaPath) = navMesh.FindShortestAreaPath(
            pFrom.AreaId, pTo.AreaId, forbiddenAreas, double.PositiveInfinity, 0.0, allowSpecial);
        if (!connected || areaPath == null || areaPath.Length < 2)
        {
            return new SegmentCertificationResult
            {
                SegmentIndex = segmentIndex,
                FromName = fromName,
                ToName = toName,
                From = from,
                To = to,
                FromArea = pFrom.AreaId,
                ToArea = pTo.AreaId,
                BothProjected = true,
                AreaPathLength = areaPath?.Length ?? 0,
                AdjacencyOrPortalValid = false,
                NavPathLength = -1.0,
                PhysicalDistance = Math.Round(physical, 2),
                LocomotionMode = locomotionMode,
                LocomotionModeSupported = modeSupported,
                IsFinalSegment = isFinalSegment,
                TargetOnWalkableNavMesh = targetWalkable,
                Certified = false,
                FailureReason = "FINAL_SEGMENT_NO_NAVMESH_PATH",
            };
        }

        // Correcao 3: valida TODOS os edges/portais do caminho intermediario.
        var edgeFailures = new List<string>();
        double minPortalWidth = double.MaxValue;
        double maxHeightDelta = 0.0;
        double summedEdgeLength = 0.0;
        int edgesOk = 0;

        for (int i = 1; i < areaPath.Length; i++)
        {
            int a = areaPath[i - 1];
            int b = areaPath[i];
            var (edgeConnected, edgeLength, edgePath) = navMesh.FindShortestAreaPath(
                a, b, forbiddenAreas, double.PositiveInfinity, 0.0, allowSpecial);
            if (!edgeConnected || edgePath == null || edgePath.Length != 2)
            {
                edgeFailures.Add($"MISSING_ADJACENCY:{a}->{b}");
                continue;
            }
            if (!navMesh.TryGetAreaView(a, out var va) || !navMesh.TryGetAreaView(b, out var vb))
            {
                edgeFailures.Add($"AREA_UNKNOWN:{a}->{b}");
                continue;
            }
            var dirEval = navMesh.EvaluateDirectedEdgeTraversability(
                a, b, allowExplicitSpecialTransition: NavMeshGraph.IsSpecialAscendingLocomotionMode(locomotionMode));
            if (dirEval.Status == DirectedEdgeTraversabilityStatus.UnclimbableDisjointLedgeUp)
            {
                edgeFailures.Add($"UNCLIMBABLE_DISJOINT_LEDGE_UP:{a}->{b}:{dirEval.BoundaryStepUpZ:F1}");
                continue;
            }
            double dz = Math.Abs(vb.Cz - va.Cz);
            if (dz > maxHeightDelta) maxHeightDelta = dz;
            if (dz > MaxHeightDeltaPerEdge)
            {
                edgeFailures.Add($"INVALID_HEIGHT_DELTA:{a}->{b}:{dz:F1}");
                continue;
            }
            double width = navMesh.GetPortalWidth(a, b);
            if (width >= 0.0 && width < minPortalWidth) minPortalWidth = width;
            if (width >= 0.0 && width < MinPortalWidthUnits)
            {
                edgeFailures.Add($"INVALID_PORTAL_WIDTH:{a}->{b}:{width:F1}");
                continue;
            }
            summedEdgeLength += edgeLength;
            edgesOk++;
        }

        bool pathLengthConsistent = Math.Abs(summedEdgeLength - pathLength) <= Math.Max(8.0, 0.03 * Math.Max(1.0, pathLength));
        if (!pathLengthConsistent)
        {
            edgeFailures.Add($"PATH_LENGTH_MISMATCH:sum={summedEdgeLength:F1}:reported={pathLength:F1}");
        }

        bool allEdgesAdjacent = edgeFailures.Count == 0;
        bool certified = allEdgesAdjacent && targetWalkable && modeSupported;

        string failure = certified
            ? string.Empty
            : (edgeFailures.Count > 0
                ? edgeFailures[0].Split(':')[0]
                : (!targetWalkable ? "TARGET_NOT_WALKABLE" : "LOCOMOTION_MODE_UNSUPPORTED"));

        return new SegmentCertificationResult
        {
            SegmentIndex = segmentIndex,
            FromName = fromName,
            ToName = toName,
            From = from,
            To = to,
            FromArea = pFrom.AreaId,
            ToArea = pTo.AreaId,
            BothProjected = true,
            AreaPathLength = areaPath.Length,
            EdgesValidated = edgesOk,
            AllEdgesAdjacent = allEdgesAdjacent,
            AdjacencyOrPortalValid = edgesOk == areaPath.Length - 1,
            MinPortalWidth = minPortalWidth == double.MaxValue ? -1.0 : Math.Round(minPortalWidth, 2),
            MaxHeightDelta = Math.Round(maxHeightDelta, 2),
            NavPathLength = Math.Round(pathLength, 2),
            PhysicalDistance = Math.Round(physical, 2),
            LocomotionMode = locomotionMode,
            LocomotionModeSupported = modeSupported,
            IsFinalSegment = isFinalSegment,
            TargetOnWalkableNavMesh = targetWalkable,
            Certified = certified,
            FailureReason = failure,
            EdgeFailures = edgeFailures.ToArray(),
        };
    }

    private static double Distance(float[] a, float[] b)
    {
        double dx = b[0] - a[0];
        double dy = b[1] - a[1];
        double dz = b[2] - a[2];
        return Math.Sqrt(dx * dx + dy * dy + dz * dz);
    }
}
