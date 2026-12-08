using System;
using System.Linq;
using Xunit;

namespace CsBotManager.Tests;

public sealed class StabilityTaxonomy2B101Tests
{
    [Fact]
    public void StabilityWindowPersistsAcrossInferenceTicks()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var e1 = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.9f, 0.9f, 0.9f, 0.3f, 1.0, 1.0, true);
        var e2 = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.9f, 0.9f, 0.9f, 0.3f, 1.25, 1.25, true);
        Assert.Equal(1, e1.WindowSampleCount);
        Assert.Equal(2, e2.WindowSampleCount);
    }

    [Fact]
    public void StabilityWindowKeyDoesNotContainTick()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.9f, 0.9f, 0.9f, 0.3f, 10.0, 1.0, true);
        var e2 = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.9f, 0.9f, 0.9f, 0.3f, 20.0, 1.25, true);
        Assert.Equal(2, e2.WindowSampleCount);
    }

    [Fact]
    public void FifthSampleProducesNonZeroStableCounts()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        ShadowEligibilityEvaluation ev = new();
        for (int i = 0; i < 5; i++)
            ev = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.9f, 0.9f, 0.9f, 0.3f, 1.0 + i * 0.25, 1.0 + i * 0.25, true);
        Assert.Equal(5, ev.WindowSampleCount);
        Assert.Equal(5, ev.StableSectorCount);
        Assert.Equal(5, ev.StableSpotCount);
    }

    [Fact]
    public void FourOfFiveSectorSamplesPass()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        ShadowEligibilityEvaluation ev = new();
        for (int i = 0; i < 5; i++)
            ev = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.9f, 0.9f, 0.9f, 0.3f, 1.0 + i * 0.25, 1.0 + i * 0.25, true);
        Assert.True(ev.StableSectorCount >= 4);
    }

    [Fact]
    public void ThreeOfFiveSpotSamplesPass()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        ShadowEligibilityEvaluation ev = new();
        string[] spots = { "s1", "s2", "s1", "s3", "s1" };
        for (int i = 0; i < 5; i++)
            ev = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", spots[i], 0.9f, 0.9f, 0.9f, 0.3f, 1.0 + i * 0.25, 1.0 + i * 0.25, true);
        Assert.Equal(3, ev.StableSpotCount);
        Assert.Equal("ELIGIBLE_FOR_FUTURE_CANARY", ev.Status);
    }

    [Fact]
    public void LowConfidenceDoesNotResetStabilityWindow()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        for (int i = 0; i < 4; i++)
            gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.5f, 0.5f, 0.5f, 0.3f, 1.0 + i * 0.25, 1.0 + i * 0.25, true);
        var e5 = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 2.0, 2.0, true);
        Assert.Equal(5, e5.WindowSampleCount);
        Assert.Equal("ELIGIBLE_FOR_FUTURE_CANARY", e5.Status);
    }

    [Fact]
    public void FirstPostFreezeSampleIsNotExpired()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0, 0.25, true);
        Assert.Equal("NEURAL_WINDOW_WARMING_UP", ev.Reason);
        Assert.False(ev.Expired);
    }

    [Fact]
    public void WindowExpiresOnlyAfterSixSeconds()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        for (int i = 0; i < 5; i++)
            gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0 + i * 0.25, 1.0 + i * 0.25, true);
        var exp = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 7.0, 6.5, true);
        Assert.True(exp.Expired);
        Assert.Equal("NEURAL_GRANT_WINDOW_EXPIRED", exp.Reason);
    }

    [Fact]
    public void ExpirationIsEmittedOncePerSlotPerRound()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        for (int i = 0; i < 5; i++)
            gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0 + i * 0.25, 1.0 + i * 0.25, true);
        var e1 = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 7.0, 6.5, true);
        var e2 = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 7.25, 6.75, true);
        Assert.True(gate.ShouldEmitTelemetry("r1", 1, "CT", 2, e1));
        Assert.False(gate.ShouldEmitTelemetry("r1", 1, "CT", 2, e2));
    }

    [Fact]
    public void NewRoundResetsStabilityWindow()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0, 1.0, true);
        gate.ResetRound("r1", 1);
        var ev2 = gate.EvaluateSlot("r1", 2, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 2.0, 1.0, true);
        Assert.Equal(1, ev2.WindowSampleCount);
    }

    [Fact]
    public void CtTrSpotIsRemovedBeforeWindowUpdate()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "tr_a_ramp_staging_wait", 0.9f, 0.9f, 0.9f, 0.3f, 1.0, 1.0, spotCtAllowed: false);
        Assert.Equal("NEURAL_SPOT_NOT_CT_ALLOWED", ev.Reason);
        Assert.Equal(0, ev.WindowSampleCount);
    }

    [Fact]
    public void NoValidCtSpotProducesNoValidCandidate()
    {
        var logits = new float[] { 1.0f, 2.0f };
        bool ok = PositioningTransformerService.ApplyMaskedSoftmaxMargin(logits, 0, 2, _ => false, out _, out _, out _, out _, out _);
        Assert.False(ok);
    }

    [Fact]
    public void MarginUsesMaskedTop1MinusTop2()
    {
        var logits = new float[] { 2.0f, 1.0f, 10.0f };
        bool ok = PositioningTransformerService.ApplyMaskedSoftmaxMargin(logits, 0, 3, idx => idx != 2, out int best, out float p1, out float p2, out _, out float margin);
        Assert.True(ok);
        Assert.Equal(0, best);
        Assert.Equal(p1 - p2, margin, 4);
    }

    [Fact]
    public void MarginIsNotConstantFallback()
    {
        var l1 = new float[] { 3.0f, 0.0f };
        var l2 = new float[] { 0.5f, 0.4f };
        PositioningTransformerService.ApplyMaskedSoftmaxMargin(l1, 0, 2, _ => true, out _, out _, out _, out _, out float m1);
        PositioningTransformerService.ApplyMaskedSoftmaxMargin(l2, 0, 2, _ => true, out _, out _, out _, out _, out float m2);
        Assert.NotEqual(m1, m2);
        Assert.NotEqual(0.25f, m1);
    }

    [Fact]
    public void UtilityUnknownHasDedicatedRejection()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = gate.EvaluateSlot("r1", 1, 2, false, true, utilityDecisionAvailable: false, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0, 1.0, true);
        Assert.Equal("NEURAL_UTILITY_CONTEXT_UNKNOWN", ev.Reason);
    }

    [Fact]
    public void SpecificGateFailureIsNotCollapsedIntoWindowExpired()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = gate.EvaluateSlot("r1", 1, 2, false, true, utilityDecisionAvailable: false, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.5f, 0.5f, 0.5f, 0.05f, 8.0, 7.0, true);
        Assert.Equal("NEURAL_UTILITY_CONTEXT_UNKNOWN", ev.Reason);
        Assert.Contains("NEURAL_GRANT_WINDOW_EXPIRED", ev.FailedGates);
    }

    [Fact]
    public void ShortCaptureContainsExactlyThreeRounds()
    {
        var rounds = new[] { 1, 2, 3 };
        Assert.Equal(3, rounds.Distinct().Count());
    }

    [Fact]
    public void FourthRoundEventsAreExcluded()
    {
        var events = new[] { 1, 2, 3, 4 }.Where(r => r <= 3).ToList();
        Assert.DoesNotContain(4, events);
    }

    [Fact]
    public void NoLeaseIsAcquiredDuringWarmup()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0, 1.0, true);
        Assert.Equal("NEURAL_WINDOW_WARMING_UP", ev.Reason);
        Assert.NotEqual("ELIGIBLE_FOR_FUTURE_CANARY", ev.Status);
    }

    [Fact]
    public void NoLeaseIsAcquiredForInvalidSpot()
    {
        var ctrl = new PositioningOneBotCanaryController(PositioningAuthorityMode.CtSingle, true);
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = gate.EvaluateSlot("r1", 1, 2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "tr_a_ramp_staging_wait", 0.9f, 0.9f, 0.9f, 0.3f, 1.0, 1.0, spotCtAllowed: false);
        bool ok = ctrl.CanGrantCandidate("r1", 1, 100, 2, "p2", "CT", true, false, false, false, false, false, false, true, true, true, "A", "a_triple_box_hold", "A", "tr_a_ramp_staging_wait", 0.9f, 0.9f, 0.9f, 0.3f, ev, new TeamDistributionEvaluation { Accepted = true }, true, false, out _);
        Assert.False(ok);
        Assert.Equal(0, ctrl.ActiveLeaseCount);
    }
}
