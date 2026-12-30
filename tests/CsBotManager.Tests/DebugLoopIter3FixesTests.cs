using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public sealed class DebugLoopIter3FixesTests
{
    [Fact]
    public void ShouldHoldStableBeforeFirstShot_HoldsStationaryRiflerUntilShotOrTimeout()
    {
        // Rifler parado a 0 u/s ao avistar inimigo: segura estabilidade antes do 1º tiro (evita ONNX arremessar p/ 176 u/s)
        Assert.True(BotLocomotionDriver.ShouldHoldStableBeforeFirstShot(
            enemyVisible: true,
            allowCloseRunAndGun: false,
            speed2D: 0f,
            maxSafeSpeed: 78f,
            enemyFirstSeenTime: 10.00f,
            holdUntilTime: 0f,
            windowStartTime: 0f,
            lastFirearmShotTime: 0f,
            currentTime: 10.15f));

        // Assim que dispara o 1º tiro, libera movimento/strafe/retreat imediatamente
        Assert.False(BotLocomotionDriver.ShouldHoldStableBeforeFirstShot(
            enemyVisible: true,
            allowCloseRunAndGun: false,
            speed2D: 0f,
            maxSafeSpeed: 78f,
            enemyFirstSeenTime: 10.00f,
            holdUntilTime: 0f,
            windowStartTime: 0f,
            lastFirearmShotTime: 10.16f,
            currentTime: 10.18f));

        // Após 0.24s sem atirar, libera para jamais congelar como estátua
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

        // SMG/pistola perto (allowCloseRunAndGun) não é travada
        Assert.False(BotLocomotionDriver.ShouldHoldStableBeforeFirstShot(
            enemyVisible: true,
            allowCloseRunAndGun: true,
            speed2D: 180f,
            maxSafeSpeed: 135f,
            enemyFirstSeenTime: 10.00f,
            holdUntilTime: 0f,
            windowStartTime: 0f,
            lastFirearmShotTime: 0f,
            currentTime: 10.10f));

        // Bot correndo com rifle (> 78 u/s) freia
        Assert.True(BotLocomotionDriver.ShouldHoldStableBeforeFirstShot(
            enemyVisible: true,
            allowCloseRunAndGun: false,
            speed2D: 180f,
            maxSafeSpeed: 78f,
            enemyFirstSeenTime: 10.00f,
            holdUntilTime: 0f,
            windowStartTime: 0f,
            lastFirearmShotTime: 0f,
            currentTime: 10.10f));
    }

    [Fact]
    public void IsAuthorizedStandstillHold_ExemptsActiveVisualCombat_StillFlagsStuckTransit()
    {
        Assert.True(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            "AGGRESSIVE_POKE", false, null, false, null, winningIsHoldAuthorized: false, isEnemyVisible: true));

        Assert.False(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            "AGGRESSIVE_POKE", false, null, false, null, winningIsHoldAuthorized: false, isEnemyVisible: false));
    }
}
