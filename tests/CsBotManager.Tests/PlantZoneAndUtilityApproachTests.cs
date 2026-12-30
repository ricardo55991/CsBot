using Xunit;

namespace CsBotManager.Tests;

public class PlantZoneAndUtilityApproachTests
{
    [Fact]
    public void EvaluateC4AdvanceDecision_Case1_OutsideTriggerWithin120u_StillAdvances()
    {
        // Caso real de R04: Vex em (-1815, 243, -168), 59.5u do centro B, mas pawn.InBombZone == false
        var action = BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: true,
            inBombZone: false,
            isExecuting: true,
            roundTimeRemaining: 68.0f,
            hasValidTargetSite: true,
            isEnemyVisible: false,
            stallSecondsAtCurrentSpot: 0.0f,
            spotCountForSite: 2,
            switchCount: 0);

        Assert.Equal(C4AdvanceAction.AdvanceToPlantSpot, action);
    }

    [Fact]
    public void EvaluateC4AdvanceDecision_Case2_OutsideTriggerFarFromCenter_Advances()
    {
        var action = BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: true,
            inBombZone: false,
            isExecuting: true,
            roundTimeRemaining: 90.0f,
            hasValidTargetSite: true,
            isEnemyVisible: false,
            stallSecondsAtCurrentSpot: 0.4f,
            spotCountForSite: 2,
            switchCount: 0);

        Assert.Equal(C4AdvanceAction.AdvanceToPlantSpot, action);
    }

    [Fact]
    public void EvaluateC4AdvanceDecision_Case3_InsideTrigger_ProceedsToExistingPipeline()
    {
        var action = BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: true,
            inBombZone: true,
            isExecuting: false,
            roundTimeRemaining: 80.0f,
            hasValidTargetSite: true,
            isEnemyVisible: false,
            stallSecondsAtCurrentSpot: 5.0f,
            spotCountForSite: 2,
            switchCount: 0);

        Assert.Equal(C4AdvanceAction.InBombZoneProceed, action);
    }

    [Fact]
    public void EvaluateC4AdvanceDecision_Case4_UnreachableSpot_SwitchesThenStopsLooping()
    {
        // Travou >= 2.5s com 2 spots e switchCount=0 -> alterna para spot alternativo
        var switchAction = BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: true,
            inBombZone: false,
            isExecuting: true,
            roundTimeRemaining: 40.0f,
            hasValidTargetSite: true,
            isEnemyVisible: false,
            stallSecondsAtCurrentSpot: 2.6f,
            spotCountForSite: 2,
            switchCount: 0);
        Assert.Equal(C4AdvanceAction.SwitchToAlternateSpot, switchAction);

        // Após esgotar switchCount == spotCountForSite -> não entra em loop infinito de troca
        var cappedAction = BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: true,
            inBombZone: false,
            isExecuting: true,
            roundTimeRemaining: 35.0f,
            hasValidTargetSite: true,
            isEnemyVisible: false,
            stallSecondsAtCurrentSpot: 4.0f,
            spotCountForSite: 2,
            switchCount: 2);
        Assert.Equal(C4AdvanceAction.AdvanceToPlantSpot, cappedAction);
    }

    [Fact]
    public void EvaluateC4AdvanceDecision_Case5_EnemyVisibleDuringApproach_YieldsForCombat()
    {
        var action = BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: true,
            inBombZone: false,
            isExecuting: true,
            roundTimeRemaining: 30.0f,
            hasValidTargetSite: true,
            isEnemyVisible: true,
            stallSecondsAtCurrentSpot: 3.0f,
            spotCountForSite: 2,
            switchCount: 0);

        Assert.Equal(C4AdvanceAction.YieldForCombat, action);
    }

    [Fact]
    public void EvaluateC4AdvanceDecision_Case6_LowTimeRemaining_AdvancesEvenWithoutExecuteFlag()
    {
        var action = BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: true,
            inBombZone: false,
            isExecuting: false,
            roundTimeRemaining: 42.0f,
            hasValidTargetSite: true,
            isEnemyVisible: false,
            stallSecondsAtCurrentSpot: 0.0f,
            spotCountForSite: 2,
            switchCount: 0);

        Assert.Equal(C4AdvanceAction.AdvanceToPlantSpot, action);

        // Acima de 45s e sem execute ativo -> não força corrida cega de C4
        var earlyAction = BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: true,
            inBombZone: false,
            isExecuting: false,
            roundTimeRemaining: 75.0f,
            hasValidTargetSite: true,
            isEnemyVisible: false,
            stallSecondsAtCurrentSpot: 0.0f,
            spotCountForSite: 2,
            switchCount: 0);

        Assert.Equal(C4AdvanceAction.None, earlyAction);
    }

    [Fact]
    public void EvaluateC4AdvanceDecision_Cases7And8_CarrierSwitchAndDroppedRecoveredC4()
    {
        // Sem C4 (ex.: dropou ou morreu) -> None
        Assert.Equal(C4AdvanceAction.None, BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: false,
            inBombZone: false,
            isExecuting: true,
            roundTimeRemaining: 25.0f,
            hasValidTargetSite: true,
            isEnemyVisible: false,
            stallSecondsAtCurrentSpot: 0.0f,
            spotCountForSite: 2,
            switchCount: 0));

        // Novo portador / C4 recuperada fora do trigger -> avança imediatamente com switchCount=0
        Assert.Equal(C4AdvanceAction.AdvanceToPlantSpot, BotLocomotionDriver.EvaluateC4AdvanceDecision(
            hasC4: true,
            inBombZone: false,
            isExecuting: true,
            roundTimeRemaining: 25.0f,
            hasValidTargetSite: true,
            isEnemyVisible: false,
            stallSecondsAtCurrentSpot: 0.0f,
            spotCountForSite: 2,
            switchCount: 0));
    }

    [Fact]
    public void MapProfileManager_ReturnsRealMiragePlantSpotsAndFallbackForB()
    {
        var mgr = new MapProfileManager();
        var zoneB = mgr.GetPlantZone("B");
        Assert.NotNull(zoneB);
        Assert.Equal(300.0f, zoneB!.Center.Y);
        Assert.Equal(150.0f, zoneB.BoundsMin.Y);
        Assert.Equal(650.0f, zoneB.BoundsMax.Y);

        var spotsB = mgr.GetPlantSpotsForSite("B");
        Assert.NotEmpty(spotsB);
        Assert.Equal(-1800.0f, spotsB[0].X);
        Assert.Equal(300.0f, spotsB[0].Y);
    }

    [Fact]
    public void UtilityFineApproach_YieldsToNativeWhenPinnedAtVanOrBoxCorner_NotInsideFinal42u()
    {
        // CT B preso na quina area 1862 (152u do StandSpot) por >= 1.2s -> cede ao CCSBot nativo
        Assert.True(NativeCcsBotLocomotionBridge.ShouldYieldToNativeNavFallback(
            stuckDurationSeconds: 1.25f,
            anchorStallSeconds: 1.25f,
            progressFromAnchor2D: 12.0f,
            isCurrentlyInFallback: false));

        // CT A preso a 58-59u do StandSpot por >= 1.2s -> cede ao CCSBot nativo
        Assert.True(NativeCcsBotLocomotionBridge.ShouldYieldToNativeNavFallback(
            stuckDurationSeconds: 1.30f,
            anchorStallSeconds: 1.30f,
            progressFromAnchor2D: 5.0f,
            isCurrentlyInFallback: false));

        // Esbarrão rápido (< 1.2s) mantém controle suave sem overshoot
        Assert.False(NativeCcsBotLocomotionBridge.ShouldYieldToNativeNavFallback(
            stuckDurationSeconds: 0.60f,
            anchorStallSeconds: 0.60f,
            progressFromAnchor2D: 10.0f,
            isCurrentlyInFallback: false));
    }
}
