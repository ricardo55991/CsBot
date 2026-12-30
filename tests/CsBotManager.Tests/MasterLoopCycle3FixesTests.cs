using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public class MasterLoopCycle3FixesTests
{
    [Theory]
    [InlineData(0, 4.5f)]
    [InlineData(1, 4.5f)]
    [InlineData(2, 10.0f)]
    [InlineData(3, 20.0f)]
    [InlineData(5, 20.0f)]
    public void ComputeEscalatingNativeFallbackDuration_EscalatesDeterministically(int count, float expected)
    {
        float actual = NativeCcsBotLocomotionBridge.ComputeEscalatingNativeFallbackDuration(count);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void NavMeshGraph_CtSpawnFlaggedDoorway_RequestsNativeSpecialHandling()
    {
        var graph = NavMeshGraph.Default;
        Assert.NotNull(graph);

        // CT Spawn doorway area 1295 (-1312, -975, -168) has flags=65536 and narrow portal (~18-27u)
        bool hasSteer = graph!.TryGetWalkableSteerTargetAlongPath(
            -1312f, -975f, -168f,
            -1980f, 270f, -168f,
            out _, out _, out _,
            out bool requiresNativeSpecialHandling);

        Assert.True(hasSteer);
        Assert.True(requiresNativeSpecialHandling);
    }

    [Fact]
    public void EvaluateActivePlantAssist_CoversAllGuardTransitions()
    {
        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.ReleaseNative,
            BotLocomotionDriver.EvaluateActivePlantAssist(false, true, false, false, true, true, false, 2.0f, 60f));

        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.ReleaseNative,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, false, false, false, true, true, false, 2.0f, 60f));

        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.ReleaseNative,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, false, true, false, false, 0.5f, 60f));

        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.EquipC4,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, false, true, false, false, 1.2f, 60f));

        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.HoldAndInjectAttack,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, false, true, true, false, 1.2f, 60f));

        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.HoldAndInjectAttack,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, false, true, true, true, 0.1f, 60f));

        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.YieldForCombat,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, true, false, true, true, true, 2.0f, 60f));

        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.YieldForCombat,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, true, true, true, false, 2.0f, 20f));

        // Com <= 8s restantes, dano recente não cancela a tentativa desesperada de plant se inimigo não está visível
        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.HoldAndInjectAttack,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, true, true, true, false, 2.0f, 7.5f));
    }

    [Fact]
    public void ShouldRelocateStackedCtHolder_RespectsSlotOrderingAndSafetyGuards()
    {
        // Slot maior (6) empilhado com slot menor (4) por >= 2s a <= 115u -> realoca
        Assert.True(BotLocomotionDriver.ShouldRelocateStackedCtHolder(
            isCt: true, isBombPlanted: false, isEnemyVisible: false, isHoldingSpot: true,
            selfSlot: 6, nearestStackedAllySlot: 4, nearestStackedAllyDist2D: 32f, stackedDurationSeconds: 2.1f));

        // Slot menor (4) permanece ancorado no spot
        Assert.False(BotLocomotionDriver.ShouldRelocateStackedCtHolder(
            isCt: true, isBombPlanted: false, isEnemyVisible: false, isHoldingSpot: true,
            selfSlot: 4, nearestStackedAllySlot: 6, nearestStackedAllyDist2D: 32f, stackedDurationSeconds: 5.0f));

        // Tempo curto (< 2s) não dispara churn
        Assert.False(BotLocomotionDriver.ShouldRelocateStackedCtHolder(
            isCt: true, isBombPlanted: false, isEnemyVisible: false, isHoldingSpot: true,
            selfSlot: 6, nearestStackedAllySlot: 4, nearestStackedAllyDist2D: 32f, stackedDurationSeconds: 1.5f));

        // Bomba plantada ou inimigo visível desativa realocação
        Assert.False(BotLocomotionDriver.ShouldRelocateStackedCtHolder(
            isCt: true, isBombPlanted: true, isEnemyVisible: false, isHoldingSpot: true,
            selfSlot: 6, nearestStackedAllySlot: 4, nearestStackedAllyDist2D: 32f, stackedDurationSeconds: 5.0f));

        Assert.False(BotLocomotionDriver.ShouldRelocateStackedCtHolder(
            isCt: true, isBombPlanted: false, isEnemyVisible: true, isHoldingSpot: true,
            selfSlot: 6, nearestStackedAllySlot: 4, nearestStackedAllyDist2D: 32f, stackedDurationSeconds: 5.0f));
    }
}
