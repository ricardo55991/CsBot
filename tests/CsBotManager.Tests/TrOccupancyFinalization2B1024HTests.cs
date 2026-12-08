using System;
using System.Collections.Generic;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Macrofase 2B.10.24H — Testes exatos das sequencias completas R45 e R59,
/// precedencia de OccupancyOccupantLeaving ate 160 ticks, fail-closed imediato e integridade causal.
/// </summary>
public sealed class TrOccupancyFinalization2B1024HTests
{
    private const float SpotX = 320.0f, SpotY = -1590.0f, SpotZ = -168.0f;
    private const string SpotId = "tr_a_ramp_staging_wait";

    private static TrObjectiveContextSnapshot MakeObj(int botSlot = 9, int carrierSlot = 6, long round = 45) => new()
    {
        RuntimeRoundInstanceId = round,
        ScoreRoundId = (int)round,
        BombState = TrBombState.CARRIED_BY_TEAMMATE,
        BombPositionKnown = true,
        CarrierIdentityKnown = true,
        TargetBombsiteKnown = true,
        C4CarrierSlot = carrierSlot,
        IsCandidateCarrier = false,
        TargetBombsite = "A",
        BombRevision = "rev1",
        PlantIntent = false,
        ObjectiveAuthorityOwnerSlot = -1,
    };

    private static TrSingleActiveGrantState MakeGrant(int botSlot, long round, int grantedTick) => new()
    {
        RunId = "test_2b1024h",
        RuntimeRoundInstanceId = round,
        ScoreRoundId = (int)round,
        Team = "TR",
        BotSlot = botSlot,
        PlayerPseudonym = $"tr_{botSlot}",
        TransactionId = $"tx_{round}",
        PositioningLeaseId = $"lease_{round}",
        ReservationId = $"res_{round}",
        GrantedTick = grantedTick,
        RouteStartTick = grantedTick,
        FrozenSnapshot = new TrCausalPreHandoffSnapshot
        {
            RunId = "test_2b1024h",
            RuntimeRoundInstanceId = round,
            ScoreRoundId = (int)round,
            SnapshotTick = grantedTick,
            BotSlot = botSlot,
            NeuralSpot = SpotId,
            UtilitySectorCanonical = CanonicalSector.A,
            PlanRevision = 1,
            RoleRevision = 1,
            ProjectedRole = TrOffensiveRole.SUPPORT,
            BombState = TrBombState.CARRIED_BY_TEAMMATE,
            BombPositionKnown = true,
            TargetBombsiteKnown = true,
            C4CarrierSlot = botSlot == 9 ? 6 : 5,
            IsCandidateCarrier = false,
            TargetBombsite = "A",
            BombRevision = "rev1",
            PlantIntent = false,
            ObjectiveAuthorityOwnerSlot = -1,
        }
    };

