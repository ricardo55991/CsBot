using Xunit;

namespace CsBotManager.Tests;

public class BombBAndPostPlantFixesTests
{
    [Fact]
    public void ComputeCornerAndStepRecovery_EscalatesAnglesAndTriggersBoundedStepUpWithCooldown()
    {
        // Dentro da janela inicial (<= 0.45s): não aplica desvio nem step-up
        var idle = NativeCcsBotLocomotionBridge.ComputeCornerAndStepRecovery(
            stuckDurationSeconds: 0.30f,
            escalationStage: 0,
            sideSign: 1,
            curZ: -169.0f,
            steerZ: -167.0f,
            curVz: 0.0f,
            secondsSinceLastStepUp: 5.0f);
        Assert.Equal(0f, idle.NudgeDegrees);
        Assert.False(idle.ApplyStepUpImpulse);
        Assert.Equal(0.0f, idle.StepUpVz);

        // Estágio 1 com degrau pequeno (dz = +6u, como escada B Apps): NÃO dispara salto (CS2 sobe <= 18u naturalmente)
        var stage1SmallLip = NativeCcsBotLocomotionBridge.ComputeCornerAndStepRecovery(
            stuckDurationSeconds: 0.50f,
            escalationStage: 1,
            sideSign: -1,
            curZ: -82.0f,
            steerZ: -76.0f,
            curVz: 0.0f,
            secondsSinceLastStepUp: 2.0f);
        Assert.Equal(-45.0f, stage1SmallLip.NudgeDegrees);
        Assert.False(stage1SmallLip.ApplyStepUpImpulse);
        Assert.Equal(0.0f, stage1SmallLip.StepUpVz);

        // Estágio 1 com degrau alto real (dz = +16u): ângulo +/-45° + impulso vertical 275 u/s
        var stage1Step = NativeCcsBotLocomotionBridge.ComputeCornerAndStepRecovery(
            stuckDurationSeconds: 0.50f,
            escalationStage: 1,
            sideSign: -1,
            curZ: -169.0f,
            steerZ: -153.0f,
            curVz: 0.0f,
            secondsSinceLastStepUp: 2.0f);
        Assert.Equal(-45.0f, stage1Step.NudgeDegrees);
        Assert.True(stage1Step.ApplyStepUpImpulse);
        Assert.Equal(275.0f, stage1Step.StepUpVz);

        // Estágio 1 em cooldown de step-up (< 0.85s): mantém ângulo, bloqueia novo impulso
        var stage1Cooldown = NativeCcsBotLocomotionBridge.ComputeCornerAndStepRecovery(
            stuckDurationSeconds: 0.70f,
            escalationStage: 1,
            sideSign: 1,
            curZ: -169.0f,
            steerZ: -150.0f,
            curVz: 0.0f,
            secondsSinceLastStepUp: 0.40f);
        Assert.Equal(45.0f, stage1Cooldown.NudgeDegrees);
        Assert.False(stage1Cooldown.ApplyStepUpImpulse);
        Assert.Equal(0.0f, stage1Cooldown.StepUpVz);

        // Estágio 2 em piso plano: escala ângulo para 70° mas NÃO salta às cegas contra teto/batente
        var stage2 = NativeCcsBotLocomotionBridge.ComputeCornerAndStepRecovery(
            stuckDurationSeconds: 1.0f,
            escalationStage: 2,
            sideSign: 1,
            curZ: -169.0f,
            steerZ: -169.0f,
            curVz: 0.0f,
            secondsSinceLastStepUp: 1.0f);
        Assert.Equal(70.0f, stage2.NudgeDegrees);
        Assert.False(stage2.ApplyStepUpImpulse);
        Assert.Equal(0.0f, stage2.StepUpVz);

        var stage3Airborne = NativeCcsBotLocomotionBridge.ComputeCornerAndStepRecovery(
            stuckDurationSeconds: 1.5f,
            escalationStage: 3,
            sideSign: -1,
            curZ: -160.0f,
            steerZ: -140.0f,
            curVz: 120.0f,
            secondsSinceLastStepUp: 2.0f);
        Assert.Equal(-95.0f, stage3Airborne.NudgeDegrees);
        Assert.False(stage3Airborne.ApplyStepUpImpulse);
        Assert.Equal(120.0f, stage3Airborne.StepUpVz);
    }

