using System.Collections.Generic;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Testes unitarios direcionados da Macrofase 2B.10.24B (FASE E):
/// garante que CARRIER_SPOT_CONFLICT remove apenas penalidade stale (> 180u sem execucao/reserva ativa),
/// mantendo 100% da protecao fisica do carrier dentro do raio causal, em execucao ou com reserva ativa.
/// </summary>
public sealed class PositioningV3TrTeamDistributionStaleFix2B1024BTests
{
    private static TrDistributionInput MakeInput(
        IReadOnlyList<TrTeammateState> mates,
        IReadOnlyList<string>? reservedSpots = null)
    {
        return new TrDistributionInput
        {
            CandidateSlot = 2,
            CandidateSpotId = "tr_b_apps_house_staging",
            CandidateSector = "B",
            CandidateRole = TrOffensiveRole.SUPPORT,
            CommittedBombsite = "B",
            Teammates = mates,
            ReservedSpotIds = reservedSpots ?? System.Array.Empty<string>(),
            CriticalEntrySpotIds = System.Array.Empty<string>(),
        };
    }

    [Fact]
    public void CarrierWithinCausalRadiusAlwaysBlocksSpot()
    {
        var dec = PositioningV3TrTeamDistributionGate.Evaluate(MakeInput(new[]
        {
            new TrTeammateState
            {
                Slot = 6,
                Sector = "A",
                Role = TrOffensiveRole.BOMB_CARRIER,
                HasC4 = true,
                TargetSpotId = "a_palace_deep_room",
                DistanceToCandidateSpot = 150.0f,
                ExecutingToTargetSpot = false,
            },
            new TrTeammateState { Slot = 3, Sector = "A", Role = TrOffensiveRole.ENTRY },
        }));

        Assert.False(dec.Approved);
        Assert.Contains("CARRIER_SPOT_CONFLICT:6", dec.Rejections);
    }

    [Fact]
    public void CarrierActivelyExecutingToSpotBlocksSpotEvenWhenFar()
    {
        var dec = PositioningV3TrTeamDistributionGate.Evaluate(MakeInput(new[]
        {
            new TrTeammateState
            {
                Slot = 6,
                Sector = "B",
                Role = TrOffensiveRole.BOMB_CARRIER,
                HasC4 = true,
                TargetSpotId = "tr_b_apps_house_staging",
                DistanceToCandidateSpot = 1200.0f,
                ExecutingToTargetSpot = true,
            },
            new TrTeammateState { Slot = 3, Sector = "A", Role = TrOffensiveRole.ENTRY },
        }));

        Assert.False(dec.Approved);
        Assert.Contains("CARRIER_SPOT_CONFLICT:6", dec.Rejections);
    }

    [Fact]
    public void CarrierActiveReservationStillBlocksSpot()
    {
        var dec = PositioningV3TrTeamDistributionGate.Evaluate(MakeInput(
            new[]
            {
                new TrTeammateState
                {
                    Slot = 6,
                    Sector = "B",
                    Role = TrOffensiveRole.BOMB_CARRIER,
                    HasC4 = true,
                    TargetSpotId = "tr_b_apps_house_staging",
                    DistanceToCandidateSpot = 1400.0f,
                    ExecutingToTargetSpot = false,
                },
                new TrTeammateState { Slot = 3, Sector = "A", Role = TrOffensiveRole.ENTRY },
            },
            reservedSpots: new[] { "tr_b_apps_house_staging" }));

        Assert.False(dec.Approved);
        Assert.Contains("RESERVATION_CONFLICT:tr_b_apps_house_staging", dec.Rejections);
    }

    [Fact]
    public void StaleStaticStagingSpotFarFromCarrierDoesNotFalselyBlock()
    {
        var dec = PositioningV3TrTeamDistributionGate.Evaluate(MakeInput(new[]
        {
            new TrTeammateState
            {
                Slot = 6,
                Sector = "B",
                Role = TrOffensiveRole.BOMB_CARRIER,
                HasC4 = true,
                TargetSpotId = "tr_b_apps_house_staging",
                DistanceToCandidateSpot = 2054.09f,
                ExecutingToTargetSpot = false,
            },
            new TrTeammateState { Slot = 3, Sector = "A", Role = TrOffensiveRole.ENTRY },
        }));

        Assert.True(dec.Approved, string.Join(",", dec.Rejections));
        Assert.DoesNotContain(dec.Rejections, r => r.StartsWith("CARRIER_SPOT_CONFLICT"));
    }

    [Fact]
    public void UnknownDistancePreservesConservativeFallback()
    {
        var dec = PositioningV3TrTeamDistributionGate.Evaluate(MakeInput(new[]
        {
            new TrTeammateState
            {
                Slot = 6,
                Sector = "B",
                Role = TrOffensiveRole.BOMB_CARRIER,
                HasC4 = true,
                TargetSpotId = "tr_b_apps_house_staging",
                DistanceToCandidateSpot = -1f,
                ExecutingToTargetSpot = false,
            },
            new TrTeammateState { Slot = 3, Sector = "A", Role = TrOffensiveRole.ENTRY },
        }));

        Assert.False(dec.Approved);
        Assert.Contains("CARRIER_SPOT_CONFLICT:6", dec.Rejections);
    }
}
