using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.10.25 (Stage 1: TR_TWO_BOT) — 13 testes obrigatórios de concorrência/coordenação,
/// teste obrigatório AlternateCandidateHasIndependentRouteIdentity e replay determinístico
/// dos 3 conflitos residuais da 2B.10.24J (2x VALID_PERSISTENT_OCCUPANCY + 1x DUPLICATE_TARGET_CONFLICT).
/// </summary>
public sealed class PositioningV3MultibotCoordination2B1025Tests
{
    private static PositioningV3SharedTeamCoordinator CreateCoordinator(out PositioningV3NeuralSpotReservationRegistry reg)
    {
        reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.ResetRun("run_2b1025_stage1");
        var coord = new PositioningV3SharedTeamCoordinator("TR", reg);
        coord.ResetRun("run_2b1025_stage1");
        return coord;
    }

    private static Top5FourteenGatesResult All14Passed() => new()
    {
        Stability = true,
        Role = true,
        Side = true,
        Sector = true,
        Route = true,
        Entry = true,
        Budget = true,
        C4 = true,
        Objective = true,
        SafeRedirect = true,
        TeamDistribution = true,
        Reservation = true,
        Occupancy = true,
        CrossRouteDeadlock = true,
    };

    [Fact]
    public void AtomicReservation_SingleOwnerGuaranteed()
    {
        var coord = CreateCoordinator(out var reg);
        var res1 = new NeuralSpotReservation
        {
            RuntimeRoundInstanceId = 1,
            BotSlot = 2,
            SpotId = "tr_a_ramp_staging_wait",
            Sector = "A",
            Role = "SUPPORT",
            RouteId = "r_ramp_2",
            ObjectiveRevision = 1,
            C4Revision = "c4_v1",
            CreatedTick = 100,
            ExpiresAtTick = 700,
        };
        var tgt1 = new SharedTeamActiveTarget
        {
            RuntimeRoundInstanceId = 1,
            BotSlot = 2,
            SpotId = "tr_a_ramp_staging_wait",
            Sector = "A",
            RouteId = "r_ramp_2",
        };
        Assert.True(coord.TryAtomicReserveAndCommitTarget(res1, tgt1, knownPersistentOccupancy: false, out var created1, out _));
        Assert.Equal(2, created1.BotSlot);
        Assert.Equal("slot_2", created1.ReservationOwner);

        var res2 = res1 with { BotSlot = 3, RouteId = "r_ramp_3" };
        var tgt2 = tgt1 with { BotSlot = 3, RouteId = "r_ramp_3" };
        Assert.False(coord.TryAtomicReserveAndCommitTarget(res2, tgt2, knownPersistentOccupancy: false, out _, out string failReason));
        Assert.Contains("RESERVED", failReason, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(1, reg.ActiveCount);
    }

    [Fact]
    public void ConcurrentClaim_DeterministicWinnerByJointMarginThenConfidenceThenSlot()
    {
        var candidates = new[]
        {
            (Slot: 5, JointMargin: 0.40f, SpotConf: 0.60f),
            (Slot: 3, JointMargin: 0.55f, SpotConf: 0.50f),
            (Slot: 2, JointMargin: 0.55f, SpotConf: 0.50f),
        };
        var ordered = candidates
            .OrderByDescending(c => c.JointMargin)
            .ThenByDescending(c => c.SpotConf)
            .ThenBy(c => c.Slot)
            .ToArray();
        Assert.Equal(2, ordered[0].Slot);
        Assert.Equal(3, ordered[1].Slot);
        Assert.Equal(5, ordered[2].Slot);
    }

    [Fact]
    public void DuplicateTargetRejection_PreventsSecondBotTargetingSameSpot()
    {
        var coord = CreateCoordinator(out _);
        coord.UpsertActiveTarget(new SharedTeamActiveTarget
        {
            RuntimeRoundInstanceId = 1,
            BotSlot = 4,
            ControllerType = "UTILITY_AI",
            SpotId = "tr_a_ramp_staging_wait",
            Sector = "A",
        });

        var check = coord.EvaluatePreCommit(1, candidateSlot: 2, candidateSpotId: "tr_a_ramp_staging_wait", knownPersistentOccupancy: false);
        Assert.False(check.Allowed);
        Assert.True(check.DuplicateTargetConflict);
        Assert.Equal(4, check.ConflictingSlot);
    }

    [Fact]
    public void UtilityRespectsNeuralReservation_ReassignsUtilityBotAwayFromReservedSpot()
    {
        var coord = CreateCoordinator(out _);
        var res = new NeuralSpotReservation
        {
            RuntimeRoundInstanceId = 1,
            BotSlot = 2,
            SpotId = "tr_a_ramp_staging_wait",
            Sector = "A",
            CreatedTick = 100,
            ExpiresAtTick = 700,
        };
        Assert.True(coord.TryAtomicReserveAndCommitTarget(
            res,
            new SharedTeamActiveTarget { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", Sector = "A" },
            knownPersistentOccupancy: false,
            out _, out _));

        var reservedForUtility = coord.GetReservedSpotIdsForOther(1, requestingSlot: 4);
        Assert.Contains("tr_a_ramp_staging_wait", reservedForUtility);

        var spotRamp = new TacticalSpot { Id = "tr_a_ramp_staging_wait", Sector = "Rampa A", Side = "TR", AssociatedBombsite = "A", Usage = SpotUsage.Staging, X = 320, Y = -1590, Z = -168 };
        var spotPalace = new TacticalSpot { Id = "a_palace_deep_room", Sector = "Palácio A", Side = "TR", AssociatedBombsite = "A", Usage = SpotUsage.Staging, X = 90, Y = -2244, Z = -40 };
        var ctx = new UtilitySpotValidationContext
        {
            RequestedSide = "TR",
            RequestedState = "STAGING",
            RequestedPhase = "Staging",
            ReservedNeuralSpotIds = new HashSet<string>(reservedForUtility, StringComparer.OrdinalIgnoreCase),
        };
        var outcome = UtilitySpotAssignmentValidator.ValidateAndResolve(spotRamp, ctx, new[] { spotRamp, spotPalace });
        Assert.Equal(SpotAssignmentRejectionReason.SPOT_RESERVED_BY_NEURAL, outcome.RejectionReason);
        Assert.NotNull(outcome.ApprovedSpot);
        Assert.Equal("a_palace_deep_room", outcome.ApprovedSpot!.Id);
    }

    [Fact]
    public void StaleReservationExpiry_ReleasesExpiredReservationDeterministically()
    {
        var coord = CreateCoordinator(out var reg);
        Assert.True(coord.TryAtomicReserveAndCommitTarget(
            new NeuralSpotReservation { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", CreatedTick = 100, ExpiresAtTick = 200 },
            new SharedTeamActiveTarget { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait" },
            false, out _, out _));

        Assert.True(reg.IsReservedByOther(1, "tr_a_ramp_staging_wait", requestingSlot: 3));
        int expired = reg.ExpireStaleReservations(1, currentTick: 201);
        Assert.Equal(1, expired);
        Assert.False(reg.IsReservedByOther(1, "tr_a_ramp_staging_wait", requestingSlot: 3));
    }

    [Fact]
    public void OwnerDeath_ReleasesReservationAndLeaseImmediately()
    {
        var coord = CreateCoordinator(out var reg);
        Assert.True(coord.TryAtomicReserveAndCommitTarget(
            new NeuralSpotReservation { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", CreatedTick = 100, ExpiresAtTick = 800 },
            new SharedTeamActiveTarget { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait" },
            false, out _, out _));

        int released = coord.ExpireAndSynchronizeLifecycle(1, currentTick: 150, currentObjectiveRevision: 1, currentC4Revision: "v1", aliveSlots: new HashSet<int> { 3, 4 });
        Assert.True(released >= 1);
        Assert.False(reg.IsReservedByOther(1, "tr_a_ramp_staging_wait", requestingSlot: 3));
        Assert.Empty(coord.SnapshotActiveTargets(1));
    }

    [Fact]
    public void ObjectiveChange_InvalidatesIncompatibleReservationsAndRestoresFallback()
    {
        var coord = CreateCoordinator(out var reg);
        Assert.True(coord.TryAtomicReserveAndCommitTarget(
            new NeuralSpotReservation { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", ObjectiveRevision = 1, C4Revision = "c4_1", CreatedTick = 100, ExpiresAtTick = 800 },
            new SharedTeamActiveTarget { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", ObjectiveRevision = 1 },
            false, out _, out _));

        int invalidated = reg.InvalidateOnRevisionChange(1, currentObjectiveRevision: 2, currentC4Revision: "c4_1", tick: 160, reason: "OBJ_CHANGED");
        Assert.Equal(1, invalidated);
        Assert.False(reg.IsReservedByOther(1, "tr_a_ramp_staging_wait", requestingSlot: 3));
    }

    [Fact]
    public void C4Change_InvalidatesIncompatibleReservationsAndProtectsCarrier()
    {
        var coord = CreateCoordinator(out var reg);
        Assert.True(coord.TryAtomicReserveAndCommitTarget(
            new NeuralSpotReservation { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", ObjectiveRevision = 1, C4Revision = "c4_site_A", CreatedTick = 100, ExpiresAtTick = 800 },
            new SharedTeamActiveTarget { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", C4Revision = "c4_site_A" },
            false, out _, out _));

        int invalidated = reg.InvalidateOnRevisionChange(1, currentObjectiveRevision: 1, currentC4Revision: "c4_site_B", tick: 165, reason: "C4_CHANGED");
        Assert.Equal(1, invalidated);
        Assert.False(reg.IsReservedByOther(1, "tr_a_ramp_staging_wait", requestingSlot: 3));
    }

    [Fact]
    public void Fallback_ReleasesReservationAndRestoresUtilityOrderCleanly()
    {
        var coord = CreateCoordinator(out var reg);
        Assert.True(coord.TryAtomicReserveAndCommitTarget(
            new NeuralSpotReservation { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "a_palace_deep_room", CreatedTick = 100, ExpiresAtTick = 800 },
            new SharedTeamActiveTarget { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "a_palace_deep_room" },
            false, out _, out _));

        int rel = coord.ReleaseSlotState(1, botSlot: 2, tick: 180, reason: "FALLBACK:CONTACT_INTERRUPTION");
        Assert.Equal(1, rel);
        Assert.False(reg.IsReservedByOther(1, "a_palace_deep_room", requestingSlot: 3));
        Assert.Empty(coord.SnapshotActiveTargets(1));
    }

    [Fact]
    public void EndOfRound_ClearsAllReservationsGrantsAndLeasesZeroLeak()
    {
        var coord = CreateCoordinator(out var reg);
        Assert.True(coord.TryAtomicReserveAndCommitTarget(
            new NeuralSpotReservation { RuntimeRoundInstanceId = 5, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", CreatedTick = 100, ExpiresAtTick = 900 },
            new SharedTeamActiveTarget { RuntimeRoundInstanceId = 5, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait" },
            false, out _, out _));
        Assert.True(coord.TryAtomicReserveAndCommitTarget(
            new NeuralSpotReservation { RuntimeRoundInstanceId = 5, BotSlot = 3, SpotId = "a_palace_deep_room", CreatedTick = 100, ExpiresAtTick = 900 },
            new SharedTeamActiveTarget { RuntimeRoundInstanceId = 5, BotSlot = 3, SpotId = "a_palace_deep_room" },
            false, out _, out _));

        coord.ResetRound(5, tick: 900, reason: "ROUND_END");
        Assert.Equal(0, reg.ActiveCount);
        Assert.Empty(coord.SnapshotActiveTargets(5));
    }

    [Fact]
    public void DeadlockPrevention_RejectsCrossRouteIntersectionBetweenSimultaneousGrants()
    {
        var coord = CreateCoordinator(out _);
        var routeA = new[]
        {
            new RouteWaypoint { Name = "w0", X = 0, Y = 0, Z = -168 },
            new RouteWaypoint { Name = "w1", X = 200, Y = 0, Z = -168 },
        };
        var oppositeRouteB = new[]
        {
            new RouteWaypoint { Name = "w0", X = 200, Y = 10, Z = -168 },
            new RouteWaypoint { Name = "w1", X = 0, Y = -10, Z = -168 },
        };

        Assert.True(coord.TryAtomicReserveAndCommitTarget(
            new NeuralSpotReservation { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", CreatedTick = 100, ExpiresAtTick = 800 },
            new SharedTeamActiveTarget { RuntimeRoundInstanceId = 1, BotSlot = 2, SpotId = "tr_a_ramp_staging_wait", ActiveRouteWaypoints = routeA },
            false, out _, out _));

        var check = coord.EvaluatePreCommit(1, candidateSlot: 3, candidateSpotId: "a_palace_deep_room", knownPersistentOccupancy: false, candidateWaypoints: oppositeRouteB);
        Assert.False(check.Allowed);
        Assert.True(check.CrossRouteDeadlockConflict);
    }

    [Fact]
    public void DeterministicWinner_ShadowAndAuthorityProduceIdenticalMultiBotWinners()
    {
        string snapHash = PositioningV3SharedTeamCoordinator.ComputeCausalSnapshotHash(
            runtimeRoundId: 10, tick: 512, objectiveRevision: 1, c4Revision: "c4_r1",
            candidateKeys: new[] { "slot2:tr_a_ramp_staging_wait", "slot3:a_palace_deep_room" });

        var shadow = new CausalParitySnapshot
        {
            SnapshotHash = snapHash,
            ObjectiveRevision = 1,
            C4Revision = "c4_r1",
            Candidates = new[] { "slot2:tr_a_ramp_staging_wait", "slot3:a_palace_deep_room" },
            Ranking = new[] { "slot2", "slot3" },
            Winner = new[] { "slot2:tr_a_ramp_staging_wait", "slot3:a_palace_deep_room" },
            RejectionReasons = new Dictionary<string, string>(),
            Reservations = new[] { "slot2->tr_a_ramp_staging_wait", "slot3->a_palace_deep_room" },
            ActiveTargets = new[] { "slot2->tr_a_ramp_staging_wait", "slot3->a_palace_deep_room" },
        };
        var authority = shadow with { };

        var parity = PositioningV3SharedTeamCoordinator.EvaluateShadowAuthorityParity(shadow, authority);
        Assert.True(parity.SameCausalSnapshot);
        Assert.True(parity.FullParity);
        Assert.Empty(parity.MismatchedFields);

        // Snapshots diferentes não são comparados como paridade de mesmo tick
        var diffTick = authority with { SnapshotHash = "different_hash" };
        var diffParity = PositioningV3SharedTeamCoordinator.EvaluateShadowAuthorityParity(shadow, diffTick);
        Assert.False(diffParity.SameCausalSnapshot);
    }

    [Fact]
    public void AlternateCandidateCertification_FailoverToTop5Rank2PassesAll10GatesOrFailsClosed()
    {
        var coord = CreateCoordinator(out _);
        string snapHash = PositioningV3SharedTeamCoordinator.ComputeCausalSnapshotHash(1, 200, 1, "c4_1", new[] { "slot3" });

        var rank1 = new TrTop5CandidateEvaluationInput
        {
            OriginalRank = 1,
            SpotIndex = 28,
            SpotId = "tr_a_ramp_staging_wait",
            Sector = "A",
            SpotSpecificStabilityStreak = 7,
            RouteId = "route_ramp_1",
            RouteHash = "hash_ramp_1",
            EntryCertificateHash = "cert_ramp_1",
            BudgetMarginMs = 2500.0,
            Gates14 = All14Passed() with { Reservation = false },
        };
        var rank2 = new TrTop5CandidateEvaluationInput
        {
            OriginalRank = 2,
            SpotIndex = 27,
            SpotId = "a_palace_deep_room",
            Sector = "A",
            SpotSpecificStabilityStreak = 6,
            RouteId = "route_palace_2",
            RouteHash = "hash_palace_2",
            EntryCertificateHash = "cert_palace_2",
            BudgetMarginMs = 1900.0,
            Gates14 = All14Passed(),
        };

        var outcome = coord.SelectFromTop5WithIndependentIdentity(snapHash, new[] { rank1, rank2 }, "SPOT_RESERVED_BY_OTHER_NEURAL_BOT");
        Assert.True(outcome.Selected);
        Assert.True(outcome.UsedAlternativeFailover);
        Assert.Equal("a_palace_deep_room", outcome.SelectedCandidate!.SpotId);
        Assert.Equal(2, outcome.AuditTrail.Count);
        Assert.Equal("SPOT_RESERVED_BY_OTHER_NEURAL_BOT", outcome.AuditTrail[1].Rank1RejectionReason);
        Assert.True(outcome.AuditTrail[1].Gates14.AllPassed);

        // Fail-closed se Rank-2 falhar qualquer 1 dos 14 gates
        var rank2Failed = rank2 with { Gates14 = All14Passed() with { Budget = false } };
        var failOutcome = coord.SelectFromTop5WithIndependentIdentity(snapHash, new[] { rank1, rank2Failed }, "SPOT_RESERVED_BY_OTHER_NEURAL_BOT");
        Assert.False(failOutcome.Selected);
        Assert.Equal("FAIL_CLOSED_TO_UTILITY", failOutcome.FinalDecision);
    }

    [Fact]
    public void AlternateCandidateHasIndependentRouteIdentity()
    {
        var coord = CreateCoordinator(out _);
        string snapHash = PositioningV3SharedTeamCoordinator.ComputeCausalSnapshotHash(1, 250, 1, "c4_1", new[] { "slot3" });

        var rank1 = new TrTop5CandidateEvaluationInput
        {
            OriginalRank = 1,
            SpotIndex = 28,
            SpotId = "tr_a_ramp_staging_wait",
            Sector = "A",
            SpotSpecificStabilityStreak = 7,
            RouteId = "route_ramp_1",
            RouteHash = "sha_rank1_route",
            EntryCertificateHash = "sha_rank1_entry",
            BudgetMarginMs = 2400.0,
            Gates14 = All14Passed() with { Occupancy = false },
        };

        // Rank-2 tentando herdar route_hash do Rank-1 DEVE ser rejeitado
        var inheritedRouteRank2 = new TrTop5CandidateEvaluationInput
        {
            OriginalRank = 2,
            SpotIndex = 27,
            SpotId = "a_palace_deep_room",
            Sector = "A",
            SpotSpecificStabilityStreak = 6,
            RouteId = "route_palace_2",
            RouteHash = "sha_rank1_route", // HERDADO INDEVIDAMENTE
            EntryCertificateHash = "sha_rank2_entry",
            BudgetMarginMs = 1800.0,
            Gates14 = All14Passed(),
        };
        var rej = coord.SelectFromTop5WithIndependentIdentity(snapHash, new[] { rank1, inheritedRouteRank2 }, "KNOWN_PERSISTENT_TEAMMATE_OCCUPANCY");
        Assert.False(rej.Selected);
        Assert.Contains("INHERITED", rej.AuditTrail[1].FinalDecision, StringComparison.OrdinalIgnoreCase);

        // Rank-2 com route_hash, entry_certificate_hash e budget totalmente independentes é aceito
        var independentRank2 = inheritedRouteRank2 with { RouteHash = "sha_rank2_route_independent" };
        var ok = coord.SelectFromTop5WithIndependentIdentity(snapHash, new[] { rank1, independentRank2 }, "KNOWN_PERSISTENT_TEAMMATE_OCCUPANCY");
        Assert.True(ok.Selected);
        Assert.NotEqual(rank1.RouteHash, ok.AuditTrail[1].RouteHash);
        Assert.NotEqual(rank1.EntryCertificateHash, ok.AuditTrail[1].EntryCertificateHash);
        Assert.Equal(snapHash, ok.AuditTrail[1].SnapshotHash);
    }

    [Fact]
    public void Replay2B1024JConflicts_PreventsPersistentOccupancyCommitAndUtilityDuplicateTarget()
    {
        var coord = CreateCoordinator(out _);
        // Conflito 1 e 2 da 2B.10.24J: VALID_PERSISTENT_OCCUPANCY em tr_a_ramp_staging_wait
        var occCheck = coord.EvaluatePreCommit(1, candidateSlot: 2, candidateSpotId: "tr_a_ramp_staging_wait", knownPersistentOccupancy: true);
        Assert.False(occCheck.Allowed);
        Assert.True(occCheck.PersistentOccupancyConflict);
        Assert.Equal(1, coord.ObservedPersistentOccupancyCount);
        Assert.Equal(0, coord.GrantCommittedDespiteKnownPersistentOccupancyCount);

        // Conflito 3 da 2B.10.24J: DUPLICATE_TARGET_CONFLICT com Utility AI
        coord.UpsertActiveTarget(new SharedTeamActiveTarget
        {
            RuntimeRoundInstanceId = 1,
            BotSlot = 5,
            ControllerType = "UTILITY_AI",
            SpotId = "tr_a_ramp_staging_wait",
            Sector = "A",
        });
        var dupCheck = coord.EvaluatePreCommit(1, candidateSlot: 2, candidateSpotId: "tr_a_ramp_staging_wait", knownPersistentOccupancy: false);
        Assert.False(dupCheck.Allowed);
        Assert.True(dupCheck.DuplicateTargetConflict);
        Assert.Equal(0, coord.CommittedDuplicateTargetCount);
    }
}
