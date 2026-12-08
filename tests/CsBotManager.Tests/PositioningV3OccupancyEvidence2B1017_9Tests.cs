using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.17.9 — ocupante externo auditavel, admissao reproduzivel e canary CT_SINGLE.
/// Exercita as classes reais: PositioningV3RuntimeOccupancySnapshot,
/// PositioningV3OccupancyPersistenceMap, PositioningV3RuntimeOccupancyEvaluator,
/// PositioningV3CtSingleAuthorityCoordinator, PositioningV3NeuralSpotReservationRegistry e
/// PositioningV3AdmissionRejectionCategorizer.
/// </summary>
public sealed class PositioningV3OccupancyEvidence2B1017_9Tests
{
    private const string Spot = "b_short_pillar_hold_apps";
    private const long Round = 1L;
    private const int OwnerSlot = 3;
    private const int ScoreRoundId = 1;
    private const double Radius = PositioningV3SpotOccupancyTracker.RadiusUnits;
    private const int PersistenceLimit = PositioningV3SpotOccupancyTracker.PersistenceTicks;
    private const float SpotX = 0f;
    private const float SpotY = 0f;
    private const float SpotZ = 0f;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    // ---------------------------------------------------------------- slot builders

    private static RuntimeSlotInput SlotInput(
        int slot,
        float x,
        float y,
        float z,
        bool alive = true,
        bool livePosition = true,
        bool openingSession = false,
        string team = "CT",
        string target = "",
        bool hasLease = false) => new()
    {
        Slot = slot,
        PlayerPseudonym = $"p_{slot}",
        Team = team,
        ControllerId = $"slot_{slot}",
        IsAlive = alive,
        HasLivePawnPosition = livePosition,
        LiveX = x,
        LiveY = y,
        LiveZ = z,
        HasOpeningSession = openingSession,
        HasMovementLease = hasLease,
        CurrentTargetSpot = target,
        CurrentRouteId = string.Empty
    };

    private static NeuralSpotReservation Reservation(int slot, string spot = Spot, long round = Round) => new()
    {
        ReservationId = $"nres_r{round}_s{slot}",
        RunId = "run_2b1017_9",
        RuntimeRoundInstanceId = round,
        ScoreRoundId = ScoreRoundId,
        BotSlot = slot,
        PlayerPseudonym = $"p_{slot}",
        SpotId = spot,
        SpotIndex = 3,
        Sector = "B",
        TransactionId = $"tx_r{round}_s{slot}",
        LeaseId = $"lease_{slot}",
        CreatedTick = 900,
        State = NeuralSpotReservationState.ACTIVE
    };

    private static PositioningV3RuntimeOccupancySnapshot Capture(
        IReadOnlyList<RuntimeSlotInput> slots,
        int ownerSlot = OwnerSlot,
        IReadOnlyList<NeuralSpotReservation>? reservations = null,
        IReadOnlyDictionary<int, (float X, float Y, float Z)>? authority = null,
        IReadOnlyDictionary<int, (float X, float Y, float Z)>? canary = null,
        PositioningV3OccupancyPersistenceMap? persistence = null,
        long tick = 1000) =>
        PositioningV3RuntimeOccupancySnapshot.Capture(
            "run_2b1017_9", Round, ScoreRoundId, tick, "CT", Spot,
            SpotX, SpotY, SpotZ, ownerSlot, slots, reservations, authority, canary, persistence);

    private static RuntimeOccupancyDecision Evaluate(
        PositioningV3RuntimeOccupancySnapshot snapshot,
        int ownerSlot = OwnerSlot,
        string ownerReservationSpot = Spot) =>
        PositioningV3RuntimeOccupancyEvaluator.Evaluate(
            snapshot, ownerSlot, Round, ownerReservationSpot, Radius, PersistenceLimit);

    private static PostGrantTriggerObservation Obs(
        SpotOccupancyClassification classification,
        bool frozenOccupied,
        SpotOccupancyState legacyState,
        int tick = 1100,
        double distance = -1.0,
        int persistence = 0) => new()
    {
        Tick = tick,
        FrozenSpotOccupiedNow = frozenOccupied,
        SpotOccupancy = legacyState,
        OccupancyClassification = classification,
        OccupancyDecision = classification switch
        {
            SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY => SpotOccupancyDecision.EXTERNAL_PERSISTENT_OCCUPANCY,
            SpotOccupancyClassification.EXTERNAL_RESERVED_CONFLICT => SpotOccupancyDecision.EXTERNAL_RESERVED_CONFLICT,
            SpotOccupancyClassification.EXTERNAL_TRANSIENT_OCCUPANCY => SpotOccupancyDecision.EXTERNAL_TRANSIENT_OCCUPANCY,
            SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED => SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED,
            SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN => SpotOccupancyDecision.OCCUPANT_IDENTITY_UNKNOWN,
            _ => SpotOccupancyDecision.NO_OCCUPANT
        },
        OccupancyOwnerSlot = OwnerSlot,
        OccupancyOccupantSlot = 6,
        OccupancyPersistenceTicks = persistence,
        OccupancyOwnerDistanceUnits = distance,
        OccupancyEvidenceComplete = classification != SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN,
        OccupancySnapshotLiveSlots = 5,
        FrozenSpotReachableNow = true,
        BotAlive = true
    };

