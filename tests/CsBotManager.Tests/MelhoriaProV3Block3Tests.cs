using System;
using System.Collections.Generic;
using System.Linq;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.Domain;
using CsBotManager.PositioningV4;
using CsBotManager.Tactics;
using Xunit;

namespace CsBotManager.Tests;

public sealed class MelhoriaProV3Block3Tests
{
    // =========================================================================
    // T2 — FormationSeatAllocator (10 testes + GATE T2 vs enumeração completa)
    // =========================================================================

    private static float ReferenceMinimumCost(
        IReadOnlyList<FormationSeat> freeSeats,
        IReadOnlyList<RealRosterMember> bots,
        Func<RealRosterMember, FormationSeat, float>? travelCostFn,
        IReadOnlyDictionary<int, IReadOnlySet<ResolvedSite>>? allowedSitesByBotSlot = null)
    {
        int k = Math.Min(bots.Count, freeSeats.Count);
        float best = float.PositiveInfinity;
        var used = new bool[freeSeats.Count];

        void Enumerate(int bi, float acc)
        {
            if (bi == k)
            {
                if (acc < best) best = acc;
                return;
            }
            for (int si = 0; si < freeSeats.Count; si++)
            {
                if (used[si]) continue;
                if (allowedSitesByBotSlot != null && allowedSitesByBotSlot.TryGetValue(bots[bi].Slot, out var allowed) && !allowed.Contains(freeSeats[si].Site))
                    continue;
                used[si] = true;
                Enumerate(bi + 1, acc + FormationSeatAllocator.ComputeAssignmentCost(bots[bi], freeSeats[si], travelCostFn));
                used[si] = false;
            }
        }
        Enumerate(0, 0f);
        return best;
    }

    private static float ActualCostOf(
        SeatAllocationResult res,
        Func<RealRosterMember, FormationSeat, float>? travelCostFn)
    {
        return res.Entries
            .Where(e => !e.IsUnfilledGap && !e.IsHumanOccupied && e.Occupant != null)
            .Sum(e => FormationSeatAllocator.ComputeAssignmentCost(e.Occupant!, e.Seat, travelCostFn));
    }

