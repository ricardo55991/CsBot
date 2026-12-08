using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;

namespace CsBotManager.PositioningV4.CtFullTeam;

public enum CtNavAreaSemanticRole
{
    HOLD_AREA,
    ENTRY_AREA,
    CROSSING_AREA,
    PORTAL_AREA,
    TRANSITION_AREA,
}

public enum CtPortalChainFsmState
{
    APPROACH_ENTRY,
    ALIGN_TO_PORTAL,
    ENTER_PORTAL_CHAIN,
    FOLLOW_ORDERED_TRANSIT,
    ACQUIRE_ANCHOR_EXIT,
    EDGE_CONFIRMED,
    RECOVERY,
    EDGE_FAILED,
}

public sealed record CtPortalPlaneGate(
    CtVec3 PlanePoint,
    double NormalX,
    double NormalY,
    double MinSignedProgressU);

public sealed record CtLateralCorridorBound(
    double MinLateralU,
    double MaxLateralU);

public sealed record CtPortalChainRecoveryPolicy(
    int PersistentStepHoldTicks,
    int MaxRecoverySteps,
    int NetForwardProgressWindowTicks,
    double MinNetForwardProgressU,
    double MinAnchorDistanceReductionU,
    int MaxOffChainAreaSwitches,
    string TerminalActionOnBudgetExhausted = "EDGE_FAILED");

public sealed record CtPortalChainConfirmationPolicy(
    bool RequirePortalPlaneCrossed,
    bool RequireSignedProgress,
    bool RequireLateralCorridor,
    bool RequireCurrentAreaEqualsAnchorExit,
    bool RequireZeroBacktrack,
    bool AllowUnobservedSliverTransitTicks,
    bool ForbidDistanceOnlyConfirmation);

/// <summary>
/// Contrato dedicado de travessia multi-área para portais com sliver triangles (Gate 2-R1 Opção B).
/// Estritamente default-deny: exige sequência consecutiva exata EntryArea -> OrderedTransitAreas -> AnchorExitArea,
/// sem lookahead genérico nem liberação de "qualquer área conectada".
/// </summary>
public sealed class PositioningV4CtPortalChainProfile
{
    public const string MarketDoorProfileFamily = "MARKET_DOOR_PORTAL_CHAIN";
    public const string MarketDoorProfileVersion = "gate2_r1_v1";

    // Vértices reais observados da NavArea 1446 em de_mirage_nav_graph.json (para validação estrita sem depender de IO)
    private static readonly (double X, double Y)[] MirageArea1446Polygon =
    {
        (-1648.0, -694.0),
        (-1600.0, -640.0),
        (-1723.0, -599.5),
    };

    public CtEdgeProfileKey ProfileKey { get; }
    public int EntryArea { get; }
    public IReadOnlyList<int> OrderedTransitAreas { get; }
    public int AnchorExitArea { get; }
    public CtNavAreaSemanticRole AnchorExitRole { get; }
    public IReadOnlyDictionary<int, CtNavAreaSemanticRole> ExplicitAreaRoles { get; }
    public CtVec3 AlignmentTarget { get; }
    public IReadOnlyList<CtVec3> CrossingTargets { get; }
    public CtVec3 ExitTarget { get; }
    public IReadOnlyList<int> AllowedAreaSequence { get; }
    public IReadOnlyList<CtPortalPlaneGate> PortalPlanes { get; }
    public CtLateralCorridorBound LateralCorridors { get; }
    public double MinForwardProgress { get; }
    public double MaxBacktrack { get; }
    public int LocalTimeoutMs { get; }
    public CtPortalChainRecoveryPolicy RecoveryPolicy { get; }
    public CtPortalChainConfirmationPolicy ConfirmationPolicy { get; }

    private readonly HashSet<int> _allowedSet;
    private readonly Dictionary<int, int> _sequenceIndexByArea;

