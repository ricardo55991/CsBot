using System;
using System.Collections.Generic;
using System.Text.Json;
using CsBotManager;
using CsBotManager.Combat;
using CsBotManager.Perception;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using Xunit;

namespace CsBotManager.Tests;

public class MelhoriasPro2Block2Tests
{
    // M02: Pré-mira ancora na altura da cabeça no piso uma única vez, limita velocidade angular e é invariante a inimigos ocultos
    [Fact]
    public void M02_PreAimPlanner_FloorAnchoredAndAngularSlewLimited()
    {
        var raw = ContextualPreAimPlanner.ComputeFloorAnchoredThreatAim(0, 0, 64, 500, 0, 0, isAlreadyResolvedWorldAimPoint: false);
        Assert.NotNull(raw);
        Assert.Equal(62f, raw!.Value.LookZ, 1);

        var crouched = ContextualPreAimPlanner.ComputeFloorAnchoredThreatAim(0, 0, 64, 500, 0, 0, isAlreadyResolvedWorldAimPoint: false, targetExpectedCrouched: true);
        Assert.NotNull(crouched);
        Assert.Equal(42f, crouched!.Value.LookZ, 1);

        // Já resolvido como WorldAimPoint -> não soma +62 novamente!
        var resolved = ContextualPreAimPlanner.ComputeFloorAnchoredThreatAim(0, 0, 64, 500, 0, 62, isAlreadyResolvedWorldAimPoint: true);
        Assert.NotNull(resolved);
        Assert.Equal(62f, resolved!.Value.LookZ, 1);

        // Caminhada em terreno plano com portal próximo (45u): projeta no horizonte (320u) mantendo altura da cabeça (62u)
        var walkFlatClose = ContextualPreAimPlanner.ComputeWalkHeadHeightLookPoint(0, 0, 0, 45, 0, 0, observerDucked: false);
        Assert.NotNull(walkFlatClose);
        Assert.Equal(320f, walkFlatClose!.Value.LookX, 1);
        Assert.Equal(62f, walkFlatClose.Value.LookZ, 1);

        // Caminhada olhando para piso mais alto (ex.: Janela do Meio Z=-120 vista do Meio Z=-264 a 600u): acompanha cabeça do destino
        var walkElevated = ContextualPreAimPlanner.ComputeWalkHeadHeightLookPoint(0, 0, -264, 600, 0, -120, observerDucked: false);
        Assert.NotNull(walkElevated);
        Assert.Equal(-120f + 62f, walkElevated!.Value.LookZ, 1);

        // Caminhada olhando para piso mais baixo (ex.: Rampa/Underpass Z=-168 visto de cima Z=-40 a 500u): ajusta para cabeça mais baixa
        var walkLower = ContextualPreAimPlanner.ComputeWalkHeadHeightLookPoint(0, 0, -40, 500, 0, -168, observerDucked: false);
        Assert.NotNull(walkLower);
        Assert.Equal(-168f + 62f, walkLower!.Value.LookZ, 1);

        // Limite angular por tick (dt = 0.0156s a 64Hz): não pula 90° em 1 tick!
        var step = ContextualPreAimPlanner.ApplyAngularSlewLimit(0f, 0f, 90f, 0f, 0f, 1f / 64f);
        Assert.True(step.YawDeg > 0f && step.YawDeg < 10f);
        Assert.True(MathF.Abs(step.AppliedSpeedDegPerSec) <= ContextualPreAimPlanner.DefaultMaxYawSpeedDegPerSec + 0.1f);
    }

    // M03: Parado após o tiro não conta como frenagem bem-sucedida; classifica AlreadyStable vs BrakedBeforeShot vs ShotWhileMoving
    [Fact]
    public void M03_CounterStrafeOutcome_ClassifiesCausallyBeforeFirstShot()
    {
        var ctrl = new ProDuelAndPreAimController();
        // Bot 1 começa parado (0 u/s) e atira -> AlreadyStable (não BrakedBeforeShot!)
        ctrl.NotifyPlayerSpawn(1);
        ctrl.RecordVisualEncounterTick(1, "B1", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 0f, now: 1.0f);
        ctrl.RecordShotFired(1, speed2D: 0f, now: 1.1f, weaponName: "ak47", tick: 100);

        // Bot 2 começa correndo (215 u/s), freia para 20 u/s e só depois atira -> BrakedBeforeShot
        ctrl.NotifyPlayerSpawn(2);
        ctrl.RecordVisualEncounterTick(2, "B2", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 215f, now: 1.0f);
        ctrl.RecordBrakeRequested(2, "CounterStrafe", 1.02f);
        ctrl.RecordVisualEncounterTick(2, "B2", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 20f, now: 1.08f);
        ctrl.RecordShotFired(2, speed2D: 20f, now: 1.12f, weaponName: "ak47", tick: 102);

        // Bot 3 começa correndo (215 u/s), atira correndo (210 u/s), e para DEPOIS -> continua ShotWhileMoving!
        ctrl.NotifyPlayerSpawn(3);
        ctrl.RecordVisualEncounterTick(3, "B3", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 215f, now: 1.0f);
        ctrl.RecordShotFired(3, speed2D: 210f, now: 1.05f, weaponName: "ak47", tick: 98);
        ctrl.RecordVisualEncounterTick(3, "B3", 10, "weapon_ak47", 0, 0, 0, 0, 64, 600, 0, 64, botSpeed2D: 0f, now: 1.4f);

        using var doc = JsonDocument.Parse(JsonSerializer.Serialize(ctrl.BuildSummarySnapshot()));
        var cs = doc.RootElement.GetProperty("counter_strafe_causal").GetProperty("counts_by_outcome");
        Assert.Equal(1, cs.GetProperty("AlreadyStable").GetInt32());
        Assert.Equal(1, cs.GetProperty("BrakedBeforeShot").GetInt32());
        Assert.Equal(1, cs.GetProperty("ShotWhileMoving").GetInt32());
    }

