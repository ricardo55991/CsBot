using Xunit;

namespace CsBotManager.Tests;

public class GameplayBehaviorFixesTests
{
    [Fact]
    public void StripForbiddenMicroMoveJump_RemovesJumpOnFlatCombatAndCrouch()
    {
        ulong duckJump = BotLocomotionDriver.IN_DUCK | BotLocomotionDriver.IN_JUMP;
        Assert.Equal(BotLocomotionDriver.IN_DUCK, MicroMoveEngine.StripForbiddenMicroMoveJump(duckJump, false, false, 30f));
        Assert.Equal(0UL, MicroMoveEngine.StripForbiddenMicroMoveJump(BotLocomotionDriver.IN_JUMP, true, false, 30f));
        Assert.Equal(0UL, MicroMoveEngine.StripForbiddenMicroMoveJump(BotLocomotionDriver.IN_JUMP, false, true, 30f));
        Assert.Equal(0UL, MicroMoveEngine.StripForbiddenMicroMoveJump(BotLocomotionDriver.IN_JUMP, false, false, 5f));
        Assert.Equal(BotLocomotionDriver.IN_JUMP, MicroMoveEngine.StripForbiddenMicroMoveJump(BotLocomotionDriver.IN_JUMP, false, false, 30f));
    }

    [Fact]
    public void FilterNonCanaryButtons_BlocksMicroMoveCrouchAndCooldownJumps()
    {
        ulong jumpOnly = BotLocomotionDriver.IN_JUMP;
        ulong duckJump = BotLocomotionDriver.IN_DUCK | BotLocomotionDriver.IN_JUMP;

        // MicroMove jump stripped unless explicit StepUp
        Assert.Equal(0UL, MovementArbitrator.FilterNonCanaryButtons(jumpOnly, false, MovementIntentSource.MicroMove, "ONNX_Hotzone_Act49", -100f, -150f, 500, null));
        // Duck+Jump always stripped
        Assert.Equal(BotLocomotionDriver.IN_DUCK, MovementArbitrator.FilterNonCanaryButtons(duckJump, false, MovementIntentSource.Unstuck, "STAGE2_StepUp", -100f, -150f, 500, null));
        // Unstuck StepUp allowed when dz >= 20u and outside cooldown
        Assert.Equal(jumpOnly, MovementArbitrator.FilterNonCanaryButtons(jumpOnly, false, MovementIntentSource.Unstuck, "STAGE2_StepUp", -120f, -150f, 500, 350));
        // Same StepUp blocked inside 96-tick cooldown or when enemy visible
        Assert.Equal(0UL, MovementArbitrator.FilterNonCanaryButtons(jumpOnly, false, MovementIntentSource.Unstuck, "STAGE2_StepUp", -120f, -150f, 400, 350));
        Assert.Equal(0UL, MovementArbitrator.FilterNonCanaryButtons(jumpOnly, true, MovementIntentSource.Unstuck, "STAGE2_StepUp", -120f, -150f, 500, 350));
    }

    [Fact]
    public void TrySanitizeLookAtTarget_PreventsSkyStareAndCombatOverride()
    {
        // Rejects too close (< 15u) and combat override
        Assert.False(MovementArbitrator.TrySanitizeLookAtTarget(100f, 200f, 500f, 102f, 202f, 0f, false, out _, out _, out _));
        Assert.False(MovementArbitrator.TrySanitizeLookAtTarget(500f, 200f, 64f, 100f, 200f, 0f, true, out _, out _, out _));

        // Clamps extreme Z to prevent -60 deg sky stare
        Assert.True(MovementArbitrator.TrySanitizeLookAtTarget(300f, 200f, 999f, 100f, 200f, 0f, false, out _, out _, out float safeZ));
        // dist2D=200 => maxDz=80 around eyeZ=64 => safeZ <= 144
        Assert.InRange(safeZ, 64f, 144.01f);
    }

    [Fact]
    public void FormatRoundClock_NeverExceedsMaxRoundTimeOrFreezesWhenInvalid()
    {
        Assert.Equal("01:55", MatchTelemetryLogger.FormatRoundClock(-1f, 0f, 1832f));
        Assert.Equal("01:25", MatchTelemetryLogger.FormatRoundClock(85.2f, 500f, 400f));
        Assert.Equal("01:25", MatchTelemetryLogger.FormatRoundClock(-1f, 430f, 400f));
    }

    [Fact]
    public void ShouldAlertTeammateForTrade_TriggersNearVictimEvenWhenKillerFar()
    {
        Assert.False(BotLocomotionDriver.ShouldAlertTeammateForTrade(1800f, 1100f, 1200f, 950f));
        Assert.True(BotLocomotionDriver.ShouldAlertTeammateForTrade(1800f, 1100f, 450f, 950f));
        Assert.True(BotLocomotionDriver.ShouldAlertTeammateForTrade(800f, 1100f, null, 950f));
    }
}
