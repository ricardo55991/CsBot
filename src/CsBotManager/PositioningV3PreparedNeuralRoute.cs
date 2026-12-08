using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;

namespace CsBotManager;

/// <summary>
/// Marco 2B.10.17.5: contrato imutavel de rota neural preparada e certificada.
/// Preparado antes do handoff Utility -> Neural, congelado na transacao e
/// vinculado diretamente ao OpeningRouteCanaryController sem reconstrucao legada.
/// </summary>
public sealed class PreparedNeuralRoute
{
    // Mantida em 2b1017_5_v1: bumpar a versao altera CandidateRouteSha256 de rotas
    // homologadas e invalida as assertivas de hash seladas (probe DumpCertifiedCtRouteCatalog).
    // A certificacao de entrada e aditiva e viaja no proprio objeto de rota.
    public const string CurrentRouteVersion = "2b1017_5_v1";

    public string RouteId { get; init; } = string.Empty;
    public string RouteVersion { get; init; } = CurrentRouteVersion;
    public string TargetSpotId { get; init; } = string.Empty;
    public string TargetSector { get; init; } = string.Empty;
    public string AllowedCorridor { get; init; } = string.Empty;
    public IReadOnlyList<string> ForbiddenCorridors { get; init; } = Array.Empty<string>();
    public IReadOnlyList<RouteWaypoint> Waypoints { get; init; } = Array.Empty<RouteWaypoint>();
    public IReadOnlyList<RouteTransitionWaypoint> TransitionWaypoints { get; init; } = Array.Empty<RouteTransitionWaypoint>();
    public string WaypointSequenceSha256 { get; init; } = string.Empty;
    public string CandidateRouteSha256 { get; init; } = string.Empty;
    public bool CandidateRouteApplied { get; init; }
    public string RouteSource { get; init; } = string.Empty;
    public string RouteBuilder { get; init; } = string.Empty;
    public RouteCertificationReport SegmentCertification { get; init; } = new();
    public string RouteCertificationSummary { get; init; } = string.Empty;
    public IReadOnlyList<int> BlockedAreas { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> BlockedEdges { get; init; } = Array.Empty<string>();
    public IReadOnlySet<int> BlockedAreasSet { get; init; } = new HashSet<int>();
    public string FirstWaypoint { get; init; } = string.Empty;
    public string FinalWaypoint { get; init; } = string.Empty;
    public double ExpectedDistance { get; init; }
    public TimeSpan ExpectedDuration { get; init; }
    public double ExpectedDurationMs => Math.Round(ExpectedDuration.TotalMilliseconds, 2);
    public double DeadlineSeconds { get; init; }
    public double KnifeAllowedUntil { get; init; }
    public RouteWaypoint WeaponReadyWaypoint { get; init; } = new();
    public RouteWaypoint FirstThreatLine { get; init; } = new();
    public string FirstPreaimTarget { get; init; } = string.Empty;
    public string ConflictGroup { get; init; } = string.Empty;

    // ---- Marco 2B.10.17.7 §2.2: entrada dependente da posicao real ----
    public int GrantStartAreaId { get; init; } = -1;
    public float[] GrantStartPositionQuantized { get; init; } = Array.Empty<float>();
    public IReadOnlyList<RouteWaypoint> EntryWaypointSequence { get; init; } = Array.Empty<RouteWaypoint>();
    public string EntryWaypointSequenceSha256 { get; init; } = string.Empty;
    public GrantEntrySegmentCertification EntryCertification { get; init; } = new();
    public IReadOnlyList<RouteWaypoint> MainRouteWaypointSequence { get; init; } = Array.Empty<RouteWaypoint>();
    public string MainRouteWaypointSequenceSha256 { get; init; } = string.Empty;
    public string FullRouteWaypointSequenceSha256 { get; init; } = string.Empty;
    public double EntryExpectedDurationMs { get; init; } = -1.0;
    public double MainRouteExpectedDurationMs { get; init; } = -1.0;
    public double TotalExpectedRouteDurationMs { get; init; } = -1.0;

    // ---- Marco 2B.10.18.1 §FASE A/B: observabilidade de segmento na mesma area e motivo completo ----
    public string RouteBuildStatus { get; init; } = "CERTIFIED";
    public string RouteBuildReason { get; init; } = "CERTIFIED";
    public string FinalSegmentStatus { get; init; } = string.Empty;
    public string FinalSegmentReason { get; init; } = string.Empty;
    public int TargetAreaId { get; init; } = -1;
    public bool SameAreaDirectRoute { get; init; }
    public double DirectSegmentDistance { get; init; } = -1.0;
    public bool DirectSegmentCertified { get; init; }

    public bool HasEntrySegment =>
        EntryWaypointSequence != null && EntryWaypointSequence.Count > 1;

    public bool IsValidForBinding =>
        !string.IsNullOrWhiteSpace(RouteId)
        && !string.IsNullOrWhiteSpace(RouteVersion)
        && !string.IsNullOrWhiteSpace(TargetSpotId)
        && Waypoints != null
        && Waypoints.Count >= 2
        && TransitionWaypoints != null
        && TransitionWaypoints.Count == Waypoints.Count
        && WaypointSequenceSha256.Length == 64
        && CandidateRouteSha256.Length == 64
        && SegmentCertification != null
        && SegmentCertification.AllCertified
        && SegmentCertification.FinalSegmentCertified
        && (!HasEntrySegment
            || (EntryCertification != null
                && EntryCertification.Executable
                && EntryWaypointSequenceSha256.Length == 64))
        && TransitionWaypoints.All(t => !BlockedAreasSet.Contains(t.NavMeshArea));
}

/// <summary>
/// Snapshot da rota efetivamente vinculada na sessao do OpeningRouteCanaryController.
/// </summary>
public sealed record BoundNeuralSessionRoute
{
    public string SessionId { get; init; } = string.Empty;
    public string RouteId { get; init; } = string.Empty;
    public string RouteVersion { get; init; } = string.Empty;
    public string TargetSpotId { get; init; } = string.Empty;
    public int WaypointCount { get; init; }
    public string WaypointSequenceSha256 { get; init; } = string.Empty;
    public string CandidateRouteSha256 { get; init; } = string.Empty;
    public bool CandidateRouteApplied { get; init; }
    public string RouteSource { get; init; } = string.Empty;
    public string RouteBuilder { get; init; } = string.Empty;
    public string RouteCertificationSummary { get; init; } = string.Empty;
    public IReadOnlyList<int> BlockedAreas { get; init; } = Array.Empty<int>();
    public IReadOnlyList<string> BlockedEdges { get; init; } = Array.Empty<string>();
    public string FirstWaypoint { get; init; } = string.Empty;
    public string FinalWaypoint { get; init; } = string.Empty;
    public IReadOnlyList<RouteWaypoint> Waypoints { get; init; } = Array.Empty<RouteWaypoint>();

    public static BoundNeuralSessionRoute FromPrepared(PreparedNeuralRoute prepared, string sessionId) => new()
    {
        SessionId = sessionId,
        RouteId = prepared.RouteId,
        RouteVersion = prepared.RouteVersion,
        TargetSpotId = prepared.TargetSpotId,
        WaypointCount = prepared.Waypoints.Count,
        WaypointSequenceSha256 = prepared.WaypointSequenceSha256,
        CandidateRouteSha256 = prepared.CandidateRouteSha256,
        CandidateRouteApplied = prepared.CandidateRouteApplied,
        RouteSource = prepared.RouteSource,
        RouteBuilder = prepared.RouteBuilder,
        RouteCertificationSummary = prepared.RouteCertificationSummary,
        BlockedAreas = prepared.BlockedAreas,
        BlockedEdges = prepared.BlockedEdges,
        FirstWaypoint = prepared.FirstWaypoint,
        FinalWaypoint = prepared.FinalWaypoint,
        Waypoints = prepared.Waypoints,
    };
}

/// <summary>
/// Resultado do gate obrigatorio DiagnosticRouteParity (replay vs autoridade).
/// </summary>
public sealed record DiagnosticRouteParityResult
{
    public bool RouteParity { get; init; }
    public string FailureReason { get; init; } = string.Empty;
    public bool RouteIdMatch { get; init; }
    public bool VersionMatch { get; init; }
    public bool TargetMatch { get; init; }
    public bool WaypointCountMatch { get; init; }
    public bool WaypointHashMatch { get; init; }
    public bool RouteHashMatch { get; init; }
    public bool BlockedAreasMatch { get; init; }
    public bool BlockedEdgesMatch { get; init; }
    public bool CertificationMatch { get; init; }
    public bool CoordinatesWithinTolerance { get; init; }
    public double MaxCoordinateDeltaUnits { get; init; }
}

public static class DiagnosticRouteParity
{
    public const double CoordinateToleranceUnits = 0.01;

    public static DiagnosticRouteParityResult Evaluate(PreparedNeuralRoute? replayRoute, PreparedNeuralRoute? authorityRoute)
    {
        if (replayRoute == null || authorityRoute == null)
        {
            return Fail(replayRoute == null ? "REPLAY_ROUTE_NULL" : "AUTHORITY_ROUTE_NULL");
        }
        if (!replayRoute.IsValidForBinding || !authorityRoute.IsValidForBinding)
        {
            return Fail(!replayRoute.IsValidForBinding ? "REPLAY_ROUTE_INVALID" : "AUTHORITY_ROUTE_INVALID");
        }

        bool routeIdMatch = string.Equals(replayRoute.RouteId, authorityRoute.RouteId, StringComparison.Ordinal);
        bool versionMatch = string.Equals(replayRoute.RouteVersion, authorityRoute.RouteVersion, StringComparison.Ordinal);
        bool targetMatch = string.Equals(replayRoute.TargetSpotId, authorityRoute.TargetSpotId, StringComparison.OrdinalIgnoreCase);
        bool wpCountMatch = replayRoute.Waypoints.Count == authorityRoute.Waypoints.Count;
        bool wpHashMatch = string.Equals(replayRoute.WaypointSequenceSha256, authorityRoute.WaypointSequenceSha256, StringComparison.Ordinal);
        bool routeHashMatch = string.Equals(replayRoute.CandidateRouteSha256, authorityRoute.CandidateRouteSha256, StringComparison.Ordinal);
        bool blockedAreasMatch = replayRoute.BlockedAreas.SequenceEqual(authorityRoute.BlockedAreas);
        bool blockedEdgesMatch = replayRoute.BlockedEdges.SequenceEqual(authorityRoute.BlockedEdges, StringComparer.Ordinal);
        bool certMatch = string.Equals(replayRoute.RouteCertificationSummary, authorityRoute.RouteCertificationSummary, StringComparison.Ordinal)
            && replayRoute.SegmentCertification.AllCertified == authorityRoute.SegmentCertification.AllCertified
            && replayRoute.SegmentCertification.FinalSegmentCertified == authorityRoute.SegmentCertification.FinalSegmentCertified;

        double maxDelta = ComputeMaxCoordinateDelta(replayRoute.Waypoints, authorityRoute.Waypoints);
        bool coordsOk = wpCountMatch && !double.IsNaN(maxDelta) && maxDelta <= CoordinateToleranceUnits;

        bool ok = routeIdMatch && versionMatch && targetMatch && wpCountMatch && wpHashMatch
            && routeHashMatch && blockedAreasMatch && blockedEdgesMatch && certMatch && coordsOk;

        string fail = string.Empty;
        if (!ok)
        {
            var reasons = new List<string>();
            if (!routeIdMatch) reasons.Add($"route_id:{replayRoute.RouteId}!={authorityRoute.RouteId}");
            if (!versionMatch) reasons.Add($"version:{replayRoute.RouteVersion}!={authorityRoute.RouteVersion}");
            if (!targetMatch) reasons.Add($"target:{replayRoute.TargetSpotId}!={authorityRoute.TargetSpotId}");
            if (!wpCountMatch) reasons.Add($"wp_count:{replayRoute.Waypoints.Count}!={authorityRoute.Waypoints.Count}");
            if (!wpHashMatch) reasons.Add("wp_hash_mismatch");
            if (!routeHashMatch) reasons.Add("route_hash_mismatch");
            if (!blockedAreasMatch) reasons.Add("blocked_areas_mismatch");
            if (!blockedEdgesMatch) reasons.Add("blocked_edges_mismatch");
            if (!certMatch) reasons.Add("certification_mismatch");
            if (!coordsOk) reasons.Add($"coord_delta={maxDelta:F4}");
            fail = string.Join(";", reasons);
        }

        return new DiagnosticRouteParityResult
        {
            RouteParity = ok,
            FailureReason = fail,
            RouteIdMatch = routeIdMatch,
            VersionMatch = versionMatch,
            TargetMatch = targetMatch,
            WaypointCountMatch = wpCountMatch,
            WaypointHashMatch = wpHashMatch,
            RouteHashMatch = routeHashMatch,
            BlockedAreasMatch = blockedAreasMatch,
            BlockedEdgesMatch = blockedEdgesMatch,
            CertificationMatch = certMatch,
            CoordinatesWithinTolerance = coordsOk,
            MaxCoordinateDeltaUnits = Math.Round(maxDelta, 6),
        };
    }

