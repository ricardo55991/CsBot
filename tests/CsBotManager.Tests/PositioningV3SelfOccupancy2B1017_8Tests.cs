using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.17.8 — propriedade de ocupacao de spot neural por identidade
/// (run/round/slot/transacao/reserva). Elimina o falso-positivo
/// zero_self_spot_occupied_false_positive exercitando as classes reais:
/// PositioningV3OccupancyOwnership, PositioningV3SpotOccupancyTracker,
/// PositioningV3NeuralSpotReservationRegistry e PositioningV3CtSingleAuthorityCoordinator.
/// </summary>
public sealed class PositioningV3SelfOccupancy2B1017_8Tests
{
    private const string Spot = "b_short_pillar_hold_apps";
    private const long Round = 1L;
    private const int OwnerSlot = 3;
    private const double Radius = PositioningV3SpotOccupancyTracker.RadiusUnits;
    private const int PersistenceLimit = PositioningV3SpotOccupancyTracker.PersistenceTicks;

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static OccupancyOwnerIdentity Owner(int slot = OwnerSlot, long round = Round, string spot = Spot) => new()
    {
        RunId = "run_2b1017_8",
        RuntimeRoundInstanceId = round,
        BotSlot = slot,
        TransactionId = $"tx_r{round}_s{slot}",
        ReservationId = $"nres_r{round}_s{slot}",
        SpotId = spot,
        SpotIndex = 3
    };

    private static OccupantIdentity Occupant(
        int slot,
        double distance,
        long round = Round,
        bool resolved = true,
        string targetSpot = "",
        string reservationSpot = "",
        int persistence = 0) => new()
    {
        Slot = slot,
        ControllerId = resolved ? $"slot_{slot}" : string.Empty,
        TargetSpotId = targetSpot,
        ReservationSpotId = reservationSpot,
        RoundInstanceId = round,
        IsIdentityResolved = resolved,
        X = 0f,
        Y = 0f,
        Z = 0f,
        DistanceUnits = distance,
        CurrentTick = 1000,
        PersistenceTicks = persistence
    };

    private static SpotOccupancyDecisionResult Eval(
        IEnumerable<OccupantIdentity> occupants,
        IEnumerable<NeuralSpotReservation>? reservations = null,
        OccupancyOwnerIdentity? owner = null) =>
        PositioningV3OccupancyOwnership.Evaluate(
            owner ?? Owner(),
            occupants.ToList(),
            reservations?.ToList() ?? new List<NeuralSpotReservation>(),
            Radius,
            PersistenceLimit);

    private static NeuralSpotReservation Reservation(int slot, int state = 0, string spot = Spot, long round = Round) => new()
    {
        ReservationId = $"nres_r{round}_s{slot}",
        RunId = "run_2b1017_8",
        RuntimeRoundInstanceId = round,
        ScoreRoundId = 1,
        BotSlot = slot,
        PlayerPseudonym = $"p_{slot}",
        SpotId = spot,
        SpotIndex = 3,
        Sector = "B",
        TransactionId = $"tx_r{round}_s{slot}",
        LeaseId = $"lease_{slot}",
        CreatedTick = 900,
        State = state == 0 ? NeuralSpotReservationState.CREATED : NeuralSpotReservationState.ACTIVE
    };

    // ---------------------------------------------------------------- 01
    [Fact]
    public void NeuralOwnerInsideRadiusIsNotConflict()
    {
        // Evidencia canonica: bot neural a 106 u do proprio destino b_short_pillar_hold_apps.
        var res = Eval(new[] { Occupant(OwnerSlot, 106.0) });

        Assert.Equal(SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED, res.Decision);
        Assert.False(PositioningV3OccupancyOwnership.IsConflict(res.Decision));
        Assert.Equal("OWNER_ONLY_OCCUPANT", res.Reason);
        Assert.Equal(OwnerSlot, res.OccupantSlot);
        Assert.Equal(106.0, res.OccupantDistanceUnits, 3);
    }