    private static PositioningV3ActiveGrantState Grant(int grantedTick = 1000) => new()
    {
        RuntimeRoundInstanceId = Round,
        ScoreRoundId = ScoreRoundId,
        BotSlot = OwnerSlot,
        PlayerPseudonym = $"p_{OwnerSlot}",
        FrozenNeuralSpot = Spot,
        FrozenNeuralSector = "B",
        NeuralSectorCanonical = CanonicalSector.B,
        FrozenUtilitySector = "Bombsite B",
        FrozenUtilitySectorRaw = "Bombsite B",
        FrozenUtilitySectorCanonical = CanonicalSector.B,
        TransactionId = $"tx_r{Round}_s{OwnerSlot}",
        PositioningLeaseId = $"lease_{OwnerSlot}",
        FrozenRouteId = "route_b_21",
        RouteVersion = "v1",
        GrantedTick = grantedTick,
        RouteStartTick = grantedTick,
        FrozenWaypointCount = 21,
        CommitSnapshot = new CommitTriggerSnapshot
        {
            PlanRevisionAtGrant = 3,
            RoleRevisionAtGrant = 2,
            RoleAtGrant = "Anchor",
            UtilitySectorRaw = "Bombsite B",
            UtilitySectorCanonical = CanonicalSector.B,
            FrozenUtilitySectorRaw = "Bombsite B",
            FrozenUtilitySectorCanonical = CanonicalSector.B,
            TargetX = -1393.0f,
            TargetY = 248.6f,
            TargetZ = -168.0f,
            TotalWaypoints = 21
        }
    };

    // ================================================================ 01
    [Fact]
    public void OccupancySnapshotIncludesBotsWithoutCanarySession()
    {
        var snapshot = Capture(new[]
        {
            SlotInput(1, 0f, 50f, 0f, openingSession: false)
        }, ownerSlot: 99);

        Assert.Equal(1, snapshot.LiveSlotCount);
        Assert.Equal(1, snapshot.PositionedSlotCount);
        Assert.Equal(0, snapshot.UnknownSlotCount);
        var occ = Assert.Single(snapshot.Occupants);
        Assert.Equal(1, occ.Slot);
        Assert.False(occ.HasOpeningSession);
        Assert.Equal(OccupancyPositionSource.LIVE_PAWN_POSITION, occ.PositionSource);
        Assert.Equal("LIVE_PAWN_POSITION", PositioningV3RuntimeOccupancySnapshot.SourceLabel(occ.PositionSource));
    }

    // ================================================================ 02
    [Fact]
    public void OccupancySnapshotIncludesAllAliveTeamSlots()
    {
        var snapshot = Capture(new[]
        {
            SlotInput(1, 400f, 0f, 0f),
            SlotInput(4, 410f, 0f, 0f),
            SlotInput(6, 420f, 0f, 0f),
            SlotInput(8, 430f, 0f, 0f),
            SlotInput(10, 440f, 0f, 0f),
            SlotInput(2, 5f, 0f, 0f, team: "T")
        });

        Assert.Equal(5, snapshot.LiveSlotCount);
        Assert.Equal(5, snapshot.PositionedSlotCount);
        Assert.Equal(0, snapshot.UnknownSlotCount);
        Assert.Equal(new[] { 1, 4, 6, 8, 10 }, snapshot.Occupants.Select(o => o.Slot).OrderBy(s => s).ToArray());
        Assert.True(snapshot.AllLiveSlotsPositioned);
    }

