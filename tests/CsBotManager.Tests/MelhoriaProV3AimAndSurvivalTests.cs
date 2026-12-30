using System.Text.Json;
using CsBotManager.Combat;
using Xunit;

namespace CsBotManager.Tests;

public class MelhoriaProV3AimAndSurvivalTests
{
    // =========================================================================
    // M3 — RECUO PÓS-DISPARO DE AWP / SNIPER (7 CENÁRIOS DETERMINÍSTICOS)
    // =========================================================================

    [Fact]
    public void M3_01_ConfirmedSniperShot_TriggersRetreatEvenWhenTargetDisappears()
    {
        var ctrl = new ProDuelAndPreAimController();
        ctrl.NotifyPlayerSpawn(1);
        ctrl.RecordVisualEncounterTick(1, "Awper", 10, "weapon_awp", 0, 0, 0, 0, 64, 900, 0, 64, botSpeed2D: 5f, now: 10.00f, tick: 640);
        ctrl.RecordShotFired(1, speed2D: 2f, now: 10.05f, weaponName: "awp", tick: 643);

        // No tick seguinte o alvo já sumiu; mesmo assim o recuo pós-tiro deve disparar (uma única vez)
        var eval1 = ctrl.EvaluatePendingSniperRetreat(1, "weapon_awp", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: false, now: 10.07f);
        Assert.True(eval1.ShouldRetreat);
        Assert.False(eval1.ShouldInvalidate);
        Assert.Equal("ConfirmedSniperShotWithValidCover", eval1.Reason);
        Assert.Equal(643, eval1.ShotTick);

        Assert.True(ctrl.ConsumePendingSniperRetreat(1, now: 10.07f, originX: 100f, originY: 200f));
        Assert.False(ctrl.ConsumePendingSniperRetreat(1, now: 10.09f, originX: 100f, originY: 200f));

        var evalAfter = ctrl.EvaluatePendingSniperRetreat(1, "weapon_awp", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: false, now: 10.09f);
        Assert.False(evalAfter.ShouldRetreat);
        Assert.Equal("AlreadyConsumed", evalAfter.Reason);

        // Só conta quebra real de LOS quando não vê inimigo E deslocou fisicamente >= 48u
        ctrl.RecordSniperRetreatLosObservation(1, enemyVisible: true, curX: 160f, curY: 200f, now: 10.20f);
        ctrl.RecordSniperRetreatLosObservation(1, enemyVisible: false, curX: 110f, curY: 200f, now: 10.25f);
        ctrl.RecordSniperRetreatLosObservation(1, enemyVisible: false, curX: 160f, curY: 200f, now: 10.40f);
        // Segunda observação não deve duplicar contagem
        ctrl.RecordSniperRetreatLosObservation(1, enemyVisible: false, curX: 210f, curY: 200f, now: 10.50f);

        using var snap = JsonDocument.Parse(JsonSerializer.Serialize(ctrl.BuildSummarySnapshot()));
        var sm = snap.RootElement.GetProperty("sniper_retreat_metrics");
        Assert.Equal(1, sm.GetProperty("sniper_shots_total").GetInt64());
        Assert.Equal(1, sm.GetProperty("eligible_shots_with_cover").GetInt64());
        Assert.Equal(1, sm.GetProperty("retreats_triggered").GetInt64());
        Assert.Equal(1, sm.GetProperty("los_broken_observed").GetInt64());
        Assert.Equal(1.0, sm.GetProperty("los_broken_ratio").GetDouble(), 4);
    }

    [Fact]
    public void M3_02_ContactOrDamageWithoutShot_NeverTriggersSniperRetreat()
    {
        var ctrl = new ProDuelAndPreAimController();
        ctrl.NotifyPlayerSpawn(2);
        ctrl.RecordVisualEncounterTick(2, "Awper", 10, "weapon_awp", 0, 0, 0, 0, 64, 900, 0, 64, botSpeed2D: 0f, now: 10.0f, tick: 640);
        ctrl.RecordDamageHit(10, 2, 25, 2, 10.05f, weaponName: "ak47", tick: 643);

        var eval = ctrl.EvaluatePendingSniperRetreat(2, "weapon_awp", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: false, now: 10.20f);
        Assert.False(eval.ShouldRetreat);
        Assert.Equal("NoConfirmedSniperShot", eval.Reason);
    }

    [Fact]
    public void M3_03_NoValidFallbackCover_DoesNotTriggerBlindRetreat()
    {
        var ctrl = new ProDuelAndPreAimController();
        ctrl.NotifyPlayerSpawn(3);
        ctrl.RecordShotFired(3, speed2D: 0f, now: 10.0f, weaponName: "awp", tick: 640);

        var eval = ctrl.EvaluatePendingSniperRetreat(3, "weapon_awp", hasValidFallbackCover: false, isCriticalOrObjectiveLocked: false, now: 10.05f);
        Assert.False(eval.ShouldRetreat);
        Assert.Equal("NoValidFallbackCover", eval.Reason);
    }