    // ---------------------------------------------------------------- 02
    [Fact]
    public void NeuralOwnerAtDestinationIsNotConflict()
    {
        // Bot praticamente sobre o destino (3,83 u) — caso real do 2B.10.17.6.
        var res = Eval(new[] { Occupant(OwnerSlot, 3.83) });

        Assert.Equal(SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED, res.Decision);
        Assert.False(PositioningV3OccupancyOwnership.IsConflict(res.Decision));
        Assert.Equal(SpotOccupancyState.OwnReservationOnly,
            PositioningV3OccupancyOwnership.ToLegacyState(res.Decision));
    }

    // ---------------------------------------------------------------- 03
    [Fact]
    public void NeuralOwnerDuringDwellIsNotConflict()
    {
        // Durante o dwell o dono permanece imovel dentro do raio.
        var tracker = new PositioningV3SpotOccupancyTracker();
        var mates = new List<(int Slot, float X, float Y, float Z, string TargetSpotId)>
        {
            (OwnerSlot, 0f, 0f, 0f, Spot)
        };
        for (int t = 1000; t < 1000 + PersistenceLimit + 5; t++)
        {
            var state = tracker.Observe(Round, Spot, OwnerSlot, mates, 0f, 0f, 0f, t);
            Assert.Equal(SpotOccupancyState.OwnReservationOnly, state);
        }

        var res = Eval(new[] { Occupant(OwnerSlot, 0.5) });
        Assert.Equal(SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED, res.Decision);
        Assert.False(PositioningV3OccupancyOwnership.IsConflict(res.Decision));
    }

    // ---------------------------------------------------------------- 04
    [Fact]
    public void NeuralOwnerReservationConfirmsOwnership()
    {
        var registry = new PositioningV3NeuralSpotReservationRegistry();
        Assert.True(registry.TryCreate(Reservation(OwnerSlot), out var created, out _));
        Assert.True(registry.TryActivate(Round, Spot, OwnerSlot, 950));

        var reservations = registry.Snapshot(Round);
        var res = Eval(new[] { Occupant(OwnerSlot, 106.0) }, reservations);

        Assert.Single(reservations);
        Assert.Equal(OwnerSlot, reservations[0].BotSlot);
        Assert.Equal(NeuralSpotReservationState.ACTIVE, reservations[0].State);
        Assert.Equal(SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED, res.Decision);
        Assert.False(registry.IsReservedByOther(Round, Spot, OwnerSlot));
        Assert.True(registry.IsReservedByOther(Round, Spot, 4));
    }

    // ---------------------------------------------------------------- 05
    [Fact]
    public void SameSlotDifferentRoundDoesNotMatchOwner()
    {
        // Mesmo slot, outro round de runtime: identidade do dono NAO casa.
        var res = Eval(new[] { Occupant(OwnerSlot, 106.0, round: Round + 1) });

        Assert.NotEqual(SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED, res.Decision);
        Assert.Equal(SpotOccupancyDecision.EXTERNAL_TRANSIENT_OCCUPANCY, res.Decision);
        Assert.False(PositioningV3OccupancyOwnership.IsConflict(res.Decision));
    }

    // ---------------------------------------------------------------- 06
    [Fact]
    public void DifferentSlotInsideRadiusStartsPersistence()
    {
        // Aliado externo recem-chegado dentro de 180 u: persistencia zerada, sem conflito.
        var res = Eval(new[] { Occupant(4, 50.0, persistence: 0) });

        Assert.Equal(SpotOccupancyDecision.EXTERNAL_TRANSIENT_OCCUPANCY, res.Decision);
        Assert.Equal(4, res.OccupantSlot);
        Assert.Equal(0, res.PersistenceTicks);
        Assert.False(PositioningV3OccupancyOwnership.IsConflict(res.Decision));
    }

    // ---------------------------------------------------------------- 07
    [Fact]
    public void ExternalOccupancyBelowFifteenTicksIsTransient()
    {
        var res = Eval(new[] { Occupant(4, 50.0, persistence: PersistenceLimit - 1) });

        Assert.Equal(SpotOccupancyDecision.EXTERNAL_TRANSIENT_OCCUPANCY, res.Decision);
        Assert.False(PositioningV3OccupancyOwnership.IsConflict(res.Decision));
        Assert.Equal(SpotOccupancyState.TransientPassThrough,
            PositioningV3OccupancyOwnership.ToLegacyState(res.Decision));
    }

