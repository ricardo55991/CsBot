using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Tactics;
using Xunit;

namespace CsBotManager.Tests;

public class MelhoriaProV3Block2Tests
{
    private static List<TacticalOrderMaterializer.CtTeamCompositionMember> FourCtBots(bool firstHasAwp = false) =>
    [
        new(2, false, true, "BotA", 0, 0, 0, HasAwp: firstHasAwp, AssignedRole: firstHasAwp ? BotRole.AWPer : BotRole.Anchor),
        new(3, false, true, "BotB", 0, 0, 0, HasAwp: false, AssignedRole: BotRole.Rotator),
        new(4, false, true, "BotC", 0, 0, 0, HasAwp: false, AssignedRole: BotRole.EntryFragger),
        new(5, false, true, "BotD", 0, 0, 0, HasAwp: false, AssignedRole: BotRole.Rotator)
    ];

    // =========================================================================
    // T1 — COMPOSIÇÃO CT COM JOGADOR HUMANO (9 TESTES)
    // =========================================================================

    [Fact]
    public void T1_01_HumanInMid_FourBotsCover2A0Mid2B_NoDuplication()
    {
        var members = FourCtBots().Append(new(1, true, true, "Humano", 0, 0, 0, ObservedSector: "Mid")).ToList();
        var claims = new[] { new HumanSeatClaim(1, 123UL, ResolvedSite.Mid, "Mid", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage") };
        var res = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", members, claims, "de_mirage");

        Assert.True(res.IsValid, res.ValidationDetail);
        Assert.NotNull(res.HumanAllocation);
        Assert.Equal("Mid", res.HumanAllocation!.AssignedSite);
        Assert.Equal(4, res.BotAssignments.Count);
        Assert.Equal(2, res.BotAssignments.Count(a => a.AssignedSite == "A"));
        Assert.Equal(0, res.BotAssignments.Count(a => a.AssignedSite == "Mid"));
        Assert.Equal(2, res.BotAssignments.Count(a => a.AssignedSite == "B"));
        Assert.DoesNotContain(res.BotAssignments, a => a.Slot == 1);
        Assert.Equal(4, res.BotAssignments.Select(a => a.InitialSpot).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Empty(res.UnfilledSeatIds);
    }

    [Fact]
    public void T1_02_HumanInA_FourBotsCover1A1Mid2B_NoDuplication()
    {
        var members = FourCtBots(firstHasAwp: true).Append(new(1, true, true, "Humano", 0, 0, 0)).ToList();
        var claims = new[] { new HumanSeatClaim(1, 123UL, ResolvedSite.A, "A", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage") };
        var res = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", members, claims, "de_mirage");

        Assert.True(res.IsValid, res.ValidationDetail);
        Assert.Equal("A", res.HumanAllocation?.AssignedSite);
        Assert.Equal(1, res.BotAssignments.Count(a => a.AssignedSite == "A"));
        Assert.Equal(1, res.BotAssignments.Count(a => a.AssignedSite == "Mid"));
        Assert.Equal(2, res.BotAssignments.Count(a => a.AssignedSite == "B"));
        Assert.Equal("Mid", res.BotAssignments.First(a => a.Slot == 2).AssignedSite); // AWP alocado ao Mid!
    }

    [Fact]
    public void T1_03_HumanInB_FourBotsCover2A1Mid1B_NoDuplication()
    {
        var members = FourCtBots().Append(new(1, true, true, "Humano", 0, 0, 0)).ToList();
        var claims = new[] { new HumanSeatClaim(1, 123UL, ResolvedSite.B, "B", HumanClaimScope.SingleRound, CsTeam.CounterTerrorist, "de_mirage") };
        var res = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", members, claims, "de_mirage");

        Assert.True(res.IsValid, res.ValidationDetail);
        Assert.Equal("B", res.HumanAllocation?.AssignedSite);
        Assert.Equal(2, res.BotAssignments.Count(a => a.AssignedSite == "A"));
        Assert.Equal(1, res.BotAssignments.Count(a => a.AssignedSite == "Mid"));
        Assert.Equal(1, res.BotAssignments.Count(a => a.AssignedSite == "B"));
    }

    [Fact]
    public void T1_04_HumanChangesSectorMidRound_RebalancesWithoutDuplicationOrAbandonment()
    {
        var members = FourCtBots().Append(new(1, true, true, "Humano", 0, 0, 0, ObservedSector: "A")).ToList();
        var resA = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", members, null, "de_mirage");
        var membersB = FourCtBots().Append(new(1, true, true, "Humano", 0, 0, 0, ObservedSector: "B")).ToList();
        var resB = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", membersB, null, "de_mirage");

        Assert.True(resA.IsValid);
        Assert.True(resB.IsValid);
        Assert.Equal("A", resA.HumanAllocation?.AssignedSite);
        Assert.Equal("B", resB.HumanAllocation?.AssignedSite);
        Assert.Equal(1, resA.BotAssignments.Count(a => a.AssignedSite == "A"));
        Assert.Equal(2, resB.BotAssignments.Count(a => a.AssignedSite == "A"));
        Assert.Equal(1, resB.BotAssignments.Count(a => a.AssignedSite == "B"));
    }

    [Fact]
    public void T1_05_HumanDies_FourBotsRedistributeToCoverCriticalSites()
    {
        var members = FourCtBots().Append(new(1, true, IsAlive: false, "Humano", 0, 0, 0, ObservedSector: "A")).ToList();
        var claims = new[] { new HumanSeatClaim(1, 123UL, ResolvedSite.A, "A", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage") };
        var res = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", members, claims, "de_mirage");

        Assert.True(res.IsValid, res.ValidationDetail);
        Assert.Null(res.HumanAllocation);
        Assert.Equal(4, res.BotAssignments.Count);
        Assert.True(res.BotAssignments.Any(a => a.AssignedSite == "A"));
        Assert.True(res.BotAssignments.Any(a => a.AssignedSite == "B"));
        Assert.Single(res.UnfilledSeatIds);
    }

    [Fact]
    public void T1_06_HumanAssumesDifferentRole_Non212StackAndMidDominancePreserved()
    {
        var members = FourCtBots().Append(new(1, true, true, "Humano", 0, 0, 0)).ToList();
        var midClaim = new[] { new HumanSeatClaim(1, 123UL, ResolvedSite.Mid, "Mid", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage") };

        // Em STACK A, humano acompanha o stack e NÃO força 2-1-2!
        var stackA = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_ECO_STACK_GAMBLE_A", "Stack Eco A", members, midClaim, "de_mirage");
        Assert.True(stackA.IsValid, stackA.ValidationDetail);
        Assert.Equal("A", stackA.HumanAllocation?.AssignedSite);
        Assert.Equal("StackTacticOverride", stackA.HumanAllocation?.Source);
        Assert.Equal(2, stackA.BotAssignments.Count(a => a.AssignedSite == "A")); // 1 humano + 2 bots = 3 no stack A!

        // Em MID DOMINANCE, humano no Mid libera 2 B + 1 A + 1 Mid/Connector
        var midDom = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_MID_AGGRESSIVE_DOMINANCE", "1-3-1 Mid", members, midClaim, "de_mirage");
        Assert.True(midDom.IsValid, midDom.ValidationDetail);
        Assert.Equal("Mid", midDom.HumanAllocation?.AssignedSite);
        Assert.Equal(1, midDom.BotAssignments.Count(a => a.AssignedSite == "A"));
        Assert.Equal(1, midDom.BotAssignments.Count(a => a.AssignedSite == "Mid"));
        Assert.Equal(2, midDom.BotAssignments.Count(a => a.AssignedSite == "B"));
    }

    [Fact]
    public void T1_07_BotsOnlyTeam_FiveBotsValidWithoutFakeSlots()
    {
        var bots = FourCtBots().Append(new(6, false, true, "BotE", 0, 0, 0, HasAwp: true, AssignedRole: BotRole.AWPer)).ToList();
        var res = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", bots, null, "de_mirage");

        Assert.True(res.IsValid, res.ValidationDetail);
        Assert.Null(res.HumanAllocation);
        Assert.Equal(5, res.BotAssignments.Count);
        Assert.Equal(2, res.BotAssignments.Count(a => a.AssignedSite == "A"));
        Assert.Equal(1, res.BotAssignments.Count(a => a.AssignedSite == "Mid"));
        Assert.Equal(2, res.BotAssignments.Count(a => a.AssignedSite == "B"));
        Assert.Empty(res.UnfilledSeatIds);
    }

    [Fact]
    public void T1_08_IncompleteComposition_3BotsPlusHumanAnd3BotsOnly_DeclaresGapsAndCoversAB()
    {
        var threeBotsPlusHuman = new List<TacticalOrderMaterializer.CtTeamCompositionMember>
        {
            new(2, false, true, "B1", 0, 0, 0),
            new(3, false, true, "B2", 0, 0, 0),
            new(4, false, true, "B3", 0, 0, 0),
            new(1, true, true, "Human", 0, 0, 0, ObservedSector: "A")
        };
        var res1 = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", threeBotsPlusHuman, null, "de_mirage");
        Assert.True(res1.IsValid, res1.ValidationDetail);
        Assert.Equal(3, res1.BotAssignments.Count);
        Assert.Single(res1.UnfilledSeatIds);
        Assert.True(res1.BotAssignments.Any(a => a.AssignedSite == "B"));

        var threeBotsOnly = threeBotsPlusHuman.Where(m => !m.IsHuman).ToList();
        var res2 = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", threeBotsOnly, null, "de_mirage");
        Assert.True(res2.IsValid, res2.ValidationDetail);
        Assert.Equal(3, res2.BotAssignments.Count);
        Assert.Equal(2, res2.UnfilledSeatIds.Count);
        Assert.True(res2.BotAssignments.Any(a => a.AssignedSite == "A"));
        Assert.True(res2.BotAssignments.Any(a => a.AssignedSite == "B"));
    }

    [Fact]
    public void T1_09_V4CtResolveDistributionAndRoles_RespectsIntentAndHumanSector()
    {
        var (a1, m1, b1, r1) = PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles(CtTeamIntent.A_HEAVY, 4, "A");
        Assert.Equal((2, 1, 1), (a1, m1, b1));
        Assert.Equal(4, r1.Length);

        var (a2, m2, b2, r2) = PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles(CtTeamIntent.B_HEAVY, 4, "B");
        Assert.Equal((1, 1, 2), (a2, m2, b2));
        Assert.Equal(4, r2.Length);

        var (a3, m3, b3, r3) = PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles(CtTeamIntent.STANDARD_2A_1MID_2B, 4, "Mid");
        Assert.Equal((2, 0, 2), (a3, m3, b3));
        Assert.Equal(4, r3.Length);

        var (a4, m4, b4, r4) = PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles(CtTeamIntent.B_HEAVY, 3, "A");
        Assert.Equal((0, 1, 2), (a4, m4, b4));
        Assert.Equal(3, r4.Length);

        var (a5, m5, b5, r5) = PositioningV4CtFullTeamPlanner.ResolveDistributionAndRoles(CtTeamIntent.STANDARD_2A_1MID_2B, 2, "A");
        Assert.Equal((0, 1, 1), (a5, m5, b5));
        Assert.Equal(2, r5.Length);
    }

    // =========================================================================
    // T3 — RECONHECIMENTO DE ENTRY HUMANO (7 TESTES)
    // =========================================================================

    [Fact]
    public void T3_01_HumanAdvancingARamp_ConfirmedHumanEntryAndAssignsTrader()
    {
        var cls = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
            HumanSlot: 1, PosX: -200, PosY: -1700, PosZ: -168, VelX: 180, VelY: -120, EyeYawDeg: -145,
            CurrentSector: "Rampa A", TargetSite: "A", ExecuteCorridorId: "a_entry",
            ProgressAlongCorridorUnits: 140f, DistanceToEntryObjectiveUnits: 420f, PreviousDistanceToEntryObjectiveUnits: 490f,
            HasExplicitHumanEntryOrder: false, IsExecuteActive: true, RecentHumanFirearmShot: false,
            HasLegitimateSectorContactOrAudio: false, HasC4: false, IsAlive: true, Now: 10f));

        Assert.Equal(HumanEntryIntentState.HumanEntryConfirmed, cls.State);
        Assert.Equal("HUMAN_ENTRY_CONFIRMED", cls.CanonicalState);
        Assert.True(cls.ShouldAssignTrader);
        Assert.False(cls.IsHumanActivelyEngaging);
    }

    [Fact]
    public void T3_02_HumanEnteringBApps_ConfirmedHumanEntryAndActiveEngagementWithoutBotObject()
    {
        var cls = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
            HumanSlot: 1, PosX: -1400, PosY: 650, PosZ: -38, VelX: -190, VelY: 0, EyeYawDeg: 180,
            CurrentSector: "Apartamentos B", TargetSite: "B", ExecuteCorridorId: "b_entry",
            ProgressAlongCorridorUnits: 180f, DistanceToEntryObjectiveUnits: 380f, PreviousDistanceToEntryObjectiveUnits: 430f,
            HasExplicitHumanEntryOrder: true, IsExecuteActive: true, RecentHumanFirearmShot: true,
            HasLegitimateSectorContactOrAudio: true, HasC4: false, IsAlive: true, Now: 12f));

        Assert.Equal(HumanEntryIntentState.HumanEntryConfirmed, cls.State);
        Assert.True(cls.ShouldAssignTrader);
        Assert.True(cls.IsHumanActivelyEngaging);
    }

    [Fact]
    public void T3_03_HumanHoldingFlank_ClassifiedAsHoldingNotEntry()
    {
        var cls = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
            HumanSlot: 1, PosX: -500, PosY: -600, PosZ: -168, VelX: 5, VelY: 0, EyeYawDeg: 90,
            CurrentSector: "Top Mid", TargetSite: "A", ExecuteCorridorId: "a_entry",
            ProgressAlongCorridorUnits: 10f, DistanceToEntryObjectiveUnits: 1200f, PreviousDistanceToEntryObjectiveUnits: 1200f,
            HasExplicitHumanEntryOrder: false, IsExecuteActive: false, RecentHumanFirearmShot: false,
            HasLegitimateSectorContactOrAudio: false, HasC4: false, IsAlive: true, Now: 14f));

        Assert.Equal(HumanEntryIntentState.HumanHolding, cls.State);
        Assert.Equal("HUMAN_HOLDING", cls.CanonicalState);
        Assert.False(cls.ShouldAssignTrader);
    }

    [Fact]
    public void T3_04_HumanFallingBack_ClassifiedAsFallingBackAndReleasesTrader()
    {
        var cls = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
            HumanSlot: 1, PosX: -120, PosY: -1550, PosZ: -168, VelX: 0, VelY: 200, EyeYawDeg: 90,
            CurrentSector: "Rampa A", TargetSite: "A", ExecuteCorridorId: "a_entry",
            ProgressAlongCorridorUnits: 20f, DistanceToEntryObjectiveUnits: 620f, PreviousDistanceToEntryObjectiveUnits: 540f,
            HasExplicitHumanEntryOrder: false, IsExecuteActive: true, RecentHumanFirearmShot: false,
            HasLegitimateSectorContactOrAudio: false, HasC4: false, IsAlive: true, Now: 15f));

        Assert.Equal(HumanEntryIntentState.HumanFallingBack, cls.State);
        Assert.Equal("HUMAN_FALLING_BACK", cls.CanonicalState);
        Assert.False(cls.ShouldAssignTrader);
    }

    [Fact]
    public void T3_05_HumanRotatingToOppositeSite_ClassifiedAsRotating()
    {
        var cls = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
            HumanSlot: 1, PosX: -1200, PosY: 680, PosZ: -38, VelX: -190, VelY: 0, EyeYawDeg: 180,
            CurrentSector: "Apartamentos B", TargetSite: "A", ExecuteCorridorId: "a_entry",
            ProgressAlongCorridorUnits: 90f, DistanceToEntryObjectiveUnits: 2200f, PreviousDistanceToEntryObjectiveUnits: 2200f,
            HasExplicitHumanEntryOrder: false, IsExecuteActive: true, RecentHumanFirearmShot: false,
            HasLegitimateSectorContactOrAudio: false, HasC4: false, IsAlive: true, Now: 18f));