    [Fact]
    public void ShouldYieldToNativeNavFallback_HandlesBriefBumpsDoorwayJamsAndCircularLoops()
    {
        // Esbarrão rápido (< 1.2s): permanece no controle suave
        Assert.False(NativeCcsBotLocomotionBridge.ShouldYieldToNativeNavFallback(
            stuckDurationSeconds: 0.7f, anchorStallSeconds: 0.7f, progressFromAnchor2D: 10f, isCurrentlyInFallback: false));
        // Já avançou >= 48u: não cede
        Assert.False(NativeCcsBotLocomotionBridge.ShouldYieldToNativeNavFallback(
            stuckDurationSeconds: 1.5f, anchorStallSeconds: 1.5f, progressFromAnchor2D: 60f, isCurrentlyInFallback: false));
        // Gargalo real tipo B Apps (-936, 567): >= 1.2s sem sair de 48u -> cede ao CCSBot nativo
        Assert.True(NativeCcsBotLocomotionBridge.ShouldYieldToNativeNavFallback(
            stuckDurationSeconds: 1.25f, anchorStallSeconds: 1.25f, progressFromAnchor2D: 18f, isCurrentlyInFallback: false));
        // Looping circular tipo rampa TR Spawn R28 (alta velocidade, preso em < 70u por >= 4.0s) -> cede ao CCSBot nativo
        Assert.True(NativeCcsBotLocomotionBridge.ShouldYieldToNativeNavFallback(
            stuckDurationSeconds: 0.0f, anchorStallSeconds: 4.2f, progressFromAnchor2D: 55f, isCurrentlyInFallback: false));
        // Já em janela de fallback -> mantém até expirar
        Assert.True(NativeCcsBotLocomotionBridge.ShouldYieldToNativeNavFallback(
            stuckDurationSeconds: 0.0f, anchorStallSeconds: 0.0f, progressFromAnchor2D: 100f, isCurrentlyInFallback: true));
    }

    [Fact]
    public void DefuseOwnershipAndFakeLimit_PreventsTwoCtThrashing()
    {
        // Sem dono ainda -> qualquer não-bloqueado pode assumir
        Assert.True(CtRetakeAndDefuseBrain.CanClaimDefuseOwnership(-1, 4, false, false, false, -1));
        // Dono vivo sem kit -> outro CT sem kit NÃO pode roubar o defuse (corrige loop de R14!)
        Assert.False(CtRetakeAndDefuseBrain.CanClaimDefuseOwnership(4, 10, true, false, false, -1));
        // Dono vivo sem kit -> CT com kit PODE assumir prioridade
        Assert.True(CtRetakeAndDefuseBrain.CanClaimDefuseOwnership(4, 10, true, true, false, -1));
        // Dono vivo com kit -> outro CT com kit NÃO pode roubar
        Assert.False(CtRetakeAndDefuseBrain.CanClaimDefuseOwnership(4, 10, true, true, true, -1));
        // Dono morto -> aliado assume
        Assert.True(CtRetakeAndDefuseBrain.CanClaimDefuseOwnership(4, 10, false, false, false, -1));
        // Bloqueado nunca assume
        Assert.False(CtRetakeAndDefuseBrain.CanClaimDefuseOwnership(-1, 4, false, true, false, 4));

        // Fake defuse: no máximo 1 por round e nunca com 0 TR vivos
        Assert.True(CtRetakeAndDefuseBrain.ShouldAllowFakeDefuse(aliveTrs: 1, fakeAttemptsUsed: 0, canClassicTapFake: true));
        Assert.False(CtRetakeAndDefuseBrain.ShouldAllowFakeDefuse(aliveTrs: 1, fakeAttemptsUsed: 1, canClassicTapFake: true));
        Assert.False(CtRetakeAndDefuseBrain.ShouldAllowFakeDefuse(aliveTrs: 0, fakeAttemptsUsed: 0, canClassicTapFake: true));
        Assert.False(CtRetakeAndDefuseBrain.ShouldAllowFakeDefuse(aliveTrs: 2, fakeAttemptsUsed: 0, canClassicTapFake: false));
    }

