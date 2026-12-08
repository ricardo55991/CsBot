using System;
using System.IO;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4TSpawnFix2B12R5Tests
{
    private static NavMeshGraph LoadMirageNavMesh()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var nav = NavMeshGraph.LoadFromFile(Path.Combine(dir!.FullName, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void ForwardNearestAreaSnap_SnapsAcrossWideTSpawnSliver_AndBlocksAcrossNarrowChoke()
    {
        var nav = LoadMirageNavMesh();
        var ctrl = new PositioningV4CertifiedPortalTraversalController();

        // Caso 1: fatia curta de T-Spawn (789 -> 788 -> 786) com portais largos (>= 24u) -> snap seguro para 786!
        var wideRoute = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "test_tspawn_sliver", "hash_tspawn",
            new[] { 789, 788, 786, 755 }, Array.Empty<PositioningV4Waypoint>(), 220.0, 900.0, 1200.0, 14000.0);
        Assert.True(nav.TryGetAreaView(786, out var av786));
        var rSnap = ctrl.EvaluateTraversal(nav, wideRoute, currentAreaIndex: 0,
            botX: av786.Cx, botY: av786.Cy, botZ: av786.Cz, currentNavAreaId: 786);
        Assert.True(rSnap.PortalAdvanced);
        Assert.Equal(2, rSnap.NextAreaIndex);
        Assert.Equal("FORWARD_NEAREST_AREA_SNAP_NO_CHOKE", rSnap.AdvancementReason);

        // Caso 2: fronteira estreita B Apps (492 -> 516 tem portalWidth 16.5u < 24u) -> PROIBIDO pular choke!
        var chokeRoute = new PositioningV4PhaseRoute(
            "STAGING_APPROACH_ROUTE", "test_choke_guard", "hash_choke",
            new[] { 492, 516, 524 }, Array.Empty<PositioningV4Waypoint>(), 160.0, 800.0, 1000.0, 18000.0);
        Assert.True(nav.TryGetAreaView(524, out var av524));
        var rBlocked = ctrl.EvaluateTraversal(nav, chokeRoute, currentAreaIndex: 0,
            botX: av524.Cx, botY: av524.Cy, botZ: av524.Cz, currentNavAreaId: 524);
        Assert.False(rBlocked.PortalAdvanced);
        Assert.Equal(0, rBlocked.NextAreaIndex);
    }

    [Fact]
    public void OffCorridorLateralBump_DisablesCertifiedRawLock_SoEngineSteersBackToPortal()
    {
        var nav = LoadMirageNavMesh();
        var ctrl = new PositioningV4CertifiedPortalTraversalController();
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "test_755_754", "hash_755",
            new[] { 786, 755, 754, 641 }, Array.Empty<PositioningV4Waypoint>(), 250.0, 1000.0, 1400.0, 14000.0);

        Assert.True(nav.TryGetAreaView(755, out var av755));
        // Bot empurrado lateralmente para area adjacente fora de areas[] (ex: Area 478) -> CertifiedPortalConditionsValid = false
        var resOff = ctrl.EvaluateTraversal(nav, route, currentAreaIndex: 1,
            botX: av755.Cx + 40f, botY: av755.Cy + 40f, botZ: av755.Cz, currentNavAreaId: 478);
        Assert.False(resOff.CertifiedPortalConditionsValid);

        // Quando o bot esta dentro da area certificada 755 -> CertifiedPortalConditionsValid = true (travessia estrita)
        var resOn = ctrl.EvaluateTraversal(nav, route, currentAreaIndex: 1,
            botX: av755.Cx, botY: av755.Cy, botZ: av755.Cz, currentNavAreaId: 755);
        Assert.True(resOn.CertifiedPortalConditionsValid);
    }

    [Fact]
    public void TopologicalRecovery_Applies40uLateralOffsetOnFirstAttemptAroundArea697Crate()
    {
        var nav = LoadMirageNavMesh();
        var steer = new PositioningV4CorridorSteeringController();
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT_ROUTE", "test_697_709", "hash_697",
            new[] { 747, 697, 709 }, Array.Empty<PositioningV4Waypoint>(), 200.0, 900.0, 1200.0, 14000.0);

        Assert.True(nav.TryGetPortalMidpoint(697, 709, out float pmx, out float pmy, out _));
        var rec = steer.SelectTopologicalRecoveryNode(nav, route, currentAreaIndex: 1, attemptIndex: 1);

        Assert.True(rec.Valid);
        Assert.Equal("UNCROSSED_PORTAL_MIDPOINT", rec.NodeStrategy);
        Assert.False(rec.BehindCompletedPortal);
        double offsetFromMid = Math.Sqrt((rec.TargetX - pmx) * (rec.TargetX - pmx) + (rec.TargetY - pmy) * (rec.TargetY - pmy));
        Assert.InRange(offsetFromMid, 35.0, 45.0);
    }

    [Fact]
    public void AExecuteStagingSplit_RecedesSafelyWithinFrozenV3Limits_WithZeroKnifeDiscount()
    {
        var nav = LoadMirageNavMesh();
        var ov = new PositioningV4PhysicallyCertifiedPortalOverride();
        var cert = new PositioningV4GlobalRouteCertifier(ov);

        var rA = cert.BuildAndCertify(nav, 1216f, -307f, -164f, "a_tetris_corner_ramp_palace", CanonicalSector.A, -280f, -1720f, -168f, "A_EXECUTE", true, 2);
        Assert.True(rA.Certified);
        Assert.Equal(0.0, rA.KnifeSafeWindowMs);
        Assert.NotNull(rA.FinalV3Route);
        Assert.True(rA.FinalV3Route!.NavLengthUnits <= 650.0);
        Assert.True(rA.FinalV3Route!.DurationP95Ms <= PositioningV4TeamExecutionLifecycle.FrozenV3RouteTimeoutMs);
    }
}
