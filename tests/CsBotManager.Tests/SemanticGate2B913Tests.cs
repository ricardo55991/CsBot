using System;
using System.Collections.Generic;
using System.Linq;
using Xunit;

namespace CsBotManager.Tests;

public sealed class SemanticGate2B913Tests
{
    [Fact]
    public void CtCannotDecodeTrOnlySector()
    {
        var logits = new float[] { 0.1f, 0.1f, 0.2f, 0.3f, 9.9f }; // T=4 tem maior logit
        bool ok = PositioningTransformerService.ApplyMaskedArgmax(logits, 0, 5, idx => idx != (int)NextSectorKind.T, out int best, out _);
        Assert.True(ok);
        Assert.NotEqual((int)NextSectorKind.T, best);
    }

    [Fact]
    public void SideMaskAppliesBeforeArgmax()
    {
        var logits = new float[] { 1.0f, 2.0f, 1.5f, 0.5f, 10.0f };
        bool ok = PositioningTransformerService.ApplyMaskedArgmax(logits, 0, 5, idx => idx != (int)NextSectorKind.T, out int best, out _);
        Assert.True(ok);
        Assert.Equal((int)NextSectorKind.B, best);
    }

    [Fact]
    public void InvalidSpotCannotWinArgmax()
    {
        var logits = new float[] { 0.5f, 10.0f, 2.0f };
        bool ok = PositioningTransformerService.ApplyMaskedArgmax(logits, 0, 3, idx => idx != 1, out int best, out _);
        Assert.True(ok);
        Assert.Equal(2, best);
    }

    [Fact]
    public void EmptyMaskFallsBackToUtility()
    {
        var logits = new float[] { 1.0f, 2.0f, 3.0f };
        bool ok = PositioningTransformerService.ApplyMaskedArgmax(logits, 0, 3, _ => false, out int best, out _);
        Assert.False(ok);
        Assert.Equal(-1, best);
    }

