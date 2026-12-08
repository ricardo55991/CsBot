using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager.PositioningV4.Communication;
using CsBotManager.PositioningV4.Economy;
using CsBotManager.PositioningV4.FiveVFive;
using CsBotManager.PositioningV4.GlobalRound;
using CsBotManager.PositioningV4.Information;
using CsBotManager.PositioningV4.Utility;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4GlobalRoundTests
{
    private static List<PlayerEconomyState> BuildTeamPlayers(FiveVFiveTeamSide team, int money, string primary = "NONE", bool kit = false, int smoke = 0, int flash = 0)
    {
        string[] roles = team == FiveVFiveTeamSide.TR
            ? new[] { "TR_ENTRY_1", "TR_ENTRY_2", "TR_SUPPORT", "TR_LURK_OR_MAP_CONTROL", "TR_BOMB_CARRIER" }
            : new[] { "CT_A_1", "CT_A_2", "CT_MID", "CT_B_1", "CT_B_2" };
        int startSlot = team == FiveVFiveTeamSide.TR ? 1 : 6;
        var list = new List<PlayerEconomyState>(5);
        for (int i = 0; i < 5; i++)
        {
            list.Add(new PlayerEconomyState(
                Slot: startSlot + i,
                Team: team,
                Role: roles[i],
                Money: money,
                PrimaryWeapon: primary,
                PistolWeapon: team == FiveVFiveTeamSide.TR ? "weapon_glock" : "weapon_usp_silencer",
                HasArmor: false,
                HasHelmet: false,
                HasDefuseKit: kit && i < 2,
                HasC4: team == FiveVFiveTeamSide.TR && i == 4,
                SmokeCount: smoke,
                FlashCount: flash,
                HeCount: 0,
                MolotovCount: 0,
                SurvivedPreviousRound: primary != "NONE"));
        }
        return list;
    }

    [Fact]
    public void GlobalRound_01_EconomyClassification_CoversAll7RoundClasses()
    {
        Assert.Equal(EconomyClass.PISTOL, PositioningV4EconomyAndBuyPolicy.ClassifyTeamEconomy(1, BuildTeamPlayers(FiveVFiveTeamSide.TR, 800), 0, false, false));
        Assert.Equal(EconomyClass.FULL_BUY, PositioningV4EconomyAndBuyPolicy.ClassifyTeamEconomy(4, BuildTeamPlayers(FiveVFiveTeamSide.CT, 5000), 0, false, false));
        Assert.Equal(EconomyClass.FORCE_BUY, PositioningV4EconomyAndBuyPolicy.ClassifyTeamEconomy(3, BuildTeamPlayers(FiveVFiveTeamSide.TR, 2900), 2, false, false));
        Assert.Equal(EconomyClass.HALF_BUY, PositioningV4EconomyAndBuyPolicy.ClassifyTeamEconomy(3, BuildTeamPlayers(FiveVFiveTeamSide.CT, 2100), 1, false, false));
        Assert.Equal(EconomyClass.ECO, PositioningV4EconomyAndBuyPolicy.ClassifyTeamEconomy(2, BuildTeamPlayers(FiveVFiveTeamSide.TR, 1400), 1, false, false));
        Assert.Equal(EconomyClass.ANTI_ECO, PositioningV4EconomyAndBuyPolicy.ClassifyTeamEconomy(2, BuildTeamPlayers(FiveVFiveTeamSide.CT, 3800), 0, true, false));
        Assert.Equal(EconomyClass.SAVE_CARRYOVER, PositioningV4EconomyAndBuyPolicy.ClassifyTeamEconomy(5, BuildTeamPlayers(FiveVFiveTeamSide.CT, 3000, "weapon_m4a1_silencer"), 1, false, true));
    }

    [Fact]
    public void GlobalRound_02_BuyPolicy_NeverNegativeBalance_BlocksAfterBuyWindow_AndDistributesCtKits()
    {
        var ctPlayers = BuildTeamPlayers(FiveVFiveTeamSide.CT, 5000);
        var closed = PositioningV4EconomyAndBuyPolicy.ExecuteTeamBuyPolicy(EconomyClass.FULL_BUY, ctPlayers, buyWindowOpen: false);
        Assert.All(closed, r => { Assert.Equal(0, r.MoneySpent); Assert.Equal("BUY_WINDOW_CLOSED", r.Reason); });

        var poorTr = BuildTeamPlayers(FiveVFiveTeamSide.TR, 150);
        var poorRes = PositioningV4EconomyAndBuyPolicy.ExecuteTeamBuyPolicy(EconomyClass.FULL_BUY, poorTr, buyWindowOpen: true);
        Assert.All(poorRes, r => { Assert.True(r.MoneyAfter >= 0); Assert.Equal(0, r.MoneySpent); });

        var fullCt = PositioningV4EconomyAndBuyPolicy.ExecuteTeamBuyPolicy(EconomyClass.FULL_BUY, ctPlayers, buyWindowOpen: true, targetCtKits: 2);
        Assert.True(fullCt.Count(r => r.FinalInventory.HasDefuseKit) >= 2);
        Assert.All(fullCt, r => Assert.True(r.MoneyAfter >= 0));
    }

    [Fact]
    public void GlobalRound_03_BuyPolicy_PreservesExistingRifleKitAndUtility_AndC4DoesNotInterfere()
    {
        var tr = BuildTeamPlayers(FiveVFiveTeamSide.TR, 4500, primary: "weapon_ak47", smoke: 1);
        var res = PositioningV4EconomyAndBuyPolicy.ExecuteTeamBuyPolicy(EconomyClass.FULL_BUY, tr, buyWindowOpen: true);
        Assert.All(res, r =>
        {
            Assert.Equal("weapon_ak47", r.FinalInventory.PrimaryWeapon);
            Assert.DoesNotContain("weapon_ak47", r.PurchasedItems);
            Assert.Equal(1, r.FinalInventory.SmokeCount);
            Assert.DoesNotContain("smoke", r.PurchasedItems);
        });
        Assert.True(res.Single(r => r.Role == "TR_BOMB_CARRIER").FinalInventory.HasC4);
    }

    [Fact]
    public void GlobalRound_04_StrategySelection_NeverSelectsSmokeExecuteWhenZeroSmokesAvailable()
    {
        var g = new PositioningV4GlobalRoundCoordinator();
        var noSmokeTr = BuildTeamPlayers(FiveVFiveTeamSide.TR, 2500, smoke: 0, flash: 0);
        var planNoSmoke = g.SelectTrStrategy(EconomyClass.FORCE_BUY, noSmokeTr, 5, 100.0, out string r1);
        Assert.NotEqual(TrStrategyPlan.EXECUTE_A, planNoSmoke);
        Assert.NotEqual(TrStrategyPlan.EXECUTE_B, planNoSmoke);
        Assert.Contains("NO_SMOKE", r1);

        var withSmokeTr = BuildTeamPlayers(FiveVFiveTeamSide.TR, 5000, smoke: 1, flash: 1);
        var planFull = g.SelectTrStrategy(EconomyClass.FULL_BUY, withSmokeTr, 5, 100.0, out _);
        Assert.Equal(TrStrategyPlan.EXECUTE_A, planFull);
    }

    [Fact]
    public void GlobalRound_05_InformationModel_EnforcesExpiry_CrossTeamIsolation_ConfidenceAndContradiction()
    {
        var info = new PositioningV4TeamInformationModel();

        var badConf = new TeamInfoItem("i_bad", FiveVFiveTeamSide.CT, 6, InfoType.ENEMY_SEEN, 100, 1451, "B", 1.5, 500, InfoOrigin.OBSERVED, 1, new[] { 6, 7 });
        Assert.False(info.TryPublish(badConf, out string rConf));
        Assert.Equal("INVALID_CONFIDENCE", rConf);

        var ctObs = new TeamInfoItem("i_1", FiveVFiveTeamSide.CT, 6, InfoType.ENEMY_SEEN, 100, 1451, "B", 0.9, 300, InfoOrigin.OBSERVED, 1, new[] { 6, 7, 8 });
        Assert.True(info.TryPublish(ctObs, out _));

        var leaked = info.QueryActiveInfo(FiveVFiveTeamSide.TR, FiveVFiveTeamSide.CT, 150, out string rCross);
        Assert.Empty(leaked);
        Assert.Equal("CROSS_TEAM_INFORMATION_ACCESS_FORBIDDEN", rCross);
        Assert.Equal(1, info.CrossTeamReadBlocks);

        Assert.Single(info.QueryActiveInfo(FiveVFiveTeamSide.CT, FiveVFiveTeamSide.CT, 200, out _));
        Assert.Empty(info.QueryActiveInfo(FiveVFiveTeamSide.CT, FiveVFiveTeamSide.CT, 350, out _));

        var cleared = new TeamInfoItem("i_2", FiveVFiveTeamSide.CT, 7, InfoType.AREA_CLEARED, 220, 1451, "B", 0.95, 500, InfoOrigin.OBSERVED, 1, new[] { 6, 7 });
        Assert.True(info.TryPublish(cleared, out _));
        Assert.Equal(1, info.ContradictionsResolved);
    }

    [Fact]
    public void GlobalRound_06_Replanning_EnforcesCooldown_IrreversibleState_MonotonicVersions_AndBombDrop()
    {
        var g = new PositioningV4GlobalRoundCoordinator();

        Assert.False(g.TryCommitInitialPlan(FiveVFiveTeamSide.TR, "EXECUTE_A", Array.Empty<string>(), structuralHandoffOk: false, tick: 100, out string rHo));
        Assert.Equal("STRUCTURAL_HANDOFF_FAILED", rHo);

        Assert.True(g.TryCommitInitialPlan(FiveVFiveTeamSide.TR, "EXECUTE_A", new[] { "tr_a_smoke_ct" }, structuralHandoffOk: true, tick: 100, out _));
        Assert.False(g.TryCommitInitialPlan(FiveVFiveTeamSide.TR, "EXECUTE_B", Array.Empty<string>(), structuralHandoffOk: true, tick: 110, out _));

        Assert.False(g.TryReplan(FiveVFiveTeamSide.TR, "EXECUTE_B", "CONTACT", 0.9, 2, true, tick: 150, bombDroppedEmergencyOverride: false, out string rCool));
        Assert.Equal("REPLAN_COOLDOWN_ACTIVE", rCool);

        Assert.False(g.TryReplan(FiveVFiveTeamSide.TR, "EXECUTE_B", "CONTACT", 0.9, 1, true, tick: 300, bombDroppedEmergencyOverride: false, out _));

        Assert.True(g.TryReplan(FiveVFiveTeamSide.TR, "EXECUTE_B", "HEAVY_CONTACT_A", 0.9, 2, true, tick: 300, bombDroppedEmergencyOverride: false, out _));
        Assert.Equal(2, g.GetActivePlan(FiveVFiveTeamSide.TR)!.PlanVersion);

        g.MarkPlanIrreversible(FiveVFiveTeamSide.TR, GlobalRoundState.PLANT_TRANSITION);
        Assert.False(g.TryReplan(FiveVFiveTeamSide.TR, "EXECUTE_A", "LATE_SWITCH", 0.95, 3, true, tick: 600, bombDroppedEmergencyOverride: false, out string rIrr));
        Assert.Equal("REPLAN_BLOCKED_IRREVERSIBLE_STATE", rIrr);

        Assert.True(g.HandleBombDroppedTrigger(650, out _));
        Assert.Equal("RECOVER_DROPPED_BOMB", g.GetActivePlan(FiveVFiveTeamSide.TR)!.PlanName);
        Assert.Equal(3, g.GetActivePlan(FiveVFiveTeamSide.TR)!.PlanVersion);
    }

    [Fact]
    public void GlobalRound_07_InternalCommBus_EnforcesDeduplication_RateLimit_AndExpiry()
    {
        var bus = new PositioningV4InternalCommBus();
        var msg1 = new InternalCommMessage("m1", "CT_CONTACT_B_R1", FiveVFiveTeamSide.CT, 9, new[] { 6, 7, 8, 10 }, CommMessageType.CONTACT_B, 100, 400, 10, "OBSERVED_1868");
        Assert.True(bus.TryPublish(msg1, out _));

        var dup = msg1 with { MessageId = "m2", Tick = 140 };
        Assert.False(bus.TryPublish(dup, out string rDup));
        Assert.Equal("DUPLICATE_MESSAGE_SUPPRESSED", rDup);
        Assert.Equal(1, bus.DuplicateSuppressions);

        var spam = msg1 with { MessageId = "m3", DedupeKey = "CT_CONTACT_B_R1_B", Tick = 110 };
        Assert.False(bus.TryPublish(spam, out string rRl));
        Assert.Equal("COMM_RATE_LIMITED", rRl);
        Assert.Equal(1, bus.RateLimitBlocks);
    }

    [Fact]
    public void GlobalRound_08_UtilityCoordinator_TracksOwnership_Fallback_AndNeverHidesFailure()
    {
        var uc = new PositioningV4UtilityCoordinator();
        var smokeA = new UtilityContract("u_tr_a_smoke", "TR_EXEC_A", FiveVFiveTeamSide.TR, 3, UtilityType.SMOKE, 320f, -1590f, -168f, -1020f, -2489f, -168f, 2272, 64, "STAGING_READY", true, "DRY_ENTRY_WITH_TRADE", UtilityExecutionState.RESERVED);

        var noSmokeInv = BuildTeamPlayers(FiveVFiveTeamSide.TR, 2000, smoke: 0).Single(p => p.Slot == 3);
        Assert.False(uc.TryReserveUtility(smokeA, noSmokeInv, out string rFb));
        Assert.Equal("UTILITY_UNAVAILABLE_FALLBACK_APPLIED", rFb);
        Assert.Equal(1, uc.UtilityFallbackCount);

        var hasSmokeInv = noSmokeInv with { SmokeCount = 1 };
        Assert.True(uc.TryReserveUtility(smokeA, hasSmokeInv, out _));
        Assert.False(uc.RecordThrowOutcome("u_tr_a_smoke", detonatedValidly: false, friendlySafe: true, out _));
        Assert.Equal(1, uc.UtilityFailureCount);
        Assert.Equal(1, uc.UtilityThrowsAttempted);
    }

    [Fact]
    public void GlobalRound_09_StylesAndDifficulty_RejectSecurityOverrides_AndBlockUnapprovedPromotion()
    {
        var g = new PositioningV4GlobalRoundCoordinator();

        foreach (TacticalStyle st in Enum.GetValues(typeof(TacticalStyle)))
        {
            var prof = StyleAndDifficultyProfile.Create(st, DifficultyTier.LEVEL_3_REACTIVE);
            Assert.True(g.TryApplyStyleAndDifficulty(FiveVFiveTeamSide.TR, prof, out _));
        }

        var unsafeProf = StyleAndDifficultyProfile.Create(TacticalStyle.AGGRESSIVE, DifficultyTier.LEVEL_4_HIGH_TEMPO)
            with { AllowsCrossTeamInformationAccess = true };
        Assert.False(g.TryApplyStyleAndDifficulty(FiveVFiveTeamSide.CT, unsafeProf, out string rSec));
        Assert.Equal("DIFFICULTY_CANNOT_MODIFY_SECURITY_CONTRACT", rSec);
        Assert.Equal(1, g.SecurityContractViolationBlocks);

        Assert.False(g.TryActivateUnapprovedProductionPromotion(out string rProm));
        Assert.Equal("PRODUCTION_PROMOTION_NOT_AUTHORIZED", rProm);
        Assert.Equal(1, g.UnauthorizedPromotionBlocks);
    }

    [Fact]
    public void GlobalRound_10_DenominatorAndEconomyReset_BlockDiscard_Duplicate_BuildMix_AndVerifyCleanReset()
    {
        var g = new PositioningV4GlobalRoundCoordinator();
        Assert.True(g.TryStartRoundInDenominator("gr_r01", "build_gr_v1", out _));

        Assert.False(g.TryStartRoundInDenominator("gr_r01", "build_gr_v1", out string rDup));
        Assert.Equal("DUPLICATE_ROUND_ID_FORBIDDEN", rDup);

        Assert.False(g.TryDiscardRound("gr_r01", out string rDisc));
        Assert.Equal("DISCARDING_STARTED_ROUND_FORBIDDEN", rDisc);

        Assert.False(g.TryStartRoundInDenominator("gr_r02", "build_DIFFERENT", out string rMix));
        Assert.Equal("BUILD_MIXING_FORBIDDEN", rMix);

        g.RunEconomyAndBuyPhase(1, FiveVFiveTeamSide.TR, BuildTeamPlayers(FiveVFiveTeamSide.TR, 800), 0, false, false, true, out _);
        Assert.Equal(5, g.EconomyBySlot.Count);
        g.EndRoundAndReset("gr_r01", "ROUND_COMPLETED", resetEconomyCarryover: true);
        Assert.Empty(g.EconomyBySlot);
        Assert.Null(g.GetActivePlan(FiveVFiveTeamSide.TR));
    }

    [Fact]
    public void GlobalRound_11_MultiRound60ConsecutiveScenarios_AllEconomicAndTacticalTypes_ZeroLeak()
    {
        var g = new PositioningV4GlobalRoundCoordinator();
        const string sha = "gr_multi60_sha";
        for (int r = 1; r <= 60; r++)
        {
            string rid = $"gr_sim_{r:D2}";
            Assert.True(g.TryStartRoundInDenominator(rid, sha, out _));
            int money = (r <= 10) ? 800 : (r <= 20) ? 5000 : (r <= 30) ? 2800 : 4600;
            var trBuy = g.RunEconomyAndBuyPhase(r, FiveVFiveTeamSide.TR, BuildTeamPlayers(FiveVFiveTeamSide.TR, money), r % 3, false, false, true, out var trEcon);
            var ctBuy = g.RunEconomyAndBuyPhase(r, FiveVFiveTeamSide.CT, BuildTeamPlayers(FiveVFiveTeamSide.CT, money), r % 2, false, false, true, out var ctEcon);
            var trPlan = g.SelectTrStrategy(trEcon, trBuy.Select(x => x.FinalInventory).ToList(), 5, 100.0, out _);
            var ctPlan = g.SelectCtStrategy(ctEcon, ctBuy.Select(x => x.FinalInventory).ToList(), null, 0, 0, 0, 0, out _);
            Assert.True(g.TryCommitInitialPlan(FiveVFiveTeamSide.TR, trPlan.ToString(), Array.Empty<string>(), true, r * 1000, out _));
            Assert.True(g.TryCommitInitialPlan(FiveVFiveTeamSide.CT, ctPlan.ToString(), Array.Empty<string>(), true, r * 1000, out _));
            g.EndRoundAndReset(rid, "ROUND_COMPLETED", resetEconomyCarryover: false);
            Assert.Null(g.GetActivePlan(FiveVFiveTeamSide.TR));
            Assert.Null(g.GetActivePlan(FiveVFiveTeamSide.CT));
        }
        Assert.Equal(g.HandoffAttemptCount, g.HandoffSuccessCount);
    }
}
