using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public sealed class DebugLoopIter5FixesTests
{
    [Fact]
    public void Arbitrator_CounterStrafeHoldStop_WinsOverCounterStrafeUsercmdVector_WhileMicroMoveKeepsNonStopPreference()
    {
        var arb = new MovementArbitrator();
        arb.Config.ArbitrationHysteresisTicks = 0;
        arb.BeginTick(100, 10.0f, 1L);

        // Dentro de CounterStrafe, HoldStop (IsStopping=true) deve vencer UsercmdVector (IsStopping=false)
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 2,
            BotName = "BotCS",
            InternalRoundId = 1L,
            GameTick = 100,
            CurrentTime = 10.0f,
            ExpiresAtTime = 10.2f,
            Source = MovementIntentSource.CounterStrafe,
            Kind = MovementCommandKind.UsercmdVector,
            Reason = "LegacyCounterStrafeMove",
            IsStopping = false
        });
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 2,
            BotName = "BotCS",
            InternalRoundId = 1L,
            GameTick = 100,
            CurrentTime = 10.0f,
            ExpiresAtTime = 10.2f,
            Source = MovementIntentSource.CounterStrafe,
            Kind = MovementCommandKind.HoldStop,
            Reason = "WeaponBrake(Rifle:180u/s)",
            IsStopping = true
        });

        var csDecision = arb.CollectAndResolveIntents(2, 100, 10.0f);
        Assert.NotNull(csDecision);
        Assert.True(csDecision!.WinningIntent.IsStopping);
        Assert.Equal("WeaponBrake(Rifle:180u/s)", csDecision.WinningIntent.Reason);

        // Nas demais fontes (ex: MicroMove), não-StandStill (IsStopping=false) mantém preferência
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 3,
            BotName = "BotMM",
            InternalRoundId = 1L,
            GameTick = 100,
            CurrentTime = 10.0f,
            ExpiresAtTime = 10.2f,
            Source = MovementIntentSource.MicroMove,
            Kind = MovementCommandKind.HoldStop,
            Reason = "MicroMoveStandStill",
            IsStopping = true
        });
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 3,
            BotName = "BotMM",
            InternalRoundId = 1L,
            GameTick = 100,
            CurrentTime = 10.0f,
            ExpiresAtTime = 10.2f,
            Source = MovementIntentSource.MicroMove,
            Kind = MovementCommandKind.UsercmdVector,
            Reason = "MicroMoveStrafe",
            IsStopping = false
        });

        var mmDecision = arb.CollectAndResolveIntents(3, 100, 10.0f);
        Assert.NotNull(mmDecision);
        Assert.False(mmDecision!.WinningIntent.IsStopping);
        Assert.Equal("MicroMoveStrafe", mmDecision.WinningIntent.Reason);
    }

    [Fact]
    public void ShouldInterruptTransitForThreat_DoesNotFreezeOnAudioOnlyInvestigation()
    {
        Assert.False(BotLocomotionDriver.ShouldInterruptTransitForThreat(
            isEnemyVisible: false,
            yieldToNativeCombat: false,
            hasVisualThreatController: false,
            recentCombatDamage: false));

        Assert.True(BotLocomotionDriver.ShouldInterruptTransitForThreat(
            isEnemyVisible: true,
            yieldToNativeCombat: false,
            hasVisualThreatController: false,
            recentCombatDamage: false));

        Assert.True(BotLocomotionDriver.ShouldInterruptTransitForThreat(
            isEnemyVisible: false,
            yieldToNativeCombat: true,
            hasVisualThreatController: false,
            recentCombatDamage: false));

        Assert.True(BotLocomotionDriver.ShouldInterruptTransitForThreat(
            isEnemyVisible: false,
            yieldToNativeCombat: false,
            hasVisualThreatController: true,
            recentCombatDamage: false));

        Assert.True(BotLocomotionDriver.ShouldInterruptTransitForThreat(
            isEnemyVisible: false,
            yieldToNativeCombat: false,
            hasVisualThreatController: false,
            recentCombatDamage: true));
    }

    [Fact]
    public void ShouldHoldStableBeforeFirstShot_Covers350msWindowAndReleasesOnShot()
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

        Assert.False(BotLocomotionDriver.ShouldHoldStableBeforeFirstShot(
            enemyVisible: true,
            allowCloseRunAndGun: false,
            speed2D: 0f,
            maxSafeSpeed: 78f,
            enemyFirstSeenTime: 10.00f,
            holdUntilTime: 0f,
            windowStartTime: 0f,
            lastFirearmShotTime: 10.20f,
            currentTime: 10.22f));
    }
}
