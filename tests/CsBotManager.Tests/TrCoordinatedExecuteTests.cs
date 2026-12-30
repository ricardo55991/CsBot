using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class TrCoordinatedExecuteTests
{
    private static TrExecuteCoordinationState MakeState(float startedAt = 10f)
    {
        var s = new TrExecuteCoordinationState
        {
            PlanDecisionId = "R1_TR_EXEC_A",
            TargetSite = "A",
            UtilityCommitStartedAt = startedAt,
            EntrySlot = 1,
            TraderSlot = 2,
            EntryFlashSlot = 3
        };
        s.SmokeThrowerBySector["ct_a"] = 4;
        s.SmokeStageBySector["ct_a"] = ExecuteUtilityStage.Requested;
        s.EntryFlashStage = ExecuteUtilityStage.Requested;
        return s;
    }

    [Fact]
    public void DoesNotOpenEntryMerelyOnGrenadeThrown()
    {
        var st = MakeState(10f);
        st.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.Thrown);

        var eval = TrExecuteSyncEvaluator.Evaluate(st, now: 11.0f, roundTimeRemaining: 60f, aliveTrCount: 5, hasSubstituteForFailedSmoke: false);
        Assert.Equal(ExecuteSyncAction.HoldUtilityCommit, eval.Action);
        Assert.False(eval.AllCriticalSmokesActive);
    }

    [Fact]
    public void TriggersFlashOnlyAfterSmokeCoverageConfirmedThenOpensEntryOnFlashDetonate()
    {
        var st = MakeState(10f);
        st.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.ActiveCoverage);

        var evalFlash = TrExecuteSyncEvaluator.Evaluate(st, now: 12.5f, roundTimeRemaining: 60f, aliveTrCount: 5, hasSubstituteForFailedSmoke: false);
        Assert.Equal(ExecuteSyncAction.TriggerEntryFlash, evalFlash.Action);

        st.AdvanceFlashStage(ExecuteUtilityStage.Thrown, 12.6f);
        var evalWaitPop = TrExecuteSyncEvaluator.Evaluate(st, now: 13.0f, roundTimeRemaining: 59f, aliveTrCount: 5, hasSubstituteForFailedSmoke: false);
        Assert.Equal(ExecuteSyncAction.HoldUtilityCommit, evalWaitPop.Action);

        st.AdvanceFlashStage(ExecuteUtilityStage.Detonated, 14.2f);
        var evalOpen = TrExecuteSyncEvaluator.Evaluate(st, now: 14.2f, roundTimeRemaining: 58f, aliveTrCount: 5, hasSubstituteForFailedSmoke: false);
        Assert.Equal(ExecuteSyncAction.OpenEntryAndTrader, evalOpen.Action);
        Assert.True(evalOpen.FlashReadyForEntry);
    }

    [Fact]
    public void FailedCriticalSmokeReassignsOrPivotsOrSlowClears()
    {
        var st = MakeState(10f);
        st.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.Failed);

        var sub = TrExecuteSyncEvaluator.Evaluate(st, now: 11f, roundTimeRemaining: 50f, aliveTrCount: 4, hasSubstituteForFailedSmoke: true);
        Assert.Equal(ExecuteSyncAction.ReassignDeadThrower, sub.Action);

        var pivot = TrExecuteSyncEvaluator.Evaluate(st, now: 11f, roundTimeRemaining: 45f, aliveTrCount: 4, hasSubstituteForFailedSmoke: false);
        Assert.Equal(ExecuteSyncAction.AdaptPivotOtherSite, pivot.Action);

        var slow = TrExecuteSyncEvaluator.Evaluate(st, now: 11f, roundTimeRemaining: 20f, aliveTrCount: 2, hasSubstituteForFailedSmoke: false);
        Assert.Equal(ExecuteSyncAction.AdaptContactSlowClear, slow.Action);
    }

    [Fact]
    public void SmokeSyncTimeoutPreventsIndefiniteWaiting()
    {
        var st = MakeState(10f);
        var cfg = new TacticalUtilityTuningConfig { ExecuteSmokeSyncTimeoutSeconds = 5.0f };
        var eval = TrExecuteSyncEvaluator.Evaluate(st, now: 15.5f, roundTimeRemaining: 50f, aliveTrCount: 5, hasSubstituteForFailedSmoke: false, cfg);
        Assert.Equal(ExecuteSyncAction.AdaptContactSlowClear, eval.Action);
    }
}
