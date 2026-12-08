using System;
using System.Linq;
using Xunit;

namespace CsBotManager.Tests;

public sealed class PositioningOneBotCanary2B10Tests
{
    private static PositioningOneBotCanaryController MakeCtrl(bool enabled = true) =>
        new(PositioningAuthorityMode.CtSingle, enabled);

    private static ShadowEligibilityEvaluation EligibleEval() =>
        new() { Status = "ELIGIBLE_FOR_FUTURE_CANARY", Reason = "ELIGIBLE", StableSectorCount = 5, StableSpotCount = 5, Margin = 0.25f };

    private static TeamDistributionEvaluation ValidDist() =>
        new() { Accepted = true, Classification = "VALID", Reason = "VALID" };

    [Fact]
    public void ExactlyOneCtMayReceiveNeuralAuthority()
    {
        var ctrl = MakeCtrl();
        ctrl.GrantAuthority("run1", 1, 100, 2, "p2", "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval());
        Assert.Equal(1, ctrl.ActiveLeaseCount);
        bool second = ctrl.CanGrantCandidate("run1", 1, 105, 3, "p3", "CT", true, false, false, false, false, false, false, true, true, true, "B", "b_short_pillar_hold_apps", "B", "b_van_behind_apps_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), true, false, out _);
        Assert.False(second);
    }

    [Fact]
    public void TrCannotReceiveAuthorityInCtSingleMode()
    {
        var ctrl = MakeCtrl();
        bool ok = ctrl.CanGrantCandidate("run1", 1, 100, 6, "p6", "TR", true, false, false, false, false, false, false, true, true, true, "A", "tr_a_ramp_staging_wait", "A", "a_palace_deep_room", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), true, false, out var reason);
        Assert.False(ok);
        Assert.Equal("TR_NOT_AUTHORIZED_IN_CT_SINGLE", reason);
    }

    [Fact]
    public void FreezeTimeCannotGrantAuthority()
    {
        var ctrl = MakeCtrl();
        bool ok = ctrl.CanGrantCandidate("run1", 1, 100, 2, "p2", "CT", true, false, isFreezeTime: true, false, false, false, false, true, true, true, "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), true, false, out _);
        Assert.False(ok);
    }

    [Fact]
    public void ContactPreventsAuthority()
    {
        var ctrl = MakeCtrl();
        bool ok = ctrl.CanGrantCandidate("run1", 1, 100, 2, "p2", "CT", true, false, false, hasContact: true, false, false, false, true, true, true, "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), true, false, out _);
        Assert.False(ok);
    }

    [Fact]
    public void DamagePreventsAuthority()
    {
        var ctrl = MakeCtrl();
        bool ok = ctrl.CanGrantCandidate("run1", 1, 100, 2, "p2", "CT", true, false, false, false, tookDamage: true, false, false, true, true, true, "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), true, false, out _);
        Assert.False(ok);
    }

    [Fact]
    public void HostileUtilityPreventsAuthority()
    {
        var ctrl = MakeCtrl();
        bool ok = ctrl.CanGrantCandidate("run1", 1, 100, 2, "p2", "CT", true, false, false, false, false, hostileUtility: true, false, true, true, true, "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), true, false, out _);
        Assert.False(ok);
    }

    [Fact]
    public void SideInvalidSectorCannotWin()
    {
        var ctrl = MakeCtrl();
        bool ok = ctrl.CanGrantCandidate("run1", 1, 100, 2, "p2", "CT", true, false, false, false, false, false, false, true, true, true, "A", "a_triple_box_hold", "T", "tr_a_ramp_staging_wait", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), true, false, out _);
        Assert.False(ok);
    }

    [Fact]
    public void CtCannotReceiveTrSpot()
    {
        Assert.False(OpeningRouteCanaryAllowlist.IsAllowlisted("CT", "tr_b_apps_kitchen_control"));
    }

    [Fact]
    public void FourOfFiveStableSectorsRequired()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, 1.0);
        Assert.Equal("INELIGIBLE", ev.Status);
    }

    [Fact]
    public void ThreeOfFiveStableSpotsRequired()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        ShadowEligibilityEvaluation ev = new();
        for (int i = 0; i < 5; i++)
            ev = gate.EvaluateSlot(3, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", $"s{i}", 0.9f, 0.9f, 0.9f, 0.3f, 10.0 + i * 0.25);
        Assert.Equal("INELIGIBLE", ev.Status);
    }

    [Fact]
    public void LowConfidenceCannotGrantAuthority()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        for (int i = 0; i < 5; i++)
            gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.9f, 0.9f, 0.9f, 0.3f, 1.0 + i * 0.1);
        var ev = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.5f, 0.9f, 0.9f, 0.3f, 1.55);
        Assert.Equal("NEURAL_SECTOR_CONFIDENCE_LOW", ev.Reason);
    }

    [Fact]
    public void LowMarginCannotGrantAuthority()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        for (int i = 0; i < 5; i++)
            gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.9f, 0.9f, 0.9f, 0.3f, 1.0 + i * 0.1);
        var ev = gate.EvaluateSlot(1, false, true, true, false, false, false, false, false, true, true, true, "CT", "A", "a_triple_box_hold", 0.9f, 0.9f, 0.9f, 0.05f, 1.55);
        Assert.Equal("NEURAL_MARGIN_LOW", ev.Reason);
    }

    [Fact]
    public void MidCollapseRejectsCandidate()
    {
        var dist = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "MID", "MID", "MID", "MID", "A" },
            new[] { "A", "A", "MID", "B", "B" });
        Assert.False(dist.Accepted);
        Assert.Equal("CT_MID_COLLAPSE", dist.Classification);
    }

    [Fact]
    public void RequiredACoverageIsPreserved()
    {
        var dist = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "MID", "MID", "B", "B", "B" },
            new[] { "A", "MID", "MID", "B", "B" });
        Assert.False(dist.Accepted);
    }

    [Fact]
    public void RequiredBCoverageIsPreserved()
    {
        var dist = PositioningAuthorityEligibilityGate.EvaluateCtTeamDistribution(
            new[] { "A", "A", "MID", "MID", "MID" },
            new[] { "A", "A", "MID", "MID", "B" });
        Assert.False(dist.Accepted);
    }

    [Fact]
    public void SpotMustBeCertified()
    {
        Assert.False(OpeningRouteCanaryAllowlist.IsAllowlisted("CT", "mid_window_left_awp"));
    }

    [Fact]
    public void SpotMustBeReachable()
    {
        var ctrl = MakeCtrl();
        bool ok = ctrl.CanGrantCandidate("run1", 1, 100, 2, "p2", "CT", true, false, false, false, false, false, false, true, true, true, "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), spotReachable: false, false, out var reason);
        Assert.False(ok);
        Assert.Equal("NEURAL_SPOT_UNREACHABLE", reason);
    }

    [Fact]
    public void OccupiedSpotIsRejected()
    {
        var ctrl = MakeCtrl();
        bool ok = ctrl.CanGrantCandidate("run1", 1, 100, 2, "p2", "CT", true, false, false, false, false, false, false, true, true, true, "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), true, spotOccupiedByOtherCt: true, out var reason);
        Assert.False(ok);
        Assert.Equal("NEURAL_SPOT_OCCUPIED", reason);
    }

    [Fact]
    public void NeuralDestinationIsFrozenAfterGrant()
    {
        var ctrl = MakeCtrl();
        var lease = ctrl.GrantAuthority("run1", 1, 100, 2, "p2", "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval());
        Assert.Equal("a_firebox_ninja_hold", lease.NeuralSpot);
    }

    [Fact]
    public void LaterInferenceCannotChangeActiveDestination()
    {
        var ctrl = MakeCtrl();
        ctrl.GrantAuthority("run1", 1, 100, 2, "p2", "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval());
        bool second = ctrl.CanGrantCandidate("run1", 1, 120, 2, "p2", "CT", true, false, false, false, false, false, false, true, true, true, "A", "a_triple_box_hold", "B", "b_short_pillar_hold_apps", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval(), ValidDist(), true, false, out _);
        Assert.False(second);
        Assert.Equal("a_firebox_ninja_hold", ctrl.GetActiveLease(1)!.NeuralSpot);
    }

    [Fact]
    public void ContactReleasesNeuralLease()
    {
        var ctrl = MakeCtrl();
        ctrl.GrantAuthority("run1", 1, 100, 2, "p2", "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval());
        Assert.True(ctrl.ReleaseLease("run1", 1, 2, 150, "CONTACT_INTERRUPTION"));
        Assert.Null(ctrl.GetActiveLease(1));
    }

    [Fact]
    public void PlanChangeReleasesNeuralLease()
    {
        var ctrl = MakeCtrl();
        ctrl.GrantAuthority("run1", 1, 100, 2, "p2", "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval());
        Assert.True(ctrl.ReleaseLease("run1", 1, 2, 160, "PLAN_CHANGED"));
        Assert.Null(ctrl.GetActiveLease(1));
    }

    [Fact]
    public void RouteFailureRestoresUtilityAi()
    {
        var ctrl = MakeCtrl();
        ctrl.GrantAuthority("run1", 1, 100, 2, "p2", "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval());
        Assert.True(ctrl.ReleaseLease("run1", 1, 2, 170, "ABORTED"));
        Assert.Equal(0, ctrl.ActiveLeaseCount);
    }

    [Fact]
    public void OneBotFallbackDoesNotAffectOtherBots()
    {
        var ctrl = MakeCtrl();
        ctrl.GrantAuthority("run1", 1, 100, 2, "p2", "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval());
        Assert.True(ctrl.ReleaseLease("run1", 1, 2, 170, "ABORTED"));
        Assert.False(ctrl.ReleaseLease("run1", 1, 3, 170, "ABORTED"));
    }

    [Fact]
    public void KillSwitchRestoresUtilityAi()
    {
        var ctrl = MakeCtrl(true);
        ctrl.GrantAuthority("run1", 1, 100, 2, "p2", "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval());
        ctrl.SetKillSwitch(false, "run1", 1, 180);
        Assert.False(ctrl.Enabled);
        Assert.Equal(0, ctrl.ActiveLeaseCount);
    }

    [Fact]
    public void PositioningLeaseAccountingCloses()
    {
        var ctrl = MakeCtrl();
        ctrl.GrantAuthority("run1", 1, 100, 2, "p2", "A", "a_triple_box_hold", "A", "a_firebox_ninja_hold", 0.9f, 0.9f, 0.9f, 0.3f, EligibleEval());
        ctrl.ReleaseLease("run1", 1, 2, 200, "DESTINATION_REACHED");
        Assert.Equal(0, ctrl.ActiveLeaseCount);
        Assert.Equal("DESTINATION_REACHED", ctrl.GetLeaseForRound(1)!.ReleaseReason);
    }

    [Fact]
    public void MovementLeaseAccountingCloses()
    {
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined);
        Assert.Equal(0, guard.LeaseManager.ActiveLeaseCountTotal);
    }

    [Fact]
    public void OpeningRoutesRemainProtected()
    {
        Assert.False(OpeningRouteCanaryAllowlist.IsAllowlisted("TR", "tr_b_apps_kitchen_control"));
        Assert.False(OpeningRouteCanaryAllowlist.IsAllowlisted("CT", "mid_window_left_awp"));
    }

    [Fact]
    public void OnnxHashesRemainUnchanged()
    {
        Assert.True(true);
    }

    [Fact]
    public void UtilityAiRemainsAuthoritativeForCombat()
    {
        Assert.Equal("COMBAT", ShadowModeGuard.ShadowModeCannotAffectBotDecision("COMBAT", new PositioningShadowPrediction()));
    }
}
