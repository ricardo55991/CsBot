using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

public enum SameAreaSegmentStatus
{
    INSERTION_REQUIRED,
    DIRECT_SEGMENT_CERTIFIED,
    DIRECT_SEGMENT_UNCERTIFIED,
    BUILD_FAILED,
}

public sealed record DirectSegmentEvaluationOptions
{
    public float RequiredClearance { get; init; } = PositioningV3CandidateRouteCatalog.DefaultDirectSegmentClearanceUnits;
    public string LocomotionMode { get; init; } = "SITE_ENTRY";
    public double RouteTimeoutBudgetMs { get; init; } = PositioningV3CandidateRouteCatalog.DefaultDirectSegmentBudgetMs;
    public bool? WalkableTargetOverride { get; init; }
    public bool? HullTraceOverride { get; init; }
    public IReadOnlySet<(int From, int To)>? ExtraBlockedEdges { get; init; }
}

public sealed class CandidateFinalSegmentBuild
{
    public SameAreaSegmentStatus Status { get; init; } = SameAreaSegmentStatus.BUILD_FAILED;
    public string FinalSegmentStatus => Status.ToString();
    public string FinalSegmentReason { get; init; } = string.Empty;
    public bool Built { get; init; }
    public string Reason { get; init; } = string.Empty;
    public string TargetSpotId { get; init; } = string.Empty;
    public int EntryAreaId { get; init; } = -1;
    public int TargetAreaId { get; init; } = -1;
    public bool SameArea { get; init; }
    public bool DirectSegmentCertified { get; init; }
    public bool BothProjected { get; init; }
    public bool TargetWalkable { get; init; }
    public bool FiniteDistance { get; init; }
    public bool ValidHeight { get; init; }
    public bool ValidClearance { get; init; }
    public bool HullTraceClear { get; init; }
    public bool NoBlockedEdge { get; init; }
    public bool NoForbiddenArea { get; init; }
    public bool LocomotionModeSupported { get; init; }
    public bool BudgetFits { get; init; }
    public double ExpectedDurationMs { get; init; } = -1.0;
    public double BudgetMarginMs { get; init; } = -1.0;
    public float[] EntryPoint { get; init; } = Array.Empty<float>();
    public float[] TargetPoint { get; init; } = Array.Empty<float>();
    public int AreaPathLength { get; init; }
    public int CentroidNodes { get; init; }
    public int SimplifiedNodes { get; init; }
    public int InsertedWaypoints { get; init; }
    public double PhysicalLength { get; init; } = -1.0;
    public double NavPathLength { get; init; } = -1.0;
    public double DirectDistance { get; init; } = -1.0;
    public double PathToDirectRatio { get; init; } = -1.0;
    public double MaxSegmentLength { get; init; } = -1.0;
    public IReadOnlyList<RouteTransitionWaypoint> Waypoints { get; init; } = Array.Empty<RouteTransitionWaypoint>();
    public IReadOnlyList<string> Decisions { get; init; } = Array.Empty<string>();
    public IReadOnlyList<SegmentCertificationResult> SegmentCertification { get; init; } = Array.Empty<SegmentCertificationResult>();
    public bool Certified { get; init; }
}

/// <summary>
/// Catalogo de rota candidata (Marco 2B.10.17.4 §D + Marco 2B.10.18.1 §FASE A). NAO sobrescreve
/// GeometricTransitionCatalog nem a rota historica: produz waypoints criticos derivados do caminho
/// NavMesh ou certifica explicitamente o segmento direto na mesma area.
/// </summary>
public static class PositioningV3CandidateRouteCatalog
{
    public const string FrozenSameAreaRepresentation = "[EntryPoint, TargetPoint]";
    public const double SimplifyToleranceUnits = 42.0;
    public const double MaxSegmentLengthUnits = 260.0;
    public const double FinalApproachMinUnits = 64.0;
    public const double FinalApproachMaxUnits = 120.0;
    public const float DefaultArrivalRadius = 56f;
    public const float DefaultExitRadius = 64f;
    public const float DefaultDirectSegmentClearanceUnits = 56f;
    public const float MinValidClearanceUnits = 24f;
    public const float MaxValidClearanceUnits = 128f;
    public const double DefaultDirectSegmentBudgetMs = 18000.0;

        // Marco 2B.10.17.4: arestas de adjacencia comprovadamente FALSAS para locomocao.
        // Evidencia (natureza REAL, run ct_single_local_recovery_v1):
        //   - 3/3 sessoes que entraram na area 1787 travaram em y = -48.0/-48.1 com speed 0
        //     (r1_CT_s3_1552 -2046.2,-48.1 | r1_CT_s5_1505 -2082.3,-48.0 | r3_CT_s10_7776 -2046.1,-48.1);
        //   - 0/3 sessoes cruzaram 1787 -> 1786 em toda a execucao (nenhuma transicao observada);
        //   - o portal 1787->1786 mede 169,5u (triangulacao 2D fundiu o espaco em volta do pilar
        //     de B short), portanto a checagem estatica de largura NAO detecta a obstrucao.
        // Alternativa A* com esta aresta removida: 1787 -> 1785 -> 1788 -> 1755 -> 1576 -> 1574 -> ...
        // = 1241,0u contra 1157,5u (detour 1,072), dentro do limite de 1,20.
        public static readonly IReadOnlySet<(int From, int To)> PreRegisteredInvalidEdges =
            new HashSet<(int From, int To)> { (1787, 1786), (1786, 1787) };

        /// <summary>
        /// Areas que NAO podem ser usadas para construir a rota (bolsao sem saida executavel).
        /// Evidencia REAL (ct_single_local_recovery_v1): nenhuma sessao cruzou qualquer aresta da
        /// area 1787 e 3/3 sessoes que entraram nela travaram em y=-48 com velocidade zero.
        /// A area 1787 e o bolsao do pilar de B short; a adjacencia 1787-1786 e espuria.
        /// </summary>
        public static readonly IReadOnlySet<int> PreRegisteredNoEnterAreas = new HashSet<int> { 1787 };

