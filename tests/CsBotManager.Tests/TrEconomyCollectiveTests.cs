using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class TrEconomyCollectiveTests
{
    [Fact]
    public void CollectiveFullEcoPreventsIndividualBotWith4500FromBreakingEco()
    {
        var (effBuy, supportUtilFirst, maxSpend) = EconomyManager.EvaluateCollectiveBuyDecision(
            BuyState.FULL_ECO,
            botCash: 4500,
            role: BotRole.EntryFragger,
            teamNeedsEssentialSmokeOrFlash: false,
            botAlreadyHasPrimary: false);

        Assert.Equal(BuyState.FULL_ECO, effBuy);
        Assert.False(supportUtilFirst);
        Assert.Equal(300, maxSpend); // 4500 - 4200 reserve floor
    }

    [Fact]
    public void SupportRolePrioritizesEssentialUtilityWhenTeamLacksSmokes()
    {
        var (effBuy, supportUtilFirst, _) = EconomyManager.EvaluateCollectiveBuyDecision(
            BuyState.FORCE_BUY,
            botCash: 2500,
            role: BotRole.Rotator,
            teamNeedsEssentialSmokeOrFlash: true,
            botAlreadyHasPrimary: false);

        Assert.Equal(BuyState.FORCE_BUY, effBuy);
        Assert.True(supportUtilFirst);
    }

    [Fact]
    public void PostBuyValidationDowngradesExecuteWhenSmokesMissing()
    {
        var engine = new TacticalUtilityIglEngine(seed: 7);
        var plan = new TacticalPlan
        {
            PlayId = "TR_EXEC_A_PALACE_RAMP_SPLIT",
            SelectedTactic = "TR_EXEC_A_PALACE_RAMP_SPLIT",
            TeamSide = CsTeam.Terrorist,
            RealTargetSite = "A"
        };
        var insufficientEcon = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.Terrorist,
            SmokeCount = 0, // requer >= 2!
            FlashCount = 1,
            RifleCount = 4,
            PrimaryWeaponCount = 4
        };

        var result = engine.ValidateOrDowngradeTrPlanPostBuy(
            plan, insufficientEcon, trBots: null, mapProfileManager: null, currentTick: 100);

        Assert.False(result.RequirementsMet);
        Assert.Equal("TR_EXEC_A_PALACE_RAMP_SPLIT", result.OriginalTacticId);
        Assert.NotEqual("TR_EXEC_A_PALACE_RAMP_SPLIT", result.ActiveTacticId);
        Assert.True(plan.FallbackUsed);
        Assert.False(plan.PostBuyRequirementsMet);
        Assert.Equal("TR_EXEC_A_PALACE_RAMP_SPLIT", plan.DowngradedFromTacticId);
        Assert.Contains("smokes=0/2", plan.DowngradeReason);
    }

    [Fact]
    public void PostBuyValidationApprovesExecuteWhenRequirementsAreMet()
    {
        var engine = new TacticalUtilityIglEngine(seed: 7);
        var plan = new TacticalPlan
        {
            PlayId = "TR_EXEC_A_PALACE_RAMP_SPLIT",
            SelectedTactic = "TR_EXEC_A_PALACE_RAMP_SPLIT",
            TeamSide = CsTeam.Terrorist,
            RealTargetSite = "A"
        };
        var sufficientEcon = new TeamEconomySnapshot
        {
            TeamSide = CsTeam.Terrorist,
            SmokeCount = 3,
            FlashCount = 2,
            MolotovCount = 1,
            RifleCount = 4,
            PrimaryWeaponCount = 4
        };

        var result = engine.ValidateOrDowngradeTrPlanPostBuy(
            plan, sufficientEcon, trBots: null, mapProfileManager: null, currentTick: 100);

        Assert.True(result.RequirementsMet);
        Assert.Equal("TR_EXEC_A_PALACE_RAMP_SPLIT", result.ActiveTacticId);
        Assert.False(plan.FallbackUsed);
        Assert.True(plan.PostBuyRequirementsMet);
    }
}