    public static DiagnosticRouteParityResult VerifyAgainstCanonicalReplayReference(
        PreparedNeuralRoute? authorityRoute,
        NavMeshGraph? navMesh,
        string spotSector,
        float targetX, float targetY, float targetZ)
    {
        if (authorityRoute == null)
        {
            return Fail("AUTHORITY_ROUTE_NULL");
        }
        if (!PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
                authorityRoute.TargetSpotId,
                spotSector,
                targetX, targetY, targetZ,
                targetX, targetY, targetZ,
                navMesh,
                out var replayRef,
                out string buildErr))
        {
            return Fail("REPLAY_REFERENCE_BUILD_FAILED:" + buildErr);
        }
        return Evaluate(replayRef, authorityRoute);
    }

    public static DiagnosticRouteParityResult VerifyBoundSession(PreparedNeuralRoute? prepared, BoundNeuralSessionRoute? bound)
    {
        if (prepared == null || bound == null)
        {
            return Fail(prepared == null ? "PREPARED_ROUTE_NULL" : "BOUND_SESSION_NULL");
        }

        bool routeIdMatch = string.Equals(prepared.RouteId, bound.RouteId, StringComparison.Ordinal);
        bool versionMatch = string.Equals(prepared.RouteVersion, bound.RouteVersion, StringComparison.Ordinal);
        bool targetMatch = string.Equals(prepared.TargetSpotId, bound.TargetSpotId, StringComparison.OrdinalIgnoreCase);
        bool wpCountMatch = prepared.Waypoints.Count == bound.WaypointCount && bound.Waypoints.Count == prepared.Waypoints.Count;
        bool wpHashMatch = string.Equals(prepared.WaypointSequenceSha256, bound.WaypointSequenceSha256, StringComparison.Ordinal);
        bool routeHashMatch = string.Equals(prepared.CandidateRouteSha256, bound.CandidateRouteSha256, StringComparison.Ordinal);
        bool blockedAreasMatch = prepared.BlockedAreas.SequenceEqual(bound.BlockedAreas);
        bool blockedEdgesMatch = prepared.BlockedEdges.SequenceEqual(bound.BlockedEdges, StringComparer.Ordinal);
        bool certMatch = string.Equals(prepared.RouteCertificationSummary, bound.RouteCertificationSummary, StringComparison.Ordinal);
        double maxDelta = ComputeMaxCoordinateDelta(prepared.Waypoints, bound.Waypoints);
        bool coordsOk = wpCountMatch && !double.IsNaN(maxDelta) && maxDelta <= CoordinateToleranceUnits;

        bool ok = routeIdMatch && versionMatch && targetMatch && wpCountMatch && wpHashMatch
            && routeHashMatch && blockedAreasMatch && blockedEdgesMatch && certMatch && coordsOk;

        string fail = ok ? string.Empty :
            $"SESSION_PARITY_MISMATCH:id={routeIdMatch},ver={versionMatch},tgt={targetMatch},wpc={wpCountMatch},wph={wpHashMatch},rh={routeHashMatch},ba={blockedAreasMatch},be={blockedEdgesMatch},cert={certMatch},coords={coordsOk}";

        return new DiagnosticRouteParityResult
        {
            RouteParity = ok,
            FailureReason = fail,
            RouteIdMatch = routeIdMatch,
            VersionMatch = versionMatch,
            TargetMatch = targetMatch,
            WaypointCountMatch = wpCountMatch,
            WaypointHashMatch = wpHashMatch,
            RouteHashMatch = routeHashMatch,
            BlockedAreasMatch = blockedAreasMatch,
            BlockedEdgesMatch = blockedEdgesMatch,
            CertificationMatch = certMatch,
            CoordinatesWithinTolerance = coordsOk,
            MaxCoordinateDeltaUnits = Math.Round(maxDelta, 6),
        };
    }

    private static double ComputeMaxCoordinateDelta(IReadOnlyList<RouteWaypoint> a, IReadOnlyList<RouteWaypoint> b)
    {
        if (a.Count != b.Count) return double.PositiveInfinity;
        double maxDelta = 0.0;
        for (int i = 0; i < a.Count; i++)
        {
            double d = Math.Max(Math.Abs(a[i].X - b[i].X), Math.Max(Math.Abs(a[i].Y - b[i].Y), Math.Abs(a[i].Z - b[i].Z)));
            if (double.IsNaN(d)) return double.NaN;
            if (d > maxDelta) maxDelta = d;
        }
        return maxDelta;
    }

    private static DiagnosticRouteParityResult Fail(string reason) => new()
    {
        RouteParity = false,
        FailureReason = reason,
        MaxCoordinateDeltaUnits = double.PositiveInfinity,
    };
}

/// <summary>
/// Diagnostico causal completo do build de rota TR (Marco 2B.10.18.1 §FASE B).
/// Nunca descarta o motivo: mesmo em falha, RouteBuildReason e FinalSegmentReason sao concretos.
/// </summary>
public sealed record TrRouteBuildDiagnostics
{
    public bool Built { get; init; }
    public string RouteBuildStatus { get; init; } = string.Empty;
    public string RouteBuildReason { get; init; } = string.Empty;
    public string FinalSegmentStatus { get; init; } = string.Empty;
    public string FinalSegmentReason { get; init; } = string.Empty;
    public int EntryAreaId { get; init; } = -1;
    public int TargetAreaId { get; init; } = -1;
    public bool SameArea { get; init; }
    public double DirectSegmentDistance { get; init; } = -1.0;
    public bool DirectSegmentCertified { get; init; }
    public bool RouteCertified { get; init; }
    public bool EntryCertified { get; init; }
    public bool BudgetFits { get; init; }
    public double BudgetMarginMs { get; init; } = -1.0;
    public int WaypointCount { get; init; }
    public string RouteHash { get; init; } = string.Empty;
}

/// <summary>
/// Construtor deterministico e sem dependencia de flags de ambiente da PreparedNeuralRoute CT.
/// Replay diagnostico e handoff autoritativo CT_SINGLE consomem exatamente o mesmo builder.
/// </summary>
public static partial class PreparedNeuralRouteBuilder
{
    public const string BuilderName = "PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute";
    /// <summary>Marco 2B.10.18 - mesmo executor, lado TR. Nao altera nenhuma rota CT.</summary>
    public const string TrBuilderName = "PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute";

    private sealed record TemplateKey(
        string Side,
        string SpotId,
        string Sector,
        float TargetX,
        float TargetY,
        float TargetZ,
        int NavMeshHash,
        int NavMeshAreaCount);

    private sealed class CanonicalTemplate
    {
        public string RouteId { get; init; } = string.Empty;
        public string RouteVersion { get; init; } = PreparedNeuralRoute.CurrentRouteVersion;
        public string TargetSpotId { get; init; } = string.Empty;
        public string TargetSector { get; init; } = string.Empty;
        public string AllowedCorridor { get; init; } = string.Empty;
        public IReadOnlyList<string> ForbiddenCorridors { get; init; } = Array.Empty<string>();
        public IReadOnlyList<RouteWaypoint> Waypoints { get; init; } = Array.Empty<RouteWaypoint>();
        public IReadOnlyList<RouteTransitionWaypoint> TransitionWaypoints { get; init; } = Array.Empty<RouteTransitionWaypoint>();
        public string WaypointSequenceSha256 { get; init; } = string.Empty;
        public string CandidateRouteSha256 { get; init; } = string.Empty;
        public bool CandidateRouteApplied { get; init; }
        public string RouteSource { get; init; } = string.Empty;
        public RouteCertificationReport SegmentCertification { get; init; } = new();
        public string RouteCertificationSummary { get; init; } = string.Empty;
        public IReadOnlyList<int> BlockedAreas { get; init; } = Array.Empty<int>();
        public IReadOnlyList<string> BlockedEdges { get; init; } = Array.Empty<string>();
        public IReadOnlySet<int> BlockedAreasSet { get; init; } = new HashSet<int>();
        public string FirstWaypoint { get; init; } = string.Empty;
        public string FinalWaypoint { get; init; } = string.Empty;
        public RouteWaypoint WeaponReadyWaypoint { get; init; } = new();
        public RouteWaypoint FirstThreatLine { get; init; } = new();
        public string FirstPreaimTarget { get; init; } = string.Empty;
        public string ConflictGroup { get; init; } = string.Empty;
        public string FinalSegmentStatus { get; init; } = string.Empty;
        public string FinalSegmentReason { get; init; } = string.Empty;
        public int FinalEntryAreaId { get; init; } = -1;
        public int FinalTargetAreaId { get; init; } = -1;
        public bool DirectSegmentCertified { get; init; }
    }

    private static readonly ConcurrentDictionary<TemplateKey, (bool Ok, CanonicalTemplate? Template, string FailureReason)> TemplateCache = new();
    private static readonly ConcurrentDictionary<TemplateKey, (bool Ok, CanonicalTemplate? Template, string FailureReason, CanonicalTemplate? PartialCandidate)> TrTemplateCache = new();

    public static bool TryBuildCtCandidateRoute(
        string targetSpotId,
        string spotSector,
        float startX, float startY, float startZ,
        float targetX, float targetY, float targetZ,
        NavMeshGraph? navMesh,
        out PreparedNeuralRoute? route,
        out string failureReason) =>
        TryBuildCandidateRoute("CT", BuilderName, targetSpotId, spotSector,
            startX, startY, startZ, targetX, targetY, targetZ, navMesh, out route, out failureReason);