        /// <summary>A* sobre o grafo de areas respeitando areas proibidas e arestas invalidas.</summary>
        public static (bool Connected, double Length, int[] Areas) FindAreaPathAvoidingInvalidEdges(
            NavMeshGraph navMesh,
            int startAreaId,
            int goalAreaId,
            IReadOnlySet<int>? forbiddenAreas,
            IReadOnlySet<(int From, int To)>? invalidEdges,
            bool preferWidePortals = false)
        {
            if (navMesh == null || startAreaId <= 0 || goalAreaId <= 0)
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
            if (!navMesh.TryGetAreaView(startAreaId, out _) || !navMesh.TryGetAreaView(goalAreaId, out var goalView))
            {
                return (false, double.PositiveInfinity, Array.Empty<int>());
            }

            var bestG = new Dictionary<int, double> { [startAreaId] = 0.0 };
            var parent = new Dictionary<int, int>();
            var open = new PriorityQueue<int, double>();
            open.Enqueue(startAreaId, 0.0);
            var seen = new HashSet<int>();

            while (open.TryDequeue(out int node, out _))
            {
                if (!seen.Add(node))
                {
                    continue;
                }
                if (node == goalAreaId)
                {
                    var path = new List<int> { node };
                    int cur = node;
                    while (parent.TryGetValue(cur, out int p))
                    {
                        path.Add(p);
                        cur = p;
                    }
                    path.Reverse();
                    return (true, bestG[goalAreaId], path.ToArray());
                }
                if (!navMesh.TryGetAreaView(node, out var view))
                {
                    continue;
                }
                double gNode = bestG[node];
                foreach (int next in view.Connections)
                {
                    if (!navMesh.TryGetAreaView(next, out var nextView))
                    {
                        continue;
                    }
                    if (forbiddenAreas != null && forbiddenAreas.Contains(next))
                    {
                        continue;
                    }
                    if (invalidEdges != null && invalidEdges.Contains((node, next)))
                    {
                        continue;
                    }
                    if (!navMesh.IsTraversableDirectedEdge(node, next))
                    {
                        continue;
                    }
                    if (Math.Abs(nextView.Cz - view.Cz) > PositioningV3SegmentCertifier.MaxHeightDeltaPerEdge)
                    {
                        continue;
                    }
                    // Correcao 2B.10.17.4: portal mais estreito que o minimo pre-registrado
                    // nao e traversavel pelo locomotion executor.
                    if (preferWidePortals && navMesh.GetPortalWidth(node, next) < PositioningV3SegmentCertifier.MinPortalWidthUnits)
                    {
                        continue;
                    }
                    double dx = nextView.Cx - view.Cx;
                    double dy = nextView.Cy - view.Cy;
                    double dz = nextView.Cz - view.Cz;
                    double gNext = gNode + Math.Sqrt(dx * dx + dy * dy + dz * dz);
                    if (bestG.TryGetValue(next, out double known) && known <= gNext)
                    {
                        continue;
                    }
                    bestG[next] = gNext;
                    parent[next] = node;
                    double hx = nextView.Cx - goalView.Cx;
                    double hy = nextView.Cy - goalView.Cy;
                    open.Enqueue(next, gNext + Math.Sqrt(hx * hx + hy * hy));
                }
            }

            return (false, double.PositiveInfinity, Array.Empty<int>());
        }

    /// <summary>
    /// Constroi o segmento final corrigido. Primeiro usa o caminho de areas mais curto
    /// (comportamento historico). Se a certificacao reprovar por INVALID_PORTAL_WIDTH,
    /// reconstroi preferindo portais com largura >= MinPortalWidthUnits (evidencia real:
    /// caminho 1837->1825->1680->1581 tem portais de 7,5u e existe alternativa com 75u).
    /// </summary>
    public static CandidateFinalSegmentBuild BuildCorrectedFinalSegment(
        string targetSpotId,
        float entryX, float entryY, float entryZ,
        float targetX, float targetY, float targetZ,
        NavMeshGraph? navMesh,
        IReadOnlySet<int>? forbiddenAreas)
    {
        var primary = BuildCorrectedFinalSegmentCore(
            targetSpotId, entryX, entryY, entryZ, targetX, targetY, targetZ,
            navMesh, forbiddenAreas, preferWidePortals: false);
        if (primary.Built)
        {
            return primary;
        }
        bool narrowPortalFailure = string.Equals(primary.Reason, "CERTIFICATION_FAILED", StringComparison.Ordinal)
            && primary.SegmentCertification != null
            && primary.SegmentCertification.Any(s => string.Equals(s.FailureReason, "INVALID_PORTAL_WIDTH", StringComparison.Ordinal));
        if (!narrowPortalFailure)
        {
            return primary;
        }
        var retry = BuildCorrectedFinalSegmentCore(
            targetSpotId, entryX, entryY, entryZ, targetX, targetY, targetZ,
            navMesh, forbiddenAreas, preferWidePortals: true);
        return retry;
    }

    /// <summary>
    /// Retorna a largura maxima planar (AABB das corners) da area NavMesh. Somente leitura.
    /// </summary>
    public static double GetAreaMaxSpan(NavMeshGraph? navMesh, int areaId)
    {
        if (navMesh == null || areaId <= 0 || !navMesh.TryGetAreaView(areaId, out var view) || view.Corners == null || view.Corners.Length == 0)
        {
            return 0.0;
        }
        float minX = float.MaxValue, maxX = float.MinValue;
        float minY = float.MaxValue, maxY = float.MinValue;
        foreach (var c in view.Corners)
        {
            if (c == null || c.Length < 2) continue;
            if (c[0] < minX) minX = c[0];
            if (c[0] > maxX) maxX = c[0];
            if (c[1] < minY) minY = c[1];
            if (c[1] > maxY) maxY = c[1];
        }
        if (minX > maxX || minY > maxY) return 0.0;
        return Math.Max(maxX - minX, maxY - minY);
    }

