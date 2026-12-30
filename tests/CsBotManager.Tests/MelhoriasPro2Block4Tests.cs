using System;
using System.Collections.Generic;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.Perception;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public class MelhoriasPro2Block4Tests
{
    // T02: UtilityTaskTraceRecord armazena telemetria vetorial exata de soltura
    [Fact]
    public void T02_ReleaseVectorTelemetry_PreservesSignedDeltaAndVelocity()
    {
        var tr = new UtilityTaskTraceRecord
        {
            TaskId = "t_b_mkt",
            ReleaseDeltaFromStandSpot = new[] { -4.2f, 2.5f, 0.0f },
            ReleaseVelocity = new[] { 1.1f, -0.8f, 0.0f },
            ReleasePitch = -22.5f,
            ReleasePosture = "STAND",
            NearestAllyDistAtRelease = 185.0f
        };
        Assert.Equal(-4.2f, tr.ReleaseDeltaFromStandSpot[0], 1);
        Assert.Equal(2.5f, tr.ReleaseDeltaFromStandSpot[1], 1);
        Assert.Equal(185.0f, tr.NearestAllyDistAtRelease!.Value, 1);
    }

    // T03: Tempo até fogo pós-plant considera equip + prep + voo + ignição vs kit (5.0s)
    [Fact]
    public void T03_PostPlantMolotovTimeToFire_DetectsTooLateWindow()
    {
        float nearTtf = UtilityAndClockCoordinator.EstimatePostPlantMolotovTimeToFireSeconds(360f);
        float farTtf = UtilityAndClockCoordinator.EstimatePostPlantMolotovTimeToFireSeconds(2100f);

        Assert.True(nearTtf < 4.5f, $"Esperado nearTtf < 4.5s, obtido {nearTtf:F2}s");
        Assert.True(farTtf >= 4.5f, $"Esperado farTtf >= 4.5s, obtido {farTtf:F2}s");
    }

    // T04: MissingCoverage deduplica por (round, setor, tipo) sem gerar loop
    [Fact]
    public void T04_MissingCoverage_DeduplicatesPerRoundSectorAndKind()
    {
        var p = new PacingAndFallbackController(null!, null!, null!, null!);
        Assert.True(p.NotifyMissingCoverage("ct_ticket", "smoke", "NO_VIABLE_SUBSTITUTE", 20f, roundId: 3));
        Assert.False(p.NotifyMissingCoverage("ct_ticket", "smoke", "NO_VIABLE_SUBSTITUTE", 21f, roundId: 3));
        Assert.Single(p.MissingCoverageEvents);
        Assert.True(p.NotifyMissingCoverage("ct_ticket", "smoke", "NO_VIABLE_SUBSTITUTE", 5f, roundId: 4));
    }

    // T05: 3 CTs ouvindo o mesmo atacante simultaneamente contam como 1 fonte estimada, não 3
    [Fact]
    public void T05_AudioDedupe_ThreeListenersSameAttackerCountAsOneSource()
    {
        var svc = new PerceptionAndIntelService();
        svc.ResetForRound(1);

        var listeners = new List<(int Slot, CsTeam Team, GroundOrigin Origin)>
        {
            (2, CsTeam.CounterTerrorist, new GroundOrigin(-1700, -300, -160)),
            (3, CsTeam.CounterTerrorist, new GroundOrigin(-1650, -250, -160)),
            (4, CsTeam.CounterTerrorist, new GroundOrigin(-1750, -200, -160))
        };
        var originsDict = new Dictionary<int, GroundOrigin>
        {
            [2] = listeners[0].Origin,
            [3] = listeners[1].Origin,
            [4] = listeners[2].Origin
        };

        // 1 único atacante correndo em Apps B ouvido pelos 3 CTs no mesmo instante
        svc.RecordSoundForEligibleListeners(
            sourceSlot: 10, sourceTeam: CsTeam.Terrorist,
            sourceOrigin: new GroundOrigin(-1850, -400, -160),
            sectorId: "tapete_b", kind: AudioCueKind.Footstep,
            audibleRangeUnits: 900f, now: 30.0f, aliveListeners: listeners);

        var assessment = svc.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, "tapete_b", "B", originsDict, now: 30.1f, hasOtherSitePressureRecent: false);
        Assert.Equal(1, assessment.EstimatedDistinctSources);
        Assert.Equal(AudioPressureLevel.IsolatedStep, assessment.PressureLevel);
    }

    // T06: Memória tática penaliza abertura contestada, usa seed determinística e respeita override humano
    [Fact]
    public void T06_MatchTacticalMemory_PenalizesContestedAndDeterministicTieBreak()
    {
        var mem = new TacticalUtilityIglEngine.MatchTacticalMemory();
        mem.RecordRound(CsTeam.Terrorist, "de_mirage", new TacticalUtilityIglEngine.TacticalRoundMemoryEntry(
            1, "TR_A_EXEC", "A", WasContestedEarly: true, UtilityBlocked: false, WonRound: false));
        Assert.True(mem.ComputeRecentContestedPenalty(CsTeam.Terrorist, "de_mirage", "TR_A_EXEC", "A") > 0);
        Assert.Equal(0, mem.ComputeRecentContestedPenalty(CsTeam.Terrorist, "de_mirage", "TR_B_EXEC", "B"));

        var cands = new List<UtilityScoreBreakdown>
        {
            new() { TacticId = "TR_A_EXEC", BaseScore = 70 },
            new() { TacticId = "TR_B_EXEC", BaseScore = 69 }
        };
        var a1 = mem.SelectDeterministicTieBreak(cands, matchSeed: 42, roundNumber: 5, hasHumanOverride: false);
        var a2 = mem.SelectDeterministicTieBreak(cands, matchSeed: 42, roundNumber: 5, hasHumanOverride: false);
        Assert.Equal(a1.TacticId, a2.TacticId);

        var human = mem.SelectDeterministicTieBreak(cands, matchSeed: 42, roundNumber: 5, hasHumanOverride: true);
        Assert.Equal("TR_A_EXEC", human.TacticId);

        var engine = new TacticalUtilityIglEngine(seed: 7);
        var econ = new TeamEconomySnapshot { TeamSide = CsTeam.Terrorist, FinalBuyState = BuyState.FULL_BUY, AverageCashBeforeBuy = 5000, RifleCount = 5 };
        var ctEcon = new TeamEconomySnapshot { TeamSide = CsTeam.CounterTerrorist, FinalBuyState = BuyState.FULL_BUY, AverageCashBeforeBuy = 5000, RifleCount = 5 };
        var bpA = engine.TrCatalog.First(t => t.TargetSite == "A");
        engine.RecordRoundOutcome(new RoundHistoryItem
        {
            RoundNumber = 1,
            Winner = CsTeam.CounterTerrorist,
            TrTacticId = bpA.TacticId,
            AttackedSite = "A"
        }, "de_mirage");
        Assert.True(engine.TacticalMemory.ComputeRecentContestedPenalty(CsTeam.Terrorist, "de_mirage", bpA.TacticId, "A") > 0);
        var plan = engine.DecideTeamPlan(CsTeam.Terrorist, 2, 2, econ, ctEcon, null, null, 100, mapName: "de_mirage");
        Assert.NotNull(plan);
        Assert.False(string.IsNullOrWhiteSpace(plan.PlayId));
    }
}
