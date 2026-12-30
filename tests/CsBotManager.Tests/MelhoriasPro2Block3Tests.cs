using System;
using System.Collections.Generic;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.Domain;
using CsBotManager.Tactics;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public class MelhoriasPro2Block3Tests
{
    // A01: Sobrecarga com alvo funciona quando validado e humano é considerado na FlashSafetyPolicy
    [Fact]
    public void A01_SupportFlashAndSafety_IncludesHumanAllyAndRequiresGeometricTarget()
    {
        var policy = new FlashSafetyPolicy();
        var lifecycle = new UtilityLifecycleTracker();
        var coord = new SupportFlashCoordinator();

        var candidates = new List<FlashSupportCandidate>
        {
            new(2, "BotSup", 0f, 0f, 0f, true, 150f)
        };

        // Caminho legado sem alvo continua recusando
        var legacy = coord.TryBeginSupportFlash(lifecycle, 1, "Human", candidates, CsTeam.CounterTerrorist, ResolvedSite.A, "caverna", 10f, out string legReason);
        Assert.Null(legacy);
        Assert.Equal("FLASH_MISSING_GEOMETRIC_TARGET", legReason);

        // Humano próximo olhando para a flash -> bloqueado preventivamente (fail-safe)
        var alliesWithHuman = new List<FlashAllyStateSnapshot>
        {
            new(1, "Human", CsTeam.CounterTerrorist, 300f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, false, true)
        };
        var eval = policy.Evaluate(2, CsTeam.CounterTerrorist, true, 0f, 0f, 0f, -15f, 0f, "STAND", alliesWithHuman, callerContext: "HumanDuoFlashRequest");
        Assert.False(eval.Approved);

        // Com alvo geométrico e segurança verificada -> reserva criada e só anuncia em detonação
        var ok = coord.TryBeginSupportFlashWithTarget(lifecycle, 1, "Human", candidates, CsTeam.CounterTerrorist, ResolvedSite.A, "caverna",
            hasValidTarget: true, 400f, 0f, 0f, friendlySafetyVerified: true, safetyReason: "SAFE", now: 10f, out _);
        Assert.NotNull(ok);
        Assert.Equal(2, ok!.ThrowerSlot);
        Assert.Equal(1, ok.RequesterSlot);
    }

    // A03: Mesma distância; apenas aliado vivo, com arma pronta, não cego e olhando a entrada cobre o plant
    [Fact]
    public void A03_PlantAngularCoverage_DistinguishesDirectionWeaponBlindAndClock()
    {
        var threats = new List<(float X, float Y, float Z)> { (500f, 0f, 0f) }; // entrada à leste (yaw 0°)

        // Aliado olhando entrada (yaw 0°) com arma pronta, não cego -> permite (UnknownCoverage sem RayTrace, Covered com RayTrace)
        var good = new[] { new PlantAllyCoverageCandidate(2, 100f, 0f, 0f, EyeYawDeg: 0f, HasReadyFirearm: true, IsBlind: false, DistanceToPlanterUnits: 250f) };
        var rNoRay = SiteClearAndPlantController.EvaluateAngularPlantCoverage(good, threats, false, false, 60f, 0.5f, hasReliableOcclusionProof: false);
        Assert.True(rNoRay.CanPlant);
        Assert.Equal(PlantCoverageVerdict.UnknownCoverage, rNoRay.Verdict);
        var rRay = SiteClearAndPlantController.EvaluateAngularPlantCoverage(good, threats, false, false, 60f, 0.5f, hasReliableOcclusionProof: true);
        Assert.True(rRay.CanPlant);
        Assert.Equal(PlantCoverageVerdict.Covered, rRay.Verdict);

        // Mesma distância, olhando de costas (180°) -> Unsafe
        var back = new[] { new PlantAllyCoverageCandidate(2, 100f, 0f, 0f, EyeYawDeg: 180f, HasReadyFirearm: true, IsBlind: false, DistanceToPlanterUnits: 250f) };
        Assert.Equal(PlantCoverageVerdict.Unsafe, SiteClearAndPlantController.EvaluateAngularPlantCoverage(back, threats, false, false, 60f, 0.5f).Verdict);

        // Recarregando / granada -> Unsafe
        var notReady = new[] { new PlantAllyCoverageCandidate(2, 100f, 0f, 0f, EyeYawDeg: 0f, HasReadyFirearm: false, IsBlind: false, DistanceToPlanterUnits: 250f) };
        Assert.Equal(PlantCoverageVerdict.Unsafe, SiteClearAndPlantController.EvaluateAngularPlantCoverage(notReady, threats, false, false, 60f, 0.5f).Verdict);

        // Cego -> Unsafe
        var blind = new[] { new PlantAllyCoverageCandidate(2, 100f, 0f, 0f, EyeYawDeg: 0f, HasReadyFirearm: true, IsBlind: true, DistanceToPlanterUnits: 250f) };
        Assert.Equal(PlantCoverageVerdict.Unsafe, SiteClearAndPlantController.EvaluateAngularPlantCoverage(blind, threats, false, false, 60f, 0.5f).Verdict);

        // Pouco tempo -> ClockForced
        var forced = SiteClearAndPlantController.EvaluateAngularPlantCoverage(Array.Empty<PlantAllyCoverageCandidate>(), threats, false, false, 10f, 0.5f);
        Assert.True(forced.CanPlant);
        Assert.Equal(PlantCoverageVerdict.ClockForced, forced.Verdict);
    }

    // A04: Humano Entry + Bot Trader, espaçamento lateral, swing e recusa de trade distante
    [Fact]
    public void A04_BuddyEntryAndTradeCoordinator_PairsFollowsAndOpensViableTradeWindow()
    {
        var bc = new BuddyEntryAndTradeCoordinator();
        bc.RegisterPair(entrySlot: 1, traderSlot: 2, corridorId: "a_ramp", now: 10f);
        Assert.Equal(1, bc.GetPairForTrader(2)?.EntrySlot);

        // Em aproximação, fica atrás + deslocado lateralmente (não na mesma linha)
        var follow = bc.ComputeBuddyFollowPoint(0, 0, 0, 1, 0, -100, 0, entryEngaging: false);
        Assert.True(follow.GoalX < 0f && MathF.Abs(follow.GoalY) >= 50f);
        Assert.True(follow.ShouldHoldSpacing);

        // Em engajamento, abre lateral (swing)
        var swing = bc.ComputeBuddyFollowPoint(0, 0, 0, 1, 0, -240, 75, entryEngaging: true);
        Assert.True(swing.GoalX > 0f && MathF.Abs(swing.GoalY) >= 100f);

        // Morte viável (dist 250u) abre janela; morte distante (900u) recusa
        Assert.Null(bc.OpenTradeWindowOnEntryDeath(1, 2, traderDistToEntry: 900f, 500, 0, 0, now: 12f));
        var win = bc.OpenTradeWindowOnEntryDeath(1, 2, traderDistToEntry: 250f, 500, 0, 0, now: 12f);
        Assert.NotNull(win);
        Assert.True(bc.HasActiveTradeWindowForEntry(1, 12.5f));
        Assert.False(bc.HasActiveTradeWindowForEntry(1, 15.0f));
    }
}
