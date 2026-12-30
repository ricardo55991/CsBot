using System.Collections.Generic;
using CsBotManager;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class MasterLoopCycle2FixesTests
{
    [Fact]
    public void SelectDroppedC4RetrieverSlot_PrefersClosestSafeTr_HoldsHysteresis_AndReassignsOnDeathOrCombat()
    {
        var cands = new List<(int Slot, float X, float Y, bool IsEnemyVisible)>
        {
            (1, 0f, 0f, false),
            (2, 180f, 0f, false),
            (3, 900f, 0f, false),
        };

        // Escolhe o mais próximo quando não há atual
        Assert.Equal(1, BotLocomotionDriver.SelectDroppedC4RetrieverSlot(cands, 0f, 0f, -1));

        // Histerese 200u: mantém slot 2 (180u <= 0 + 200u)
        Assert.Equal(2, BotLocomotionDriver.SelectDroppedC4RetrieverSlot(cands, 0f, 0f, 2));

        // Se slot 2 morreu, reatribui para slot 1
        var afterDeath = new List<(int Slot, float X, float Y, bool IsEnemyVisible)>
        {
            (1, 0f, 0f, false),
            (3, 900f, 0f, false),
        };
        Assert.Equal(1, BotLocomotionDriver.SelectDroppedC4RetrieverSlot(afterDeath, 0f, 0f, 2));

        // Prefere TR fora de combate visível mesmo que mais distante
        var combatNear = new List<(int Slot, float X, float Y, bool IsEnemyVisible)>
        {
            (1, 10f, 0f, true),
            (3, 450f, 0f, false),
        };
        Assert.Equal(3, BotLocomotionDriver.SelectDroppedC4RetrieverSlot(combatNear, 0f, 0f, 1));

        // Fallback se todos estiverem em combate visível: mais próximo
        var allCombat = new List<(int Slot, float X, float Y, bool IsEnemyVisible)>
        {
            (1, 50f, 0f, true),
            (3, 450f, 0f, true),
        };
        Assert.Equal(1, BotLocomotionDriver.SelectDroppedC4RetrieverSlot(allCombat, 0f, 0f, -1));

        // Sem TRs vivos: -1
        Assert.Equal(-1, BotLocomotionDriver.SelectDroppedC4RetrieverSlot(
            new List<(int, float, float, bool)>(), 0f, 0f, 1));
    }

    [Fact]
    public void ResolveEffectiveAssignedSite_EnforcesCtV4PrecedenceOverNavSpotAndLegacyOrder()
    {
        // CT V4 vence tudo (ex: ct_b_site_market_crossfire_1868 -> B mesmo com ordem legada A)
        Assert.Equal("B", CsBotManagerPlugin.ResolveEffectiveAssignedSite(
            "ct_b_site_market_crossfire_1868", "a_triple_box_hold", "Bomb A", "Bombsite A", null));

        // Sem CT V4, spot ativo vence ordem legada
        Assert.Equal("B", CsBotManagerPlugin.ResolveEffectiveAssignedSite(
            null, "ct_b_bench_deep", "Bomb B", "Bombsite A", null));

        // Sem CT V4 nem spot ativo, usa ordem legada
        Assert.Equal("A", CsBotManagerPlugin.ResolveEffectiveAssignedSite(
            null, null, null, "Bombsite A", null));

        Assert.Equal("Mid", CsBotManagerPlugin.ResolveEffectiveAssignedSite(
            null, "mid_connector_top_stairs", "Mid", "Bombsite A", null));
    }

    [Fact]
    public void ShouldRelocatePostThrowToAlternativeSpot_PreventsCtStackingAndRespectsBombPlanted()
    {
        // Sem TargetSpot e destino dentro de 140u do StandSpot -> realoca
        Assert.True(UtilityLineupTaskCoordinator.ShouldRelocatePostThrowToAlternativeSpot(
            isCt: true, isBombPlanted: false, hasSavedTargetSpot: false, distToThrowOrigin2D: 40f, nearestHoldingAllyDist2D: 500f));

        // Com TargetSpot, mas aliado CT a <= 120u -> realoca para evitar empilhamento
        Assert.True(UtilityLineupTaskCoordinator.ShouldRelocatePostThrowToAlternativeSpot(
            isCt: true, isBombPlanted: false, hasSavedTargetSpot: true, distToThrowOrigin2D: 300f, nearestHoldingAllyDist2D: 65f));

        // Com TargetSpot e sem aliado próximo -> mantém spot
        Assert.False(UtilityLineupTaskCoordinator.ShouldRelocatePostThrowToAlternativeSpot(
            isCt: true, isBombPlanted: false, hasSavedTargetSpot: true, distToThrowOrigin2D: 300f, nearestHoldingAllyDist2D: 400f));

        // TR ou bomba plantada -> não realoca automaticamente
        Assert.False(UtilityLineupTaskCoordinator.ShouldRelocatePostThrowToAlternativeSpot(
            isCt: false, isBombPlanted: false, hasSavedTargetSpot: false, distToThrowOrigin2D: 10f, nearestHoldingAllyDist2D: 20f));
        Assert.False(UtilityLineupTaskCoordinator.ShouldRelocatePostThrowToAlternativeSpot(
            isCt: true, isBombPlanted: true, hasSavedTargetSpot: false, distToThrowOrigin2D: 10f, nearestHoldingAllyDist2D: 20f));
    }
}