        Assert.Equal(HumanEntryIntentState.HumanRotating, cls.State);
        Assert.Equal("HUMAN_ROTATING", cls.CanonicalState);
        Assert.False(cls.ShouldAssignTrader);
    }

    [Fact]
    public void T3_06_HumanDiesDuringEntry_ReturnsInsufficientEvidenceAndClearsPair()
    {
        var coord = new BuddyEntryAndTradeCoordinator();
        coord.RegisterPair(1, 3, "a_entry", 5f);
        var cls = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
            HumanSlot: 1, PosX: -200, PosY: -1700, PosZ: -168, VelX: 0, VelY: 0, EyeYawDeg: 0,
            CurrentSector: "Rampa A", TargetSite: "A", ExecuteCorridorId: "a_entry",
            ProgressAlongCorridorUnits: 120f, DistanceToEntryObjectiveUnits: 400f, PreviousDistanceToEntryObjectiveUnits: 450f,
            HasExplicitHumanEntryOrder: true, IsExecuteActive: true, RecentHumanFirearmShot: true,
            HasLegitimateSectorContactOrAudio: true, HasC4: false, IsAlive: false, Now: 20f));
        coord.UnregisterPairForEntry(1);

        Assert.Equal(HumanEntryIntentState.InsufficientEvidence, cls.State);
        Assert.Equal("INSUFFICIENT_EVIDENCE", cls.CanonicalState);
        Assert.False(cls.ShouldAssignTrader);
        Assert.Null(coord.GetPairForEntry(1));
    }

    [Fact]
    public void T3_07_RandomNearbyMovementWithoutProgression_NotClassifiedAsEntry()
    {
        var cls = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
            HumanSlot: 1, PosX: 800, PosY: -1500, PosZ: -168, VelX: 140, VelY: 60, EyeYawDeg: 25,
            CurrentSector: "TR Spawn", TargetSite: "A", ExecuteCorridorId: "a_entry",
            ProgressAlongCorridorUnits: 10f, DistanceToEntryObjectiveUnits: 1650f, PreviousDistanceToEntryObjectiveUnits: 1660f,
            HasExplicitHumanEntryOrder: false, IsExecuteActive: false, RecentHumanFirearmShot: false,
            HasLegitimateSectorContactOrAudio: false, HasC4: false, IsAlive: true, Now: 4f));

        Assert.Equal(HumanEntryIntentState.InsufficientEvidence, cls.State);
        Assert.False(cls.ShouldAssignTrader);
    }

    // =========================================================================
    // T4 — TRADE REALMENTE VIÁVEL (10 TESTES)
    // =========================================================================

    private static TradeOpportunityInput BaseViableTrade() => new(
        FallenEntrySlot: 1, CandidateTraderSlot: 2,
        EntryX: 0f, EntryY: 0f, EntryZ: 0f,
        TraderX: 200f, TraderY: 0f, TraderZ: 0f,
        NavPathDistanceToTradePointUnits: 210f,
        TargetX: -120f, TargetY: 0f, TargetZ: 0f,
        HasLegitimateTargetIntel: true,
        HasVerifiableSightlineOrOpening: false,
        TraderWeaponReady: true,
        TraderCarryingC4: false,
        TraderObjectiveLocked: false,
        TraderBlinded: false,
        WeaponReadyDelaySeconds: 0.12f,
        ElapsedSinceEntryDeathSeconds: 0.10f);

    [Fact]
    public void T4_01_EntryDiesTraderCloseAndFree_TradeViable()
    {
        var coord = new BuddyEntryAndTradeCoordinator();
        var win = coord.TryOpenVerifiedTradeWindow(BaseViableTrade(), now: 10f, out var eval);
        Assert.NotNull(win);
        Assert.Equal(TradeViabilityStatus.TradeViable, eval.Status);
        Assert.Equal("TRADE_VIABLE", eval.CanonicalStatus);
        Assert.True(eval.IsViable);
    }

    [Fact]
    public void T4_02_TraderBehindWallNavDetour_TradeNotReachable()
    {
        var inp = BaseViableTrade() with { NavPathDistanceToTradePointUnits = 580f }; // euclid=200, detourRatio=2.9 > 2.0
        var eval = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(inp);
        Assert.Equal(TradeViabilityStatus.TradeNotReachable, eval.Status);
        Assert.Equal("TRADE_NOT_REACHABLE", eval.CanonicalStatus);
        Assert.False(eval.IsViable);
    }

    [Fact]
    public void T4_03_TraderDifferentVerticalLevel_TradeNotReachable()
    {
        var inp = BaseViableTrade() with { TraderZ = 140f }; // dz=140 > 96
        var eval = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(inp);
        Assert.Equal(TradeViabilityStatus.TradeNotReachable, eval.Status);
        Assert.Equal("DifferentVerticalLevel", eval.Reason);
    }

    [Fact]
    public void T4_04_TraderWeaponNotReadyOrBlinded_TradeWeaponNotReady()
    {
        var e1 = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(BaseViableTrade() with { TraderWeaponReady = false });
        var e2 = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(BaseViableTrade() with { TraderBlinded = true });
        Assert.Equal("TRADE_WEAPON_NOT_READY", e1.CanonicalStatus);
        Assert.Equal("TRADE_WEAPON_NOT_READY", e2.CanonicalStatus);
    }

    [Fact]
    public void T4_05_TraderCarryingC4OrObjectiveLocked_TradeBlockedByObjective()
    {
        var e1 = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(BaseViableTrade() with { TraderCarryingC4 = true });
        var e2 = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(BaseViableTrade() with { TraderObjectiveLocked = true });
        Assert.Equal("TRADE_BLOCKED_BY_OBJECTIVE", e1.CanonicalStatus);
        Assert.Equal("TRADE_BLOCKED_BY_OBJECTIVE", e2.CanonicalStatus);
    }

    [Fact]
    public void T4_06_HumanDiesWithoutRevealingEnemy_TradeNoLegitimateTarget()
    {
        var inp = BaseViableTrade() with { HasLegitimateTargetIntel = false, TargetX = null, TargetY = null, TargetZ = null };
        var eval = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(inp);
        Assert.Equal(TradeViabilityStatus.TradeNoLegitimateTarget, eval.Status);
        Assert.Equal("TRADE_NO_LEGITIMATE_TARGET", eval.CanonicalStatus);
    }

    [Fact]
    public void T4_07_TraderAlreadyHasLegitimateSightline_TradeViableZeroTravelEta()
    {
        var inp = BaseViableTrade() with { TraderX = 360f, NavPathDistanceToTradePointUnits = 420f, HasVerifiableSightlineOrOpening = true };
        var eval = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(inp);
        Assert.True(eval.IsViable);
        Assert.Equal(0.12f, eval.EstimatedEtaSeconds, 2);
    }

    [Fact]
    public void T4_08_TradeWindowExpires_TradeWindowExpired()
    {
        var inp = BaseViableTrade() with { ElapsedSinceEntryDeathSeconds = 2.0f };
        var eval = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(inp);
        Assert.Equal(TradeViabilityStatus.TradeWindowExpired, eval.Status);
        Assert.Equal("TRADE_WINDOW_EXPIRED", eval.CanonicalStatus);
    }

    [Fact]
    public void T4_09_EntryRetreatsBeforeDeath_DoesNotForceFalseTradeWindow()
    {
        var coord = new BuddyEntryAndTradeCoordinator();
        coord.RegisterPair(1, 2, "a_entry", 5f);
        var cls = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
            1, 0, -1500, 0, 0, 190, 90, "Rampa A", "A", "a_entry",
            ProgressAlongCorridorUnits: 10f, DistanceToEntryObjectiveUnits: 700f, PreviousDistanceToEntryObjectiveUnits: 600f,
            HasExplicitHumanEntryOrder: false, IsExecuteActive: true, RecentHumanFirearmShot: false,
            HasLegitimateSectorContactOrAudio: false, HasC4: false, IsAlive: true, Now: 6f));
        Assert.Equal(HumanEntryIntentState.HumanFallingBack, cls.State);
        coord.UnregisterPairForEntry(1);
        Assert.Null(coord.GetPairForEntry(1));
    }

    [Fact]
    public void T4_10_PivotVsTradeViableAndUnviable_RespectsRealViabilityAndHonestConversion()
    {
        var wallAndC4 = new[]
        {
            BaseViableTrade() with { NavPathDistanceToTradePointUnits = 650f },
            BaseViableTrade() with { CandidateTraderSlot = 3, TraderCarryingC4 = true }
        };
        Assert.False(TrMacroPivotController.HasViableTradePartner(wallAndC4, out var rejEval));
        Assert.NotNull(rejEval);
        Assert.False(rejEval!.IsViable);

        var viable = new[] { BaseViableTrade() };
        Assert.True(TrMacroPivotController.HasViableTradePartner(viable, out var okEval));
        Assert.True(okEval!.IsViable);

        // Telemetria honesta: publicar/consumir ordem NÃO conta como TradesConverted; só kill confirmado conta!
        var coord = new BuddyEntryAndTradeCoordinator();
        Assert.NotNull(coord.TryOpenVerifiedTradeWindow(BaseViableTrade(), now: 10f, out _));
        coord.RecordTradeOrderPublished();
        coord.RecordTradeExecutionTick(2, orderConsumed: true, movedUnits2D: 12f, enemyVisibleNow: true, now: 10.2f);
        var snapBeforeKill = coord.GetTradeTelemetrySnapshot();
        Assert.Equal(1, snapBeforeKill.OrdersPublished);
        Assert.Equal(1, snapBeforeKill.OrdersConsumed);
        Assert.Equal(1, snapBeforeKill.PhysicalMovementObserved);
        Assert.Equal(0, snapBeforeKill.TradesConverted);

        coord.RecordTradeKillConverted(2, now: 10.5f);
        Assert.Equal(1, coord.GetTradeTelemetrySnapshot().TradesConverted);
    }
}
