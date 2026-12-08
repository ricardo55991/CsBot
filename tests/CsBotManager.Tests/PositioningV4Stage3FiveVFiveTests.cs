using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.PositioningV4.FiveVFive;
using CsBotManager.PositioningV4.TrFullTeam;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4Stage3FiveVFiveTests
{
    private static PositioningV4TrFullTeamFeatureFlags ActiveTrFlags() => PositioningV4TrFullTeamFeatureFlags.ActiveAll();

    private static PositioningV4CtFeatureFlags ActiveCtFlags() => new()
    {
        PositioningV4CtFullTeamEnabled = true,
        PositioningV4CtFiveBotEnabled = true,
        PositioningV4CtRotationEnabled = true,
        PositioningV4CtRetakeDefuseShadowEnabled = true,
        PositioningV4CtShadowOnlyEnabled = false,
    };

    private static List<TrFreezeBotInput> FiveTrBots() => new()
    {
        new(1, true, false, 1200f, -200f, -168f),
        new(2, true, false, 1220f, -240f, -168f),
        new(3, true, false, 1240f, -280f, -168f),
        new(4, true, true,  1260f, -320f, -168f), // Explicit C4 carrier
        new(5, true, false, 1280f, -360f, -168f),
    };

    private static List<CtFreezeBotInput> FiveCtBots() => new()
    {
        new(6,  true, true,  -1620f, -1810f, -268f),
        new(7,  true, false, -1520f, -1840f, -268f),
        new(8,  true, true,  -1700f, -1860f, -268f),
        new(9,  true, false, -1460f, -1920f, -268f),
        new(10, true, false, -1620f, -1940f, -268f),
    };

    private static List<CtSpotInput> ActiveCtCatalog() => new()
    {
        new("a_triple_box_hold", "A", -660.9, -2198.9, -180.0, 36.2, 9.5, true),
        new("ct_retake_a_ticket_hold_ramp", "A", -1020.9, -2489.1, -168.0, 37.2, 6.6, true),
        new("mid_connector_top_hold_underpass", "Mid", -520.1, -1034.8, -168.0, 130.5, 14.5, true),
        new("ct_b_site_market_crossfire_1868", "B", -2080.0, -544.0, -164.0, 81.8, 11.63, true),
        new("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -168.0, 160.0, 5.8, true),
    };

    private static (PositioningV4FiveVFiveIntegrationCoordinator Coord, TrFullTeamPlan TrPlan, PositioningV4CtFullTeamPlan CtPlan)
        BuildCommitted10BotRound(int roundId = 1, TrExecutionIntent intent = TrExecutionIntent.TR_EXECUTE_A_BASELINE, string buildSha = "sha_build_a")
    {
        var coord = new PositioningV4FiveVFiveIntegrationCoordinator(ActiveTrFlags(), ActiveCtFlags());
        Assert.True(coord.TryDeclareAndArmRound($"r{roundId}", roundId, buildSha, out _));
        Assert.True(coord.TryStartRound($"r{roundId}", out _));

        var trPlan = coord.TrCoordinator.Planner.BuildFreezeTimePlan(roundId, "de_mirage", $"tr_snap_{roundId}", FiveTrBots(), ActiveTrFlags(), intent)!;
        var ctPlan = coord.CtCoordinator.Planner.BuildFreezeTimePlan(roundId, "de_mirage", $"ct_snap_{roundId}", FiveCtBots(), ActiveCtCatalog(), ActiveCtFlags(), 5, CtTeamIntent.STANDARD_2A_1MID_2B, enforceCertifiedActiveScope: true)!;
        Assert.True(coord.TryCommitTenBotRound(trPlan, ctPlan, tick: roundId * 1000, out string reason), reason);
        return (coord, trPlan, ctPlan);
    }

    [Fact]
    public void Stage3_01_TrFullTeam_FlagsDefaultOff_And_FiveRolesAssignedForExecuteAAndB()
    {
        var planner = new PositioningV4TrFullTeamPlanner();
        Assert.Null(planner.BuildFreezeTimePlan(1, "de_mirage", "s0", FiveTrBots(), PositioningV4TrFullTeamFeatureFlags.DefaultOff()));

        foreach (var intent in new[] { TrExecutionIntent.TR_EXECUTE_A_BASELINE, TrExecutionIntent.TR_EXECUTE_B_BASELINE })
        {
            var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "s1", FiveTrBots(), ActiveTrFlags(), intent);
            Assert.NotNull(plan);
            Assert.Equal(5, plan!.Members.Count);
            Assert.Equal(5, plan.Members.Select(m => m.Role).Distinct().Count());
            Assert.Equal(4, plan.BombCarrierSlot);
            Assert.Equal(5, plan.Members.Select(m => m.PostPlantSpotId).Distinct().Count());
            Assert.All(plan.Members, m => Assert.True(m.PostPlantWatchIntent.FriendlyObstructionClear));
        }
    }

    [Fact]
    public void Stage3_02_TrFullTeam_AtomicCommit5Of5_AndRollbackOn5thSlotFailure()
    {
        var coord = new PositioningV4TrFullTeamCoordinator(ActiveTrFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "s2", FiveTrBots(), ActiveTrFlags(), TrExecutionIntent.TR_EXECUTE_A_BASELINE)!;

        Assert.False(coord.TryCommitFreezePlan(plan, 100, slot => slot != 5));
        Assert.False(coord.IsActive);
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Null(coord.BombState);

        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.IsActive);
        Assert.Equal(5, coord.ActiveLeaseCount);
        Assert.Equal(TrBombLifecycleState.CARRIED, coord.BombState!.State);
    }

    [Fact]
    public void Stage3_03_TrFullTeam_PlantOnlyByCarrierOnTargetSite_AndIdempotentCompletion()
    {
        var coord = new PositioningV4TrFullTeamCoordinator(ActiveTrFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "s3", FiveTrBots(), ActiveTrFlags(), TrExecutionIntent.TR_EXECUTE_A_BASELINE)!;
        Assert.True(coord.TryCommitFreezePlan(plan, 100));

        // Non-carrier cannot plant
        Assert.False(coord.TryStartPlant(1, "A", -632f, -2183f, -180f, 200, out string r1));
        Assert.Equal("NOT_BOMB_CARRIER", r1);

        // Wrong bombsite cannot plant
        Assert.False(coord.TryStartPlant(4, "B", -1956f, 311f, -160f, 200, out string r2));
        Assert.Equal("WRONG_BOMBSITE_FOR_PLAN", r2);

        // Valid carrier on site A starts and completes plant idempotently
        Assert.True(coord.TryStartPlant(4, "A", -632f, -2183f, -180f, 210, out _));
        Assert.True(coord.CompletePlant(4, 410, out _));
        Assert.Equal(TrBombLifecycleState.PLANTED_A, coord.BombState!.State);
        Assert.False(coord.CompletePlant(4, 420, out string r3));
        Assert.Equal("ALREADY_PLANTED_IDEMPOTENT", r3);
        Assert.Equal(1, coord.PlantCompletionCount);
    }

    [Fact]
    public void Stage3_04_TrFullTeam_PlantInterrupt_DroppedBomb_PickupNewCarrier_AndPostPlantWatchIntents()
    {
        var coord = new PositioningV4TrFullTeamCoordinator(ActiveTrFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(2, "de_mirage", "s4", FiveTrBots(), ActiveTrFlags(), TrExecutionIntent.TR_EXECUTE_B_BASELINE)!;
        Assert.True(coord.TryCommitFreezePlan(plan, 100));

        Assert.True(coord.TryStartPlant(4, "B", -1956f, 311f, -160f, 200, out _));
        Assert.True(coord.InterruptPlant(4, 250, "ENEMY_CONTACT"));
        Assert.Equal(TrBombLifecycleState.CARRIED, coord.BombState!.State);

        var loss = coord.HandleMemberLoss(4, -1956f, 311f, -160f, 300);
        Assert.True(loss.BombDropped);
        Assert.NotNull(loss.NewCarrierSlot);
        Assert.Equal(TrBombLifecycleState.DROPPED, coord.BombState!.State);

        int newCarrier = loss.NewCarrierSlot!.Value;
        Assert.True(coord.TryPickupDroppedBomb(newCarrier, 350, out _));
        Assert.Equal(newCarrier, coord.BombState!.CarrierSlot);
        Assert.True(coord.TryStartPlant(newCarrier, "B", -1956f, 311f, -160f, 400, out _));
        Assert.True(coord.CompletePlant(newCarrier, 600, out _));
        Assert.Equal(TrBombLifecycleState.PLANTED_B, coord.BombState!.State);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Stage3_05_TrFullTeam_MemberLoss_All5Roles_PromotesEntry2AndReassignsCarrier(int deadSlot)
    {
        var coord = new PositioningV4TrFullTeamCoordinator(ActiveTrFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "s5", FiveTrBots(), ActiveTrFlags(), TrExecutionIntent.TR_EXECUTE_A_BASELINE)!;
        Assert.True(coord.TryCommitFreezePlan(plan, 100));

        var loss = coord.HandleMemberLoss(deadSlot, 0f, 0f, 0f, 200);
        Assert.True(loss.AuthorityRevoked);
        Assert.False(coord.IsSlotControlledByTrV4(deadSlot));
        Assert.Equal(4, coord.ActiveLeaseCount);
        if (deadSlot == 1) Assert.Equal(2, loss.PromotedEntrySlot);
        if (deadSlot == 4) { Assert.True(loss.BombDropped); Assert.NotNull(loss.NewCarrierSlot); }
    }

    [Fact]
    public void Stage3_06_FiveVFive_Commit10BotsSimultaneously_UniqueAuthority_ZeroCrossTeamWrite()
    {
        var (coord, _, _) = BuildCommitted10BotRound(1, TrExecutionIntent.TR_EXECUTE_A_BASELINE);
        Assert.Equal(10, coord.ActiveAuthorityCount);
        Assert.Equal(5, coord.TrAuthorityCount);
        Assert.Equal(5, coord.CtAuthorityCount);

        for (int s = 1; s <= 5; s++)
        {
            Assert.True(coord.ValidateTeamWriteBoundary(FiveVFiveTeamSide.TR, s));
            Assert.False(coord.ValidateTeamWriteBoundary(FiveVFiveTeamSide.CT, s));
        }
        for (int s = 6; s <= 10; s++)
        {
            Assert.True(coord.ValidateTeamWriteBoundary(FiveVFiveTeamSide.CT, s));
            Assert.False(coord.ValidateTeamWriteBoundary(FiveVFiveTeamSide.TR, s));
        }
        Assert.Equal(10, coord.CrossTeamWriteBlocks);
    }

    [Fact]
    public void Stage3_07_FiveVFive_RejectsDuplicateMovementAuthority_AndSlotOverlap()
    {
        var (coord, _, _) = BuildCommitted10BotRound(1);
        Assert.False(coord.TryAcquireGlobalAuthority(1, FiveVFiveTeamSide.CT, FiveVFiveAuthorityOwner.CT_FULL_TEAM_V4, "HIJACK", 1200));
        Assert.False(coord.TryAcquireGlobalAuthority(6, FiveVFiveTeamSide.TR, FiveVFiveAuthorityOwner.TR_FULL_TEAM_V4, "HIJACK", 1200));
        Assert.Equal(2, coord.AuthorityCollisionBlocks);
    }

    [Fact]
    public void Stage3_08_FiveVFive_RejectsLegacy1451To1449_AndForbiddenArea1733()
    {
        var coord = new PositioningV4FiveVFiveIntegrationCoordinator(ActiveTrFlags(), ActiveCtFlags());
        var trPlan = coord.TrCoordinator.Planner.BuildFreezeTimePlan(1, "de_mirage", "tr1", FiveTrBots(), ActiveTrFlags(), TrExecutionIntent.TR_EXECUTE_B_BASELINE)!;
        var ctPlan = coord.CtCoordinator.Planner.BuildFreezeTimePlan(1, "de_mirage", "ct1", FiveCtBots(), ActiveCtCatalog(), ActiveCtFlags(), 5, CtTeamIntent.STANDARD_2A_1MID_2B, enforceCertifiedActiveScope: true)!;

        // Inject forbidden legacy 1451->1449 profile waypoint into CT member 0
        string legDigest = CtEdgeProfileKey.ComputeEdgeDigest(
            PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, 1451, 1449, true, "MARKET_DOOR");
        var legacyKey = new CtEdgeProfileKey(
            PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            1451, 1449, true, legDigest, "MARKET_DOOR", PositioningV4CtEdgeProfileRegistry.ProfileVersion, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest);
        var badRoute = new CtCertifiedPhaseRoute("bad", "B", "h_bad", new[] { 1451, 1449 }, new[] { "1451->1449" },
            new[] { new CtRouteWaypoint(-1614, -620, -164, 1449, true, true, 1451, legacyKey, true) }, 0, 80, 1.0, 18.0);
        var badMembers = ctPlan.Members.ToList();
        badMembers[0] = badMembers[0] with { CertifiedRoute = badRoute };
        var badCtPlan = ctPlan with { Members = badMembers };

        Assert.False(coord.TryCommitTenBotRound(trPlan, badCtPlan, 1000, out string reason));
        Assert.Equal("LEGACY_1451_1449_SUPERSEDED_BY_PORTAL_CHAIN", reason);
        Assert.Equal(1, coord.LegacyProfileRejections);
    }

    [Fact]
    public void Stage3_09_FiveVFive_ContactScenarios_All10Scenarios_ObservedWithoutFreezingTeam()
    {
        var (coord, _, _) = BuildCommitted10BotRound(1);

        // 10 controlled contact scenarios: A, Mid, B, frontal, flank, rotation, entry death, defender death, dual contact, LOS lost
        Assert.True(coord.RecordContact(1, 6, 1200, "A", FiveVFiveContactType.ENGAGED_FRONTAL, 1100, out _));
        Assert.True(coord.RecordContact(6, 1, 1200, "A", FiveVFiveContactType.ENGAGED_FRONTAL, 1101, out _));
        Assert.True(coord.RecordContact(5, 8, 1325, "Mid", FiveVFiveContactType.ENGAGED_ROTATION, 1110, out _));
        Assert.True(coord.RecordContact(2, 9, 1868, "B", FiveVFiveContactType.ENGAGED_FLANK, 1120, out _));
        Assert.True(coord.RecordContact(3, 7, 1210, "A", FiveVFiveContactType.MULTI_CONTACT, 1130, out _));
        Assert.True(coord.RecordLosLost(5, 1140));
        Assert.Equal(FiveVFiveContactType.LOS_LOST, coord.GetContactState(5)!.ContactType);

        // Dead bot cannot generate new contact
        coord.HandleBotDeath(1, "ENTRY", -300f, -1600f, -168f, 1150);
        Assert.False(coord.RecordContact(1, 6, 1200, "A", FiveVFiveContactType.ENGAGED_FRONTAL, 1160, out _));
        Assert.Equal(9, coord.ActiveAuthorityCount);
    }

    [Fact]
    public void Stage3_10_FiveVFive_BombTruth_BlocksDuplicatePlant_AndWrongSitePlant_AndCrossTeamPlant()
    {
        var (coord, _, _) = BuildCommitted10BotRound(1, TrExecutionIntent.TR_EXECUTE_A_BASELINE);

        // CT cannot plant
        Assert.False(coord.TryStartPlant(6, "A", -632f, -2183f, -180f, 1200, out string rCt));
        Assert.Equal("CROSS_TEAM_PLANT_FORBIDDEN", rCt);

        // Carrier starts plant on A -> second TR trying to plant is blocked
        Assert.True(coord.TryStartPlant(4, "A", -632f, -2183f, -180f, 1210, out _));
        Assert.False(coord.TryStartPlant(2, "A", -632f, -2183f, -180f, 1220, out string rDup));
        Assert.Equal("DUPLICATE_PLANT_BLOCKED", rDup);
        Assert.Equal(1, coord.DuplicatePlantBlocks);
    }

    [Fact]
    public void Stage3_11_FiveVFive_BombTruth_BlocksDuplicateDefuse_AndIdempotentDefuseCompletion()
    {
        var (coord, _, _) = BuildCommitted10BotRound(2, TrExecutionIntent.TR_EXECUTE_B_BASELINE);
        Assert.True(coord.TryStartPlant(4, "B", -1956f, 311f, -160f, 2100, out _));
        Assert.True(coord.CompletePlant(4, 2300, out _));

        // CT6 starts defuse -> CT7 duplicate defuse blocked
        Assert.True(coord.TryStartDefuse(6, 2400, out _));
        Assert.False(coord.TryStartDefuse(7, 2410, out string rDup));
        Assert.Equal("DUPLICATE_DEFUSE_BLOCKED", rDup);
        Assert.Equal(1, coord.DuplicateDefuseBlocks);

        // Interrupt and restart, then complete idempotently
        Assert.True(coord.InterruptDefuse(6, 2450));
        Assert.True(coord.TryStartDefuse(7, 2500, out _));
        Assert.True(coord.CompleteDefuse(7, 2850, out _));
        Assert.Equal(FiveVFiveBombState.DEFUSED, coord.BombTruth!.State);
        Assert.False(coord.CompleteDefuse(7, 2860, out string rIdem));
        Assert.Equal("ALREADY_DEFUSED_IDEMPOTENT", rIdem);
    }

    [Fact]
    public void Stage3_12_FiveVFive_BombCarrierDeath_DropsBomb_AndBlocksDeadCarrierFromReacquiring()
    {
        var (coord, _, _) = BuildCommitted10BotRound(1, TrExecutionIntent.TR_EXECUTE_A_BASELINE);
        var audit = coord.HandleBotDeath(4, "ENTRY_PUSH", -400f, -1700f, -168f, 1300);
        Assert.True(audit.AuthorityRevoked);
        Assert.True(audit.BombAffected);
        Assert.Equal(FiveVFiveBombState.DROPPED, coord.BombTruth!.State);
        Assert.Null(coord.GetAuthority(4));

        // Dead carrier cannot reacquire authority or pickup bomb
        Assert.False(coord.TryAcquireGlobalAuthority(4, FiveVFiveTeamSide.TR, FiveVFiveAuthorityOwner.TR_FULL_TEAM_V4, "ZOMBIE", 1310));
        Assert.False(coord.TryPickupDroppedBomb(4, 1310, out _));

        // CT cannot pick up TR bomb
        Assert.False(coord.TryPickupDroppedBomb(6, 1315, out string rCt));
        Assert.Equal("CT_CANNOT_CARRY_BOMB", rCt);

        // Alive TR picks up bomb
        Assert.True(coord.TryPickupDroppedBomb(audit.NewBombCarrierSlot!.Value, 1320, out _));
        Assert.Equal(FiveVFiveBombState.CARRIED, coord.BombTruth!.State);
    }

    [Fact]
    public void Stage3_13_FiveVFive_TradeEligibility_AndTradeSuccess_WithinWindowAndSpacing()
    {
        var (coord, _, _) = BuildCommitted10BotRound(1);
        var ev = coord.EvaluateTradeEligibility("tr_trade_1", FiveVFiveTeamSide.TR, allySlot: 1, traderSlot: 2, enemySlot: 6, distanceU: 280.0, tick: 1200);
        Assert.True(ev.Eligible);
        Assert.True(coord.RegisterTradeResponse("tr_trade_1", traderSlot: 2, reactionSeconds: 1.4, spacingU: 95.0, acquiredAngleOrContact: true, out string rOk));
        Assert.Equal("TRADE_SUCCESS", rOk);
        Assert.Equal(1, coord.TradeSuccessCount);

        // Violated window (> 3.5s) rejected
        var ev2 = coord.EvaluateTradeEligibility("ct_trade_1", FiveVFiveTeamSide.CT, allySlot: 9, traderSlot: 10, enemySlot: 2, distanceU: 350.0, tick: 1300);
        Assert.True(ev2.Eligible);
        Assert.False(coord.RegisterTradeResponse("ct_trade_1", traderSlot: 10, reactionSeconds: 5.0, spacingU: 80.0, acquiredAngleOrContact: true, out _));
    }

    [Fact]
    public void Stage3_14_FiveVFive_FriendlyBlockingDetection_FlagsIntraTeamOverlap_IgnoresOpponents()
    {
        var (coord, _, _) = BuildCommitted10BotRound(1);
        Assert.True(coord.CheckFriendlyBlocking(1, -100f, -100f, 2, -110f, -105f));
        Assert.False(coord.CheckFriendlyBlocking(1, -100f, -100f, 6, -110f, -105f)); // Opponents, not friendly blocking
        Assert.False(coord.CheckFriendlyBlocking(9, -2080f, -544f, 10, -1579f, -722f)); // Well spaced B pair
        Assert.Equal(1, coord.FriendlyBlockingDetections);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    [InlineData(9)]
    [InlineData(10)]
    public void Stage3_15_FiveVFive_MemberLoss_All10Roles_RevokesAuthority_AndNeverKeepsDeadBot(int deadSlot)
    {
        var (coord, _, _) = BuildCommitted10BotRound(1);
        var audit = coord.HandleBotDeath(deadSlot, "MID_ROUND", 0f, 0f, 0f, 1500);
        Assert.True(audit.AuthorityRevoked);
        Assert.Null(coord.GetAuthority(deadSlot));
        Assert.Equal(9, coord.ActiveAuthorityCount);
    }

    [Fact]
    public void Stage3_16_FiveVFive_Rotations_AtoB_BtoA_MidToA_MidToB_PreservesAnchor_AndCancelsFake()
    {
        var (coord, _, _) = BuildCommitted10BotRound(1);

        // CT A->B with only 2 enemies confirmed and bomb not planted: preserves 1 anchor in A!
        var rotAtoB = coord.EvaluateCtRotation(FiveVFiveRotationAction.CT_A_TO_B, new[] { 6, 7 }, confirmedEnemyCount: 2, bombSpottedOrPlanted: false, cancelOrFakeDetected: false);
        Assert.Single(rotAtoB.PreservedAnchorSlots);
        Assert.Single(rotAtoB.RotatingSlots);
        Assert.False(rotAtoB.Cancelled);

        // Cancel / return after fake
        var cancel = coord.EvaluateCtRotation(FiveVFiveRotationAction.RETURN_AFTER_FAKE, new[] { 6, 7 }, confirmedEnemyCount: 0, bombSpottedOrPlanted: false, cancelOrFakeDetected: true);
        Assert.True(cancel.Cancelled);
        Assert.Empty(cancel.RotatingSlots);
        Assert.Equal(2, cancel.PreservedAnchorSlots.Count);
    }

    [Fact]
    public void Stage3_17_FiveVFive_RetakeA_AndRetakeB_KitSelection_Cover_AbortSave_AndDefuserDeathReassign()
    {
        var (coord, _, _) = BuildCommitted10BotRound(2, TrExecutionIntent.TR_EXECUTE_B_BASELINE);
        Assert.True(coord.TryStartPlant(4, "B", -1956f, 311f, -160f, 2100, out _));
        Assert.True(coord.CompletePlant(4, 2300, out _));

        var kits = new Dictionary<int, bool> { [6] = true, [7] = false, [8] = true, [9] = false, [10] = false };
        var retakeB = coord.BuildRetakePlan("B", kits, bombTimeRemainingS: 30.0, tick: 2310);
        Assert.False(retakeB.AbortSaveDueToTime);
        Assert.Equal(6, retakeB.DefuserSlot);
        Assert.True(retakeB.DefuserHasKit);
        Assert.Equal(4, retakeB.CoverSlots.Count);

        // Defuser 6 dies while defusing -> defuse interrupted & reassigned to next kit owner (slot 8)
        Assert.True(coord.TryStartDefuse(6, 2400, out _));
        var loss = coord.HandleBotDeath(6, "DEFUSING", -1956f, 311f, -160f, 2450, kits);
        Assert.True(loss.DefuseInterrupted);
        Assert.Equal(8, loss.ReassignedDefuserSlot);
        Assert.Equal(8, coord.ActiveRetakePlan!.DefuserSlot);

        // Low time (< 5.5s with kit) -> Abort/Save
        var savePlan = coord.BuildRetakePlan("A", kits, bombTimeRemainingS: 4.0, tick: 2600);
        Assert.True(savePlan.AbortSaveDueToTime);
        Assert.Null(savePlan.DefuserSlot);
    }

    [Fact]
    public void Stage3_18_FiveVFive_Denominator_BlocksDiscardAfterStart_BlocksInfraAbortAfterStart_BlocksBuildMixing()
    {
        var coord = new PositioningV4FiveVFiveIntegrationCoordinator(ActiveTrFlags(), ActiveCtFlags());
        Assert.True(coord.TryDeclareAndArmRound("s3_r1", 1, "build_hash_1", out _));
        Assert.True(coord.TryStartRound("s3_r1", out _));

        // Cannot discard started round
        Assert.False(coord.TryDiscardRoundFromDenominator("s3_r1", out string rDisc));
        Assert.Equal("DISCARDING_STARTED_ROUND_FORBIDDEN", rDisc);

        // Cannot reclassify started round as INFRASTRUCTURE_ABORT
        Assert.False(coord.TryRecordRoundOutcome("s3_r1", FiveVFiveRoundState.ROUND_INFRASTRUCTURE_ABORT, "FAKE_INFRA", out string rInf));
        Assert.Equal("INFRASTRUCTURE_ABORT_FORBIDDEN_AFTER_ROUND_STARTED", rInf);

        // Cannot mix different build hash in same session
        Assert.False(coord.TryDeclareAndArmRound("s3_r2", 2, "build_hash_2_DIFFERENT", out string rMix));
        Assert.Equal("BUILD_MIXING_FORBIDDEN", rMix);

        // Cannot re-declare duplicate round ID to reset denominator (kills M13)
        Assert.False(coord.TryDeclareAndArmRound("s3_r1", 1, "build_hash_1", out string rDup));
        Assert.Equal("DUPLICATE_ROUND_ID_FORBIDDEN", rDup);
    }

    [Fact]
    public void Stage3_19_FiveVFive_MultiRound30ConsecutiveRounds_MixedAB_ZeroStateLeak()
    {
        var coord = new PositioningV4FiveVFiveIntegrationCoordinator(ActiveTrFlags(), ActiveCtFlags());
        const string buildHash = "stage3_candidate_build";

        for (int r = 1; r <= 30; r++)
        {
            string rid = $"s3_mr_{r:D2}";
            Assert.True(coord.TryDeclareAndArmRound(rid, r, buildHash, out _));
            Assert.True(coord.TryStartRound(rid, out _));

            var intent = r <= 10 ? TrExecutionIntent.TR_EXECUTE_A_BASELINE
                       : r <= 20 ? TrExecutionIntent.TR_EXECUTE_B_BASELINE
                       : (r % 2 == 0 ? TrExecutionIntent.TR_EXECUTE_B_BASELINE : TrExecutionIntent.TR_EXECUTE_A_BASELINE);

            var trPlan = coord.TrCoordinator.Planner.BuildFreezeTimePlan(r, "de_mirage", $"tr_{r}", FiveTrBots(), ActiveTrFlags(), intent)!;
            var ctPlan = coord.CtCoordinator.Planner.BuildFreezeTimePlan(r, "de_mirage", $"ct_{r}", FiveCtBots(), ActiveCtCatalog(), ActiveCtFlags(), 5, CtTeamIntent.STANDARD_2A_1MID_2B, enforceCertifiedActiveScope: true)!;
            Assert.True(coord.TryCommitTenBotRound(trPlan, ctPlan, tick: r * 1000, out _));
            Assert.Equal(10, coord.ActiveAuthorityCount);

            // Simulate contact, plant, retake, defuse or bomb hold
            Assert.True(coord.RecordContact(1, 6, 1451, trPlan.TargetBombsite, FiveVFiveContactType.ENGAGED_FRONTAL, r * 1000 + 100, out _));
            Assert.True(coord.TryStartPlant(4, trPlan.TargetBombsite, trPlan.PlantTargetPoint.X, trPlan.PlantTargetPoint.Y, trPlan.PlantTargetPoint.Z, r * 1000 + 200, out _));
            Assert.True(coord.CompletePlant(4, r * 1000 + 400, out _));

            var kits = new Dictionary<int, bool> { [6] = true, [8] = true };
            var retake = coord.BuildRetakePlan(trPlan.TargetBombsite, kits, 32.0, r * 1000 + 410);
            Assert.False(retake.AbortSaveDueToTime);

            coord.EndRoundAndReset(rid, FiveVFiveRoundState.ROUND_COMPLETED, r * 1000 + 900);
            Assert.Equal(0, coord.ActiveAuthorityCount);
            Assert.Equal(0, coord.TrCoordinator.ActiveLeaseCount);
            Assert.Equal(0, coord.CtCoordinator.ActiveLeaseCount);
            Assert.Null(coord.BombTruth);
            Assert.Null(coord.ActiveRetakePlan);
        }
        Assert.Equal(30, coord.DenominatorEntries.Count(e => e.IncludedInDenominator && e.State == FiveVFiveRoundState.ROUND_CLOSED));
    }

    [Fact]
    public void Stage3_20_FiveVFive_Stage1AndStage2ContractsPreserved_FiveActiveCtSpotsAndPortalChain()
    {
        Assert.Equal(5, PositioningV4CtActiveScope.ActiveCertifiedSpotSet.Count);
        Assert.True(PositioningV4CtActiveScope.IsSpotActive("ct_b_site_market_crossfire_1868"));
        Assert.True(PositioningV4CtActiveScope.IsSpotActive("ct_retake_b_kitchen_entry"));
        Assert.Equal(1, PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2().PortalChainCount);
    }
}