    private static (TrSinglePostGrantDecision Decision, RuntimeOccupancyDecision OccDec, bool Leaving, bool FastTransit, double OwnerDist)
        EvaluateRealPipelineStep(
            PositioningV3TrSingleAuthorityCoordinator coord,
            PositioningV3OccupancyPersistenceMap persistence,
            TrSingleActiveGrantState grant,
            int carrierSlot,
            int tick,
            float ownerX, float ownerY, float ownerZ,
            float occX, float occY, float occZ,
            string occTargetSpot = "a_palace_deep_room",
            IReadOnlyList<NeuralSpotReservation>? reservations = null)
    {
        var slots = new[]
        {
            new RuntimeSlotInput
            {
                Slot = grant.BotSlot, PlayerPseudonym = grant.PlayerPseudonym, Team = "T", ControllerId = "OPENING_CANARY",
                IsAlive = true, HasLivePawnPosition = true, LiveX = ownerX, LiveY = ownerY, LiveZ = ownerZ,
                HasOpeningSession = true, HasMovementLease = true, CurrentTargetSpot = SpotId, CurrentRouteId = "r_owner"
            },
            new RuntimeSlotInput
            {
                Slot = grant.FrozenSnapshot.C4CarrierSlot, PlayerPseudonym = $"tr_{grant.FrozenSnapshot.C4CarrierSlot}", Team = "T", ControllerId = "UTILITY_AI",
                IsAlive = true, HasLivePawnPosition = true, LiveX = occX, LiveY = occY, LiveZ = occZ,
                HasOpeningSession = false, HasMovementLease = false, CurrentTargetSpot = occTargetSpot, CurrentRouteId = "r_occ"
            }
        };

        var resList = reservations ?? new[]
        {
            new NeuralSpotReservation
            {
                ReservationId = grant.ReservationId,
                RuntimeRoundInstanceId = grant.RuntimeRoundInstanceId,
                BotSlot = grant.BotSlot,
                SpotId = SpotId,
                State = NeuralSpotReservationState.ACTIVE,
            }
        };

        var snap = PositioningV3RuntimeOccupancySnapshot.Capture(
            grant.RunId, grant.RuntimeRoundInstanceId, grant.ScoreRoundId, tick, "T",
            SpotId, SpotX, SpotY, SpotZ, grant.BotSlot, slots, resList, persistence: persistence);
        var occDec = PositioningV3RuntimeOccupancyEvaluator.Evaluate(
            snap, grant.BotSlot, grant.RuntimeRoundInstanceId, SpotId,
            PositioningV3TrSingleAuthorityCoordinator.ExternalOccupancyRadiusUnits,
            PositioningV3TrSingleAuthorityCoordinator.ExternalOccupancyPersistenceTicks,
            ignoreExternalsWhenOwnerInsideWithReservation: false);

        var ownerState = snap.OccupantFor(grant.BotSlot);
        bool ownerStale = ownerState == null || !ownerState.HasPosition || !double.IsFinite(ownerState.DistanceToFrozenNeuralSpot) || ownerState.DistanceToFrozenNeuralSpot < 0.0;
        double ownerDist = ownerStale ? double.NaN : ownerState!.DistanceToFrozenNeuralSpot;

        bool leaving = false, fast = false;
        if (occDec.OccupantSlot >= 0 && occDec.OccupantSlot != grant.BotSlot && occDec.DistanceUnits >= 0.0)
        {
            bool inside = occDec.DistanceUnits <= PositioningV3TrSingleAuthorityCoordinator.ExternalOccupancyRadiusUnits;
            persistence.ObserveMotion(
                grant.RuntimeRoundInstanceId, SpotId, occDec.OccupantSlot,
                inside, occDec.DistanceUnits, occDec.OccupantX, occDec.OccupantY, tick,
                out leaving, out double spd2d);
            fast = spd2d >= PositioningV3TrSingleAuthorityCoordinator.FastTransitMinSpeedUnitsPerSec;
        }

        var obs = new TrSinglePostGrantObservation
        {
            Tick = tick,
            CurrentObjectiveSnapshot = MakeObj(grant.BotSlot, carrierSlot, grant.RuntimeRoundInstanceId),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = occDec.Classification,
            OccupancyOwnerSlot = occDec.OwnerSlot,
            OccupancyOccupantSlot = occDec.OccupantSlot,
            OccupancyPersistenceTicks = occDec.PersistenceTicks,
            OccupancyDistanceUnits = occDec.DistanceUnits,
            OccupancyEvidenceComplete = occDec.EvidenceComplete,
            OccupancyReason = occDec.Reason,
            OccupancyOccupantLeaving = leaving,
            OccupancyOccupantFastTransit = fast,
            OwnerPhysicalDistanceToTarget = ownerDist,
            OwnerDistanceStale = ownerStale,
        };
        return (coord.EvaluatePostGrantTrigger(grant, obs), occDec, leaving, fast, ownerDist);
    }

    [Fact]
    public void R45_FullTickSequence_DoesNotFireSpotOccupiedAndExitsRadiusSafely()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var persistence = new PositioningV3OccupancyPersistenceMap();
        var grant = MakeGrant(botSlot: 9, round: 45, grantedTick: 124880);