    public PositioningV4CtPortalChainProfile(
        CtEdgeProfileKey profileKey,
        int entryArea,
        IEnumerable<int> orderedTransitAreas,
        int anchorExitArea,
        CtNavAreaSemanticRole anchorExitRole,
        IDictionary<int, CtNavAreaSemanticRole> explicitAreaRoles,
        CtVec3 alignmentTarget,
        IEnumerable<CtVec3> crossingTargets,
        CtVec3 exitTarget,
        IEnumerable<CtPortalPlaneGate> portalPlanes,
        CtLateralCorridorBound lateralCorridors,
        double minForwardProgress,
        double maxBacktrack,
        int localTimeoutMs,
        CtPortalChainRecoveryPolicy recoveryPolicy,
        CtPortalChainConfirmationPolicy confirmationPolicy,
        Func<double, double, bool>? anchorPolygonContainmentValidator = null)
    {
        ProfileKey = profileKey ?? throw new ArgumentNullException(nameof(profileKey));
        if (entryArea <= 0) throw new ArgumentException("EntryArea must be positive.", nameof(entryArea));
        if (anchorExitArea <= 0) throw new ArgumentException("AnchorExitArea must be positive.", nameof(anchorExitArea));

        var transitList = (orderedTransitAreas ?? throw new ArgumentNullException(nameof(orderedTransitAreas))).ToArray();
        if (transitList.Length == 0)
            throw new ArgumentException("OrderedTransitAreas cannot be empty for a PortalChain.", nameof(orderedTransitAreas));
        if (transitList.Any(a => a <= 0))
            throw new ArgumentException("All OrderedTransitAreas must be positive.", nameof(orderedTransitAreas));

        if (anchorExitRole == CtNavAreaSemanticRole.PORTAL_AREA)
            throw new ArgumentException("AnchorExitArea cannot have semantic role PORTAL_AREA (sliver).", nameof(anchorExitRole));

        var fullSeq = new int[transitList.Length + 2];
        fullSeq[0] = entryArea;
        Array.Copy(transitList, 0, fullSeq, 1, transitList.Length);
        fullSeq[^1] = anchorExitArea;

        var unique = new HashSet<int>();
        foreach (int a in fullSeq)
        {
            if (!unique.Add(a))
                throw new ArgumentException($"Repeated area or cycle detected in PortalChain sequence: {a}.");
        }

        if (explicitAreaRoles == null)
            throw new ArgumentNullException(nameof(explicitAreaRoles));
        foreach (int a in fullSeq)
        {
            if (!explicitAreaRoles.ContainsKey(a))
                throw new ArgumentException($"Missing explicit semantic role classification for area {a}.");
        }
        if (explicitAreaRoles[anchorExitArea] == CtNavAreaSemanticRole.PORTAL_AREA)
            throw new ArgumentException("AnchorExitArea cannot be classified as PORTAL_AREA.");

        var crossList = (crossingTargets ?? throw new ArgumentNullException(nameof(crossingTargets))).ToArray();
        if (crossList.Length == 0)
            throw new ArgumentException("CrossingTargets cannot be empty.", nameof(crossingTargets));

        var planeList = (portalPlanes ?? throw new ArgumentNullException(nameof(portalPlanes))).ToArray();
        if (planeList.Length == 0)
            throw new ArgumentException("PortalPlanes cannot be empty.", nameof(portalPlanes));

        if (lateralCorridors == null)
            throw new ArgumentNullException(nameof(lateralCorridors));
        if (lateralCorridors.MinLateralU >= lateralCorridors.MaxLateralU)
            throw new ArgumentException("LateralCorridors bounds are inverted or zero-width.", nameof(lateralCorridors));

        if (minForwardProgress <= 0.0)
            throw new ArgumentException("MinForwardProgress must be positive.", nameof(minForwardProgress));
        if (maxBacktrack <= 0.0)
            throw new ArgumentException("MaxBacktrack must be positive.", nameof(maxBacktrack));

        if (recoveryPolicy == null)
            throw new ArgumentNullException(nameof(recoveryPolicy));
        if (recoveryPolicy.PersistentStepHoldTicks <= 1)
            throw new ArgumentException("PersistentStepHoldTicks must be > 1 to prevent 1-tick recovery reset.");
        if (recoveryPolicy.MaxRecoverySteps <= 0)
            throw new ArgumentException("MaxRecoverySteps must be positive.");
        if (recoveryPolicy.NetForwardProgressWindowTicks <= 0 ||
            recoveryPolicy.MinNetForwardProgressU <= 0.0 ||
            recoveryPolicy.MinAnchorDistanceReductionU <= 0.0 ||
            recoveryPolicy.MaxOffChainAreaSwitches <= 0)
            throw new ArgumentException("RecoveryPolicy thresholds must all be positive.");
        if (!string.Equals(recoveryPolicy.TerminalActionOnBudgetExhausted, "EDGE_FAILED", StringComparison.Ordinal))
            throw new ArgumentException("RecoveryPolicy must terminate with EDGE_FAILED.");

        double minRequiredTimeoutMs = recoveryPolicy.PersistentStepHoldTicks * recoveryPolicy.MaxRecoverySteps * (1000.0 / 64.0);
        if (localTimeoutMs <= 0 || localTimeoutMs < minRequiredTimeoutMs)
            throw new ArgumentException($"LocalTimeoutMs ({localTimeoutMs}ms) must accommodate recovery budget (>= {minRequiredTimeoutMs:F1}ms).");

        if (confirmationPolicy == null)
            throw new ArgumentNullException(nameof(confirmationPolicy));
        if (!confirmationPolicy.RequireCurrentAreaEqualsAnchorExit || !confirmationPolicy.ForbidDistanceOnlyConfirmation)
            throw new ArgumentException("ConfirmationPolicy must require AnchorExitArea and forbid distance-only confirmation.");

        if (anchorPolygonContainmentValidator != null && !anchorPolygonContainmentValidator(exitTarget.X, exitTarget.Y))
            throw new ArgumentException($"ExitTarget ({exitTarget.X}, {exitTarget.Y}) is outside AnchorExitArea {anchorExitArea}.");

        EntryArea = entryArea;
        OrderedTransitAreas = Array.AsReadOnly(transitList);
        AnchorExitArea = anchorExitArea;
        AnchorExitRole = anchorExitRole;
        ExplicitAreaRoles = new ReadOnlyDictionary<int, CtNavAreaSemanticRole>(new Dictionary<int, CtNavAreaSemanticRole>(explicitAreaRoles));
        AlignmentTarget = alignmentTarget ?? throw new ArgumentNullException(nameof(alignmentTarget));
        CrossingTargets = Array.AsReadOnly(crossList);
        ExitTarget = exitTarget ?? throw new ArgumentNullException(nameof(exitTarget));
        AllowedAreaSequence = Array.AsReadOnly(fullSeq);
        PortalPlanes = Array.AsReadOnly(planeList);
        LateralCorridors = lateralCorridors;
        MinForwardProgress = minForwardProgress;
        MaxBacktrack = maxBacktrack;
        LocalTimeoutMs = localTimeoutMs;
        RecoveryPolicy = recoveryPolicy;
        ConfirmationPolicy = confirmationPolicy;

        _allowedSet = new HashSet<int>(fullSeq);
        _sequenceIndexByArea = new Dictionary<int, int>(fullSeq.Length);
        for (int i = 0; i < fullSeq.Length; i++)
            _sequenceIndexByArea[fullSeq[i]] = i;
    }

