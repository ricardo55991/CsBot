using Xunit;

namespace CsBotManager.Tests;

public sealed class MlMoveArbitrationAndConflictTests
{
    [Fact]
    public void FrenteB_ArbitratorReconciliationIdentity_ClosesWithZeroResidualUnderHysteresis()
    {
        var arb = new MovementArbitrator();

        // Tick 1: MicroMove competes against EmergencyFallback -> EmergencyFallback wins, MicroMove suppressed
        arb.BeginTick(100, 10.0f, 1);
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 1, GameTick = 100, CurrentTime = 10.0f, ExpiresAtTime = 10.5f,
            Source = MovementIntentSource.EmergencyFallback, Kind = MovementCommandKind.HoldStop, Reason = "Emerg"
        });
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 1, GameTick = 100, CurrentTime = 10.0f, ExpiresAtTime = 10.5f,
            Source = MovementIntentSource.MicroMove, Kind = MovementCommandKind.UsercmdVector, Reason = "MM"
        });
        var d1 = arb.CollectAndResolveIntents(1, 100, 10.0f);
        Assert.NotNull(d1);
        arb.ApplyWinningIntent(d1!, null, null);
        arb.EndTick();

        // Tick 2: No new candidates -> Hysteresis re-applies EmergencyFallback (no new Publish, +1 HysteresisReapplied, +1 Applied)
        arb.BeginTick(101, 10.016f, 1);
        var d2 = arb.CollectAndResolveIntents(1, 101, 10.016f);
        Assert.NotNull(d2);
        Assert.True(d2!.HysteresisPreservedPreviousWinner);
        arb.ApplyWinningIntent(d2, null, null);
        arb.EndTick();

        // Tick 10 (outside hysteresis): MicroMove wins over TacticalNavigation
        arb.BeginTick(110, 10.20f, 1);
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 1, GameTick = 110, CurrentTime = 10.20f, ExpiresAtTime = 10.6f,
            Source = MovementIntentSource.MicroMove, Kind = MovementCommandKind.UsercmdVector, Reason = "MM_Win"
        });
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 1, GameTick = 110, CurrentTime = 10.20f, ExpiresAtTime = 10.6f,
            Source = MovementIntentSource.TacticalNavigation, Kind = MovementCommandKind.NavigateNavMesh, Reason = "Nav"
        });
        var d3 = arb.CollectAndResolveIntents(1, 110, 10.20f);
        Assert.NotNull(d3);
        arb.ApplyWinningIntent(d3!, null, null);
        arb.EndTick();

        var snap = arb.GetAuditSnapshot();
        long pubMm = snap.PublishedBySource["MicroMove"];
        long dwMm = snap.DirectWinsBySource["MicroMove"];
        long supMm = snap.SuppressedPairs["MicroMove_suppressed_by_EmergencyFallback"];
        long appMm = snap.AppliedBySource["MicroMove"];
        long hystMm = snap.HysteresisReappliedBySource.GetValueOrDefault("MicroMove", 0);

        // Closed mathematical identity: Published == DirectWins + Suppressed, Applied == DirectWins + Hysteresis
        Assert.Equal(pubMm, dwMm + supMm);
        Assert.Equal(appMm, dwMm + hystMm);
        Assert.Equal(2, pubMm);
        Assert.Equal(1, dwMm);
        Assert.Equal(1, supMm);
        Assert.Equal(1, appMm);

        // EmergencyFallback had 1 publish, 1 direct win, 1 hysteresis reapply => 2 applied!
        Assert.Equal(1, snap.PublishedBySource["EmergencyFallback"]);
        Assert.Equal(1, snap.DirectWinsBySource["EmergencyFallback"]);
        Assert.Equal(1, snap.HysteresisReappliedBySource["EmergencyFallback"]);
        Assert.Equal(2, snap.AppliedBySource["EmergencyFallback"]);
    }

    [Fact]
    public void FrenteB_MicroMove_SuppressesStandStillOnlyInSafeTransitWithoutVisibleEnemy()
    {
        Assert.True(MicroMoveEngine.ShouldSuppressStandStillInSafeTransit("None_SafeTransitGps", enemyVisible: false));
        Assert.True(MicroMoveEngine.ShouldSuppressStandStillInSafeTransit("NavMesh_GPS", enemyVisible: false));
        Assert.False(MicroMoveEngine.ShouldSuppressStandStillInSafeTransit("None_SafeTransitGps", enemyVisible: true));
        Assert.False(MicroMoveEngine.ShouldSuppressStandStillInSafeTransit("Vision_Spotted", enemyVisible: false));
        Assert.False(MicroMoveEngine.ShouldSuppressStandStillInSafeTransit("Hotzone_PreMapped", enemyVisible: false));
    }
}
