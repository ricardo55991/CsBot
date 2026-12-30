using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public sealed class DebugLoopIter2FixesTests
{
    [Theory]
    [InlineData(1, 12, 3, false)]
    [InlineData(12, 12, 3, false)]
    [InlineData(13, 12, 3, true)]
    [InlineData(14, 12, 3, false)]
    [InlineData(24, 12, 3, false)]
    [InlineData(25, 12, 3, false)]
    [InlineData(27, 12, 3, false)]
    [InlineData(28, 12, 3, true)]
    [InlineData(30, 12, 3, false)]
    [InlineData(31, 12, 3, true)]
    public void ShouldSwapSidesBeforeOfficialRound_HandlesMr12AndMr3Overtime(
        int officialRound, int roundsPerHalf, int otPerHalf, bool expected)
    {
        Assert.Equal(expected, RoundLifecycleManager.ShouldSwapSidesBeforeOfficialRound(officialRound, roundsPerHalf, otPerHalf));
    }

    [Fact]
    public void EvaluateMicroMoveWallStall_BacksOffAfter1200ms_ClearsOnMove_PreservesCounterStrafe()
    {
        // Primeiro tick parado a 0u/s inicia contagem sem cancelar
        bool sup1 = MicroMoveEngine.EvaluateMicroMoveWallStall(false, true, 0f, 10.0f, null, -1f, out var ss1, out var bo1);
        Assert.False(sup1);
        Assert.Equal(10.0f, ss1);
        Assert.Equal(-1f, bo1);

        // Após 1.2s parado no chão, cancela override e aplica backoff de 2.0s
        bool sup2 = MicroMoveEngine.EvaluateMicroMoveWallStall(false, true, 2f, 11.25f, ss1, bo1, out var ss2, out var bo2);
        Assert.True(sup2);
        Assert.Null(ss2);
        Assert.Equal(13.25f, bo2);

        // Durante backoff, continua suprimido
        bool sup3 = MicroMoveEngine.EvaluateMicroMoveWallStall(false, true, 50f, 12.0f, ss2, bo2, out _, out _);
        Assert.True(sup3);

        // Após backoff com velocidade >= 15u/s, libera e limpa contador
        bool sup4 = MicroMoveEngine.EvaluateMicroMoveWallStall(false, true, 20f, 13.5f, 13.3f, bo2, out var ss4, out _);
        Assert.False(sup4);
        Assert.Null(ss4);

        // CounterStrafe nunca é suprimido por guarda de wall-stall
        bool supCs = MicroMoveEngine.EvaluateMicroMoveWallStall(true, true, 0f, 12.0f, 10.0f, 13.25f, out _, out _);
        Assert.False(supCs);
    }

    [Fact]
    public void EvaluateStuck2DWindow_Proactive3sOverrideDetectsStallBefore6sAlert()
    {
        var res = BotLocomotionDriver.EvaluateStuck2DWindow(
            curX: 100f, curY: 100f,
            targetX: 800f, targetY: 100f,
            checkStartX: 100f, checkStartY: 100f,
            checkStartDistToTarget2D: 700f,
            elapsedSeconds: 3.1f,
            previousStuckCount: 0,
            config: BotSystemConfig.Default,
            windowOverrideSeconds: 3.0f);

        Assert.True(res.IsStuck2D);
        Assert.Equal(1, res.NewStuckStage);

        // Sem override, janela padrão de 6.0s continua inalterada
        var def = BotLocomotionDriver.EvaluateStuck2DWindow(
            curX: 100f, curY: 100f,
            targetX: 800f, targetY: 100f,
            checkStartX: 100f, checkStartY: 100f,
            checkStartDistToTarget2D: 700f,
            elapsedSeconds: 3.1f,
            previousStuckCount: 0,
            config: BotSystemConfig.Default);
        Assert.False(def.IsStuck2D);
        Assert.Equal("WINDOW_NOT_ELAPSED", def.ActionRecommended);
    }

    [Fact]
    public void IsAuthorizedStandstillHold_AcceptsAuthorizedTimedAndOnnxHold_RejectsUnstuckTransit()
    {
        Assert.True(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            "JIGGLE_INFO", false, null, false, MovementIntentSource.TacticalNavigation, winningIsHoldAuthorized: true));
        Assert.True(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            "AGGRESSIVE_POKE", false, null, false, MovementIntentSource.MicroMove, winningIsHoldAuthorized: true));
        Assert.False(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            "AGGRESSIVE_POKE", false, null, false, MovementIntentSource.EmergencyFallback, winningIsHoldAuthorized: false));
    }
}