    public bool IsAreaInAllowedSequence(int areaId) => _allowedSet.Contains(areaId);

    public bool TryGetSequenceIndex(int areaId, out int index) => _sequenceIndexByArea.TryGetValue(areaId, out index);

    /// <summary>
    /// Default-deny: só retorna true se orderedNavAreas[startIndex..] contiver EXATAMENTE
    /// EntryArea -> OrderedTransitAreas -> AnchorExitArea sem áreas extras, reordenação ou atalhos.
    /// </summary>
    public bool MatchesExactRouteSequence(IReadOnlyList<int> orderedNavAreas, int startIndex)
    {
        if (orderedNavAreas == null || startIndex < 0) return false;
        if (startIndex + AllowedAreaSequence.Count > orderedNavAreas.Count) return false;
        for (int i = 0; i < AllowedAreaSequence.Count; i++)
        {
            if (orderedNavAreas[startIndex + i] != AllowedAreaSequence[i])
                return false;
        }
        return true;
    }

    /// <summary>
    /// Valida conectividade 1-a-1 da cadeia no NavMeshGraph e contenção do ExitTarget em AnchorExitArea.
    /// </summary>
    public bool ValidateAgainstNavMesh(NavMeshGraph nav, out string reason)
    {
        if (nav == null)
        {
            reason = "NAVMESH_NULL";
            return false;
        }
        for (int i = 0; i < AllowedAreaSequence.Count - 1; i++)
        {
            int u = AllowedAreaSequence[i];
            int v = AllowedAreaSequence[i + 1];
            if (!nav.TryGetAreaView(u, out var uView) || !uView.Connections.Contains(v))
            {
                reason = $"DISCONNECTED_CHAIN_EDGE_{u}_TO_{v}";
                return false;
            }
        }
        var proj = nav.ProjectPoint(ExitTarget.X, ExitTarget.Y, ExitTarget.Z, 32.0f);
        if (!proj.IsValid || proj.AreaId != AnchorExitArea)
        {
            reason = $"EXIT_TARGET_PROJECTS_TO_{proj.AreaId}_EXPECTED_{AnchorExitArea}";
            return false;
        }
        reason = "OK";
        return true;
    }