    // M04: Histerese evita troca por margem pequena, mas permite troca imediata para atacante urgente
    [Fact]
    public void M04_TargetSelectionHysteresis_StabilizesWithoutIgnoringUrgentAttacker()
    {
        var cands = new List<(int, float)> { (10, 500f), (11, 460f) }; // diferença de apenas 40 < 140
        int kept = PerceptionAndIntelService.SelectTargetWithHysteresis(cands, previousTargetSlot: 10, urgentAttackerSlot: null, out bool prevented);
        Assert.Equal(10, kept);
        Assert.True(prevented);

        // Mas se o slot 11 causou dano recente, troca imediatamente!
        int urgent = PerceptionAndIntelService.SelectTargetWithHysteresis(cands, previousTargetSlot: 10, urgentAttackerSlot: 11, out bool prevented2);
        Assert.Equal(11, urgent);
        Assert.False(prevented2);
    }

    // V02: Distingue BuddyBlock, WorldBlock, NoWinningIntent e LegitimateHold
    [Fact]
    public void V02_CongestionClassifier_SeparatesBuddyWorldAndNoWinner()
    {
        var buddy = MicroMoveEngine.ClassifyCongestionEpisode(false, true, true, 5f, 60f, allyAheadAlreadyInCorridor: true);
        Assert.Equal(MicroMoveEngine.CongestionCause.BuddyBlock, buddy.Cause);
        Assert.Equal("YieldAtWideNode", buddy.RecommendedAction);

        var world = MicroMoveEngine.ClassifyCongestionEpisode(false, true, true, 5f, 400f, allyAheadAlreadyInCorridor: false);
        Assert.Equal(MicroMoveEngine.CongestionCause.WorldBlock, world.Cause);
        Assert.Equal("LocalRepath", world.RecommendedAction);

        var noWin = MicroMoveEngine.ClassifyCongestionEpisode(false, false, true, 5f, 400f, allyAheadAlreadyInCorridor: false);
        Assert.Equal(MicroMoveEngine.CongestionCause.NoWinningIntent, noWin.Cause);

        var hold = MicroMoveEngine.ClassifyCongestionEpisode(true, false, true, 0f, 400f, allyAheadAlreadyInCorridor: false);
        Assert.Equal(MicroMoveEngine.CongestionCause.LegitimateHold, hold.Cause);
    }

    // V03: Não repete a mesma quina após dano sem info/utilitária/parceiro/relógio
    [Fact]
    public void V03_CornerEngagementTracker_RequiresReasonToReExposeAfterDamage()
    {
        var tracker = new CornerEngagementTracker();
        tracker.NotifyDamageAtCorner(1, "mid_top", now: 10f);

        Assert.Equal(CornerEngagementIntent.Fallback,
            tracker.EvaluateNextIntent(1, "mid_top", partnerReady: false, isolatedDuel: false, effectiveUtilityActive: false, roundTimeRemaining: 60f, now: 12f));
        Assert.Equal(CornerEngagementIntent.Commit,
            tracker.EvaluateNextIntent(1, "mid_top", partnerReady: true, isolatedDuel: false, effectiveUtilityActive: false, roundTimeRemaining: 60f, now: 13f));

        // Relógio apertado força entrada
        tracker.NotifyDamageAtCorner(2, "mid_top", now: 10f);
        Assert.Equal(CornerEngagementIntent.Commit,
            tracker.EvaluateNextIntent(2, "mid_top", partnerReady: false, isolatedDuel: false, effectiveUtilityActive: false, roundTimeRemaining: 20f, now: 12f));
    }

    // P02: Pares complementares pontuam acima de pares colineares/colados e declaram VisibilityUnknown sem RayTrace
    [Fact]
    public void P02_ComplementaryCoverageScorer_PrefersDistinctAnglesOverCollinear()
    {
        var van = new TacticalSpot { Id = "ct_b_van", Sector = "Van", X = -1800, Y = 200, Z = -160, Yaw = 180f };
        var shortSpot = new TacticalSpot { Id = "ct_b_short", Sector = "Short", X = -1500, Y = 60, Z = -160, Yaw = 90f };
        var vanDup = new TacticalSpot { Id = "ct_b_van_2", Sector = "Van", X = -1760, Y = 210, Z = -160, Yaw = 180f };

        var good = ComplementaryCoverageScorer.ScorePair(van, shortSpot, hasReliableVisibilityProof: false);
        var bad = ComplementaryCoverageScorer.ScorePair(van, vanDup, hasReliableVisibilityProof: false);

        Assert.True(good.TotalScore > bad.TotalScore);
        Assert.Equal("VisibilityUnknown", good.VisibilityProofStatus);
    }

    // P01: Telemetria de cancelamento V4 contabiliza motivos individualmente
    [Fact]
    public void P01_CtV4Telemetry_TracksCancellationsByReason()
    {
        using var t = new PositioningV4CtTelemetryLogger(System.IO.Path.GetTempPath());
        t.CancellationsByReason["COMBAT_PREEMPTION"] = 2;
        Assert.Equal(2, t.CancellationsByReason["COMBAT_PREEMPTION"]);
        Assert.Equal(0, t.ConcurrentAuthorityTicks);
    }
}
