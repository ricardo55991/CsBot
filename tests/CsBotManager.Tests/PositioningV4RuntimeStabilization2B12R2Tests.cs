using System;
using System.IO;
using System.Linq;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4RuntimeStabilization2B12R2Tests
{
    private static NavMeshGraph LoadMirageNavMesh()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        string p = Path.Combine(dir!.FullName, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        var nav = NavMeshGraph.LoadFromFile(p);
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void WeaponAuthorityLease_SuppressesCompetingWriters_AndAllowsCombatPreemption()
    {
        var auth = new PositioningV4WeaponAuthorityLease();
        auth.AcquireForPair(slotA: 2, slotB: 5, tick: 100);

        Assert.True(auth.IsExclusiveOwner(2));
        Assert.True(auth.IsExclusiveOwner(5));
        Assert.False(auth.IsExclusiveOwner(7));

        // Writers nao emergenciais bloqueados
        Assert.False(auth.TryAuthorizeExternalWriter(2, "MOBILITY_CONTROLLER_KNIFE_SWITCH", isCombatEmergency: false, tick: 105));
        Assert.False(auth.TryAuthorizeExternalWriter(5, "BOT_LOCOMOTION_THROW_GRENADE", isCombatEmergency: false, tick: 106));
        Assert.Equal(2, auth.SuppressedCompetingWritesCount);

        // Preempcao de combate permitida (sinaliza cancelamento fail-closed)
        Assert.True(auth.TryAuthorizeExternalWriter(2, "COMBAT_PREEMPTION", isCombatEmergency: true, tick: 110));

        // Liberacao limpa
        auth.ReleaseAll(tick: 120);
        Assert.False(auth.IsExclusiveOwner(2));
        Assert.Equal(0, auth.ActiveLeaseCount);
    }

    [Fact]
    public void WeaponReadinessFsm_RequiresNextPrimaryAttackTick_AndTwoTickStability_AndThrottles250ms()
    {
        var fsm = new PositioningV4WeaponReadinessFsm(allowKnifeDuringOpening: true);

        // 1) Faca segura em OPENING_TRANSIT longe da risk boundary
        var s0 = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 3, Tick: 100, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 4000.0,
            ActiveWeapon: "weapon_knife", ActiveWeaponHandle: 10, NextPrimaryAttackTick: 90,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        Assert.Equal(PositioningV4WeaponReadinessState.KNIFE_ACTIVE_SAFE, s0.State);

        // 2) Aproximando da risk boundary (< 1200ms) -> solicita troca unica (1/2)
        var s1 = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 3, Tick: 200, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 900.0,
            ActiveWeapon: "weapon_knife", ActiveWeaponHandle: 10, NextPrimaryAttackTick: 200,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        Assert.Equal(PositioningV4WeaponReadinessState.PRIMARY_SWITCH_REQUESTED, s1.State);
        Assert.True(s1.ShouldEmitSwitchCommand);

        // 3) 4 ticks depois (< 250ms throttle = 16 ticks) -> NAO emite spam!
        var s2 = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 3, Tick: 204, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 800.0,
            ActiveWeapon: "weapon_knife", ActiveWeaponHandle: 10, NextPrimaryAttackTick: 204,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        Assert.False(s2.ShouldEmitSwitchCommand);

        // 4) ActiveWeapon virou weapon_ak47, mas NextPrimaryAttackTick > Tick (deploy em andamento) -> PRIMARY_DEPLOYING
        var s3 = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 3, Tick: 210, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 700.0,
            ActiveWeapon: "weapon_ak47", ActiveWeaponHandle: 42, NextPrimaryAttackTick: 240,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        Assert.Equal(PositioningV4WeaponReadinessState.PRIMARY_DEPLOYING, s3.State);
        Assert.False(s3.PrimaryReadyConfirmed);

        // 5) NextPrimaryAttackTick <= Tick: 1o tick estavel ainda deploying; 2o tick consecutivo -> PRIMARY_READY_CONFIRMED!
        var s4 = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 3, Tick: 240, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 300.0,
            ActiveWeapon: "weapon_ak47", ActiveWeaponHandle: 42, NextPrimaryAttackTick: 240,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        Assert.False(s4.PrimaryReadyConfirmed);

        var s5 = fsm.Evaluate(new WeaponReadinessInput(
            BotSlot: 3, Tick: 241, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            InsideSafeRegion: true, InsideRiskOrChoke: false, RemainingMsToRisk: 280.0,
            ActiveWeapon: "weapon_ak47", ActiveWeaponHandle: 42, NextPrimaryAttackTick: 240,
            AmmoOrSecondaryValid: true, CompetingWriterDetectedSinceConfirm: false, CombatPreempt: false));
        Assert.Equal(PositioningV4WeaponReadinessState.PRIMARY_READY_CONFIRMED, s5.State);
        Assert.True(s5.PrimaryReadyConfirmed);
        Assert.True(s5.StabilityTicks >= 2);
    }

    [Fact]
    public void Coordinator_WithFlagsOff_RemainsCompletelyInactive_AndDoesNotBlockWriters()
    {
        var flagsOff = new PositioningV4FeatureFlags(); // todas default false
        var coord = new PositioningV4AtomicExecutionCoordinator(flagsOff);
        Assert.False(coord.IsActive);
        Assert.False(coord.IsWeaponAuthorityActiveForSlot(2));
        Assert.True(coord.TryAuthorizeExternalWeaponWriter(2, "MOBILITY_CONTROLLER_KNIFE_SWITCH", false, 100));
    }

    [Fact]
    public void CorridorSteeringController_AdvancesTopologicallyAlongNavAreas_WithZeroCheckpointSkip()
    {
        var nav = LoadMirageNavMesh();
        var ov = new PositioningV4PhysicallyCertifiedPortalOverride();
        var cert = new PositioningV4GlobalRouteCertifier(ov);
        var route = cert.BuildAndCertify(
            nav, 1296f, 208f, -160f,
            "tr_b_apps_house_staging", CanonicalSector.B,
            -1200f, 680f, -64f,
            "B_EXECUTE", v4FlagsEnabled: true, botSlot: 4);

        Assert.True(route.Certified);
        Assert.NotNull(route.OpeningRoute);
        Assert.True(route.OpeningRoute!.NavAreas.Length >= 2);

        var steer = new PositioningV4CorridorSteeringController();
        int area0 = route.OpeningRoute.NavAreas[0];
        int area1 = route.OpeningRoute.NavAreas[1];
        Assert.True(nav.TryGetAreaView(area1, out var av1));

        // Bot alcanca NavArea 1 -> avanca topologicamente de indice 0 para 1 sem pular checkpoints
        var step = steer.EvaluateStep(nav, route.OpeningRoute, currentAreaIndex: 0,
            botX: av1.Cx, botY: av1.Cy, botZ: av1.Cz, currentNavAreaId: area1);

        Assert.Equal(1, step.NextAreaIndex);
        Assert.NotEqual("HOLD_CURRENT", step.ProgressReason);
        Assert.True(step.TopologicalProgressMade);
    }

    [Fact]
    public void TopologicalRecovery_SelectsCorridorCenterAndPortal_WithoutExceedingLimits()
    {
        var nav = LoadMirageNavMesh();
        var ov = new PositioningV4PhysicallyCertifiedPortalOverride();
        var cert = new PositioningV4GlobalRouteCertifier(ov);
        var route = cert.BuildAndCertify(
            nav, 1296f, 208f, -160f,
            "tr_b_apps_house_staging", CanonicalSector.B,
            -1200f, 680f, -64f,
            "B_EXECUTE", v4FlagsEnabled: true, botSlot: 4);

        Assert.True(route.Certified);
        var steer = new PositioningV4CorridorSteeringController();
        var recNode = steer.SelectTopologicalRecoveryNode(nav, route.OpeningRoute!, currentAreaIndex: 1, attemptIndex: 1);

        Assert.True(recNode.Valid);
        Assert.False(recNode.BehindCompletedPortal);
        Assert.Contains(recNode.NodeStrategy, new[] { "CURRENT_CORRIDOR_SAFE_CENTER", "UNCROSSED_PORTAL_MIDPOINT", "NEXT_CORRIDOR_LOOKAHEAD" });
    }
}