        // Coordenadas reais do ocupante slot 6 em R45 (2B.10.24G Canary60) enquanto o dono slot 9 estava a ~343.9u (650,-1680,-264)
        var trajectory = new (int Tick, float X, float Y, float Z)[]
        {
            (125072, 499.8f, -1622.9f, -261.9f), // dist ~205.5 (>180)
            (125088, 446.4f, -1616.7f, -235.2f), // entrada <=180u (dist=145.7)
            (125104, 399.1f, -1597.9f, -211.5f), // antigo fallback tick (dist=90.7, p=16)
            (125120, 350.5f, -1602.5f, -187.2f), // dist=38.1, p=32
            (125136, 298.4f, -1606.3f, -139.1f), // dist=39.6, p=48
            (125152, 283.1f, -1596.3f, -111.2f), // dist=68.0, p=64 (leaving)
            (125168, 270.1f, -1574.4f, -133.4f), // dist=62.7, p=80
            (125184, 231.8f, -1567.5f, -176.0f), // dist=91.4, p=96 (precedencia leaving sobre >=96)
            (125200, 198.8f, -1565.9f, -135.6f), // dist=127.8, p=112
            (125216, 145.3f, -1566.0f, -131.3f), // dist=180.1 > 180u (saiu do raio!)
        };

