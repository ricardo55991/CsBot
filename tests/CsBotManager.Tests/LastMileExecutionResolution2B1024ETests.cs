using System;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public class LastMileExecutionResolution2B1024ETests
{
    private static TrObjectiveContextSnapshot MakeObj(int botSlot = 7) => new()
    {
        RuntimeRoundInstanceId = 1,
        ScoreRoundId = 1,
        BombState = TrBombState.CARRIED_BY_TEAMMATE,
        BombPositionKnown = true,
        CarrierIdentityKnown = true,
        TargetBombsiteKnown = true,
        C4CarrierSlot = 2,
        IsCandidateCarrier = false,
        TargetBombsite = "A",
        BombRevision = "rev1",
        PlantIntent = false,
        ObjectiveAuthorityOwnerSlot = -1,
    };

    private static TrSingleActiveGrantState MakeGrant(int botSlot = 7, int grantedTick = 1000) => new()
    {
        RunId = "test_2b1024e",
        RuntimeRoundInstanceId = 1,
        ScoreRoundId = 1,
        Team = "TR",
        BotSlot = botSlot,
        PlayerPseudonym = "tr_bot",
        TransactionId = "tx_1",
        PositioningLeaseId = "lease_1",
        ReservationId = "res_1",
        GrantedTick = grantedTick,
        RouteStartTick = grantedTick,
        FrozenSnapshot = new TrCausalPreHandoffSnapshot
        {
            RunId = "test_2b1024e",
            RuntimeRoundInstanceId = 1,
            ScoreRoundId = 1,
            SnapshotTick = grantedTick,
            BotSlot = botSlot,
            NeuralSpot = "tr_a_ramp_staging_wait",
            UtilitySectorCanonical = CanonicalSector.A,
            PlanRevision = 1,
            RoleRevision = 1,
            ProjectedRole = TrOffensiveRole.SUPPORT,
            BombState = TrBombState.CARRIED_BY_TEAMMATE,
            BombPositionKnown = true,
            TargetBombsiteKnown = true,
            C4CarrierSlot = 2,
            IsCandidateCarrier = false,
            TargetBombsite = "A",
            BombRevision = "rev1",
            PlantIntent = false,
            ObjectiveAuthorityOwnerSlot = -1,
        }
    };

    [Fact]
    public void ValidPersistentOccupancyStillBlocks()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(botSlot: 7);
        var obs = new TrSinglePostGrantObservation
        {
            Tick = 1200,
            CurrentObjectiveSnapshot = MakeObj(7),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 7,
            OccupancyOccupantSlot = 2,
            OccupancyPersistenceTicks = 20,
            OccupancyDistanceUnits = 60.0,
            OccupancyOccupantLeaving = false,
            OccupancyOccupantFastTransit = false,
        };
        var dec = coord.EvaluatePostGrantTrigger(grant, obs);
        Assert.True(dec.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", dec.Reason);
    }

    [Fact]
    public void TransientFastTransitOutsideCoreDoesNotFallbackImmediately()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(botSlot: 7);
        var obs = new TrSinglePostGrantObservation
        {
            Tick = 1200,
            CurrentObjectiveSnapshot = MakeObj(7),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 7,
            OccupancyOccupantSlot = 1,
            OccupancyPersistenceTicks = 16,
            OccupancyDistanceUnits = 116.2,
            OccupancyOccupantLeaving = false,
            OccupancyOccupantFastTransit = true,
        };
        var dec = coord.EvaluatePostGrantTrigger(grant, obs);
        Assert.False(dec.ShouldFallback);
    }

    [Fact]
    public void OccupantLeavingSpotIsRecognizedAndDoesNotTriggerPrematureFallback()
    {
        var map = new PositioningV3OccupancyPersistenceMap();
        map.ObserveMotion(1, "tr_a_ramp_staging_wait", 1, true, 100.0, 400f, -1580f, 1000, out bool l1, out _);
        Assert.False(l1);
        map.ObserveMotion(1, "tr_a_ramp_staging_wait", 1, true, 145.0, 350f, -1580f, 1016, out bool l2, out double spd);
        Assert.True(l2);
        Assert.True(spd > 100.0);

        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(botSlot: 7);
        var obs = new TrSinglePostGrantObservation
        {
            Tick = 1016,
            CurrentObjectiveSnapshot = MakeObj(7),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 7,
            OccupancyOccupantSlot = 1,
            OccupancyPersistenceTicks = 16,
            OccupancyDistanceUnits = 145.0,
            OccupancyOccupantLeaving = l2,
            OccupancyOccupantFastTransit = true,
        };
        Assert.False(coord.EvaluatePostGrantTrigger(grant, obs).ShouldFallback);
    }

    [Fact]
    public void FastTransitPastCausalWindowStillBlocks()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(botSlot: 7);
        var obs = new TrSinglePostGrantObservation
        {
            Tick = 1300,
            CurrentObjectiveSnapshot = MakeObj(7),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 7,
            OccupancyOccupantSlot = 1,
            OccupancyPersistenceTicks = PositioningV3TrSingleAuthorityCoordinator.TransientOccupancyCausalWindowTicks,
            OccupancyDistanceUnits = 120.0,
            OccupancyOccupantLeaving = false,
            OccupancyOccupantFastTransit = true,
        };
        var dec = coord.EvaluatePostGrantTrigger(grant, obs);
        Assert.True(dec.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", dec.Reason);
    }

    [Fact]
    public void RouteTimeoutDoesNotFireBeforeMovementIsPossible()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(botSlot: 7);
        var obs = new TrSinglePostGrantObservation
        {
            Tick = 2500,
            CurrentObjectiveSnapshot = MakeObj(7),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            ElapsedAuthoritySeconds = 20.0,
            MovementPossibleNow = false,
        };
        Assert.False(coord.EvaluatePostGrantTrigger(grant, obs).ShouldFallback);

        var obsMoving = obs with { MovementPossibleNow = true };
        var dec = coord.EvaluatePostGrantTrigger(grant, obsMoving);
        Assert.True(dec.ShouldFallback);
        Assert.Equal("ROUTE_TIMEOUT", dec.Reason);
    }

    [Fact]
    public void StaleOccupancyMotionStateIsClearedOnRoundClear()
    {
        var map = new PositioningV3OccupancyPersistenceMap();
        map.ObserveMotion(1, "tr_a_ramp_staging_wait", 1, true, 100.0, 400f, -1580f, 1000, out _, out _);
        map.ClearRound(1);
        map.ObserveMotion(1, "tr_a_ramp_staging_wait", 1, true, 145.0, 350f, -1580f, 1016, out bool leavingAfterClear, out _);
        Assert.False(leavingAfterClear);
    }
}