    public static bool IsPointInsidePolygon2D(double x, double y, IReadOnlyList<(double X, double Y)> poly)
    {
        int n = poly.Count;
        if (n < 3) return false;
        for (int i = 0; i < n; i++)
        {
            var (x1, y1) = poly[i];
            var (x2, y2) = poly[(i + 1) % n];
            double dx = x2 - x1, dy = y2 - y1;
            double l2 = dx * dx + dy * dy;
            double t = l2 < 1e-12 ? 0.0 : Math.Clamp(((x - x1) * dx + (y - y1) * dy) / l2, 0.0, 1.0);
            if (Math.Sqrt((x - (x1 + t * dx)) * (x - (x1 + t * dx)) + (y - (y1 + t * dy)) * (y - (y1 + t * dy))) <= 1e-3)
                return true;
        }
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            var (xi, yi) = poly[i];
            var (xj, yj) = poly[j];
            if (((yi > y) != (yj > y)) && (x < (xj - xi) * (y - yi) / (yj - yi + 1e-12) + xi))
                inside = !inside;
        }
        return inside;
    }

    public static bool IsPointInsideMirageArea1446(double x, double y) =>
        IsPointInsidePolygon2D(x, y, MirageArea1446Polygon);

    /// <summary>
    /// Registro canônico exclusivo da Market Door (Gate 2-R1):
    /// 1451 -> [1449, 1448, 1445] -> 1446 com ExitTarget (-1652.0, -650.0, -164.0).
    /// </summary>
    public static PositioningV4CtPortalChainProfile CreateMarketDoorMirageR1()
    {
        var alignment = new CtVec3(-1614.0f, -720.0f, -164.0f);
        var crossing0 = new CtVec3(-1618.0f, -691.0f, -164.0f);
        var crossing1 = new CtVec3(-1623.5f, -683.5f, -164.0f);
        var exitTarget = new CtVec3(-1652.0f, -650.0f, -164.0f);

        double ax = exitTarget.X - alignment.X;
        double ay = exitTarget.Y - alignment.Y;
        double alen = Math.Sqrt(ax * ax + ay * ay);
        double nx = ax / alen, ny = ay / alen;

        string digest = CtEdgeProfileKey.ComputeEdgeDigest(
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            1451, 1446, true, MarketDoorProfileFamily);

        var key = new CtEdgeProfileKey(
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            1451, 1446, true, digest,
            MarketDoorProfileFamily, MarketDoorProfileVersion,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest);

        var roles = new Dictionary<int, CtNavAreaSemanticRole>
        {
            [1451] = CtNavAreaSemanticRole.ENTRY_AREA,
            [1449] = CtNavAreaSemanticRole.PORTAL_AREA,
            [1448] = CtNavAreaSemanticRole.TRANSITION_AREA,
            [1445] = CtNavAreaSemanticRole.PORTAL_AREA,
            [1446] = CtNavAreaSemanticRole.CROSSING_AREA,
        };

        return new PositioningV4CtPortalChainProfile(
            profileKey: key,
            entryArea: 1451,
            orderedTransitAreas: new[] { 1449, 1448, 1445 },
            anchorExitArea: 1446,
            anchorExitRole: CtNavAreaSemanticRole.CROSSING_AREA,
            explicitAreaRoles: roles,
            alignmentTarget: alignment,
            crossingTargets: new[] { crossing0, crossing1 },
            exitTarget: exitTarget,
            portalPlanes: new[] { new CtPortalPlaneGate(crossing1, nx, ny, 18.0) },
            lateralCorridors: new CtLateralCorridorBound(-36.0, 36.0),
            minForwardProgress: 18.0,
            maxBacktrack: 18.0,
            localTimeoutMs: 2500,
            recoveryPolicy: new CtPortalChainRecoveryPolicy(
                PersistentStepHoldTicks: 24,
                MaxRecoverySteps: 3,
                NetForwardProgressWindowTicks: 32,
                MinNetForwardProgressU: 12.0,
                MinAnchorDistanceReductionU: 12.0,
                MaxOffChainAreaSwitches: 4,
                TerminalActionOnBudgetExhausted: "EDGE_FAILED"),
            confirmationPolicy: new CtPortalChainConfirmationPolicy(
                RequirePortalPlaneCrossed: true,
                RequireSignedProgress: true,
                RequireLateralCorridor: true,
                RequireCurrentAreaEqualsAnchorExit: true,
                RequireZeroBacktrack: true,
                AllowUnobservedSliverTransitTicks: true,
                ForbidDistanceOnlyConfirmation: true),
            anchorPolygonContainmentValidator: IsPointInsideMirageArea1446);
    }
}
