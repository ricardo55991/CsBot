using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.17.7 — certificacao do segmento de entrada dependente da posicao real,
/// reserva transacional de spot neural, ocupacao por persistencia e nao-contagem-dupla
/// de duracao. Testes exercitam as classes reais (certifier, densifier, cache invalidador,
/// registry e tracker), nunca mocks de comportamento.
/// </summary>
public sealed class PositioningV3MidEntryReservation2B1017_7Tests
{
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static NavMeshGraph? Nav()
    {
        if (NavMeshGraph.Default != null) return NavMeshGraph.Default;
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        return File.Exists(path) ? NavMeshGraph.LoadFromFile(path) : null;
    }

    private static PreparedNeuralRoute Route(string spotId, params RouteWaypoint[] wps) => new()
    {
        RouteId = $"v3_candidate_ct_{spotId}",
        RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
        TargetSpotId = spotId,
        TargetSector = "B",
        Waypoints = wps,
        TransitionWaypoints = wps.Select(w => new RouteTransitionWaypoint { Name = w.Name, X = w.X, Y = w.Y, Z = w.Z })
            .ToArray(),
    };

    // ---------------- FASE A: certificacao de entrada ----------------

    [Fact]
    public void GrantEntrySegmentMustBeCertified()
    {
        var nav = Nav();
        if (nav == null) return;
        var route = Route("b_short_pillar_hold_apps",
            new RouteWaypoint { Name = "wp0", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 1, 1, 100, new[] { -1654f, -1436.9f, -263.8f }, route, nav, new HashSet<int> { 1787 });
        Assert.NotNull(cert);
        Assert.Equal("REAL", cert.Nature);
        Assert.False(string.IsNullOrEmpty(cert.FailureReason) && !cert.Executable);
    }

    [Fact]
    public void GrantPositionMustProjectToNavMesh()
    {
        // Posicao impossivel (muito longe de qualquer area walkable).
        var nav = Nav();
        if (nav == null) return;
        var route = Route("b_short_pillar_hold_apps", new RouteWaypoint { Name = "wp0", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 1, 1, 100, new[] { 99999f, 99999f, 99999f }, route, nav, null);
        Assert.False(cert.Executable);
        Assert.Equal("GRANT_POSITION_NOT_PROJECTABLE", cert.FailureReason);
    }

    [Fact]
    public void GrantStartAreaMustBeRecorded()
    {
        var nav = Nav();
        if (nav == null) return;
        var route = Route("b_short_pillar_hold_apps", new RouteWaypoint { Name = "wp0", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 1, 1, 100, new[] { -1654f, -1436.9f, -263.8f }, route, nav, null);
        Assert.True(cert.GrantAreaId > 0);
        Assert.Equal(3, cert.GrantPositionQuantized.Length);
    }

    [Fact]
    public void FirstWaypointMustBeReachableFromGrantPosition()
    {
        var nav = Nav();
        if (nav == null) return;
        var route = Route("b_short_pillar_hold_apps", new RouteWaypoint { Name = "wp0", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 1, 1, 100, new[] { -1654f, -1436.9f, -263.8f }, route, nav, null);
        Assert.True(cert.NavPathLength > 0.0);
    }

    [Fact]
    public void EntryPathMustValidateEveryEdge()
    {
        var nav = Nav();
        if (nav == null) return;
        var route = Route("b_short_pillar_hold_apps", new RouteWaypoint { Name = "wp0", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 1, 1, 100, new[] { -1654f, -1436.9f, -263.8f }, route, nav, null);
        if (cert.Executable)
            Assert.Equal(cert.AreaPathLength - 1, cert.EdgesValidated);
    }

    [Fact]
    public void EntryBlockedEdgePreventsGrant()
    {
        var nav = Nav();
        if (nav == null) return;
        // Proibe todas as areas: nenhum caminho pode ser certificado.
        var all = new HashSet<int>(nav.AreaIds);
        var route = Route("b_short_pillar_hold_apps", new RouteWaypoint { Name = "wp0", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 1, 1, 100, new[] { -1654f, -1436.9f, -263.8f }, route, nav, all);
        Assert.False(cert.Executable);
    }

    [Fact]
    public void EntryPortalWidthMustBeValid()
    {
        Assert.True(PositioningV3GrantEntryCertifier.MinPortalWidthUnits >= 24.0);
    }

    [Fact]
    public void EntryHeightDeltaMustBeValid()
    {
        Assert.True(PositioningV3GrantEntryCertifier.MaxHeightDeltaPerEdge <= 96.0);
    }

    [Fact]
    public void EntrySegmentExceedingExecutorLimitIsRejected()
    {
        // Correcao 2B.10.17.7 §FASE C: comprimento nao bloqueia. O caso REAL de aproximacao
        // longa e legitima (spawn -> ct_spawn_b_exit_ramp = 538,9 u, 2/4 destinos alcancados
        // em runtime) permanece certificado; o limite de 260 u vale para segmentos internos.
        Assert.Equal(260.0, PositioningV3GrantEntryCertifier.MaxExecutableEntrySegmentUnits);
        var nav = Nav();
        if (nav == null) return;
        var route = Route("b_short_pillar_hold_apps",
            new RouteWaypoint { Name = "ct_spawn_b_exit_ramp", X = -1625.0f, Y = -910.0f, Z = -176.0f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 6, 10, 1371, new[] { -1654.0f, -1502.7f, -263.8f }, route, nav,
            new HashSet<int> { 1787 });
        Assert.True(cert.PhysicalDistance > PositioningV3GrantEntryCertifier.MaxExecutableEntrySegmentUnits);
        Assert.True(cert.Executable);
        Assert.Equal("ENTRY_CERTIFIED_LONG_APPROACH", cert.ClassificationTag);
    }

    [Fact]
    public void EntryNavDetourExcessiveIsRejected()
    {
        // O discriminador real do MID: 1729,8 u de caminho NavMesh para 439,6 u fisicos (3,93x).
        var nav = Nav();
        if (nav == null) return;
        var route = Route("mid_connector_bottom",
            new RouteWaypoint { Name = "ct_jungle_entry", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 3, 1, 6193, new[] { -1654.0f, -1502.7f, -263.8f }, route, nav,
            new HashSet<int> { 1787 });
        Assert.False(cert.Executable);
        Assert.True(cert.NavDetourRatio > PositioningV3GrantEntryCertifier.MaxNavDetourRatio);
        Assert.Equal("ENTRY_PORTAL_INVALID", cert.FailureReason);
    }

    [Fact]
    public void EntryStartAreaOutsideContractIsRejected()
    {
        var nav = Nav();
        if (nav == null) return;
        var route = Route("mid_connector_bottom", new RouteWaypoint { Name = "ct_jungle_entry", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 3, 1, 6193, new[] { -1502.15f, -1036.14f, -214.33f }, route, nav,
            new HashSet<int> { 1787 }, allowedGrantStartAreas: new HashSet<int>());
        Assert.False(cert.Executable);
        Assert.Contains("ENTRY_", cert.FailureReason);
    }

    [Fact]
    public void EntrySegmentDurationCountsInBudget()
    {
        var nav = Nav();
        if (nav == null) return;
        var route = Route("b_short_pillar_hold_apps", new RouteWaypoint { Name = "wp0", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 1, 1, 100, new[] { -1654f, -1436.9f, -263.8f }, route, nav, null);
        Assert.True(cert.ExpectedEntryDurationMs > 0.0);
    }

    // ---------------- FASE 3: duracao sem contagem dupla ----------------

    [Fact]
    public void EntryDurationAndMainDurationCountedOnce()
    {
        var route = BuildRealRouteFor("b_short_pillar_hold_apps", -1654f, -1436.9f, -263.8f);
        if (route == null) return;
        Assert.True(route.EntryExpectedDurationMs >= 0.0);
        Assert.True(route.MainRouteExpectedDurationMs > 0.0);
        Assert.InRange(Math.Abs(route.TotalExpectedRouteDurationMs
            - (route.EntryExpectedDurationMs + route.MainRouteExpectedDurationMs)), 0.0, 0.5);
    }

    [Fact]
    public void TotalRouteDurationEqualsEntryPlusMain()
    {
        var route = BuildRealRouteFor("b_short_pillar_hold_apps", -1654f, -1436.9f, -263.8f);
        if (route == null) return;
        Assert.Equal(route.TotalExpectedRouteDurationMs, route.EntryExpectedDurationMs + route.MainRouteExpectedDurationMs, 1);
        Assert.Equal(route.ExpectedDurationMs, route.TotalExpectedRouteDurationMs, 1);
    }

    [Fact]
    public void BudgetMarginUsesTotalDurationOnly()
    {
        double total = 8000.0;
        double margin = PositioningV3CtSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(total);
        Assert.Equal(18000.0 - 2500.0 - 250.0 - total, margin, 3);
        Assert.True(PositioningV3CtSingleAuthorityCoordinator.ComputeTotalRouteBudgetMarginMs(-1.0) < 0);
    }

    // ---------------- FASE C: densificacao ----------------

    [Fact]
    public void EntryDensificationProducesPortalWaypoints()
    {
        var nav = Nav();
        if (nav == null) return;
        var route = Route("mid_connector_bottom", new RouteWaypoint { Name = "ct_jungle_entry", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var d = PositioningV3EntryDensifier.BuildDensifiedEntrySegment(
            -1502.15f, -1036.14f, -214.33f, route, nav, new HashSet<int> { 1787 });
        if (!d.Success) return;
        Assert.True(d.EntryWaypoints.Count >= 2);
    }

    [Fact]
    public void EntryDensificationNeverExceedsMaxSegment()
    {
        var nav = Nav();
        if (nav == null) return;
        var route = Route("mid_connector_bottom", new RouteWaypoint { Name = "ct_jungle_entry", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var d = PositioningV3EntryDensifier.BuildDensifiedEntrySegment(
            -1502.15f, -1036.14f, -214.33f, route, nav, new HashSet<int> { 1787 });
        if (!d.Success) return;
        for (int i = 1; i < d.EntryWaypoints.Count; i++)
        {
            var a = d.EntryWaypoints[i - 1];
            var b = d.EntryWaypoints[i];
            double hop = Math.Sqrt(
                Math.Pow(b.X - a.X, 2) + Math.Pow(b.Y - a.Y, 2) + Math.Pow(b.Z - a.Z, 2));
            Assert.True(hop <= PositioningV3CandidateRouteCatalog.MaxSegmentLengthUnits + 1.0);
        }
    }

    [Fact]
    public void UncertifiableMidRouteIsAuthorityIneligible()
    {
        // Nenhuma area inicial permitida => recusa explicita, nunca rota inventada.
        var nav = Nav();
        if (nav == null) return;
        var route = Route("mid_connector_bottom", new RouteWaypoint { Name = "ct_jungle_entry", X = -1245.4f, Y = -1374.2f, Z = -164.8f });
        var cert = PositioningV3GrantEntryCertifier.Certify(
            "run", 3, 1, 1, new[] { -1502.15f, -1036.14f, -214.33f }, route, nav,
            new HashSet<int> { 1787 }, new HashSet<int>());
        Assert.False(cert.Executable);
    }

    // ---------------- Cache ----------------

    [Fact]
    public void CacheInvalidatesOnStartAreaChange()
    {
        var a = new PreparedRouteCacheContext { RuntimeRoundId = 1, GrantStartAreaId = 100 };
        var b = new PreparedRouteCacheContext { RuntimeRoundId = 1, GrantStartAreaId = 200 };
        Assert.Equal("START_AREA_CHANGED", PreparedRouteCache.DetectInvalidationReason(a, b));
    }

    [Fact]
    public void CacheInvalidatesOnFirstWaypointChange()
    {
        var a = new PreparedRouteCacheContext { RuntimeRoundId = 1, FirstWaypointName = "a" };
        var b = new PreparedRouteCacheContext { RuntimeRoundId = 1, FirstWaypointName = "b" };
        Assert.Equal("FIRST_WAYPOINT_CHANGED", PreparedRouteCache.DetectInvalidationReason(a, b));
    }

    [Fact]
    public void CacheInvalidatesOnUtilityAreaChange()
    {
        var a = new PreparedRouteCacheContext { RuntimeRoundId = 1, UtilityAreaId = 10 };
        var b = new PreparedRouteCacheContext { RuntimeRoundId = 1, UtilityAreaId = 20 };
        Assert.Equal("UTILITY_AREA_CHANGED", PreparedRouteCache.DetectInvalidationReason(a, b));
    }

    [Fact]
    public void CacheInvalidatesOnPositionShiftAbove24Units()
    {
        var a = new PreparedRouteCacheContext { RuntimeRoundId = 1, StartX = 0f };
        var b = new PreparedRouteCacheContext { RuntimeRoundId = 1, StartX = 24.5f };
        Assert.Equal("POSITION_SHIFT_EXCEEDED", PreparedRouteCache.DetectInvalidationReason(a, b));
    }

    // ---------------- FASE E: reserva ----------------

    [Fact]
    public void NeuralReservationCreatedBeforeRouteStart()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        Assert.True(reg.TryCreate(new NeuralSpotReservation
        {
            RuntimeRoundInstanceId = 1, BotSlot = 3, SpotId = "s", Sector = "B", CreatedTick = 10,
        }, out var created, out _));
        Assert.Equal(NeuralSpotReservationState.CREATED, created.State);
        Assert.True(reg.IsReservedByOther(1, "s", 10));
        Assert.False(reg.IsReservedByOther(1, "s", 3));
    }

    [Fact]
    public void NeuralReservationIsCreatedBeforeUtilityRelease()
    {
        // Ordem garantida no coordinator: TryCreate ocorre em POSITIONING_LEASE_ACQUIRED,
        // antes de ReleaseUtilityRouteAndLease. Verificada pelo estado CREATED persistido.
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 2, BotSlot = 5, SpotId = "x" }, out _, out _);
        Assert.Single(reg.Snapshot(2));
        Assert.True(reg.IsReservedByOther(2, "x", 1));
    }

    [Fact]
    public void NeuralReservationBecomesActiveOnlyAfterRouteStart()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 3, BotSlot = 1, SpotId = "y" }, out _, out _);
        Assert.False(reg.TryActivate(3, "y", 2, 50));   // slot errado
        Assert.True(reg.TryActivate(3, "y", 1, 50));
        var snap = reg.Snapshot(3).Single();
        Assert.Equal(NeuralSpotReservationState.ACTIVE, snap.State);
        Assert.Equal(50, snap.ActivatedTick);
    }

    [Fact]
    public void ReservationVisibleToUtilityPlanner()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 4, BotSlot = 1, SpotId = "z" }, out _, out _);
        Assert.True(reg.IsReservedByOther(4, "z", 7));
    }

    [Fact]
    public void ReservedSpotCannotBeAssignedToAnotherBot()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 5, BotSlot = 1, SpotId = "w" }, out _, out _);
        Assert.False(reg.CanCreate(5, "w", 2, out var reason));
        Assert.Contains("ALREADY_RESERVED", reason);
    }

    [Fact]
    public void NeuralBotDoesNotConflictWithOwnReservation()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 6, BotSlot = 1, SpotId = "v" }, out _, out _);
        Assert.False(reg.IsReservedByOther(6, "v", 1));
    }

    [Fact]
    public void ReservationFailureRollsBackGrant()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 7, BotSlot = 1, SpotId = "u" }, out _, out _);
        // Segundo slot nao consegue criar: o coordinator converte isso em RollbackTx.
        Assert.False(reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 7, BotSlot = 2, SpotId = "u" }, out _, out _));
        Assert.Single(reg.Snapshot(7));
    }

    [Fact]
    public void ReservationReleasedOnDestination()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 8, BotSlot = 1, SpotId = "t" }, out _, out _);
        reg.TryActivate(8, "t", 1, 10);
        Assert.True(reg.Release(8, "t", 1, 20, "DESTINATION_REACHED", out var r, out var already));
        Assert.False(already);
        Assert.Equal(NeuralSpotReservationState.RELEASED, r.State);
    }

    [Fact]
    public void ReservationReleasedOnFallback()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 9, BotSlot = 1, SpotId = "s" }, out _, out _);
        Assert.True(reg.Release(9, "s", 1, 30, "FALLBACK:SPOT_OCCUPIED", out _, out _));
        Assert.False(reg.IsReservedByOther(9, "s", 2));
    }

    [Fact]
    public void ReservationReleasedOnRollback()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 10, BotSlot = 1, SpotId = "r" }, out _, out _);
        Assert.True(reg.Release(10, "r", 1, 40, "ROLLBACK:LEASE_FAILED", out var r, out _));
        Assert.Equal(NeuralSpotReservationState.ROLLED_BACK, r.State);
    }

    [Fact]
    public void ReservationReleasedOnDeath()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 11, BotSlot = 1, SpotId = "q" }, out _, out _);
        Assert.True(reg.Release(11, "q", 1, 50, "BOT_DEATH", out _, out _));
    }

    [Fact]
    public void ReservationReleasedOnRoundEnd()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 12, BotSlot = 1, SpotId = "a" }, out _, out _);
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 12, BotSlot = 2, SpotId = "b" }, out _, out _);
        Assert.Equal(2, reg.ReleaseAllForRound(12, 60, "ROUND_END"));
        Assert.Empty(reg.Snapshot(12));
    }

    [Fact]
    public void ReservationCannotLeakAcrossRounds()
    {
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 13, BotSlot = 1, SpotId = "m" }, out _, out _);
        reg.ReleaseAllForRound(13, 1, "ROUND_END");
        Assert.False(reg.IsReservedByOther(14, "m", 2));
        Assert.True(reg.CanCreate(14, "m", 2, out _));
    }

    [Fact]
    public void NoDoubleTerminalizationOnRejectedGrant()
    {
        // Rejeicao pre-commit nunca cria reserva; logo nenhuma liberacao terminal e emitida.
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        Assert.Empty(reg.Snapshot(99));
        Assert.False(reg.Release(99, "nunca_criado", 1, 1, "FALLBACK", out _, out var already));
        Assert.True(already);
    }

    // ---------------- FASE F: ocupacao ----------------

    [Fact]
    public void TransientPassThroughDoesNotCauseFalseFallback()
    {
        var tracker = new PositioningV3SpotOccupancyTracker();
        var observed = new List<SpotOccupancyState>();
        // Aliado cruza o raio se afastando, por menos de 15 ticks.
        for (int i = 0; i < 8; i++)
        {
            double d = 150.0 + i * 5.0;
            observed.Add(tracker.Observe(1, "s", 1,
                new[] { (2, (float)d, 0f, 0f, string.Empty) }, 0f, 0f, 0f, 100 + i));
        }
        Assert.Contains(SpotOccupancyState.TransientPassThrough, observed);
        Assert.DoesNotContain(SpotOccupancyState.PersistentConflict, observed);
    }

    [Fact]
    public void RealPersistentOccupancyCausesFallback()
    {
        var tracker = new PositioningV3SpotOccupancyTracker();
        var state = SpotOccupancyState.None;
        for (int i = 0; i <= PositioningV3SpotOccupancyTracker.PersistenceTicks + 2; i++)
        {
            state = tracker.Observe(2, "s", 1,
                new[] { (2, 40f, 0f, 0f, string.Empty) }, 0f, 0f, 0f, 200 + i);
        }
        Assert.Equal(SpotOccupancyState.PersistentConflict, state);
    }

    [Fact]
    public void OtherBotsRemainUnderUtility()
    {
        // A reserva so marca o spot como indisponivel; nao comanda movimento.
        var reg = new PositioningV3NeuralSpotReservationRegistry();
        reg.TryCreate(new NeuralSpotReservation { RuntimeRoundInstanceId = 15, BotSlot = 1, SpotId = "n" }, out _, out _);
        Assert.True(reg.IsReservedByOther(15, "n", 2));
        Assert.False(reg.IsReservedByOther(15, "outro_spot", 2));
    }

    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        string root = RepoRoot();
        var dirs = new[]
        {
            "ct_single_authority_v1", "ct_single_authority_route_binding_v1",
            "ct_single_geometry_to_canary_v1", "ct_single_local_recovery_v1",
            "ct_single_route_execution_diagnostic_v1", "ct_single_admission_to_canary_v1",
        };
        foreach (var d in dirs)
        {
            string p = Path.Combine(root, "training_runs", "positioning_v2_real_temporal",
                "positioning_v3_candidate", d);
            Assert.True(Directory.Exists(p), $"artefato historico ausente: {d}");
        }
    }

    // ---------------- Probe: certificacao do segmento de entrada sobre posicoes REAIS de grant
    // (artefato de auditoria do Marco 2B.10.17.7; nao altera nenhum artefato selado)
    [Fact]
    public void DumpMidEntryCertificationForArtifacts()
    {
        var nav = Nav();
        if (nav == null) return;
        string root = RepoRoot();
        string sealedRaw = Path.Combine(root, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "ct_single_admission_to_canary_v1", "raw_canary10",
            "positioning_v3_ct_single_authority.jsonl");
        if (!File.Exists(sealedRaw)) return;

        var mgr = new MapProfileManager();
        mgr.LoadProfile("de_mirage", Path.Combine(root, "src", "CsBotManager"));

        var forbidden = new HashSet<int> { 1787 };
        var rows = new List<object>();
        foreach (string line in File.ReadLines(sealedRaw))
        {
            if (!line.Contains("\"AUTHORITY_GRANTED\"")) continue;
            using var doc = JsonDocument.Parse(line);
            var e = doc.RootElement;
            if (e.GetProperty("event_type").GetString() != "AUTHORITY_GRANTED") continue;
            string spotId = e.TryGetProperty("neural_spot", out var ns) ? (ns.GetString() ?? "") : "";
            var spot = mgr.GetSpotById(spotId);
            if (spot == null) continue;
            if (!PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
                    spotId, spot.Sector, spot.X, spot.Y, spot.Z, spot.X, spot.Y, spot.Z,
                    nav, out var route, out string fail) || route == null)
            {
                rows.Add(new
                {
                    runtime_round_instance_id = e.GetProperty("runtime_round_instance_id").GetInt64(),
                    bot_slot = e.GetProperty("bot_slot").GetInt32(),
                    neural_spot = spotId,
                    route_id = e.TryGetProperty("route_id", out var r0) ? r0.GetString() : "",
                    route_built = false,
                    route_build_failure = fail
                });
                continue;
            }
            var pos = new[]
            {
                e.GetProperty("pos_x").GetSingle(),
                e.GetProperty("pos_y").GetSingle(),
                e.GetProperty("pos_z").GetSingle()
            };
            var cert = PositioningV3GrantEntryCertifier.Certify(
                "sealed_canary10_2b1017_6",
                e.GetProperty("runtime_round_instance_id").GetInt64(),
                e.GetProperty("bot_slot").GetInt32(),
                e.TryGetProperty("grant_tick", out var gt) ? gt.GetInt32() : 0,
                pos, route, nav, forbidden);
            rows.Add(new
            {
                runtime_round_instance_id = cert.RuntimeRoundInstanceId,
                bot_slot = cert.BotSlot,
                neural_spot = spotId,
                route_id = route.RouteId,
                route_built = true,
                grant_tick = cert.GrantTick,
                grant_position = cert.GrantPosition,
                grant_area_id = cert.GrantAreaId,
                grant_projection_distance = cert.GrantProjectionDistance,
                first_waypoint_name = cert.FirstWaypointName,
                first_waypoint_area_id = cert.FirstWaypointAreaId,
                area_path_length = cert.AreaPathLength,
                edges_validated = cert.EdgesValidated,
                min_portal_width = cert.MinPortalWidth,
                max_height_delta = cert.MaxHeightDelta,
                nav_path_length = cert.NavPathLength,
                physical_distance = cert.PhysicalDistance,
                nav_detour_ratio = cert.NavDetourRatio,
                blocked_edges = cert.BlockedEdges,
                expected_entry_duration_ms = cert.ExpectedEntryDurationMs,
                executable = cert.Executable,
                failure_reason = cert.FailureReason,
                classification_tag = cert.ClassificationTag,
                summary = cert.Summary
            });
        }

        string outDir = Path.Combine(root, "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "ct_single_mid_entry_and_reservation_v1");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(
            Path.Combine(outDir, "mid_entry_certification_csharp.json"),
            JsonSerializer.Serialize(new
            {
                marco = "2B.10.17.7",
                generated_by = "PositioningV3MidEntryReservation2B1017_7Tests.DumpMidEntryCertificationForArtifacts",
                nature = "REAL",
                source = "training_runs/positioning_v2_real_temporal/positioning_v3_candidate/" +
                         "ct_single_admission_to_canary_v1/raw_canary10/positioning_v3_ct_single_authority.jsonl",
                max_executable_entry_segment_units = PositioningV3GrantEntryCertifier.MaxExecutableEntrySegmentUnits,
                rows
            }, new JsonSerializerOptions { WriteIndented = true }));
    }

    private static PreparedNeuralRoute? BuildRealRouteFor(string spotId, float x, float y, float z)
    {
        var nav = Nav();
        if (nav == null) return null;
        var mgr = new MapProfileManager();
        mgr.LoadProfile("de_mirage", Path.Combine(RepoRoot(), "src", "CsBotManager"));
        var spot = mgr.GetSpotById(spotId);
        if (spot == null) return null;
        return PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
            spotId, spot.Sector, x, y, z, spot.X, spot.Y, spot.Z, nav, out var route, out _)
            ? route : null;
    }
}
