using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class Wave4_1ResidualClosureTests
{
    [Fact]
    public void Tac06_DeferredTag_PrefersRealTacticOverGenericCtStandard212()
    {
        bool okEco = PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Gamble Eco Stack B (Emboscada Tapete)",
            "Gamble Eco Stack B (Emboscada Tapete)",
            "CT_STANDARD_212",
            isCheesePlay: false,
            out var intentEco,
            out string reasonEco);
        Assert.False(okEco);
        Assert.Null(intentEco);
        Assert.DoesNotContain("CT_STANDARD_212", reasonEco);
        Assert.Contains("Eco Stack", reasonEco, StringComparison.OrdinalIgnoreCase);

        bool ok131 = PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Domínio Agressivo de Meio (1-3-1)",
            "Domínio Agressivo de Meio (1-3-1)",
            "CT_STANDARD_212",
            isCheesePlay: false,
            out _,
            out string reason131);
        Assert.False(ok131);
        Assert.DoesNotContain("CT_STANDARD_212", reason131);
        Assert.Contains("1-3-1", reason131);

        bool okPassive = PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "CT_RETAKE_PASSIVE_SETUP",
            "Setup Passivo de Retake e Preservação de Utilitárias",
            "CT_RETAKE_PASSIVE_SETUP",
            isCheesePlay: false,
            out var intentPassive,
            out string reasonPassive);
        Assert.True(okPassive);
        Assert.Equal(CtTeamIntent.PASSIVE_DEFAULT, intentPassive);
        Assert.Equal("COMPATIBLE_2_1_2_PASSIVE_RETAKE", reasonPassive);

        bool okCheese = PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "CHEESE_4_STACK_B",
            "[CHEESE] Stack Tático 4 no Bomb B",
            "CHEESE_4_STACK_B",
            isCheesePlay: true,
            out _,
            out string reasonCheese);
        Assert.False(okCheese);
        Assert.Contains("CHEESE_4_STACK_B", reasonCheese);
    }

    [Fact]
    public void Tac03_FlashCoverGuard_PreservesRangeAndRejectsOpenLos()
    {
        var teammates = Array.Empty<FlashAllyStateSnapshot>();
        // 162.2u < 180u deve ser rejeitado
        bool tooClose = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
            -510f, -2260f, -176f, -370f, -2178f, -170f,
            navDistanceUnits: 200f, hasNavProvider: true, hasReliableWallOcclusion: true,
            teammates, throwerSlot: 1, CsTeam.CounterTerrorist, out string rClose);
        Assert.False(tooClose);
        Assert.Equal("FLASH_CONTEXTUAL_OUT_OF_BALLISTIC_RANGE", rClose);

        // 481.8u em [180u, 820u] deve passar
        bool inRange = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
            -820f, -2350f, -168f, -370f, -2178f, -170f,
            navDistanceUnits: 520f, hasNavProvider: true, hasReliableWallOcclusion: true,
            teammates, throwerSlot: 1, CsTeam.CounterTerrorist, out string rOk);
        Assert.True(inRange);
        Assert.Equal(string.Empty, rOk);

        // LOS aberta deve ser bloqueada
        Assert.True(UtilityLineupTaskCoordinator.IsContextualFlashThrowerExposedOpenLos(
            -668f, -1625f, -168f, -370f, -2178f, -170f,
            (_, _, _, _, _, _) => false));
        Assert.False(UtilityLineupTaskCoordinator.IsContextualFlashThrowerExposedOpenLos(
            -820f, -2350f, -168f, -370f, -2178f, -170f,
            (_, _, _, _, _, _) => true));
    }

    [Fact]
    public void Tac03_SmokeTrB_DeadlineAllowsAppsApproach_RejectsSpawn()
    {
        float deadlinePrePlant = UtilityLineupTaskCoordinator.ComputeLineupPlayDeadlineSeconds(
            CsTeam.Terrorist, "smoke", isRetake: false, isBombPlanted: false, roundTimeRemaining: 75f);
        Assert.Equal(14.5f, deadlinePrePlant);
        Assert.Equal(10.0f, UtilityLineupTaskCoordinator.ComputeLineupPlayDeadlineSeconds(
            CsTeam.CounterTerrorist, "smoke", isRetake: false, isBombPlanted: false, roundTimeRemaining: 75f));
        Assert.Equal(9.5f, UtilityLineupTaskCoordinator.ComputeLineupPlayDeadlineSeconds(
            CsTeam.Terrorist, "flashbang", isRetake: false, isBombPlanted: false, roundTimeRemaining: 75f));

        var playB = new UtilityPlayContext(
            "smoke", 45, "tr_b_market_smoke_from_apps", "mercado", ResolvedSite.B,
            -2104f, -544f, -164f,
            PlayDeadlineSeconds: deadlinePrePlant,
            RoundTimeRemaining: 75f,
            IsRetakeOnPlantedSite: false, AllowCrossSitePull: true,
            IsSectorAlreadyCovered: false, IsLineupOnCooldown: false,
            HasValidGeometricTarget: true, FlashSafetyApproved: true, FlashSafetyReason: "APPROVED_SAFE");

        // De B Apps Kitchen (~1600u nav): eta ~10.2s <= 14.5s -> VIABLE
        var appsBot = new UtilityCandidateContext(
            2, "AppsBot", CsTeam.Terrorist, true, false, true, true, false, false, true, false, "",
            -1112f, 687f, -80f, 0f, 0f, 0f, "B", false, false, false);
        var rApps = UtilityViabilityEvaluator.Evaluate(appsBot, playB, (_, _, _, _, _, _) => 1950f);
        Assert.True(rApps.IsViable);

        // De TR Spawn (~3350u nav): eta ~18.4s > 14.5s -> REJECTED
        var spawnBot = appsBot with { OriginX = 1200f, OriginY = 0f, OriginZ = -168f };
        var rSpawn = UtilityViabilityEvaluator.Evaluate(spawnBot, playB, (_, _, _, _, _, _) => 3350f);
        Assert.False(rSpawn.IsViable);
        Assert.Equal("ETA_EXCEEDS_PLAY_DEADLINE", rSpawn.ReasonCode);
    }

    [Fact]
    public void Tac03_ExecuteMolotov_WindowTargetsAndSingleCap()
    {
        var targetsB = PacingAndFallbackController.GetExecuteEnemyHoldTargets(ResolvedSite.B);
        Assert.Contains("mercado", targetsB);
        Assert.Contains("b_short_pillar", targetsB);
        Assert.Contains("b_van", targetsB);

        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("b_short_pillar", "molotov", out _, out _, out _, out _));
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("b_van", "molotov", out _, out _, out _, out _));

        Assert.True(PacingAndFallbackController.CanDispatchExecuteSupportUtility(false, 100f, -999f, false, 50f));
        Assert.False(PacingAndFallbackController.CanDispatchExecuteSupportUtility(true, 105f, 100f, false, 50f));
        Assert.False(PacingAndFallbackController.CanDispatchExecuteSupportUtility(false, 101f, 100f, false, 50f));
        Assert.False(PacingAndFallbackController.CanDispatchExecuteSupportUtility(false, 105f, 100f, true, 50f));
        Assert.False(PacingAndFallbackController.CanDispatchExecuteSupportUtility(false, 105f, 100f, false, 18f));
    }

    [Fact]
    public void Tac01_MidControl_SixConditions()
    {
        var (a, m, b, roles) = PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles(CtTeamIntent.PASSIVE_DEFAULT, 5);
        Assert.Equal((2, 1, 2), (a, m, b));
        Assert.Contains(CtRoleType.MID_CONTROL, roles);

        var flags = new PositioningV4CtFeatureFlags
        {
            PositioningV4CtFullTeamEnabled = true,
            PositioningV4CtFiveBotEnabled = true,
            PositioningV4CtRotationEnabled = true,
            PositioningV4CtShadowOnlyEnabled = false,
        };
        var bots = new List<CtFreezeBotInput>
        {
            new(1, true, true, -1640, -1910, -268),
            new(2, true, false, -1680, -1920, -268),
            new(3, true, true, -1720, -1930, -268),
            new(4, true, false, -1600, -1940, -268),
            new(5, true, false, -1660, -1960, -268),
        };
        var spots = new List<CtSpotInput>
        {
            new("a_triple_box_hold", "A", -432, -2176, -176, 35, 8.0, true),
            new("ct_retake_a_ticket_hold_ramp", "A", -1012, -2485, -168, 22, 7.0, true),
            new("mid_connector_top_hold_underpass", "Mid", -520.1, -1034.8, -168, 130.5, 11.0, true),
            new("ct_b_site_market_crossfire_1868", "B", -2080, -544, -164, 81.8, 11.6, true),
            new("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -164, 15, 9.5, true),
        };
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var plan = coord.Planner.BuildFreezeTimePlan(
            1, "de_mirage", "hash_w41_mid", bots, spots, flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.PASSIVE_DEFAULT,
            nav: NavMeshGraph.Default, enforceCertifiedActiveScope: true);
        Assert.NotNull(plan);
        var midMember = plan!.Members.First(x => x.Role == CtRoleType.MID_CONTROL);
        var bAnchor = plan.Members.First(x => x.Role == CtRoleType.B_ANCHOR);

        // 1) Sem contato / stale -> sem rotação
        var stale = new CtInformationSnapshot(100, 99999, false, false, false, false, false, false, false, false, false, "A", 5, false);
        Assert.False(PositioningV4CtFullTeamPlanner.EvaluateRotation(plan, stale, true).Allowed);

        // 2) Contato visual preempta com escrita LookAt somente se não visível nativamente
        var vis = CsBotManagerPlugin.EvaluateCtV4VisualThreatPreemption(true, false, true, true);
        Assert.True(vis.ShouldPreempt);
        Assert.False(vis.ShouldWriteLookAt);

        // 3) Pressão confirmada em A -> rotação autorizada de MID_CONTROL/FLEX mantendo âncora B
        var pressA = new CtInformationSnapshot(200, 500, true, false, true, false, true, false, false, false, false, "A", 5, false);
        var rotA = PositioningV4CtFullTeamPlanner.EvaluateRotation(plan, pressA, true);
        Assert.True(rotA.Allowed);
        Assert.Contains(midMember.Slot, rotA.RotatingSlots);
        Assert.DoesNotContain(bAnchor.Slot, rotA.RotatingSlots);

        // 4) Pressão sem site confirmado -> não abandona
        var noSite = pressA with { SuspectedSite = "Mid" };
        Assert.False(PositioningV4CtFullTeamPlanner.EvaluateRotation(plan, noSite, true).Allowed);

        // 5) Reposicionamento degradado preserva âncora vivo e não infla MemberLosses
        Assert.True(coord.TryCommitFreezePlan(plan, 10));
        int lossesBefore = coord.Telemetry?.MemberLosses ?? 0;
        Assert.True(coord.ReleaseSlotsForAuthorizedRotation(rotA.RotatingSlots, 200, "A", rotA.Reason));
        Assert.Equal(lossesBefore, coord.Telemetry?.MemberLosses ?? 0);
        Assert.False(coord.IsSlotControlledByCtV4(midMember.Slot));
        Assert.True(coord.IsSlotControlledByCtV4(bAnchor.Slot));
    }

    [Fact]
    public void Tac04_SplitB_UnstuckDefersBombTransit_PreservesHold_AndClampsTrigger()
    {
        Assert.True(BotLocomotionDriver.ShouldDeferBombTransitForActiveUnstuck(isHoldingObjective: false, currentTime: 10.0f, unstuckActiveUntil: 10.3f));
        Assert.False(BotLocomotionDriver.ShouldDeferBombTransitForActiveUnstuck(isHoldingObjective: true, currentTime: 10.0f, unstuckActiveUntil: 10.3f));
        Assert.False(BotLocomotionDriver.ShouldDeferBombTransitForActiveUnstuck(isHoldingObjective: false, currentTime: 10.5f, unstuckActiveUntil: 10.3f));

        // Ponto fora do trigger B (-1750, 350) projetado para dentro de [-2150..-1900, 150..420] com margem 24u
        bool clamped = BotLocomotionDriver.ClampPlantTargetIntoTriggerBounds(
            -1750f, 350f, -2150f, 150f, -1900f, 420f, 24f, out float ox, out float oy);
        Assert.True(clamped);
        Assert.Equal(-1924f, ox, precision: 1);
        Assert.Equal(350f, oy, precision: 1);

        // Ponto já dentro permanece intacto
        bool notClamped = BotLocomotionDriver.ClampPlantTargetIntoTriggerBounds(
            -2020f, 260f, -2150f, 150f, -1900f, 420f, 24f, out float ix, out float iy);
        Assert.False(notClamped);
        Assert.Equal(-2020f, ix, precision: 1);
        Assert.Equal(260f, iy, precision: 1);
    }

    [Fact]
    public void Mov01_JsonlSessionRotation_TwoConsecutiveSessions_ZeroBomZeroLoss()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_w41_rot_{Guid.NewGuid():N}");
        try
        {
            string tr1, tr2, ct1, ct2, cte1, cte2;
            using (var l1 = new PositioningV4TelemetryLogger(tmpDir, "sess_a"))
            using (var c1 = new PositioningV4CtTelemetryLogger(tmpDir, "sess_a"))
            {
                tr1 = l1.TraceFilePath; ct1 = c1.TraceFilePath; cte1 = c1.EventsFilePath;
                for (int i = 0; i < 20; i++)
                {
                    l1.RecordTickTrace(new { seq = i, s = "a" });
                    c1.TryEnqueueTickTrace(new { seq = i, s = "a" });
                }
                c1.RecordEvent("EV_A", 1, 100, new { ok = true });
                l1.PersistSummary(0, 0);
                c1.PersistSummary(0, 0, 0, 0);
                Assert.Equal(20, l1.TickTraceRecordsWritten);
                Assert.Equal(20, c1.TraceRecordsWritten);
                Assert.Equal(1, c1.EventsWritten);
                Assert.Equal(0, l1.TraceOverflowCount + c1.TraceOverflowCount);
                Assert.Equal(0, l1.TraceWriteErrors + c1.TraceWriteErrors);
            }
            using (var l2 = new PositioningV4TelemetryLogger(tmpDir, "sess_b"))
            using (var c2 = new PositioningV4CtTelemetryLogger(tmpDir, "sess_b"))
            {
                tr2 = l2.TraceFilePath; ct2 = c2.TraceFilePath; cte2 = c2.EventsFilePath;
                for (int i = 0; i < 15; i++)
                {
                    l2.RecordTickTrace(new { seq = i, s = "b" });
                    c2.TryEnqueueTickTrace(new { seq = i, s = "b" });
                }
                c2.RecordEvent("EV_B", 2, 200, new { ok = true });
                l2.PersistSummary(0, 0);
                c2.PersistSummary(0, 0, 0, 0);
                Assert.Equal(15, l2.TickTraceRecordsWritten);
                Assert.Equal(15, c2.TraceRecordsWritten);
                Assert.Equal(1, c2.EventsWritten);
            }

            Assert.NotEqual(tr1, tr2);
            Assert.NotEqual(ct1, ct2);
            Assert.NotEqual(cte1, cte2);
            foreach (var (fp, expectedLines) in new[] { (tr1, 20), (tr2, 15), (ct1, 20), (ct2, 15), (cte1, 1), (cte2, 1) })
            {
                Assert.True(File.Exists(fp));
                byte[] bytes = File.ReadAllBytes(fp);
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
                var lines = File.ReadAllLines(fp).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
                Assert.Equal(expectedLines, lines.Length);
                foreach (var ln in lines)
                {
                    using var doc = JsonDocument.Parse(ln);
                    Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
                }
            }
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void CtDefense_KinematicClustering_PreservesSinglePlayerSteps_DetectsMultiSource()
    {
        var p = new PerceptionAndIntelService();
        p.ResetForRound(1);
        var listeners = new List<(int, CsTeam, GroundOrigin)>
        {
            (1, CsTeam.CounterTerrorist, new GroundOrigin(-500f, -2000f, -168f)),
            (2, CsTeam.CounterTerrorist, new GroundOrigin(-300f, -1950f, -168f)),
        };
        var dict = listeners.ToDictionary(x => x.Item1, x => x.Item3);

        // 2 fontes fisicamente separadas por 600u com dt=0.8s (maxSingleReach = 165 + 200 = 365u < 600u) -> 2 clusters!
        p.RecordSoundForEligibleListeners(10, CsTeam.Terrorist, new GroundOrigin(0f, -1650f, -168f), "caverna", AudioCueKind.Footstep, 1200f, 10.0f, listeners);
        p.RecordSoundForEligibleListeners(11, CsTeam.Terrorist, new GroundOrigin(600f, -1650f, -168f), "caverna", AudioCueKind.GrenadeDetonation, 1200f, 10.8f, listeners);

        var assess = p.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, "caverna", "A", dict, 11.0f, hasOtherSitePressureRecent: false);
        Assert.Equal(2, assess.EstimatedDistinctSources);
        Assert.True(assess.HasUtilitySound);
        Assert.Equal(AudioPressureLevel.ProbablePressure, assess.PressureLevel);
    }

    [Fact]
    public void AntiFlashSmoothTurn_ConvergesInMultipleTicksWithoutInstantSnap()
    {
        float pitch = 0f;
        float yaw = 0f;
        const float targetPitch = -16f;
        const float targetYaw = 180f;

        var (p1, y1) = MovementArbitrator.ComputeSmoothAntiFlashStepAngles(pitch, yaw, targetPitch, targetYaw, 8.0f);
        Assert.InRange(MathF.Abs(y1 - yaw), 7.9f, 8.01f);
        Assert.InRange(y1, -180f, 180f);
        Assert.InRange(MathF.Abs(p1 - pitch), 7.9f, 8.01f);

        pitch = p1;
        yaw = y1;
        int ticks = 1;
        for (; ticks < 30; ticks++)
        {
            float err = MathF.Abs(targetYaw - yaw);
            while (err > 180f) err = MathF.Abs(err - 360f);
            if (err <= 0.1f && MathF.Abs(targetPitch - pitch) <= 0.1f) break;
            (pitch, yaw) = MovementArbitrator.ComputeSmoothAntiFlashStepAngles(pitch, yaw, targetPitch, targetYaw, 8.0f);
            Assert.InRange(yaw, -180f, 180f);
        }

        Assert.InRange(ticks, 2, 25);
        Assert.True(MathF.Abs(targetPitch - pitch) <= 0.1f);

        // Wrap-around ±180° pelo caminho mais curto
        var (_, wrapPos) = MovementArbitrator.ComputeSmoothAntiFlashStepAngles(0f, 175f, 0f, -175f, 8.0f);
        Assert.InRange(wrapPos, -180f, 180f);
        Assert.Equal(-177f, wrapPos, precision: 2);
        var (_, wrapNeg) = MovementArbitrator.ComputeSmoothAntiFlashStepAngles(0f, -179f, 0f, 179f, 8.0f);
        Assert.Equal(179f, wrapNeg, precision: 2);

        // Segurança contra NaN / ±Infinity sem loop infinito ou ArithmeticException
        var nanOut = MovementArbitrator.ComputeSmoothAntiFlashStepAngles(0f, 10f, float.NaN, float.PositiveInfinity, 8.0f);
        Assert.True(float.IsFinite(nanOut.NextPitch) && float.IsFinite(nanOut.NextYaw));
        var infOut = MovementArbitrator.ComputeSmoothAntiFlashStepAngles(float.NegativeInfinity, float.PositiveInfinity, 0f, 90f, 8.0f);
        Assert.True(float.IsFinite(infOut.NextPitch) && float.IsFinite(infOut.NextYaw));
    }
}
