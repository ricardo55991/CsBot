using System;
using System.Collections.Generic;
using System.IO;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4NativeSuppression2B12R8Tests
{
    private static DirectoryInfo FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        return dir!;
    }

    private static NavMeshGraph LoadMirageNavMesh()
    {
        var nav = NavMeshGraph.LoadFromFile(Path.Combine(FindRepoRoot().FullName, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void Ownership_ActiveV4SlotsHoldSuppressionLease_FlagsOffReturnsFalse_AndAtomicHandoffHasZeroGapAndZeroDualOwner()
    {
        // Flags OFF -> false
        var coordOff = new PositioningV4AtomicExecutionCoordinator(new PositioningV4FeatureFlags());
        Assert.False(coordOff.IsNativeLocomotionSuppressionActiveForSlot(2));
        Assert.Equal(0, coordOff.NativeSuppressionLease.ActiveLeaseCount);

        var nav = LoadMirageNavMesh();
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true,
        };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var bots = new List<FreezeBotInput>
        {
            new(2, "SUPPORT", false, true, false, true, 1216f, 32f, -164f),
            new(5, "LURK", false, true, false, true, 1296f, 208f, -160f),
        };
        var spots = new List<TeamSpotInput>
        {
            new("tr_b_tapete_window_market_awp", CanonicalSector.B, true, true, -1200f, 680f, -64f),
            new("tr_b_apps_house_staging", CanonicalSector.B, true, true, -1040f, 600f, -64f),
        };
        var plan = coord.Planner.BuildFreezeTimePlan(nav, 1, "B", "hash_r8_own", bots, spots, true);
        Assert.NotNull(plan);
        Assert.True(coord.TryCommitFreezePlan(plan!, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(101, true, true));

        // Slots V4 ativos tem lease; slot nao-V4 nao tem
        Assert.True(coord.IsNativeLocomotionSuppressionActiveForSlot(plan!.SlotA));
        Assert.True(coord.IsNativeLocomotionSuppressionActiveForSlot(plan.SlotB));
        Assert.False(coord.IsNativeLocomotionSuppressionActiveForSlot(9));
        Assert.Equal(2, coord.NativeSuppressionLease.ActiveLeaseCount);
        Assert.Equal(PositioningV4NativeLocomotionSuppressionLease.V4OwnerLabel, coord.NativeSuppressionLease.GetSafeTimeOwner(plan.SlotA));

        // Transferencia atomica V4->V3: ownership_gap_ticks == 0, dual_owner_ticks == 0
        var tr = coord.NativeSuppressionLease.CommitAtomicHandoffToV3(plan.SlotA, plan.SlotB, 500, v3RouteCertified: true, v3ReservationsCommitted: true);
        Assert.True(tr.Committed);
        Assert.Equal(0, tr.OwnershipGapTicks);
        Assert.Equal(0, tr.DualOwnerTicks);
        Assert.True(tr.V4SuppressionLeaseReleased);
        Assert.False(coord.IsNativeLocomotionSuppressionActiveForSlot(plan.SlotA));
        Assert.False(coord.IsNativeLocomotionSuppressionActiveForSlot(plan.SlotB));
        Assert.Equal(0, coord.NativeSuppressionLease.ActiveLeaseCount);
    }

    [Fact]
    public void SafeTime_V4PluginSourceNeverClearsSafeTimeInOpeningTransit()
    {
        string path = Path.Combine(FindRepoRoot().FullName, "src", "CsBotManager", "PositioningV4", "CsBotManagerPlugin.PositioningV4.cs");
        string content = File.ReadAllText(path);
        // SafeTime so pode ser zerado em fases de risco/choke (>= STAGING_APPROACH) contra CCSBot::EquipKnife nativo
        Assert.Contains("bool inRiskOrChokePhase = cmd.Phase >= PositioningV4ExecutionPhase.STAGING_APPROACH;", content);
        Assert.DoesNotContain("pb.SafeTime = 0.0f;", content);
    }

    [Fact]
    public void Preemption_EnemyVisibleDamageContactC4AndObjectiveCancelImmediatelyAndReleaseSuppressionLease()
    {
        var nav = LoadMirageNavMesh();
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true,
        };

        foreach (string trigger in new[] { "ENEMY_VISIBLE", "DAMAGE", "CONTACT", "CRITICAL_SOUND", "C4", "OBJECTIVE" })
        {
            var coord = new PositioningV4AtomicExecutionCoordinator(flags);
            var bots = new List<FreezeBotInput>
            {
                new(2, "SUPPORT", false, true, false, true, 1216f, 32f, -164f),
                new(5, "LURK", false, true, false, true, 1296f, 208f, -160f),
            };
            var spots = new List<TeamSpotInput>
            {
                new("tr_b_tapete_window_market_awp", CanonicalSector.B, true, true, -1200f, 680f, -64f),
                new("tr_b_apps_house_staging", CanonicalSector.B, true, true, -1040f, 600f, -64f),
            };
            var plan = coord.Planner.BuildFreezeTimePlan(nav, 1, "B", $"hash_{trigger}", bots, spots, true);
            Assert.NotNull(plan);
            Assert.True(coord.TryCommitFreezePlan(plan!, 100));
            Assert.True(coord.TryActivateOnFreezeEnd(101, true, true));
            Assert.True(coord.IsNativeLocomotionSuppressionActiveForSlot(plan!.SlotA));

            var cmd = coord.EvaluateBotTick(
                botSlot: plan.SlotA, tick: 102, x: 1216f, y: 32f, z: -164f, speed2D: 215.0,
                activeWeapon: "weapon_ak47", weaponDeployReady: true, isAlive: true,
                enemyVisible: trigger == "ENEMY_VISIBLE",
                hasContact: trigger == "CONTACT",
                tookDamage: trigger == "DAMAGE",
                criticalSound: trigger == "CRITICAL_SOUND",
                c4Valid: trigger != "C4",
                objectiveValid: trigger != "OBJECTIVE",
                plantIntent: false, nearestTeammateDistU: 200.0, nearestTeammateSpeedUps: 215.0,
                nav: nav, currentNavAreaId: plan.RouteA.OpeningRoute!.NavAreas[0],
                activeWeaponHandle: 42, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true, currentSafeTime: 25.0f);

            Assert.False(cmd.V4Controlling);
            Assert.False(coord.IsActive);
            Assert.False(coord.IsNativeLocomotionSuppressionActiveForSlot(plan.SlotA));
            Assert.Equal(0, coord.NativeSuppressionLease.ActiveLeaseCount);
            Assert.Equal(0, coord.ActiveLeaseCount);
        }
    }

    [Fact]
    public void Regression_DefaultFlagsOff_AndFrozenLimitsPreserved()
    {
        var defFlags = new PositioningV4FeatureFlags();
        Assert.False(defFlags.PositioningV4Enabled);
        Assert.False(defFlags.PositioningV4FullRouteExecutionEnabled);
        Assert.False(defFlags.PositioningV4TrTwoBotEnabled);
        Assert.False(defFlags.IsFullRouteTrTwoBotActive);
        Assert.Equal(24.0, PositioningV3SegmentCertifier.MinPortalWidthUnits);
        Assert.Equal(14000.0, PositioningV4TeamExecutionLifecycle.OpeningPhaseDeadlineMs);
        Assert.Equal(18000.0, PositioningV4TeamExecutionLifecycle.StagingApproachDeadlineMs);
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
    }
}
