using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.Domain;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Tactics;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class CtDefensiveDisciplineTests
{
    private static PositioningV4CtFeatureFlags ActiveCtFlags(bool rotationEnabled = true) => new()
    {
        PositioningV4CtFullTeamEnabled = true,
        PositioningV4CtFiveBotEnabled = true,
        PositioningV4CtRotationEnabled = rotationEnabled,
        PositioningV4CtShadowOnlyEnabled = false,
    };

    private static List<CtFreezeBotInput> FiveCtBots() => new()
    {
        new(1, true, true, -1640, -1910, -268),
        new(2, true, false, -1680, -1920, -268),
        new(3, true, true, -1720, -1930, -268),
        new(4, true, false, -1600, -1940, -268),
        new(5, true, false, -1660, -1960, -268),
    };

    private static List<CtSpotInput> ActiveFiveSpots() => new()
    {
        new("a_triple_box_hold", "A", -432, -2176, -176, 35, 8.0, true),
        new("ct_retake_a_ticket_hold_ramp", "A", -1012, -2485, -168, 22, 7.0, true),
        new("mid_connector_top_hold_underpass", "Mid", -520.1, -1034.8, -168, 130.5, 11.0, true),
        new("ct_b_site_market_crossfire_1868", "B", -2080, -544, -164, 81.8, 11.6, true),
        new("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -164, 15, 9.5, true),
    };

    [Fact]
    public void C1_ArrivalWithoutContact_AndWatchLookPointCalculation()
    {
        var (lx, ly, lz) = MovementArbitrator.ComputeWatchLookPoint(-520.1f, -1034.8f, -168.0f, 130.5f, 0f, 400f);
        Assert.True(float.IsFinite(lx) && float.IsFinite(ly) && float.IsFinite(lz));
        float dist2D = MathF.Sqrt((lx - (-520.1f)) * (lx - (-520.1f)) + (ly - (-1034.8f)) * (ly - (-1034.8f)));
        Assert.InRange(dist2D, 399.0f, 401.0f);
        Assert.Equal(-168.0f + 64.0f, lz, precision: 2);
        float actualYaw = MathF.Atan2(ly - (-1034.8f), lx - (-520.1f)) * (180.0f / MathF.PI);
        Assert.InRange(actualYaw, 130.0f, 131.0f);

        var rec = CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            HasOrder: true, ArrivedPhysically: true, MinDist2D: 45f, FinalDist2D: 45f,
            ArrivalTimeS: 8.2f, HoldTimeS: 0.2f, FacingYawErrorDeg: 35f, ReturnedAfterCombat: false,
            CausingEvent: "FREEZE_END", Decision: "OPENING_DEPLOYMENT", Authority: "V4_CT",
            OriginalOrder: "a_triple_box_hold", SuccessorDestination: "", PhysicalResult: "ARRIVED",
            HasJustifiedExit: false, IsRotation: false, IsCombatInterruption: false, IsReposition: false));
        Assert.Equal(CtDisciplineBehaviorClass.TACTIC_FOLLOWED, rec.BehaviorClass);
    }

    [Fact]
    public void C2_DefensiveHold_SustainedOrientationAndClassifierValidHold()
    {
        var rec = CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            HasOrder: true, ArrivedPhysically: true, MinDist2D: 68f, FinalDist2D: 70f,
            ArrivalTimeS: 12.1f, HoldTimeS: 1.25f, FacingYawErrorDeg: 11.4f, ReturnedAfterCombat: false,
            CausingEvent: "DEFENSIVE_HOLD", Decision: "HOLD_SECTOR", Authority: "V4_CT",
            OriginalOrder: "mid_connector_top_hold_underpass", SuccessorDestination: "", PhysicalResult: "HELD",
            HasJustifiedExit: false, IsRotation: false, IsCombatInterruption: false, IsReposition: false));
        Assert.Equal(CtDisciplineBehaviorClass.VALID_HOLD, rec.BehaviorClass);

        // Posicao proxima taticamente valida (<= 140u) com facing e hold sustentados
        var nearby = CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            HasOrder: true, ArrivedPhysically: true, MinDist2D: 115f, FinalDist2D: 118f,
            ArrivalTimeS: 9.0f, HoldTimeS: 1.0f, FacingYawErrorDeg: 18.0f, ReturnedAfterCombat: false,
            CausingEvent: "DEFENSIVE_HOLD", Decision: "HOLD_NEARBY", Authority: "V4_CT",
            OriginalOrder: "ct_b_site_market_crossfire_1868", SuccessorDestination: "", PhysicalResult: "HELD_NEARBY",
            HasJustifiedExit: false, IsRotation: false, IsCombatInterruption: false, IsReposition: false));
        Assert.Equal(CtDisciplineBehaviorClass.VALID_HOLD, nearby.BehaviorClass);
    }

    [Fact]
    public void C3_IsolatedContact_DoesNotAuthorizeRotation()
    {
        var assessment = new SectorAudioPressureAssessment(
            "a_ramp", "A", CueCount: 1, EstimatedDistinctSources: 1,
            ClosestAudibleDistance: 900f, HasUtilitySound: false, HasVisualContact: false,
            Confidence: 0.25f, PressureLevel: AudioPressureLevel.IsolatedStep, Reason: "SingleStep");
        var dec = CtDefensiveContainmentEvaluator.Evaluate(
            assessment, isEnemyVisibleNow: false, secondsSinceLastVisualThreat: -1f,
            defenderHasGrenadeEquipped: false, hasCoveringAllyNearby: true,
            isBombPlanted: false, isRetakePassiveSetup: false, hasActiveUtilityInSector: false);
        Assert.Equal(CtContainmentAction.PreserveKeepWeapon, dec.Action);
        Assert.False(dec.AllowMidSupportRotate);
        Assert.False(dec.ShouldThrowUtility);
        Assert.True(dec.LockOppositeSiteAnchor);

        Assert.False(CtDefenseController.EvaluateExclusivePressureSite(
            AlertLevel.Level0_Default, now: 20f, lastPressureTimeA: 19f, lastPressureTimeB: -100f, out _, out _));
    }

    [Fact]
    public void C4_ConfirmedRush_AuthorizesReinforcementKeepingOppositeAnchor()
    {
        Assert.True(CtDefenseController.EvaluateExclusivePressureSite(
            AlertLevel.Level1_PressureNoBomb, now: 20f, lastPressureTimeA: 18f, lastPressureTimeB: -100f,
            out string site, out float age));
        Assert.Equal("A", site);
        Assert.Equal(2.0f, age, precision: 2);

        var flags = ActiveCtFlags(rotationEnabled: true);
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var plan = coord.Planner.BuildFreezeTimePlan(
            1, "de_mirage", "b3_c4", FiveCtBots(), ActiveFiveSpots(), flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
            nav: NavMeshGraph.Default, enforceCertifiedActiveScope: true)!;
        Assert.True(coord.TryCommitFreezePlan(plan, 100));

        var info = new CtInformationSnapshot(
            200, age * 1000.0, true, false, true, false, true, false, false, false, false, "A", 5, false);
        var rot = PositioningV4CtFullTeamPlanner.EvaluateRotation(plan, info, true);
        Assert.True(rot.Allowed);
        Assert.NotEmpty(rot.RotatingSlots);
        Assert.True(coord.ReleaseSlotsForAuthorizedRotation(rot.RotatingSlots, 200, "A", rot.Reason));
        Assert.Equal(0, coord.Telemetry?.MemberLosses ?? 0);
        Assert.False(coord.IsDegraded);

        var bAnchor = plan.Members.First(m => m.Role == CtRoleType.B_ANCHOR);
        Assert.True(coord.IsSlotControlledByCtV4(bAnchor.Slot));
    }

    [Fact]
    public void C5_FakeAttack_DelayedCrossSitePressureBlocksRotation()
    {
        // A@10s e B@16s avaliados em t=17s (6s de diferenca > 5s, mas AMBAS <= 12s!) -> DEVE bloquear!
        Assert.False(CtDefenseController.EvaluateExclusivePressureSite(
            AlertLevel.Level1_PressureNoBomb, now: 17f, lastPressureTimeA: 10f, lastPressureTimeB: 16f,
            out _, out _));

        // Mesmo quando B chega aos 18s (diferenca 8s) -> ainda bloqueado ate A expirar (> 12s)
        Assert.False(CtDefenseController.EvaluateExclusivePressureSite(
            AlertLevel.Level1_PressureNoBomb, now: 18f, lastPressureTimeA: 10f, lastPressureTimeB: 18f,
            out _, out _));

        // Quando A ja expirou (10s vs 24s -> ageA=14s > 12s) -> apenas B ativa!
        Assert.True(CtDefenseController.EvaluateExclusivePressureSite(
            AlertLevel.Level1_PressureNoBomb, now: 24f, lastPressureTimeA: 10f, lastPressureTimeB: 23f,
            out string site, out _));
        Assert.Equal("B", site);
    }

    [Fact]
    public void C6_AllyDeathRedistribution_PreservesAnchorAndSingleDefenderSite()
    {
        // Morte no Mid com 1 defensor em A e 2 em B -> doador obrigatoriamente de B (nunca desguarnece A!)
        int donor = CtDefenseController.SelectMidCoverDonorSlot(new[]
        {
            (1, "A", false, true),
            (2, "B", true, true),
            (3, "B", false, false),
        });
        Assert.Equal(3, donor);

        // Se ambos A e B tiverem apenas 1 defensor vivo -> nao desguarnece nenhum bombsite (-1)
        int none = CtDefenseController.SelectMidCoverDonorSlot(new[]
        {
            (1, "A", false, true),
            (2, "B", false, true),
        });
        Assert.Equal(-1, none);

        // Efeito domino no site oposto com 2 defensores -> escolhe rotator desbloqueado, preserva anchor
        int domino = CtDefenseController.SelectDominoRotatorSlot(new[]
        {
            (10, true, true),
            (11, false, false),
        });
        Assert.Equal(11, domino);
        Assert.Equal(-1, CtDefenseController.SelectDominoRotatorSlot(new[] { (10, false, false) }));

        // Colapso total de A pre-plant -> mantem 1 ancora em B; pos-plant -> libera todos pro retake
        Assert.True(CtDefenseController.ShouldKeepOppositeAnchorOnSiteCollapse(isBombPlanted: false, aliveCtCount: 3, oppositeSiteAliveCount: 2));
        Assert.False(CtDefenseController.ShouldKeepOppositeAnchorOnSiteCollapse(isBombPlanted: true, aliveCtCount: 3, oppositeSiteAliveCount: 2));
        Assert.False(CtDefenseController.ShouldKeepOppositeAnchorOnSiteCollapse(isBombPlanted: false, aliveCtCount: 1, oppositeSiteAliveCount: 1));
    }

    [Fact]
    public void C7_CombatPreemption_DoesNotCancelOtherFourCts_AndReturnsAfterCombat()
    {
        var flags = ActiveCtFlags(rotationEnabled: true);
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var plan = coord.Planner.BuildFreezeTimePlan(
            1, "de_mirage", "b3_c7", FiveCtBots(), ActiveFiveSpots(), flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
            nav: NavMeshGraph.Default, enforceCertifiedActiveScope: true)!;
        Assert.True(coord.TryCommitFreezePlan(plan, 100));

        // Combate do A_ANCHOR (se fosse HandleConfirmedMemberLoss, derrubaria o time inteiro por site A descoberto se os 2 de A saissem!)
        var aMembers = plan.Members.Where(m => m.TargetSector == "A").ToList();
        var cmd1 = coord.EvaluateBotTick(aMembers[0].Slot, 150, -500, -2100, -176, "weapon_m4a1_silencer", true, enemyVisible: true, tookDamage: false, isBombPlanted: false);
        Assert.False(cmd1.V4Controlling);
        Assert.Equal("ENEMY_VISIBLE_INTERRUPTION", cmd1.Reason);
        Assert.Equal(4, coord.ActiveLeaseCount);
        Assert.Equal(1, coord.CombatPreemptedCount);
        Assert.Equal(0, coord.TombstonedMemberCount);
        Assert.Equal(0, coord.Telemetry?.MemberLosses ?? 0);
        Assert.False(coord.IsDegraded);

        // Mesmo se o 2o defensor de A tambem entrar em duelo vivo, os outros 3 CTs (Mid + 2 B) seguem ativos sem DEGRADED_COVERAGE_UNSAFE!
        var cmd2 = coord.EvaluateBotTick(aMembers[1].Slot, 155, -1000, -2450, -168, "weapon_m4a1_silencer", true, enemyVisible: false, tookDamage: true, isBombPlanted: false);
        Assert.False(cmd2.V4Controlling);
        Assert.Equal("DAMAGE_INTERRUPTION", cmd2.Reason);
        Assert.Equal(3, coord.ActiveLeaseCount);
        Assert.Equal(2, coord.CombatPreemptedCount);
        Assert.Equal(0, coord.Telemetry?.MemberLosses ?? 0);
        Assert.True(coord.IsActive);

        // Retorno pos-combate via BotLocomotionDriver
        Assert.False(BotLocomotionDriver.ShouldReturnCtToAssignedDefensiveSpot(
            isCt: true, isBombPlanted: false, isV4Controlled: false, isUtilityTaskActive: false,
            isEnemyVisible: false, recentCombatDamage: false, secondsSinceCombatClear: 1.0f,
            hasActiveNavState: false, isHoldingAssignedSpot: false, distToAssignedSpot2D: 300f));
        Assert.True(BotLocomotionDriver.ShouldReturnCtToAssignedDefensiveSpot(
            isCt: true, isBombPlanted: false, isV4Controlled: false, isUtilityTaskActive: false,
            isEnemyVisible: false, recentCombatDamage: false, secondsSinceCombatClear: 2.5f,
            hasActiveNavState: false, isHoldingAssignedSpot: false, distToAssignedSpot2D: 300f));
        Assert.False(BotLocomotionDriver.ShouldReturnCtToAssignedDefensiveSpot(
            isCt: true, isBombPlanted: true, isV4Controlled: false, isUtilityTaskActive: false,
            isEnemyVisible: false, recentCombatDamage: false, secondsSinceCombatClear: 5.0f,
            hasActiveNavState: false, isHoldingAssignedSpot: false, distToAssignedSpot2D: 300f));

        coord.OnRoundEndOrUnload(200, "ROUND_END_CLEANUP");
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.CombatPreemptedCount);
    }

    [Fact]
    public void C8_AuthorizedRotation_LiveAnchorGuardAndMultiMapReinforceSpot()
    {
        var flags = ActiveCtFlags(rotationEnabled: true);
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var plan = coord.Planner.BuildFreezeTimePlan(
            1, "de_mirage", "b3_c8", FiveCtBots(), ActiveFiveSpots(), flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
            nav: NavMeshGraph.Default, enforceCertifiedActiveScope: true)!;
        Assert.True(coord.TryCommitFreezePlan(plan, 100));

        var bMembers = plan.Members.Where(m => m.TargetSector == "B").ToList();
        Assert.True(coord.ReleaseMemberForCombatPreemption(bMembers[0].Slot, 110, "ENEMY_VISIBLE_INTERRUPTION"));
        // Nao pode rotacionar o unico defensor vivo de B para A!
        Assert.False(coord.ReleaseSlotsForAuthorizedRotation(new[] { bMembers[1].Slot }, 120, "A", "TRY_ABANDON_B"));
        Assert.True(coord.IsSlotControlledByCtV4(bMembers[1].Slot));

        // Multi-mapa: ResolveReinforceSpotForSite usa o perfil carregado sem depender de IDs de Mirage
        var mgr = new MapProfileManager();
        mgr.SetSpotsForTesting(new List<TacticalSpot>
        {
            new() { Id = "generic_a_hold", Sector = "Bombsite A", Side = "CT", Usage = SpotUsage.Hold, IsOffAngle = false, X = 100, Y = 200, Z = 0 },
            new() { Id = "generic_b_off", Sector = "Bombsite B", Side = "CT", Usage = SpotUsage.Hold, IsOffAngle = true, X = 300, Y = 400, Z = 0 },
            new() { Id = "generic_b_retake", Sector = "Bombsite B", Side = "CT", Usage = SpotUsage.Retake, IsOffAngle = false, X = 350, Y = 450, Z = 0 },
        });
        Assert.Equal("generic_a_hold", CtDefenseController.ResolveReinforceSpotForSite(mgr, "A")?.Id);
        Assert.Equal("generic_b_retake", CtDefenseController.ResolveReinforceSpotForSite(mgr, "B")?.Id);
    }

    [Fact]
    public void C9_SimultaneousPressureAB_BlocksExclusivePressureAndHoldsAll()
    {
        Assert.False(CtDefenseController.EvaluateExclusivePressureSite(
            AlertLevel.Level1_PressureNoBomb, now: 12f, lastPressureTimeA: 10f, lastPressureTimeB: 11.5f,
            out _, out _));

        var fakeAssess = new SectorAudioPressureAssessment(
            "b_apartments", "B", CueCount: 3, EstimatedDistinctSources: 2,
            ClosestAudibleDistance: 800f, HasUtilitySound: true, HasVisualContact: false,
            Confidence: 0.65f, PressureLevel: AudioPressureLevel.SuspectedFake, Reason: "CrossSite");
        var dec = CtDefensiveContainmentEvaluator.Evaluate(
            fakeAssess, isEnemyVisibleNow: false, secondsSinceLastVisualThreat: -1f,
            defenderHasGrenadeEquipped: false, hasCoveringAllyNearby: true,
            isBombPlanted: false, isRetakePassiveSetup: false, hasActiveUtilityInSector: false);
        Assert.Equal(CtContainmentAction.AntiFakeHoldAll, dec.Action);
        Assert.False(dec.AllowMidSupportRotate);
        Assert.True(dec.LockOppositeSiteAnchor);
    }

    [Fact]
    public void C10_PlantAndRetake_SymmetricalCancelAndSaveThreshold()
    {
        var flags = ActiveCtFlags(rotationEnabled: true);
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var plan = coord.Planner.BuildFreezeTimePlan(
            1, "de_mirage", "b3_c10", FiveCtBots(), ActiveFiveSpots(), flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
            nav: NavMeshGraph.Default, enforceCertifiedActiveScope: true)!;
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        coord.CancelAndRestoreUtilityAi("BOMB_PLANTED", 140);
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.ActiveWeaponOwnerCount);
        Assert.Equal(0, coord.ActiveSafeTimeOwnerCount);

        Assert.False(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 3, aliveTrs: 4));
        Assert.False(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 2, aliveTrs: 3));
        Assert.True(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 2, aliveTrs: 4));
        Assert.True(MidRoundAdapter.ShouldCtSavePostPlant(aliveCts: 1, aliveTrs: 3));
    }

    [Fact]
    public void C11_LostOrExpiredOrder_RecoversToAssignedSpot_AndZeroOrphanLeases()
    {
        Assert.True(BotLocomotionDriver.ShouldReturnCtToAssignedDefensiveSpot(
            isCt: true, isBombPlanted: false, isV4Controlled: false, isUtilityTaskActive: false,
            isEnemyVisible: false, recentCombatDamage: false, secondsSinceCombatClear: 10.0f,
            hasActiveNavState: false, isHoldingAssignedSpot: false, distToAssignedSpot2D: 40f));
        Assert.True(BotLocomotionDriver.ShouldReturnCtToAssignedDefensiveSpot(
            isCt: true, isBombPlanted: false, isV4Controlled: false, isUtilityTaskActive: false,
            isEnemyVisible: false, recentCombatDamage: false, secondsSinceCombatClear: 10.0f,
            hasActiveNavState: true, isHoldingAssignedSpot: false, distToAssignedSpot2D: 250f));
        Assert.False(BotLocomotionDriver.ShouldReturnCtToAssignedDefensiveSpot(
            isCt: true, isBombPlanted: false, isV4Controlled: true, isUtilityTaskActive: false,
            isEnemyVisible: false, recentCombatDamage: false, secondsSinceCombatClear: 10.0f,
            hasActiveNavState: false, isHoldingAssignedSpot: false, distToAssignedSpot2D: 250f));
    }

    [Fact]
    public void C12_MidControlAndWindowControl_RolesCompatibilityAndFacing()
    {
        var std = PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles(CtTeamIntent.STANDARD_2A_1MID_2B, 5);
        Assert.Equal((2, 1, 2), (std.A, std.Mid, std.B));
        Assert.Contains(CtRoleType.WINDOW_CONTROL, std.Roles);
        Assert.Contains(CtRoleType.CONNECTOR_ROTATOR, std.Roles);
        Assert.Contains(CtRoleType.FLEX_ROTATOR, std.Roles);

        var pass = PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles(CtTeamIntent.PASSIVE_DEFAULT, 5);
        Assert.Equal((2, 1, 2), (pass.A, pass.Mid, pass.B));
        Assert.Contains(CtRoleType.MID_CONTROL, pass.Roles);

        Assert.True(PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Defesa 2-1-2 Padrão", "Defesa 2-1-2 Padrão Equilibrada", "CT_STANDARD_2_1_2_BALANCED", false, out var intentStd, out _));
        Assert.Equal(CtTeamIntent.STANDARD_2A_1MID_2B, intentStd);

        Assert.False(PositioningV4CtFullTeamPlanner.EvaluateIglCtPlanCompatibilityForV4(
            "Gamble Eco Stack B", "Gamble Eco Stack B (Emboscada Tapete)", "CT_ECO_STACK_GAMBLE_B", false, out _, out _));
    }

    [Fact]
    public void C13_BAnchorAndComplementaryCoverage_DistinctAccessesAndRetention()
    {
        var spotMarket = new TacticalSpot { Id = "ct_b_site_market_crossfire_1868", Sector = "Bombsite B", X = -2080, Y = -544, Z = -164, Yaw = 81.8f };
        var spotKitchen = new TacticalSpot { Id = "ct_retake_b_kitchen_entry", Sector = "Bombsite B", X = -1579.2f, Y = -722.6f, Z = -164, Yaw = 160.0f };
        var spotDup = new TacticalSpot { Id = "ct_b_dup_market", Sector = "Bombsite B", X = -2040, Y = -560, Z = -164, Yaw = 82.0f };
        var scoreGood = ComplementaryCoverageScorer.ScorePairContextual(
            spotMarket, spotKitchen, new ComplementaryCoverageContext("B", new[] { "Apps", "Market" }));
        var scoreBad = ComplementaryCoverageScorer.ScorePairContextual(
            spotMarket, spotDup, new ComplementaryCoverageContext("B", new[] { "Apps", "Market" }));
        Assert.True(scoreGood.TotalScore > scoreBad.TotalScore);
    }

    [Fact]
    public void DisciplineClassifier_AllNineClasses_AndFrozenBudgetsIntact()
    {
        Assert.Equal(CtDisciplineBehaviorClass.INSUFFICIENT_EVIDENCE, CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            false, false, float.NaN, float.NaN, null, 0f, null, false, "", "", "", "", "", "", false, false, false, false)).BehaviorClass);
        Assert.Equal(CtDisciplineBehaviorClass.RETURNED_TO_POSITION, CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            true, true, 50f, 52f, 4f, 1f, 8f, true, "COMBAT_CLEARED", "RETURN", "LocomotionDriver", "s1", "s1", "RETURNED", true, false, false, false)).BehaviorClass);
        Assert.Equal(CtDisciplineBehaviorClass.COMBAT_INTERRUPTION, CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            true, false, 300f, 300f, null, 0f, 40f, false, "ENEMY_VISIBLE", "PREEMPT", "V4_CT", "s1", "UtilityAI", "DUEL", true, false, true, false)).BehaviorClass);
        Assert.Equal(CtDisciplineBehaviorClass.JUSTIFIED_ROTATION, CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            true, false, 400f, 600f, null, 0f, 20f, false, "CONFIRMED_PRESSURE_A", "ROTATE_A", "V4_CT", "mid", "A", "ROTATED", true, true, false, false)).BehaviorClass);
        Assert.Equal(CtDisciplineBehaviorClass.AUTHORIZED_REPOSITION, CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            true, true, 40f, 200f, 5f, 0.5f, 15f, false, "BOMB_PLANTED", "RETAKE", "CtDefense", "B", "A", "MOVED", true, false, false, true)).BehaviorClass);
        Assert.Equal(CtDisciplineBehaviorClass.UNJUSTIFIED_ABANDONMENT, CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            true, true, 40f, 320f, 6f, 0.2f, 80f, false, "NONE", "NONE", "NONE", "B", "", "LEFT", false, false, false, false)).BehaviorClass);
        Assert.Equal(CtDisciplineBehaviorClass.FAILED_TO_REACH, CtDisciplineClassifier.Classify(new CtDisciplineObservation(
            true, false, 420f, 420f, null, 0f, 90f, false, "TIMEOUT", "NONE", "V4_CT", "mid", "", "STUCK", false, false, false, false)).BehaviorClass);

        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
        Assert.Equal(38, PositioningV4StuckAndRecoveryController.MaxBodyBlockYieldTicks);
        Assert.Equal(64, PositioningV4StuckAndRecoveryController.StuckContinuousTicksThreshold);
    }

    [Fact]
    public void ReviewFixes_LastCompletedSlots_ExcludesRotatedAndCombatPreempted_AndRotationEmitsHandoff()
    {
        var flags = ActiveCtFlags(rotationEnabled: true);
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var plan = coord.Planner.BuildFreezeTimePlan(
            1, "de_mirage", "b3_rev", FiveCtBots(), ActiveFiveSpots(), flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
            nav: null, enforceCertifiedActiveScope: false)!;
        Assert.True(coord.TryCommitFreezePlan(plan, 100));

        var aMembers = plan.Members.Where(m => m.TargetSector == "A").ToList();
        var midMember = plan.Members.First(m => m.TargetSector == "Mid");
        var bMembers = plan.Members.Where(m => m.TargetSector == "B").ToList();

        // 1 membro entra em combate (preemptado)
        Assert.True(coord.ReleaseMemberForCombatPreemption(aMembers[0].Slot, 120, "ENEMY_VISIBLE_INTERRUPTION"));

        // Os outros 3 (aMembers[1] + 2 B) progridem pelo waypoint intermediario e chegam ao spot final (handoff individual)
        foreach (var m in new[] { aMembers[1], bMembers[0], bMembers[1] })
        {
            var wp0 = m.CertifiedRoute!.Waypoints[0];
            coord.EvaluateBotTick(m.Slot, 140, wp0.X, wp0.Y, wp0.Z, "weapon_m4a1_silencer", true, false, false, false);
            var cmd = coord.EvaluateBotTick(m.Slot, 150, m.TargetX, m.TargetY, m.TargetZ, "weapon_m4a1_silencer", true, false, false, false);
            Assert.True(cmd.V4Controlling);
            Assert.True(cmd.HoldStop);
        }

        // Ainda falta midMember -> nao completou ainda
        Assert.Equal(4, coord.ActiveLeaseCount);
        // Rotacao autorizada libera midMember -> DEVE disparar _teamHandoffEmitted imediatamente para os 3 restantes!
        Assert.True(coord.ReleaseSlotsForAuthorizedRotation(new[] { midMember.Slot }, 160, "A", "CONFIRMED_PRESSURE_A"));
        Assert.Equal(3, coord.ActiveLeaseCount);

        // Apos 64 ticks de dwell no hold, conclui e LastCompletedSlots contem APENAS os 3 que finalizaram no V4 CT
        var done = coord.EvaluateBotTick(bMembers[0].Slot, 220, bMembers[0].TargetX, bMembers[0].TargetY, bMembers[0].TargetZ, "weapon_m4a1_silencer", true, false, false, false);
        Assert.Equal(CtExecutionPhase.PLAN_COMPLETED, done.Phase);
        Assert.Equal(3, coord.LastCompletedSlots.Count);
        Assert.DoesNotContain(aMembers[0].Slot, coord.LastCompletedSlots);
        Assert.DoesNotContain(midMember.Slot, coord.LastCompletedSlots);
        Assert.Contains(aMembers[1].Slot, coord.LastCompletedSlots);
        Assert.Contains(bMembers[0].Slot, coord.LastCompletedSlots);
        Assert.Contains(bMembers[1].Slot, coord.LastCompletedSlots);
    }

    [Fact]
    public void ReviewFixes_EvaluateExclusivePressureSite_RespectsCustomAntiFakeWindow_AndDistinctReinforceSpots()
    {
        // Com antiFakeWindowSeconds = 8.0, diferenca de 6s bloqueia mesmo se ambos tiverem idade distinta
        Assert.False(CtDefenseController.EvaluateExclusivePressureSite(
            AlertLevel.Level1_PressureNoBomb, now: 25f, lastPressureTimeA: 11f, lastPressureTimeB: 17f,
            out _, out _, maxAgeSeconds: 12.0f, antiFakeWindowSeconds: 8.0f));

        // ResolveReinforceSpotForSite escolhe spots distintos quando excludedSpotIds e informado
        var mgr = new MapProfileManager();
        mgr.SetSpotsForTesting(new List<TacticalSpot>
        {
            new() { Id = "g_a_1", Sector = "Bombsite A", Side = "CT", Usage = SpotUsage.Hold, IsOffAngle = false, X = 100, Y = 200, Z = 0 },
            new() { Id = "g_a_2", Sector = "Bombsite A", Side = "CT", Usage = SpotUsage.Retake, IsOffAngle = false, X = 150, Y = 250, Z = 0 },
        });
        var s1 = CtDefenseController.ResolveReinforceSpotForSite(mgr, "A");
        Assert.NotNull(s1);
        var s2 = CtDefenseController.ResolveReinforceSpotForSite(mgr, "A", new HashSet<string>(StringComparer.OrdinalIgnoreCase) { s1!.Id });
        Assert.NotNull(s2);
        Assert.NotEqual(s1.Id, s2!.Id);
    }

    [Fact]
    public void MapSiteResolver_ResolvesEnglishBApartmentsAliases_AndBlocksDualSiteFake()
    {
        Assert.Equal(ResolvedSite.B, MapSiteResolver.Resolve("b_apartments").Site);
        Assert.Equal(ResolvedSite.B, MapSiteResolver.Resolve("apartments b").Site);
        Assert.Equal(ResolvedSite.B, MapSiteResolver.Resolve("b_market").Site);
        Assert.Equal(ResolvedSite.B, MapSiteResolver.Resolve("b_kitchen").Site);
        Assert.Equal(ResolvedSite.B, MapSiteResolver.Resolve("b_van").Site);
        Assert.Equal(ResolvedSite.B, MapSiteResolver.Resolve("b_bench").Site);
        Assert.Equal(ResolvedSite.B, MapSiteResolver.Resolve("b_short").Site);
        Assert.Equal(ResolvedSite.A, MapSiteResolver.Resolve("ramp_a").Site);
        Assert.Equal(ResolvedSite.A, MapSiteResolver.Resolve("a_palace").Site);
        Assert.Equal(ResolvedSite.A, MapSiteResolver.Resolve("a_stairs").Site);

        var siteA = MapSiteResolver.Resolve("a_ramp").Site;
        var siteB = MapSiteResolver.Resolve("b_apartments").Site;
        Assert.Equal(ResolvedSite.A, siteA);
        Assert.Equal(ResolvedSite.B, siteB);
        Assert.False(CtDefenseController.EvaluateExclusivePressureSite(
            AlertLevel.Level1_PressureNoBomb, now: 12f, lastPressureTimeA: 10f, lastPressureTimeB: 11f,
            out _, out _));
    }

    [Fact]
    public void CtD4_CombatPreemptionCooldown_BlocksImmediateReturnUntilTwoSecondsClear()
    {
        Assert.False(BotLocomotionDriver.ShouldReturnCtToAssignedDefensiveSpot(
            isCt: true, isBombPlanted: false, isV4Controlled: false, isUtilityTaskActive: false,
            isEnemyVisible: false, recentCombatDamage: false, secondsSinceCombatClear: 0.0f,
            hasActiveNavState: false, isHoldingAssignedSpot: false, distToAssignedSpot2D: 280f));
        Assert.True(BotLocomotionDriver.ShouldReturnCtToAssignedDefensiveSpot(
            isCt: true, isBombPlanted: false, isV4Controlled: false, isUtilityTaskActive: false,
            isEnemyVisible: false, recentCombatDamage: false, secondsSinceCombatClear: 2.1f,
            hasActiveNavState: false, isHoldingAssignedSpot: false, distToAssignedSpot2D: 280f));
    }

    [Fact]
    public void UtilitySpotAssignmentValidator_CertifiedCtHandoff_PreservesRetakeNamedOpeningSpot_BlocksTr()
    {
        var spot = new TacticalSpot
        {
            Id = "ct_retake_b_kitchen_entry",
            Sector = "Bombsite B",
            Side = "CT",
            Usage = SpotUsage.Hold,
            X = -1600, Y = -736, Z = -168, Yaw = 160f
        };
        var ctNoFlag = new UtilitySpotValidationContext { MapName = "de_mirage", RequestedSide = "CT", RequestedState = "HOLD", RequestedPhase = "MapControl", IsCertifiedCtDefensiveHandoff = false };
        Assert.Equal((false, SpotAssignmentRejectionReason.RETAKE_INELIGIBLE), UtilitySpotAssignmentValidator.ValidateCandidate(spot, ctNoFlag));

        var ctWithFlag = new UtilitySpotValidationContext { MapName = "de_mirage", RequestedSide = "CT", RequestedState = "HOLD", RequestedPhase = "MapControl", IsCertifiedCtDefensiveHandoff = true };
        Assert.Equal((true, SpotAssignmentRejectionReason.NONE), UtilitySpotAssignmentValidator.ValidateCandidate(spot, ctWithFlag));

        var trWithFlag = new UtilitySpotValidationContext { MapName = "de_mirage", RequestedSide = "TR", RequestedState = "HOLD", RequestedPhase = "MapControl", IsCertifiedCtDefensiveHandoff = true };
        Assert.Equal((false, SpotAssignmentRejectionReason.WRONG_SIDE), UtilitySpotAssignmentValidator.ValidateCandidate(spot, trWithFlag));
    }
}