        bool sawLeavingAtOrBefore96 = false;
        bool exitedAt216 = false;
        foreach (var step in trajectory)
        {
            var (dec, occDec, leaving, _, ownerDist) = EvaluateRealPipelineStep(
                coord, persistence, grant, carrierSlot: 6, step.Tick,
                650.0f, -1680.0f, -264.0f, step.X, step.Y, step.Z, "a_palace_deep_room");
            Assert.True(ownerDist > 300.0);
            Assert.False(dec.ShouldFallback, $"R45 nao deve falhar no tick {step.Tick} (p={occDec.PersistenceTicks}, d={occDec.DistanceUnits:F1}, leaving={leaving}, reason={dec.Reason})");
            if (step.Tick >= 125152 && step.Tick < 125216 && leaving) sawLeavingAtOrBefore96 = true;
            if (step.Tick == 125216) exitedAt216 = occDec.Classification == SpotOccupancyClassification.NO_EXTERNAL_OCCUPANT;
        }
        Assert.True(sawLeavingAtOrBefore96, "R45 deve reconhecer OccupancyOccupantLeaving antes ou no tick p=96 (125152..125184)");
        Assert.True(exitedAt216, "R45 slot 6 deve sair do raio (>180u) em tk=125216");
    }

    [Fact]
    public void R59_FullTickSequence_DoesNotFireSpotOccupiedAndExitsRadiusSafely()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var persistence = new PositioningV3OccupancyPersistenceMap();
        var grant = MakeGrant(botSlot: 8, round: 59, grantedTick: 168192);

        // Coordenadas reais do ocupante slot 5 em R59 (2B.10.24G Canary60) com dono distante a ~963u
        var trajectory = new (int Tick, float X, float Y, float Z)[]
        {
            (168224, 483.7f, -1619.8f, -253.8f), // dist=187.2 (>180)
            (168240, 430.8f, -1627.2f, -227.4f), // entrada <=180u (dist=131.1)
            (168256, 383.2f, -1608.9f, -203.5f), // antigo fallback tick (dist=74.9, p=16)
            (168272, 333.4f, -1596.6f, -178.7f), // dist=18.4, p=32
            (168288, 285.2f, -1590.4f, -176.0f), // dist=35.7, p=48 (leaving)
            (168304, 275.3f, -1559.5f, -176.0f), // dist=54.8, p=64
            (168320, 236.9f, -1553.4f, -176.0f), // dist=91.1, p=80
            (168336, 193.0f, -1574.8f, -173.7f), // dist=128.0, p=96 (precedencia leaving sobre >=96)
            (168352, 144.1f, -1583.9f, -172.8f), // dist=176.1, p=112
            (168368, 100.4f, -1611.8f, -170.0f), // dist=220.7 > 180u (saiu do raio!)
        };

        bool sawLeaving = false;
        bool exitedAt368 = false;
        foreach (var step in trajectory)
        {
            var (dec, occDec, leaving, _, ownerDist) = EvaluateRealPipelineStep(
                coord, persistence, grant, carrierSlot: 5, step.Tick,
                1100.0f, -1030.0f, -257.0f, step.X, step.Y, step.Z, "mid_top_mid_boxes");
            Assert.True(ownerDist > 900.0);
            Assert.False(dec.ShouldFallback, $"R59 nao deve falhar no tick {step.Tick} (p={occDec.PersistenceTicks}, d={occDec.DistanceUnits:F1}, leaving={leaving})");
            if (step.Tick >= 168288 && step.Tick < 168368 && leaving) sawLeaving = true;
            if (step.Tick == 168368) exitedAt368 = occDec.Classification == SpotOccupancyClassification.NO_EXTERNAL_OCCUPANT;
        }
        Assert.True(sawLeaving, "R59 deve reconhecer OccupancyOccupantLeaving antes ou no tick p=96");
        Assert.True(exitedAt368, "R59 slot 5 deve sair do raio (>180u) em tk=168368");
    }

    [Fact]
    public void OccupantLeavingPrecedence_HasPriorityOver96TicksUntil160TickCeiling()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(9, 45, 1000);
        var obs = new TrSinglePostGrantObservation
        {
            Tick = 1120,
            CurrentObjectiveSnapshot = MakeObj(9, 6, 45),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 9,
            OccupancyOccupantSlot = 6,
            OccupancyPersistenceTicks = 120, // >= 96, mas < 160
            OccupancyDistanceUnits = 110.0,
            OccupancyEvidenceComplete = true,
            OccupancyOccupantLeaving = true,
            OccupancyOccupantFastTransit = true,
            OwnerPhysicalDistanceToTarget = 400.0,
        };
        Assert.False(coord.EvaluatePostGrantTrigger(grant, obs).ShouldFallback);

        var obsCeiling = obs with { OccupancyPersistenceTicks = PositioningV3TrSingleAuthorityCoordinator.MaxTransientOccupancyOverrideTicks };
        var dec = coord.EvaluatePostGrantTrigger(grant, obsCeiling);
        Assert.True(dec.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", dec.Reason);
    }

    [Fact]
    public void ImmediateFailClosedWhenOccupantStopsOrSlowsBelow100UnitsPerSec()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(9, 45, 1000);
        var obs = new TrSinglePostGrantObservation
        {
            Tick = 1040,
            CurrentObjectiveSnapshot = MakeObj(9, 6, 45),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 9,
            OccupancyOccupantSlot = 6,
            OccupancyPersistenceTicks = 20, // >= 15
            OccupancyDistanceUnits = 110.0,
            OccupancyEvidenceComplete = true,
            OccupancyOccupantLeaving = false,
            OccupancyOccupantFastTransit = false, // velocidade caiu < 100 u/s
            OwnerPhysicalDistanceToTarget = 400.0,
        };
        var dec = coord.EvaluatePostGrantTrigger(grant, obs);
        Assert.True(dec.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", dec.Reason);
    }

    [Fact]
    public void ImmediateFailClosedWhenOccupantReversesOrApproachesSpotAgain()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var persistence = new PositioningV3OccupancyPersistenceMap();
        var grant = MakeGrant(9, 45, 1000);

        // Estava saindo (100u -> 145u em 16t), depois inverte direcao e volta para 120u
        persistence.ObserveMotion(45, SpotId, 6, true, 100.0, 320f, -1490f, 1000, out _, out _);
        persistence.ObserveMotion(45, SpotId, 6, true, 145.0, 320f, -1445f, 1016, out bool l1, out _);
        Assert.True(l1);
        persistence.ObserveMotion(45, SpotId, 6, true, 120.0, 320f, -1470f, 1032, out bool l2, out _);
        Assert.False(l2); // perdeu tendencia de saida

        var obs = new TrSinglePostGrantObservation
        {
            Tick = 1032,
            CurrentObjectiveSnapshot = MakeObj(9, 6, 45),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 9,
            OccupancyOccupantSlot = 6,
            OccupancyPersistenceTicks = 96, // >= 96 sem leaving -> dispara
            OccupancyDistanceUnits = 120.0,
            OccupancyEvidenceComplete = true,
            OccupancyOccupantLeaving = l2,
            OccupancyOccupantFastTransit = true,
            OwnerPhysicalDistanceToTarget = 400.0,
        };
        var dec = coord.EvaluatePostGrantTrigger(grant, obs);
        Assert.True(dec.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", dec.Reason);
    }

    [Fact]
    public void ImmediateFailClosedOnActiveTargetOrReservationConflict()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(9, 45, 1000);
        var baseObs = new TrSinglePostGrantObservation
        {
            Tick = 1002,
            CurrentObjectiveSnapshot = MakeObj(9, 6, 45),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyOwnerSlot = 9,
            OccupancyOccupantSlot = 6,
            OccupancyPersistenceTicks = 1,
            OccupancyDistanceUnits = 120.0,
            OccupancyEvidenceComplete = true,
            OccupancyOccupantLeaving = true,
            OccupancyOccupantFastTransit = true,
            OwnerPhysicalDistanceToTarget = 500.0,
        };

        var targetDec = coord.EvaluatePostGrantTrigger(grant, baseObs with { OccupancyClassification = SpotOccupancyClassification.EXTERNAL_TARGET_CONFLICT });
        Assert.True(targetDec.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", targetDec.Reason);

        var resDec = coord.EvaluatePostGrantTrigger(grant, baseObs with { OccupancyClassification = SpotOccupancyClassification.EXTERNAL_RESERVED_CONFLICT });
        Assert.True(resDec.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", resDec.Reason);
    }

    [Fact]
    public void ImmediateFailClosedWhenOwnerEntersFinalZone135Units()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(9, 45, 1000);
        var obs = new TrSinglePostGrantObservation
        {
            Tick = 1040,
            CurrentObjectiveSnapshot = MakeObj(9, 6, 45),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 9,
            OccupancyOccupantSlot = 6,
            OccupancyPersistenceTicks = 16, // >= 15
            OccupancyDistanceUnits = 85.0,
            OccupancyEvidenceComplete = true,
            OccupancyOccupantLeaving = true,
            OccupancyOccupantFastTransit = true,
            OwnerPhysicalDistanceToTarget = 120.0, // <= 135.0u
        };
        var dec = coord.EvaluatePostGrantTrigger(grant, obs);
        Assert.True(dec.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", dec.Reason);
    }

    [Fact]
    public void ImmediateFailClosedWhenOwnerDistanceIsMissingStaleOrNonFinite()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var grant = MakeGrant(9, 45, 1000);
        var baseObs = new TrSinglePostGrantObservation
        {
            Tick = 1040,
            CurrentObjectiveSnapshot = MakeObj(9, 6, 45),
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentUtilitySectorCanonical = CanonicalSector.A,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 9,
            OccupancyOccupantSlot = 6,
            OccupancyPersistenceTicks = 16,
            OccupancyDistanceUnits = 85.0,
            OccupancyEvidenceComplete = true,
            OccupancyOccupantLeaving = true,
            OccupancyOccupantFastTransit = true,
        };

        Assert.Equal("SPOT_OCCUPIED", coord.EvaluatePostGrantTrigger(grant, baseObs with { OwnerPhysicalDistanceToTarget = double.NaN }).Reason);
        Assert.Equal("SPOT_OCCUPIED", coord.EvaluatePostGrantTrigger(grant, baseObs with { OwnerPhysicalDistanceToTarget = double.PositiveInfinity }).Reason);
        Assert.Equal("SPOT_OCCUPIED", coord.EvaluatePostGrantTrigger(grant, baseObs with { OwnerPhysicalDistanceToTarget = 400.0, OwnerDistanceStale = true }).Reason);
        Assert.Equal("SPOT_OCCUPIED", coord.EvaluatePostGrantTrigger(grant, baseObs with { OwnerPhysicalDistanceToTarget = 400.0, OccupancyEvidenceComplete = false }).Reason);
    }

    [Fact]
    public void OwnerPhysicalDistanceRecalculatedTickByTickInSameSnapshot()
    {
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var persistence = new PositioningV3OccupancyPersistenceMap();
        var grant = MakeGrant(botSlot: 9, round: 45, grantedTick: 124880);

        // Tick 125088: dono distante (343.9u), ocupante entra
        var s1 = EvaluateRealPipelineStep(coord, persistence, grant, 6, 125088, 650f, -1680f, -264f, 446.4f, -1616.7f, -235.2f);
        Assert.True(s1.OwnerDist > 300.0);
        Assert.False(s1.Decision.ShouldFallback);

        // Tick 125104: dono entra na zona final (120u) e ocupante a 90.7u com p=16 >= 15 -> fail-closed imediato
        var s2 = EvaluateRealPipelineStep(coord, persistence, grant, 6, 125104, SpotX + 120f, SpotY, SpotZ, 399.1f, -1597.9f, -211.5f);
        Assert.InRange(s2.OwnerDist, 119.0, 121.0);
        Assert.True(s2.Decision.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", s2.Decision.Reason);
    }
}