    [Fact]
    public void M3_04_CriticalObjectiveOrC4_InvalidatesSniperRetreat()
    {
        var ctrl = new ProDuelAndPreAimController();
        ctrl.NotifyPlayerSpawn(4);
        ctrl.RecordShotFired(4, speed2D: 0f, now: 10.0f, weaponName: "awp", tick: 640);

        var eval = ctrl.EvaluatePendingSniperRetreat(4, "weapon_awp", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: true, now: 10.05f);
        Assert.False(eval.ShouldRetreat);
        Assert.True(eval.ShouldInvalidate);
        Assert.Equal("CriticalObjectivePriority", eval.Reason);

        var evalAfter = ctrl.EvaluatePendingSniperRetreat(4, "weapon_awp", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: false, now: 10.10f);
        Assert.Equal("NoConfirmedSniperShot", evalAfter.Reason);
    }

    [Fact]
    public void M3_05_WeaponSwitchOrDeath_InvalidatesSniperRetreat()
    {
        var ctrl = new ProDuelAndPreAimController();
        ctrl.NotifyPlayerSpawn(5);
        ctrl.RecordShotFired(5, speed2D: 0f, now: 10.0f, weaponName: "awp", tick: 640);

        var evalSwitch = ctrl.EvaluatePendingSniperRetreat(5, "weapon_deagle", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: false, now: 10.05f);
        Assert.False(evalSwitch.ShouldRetreat);
        Assert.True(evalSwitch.ShouldInvalidate);
        Assert.Equal("WeaponChanged", evalSwitch.Reason);

        ctrl.RecordShotFired(5, speed2D: 0f, now: 11.0f, weaponName: "ssg08", tick: 704);
        ctrl.InvalidatePendingSniperRetreat(5, "PlayerDied");
        var evalDeath = ctrl.EvaluatePendingSniperRetreat(5, "weapon_ssg08", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: false, now: 11.05f);
        Assert.False(evalDeath.ShouldRetreat);
        Assert.Equal("NoConfirmedSniperShot", evalDeath.Reason);

        ctrl.RecordShotFired(5, speed2D: 0f, now: 12.0f, weaponName: "awp", tick: 768);
        ctrl.NotifyPlayerSpawn(5);
        var evalRespawn = ctrl.EvaluatePendingSniperRetreat(5, "weapon_awp", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: false, now: 12.05f);
        Assert.False(evalRespawn.ShouldRetreat);
        Assert.Equal("NoConfirmedSniperShot", evalRespawn.Reason);
    }

    [Fact]
    public void M3_06_CycleExpired_InvalidatesStaleSniperRetreat()
    {
        var ctrl = new ProDuelAndPreAimController();
        ctrl.NotifyPlayerSpawn(6);
        ctrl.RecordShotFired(6, speed2D: 0f, now: 10.0f, weaponName: "awp", tick: 640);

        var eval = ctrl.EvaluatePendingSniperRetreat(6, "weapon_awp", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: false, now: 11.60f);
        Assert.False(eval.ShouldRetreat);
        Assert.True(eval.ShouldInvalidate);
        Assert.Equal("CycleExpired", eval.Reason);
    }

    [Fact]
    public void M3_07_NonSniperShot_NeverSchedulesSniperRetreat()
    {
        var ctrl = new ProDuelAndPreAimController();
        ctrl.NotifyPlayerSpawn(7);
        ctrl.RecordShotFired(7, speed2D: 0f, now: 10.0f, weaponName: "ak47", tick: 640);
        ctrl.RecordShotFired(7, speed2D: 0f, now: 10.1f, weaponName: "m4a1", tick: 646);

        var eval = ctrl.EvaluatePendingSniperRetreat(7, "weapon_ak47", hasValidFallbackCover: true, isCriticalOrObjectiveLocked: false, now: 10.15f);
        Assert.False(eval.ShouldRetreat);
        Assert.Equal("NoConfirmedSniperShot", eval.Reason);
    }

    // =========================================================================
    // M2 — SELEÇÃO CONTEXTUAL DE ABERTURA / PRÉ-MIRA EM TRÂNSITO (6 CENÁRIOS)
    // =========================================================================

    [Fact]
    public void M2_01_TwoExits_NearestOccludedByWall_SelectsExposedOpening()
    {
        // Caso A: ocluído explicitamente via HasClearLineOfSight == false
        var candsExplicit = new[]
        {
            new PreAimCandidate("near_occluded", "A_Ramp", 300f, 40f, 0f, HasClearLineOfSight: false),
            new PreAimCandidate("far_exposed", "A_Palace", 480f, -40f, 0f, HasClearLineOfSight: true)
        };
        var resExplicit = ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(
            curX: 0f, curY: 0f, curZ: 0f, goalX: 900f, goalY: 0f, currentYawDeg: 0f,
            candsExplicit, teammates: null, legitimateIntel: null, previousState: null, now: 1.0f);
        Assert.NotNull(resExplicit.Selected);
        Assert.Equal("far_exposed", resExplicit.Selected!.Id);

        // Caso B: ocluído topologicamente por NavPathDistanceUnits (detourRatio > 1.8)
        var candsNav = new[]
        {
            new PreAimCandidate("near_behind_wall", "A_Ramp", 300f, 20f, 0f, NavPathDistanceUnits: 680f),
            new PreAimCandidate("far_direct_nav", "A_Palace", 480f, -20f, 0f, NavPathDistanceUnits: 500f)
        };
        var resNav = ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(
            curX: 0f, curY: 0f, curZ: 0f, goalX: 900f, goalY: 0f, currentYawDeg: 0f,
            candsNav, teammates: null, legitimateIntel: null, previousState: null, now: 1.0f);
        Assert.NotNull(resNav.Selected);
        Assert.Equal("far_direct_nav", resNav.Selected!.Id);
    }

