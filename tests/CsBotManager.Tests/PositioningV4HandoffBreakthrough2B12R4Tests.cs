using System;
using System.IO;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4HandoffBreakthrough2B12R4Tests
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
    public void PrimaryFromFreezeEnd_DefaultNeverAllowsKnifeInOpeningTransit()
    {
        var fsm = new PositioningV4WeaponReadinessFsm(); // default allowKnifeDuringOpening = false
        Assert.False(fsm.AllowKnifeDuringOpening);

        // Mesmo longe da risk boundary (8000ms), com arma primaria pronta -> NUNCA emite AllowKnife = true
        fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 2, Tick: 100, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 8000.0,
            ActiveWeapon: "weapon_ak47", ActiveWeaponHandle: 55, NextPrimaryAttackTick: 90,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        var d2 = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 2, Tick: 101, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 7980.0,
            ActiveWeapon: "weapon_ak47", ActiveWeaponHandle: 55, NextPrimaryAttackTick: 90,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));

        Assert.Equal(PositioningV4WeaponReadinessState.PRIMARY_READY_CONFIRMED, d2.State);
        Assert.True(d2.PrimaryReadyConfirmed);
        Assert.False(d2.AllowKnife);
    }

    [Fact]
    public void GlobalRouteCertifier_ZeroKnifeDiscount_AndSafeStagingSplitWithinV3Limits()
    {
        var nav = LoadMirageNavMesh();
        var ov = new PositioningV4PhysicallyCertifiedPortalOverride();
        var cert = new PositioningV4GlobalRouteCertifier(ov);

        var rA = cert.BuildAndCertify(nav, 1216f, -307f, -164f, "a_tetris_corner_ramp_palace", CanonicalSector.A, -280f, -1720f, -168f, "A_EXECUTE", true, 2);
        var rB = cert.BuildAndCertify(nav, 1216f, 32f, -164f, "tr_b_tapete_window_market_awp", CanonicalSector.B, -1200f, 680f, -64f, "B_EXECUTE", true, 5);

        Assert.True(rA.Certified);
        Assert.True(rB.Certified);
        Assert.Equal(0.0, rA.KnifeSafeWindowMs);
        Assert.Equal(0.0, rB.KnifeSafeWindowMs);
        Assert.True(rA.FinalV3Route!.DurationP95Ms <= PositioningV4TeamExecutionLifecycle.FrozenV3RouteTimeoutMs);
        Assert.True(rB.FinalV3Route!.DurationP95Ms <= PositioningV4TeamExecutionLifecycle.FrozenV3RouteTimeoutMs);
    }

    [Fact]
    public void PortalTraversal_DetectsPermissibleStepFor5_5uSillAtBApps611To693_AndBlocksOver18u()
    {
        var nav = LoadMirageNavMesh();
        var ctrl = new PositioningV4CertifiedPortalTraversalController();
        var route = new PositioningV4PhaseRoute(
            "STAGING_APPROACH_ROUTE", "test_611_sill", "hash_sill",
            new[] { 524, 611, 693, 704 }, Array.Empty<PositioningV4Waypoint>(), 150.0, 700.0, 950.0, 18000.0);

        // Posicao real onde s8 travou 7/7 vezes (Z = -81.5 vs 693 Z = -76.0 -> +5.5u dentro de sv_stepsize 18u)
        var r1 = ctrl.EvaluateTraversal(nav, route, currentAreaIndex: 1,
            botX: -936.0f, botY: 550.9f, botZ: -81.5f, currentNavAreaId: 611);
        Assert.True(r1.PermissibleStepAhead);

        // Degrau > 18u (STEP_UP proibido) continua bloqueado (PermissibleStepAhead == false)
        var rBlocked = ctrl.EvaluateTraversal(nav, route, currentAreaIndex: 1,
            botX: -936.0f, botY: 550.9f, botZ: -110.0f, currentNavAreaId: 611);
        Assert.False(rBlocked.PermissibleStepAhead);
    }
}