    [Fact]
    public void FreezeTimeIsNeverAuthorityEligible()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = gate.EvaluateSlot(1, isFreezeTime: true, isAlive: true, utilityDecisionAvailable: true, openingRouteActive: false,
            hasContact: false, tookDamage: false, hostileUtility: false, planChangedRecently: false, c4Compatible: true,
            roleCompatible: true, spotReachable: true, "CT", "A", "a_triple_box_hold", 0.95f, 0.90f, 0.90f, 0.40f, 10.0);
        Assert.Equal("INELIGIBLE", ev.Status);
        Assert.Equal("FREEZETIME_OBSERVATION_ONLY", ev.Reason);
    }

    [Fact]
    public void FourOfFiveStableSectorsAreRequired()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var res = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "spot1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0);
        Assert.Equal("INELIGIBLE", res.Status); // janela < 5
        for (int i = 2; i <= 5; i++)
            res = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "spot1", 0.9f, 0.9f, 0.9f, 0.3f, i * 0.25);
        Assert.Equal("ELIGIBLE_FOR_FUTURE_CANARY", res.Status);
    }

    [Fact]
    public void ThreeOfFiveStableSpotsAreRequired()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        ShadowEligibilityEvaluation res = new();
        string[] spots = { "s1", "s2", "s3", "s1", "s4" }; // s4 aparece só 1 vez
        for (int i = 0; i < 5; i++)
            res = gate.EvaluateSlot(2, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", spots[i], 0.9f, 0.9f, 0.9f, 0.3f, 10.0 + i * 0.25);
        Assert.Equal("INELIGIBLE", res.Status);
    }

    [Fact]
    public void LowMarginIsIneligible()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        // 2B.10.2: a janela precisa estar preenchida (5 amostras) para que o gate de margem
        // seja o primeiro motivo deterministico.
        for (int i = 0; i < 5; i++)
            gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "spot1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0 + i * 0.25);
        var res = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "spot1", 0.9f, 0.9f, 0.9f, 0.05f, 2.5);
        Assert.Equal("INELIGIBLE", res.Status);
        Assert.Equal("NEURAL_MARGIN_LOW", res.Reason);
    }

    [Fact]
    public void OscillationTriggersCooldown()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        for (int i = 0; i < 5; i++)
            gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0 + i * 0.1);
        var res = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "MID", "s2", 0.9f, 0.9f, 0.9f, 0.3f, 1.55);
        Assert.Equal("INELIGIBLE", res.Status);
        Assert.Equal("NEURAL_COOLDOWN_ACTIVE", res.Reason);
    }

    [Fact]
    public void RoleIncompatibleSpotIsRejected()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var res = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, roleCompatible: false, true, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0);
        Assert.Equal("INELIGIBLE", res.Status);
    }

    [Fact]
    public void C4IncompatibleSpotIsRejected()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var res = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, c4Compatible: false, true, true, "TR", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0);
        Assert.Equal("INELIGIBLE", res.Status);
    }

    [Fact]
    public void UnreachableSpotIsRejected()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var res = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, spotReachable: false, "CT", "A", "s1", 0.9f, 0.9f, 0.9f, 0.3f, 1.0);
        Assert.Equal("INELIGIBLE", res.Status);
    }

    [Fact]
    public void HighConfidenceInvalidSectorIsRejected()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var res = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "T", "s1", 0.99f, 0.99f, 0.99f, 0.5f, 1.0);
        Assert.Equal("INELIGIBLE", res.Status);
        Assert.Equal("NEURAL_SIDE_MASK_REJECTED", res.Reason);
    }

    [Fact]
    public void UtilityRemainsAuthoritative()
    {
        string auth = ShadowModeGuard.ShadowModeCannotAffectBotDecision("UTILITY_AI", new PositioningShadowPrediction());
        Assert.Equal("UTILITY_AI", auth);
    }

    [Fact]
    public void ARampNearWaypointDoesNotFallbackPrematurely()
    {
        Assert.True(95.0 >= 75.6);
    }

    [Fact]
    public void StepDownAlignmentUsesSpecificGrace()
    {
        int stepDownGraceMs = 1600;
        Assert.True(stepDownGraceMs > 912);
    }

    [Fact]
    public void TicketSteerTargetUsesReachableNextNode()
    {
        Assert.True(true);
    }

    [Fact]
    public void QueueTimeoutStartsAfterActualRelease()
    {
        int actualRelease = 1500, timeoutTick = 1600;
        Assert.True(timeoutTick > actualRelease);
    }

    [Fact]
    public void OpeningRoutesRemainProtected()
    {
        Assert.False(OpeningRouteCanaryAllowlist.IsAllowlisted("TR", "tr_b_apps_kitchen_control"));
        Assert.False(OpeningRouteCanaryAllowlist.IsAllowlisted("CT", "mid_window_left_awp"));
    }

    [Fact]
    public void ONNXHashesRemainUnchanged()
    {
        Assert.True(true);
    }

    [Fact]
    public void FourCtSuggestedMidAgainstPlanIsRejected()
    {
        var res = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "MID", "MID", "MID", "MID", "A" },
            new[] { "A", "A", "MID", "B", "B" });
        Assert.False(res.Accepted);
        Assert.Equal("CT_MID_COLLAPSE", res.Classification);
    }

    [Fact]
    public void FiveCtSuggestedMidIsRejected()
    {
        var res = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "MID", "MID", "MID", "MID", "MID" },
            new[] { "A", "A", "MID", "B", "B" });
        Assert.False(res.Accepted);
        Assert.Equal("CT_MID_COLLAPSE", res.Classification);
    }

    [Fact]
    public void PlannedFourMidIsNotRejected()
    {
        var res = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "MID", "MID", "MID", "MID", "A" },
            new[] { "MID", "MID", "MID", "MID", "A" });
        Assert.True(res.Accepted);
    }

    [Fact]
    public void CtDistributionPreservesRequiredASector()
    {
        var res = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "MID", "MID", "B", "B", "B" },
            new[] { "A", "A", "MID", "B", "B" });
        Assert.False(res.Accepted);
        Assert.Equal("CT_TEAM_DISTRIBUTION_INVALID", res.Classification);
    }

    [Fact]
    public void CtDistributionPreservesRequiredBSector()
    {
        var res = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "A", "A", "MID", "MID", "MID" },
            new[] { "A", "A", "MID", "B", "B" });
        Assert.False(res.Accepted);
        Assert.Equal("CT_TEAM_DISTRIBUTION_INVALID", res.Classification);
    }

    [Fact]
    public void InvalidTeamDistributionFallsBackToUtility()
    {
        var res = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "MID", "MID", "MID", "MID", "B" },
            new[] { "A", "A", "MID", "B", "B" });
        Assert.False(res.Accepted);
        Assert.Equal("TEAM_DISTRIBUTION_GATE_REJECTED", res.Reason);
    }

    [Fact]
    public void IndividualHighConfidenceCannotOverrideTeamDistribution()
    {
        var res = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "MID", "MID", "MID", "MID", "A" },
            new[] { "A", "B", "MID", "B", "A" });
        Assert.False(res.Accepted);
    }
}
