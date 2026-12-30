using System;
using System.Collections.Generic;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.PositioningV4;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class UtilityCoordinationAndSafetyTests
{
    [Fact]
    public void UTL01_SelectBestCoordinatedFlasher_PrefersCoveredSupportOverCloserExposed()
    {
        var candidates = new (int Slot, float Dist2D, bool BehindCover, bool LaunchRayClear)[]
        {
            (Slot: 1, Dist2D: 290f, BehindCover: false, LaunchRayClear: true), // mais perto, mas EXPOSTO
            (Slot: 2, Dist2D: 520f, BehindCover: true,  LaunchRayClear: true), // atras de cobertura, distancia otima
            (Slot: 3, Dist2D: 600f, BehindCover: true,  LaunchRayClear: false), // coberto, mas raio bloqueado
        };

        var chosen = PacingAndFallbackController.SelectBestCoordinatedFlasherSlot(candidates, new HashSet<int>());
        Assert.Equal(2, chosen);

        // Quando o slot 2 falha, reatribui deterministicamente para o proximo melhor elegivel
        var retry = PacingAndFallbackController.SelectBestCoordinatedFlasherSlot(candidates, new HashSet<int> { 2 });
        Assert.Equal(3, retry);

        // Quando excluidos 2 e 3, respeita filtro de distancia minima/maxima
        var outOfRange = new (int Slot, float Dist2D, bool BehindCover, bool LaunchRayClear)[]
        {
            (Slot: 4, Dist2D: 180f, BehindCover: true, LaunchRayClear: true),
            (Slot: 5, Dist2D: 980f, BehindCover: true, LaunchRayClear: true),
        };
        Assert.Null(PacingAndFallbackController.SelectBestCoordinatedFlasherSlot(outOfRange, new HashSet<int>()));
    }

    [Fact]
    public void UTL01_ParabolicAngles_DifferFromStraightLinePitchForPreWarning()
    {
        UtilityLineupTaskCoordinator.ComputeContextualParabolicAngles(
            160f, -1630f, -168f, -480f, -1950f, -110f,
            out float yaw, out float paraPitch, out _, out _, out _);

        float dx = -480f - 160f;
        float dy = -1950f - (-1630f);
        float dz = -110f - (-168f + 64f);
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        float straightPitch = -MathF.Atan2(dz, MathF.Max(1f, dist2D)) * (180f / MathF.PI);

        Assert.True(float.IsFinite(yaw));
        Assert.True(paraPitch < straightPitch - 10.0f);
    }

    [Fact]
    public void UTL02_IsSectorBlockedByOwnOrActiveUtility_AllowsHeFlashMolotovUnderActiveSmoke()
    {
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(1);
        var profileMgr = new MapProfileManager();
        profileMgr.LoadProfile("de_mirage", AppContext.BaseDirectory);
        tracker.RecordDetonated(101, "smoke", 1, CsTeam.CounterTerrorist, -120f, -1680f, -168f, profileMgr, 10.0f, 18.0f);
        var effSmoke = tracker.GetActiveEffects(11.0f)[0];
        string sec = effSmoke.SectorId;
        Assert.False(string.IsNullOrEmpty(sec));

        // Comportamento legado (utilityKind == null) preservado
        Assert.True(tracker.IsSectorBlockedByOwnOrActiveUtility(sec, CsTeam.CounterTerrorist, 12.0f));
        // Smoke bloqueia outra smoke
        Assert.True(tracker.IsSectorBlockedByOwnOrActiveUtility(sec, CsTeam.CounterTerrorist, 12.0f, "smoke"));
        // Smoke NAO bloqueia molotov/incgrenade, HE ou flashbang
        Assert.False(tracker.IsSectorBlockedByOwnOrActiveUtility(sec, CsTeam.CounterTerrorist, 12.0f, "molotov"));
        Assert.False(tracker.IsSectorBlockedByOwnOrActiveUtility(sec, CsTeam.CounterTerrorist, 12.0f, "incgrenade"));
        Assert.False(tracker.IsSectorBlockedByOwnOrActiveUtility(sec, CsTeam.CounterTerrorist, 12.0f, "hegrenade"));
        Assert.False(tracker.IsSectorBlockedByOwnOrActiveUtility(sec, CsTeam.CounterTerrorist, 12.0f, "flashbang"));

        // Molotov bloqueia outra molotov, mas nao HE
        tracker.RecordDetonated(102, "molotov", 2, CsTeam.CounterTerrorist, -120f, -1680f, -168f, profileMgr, 12.0f, 7.0f);
        Assert.True(tracker.IsSectorBlockedByOwnOrActiveUtility(sec, CsTeam.CounterTerrorist, 14.0f, "molotov"));
        Assert.False(tracker.IsSectorBlockedByOwnOrActiveUtility(sec, CsTeam.CounterTerrorist, 14.0f, "hegrenade"));
    }

    [Fact]
    public void UTL02_TryResolveMirageTacticalUtilityTarget_ResolvesARampAndBApartments()
    {
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("a_ramp", "hegrenade", out _, out _, out _, out string secA));
        Assert.Equal("caverna", secA);
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("a_ramp", "flashbang", out _, out _, out _, out string secAF));
        Assert.Equal("a_site_popflash", secAF);
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("b_apartments", "molotov", out _, out _, out _, out string secB));
        Assert.Equal("tapete_b", secB);
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("b_apartments", "flashbang", out _, out _, out _, out string secBF));
        Assert.Equal("b_site_popflash", secBF);
    }

    [Fact]
    public void UTL03_StandSpotSafetyEvaluator_PreEntryVsCoverVsAllyVsInternalContext()
    {
        var threatClose = new[] { new PerceptionAndIntelService.KnownLegitimateThreat(7, 400f, 0f, 0f, "sec", 0.5f) };
        var threatMid = new[] { new PerceptionAndIntelService.KnownLegitimateThreat(7, 850f, 0f, 0f, "sec", 0.5f) };
        var threatPointBlank = new[] { new PerceptionAndIntelService.KnownLegitimateThreat(7, 250f, 0f, 0f, "sec", 0.5f) };

        // Pre-entrada exposta -> REJEITADA
        var exposed = StandSpotSafetyEvaluator.Evaluate(
            new StandSpotSafetyInput(0f, 0f, 0f, 0f, 0f, 0f, "smoke", false, false, false, false, 1.5f, threatClose),
            (_, _, _, _, _, _) => false);
        Assert.False(exposed.Approved);
        Assert.Equal(StandSpotExposureClassification.ExposedPreEntryRejected, exposed.Classification);
        Assert.Equal("STANDSPOT_EXPOSED_KNOWN_THREAT", exposed.ReasonCode);

        // Pre-entrada atras de parede solida -> PROTEGIDA (+12)
        var covered = StandSpotSafetyEvaluator.Evaluate(
            new StandSpotSafetyInput(0f, 0f, 0f, 0f, 0f, 0f, "smoke", false, false, false, false, 1.5f, threatClose),
            (_, _, _, _, _, _) => true);
        Assert.True(covered.Approved);
        Assert.Equal(StandSpotExposureClassification.ProtectedCover, covered.Classification);
        Assert.Equal(12.0f, covered.PriorityAdjustment);

        // Pre-entrada distancia media com aliado cobrindo -> permitida mas penalizada (-35)
        var allyCovered = StandSpotSafetyEvaluator.Evaluate(
            new StandSpotSafetyInput(0f, 0f, 0f, 0f, 0f, 0f, "smoke", false, false, false, true, 1.5f, threatMid),
            (_, _, _, _, _, _) => false);
        Assert.True(allyCovered.Approved);
        Assert.Equal(StandSpotExposureClassification.CoveredByAlly, allyCovered.Classification);
        Assert.Equal(-35.0f, allyCovered.PriorityAdjustment);

        // Pre-entrada distancia media sem cobertura -> rejeitada
        var uncoveredMid = StandSpotSafetyEvaluator.Evaluate(
            new StandSpotSafetyInput(0f, 0f, 0f, 0f, 0f, 0f, "smoke", false, false, false, false, 1.5f, threatMid),
            (_, _, _, _, _, _) => false);
        Assert.False(uncoveredMid.Approved);

        // Pos-plant / retake / emergencia > 360u -> PERMITIDA como AllowedInternalContext
        var internalOk = StandSpotSafetyEvaluator.Evaluate(
            new StandSpotSafetyInput(0f, 0f, 0f, 0f, 0f, 0f, "molotov", true, false, false, false, 1.5f, threatClose),
            (_, _, _, _, _, _) => false);
        Assert.True(internalOk.Approved);
        Assert.Equal(StandSpotExposureClassification.AllowedInternalContext, internalOk.Classification);

        // Point-blank <= 360u mesmo em pos-plant -> REJEITADA
        var internalPb = StandSpotSafetyEvaluator.Evaluate(
            new StandSpotSafetyInput(0f, 0f, 0f, 0f, 0f, 0f, "molotov", true, false, false, false, 1.5f, threatPointBlank),
            (_, _, _, _, _, _) => false);
        Assert.False(internalPb.Approved);

        // Integracao UtilityViabilityEvaluator
        var cand = new UtilityCandidateContext(1, "Bot", CsTeam.Terrorist, true, false, true, true, false, false, true, false, "", 0, 0, 0, 0, 0, 0, "A", false, false, false);
        var playBad = new UtilityPlayContext("smoke", 45, "l1", "s1", ResolvedSite.A, 0, 0, 0, 12f, 60f, false, false, false, false, true, true, "APPROVED_SAFE", exposed);
        Assert.False(UtilityViabilityEvaluator.Evaluate(cand, playBad).IsViable);
        Assert.Equal("STANDSPOT_EXPOSED_KNOWN_THREAT", UtilityViabilityEvaluator.Evaluate(cand, playBad).ReasonCode);

        var playGood = playBad with { StandSpotSafety = covered };
        var resGood = UtilityViabilityEvaluator.Evaluate(cand, playGood);
        Assert.True(resGood.IsViable);
        var resBase = UtilityViabilityEvaluator.Evaluate(cand, playBad with { StandSpotSafety = null });
        Assert.Equal(resBase.PriorityScore + 12.0f, resGood.PriorityScore, 3);
    }

    [Fact]
    public void UTL03_StandSpotSafetyEvaluator_FailClosedWhenSafetyInputsUnavailableOutsideInternalContext()
    {
        var threatClose = new[] { new PerceptionAndIntelService.KnownLegitimateThreat(11, 420f, 0f, 0f, "sec", 0.5f) };

        // Pré-entrada com ameaça conhecida e checker indisponível -> fail-closed
        var preEntryUnavailableChecker = StandSpotSafetyEvaluator.Evaluate(
            new StandSpotSafetyInput(0f, 0f, 0f, 0f, 0f, 0f, "smoke", false, false, false, false, 1.5f, threatClose),
            null);
        Assert.False(preEntryUnavailableChecker.Approved);
        Assert.Equal(StandSpotExposureClassification.ExposedPreEntryRejected, preEntryUnavailableChecker.Classification);
        Assert.Equal("STANDSPOT_SAFETY_DATA_UNAVAILABLE", preEntryUnavailableChecker.ReasonCode);

        // Contexto interno (retake/pos-plant/emergência) com checker indisponível -> permitido com penalização
        var internalUnavailableChecker = StandSpotSafetyEvaluator.Evaluate(
            new StandSpotSafetyInput(0f, 0f, 0f, 0f, 0f, 0f, "smoke", true, false, false, false, 1.5f, threatClose),
            null);
        Assert.True(internalUnavailableChecker.Approved);
        Assert.Equal(StandSpotExposureClassification.AllowedInternalContext, internalUnavailableChecker.Classification);
        Assert.Equal("APPROVED_INTERNAL_CONTEXT_SAFETY_DATA_UNAVAILABLE", internalUnavailableChecker.ReasonCode);

        // Pré-entrada sem telemetria de ameaça (KnownThreats indisponível) -> fail-closed
        var preEntryUnavailableThreats = StandSpotSafetyEvaluator.Evaluate(
            new StandSpotSafetyInput(0f, 0f, 0f, 0f, 0f, 0f, "smoke", false, false, false, false, 1.5f, null!),
            (_, _, _, _, _, _) => true);
        Assert.False(preEntryUnavailableThreats.Approved);
        Assert.Equal("STANDSPOT_SAFETY_DATA_UNAVAILABLE", preEntryUnavailableThreats.ReasonCode);
    }

    [Fact]
    public void UTL03_PerceptionAndIntelService_GetTeamRecentLegitimateThreats_OnlyObservedByAliveTeam()
    {
        var svc = new PerceptionAndIntelService();
        svc.ResetForRound(10);
        svc.RecordVisualObservation(observerSlot: 1, targetSlot: 6, new WorldAimPoint(100, 200, 64, AimPointSource.ObservedEnemyPose), new GroundOrigin(100, 200, 0), "sec_a", 100, 5.0f);
        svc.RecordVisualObservation(observerSlot: 2, targetSlot: 7, new WorldAimPoint(500, 600, 64, AimPointSource.ObservedEnemyPose), new GroundOrigin(500, 600, 0), "sec_b", 105, 5.5f);
        svc.RecordVisualObservation(observerSlot: 1, targetSlot: 8, new WorldAimPoint(900, 900, 64, AimPointSource.ObservedEnemyPose), new GroundOrigin(900, 900, 0), "sec_c", 10, 0.2f); // expirada

        // Apenas slot 1 vivo -> ve apenas target 6 (nao 7 observado pelo slot 2 morto, nem 8 expirado)
        var threats = svc.GetTeamRecentLegitimateThreats(new[] { 1 }, maxAgeSeconds: 3.0f, now: 6.0f);
        Assert.Single(threats);
        Assert.Equal(6, threats[0].TargetSlot);
        Assert.Equal("sec_a", threats[0].SectorId);
    }

    [Fact]
    public void QA01_And_FrozenSafetyInvariants_Preserved()
    {
        // OBJECTIVE_LOCK para portador da C4 preservado em UtilityViabilityEvaluator
        var c4Cand = new UtilityCandidateContext(1, "Carrier", CsTeam.Terrorist, true, false, true, true, IsC4Carrier: true, false, true, false, "", 0, 0, 0, 0, 0, 0, "A", false, false, false);
        var play = new UtilityPlayContext("hegrenade", 44, null, "escada_a", ResolvedSite.A, 100, 0, 0, 12f, 60f, false, false, false, false, true, true, "APPROVED_SAFE");
        var eval = UtilityViabilityEvaluator.Evaluate(c4Cand, play);
        Assert.False(eval.IsViable);
        Assert.Equal("OBJECTIVE_LOCK", eval.ReasonCode);
        Assert.Equal("BombCarrierProtected", eval.Detail);

        // FlashSafetyPolicy e budgets congelados intactos
        Assert.Equal(0.75f, FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds);
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
        Assert.Equal(38, PositioningV4StuckAndRecoveryController.MaxBodyBlockYieldTicks);
        Assert.Equal(64, PositioningV4StuckAndRecoveryController.StuckContinuousTicksThreshold);
    }
}