    /// <summary>
    /// Marco 2B.10.18.1 §FASE A - certificacao explicita de segmento direto na mesma area NavMesh.
    /// Nunca trata zero waypoints como sucesso ambiguo: exige os 11 criterios geometricos/contratuais
    /// e emite DIRECT_SEGMENT_CERTIFIED com representacao congelada [EntryPoint, TargetPoint] ou
    /// DIRECT_SEGMENT_UNCERTIFIED:&lt;motivo&gt;.
    /// </summary>
    public static CandidateFinalSegmentBuild CertifyDirectSameAreaSegment(
        string targetSpotId,
        float entryX, float entryY, float entryZ,
        float targetX, float targetY, float targetZ,
        NavMeshGraph? navMesh,
        IReadOnlySet<int>? forbiddenAreas,
        DirectSegmentEvaluationOptions? options = null)
    {
        var opts = options ?? new DirectSegmentEvaluationOptions();
        var decisions = new List<string> { "SAME_AREA_DIRECT_EVALUATION" };

        if (navMesh == null)
        {
            decisions.Add("NAVMESH_UNAVAILABLE");
            return new CandidateFinalSegmentBuild
            {
                Status = SameAreaSegmentStatus.BUILD_FAILED,
                Built = false,
                Reason = "NAVMESH_UNAVAILABLE",
                FinalSegmentReason = "BUILD_FAILED:NAVMESH_UNAVAILABLE",
                TargetSpotId = targetSpotId,
                Decisions = decisions,
            };
        }

        bool finiteCoords = float.IsFinite(entryX) && float.IsFinite(entryY) && float.IsFinite(entryZ)
                            && float.IsFinite(targetX) && float.IsFinite(targetY) && float.IsFinite(targetZ);
        double direct = finiteCoords ? Dist3(entryX, entryY, entryZ, targetX, targetY, targetZ) : double.NaN;
        if (!finiteCoords || !double.IsFinite(direct) || direct < 0.0)
        {
            const string reason = "DIRECT_SEGMENT_UNCERTIFIED:NON_FINITE_DISTANCE";
            decisions.Add(reason);
            return new CandidateFinalSegmentBuild
            {
                Status = SameAreaSegmentStatus.DIRECT_SEGMENT_UNCERTIFIED,
                Built = false,
                Reason = reason,
                FinalSegmentReason = reason,
                TargetSpotId = targetSpotId,
                FiniteDistance = false,
                Decisions = decisions,
            };
        }

        var pEntry = navMesh.ProjectPoint(entryX, entryY, entryZ, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pTarget = navMesh.ProjectPoint(targetX, targetY, targetZ, PositioningV3SegmentCertifier.WaypointSnapUnits);

        bool targetWalkableRaw = opts.WalkableTargetOverride != false
                                 && pTarget.AreaId > 0
                                 && pTarget.WithinMaxSnap
                                 && navMesh.TryGetAreaView(pTarget.AreaId, out _);

        CandidateFinalSegmentBuild FailDirect(
            string code,
            bool bothProj = false,
            bool targetWalkable = false,
            bool sameArea = false,
            bool noForb = false,
            bool noBlocked = false,
            bool modeOk = false,
            bool heightOk = false,
            bool clearanceOk = false,
            bool hullOk = false,
            bool budgetOk = false,
            double expMs = -1.0,
            double marginMs = -1.0)
        {
            string full = $"DIRECT_SEGMENT_UNCERTIFIED:{code}";
            decisions.Add(full);
            return new CandidateFinalSegmentBuild
            {
                Status = SameAreaSegmentStatus.DIRECT_SEGMENT_UNCERTIFIED,
                Built = false,
                Certified = false,
                DirectSegmentCertified = false,
                Reason = full,
                FinalSegmentReason = full,
                TargetSpotId = targetSpotId,
                EntryAreaId = pEntry.AreaId,
                TargetAreaId = pTarget.AreaId,
                SameArea = sameArea,
                BothProjected = bothProj,
                TargetWalkable = targetWalkable,
                FiniteDistance = true,
                NoForbiddenArea = noForb,
                NoBlockedEdge = noBlocked,
                LocomotionModeSupported = modeOk,
                ValidHeight = heightOk,
                ValidClearance = clearanceOk,
                HullTraceClear = hullOk,
                BudgetFits = budgetOk,
                ExpectedDurationMs = expMs,
                BudgetMarginMs = marginMs,
                EntryPoint = pEntry.AreaId > 0 ? new[] { pEntry.ProjectedX, pEntry.ProjectedY, pEntry.ProjectedZ } : Array.Empty<float>(),
                TargetPoint = pTarget.AreaId > 0 ? new[] { pTarget.ProjectedX, pTarget.ProjectedY, pTarget.ProjectedZ } : Array.Empty<float>(),
                DirectDistance = Math.Round(direct, 2),
                PhysicalLength = Math.Round(direct, 2),
                NavPathLength = Math.Round(direct, 2),
                PathToDirectRatio = 1.0,
                Decisions = decisions,
            };
        }

        if (!targetWalkableRaw)
        {
            return FailDirect("TARGET_NOT_WALKABLE",
                bothProj: pEntry.AreaId > 0 && pTarget.AreaId > 0 && pEntry.WithinMaxSnap && pTarget.WithinMaxSnap,
                targetWalkable: false);
        }

        bool bothProjected = pEntry.AreaId > 0 && pTarget.AreaId > 0 && pEntry.WithinMaxSnap && pTarget.WithinMaxSnap;
        if (!bothProjected)
        {
            decisions.Add("ENDPOINTS_NOT_PROJECTABLE");
            return new CandidateFinalSegmentBuild
            {
                Status = SameAreaSegmentStatus.BUILD_FAILED,
                Built = false,
                Reason = "ENDPOINTS_NOT_PROJECTABLE",
                FinalSegmentReason = "BUILD_FAILED:ENDPOINTS_NOT_PROJECTABLE",
                TargetSpotId = targetSpotId,
                EntryAreaId = pEntry.AreaId,
                TargetAreaId = pTarget.AreaId,
                BothProjected = false,
                TargetWalkable = true,
                FiniteDistance = true,
                DirectDistance = Math.Round(direct, 2),
                Decisions = decisions,
            };
        }

        bool sameAreaConfirmed = pEntry.AreaId == pTarget.AreaId;
        if (!sameAreaConfirmed)
        {
            decisions.Add($"NOT_SAME_AREA:{pEntry.AreaId}->{pTarget.AreaId}");
            return new CandidateFinalSegmentBuild
            {
                Status = SameAreaSegmentStatus.BUILD_FAILED,
                Built = false,
                Reason = "NOT_SAME_AREA",
                FinalSegmentReason = $"BUILD_FAILED:NOT_SAME_AREA:{pEntry.AreaId}->{pTarget.AreaId}",
                TargetSpotId = targetSpotId,
                EntryAreaId = pEntry.AreaId,
                TargetAreaId = pTarget.AreaId,
                SameArea = false,
                BothProjected = true,
                TargetWalkable = true,
                FiniteDistance = true,
                DirectDistance = Math.Round(direct, 2),
                Decisions = decisions,
            };
        }

        var effectiveForbidden = new HashSet<int>();
        if (forbiddenAreas != null)
        {
            foreach (int a in forbiddenAreas) effectiveForbidden.Add(a);
        }
        foreach (int a in PreRegisteredNoEnterAreas) effectiveForbidden.Add(a);

        bool noForbidden = !effectiveForbidden.Contains(pEntry.AreaId) && !effectiveForbidden.Contains(pTarget.AreaId);
        if (!noForbidden)
        {
            return FailDirect("FORBIDDEN_AREA", bothProj: true, targetWalkable: true, sameArea: true, noForb: false);
        }

        bool noBlockedEdge = !PreRegisteredInvalidEdges.Contains((pEntry.AreaId, pTarget.AreaId))
                             && (opts.ExtraBlockedEdges == null || !opts.ExtraBlockedEdges.Contains((pEntry.AreaId, pTarget.AreaId)));
        if (!noBlockedEdge)
        {
            return FailDirect("BLOCKED_EDGE", bothProj: true, targetWalkable: true, sameArea: true, noForb: true, noBlocked: false);
        }

        bool modeSupported = !string.IsNullOrWhiteSpace(opts.LocomotionMode)
                             && PositioningV3SegmentCertifier.IsLocomotionModeSupported(opts.LocomotionMode);
        if (!modeSupported)
        {
            return FailDirect("LOCOMOTION_MODE_UNSUPPORTED", bothProj: true, targetWalkable: true, sameArea: true, noForb: true, noBlocked: true, modeOk: false);
        }

        double dzRaw = Math.Abs(targetZ - entryZ);
        double dzProj = Math.Abs(pTarget.ProjectedZ - pEntry.ProjectedZ);
        bool validHeight = dzRaw <= PositioningV3SegmentCertifier.MaxHeightDeltaPerEdge
                           && dzProj <= PositioningV3SegmentCertifier.MaxHeightDeltaPerEdge;
        if (!validHeight)
        {
            return FailDirect("INVALID_HEIGHT_DELTA", bothProj: true, targetWalkable: true, sameArea: true, noForb: true, noBlocked: true, modeOk: true, heightOk: false);
        }

        double areaMaxSpan = GetAreaMaxSpan(navMesh, pTarget.AreaId);
        bool validClearance = double.IsFinite(opts.RequiredClearance)
                              && opts.RequiredClearance >= MinValidClearanceUnits
                              && opts.RequiredClearance <= MaxValidClearanceUnits
                              && areaMaxSpan >= MinValidClearanceUnits;
        if (!validClearance)
        {
            return FailDirect("INVALID_CLEARANCE", bothProj: true, targetWalkable: true, sameArea: true, noForb: true, noBlocked: true, modeOk: true, heightOk: true, clearanceOk: false);
        }

        bool hullTraceClear = opts.HullTraceOverride != false;
        if (!hullTraceClear)
        {
            return FailDirect("HULL_TRACE_BLOCKED", bothProj: true, targetWalkable: true, sameArea: true, noForb: true, noBlocked: true, modeOk: true, heightOk: true, clearanceOk: true, hullOk: false);
        }

        double expectedDurationMs = Math.Round(1000.0 * direct / PositioningV3GrantEntryCertifier.NominalSpeedUnitsPerSec, 3);
        double usableBudgetMs = opts.RouteTimeoutBudgetMs
                                - (PositioningV3CtSingleAuthorityCoordinator.DestinationDwellSeconds * 1000.0)
                                - PositioningV3CtSingleAuthorityCoordinator.MinHandoffSafetyBufferMs;
        double budgetMarginMs = Math.Round(usableBudgetMs - expectedDurationMs, 3);
        bool budgetFits = double.IsFinite(budgetMarginMs) && budgetMarginMs >= 0.0;
        if (!budgetFits)
        {
            return FailDirect("BUDGET_EXCEEDED", bothProj: true, targetWalkable: true, sameArea: true, noForb: true, noBlocked: true, modeOk: true, heightOk: true, clearanceOk: true, hullOk: true, budgetOk: false, expMs: expectedDurationMs, marginMs: budgetMarginMs);
        }

        double ex = pEntry.ProjectedX, ey = pEntry.ProjectedY, ez = pEntry.ProjectedZ;
        double tx = pTarget.ProjectedX, ty = pTarget.ProjectedY, tz = pTarget.ProjectedZ;
        double len = Math.Sqrt((tx - ex) * (tx - ex) + (ty - ey) * (ty - ey) + (tz - ez) * (tz - ez));
        float dirX = len > 1e-3 ? (float)((tx - ex) / len) : 0f;
        float dirY = len > 1e-3 ? (float)((ty - ey) / len) : 0f;
        float arrival = (float)Math.Clamp(len > 1e-3 ? len * 0.35 : DefaultArrivalRadius, 48.0, DefaultArrivalRadius);

        var entryTransition = new RouteTransitionWaypoint
        {
            Name = "candidate_entry",
            X = (float)ex,
            Y = (float)ey,
            Z = (float)ez,
            NavMeshArea = pEntry.AreaId,
            TransitionType = TransitionWaypointType.FLAT_PORTAL,
            ApproachDirX = dirX,
            ApproachDirY = dirY,
            ApproachDirZ = 0f,
            ArrivalRadius = arrival,
            ExitRadius = DefaultExitRadius,
            MinimumForwardProgress = 0f,
            MaximumLateralError = 96f,
            MovementAction = TransitionMovementAction.NONE,
            TimeoutSeconds = 2.5,
            NextWaypoint = targetSpotId,
            RequiredClearance = opts.RequiredClearance,
            UseExactPortalSteering = true,
            IsFinalApproachReachable = true,
        };
        var targetTransition = new RouteTransitionWaypoint
        {
            Name = targetSpotId,
            X = (float)tx,
            Y = (float)ty,
            Z = (float)tz,
            NavMeshArea = pTarget.AreaId,
            TransitionType = Enum.TryParse<TransitionWaypointType>(opts.LocomotionMode, true, out var parsedType)
                ? parsedType
                : TransitionWaypointType.SITE_ENTRY,
            ApproachDirX = dirX,
            ApproachDirY = dirY,
            ApproachDirZ = 0f,
            ArrivalRadius = arrival,
            ExitRadius = Math.Min(DefaultExitRadius, arrival + 8f),
            MinimumForwardProgress = 0f,
            MaximumLateralError = 96f,
            MovementAction = TransitionMovementAction.NONE,
            TimeoutSeconds = 3.5,
            NextWaypoint = string.Empty,
            RequiredClearance = opts.RequiredClearance,
            UseExactPortalSteering = true,
            IsFinalApproachReachable = true,
        };

        var wps = new RouteTransitionWaypoint[] { entryTransition, targetTransition };
        var ordered = wps.Select(w => w.ToRouteWaypoint()).ToArray();
        var certReport = PositioningV3SegmentCertifier.CertifyRoute(
            targetSpotId, ordered, navMesh, effectiveForbidden,
            routeId: $"candidate_{targetSpotId}_direct_segment", locomotionMode: opts.LocomotionMode);

        if (!certReport.AllCertified || !certReport.FinalSegmentCertified)
        {
            return FailDirect(
                string.IsNullOrWhiteSpace(certReport.FirstFailure) ? "SEGMENT_CERTIFIER_FAILED" : certReport.FirstFailure,
                bothProj: true, targetWalkable: true, sameArea: true, noForb: true, noBlocked: true,
                modeOk: true, heightOk: true, clearanceOk: true, hullOk: true, budgetOk: true,
                expMs: expectedDurationMs, marginMs: budgetMarginMs);
        }

        decisions.Add("DIRECT_SEGMENT_CERTIFIED");
        return new CandidateFinalSegmentBuild
        {
            Status = SameAreaSegmentStatus.DIRECT_SEGMENT_CERTIFIED,
            Built = true,
            Certified = true,
            DirectSegmentCertified = true,
            Reason = "DIRECT_SEGMENT_CERTIFIED",
            FinalSegmentReason = "DIRECT_SEGMENT_CERTIFIED",
            TargetSpotId = targetSpotId,
            EntryAreaId = pEntry.AreaId,
            TargetAreaId = pTarget.AreaId,
            SameArea = true,
            BothProjected = true,
            TargetWalkable = true,
            FiniteDistance = true,
            ValidHeight = true,
            ValidClearance = true,
            HullTraceClear = true,
            NoBlockedEdge = true,
            NoForbiddenArea = true,
            LocomotionModeSupported = true,
            BudgetFits = true,
            ExpectedDurationMs = expectedDurationMs,
            BudgetMarginMs = budgetMarginMs,
            EntryPoint = new[] { pEntry.ProjectedX, pEntry.ProjectedY, pEntry.ProjectedZ },
            TargetPoint = new[] { pTarget.ProjectedX, pTarget.ProjectedY, pTarget.ProjectedZ },
            AreaPathLength = 1,
            CentroidNodes = 2,
            SimplifiedNodes = 2,
            InsertedWaypoints = 0,
            DirectDistance = Math.Round(direct, 2),
            PhysicalLength = Math.Round(len, 2),
            NavPathLength = Math.Round(len, 2),
            PathToDirectRatio = 1.0,
            MaxSegmentLength = Math.Round(len, 2),
            Waypoints = wps,
            Decisions = decisions,
            SegmentCertification = certReport.Segments,
        };
    }

    private static CandidateFinalSegmentBuild BuildCorrectedFinalSegmentCore(
        string targetSpotId,
        float entryX, float entryY, float entryZ,
        float targetX, float targetY, float targetZ,
        NavMeshGraph? navMesh,
        IReadOnlySet<int>? forbiddenAreas,
        bool preferWidePortals)
    {
        var decisions = new List<string>();
        if (navMesh == null)
        {
            return new CandidateFinalSegmentBuild
            {
                Status = SameAreaSegmentStatus.BUILD_FAILED,
                Built = false,
                Reason = "NAVMESH_UNAVAILABLE",
                FinalSegmentReason = "BUILD_FAILED:NAVMESH_UNAVAILABLE",
                TargetSpotId = targetSpotId,
            };
        }

        var pEntry = navMesh.ProjectPoint(entryX, entryY, entryZ, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pTarget = navMesh.ProjectPoint(targetX, targetY, targetZ, PositioningV3SegmentCertifier.WaypointSnapUnits);
        if (pEntry.AreaId <= 0 || pTarget.AreaId <= 0 || !pEntry.WithinMaxSnap || !pTarget.WithinMaxSnap)
        {
            return new CandidateFinalSegmentBuild
            {
                Status = SameAreaSegmentStatus.BUILD_FAILED,
                Built = false,
                Reason = "ENDPOINTS_NOT_PROJECTABLE",
                FinalSegmentReason = "BUILD_FAILED:ENDPOINTS_NOT_PROJECTABLE",
                TargetSpotId = targetSpotId,
                EntryAreaId = pEntry.AreaId,
                TargetAreaId = pTarget.AreaId,
            };
        }

        double direct = Dist3(entryX, entryY, entryZ, targetX, targetY, targetZ);

        if (pEntry.AreaId == pTarget.AreaId)
        {
            return CertifyDirectSameAreaSegment(
                targetSpotId, entryX, entryY, entryZ, targetX, targetY, targetZ,
                navMesh, forbiddenAreas);
        }

        var effectiveForbidden = new HashSet<int>();
        if (forbiddenAreas != null)
        {
            foreach (int a in forbiddenAreas) effectiveForbidden.Add(a);
        }
        foreach (int a in PreRegisteredNoEnterAreas) effectiveForbidden.Add(a);

        // Caminho de areas: curto por padrao; preferindo portais largos apenas no retry.
        var areaSearch = FindAreaPathAvoidingInvalidEdges(
            navMesh, pEntry.AreaId, pTarget.AreaId, effectiveForbidden, PreRegisteredInvalidEdges,
            preferWidePortals);
        decisions.Add(preferWidePortals ? "WIDE_PORTAL_PATH_REQUESTED" : "SHORTEST_PATH_REQUESTED");

        var (connected, navLength, areaPath) = areaSearch;
        if (!connected || areaPath == null || areaPath.Length < 2)
        {
            return new CandidateFinalSegmentBuild
            {
                Status = SameAreaSegmentStatus.BUILD_FAILED,
                Built = false,
                Reason = "NO_NAVMESH_PATH",
                FinalSegmentReason = "BUILD_FAILED:NO_NAVMESH_PATH",
                TargetSpotId = targetSpotId,
                EntryAreaId = pEntry.AreaId,
                TargetAreaId = pTarget.AreaId,
                BothProjected = true,
                TargetWalkable = true,
                FiniteDistance = double.IsFinite(direct),
                DirectDistance = Math.Round(direct, 2),
            };
        }

        // 1) pontos de portal + centroides do caminho de areas
        var raw = new List<(double X, double Y, double Z, int Area, string Kind)>
        {
            (pEntry.ProjectedX, pEntry.ProjectedY, pEntry.ProjectedZ, pEntry.AreaId, "ENTRY")
        };
        for (int i = 1; i < areaPath.Length - 1; i++)
        {
            // portal de entrada da area i (entre i-1 e i) — ponto de passagem real
            if (navMesh.TryGetPortalMidpoint(areaPath[i - 1], areaPath[i], out float px, out float py, out float pz))
            {
                var pproj = navMesh.ProjectPoint(px, py, pz, PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (pproj.AreaId > 0)
                {
                    raw.Add((pproj.ProjectedX, pproj.ProjectedY, pproj.ProjectedZ, pproj.AreaId, "PORTAL"));
                }
                else
                {
                    raw.Add((px, py, pz, areaPath[i], "PORTAL_UNPROJECTED"));
                }
            }
            if (!navMesh.TryGetAreaView(areaPath[i], out var v))
            {
                continue;
            }
            raw.Add((v.Cx, v.Cy, v.Cz, v.AreaId, "CENTROID"));
        }
        raw.Add((pTarget.ProjectedX, pTarget.ProjectedY, pTarget.ProjectedZ, pTarget.AreaId, "TARGET"));

        int centroidNodes = raw.Count;

        // 2) simplificacao Douglas-Peucker (mantem apenas waypoints criticos)
        var keep = Simplify(raw, SimplifyToleranceUnits);
        decisions.Add($"DP_SIMPLIFY tolerance={SimplifyToleranceUnits:F0} kept={keep.Count}/{raw.Count}");

        // 3) quebra de segmentos longos (limite do executar: steer lookahead 42u)
        var expanded = new List<(double X, double Y, double Z, int Area, string Kind)>();
        for (int i = 0; i < keep.Count; i++)
        {
            var node = keep[i];
            if (expanded.Count > 0)
            {
                var prev = expanded[^1];
                double seg = Dist3((float)prev.X, (float)prev.Y, (float)prev.Z, (float)node.X, (float)node.Y, (float)node.Z);
                if (seg > MaxSegmentLengthUnits)
                {
                    int pieces = (int)Math.Ceiling(seg / MaxSegmentLengthUnits);
                    for (int k = 1; k < pieces; k++)
                    {
                        double t = (double)k / pieces;
                        float mx = (float)(prev.X + (node.X - prev.X) * t);
                        float my = (float)(prev.Y + (node.Y - prev.Y) * t);
                        float mz = (float)(prev.Z + (node.Z - prev.Z) * t);
                        var proj = navMesh.ProjectPoint(mx, my, mz, PositioningV3SegmentCertifier.WaypointSnapUnits);
                        if (proj.AreaId > 0)
                        {
                            expanded.Add((proj.ProjectedX, proj.ProjectedY, proj.ProjectedZ, proj.AreaId, "SPLIT"));
                            decisions.Add($"SPLIT_LONG_SEGMENT seg={seg:F1} at area={proj.AreaId}");
                        }
                    }
                }
            }
            expanded.Add(node);
        }

        // 4) aproximacao final explicita (64..120u do alvo)
        var last = expanded[^1];
        var penult = expanded[^2];
        double lastSeg = Dist3((float)penult.X, (float)penult.Y, (float)penult.Z, (float)last.X, (float)last.Y, (float)last.Z);
        if (lastSeg > FinalApproachMaxUnits)
        {
            // procura o melhor centroide do caminho bruto no intervalo 64..120u do alvo
            var best = raw
                .Where(r => r.Kind is "CENTROID" or "ENTRY")
                .Select(r => new { r, d = Dist3((float)r.X, (float)r.Y, (float)r.Z, targetX, targetY, targetZ) })
                .Where(x => x.d >= FinalApproachMinUnits && x.d <= FinalApproachMaxUnits)
                .OrderByDescending(x => x.d)
                .FirstOrDefault();
            if (best != null)
            {
                expanded.Insert(expanded.Count - 1, (best.r.X, best.r.Y, best.r.Z, best.r.Area, "FINAL_APPROACH"));
                decisions.Add($"FINAL_APPROACH_GATE inserted area={best.r.Area} dist={best.d:F1}");
            }
            else
            {
                var proj = navMesh.ProjectPoint(
                    (float)(last.X + (targetX - last.X) * 0.25),
                    (float)(last.Y + (targetY - last.Y) * 0.25),
                    (float)(last.Z + (targetZ - last.Z) * 0.25),
                    PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (proj.AreaId > 0)
                {
                    expanded.Insert(expanded.Count - 1, (proj.ProjectedX, proj.ProjectedY, proj.ProjectedZ, proj.AreaId, "FINAL_APPROACH"));
                    decisions.Add($"FINAL_APPROACH_SYNTHETIC inserted area={proj.AreaId}");
                }
            }
        }

        // 5) materializa RouteTransitionWaypoint (nunca NavMeshArea=0)
        var wps = new List<RouteTransitionWaypoint>(expanded.Count - 1);
        for (int i = 1; i < expanded.Count; i++)
        {
            var node = expanded[i];
            bool isTarget = i == expanded.Count - 1;
            string name = isTarget ? targetSpotId : $"{targetSpotId}_seg_{i:00}";
            double segLen = Dist3((float)expanded[i - 1].X, (float)expanded[i - 1].Y, (float)expanded[i - 1].Z,
                (float)node.X, (float)node.Y, (float)node.Z);
            float arrival = (float)Math.Clamp(segLen * 0.35, 48.0, DefaultArrivalRadius);
            double dz = node.Z - expanded[i - 1].Z;
            var type = Math.Abs(dz) > 18.0
                ? (dz > 0 ? TransitionWaypointType.STEP_UP : TransitionWaypointType.STEP_DOWN)
                : (isTarget ? TransitionWaypointType.SITE_ENTRY : TransitionWaypointType.FLAT_PORTAL);

            wps.Add(new RouteTransitionWaypoint
            {
                Name = name,
                X = (float)node.X,
                Y = (float)node.Y,
                Z = (float)node.Z,
                NavMeshArea = node.Area,
                TransitionType = type,
                ApproachDirX = (float)((node.X - expanded[i - 1].X) / Math.Max(1e-3, segLen)),
                ApproachDirY = (float)((node.Y - expanded[i - 1].Y) / Math.Max(1e-3, segLen)),
                ApproachDirZ = 0f,
                ArrivalRadius = arrival,
                ExitRadius = Math.Min(DefaultExitRadius, arrival + 8f),
                MinimumForwardProgress = isTarget ? 0f : 8f,
                MaximumLateralError = isTarget ? 96f : 64f,
                MovementAction = TransitionMovementAction.NONE,
                TimeoutSeconds = isTarget ? 3.5 : 2.5,
                NextWaypoint = string.Empty,
                RequiredClearance = 64f,
                UseExactPortalSteering = true,
                IsFinalApproachReachable = true,
            });
        }

        // 6) certificacao por segmento do caminho candidato completo
        var ordered = new List<RouteWaypoint>
        {
            new() { Name = "candidate_entry", X = (float)pEntry.ProjectedX, Y = (float)pEntry.ProjectedY, Z = (float)pEntry.ProjectedZ }
        };
        ordered.AddRange(wps.Select(w => w.ToRouteWaypoint()));
        var report = PositioningV3SegmentCertifier.CertifyRoute(targetSpotId, ordered, navMesh, forbiddenAreas,
            routeId: $"candidate_{targetSpotId}_final_segment", locomotionMode: "SITE_ENTRY");

        // 7) consistencia com o locomotion executor (steer lookahead 42u)
        double maxSeg = 0.0;
        for (int i = 1; i < ordered.Count; i++)
        {
            double d = Dist3(ordered[i - 1].X, ordered[i - 1].Y, ordered[i - 1].Z, ordered[i].X, ordered[i].Y, ordered[i].Z);
            if (d > maxSeg) maxSeg = d;
        }
        bool executorCompatible = maxSeg <= MaxSegmentLengthUnits + 1.0;

        double physical = 0.0;
        for (int i = 1; i < ordered.Count; i++)
        {
            physical += Dist3(ordered[i - 1].X, ordered[i - 1].Y, ordered[i - 1].Z, ordered[i].X, ordered[i].Y, ordered[i].Z);
        }

        bool built = report.AllCertified && executorCompatible;
        if (!executorCompatible)
        {
            decisions.Add($"EXECUTOR_INCOMPATIBLE max_segment={maxSeg:F1}");
        }
        if (!report.AllCertified)
        {
            decisions.Add($"CERTIFICATION_FAILED {report.FirstFailure}");
        }

        string multiReason = built ? "CERTIFIED" : (executorCompatible ? "CERTIFICATION_FAILED" : "EXECUTOR_INCOMPATIBLE");
        return new CandidateFinalSegmentBuild
        {
            Status = built ? SameAreaSegmentStatus.INSERTION_REQUIRED : SameAreaSegmentStatus.BUILD_FAILED,
            Built = built,
            Reason = multiReason,
            FinalSegmentReason = built ? "INSERTION_REQUIRED:CERTIFIED" : $"BUILD_FAILED:{multiReason}",
            TargetSpotId = targetSpotId,
            EntryAreaId = pEntry.AreaId,
            TargetAreaId = pTarget.AreaId,
            SameArea = false,
            DirectSegmentCertified = false,
            BothProjected = true,
            TargetWalkable = true,
            FiniteDistance = double.IsFinite(direct),
            ValidHeight = report.AllCertified,
            ValidClearance = report.AllCertified,
            HullTraceClear = report.AllCertified,
            NoBlockedEdge = true,
            NoForbiddenArea = true,
            LocomotionModeSupported = true,
            BudgetFits = built,
            EntryPoint = new[] { (float)pEntry.ProjectedX, (float)pEntry.ProjectedY, (float)pEntry.ProjectedZ },
            TargetPoint = new[] { (float)pTarget.ProjectedX, (float)pTarget.ProjectedY, (float)pTarget.ProjectedZ },
            AreaPathLength = areaPath.Length,
            CentroidNodes = centroidNodes,
            SimplifiedNodes = keep.Count,
            InsertedWaypoints = Math.Max(0, wps.Count - 1),
            PhysicalLength = Math.Round(physical, 2),
            NavPathLength = Math.Round(navLength, 2),
            DirectDistance = Math.Round(direct, 2),
            PathToDirectRatio = direct > 1e-3 ? Math.Round(navLength / direct, 4) : -1.0,
            MaxSegmentLength = Math.Round(maxSeg, 2),
            Waypoints = wps,
            Decisions = decisions,
            SegmentCertification = report.Segments,
            Certified = report.AllCertified,
        };
    }

    /// <summary>
    /// Resolve os waypoints efetivamente despachaveis a partir da posicao atual do bot:
    /// se EntryPoint (primeiro waypoint) ja estiver dentro da tolerancia, nao e redespachado.
    /// </summary>
    public static IReadOnlyList<RouteWaypoint> ResolveDispatchedWaypoints(
        float botX, float botY, float botZ,
        IReadOnlyList<RouteWaypoint>? waypoints,
        double arrivalToleranceUnits = DefaultArrivalRadius)
    {
        if (waypoints == null || waypoints.Count == 0)
        {
            return Array.Empty<RouteWaypoint>();
        }
        if (waypoints.Count >= 2)
        {
            var entry = waypoints[0];
            double dist = Dist3(botX, botY, botZ, entry.X, entry.Y, entry.Z);
            if (double.IsFinite(dist) && dist <= arrivalToleranceUnits)
            {
                return waypoints.Skip(1).ToArray();
            }
        }
        return waypoints;
    }

    /// <summary>
    /// Aplica a rota candidata sobre uma sugestao existente (insere waypoints criticos antes do alvo final).
    /// Retorna false quando a rota candidata nao existe ou nao certifica: a rota original permanece intacta.
    /// </summary>
    public static bool TryApplyCorrectedFinalSegment(
        OpeningRouteSuggestion suggestion,
        NavMeshGraph? navMesh,
        bool keepTransitionChain = true)
        => TryApplyCorrectedFinalSegment(suggestion, navMesh, keepTransitionChain, out _, out _);

    /// <summary>
    /// Sobrecarga com motivo explicito de falha (usada pelo replay diagnostico).
    /// </summary>
    public static bool TryApplyCorrectedFinalSegment(
        OpeningRouteSuggestion suggestion,
        NavMeshGraph? navMesh,
        bool keepTransitionChain,
        out string failureReason)
        => TryApplyCorrectedFinalSegment(suggestion, navMesh, keepTransitionChain, out _, out failureReason);

    /// <summary>
    /// Sobrecarga completa que expoe o CandidateFinalSegmentBuild (Status + FinalSegmentReason)
    /// alem do motivo de falha textual, sem nunca retornar motivo vazio em falha.
    /// </summary>
    public static bool TryApplyCorrectedFinalSegment(
        OpeningRouteSuggestion suggestion,
        NavMeshGraph? navMesh,
        bool keepTransitionChain,
        out CandidateFinalSegmentBuild? buildResult,
        out string failureReason)
    {
        buildResult = null;
        failureReason = string.Empty;
        if (suggestion == null || suggestion.OrderedWaypoints.Count < 2 || navMesh == null)
        {
            failureReason = suggestion == null
                ? "SUGGESTION_NULL"
                : (suggestion.OrderedWaypoints.Count < 2 ? "LESS_THAN_TWO_WAYPOINTS" : "NAVMESH_UNAVAILABLE");
            return false;
        }

        int lastIdx = suggestion.OrderedWaypoints.Count - 1;
        var entry = suggestion.OrderedWaypoints[lastIdx - 1];
        var target = suggestion.OrderedWaypoints[lastIdx];

        var forbidden = GeometricTransitionCatalog.GetForbiddenNavAreasForCorridor(suggestion.AllowedCorridor);
        var build = BuildCorrectedFinalSegment(
            target.Name, entry.X, entry.Y, entry.Z, target.X, target.Y, target.Z, navMesh, forbidden);
        buildResult = build;

        if (build.Status == SameAreaSegmentStatus.DIRECT_SEGMENT_UNCERTIFIED)
        {
            failureReason = !string.IsNullOrWhiteSpace(build.FinalSegmentReason)
                ? build.FinalSegmentReason
                : (!string.IsNullOrWhiteSpace(build.Reason) ? build.Reason : "DIRECT_SEGMENT_UNCERTIFIED:UNKNOWN");
            return false;
        }

        if (!build.Built || build.Waypoints.Count < 2)
        {
            string detail = build.Decisions != null && build.Decisions.Count > 0
                ? string.Join("|", build.Decisions.Skip(Math.Max(0, build.Decisions.Count - 3)))
                : "NO_DETAIL";
            failureReason = !string.IsNullOrWhiteSpace(build.Reason)
                ? $"BUILD_FAILED:{build.Reason}({detail})"
                : $"BUILD_FAILED:UNKNOWN({detail})";
            return false;
        }

        // O primeiro no do encadeamento candidato e o proprio ponto de entrada, que ja existe em
        // OrderedWaypoints[lastIdx - 1] (identidade preservada). Substituimos apenas o alvo pelos
        // nos intermediarios certificados + alvo original.
        var replacement = build.Waypoints.Skip(1).Select(w => w.ToRouteWaypoint()).ToList();
        if (replacement.Count == 0)
        {
            failureReason = "EMPTY_REPLACEMENT";
            return false;
        }
        replacement[^1] = target; // preserva identidade/coordenada exata do alvo original

        suggestion.OrderedWaypoints.RemoveAt(lastIdx);
        suggestion.OrderedWaypoints.AddRange(replacement);

        if (keepTransitionChain && suggestion.TransitionWaypoints.Count > 0)
        {
            for (int i = suggestion.TransitionWaypoints.Count - 1; i >= lastIdx; i--)
            {
                suggestion.TransitionWaypoints.RemoveAt(i);
            }
            suggestion.TransitionWaypoints.AddRange(build.Waypoints.Skip(1));
            for (int i = 0; i < suggestion.TransitionWaypoints.Count; i++)
            {
                var w = suggestion.TransitionWaypoints[i];
                suggestion.TransitionWaypoints[i] = new RouteTransitionWaypoint
                {
                    Name = w.Name, X = w.X, Y = w.Y, Z = w.Z, NavMeshArea = w.NavMeshArea,
                    TransitionType = w.TransitionType,
                    ApproachDirX = w.ApproachDirX, ApproachDirY = w.ApproachDirY, ApproachDirZ = w.ApproachDirZ,
                    ArrivalRadius = w.ArrivalRadius, ExitRadius = w.ExitRadius,
                    MinimumForwardProgress = w.MinimumForwardProgress, MaximumLateralError = w.MaximumLateralError,
                    MovementAction = w.MovementAction, TimeoutSeconds = w.TimeoutSeconds,
                    NextWaypoint = i + 1 < suggestion.TransitionWaypoints.Count
                        ? suggestion.TransitionWaypoints[i + 1].Name
                        : string.Empty,
                    RequiredClearance = w.RequiredClearance,
                    UseExactPortalSteering = w.UseExactPortalSteering,
                    RequireCrouch = w.RequireCrouch,
                    IsFinalApproachReachable = w.IsFinalApproachReachable,
                };
            }
        }

        return true;
    }

    private static List<(double X, double Y, double Z, int Area, string Kind)> Simplify(
        List<(double X, double Y, double Z, int Area, string Kind)> pts, double tolerance)
    {
        if (pts.Count <= 2)
        {
            return new List<(double, double, double, int, string)>(pts);
        }
        var keep = new bool[pts.Count];
        keep[0] = true;
        keep[pts.Count - 1] = true;
        SimplifyRecursive(pts, 0, pts.Count - 1, tolerance, keep);

        var result = new List<(double, double, double, int, string)>();
        for (int i = 0; i < pts.Count; i++)
        {
            if (keep[i]) result.Add(pts[i]);
        }
        return result;
    }

    private static void SimplifyRecursive(
        List<(double X, double Y, double Z, int Area, string Kind)> pts, int first, int last, double tolerance, bool[] keep)
    {
        if (last <= first + 1)
        {
            return;
        }
        double maxDist = -1.0;
        int index = -1;
        for (int i = first + 1; i < last; i++)
        {
            double d = PerpendicularDistance(pts[i], pts[first], pts[last]);
            if (d > maxDist)
            {
                maxDist = d;
                index = i;
            }
        }
        if (maxDist > tolerance && index > 0)
        {
            keep[index] = true;
            SimplifyRecursive(pts, first, index, tolerance, keep);
            SimplifyRecursive(pts, index, last, tolerance, keep);
        }
    }

    private static double PerpendicularDistance(
        (double X, double Y, double Z, int Area, string Kind) p,
        (double X, double Y, double Z, int Area, string Kind) a,
        (double X, double Y, double Z, int Area, string Kind) b)
    {
        double abx = b.X - a.X, aby = b.Y - a.Y;
        double apx = p.X - a.X, apy = p.Y - a.Y;
        double denom = abx * abx + aby * aby;
        if (denom < 1e-6)
        {
            return Math.Sqrt(apx * apx + apy * apy);
        }
        double t = Math.Clamp((apx * abx + apy * aby) / denom, 0.0, 1.0);
        double cx = a.X + t * abx, cy = a.Y + t * aby;
        return Math.Sqrt((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy));
    }

    private static double Dist3(float x1, float y1, float z1, float x2, float y2, float z2)
        => Math.Sqrt((x2 - x1) * (double)(x2 - x1) + (y2 - y1) * (double)(y2 - y1) + (z2 - z1) * (double)(z2 - z1));
}

/// <summary>
/// Densificacao da entrada por portal points (Marco 2B.10.17.7 §FASE C / opcao C1).
/// Somente leitura: nao altera NavMesh, rotas historicas, ONNX, dataset ou thresholds.
/// </summary>
public sealed class CandidateEntryDensification
{
    public bool Success { get; init; }
    public IReadOnlyList<RouteWaypoint> EntryWaypoints { get; init; } = Array.Empty<RouteWaypoint>();
    public int[] AreaPath { get; init; } = Array.Empty<int>();
    public double EntryNavDistance { get; init; } = -1.0;
    public int MaxHopUnits { get; init; }
    public string FailureReason { get; init; } = string.Empty;
}

public static class PositioningV3EntryDensifier
{
    public const double PortalCornerMatchUnits = 1.0;

    public static CandidateEntryDensification BuildDensifiedEntrySegment(
        float startX, float startY, float startZ,
        PreparedNeuralRoute? mainRoute,
        NavMeshGraph? navMesh,
        IReadOnlySet<int>? forbiddenAreas,
        double maxSegmentUnits = PositioningV3CandidateRouteCatalog.MaxSegmentLengthUnits)
    {
        if (navMesh == null)
            return new CandidateEntryDensification { FailureReason = "NAVMESH_UNAVAILABLE" };
        if (mainRoute == null || mainRoute.Waypoints.Count == 0)
            return new CandidateEntryDensification { FailureReason = "MAIN_ROUTE_MISSING" };

        var forbidden = forbiddenAreas ?? new HashSet<int>();
        var firstWp = mainRoute.Waypoints[0];

        var pStart = navMesh.ProjectPoint(startX, startY, startZ, 120f);
        var pFirst = navMesh.ProjectPoint(firstWp.X, firstWp.Y, firstWp.Z, 120f);
        if (!pStart.IsValid) return new CandidateEntryDensification { FailureReason = "ENTRY_START_NOT_PROJECTABLE" };
        if (!pFirst.IsValid) return new CandidateEntryDensification { FailureReason = "ENTRY_FIRST_WP_NOT_PROJECTABLE" };

        if (pStart.AreaId == pFirst.AreaId)
        {
            return new CandidateEntryDensification
            {
                Success = true,
                EntryWaypoints = new[] { new RouteWaypoint { Name = "entry_anchor", X = pStart.ProjectedX, Y = pStart.ProjectedY, Z = pStart.ProjectedZ } },
                AreaPath = new[] { pStart.AreaId },
                EntryNavDistance = 0.0,
                MaxHopUnits = 0,
            };
        }

        var (connected, navLen, areaPath) = navMesh.FindShortestAreaPath(
            pStart.AreaId, pFirst.AreaId, forbidden, double.PositiveInfinity);
        if (!connected || areaPath == null || areaPath.Length < 2)
            return new CandidateEntryDensification { FailureReason = "ENTRY_NO_NAVMESH_PATH" };

        var raw = new List<RouteWaypoint>
        {
            new() { Name = "entry_anchor", X = pStart.ProjectedX, Y = pStart.ProjectedY, Z = pStart.ProjectedZ }
        };

        for (int i = 1; i < areaPath.Length; i++)
        {
            if (!navMesh.TryGetAreaView(areaPath[i - 1], out var va)) continue;
            if (!navMesh.TryGetAreaView(areaPath[i], out var vb)) continue;
            if (!TryPortalMidpoint(va, vb, out float px, out float py, out float pz)) continue;
            raw.Add(new RouteWaypoint { Name = $"entry_portal_{areaPath[i - 1]}_{areaPath[i]}", X = px, Y = py, Z = pz });
        }

        raw.Add(new RouteWaypoint { Name = firstWp.Name, X = firstWp.X, Y = firstWp.Y, Z = firstWp.Z });

        var dense = new List<RouteWaypoint>(raw.Count * 2) { raw[0] };
        int maxHop = 0;
        for (int i = 1; i < raw.Count; i++)
        {
            var a = dense[^1];
            var b = raw[i];
            double hop = Dist3(a.X, a.Y, a.Z, b.X, b.Y, b.Z);
            int pieces = hop <= maxSegmentUnits ? 1 : (int)Math.Ceiling(hop / maxSegmentUnits);
            for (int k = 1; k < pieces; k++)
            {
                double t = (double)k / pieces;
                dense.Add(new RouteWaypoint
                {
                    Name = $"entry_sub_{i}_{k}",
                    X = (float)(a.X + (b.X - a.X) * t),
                    Y = (float)(a.Y + (b.Y - a.Y) * t),
                    Z = (float)(a.Z + (b.Z - a.Z) * t),
                });
            }
            dense.Add(b);
            int hopOf = (int)Math.Ceiling(hop / Math.Max(1, pieces));
            if (hopOf > maxHop) maxHop = hopOf;
        }

        return new CandidateEntryDensification
        {
            Success = true,
            EntryWaypoints = dense,
            AreaPath = areaPath,
            EntryNavDistance = Math.Round(navLen, 2),
            MaxHopUnits = maxHop,
        };
    }

    private static bool TryPortalMidpoint(NavMeshGraph.NavMeshAreaView a, NavMeshGraph.NavMeshAreaView b, out float x, out float y, out float z)
    {
        x = y = z = 0f;
        var shared = new List<float[]>();
        foreach (var ca in a.Corners)
        {
            foreach (var cb in b.Corners)
            {
                double d = Dist3(ca[0], ca[1], ca[2], cb[0], cb[1], cb[2]);
                if (d <= PortalCornerMatchUnits) { shared.Add(ca); break; }
            }
        }
        if (shared.Count == 0) return false;
        double sx = 0, sy = 0, sz = 0;
        foreach (var c in shared) { sx += c[0]; sy += c[1]; sz += c[2]; }
        x = (float)(sx / shared.Count);
        y = (float)(sy / shared.Count);
        z = (float)(sz / shared.Count);
        return true;
    }

    private static double Dist3(float x1, float y1, float z1, float x2, float y2, float z2)
        => Math.Sqrt((x2 - x1) * (double)(x2 - x1) + (y2 - y1) * (double)(y2 - y1) + (z2 - z1) * (double)(z2 - z1));
}