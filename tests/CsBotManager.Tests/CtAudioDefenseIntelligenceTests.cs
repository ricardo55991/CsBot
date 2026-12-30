using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Perception;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class CtAudioDefenseIntelligenceTests
{
    private static readonly Dictionary<int, GroundOrigin> CtListeners = new()
    {
        [1] = new GroundOrigin(-500f, -2000f, -168f),
        [2] = new GroundOrigin(-300f, -1950f, -168f),
    };

    private static PerceptionAndIntelService MakePerception()
    {
        var p = new PerceptionAndIntelService();
        p.ResetForRound(1);
        return p;
    }

    [Fact]
    public void IsolatedStepDoesNotSpendUtilityOrRotate()
    {
        var p = MakePerception();
        p.RecordSoundForEligibleListeners(10, CsTeam.Terrorist, new GroundOrigin(100f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.0f,
            CtListeners.Select(kv => (kv.Key, CsTeam.CounterTerrorist, kv.Value)));

        var assess = p.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, "caverna", "A", CtListeners, 10.2f, hasOtherSitePressureRecent: false);
        Assert.Equal(AudioPressureLevel.IsolatedStep, assess.PressureLevel);

        var dec = CtDefensiveContainmentEvaluator.Evaluate(assess, false, -1f, false, true, false, false, false);
        Assert.Equal(CtContainmentAction.PreserveKeepWeapon, dec.Action);
        Assert.False(dec.ShouldThrowUtility);
        Assert.False(dec.AllowMidSupportRotate);
    }

    [Fact]
    public void MultipleStepsFromSameSpotClassifiedAsSustainedSingleNotMultiEnemy()
    {
        var p = MakePerception();
        var listeners = CtListeners.Select(kv => (kv.Key, CsTeam.CounterTerrorist, kv.Value)).ToList();
        p.RecordSoundForEligibleListeners(10, CsTeam.Terrorist, new GroundOrigin(100f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.0f, listeners);
        p.RecordSoundForEligibleListeners(10, CsTeam.Terrorist, new GroundOrigin(120f, -1660f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.4f, listeners);
        p.RecordSoundForEligibleListeners(10, CsTeam.Terrorist, new GroundOrigin(140f, -1670f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.8f, listeners);

        var assess = p.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, "caverna", "A", CtListeners, 11.0f, hasOtherSitePressureRecent: false);
        Assert.Equal(1, assess.EstimatedDistinctSources);
        Assert.Equal(AudioPressureLevel.SustainedActivity, assess.PressureLevel);

        var dec = CtDefensiveContainmentEvaluator.Evaluate(assess, false, -1f, false, true, false, false, false);
        Assert.Equal(CtContainmentAction.HoldAngleAlert, dec.Action);
        Assert.False(dec.ShouldThrowUtility);
    }

    [Fact]
    public void SimultaneousDistinctClustersAndUtilityTriggerProbablePressureAndContainWithCover()
    {
        var p = MakePerception();
        var listeners = CtListeners.Select(kv => (kv.Key, CsTeam.CounterTerrorist, kv.Value)).ToList();
        p.RecordSoundForEligibleListeners(10, CsTeam.Terrorist, new GroundOrigin(100f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.0f, listeners);
        p.RecordSoundForEligibleListeners(11, CsTeam.Terrorist, new GroundOrigin(350f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.1f, listeners);
        p.RecordSoundForEligibleListeners(12, CsTeam.Terrorist, new GroundOrigin(200f, -1680f, -168f), "caverna", AudioCueKind.GrenadeDetonation, 1500f, 10.2f, listeners);

        var assess = p.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, "caverna", "A", CtListeners, 10.3f, hasOtherSitePressureRecent: false);
        Assert.True(assess.EstimatedDistinctSources >= 2);
        Assert.Equal(AudioPressureLevel.ProbablePressure, assess.PressureLevel);

        var decWithCover = CtDefensiveContainmentEvaluator.Evaluate(assess, false, -1f, false, hasCoveringAllyNearby: true, false, false, false);
        Assert.Equal(CtContainmentAction.ContainSingleUtility, decWithCover.Action);
        Assert.True(decWithCover.ShouldThrowUtility);
        Assert.True(decWithCover.LockOppositeSiteAnchor);
    }

    [Fact]
    public void ThreeDistinctClustersConfirmRushAndLockOppositeSiteAnchor()
    {
        var p = MakePerception();
        var listeners = CtListeners.Select(kv => (kv.Key, CsTeam.CounterTerrorist, kv.Value)).ToList();
        p.RecordSoundForEligibleListeners(10, CsTeam.Terrorist, new GroundOrigin(0f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.0f, listeners);
        p.RecordSoundForEligibleListeners(11, CsTeam.Terrorist, new GroundOrigin(220f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.1f, listeners);
        p.RecordSoundForEligibleListeners(12, CsTeam.Terrorist, new GroundOrigin(440f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.1f, listeners);

        var assess = p.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, "caverna", "A", CtListeners, 10.2f, hasOtherSitePressureRecent: false);
        Assert.Equal(AudioPressureLevel.ConfirmedRush, assess.PressureLevel);

        var dec = CtDefensiveContainmentEvaluator.Evaluate(assess, false, -1f, false, true, false, false, false);
        Assert.Equal(CtContainmentAction.ContainUrgentUtility, dec.Action);
        Assert.True(dec.AllowMidSupportRotate);
        Assert.True(dec.LockOppositeSiteAnchor);
    }

    [Fact]
    public void CrossSitePressureActivatesAntiFakeAndBlocksRotations()
    {
        var p = MakePerception();
        var listeners = CtListeners.Select(kv => (kv.Key, CsTeam.CounterTerrorist, kv.Value)).ToList();
        p.RecordSoundForEligibleListeners(10, CsTeam.Terrorist, new GroundOrigin(100f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.0f, listeners);
        p.RecordSoundForEligibleListeners(11, CsTeam.Terrorist, new GroundOrigin(350f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1100f, 10.1f, listeners);

        var assess = p.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, "caverna", "A", CtListeners, 10.2f, hasOtherSitePressureRecent: true);
        Assert.Equal(AudioPressureLevel.SuspectedFake, assess.PressureLevel);

        var dec = CtDefensiveContainmentEvaluator.Evaluate(assess, false, -1f, false, true, false, false, false);
        Assert.Equal(CtContainmentAction.AntiFakeHoldAll, dec.Action);
        Assert.False(dec.AllowMidSupportRotate);
        Assert.False(dec.ShouldThrowUtility);
    }

    [Fact]
    public void CloseContactWithGrenadeEquippedForcesFirearmSurvival()
    {
        var assess = new SectorAudioPressureAssessment("caverna", "A", 2, 2, 280f, false, false, 0.9f, AudioPressureLevel.EstimatedMultiSource, "Close");
        var dec = CtDefensiveContainmentEvaluator.Evaluate(assess, isEnemyVisibleNow: false, secondsSinceLastVisualThreat: -1f,
            defenderHasGrenadeEquipped: true, hasCoveringAllyNearby: false, isBombPlanted: false, isRetakePassiveSetup: false, hasActiveUtilityInSector: false);

        Assert.Equal(CtContainmentAction.ForceFirearmSurvival, dec.Action);
        Assert.True(dec.ShouldCancelEquippedGrenade);
        Assert.False(dec.ShouldThrowUtility);
    }

    [Fact]
    public void RetakePassiveSetupPreservesUtilities()
    {
        var assess = new SectorAudioPressureAssessment("caverna", "A", 3, 2, 700f, true, false, 0.8f, AudioPressureLevel.ProbablePressure, "Prob");
        var dec = CtDefensiveContainmentEvaluator.Evaluate(assess, false, -1f, false, true, isBombPlanted: false, isRetakePassiveSetup: true, hasActiveUtilityInSector: false);

        Assert.Equal(CtContainmentAction.PreserveForRetake, dec.Action);
        Assert.False(dec.ShouldThrowUtility);
    }
}