    [Fact]
    public void M2_02_TwoExits_TeammateCoverageSwap_SelectsComplementarySector()
    {
        var cands = new[]
        {
            new PreAimCandidate("exit_left", "Left", 400f, 180f, 0f),
            new PreAimCandidate("exit_right", "Right", 400f, -180f, 0f)
        };

        // Colega cobrindo exit_left -> bot deve cobrir exit_right
        var allyLeft = new[] { new TeammateCoverageSample(2, 100f, 100f, 0f, EyeYawDeg: 14.9f, CoveredSector: "Left") };
        var res1 = ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(
            0f, 0f, 0f, 900f, 0f, 0f, cands, allyLeft, null, null, now: 1.0f);
        Assert.Equal("exit_right", res1.Selected?.Id);

        // Invertendo: colega cobrindo exit_right -> bot deve cobrir exit_left
        var allyRight = new[] { new TeammateCoverageSample(2, 100f, -100f, 0f, EyeYawDeg: -14.9f, CoveredSector: "Right") };
        var res2 = ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(
            0f, 0f, 0f, 900f, 0f, 0f, cands, allyRight, null, null, now: 1.0f);
        Assert.Equal("exit_left", res2.Selected?.Id);
    }

    [Fact]
    public void M2_03_LegitimateAudioIntel_PrioritizesReportedSector()
    {
        // Saídas em setores distintos (> 450u entre si) para que o áudio em Palace favoreça apenas Palace
        var cands = new[]
        {
            new PreAimCandidate("near_quiet", "Ramp", 320f, 300f, 0f),
            new PreAimCandidate("far_heard", "Palace", 520f, -300f, 0f)
        };
        var intel = new[]
        {
            new LegitimateIntelHint("Palace", 530f, -290f, 0f, AgeSeconds: 0.4f, Confidence: 0.90f)
        };
        var res = ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(
            0f, 0f, 0f, 900f, 0f, 0f, cands, teammates: null, intel, previousState: null, now: 5.0f);
        Assert.Equal("far_heard", res.Selected?.Id);
        Assert.Equal("LegitimateIntelPriority", res.Reason);
    }

    [Fact]
    public void M2_04_Hysteresis_PreventsTickByTickAimOscillation()
    {
        var cands = new[]
        {
            new PreAimCandidate("a", "Ramp", 360f, 30f, 0f),
            new PreAimCandidate("b", "Palace", 340f, -30f, 0f)
        };
        var prev = new PreAimSelectionState("a", SelectedAtTime: 10.0f, SelectedScore: 118f, LastSelectedYawDeg: 4.8f);
        // Dentro da janela de hold (0.20s < 0.65s) e margem pequena -> mantém escolha anterior
        var res = ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(
            0f, 0f, 0f, 900f, 0f, 4.8f, cands, teammates: null, legitimateIntel: null, prev, now: 10.20f);
        Assert.Equal("a", res.Selected?.Id);
        Assert.True(res.KeptPreviousByHysteresis);
        Assert.False(res.WasAimReversal);
    }

    [Fact]
    public void M2_05_NoVisibilityProof_PreservesNeutralBehavior()
    {
        var cands = new[]
        {
            new PreAimCandidate("closer_aligned", "Ramp", 300f, 0f, 0f, NavPathDistanceUnits: null, HasClearLineOfSight: null),
            new PreAimCandidate("farther_side", "Palace", 650f, 200f, 0f, NavPathDistanceUnits: null, HasClearLineOfSight: null)
        };
        var res = ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(
            0f, 0f, 0f, 900f, 0f, 0f, cands, teammates: null, legitimateIntel: null, previousState: null, now: 1.0f);
        Assert.Equal("closer_aligned", res.Selected?.Id);
        Assert.Equal("BestExposedOpening", res.Reason);
    }

    [Fact]
    public void M2_06_AllCandidatesOccluded_ReturnsNullToPreserveHeadHeightFallbacks()
    {
        var cands = new[]
        {
            new PreAimCandidate("occ1", "Ramp", 300f, 30f, 0f, HasClearLineOfSight: false),
            new PreAimCandidate("occ2", "Palace", 420f, -30f, 0f, HasClearLineOfSight: false)
        };
        var res = ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(
            0f, 0f, 0f, 900f, 0f, 0f, cands, teammates: null, legitimateIntel: null, previousState: null, now: 1.0f);
        Assert.Null(res.Selected);
        Assert.Equal("AllCandidatesOccluded", res.Reason);
    }
}