    /// <summary>
    /// Marco 2B.10.18 §FASE E + Marco 2B.10.18.1 §FASE A/B - rota candidata TR com
    /// diagnostico completo de construcao e segmento final na mesma area.
    /// Nao altera o caminho CT e nao concede autoridade.
    /// </summary>
    public static bool TryBuildTrCandidateRoute(
        string targetSpotId,
        string spotSector,
        float startX, float startY, float startZ,
        float targetX, float targetY, float targetZ,
        NavMeshGraph? navMesh,
        out PreparedNeuralRoute? route,
        out string failureReason)
    {
        bool ok = TryBuildTrCandidateRoute(
            targetSpotId, spotSector,
            startX, startY, startZ, targetX, targetY, targetZ,
            navMesh, out route, out TrRouteBuildDiagnostics diag);
        failureReason = ok ? string.Empty : (string.IsNullOrWhiteSpace(diag.RouteBuildReason) ? "BUILD_FAILED:UNKNOWN" : diag.RouteBuildReason);
        return ok;
    }

    public static bool TryBuildTrCandidateRoute(
        string targetSpotId,
        string spotSector,
        float startX, float startY, float startZ,
        float targetX, float targetY, float targetZ,
        NavMeshGraph? navMesh,
        out PreparedNeuralRoute? route,
        out TrRouteBuildDiagnostics diagnostics)
    {
        route = null;
        if (navMesh == null)
        {
            diagnostics = FailTrDiag(-1, -1, false, -1.0, "BUILD_FAILED", "NAVMESH_UNAVAILABLE", "BUILD_FAILED", "BUILD_FAILED:NAVMESH_UNAVAILABLE");
            return false;
        }
        if (string.IsNullOrWhiteSpace(targetSpotId))
        {
            diagnostics = FailTrDiag(-1, -1, false, -1.0, "BUILD_FAILED", "TARGET_SPOT_EMPTY", "BUILD_FAILED", "BUILD_FAILED:TARGET_SPOT_EMPTY");
            return false;
        }
        if (!float.IsFinite(startX) || !float.IsFinite(startY) || !float.IsFinite(startZ)
            || !float.IsFinite(targetX) || !float.IsFinite(targetY) || !float.IsFinite(targetZ))
        {
            diagnostics = FailTrDiag(-1, -1, false, -1.0, "BUILD_FAILED", "NAN_COORDINATES", "BUILD_FAILED", "BUILD_FAILED:NAN_COORDINATES");
            return false;
        }
        string normSpot = targetSpotId.Trim();
        if (!OpeningRouteCanaryAllowlist.IsAllowlisted("TR", normSpot))
        {
            diagnostics = FailTrDiag(-1, -1, false, Math.Round(Dist3(startX, startY, startZ, targetX, targetY, targetZ), 2),
                "BUILD_FAILED", "SPOT_NOT_ALLOWLISTED", "BUILD_FAILED", "BUILD_FAILED:SPOT_NOT_ALLOWLISTED");
            return false;
        }

        string normSector = spotSector ?? string.Empty;
        double directDist = Math.Round(Dist3(startX, startY, startZ, targetX, targetY, targetZ), 2);
        var pStart = navMesh.ProjectPoint(startX, startY, startZ, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var pTarget = navMesh.ProjectPoint(targetX, targetY, targetZ, PositioningV3SegmentCertifier.WaypointSnapUnits);

        // Resolver template TR cacheado (sucesso completo ou candidato parcial p/ sufixo e areas proibidas).
        var cacheKey = new TemplateKey(
            "TR",
            normSpot.ToLowerInvariant(),
            normSector,
            targetX, targetY, targetZ,
            RuntimeHelpers.GetHashCode(navMesh),
            navMesh.AreaCount);
        var trCached = TrTemplateCache.GetOrAdd(cacheKey, k => BuildTrCanonicalTemplateWithPartial(
            normSpot, normSector, k.TargetX, k.TargetY, k.TargetZ, navMesh));
        var metaTpl = trCached.Template ?? trCached.PartialCandidate;
        IReadOnlySet<int> forbiddenSet = metaTpl?.BlockedAreasSet ?? PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas;
        string tplFinalStatus = metaTpl?.FinalSegmentStatus ?? "BUILD_FAILED";
        string tplFinalReason = !string.IsNullOrWhiteSpace(metaTpl?.FinalSegmentReason)
            ? metaTpl!.FinalSegmentReason
            : trCached.FailureReason;

        // CASO 1: Start e Target na mesma area NavMesh -> certificacao direta [EntryPoint, TargetPoint].
        if (pStart.AreaId > 0 && pTarget.AreaId > 0 && pStart.WithinMaxSnap && pTarget.WithinMaxSnap
            && pStart.AreaId == pTarget.AreaId)
        {
            var directBuild = PositioningV3CandidateRouteCatalog.CertifyDirectSameAreaSegment(
                normSpot, startX, startY, startZ, targetX, targetY, targetZ, navMesh, forbiddenSet);
            if (!directBuild.Built || directBuild.Status != SameAreaSegmentStatus.DIRECT_SEGMENT_CERTIFIED)
            {
                string failReason = !string.IsNullOrWhiteSpace(directBuild.FinalSegmentReason)
                    ? directBuild.FinalSegmentReason
                    : (!string.IsNullOrWhiteSpace(directBuild.Reason) ? directBuild.Reason : "DIRECT_SEGMENT_UNCERTIFIED:UNKNOWN");
                diagnostics = FailTrDiag(
                    pStart.AreaId, pTarget.AreaId, sameArea: true, directDist,
                    "DIRECT_SEGMENT_UNCERTIFIED", failReason,
                    directBuild.FinalSegmentStatus, failReason);
                return false;
            }

            var builtDirect = BuildDirectSameAreaTrRoute(
                normSpot, normSector, startX, startY, startZ, targetX, targetY, targetZ,
                pStart, pTarget, directBuild, metaTpl, navMesh);
            if (builtDirect.Route == null)
            {
                diagnostics = FailTrDiag(
                    pStart.AreaId, pTarget.AreaId, sameArea: true, directDist,
                    "DIRECT_SEGMENT_UNCERTIFIED", builtDirect.FailureReason,
                    directBuild.FinalSegmentStatus, builtDirect.FailureReason);
                return false;
            }

            route = builtDirect.Route;
            double directMargin = PositioningV3CtSingleAuthorityCoordinator
                .ComputeTotalRouteBudgetMarginMs(route.TotalExpectedRouteDurationMs);
            diagnostics = new TrRouteBuildDiagnostics
            {
                Built = true,
                RouteBuildStatus = "DIRECT_SEGMENT_CERTIFIED",
                RouteBuildReason = "DIRECT_SEGMENT_CERTIFIED",
                FinalSegmentStatus = directBuild.FinalSegmentStatus,
                FinalSegmentReason = directBuild.FinalSegmentReason,
                EntryAreaId = pStart.AreaId,
                TargetAreaId = pTarget.AreaId,
                SameArea = true,
                DirectSegmentDistance = directDist,
                DirectSegmentCertified = true,
                RouteCertified = route.SegmentCertification.AllCertified && route.SegmentCertification.FinalSegmentCertified,
                EntryCertified = route.EntryCertification?.Executable == true,
                BudgetFits = directMargin >= 0.0,
                BudgetMarginMs = directMargin,
                WaypointCount = route.Waypoints.Count,
                RouteHash = route.CandidateRouteSha256,
            };
            return true;
        }

        // CASO 2a: Template completo certificado em todas as arestas.
        if (trCached.Ok && trCached.Template != null)
        {
            var fullTry = BuildFromCanonicalTemplate(
                TrBuilderName, isTr: true, trCached.Template,
                startX, startY, startZ, navMesh,
                out var fullRoute, out string fullFail);
            if (fullTry && fullRoute != null)
            {
                double marginMs = PositioningV3CtSingleAuthorityCoordinator
                    .ComputeTotalRouteBudgetMarginMs(fullRoute.TotalExpectedRouteDurationMs);
                bool entryOk = fullRoute.EntryCertification?.Executable == true;
                bool segOk = fullRoute.SegmentCertification.AllCertified && fullRoute.SegmentCertification.FinalSegmentCertified;
                if (entryOk && segOk)
                {
                    route = fullRoute;
                    diagnostics = new TrRouteBuildDiagnostics
                    {
                        Built = true,
                        RouteBuildStatus = "CERTIFIED",
                        RouteBuildReason = "CERTIFIED",
                        FinalSegmentStatus = trCached.Template.FinalSegmentStatus,
                        FinalSegmentReason = trCached.Template.FinalSegmentReason,
                        EntryAreaId = pStart.AreaId,
                        TargetAreaId = pTarget.AreaId,
                        SameArea = false,
                        DirectSegmentDistance = directDist,
                        DirectSegmentCertified = false,
                        RouteCertified = true,
                        EntryCertified = true,
                        BudgetFits = marginMs >= 0.0,
                        BudgetMarginMs = marginMs,
                        WaypointCount = fullRoute.Waypoints.Count,
                        RouteHash = fullRoute.CandidateRouteSha256,
                    };
                    return true;
                }
            }
        }

        // CASO 2b: Bot ja ultrapassou prefixo ou gargalo a montante -> tentar sufixo certificado a frente.
        if (metaTpl != null && metaTpl.Waypoints.Count >= 3)
        {
            if (TryBuildForwardSuffixTrRoute(
                    metaTpl, startX, startY, startZ, navMesh, directDist, pStart.AreaId, pTarget.AreaId,
                    out var suffixRoute, out var suffixDiag))
            {
                route = suffixRoute;
                diagnostics = suffixDiag!;
                return true;
            }
        }

        // Falha propagada com motivo completo e nunca vazio.
        string rootReason = !trCached.Ok
            ? (!string.IsNullOrWhiteSpace(trCached.FailureReason) ? trCached.FailureReason : "CANONICAL_TEMPLATE_FAILED")
            : "ENTRY_OR_ROUTE_NOT_CERTIFIED";
        if (trCached.Ok && trCached.Template != null)
        {
            var tmpMain = new PreparedNeuralRoute
            {
                RouteId = trCached.Template.RouteId,
                RouteVersion = trCached.Template.RouteVersion,
                TargetSpotId = trCached.Template.TargetSpotId,
                TargetSector = trCached.Template.TargetSector,
                Waypoints = trCached.Template.Waypoints,
            };
            var ec = PositioningV3GrantEntryCertifier.Certify(
                "prepared_route_builder", 0, 0, 0,
                new[] { startX, startY, startZ }, tmpMain, navMesh, trCached.Template.BlockedAreasSet);
            rootReason = !ec.Executable && !string.IsNullOrWhiteSpace(ec.FailureReason)
                ? $"ENTRY_SEGMENT_NOT_CERTIFIED:{ec.FailureReason}"
                : rootReason;
        }

        diagnostics = FailTrDiag(
            pStart.AreaId, pTarget.AreaId, sameArea: false, directDist,
            "BUILD_FAILED", rootReason, tplFinalStatus, tplFinalReason);
        return false;
    }

    private static TrRouteBuildDiagnostics FailTrDiag(
        int entryAreaId, int targetAreaId, bool sameArea, double directDist,
        string status, string reason, string finalStatus, string finalReason) => new()
    {
        Built = false,
        RouteBuildStatus = string.IsNullOrWhiteSpace(status) ? "BUILD_FAILED" : status,
        RouteBuildReason = string.IsNullOrWhiteSpace(reason) ? "BUILD_FAILED:UNKNOWN" : reason,
        FinalSegmentStatus = string.IsNullOrWhiteSpace(finalStatus) ? "BUILD_FAILED" : finalStatus,
        FinalSegmentReason = string.IsNullOrWhiteSpace(finalReason) ? "BUILD_FAILED:UNKNOWN" : finalReason,
        EntryAreaId = entryAreaId,
        TargetAreaId = targetAreaId,
        SameArea = sameArea,
        DirectSegmentDistance = directDist,
        DirectSegmentCertified = false,
        RouteCertified = false,
        EntryCertified = false,
        BudgetFits = false,
        BudgetMarginMs = -1.0,
        WaypointCount = 0,
        RouteHash = string.Empty,
    };

    private static bool TryBuildCandidateRoute(
        string side,
        string builderName,
        string targetSpotId,
        string spotSector,
        float startX, float startY, float startZ,
        float targetX, float targetY, float targetZ,
        NavMeshGraph? navMesh,
        out PreparedNeuralRoute? route,
        out string failureReason)
    {
        route = null;
        failureReason = string.Empty;

        if (navMesh == null)
        {
            failureReason = "NAVMESH_UNAVAILABLE";
            return false;
        }
        if (string.IsNullOrWhiteSpace(targetSpotId))
        {
            failureReason = "TARGET_SPOT_EMPTY";
            return false;
        }
        if (float.IsNaN(startX) || float.IsNaN(startY) || float.IsNaN(startZ)
            || float.IsNaN(targetX) || float.IsNaN(targetY) || float.IsNaN(targetZ))
        {
            failureReason = "NAN_COORDINATES";
            return false;
        }
        if (!OpeningRouteCanaryAllowlist.IsAllowlisted(side, targetSpotId))
        {
            failureReason = "SPOT_NOT_ALLOWLISTED";
            return false;
        }

        string normSpot = targetSpotId.Trim();
        string normSector = spotSector ?? string.Empty;
        var cacheKey = new TemplateKey(
            side,
            normSpot.ToLowerInvariant(),
            normSector,
            targetX, targetY, targetZ,
            RuntimeHelpers.GetHashCode(navMesh),
            navMesh.AreaCount);

        var cached = TemplateCache.GetOrAdd(cacheKey, k => BuildCanonicalTemplate(
            side, normSpot, normSector, k.TargetX, k.TargetY, k.TargetZ, navMesh));

        if (!cached.Ok || cached.Template == null)
        {
            failureReason = cached.FailureReason;
            return false;
        }

        var tpl = cached.Template;
        return BuildFromCanonicalTemplate(
            builderName,
            string.Equals(side, "TR", StringComparison.OrdinalIgnoreCase),
            tpl, startX, startY, startZ, navMesh, out route, out failureReason);
    }

    private static bool BuildFromCanonicalTemplate(
        string builderName,
        bool isTr,
        CanonicalTemplate tpl,
        float startX, float startY, float startZ,
        NavMeshGraph navMesh,
        out PreparedNeuralRoute? route,
        out string failureReason)
    {
        _ = isTr;
        route = null;
        failureReason = string.Empty;

        var mainWps = tpl.Waypoints;
        var mainTransitions = tpl.TransitionWaypoints;
        var mainOnly = new PreparedNeuralRoute
        {
            RouteId = tpl.RouteId,
            RouteVersion = tpl.RouteVersion,
            TargetSpotId = tpl.TargetSpotId,
            TargetSector = tpl.TargetSector,
            Waypoints = mainWps,
        };

        // Marco 2B.10.17.7 §2.3: certificacao da entrada a partir da posicao REAL.
        var entryCert = PositioningV3GrantEntryCertifier.Certify(
            "prepared_route_builder", 0, 0, 0,
            new[] { startX, startY, startZ }, mainOnly, navMesh, tpl.BlockedAreasSet);

        IReadOnlyList<RouteWaypoint> finalWps = mainWps;
        IReadOnlyList<RouteTransitionWaypoint> finalTransitions = mainTransitions;
        var entrySeq = new List<RouteWaypoint>
        {
            new() { Name = "entry_anchor", X = startX, Y = startY, Z = startZ }
        };
        double entryNavUnits = Dist3(startX, startY, startZ, mainWps[0].X, mainWps[0].Y, mainWps[0].Z);
        RouteCertificationReport finalCert = tpl.SegmentCertification;
        bool entryDensified = false;

        // Densificacao de entrada NAO e aplicada automaticamente ao template canonico:
        // alteraria hashes de rotas ja homologadas. A densificacao existe como candidata
        // explicita (PositioningV3EntryDensifier) e e habilitada somente por decisao C1
        // comprovada em replay. O gate de entrada usa a certificacao registrada acima.
        bool allowEntryDensification = false;
        if (allowEntryDensification && !entryCert.Executable)
        {
            bool structuralFailure =
                entryCert.FailureReason == "NAVMESH_UNAVAILABLE"
                || entryCert.FailureReason == "ROUTE_WITHOUT_WAYPOINTS"
                || entryCert.FailureReason == "INVALID_GRANT_POSITION"
                || entryCert.FailureReason == "GRANT_POSITION_NOT_PROJECTABLE"
                || entryCert.FailureReason == "FIRST_WAYPOINT_NOT_PROJECTABLE"
                || entryCert.FailureReason == "ENTRY_DEGENERATE_GEOMETRY"
                || entryCert.FailureReason == "ENTRY_SEGMENT_NO_NAVMESH_PATH"
                || entryCert.FailureReason == "ENTRY_SEGMENT_BLOCKED_EDGE"
                || entryCert.FailureReason == "ENTRY_PORTAL_INVALID"
                || entryCert.FailureReason == "ENTRY_CLEARANCE_OR_HEIGHT_INVALID"
                || entryCert.FailureReason == "ENTRY_FORBIDDEN_AREA";
            if (structuralFailure)
            {
                failureReason = "ENTRY_SEGMENT_NOT_CERTIFIED:" + entryCert.FailureReason;
                return false;
            }

            var densified = PositioningV3EntryDensifier.BuildDensifiedEntrySegment(
                startX, startY, startZ, mainOnly, navMesh, tpl.BlockedAreasSet);
            if (!densified.Success || densified.EntryWaypoints.Count < 2)
            {
                failureReason = "ENTRY_DENSIFICATION_FAILED:" + densified.FailureReason;
                return false;
            }

            string denseMode = "FLAT_PORTAL";
            var entryOnlyCert = PositioningV3SegmentCertifier.CertifyRoute(
                tpl.TargetSpotId, densified.EntryWaypoints, navMesh, tpl.BlockedAreasSet, tpl.RouteId, denseMode);
            if (!entryOnlyCert.AllCertified)
            {
                failureReason = "ENTRY_DENSIFIED_UNCERTIFIED:" + entryOnlyCert.FirstFailure;
                return false;
            }

            var combinedWps = new List<RouteWaypoint>(densified.EntryWaypoints.Count + mainWps.Count);
            var combinedTrans = new List<RouteTransitionWaypoint>(densified.EntryWaypoints.Count + mainWps.Count);
            for (int i = 0; i < densified.EntryWaypoints.Count - 1; i++)
            {
                var w = densified.EntryWaypoints[i];
                combinedWps.Add(new RouteWaypoint { Name = w.Name, X = w.X, Y = w.Y, Z = w.Z });
                var proj = navMesh.ProjectPoint(w.X, w.Y, w.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                combinedTrans.Add(new RouteTransitionWaypoint
                {
                    Name = w.Name,
                    X = w.X,
                    Y = w.Y,
                    Z = w.Z,
                    NavMeshArea = proj.AreaId,
                    TransitionType = TransitionWaypointType.FLAT_PORTAL,
                    ArrivalRadius = 60f,
                    ExitRadius = 70f,
                });
            }
            for (int i = 0; i < mainWps.Count; i++)
            {
                combinedWps.Add(mainWps[i]);
                combinedTrans.Add(mainTransitions[i]);
            }

            finalCert = PositioningV3SegmentCertifier.CertifyRoute(
                tpl.TargetSpotId, combinedWps, navMesh, tpl.BlockedAreasSet, tpl.RouteId, denseMode, combinedTrans);
            if (!finalCert.AllCertified || !finalCert.FinalSegmentCertified)
            {
                failureReason = "ENTRY_DENSIFIED_ROUTE_UNCERTIFIED:" + finalCert.FirstFailure;
                return false;
            }

            finalWps = combinedWps;
            finalTransitions = combinedTrans;
            entrySeq = densified.EntryWaypoints.ToList();
            entryNavUnits = densified.EntryNavDistance > 0.0 ? densified.EntryNavDistance : entryNavUnits;
            entryDensified = true;
        }

        double mainPolyUnits = ComputePolylineLength(mainWps[0].X, mainWps[0].Y, mainWps[0].Z, mainWps);
        double entryMs = Math.Round(1000.0 * entryNavUnits / 235.0, 3);
        double mainMs = Math.Round(1000.0 * mainPolyUnits / 235.0, 3);
        double totalMs = Math.Round(entryMs + mainMs, 3);
        double expSec = Math.Max(2.0, totalMs / 1000.0);
        double expDist = Math.Round(entryNavUnits + mainPolyUnits, 1);
        double deadlineSec = expSec * 1.45 + 1.8;
        double knifeFrac = string.Equals(tpl.AllowedCorridor, "CT_A_TICKET", StringComparison.OrdinalIgnoreCase) ? 0.62
            : string.Equals(tpl.AllowedCorridor, "CT_JUNGLE_STAIRS", StringComparison.OrdinalIgnoreCase) ? 0.58
            : string.Equals(tpl.AllowedCorridor, "CT_MID_WINDOW", StringComparison.OrdinalIgnoreCase) ? 0.56
            : string.Equals(tpl.AllowedCorridor, "CT_B_SHORT_MID", StringComparison.OrdinalIgnoreCase) ? 0.65
            : 0.64;

        string entrySeqHash = ComputeWaypointSequenceSha256(entrySeq);
        string mainSeqHash = ComputeWaypointSequenceSha256(mainWps, mainTransitions);
        string wpSeqHash = entryDensified
            ? ComputeWaypointSequenceSha256(finalWps, finalTransitions)
            : tpl.WaypointSequenceSha256;
        var frozenWps = Array.AsReadOnly(finalWps.ToArray());
        var frozenTrans = Array.AsReadOnly(finalTransitions.ToArray());
        string source = entryDensified ? "POSITIONING_V3_ENTRY_DENSIFIED" : tpl.RouteSource;
        string certSummary = entryDensified
            ? $"CERTIFIED;segments={finalCert.Segments.Count};final_certified={finalCert.FinalSegmentCertified};" +
              $"entry_densified=true;entry_wps={entrySeq.Count};waypoints={frozenWps.Count}"
            : tpl.RouteCertificationSummary;
        string routeHash = entryDensified
            ? ComputeCandidateRouteSha256(
                tpl.RouteId, PreparedNeuralRoute.CurrentRouteVersion, tpl.TargetSpotId,
                wpSeqHash, tpl.BlockedAreas, tpl.BlockedEdges, certSummary)
            : tpl.CandidateRouteSha256;

        var first = frozenWps[0];
        var tail = frozenWps[^1];

        route = new PreparedNeuralRoute
        {
            RouteId = tpl.RouteId,
            RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
            TargetSpotId = tpl.TargetSpotId,
            TargetSector = tpl.TargetSector,
            AllowedCorridor = tpl.AllowedCorridor,
            ForbiddenCorridors = tpl.ForbiddenCorridors,
            Waypoints = frozenWps,
            TransitionWaypoints = frozenTrans,
            WaypointSequenceSha256 = wpSeqHash,
            CandidateRouteSha256 = routeHash,
            CandidateRouteApplied = tpl.CandidateRouteApplied || entryDensified,
            RouteSource = source,
            RouteBuilder = builderName,
            SegmentCertification = finalCert,
            RouteCertificationSummary = certSummary,
            BlockedAreas = tpl.BlockedAreas,
            BlockedEdges = tpl.BlockedEdges,
            BlockedAreasSet = tpl.BlockedAreasSet,
            FirstWaypoint = FormatWaypointCoord(first),
            FinalWaypoint = FormatWaypointCoord(tail),
            ExpectedDistance = expDist,
            ExpectedDuration = TimeSpan.FromSeconds(expSec),
            DeadlineSeconds = Math.Round(deadlineSec, 2),
            KnifeAllowedUntil = Math.Round(expSec * knifeFrac, 2),
            WeaponReadyWaypoint = tpl.WeaponReadyWaypoint,
            FirstThreatLine = tpl.FirstThreatLine,
            FirstPreaimTarget = tpl.FirstPreaimTarget,
            ConflictGroup = tpl.ConflictGroup,

            GrantStartAreaId = entryCert.GrantAreaId,
            GrantStartPositionQuantized = PositioningV3GrantEntryCertifier.Quantize(startX, startY, startZ),
            EntryWaypointSequence = Array.AsReadOnly(entrySeq.ToArray()),
            EntryWaypointSequenceSha256 = entrySeqHash,
            EntryCertification = entryDensified
                ? PositioningV3GrantEntryCertifier.MarkDensifiedExecutable(
                    entryCert, entrySeq.Count, entryNavUnits)
                : entryCert,
            MainRouteWaypointSequence = Array.AsReadOnly(mainWps.ToArray()),
            MainRouteWaypointSequenceSha256 = mainSeqHash,
            FullRouteWaypointSequenceSha256 = wpSeqHash,
            EntryExpectedDurationMs = entryMs,
            MainRouteExpectedDurationMs = mainMs,
            TotalExpectedRouteDurationMs = totalMs,
            RouteBuildStatus = "CERTIFIED",
            RouteBuildReason = "CERTIFIED",
            FinalSegmentStatus = tpl.FinalSegmentStatus,
            FinalSegmentReason = tpl.FinalSegmentReason,
            TargetAreaId = tpl.FinalTargetAreaId,
            SameAreaDirectRoute = false,
            DirectSegmentDistance = -1.0,
            DirectSegmentCertified = false,
        };


        if (!route.IsValidForBinding)
        {
            route = null;
            failureReason = "PREPARED_ROUTE_VALIDATION_FAILED";
            return false;
        }
        return true;
    }

    private static (PreparedNeuralRoute? Route, string FailureReason) BuildDirectSameAreaTrRoute(
        string targetSpotId,
        string spotSector,
        float startX, float startY, float startZ,
        float targetX, float targetY, float targetZ,
        NavMeshProjectionResult pStart,
        NavMeshProjectionResult pTarget,
        CandidateFinalSegmentBuild directBuild,
        CanonicalTemplate? metaTpl,
        NavMeshGraph navMesh)
    {
        if (directBuild.Waypoints.Count < 2)
        {
            return (null, "DIRECT_SEGMENT_UNCERTIFIED:INSUFFICIENT_REPRESENTATION_WAYPOINTS");
        }

        // Representacao congelada na mesma area: [EntryPoint, TargetPoint].
        var frozenWps = Array.AsReadOnly(new[]
        {
            new RouteWaypoint { Name = "candidate_entry", X = pStart.ProjectedX, Y = pStart.ProjectedY, Z = pStart.ProjectedZ },
            new RouteWaypoint { Name = targetSpotId, X = targetX, Y = targetY, Z = targetZ },
        });
        var entryTr = directBuild.Waypoints[0];
        var targetTr = directBuild.Waypoints[^1];
        var frozenTrans = Array.AsReadOnly(new[]
        {
            entryTr,
            new RouteTransitionWaypoint
            {
                Name = targetSpotId,
                X = targetX, Y = targetY, Z = targetZ,
                NavMeshArea = pTarget.AreaId,
                TransitionType = targetTr.TransitionType,
                ApproachDirX = targetTr.ApproachDirX,
                ApproachDirY = targetTr.ApproachDirY,
                ApproachDirZ = targetTr.ApproachDirZ,
                ArrivalRadius = targetTr.ArrivalRadius,
                ExitRadius = targetTr.ExitRadius,
                MinimumForwardProgress = targetTr.MinimumForwardProgress,
                MaximumLateralError = targetTr.MaximumLateralError,
                MovementAction = targetTr.MovementAction,
                TimeoutSeconds = targetTr.TimeoutSeconds,
                NextWaypoint = string.Empty,
                RequiredClearance = targetTr.RequiredClearance,
                UseExactPortalSteering = targetTr.UseExactPortalSteering,
                RequireCrouch = targetTr.RequireCrouch,
                IsFinalApproachReachable = true,
            }
        });

        IReadOnlySet<int> forbiddenSet = metaTpl?.BlockedAreasSet ?? PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas;
        var blockedAreasSorted = forbiddenSet.OrderBy(a => a).ToArray();
        var blockedEdgesSorted = PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges
            .Select(e => $"{e.From}->{e.To}")
            .OrderBy(e => e, StringComparer.Ordinal)
            .ToArray();

        string canonicalRouteId = $"v3_candidate_tr_{targetSpotId.ToLowerInvariant()}_same_area";
        var segCert = PositioningV3SegmentCertifier.CertifyRoute(
            targetSpotId, frozenWps, navMesh, forbiddenSet, canonicalRouteId, "SITE_ENTRY");
        if (!segCert.AllCertified || !segCert.FinalSegmentCertified)
        {
            return (null, $"DIRECT_SEGMENT_UNCERTIFIED:{segCert.FirstFailure}");
        }

        // Semantica de nao-redespacho de EntryPoint: se o bot ja esta dentro da tolerancia do EntryPoint,
        // despacha diretamente TargetPoint.
        var dispatchedWps = PositioningV3CandidateRouteCatalog.ResolveDispatchedWaypoints(
            startX, startY, startZ, frozenWps);
        var nextWp = dispatchedWps[0];
        double distToNext = Dist3(startX, startY, startZ, nextWp.X, nextWp.Y, nextWp.Z);

        GrantEntrySegmentCertification entryCert;
        if (distToNext > 1e-3)
        {
            var dispatchRoute = new PreparedNeuralRoute
            {
                RouteId = canonicalRouteId,
                RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
                TargetSpotId = targetSpotId,
                TargetSector = spotSector,
                Waypoints = Array.AsReadOnly(dispatchedWps.ToArray()),
            };
            entryCert = PositioningV3GrantEntryCertifier.Certify(
                "prepared_route_builder", 0, 0, 0,
                new[] { startX, startY, startZ }, dispatchRoute, navMesh, forbiddenSet);
            if (!entryCert.Executable)
            {
                return (null, $"DIRECT_SEGMENT_UNCERTIFIED:ENTRY_{entryCert.FailureReason}");
            }
        }
        else
        {
            entryCert = new GrantEntrySegmentCertification
            {
                RunId = "prepared_route_builder",
                RouteId = canonicalRouteId,
                RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
                WaypointCount = frozenWps.Count,
                GrantPosition = new[] { startX, startY, startZ },
                GrantPositionQuantized = PositioningV3GrantEntryCertifier.Quantize(startX, startY, startZ),
                GrantAreaId = pStart.AreaId,
                GrantProjectionDistance = Math.Round(pStart.DeltaUnits, 2),
                FirstWaypointName = nextWp.Name,
                FirstWaypointPosition = new[] { nextWp.X, nextWp.Y, nextWp.Z },
                FirstWaypointAreaId = pTarget.AreaId,
                AreaPath = new[] { pStart.AreaId },
                AreaPathLength = 1,
                EdgesValidated = 0,
                MinPortalWidth = -1.0,
                MaxHeightDelta = Math.Round(Math.Abs(startZ - nextWp.Z), 2),
                NavPathLength = 0.0,
                PhysicalDistance = 0.0,
                NavDetourRatio = 1.0,
                LocomotionMode = "SITE_ENTRY",
                ExpectedEntryDurationMs = 0.0,
                Executable = true,
                FailureReason = string.Empty,
                ClassificationTag = "ENTRY_SAME_AREA_AT_TARGET",
                Nature = "REAL",
            };
        }

        double directDist = Math.Round(Dist3(startX, startY, startZ, targetX, targetY, targetZ), 2);
        double totalMs = Math.Max(1.0, Math.Round(1000.0 * directDist / PositioningV3GrantEntryCertifier.NominalSpeedUnitsPerSec, 3));
        if (PositioningV3CtSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(totalMs) < 0.0)
        {
            return (null, "DIRECT_SEGMENT_UNCERTIFIED:BUDGET_EXCEEDED");
        }

        var entrySeq = new[]
        {
            new RouteWaypoint { Name = "entry_anchor", X = startX, Y = startY, Z = startZ },
            nextWp,
        };
        string entrySeqHash = ComputeWaypointSequenceSha256(entrySeq);
        string wpSeqHash = ComputeWaypointSequenceSha256(frozenWps, frozenTrans);
        string certSummary = $"DIRECT_SEGMENT_CERTIFIED;area={pTarget.AreaId};representation={PositioningV3CandidateRouteCatalog.FrozenSameAreaRepresentation};waypoints=2";
        string routeHash = ComputeCandidateRouteSha256(
            canonicalRouteId, PreparedNeuralRoute.CurrentRouteVersion, targetSpotId,
            wpSeqHash, blockedAreasSorted, blockedEdgesSorted, certSummary);

        double expSec = Math.Max(2.0, totalMs / 1000.0);
        var built = new PreparedNeuralRoute
        {
            RouteId = canonicalRouteId,
            RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
            TargetSpotId = targetSpotId,
            TargetSector = metaTpl?.TargetSector ?? spotSector,
            AllowedCorridor = metaTpl?.AllowedCorridor ?? string.Empty,
            ForbiddenCorridors = metaTpl?.ForbiddenCorridors ?? Array.Empty<string>(),
            Waypoints = frozenWps,
            TransitionWaypoints = frozenTrans,
            WaypointSequenceSha256 = wpSeqHash,
            CandidateRouteSha256 = routeHash,
            CandidateRouteApplied = true,
            RouteSource = "POSITIONING_V3_SAME_AREA_DIRECT",
            RouteBuilder = TrBuilderName,
            SegmentCertification = segCert,
            RouteCertificationSummary = certSummary,
            BlockedAreas = Array.AsReadOnly(blockedAreasSorted),
            BlockedEdges = Array.AsReadOnly(blockedEdgesSorted),
            BlockedAreasSet = new HashSet<int>(blockedAreasSorted),
            FirstWaypoint = FormatWaypointCoord(frozenWps[0]),
            FinalWaypoint = FormatWaypointCoord(frozenWps[^1]),
            ExpectedDistance = directDist,
            ExpectedDuration = TimeSpan.FromSeconds(expSec),
            DeadlineSeconds = Math.Round(expSec * 1.45 + 1.8, 2),
            KnifeAllowedUntil = Math.Round(expSec * 0.64, 2),
            WeaponReadyWaypoint = metaTpl?.WeaponReadyWaypoint ?? new RouteWaypoint(),
            FirstThreatLine = metaTpl?.FirstThreatLine ?? new RouteWaypoint(),
            FirstPreaimTarget = metaTpl?.FirstPreaimTarget ?? string.Empty,
            ConflictGroup = metaTpl?.ConflictGroup ?? string.Empty,
            GrantStartAreaId = pStart.AreaId,
            GrantStartPositionQuantized = PositioningV3GrantEntryCertifier.Quantize(startX, startY, startZ),
            EntryWaypointSequence = Array.AsReadOnly(entrySeq),
            EntryWaypointSequenceSha256 = entrySeqHash,
            EntryCertification = entryCert,
            MainRouteWaypointSequence = frozenWps,
            MainRouteWaypointSequenceSha256 = wpSeqHash,
            FullRouteWaypointSequenceSha256 = wpSeqHash,
            EntryExpectedDurationMs = Math.Round(1000.0 * distToNext / PositioningV3GrantEntryCertifier.NominalSpeedUnitsPerSec, 3),
            MainRouteExpectedDurationMs = totalMs,
            TotalExpectedRouteDurationMs = totalMs,
            RouteBuildStatus = "DIRECT_SEGMENT_CERTIFIED",
            RouteBuildReason = "DIRECT_SEGMENT_CERTIFIED",
            FinalSegmentStatus = directBuild.FinalSegmentStatus,
            FinalSegmentReason = directBuild.FinalSegmentReason,
            TargetAreaId = pTarget.AreaId,
            SameAreaDirectRoute = true,
            DirectSegmentDistance = directDist,
            DirectSegmentCertified = true,
        };

        if (!built.IsValidForBinding)
        {
            return (null, "DIRECT_SEGMENT_UNCERTIFIED:PREPARED_ROUTE_BINDING_INVALID");
        }
        return (built, string.Empty);
    }

    private static bool TryBuildForwardSuffixTrRoute(
        CanonicalTemplate tpl,
        float startX, float startY, float startZ,
        NavMeshGraph navMesh,
        double directDist,
        int startAreaId,
        int targetAreaId,
        out PreparedNeuralRoute? route,
        out TrRouteBuildDiagnostics? diagnostics,
        Func<int, GrantEntrySegmentCertification, bool>? rebindValidate = null,
        double? rebindBudgetMs = null,
        Action<int, string>? onRebindAttempt = null)
    {
        route = null;
        diagnostics = null;
        int n = tpl.Waypoints.Count;
        if (n < (rebindValidate == null ? 3 : 2) || tpl.TransitionWaypoints.Count != n)
        {
            return false;
        }

        string mode = tpl.TransitionWaypoints[^1].TransitionType.ToString();
        for (int k = rebindValidate == null ? 1 : 0; k <= n - 2; k++)
        {
            var subWps = Array.AsReadOnly(tpl.Waypoints.Skip(k).ToArray());
            var subTrans = Array.AsReadOnly(tpl.TransitionWaypoints.Skip(k).ToArray());
            if (subTrans.Any(t => tpl.BlockedAreasSet.Contains(t.NavMeshArea) || !t.IsFinalApproachReachable))
            {
                onRebindAttempt?.Invoke(k, "BLOCKED_OR_UNREACHABLE_TRANSITION");
                continue;
            }

            var subCert = PositioningV3SegmentCertifier.CertifyRoute(
                tpl.TargetSpotId, subWps, navMesh, tpl.BlockedAreasSet, tpl.RouteId, mode, subTrans);
            if (!subCert.AllCertified || !subCert.FinalSegmentCertified)
            {
                onRebindAttempt?.Invoke(k, $"ROUTE_CERTIFICATION:{subCert.FirstFailure}");
                continue;
            }

            bool pathClean = true;
            for (int i = 1; i < subWps.Count; i++)
            {
                var pPrev = navMesh.ProjectPoint(subWps[i - 1].X, subWps[i - 1].Y, subWps[i - 1].Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                var pCur = navMesh.ProjectPoint(subWps[i].X, subWps[i].Y, subWps[i].Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (pPrev.AreaId <= 0 || pCur.AreaId <= 0 || tpl.BlockedAreasSet.Contains(pPrev.AreaId) || tpl.BlockedAreasSet.Contains(pCur.AreaId))
                {
                    pathClean = false;
                    break;
                }
                if (pPrev.AreaId != pCur.AreaId)
                {
                    var (segConn, _, areaPath) = navMesh.FindShortestAreaPath(pPrev.AreaId, pCur.AreaId, tpl.BlockedAreasSet);
                    if (!segConn || areaPath.Any(tpl.BlockedAreasSet.Contains) || UsesAnyInvalidEdge(areaPath))
                    {
                        pathClean = false;
                        break;
                    }
                }
            }
            if (!pathClean)
            {
                onRebindAttempt?.Invoke(k, "SEGMENT_PATH_UNCERTIFIED");
                continue;
            }

            var subMainOnly = new PreparedNeuralRoute
            {
                RouteId = tpl.RouteId,
                RouteVersion = tpl.RouteVersion,
                TargetSpotId = tpl.TargetSpotId,
                TargetSector = tpl.TargetSector,
                Waypoints = subWps,
            };
            var entryCert = PositioningV3GrantEntryCertifier.Certify(
                "prepared_route_builder", 0, 0, 0,
                new[] { startX, startY, startZ }, subMainOnly, navMesh, tpl.BlockedAreasSet);
            if (!entryCert.Executable)
            {
                onRebindAttempt?.Invoke(k, $"ENTRY_CERTIFICATION:{entryCert.FailureReason}");
                continue;
            }
            if (rebindValidate != null && !rebindValidate(k, entryCert))
            {
                continue;
            }

            double entryNavUnits = entryCert.NavPathLength > 0.0
                ? entryCert.NavPathLength
                : Dist3(startX, startY, startZ, subWps[0].X, subWps[0].Y, subWps[0].Z);
            if (rebindValidate != null)
                entryNavUnits = Math.Max(entryNavUnits, entryCert.PhysicalDistance);
            double mainPolyUnits = ComputePolylineLength(subWps[0].X, subWps[0].Y, subWps[0].Z, subWps.Skip(1).ToList());
            if (rebindValidate != null)
                mainPolyUnits = subCert.Segments.Sum(s => Math.Max(s.PhysicalDistance, s.NavPathLength));
            double entryMs = Math.Round(1000.0 * entryNavUnits / PositioningV3GrantEntryCertifier.NominalSpeedUnitsPerSec, 3);
            double mainMs = Math.Round(1000.0 * mainPolyUnits / PositioningV3GrantEntryCertifier.NominalSpeedUnitsPerSec, 3);
            double totalMs = Math.Max(1.0, Math.Round(entryMs + mainMs, 3));
            double marginMs = rebindBudgetMs is double available
                ? PositioningV3TrSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(totalMs, available)
                : PositioningV3CtSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(totalMs);
            if (marginMs < 0.0)
            {
                onRebindAttempt?.Invoke(k, RebindBudgetExceeded);
                continue;
            }

            var entrySeq = new[]
            {
                new RouteWaypoint { Name = "entry_anchor", X = startX, Y = startY, Z = startZ },
                subWps[0],
            };
            string entrySeqHash = ComputeWaypointSequenceSha256(entrySeq);
            string wpSeqHash = ComputeWaypointSequenceSha256(subWps, subTrans);
            string certSummary = $"FORWARD_SUFFIX_CERTIFIED;start_wp_idx={k};segments={subCert.Segments.Count};final={tpl.FinalSegmentReason}";
            string routeId = $"{tpl.RouteId}_suffix_{k}";
            if (rebindValidate != null)
            {
                string bindingIdentity = Sha256Hex(FormattableString.Invariant(
                    $"{startX:R}|{startY:R}|{startZ:R}|{startAreaId}|{entrySeqHash}|{string.Join(",", entryCert.AreaPath)}"));
                routeId = $"{tpl.RouteId}_rebind_{k}_{bindingIdentity[..16]}";
                certSummary += $";GRANT_REBIND;entry={bindingIdentity}";
                // Seal the certificate with the ID that will actually be bound.
                var identifiedRoute = new PreparedNeuralRoute
                {
                    RouteId = routeId,
                    RouteVersion = tpl.RouteVersion,
                    TargetSpotId = tpl.TargetSpotId,
                    Waypoints = subWps,
                };
                entryCert = PositioningV3GrantEntryCertifier.Certify(
                    "prepared_route_builder", 0, 0, 0, new[] { startX, startY, startZ },
                    identifiedRoute, navMesh, tpl.BlockedAreasSet);
                subCert = PositioningV3SegmentCertifier.CertifyRoute(
                    tpl.TargetSpotId, subWps, navMesh, tpl.BlockedAreasSet, routeId, mode, subTrans);
                if (!entryCert.Executable || !subCert.AllCertified || !subCert.FinalSegmentCertified)
                {
                    onRebindAttempt?.Invoke(k, "REBOUND_ID_CERTIFICATION_FAILED");
                    continue;
                }
            }
            string routeHash = ComputeCandidateRouteSha256(
                routeId, PreparedNeuralRoute.CurrentRouteVersion, tpl.TargetSpotId,
                wpSeqHash, tpl.BlockedAreas, tpl.BlockedEdges, certSummary);
            double expSec = Math.Max(2.0, totalMs / 1000.0);

            var built = new PreparedNeuralRoute
            {
                RouteId = routeId,
                RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
                TargetSpotId = tpl.TargetSpotId,
                TargetSector = tpl.TargetSector,
                AllowedCorridor = tpl.AllowedCorridor,
                ForbiddenCorridors = tpl.ForbiddenCorridors,
                Waypoints = subWps,
                TransitionWaypoints = subTrans,
                WaypointSequenceSha256 = wpSeqHash,
                CandidateRouteSha256 = routeHash,
                CandidateRouteApplied = true,
                RouteSource = rebindValidate == null ? "POSITIONING_V3_FORWARD_SUFFIX_TR" : "POSITIONING_V3_CERTIFIED_REBIND_TR",
                RouteBuilder = TrBuilderName,
                SegmentCertification = subCert,
                RouteCertificationSummary = certSummary,
                BlockedAreas = tpl.BlockedAreas,
                BlockedEdges = tpl.BlockedEdges,
                BlockedAreasSet = tpl.BlockedAreasSet,
                FirstWaypoint = FormatWaypointCoord(subWps[0]),
                FinalWaypoint = FormatWaypointCoord(subWps[^1]),
                ExpectedDistance = Math.Round(entryNavUnits + mainPolyUnits, 1),
                ExpectedDuration = TimeSpan.FromSeconds(expSec),
                DeadlineSeconds = Math.Round(expSec * 1.45 + 1.8, 2),
                KnifeAllowedUntil = Math.Round(expSec * 0.64, 2),
                WeaponReadyWaypoint = tpl.WeaponReadyWaypoint,
                FirstThreatLine = tpl.FirstThreatLine,
                FirstPreaimTarget = tpl.FirstPreaimTarget,
                ConflictGroup = tpl.ConflictGroup,
                GrantStartAreaId = entryCert.GrantAreaId,
                GrantStartPositionQuantized = PositioningV3GrantEntryCertifier.Quantize(startX, startY, startZ),
                EntryWaypointSequence = Array.AsReadOnly(entrySeq),
                EntryWaypointSequenceSha256 = entrySeqHash,
                EntryCertification = entryCert,
                MainRouteWaypointSequence = subWps,
                MainRouteWaypointSequenceSha256 = wpSeqHash,
                FullRouteWaypointSequenceSha256 = wpSeqHash,
                EntryExpectedDurationMs = entryMs,
                MainRouteExpectedDurationMs = mainMs,
                TotalExpectedRouteDurationMs = totalMs,
                RouteBuildStatus = "FORWARD_SUFFIX_CERTIFIED",
                RouteBuildReason = "FORWARD_SUFFIX_CERTIFIED",
                FinalSegmentStatus = tpl.FinalSegmentStatus,
                FinalSegmentReason = tpl.FinalSegmentReason,
                TargetAreaId = targetAreaId,
                SameAreaDirectRoute = false,
                DirectSegmentDistance = directDist,
                DirectSegmentCertified = false,
            };

            if (!built.IsValidForBinding) continue;

            route = built;
            diagnostics = new TrRouteBuildDiagnostics
            {
                Built = true,
                RouteBuildStatus = "FORWARD_SUFFIX_CERTIFIED",
                RouteBuildReason = "FORWARD_SUFFIX_CERTIFIED",
                FinalSegmentStatus = tpl.FinalSegmentStatus,
                FinalSegmentReason = tpl.FinalSegmentReason,
                EntryAreaId = startAreaId,
                TargetAreaId = targetAreaId,
                SameArea = false,
                DirectSegmentDistance = directDist,
                DirectSegmentCertified = false,
                RouteCertified = true,
                EntryCertified = true,
                BudgetFits = true,
                BudgetMarginMs = marginMs,
                WaypointCount = built.Waypoints.Count,
                RouteHash = built.CandidateRouteSha256,
            };
            return true;
        }
        return false;
    }

    private static (bool Ok, CanonicalTemplate? Template, string FailureReason) BuildCanonicalTemplate(
        string side,
        string targetSpotId,
        string spotSector,
        float targetX, float targetY, float targetZ,
        NavMeshGraph navMesh)
    {
        var res = BuildCanonicalTemplateInternal(side, targetSpotId, spotSector, targetX, targetY, targetZ, navMesh);
        return (res.Ok, res.Template, res.FailureReason);
    }

    private static (bool Ok, CanonicalTemplate? Template, string FailureReason, CanonicalTemplate? PartialCandidate)
        BuildTrCanonicalTemplateWithPartial(
            string targetSpotId,
            string spotSector,
            float targetX, float targetY, float targetZ,
            NavMeshGraph navMesh) =>
        BuildCanonicalTemplateInternal("TR", targetSpotId, spotSector, targetX, targetY, targetZ, navMesh);

    private static (bool Ok, CanonicalTemplate? Template, string FailureReason, CanonicalTemplate? PartialCandidate)
        BuildCanonicalTemplateInternal(
            string side,
            string targetSpotId,
            string spotSector,
            float targetX, float targetY, float targetZ,
            NavMeshGraph navMesh)
    {
        bool isTr = string.Equals(side, "TR", StringComparison.OrdinalIgnoreCase);
        // Instancia isolada de OpeningRoutePlanner: nunca compartilha estado Utility do round.
        var localPlanner = new OpeningRoutePlanner();
        if (!localPlanner.TryPlanOpeningRouteForRound(
                1, 0, "canonical", isTr ? "T" : "CT", "Rotator",
                targetSpotId, spotSector,
                targetX, targetY, targetZ,
                targetX, targetY, targetZ,
                0, out var suggestion, allowRedirectOverride: true) || suggestion == null)
        {
            return (false, null, "CANONICAL_PLANNER_FAILED", null);
        }

        if (!OpeningRouteCanaryGuard.ValidateRouteWaypointsOnNavMeshStatic(
                suggestion, navMesh, out var validatedWps, out string valReason))
        {
            return (false, null, "WAYPOINT_VALIDATION_FAILED:" + valReason, null);
        }
        suggestion.OrderedWaypoints.Clear();
        suggestion.OrderedWaypoints.AddRange(validatedWps);

        bool synthesizedTransitions = false;
        if (suggestion.TransitionWaypoints.Count == 0 && suggestion.OrderedWaypoints.Count >= 2)
        {
            synthesizedTransitions = true;
            for (int i = 0; i < suggestion.OrderedWaypoints.Count; i++)
            {
                var wp = suggestion.OrderedWaypoints[i];
                bool isLast = i == suggestion.OrderedWaypoints.Count - 1;
                var proj = navMesh.ProjectPoint(wp.X, wp.Y, wp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                suggestion.TransitionWaypoints.Add(new RouteTransitionWaypoint
                {
                    Name = wp.Name,
                    X = wp.X,
                    Y = wp.Y,
                    Z = wp.Z,
                    NavMeshArea = proj.AreaId > 0 ? proj.AreaId : 0,
                    TransitionType = isLast ? TransitionWaypointType.SITE_ENTRY : TransitionWaypointType.FLAT_PORTAL,
                    ApproachDirX = 0f,
                    ApproachDirY = 0f,
                    ApproachDirZ = 0f,
                    ArrivalRadius = isLast ? 64f : 56f,
                    ExitRadius = isLast ? 80f : 64f,
                    MinimumForwardProgress = isLast ? 0f : 8f,
                    MaximumLateralError = 96f,
                    MovementAction = TransitionMovementAction.NONE,
                    TimeoutSeconds = 3.0,
                    NextWaypoint = isLast ? string.Empty : suggestion.OrderedWaypoints[i + 1].Name,
                    RequiredClearance = 56f,
                    UseExactPortalSteering = true,
                    IsFinalApproachReachable = true,
                });
            }
        }

        if (suggestion.TransitionWaypoints.Any(tw => !tw.IsFinalApproachReachable))
        {
            return (false, null, "FINAL_APPROACH_UNREACHABLE", null);
        }

        var forbiddenCert = new HashSet<int>(
            GeometricTransitionCatalog.GetForbiddenNavAreasForCorridor(suggestion.AllowedCorridor)
            ?? (IReadOnlySet<int>)new HashSet<int>());
        foreach (int a in PositioningV3CandidateRouteCatalog.PreRegisteredNoEnterAreas)
        {
            forbiddenCert.Add(a);
        }

        string canonicalRouteId = $"v3_candidate_{(isTr ? "tr" : "ct")}_{targetSpotId.ToLowerInvariant()}";
        string locomotionMode = suggestion.TransitionWaypoints.Count > 0
            ? suggestion.TransitionWaypoints[^1].TransitionType.ToString()
            : "SITE_ENTRY";

        var originalCert = PositioningV3SegmentCertifier.CertifyRoute(
            targetSpotId, suggestion.OrderedWaypoints, navMesh, forbiddenCert, canonicalRouteId, locomotionMode, suggestion.TransitionWaypoints);

        double lastSegPhysical = 0.0;
        double lastSegNav = -1.0;
        int prevArea = -1;
        int lastArea = -1;
        if (suggestion.OrderedWaypoints.Count >= 2)
        {
            var prevWp = suggestion.OrderedWaypoints[^2];
            var lastWp = suggestion.OrderedWaypoints[^1];
            lastSegPhysical = Dist3(prevWp.X, prevWp.Y, prevWp.Z, lastWp.X, lastWp.Y, lastWp.Z);
            (prevArea, lastArea, _, _, _) = ProjectSegmentEndpoints(navMesh, prevWp, lastWp);
            if (prevArea > 0 && lastArea > 0)
            {
                var (segConnected, segNavDist, _) = navMesh.FindShortestAreaPath(prevArea, lastArea, forbiddenCert);
                if (segConnected && double.IsFinite(segNavDist))
                {
                    lastSegNav = segNavDist;
                }
            }
        }

        bool lastSegmentExceedsExecutorUnit =
            lastSegPhysical > PositioningV3CandidateRouteCatalog.MaxSegmentLengthUnits
            || lastSegNav > PositioningV3CandidateRouteCatalog.MaxSegmentLengthUnits;

        bool candidateApplied = false;
        RouteCertificationReport finalCert = originalCert;
        CandidateFinalSegmentBuild? finalSegBuild = null;
        if (!originalCert.AllCertified || lastSegmentExceedsExecutorUnit)
        {
            if (!PositioningV3CandidateRouteCatalog.TryApplyCorrectedFinalSegment(
                    suggestion, navMesh, keepTransitionChain: true, out finalSegBuild, out string candidateBuildFailure))
            {
                return (false, null, "CANDIDATE_FINAL_SEGMENT_UNAVAILABLE:" + candidateBuildFailure, null);
            }
            if (!OpeningRouteCanaryGuard.ValidateRouteWaypointsOnNavMeshStatic(
                    suggestion, navMesh, out var revalWps, out string revalReason))
            {
                return (false, null, "CANDIDATE_REVALIDATION_FAILED:" + revalReason, null);
            }
            suggestion.OrderedWaypoints.Clear();
            suggestion.OrderedWaypoints.AddRange(revalWps);
            candidateApplied = true;

            string candMode = suggestion.TransitionWaypoints.Count > 0
                ? suggestion.TransitionWaypoints[^1].TransitionType.ToString()
                : "SITE_ENTRY";
            finalCert = PositioningV3SegmentCertifier.CertifyRoute(
                targetSpotId, suggestion.OrderedWaypoints, navMesh, forbiddenCert, canonicalRouteId, candMode, suggestion.TransitionWaypoints);
        }

        string finalSegStatus = finalSegBuild != null
            ? finalSegBuild.FinalSegmentStatus
            : (prevArea > 0 && prevArea == lastArea ? "DIRECT_SEGMENT_CERTIFIED" : "INSERTION_REQUIRED");
        string finalSegReason = finalSegBuild != null
            ? finalSegBuild.FinalSegmentReason
            : (prevArea > 0 && prevArea == lastArea ? "DIRECT_SEGMENT_CERTIFIED" : "ORIGINAL_SEGMENT_CERTIFIED");
        bool directSegCertified = finalSegBuild != null
            ? finalSegBuild.DirectSegmentCertified
            : (prevArea > 0 && prevArea == lastArea && finalCert.FinalSegmentCertified);
        int finalEntryAreaId = finalSegBuild != null ? finalSegBuild.EntryAreaId : prevArea;
        int finalTargetAreaId = finalSegBuild != null ? finalSegBuild.TargetAreaId : lastArea;

        var blockedAreasSorted = forbiddenCert.OrderBy(a => a).ToArray();
        var blockedEdgesSorted = PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges
            .Select(e => $"{e.From}->{e.To}")
            .OrderBy(e => e, StringComparer.Ordinal)
            .ToArray();

        if (!finalCert.AllCertified || !finalCert.FinalSegmentCertified)
        {
            CanonicalTemplate? partialTpl = null;
            if (suggestion.TransitionWaypoints.Count == suggestion.OrderedWaypoints.Count
                && suggestion.OrderedWaypoints.Count >= 2)
            {
                var partialWps = Array.AsReadOnly(suggestion.OrderedWaypoints
                    .Select(w => new RouteWaypoint { Name = w.Name, X = w.X, Y = w.Y, Z = w.Z })
                    .ToArray());
                var partialTrans = Array.AsReadOnly(suggestion.TransitionWaypoints.ToArray());
                partialTpl = new CanonicalTemplate
                {
                    RouteId = canonicalRouteId,
                    RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
                    TargetSpotId = targetSpotId,
                    TargetSector = suggestion.TargetSector,
                    AllowedCorridor = suggestion.AllowedCorridor,
                    ForbiddenCorridors = Array.AsReadOnly(suggestion.ForbiddenCorridors.ToArray()),
                    Waypoints = partialWps,
                    TransitionWaypoints = partialTrans,
                    CandidateRouteApplied = candidateApplied,
                    RouteSource = candidateApplied
                        ? "POSITIONING_V3_CANDIDATE_CATALOG"
                        : (isTr ? "POSITIONING_V3_CERTIFIED_TR_ROUTE" : "POSITIONING_V3_CERTIFIED_CT_ROUTE"),
                    SegmentCertification = finalCert,
                    BlockedAreas = Array.AsReadOnly(blockedAreasSorted),
                    BlockedEdges = Array.AsReadOnly(blockedEdgesSorted),
                    BlockedAreasSet = new HashSet<int>(blockedAreasSorted),
                    WeaponReadyWaypoint = new RouteWaypoint
                    {
                        Name = suggestion.WeaponReadyWaypoint.Name,
                        X = suggestion.WeaponReadyWaypoint.X,
                        Y = suggestion.WeaponReadyWaypoint.Y,
                        Z = suggestion.WeaponReadyWaypoint.Z,
                    },
                    FirstThreatLine = new RouteWaypoint
                    {
                        Name = suggestion.FirstThreatLine.Name,
                        X = suggestion.FirstThreatLine.X,
                        Y = suggestion.FirstThreatLine.Y,
                        Z = suggestion.FirstThreatLine.Z,
                    },
                    FirstPreaimTarget = suggestion.FirstPreaimTarget,
                    ConflictGroup = suggestion.ConflictGroup,
                    FinalSegmentStatus = finalSegStatus,
                    FinalSegmentReason = finalSegReason,
                    FinalEntryAreaId = finalEntryAreaId,
                    FinalTargetAreaId = finalTargetAreaId,
                    DirectSegmentCertified = directSegCertified,
                };
            }
            return (false, null, "CANDIDATE_ROUTE_UNCERTIFIED:" + finalCert.FirstFailure, partialTpl);
        }
        if (suggestion.TransitionWaypoints.Count != suggestion.OrderedWaypoints.Count)
        {
            return (false, null, $"TRANSITION_COUNT_MISMATCH:{suggestion.TransitionWaypoints.Count}!={suggestion.OrderedWaypoints.Count}", null);
        }
        if (suggestion.TransitionWaypoints.Any(tw => !tw.IsFinalApproachReachable))
        {
            return (false, null, "FINAL_APPROACH_UNREACHABLE", null);
        }
        if (synthesizedTransitions)
        {
            const double MaxSynthesizedSegmentUnits = PositioningV3CandidateRouteCatalog.MaxSegmentLengthUnits + 64.0; // 260u executor unit + snap offset from wp0 to pEntry
            for (int i = 1; i < suggestion.OrderedWaypoints.Count; i++)
            {
                var prev = suggestion.OrderedWaypoints[i - 1];
                var cur = suggestion.OrderedWaypoints[i];
                double segLen = Dist3(prev.X, prev.Y, prev.Z, cur.X, cur.Y, cur.Z);
                if (segLen > MaxSynthesizedSegmentUnits)
                {
                    return (false, null, $"SYNTHESIZED_SEGMENT_EXCEEDS_LIMIT:{i}:{segLen:F1}", null);
                }
                if (segLen > 64.0)
                {
                    var (pPrevArea, pCurArea, _, _, _) = ProjectSegmentEndpoints(navMesh, prev, cur);
                    if (pPrevArea > 0 && pCurArea > 0 && pPrevArea != pCurArea)
                    {
                        var (sConn, sNav, _) = navMesh.FindShortestAreaPath(pPrevArea, pCurArea, forbiddenCert);
                        if (!sConn || !double.IsFinite(sNav) || (sNav / segLen) > 1.35)
                        {
                            return (false, null, $"SYNTHESIZED_SEGMENT_WALL_DETOUR:{i}:nav={sNav:F1}:dir={segLen:F1}", null);
                        }
                    }
                }
            }
        }

        // Defesa em profundidade: nenhum waypoint ou caminho entre waypoints pode entrar em area bloqueada ou usar aresta invalida.
        for (int i = 0; i < suggestion.OrderedWaypoints.Count; i++)
        {
            var wp = suggestion.OrderedWaypoints[i];
            var tw = suggestion.TransitionWaypoints[i];
            if (forbiddenCert.Contains(tw.NavMeshArea))
            {
                return (false, null, $"BLOCKED_AREA_IN_WAYPOINT:{tw.NavMeshArea}", null);
            }
            var proj = navMesh.ProjectPoint(wp.X, wp.Y, wp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
            if (proj.AreaId <= 0 || forbiddenCert.Contains(proj.AreaId))
            {
                return (false, null, $"BLOCKED_OR_UNPROJECTABLE_WAYPOINT_AREA:{proj.AreaId}", null);
            }
            if (i > 0)
            {
                var prev = suggestion.OrderedWaypoints[i - 1];
                var pPrev = navMesh.ProjectPoint(prev.X, prev.Y, prev.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (pPrev.AreaId > 0 && pPrev.AreaId != proj.AreaId)
                {
                    var (segConn, _, areaPath) = navMesh.FindShortestAreaPath(pPrev.AreaId, proj.AreaId, forbiddenCert);
                    if (!segConn || areaPath.Any(forbiddenCert.Contains) || UsesAnyInvalidEdge(areaPath))
                    {
                        return (false, null, $"FORBIDDEN_AREA_OR_EDGE_IN_PATH:{prev.Name}->{wp.Name}", null);
                    }
                }
            }
        }

        var frozenWps = Array.AsReadOnly(suggestion.OrderedWaypoints
            .Select(w => new RouteWaypoint { Name = w.Name, X = w.X, Y = w.Y, Z = w.Z })
            .ToArray());
        var frozenTransitions = Array.AsReadOnly(suggestion.TransitionWaypoints.ToArray());

        string wpSeqHash = ComputeWaypointSequenceSha256(frozenWps, frozenTransitions);
        string source = candidateApplied
            ? "POSITIONING_V3_CANDIDATE_CATALOG"
            : (isTr ? "POSITIONING_V3_CERTIFIED_TR_ROUTE" : "POSITIONING_V3_CERTIFIED_CT_ROUTE");
        string certSummary =
            $"CERTIFIED;segments={finalCert.Segments.Count};final_certified={finalCert.FinalSegmentCertified};candidate_applied={candidateApplied};waypoints={frozenWps.Count}";
        string routeHash = ComputeCandidateRouteSha256(
            canonicalRouteId,
            PreparedNeuralRoute.CurrentRouteVersion,
            targetSpotId,
            wpSeqHash,
            blockedAreasSorted,
            blockedEdgesSorted,
            certSummary);

        var firstWp = frozenWps[0];
        var tailWp = frozenWps[^1];

        var tpl = new CanonicalTemplate
        {
            RouteId = canonicalRouteId,
            RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
            TargetSpotId = targetSpotId,
            TargetSector = suggestion.TargetSector,
            AllowedCorridor = suggestion.AllowedCorridor,
            ForbiddenCorridors = Array.AsReadOnly(suggestion.ForbiddenCorridors.ToArray()),
            Waypoints = frozenWps,
            TransitionWaypoints = frozenTransitions,
            WaypointSequenceSha256 = wpSeqHash,
            CandidateRouteSha256 = routeHash,
            CandidateRouteApplied = candidateApplied,
            RouteSource = source,
            SegmentCertification = finalCert,
            RouteCertificationSummary = certSummary,
            BlockedAreas = Array.AsReadOnly(blockedAreasSorted),
            BlockedEdges = Array.AsReadOnly(blockedEdgesSorted),
            BlockedAreasSet = new HashSet<int>(blockedAreasSorted),
            FirstWaypoint = FormatWaypointCoord(firstWp),
            FinalWaypoint = FormatWaypointCoord(tailWp),
            WeaponReadyWaypoint = new RouteWaypoint
            {
                Name = suggestion.WeaponReadyWaypoint.Name,
                X = suggestion.WeaponReadyWaypoint.X,
                Y = suggestion.WeaponReadyWaypoint.Y,
                Z = suggestion.WeaponReadyWaypoint.Z,
            },
            FirstThreatLine = new RouteWaypoint
            {
                Name = suggestion.FirstThreatLine.Name,
                X = suggestion.FirstThreatLine.X,
                Y = suggestion.FirstThreatLine.Y,
                Z = suggestion.FirstThreatLine.Z,
            },
            FirstPreaimTarget = suggestion.FirstPreaimTarget,
            ConflictGroup = suggestion.ConflictGroup,
            FinalSegmentStatus = finalSegStatus,
            FinalSegmentReason = finalSegReason,
            FinalEntryAreaId = finalEntryAreaId,
            FinalTargetAreaId = finalTargetAreaId,
            DirectSegmentCertified = directSegCertified,
        };
        return (true, tpl, string.Empty, tpl);
    }

    public static string ComputeWaypointSequenceSha256(
        IReadOnlyList<RouteWaypoint> waypoints,
        IReadOnlyList<RouteTransitionWaypoint>? transitions = null)
    {
        if (waypoints == null || waypoints.Count == 0) return string.Empty;
        var sb = new StringBuilder();
        for (int i = 0; i < waypoints.Count; i++)
        {
            var wp = waypoints[i];
            int navArea = transitions != null && i < transitions.Count ? transitions[i].NavMeshArea : 0;
            string trType = transitions != null && i < transitions.Count ? transitions[i].TransitionType.ToString() : string.Empty;
            if (i > 0) sb.Append('\n');
            sb.AppendFormat(
                CultureInfo.InvariantCulture,
                "{0}|{1}|{2:F2}|{3:F2}|{4:F2}|{5}|{6}",
                i, wp.Name, wp.X, wp.Y, wp.Z, navArea, trType);
        }
        return Sha256Hex(sb.ToString());
    }

    public static string ComputeCandidateRouteSha256(
        string routeId,
        string routeVersion,
        string targetSpotId,
        string waypointSequenceSha256,
        IReadOnlyList<int> blockedAreas,
        IReadOnlyList<string> blockedEdges,
        string certificationSummary)
    {
        string canonical = string.Join("|",
            routeId,
            routeVersion,
            targetSpotId,
            waypointSequenceSha256,
            string.Join(",", blockedAreas),
            string.Join(",", blockedEdges),
            certificationSummary);
        return Sha256Hex(canonical);
    }

    private static string FormatWaypointCoord(RouteWaypoint wp) =>
        string.Format(CultureInfo.InvariantCulture, "{0}@({1:F1},{2:F1},{3:F1})", wp.Name, wp.X, wp.Y, wp.Z);

    private static string Sha256Hex(string input)
    {
        byte[] bytes = SHA256.HashData(Encoding.UTF8.GetBytes(input));
        return Convert.ToHexString(bytes).ToLowerInvariant();
    }

    private static (int PrevArea, int LastArea, double dx, double dy, double dz) ProjectSegmentEndpoints(
        NavMeshGraph nav, RouteWaypoint prev, RouteWaypoint last)
    {
        var p1 = nav.ProjectPoint(prev.X, prev.Y, prev.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        var p2 = nav.ProjectPoint(last.X, last.Y, last.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        return (p1.AreaId, p2.AreaId, last.X - prev.X, last.Y - prev.Y, last.Z - prev.Z);
    }

    private static bool UsesAnyInvalidEdge(int[] areaPath)
    {
        for (int i = 0; i + 1 < areaPath.Length; i++)
        {
            if (PositioningV3CandidateRouteCatalog.PreRegisteredInvalidEdges.Contains((areaPath[i], areaPath[i + 1])))
                return true;
        }
        return false;
    }

    private static double ComputePolylineLength(float sx, float sy, float sz, IReadOnlyList<RouteWaypoint> wps)
    {
        double total = 0.0;
        float px = sx, py = sy, pz = sz;
        foreach (var w in wps)
        {
            total += Dist3(px, py, pz, w.X, w.Y, w.Z);
            px = w.X;
            py = w.Y;
            pz = w.Z;
        }
        return total;
    }

    private static double Dist3(float x1, float y1, float z1, float x2, float y2, float z2) =>
        Math.Sqrt((x2 - x1) * (double)(x2 - x1) + (y2 - y1) * (double)(y2 - y1) + (z2 - z1) * (double)(z2 - z1));
}
