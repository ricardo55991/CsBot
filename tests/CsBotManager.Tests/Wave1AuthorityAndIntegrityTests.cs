using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Perception;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using Xunit;

namespace CsBotManager.Tests;

public class Wave1AuthorityAndIntegrityTests
{
    private static PositioningV4CtFeatureFlags ActiveCtFlags() => new()
    {
        PositioningV4CtFullTeamEnabled = true,
        PositioningV4CtFiveBotEnabled = true,
        PositioningV4CtRotationEnabled = true,
        PositioningV4CtRetakeDefuseShadowEnabled = true,
        PositioningV4CtShadowOnlyEnabled = false,
    };

    private static List<CtFreezeBotInput> FiveCtBots() => new()
    {
        new(1, true, true, -1650, -1750, -168),
        new(2, true, false, -1640, -1740, -168),
        new(3, true, true, -1630, -1730, -168),
        new(4, true, false, -1620, -1720, -168),
        new(5, true, false, -1610, -1710, -168),
    };

    private static List<CtSpotInput> CertifiedSpots() => new()
    {
        new("a_triple_box_hold", "A", -400, -1700, -168, 45.0, 9.5, true),
        new("a_shadow_under_palace", "A", -250, -1950, -168, 60.0, 10.2, true),
        new("ct_retake_a_ticket_hold_ramp", "A", -1020, -2489, -168, 25.0, 6.6, true),
        new("ct_retake_a_stairs_clear_site", "A", -540, -1443, -74, 15.0, 13.8, true),
        new("mid_connector_top_stairs", "Mid", -620, -1080, -168, 90.0, 16.2, true),
        new("mid_connector_top_hold_underpass", "Mid", -640, -900, -168, 110.0, 15.5, true),
        new("mid_catwalk_short", "Mid", -1100, -350, -168, 120.0, 17.0, true),
        new("ct_b_short_arch_hold_mid", "Mid", -1489, 259, -167, 130.0, 14.5, true),
        new("b_short_pillar_hold_apps", "B", -1900, 150, -168, 180.0, 12.1, true),
        new("b_forest_bench_hold_apps", "B", -2100, 200, -168, 175.0, 15.0, true),
        new("ct_b_site_market_crossfire_1868", "B", -2080.0, -544.0, -164.0, 81.8, 11.63, true),
        new("ct_b_edward_under_apps", "B", -1888, 250, -160, 170.0, 14.2, true),
        new("ct_retake_b_kitchen_entry", "B", -1579, -722, -168, 160.0, 5.8, true),
    };