    [Fact]
    public void ShouldSuppressLowHpFallback_ProtectsC4CarrierAndPostPlantTr()
    {
        Assert.True(PacingAndFallbackController.ShouldSuppressLowHpFallback(
            isTerrorist: true, hasC4: true, isBombPlanted: false, RoundPhase.Executing, isClockDesperationActive: false));
        Assert.True(PacingAndFallbackController.ShouldSuppressLowHpFallback(
            isTerrorist: true, hasC4: false, isBombPlanted: true, RoundPhase.Executing, isClockDesperationActive: false));
        Assert.True(PacingAndFallbackController.ShouldSuppressLowHpFallback(
            isTerrorist: true, hasC4: false, isBombPlanted: false, RoundPhase.PostPlant, isClockDesperationActive: false));
        Assert.True(PacingAndFallbackController.ShouldSuppressLowHpFallback(
            isTerrorist: true, hasC4: false, isBombPlanted: false, RoundPhase.Staging, isClockDesperationActive: true));

        // TR sem C4 em pré-plant pode recuar (mas tr_spawn_safe será filtrado no caller)
        Assert.False(PacingAndFallbackController.ShouldSuppressLowHpFallback(
            isTerrorist: true, hasC4: false, isBombPlanted: false, RoundPhase.Executing, isClockDesperationActive: false));
        // CT não é suprimido por regra TR
        Assert.False(PacingAndFallbackController.ShouldSuppressLowHpFallback(
            isTerrorist: false, hasC4: false, isBombPlanted: true, RoundPhase.PostPlant, isClockDesperationActive: true));
    }

    [Fact]
    public void MirageSectorClassifier_RealPlantZonesMatchDeMirageAndKeepMercado()
    {
        // Pontos reais de plant Bomb A (de_mirage.json center -400, -2100, -170)
        var bombACenter = MirageSectorClassifier.Classify(-400f, -2100f, -170f);
        Assert.Equal("Bomb A", bombACenter.SectorName);
        Assert.Equal("A", bombACenter.AssociatedBomb);
        Assert.True(bombACenter.IsPlantZone);

        var bombATriple = MirageSectorClassifier.Classify(-595f, -2256f, -168f);
        Assert.Equal("Bomb A", bombATriple.SectorName);
        Assert.True(bombATriple.IsPlantZone);

        // Pontos reais de plant Bomb B (de_mirage.json center -1800, 300, -160)
        var bombBCenter = MirageSectorClassifier.Classify(-1800f, 300f, -160f);
        Assert.Equal("Bomb B", bombBCenter.SectorName);
        Assert.Equal("B", bombBCenter.AssociatedBomb);
        Assert.True(bombBCenter.IsPlantZone);

        var bombBPlant = MirageSectorClassifier.Classify(-1956f, 311f, -160f);
        Assert.Equal("Bomb B", bombBPlant.SectorName);
        Assert.True(bombBPlant.IsPlantZone);

        var bombBTest = MirageSectorClassifier.Classify(-1850f, 350f, -160f);
        Assert.Equal("Bomb B", bombBTest.SectorName);
        Assert.True(bombBTest.IsPlantZone);

        // Mercado / Kitchen permanece intacto com MinY = 210f no Bomb B
        var mercado = MirageSectorClassifier.Classify(-1880f, 180f, -130f);
        Assert.Equal("Mercado / Kitchen", mercado.SectorName);
        Assert.False(mercado.IsPlantZone);

        // Antigas caixas deslocadas (fantasmas) não podem mais marcar IsPlantZone = true
        var oldGhostA = MirageSectorClassifier.Classify(-1050f, -450f, -160f);
        Assert.False(oldGhostA.IsPlantZone);
        var oldGhostB = MirageSectorClassifier.Classify(-1400f, -100f, -160f);
        Assert.False(oldGhostB.IsPlantZone);
    }

    [Fact]
    public void ShouldCtSavePostPlant_Saves2v4And1v3_Retakes2v3And3v4()
    {
        Assert.True(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 1, aliveTrs: 3));
        Assert.True(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 1, aliveTrs: 5));
        Assert.True(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 2, aliveTrs: 4));
        Assert.True(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 2, aliveTrs: 5));

        Assert.False(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 2, aliveTrs: 3));
        Assert.False(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 3, aliveTrs: 4));
        Assert.False(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 3, aliveTrs: 3));
        Assert.False(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 1, aliveTrs: 2));
    }
}
