using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

/// <summary>
/// FASE E do Marco 2B.10.18 - catalogo e certificacao de rotas TR.
/// Nao remove classes nem indices: apenas classifica visibilidade (Shadow / elegivel / ineligible).
/// Nao concede autoridade.
/// </summary>
public enum TrSpotVisibility
{
    SHADOW_VISIBLE,
    TR_SINGLE_ELIGIBLE,
    AUTHORITY_INELIGIBLE,
}

public sealed record TrRouteAuditEntry
{
    public string SpotId { get; init; } = string.Empty;
    public int SpotIndex { get; init; } = -1;
    public string Sector { get; init; } = string.Empty;
    public string CatalogSide { get; init; } = string.Empty;

    public bool InAuthoritativeCanaryMask { get; init; }
    public bool TrSideEligible { get; init; }
    public bool TrAllowlisted { get; init; }

    public bool RouteBuilt { get; init; }
    public string RouteBuildFailure { get; init; } = string.Empty;
    public string RouteBuildStatus { get; init; } = string.Empty;
    public string RouteBuildReason { get; init; } = string.Empty;
    public string FinalSegmentStatus { get; init; } = string.Empty;
    public string FinalSegmentReason { get; init; } = string.Empty;
    public int EntryAreaId { get; init; } = -1;
    public int TargetAreaId { get; init; } = -1;
    public bool SameArea { get; init; }
    public double DirectSegmentDistance { get; init; } = -1.0;
    public bool DirectSegmentCertified { get; init; }
    public string RouteId { get; init; } = string.Empty;
    public int WaypointCount { get; init; }
    public string WaypointSequenceSha256 { get; init; } = string.Empty;
    public string CandidateRouteSha256 { get; init; } = string.Empty;
    public string RouteCertificationSummary { get; init; } = string.Empty;
    public bool SegmentCertified { get; init; }
    public bool FinalSegmentCertified { get; init; }

    public bool EntryCertified { get; init; }
    public string EntryFailureReason { get; init; } = string.Empty;
    public string EntryClassificationTag { get; init; } = string.Empty;
    public int EntryGrantAreaId { get; init; } = -1;
    public string EntryFirstWaypointName { get; init; } = string.Empty;
    public double EntryNavPathLength { get; init; } = -1.0;
    public double EntryPhysicalDistance { get; init; } = -1.0;
    public double EntryDetourRatio { get; init; } = -1.0;
    public int EntryBlockedEdges { get; init; }
    public double EntryExpectedDurationMs { get; init; } = -1.0;
    public double MaxExecutableEntrySegmentUnits { get; init; }

    public double RouteExpectedDurationMs { get; init; } = -1.0;
    public double RouteExpectedDistance { get; init; } = -1.0;
    public double RouteDeadlineSeconds { get; init; } = -1.0;
    public double RouteTimeoutBudgetMs { get; init; } = -1.0;
    public double RouteBudgetMarginMs { get; init; } = -1.0;
    public bool RouteBudgetFits { get; init; }

    public bool ParityEvaluated { get; init; }
    public bool RouteParity { get; init; }
    public string ParityFailure { get; init; } = string.Empty;

    public bool ShadowVisible { get; init; }
    public bool TrSingleEligible { get; init; }
    public bool AuthorityIneligible { get; init; }
    public string IneligibilityReason { get; init; } = string.Empty;
    public TrSpotVisibility Visibility { get; init; }

    public string StartFixture { get; init; } = string.Empty;
    public float StartX { get; init; }
    public float StartY { get; init; }
    public float StartZ { get; init; }
}

public sealed record TrStartFixture(string Name, float X, float Y, float Z, string Nature, string Justification);

public static class PositioningV3TrRouteCatalog
{
    public const string SideTr = "TR";
    public const string SideCt = "CT";

    /// <summary>Indices da AuthoritativeCanaryMask cujo CatalogSides e TR ou ANY.</summary>
    public static int[] MaskTrSideIndices()
    {
        var list = new List<int>();
        for (int s = 0; s < PositioningTransformerV3Service.SpotCount; s++)
        {
            if (!PositioningTransformerV3Service.AuthoritativeCanaryMask[s]) continue;
            string side = PositioningTransformerV3Service.CatalogSides[s];
            if (string.Equals(side, "TR", StringComparison.OrdinalIgnoreCase)
                || string.Equals(side, "ANY", StringComparison.OrdinalIgnoreCase))
                list.Add(s);
        }
        return list.ToArray();
    }

    public static bool IsTrAllowlisted(string spotId) =>
        !string.IsNullOrWhiteSpace(spotId) &&
        OpeningRouteCanaryAllowlist.IsAllowlisted(SideTr, spotId);