    // ================================================================ 03
    [Fact]
    public void LivePawnPositionHasHighestPriority()
    {
        var authority = new Dictionary<int, (float X, float Y, float Z)>
        {
            [1] = (11f, 11f, 11f),
            [4] = (44f, 44f, 44f)
        };
        var canary = new Dictionary<int, (float X, float Y, float Z)>
        {
            [6] = (66f, 66f, 66f),
            [8] = (88f, 88f, 88f)
        };
        var snapshot = Capture(new[]
        {
            SlotInput(1, 1f, 1f, 1f),
            SlotInput(4, 0f, 0f, 0f, livePosition: false),
            SlotInput(6, 0f, 0f, 0f, livePosition: false),
            SlotInput(8, 0f, 0f, 0f, livePosition: false)
        }, authority: authority, canary: canary);

        Assert.Equal(OccupancyPositionSource.LIVE_PAWN_POSITION, snapshot.OccupantFor(1)!.PositionSource);
        Assert.Equal(1f, snapshot.OccupantFor(1)!.PositionX, 3);
        Assert.Equal(OccupancyPositionSource.AUTHORITY_TICK_POSITION, snapshot.OccupantFor(4)!.PositionSource);
        Assert.Equal(44f, snapshot.OccupantFor(4)!.PositionX, 3);
        Assert.Equal(OccupancyPositionSource.CANARY_SESSION_POSITION, snapshot.OccupantFor(6)!.PositionSource);
        Assert.Equal(66f, snapshot.OccupantFor(6)!.PositionX, 3);
        Assert.Equal(OccupancyPositionSource.CANARY_SESSION_POSITION, snapshot.OccupantFor(8)!.PositionSource);
    }

    // ================================================================ 04
    [Fact]
    public void PositionCannotLeakAcrossRounds()
    {
        var map = new PositioningV3OccupancyPersistenceMap();

        Assert.Equal(0, map.Observe(1L, Spot, 4, true, 1000, out long first1));
        Assert.Equal(1000, first1);
        Assert.Equal(7, map.Observe(1L, Spot, 4, true, 1007, out long first2));
        Assert.Equal(1000, first2);

        // Round diferente: contagem reinicia, nunca herda o primeiro tick do round anterior.
        Assert.Equal(0, map.Observe(2L, Spot, 4, true, 5000, out long first3));
        Assert.Equal(5000, first3);
        Assert.Equal(2, map.Count);

        map.ClearRound(1L);
        Assert.Equal(1, map.Count);
    }

    // ================================================================ 05
    [Fact]
    public void DeadBotCannotBeOccupant()
    {
        var snapshot = Capture(new[]
        {
            SlotInput(OwnerSlot, 0f, 50f, 0f),
            SlotInput(5, 0f, 10f, 0f, alive: false)
        }, reservations: new[] { Reservation(OwnerSlot) });

        Assert.Equal(1, snapshot.LiveSlotCount);
        Assert.Null(snapshot.OccupantFor(5));
        var decision = Evaluate(snapshot);
        Assert.Equal(SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED, decision.Classification);
        Assert.False(decision.IsExternalConflict);
    }

    // ================================================================ 06
    [Fact]
    public void NeuralOwnerIsAlwaysExcluded()
    {
        var snapshot = Capture(new[]
        {
            SlotInput(OwnerSlot, 0f, 106f, 0f),
            SlotInput(4, 0f, 604f, 0f)
        }, reservations: new[] { Reservation(OwnerSlot) });

        var decision = Evaluate(snapshot);

        Assert.Equal(SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED, decision.Classification);
        Assert.Equal(OwnerSlot, decision.OccupantSlot);
        Assert.Equal(106.0, decision.DistanceUnits, 1);
        Assert.False(decision.IsExternalConflict);
        Assert.False(PositioningV3RuntimeOccupancyEvaluator.IsSpotOccupiedReason(decision.Classification));
    }

    // ================================================================ 07
    [Fact]
    public void ExternalOccupantCarriesSlotAndPosition()
    {
        var snapshot = Capture(new[]
        {
            SlotInput(6, 0f, 120f, 0f, target: "")
        }, ownerSlot: 99);

        var decision = Evaluate(snapshot, ownerSlot: 99, ownerReservationSpot: string.Empty);

        Assert.Equal(SpotOccupancyClassification.EXTERNAL_TRANSIENT_OCCUPANCY, decision.Classification);
        Assert.Equal(6, decision.OccupantSlot);
        Assert.Equal(0f, decision.OccupantX, 3);
        Assert.Equal(120f, decision.OccupantY, 3);
        Assert.Equal(0f, decision.OccupantZ, 3);
        Assert.Equal(120.0, decision.DistanceUnits, 1);
        Assert.Equal("slot_6", decision.OccupantControllerId);
        Assert.Equal("LIVE_PAWN_POSITION", decision.PositionSourceLabel);
        Assert.Equal("REAL", decision.Nature);
        Assert.True(decision.EvidenceComplete);
    }

    // ================================================================ 08
    [Fact]
    public void ExternalTransientOccupancyDoesNotFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var decision = coord.EvaluatePostGrantTrigger(
            Grant(),
            Obs(SpotOccupancyClassification.EXTERNAL_TRANSIENT_OCCUPANCY,
                frozenOccupied: false,
                legacyState: SpotOccupancyState.TransientPassThrough,
                distance: 120.0,
                persistence: 4));