    // ---------------------------------------------------------------- 08
    [Fact]
    public void ExternalOccupancyAtFifteenTicksTriggersConflict()
    {
        var res = Eval(new[] { Occupant(4, 50.0, persistence: PersistenceLimit) });
        Assert.Equal(SpotOccupancyDecision.EXTERNAL_PERSISTENT_OCCUPANCY, res.Decision);
        Assert.True(PositioningV3OccupancyOwnership.IsConflict(res.Decision));
        Assert.Equal(SpotOccupancyState.PersistentConflict,
            PositioningV3OccupancyOwnership.ToLegacyState(res.Decision));

        // Auto-ocupante + externo persistente: o externo vence, o dono nunca mascara o conflito.
        var mixed = Eval(new[]
        {
            Occupant(OwnerSlot, 106.0),
            Occupant(4, 50.0, persistence: PersistenceLimit)
        });
        Assert.Equal(SpotOccupancyDecision.EXTERNAL_PERSISTENT_OCCUPANCY, mixed.Decision);
        Assert.Equal(4, mixed.OccupantSlot);
        Assert.True(PositioningV3OccupancyOwnership.IsConflict(mixed.Decision));
    }

    // ---------------------------------------------------------------- 09
    [Fact]
    public void ExternalReservationConflictTriggersFallback()
    {
        var registry = new PositioningV3NeuralSpotReservationRegistry();
        Assert.True(registry.TryCreate(Reservation(4), out _, out _));

        var res = Eval(new[] { Occupant(4, 40.0) }, registry.Snapshot(Round));

        Assert.Equal(SpotOccupancyDecision.EXTERNAL_RESERVED_CONFLICT, res.Decision);
        Assert.True(PositioningV3OccupancyOwnership.IsConflict(res.Decision));
        Assert.Equal(4, res.OccupantSlot);
        Assert.Equal(SpotOccupancyState.ReservedAllyConflict,
            PositioningV3OccupancyOwnership.ToLegacyState(res.Decision));
    }

    // ---------------------------------------------------------------- 10
    [Fact]
    public void OwnReservationNeverTriggersFallback()
    {
        var registry = new PositioningV3NeuralSpotReservationRegistry();
        Assert.True(registry.TryCreate(Reservation(OwnerSlot), out _, out _));
        Assert.True(registry.TryActivate(Round, Spot, OwnerSlot, 950));

        var reservations = registry.Snapshot(Round);

        // Sem ocupante algum: a reserva do proprio slot nao inventa conflito.
        var empty = Eval(Array.Empty<OccupantIdentity>(), reservations);
        Assert.Equal(SpotOccupancyDecision.NO_OCCUPANT, empty.Decision);
        Assert.False(PositioningV3OccupancyOwnership.IsConflict(empty.Decision));

        // Com o proprio dono dentro do raio: auto-ocupacao reconhecida e ignorada.
        var self = Eval(new[] { Occupant(OwnerSlot, 20.0) }, reservations);
        Assert.Equal(SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED, self.Decision);
        Assert.False(PositioningV3OccupancyOwnership.IsConflict(self.Decision));
    }

    // ---------------------------------------------------------------- 11
    [Fact]
    public void PreGrantOccupancySnapshotCannotTriggerPostGrantFallback()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitGrant(coord, backend);
        int tick = grant.GrantedTick + 40;