    /// <summary>
    /// Classificacao estatica: um spot so pode receber autoridade TR quando esta na
    /// AuthoritativeCanaryMask, e do lado TR/ANY e consta na allowlist TR.
    /// </summary>
    public static bool IsTrAuthorityCandidateSpot(int spotIndex, string spotId)
    {
        if (spotIndex < 0 || spotIndex >= PositioningTransformerV3Service.SpotCount) return false;
        if (!PositioningTransformerV3Service.AuthoritativeCanaryMask[spotIndex]) return false;
        string side = PositioningTransformerV3Service.CatalogSides[spotIndex];
        if (!string.Equals(side, "TR", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(side, "ANY", StringComparison.OrdinalIgnoreCase)) return false;
        return IsTrAllowlisted(spotId);
    }

    /// <summary>
    /// Audita um spot TR: constroi a rota candidata, certifica o segmento de entrada a partir
    /// da fixture causal, certifica todos os segmentos e verifica route parity por rebuild.
    /// </summary>
    public static TrRouteAuditEntry AuditSpot(
        int spotIndex,
        string spotId,
        string sector,
        float targetX, float targetY, float targetZ,
        TrStartFixture fixture,
        NavMeshGraph? nav,
        double routeTimeoutSeconds = 18.0)
    {
        if (PositioningSpotSemanticContract.TryGetCanonicalId(spotIndex, out string canonical)
            && !string.IsNullOrWhiteSpace(canonical))
        {
            spotId = canonical;
        }

        bool inMask = spotIndex >= 0 && spotIndex < PositioningTransformerV3Service.SpotCount
                      && PositioningTransformerV3Service.AuthoritativeCanaryMask[spotIndex];
        string catalogSide = spotIndex >= 0 && spotIndex < PositioningTransformerV3Service.SpotCount
            ? PositioningTransformerV3Service.CatalogSides[spotIndex]
            : string.Empty;
        bool trSide = string.Equals(catalogSide, "TR", StringComparison.OrdinalIgnoreCase)
                      || string.Equals(catalogSide, "ANY", StringComparison.OrdinalIgnoreCase);
        bool allowlisted = IsTrAllowlisted(spotId);

        bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            spotId, sector,
            fixture.X, fixture.Y, fixture.Z,
            targetX, targetY, targetZ,
            nav, out var route, out TrRouteBuildDiagnostics diag);
        string failure = string.IsNullOrWhiteSpace(diag.RouteBuildReason) ? "BUILD_FAILED:UNKNOWN" : diag.RouteBuildReason;

        if (!built || route == null)
        {
            bool shadowVisible = inMask && trSide;
            return new TrRouteAuditEntry
            {
                SpotId = spotId,
                SpotIndex = spotIndex,
                Sector = sector,
                CatalogSide = catalogSide,
                InAuthoritativeCanaryMask = inMask,
                TrSideEligible = trSide,
                TrAllowlisted = allowlisted,
                RouteBuilt = false,
                RouteBuildFailure = failure,
                RouteBuildStatus = diag.RouteBuildStatus,
                RouteBuildReason = diag.RouteBuildReason,
                FinalSegmentStatus = diag.FinalSegmentStatus,
                FinalSegmentReason = diag.FinalSegmentReason,
                EntryAreaId = diag.EntryAreaId,
                TargetAreaId = diag.TargetAreaId,
                SameArea = diag.SameArea,
                DirectSegmentDistance = diag.DirectSegmentDistance,
                DirectSegmentCertified = diag.DirectSegmentCertified,
                ShadowVisible = shadowVisible,
                TrSingleEligible = false,
                AuthorityIneligible = true,
                IneligibilityReason = failure,
                Visibility = shadowVisible ? TrSpotVisibility.SHADOW_VISIBLE : TrSpotVisibility.AUTHORITY_INELIGIBLE,
                StartFixture = fixture.Name,
                StartX = fixture.X, StartY = fixture.Y, StartZ = fixture.Z,
                MaxExecutableEntrySegmentUnits = PositioningV3GrantEntryCertifier.MaxExecutableEntrySegmentUnits,
            };
        }

        var entry = route.EntryCertification;
        bool entryCertified = entry != null && entry.Executable;

        // Route parity: rebuild a partir da mesma fixture deve produzir hashes identicos.
        bool rebuilt = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            spotId, sector,
            fixture.X, fixture.Y, fixture.Z,
            targetX, targetY, targetZ,
            nav, out var route2, out TrRouteBuildDiagnostics rebuildDiag);
        var parity = rebuilt && route2 != null
            ? DiagnosticRouteParity.Evaluate(route2, route)
            : new DiagnosticRouteParityResult { RouteParity = false, FailureReason = "REBUILD_FAILED:" + rebuildDiag.RouteBuildReason };

