using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Marco 2B.10.17.4 - regressao do defeito geometrico que impedia o segmento final
/// de b_short_pillar_bomb_control de certificar: o caminho de areas mais curto entre
/// 1837 e 1584 atravessa portais de 7,5u (arestas de triangulacao), enquanto existe
/// alternativa com largura minima de 75u. Constantes do plugin, sem CS2.
/// </summary>
public sealed class CandidateRouteWidePortal2B1017_4Tests
{
    private const float TargetX = -1393.0f, TargetY = 248.6f, TargetZ = -168.0f;
    private const float EntryX = -2330.0f, EntryY = -145.0f, EntryZ = -164.0f;
    private const string Spot = "b_short_pillar_bomb_control";
    private const string Corridor = "B_MARKET";
    private const int FromArea = 1837;
    private const int ToArea = 1584;

    private static NavMeshGraph Nav => NavMeshGraph.Default!;

    private static double MinWidthAlong(NavMeshGraph nav, int[] areas, bool ignoreUnspecified = false)
    {
        double min = double.MaxValue;
        for (int i = 1; i < areas.Length; i++)
        {
            double w = nav.GetPortalWidth(areas[i - 1], areas[i]);
            if (w < 0)
            {
                if (ignoreUnspecified) continue;
                return -1;
            }
            min = Math.Min(min, w);
        }
        return min == double.MaxValue ? -1 : min;
    }

    [Fact]
    public void ShortestAreaPathBetween1837And1584UsesSubMinimumPortals()
    {
        var forbidden = GeometricTransitionCatalog.GetForbiddenNavAreasForCorridor(Corridor);
        var (connected, _, path) = Nav.FindShortestAreaPath(FromArea, ToArea, forbidden, double.PositiveInfinity);
        Assert.True(connected, "deve existir caminho na navmesh entre 1837 e 1584");
        double min = MinWidthAlong(Nav, path);
        Assert.True(min < PositioningV3SegmentCertifier.MinPortalWidthUnits,
            $"defeito original: caminho mais curto deve usar portal estreito (min={min})");
    }

    [Fact]
    public void WidePortalAlternativeExistsFor1837And1584()
    {
        var forbidden = GeometricTransitionCatalog.GetForbiddenNavAreasForCorridor(Corridor);
        var (connected, _, path) = Nav.FindShortestAreaPath(
            FromArea, ToArea, forbidden, double.PositiveInfinity,
            PositioningV3SegmentCertifier.MinPortalWidthUnits);
        Assert.True(connected, "deve existir caminho alternativo somente com portais >= 24u");
        double min = MinWidthAlong(Nav, path);
        Assert.True(min >= PositioningV3SegmentCertifier.MinPortalWidthUnits,
            $"todos os portais do caminho alternativo devem ser >= 24u (min={min})");
    }

    [Fact]
    public void LegitimateNarrowCorridorDoesNotBecomeUnreachable()
    {
        // Corredor real de mercado (1448 -> 1706) nao possui caminho apenas com portais >= 24u:
        // o fallback deve preservar o comportamento historico (nunca negar o corredor).
        var forbidden = GeometricTransitionCatalog.GetForbiddenNavAreasForCorridor(Corridor);
        var (wideConnected, _, _) = Nav.FindShortestAreaPath(
            1448, 1706, forbidden, double.PositiveInfinity,
            PositioningV3SegmentCertifier.MinPortalWidthUnits);
        Assert.False(wideConnected, "nao deve existir caminho 1448->1706 apenas com portais >= 24u");

        var (fallbackConnected, _, _) = Nav.FindShortestAreaPathPreferringWidePortals(
            1448, 1706, forbidden, double.PositiveInfinity,
            PositioningV3SegmentCertifier.MinPortalWidthUnits);
        Assert.True(fallbackConnected, "fallback deve manter o corredor legitimo alcancavel");
    }

    [Fact]
    public void CandidateFinalSegmentCertifiesAfterWidePortalRetry()
    {
        var nav = Nav;
        var transitions = GeometricTransitionCatalog.BuildTransitionsForCtRoute(
            Corridor, Spot, TargetX, TargetY, TargetZ);
        var wps = transitions.Select(t => t.ToRouteWaypoint()).ToList();
        if (wps.Count == 0 || !string.Equals(wps[^1].Name, Spot, StringComparison.Ordinal))
        {
            wps.Add(new RouteWaypoint { Name = Spot, X = TargetX, Y = TargetY, Z = TargetZ });
        }

        var forbidden = GeometricTransitionCatalog.GetForbiddenNavAreasForCorridor(Corridor);
        var original = PositioningV3SegmentCertifier.CertifyRoute(
            Spot, wps, nav, forbidden, "test", "SITE_ENTRY");
        Assert.True(original.AllCertified, "rota original do template deve continuar certificando");

        var suggestion = new OpeningRouteSuggestion
        {
            RoundId = 1,
            RawSlot = 1,
            Team = "CT",
            TargetSpot = Spot,
            TargetSector = "Bombsite B",
            RouteId = "test",
            AllowedCorridor = Corridor,
            OrderedWaypoints = wps,
            TransitionWaypoints = transitions,
        };

        int templateCount = wps.Count;
        bool applied = PositioningV3CandidateRouteCatalog.TryApplyCorrectedFinalSegment(
            suggestion, nav, keepTransitionChain: true, out string failure);
        Assert.True(applied, $"segmento final corrigido deve aplicar (failure={failure})");

        var candidate = PositioningV3SegmentCertifier.CertifyRoute(
            Spot, suggestion.OrderedWaypoints, nav, forbidden, "test", "SITE_ENTRY");
        Assert.True(candidate.AllCertified,
            $"rota candidata deve certificar integralmente (first_failure={candidate.FirstFailure})");
        Assert.True(suggestion.OrderedWaypoints.Count > templateCount,
            "rota candidata deve inserir waypoints criticos no segmento final");
    }

    [Fact]
    public void RuntimeEntryMayStartAtBSiteEntry()
    {
        // Entrada exata observada em runtime (chain_tail do trace REAL): o segmento final
        // parte de ct_b_site_entry e tem 1016u; nao pode permanecer sem rota certificada.
        var nav = Nav;
        var build = PositioningV3CandidateRouteCatalog.BuildCorrectedFinalSegment(
            Spot, EntryX, EntryY, EntryZ, TargetX, TargetY, TargetZ, nav,
            GeometricTransitionCatalog.GetForbiddenNavAreasForCorridor(Corridor));
        Assert.True(build.Built, $"segmento final a partir de ct_b_site_entry deve certificar (reason={build.Reason})");
        Assert.True(build.Certified, "segmento final construido deve estar certificado");
        Assert.Contains(build.Decisions, d => d.Contains("WIDE_PORTAL_PATH_REQUESTED", StringComparison.Ordinal));
    }
}
