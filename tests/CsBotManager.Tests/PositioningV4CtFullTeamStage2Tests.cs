using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager.PositioningV4.CtFullTeam;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4CtFullTeamStage2Tests
{
    private static PositioningV4CtFeatureFlags ActiveFlags(bool shadowOnly = false, bool rotation = true, bool retakeShadow = true) => new()
    {
        PositioningV4CtFullTeamEnabled = true,
        PositioningV4CtFiveBotEnabled = true,
        PositioningV4CtRotationEnabled = rotation,
        PositioningV4CtRetakeDefuseShadowEnabled = retakeShadow,
        PositioningV4CtShadowOnlyEnabled = shadowOnly,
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

    [Fact]
    public void FeatureFlags_AreDefaultOff_AndBlockPlan()
    {
        var flags = PositioningV4CtFeatureFlags.DefaultOff();
        Assert.False(flags.PositioningV4CtFullTeamEnabled);
        Assert.False(flags.PositioningV4CtFiveBotEnabled);
        Assert.False(flags.PositioningV4CtRotationEnabled);
        Assert.False(flags.PositioningV4CtRetakeDefuseShadowEnabled);
        Assert.False(flags.IsCtFullTeamActive);

        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "snap1", FiveCtBots(), CertifiedSpots(), flags);
        Assert.Null(plan);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Planner_SupportsConfigurableCardinality_2To5_WithDistinctDestinations(int cardinality)
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), targetParticipants: cardinality);
        Assert.NotNull(plan);
        Assert.Equal(cardinality, plan!.Members.Count);
        Assert.Equal(cardinality, plan.Members.Select(m => m.TargetSpotId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(cardinality, plan.Members.Select(m => m.Slot).Distinct().Count());
    }

    [Fact]
    public void Planner_Target5_BuildsAMidBDistribution_WatchIntents_AndCrossfire()
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B);
        Assert.NotNull(plan);
        Assert.Equal(2, plan!.CountA);
        Assert.Equal(1, plan.CountMid);
        Assert.Equal(2, plan.CountB);
        Assert.All(plan.Members, m =>
        {
            Assert.NotNull(m.WatchIntent);
            Assert.True(m.WatchIntent.FriendlyObstructionClear);
            Assert.Equal(64, m.MemberPlanHash.Length);
        });
        Assert.Contains(plan.Members, m => m.WatchIntent.CrossfireCandidate);
    }

    [Theory]
    [InlineData(CtTeamIntent.A_RETAKE)]
    [InlineData(CtTeamIntent.B_RETAKE)]
    [InlineData(CtTeamIntent.SAVE_SETUP)]
    public void Planner_BlocksRetakeAndSaveAsExecutionIntents(CtTeamIntent blockedIntent)
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5, blockedIntent);
        Assert.Null(plan);
    }

    [Fact]
    public void Roles_RetakeDefuseSave_AreNotExecutionApproved()
    {
        Assert.Equal(CtRoleReleaseStatus.SHADOW_ONLY, PositioningV4CtFullTeamPlanner.GetRoleReleaseStatus(CtRoleType.RETAKE_ENTRY));
        Assert.Equal(CtRoleReleaseStatus.SHADOW_ONLY, PositioningV4CtFullTeamPlanner.GetRoleReleaseStatus(CtRoleType.DEFUSER));
        Assert.Equal(CtRoleReleaseStatus.CONTRACT_ONLY, PositioningV4CtFullTeamPlanner.GetRoleReleaseStatus(CtRoleType.SAVE));
        Assert.Equal(CtRoleReleaseStatus.EXECUTION_APPROVED, PositioningV4CtFullTeamPlanner.GetRoleReleaseStatus(CtRoleType.A_ANCHOR));
    }

    [Fact]
    public void Rotation_RejectsStaleInformation_AndPreventsFiveCtOrDoubleAbandonment()
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5, CtTeamIntent.STANDARD_2A_1MID_2B)!;

        var stale = new CtInformationSnapshot(1000, 9000.0, true, true, true, false, false, false, false, false, false, "A", 5, false);
        var staleDec = PositioningV4CtFullTeamPlanner.EvaluateRotation(plan, stale, rotationFlagEnabled: true);
        Assert.False(staleDec.Allowed);
        Assert.Equal("NO_ROTATION_ON_STALE_INFORMATION", staleDec.HardBlockTriggered);

        var fresh = new CtInformationSnapshot(1000, 500.0, true, true, true, false, false, false, false, false, false, "A", 5, false);
        var freshDec = PositioningV4CtFullTeamPlanner.EvaluateRotation(plan, fresh, rotationFlagEnabled: true);
        Assert.True(freshDec.Allowed);
        Assert.Equal(CtTeamIntent.A_ROTATION, freshDec.TargetIntent);
        Assert.True(freshDec.RotatingSlots.Count < 5);
        Assert.True(plan.Members.Count(m => m.TargetSector == "B" && !freshDec.RotatingSlots.Contains(m.Slot)) >= 1);
    }

    [Fact]
    public void RetakeDefuse_ShadowProposal_IsShadowOrContractOnly()
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;
        var planted = new CtInformationSnapshot(2000, 100.0, true, false, true, false, false, true, false, true, true, "B", 4, false);
        var kits = new Dictionary<int, bool> { [1] = true, [2] = false, [3] = true, [4] = false, [5] = false };

        var shadow = PositioningV4CtFullTeamPlanner.EvaluateRetakeDefuseShadow(plan, planted, kits, bombTimeRemainingS: 30.0);
        Assert.NotNull(shadow);
        Assert.Equal("SHADOW_ONLY", shadow!.Mode);
        Assert.Equal(CtTeamIntent.B_RETAKE, shadow.ProposalIntent);
        Assert.True(shadow.HasKit);

        var lowTime = PositioningV4CtFullTeamPlanner.EvaluateRetakeDefuseShadow(plan, planted, kits, bombTimeRemainingS: 5.0);
        Assert.Equal("CONTRACT_ONLY", lowTime!.Mode);
        Assert.Equal(CtTeamIntent.SAVE_SETUP, lowTime.ProposalIntent);
    }

    [Fact]
    public void AtomicCommit_RollsBackAllFiveOwners_IfFifthOwnerFails()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;

        // 4/5 falhando no 5º slot -> rollback integral obrigatório
        bool committed = coord.TryCommitFreezePlan(plan, tick: 1500, externalOwnerCheck: slot => slot != 5);
        Assert.False(committed);
        Assert.False(coord.IsActive);
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.ActiveWeaponOwnerCount);
        Assert.Equal(0, coord.ActiveSafeTimeOwnerCount);
        Assert.Equal(0, coord.ActiveReservationCount);
    }

    [Fact]
    public void AtomicCommit_5Of5_Handoff_Completion_AndCleanupZeroResidue()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));
        Assert.Equal(5, coord.ActiveLeaseCount);
        Assert.Equal(5, coord.ActiveWeaponOwnerCount);
        Assert.Equal(5, coord.ActiveSafeTimeOwnerCount);
        Assert.Equal(5, coord.ActiveReservationCount);

        // Todos os 5 progridem pelo waypoint intermediário e chegam nos spots (handoff atômico com gap=0 e dual=0)
        foreach (var m in plan.Members)
        {
            var wp0 = m.CertifiedRoute!.Waypoints[0];
            coord.EvaluateBotTick(m.Slot, 1700, wp0.X, wp0.Y, wp0.Z, "weapon_m4a1", true, false, false, false);
            var c = coord.EvaluateBotTick(m.Slot, 1800, m.TargetX, m.TargetY, m.TargetZ, "weapon_m4a1", true, false, false, false);
            Assert.True(c.V4Controlling);
            Assert.False(c.RequirePrimarySwitch);
        }
        Assert.Equal(0, coord.ActiveSafeTimeOwnerCount);

        // Após dwell (1800 + 96 = 1896), plano completa e libera 100% dos recursos
        var m0 = plan.Members[0];
        var done = coord.EvaluateBotTick(m0.Slot, 1900, m0.TargetX, m0.TargetY, m0.TargetZ, "weapon_m4a1", true, false, false, false);
        Assert.False(done.V4Controlling);
        Assert.Equal(CtExecutionPhase.PLAN_COMPLETED, done.Phase);
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.ActiveWeaponOwnerCount);
        Assert.Equal(0, coord.ActiveSafeTimeOwnerCount);
        Assert.Equal(0, coord.ActiveReservationCount);
    }

    [Fact]
    public void Preemption_OnEnemyVisibleOrDamage_ReleasesMemberIndividually_AndCleansAllOnRoundEnd()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(2, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 2000));

        var cmd = coord.EvaluateBotTick(plan.Members[0].Slot, 2050, -1600, -1700, -168, "weapon_knife", true, enemyVisible: true, tookDamage: false, isBombPlanted: false);
        Assert.False(cmd.V4Controlling);
        Assert.Equal("ENEMY_VISIBLE_INTERRUPTION", cmd.Reason);
        Assert.Equal(4, coord.ActiveLeaseCount);
        Assert.Equal(4, coord.ActiveReservationCount);

        coord.OnRoundEndOrUnload(2100, "ROUND_END_CLEANUP");
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.ActiveReservationCount);
    }

    [Fact]
    public void Shadow5Mode_CommitsZeroPhysicalLeases()
    {
        var flags = ActiveFlags(shadowOnly: true);
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), flags, 5)!;
        Assert.True(plan.IsShadowOnly);
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));
        Assert.False(coord.IsActive);
        Assert.Equal(0, coord.ActiveLeaseCount);
        Assert.Equal(0, coord.ActiveWeaponOwnerCount);
    }

    [Fact]
    public void R1_TransientInvalidity_OneTickRecoversWithoutRemovingMember()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));

        var r1 = coord.ObserveTransientInvalidity(plan.Members[0].Slot, 1505, controllerMatch: true, slotMatch: true, pawnMatch: false);
        Assert.Equal(CtRevalidationResult.PENDING_MEMBER_REVALIDATION, r1);
        Assert.Equal(5, coord.ActiveLeaseCount);
        Assert.False(coord.IsDegraded);

        Assert.True(coord.TryMarkMemberRevalidated(plan.Members[0].Slot, 1506));
        Assert.False(coord.IsSlotPendingRevalidation(plan.Members[0].Slot));
        Assert.Equal(5, coord.ActiveLeaseCount);
    }

    [Fact]
    public void R1_PersistentInvalidity_After4Ticks_TriggersDisconnectOrPersistentLoss()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));

        int slot = plan.Members[1].Slot;
        for (int t = 0; t < 3; t++)
            Assert.Equal(CtRevalidationResult.PENDING_MEMBER_REVALIDATION, coord.ObserveTransientInvalidity(slot, 1510 + t, true, true, false));
        Assert.Equal(CtRevalidationResult.MEMBER_INVALID_PERSISTENT, coord.ObserveTransientInvalidity(slot, 1513, true, true, false));
    }

    [Fact]
    public void R1_MemberDeath_DegradesTo4Survivors_PreservesParentHash_NeverCountedAs5Of5()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5, CtTeamIntent.STANDARD_2A_1MID_2B)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));

        // Perda do CONNECTOR_ROTATOR (slot índice 1): A ainda tem 1, B tem 2, Mid tem 1 -> CONTINUE_DEGRADED_DEFENSE
        int lostSlot = plan.Members[1].Slot;
        var dec = coord.HandleConfirmedMemberLoss(lostSlot, 1600, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, isBombPlanted: false);
        Assert.Equal(CtDegradedPolicyDecision.CONTINUE_DEGRADED_DEFENSE, dec);
        Assert.True(coord.IsDegraded);
        Assert.Equal("INITIAL_FULL_TEAM_COMMIT_DEGRADED_AFTER_MEMBER_LOSS", coord.ExecutionClassification);
        Assert.Equal(plan.CtTeamPlanHash, coord.DegradedIdentity!.ParentCtTeamPlanHash);
        Assert.Equal(4, coord.DegradedIdentity.ActiveTeamSize);
        Assert.Equal(1, coord.DegradedIdentity.LostMemberCount);
        Assert.False(coord.IsSlotControlledByCtV4(lostSlot));
        Assert.Equal(4, coord.ActiveLeaseCount);

        // Idempotência da remoção
        Assert.Equal(CtDegradedPolicyDecision.CANCEL_MEMBER_ONLY, coord.HandleConfirmedMemberLoss(lostSlot, 1601, CtMemberLossKind.MEMBER_DEAD_CONFIRMED));

        // 4 sobreviventes chegam nos spots -> conta como degraded completion, nunca full-team 5/5
        foreach (var m in plan.Members.Where(x => x.Slot != lostSlot))
        {
            var wp0 = m.CertifiedRoute!.Waypoints[0];
            coord.EvaluateBotTick(m.Slot, 1700, wp0.X, wp0.Y, wp0.Z, "weapon_m4a1", true, false, false, false);
            coord.EvaluateBotTick(m.Slot, 1750, m.TargetX, m.TargetY, m.TargetZ, "weapon_m4a1", true, false, false, false);
        }
        var surv = plan.Members.First(x => x.Slot != lostSlot);
        var done = coord.EvaluateBotTick(surv.Slot, 1820, surv.TargetX, surv.TargetY, surv.TargetZ, "weapon_m4a1", true, false, false, false);
        Assert.Equal(CtExecutionPhase.PLAN_COMPLETED, done.Phase);
        Assert.Equal(0, coord.ActiveLeaseCount);
    }

    [Fact]
    public void R1_LosingSoleAnchorWithoutPlant_FallsBackSurvivorsToUtility()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5, CtTeamIntent.A_HEAVY)!; // 3A, 1Mid, 1B
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));

        // Perda do único B_ANCHOR (B fica 0 sem C4 confirmada) -> FALLBACK_SURVIVORS_TO_UTILITY
        int soleBSlot = plan.Members.Single(m => m.TargetSector == "B").Slot;
        var dec = coord.HandleConfirmedMemberLoss(soleBSlot, 1600, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, isBombPlanted: false);
        Assert.Equal(CtDegradedPolicyDecision.FALLBACK_SURVIVORS_TO_UTILITY, dec);
        Assert.Equal(0, coord.ActiveLeaseCount);
    }

    [Fact]
    public void R1_CleanupFailure_FailsClosedAndCancelsTeam()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));

        var dec = coord.HandleConfirmedMemberLoss(plan.Members[0].Slot, 1600, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, false, postCleanupVerifier: _ => false);
        Assert.Equal(CtDegradedPolicyDecision.CANCEL_FULL_TEAM, dec);
        Assert.Equal(0, coord.ActiveLeaseCount);
    }

    [Fact]
    public void R1_RouteNavigator_RejectsOver18Seconds_AndRequiresIntermediateWaypointBeforeFinalSpot()
    {
        var slowSpot = new CtSpotInput("mid_catwalk_short", "Mid", 1000, 1000, -168, 90.0, EstimatedTimeS: 18.2, RouteCertified: true);
        Assert.Null(PositioningV4CtRouteNavigator.BuildAndCertify(null, -1650, -1750, -168, slowSpot));

        var okSpot = new CtSpotInput("ct_retake_a_ticket_hold_ramp", "A", -1020, -2489, -168, 25.0, EstimatedTimeS: 6.6, RouteCertified: true);
        var route = PositioningV4CtRouteNavigator.BuildAndCertify(null, -1650, -1750, -168, okSpot);
        Assert.NotNull(route);
        int wpIdx = 0;
        var firstTarget = PositioningV4CtRouteNavigator.ResolveNextSteeringTarget(route!, -1650, -1750, ref wpIdx);
        Assert.False(firstTarget.IsFinalSpot);
        Assert.Equal(0, wpIdx);
    }

    [Fact]
    public void R1_ConfirmedDisconnect_DegradesWithoutCollectiveCancel()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));

        var dec = coord.HandleConfirmedMemberLoss(plan.Members[4].Slot, 1620, CtMemberLossKind.MEMBER_DISCONNECTED_CONFIRMED, isBombPlanted: false);
        Assert.Equal(CtDegradedPolicyDecision.CONTINUE_DEGRADED_DEFENSE, dec);
        Assert.Equal(4, coord.ActiveLeaseCount);
        Assert.NotNull(coord.DegradedIdentity);
        Assert.Equal("INITIAL_FULL_TEAM_COMMIT_DEGRADED_AFTER_MEMBER_LOSS", coord.DegradedIdentity!.Classification);
    }

    [Fact]
    public void R1_ConfirmedBombPlant_ChangesQuorumPolicyWithoutSiteAbort()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(1, "de_mirage", "snap", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));

        var bMembers = plan.Members.Where(m => m.TargetSector == "B").ToList();
        Assert.Equal(2, bMembers.Count);
        // Com bomba plantada, perder os 2 membros de B deixando 3 sobreviventes ativos (A/Mid) mantém quórum >= 3 para retake/transição
        Assert.Equal(CtDegradedPolicyDecision.CONTINUE_DEGRADED_DEFENSE,
            coord.HandleConfirmedMemberLoss(bMembers[0].Slot, 1600, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, isBombPlanted: true));
        Assert.Equal(CtDegradedPolicyDecision.CONTINUE_DEGRADED_DEFENSE,
            coord.HandleConfirmedMemberLoss(bMembers[1].Slot, 1640, CtMemberLossKind.MEMBER_DEAD_CONFIRMED, isBombPlanted: true));
        Assert.Equal(3, coord.ActiveLeaseCount);
    }

    [Fact]
    public void R1_FeatureFlagsDefaultOff_RemainsInert()
    {
        var defaults = PositioningV4CtFeatureFlags.DefaultOff();
        Assert.False(defaults.IsCtFullTeamActive);
        Assert.False(defaults.IsCtPhysicalControlActive);
        Assert.False(defaults.PositioningV4CtFullTeamEnabled);
        Assert.False(defaults.PositioningV4CtFiveBotEnabled);
        Assert.False(defaults.PositioningV4CtRotationEnabled);
        Assert.False(defaults.PositioningV4CtRetakeDefuseShadowEnabled);
        Assert.False(defaults.PositioningV4CtShadowOnlyEnabled);
    }

    [Fact]
    public void R1_TickTraceWriter_ZeroOverflowAndCleanFlush()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_r1_trace_{Guid.NewGuid():N}");
        try
        {
            string tracePath;
            using (var telemetry = new PositioningV4CtTelemetryLogger(tmpDir))
            {
                tracePath = telemetry.TraceFilePath;
                telemetry.RunId = "test_r1_trace";
                bool enq = telemetry.TryEnqueueTickTrace(new
                {
                    round_id = 1,
                    tick = 100,
                    slot = 1,
                    nav_state = "NAV_OK",
                    execution_identity = "ACTIVE_FULL_TEAM_5_OF_5",
                });
                Assert.True(enq);
                telemetry.PersistSummary(0, 0, 0, 0);
                Assert.Equal(0, telemetry.TraceOverflowCount);
                Assert.Equal(0, telemetry.TraceWriteErrors);
            }
            Assert.True(File.Exists(tracePath));
            Assert.Contains("positioning_v4_ct_tick_trace_", Path.GetFileName(tracePath));
            Assert.True(File.Exists(Path.Combine(tmpDir, "positioning_v4_ct_full_team_summary.json")));
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void R1_RealMirageNavMesh_CertifiesFull5Of5CtPlanWithin18s()
    {
        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);
        var bots = FiveCtBots();
        var spots = CertifiedSpots();
        var diag = new List<string>();
        var p0 = nav!.ProjectPoint((float)bots[0].X, (float)bots[0].Y, (float)bots[0].Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        diag.Add($"start=({bots[0].X},{bots[0].Y},{bots[0].Z}) proj={p0.IsValid}:{p0.AreaId}");
        foreach (var sp in spots)
        {
            var pe = nav.ProjectPoint((float)sp.X, (float)sp.Y, (float)sp.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
            var rt = PositioningV4CtRouteNavigator.BuildAndCertify(nav, (float)bots[0].X, (float)bots[0].Y, (float)bots[0].Z, sp);
            diag.Add($"{sp.SpotId}({sp.CanonicalSector}) proj={pe.IsValid}:{pe.AreaId} route={(rt == null ? "NULL" : $"OK:{rt.EstimatedP95Seconds:F2}s:{rt.Waypoints.Length}wps")}");
        }
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(
            1, "de_mirage", "real_nav_snap",
            bots, spots, ActiveFlags(),
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B, nav: nav);
        Assert.True(plan != null, string.Join(" | ", diag));
        Assert.Equal(5, plan!.Members.Count);
        Assert.All(plan.Members, m =>
        {
            Assert.NotNull(m.CertifiedRoute);
            Assert.True(m.CertifiedRoute!.Waypoints.Length >= 2);
            Assert.True(m.CertifiedRoute.EstimatedP95Seconds <= PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds);
        });
    }

    [Fact]
    public void R2_EdgeProfileKey_ChangesWithDirection_AndRejectsHashOrEvidenceMismatch()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        // Gate 3A-R1: perfil legado 1451->1449 foi removido do runtime (substituído pela PortalChain 1451->1446)
        Assert.False(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1451, 1449, out var legacySuperseded, out bool mmLeg));
        Assert.Null(legacySuperseded);
        Assert.False(mmLeg);
        Assert.True(reg.TryGetPortalChain("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1451, 1446, out var marketChain, out bool mmChain));
        Assert.False(mmChain);
        Assert.NotNull(marketChain);

        // Direcionalidade preservada em MARKET_DOOR: 1535->1451 (ALIGNED_PORTAL) vs 1449->1451 (DIRECTIONAL_PORTAL)
        Assert.True(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1535, 1451, out var fwd, out bool mm1));
        Assert.True(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1449, 1451, out var rev, out bool mm2));
        Assert.False(mm1);
        Assert.False(mm2);
        Assert.NotNull(fwd);
        Assert.NotNull(rev);
        Assert.NotEqual(fwd!.Key.EdgeDigest, rev!.Key.EdgeDigest);
        Assert.Equal(CtEdgeTraversalProfileKind.ALIGNED_PORTAL, fwd.Kind);
        Assert.Equal(CtEdgeTraversalProfileKind.DIRECTIONAL_PORTAL, rev.Kind);

        // NavMesh hash mismatch -> fail-closed
        Assert.False(reg.TryGetProfile("de_mirage", "0000_wrong_hash", PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1535, 1451, out _, out bool mmHash));
        Assert.True(mmHash);

        // Evidence digest mismatch -> fail-closed
        Assert.False(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, "0000_wrong_evidence", 1535, 1451, out _, out bool mmEv));
        Assert.True(mmEv);
    }

    [Fact]
    public void R2_BKitchenWindow_ForbiddenOnlyForCtV4_AndRoutesAvoidArea1733()
    {
        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();

        Assert.True(reg.IsEdgeForbiddenForCtV4("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1737, 1733));
        Assert.True(reg.IsAreaForbiddenForCtV4("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1733));

        // Certificador CT V4 produz rota até B Kitchen evitando a área 1733 (janela +40u) dentro de <= 18.0s
        var spotB = new CtSpotInput("ct_retake_b_kitchen_entry", "B", -1579, -722, -168, 160.0, 6.5, true);
        var res = PositioningV4CtPhysicalRouteCertifier.Certify(
            nav, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, -1650, -1750, -168, spotB);
        Assert.NotNull(res.PrimaryRoute);
        Assert.DoesNotContain(1733, res.PrimaryRoute!.OrderedNavAreas);
        Assert.True(res.PrimaryRoute.EstimatedP95Seconds <= PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds);
    }

    [Fact]
    public void R2_LocalEdgeController_ProximityAloneAndInvalidLateral_DoNotAdvance()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        Assert.True(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1535, 1451, out var prof, out _));
        Assert.NotNull(prof);

        var route = new CtCertifiedPhaseRoute(
            "ct_retake_b_kitchen_entry", "B", "r_hash_1",
            new[] { 1535, 1451, 1449 }, new[] { "1535->1451", "1451->1449" },
            new[]
            {
                new CtRouteWaypoint(prof!.CrossingTarget.X, prof.CrossingTarget.Y, prof.CrossingTarget.Z, 1451, true, false, 1535, prof.Key),
                new CtRouteWaypoint(-1614, -620, -164, 1449, false, true, 1451, null),
            }, 0, 240.0, 2.0, 18.0);

        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wpIdx = 0;

        // 1. Proximidade antes do plano do portal (signedDist < 0) NÃO avança
        var d1 = ctrl.EvaluateStep(1, "p1", route, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -770, -164, 1535, 200, 15.0, ref wpIdx);
        Assert.Equal(0, wpIdx);
        Assert.False(d1.UseInternalNavSteerFallback);

        // 2. Signed crossing positivo MAS lateral fora do intervalo [-12, +12] (x=-1580 -> lateral = -34u) NÃO avança
        var d2 = ctrl.EvaluateStep(1, "p1", route, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 105, -1580, -710, -164, 1451, 200, 15.0, ref wpIdx);
        Assert.Equal(0, wpIdx);

        // 3. Evidência cumulativa (signedDist >= 28u, lateral dentro de [-12, +12], área 1451 confirmada) -> avança exatamente 1x
        var d3 = ctrl.EvaluateStep(1, "p1", route, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 110, -1614, -710, -164, 1451, 200, 15.0, ref wpIdx);
        Assert.Equal(1, wpIdx);
        Assert.Equal(CtLocalEdgeState.EDGE_CONFIRMED, d3.EdgeState);
        Assert.Equal(0, ctrl.DoubleAdvanceViolations);
    }

    [Fact]
    public void R2_LocalEdgeController_StateIsolatedPerBot_AndResetsCleanly()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var route = PositioningV4CtRouteNavigator.BuildOfflineDeterministicRoute(-1650, -1750, -168, new CtSpotInput("ct_retake_a_ticket_hold_ramp", "A", -1020, -2489, -168, 25, 6.6, true))!;
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp1 = 0, wp2 = 0;

        ctrl.EvaluateStep(1, "p1", route, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1650, -1750, -168, 1000, 200, 15.0, ref wp1);
        ctrl.EvaluateStep(2, "p1", route, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1650, -1750, -168, 1000, 200, 15.0, ref wp2);

        ctrl.ResetSlot(1, "MEMBER_REMOVED");
        Assert.Null(ctrl.GetSlotState(1));
        Assert.NotNull(ctrl.GetSlotState(2));

        ctrl.ResetAll("ROUND_END");
        Assert.Null(ctrl.GetSlotState(2));
        Assert.Equal(2, ctrl.EdgeStateResets);
    }

    [Fact]
    public void R2_LocalRecovery_AltRouteAcceptedWhenDeadlineFits_RejectedWhenInsufficient()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        Assert.True(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1325, 1387, out var prof, out _));
        var primary = new CtCertifiedPhaseRoute("mid_connector_top_stairs", "Mid", "p_hash", new[] { 1325, 1387 }, new[] { "1325->1387" },
            new[] { new CtRouteWaypoint(prof!.CrossingTarget.X, prof.CrossingTarget.Y, prof.CrossingTarget.Z, 1387, true, false, 1325, prof.Key), new CtRouteWaypoint(-620, -1080, -168, 800, false, true, 1387, null) }, 0, 500, 6.0, 18.0);
        var alt = new CtCertifiedPhaseRoute("mid_connector_top_stairs", "Mid", "alt_hash", new[] { 1325, 800 }, new[] { "1325->800" },
            new[] { new CtRouteWaypoint(-620, -1080, -168, 800, false, true, 1325, null) }, 0, 600, 8.0, 18.0);

        // Caso 1: deadline restante insuficiente (5.0s < 8.0s) -> passo 6 rejeita alternativa e passo 7 falha fail-closed
        var ctrlShort = new PositioningV4CtLocalEdgeTraversalController();
        int wpShort = 0;
        CtLocalEdgeStepDecision? lastShort = null;
        for (int step = 1; step <= 7; step++)
        {
            int tick = step * 300;
            lastShort = ctrlShort.EvaluateStep(1, "planA", primary, alt, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, tick, -950, -1432, -163, 1325, 5.0, remainingDeadlineSeconds: 5.0, ref wpShort);
            if (lastShort.EdgeFailed) break;
        }
        Assert.NotNull(lastShort);
        Assert.True(lastShort!.EdgeFailed);
        Assert.True(ctrlShort.RemainingDeadlineRejections >= 1);

        // Caso 2: deadline restante suficiente (12.0s >= 8.0s) -> passo 6 comuta para rota alternativa pré-certificada
        var ctrlOk = new PositioningV4CtLocalEdgeTraversalController();
        int wpOk = 0;
        bool switched = false;
        for (int step = 1; step <= 7; step++)
        {
            int tick = step * 300;
            var dec = ctrlOk.EvaluateStep(1, "planB", primary, alt, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, tick, -950, -1432, -163, 1325, 5.0, remainingDeadlineSeconds: 12.0, ref wpOk);
            if (dec.TriggeredAlternativeRoute) { switched = true; break; }
        }
        Assert.True(switched);
        Assert.Equal(1, ctrlOk.AlternativeRouteActivations);
    }

    [Fact]
    public void R2_1_SingleProfiledEdgeStep_NeverEmitsDuplicateProfileWaypoints_AndConsumesOnce()
    {
        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var spotB = new CtSpotInput("ct_retake_b_kitchen_entry", "B", -1579, -722, -168, 160.0, 6.5, true);
        var cert = PositioningV4CtPhysicalRouteCertifier.Certify(
            nav, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, -1650, -1750, -168, spotB);
        Assert.NotNull(cert.PrimaryRoute);

        // Cada ProfileKey distinto deve aparecer NO MÁXIMO 1 vez na lista de waypoints externos!
        var profileKeys = cert.PrimaryRoute!.Waypoints.Where(w => w.ProfileKey != null).Select(w => w.ProfileKey!.EdgeDigest).ToList();
        Assert.Equal(profileKeys.Count, profileKeys.Distinct().Count());
        Assert.All(cert.PrimaryRoute.Waypoints.Where(w => w.ProfileKey != null), w => Assert.True(w.IsProfiledEdgeStep));

        // Testar consumo único + ausência de reentrada na FSM
        Assert.True(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1535, 1451, out var prof, out _));
        var rSingle = new CtCertifiedPhaseRoute("ct_retake_b_kitchen_entry", "B", "r_single_1",
            new[] { 1535, 1451, 1449 }, new[] { "1535->1451", "1451->1449" },
            new[]
            {
                new CtRouteWaypoint(prof!.CrossingTarget.X, prof.CrossingTarget.Y, prof.CrossingTarget.Z, 1451, true, false, 1535, prof.Key, IsProfiledEdgeStep: true),
                new CtRouteWaypoint(-1614, -620, -164, 1449, false, true, 1451, null, IsProfiledEdgeStep: false),
            }, 0, 240.0, 2.0, 18.0);

        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wpIdx = 0;
        var d1 = ctrl.EvaluateStep(1, "plan1", rSingle, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -710, -164, 1451, 200, 15.0, ref wpIdx);
        Assert.Equal(1, wpIdx);
        Assert.Equal(CtLocalEdgeState.EDGE_CONFIRMED, d1.EdgeState);
        Assert.Equal(1, ctrl.EdgeProfileActivations);
        Assert.Equal(0, ctrl.ProfileReentryAfterConfirmCount);
        Assert.Equal(0, ctrl.ProfileDuplicateActivationCount);
        Assert.Equal(0, ctrl.DoubleAdvanceViolations);
    }

    [Fact]
    public void R2_1_SpawnDepartureScheduler_WavesDeterministic_BlocksUntilPhysicalClear_AndRecalculatesOnMemberLoss()
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "snap_sched", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5, CtTeamIntent.A_HEAVY)!;
        var sched = new PositioningV4CtSpawnDepartureScheduler();
        sched.BuildSchedule(plan, startTick: 1000);

        Assert.Equal(5, sched.Assignments.Count);
        Assert.Contains(sched.Assignments.Values, a => a.DepartureWave == 0);
        Assert.Contains(sched.Assignments.Values, a => a.DepartureWave == 1);
        Assert.Contains(sched.Assignments.Values, a => a.DepartureWave == 2);

        var wave1Member = sched.Assignments.Values.First(a => a.DepartureWave == 1);
        Assert.NotNull(wave1Member.PredecessorSlot);
        int predSlot = wave1Member.PredecessorSlot!.Value;

        // Mesmo muito depois do EarliestReleaseTick, se o predecessor ainda está no corredor inicial (2352) a 20u de distância e wpIdx=0 -> BLOQUEADO!
        var blockedStates = new Dictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)>
        {
            [predSlot] = (-1640, -1740, 2352, 0, 180.0, false),
        };
        Assert.False(sched.EvaluateRelease(wave1Member.Slot, 1500, -1650, -1750, blockedStates, out _));

        // Predecessor travado (speed2D = 5.0) no corredor inicial -> BLOQUEADO!
        var stalledStates = new Dictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)>
        {
            [predSlot] = (-1640, -1650, 2352, 1, 5.0, false),
        };
        Assert.False(sched.EvaluateRelease(wave1Member.Slot, 1502, -1650, -1750, stalledStates, out _));

        // Assim que o predecessor deixa o corredor inicial (NavArea 1970) com separação >= 76u e sem stall -> LIBERADO!
        var clearStates = new Dictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)>
        {
            [predSlot] = (-1640, -1500, 1970, 1, 210.0, false),
        };
        Assert.True(sched.EvaluateRelease(wave1Member.Slot, 1505, -1650, -1750, clearStates, out _));

        // Se predecessor é removido por member_loss e corredor está livre -> libera!
        var afterLossStates = new Dictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)>();
        var q1 = sched.Assignments.Values.FirstOrDefault(a => a.CorridorQueueIndex >= 1 && !sched.IsReleased(a.Slot));
        if (q1 != null && q1.PredecessorSlot != null)
        {
            sched.OnMemberRemoved(q1.PredecessorSlot.Value);
            Assert.True(sched.EvaluateRelease(q1.Slot, 1510, -1650, -1750, afterLossStates, out _));
        }
    }

    [Fact]
    public void R2_2_AutoEdgeForbidden_AndMarketEntry1557DedicatedProfile()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        // source == destination nunca retorna perfil físico
        Assert.False(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1451, 1451, out _, out _));
        Assert.False(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 2179, 2179, out _, out _));

        // 1557 -> 1556 tem perfil dedicado próprio (MARKET_ENTRY_RAMP), não herdado de Market Door (1535 -> 1451)
        Assert.True(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1557, 1556, out var entryProf, out _));
        Assert.True(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1535, 1451, out var doorProf, out _));
        Assert.NotNull(entryProf);
        Assert.Equal("MARKET_ENTRY_RAMP", entryProf!.Key.RouteFamily);
        Assert.NotEqual(entryProf.Key.EdgeDigest, doorProf!.Key.EdgeDigest);
    }

    [Fact]
    public void R2_2_ExitCorridorInterval_AllowsValidExitWithoutRelaxingEntry_AndBlocksBacktracking()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        Assert.True(reg.TryGetProfile("de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1535, 1451, out var prof, out _));
        var route = new CtCertifiedPhaseRoute("ct_retake_b_kitchen_entry", "B", "r_r22_exit",
            new[] { 1535, 1451, 1449 }, new[] { "1535->1451", "1451->1449" },
            new[]
            {
                new CtRouteWaypoint(prof!.CrossingTarget.X, prof.CrossingTarget.Y, prof.CrossingTarget.Z, 1451, true, false, 1535, prof.Key, IsProfiledEdgeStep: true),
                new CtRouteWaypoint(-1614, -620, -164, 1449, false, true, 1451, null, IsProfiledEdgeStep: false),
            }, 0, 240.0, 2.0, 18.0);

        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wpIdx = 0;

        // 1. Destino topológico (area 1451) SEM signed crossing >= MinSignedCrossingU -> NÃO confirma
        ctrl.EvaluateStep(1, "p22", route, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -745, -164, 1451, 200, 15.0, ref wpIdx);
        Assert.Equal(0, wpIdx);

        // 2. Backtracking material (avança para +15u depois recua -10u -> drop = 25u > 18u) -> registra BacktrackRejections e NÃO confirma
        ctrl.EvaluateStep(1, "p22", route, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 102, -1614, -735, -164, 1451, 200, 15.0, ref wpIdx);
        ctrl.EvaluateStep(1, "p22", route, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1614, -760, -164, 1451, 200, 15.0, ref wpIdx);
        Assert.Equal(0, wpIdx);
        Assert.True(ctrl.BacktrackRejections >= 1);

        // 3. Crossing + área destino 1451 + progresso longitudinal + lateral=-18u (fora de Entry [-12,+12], MAS dentro de ExitCorridor [-26,+26]) -> CONFIRMA exatamente 1x!
        var ok = ctrl.EvaluateStep(1, "p22", route, null, reg, "de_mirage", PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 110, -1596, -720, -164, 1451, 200, 15.0, ref wpIdx);
        Assert.Equal(1, wpIdx);
        Assert.Equal(CtLocalEdgeState.EDGE_CONFIRMED, ok.EdgeState);
        Assert.Equal(1, ctrl.ExitCorridorConfirmations);
        Assert.Equal(0, ctrl.ProfileReentryAfterConfirmCount);
    }

    [Fact]
    public void R2_2_SameCorridorKey_NeverReleasesTwoBotsSimultaneously_DistinctCorridorsParallelize()
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "snap_corr", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5, CtTeamIntent.STANDARD_2A_1MID_2B)!;
        var sched = new PositioningV4CtSpawnDepartureScheduler();
        sched.BuildSchedule(plan, startTick: 2000);

        // Para cada CtSpawnDepartureCorridorKey, NO MÁXIMO 1 bot pode estar liberado inicialmente!
        foreach (var grp in sched.Assignments.Values.GroupBy(a => a.CorridorKey))
        {
            int releasedInSameCorridor = grp.Count(a => sched.IsReleased(a.Slot));
            Assert.Equal(1, releasedInSameCorridor);
        }
        // Corredores distintos (A, Mid, B) paralelizam (>= 2 bots liberados no total em corredores distintos)
        Assert.True(sched.Assignments.Values.Count(a => sched.IsReleased(a.Slot)) >= 2);
        Assert.Equal(0, sched.SameCorridorSimultaneousReleases);

        // Reset limpa todas as filas
        sched.Reset();
        Assert.Empty(sched.Assignments);
    }

    [Fact]
    public void ScopeR1_CertifiedActiveSet_HasExactly5Spots_2A_1Mid_2B_AndExcludesAllOthers()
    {
        Assert.Equal(5, PositioningV4CtActiveScope.ActiveCertifiedSpotSet.Count);

        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(
            1, "de_mirage", "snap_scope", FiveCtBots(), CertifiedSpots(), ActiveFlags(),
            targetParticipants: 5, forcedIntent: null, nav: NavMeshGraph.Default, enforceCertifiedActiveScope: true);
        Assert.NotNull(plan);
        Assert.Equal(5, plan!.Members.Count);
        Assert.Equal(2, plan.CountA);
        Assert.Equal(1, plan.CountMid);
        Assert.Equal(2, plan.CountB);
        Assert.Equal(5, plan.Members.Select(m => m.TargetSpotId).Distinct().Count());
        Assert.All(plan.Members, m => Assert.True(PositioningV4CtActiveScope.IsSpotActive(m.TargetSpotId)));
        Assert.All(plan.Members, m => Assert.True(m.CertifiedRoute!.EstimatedP95Seconds <= PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds));

        // Intenções SHADOW_ONLY nunca executadas fisicamente
        Assert.Null(planner.BuildFreezeTimePlan(1, "de_mirage", "snap_sh", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5, CtTeamIntent.A_HEAVY, NavMeshGraph.Default, enforceCertifiedActiveScope: true));
        Assert.Null(planner.BuildFreezeTimePlan(1, "de_mirage", "snap_sh", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5, CtTeamIntent.B_HEAVY, NavMeshGraph.Default, enforceCertifiedActiveScope: true));
        Assert.Null(planner.BuildFreezeTimePlan(1, "de_mirage", "snap_sh", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5, CtTeamIntent.MID_HEAVY, NavMeshGraph.Default, enforceCertifiedActiveScope: true));
    }

    [Fact]
    public void ScopeR1_TeamSpawnEgress_EnforcesCapacity1_OrderByMargin_DivergenceAndMemberRemoval()
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(
            1, "de_mirage", "snap_egress", FiveCtBots(), CertifiedSpots(), ActiveFlags(),
            targetParticipants: 5, forcedIntent: null, nav: NavMeshGraph.Default, enforceCertifiedActiveScope: true)!;

        var egress = new PositioningV4CtTeamSpawnEgressController();
        egress.InitializeForPlan(plan, startTick: 1000);

        // FunnelCapacity = 1 estrito: EXATAMENTE 1 bot liberado inicialmente (independente de A/Mid/B!)
        Assert.Equal(1, egress.CurrentFunnelOccupancy);
        Assert.Equal(0, egress.EgressCapacityViolations);
        Assert.Equal(0, egress.SimultaneousFunnelOccupancyViolations);

        // Ordem por menor margem até 18.0s (rota mais longa sai em q=0)
        Assert.True(egress.Queue[0].MarginToDeadlineS <= egress.Queue[1].MarginToDeadlineS);

        int firstSlot = egress.Queue[0].Slot;
        int secondSlot = egress.Queue[1].Slot;
        var states = new Dictionary<int, (double X, double Y, int NavAreaId, int WaypointIdx, double Speed2D, bool IsBacktracking)>
        {
            [firstSlot] = (-1650, -1750, 2352, 0, 180.0, false),
            [secondSlot] = (-1640, -1740, 2352, 0, 0.0, false),
        };

        // Enquanto firstSlot ainda está no funil (2352) -> secondSlot BLOQUEADO em hold seguro!
        Assert.True(egress.EvaluateMember(firstSlot, 1005, -1650, -1750, 2352, 0, 180.0, states, out _));
        Assert.False(egress.EvaluateMember(secondSlot, 1005, -1640, -1740, 2352, 0, 0.0, states, out _));
        Assert.Equal(CtTeamEgressState.EGRESS_MEMBER_QUEUED, egress.GetMemberState(secondSlot));

        // Assim que firstSlot sai do funil (1970) com deslocamento >= 135u -> DIVERGED/CLEARED e secondSlot liberado!
        states[firstSlot] = (-1650, -1550, 1970, 2, 210.0, false);
        Assert.True(egress.EvaluateMember(firstSlot, 1050, -1650, -1550, 1970, 2, 210.0, states, out _));
        Assert.Equal(CtTeamEgressState.EGRESS_MEMBER_CLEARED, egress.GetMemberState(firstSlot));
        Assert.True(egress.EvaluateMember(secondSlot, 1051, -1640, -1740, 2352, 0, 0.0, states, out _));
        Assert.Equal(1, egress.CurrentFunnelOccupancy);

        // Remoção do secondSlot libera automaticamente o terceiro!
        int thirdSlot = egress.Queue[2].Slot;
        egress.OnMemberRemoved(secondSlot, 1060);
        Assert.Equal(CtTeamEgressState.EGRESS_MEMBER_RELEASED, egress.GetMemberState(thirdSlot));

        // Reset limpa toda a fila
        egress.Reset();
        Assert.Empty(egress.Queue);
    }

    // =========================================================================
    // GATE 3A — PORTAL-CHAIN MARKET DOOR (22+ RED-TO-GREEN TESTS)
    // =========================================================================

    private static CtCertifiedPhaseRoute BuildMarketDoorPortalChainRoute(PositioningV4CtPortalChainProfile chain, int[]? customOrderedAreas = null)
    {
        var areas = customOrderedAreas ?? new[] { 1535, 1451, 1449, 1448, 1445, 1446, 1531 };
        var wps = new[]
        {
            new CtRouteWaypoint(chain.ExitTarget.X, chain.ExitTarget.Y, chain.ExitTarget.Z, chain.AnchorExitArea,
                IsPortalMidpoint: true, IsFinalSpot: false, SourceAreaId: chain.EntryArea, ProfileKey: chain.ProfileKey, IsProfiledEdgeStep: true),
            new CtRouteWaypoint(-1703.5f, -662.5f, -164.0f, 1531,
                IsPortalMidpoint: false, IsFinalSpot: true, SourceAreaId: 1446, ProfileKey: null, IsProfiledEdgeStep: false),
        };
        return new CtCertifiedPhaseRoute(
            "ct_retake_b_market_window_site", "B", "hash_market_portal_chain",
            areas, new[] { "1535->1451", "1451->1449", "1449->1448", "1448->1445", "1445->1446", "1446->1531" },
            wps, 0, 1656.3, 8.30, PositioningV4CtRouteNavigator.FrozenMaxRouteDeadlineSeconds);
    }

    [Fact]
    public void Gate3A_01_02_03_08_09_PortalChainContract_InvariantsAndMirage1446Containment()
    {
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        // 1. Classificação explícita de 1449 (e 1445) como PORTAL_AREA
        Assert.Equal(CtNavAreaSemanticRole.PORTAL_AREA, chain.ExplicitAreaRoles[1449]);
        Assert.Equal(CtNavAreaSemanticRole.PORTAL_AREA, chain.ExplicitAreaRoles[1445]);
        Assert.Equal(CtNavAreaSemanticRole.CROSSING_AREA, chain.AnchorExitRole);
        // 3. Cadeia exata 1451->1449->1448->1445->1446
        Assert.Equal(new[] { 1451, 1449, 1448, 1445, 1446 }, chain.AllowedAreaSequence);
        // 9. ExitTarget aprovado (-1652.0, -650.0, -164.0) pertence estritamente a 1446
        Assert.Equal(-1652.0f, chain.ExitTarget.X);
        Assert.Equal(-650.0f, chain.ExitTarget.Y);
        Assert.True(PositioningV4CtPortalChainProfile.IsPointInsideMirageArea1446(chain.ExitTarget.X, chain.ExitTarget.Y));

        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);
        Assert.True(chain.ValidateAgainstNavMesh(nav!, out string navReason), navReason);

        // 2. Rejeição de AnchorExitArea classificada como PORTAL_AREA (sliver)
        Assert.Throws<ArgumentException>(() => new PositioningV4CtPortalChainProfile(
            chain.ProfileKey, 1451, new[] { 1448 }, 1449, CtNavAreaSemanticRole.PORTAL_AREA,
            new Dictionary<int, CtNavAreaSemanticRole> { [1451] = CtNavAreaSemanticRole.ENTRY_AREA, [1448] = CtNavAreaSemanticRole.TRANSITION_AREA, [1449] = CtNavAreaSemanticRole.PORTAL_AREA },
            chain.AlignmentTarget, chain.CrossingTargets, new CtVec3(-1618, -691, -164),
            chain.PortalPlanes, chain.LateralCorridors, 18.0, 18.0, 2500, chain.RecoveryPolicy, chain.ConfirmationPolicy));

        // 6. Rejeição de repetição / ciclo
        Assert.Throws<ArgumentException>(() => new PositioningV4CtPortalChainProfile(
            chain.ProfileKey, 1451, new[] { 1449, 1448, 1449 }, 1446, CtNavAreaSemanticRole.CROSSING_AREA,
            new Dictionary<int, CtNavAreaSemanticRole>(chain.ExplicitAreaRoles),
            chain.AlignmentTarget, chain.CrossingTargets, chain.ExitTarget,
            chain.PortalPlanes, chain.LateralCorridors, 18.0, 18.0, 2500, chain.RecoveryPolicy, chain.ConfirmationPolicy));

        // 8. Rejeição de ExitTarget fora de 1446 (ex.: antigo -1614, -620 em 1435)
        Assert.Throws<ArgumentException>(() => new PositioningV4CtPortalChainProfile(
            chain.ProfileKey, 1451, new[] { 1449, 1448, 1445 }, 1446, CtNavAreaSemanticRole.CROSSING_AREA,
            new Dictionary<int, CtNavAreaSemanticRole>(chain.ExplicitAreaRoles),
            chain.AlignmentTarget, chain.CrossingTargets, new CtVec3(-1614, -620, -164),
            chain.PortalPlanes, chain.LateralCorridors, 18.0, 18.0, 2500, chain.RecoveryPolicy, chain.ConfirmationPolicy,
            PositioningV4CtPortalChainProfile.IsPointInsideMirageArea1446));

        // 5. Rejeição de cadeia desconectada no NavMesh
        var disconnected = new PositioningV4CtPortalChainProfile(
            chain.ProfileKey, 1451, new[] { 1449, 1445 }, 1446, CtNavAreaSemanticRole.CROSSING_AREA,
            new Dictionary<int, CtNavAreaSemanticRole>(chain.ExplicitAreaRoles),
            chain.AlignmentTarget, chain.CrossingTargets, chain.ExitTarget,
            chain.PortalPlanes, chain.LateralCorridors, 18.0, 18.0, 2500, chain.RecoveryPolicy, chain.ConfirmationPolicy,
            PositioningV4CtPortalChainProfile.IsPointInsideMirageArea1446);
        Assert.False(disconnected.ValidateAgainstNavMesh(nav!, out string discReason));
        Assert.Contains("DISCONNECTED_CHAIN_EDGE", discReason);
    }

    [Theory]
    [InlineData(new[] { 1535, 1451, 1449, 1448, 1445, 1446, 1531 }, 1, true)]   // Exata -> ACEITA
    [InlineData(new[] { 1535, 1451, 1449, 1446, 1531 }, 1, false)]              // Atalho sem 1448/1445 -> NEGADA
    [InlineData(new[] { 1535, 1451, 1448, 1449, 1445, 1446 }, 1, false)]        // Reordenada -> NEGADA
    [InlineData(new[] { 1535, 1451, 1449, 1435, 1448, 1445, 1446 }, 1, false)]  // Área extra 1435 -> NEGADA
    [InlineData(new[] { 1535, 1451, 1449, 1448, 1445, 1459 }, 1, false)]        // Anchor fora da rota -> NEGADA
    [InlineData(new[] { 1535, 1451, 1450 }, 1, false)]                          // 1451->1450 kitchen_entry -> NEGADA
    public void Gate3A_04_07_10_DefaultDeny_ExactSequenceMatchingOnly(int[] routeAreas, int startIdx, bool expectedMatch)
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        bool matched = reg.TryMatchPortalChainAt(
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            routeAreas, startIdx, out var chain, out bool mm);
        Assert.False(mm);
        Assert.Equal(expectedMatch, matched);
        if (expectedMatch) Assert.NotNull(chain);
        else Assert.Null(chain);
    }

    [Fact]
    public void Gate3A_11_12_13_14_15_16_PortalChainFsm_ConfirmsOnlyIn1446_AllowsSkippedSlivers()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        // 14/15/16. Não confirma em 1449, 1448 ou 1445 (mesmo com progresso positivo)
        var dEntry = ctrl.EvaluateStep(1, "p1", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 215, 15.0, ref wp);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dEntry.EdgeState);
        Assert.Equal(0, wp);

        // 11. Passagem válida pulando observação isolada de 1449 (direto de 1451 para 1448) -> NÃO confirma em 1448
        var d1448 = ctrl.EvaluateStep(1, "p1", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1626, -680, -164, 1448, 215, 15.0, ref wp);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, d1448.EdgeState);
        Assert.Equal(0, wp);

        // 12 & 13. Passagem válida pulando observação isolada de 1445 (direto de 1448 para 1446) -> CONFIRMA em 1446!
        var d1446 = ctrl.EvaluateStep(1, "p1", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1652, -650, -164, 1446, 215, 15.0, ref wp);
        Assert.Equal(CtLocalEdgeState.EDGE_CONFIRMED, d1446.EdgeState);
        Assert.Equal(1, wp); // Avançou para 1531
        Assert.Equal(1, ctrl.PortalChainConfirmations);

        // Confirmar também que não confirma em 1449 nem em 1445 mesmo perto do ExitTarget (proibição de confirmação por distância)
        var ctrl2 = new PositioningV4CtLocalEdgeTraversalController();
        int wp2 = 0;
        var d1449 = ctrl2.EvaluateStep(2, "p2", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 200, -1650, -652, -164, 1449, 215, 15.0, ref wp2);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, d1449.EdgeState);
        var d1445 = ctrl2.EvaluateStep(2, "p2", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 202, -1650, -652, -164, 1445, 215, 15.0, ref wp2);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, d1445.EdgeState);
    }

    [Fact]
    public void Gate3A_17_18_20_21_OffChain1435And1459_HighSpeedOscillation_PersistentRecoveryAndDeterministicEdgeFailed()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        // Entra em 1451 no tick 100
        ctrl.EvaluateStep(1, "pOsc", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 120, 15.0, ref wp);
        int initialEnteredTick = ctrl.GetSlotState(1)!.EdgeEnteredTick;

        // 17, 18, 20, 21: Desvia e oscila entre 1435 e 1459 a 110 u/s (alta velocidade 84-140 u/s)
        CtLocalEdgeStepDecision? failedDec = null;
        int recoveryTicks = 0;
        for (int t = 101; t <= 260; t++)
        {
            int area = (t / 4) % 2 == 0 ? 1435 : 1459;
            double y = area == 1435 ? -624.0 : -616.0;
            var dec = ctrl.EvaluateStep(1, "pOsc", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, t, -1614, y, -164, area, 110.0, 15.0, ref wp);
            // EdgeEnteredTick NUNCA deve ser resetado durante recovery steps!
            var st = ctrl.GetSlotState(1)!;
            Assert.Equal(initialEnteredTick, st.EdgeEnteredTick);
            if (dec.Reason.Contains("RECOVERY", StringComparison.Ordinal)) recoveryTicks++;
            if (dec.EdgeFailed)
            {
                failedDec = dec;
                break;
            }
        }
        Assert.NotNull(failedDec);
        Assert.Equal(CtLocalEdgeState.EDGE_FAILED, failedDec!.EdgeState);
        Assert.True(recoveryTicks >= 24, $"Recovery deve persistir >= 24 ticks (observado: {recoveryTicks}).");
        Assert.True(ctrl.HighSpeedOscillationDetections > 0);
        Assert.True(ctrl.TopologicalDeviationDetections > 0);
        Assert.Equal(1, ctrl.PortalChainFailures);
    }

    [Fact]
    public void Gate3A_19_RedReproduction_Legacy1451To1449StallsIn1435And1459()
    {
        // Gate 3A-R1: o perfil legado 1451->1449 foi removido do registro de runtime e rejeitado fail-closed no controlador.
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        Assert.False(reg.TryGetProfile(PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 1451, 1449, out var legacyProf, out _));
        Assert.Null(legacyProf);

        string legDigest = CtEdgeProfileKey.ComputeEdgeDigest(
            PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, 1451, 1449, true, "MARKET_DOOR");
        var injectedKey = new CtEdgeProfileKey(
            PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            1451, 1449, true, legDigest, "MARKET_DOOR", PositioningV4CtEdgeProfileRegistry.ProfileVersion, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest);
        var legacyRoute = new CtCertifiedPhaseRoute(
            "legacy_test", "B", "hash_legacy", new[] { 1451, 1449, 1448 }, new[] { "1451->1449", "1449->1448" },
            new[]
            {
                new CtRouteWaypoint(-1614, -680, -164, 1449, true, false, 1451, injectedKey, true),
                new CtRouteWaypoint(-1623.5f, -683.5f, -164.0f, 1448, false, true, 1449, null, false),
            }, 0, 100.0, 2.0, 18.0);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;
        var dec = ctrl.EvaluateStep(7, "pLeg", legacyRoute, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -624, -164, 1435, 110.0, 15.0, ref wp);
        Assert.True(dec.EdgeFailed);
        Assert.Equal(CtLocalEdgeState.EDGE_FAILED, dec.EdgeState);
        Assert.Equal("LEGACY_1451_1449_SUPERSEDED_BY_PORTAL_CHAIN", dec.Reason);
        Assert.Equal(1, ctrl.LegacySupersededRejections);
    }

    [Fact]
    public void Gate3A_Extra_Backtrack_LateralOutOfBounds_ValidProgressCancelsRecovery_AndTimeout()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);

        // 1. Lateral fora de [-36, +36] em 1446 -> NÃO confirma!
        var ctrlLat = new PositioningV4CtLocalEdgeTraversalController();
        int wpLat = 0;
        ctrlLat.EvaluateStep(1, "pLat", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 10, -1614, -715, -164, 1451, 215, 15.0, ref wpLat);
        var decLat = ctrlLat.EvaluateStep(1, "pLat", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 15, -1720, -610, -164, 1446, 215, 15.0, ref wpLat);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, decLat.EdgeState);

        // 2. Backtrack > 18u -> rejeita confirmação e incrementa BacktrackRejections!
        var ctrlBt = new PositioningV4CtLocalEdgeTraversalController();
        int wpBt = 0;
        ctrlBt.EvaluateStep(2, "pBt", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 10, -1650, -650, -164, 1448, 215, 15.0, ref wpBt);
        ctrlBt.EvaluateStep(2, "pBt", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 12, -1614, -730, -164, 1451, 215, 15.0, ref wpBt);
        Assert.True(ctrlBt.BacktrackRejections > 0);

        // 3. Gate 3A-R1: Após desvio off-chain (1435), bypass direto para 1446 é BLOQUEADO;
        // somente reentrada limpa em 1451 limpa PendingOffChainDeviation e permite nova travessia válida!
        var ctrlRec = new PositioningV4CtLocalEdgeTraversalController();
        int wpRec = 0;
        ctrlRec.EvaluateStep(3, "pRec", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 200, 15.0, ref wpRec);
        // Entra 1 tick em 1435 -> ativa PendingOffChainDeviation + RECOVERY
        ctrlRec.EvaluateStep(3, "pRec", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 105, -1614, -624, -164, 1435, 120, 15.0, ref wpRec);
        Assert.Equal(CtPortalChainFsmState.RECOVERY, ctrlRec.GetSlotState(3)!.PortalChainState);
        Assert.True(ctrlRec.GetSlotState(3)!.PendingOffChainDeviation);
        // Tentativa de bypass direto para 1446 -> BLOQUEADA!
        var rBlocked = ctrlRec.EvaluateStep(3, "pRec", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 112, -1652, -650, -164, 1446, 215, 15.0, ref wpRec);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, rBlocked.EdgeState);
        Assert.True(ctrlRec.OffChainBypassBlocks >= 1);
        // Reentrada limpa em 1451 -> limpa PendingOffChainDeviation sem confirmar no mesmo tick
        var rReentry = ctrlRec.EvaluateStep(3, "pRec", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 116, -1614, -715, -164, 1451, 180, 15.0, ref wpRec);
        Assert.Equal("PORTAL_CHAIN_REENTRY_RESET_AT_1451", rReentry.Reason);
        Assert.False(ctrlRec.GetSlotState(3)!.PendingOffChainDeviation);
        // Nova travessia limpa 1451 -> 1448 -> 1446 -> CONFIRMA!
        ctrlRec.EvaluateStep(3, "pRec", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 120, -1626, -680, -164, 1448, 215, 15.0, ref wpRec);
        var rOk = ctrlRec.EvaluateStep(3, "pRec", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 124, -1652, -650, -164, 1446, 215, 15.0, ref wpRec);
        Assert.Equal(CtLocalEdgeState.EDGE_CONFIRMED, rOk.EdgeState);

        // 4. Timeout global do perfil (> 2500ms = 161 ticks sem reset indevido) -> EDGE_FAILED!
        var ctrlTo = new PositioningV4CtLocalEdgeTraversalController();
        int wpTo = 0;
        ctrlTo.EvaluateStep(4, "pTo", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 200, 15.0, ref wpTo);
        var decTo = ctrlTo.EvaluateStep(4, "pTo", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 270, -1614, -715, -164, 1451, 200, 15.0, ref wpTo);
        Assert.True(decTo.EdgeFailed);
        Assert.Equal("TIMEOUT", ctrlTo.GetSlotState(4)!.LastFailureCategory);
    }

    [Fact]
    public void Gate3A_22_RouteCertifierIntegration_NoDoubleActivation_Preserves1450AndOtherProfilesAnd18s()
    {
        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        Assert.Equal(1, reg.PortalChainCount); // Exclusivamente MarketDoor!

        // 1. Rota para ct_retake_b_market_window_site (1627): ativa PortalChain 1x e ZERO antigo 1451->1449!
        var marketWinSpot = new CtSpotInput("ct_retake_b_market_window_site", "B", -1776.2, -622.2, -168.0, 0.0, 8.3, true);
        var certWin = PositioningV4CtPhysicalRouteCertifier.Certify(
            nav, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            -1640f, -1910f, -268f, marketWinSpot);
        Assert.NotNull(certWin.PrimaryRoute);
        Assert.Equal(18.0, certWin.PrimaryRoute!.RouteDeadlineSeconds);
        Assert.DoesNotContain(1733, certWin.PrimaryRoute.OrderedNavAreas);
        int portalChainWps = certWin.PrimaryRoute.Waypoints.Count(w => w.ProfileKey?.RouteFamily == PositioningV4CtPortalChainProfile.MarketDoorProfileFamily);
        int legacy1449Wps = certWin.PrimaryRoute.Waypoints.Count(w => w.SourceAreaId == 1451 && w.AreaId == 1449 && w.ProfileKey != null);
        Assert.Equal(1, portalChainWps);
        Assert.Equal(0, legacy1449Wps); // Zero dupla ativação!

        // 2. Rota para ct_retake_b_kitchen_entry (1450): NÃO ativa PortalChain (intocada!)
        var kitchenSpot = new CtSpotInput("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -168.0, 160.0, 7.0, true);
        var certKit = PositioningV4CtPhysicalRouteCertifier.Certify(
            nav, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            -1640f, -1910f, -268f, kitchenSpot);
        Assert.NotNull(certKit.PrimaryRoute);
        Assert.Equal(0, certKit.PrimaryRoute!.Waypoints.Count(w => w.ProfileKey?.RouteFamily == PositioningV4CtPortalChainProfile.MarketDoorProfileFamily));
        Assert.Contains(1450, certKit.PrimaryRoute.OrderedNavAreas);

        // 3. Os 6 perfis single-edge preservados continuam registrados e inalterados
        foreach (var (s, d) in new[] { (1557, 1556), (1535, 1451), (1449, 1451), (1325, 1387), (2480, 2441), (2272, 2179) })
        {
            Assert.True(reg.TryGetProfile(PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, s, d, out var p, out bool mm));
            Assert.False(mm);
            Assert.NotNull(p);
        }
    }

    // ==================== STAGE 2 — GATE 3A-R1 (REMEDIAÇÃO CIRÚRGICA DEFEITOS CRÍTICOS #1 E #2) ====================

    [Fact]
    public void Gate3AR1_01_Legacy1451To1449_RemovedFromRegistry_AndRejectedEvenIfManuallyConstructed()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        Assert.True(PositioningV4CtEdgeProfileRegistry.IsSupersededLegacyEdge(1451, 1449));
        Assert.False(PositioningV4CtEdgeProfileRegistry.IsSupersededLegacyEdge(1449, 1451));
        Assert.False(PositioningV4CtEdgeProfileRegistry.IsSupersededLegacyEdge(1535, 1451));
        Assert.Equal("RUNTIME_DISABLED_SUPERSEDED_BY_PORTAL_CHAIN", PositioningV4CtEdgeProfileRegistry.SupersededLegacyMarketDoorStatus);

        // Registro padrão não contém 1451->1449
        Assert.False(reg.TryGetProfile(
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            1451, 1449, out var legProf, out bool mm));
        Assert.Null(legProf);
        Assert.False(mm);

        // Mesmo tentando registrar manualmente 1451->1449 em novo Registry, construtor e TryGetProfile rejeitam fail-closed
        string legDigest = CtEdgeProfileKey.ComputeEdgeDigest(
            PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, 1451, 1449, true, "MARKET_DOOR");
        var legKey = new CtEdgeProfileKey(
            PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            1451, 1449, true, legDigest, "MARKET_DOOR", PositioningV4CtEdgeProfileRegistry.ProfileVersion, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest);
        var manualLegacy = new PositioningV4CtEdgeTraversalProfile(
            legKey, CtEdgeTraversalProfileKind.EXIT_PULL_THROUGH, CtEdgeSemanticClass.WALKABLE_WITH_EXIT_PULL_THROUGH,
            new(-1614, -760, -164), new(-1614, -720, -164), new(-1614, -680, -164), new(-1614, -620, -164),
            -12, 12, 20, 18, 24, "LOCAL_RECOVERY_7_STEP_FAIL_CLOSED", 2500, new(-1614, -790, -164), "LEGACY", 15, 1.0);
        var customReg = new PositioningV4CtEdgeProfileRegistry(
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            new[] { manualLegacy });
        Assert.Equal(0, customReg.ProfileCount);
        Assert.False(customReg.TryGetProfile(
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            1451, 1449, out _, out _));

        // 6 perfis single-edge + 2 proibidos = 8 perfis no registro padrão; 1 PortalChain ativa
        Assert.Equal(8, reg.ProfileCount);
        Assert.Equal(1, reg.PortalChainCount);
    }

    [Fact]
    public void Gate3AR1_02_Certifier_RejectsTruncatedPartialAndDeviatedRoutesContaining1451To1449_FailClosed()
    {
        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();

        // Invocar BuildRouteFromAreas diretamente para rotas truncadas/parciais/desviadas com 1451->1449 sem completar 1446
        var buildMethod = typeof(PositioningV4CtPhysicalRouteCertifier).GetMethod(
            "BuildRouteFromAreas", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        Assert.NotNull(buildMethod);

        var dummySpot = new CtSpotInput("truncated_market_door", "B", -1614.0, -680.0, -164.0, 0.0, 5.0, true);
        int[][] truncatedOrDeviatedRoutes =
        {
            new[] { 1535, 1451, 1449 },
            new[] { 1535, 1451, 1449, 1448 },
            new[] { 1535, 1451, 1449, 1448, 1445 },
            new[] { 1535, 1451, 1449, 1435 },
            new[] { 1535, 1451, 1449, 1459 },
            new[] { 1451, 1449, 1446 }, // atalho pulando 1448 e 1445
        };

        foreach (var badAreas in truncatedOrDeviatedRoutes)
        {
            object?[] invokeArgs =
            {
                nav!, reg,
                PositioningV4CtEdgeProfileRegistry.MirageMapId,
                PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
                PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                -1614f, -850f, -164f, dummySpot, badAreas, 0, false
            };
            var built = buildMethod!.Invoke(null, invokeArgs);
            Assert.Null(built);
            Assert.True((bool)invokeArgs[11]!); // supersededLegacyRejected == true
        }

        // E via Certify público com destino direto na sliver 1449 (-1618, -691, -164): rejeitado fail-closed!
        var sliverSpot = new CtSpotInput("sliver_1449_invalid", "B", -1618.0, -691.0, -164.0, 0.0, 5.0, true);
        var certSliver = PositioningV4CtPhysicalRouteCertifier.Certify(
            nav!, reg,
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            -1614f, -850f, -164f, sliverSpot);
        Assert.Equal(CtPhysicalRouteCertificationStatus.REJECTED_PHYSICAL_EDGE, certSliver.Status);
        Assert.Null(certSliver.PrimaryRoute);
        Assert.Equal("LEGACY_1451_1449_SUPERSEDED_BY_PORTAL_CHAIN", certSliver.Reason);
    }

    [Fact]
    public void Gate3AR1_03_Controller_RejectsInjectedLegacy1451To1449Waypoint_WithOrWithoutProfileKey_FailClosed()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();

        // Caso A: waypoint legado 1451->1449 com ProfileKey injetado
        string legDigest = CtEdgeProfileKey.ComputeEdgeDigest(
            PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, 1451, 1449, true, "MARKET_DOOR");
        var injectedKey = new CtEdgeProfileKey(
            PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            1451, 1449, true, legDigest, "MARKET_DOOR", PositioningV4CtEdgeProfileRegistry.ProfileVersion, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest);
        var routeWithKey = new CtCertifiedPhaseRoute(
            "injected_key", "B", "h_inj_1", new[] { 1451, 1449 }, new[] { "1451->1449" },
            new[] { new CtRouteWaypoint(-1614, -620, -164, 1449, true, true, 1451, injectedKey, true) }, 0, 80.0, 1.0, 18.0);
        int wp1 = 0;
        var d1 = ctrl.EvaluateStep(10, "pInj1", routeWithKey, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 200, 15.0, ref wp1);
        Assert.True(d1.EdgeFailed);
        Assert.Equal(CtLocalEdgeState.EDGE_FAILED, d1.EdgeState);
        Assert.Equal("LEGACY_1451_1449_SUPERSEDED_BY_PORTAL_CHAIN", d1.Reason);
        Assert.Equal(0, wp1);

        // Caso B: waypoint legado 1451->1449 sem ProfileKey (tentativa de bypass por aresta direta)
        var routeNoKey = new CtCertifiedPhaseRoute(
            "injected_nokey", "B", "h_inj_2", new[] { 1451, 1449 }, new[] { "1451->1449" },
            new[] { new CtRouteWaypoint(-1614, -620, -164, 1449, false, true, 1451, null, false) }, 0, 80.0, 1.0, 18.0);
        int wp2 = 0;
        var d2 = ctrl.EvaluateStep(11, "pInj2", routeNoKey, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 200, 15.0, ref wp2);
        Assert.True(d2.EdgeFailed);
        Assert.Equal(CtLocalEdgeState.EDGE_FAILED, d2.EdgeState);
        Assert.Equal("LEGACY_1451_1449_SUPERSEDED_BY_PORTAL_CHAIN", d2.Reason);
        Assert.Equal(2, ctrl.LegacySupersededRejections);
        Assert.Equal(0, ctrl.DirectEdgeActivations);
    }

    [Theory]
    [InlineData(1449, 1435)]
    [InlineData(1448, 1459)]
    [InlineData(1448, 0)] // área desconhecida após entrada na cadeia
    public void Gate3AR1_04_PendingOffChainDeviation_BlocksBypassDirectlyTo1446_For1435_1459_AndUnknown(int midArea, int offChainArea)
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        // 1. Entra em 1451 -> midArea (1449 ou 1448)
        ctrl.EvaluateStep(1, "pByp", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 200, 15.0, ref wp);
        Assert.False(ctrl.GetSlotState(1)!.PendingOffChainDeviation);
        ctrl.EvaluateStep(1, "pByp", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1626, -680, -164, midArea, 200, 15.0, ref wp);
        Assert.False(ctrl.GetSlotState(1)!.PendingOffChainDeviation);

        // 2. Desvio off-chain (1435, 1459 ou unknown=0) -> PendingOffChainDeviation = true + RECOVERY
        var dOff = ctrl.EvaluateStep(1, "pByp", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1614, -620, -164, offChainArea, 120, 15.0, ref wp);
        Assert.True(ctrl.GetSlotState(1)!.PendingOffChainDeviation);
        Assert.Equal(CtPortalChainFsmState.RECOVERY, ctrl.GetSlotState(1)!.PortalChainState);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dOff.EdgeState);

        // 3. Tenta bypass direto para AnchorExitArea 1446 exatamente sobre ExitTarget (-1652, -650) -> PROIBIDO CONFIRMAR!
        var dBypass = ctrl.EvaluateStep(1, "pByp", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 112, -1652, -650, -164, 1446, 215, 15.0, ref wp);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dBypass.EdgeState);
        Assert.Equal(0, wp);
        Assert.Equal(0, ctrl.PortalChainConfirmations);
        Assert.True(ctrl.GetSlotState(1)!.PendingOffChainDeviation);
        Assert.True(ctrl.OffChainBypassBlocks >= 1);
    }

    [Fact]
    public void Gate3AR1_05_PendingOffChainDeviation_OnlyCleanReentryAt1451_ClearsFlag_ResetsGates_PreservesBudget_AndNeverConfirmsSameTick()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        // Entrada em 1451 no tick 100
        ctrl.EvaluateStep(1, "pReent", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 200, 15.0, ref wp);
        int enteredTick = ctrl.GetSlotState(1)!.EdgeEnteredTick;
        // Desvio para 1435 no tick 105 -> LocalRecoveryStep = 1, PendingOffChainDeviation = true
        ctrl.EvaluateStep(1, "pReent", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 105, -1614, -624, -164, 1435, 120, 15.0, ref wp);
        Assert.True(ctrl.GetSlotState(1)!.PendingOffChainDeviation);
        int recoveryStepBeforeReentry = ctrl.GetSlotState(1)!.LocalRecoveryStep;
        Assert.Equal(1, recoveryStepBeforeReentry);

        // Tentar limpar entrando em 1449, 1448, 1445 ou 1446 -> NÃO limpa PendingOffChainDeviation!
        foreach (int nonEntryArea in new[] { 1449, 1448, 1445, 1446 })
        {
            var dTry = ctrl.EvaluateStep(1, "pReent", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1640, -660, -164, nonEntryArea, 200, 15.0, ref wp);
            Assert.True(ctrl.GetSlotState(1)!.PendingOffChainDeviation);
            Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dTry.EdgeState);
        }

        // Reentrada limpa em EntryArea = 1451 -> limpa flag, reseta PortalPlaneCrossed, preserva EdgeEnteredTick e LocalRecoveryStep, NÃO confirma no mesmo tick!
        var dReentry = ctrl.EvaluateStep(1, "pReent", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 115, -1614, -715, -164, 1451, 180, 15.0, ref wp);
        var st = ctrl.GetSlotState(1)!;
        Assert.Equal("PORTAL_CHAIN_REENTRY_RESET_AT_1451", dReentry.Reason);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dReentry.EdgeState);
        Assert.False(st.PendingOffChainDeviation);
        Assert.False(st.PortalPlaneCrossed);
        Assert.Equal(enteredTick, st.EdgeEnteredTick);
        Assert.Equal(recoveryStepBeforeReentry, st.LocalRecoveryStep);
        Assert.Equal(1, ctrl.OffChainReentryResets);

        // Agora sim, nova travessia limpa 1451 -> 1448 -> 1446 confirma normalmente!
        ctrl.EvaluateStep(1, "pReent", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 120, -1626, -680, -164, 1448, 215, 15.0, ref wp);
        var dConfirm = ctrl.EvaluateStep(1, "pReent", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 124, -1652, -650, -164, 1446, 215, 15.0, ref wp);
        Assert.Equal(CtLocalEdgeState.EDGE_CONFIRMED, dConfirm.EdgeState);
        Assert.Equal(1, wp);
        Assert.Equal(1, ctrl.PortalChainConfirmations);
    }

    [Fact]
    public void Gate3AR1_06_PendingOffChainDeviation_WithoutReentry_ExhaustsPersistentRecovery_ToDeterministicEdgeFailed()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        ctrl.EvaluateStep(1, "pExh", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 200, 15.0, ref wp);
        int enteredTick = ctrl.GetSlotState(1)!.EdgeEnteredTick;
        // Desvia para 1435 no tick 101
        ctrl.EvaluateStep(1, "pExh", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 101, -1614, -624, -164, 1435, 120, 15.0, ref wp);

        // Insiste em ficar em 1446 sem reentrar em 1451: deve segurar 3 passos x 24 ticks (>= 72 ticks) e falhar deterministicamente!
        CtLocalEdgeStepDecision? failDec = null;
        int holdTicks = 0;
        for (int t = 102; t <= 220; t++)
        {
            var dec = ctrl.EvaluateStep(1, "pExh", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, t, -1652, -650, -164, 1446, 215, 15.0, ref wp);
            Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dec.EdgeState);
            Assert.Equal(enteredTick, ctrl.GetSlotState(1)!.EdgeEnteredTick);
            if (dec.Reason.Contains("RECOVERY", StringComparison.Ordinal)) holdTicks++;
            if (dec.EdgeFailed)
            {
                failDec = dec;
                break;
            }
        }
        Assert.NotNull(failDec);
        Assert.Equal(CtLocalEdgeState.EDGE_FAILED, failDec!.EdgeState);
        Assert.Equal("OFF_CHAIN_RECOVERY_EXHAUSTED", ctrl.GetSlotState(1)!.LastFailureCategory);
        Assert.True(holdTicks >= 72, $"Esperado >= 72 ticks de recovery persistente (3x24), observado {holdTicks}.");
        Assert.Equal(0, ctrl.PortalChainConfirmations);
        Assert.Equal(1, ctrl.PortalChainFailures);
    }

    [Fact]
    public void Gate3AR1_07_DirectValidTraversal_1451To1446_StillConfirmsCleanly_AndNoRegressionIn1450OrPreservedProfiles()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        // Travessia limpa completa 1451 -> 1449 -> 1448 -> 1445 -> 1446 sem desvio off-chain
        ctrl.EvaluateStep(1, "pClean", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 215, 15.0, ref wp);
        Assert.False(ctrl.GetSlotState(1)!.PendingOffChainDeviation);
        ctrl.EvaluateStep(1, "pClean", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 102, -1618, -691, -164, 1449, 215, 15.0, ref wp);
        ctrl.EvaluateStep(1, "pClean", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1626, -680, -164, 1448, 215, 15.0, ref wp);
        ctrl.EvaluateStep(1, "pClean", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 106, -1636, -666, -164, 1445, 215, 15.0, ref wp);
        var dConf = ctrl.EvaluateStep(1, "pClean", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1652, -650, -164, 1446, 215, 15.0, ref wp);
        Assert.Equal(CtLocalEdgeState.EDGE_CONFIRMED, dConf.EdgeState);
        Assert.Equal(1, wp);
        Assert.Equal(0, ctrl.OffChainBypassBlocks);
        Assert.Equal(0, ctrl.OffChainReentryResets);
    }

    // ==================== STAGE 2 — GATE 3A-R2 (COBERTURA COMPORTAMENTAL M04 E M07) ====================

    [Fact]
    public void Gate3AR2_M04A_PortalPlaneCrossedIn1448_ThenOffChain1435_BlocksConfirmationIn1446_UntilRecoveryExhausted()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        // Tick 100: Entrada em 1451
        var d100 = ctrl.EvaluateStep(1, "pM04A", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 215, 15.0, ref wp);
        var st = ctrl.GetSlotState(1)!;
        Assert.False(st.PortalPlaneCrossed);
        Assert.False(st.PendingOffChainDeviation);
        Assert.Equal(0, wp);

        // Tick 104: Cruzamento real do portal plane em 1448 (-1634, -665) -> signedProgress ~ +21.3u >= 18.0u -> PortalPlaneCrossed == true!
        var d104 = ctrl.EvaluateStep(1, "pM04A", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1634, -665, -164, 1448, 215, 15.0, ref wp);
        Assert.True(d104.SignedPortalDist >= 18.0, $"Esperado signedProgress >= 18.0u, obtido {d104.SignedPortalDist:F2}");
        Assert.True(st.PortalPlaneCrossed);
        Assert.False(st.PendingOffChainDeviation);
        Assert.Equal(2, st.HighestChainSeqIndexObserved);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, d104.EdgeState);

        // Tick 108: Desvio off-chain para 1435 -> PendingOffChainDeviation == true + RECOVERY
        var d108 = ctrl.EvaluateStep(1, "pM04A", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1614, -624, -164, 1435, 120, 15.0, ref wp);
        Assert.True(st.PendingOffChainDeviation);
        Assert.True(st.PortalPlaneCrossed);
        Assert.Equal(CtPortalChainFsmState.RECOVERY, st.PortalChainState);
        Assert.Equal(1, st.LocalRecoveryStep);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, d108.EdgeState);

        // Tick 112: Chegada a 1446 exatamente sobre ExitTarget (-1652, -650) com PortalPlaneCrossed==true prévio -> BLOQUEADO!
        var d112 = ctrl.EvaluateStep(1, "pM04A", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 112, -1652, -650, -164, 1446, 215, 15.0, ref wp);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, d112.EdgeState);
        Assert.Equal(0, wp);
        Assert.Equal(0, ctrl.PortalChainConfirmations);
        Assert.True(st.PendingOffChainDeviation);
        Assert.True(ctrl.OffChainBypassBlocks >= 1);
        Assert.Equal(chain.AlignmentTarget.X, d112.SteeringTarget.X);
        Assert.Equal(chain.AlignmentTarget.Y, d112.SteeringTarget.Y);

        // Continuar insistindo em 1446 sem reentrar em 1451 -> recovery persistente (3x24) -> EDGE_FAILED (OFF_CHAIN_RECOVERY_EXHAUSTED)
        CtLocalEdgeStepDecision? failedDec = null;
        for (int t = 113; t <= 220; t++)
        {
            var dec = ctrl.EvaluateStep(1, "pM04A", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, t, -1652, -650, -164, 1446, 215, 15.0, ref wp);
            Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dec.EdgeState);
            if (dec.EdgeFailed)
            {
                failedDec = dec;
                break;
            }
        }
        Assert.NotNull(failedDec);
        Assert.Equal(CtLocalEdgeState.EDGE_FAILED, failedDec!.EdgeState);
        Assert.Equal("OFF_CHAIN_RECOVERY_EXHAUSTED", st.LastFailureCategory);
        Assert.Equal(0, ctrl.PortalChainConfirmations);
    }

    [Fact]
    public void Gate3AR2_M04B_PortalPlaneCrossedIn1445_ThenOffChain1459_BlocksConfirmationIn1446()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        ctrl.EvaluateStep(2, "pM04B", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 215, 15.0, ref wp);
        var st = ctrl.GetSlotState(2)!;

        // Cruzamento válido em 1445 (-1636, -666) -> signedProgress ~ +21.34u >= 18.0u -> PortalPlaneCrossed == true
        var d1445 = ctrl.EvaluateStep(2, "pM04B", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1636, -666, -164, 1445, 215, 15.0, ref wp);
        Assert.True(d1445.SignedPortalDist >= 18.0);
        Assert.True(st.PortalPlaneCrossed);
        Assert.Equal(3, st.HighestChainSeqIndexObserved);

        // Desvio para 1459
        ctrl.EvaluateStep(2, "pM04B", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1614, -616, -164, 1459, 120, 15.0, ref wp);
        Assert.True(st.PendingOffChainDeviation);
        Assert.Equal(CtPortalChainFsmState.RECOVERY, st.PortalChainState);

        // Chegada em 1446 sobre ExitTarget -> confirmação estritamente bloqueada apesar de PortalPlaneCrossed==true e signedProgress >= 18u!
        var d1446 = ctrl.EvaluateStep(2, "pM04B", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 112, -1652, -650, -164, 1446, 215, 15.0, ref wp);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, d1446.EdgeState);
        Assert.Equal(0, wp);
        Assert.Equal(0, ctrl.PortalChainConfirmations);
        Assert.Equal("OFF_CHAIN_BYPASS_BLOCKED", st.LastFailureCategory);
        Assert.True(st.PendingOffChainDeviation);
        Assert.True(ctrl.OffChainBypassBlocks >= 1);
    }

    [Fact]
    public void Gate3AR2_M04C_PortalPlaneCrossedIn1448_ThenUnknownArea_BlocksIn1446_ConfirmsOnlyAfterReentryAndNewTraversal()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        ctrl.EvaluateStep(3, "pM04C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 215, 15.0, ref wp);
        var st = ctrl.GetSlotState(3)!;

        // Cruzamento válido em 1448 -> PortalPlaneCrossed == true
        ctrl.EvaluateStep(3, "pM04C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1634, -665, -164, 1448, 215, 15.0, ref wp);
        Assert.True(st.PortalPlaneCrossed);

        // Desvio para área desconhecida (0)
        ctrl.EvaluateStep(3, "pM04C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1640, -655, -164, 0, 120, 15.0, ref wp);
        Assert.True(st.PendingOffChainDeviation);

        // Posição no ExitTarget em 1446 -> NÃO confirma por proximidade!
        var dBlk = ctrl.EvaluateStep(3, "pM04C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 112, -1652, -650, -164, 1446, 215, 15.0, ref wp);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dBlk.EdgeState);
        Assert.True(st.PendingOffChainDeviation);
        Assert.Equal(0, wp);

        // Reentrada limpa em 1451 + nova travessia completa -> CONFIRMA!
        var dRe = ctrl.EvaluateStep(3, "pM04C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 116, -1614, -715, -164, 1451, 180, 15.0, ref wp);
        Assert.Equal("PORTAL_CHAIN_REENTRY_RESET_AT_1451", dRe.Reason);
        Assert.False(st.PendingOffChainDeviation);
        Assert.False(st.PortalPlaneCrossed);

        ctrl.EvaluateStep(3, "pM04C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 120, -1634, -665, -164, 1448, 215, 15.0, ref wp);
        var dOk = ctrl.EvaluateStep(3, "pM04C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 124, -1652, -650, -164, 1446, 215, 15.0, ref wp);
        Assert.Equal(CtLocalEdgeState.EDGE_CONFIRMED, dOk.EdgeState);
        Assert.Equal(1, wp);
        Assert.Equal(1, ctrl.PortalChainConfirmations);
    }

    [Fact]
    public void Gate3AR2_M07A_PortalPlaneCrossedTrue_ThenOffChain1435_ReentryAt1451_ActivelyResetsPortalPlaneCrossedTrueToFalse()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        ctrl.EvaluateStep(4, "pM07A", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 215, 15.0, ref wp);
        var st = ctrl.GetSlotState(4)!;
        int enteredTick = st.EdgeEnteredTick;

        // 1445 (-1636, -666) -> eleva PortalPlaneCrossed == true pelo fluxo real!
        ctrl.EvaluateStep(4, "pM07A", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1636, -666, -164, 1445, 215, 15.0, ref wp);
        Assert.True(st.PortalPlaneCrossed);
        Assert.Equal(3, st.HighestChainSeqIndexObserved);
        Assert.True(st.MaxSignedDistObserved >= 18.0);
        Assert.True(st.ProgressWindow.Count > 0);

        // Desvio para 1435 -> PendingOffChainDeviation == true, LocalRecoveryStep == 1, PortalPlaneCrossed ainda true
        ctrl.EvaluateStep(4, "pM07A", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1614, -624, -164, 1435, 120, 15.0, ref wp);
        Assert.True(st.PendingOffChainDeviation);
        Assert.True(st.PortalPlaneCrossed);
        int recStepBefore = st.LocalRecoveryStep;
        Assert.Equal(1, recStepBefore);

        // Reentrada em 1451 -> transição real PortalPlaneCrossed: true -> false + reset completo de gates
        var dRe = ctrl.EvaluateStep(4, "pM07A", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 114, -1614, -715, -164, 1451, 180, 15.0, ref wp);
        Assert.Equal("PORTAL_CHAIN_REENTRY_RESET_AT_1451", dRe.Reason);
        Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dRe.EdgeState);
        Assert.False(st.PendingOffChainDeviation);
        Assert.False(st.PortalPlaneCrossed); // Mata M07 diretamente (transição real true -> false)!
        Assert.Equal(0, st.HighestChainSeqIndexObserved);
        Assert.True(double.IsNegativeInfinity(st.MaxSignedDistObserved));
        Assert.True(double.IsNegativeInfinity(st.LastSignedDist));
        Assert.Empty(st.ProgressWindow);
        Assert.Equal(enteredTick, st.EdgeEnteredTick);
        Assert.Equal(recStepBefore, st.LocalRecoveryStep);
        Assert.Equal(0, wp);
    }

    [Fact]
    public void Gate3AR2_M07B_AfterReentryAt1451_DirectArrivalIn1446WithoutNewPortalCrossing_DoesNotConfirm_CanonicalAndParameterized()
    {
        // Parte 1 — Perfil canônico CreateMarketDoorMirageR1()
        {
            var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
            var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
            var route = BuildMarketDoorPortalChainRoute(chain);
            var ctrl = new PositioningV4CtLocalEdgeTraversalController();
            int wp = 0;

            ctrl.EvaluateStep(5, "pM07B1", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 215, 15.0, ref wp);
            ctrl.EvaluateStep(5, "pM07B1", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1636, -666, -164, 1445, 215, 15.0, ref wp);
            Assert.True(ctrl.GetSlotState(5)!.PortalPlaneCrossed);
            ctrl.EvaluateStep(5, "pM07B1", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1614, -624, -164, 1435, 120, 15.0, ref wp);
            ctrl.EvaluateStep(5, "pM07B1", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 114, -1614, -715, -164, 1451, 180, 15.0, ref wp);

            // Chegada direta em 1446 (-1630, -674) com signedProgress ~ +11.45u < 18.0u -> NÃO confirma!
            var dNoCross = ctrl.EvaluateStep(5, "pM07B1", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 118, -1630, -674, -164, 1446, 215, 15.0, ref wp);
            Assert.True(dNoCross.SignedPortalDist < 18.0);
            Assert.False(ctrl.GetSlotState(5)!.PortalPlaneCrossed);
            Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dNoCross.EdgeState);
            Assert.Equal(0, wp);
        }

        // Parte 2 — Instância pública parametrizada: MinSignedProgressU = 28.0 > MinForwardProgress = 18.0
        // Prova puramente comportamental: se M07 preservar PortalPlaneCrossed == true antigo, o ponto (-1635, -665)
        // com signedProgress ~ +21.75u (>= 18.0 e < 28.0) em 1446 confirmaria falsamente EDGE_CONFIRMED!
        {
            var baseChain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
            var baseGate = baseChain.PortalPlanes[0];
            var paramChain = new PositioningV4CtPortalChainProfile(
                profileKey: baseChain.ProfileKey,
                entryArea: baseChain.EntryArea,
                orderedTransitAreas: baseChain.OrderedTransitAreas,
                anchorExitArea: baseChain.AnchorExitArea,
                anchorExitRole: baseChain.AnchorExitRole,
                explicitAreaRoles: new Dictionary<int, CtNavAreaSemanticRole>(baseChain.ExplicitAreaRoles),
                alignmentTarget: baseChain.AlignmentTarget,
                crossingTargets: baseChain.CrossingTargets,
                exitTarget: baseChain.ExitTarget,
                portalPlanes: new[] { new CtPortalPlaneGate(baseGate.PlanePoint, baseGate.NormalX, baseGate.NormalY, 28.0) },
                lateralCorridors: baseChain.LateralCorridors,
                minForwardProgress: 18.0,
                maxBacktrack: baseChain.MaxBacktrack,
                localTimeoutMs: baseChain.LocalTimeoutMs,
                recoveryPolicy: baseChain.RecoveryPolicy,
                confirmationPolicy: baseChain.ConfirmationPolicy,
                anchorPolygonContainmentValidator: PositioningV4CtPortalChainProfile.IsPointInsideMirageArea1446);

            var paramReg = new PositioningV4CtEdgeProfileRegistry(
                PositioningV4CtEdgeProfileRegistry.MirageMapId,
                PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
                PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                Array.Empty<PositioningV4CtEdgeTraversalProfile>(),
                forbiddenAreas: new[] { 1733 },
                portalChains: new[] { paramChain });
            var paramRoute = BuildMarketDoorPortalChainRoute(paramChain);
            var ctrl = new PositioningV4CtLocalEdgeTraversalController();
            int wp = 0;

            // 1. Entrada em 1451
            ctrl.EvaluateStep(6, "pM07B2", paramRoute, null, paramReg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 215, 15.0, ref wp);
            // 2. Cruzamento inicial >= 28.0u em 1445 (-1642, -658 -> signedProgress ~ +31.24u) -> PortalPlaneCrossed == true
            var dInitCross = ctrl.EvaluateStep(6, "pM07B2", paramRoute, null, paramReg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1642, -658, -164, 1445, 215, 15.0, ref wp);
            Assert.True(dInitCross.SignedPortalDist >= 28.0);
            Assert.True(ctrl.GetSlotState(6)!.PortalPlaneCrossed);
            // 3. Desvio off-chain para 1435
            ctrl.EvaluateStep(6, "pM07B2", paramRoute, null, paramReg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1614, -624, -164, 1435, 120, 15.0, ref wp);
            // 4. Reentrada limpa em 1451
            var dRe = ctrl.EvaluateStep(6, "pM07B2", paramRoute, null, paramReg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 114, -1614, -715, -164, 1451, 180, 15.0, ref wp);
            Assert.Equal("PORTAL_CHAIN_REENTRY_RESET_AT_1451", dRe.Reason);
            // 5. Chegada direta em 1446 (-1635, -665) -> signedProgress ~ +21.75u (>= 18.0 e < 28.0), lateral ~ +1.28u válido!
            var dDirect1446 = ctrl.EvaluateStep(6, "pM07B2", paramRoute, null, paramReg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 118, -1635, -665, -164, 1446, 215, 15.0, ref wp);
            Assert.True(dDirect1446.SignedPortalDist >= 18.0 && dDirect1446.SignedPortalDist < 28.0, $"Esperado 18 <= signedProgress < 28, obtido {dDirect1446.SignedPortalDist:F2}");
            Assert.True(Math.Abs(dDirect1446.LateralOffset) <= 36.0);
            Assert.False(ctrl.GetSlotState(6)!.PortalPlaneCrossed);
            Assert.NotEqual(CtLocalEdgeState.EDGE_CONFIRMED, dDirect1446.EdgeState); // Mata M07 por consequência comportamental de EDGE_CONFIRMED!
            Assert.Equal(0, wp);
            Assert.Equal(0, ctrl.PortalChainConfirmations);
        }
    }

    [Fact]
    public void Gate3AR2_M07C_AfterReentryAt1451_FullNewValidTraversalAndPortalCrossing_ConfirmsIn1446()
    {
        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        var route = BuildMarketDoorPortalChainRoute(chain);
        var ctrl = new PositioningV4CtLocalEdgeTraversalController();
        int wp = 0;

        // 1. Travessia inicial até PortalPlaneCrossed == true -> desvio 1435 -> reentrada em 1451
        ctrl.EvaluateStep(7, "pM07C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 100, -1614, -715, -164, 1451, 215, 15.0, ref wp);
        ctrl.EvaluateStep(7, "pM07C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 104, -1636, -666, -164, 1445, 215, 15.0, ref wp);
        Assert.True(ctrl.GetSlotState(7)!.PortalPlaneCrossed);
        ctrl.EvaluateStep(7, "pM07C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 108, -1614, -624, -164, 1435, 120, 15.0, ref wp);
        var dRe = ctrl.EvaluateStep(7, "pM07C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 114, -1614, -715, -164, 1451, 180, 15.0, ref wp);
        Assert.Equal("PORTAL_CHAIN_REENTRY_RESET_AT_1451", dRe.Reason);
        Assert.False(ctrl.GetSlotState(7)!.PortalPlaneCrossed);

        // 2. Nova sequência válida completa 1451 -> 1449 -> 1448 -> 1445 (reestabelece PortalPlaneCrossed == true) -> 1446
        ctrl.EvaluateStep(7, "pM07C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 118, -1618, -691, -164, 1449, 215, 15.0, ref wp);
        ctrl.EvaluateStep(7, "pM07C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 120, -1626, -680, -164, 1448, 215, 15.0, ref wp);
        ctrl.EvaluateStep(7, "pM07C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 122, -1636, -666, -164, 1445, 215, 15.0, ref wp);
        Assert.True(ctrl.GetSlotState(7)!.PortalPlaneCrossed);

        var dConf = ctrl.EvaluateStep(7, "pM07C", route, null, reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, 125, -1652, -650, -164, 1446, 215, 15.0, ref wp);
        Assert.Equal(CtLocalEdgeState.EDGE_CONFIRMED, dConf.EdgeState);
        Assert.Equal(1, wp);
        Assert.Equal(1, ctrl.PortalChainConfirmations);
    }

    // =========================================================================
    // STAGE 2 — MACROFASE D & F: 2o SPOT B (1868) + CT FULL-TEAM 2A-1Mid-2B
    // =========================================================================

    [Fact]
    public void Stage2SecondBSpot_01_CertifiedScope_HasExact5ActiveSpots_2A_1Mid_2B_With1868And1450()
    {
        Assert.Equal(5, PositioningV4CtActiveScope.ActiveCertifiedSpotSet.Count);
        Assert.True(PositioningV4CtActiveScope.IsSpotActive("a_triple_box_hold"));
        Assert.True(PositioningV4CtActiveScope.IsSpotActive("ct_retake_a_ticket_hold_ramp"));
        Assert.True(PositioningV4CtActiveScope.IsSpotActive("mid_connector_top_hold_underpass"));
        Assert.True(PositioningV4CtActiveScope.IsSpotActive("ct_b_site_market_crossfire_1868"));
        Assert.True(PositioningV4CtActiveScope.IsSpotActive("ct_retake_b_kitchen_entry"));
        Assert.Equal(CtSpotScopeClassification.EXCLUDED_DEADLINE, PositioningV4CtActiveScope.GetClassification("b_forest_bench_hold_apps"));
        Assert.False(PositioningV4CtActiveScope.IsSpotActive("b_forest_bench_hold_apps"));
    }

    [Fact]
    public void Stage2SecondBSpot_02_MapProfile_Contains1868_WithValidGeometry_AndPreserves1450()
    {
        string repoRoot = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string mpPath = System.IO.Path.Combine(repoRoot, "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        Assert.True(System.IO.File.Exists(mpPath), $"MapProfile missing at {mpPath}");

        using var doc = System.Text.Json.JsonDocument.Parse(System.IO.File.ReadAllText(mpPath));
        var spots = doc.RootElement.GetProperty("spots").EnumerateArray().ToList();
        Assert.True(spots.Count >= 54);

        var spot1868 = spots.Single(s => s.GetProperty("id").GetString() == "ct_b_site_market_crossfire_1868");
        var spot1450 = spots.Single(s => s.GetProperty("id").GetString() == "ct_retake_b_kitchen_entry");

        double x1868 = spot1868.GetProperty("x").GetDouble();
        double y1868 = spot1868.GetProperty("y").GetDouble();
        double x1450 = spot1450.GetProperty("x").GetDouble();
        double y1450 = spot1450.GetProperty("y").GetDouble();

        double dist = Math.Sqrt((x1868 - x1450) * (x1868 - x1450) + (y1868 - y1450) * (y1868 - y1450));
        Assert.True(dist >= 150.0, $"Expected dist >= 150u, got {dist}");
        Assert.Equal("B", spot1868.GetProperty("associated_bombsite").GetString());
        Assert.Equal("AGENT_REVIEWED_STAGE2_CANDIDATE", spot1868.GetProperty("validation_status").GetString());
        Assert.Equal(-1579.2, x1450, 1);
        Assert.Equal(-722.6, y1450, 1);
    }

    [Fact]
    public void Stage2SecondBSpot_03_RouteCertifier_Certifies1868ViaPortalChain_ZeroLegacy1451To1449_AndZero1733()
    {
        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);

        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var spot1868 = new CtSpotInput("ct_b_site_market_crossfire_1868", "B", -2080.0, -544.0, -164.0, 81.8, 11.63, true);
        var cert = PositioningV4CtPhysicalRouteCertifier.Certify(
            nav!, reg,
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            -1640f, -1910f, -268f, spot1868);

        Assert.NotNull(cert.PrimaryRoute);
        Assert.Equal(18.0, cert.PrimaryRoute!.RouteDeadlineSeconds);
        Assert.DoesNotContain(1733, cert.PrimaryRoute.OrderedNavAreas);
        Assert.Equal(1, cert.PrimaryRoute.Waypoints.Count(w => w.ProfileKey?.RouteFamily == PositioningV4CtPortalChainProfile.MarketDoorProfileFamily));
        Assert.Equal(0, cert.PrimaryRoute.Waypoints.Count(w => w.SourceAreaId == 1451 && w.AreaId == 1449 && w.ProfileKey != null));
        Assert.True(cert.PrimaryRoute.EstimatedP95Seconds <= 18.0);
    }

    [Fact]
    public void Stage2SecondBSpot_04_RouteCertifier_Preserves1450_WithoutPortalChainActivation()
    {
        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);

        var reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        var spot1450 = new CtSpotInput("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -168.0, 160.0, 5.8, true);
        var cert = PositioningV4CtPhysicalRouteCertifier.Certify(
            nav!, reg,
            PositioningV4CtEdgeProfileRegistry.MirageMapId,
            PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256,
            PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            -1640f, -1910f, -268f, spot1450);

        Assert.NotNull(cert.PrimaryRoute);
        Assert.Equal(0, cert.PrimaryRoute!.Waypoints.Count(w => w.ProfileKey?.RouteFamily == PositioningV4CtPortalChainProfile.MarketDoorProfileFamily));
        Assert.Contains(1450, cert.PrimaryRoute.OrderedNavAreas);
    }

    [Fact]
    public void Stage2SecondBSpot_05_Standard2A1Mid2B_AllocatesExact5DistinctCertifiedSpots_ZeroCollisions()
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(1, "de_mirage", "snap_s2", FiveCtBots(), CertifiedSpots(), ActiveFlags(), targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B, enforceCertifiedActiveScope: true);
        Assert.NotNull(plan);
        Assert.Equal(CtTeamIntent.STANDARD_2A_1MID_2B, plan!.Intent);
        Assert.Equal(5, plan.Members.Count);

        var assignedSpots = plan.Members.Select(m => m.TargetSpotId).ToList();
        Assert.Equal(5, assignedSpots.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.All(assignedSpots, s => Assert.True(PositioningV4CtActiveScope.IsSpotActive(s)));
        Assert.Contains("ct_b_site_market_crossfire_1868", assignedSpots);
        Assert.Contains("ct_retake_b_kitchen_entry", assignedSpots);
        Assert.Equal(2, plan.CountA);
        Assert.Equal(1, plan.CountMid);
        Assert.Equal(2, plan.CountB);
    }

    [Fact]
    public void Stage2FullTeam_06_TwoCtB_ComplementaryDistance_AndZeroFriendlyBlocking()
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(2, "de_mirage", "snap_2b", FiveCtBots(), CertifiedSpots(), ActiveFlags(), targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B, enforceCertifiedActiveScope: true);
        Assert.NotNull(plan);
        var bMembers = plan!.Members.Where(m => m.TargetSector == "B").ToList();
        Assert.Equal(2, bMembers.Count);
        double sep = Math.Sqrt(Math.Pow(bMembers[0].TargetX - bMembers[1].TargetX, 2) + Math.Pow(bMembers[0].TargetY - bMembers[1].TargetY, 2));
        Assert.True(sep >= 150.0, $"B pair separation must be >= 150u, got {sep}");
        Assert.NotEqual(bMembers[0].TargetSpotId, bMembers[1].TargetSpotId);
        Assert.All(bMembers, m => Assert.True(m.WatchIntent.FriendlyObstructionClear));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    public void Stage2FullTeam_07_MemberLoss_AllFiveRoles_TriggersDeterministicReplan_AndPreservesAuthority(int deadSlot)
    {
        var planner = new PositioningV4CtFullTeamPlanner();
        var members = FiveCtBots();
        var initPlan = planner.BuildFreezeTimePlan(3, "de_mirage", "snap_init", members, CertifiedSpots(), ActiveFlags(), targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B, enforceCertifiedActiveScope: true);
        Assert.NotNull(initPlan);

        var survivors = members.Where(m => m.Slot != deadSlot).ToList();
        Assert.Equal(4, survivors.Count);
        var replan = planner.BuildFreezeTimePlan(3, "de_mirage", "snap_replan", survivors, CertifiedSpots(), ActiveFlags(), targetParticipants: 4, enforceCertifiedActiveScope: true);
        Assert.NotNull(replan);
        Assert.Equal(4, replan!.Members.Count);
        Assert.Equal(4, replan.Members.Select(m => m.TargetSpotId).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain(replan.Members, m => m.Slot == deadSlot);
    }

    [Fact]
    public void Stage2FullTeam_08_AtomicCommit_5Of5_ExclusiveMovementAuthority_AndRollback()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var plan = coord.Planner.BuildFreezeTimePlan(4, "de_mirage", "snap_auth", FiveCtBots(), CertifiedSpots(), ActiveFlags(), targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B, enforceCertifiedActiveScope: true)!;
        Assert.True(coord.TryCommitFreezePlan(plan, tick: 1500));
        Assert.True(coord.IsActive);
        Assert.Equal(5, coord.ActiveLeaseCount);
        Assert.Equal(5, coord.ActiveWeaponOwnerCount);
        Assert.Equal(5, coord.ActiveReservationCount);
        coord.OnRoundEndOrUnload(1600, "TEST_CLEANUP");
        Assert.False(coord.IsActive);
        Assert.Equal(0, coord.ActiveLeaseCount);
    }

    [Fact]
    public void Stage2FullTeam_09_RetakeA_And_RetakeB_ShadowContract_And_RoundReset()
    {
        Assert.True(PositioningV4CtActiveScope.IsIntentionShadowOnly(CtTeamIntent.A_RETAKE));
        Assert.True(PositioningV4CtActiveScope.IsIntentionShadowOnly(CtTeamIntent.B_RETAKE));
        Assert.True(PositioningV4CtActiveScope.IsIntentionExecutable(CtTeamIntent.STANDARD_2A_1MID_2B));

        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(5, "de_mirage", "snap_retake", FiveCtBots(), CertifiedSpots(), ActiveFlags(), 5)!;
        var kits = new Dictionary<int, bool> { [1] = true, [2] = false, [3] = true, [4] = false, [5] = false };

        var plantedA = new CtInformationSnapshot(2000, 100.0, true, false, true, false, false, true, false, true, true, "A", 4, false);
        var shadowA = PositioningV4CtFullTeamPlanner.EvaluateRetakeDefuseShadow(plan, plantedA, kits, bombTimeRemainingS: 30.0);
        Assert.NotNull(shadowA);
        Assert.Equal("SHADOW_ONLY", shadowA!.Mode);
        Assert.Equal(CtTeamIntent.A_RETAKE, shadowA.ProposalIntent);

        var plantedB = new CtInformationSnapshot(2000, 100.0, true, false, true, false, false, true, false, true, true, "B", 4, false);
        var shadowB = PositioningV4CtFullTeamPlanner.EvaluateRetakeDefuseShadow(plan, plantedB, kits, bombTimeRemainingS: 30.0);
        Assert.NotNull(shadowB);
        Assert.Equal("SHADOW_ONLY", shadowB!.Mode);
        Assert.Equal(CtTeamIntent.B_RETAKE, shadowB.ProposalIntent);
    }

    [Fact]
    public void Stage2FullTeam_10_MultiRoundStability_10ConsecutiveRounds_ZeroStateLeak()
    {
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        var members = FiveCtBots();
        var cat = CertifiedSpots();

        for (int r = 1; r <= 10; r++)
        {
            coord.OnRoundEndOrUnload(r * 1000 - 1, $"ROUND_{r}_START");
            Assert.False(coord.IsActive);
            Assert.Equal(0, coord.ActiveLeaseCount);
            var plan = coord.Planner.BuildFreezeTimePlan(r, "de_mirage", $"snap_r{r}", members, cat, ActiveFlags(), targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B, enforceCertifiedActiveScope: true);
            Assert.NotNull(plan);
            Assert.True(coord.TryCommitFreezePlan(plan!, tick: r * 1000));
            Assert.Equal(5, coord.ActiveLeaseCount);
            Assert.Contains(plan!.Members, m => m.TargetSpotId == "ct_b_site_market_crossfire_1868");
            Assert.Contains(plan.Members, m => m.TargetSpotId == "ct_retake_b_kitchen_entry");
        }
        coord.OnRoundEndOrUnload(11000, "FINAL_CLEANUP");
        Assert.Equal(0, coord.ActiveLeaseCount);
    }
}