        double budgetMs = routeTimeoutSeconds * 1000.0;
        // Mesmo criterio de autoridade do CT: 18 s - dwell 2,5 s - buffer 250 ms - duracao da rota.
        double budgetMarginMs = PositioningV3CtSingleAuthorityCoordinator
            .ComputeTotalRouteBudgetMarginMs(route.TotalExpectedRouteDurationMs);
        bool budgetFits = budgetMarginMs >= 0.0;

        bool eligible = inMask && trSide && allowlisted && entryCertified && parity.RouteParity && budgetFits;
        string reason = string.Empty;
        if (!inMask) reason = "OUTSIDE_AUTHORITATIVE_CANARY_MASK";
        else if (!trSide) reason = $"CATALOG_SIDE_NOT_TR:{catalogSide}";
        else if (!allowlisted) reason = "SPOT_NOT_IN_TR_ALLOWLIST";
        else if (!entryCertified) reason = $"ENTRY_NOT_CERTIFIED:{entry?.FailureReason}";
        else if (!parity.RouteParity) reason = $"ROUTE_PARITY_FAILED:{parity.FailureReason}";
        else if (!budgetFits) reason = $"ROUTE_BUDGET_EXCEEDED:margin_ms={budgetMarginMs}";

        return new TrRouteAuditEntry
        {
            SpotId = spotId,
            SpotIndex = spotIndex,
            Sector = sector,
            CatalogSide = catalogSide,
            InAuthoritativeCanaryMask = inMask,
            TrSideEligible = trSide,
            TrAllowlisted = allowlisted,
            RouteBuilt = true,
            RouteBuildStatus = diag.RouteBuildStatus,
            RouteBuildReason = diag.RouteBuildReason,
            FinalSegmentStatus = diag.FinalSegmentStatus,
            FinalSegmentReason = diag.FinalSegmentReason,
            EntryAreaId = diag.EntryAreaId,
            TargetAreaId = diag.TargetAreaId,
            SameArea = diag.SameArea,
            DirectSegmentDistance = diag.DirectSegmentDistance,
            DirectSegmentCertified = diag.DirectSegmentCertified,
            RouteId = route.RouteId,
            WaypointCount = route.Waypoints.Count,
            WaypointSequenceSha256 = route.WaypointSequenceSha256,
            CandidateRouteSha256 = route.CandidateRouteSha256,
            RouteCertificationSummary = route.RouteCertificationSummary,
            SegmentCertified = route.SegmentCertification?.AllCertified ?? false,
            FinalSegmentCertified = route.SegmentCertification?.FinalSegmentCertified ?? false,
            EntryCertified = entryCertified,
            EntryFailureReason = entry?.FailureReason ?? string.Empty,
            EntryClassificationTag = entry?.ClassificationTag ?? string.Empty,
            EntryGrantAreaId = entry?.GrantAreaId ?? -1,
            EntryFirstWaypointName = entry?.FirstWaypointName ?? string.Empty,
            EntryNavPathLength = entry?.NavPathLength ?? -1.0,
            EntryPhysicalDistance = entry?.PhysicalDistance ?? -1.0,
            EntryDetourRatio = entry?.NavDetourRatio ?? -1.0,
            EntryBlockedEdges = entry?.BlockedEdges?.Length ?? 0,
            EntryExpectedDurationMs = entry?.ExpectedEntryDurationMs ?? -1.0,
            MaxExecutableEntrySegmentUnits = PositioningV3GrantEntryCertifier.MaxExecutableEntrySegmentUnits,
            RouteExpectedDurationMs = route.TotalExpectedRouteDurationMs,
            RouteExpectedDistance = route.ExpectedDistance,
            RouteDeadlineSeconds = route.DeadlineSeconds,
            RouteTimeoutBudgetMs = budgetMs,
            RouteBudgetMarginMs = budgetMarginMs,
            RouteBudgetFits = budgetFits,
            ParityEvaluated = true,
            RouteParity = parity.RouteParity,
            ParityFailure = parity.FailureReason,
            ShadowVisible = inMask && trSide,
            TrSingleEligible = eligible,
            AuthorityIneligible = !eligible,
            IneligibilityReason = reason,
            Visibility = eligible
                ? TrSpotVisibility.TR_SINGLE_ELIGIBLE
                : (inMask && trSide ? TrSpotVisibility.SHADOW_VISIBLE : TrSpotVisibility.AUTHORITY_INELIGIBLE),
            StartFixture = fixture.Name,
            StartX = fixture.X, StartY = fixture.Y, StartZ = fixture.Z,
        };
    }
}
