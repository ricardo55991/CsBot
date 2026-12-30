using CsBotManager.Domain;
using CsBotManager.PositioningV4.CtFullTeam;
using Xunit;

namespace CsBotManager.Tests;

public class HumanCtPositionPolicyTests
{
    [Fact]
    public void TryResolveOption_MapsSpecificCtPositionsAndAuto()
    {
        Assert.True(HumanCtPositionPolicy.TryResolveOption("auto", out var autoOpt));
        Assert.Equal("auto", autoOpt.Key);
        Assert.Equal("", autoOpt.CanonicalSector);

        Assert.True(HumanCtPositionPolicy.TryResolveOption("mid_window", out var winOpt));
        Assert.Equal("Janela / Meio", winOpt.Label);
        Assert.Equal("Mid", winOpt.CanonicalSector);

        Assert.True(HumanCtPositionPolicy.TryResolveOption("a_ticket", out var ticketOpt));
        Assert.Equal("A", ticketOpt.CanonicalSector);

        Assert.True(HumanCtPositionPolicy.TryResolveOption("b_van_apps", out var bOpt));
        Assert.Equal("B", bOpt.CanonicalSector);

        Assert.True(HumanCtPositionPolicy.TryResolveOption("Janela / Meio", out var byLabel));
        Assert.Equal("mid_window", byLabel.Key);
    }

    [Fact]
    public void StackOrGambleTactic_OverridesHumanFixedPreferenceOnlyForThatRound()
    {
        // Preferência fixa: Janela / Meio
        string? occupiedInStack = HumanCtPositionPolicy.ResolveHumanOccupiedSectorForV4(
            isHumanLocked: true,
            lockedSectorName: "mid_window",
            tacticId: "CT_ECO_STACK_GAMBLE_A",
            tacticName: "Gamble Eco Stack A");
        Assert.Null(occupiedInStack);

        var evalStack = HumanCtPositionPolicy.EvaluateForRound(
            isHumanLocked: true,
            lockedSectorName: "mid_window",
            tacticId: "CT_ECO_STACK_GAMBLE_A",
            tacticName: "Gamble Eco Stack A",
            autoFallbackLabel: null,
            currentTeam: "CT");
        Assert.Equal("tactic_override", evalStack.Mode);
        Assert.Equal("mid_window", evalStack.LockedKey);
        Assert.Equal("Bomb A (Stack)", evalStack.AssignedSector);
        Assert.Contains("Janela / Meio", evalStack.Detail);

        // No round 2-1-2 normal, volta automaticamente para Janela / Meio e bots fazem 2-0-2
        string? occupiedInStandard = HumanCtPositionPolicy.ResolveHumanOccupiedSectorForV4(
            isHumanLocked: true,
            lockedSectorName: "mid_window",
            tacticId: "CT_2_1_2_STANDARD",
            tacticName: "Defesa 2-1-2 Padrão Equilibrada");
        Assert.Equal("Mid", occupiedInStandard);

        var dist = PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles(
            CtTeamIntent.STANDARD_2A_1MID_2B, n: 4, humanOccupiedSector: occupiedInStandard);
        Assert.Equal((2, 0, 2), (dist.A, dist.Mid, dist.B));

        var evalStd = HumanCtPositionPolicy.EvaluateForRound(
            isHumanLocked: true,
            lockedSectorName: "mid_window",
            tacticId: "CT_2_1_2_STANDARD",
            tacticName: "Defesa 2-1-2 Padrão Equilibrada",
            autoFallbackLabel: null,
            currentTeam: "CT");
        Assert.Equal("locked", evalStd.Mode);
        Assert.Equal("Janela / Meio", evalStd.AssignedSector);
    }

    [Fact]
    public void AutoMode_ReportsDynamicAssignedSector()
    {
        var res = HumanCtPositionPolicy.EvaluateForRound(
            isHumanLocked: false,
            lockedSectorName: string.Empty,
            tacticId: "CT_2_1_2_STANDARD",
            tacticName: "Defesa 2-1-2 Padrão",
            autoFallbackLabel: "Conector",
            currentTeam: "CT");
        Assert.Equal("auto", res.Mode);
        Assert.Equal("Conector", res.AssignedSector);
        Assert.Equal("Automático", res.LockedLabel);
    }
}
