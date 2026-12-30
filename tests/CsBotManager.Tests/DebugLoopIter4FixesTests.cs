using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager;
using CsBotManager.PositioningV4.CtFullTeam;
using Xunit;

namespace CsBotManager.Tests;

public sealed class DebugLoopIter4FixesTests
{
    private static PositioningV4CtFeatureFlags ActiveFlags() => new()
    {
        PositioningV4CtFullTeamEnabled = true,
        PositioningV4CtFiveBotEnabled = true,
        PositioningV4CtRotationEnabled = true,
        PositioningV4CtRetakeDefuseShadowEnabled = false,
        PositioningV4CtShadowOnlyEnabled = false,
    };

    private static List<CtFreezeBotInput> FiveCtBots() => new()
    {
        new(1, true, true, -1650, -1750, -168),
        new(2, true, false, -1640, -1740, -168),
        new(3, true, true, -1630, -1730, -168),
        new(4, true, false, -1620, -1720, -168),
        new(5, true, false, -1610, -1710, -168),
    };

    private static List<CtSpotInput> CertifiedSpots() => new()
    {
        new("a_triple_box_hold", "A", -400, -1700, -168, 45.0, 9.5, true),
        new("a_shadow_under_palace", "A", -250, -1950, -168, 60.0, 10.2, true),
        new("mid_connector_top_stairs", "Mid", -620, -1080, -168, 90.0, 16.2, true),
        new("b_short_pillar_hold_apps", "B", -1900, 150, -168, 180.0, 12.1, true),
        new("b_forest_bench_hold_apps", "B", -2100, 200, -168, 175.0, 15.0, true),
    };

    [Theory]
    [InlineData(0f, 220f, 0f, 220f, 78f, -250f, 0f)]
    [InlineData(0f, 0f, -200f, 200f, 78f, 0f, 250f)]   // yaw=0, indo direita (-Y) -> freia esquerda (+left)
    [InlineData(0f, 0f, 200f, 200f, 78f, 0f, -250f)]   // yaw=0, indo esquerda (+Y) -> freia direita (-left)
    [InlineData(90f, 200f, 0f, 200f, 78f, 0f, 250f)]   // yaw=90 (+Y), indo direita (+X) -> freia esquerda (+left)
    [InlineData(0f, 40f, 0f, 40f, 78f, 0f, 0f)]        // abaixo do limite seguro -> (0, 0)
    public void ComputeCounterStrafeUsercmdMoves_ProjectsReverseVelocityToSource2ForwardAndLeft(
        float eyeYawDeg,
        float vx,
        float vy,
        float speed2D,
        float maxSafeSpeed,
        float expectedFwd,
        float expectedLeft)
    {
        var (fwd, left) = BotLocomotionDriver.ComputeCounterStrafeUsercmdMoves(
            vx, vy, eyeYawDeg, speed2D, maxSafeSpeed);

        Assert.InRange(fwd, expectedFwd - 0.5f, expectedFwd + 0.5f);
        Assert.InRange(left, expectedLeft - 0.5f, expectedLeft + 0.5f);
    }

    [Fact]
    public void ShouldHoldStableBeforeFirstShot_UsesTighter350msWindow()
    {
        Assert.True(BotLocomotionDriver.ShouldHoldStableBeforeFirstShot(
            enemyVisible: true,
            allowCloseRunAndGun: false,
            speed2D: 0f,
            maxSafeSpeed: 78f,
            enemyFirstSeenTime: 10.00f,
            holdUntilTime: 0f,
            windowStartTime: 0f,
            lastFirearmShotTime: 0f,
            currentTime: 10.30f));

        Assert.False(BotLocomotionDriver.ShouldHoldStableBeforeFirstShot(
            enemyVisible: true,
            allowCloseRunAndGun: false,
            speed2D: 0f,
            maxSafeSpeed: 78f,
            enemyFirstSeenTime: 10.00f,
            holdUntilTime: 0f,
            windowStartTime: 0f,
            lastFirearmShotTime: 0f,
            currentTime: 10.38f));
    }

    [Fact]
    public void CtV4Coordinator_IsSlotHoldingOrAnchored_RespectsOpeningDeploymentHoldStop()
    {
        var flags = ActiveFlags();
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(
            1, "de_mirage", "snap_iter4", FiveCtBots(), CertifiedSpots(), flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B);
        Assert.NotNull(plan);

        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        Assert.True(coord.TryCommitFreezePlan(plan!, tick: 100));
        Assert.True(coord.TeamSpawnEgress.Queue.Count >= 2);

        int releasedSlot = coord.TeamSpawnEgress.Queue[0].Slot;
        int heldSlot = coord.TeamSpawnEgress.Queue[1].Slot;
        var releasedMember = plan!.Members.First(m => m.Slot == releasedSlot);
        var heldMember = plan.Members.First(m => m.Slot == heldSlot);
        var relWp0 = releasedMember.CertifiedRoute!.Waypoints[0];
        var heldWp0 = heldMember.CertifiedRoute!.Waypoints[0];

        var releasedCmd = coord.EvaluateBotTick(
            releasedSlot,
            tick: 101,
            x: relWp0.X,
            y: relWp0.Y,
            z: relWp0.Z,
            activeWeapon: "weapon_m4a1_silencer",
            isAlive: true,
            enemyVisible: false,
            tookDamage: false,
            isBombPlanted: false,
            currentNavAreaId: relWp0.AreaId,
            speed2D: 0.0);

        var heldCmd = coord.EvaluateBotTick(
            heldSlot,
            tick: 101,
            x: heldWp0.X,
            y: heldWp0.Y,
            z: heldWp0.Z,
            activeWeapon: "weapon_m4a1_silencer",
            isAlive: true,
            enemyVisible: false,
            tookDamage: false,
            isBombPlanted: false,
            currentNavAreaId: heldWp0.AreaId,
            speed2D: 0.0);

        Assert.True(releasedCmd.V4Controlling);
        Assert.False(releasedCmd.HoldStop);
        Assert.True(heldCmd.V4Controlling);
        Assert.Equal(CtExecutionPhase.OPENING_DEPLOYMENT, heldCmd.Phase);
        Assert.True(heldCmd.HoldStop);

        Assert.True(coord.IsSlotHoldingOrAnchored(heldSlot));
        Assert.False(coord.IsSlotHoldingOrAnchored(releasedSlot));

        coord.CancelAndRestoreUtilityAi("TEST_CLEANUP", tick: 102);
        Assert.False(coord.IsSlotHoldingOrAnchored(heldSlot));
    }
}