    [Fact]
    public void T2_01_PositiveTravelCost_MatchesReferenceOptimum()
    {
        var bots = new List<RealRosterMember>
        {
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, false, false, null),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, false, false, null),
            new(3, false, true, CsTeam.CounterTerrorist, "B3", 0, 0, 0, false, false, null),
            new(4, false, true, CsTeam.CounterTerrorist, "B4", 0, 0, 0, false, false, null),
            new(5, false, true, CsTeam.CounterTerrorist, "B5", 0, 0, 0, false, false, null),
        };
        float Travel(RealRosterMember b, FormationSeat s) => MathF.Abs(b.Slot * 10 - s.SeatId.Length * 3);

        var res = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, bots, Array.Empty<HumanSeatClaim>(), "de_mirage", Travel);
        float expected = ReferenceMinimumCost(FormationSeatAllocator.DefaultCt212Seats, bots, Travel);
        Assert.True(res.IsValid);
        Assert.Equal(expected, ActualCostOf(res, Travel), 3);
    }

    [Fact]
    public void T2_02_NegativeAwpBonus_AssignsAwpToMidController()
    {
        var bots = new List<RealRosterMember>
        {
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, false, false, BotRole.Anchor),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, false, false, BotRole.Rotator),
            new(3, false, true, CsTeam.CounterTerrorist, "B3", 0, 0, 0, false, false, BotRole.EntryFragger),
            new(4, false, true, CsTeam.CounterTerrorist, "B4", 0, 0, 0, false, false, BotRole.Rotator),
            new(5, false, true, CsTeam.CounterTerrorist, "AwpBot", 0, 0, 0, true, false, BotRole.AWPer),
        };
        var res = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, bots, Array.Empty<HumanSeatClaim>(), "de_mirage");
        Assert.True(res.IsValid);
        var awpEntry = res.Entries.Single(e => e.Occupant?.Slot == 5);
        Assert.Equal(CtFormationRole.Mid_Controller, awpEntry.Seat.FormationRole);
    }

    [Fact]
    public void T2_03_OptimalFormationPreviouslyPrunedByNegativeBonus_MatchesFullEnumeration()
    {
        // Cenário adversarial: o bot AWP é o ÚLTIMO da lista e tem travelCost maior nos assentos iniciais,
        // mas ganha -120f no Mid_Controller — a poda ingênua `accCost >= bestCost` descartava este ótimo!
        var bots = new List<RealRosterMember>
        {
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, false, false, BotRole.Anchor),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, false, false, BotRole.Rotator),
            new(3, false, true, CsTeam.CounterTerrorist, "B3", 0, 0, 0, false, false, BotRole.EntryFragger),
            new(4, false, true, CsTeam.CounterTerrorist, "B4", 0, 0, 0, false, false, BotRole.Rotator),
            new(9, false, true, CsTeam.CounterTerrorist, "LateAWP", 0, 0, 0, true, false, BotRole.AWPer),
        };
        float Travel(RealRosterMember b, FormationSeat s)
        {
            if (b.Slot == 1 && s.FormationRole == CtFormationRole.Mid_Controller) return 10f;
            if (b.Slot == 9 && s.FormationRole == CtFormationRole.Mid_Controller) return 50f;
            if (b.Slot == 9) return 30f;
            return 25f;
        }
        var res = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, bots, Array.Empty<HumanSeatClaim>(), "de_mirage", Travel);
        float expected = ReferenceMinimumCost(FormationSeatAllocator.DefaultCt212Seats, bots, Travel);
        Assert.True(res.IsValid);
        Assert.Equal(expected, ActualCostOf(res, Travel), 3);
        Assert.Equal(CtFormationRole.Mid_Controller, res.Entries.Single(e => e.Occupant?.Slot == 9).Seat.FormationRole);
    }

    [Fact]
    public void T2_04_FourBotsAndOneHumanCt_ZeroDuplication()
    {
        var members = new List<RealRosterMember>
        {
            new(10, true, true, CsTeam.CounterTerrorist, "HumanMid", 0, 0, 0, false, false, null),
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, false, false, null),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, false, false, null),
            new(3, false, true, CsTeam.CounterTerrorist, "B3", 0, 0, 0, false, false, null),
            new(4, false, true, CsTeam.CounterTerrorist, "B4", 0, 0, 0, false, false, null),
        };
        var claims = new[] { new HumanSeatClaim(10, 1UL, ResolvedSite.Mid, "mid", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage") };
        var res = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, members, claims, "de_mirage");
        Assert.True(res.IsValid);
        Assert.Empty(res.UnfilledSeats);
        Assert.Single(res.Entries, e => e.IsHumanOccupied && e.Occupant?.Slot == 10 && e.Seat.Site == ResolvedSite.Mid);
        Assert.Equal(4, res.Entries.Count(e => !e.IsHumanOccupied && !e.IsUnfilledGap));
    }

    [Fact]
    public void T2_05_ThreeBotsAndTwoHumansCt_BothHumansReserved()
    {
        var members = new List<RealRosterMember>
        {
            new(10, true, true, CsTeam.CounterTerrorist, "H1", 0, 0, 0, false, false, null),
            new(11, true, true, CsTeam.CounterTerrorist, "H2", 0, 0, 0, false, false, null),
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, false, false, null),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, true, false, BotRole.AWPer),
            new(3, false, true, CsTeam.CounterTerrorist, "B3", 0, 0, 0, false, false, null),
        };
        var claims = new[]
        {
            new HumanSeatClaim(10, 1UL, ResolvedSite.A, "ct_a1_anchor", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage"),
            new HumanSeatClaim(11, 2UL, ResolvedSite.B, "ct_b1_anchor", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage"),
        };
        var res = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, members, claims, "de_mirage");
        Assert.True(res.IsValid);
        Assert.Empty(res.UnfilledSeats);
        Assert.Equal(2, res.Entries.Count(e => e.IsHumanOccupied));
        Assert.Equal(CtFormationRole.Mid_Controller, res.Entries.Single(e => e.Occupant?.Slot == 2).Seat.FormationRole);
    }

    [Fact]
    public void T2_06_IncompleteFormation_DeclaresGapsWithoutFakeSlots()
    {
        var bots = new List<RealRosterMember>
        {
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, false, false, null),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, false, false, null),
        };
        var res = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, bots, Array.Empty<HumanSeatClaim>(), "de_mirage");
        Assert.True(res.IsValid);
        Assert.Equal(3, res.UnfilledSeats.Count);
        Assert.All(res.Entries.Where(e => e.Occupant != null), e => Assert.InRange(e.Occupant!.Slot, 1, 2));
    }

    [Fact]
    public void T2_07_DeterministicTieBreak_IdenticalAcrossRuns()
    {
        var bots = new List<RealRosterMember>
        {
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, false, false, null),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, false, false, null),
            new(3, false, true, CsTeam.CounterTerrorist, "B3", 0, 0, 0, false, false, null),
        };
        var r1 = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, bots, Array.Empty<HumanSeatClaim>(), "de_mirage");
        var r2 = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, bots, Array.Empty<HumanSeatClaim>(), "de_mirage");
        Assert.Equal(
            r1.Entries.Where(e => e.Occupant != null).OrderBy(e => e.Occupant!.Slot).Select(e => e.Seat.SeatId),
            r2.Entries.Where(e => e.Occupant != null).OrderBy(e => e.Occupant!.Slot).Select(e => e.Seat.SeatId));
    }

    [Fact]
    public void T2_08_SectorRestriction_EnforcedAndImpossibleDetected()
    {
        var bots = new List<RealRosterMember>
        {
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, false, false, null),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, false, false, null),
        };
        var restr = new Dictionary<int, IReadOnlySet<ResolvedSite>>
        {
            [1] = new HashSet<ResolvedSite> { ResolvedSite.B },
            [2] = new HashSet<ResolvedSite> { ResolvedSite.Mid },
        };
        var ok = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, bots, Array.Empty<HumanSeatClaim>(), "de_mirage", allowedSitesByBotSlot: restr);
        Assert.True(ok.IsValid);
        Assert.Equal(ResolvedSite.B, ok.Entries.Single(e => e.Occupant?.Slot == 1).Seat.Site);
        Assert.Equal(ResolvedSite.Mid, ok.Entries.Single(e => e.Occupant?.Slot == 2).Seat.Site);

        var impossible = new Dictionary<int, IReadOnlySet<ResolvedSite>>
        {
            [1] = new HashSet<ResolvedSite> { ResolvedSite.Mid },
            [2] = new HashSet<ResolvedSite> { ResolvedSite.Mid },
        };
        var fail = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, bots, Array.Empty<HumanSeatClaim>(), "de_mirage", allowedSitesByBotSlot: impossible);
        Assert.False(fail.IsValid);
        Assert.Equal("NoFeasibleSeatAssignment", fail.FailureReason);
    }

    [Fact]
    public void T2_09_WeaponChange_ReassignsMidControllerToNewAwp()
    {
        var round1 = new List<RealRosterMember>
        {
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, true, false, null),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, false, false, null),
        };
        var round2 = new List<RealRosterMember>
        {
            new(1, false, true, CsTeam.CounterTerrorist, "B1", 0, 0, 0, false, false, null),
            new(2, false, true, CsTeam.CounterTerrorist, "B2", 0, 0, 0, true, false, null),
        };
        var r1 = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, round1, Array.Empty<HumanSeatClaim>(), "de_mirage");
        var r2 = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, round2, Array.Empty<HumanSeatClaim>(), "de_mirage");
        Assert.Equal(CtFormationRole.Mid_Controller, r1.Entries.Single(e => e.Occupant?.Slot == 1).Seat.FormationRole);
        Assert.Equal(CtFormationRole.Mid_Controller, r2.Entries.Single(e => e.Occupant?.Slot == 2).Seat.FormationRole);
    }

    [Fact]
    public void T2_10_DeadDefender_ExcludedFromActiveSeats()
    {
        var members = new List<RealRosterMember>
        {
            new(1, false, false, CsTeam.CounterTerrorist, "DeadBot", 0, 0, 0, true, false, BotRole.AWPer),
            new(2, false, true, CsTeam.CounterTerrorist, "Alive1", 0, 0, 0, false, false, null),
            new(3, false, true, CsTeam.CounterTerrorist, "Alive2", 0, 0, 0, false, false, null),
        };
        var res = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, members, Array.Empty<HumanSeatClaim>(), "de_mirage");
        Assert.True(res.IsValid);
        Assert.DoesNotContain(res.Entries, e => e.Occupant?.Slot == 1);
        Assert.Equal(3, res.UnfilledSeats.Count);
    }

    // =========================================================================
    // P1A — Progresso Navegável Real (9 testes + GATE P1A)
    // =========================================================================

    [Fact]
    public void P1A_01_LateralMovementWithoutNavReduction_NeverPositiveProgress()
    {
        var tr = new NavProgressTracker();
        tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var s = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 15.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        Assert.True(s.NavProgressUnits <= 0.0);
        Assert.Equal(0.0, s.CumulativeNavProgressUnits);
        Assert.Equal(NavProgressClassification.LATERAL_MOVEMENT, s.Classification);
    }

    [Fact]
    public void P1A_02_RealProgress_AccumulatesSignedNavReduction()
    {
        var tr = new NavProgressTracker();
        tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var s1 = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 280.0, 20.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var s2 = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P1", true, 250.0, 30.0, 0.0156, true, "Move", false, true, 200.0, 0.0));
        Assert.Equal(NavProgressClassification.PROGRESSING, s1.Classification);
        Assert.Equal(20.0, s1.NavProgressUnits, 3);
        Assert.Equal(50.0, s2.CumulativeNavProgressUnits, 3);
    }

    [Fact]
    public void P1A_03_OscillationBackAndForth_ZeroNetCumulativeGain()
    {
        var tr = new NavProgressTracker();
        tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var back = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 320.0, 20.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var returnToStart = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 20.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        Assert.True(back.NavProgressUnits < 0.0);
        Assert.Equal(NavProgressClassification.LATERAL_MOVEMENT, returnToStart.Classification);
        Assert.Equal(0.0, returnToStart.CumulativeNavProgressUnits);
    }

    [Fact]
    public void P1A_04_AllyBlocking_ClassifiedAsBuddyBlock()
    {
        var tr = new NavProgressTracker();
        tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var s = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.2, 0.0156, true, "Move", false, false, 30.0, 10.0));
        Assert.Equal(NavProgressClassification.BUDDY_BLOCK, s.Classification);
    }

    [Fact]
    public void P1A_05_WorldObstacle_ClassifiedAsWorldBlock()
    {
        var tr = new NavProgressTracker();
        tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var s = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.1, 0.0156, true, "Move", false, false, 200.0, 0.0));
        Assert.Equal(NavProgressClassification.WORLD_BLOCK, s.Classification);
    }

    [Fact]
    public void P1A_06_LegitimateHold_ZeroTimeWithoutProgress()
    {
        var tr = new NavProgressTracker();
        tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var s = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.0, 0.5, false, "Hold", true, false, 200.0, 0.0));
        Assert.Equal(NavProgressClassification.LEGITIMATE_HOLD, s.Classification);
        Assert.Equal(0.0, s.TimeWithoutProgressSeconds);
    }

    [Fact]
    public void P1A_07_RouteChange_ReanchorsWithoutFakeProgress()
    {
        var tr = new NavProgressTracker();
        tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "routeA", "P0", true, 500.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var s = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "routeB", "P0", true, 120.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        Assert.Equal(0.0, s.NavProgressUnits);
        Assert.Equal(0.0, s.CumulativeNavProgressUnits);
    }

    [Fact]
    public void P1A_08_PlanChange_ResetsCumulativeAndReference()
    {
        var tr = new NavProgressTracker();
        tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 300.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", true, 240.0, 60.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        var s = tr.EvaluateTick(new NavProgressTickInput("p2", 1, 2, "r1", "P0", true, 100.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        Assert.Equal(0.0, s.NavProgressUnits);
        Assert.Equal(0.0, s.CumulativeNavProgressUnits);
    }

    [Fact]
    public void P1A_09_DeathDuringNavigation_ReturnsInsufficientEvidence()
    {
        var tr = new NavProgressTracker();
        var s = tr.EvaluateTick(new NavProgressTickInput("p1", 1, 2, "r1", "P0", false, 150.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
        Assert.Equal(NavProgressClassification.INSUFFICIENT_EVIDENCE, s.Classification);
        Assert.Equal(0.0, s.NavProgressUnits);
    }

    // =========================================================================
    // P2A — Prontidão Real no Posicionamento (10 testes + GATE P2A)
    // =========================================================================

    [Fact]
    public void P2A_01_FarFromSpot_IsMoving()
    {
        var r = PositioningReadinessEvaluator.Evaluate(new(true, true, false, 250f, 0f, 95f, 0f, 0f, 28f, true, 30, false, false, true, true, false));
        Assert.Equal(PositioningReadinessState.MOVING, r.State);
    }

    [Fact]
    public void P2A_02_ArrivedFacingWrongWay_IsArrivedNotReady()
    {
        var r = PositioningReadinessEvaluator.Evaluate(new(true, true, false, 15f, 0f, 95f, 180f, 0f, 28f, true, 30, false, false, true, true, false));
        Assert.Equal(PositioningReadinessState.ARRIVED, r.State);
        Assert.True(r.Arrived);
        Assert.False(r.FacingSector);
    }

    [Fact]
    public void P2A_03_ArrivedWithKnife_IsFacingSectorNotWeaponReady()
    {
        var r = PositioningReadinessEvaluator.Evaluate(new(true, true, false, 15f, 0f, 95f, 10f, 0f, 28f, false, 0, false, false, true, true, false));
        Assert.Equal(PositioningReadinessState.FACING_SECTOR, r.State);
        Assert.False(r.WeaponReady);
        Assert.Equal("NON_FIREARM_EQUIPPED", r.Reason);
    }

    [Fact]
    public void P2A_04_Reloading_IsFacingSectorNotWeaponReady()
    {
        var r = PositioningReadinessEvaluator.Evaluate(new(true, true, false, 15f, 0f, 95f, 5f, 0f, 28f, true, 12, true, false, true, true, false));
        Assert.Equal(PositioningReadinessState.FACING_SECTOR, r.State);
        Assert.Equal("RELOADING", r.Reason);
    }

    [Fact]
    public void P2A_05_EmptyClip_IsFacingSectorNotWeaponReady()
    {
        var r = PositioningReadinessEvaluator.Evaluate(new(true, true, false, 15f, 0f, 95f, 5f, 0f, 28f, true, 0, false, false, true, true, false));
        Assert.Equal(PositioningReadinessState.FACING_SECTOR, r.State);
        Assert.Equal("CLIP_EMPTY_OR_UNAVAILABLE", r.Reason);
    }

    [Fact]
    public void P2A_06_Blinded_IsFacingSectorNotWeaponReady()
    {
        var r = PositioningReadinessEvaluator.Evaluate(new(true, true, false, 15f, 0f, 95f, 5f, 0f, 28f, true, 30, false, true, true, true, false));
        Assert.Equal(PositioningReadinessState.FACING_SECTOR, r.State);
        Assert.Equal("BLINDED", r.Reason);
    }

    [Fact]
    public void P2A_07_NoOcclusionProof_NeverPromotedToCoverageReady()
    {
        var r = PositioningReadinessEvaluator.Evaluate(new(true, true, false, 15f, 0f, 95f, 5f, 0f, 28f, true, 30, false, false, true, false, true));
        Assert.Equal(PositioningReadinessState.UNKNOWN, r.State);
        Assert.True(r.WeaponReady);
        Assert.False(r.CoverageVerified);
    }

    [Fact]
    public void P2A_08_InterruptedByCombatOrAuthorityLoss_IsInterrupted()
    {
        var combat = PositioningReadinessEvaluator.Evaluate(new(true, true, true, 15f, 0f, 95f, 5f, 0f, 28f, true, 30, false, false, true, true, false));
        var noAuth = PositioningReadinessEvaluator.Evaluate(new(true, false, false, 15f, 0f, 95f, 5f, 0f, 28f, true, 30, false, false, true, true, false));
        Assert.Equal(PositioningReadinessState.INTERRUPTED, combat.State);
        Assert.Equal(PositioningReadinessState.INTERRUPTED, noAuth.State);
    }

    [Fact]
    public void P2A_09_AllVerifiedChecksPassed_IsCoverageReady()
    {
        var r = PositioningReadinessEvaluator.Evaluate(new(true, true, false, 15f, 0f, 95f, 5f, 0f, 28f, true, 30, false, false, true, true, false));
        Assert.Equal(PositioningReadinessState.COVERAGE_READY, r.State);
        Assert.True(r.CoverageVerified);
    }

    [Fact]
    public void P2A_10_UnverifiedSector_StopsAtWeaponReady()
    {
        var r = PositioningReadinessEvaluator.Evaluate(new(true, true, false, 15f, 0f, 95f, 5f, 0f, 28f, true, 30, false, false, false, false, false));
        Assert.Equal(PositioningReadinessState.WEAPON_READY, r.State);
        Assert.True(r.WeaponReady);
        Assert.False(r.CoverageVerified);
    }

    // =========================================================================
    // P3A — Cobertura Complementar Efetiva (10 testes + GATE P3A)
    // =========================================================================

    [Fact]
    public void P3A_01_SameAngleAndClose_Penalized()
    {
        var s1 = new TacticalSpot { Id = "ct_a_1", Sector = "Ramp", X = -1000, Y = -2000, Z = -160, Yaw = 90 };
        var s2 = new TacticalSpot { Id = "ct_a_2", Sector = "Ramp", X = -950, Y = -1990, Z = -160, Yaw = 92 };
        var sc = ComplementaryCoverageScorer.ScorePairContextual(s1, s2, new("A", new[] { "Ramp", "Palace" }));
        Assert.True(sc.MutualBlockPenalty > 0f);
        Assert.True(sc.SharedExposurePenalty > 0f);
    }

    [Fact]
    public void P3A_02_ComplementaryPairA_CoversRampAndPalace()
    {
        var ramp1 = new TacticalSpot { Id = "ct_a_ticket_1", Sector = "Ramp", X = -1100, Y = -2200, Z = -160, Yaw = 60 };
        var ramp2 = new TacticalSpot { Id = "ct_a_ticket_2", Sector = "Ramp", X = -1060, Y = -2180, Z = -160, Yaw = 65 };
        var palace = new TacticalSpot { Id = "ct_a_palace_hold", Sector = "Palace", X = -700, Y = -1850, Z = -160, Yaw = -120 };
        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(new[] { ramp1, ramp2, palace }, new("A", new[] { "Ramp", "Palace" }));
        Assert.NotNull(sel);
        Assert.True(sel!.SelectionChangedFromDefault);
        Assert.Contains(palace.Id, new[] { sel.SpotA.Id, sel.SpotB.Id });
    }

    [Fact]
    public void P3A_03_ComplementaryPairB_CoversAppsAndShort()
    {
        var apps1 = new TacticalSpot { Id = "ct_b_van_1", Sector = "Apps", X = -1900, Y = 500, Z = -160, Yaw = 180 };
        var apps2 = new TacticalSpot { Id = "ct_b_van_2", Sector = "Apps", X = -1880, Y = 510, Z = -160, Yaw = 175 };
        var sh = new TacticalSpot { Id = "ct_b_short_pillar", Sector = "Short", X = -1520, Y = 250, Z = -160, Yaw = 90 };
        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(new[] { apps1, apps2, sh }, new("B", new[] { "Apps", "Short" }));
        Assert.NotNull(sel);
        Assert.True(sel!.SelectionChangedFromDefault);
        Assert.Contains(sh.Id, new[] { sel.SpotA.Id, sel.SpotB.Id });
    }

    [Fact]
    public void P3A_04_AwpAndRifle_AssignsAwpToLongSightline()
    {
        var close = new TacticalSpot { Id = "ct_a_firebox_close", Sector = "Ramp", X = -1000, Y = -2100, Z = -160, Yaw = 90 };
        var longTicket = new TacticalSpot { Id = "ct_a_ticket_awp", Sector = "Ramp", X = -1350, Y = -2300, Z = -160, Yaw = 40 };
        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(
            new[] { close, longTicket },
            new("A", new[] { "Ramp", "Palace" }, BotAHasAwp: true, BotBHasAwp: false));
        Assert.NotNull(sel);
        Assert.Equal(longTicket.Id, sel!.SpotA.Id);
        Assert.Equal(close.Id, sel.SpotB.Id);
    }

    [Fact]
    public void P3A_05_HumanAlreadyCoveringRamp_PenalizesDuplicatingRamp()
    {
        var ramp = new TacticalSpot { Id = "ct_a_ticket_ramp", Sector = "Ramp", X = -1100, Y = -2200, Z = -160, Yaw = 60 };
        var palace = new TacticalSpot { Id = "ct_a_palace_hold", Sector = "Palace", X = -700, Y = -1850, Z = -160, Yaw = -120 };
        var conn = new TacticalSpot { Id = "ct_a_connector_hold", Sector = "Connector", X = -650, Y = -1400, Z = -160, Yaw = -60 };
        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(
            new[] { ramp, palace, conn },
            new("A", new[] { "Ramp", "Palace", "Connector" }, AlreadyCoveredSectors: new[] { "Ramp" }));
        Assert.NotNull(sel);
        Assert.DoesNotContain(ramp.Id, new[] { sel!.SpotA.Id, sel.SpotB.Id });
    }

    [Fact]
    public void P3A_06_SmokeBlockingAppsB_PreservesShortCoverage()
    {
        var apps1 = new TacticalSpot { Id = "ct_b_van_1", Sector = "Apps", X = -1900, Y = 500, Z = -160, Yaw = 180 };
        var apps2 = new TacticalSpot { Id = "ct_b_bench_2", Sector = "Apps", X = -1850, Y = 620, Z = -160, Yaw = 160 };
        var sh = new TacticalSpot { Id = "ct_b_short_pillar", Sector = "Short", X = -1520, Y = 250, Z = -160, Yaw = 90 };
        var market = new TacticalSpot { Id = "ct_b_market_window", Sector = "Market", X = -1800, Y = -100, Z = -160, Yaw = 90 };
        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(
            new[] { apps1, apps2, sh, market },
            new("B", new[] { "Apps", "Short", "Market" }, SmokedBlockedAccesses: new[] { "Apps" }));
        Assert.NotNull(sel);
        Assert.Contains(sh.Id, new[] { sel!.SpotA.Id, sel.SpotB.Id });
        Assert.Contains(market.Id, new[] { sel.SpotA.Id, sel.SpotB.Id });
    }

    [Fact]
    public void P3A_07_MutualBlockPenalty_PreventsStackedRetreat()
    {
        var stack1 = new TacticalSpot { Id = "ct_b_short_a", Sector = "Short", X = -1500, Y = 200, Z = -160, Yaw = 90 };
        var stack2 = new TacticalSpot { Id = "ct_b_short_b", Sector = "Short", X = -1515, Y = 210, Z = -160, Yaw = 95 };
        var spaced = new TacticalSpot { Id = "ct_b_van_hold", Sector = "Apps", X = -1900, Y = 500, Z = -160, Yaw = 180 };
        var scStack = ComplementaryCoverageScorer.ScorePairContextual(stack1, stack2, new("B", new[] { "Apps", "Short" }));
        var scSpaced = ComplementaryCoverageScorer.ScorePairContextual(stack1, spaced, new("B", new[] { "Apps", "Short" }));
        Assert.True(scSpaced.TotalScore > scStack.TotalScore);
        Assert.True(scStack.MutualBlockPenalty >= 2.0f);
    }

    [Fact]
    public void P3A_08_RetakeContext_FavorsConvergentTradeRange()
    {
        var far = new TacticalSpot { Id = "ct_a_ticket_far", Sector = "Ramp", X = -1800, Y = -2400, Z = -160, Yaw = 30 };
        var near1 = new TacticalSpot { Id = "ct_a_stairs_mid", Sector = "Ramp", X = -900, Y = -1900, Z = -160, Yaw = -40 };
        var near2 = new TacticalSpot { Id = "ct_a_palace_mid", Sector = "Palace", X = -650, Y = -1700, Z = -160, Yaw = -140 };
        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(
            new[] { far, near1, near2 },
            new("A", new[] { "Ramp", "Palace" }, IsRetake: true));
        Assert.NotNull(sel);
        Assert.DoesNotContain(far.Id, new[] { sel!.SpotA.Id, sel.SpotB.Id });
    }

    [Fact]
    public void P3A_09_WithoutRayTrace_ReportsVisibilityUnknown()
    {
        var s1 = new TacticalSpot { Id = "ct_a_ramp_1", Sector = "Ramp", X = -1100, Y = -2200, Z = -160, Yaw = 60 };
        var s2 = new TacticalSpot { Id = "ct_a_palace_1", Sector = "Palace", X = -700, Y = -1850, Z = -160, Yaw = -120 };
        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(new[] { s1, s2 }, new("A", new[] { "Ramp", "Palace" }), hasReliableVisibilityProof: false);
        Assert.Equal("VisibilityUnknown", sel!.Score.VisibilityProofStatus);
    }

    [Fact]
    public void P3A_10_SelectionExplicitlyChangesWhenSuperiorAlternativeExists()
    {
        var bad1 = new TacticalSpot { Id = "ct_a_dup1", Sector = "Ramp", X = -1100, Y = -2200, Z = -160, Yaw = 60 };
        var bad2 = new TacticalSpot { Id = "ct_a_dup2", Sector = "Ramp", X = -1090, Y = -2195, Z = -160, Yaw = 61 };
        var good = new TacticalSpot { Id = "ct_a_palace_best", Sector = "Palace", X = -700, Y = -1850, Z = -160, Yaw = -120 };
        var sel = ComplementaryCoverageScorer.SelectBestComplementaryPair(new[] { bad1, bad2, good }, new("A", new[] { "Ramp", "Palace" }));
        Assert.NotNull(sel);
        Assert.True(sel!.SelectionChangedFromDefault);
        Assert.True(sel.Score.TotalScore > sel.DefaultPairScore!.TotalScore);
    }

    // =========================================================================
    // T7 — Pivot Contextual TR (12 testes + GATE T7 determinismo e zero info oculta)
    // =========================================================================

    private static TrPivotDecisionInput BasePivot() => new(
        CurrentTargetSite: "A",
        RoundTimeRemainingSeconds: 60f,
        AliveTrCount: 4,
        RemainingTeamSmokes: 1,
        RemainingTeamFlashes: 2,
        RemainingTeamMolotovs: 1,
        CriticalSmokeCoverageConfirmed: false,
        CriticalSmokeInFlightOrQueued: false,
        PerceivedEnemyPressureCurrentSite: 0.25f,
        PerceivedEnemyPressureOtherSite: 0.20f,
        ActiveBlockingUtilitiesAtChoke: 0,
        HasMapControlForOtherSitePivot: true,
        EstimatedPivotTravelSecondsToOtherSite: 18f,
        EntryAlive: true,
        ViableTraderAvailable: true,
        C4AvailableAndReachable: true,
        HumanExplicitOrder: null,
        DeterministicSeed: 42);

    [Fact]
    public void T7_01_HealthyExecute_ContinuesExecute()
    {
        var d = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with { CriticalSmokeCoverageConfirmed = true });
        Assert.Equal(TrContextualPivotAction.CONTINUE_EXECUTE, d.Action);
    }

    [Fact]
    public void T7_02_SmokeInFlight_WaitsForCoverage()
    {
        var d = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with
        {
            CriticalSmokeInFlightOrQueued = true,
            ActiveBlockingUtilitiesAtChoke = 1,
            PerceivedEnemyPressureCurrentSite = 0.45f
        });
        Assert.Equal(TrContextualPivotAction.WAIT_FOR_COVERAGE, d.Action);
    }

    [Fact]
    public void T7_03_NoSmokesRemainingWithTime_AdaptsSlowClear()
    {
        var d = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with
        {
            RemainingTeamSmokes = 0,
            EntryAlive = false,
            PerceivedEnemyPressureCurrentSite = 0.50f,
            HasMapControlForOtherSitePivot = false
        });
        Assert.Equal(TrContextualPivotAction.ADAPT_SLOW_CLEAR, d.Action);
    }

    [Fact]
    public void T7_04_HighPressureWithTimeAndMapControl_PivotsOtherSite()
    {
        var d = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with
        {
            PerceivedEnemyPressureCurrentSite = 0.85f,
            PerceivedEnemyPressureOtherSite = 0.10f,
            ActiveBlockingUtilitiesAtChoke = 2,
            EntryAlive = false,
            ViableTraderAvailable = false
        });
        Assert.Equal(TrContextualPivotAction.PIVOT_OTHER_SITE, d.Action);
    }

    [Fact]
    public void T7_05_HighPressureWithoutTime_BlocksPivot()
    {
        var d = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with
        {
            RoundTimeRemainingSeconds = 16f,
            PerceivedEnemyPressureCurrentSite = 0.85f,
            ActiveBlockingUtilitiesAtChoke = 2
        });
        Assert.NotEqual(TrContextualPivotAction.PIVOT_OTHER_SITE, d.Action);
        Assert.True(d.Scores[TrContextualPivotAction.PIVOT_OTHER_SITE] < -100f);
    }

    [Fact]
    public void T7_06_FewTrsNoUtilityHighPressure_AbortsUnsafeExecute()
    {
        var d = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with
        {
            AliveTrCount = 2,
            RemainingTeamSmokes = 0,
            RemainingTeamFlashes = 0,
            RemainingTeamMolotovs = 0,
            PerceivedEnemyPressureCurrentSite = 0.80f,
            ActiveBlockingUtilitiesAtChoke = 2,
            EntryAlive = false,
            ViableTraderAvailable = false,
            HasMapControlForOtherSitePivot = false,
            RoundTimeRemainingSeconds = 26f
        });
        Assert.Equal(TrContextualPivotAction.ABORT_UNSAFE_EXECUTE, d.Action);
    }

    [Fact]
    public void T7_07_NoC4Reachable_NeverPivotsAndPrefersAbort()
    {
        var d = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with
        {
            C4AvailableAndReachable = false,
            PerceivedEnemyPressureCurrentSite = 0.80f
        });
        Assert.NotEqual(TrContextualPivotAction.PIVOT_OTHER_SITE, d.Action);
        Assert.Equal(TrContextualPivotAction.ABORT_UNSAFE_EXECUTE, d.Action);
    }

    [Fact]
    public void T7_08_HumanOrderForceExecute_Respected()
    {
        var d = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with
        {
            PerceivedEnemyPressureCurrentSite = 0.90f,
            ActiveBlockingUtilitiesAtChoke = 2,
            HumanExplicitOrder = "FORCE_EXECUTE"
        });
        Assert.Equal(TrContextualPivotAction.CONTINUE_EXECUTE, d.Action);
    }

    [Fact]
    public void T7_09_HumanOrderPivotOther_RespectedWhenFeasibleAndBlockedWhenNoTime()
    {
        var ok = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with { HumanExplicitOrder = "PIVOT_OTHER" });
        var late = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with { RoundTimeRemainingSeconds = 12f, HumanExplicitOrder = "PIVOT_OTHER" });
        Assert.Equal(TrContextualPivotAction.PIVOT_OTHER_SITE, ok.Action);
        Assert.NotEqual(TrContextualPivotAction.PIVOT_OTHER_SITE, late.Action);
    }

    [Fact]
    public void T7_10_SameInputAndSeed_StrictlyDeterministic()
    {
        var inp = BasePivot() with
        {
            PerceivedEnemyPressureCurrentSite = 0.85f,
            ActiveBlockingUtilitiesAtChoke = 2
        };
        var a = TrMacroPivotController.EvaluateContextualPivot(inp);
        var b = TrMacroPivotController.EvaluateContextualPivot(inp);
        Assert.Equal(a.Action, b.Action);
        Assert.Equal(a.Reason, b.Reason);
    }

    [Fact]
    public void T7_11_PublicContractOnly_NoHiddenEnemyStateParameterExists()
    {
        var ctorParams = typeof(TrPivotDecisionInput).GetConstructors().Single().GetParameters().Select(p => p.Name ?? "").ToList();
        Assert.DoesNotContain(ctorParams, n => n.Contains("Hidden", StringComparison.OrdinalIgnoreCase) || n.Contains("EnemyCash", StringComparison.OrdinalIgnoreCase) || n.Contains("ExactEnemyPos", StringComparison.OrdinalIgnoreCase));
        var d1 = TrMacroPivotController.EvaluateContextualPivot(BasePivot());
        var d2 = TrMacroPivotController.EvaluateContextualPivot(BasePivot());
        Assert.Equal(d1.Action, d2.Action);
    }

    [Fact]
    public void T7_12_SingleIsolatedUtilityWithCoverageAndEntry_DoesNotBlindlyHardPivot()
    {
        var d = TrMacroPivotController.EvaluateContextualPivot(BasePivot() with
        {
            CriticalSmokeCoverageConfirmed = true,
            ActiveBlockingUtilitiesAtChoke = 1,
            PerceivedEnemyPressureCurrentSite = 0.25f,
            EntryAlive = true,
            ViableTraderAvailable = true
        });
        Assert.NotEqual(TrContextualPivotAction.PIVOT_OTHER_SITE, d.Action);
        Assert.Equal(TrContextualPivotAction.CONTINUE_EXECUTE, d.Action);
    }
}