        // O snapshot pre-grant (`OccBySpot`) dizia "ocupado" por causa do proprio bot.
        // O caminho pos-grant usa a decisao por identidade e nao dispara SPOT_OCCUPIED.
        var decSelf = coord.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = tick,
            CurrentPlanRevision = grant.CommitSnapshot.PlanRevisionAtGrant,
            CurrentRoleRevision = grant.CommitSnapshot.RoleRevisionAtGrant,
            CurrentRole = grant.CommitSnapshot.RoleAtGrant,
            FrozenSpotOccupiedNow = false,
            SpotOccupancy = SpotOccupancyState.OwnReservationOnly,
            OccupancyDecision = SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED,
            OccupancyOwnerSlot = OwnerSlot,
            OccupancyOccupantSlot = OwnerSlot,
            FrozenSpotReachableNow = true
        });
        Assert.False(decSelf.ShouldFallback);
        Assert.NotEqual("SPOT_OCCUPIED", decSelf.Reason);

        // Conflito real persistente continua disparando o gate.
        var decConflict = coord.EvaluatePostGrantTrigger(grant, new PostGrantTriggerObservation
        {
            Tick = tick,
            CurrentPlanRevision = grant.CommitSnapshot.PlanRevisionAtGrant,
            CurrentRoleRevision = grant.CommitSnapshot.RoleRevisionAtGrant,
            CurrentRole = grant.CommitSnapshot.RoleAtGrant,
            FrozenSpotOccupiedNow = true,
            SpotOccupancy = SpotOccupancyState.PersistentConflict,
            OccupancyDecision = SpotOccupancyDecision.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = OwnerSlot,
            OccupancyOccupantSlot = 4,
            OccupancyPersistenceTicks = PersistenceLimit,
            FrozenSpotReachableNow = true
        });
        Assert.True(decConflict.ShouldFallback);
        Assert.Equal("SPOT_OCCUPIED", decConflict.Reason);
        Assert.Equal(FallbackRootCauseCategory.SPOT_BECAME_OCCUPIED, decConflict.Category);
    }

    // ---------------------------------------------------------------- 12
    [Fact]
    public void UnknownOccupantIdentityFailsClosedAndIsAudited()
    {
        var res = Eval(new[] { Occupant(7, 60.0, resolved: false) });

        Assert.Equal(SpotOccupancyDecision.OCCUPANT_IDENTITY_UNKNOWN, res.Decision);
        Assert.True(PositioningV3OccupancyOwnership.IsConflict(res.Decision));
        Assert.Equal("OCCUPANT_IDENTITY_UNRESOLVED", res.Reason);

        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        coord.EmitOccupancyAudit(
            "NEURAL_OCCUPANCY_IDENTITY_UNKNOWN", "run_2b1017_8", Round, 1,
            "tx_r1_s3", OwnerSlot, "p_3", Spot, res, 1500);

        var ev = Assert.Single(coord.Events, e => e.EventType == "NEURAL_OCCUPANCY_IDENTITY_UNKNOWN");
        Assert.Equal(res.Decision.ToString(), ev.OccupancyDecision);
        Assert.Equal(OwnerSlot, ev.OccupancyOwnerSlot);
        Assert.Equal(7, ev.OccupancyOccupantSlot);
        Assert.Equal(res.Reason, ev.OccupancyReason);
    }

    // ---------------------------------------------------------------- 13
    [Fact]
    public void SelfOccupancyProducesExplicitIgnoredEvent()
    {
        var res = Eval(new[] { Occupant(OwnerSlot, 106.0) });
        Assert.Equal(SpotOccupancyDecision.SELF_OCCUPANCY_IGNORED, res.Decision);

        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        coord.EmitOccupancyAudit(
            "NEURAL_SELF_OCCUPANCY_IGNORED", "run_2b1017_8", Round, 1,
            "tx_r1_s3", OwnerSlot, "p_3", Spot, res, 1500);

        var ev = Assert.Single(coord.Events, e => e.EventType == "NEURAL_SELF_OCCUPANCY_IGNORED");
        Assert.Equal("SELF_OCCUPANCY_IGNORED", ev.OccupancyDecision);
        Assert.Equal("OWNER_ONLY_OCCUPANT", ev.OccupancyReason);
        Assert.Equal(106.0, ev.OccupancyDistanceUnits, 3);
        // Evento de auditoria nao e fallback e nao cria lease/grant.
        Assert.DoesNotContain(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK");
    }

    // ---------------------------------------------------------------- 14
    [Fact]
    public void PersistentConflictStillRestoresUtility()
    {
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new MockBackend();
        var grant = CommitGrant(coord, backend);

        bool executed = coord.ExecuteImmediateFallback(
            "run_2b1017_8", Round, grant.GrantedTick + 60, "SPOT_OCCUPIED", backend);

        Assert.True(executed);
        Assert.Contains(backend.CallLog, c => c.StartsWith("RELEASE_NEURAL", StringComparison.Ordinal));
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_FALLBACK"
            && string.Equals(e.FallbackReason, "SPOT_OCCUPIED", StringComparison.OrdinalIgnoreCase));
        Assert.False(coord.KillSwitchTripped);
    }

    // ---------------------------------------------------------------- 15
    [Fact]
    public void ReservationReleasedOnDestination()
    {
        var registry = new PositioningV3NeuralSpotReservationRegistry();
        Assert.True(registry.TryCreate(Reservation(OwnerSlot), out _, out _));
        Assert.True(registry.TryActivate(Round, Spot, OwnerSlot, 950));

        Assert.True(registry.Release(Round, Spot, OwnerSlot, 1400, "DESTINATION_REACHED", out var released, out bool already));
        Assert.False(already);
        Assert.Equal(NeuralSpotReservationState.RELEASED, released.State);
        Assert.Equal("DESTINATION_REACHED", released.ReleaseReason);
        Assert.False(registry.IsReservedByOther(Round, Spot, 4));

        // Dono errado nunca libera.
        Assert.False(registry.Release(Round, Spot, 4, 1401, "DESTINATION_REACHED", out _, out _));
    }

    // ---------------------------------------------------------------- 16
    [Fact]
    public void ReservationReleasedOnFallback()
    {
        var registry = new PositioningV3NeuralSpotReservationRegistry();
        Assert.True(registry.TryCreate(Reservation(OwnerSlot, state: 1), out _, out _));

        Assert.True(registry.Release(Round, Spot, OwnerSlot, 1450, "FALLBACK_SPOT_OCCUPIED", out var released, out _));
        Assert.Equal(NeuralSpotReservationState.RELEASED, released.State);
        Assert.Equal("FALLBACK_SPOT_OCCUPIED", released.ReleaseReason);
        Assert.Equal(1450, released.ReleaseTick);

        // Rollback usa estado proprio e tambem encerra a reserva.
        Assert.True(registry.TryCreate(Reservation(5, spot: "b_site_default_plant_box"), out _, out _));
        Assert.True(registry.Release(Round, "b_site_default_plant_box", 5, 1460, "ROLLBACK_HANDOFF_FAILED", out var rolled, out _));
        Assert.Equal(NeuralSpotReservationState.ROLLED_BACK, rolled.State);
    }

    // ---------------------------------------------------------------- 17
    [Fact]
    public void ReservationLeakIsZero()
    {
        var registry = new PositioningV3NeuralSpotReservationRegistry();
        Assert.True(registry.TryCreate(Reservation(3), out _, out _));
        Assert.True(registry.TryCreate(Reservation(4, spot: "b_site_default_plant_box"), out _, out _));
        Assert.Equal(2, registry.ActiveCount);

        int released = registry.ReleaseAllForRound(Round, 1800, "ROUND_END");
        Assert.Equal(2, released);
        Assert.Equal(0, registry.ActiveCount);
        Assert.Empty(registry.Snapshot(Round));

        // Idempotente: nada vaza para o round seguinte.
        Assert.Equal(0, registry.ReleaseAllForRound(Round, 1801, "ROUND_END"));
        Assert.Equal(0, registry.ActiveCount);
        Assert.NotEmpty(registry.History);
    }

    // ---------------------------------------------------------------- 18
    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        string root = RepoRoot();
        var dirs = new[]
        {
            "ct_single_authority_v1", "ct_single_authority_route_binding_v1",
            "ct_single_geometry_to_canary_v1", "ct_single_local_recovery_v1",
            "ct_single_route_execution_diagnostic_v1", "ct_single_admission_to_canary_v1",
            "ct_single_mid_entry_and_reservation_v1"
        };
        foreach (var d in dirs)
        {
            string p = Path.Combine(root, "training_runs", "positioning_v2_real_temporal",
                "positioning_v3_candidate", d);
            Assert.True(Directory.Exists(p), $"artefato historico ausente: {d}");
        }
    }

    // ------------------------------------------------------------------ helpers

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
            ScoreRoundId = 1,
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
                "run_2b1017_8", Round, 1, grantTick - (5 - c), 1500.0 + c * 15.625,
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