        Assert.False(decision.ShouldFallback, decision.Reason);
    }

    // ================================================================ 09
    [Fact]
    public void ExternalPersistentOccupancyTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var decision = coord.EvaluatePostGrantTrigger(
            Grant(),
            Obs(SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
                frozenOccupied: true,
                legacyState: SpotOccupancyState.PersistentConflict,
                distance: 150.0,
                persistence: PersistenceLimit));

        Assert.True(decision.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", decision.Reason);
        Assert.Equal("spot_occupied", decision.TriggerField);
        Assert.Equal(FallbackRootCauseCategory.SPOT_BECAME_OCCUPIED, decision.Category);
    }

    // ================================================================ 10
    [Fact]
    public void ExternalReservationConflictTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var decision = coord.EvaluatePostGrantTrigger(
            Grant(),
            Obs(SpotOccupancyClassification.EXTERNAL_RESERVED_CONFLICT,
                frozenOccupied: true,
                legacyState: SpotOccupancyState.ReservedAllyConflict,
                distance: 90.0,
                persistence: 2));

        Assert.True(decision.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", decision.Reason);
    }

    // ================================================================ 11
    [Fact]
    public void ExternalTargetConflictTriggersFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var decision = coord.EvaluatePostGrantTrigger(
            Grant(),
            Obs(SpotOccupancyClassification.EXTERNAL_TARGET_CONFLICT,
                frozenOccupied: true,
                legacyState: SpotOccupancyState.PersistentConflict,
                distance: 100.0,
                persistence: 1));

        Assert.True(decision.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", decision.Reason);
    }

    // ================================================================ 12
    [Fact]
    public void UnknownPositionUsesDistinctFallbackReason()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var decision = coord.EvaluatePostGrantTrigger(
            Grant(),
            Obs(SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN,
                frozenOccupied: false,
                legacyState: SpotOccupancyState.None));

        Assert.True(decision.ShouldFallback);
        Assert.Equal("OCCUPANCY_CONTEXT_UNKNOWN", decision.Reason);
        Assert.Equal("occupancy_context_unknown", decision.TriggerField);
    }

    // ================================================================ 13
    [Fact]
    public void UnknownPositionIsNotReportedAsSpotOccupied()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var decision = coord.EvaluatePostGrantTrigger(
            Grant(),
            Obs(SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN,
                frozenOccupied: true,
                legacyState: SpotOccupancyState.PersistentConflict));

        Assert.NotEqual("SPOT_OCCUPIED", decision.Reason);
        Assert.Equal("OCCUPANCY_CONTEXT_UNKNOWN", decision.Reason);
        Assert.NotEqual(FallbackRootCauseCategory.SPOT_BECAME_OCCUPIED, decision.Category);
    }

    // ================================================================ 14
    [Fact]
    public void OccupancyFallbackRequiresCompleteEvidence()
    {
        // Slot vivo sem posicao materializada: evidencia incompleta e contexto desconhecido.
        var incomplete = Capture(new[]
        {
            SlotInput(1, 0f, 0f, 0f, livePosition: false),
            SlotInput(4, 0f, 500f, 0f)
        }, ownerSlot: 99);
        var unknown = Evaluate(incomplete, ownerSlot: 99, ownerReservationSpot: string.Empty);

        Assert.Equal(SpotOccupancyClassification.OCCUPANT_POSITION_UNKNOWN, unknown.Classification);
        Assert.False(unknown.EvidenceComplete);
        Assert.Equal(1, unknown.UnknownSlotCount);
        Assert.Contains("1", unknown.Reason);
        Assert.False(unknown.IsExternalConflict);

        // Todos posicionados: evidencia completa no conflito externo.
        var complete = Capture(new[]
        {
            SlotInput(6, 0f, 150f, 0f)
        }, ownerSlot: 99);
        var conflict = Evaluate(complete, ownerSlot: 99, ownerReservationSpot: string.Empty);

        Assert.True(conflict.EvidenceComplete);
        Assert.Equal(0, conflict.UnknownSlotCount);
        Assert.Equal(1, conflict.PositionedSlotCount);
    }

    // ================================================================ 15
    [Fact]
    public void AuthorityFallbackCarriesOccupantSlot()
    {
        var ev = ExecuteFallbackWithOccupancy(out _);
        Assert.Equal(6, ev.OccupancyOccupantSlot);
    }

    // ================================================================ 16
    [Fact]
    public void AuthorityFallbackCarriesOccupantDistance()
    {
        var ev = ExecuteFallbackWithOccupancy(out _);
        Assert.Equal(150.0, ev.OccupancyDistanceUnits, 1);
        Assert.Equal(0f, ev.OccupancyOccupantX, 3);
        Assert.Equal(150f, ev.OccupancyOccupantY, 3);
    }

    // ================================================================ 17
    [Fact]
    public void AuthorityFallbackCarriesPersistenceTicks()
    {
        var ev = ExecuteFallbackWithOccupancy(out var decision);
        Assert.Equal(decision.PersistenceTicks, ev.OccupancyPersistenceTicks);
        Assert.True(ev.OccupancyPersistenceTicks >= PersistenceLimit);
        Assert.Equal(16, ev.OccupancyPersistenceTicks);
        Assert.Equal(1000, ev.OccupancyFirstSeenTick);
        Assert.Equal(1016, ev.OccupancyCurrentTick);
    }

    // ================================================================ 18
    [Fact]
    public void AuthorityFallbackCarriesPositionSource()
    {
        var ev = ExecuteFallbackWithOccupancy(out var decision);
        Assert.Equal("LIVE_PAWN_POSITION", ev.OccupancyPositionSource);
        Assert.Equal(decision.Classification.ToString(), ev.OccupancyDecision);
        Assert.Equal("EXTERNAL_PERSISTENT_OCCUPANCY", ev.OccupancyDecision);
        Assert.True(ev.OccupancyEvidenceComplete);
        Assert.Equal(1, ev.OccupancySnapshotLiveSlots);
        Assert.Equal(1, ev.OccupancySnapshotPositionedSlots);
        Assert.Equal(0, ev.OccupancySnapshotUnknownSlots);
    }

    // ================================================================ 19
    [Fact]
    public void AllFiveCtSlotsMayBeAudited()
    {
        var snapshot = Capture(new[]
        {
            SlotInput(1, 500f, 0f, 0f),
            SlotInput(4, 0f, 600f, 0f),
            SlotInput(6, 0f, 700f, 0f),
            SlotInput(8, 0f, 800f, 0f),
            SlotInput(10, 0f, 100f, 0f, openingSession: true)
        }, ownerSlot: 10, reservations: new[] { Reservation(10) });

        var decision = Evaluate(snapshot, ownerSlot: 10);

        Assert.Equal(5, snapshot.LiveSlotCount);
        Assert.Equal(5, snapshot.PositionedSlotCount);
        Assert.Equal(0, snapshot.UnknownSlotCount);
        Assert.Equal(5, snapshot.Occupants.Count);
        Assert.Equal(SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED, decision.Classification);
        Assert.Equal(10, decision.OccupantSlot);
        Assert.Equal(100.0, decision.DistanceUnits, 1);
        Assert.Equal(5, decision.LiveSlotCount);
        Assert.Equal(5, decision.PositionedSlotCount);
    }

    // ================================================================ 20
    [Fact]
    public void AdmissionComparisonHasNoUnknown()
    {
        var observed = new (string Reason, AdmissionRejectionCategory Expected)[]
        {
            (PositioningV3AdmissionRejectionCategorizer.GrantWindowInsufficientForHandoff, AdmissionRejectionCategory.GRANT_WINDOW_EXPIRED),
            (PositioningV3AdmissionRejectionCategorizer.RoundAlreadyGranted, AdmissionRejectionCategory.GRANT_WINDOW_EXPIRED),
            (PositioningV3AdmissionRejectionCategorizer.GrantTimeBudgetInsufficient, AdmissionRejectionCategory.TIME_BUDGET_INSUFFICIENT),
            ("SAFE_REDIRECT_BLOCKED:OPENING_SESSION_ACTIVE_BUT_UNSAFE", AdmissionRejectionCategory.SAFE_REDIRECT_UNAVAILABLE),
            ("SAFE_REDIRECT_BLOCKED:OPENING_SESSION_MISSING", AdmissionRejectionCategory.SAFE_REDIRECT_UNAVAILABLE),
            (PositioningV3AdmissionRejectionCategorizer.NeuralUtilityContextUnknown, AdmissionRejectionCategory.CONTEXT_UNKNOWN),
            (PositioningV3AdmissionRejectionCategorizer.NeuralNoValidCandidate, AdmissionRejectionCategory.CONTEXT_UNKNOWN),
            ("GRANT_ENTRY_SEGMENT_NOT_CERTIFIED:ENTRY_PORTAL_INVALID", AdmissionRejectionCategory.ENTRY_CERTIFICATION_BLOCKED),
            (PositioningV3AdmissionRejectionCategorizer.NeuralRouteNotCertified, AdmissionRejectionCategory.ENTRY_CERTIFICATION_BLOCKED),
            (PositioningV3AdmissionRejectionCategorizer.SpotConfidenceBelowThreshold, AdmissionRejectionCategory.CONFIDENCE_INSUFFICIENT),
            (PositioningV3AdmissionRejectionCategorizer.LostByCandidateOrder, AdmissionRejectionCategory.NATURAL_SAMPLE_VARIATION)
        };

        int unknown = 0;
        foreach (var (reason, expected) in observed)
        {
            var actual = PositioningV3AdmissionRejectionCategorizer.Categorize(reason);
            if (actual == AdmissionRejectionCategory.UNKNOWN) unknown++;
            Assert.Equal(expected, actual);
        }

        // CONFIDENCE_OR_STABILITY_FAILED e desdobrado pela margem conjunta congelada (0.30).
        Assert.Equal(AdmissionRejectionCategory.CONFIDENCE_INSUFFICIENT,
            PositioningV3AdmissionRejectionCategorizer.Categorize(
                PositioningV3AdmissionRejectionCategorizer.ConfidenceOrStabilityFailed, 0.12));
        Assert.Equal(AdmissionRejectionCategory.STABILITY_INSUFFICIENT,
            PositioningV3AdmissionRejectionCategorizer.Categorize(
                PositioningV3AdmissionRejectionCategorizer.ConfidenceOrStabilityFailed, 0.42));
        Assert.Equal(AdmissionRejectionCategory.UNKNOWN,
            PositioningV3AdmissionRejectionCategorizer.Categorize(string.Empty));

        Assert.Equal(0, unknown);
        Assert.Equal(11, observed.Length);
    }

    // ================================================================ 21
    [Fact]
    public void NaturalVariationDoesNotTriggerPolicyPatch()
    {
        // A diferenca 2 -> 1 grant entre 2B.10.17.7 e 2B.10.17.8 e composicao de rounds,
        // nao regressao de politica: todo candidato nao-MID selecionado virou grant e todo
        // candidato MID foi recusado por ENTRY_PORTAL_INVALID nas duas capturas.
        var natural = PositioningV3AdmissionRejectionCategorizer.Categorize(
            PositioningV3AdmissionRejectionCategorizer.LostByCandidateOrder);
        Assert.Equal(AdmissionRejectionCategory.NATURAL_SAMPLE_VARIATION, natural);
        Assert.False(PositioningV3AdmissionRejectionCategorizer.IsPolicyAffecting(natural));

        var entryBlocked = PositioningV3AdmissionRejectionCategorizer.Categorize(
            "GRANT_ENTRY_SEGMENT_NOT_CERTIFIED:ENTRY_PORTAL_INVALID");
        Assert.True(PositioningV3AdmissionRejectionCategorizer.IsPolicyAffecting(entryBlocked));

        // Nenhum motivo observado em runtime autoritativo pode exigir patch de politica.
        var policyAffecting = new[]
        {
            "GRANT_WINDOW_INSUFFICIENT_FOR_HANDOFF", "ROUND_ALREADY_GRANTED",
            "POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT", "NEURAL_NO_VALID_CANDIDATE",
            "SPOT_CONF_BELOW_THRESHOLD", "NEURAL_ROUTE_NOT_CERTIFIED"
        }.Select(r => PositioningV3AdmissionRejectionCategorizer.Categorize(r)).ToArray();
        Assert.DoesNotContain(AdmissionRejectionCategory.UNKNOWN, policyAffecting);
        Assert.Equal(6, policyAffecting.Length);
    }

    // ================================================================ 22
    [Fact]
    public void ReservationLifecycleRemainsBalanced()
    {
        var registry = new PositioningV3NeuralSpotReservationRegistry();
        Assert.True(registry.TryCreate(Reservation(3), out _, out _));
        Assert.True(registry.TryCreate(Reservation(4, "b_site_default_plant_box"), out _, out _));
        Assert.Equal(2, registry.ActiveCount);

        Assert.True(registry.Release(Round, Spot, 3, 1500, "FALLBACK", out var released, out bool already));
        Assert.False(already);
        Assert.Equal(NeuralSpotReservationState.RELEASED, released.State);
        // ActiveCount conta entradas do round; a liberada permanece registrada ate o fim do round.
        Assert.Equal(2, registry.ActiveCount);
        Assert.Single(registry.Snapshot(Round), r => r.State == NeuralSpotReservationState.RELEASED);

        Assert.Equal(1, registry.ReleaseAllForRound(Round, 1501, "ROUND_END"));
        Assert.Equal(0, registry.ActiveCount);
        Assert.Empty(registry.Snapshot(Round));
        Assert.Contains(registry.History, r => r.State == NeuralSpotReservationState.RELEASED);
    }

    // ================================================================ 23
    [Fact]
    public void NoLeaseOverlap()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitGrant(coord, backend);

        Assert.True(coord.ExecuteImmediateFallback(
            "run_2b1017_9", Round, grant.GrantedTick + 40, "SPOT_OCCUPIED", backend));

        // Nunca dois donos de movimento simultaneos: Utility restaurada = 1 dono no maximo.
        Assert.True(backend.ActiveMovementOwnerCount <= 1,
            $"donos de movimento simultaneos = {backend.ActiveMovementOwnerCount}");
        Assert.Contains("RESUME_UTILITY", backend.CallLog);
    }

    // ================================================================ 24
    [Fact]
    public void ZeroAccountingResidue()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitGrant(coord, backend);

        Assert.True(coord.ExecuteImmediateFallback(
            "run_2b1017_9", Round, grant.GrantedTick + 40, "SPOT_OCCUPIED", backend));

        // Residuo contabil zero: nenhum grant ativo, nenhuma reserva nao-liberada e um unico
        // dono de movimento (Utility restaurada). Nunca dois donos nem lease neural orfao.
        Assert.True(backend.ActiveMovementOwnerCount <= 1);
        Assert.Null(coord.GetActiveGrant(Round));
        Assert.Empty(coord.SpotReservations.Snapshot(Round)
            .Where(r => r.State is NeuralSpotReservationState.CREATED or NeuralSpotReservationState.ACTIVE));
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_RELEASED");
        Assert.Contains("RESUME_UTILITY", backend.CallLog);

        // Fechamento de round remove as entradas liberadas: nenhum vazamento entre rounds.
        coord.SpotReservations.ReleaseAllForRound(Round, grant.GrantedTick + 41, "ROUND_END");
        Assert.Equal(0, coord.SpotReservations.ActiveCount);
        Assert.Empty(coord.SpotReservations.Snapshot(Round));
    }

    // ================================================================ 25
    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        string root = RepoRoot();
        string dir = Path.Combine(root, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "ct_single_self_occupancy_fix_v1");
        Assert.True(Directory.Exists(dir), "artefato historico 2B.10.17.8 ausente");

        var expected = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["deliverable_evidence.json"] = "9eb6e441dcb1ff0156dead095f16ffd0ee0a6478816766272e180c0257f68bfe",
            ["ct_single_self_occupancy_fix_final_report.md"] = "b56d6f8e93a0baec9d5fbc9b0a1cd9a3735fcfe30f917ca83b3afe8308bff5af",
            ["focal_replay.json"] = "dd5c58eb604603b088888879bd41fa157c71c56f43c35ea7f69fbdaafa517ff3"
        };

        foreach (var kv in expected)
        {
            string path = Path.Combine(dir, kv.Key);
            Assert.True(File.Exists(path), $"artefato selado ausente: {kv.Key}");
            using var sha = SHA256.Create();
            using var fs = File.OpenRead(path);
            string hash = Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
            Assert.Equal(kv.Value, hash);
        }
    }

    // ------------------------------------------------------------------ helpers

    private static PositioningV3AuthorityTelemetryEvent ExecuteFallbackWithOccupancy(
        out RuntimeOccupancyDecision decision)
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitGrant(coord, backend);

        var persistence = new PositioningV3OccupancyPersistenceMap();
        // Ocupante externo dentro do raio desde o tick 1000; captura no tick 1016 => 16 ticks.
        persistence.Observe(Round, Spot, 6, true, 1000, out _);
        var snapshot = Capture(new[]
        {
            SlotInput(6, 0f, 150f, 0f)
        }, ownerSlot: 99, persistence: persistence, tick: 1016);
        decision = Evaluate(snapshot, ownerSlot: 99, ownerReservationSpot: string.Empty);
        Assert.Equal(SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY, decision.Classification);
        Assert.True(decision.PersistenceTicks >= PersistenceLimit);

        var routeSnap = new RouteExecutionTelemetrySnapshot
        {
            RouteStartTick = grant.RouteStartTick,
            TotalWaypoints = 21,
            WaypointsCompleted = 16,
            RouteValid = true,
            SpotOccupied = true
        }.WithOccupancy(decision);

        Assert.True(coord.ExecuteImmediateFallback(
            "run_2b1017_9", Round, grant.GrantedTick + 40, "SPOT_OCCUPIED", backend,
            routeSnapshot: routeSnap, triggerField: "spot_occupied"));

        return Assert.Single(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK");
    }

    private sealed class MockBackend : IAuthorityHandoffBackend
    {
        public int ActiveMovementOwnerCount { get; private set; } = 1;
        public List<string> CallLog { get; } = new();

        public bool HasActiveMovementOwnerConflict(int botSlot) => ActiveMovementOwnerCount > 0;

        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            reason = string.Empty;
            return true;
        }

        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner)
        {
            CallLog.Add("RELEASE_UTILITY");
            ticksWithoutOwner = 0;
            msWithoutOwner = 0.0;
            ActiveMovementOwnerCount = 0;
            return true;
        }

        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot) => ActiveMovementOwnerCount == 0;

        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo,
            string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            CallLog.Add("ACQUIRE_POS");
            leaseId = $"pos_r{runtimeRoundId}_s{botSlot}_{tick}";
            return true;
        }

        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            CallLog.Add("START_NEURAL_ROUTE");
            ActiveMovementOwnerCount++;
            routeId = neuralSpot;
            return true;
        }

        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            CallLog.Add($"RELEASE_NEURAL:{reason}");
            ActiveMovementOwnerCount = 0;
            return true;
        }

        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            CallLog.Add("RESUME_UTILITY");
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_RESUMED";
            return true;
        }

        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            CallLog.Add("REPLAN_UTILITY");
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_REPLANNED";
            return true;
        }
    }

    private static (PositioningV3ShadowPrediction Pred, PlanPreservingRerankReport Rerank, SafeRedirectEvaluation Safe, UtilityFallbackSnapshot Snap) BuildInputs()
    {
        int spotIdx = Array.IndexOf(PositioningSpotSemanticContract.CanonicalSpotIds, Spot);
        Assert.True(spotIdx >= 0);

        var stL = Enumerable.Repeat(-2f, 7).ToArray();
        stL[0] = 10f;
        var secL = Enumerable.Repeat(-1f, 5).ToArray();
        secL[1] = 6f;
        var spL = Enumerable.Repeat(-2f, PositioningTransformerV3Service.SpotCount).ToArray();
        spL[spotIdx] = 12f;

        var pred = PositioningTransformerV3Service.DecodeRowForTest(
            stL, secL, spL, spL,
            PositioningTransformerV3Service.BuildTeamSideMask(0),
            Enumerable.Repeat(true, PositioningTransformerV3Service.SpotCount).ToArray(),
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);

        int n = PositioningTransformerV3Service.SpotCount;
        var rerank = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "B",
            PlanResolvedSector = "Bombsite B",
            PlanNamespaceResolved = true,
            RoleCompatibleBySpot = Enumerable.Repeat(true, n).ToArray(),
            SpotOccupiedBySpot = new bool[n],
            RouteCertifiedBySpot = Enumerable.Repeat(true, n).ToArray(),
            SpotReachableBySpot = Enumerable.Repeat(true, n).ToArray()
        });

        var safe = new SafeRedirectEvaluation
        {
            Status = SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE,
            SafeToRedirect = true
        };

        var snap = new UtilityFallbackSnapshot
        {
            UtilitySector = "B",
            UtilitySectorRaw = "Bombsite B",
            UtilitySectorCanonical = CanonicalSector.B,
            UtilitySpot = "b_site_default_plant_box",
            RouteId = "r1_util_b",
            WaypointIndex = 0,
            TotalWaypoints = 2,
            ScoreRoundId = ScoreRoundId,
            LeaseOwner = $"slot_{OwnerSlot}",
            Role = "Anchor"
        };
        return (pred, rerank, safe, snap);
    }

    private static PositioningV3ActiveGrantState CommitGrant(
        PositioningV3CtSingleAuthorityCoordinator coord,
        MockBackend backend,
        int grantTick = 1600)
    {
        var (pred, rerank, safe, snap) = BuildInputs();
        var commitSnap = new CommitTriggerSnapshot
        {
            PlanRevisionAtGrant = 3,
            RoleRevisionAtGrant = 2,
            RoleAtGrant = "Anchor",
            UtilitySectorRaw = "Bombsite B",
            UtilitySectorCanonical = CanonicalSector.B,
            FrozenUtilitySectorRaw = "Bombsite B",
            FrozenUtilitySectorCanonical = CanonicalSector.B,
            FreezeEndTick = grantTick - 126,
            ExpectedRouteDurationMs = 12300.0,
            RoundTimeRemainingMs = 58000.0,
            AvailableRouteTimeMs = 18000.0,
            InitialNavDistance = 2890.0,
            TargetX = -1393.0f,
            TargetY = 248.6f,
            TargetZ = -168.0f,
            TotalWaypoints = 21
        };

        for (int c = 1; c <= 5; c++)
        {
            coord.TryExecuteTransactionalGrant(
                "run_2b1017_9", Round, ScoreRoundId, grantTick - (5 - c), 1500.0 + c * 15.625,
                OwnerSlot, $"p_{OwnerSlot}", "CT", pred, rerank, safe, snap,
                roleCompatible: true, spotOccupied: false, spotReserved: false,
                routeCertified: true, spotReachable: true,
                hasContact: false, tookDamage: false, hostileUtility: false, inCombat: false,
                planStable: true, roleStable: true, teamDistributionApproved: true,
                -1664.0f, -1577.7f, -263.5f, 1848.8,
                new[] { "B", "MID" }, new[] { "B", "MID" }, backend,
                commitSnapshot: commitSnap);
        }

        var active = coord.GetActiveGrant(Round);
        Assert.NotNull(active);
        return active!;
    }
}
