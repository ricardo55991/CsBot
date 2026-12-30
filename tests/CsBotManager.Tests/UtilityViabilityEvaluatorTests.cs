using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class UtilityViabilityEvaluatorTests
{
    private static UtilityCandidateContext MakeCandidate(
        int slot = 1,
        CsTeam team = CsTeam.CounterTerrorist,
        bool hasInv = true,
        bool enemyVis = false,
        bool objLock = false,
        bool c4 = false,
        string site = "A",
        bool anchor = false,
        bool entry = false,
        bool hasSub = false,
        float x = 0f, float y = 0f, float z = 0f)
        => new(
            Slot: slot,
            BotName: $"Bot{slot}",
            Team: team,
            IsAlive: true,
            IsEnemyVisible: enemyVis,
            IsTeamControlled: true,
            HasRequiredUtilityInInventory: hasInv,
            IsC4Carrier: c4,
            HasActiveUtilityTask: false,
            WeaponWriterAuthorized: true,
            IsObjectiveOrLeaseLocked: objLock,
            ObjectiveLockReason: objLock ? "BombObjective:Defusing" : "",
            OriginX: x, OriginY: y, OriginZ: z,
            VelX: 0f, VelY: 0f, VelZ: 0f,
            AssignedSite: site,
            IsAnchorRole: anchor,
            IsEntryRole: entry,
            HasSameSiteSubstitute: hasSub);

    private static UtilityPlayContext MakePlay(
        string kind = "smoke",
        int def = 45,
        ResolvedSite targetSite = ResolvedSite.A,
        float standX = 100f, float standY = 0f, float standZ = 0f,
        float deadline = 14f,
        float roundRem = 90f,
        bool isRetake = false,
        bool hasTarget = true,
        bool flashApproved = true)
        => new(
            UtilityKind: kind,
            WeaponDefIndex: def,
            LineupId: "test_lineup",
            TargetSectorId: "caverna",
            TargetSite: targetSite,
            StandX: standX, StandY: standY, StandZ: standZ,
            PlayDeadlineSeconds: deadline,
            RoundTimeRemaining: roundRem,
            IsRetakeOnPlantedSite: isRetake,
            AllowCrossSitePull: false,
            IsSectorAlreadyCovered: false,
            IsLineupOnCooldown: false,
            HasValidGeometricTarget: hasTarget,
            FlashSafetyApproved: flashApproved,
            FlashSafetyReason: flashApproved ? "APPROVED_SAFE" : "FLASH_ALLY_EXPOSED_PREVENTED");

    [Fact]
    public void AllowsLongerThan1150WhenNavEtaFitsPlayDeadline()
    {
        // Ajuste obrigatório B: 1150u NÃO é limite universal — se ETA real cabe no prazo, aprova!
        var cand = MakeCandidate(site: "A");
        var play = MakePlay(deadline: 15f, roundRem: 90f);

        var res = UtilityViabilityEvaluator.Evaluate(
            cand, play, navDistanceProvider: (_, _, _, _, _, _) => 1500f); // eta = 1500/215 + 2.8 = 9.78s <= 15s

        Assert.True(res.IsViable);
        Assert.True(res.UsedNavMeshDistance);
        Assert.Equal(1500f, res.NavigableDistanceUnits);
        Assert.InRange(res.EstimatedEtaSeconds!.Value, 9.5f, 10.1f);
    }

    [Fact]
    public void RejectsWhenNavEtaExceedsPlayDeadline()
    {
        var cand = MakeCandidate(site: "A");
        var play = MakePlay(deadline: 10f, roundRem: 90f);

        var res = UtilityViabilityEvaluator.Evaluate(
            cand, play, navDistanceProvider: (_, _, _, _, _, _) => 2400f); // eta = 13.96s > 10s

        Assert.False(res.IsViable);
        Assert.Equal("ETA_EXCEEDS_PLAY_DEADLINE", res.ReasonCode);
    }

    [Fact]
    public void ProtectsOppositeSiteAnchorUnlessRetake()
    {
        var anchorB = MakeCandidate(site: "B", anchor: true, hasSub: true);
        var playA = MakePlay(targetSite: ResolvedSite.A, isRetake: false);

        var deny = UtilityViabilityEvaluator.Evaluate(anchorB, playA, (_, _, _, _, _, _) => 600f);
        Assert.False(deny.IsViable);
        Assert.Equal("OPPOSITE_SITE_ANCHOR_PROTECTED", deny.ReasonCode);

        var retakeA = MakePlay(targetSite: ResolvedSite.A, isRetake: true);
        var allow = UtilityViabilityEvaluator.Evaluate(anchorB, retakeA, (_, _, _, _, _, _) => 600f);
        Assert.True(allow.IsViable);
    }

    [Fact]
    public void RejectsMissingInventoryObjectiveLockAndCombat()
    {
        var play = MakePlay();
        Assert.Equal("INVENTORY_MISSING", UtilityViabilityEvaluator.Evaluate(MakeCandidate(hasInv: false), play).ReasonCode);
        Assert.Equal("OBJECTIVE_LOCK", UtilityViabilityEvaluator.Evaluate(MakeCandidate(objLock: true), play).ReasonCode);
        Assert.Equal("COMBAT_INTERRUPTION", UtilityViabilityEvaluator.Evaluate(MakeCandidate(enemyVis: true), play).ReasonCode);
        Assert.Equal("OBJECTIVE_LOCK", UtilityViabilityEvaluator.Evaluate(MakeCandidate(team: CsTeam.Terrorist, c4: true), play).ReasonCode);
    }

    [Fact]
    public void ResolvesCorrectMolotovDefIndexPerTeam()
    {
        Assert.Equal(48, UtilityLineupTaskCoordinator.ResolveDefIndex("molotov", CsTeam.CounterTerrorist));
        Assert.Equal(46, UtilityLineupTaskCoordinator.ResolveDefIndex("molotov", CsTeam.Terrorist));
    }

    [Fact]
    public void RejectsUnreachableNavMeshSpot()
    {
        var res = UtilityViabilityEvaluator.Evaluate(
            MakeCandidate(), MakePlay(), navDistanceProvider: (_, _, _, _, _, _) => null);
        Assert.False(res.IsViable);
        Assert.Equal("STANDSPOT_UNREACHABLE", res.ReasonCode);
    }
}