    private static string FindRepoMapProfilesDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "CsBotManager", "MapProfiles");
            if (Directory.Exists(candidate))
                return candidate;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("src/CsBotManager/MapProfiles não encontrado.");
    }

    // ==================== AUTH-01 ====================

    [Fact]
    public void Auth01_CtV4WeaponLease_BlocksNonEmergencyExternalWriters_AllowsEmergencyAndUnleased()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveCtFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveCtFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));

        // Slot CT com lease ativo bloqueia writer externo não-emergencial
        Assert.True(coord.IsSlotControlledByCtV4(1));
        Assert.True(coord.IsWeaponAuthorityActiveForSlot(1));
        Assert.False(coord.TryAuthorizeExternalWeaponWriter(1, "MOBILITY_CONTROLLER_KNIFE_SWITCH", isCombatEmergency: false, tick: 1510));
        Assert.False(coord.TryAuthorizeExternalWeaponWriter(1, "BOT_LOCOMOTION_GRENADE_WATCHDOG", isCombatEmergency: false, tick: 1511));
        Assert.Equal(2, coord.SuppressedWeaponWritesCount);

        // Preempção legítima de emergência/combate sempre autorizada
        Assert.True(coord.TryAuthorizeExternalWeaponWriter(1, "COMBAT_EMERGENCY", isCombatEmergency: true, tick: 1512));
        Assert.Equal(2, coord.SuppressedWeaponWritesCount);

        // Slot sem lease CT (ex.: jogador/TR slot 9) nunca é bloqueado
        Assert.False(coord.IsSlotControlledByCtV4(9));
        Assert.False(coord.IsWeaponAuthorityActiveForSlot(9));
        Assert.True(coord.TryAuthorizeExternalWeaponWriter(9, "MOBILITY_CONTROLLER_KNIFE_SWITCH", isCombatEmergency: false, tick: 1513));
        Assert.Equal(2, coord.SuppressedWeaponWritesCount);
    }

    [Fact]
    public void Auth01_CtV4LeaseRelease_OnDeathCombatBombPlantedRoundEndAndSideSwap()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveCtFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveCtFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1000));

        // Morte de membro libera lease + arma imediatamente
        coord.HandleConfirmedMemberLoss(plan.Members[0].Slot, 1020, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, isBombPlanted: false);
        Assert.False(coord.IsSlotControlledByCtV4(plan.Members[0].Slot));
        Assert.True(coord.TryAuthorizeExternalWeaponWriter(plan.Members[0].Slot, "ANY_WRITER", isCombatEmergency: false, tick: 1021));

        // Preempção por combate libera slot imediatamente
        var combatSlot = plan.Members[1].Slot;
        var combatCmd = coord.EvaluateBotTick(combatSlot, 1030, -1600, -1700, -168, "weapon_m4a1", true, enemyVisible: true, tookDamage: false, isBombPlanted: false);
        Assert.False(combatCmd.V4Controlling);
        Assert.False(coord.IsSlotControlledByCtV4(combatSlot));
        Assert.True(coord.TryAuthorizeExternalWeaponWriter(combatSlot, "UTILITY_TASK_COORDINATOR", isCombatEmergency: false, tick: 1031));

        // Cancelamento por BOMB_PLANTED libera todos os sobreviventes
        coord.CancelAndRestoreUtilityAi("BOMB_PLANTED", tick: 1050);
        Assert.False(coord.IsActive);
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.ActiveWeaponOwnerCount);
        foreach (var m in plan.Members)
        {
            Assert.True(coord.TryAuthorizeExternalWeaponWriter(m.Slot, "RETAKE_WRITER", isCombatEmergency: false, tick: 1051));
        }

        // Troca de lados / novo round com novos slots re-commita sem resíduos do round anterior
        var swappedBots = new List<CtFreezeBotInput>
        {
            new(6, true, true, -1650, -1750, -168),
            new(7, true, false, -1640, -1740, -168),
            new(8, true, true, -1630, -1730, -168),
            new(9, true, false, -1620, -1720, -168),
            new(10, true, false, -1610, -1710, -168),
        };
        coord.OnRoundEndOrUnload(1100, "ROUND_END_CLEANUP");
        var swappedPlan = coord.Planner.BuildFreezeTimePlan(13, "de_mirage", "snap2", swappedBots, CertifiedSpots(), ActiveCtFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(swappedPlan, tick: 1200));
        Assert.False(coord.IsSlotControlledByCtV4(1));
        Assert.True(coord.IsSlotControlledByCtV4(6));
        Assert.False(coord.TryAuthorizeExternalWeaponWriter(6, "MOBILITY_CONTROLLER_KNIFE_SWITCH", false, 1210));
        Assert.True(coord.TryAuthorizeExternalWeaponWriter(1, "TR_WRITER", false, 1210));
    }

    [Fact]
    public void Auth01_IsAnyV4ControlledSlot_AndComposedWeaponGate_RespectBothTrAndCt()
    {
        var driver = new BotLocomotionDriver();
        var ctCoord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveCtFlags());
        var ctPlan = ctCoord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveCtFlags(), 5)!;
        Assert.True(ctCoord.TryCommitFreezePlan(ctPlan, tick: 500));

        // Simula lease TR em slot 9 via WeaponAuthorityLease diretamente (sem tocar binários nativos)
        var trLease = new PositioningV4WeaponAuthorityLease();
        trLease.AcquireForPair(8, 9, tick: 500);

        driver.IsV4ControlledSlot = s => trLease.IsExclusiveOwner(s);
        driver.IsCtV4ControlledSlot = s => ctCoord.IsSlotControlledByCtV4(s);
        driver.TryAuthorizeExternalWeaponWriterForV4 = (slot, writerId, isEmergency) =>
        {
            bool trOk = trLease.TryAuthorizeExternalWriter(slot, writerId, isEmergency, 510);
            bool ctOk = ctCoord.TryAuthorizeExternalWeaponWriter(slot, writerId, isEmergency, 510);
            return trOk && ctOk;
        };

        // CT slot 2 bloqueado
        Assert.True(driver.IsAnyV4ControlledSlot(2));
        Assert.False(driver.TryAuthorizeExternalWeaponWriterForV4(2, "BOT_LOCOMOTION_GRENADE_WATCHDOG", false));
        Assert.True(driver.TryAuthorizeExternalWeaponWriterForV4(2, "COMBAT_EMERGENCY", true));

        // TR slot 9 bloqueado (sem regressão)
        Assert.True(driver.IsAnyV4ControlledSlot(9));
        Assert.False(driver.TryAuthorizeExternalWeaponWriterForV4(9, "BOT_LOCOMOTION_GRENADE_WATCHDOG", false));
        Assert.True(driver.TryAuthorizeExternalWeaponWriterForV4(9, "COMBAT_EMERGENCY", true));

        // Slot livre 12 permitido
        Assert.False(driver.IsAnyV4ControlledSlot(12));
        Assert.True(driver.TryAuthorizeExternalWeaponWriterForV4(12, "BOT_LOCOMOTION_GRENADE_WATCHDOG", false));
    }

    // ==================== MAP-01 ====================

    [Fact]
    public void Map01_ResolveBombsiteCenter_UsesMapProfileMirageAndAlignedFallback()
    {
        var profileMgr = new MapProfileManager();
        profileMgr.LoadProfile("de_mirage", FindRepoMapProfilesDir());

        var aProf = TrMacroPivotController.ResolveBombsiteCenter("A", profileMgr);
        var bProf = TrMacroPivotController.ResolveBombsiteCenter("B", profileMgr);
        var aFallback = TrMacroPivotController.ResolveBombsiteCenter("A", null);
        var bFallback = TrMacroPivotController.ResolveBombsiteCenter("B", null);

        Assert.Equal(-400.0f, aProf.X, precision: 1);
        Assert.Equal(-2100.0f, aProf.Y, precision: 1);
        Assert.Equal(-1800.0f, bProf.X, precision: 1);
        Assert.Equal(300.0f, bProf.Y, precision: 1);
        Assert.Equal(aProf.X, aFallback.X, precision: 1);
        Assert.Equal(aProf.Y, aFallback.Y, precision: 1);
        Assert.Equal(bProf.X, bFallback.X, precision: 1);
        Assert.Equal(bProf.Y, bFallback.Y, precision: 1);
    }

    [Fact]
    public void Map01_ResolveFirstKillExploitContext_UsesRealSiteACenterForDistanceAndMidTieBreak()
    {
        var profileMgr = new MapProfileManager();
        profileMgr.LoadProfile("de_mirage", FindRepoMapProfilesDir());

        // C4 próxima do Site A real (-500, -2100); distância ao centro real (-400, -2100) deve ser 100u (não 660u!)
        var ctxA = TrMacroPivotController.ResolveFirstKillExploitContext(
            killerName: "TR1",
            killerX: -520f, killerY: -800f, killerZ: -168f, killerNativePlace: "Connector",
            victimName: "CT1",
            victimX: -500f, victimY: -780f, victimZ: -168f, victimNativePlace: "Connector",
            bombCarrierName: "C4Bot",
            c4X: -500f, c4Y: -2100f, c4Z: -170f, c4NativePlace: "BombsiteA",
            aliveTrCount: 5, aliveCtCount: 4, roundTimeRemaining: 80.0f, currentTargetSite: "A",
            mapProfileManager: profileMgr);

        Assert.InRange(ctxA.DistanceC4ToSiteA2D, 95.0f, 105.0f);
        Assert.Equal("A", ctxA.SelectedTargetSite);

        // C4 próxima do Site B real (-1800, 300) com pick em Conector -> seleciona B
        var ctxB = TrMacroPivotController.ResolveFirstKillExploitContext(
            killerName: "TR1",
            killerX: -520f, killerY: -800f, killerZ: -168f, killerNativePlace: "Connector",
            victimName: "CT1",
            victimX: -500f, victimY: -780f, victimZ: -168f, victimNativePlace: "Connector",
            bombCarrierName: "C4Bot",
            c4X: -1750f, c4Y: 320f, c4Z: -160f, c4NativePlace: "BombsiteB",
            aliveTrCount: 5, aliveCtCount: 4, roundTimeRemaining: 80.0f, currentTargetSite: "A",
            mapProfileManager: profileMgr);

        Assert.InRange(ctxB.DistanceC4ToSiteB2D, 40.0f, 65.0f);
        Assert.Equal("B", ctxB.SelectedTargetSite);
    }

    // ==================== TAC-05 ====================

    [Fact]
    public void Tac05_ApplyCheesePlayOverlayToTeamPlan_AssignsFreshRoundDecisionId_AndPreservesOpponentPlan()
    {
        var ctPlan = new TacticalPlan
        {
            DecisionId = "R20_CT_CT_STANDARD_2_1_2_BALANCED_aaa111",
            SelectedTactic = "CT_STANDARD_2_1_2_BALANCED",
            TacticName = "Defesa 2-1-2 Padrão",
            CurrentTargetSite = "A",
            Source = TacticalDecisionSource.UTILITY_AI_ENGINE,
        };
        var trPlan = new TacticalPlan
        {
            DecisionId = "R20_TR_TR_SPLIT_B_MID_TO_SHORT_CATWALK_bbb222",
            SelectedTactic = "TR_SPLIT_B_MID_TO_SHORT_CATWALK",
            TacticName = "Split B pelo Meio/Catwalk e Tapete",
            CurrentTargetSite = "B",
            Source = TacticalDecisionSource.UTILITY_AI_ENGINE,
        };

        var cheese = new TacticalPlayDecision
        {
            Tier = PlayTier.Tier3_Cheese,
            PlayId = "CHEESE_SMOKE_PUSH_SURPRISE",
            PlayName = "Avanço Relâmpago através da Smoke",
            Description = "Avanço surpresa atravessando a própria fumaça de contenção no Meio.",
            SuggestedTempo = RoundTempo.FAST_CONTACT,
            StagingDuration = 6.0f,
        };

        CsBotManagerPlugin.ApplyCheesePlayOverlayToTeamPlan(ctPlan, cheese, internalRoundId: 20, CsTeam.CounterTerrorist, currentTick: 6400);

        // Plano CT recebe DecisionId novo e único do round atual, não o do round anterior
        Assert.StartsWith("R20_CT_CHEESE_CHEESE_SMOKE_PUSH_SURPRISE_", ctPlan.DecisionId);
        Assert.NotEqual("R20_CT_CT_STANDARD_2_1_2_BALANCED_aaa111", ctPlan.DecisionId);
        Assert.Equal(PlayTier.Tier3_Cheese, ctPlan.PlayTier);
        Assert.Equal("[CHEESE] Avanço Relâmpago através da Smoke", ctPlan.TacticName);
        Assert.Equal(ctPlan.TacticName, ctPlan.InitialTactic);
        Assert.Equal(ctPlan.TacticName, ctPlan.CurrentTactic);
        Assert.Equal("CT_STANDARD_2_1_2_BALANCED", ctPlan.SelectedTactic);
        Assert.Equal(1, ctPlan.TacticRevision);

        // Plano TR permanece intacto com seu DecisionId fresco deste round
        Assert.Equal("R20_TR_TR_SPLIT_B_MID_TO_SHORT_CATWALK_bbb222", trPlan.DecisionId);
        Assert.Equal("Split B pelo Meio/Catwalk e Tapete", trPlan.TacticName);
    }

    // ==================== AUTH-06 ====================

    [Theory]
    [InlineData(false, false, true, true, true, true)]    // VisualConfirmed: preempta e escreve LookAt
    [InlineData(false, false, true, false, true, false)]  // VisualConfirmed sem AimPoint: preempta, não escreve LookAt
    [InlineData(false, true, false, false, true, false)]  // YieldToNativeCombat: preempta, NÃO inventa LookAt
    [InlineData(false, false, false, true, false, false)] // AudioInvestigation (sem threatPlayer e sem yield): NÃO cancela CT V4 nem mira parede
    [InlineData(true, false, false, false, true, false)]  // NativeVisible: preempta, engine controla mira
    public void Auth06_EvaluateCtV4VisualThreatPreemption_FiltersAudioInvestigationCorrectly(
        bool nativeVisible,
        bool yieldToNativeCombat,
        bool hasVisualConfirmedThreat,
        bool hasAimPoint,
        bool expectedPreempt,
        bool expectedWriteLookAt)
    {
        var (preempt, writeLookAt) = CsBotManagerPlugin.EvaluateCtV4VisualThreatPreemption(
            nativeVisible, yieldToNativeCombat, hasVisualConfirmedThreat, hasAimPoint);

        Assert.Equal(expectedPreempt, preempt);
        Assert.Equal(expectedWriteLookAt, writeLookAt);
    }

    [Fact]
    public void Auth06_PerceptionService_SmokeOccludedSegment_BlocksVisualConfirmation()
    {
        var intel = new PerceptionAndIntelService();
        intel.ResetForRound(1);
        intel.RegisterSmokeDetonated(entityId: 77, x: -500f, y: -1000f, z: -168f, now: 10.0f, durationSeconds: 18f);

        Assert.True(intel.IsSegmentOccludedByAnySmoke(-500f, -1300f, -120f, -500f, -700f, -120f, now: 12.0f));
        Assert.False(intel.IsSegmentOccludedByAnySmoke(-1500f, 300f, -120f, -1900f, 300f, -120f, now: 12.0f));
    }
}
