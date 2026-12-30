using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Perception;
using Xunit;

namespace CsBotManager.Tests;

public class PerceptionAndAimFairnessTests
{
    [Fact]
    public void Item01_VisibleALongRange_HiddenBClose_SelectsAOnlyAndIgnoresHiddenB()
    {
        var intel = new PerceptionAndIntelService();
        intel.ResetForRound(1);

        var obsOrigin = new GroundOrigin(0f, 0f, 0f);
        var enemyA = new GroundOrigin(1400f, 50f, 0f);   // visível longe, dentro do FOV
        var enemyB = new GroundOrigin(150f, 20f, 0f);    // atrás da parede, sem spotted

        var sampleA = intel.EvaluateCandidatePure(
            observerSlot: 1, observerTeam: CsTeam.CounterTerrorist, obsOrigin, observerYawDeg: 0f, observerBlind: false,
            candidateSlot: 6, enemyA, candidateDucked: false,
            spottedBySlotBit: true, spottedByIndexMinusOneBit: true, occludedBySmoke: false,
            candidateSectorId: "mid", now: 10f, currentTick: 640);

        var sampleB = intel.EvaluateCandidatePure(
            observerSlot: 1, observerTeam: CsTeam.CounterTerrorist, obsOrigin, observerYawDeg: 0f, observerBlind: false,
            candidateSlot: 7, enemyB, candidateDucked: false,
            spottedBySlotBit: false, spottedByIndexMinusOneBit: false, occludedBySmoke: false,
            candidateSectorId: "conector", now: 10f, currentTick: 640);

        Assert.True(sampleA.VisualConfirmed);
        Assert.False(sampleB.VisualConfirmed);
    }

    [Fact]
    public void Item01_SmokeOcclusionAndBlindness_BlockVisualConfirmation()
    {
        var intel = new PerceptionAndIntelService();
        intel.ResetForRound(2);

        intel.RegisterSmokeDetonated(entityId: 901, x: 500f, y: 0f, z: 0f, now: 5f);
        Assert.True(intel.IsSegmentOccludedByAnySmoke(0f, 0f, 64f, 1000f, 0f, 52f, now: 8f));
        Assert.False(intel.IsSegmentOccludedByAnySmoke(0f, 400f, 64f, 1000f, 400f, 52f, now: 8f));

        intel.RegisterSmokeExpired(901);
        Assert.False(intel.IsSegmentOccludedByAnySmoke(0f, 0f, 64f, 1000f, 0f, 52f, now: 9f));

        intel.RecordBlind(victimSlot: 2, durationSeconds: 2.5f, now: 10f);
        Assert.True(intel.IsObserverBlind(2, 0f, 11f));
        Assert.False(intel.IsObserverBlind(2, 0f, 13f));
    }

    [Fact]
    public void Item02_WorldAimPoint_AppliesHeightOnceProducerToConsumer()
    {
        var enemyGround = new GroundOrigin(400f, 200f, 100f);
        // Z=100 + 52 (ou 48/62) resolvido no produtor -> aqui 100 + 48 = 148 ou 100 + 62 = 162; jamais soma +56 de novo!
        WorldAimPoint resolved = enemyGround.ToEnemyAimPoint(isDucked: false, preferHead: false);
        Assert.Equal(148.0f, resolved.Z, 1);

        var observerEye = new GroundOrigin(0f, 200f, 100f).ToEyePosition(isDucked: false); // EyeZ = 164
        Assert.True(MovementArbitrator.TrySanitizeLookAtTarget(resolved, observerEye, isEnemyVisible: false, out _, out _, out float safeZ));
        Assert.Equal(148.0f, safeZ, 1);
    }

    [Fact]
    public void Item03_TradeAlert_FreezesLastVisualContactAndSelectsSingleTrader()
    {
        var intel = new PerceptionAndIntelService();
        intel.ResetForRound(3);
        var trade = new LegitimateTradeAlertService();
        trade.ResetRound();

        var seenKillerPos = new GroundOrigin(300f, 100f, 0f);
        var seenAim = seenKillerPos.ToEnemyAimPoint(false, true);
        intel.RecordVisualObservation(observerSlot: 1, targetSlot: 8, seenAim, seenKillerPos, "janela", tick: 500, now: 12.0f);

        var teammates = new[]
        {
            (Slot: 2, Team: CsTeam.Terrorist, Origin: new GroundOrigin(50f, 20f, 0f), IsAlive: true, IsObjectiveLocked: false, IsCurrentlyInVisualDuel: false),
            (Slot: 3, Team: CsTeam.Terrorist, Origin: new GroundOrigin(200f, 40f, 0f), IsAlive: true, IsObjectiveLocked: false, IsCurrentlyInVisualDuel: false),
            (Slot: 4, Team: CsTeam.Terrorist, Origin: new GroundOrigin(150f, 20f, 0f), IsAlive: true, IsObjectiveLocked: true, IsCurrentlyInVisualDuel: false)
        };

        var alert = trade.BuildTradeAlert(intel, victimSlot: 1, CsTeam.Terrorist, new GroundOrigin(120f, 30f, 0f), "meio", teammates, planVersion: 7, now: 12.5f);
        Assert.NotNull(alert);
        Assert.Equal(2, alert!.TraderSlot); // slot 2 está mais perto de (120,30); slot 4 estava plantando
        Assert.True(alert.BasedOnVictimVisualContact);
        Assert.Equal(300f, alert.FrozenTargetPoint.X);

        // Ordem expira corretamente e não duplica para a mesma morte
        Assert.Null(trade.BuildTradeAlert(intel, victimSlot: 1, CsTeam.Terrorist, new GroundOrigin(120f, 30f, 0f), "meio", teammates, planVersion: 7, now: 12.6f));
        Assert.Null(trade.GetActiveTradeOrder(2, currentPlanVersion: 8, now: 13.0f)); // revisão mudou
        Assert.Null(trade.GetActiveTradeOrder(2, currentPlanVersion: 7, now: 16.0f)); // expirou
    }

    [Fact]
    public void Item04_AudioCues_IsolatedPerListenerAndClearedOnTeamSwap()
    {
        var intel = new PerceptionAndIntelService();
        intel.ResetForRound(4);

        var listeners = new[]
        {
            (Slot: 2, Team: CsTeam.CounterTerrorist, Origin: new GroundOrigin(200f, 0f, 0f)),
            (Slot: 3, Team: CsTeam.CounterTerrorist, Origin: new GroundOrigin(2500f, 0f, 0f)),
            (Slot: 4, Team: CsTeam.Terrorist, Origin: new GroundOrigin(100f, 0f, 0f)),
        };

        intel.RecordSoundForEligibleListeners(
            sourceSlot: 6, sourceTeam: CsTeam.Terrorist, sourceOrigin: new GroundOrigin(0f, 0f, 0f),
            sectorId: "caverna", AudioCueKind.WeaponFire, audibleRangeUnits: 1200f, now: 20f, aliveListeners: listeners);

        Assert.Single(intel.GetFreshHostileAudioCues(2, CsTeam.CounterTerrorist, 21f));
        Assert.Empty(intel.GetFreshHostileAudioCues(3, CsTeam.CounterTerrorist, 21f)); // longe demais
        Assert.Empty(intel.GetFreshHostileAudioCues(4, CsTeam.Terrorist, 21f));        // mesmo time da fonte

        // Troca de lado/dono do slot limpa memória anterior
        intel.EnsureSlotIdentity(2, CsTeam.Terrorist, "BotNovo");
        Assert.Empty(intel.GetFreshHostileAudioCues(2, CsTeam.Terrorist, 21f));
    }
}
