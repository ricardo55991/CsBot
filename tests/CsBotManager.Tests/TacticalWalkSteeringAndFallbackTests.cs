using System;
using System.Collections.Generic;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public class TacticalWalkSteeringAndFallbackTests
{
    [Fact]
    public void ComputeBoundedWalkVelocityStep_CapsAccelerationAt28UnitsPerTickAndRespectsSpeedTiers()
    {
        // Stops cleanly within arrival radius (<= 55u)
        bool stopped = NativeCcsBotLocomotionBridge.ComputeBoundedWalkVelocityStep(
            0f, 0f, 40f, 0f, 100f, 0f, rawDist2D: 50f, hurry: false, sneak: false, cornerNudgeDegrees: 0f,
            out float sx, out float sy);
        Assert.False(stopped);
        Assert.Equal(100f, sx);
        Assert.Equal(0f, sy);

        // From standstill, deltaV is capped strictly at 28.0 u/tick
        Assert.True(NativeCcsBotLocomotionBridge.ComputeBoundedWalkVelocityStep(
            0f, 0f, 500f, 0f, 0f, 0f, rawDist2D: 500f, hurry: true, sneak: false, cornerNudgeDegrees: 0f,
            out float hx, out float hy));
        Assert.InRange(MathF.Sqrt(hx * hx + hy * hy), 27.9f, 28.01f);

        // Near target (70u) slows down smoothly below full run speed (<= 120u/s)
        Assert.True(NativeCcsBotLocomotionBridge.ComputeBoundedWalkVelocityStep(
            0f, 0f, 70f, 0f, 120f, 0f, rawDist2D: 70f, hurry: true, sneak: false, cornerNudgeDegrees: 0f,
            out float nx, out float ny));
        Assert.True(nx <= 120.01f && ny == 0f);

        // Sneak caps at 125 u/s
        Assert.True(NativeCcsBotLocomotionBridge.ComputeBoundedWalkVelocityStep(
            0f, 0f, 500f, 0f, 120f, 0f, rawDist2D: 500f, hurry: false, sneak: true, cornerNudgeDegrees: 0f,
            out float skx, out float sky));
        Assert.InRange(skx, 124.9f, 125.1f);
        Assert.Equal(0f, sky, 3);

        // Normal caps at 215 u/s; hurry caps at 235 u/s
        Assert.True(NativeCcsBotLocomotionBridge.ComputeBoundedWalkVelocityStep(
            0f, 0f, 500f, 0f, 210f, 0f, rawDist2D: 500f, hurry: false, sneak: false, cornerNudgeDegrees: 0f,
            out float nmX, out _));
        Assert.InRange(nmX, 214.9f, 215.1f);

        Assert.True(NativeCcsBotLocomotionBridge.ComputeBoundedWalkVelocityStep(
            0f, 0f, 500f, 0f, 220f, 0f, rawDist2D: 500f, hurry: true, sneak: false, cornerNudgeDegrees: 0f,
            out float hrX, out _));
        Assert.InRange(hrX, 234.9f, 235.1f);
    }

    [Fact]
    public void ComputeBoundedWalkVelocityStep_AppliesCornerStuckLateralRotation()
    {
        Assert.True(NativeCcsBotLocomotionBridge.ComputeBoundedWalkVelocityStep(
            0f, 0f, 200f, 0f, 0f, 0f, rawDist2D: 300f, hurry: false, sneak: false, cornerNudgeDegrees: 35f,
            out float rx, out float ry));

        float mag = MathF.Sqrt(rx * rx + ry * ry);
        float angleDeg = MathF.Atan2(ry, rx) * (180f / MathF.PI);
        Assert.InRange(mag, 27.9f, 28.01f);
        Assert.InRange(angleDeg, 34.8f, 35.2f);
    }

    [Fact]
    public void SelectSafeStuckReplacementSpot_NeverSendsTrOrC4CarrierToTrSpawnSafe()
    {
        var trSpawnSafe = new TacticalSpot
        {
            Id = "tr_spawn_safe", Side = "TR", AssociatedBombsite = "None", X = 1350f, Y = -950f, Z = -168f
        };
        var current = new TacticalSpot
        {
            Id = "tr_b_apps_kitchen_control", Side = "TR", AssociatedBombsite = "B",
            X = -1112f, Y = 687f, Z = -80f, FallbackSpotId = "tr_spawn_safe"
        };
        var altB = new TacticalSpot
        {
            Id = "tr_b_apps_house_staging", Side = "TR", AssociatedBombsite = "B",
            X = -764f, Y = 522f, Z = -77f, FallbackSpotId = "tr_spawn_safe"
        };
        var altA = new TacticalSpot
        {
            Id = "tr_a_ramp_staging_wait", Side = "TR", AssociatedBombsite = "A",
            X = 320f, Y = -1590f, Z = -168f, FallbackSpotId = "tr_spawn_safe"
        };
        var spots = new List<TacticalSpot> { trSpawnSafe, current, altB, altA };
        TacticalSpot? Resolve(string id) => spots.Find(s => s.Id == id);

        // Offensive TR stuck (not planted) -> picks same-site TR staging spot, NEVER tr_spawn_safe
        var picked = BotLocomotionDriver.SelectSafeStuckReplacementSpot(
            current, "TR", isBombCarrier: false, isBombPlanted: false,
            curX: 1216f, curY: -115f, spots, Resolve, _ => false, new HashSet<string>());
        Assert.NotNull(picked);
        Assert.Equal("tr_b_apps_house_staging", picked!.Id);

        // C4 carrier stuck even if all alternatives are blacklisted -> returns null instead of tr_spawn_safe
        var carrierPicked = BotLocomotionDriver.SelectSafeStuckReplacementSpot(
            current, "TR", isBombCarrier: true, isBombPlanted: false,
            curX: 1216f, curY: -115f, spots, Resolve,
            id => id != "tr_spawn_safe", new HashSet<string>());
        Assert.Null(carrierPicked);
    }

    [Fact]
    public void IsAuthorizedStandstillHold_AllowsV4AnchoredAndCtReachedHold_ButFlagsStuckTrInSpawn()
    {
        // Anchored V4 bot with JIGGLE_INFO is an authorized hold
        Assert.True(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            stance: "JIGGLE_INFO",
            isHoldingSpotWithRemaining: false,
            latestOutcome: null,
            isDefusing: false,
            winningSource: MovementIntentSource.TacticalNavigation,
            winningIsHoldAuthorized: false,
            isV4HoldOrAnchored: true,
            isCtHoldingReachedSpot: false));

        // CT holding a reached defensive spot is authorized even if HoldDurationRemaining <= 0
        Assert.True(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            stance: "AGGRESSIVE_POKE",
            isHoldingSpotWithRemaining: false,
            latestOutcome: null,
            isDefusing: false,
            winningSource: MovementIntentSource.TacticalNavigation,
            winningIsHoldAuthorized: false,
            isV4HoldOrAnchored: false,
            isCtHoldingReachedSpot: true));

        // TR stuck in spawn trying to navigate MUST still trigger STANDSTILL_LIMIT_EXCEEDED
        Assert.False(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            stance: "JIGGLE_INFO",
            isHoldingSpotWithRemaining: false,
            latestOutcome: null,
            isDefusing: false,
            winningSource: MovementIntentSource.EmergencyFallback,
            winningIsHoldAuthorized: false,
            isV4HoldOrAnchored: false,
            isCtHoldingReachedSpot: false));
    }
}
