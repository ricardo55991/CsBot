using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.17.5 - vinculacao da rota candidata preparada ao handoff autoritativo
/// e paridade replay x autoridade CT_SINGLE (16 testes nominais obrigatorios).
/// </summary>
public sealed class PositioningV3AuthorityRouteBinding2B1017_5Tests
{
    private const string Spot = "b_short_pillar_bomb_control";
    private const int SpotIndex = 1; // PositioningSpotSemanticContract.CanonicalSpotIds[1]
    private const float TargetX = -1393.0f, TargetY = 248.6f, TargetZ = -168.0f;
    private const float ReplaySpawnX = -1776.0f, ReplaySpawnY = -1800.0f, ReplaySpawnZ = -263.97f;
    private const float GrantPosX = -1669.3f, GrantPosY = -1479.1f, GrantPosZ = -262.5f;

    private static readonly object EnvLock = new();

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static NavMeshGraph LoadMirageNav()
    {
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        Assert.True(File.Exists(path), path);
        return NavMeshGraph.LoadFromFile(path);
    }

    private sealed class BoundMockBackend : IAuthorityHandoffBackend
    {
        public List<string> CallLog { get; } = new();
        public OpeningRouteCanaryGuard Guard { get; }
        public bool InjectEightWaypointMismatch { get; set; }
        public bool FailPreparedStart { get; set; }
        public bool UtilityReleased => CallLog.Contains("RELEASE_UTILITY");
        public bool UtilityRestored => CallLog.Contains("RESUME_UTILITY") || CallLog.Contains("REPLAN_UTILITY");

        public BoundMockBackend(OpeningRouteCanaryGuard guard)
        {
            Guard = guard;
        }

        public bool HasActiveMovementOwnerConflict(int botSlot) => false;

        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            reason = string.Empty;
            return true;
        }

        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner)
        {
            CallLog.Add("RELEASE_UTILITY");
            Guard.FinalizeSessionForSlot(roundId, botSlot, reason, tick);
            Guard.LeaseManager.ReleaseLeaseForSlot(roundId, botSlot, tick, reason, _ => { });
            ticksWithoutOwner = 0;
            msWithoutOwner = 0.0;
            return true;
        }

        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot) =>
            Guard.LeaseManager.GetActiveLeaseForSlot(botSlot) == null;

        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            CallLog.Add("ACQUIRE_POSITIONING_LEASE");
            leaseId = $"pos_{runtimeRoundId}_{botSlot}_{tick}";
            return true;
        }

        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            CallLog.Add("LEGACY_START_ROUTE");
            routeId = neuralSpot;
            return false; // Handoff preparado NAO pode usar caminho legado.
        }

        public bool AcquireNeuralMovementLeaseAndStartPreparedRoute(
            int roundId, int botSlot, string pseudo, PreparedNeuralRoute preparedRoute, int tick,
            out BoundNeuralSessionRoute? boundRoute, out string failureReason)
        {
            CallLog.Add("START_PREPARED_ROUTE");
            boundRoute = null;
            failureReason = string.Empty;
            if (FailPreparedStart)
            {
                failureReason = "INJECTED_PREPARED_START_FAILURE";
                return false;
            }
            if (!Guard.TryStartPreparedNeuralRoute(
                    roundId, botSlot, pseudo, "CT", "Rotator",
                    preparedRoute, GrantPosX, GrantPosY, GrantPosZ, tick,
                    isOpeningPhase: true, isBombPlanted: false, out boundRoute))
            {
                failureReason = Guard.LastStartFailure;
                return false;
            }
            if (InjectEightWaypointMismatch && boundRoute != null)
            {
                var eightWps = boundRoute.Waypoints.Take(8).ToArray();
                boundRoute = boundRoute with
                {
                    RouteId = "ct_b_legacy_8_wp",
                    WaypointCount = eightWps.Length,
                    WaypointSequenceSha256 = PreparedNeuralRouteBuilder.ComputeWaypointSequenceSha256(eightWps),
                    Waypoints = eightWps,
                };
            }
            return true;
        }

        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            CallLog.Add("RELEASE_NEURAL_LEASE");
            Guard.FinalizeSessionForSlot(scoreRoundId, botSlot, reason, tick, fireTerminalHook: false);
            Guard.LeaseManager.ReleaseLeaseForSlot(scoreRoundId, botSlot, tick, reason, _ => { });
            return true;
        }

        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            CallLog.Add("RESUME_UTILITY");
            reason = "UTILITY_ROUTE_RESUMED";
            return true;
        }

        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            CallLog.Add("REPLAN_UTILITY");
            reason = "UTILITY_ROUTE_REPLANNED";
            return true;
        }
    }

    private static (PositioningV3ShadowPrediction Pred, PlanPreservingRerankReport Rerank) MakeSectorBPrediction(int spotIdx = SpotIndex)
    {
        var stL = Enumerable.Repeat(-2f, 7).ToArray();
        stL[3] = 10f; // HOLD
        var secL = Enumerable.Repeat(-1f, 5).ToArray();
        secL[1] = 6f; // B
        var spL = Enumerable.Repeat(-2f, 53).ToArray();
        spL[spotIdx] = 12f;
        var pred = PositioningTransformerV3Service.DecodeRowForTest(
            stL, secL, spL, spL,
            PositioningTransformerV3Service.BuildTeamSideMask(0),
            Enumerable.Repeat(true, 53).ToArray(),
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);
        var rerank = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "B",
            PlanResolvedSector = "B",
            PlanNamespaceResolved = true,
        });
        return (pred, rerank);
    }

    private static UtilityFallbackSnapshot MakeUtilitySnapshot(int roundId = 1, int slot = 3) => new()
    {
        UtilitySector = "B",
        UtilitySectorRaw = "Bombsite B",
        UtilitySectorCanonical = CanonicalSector.B,
        UtilitySpot = "b_site_default_plant_box",
        Controller = "_currentPlan",
        RouteId = "ct_b_fast_to_b_site_default_plant_box_primary",
        WaypointIndex = 2,
        TotalWaypoints = 8,
        PosX = GrantPosX, PosY = GrantPosY, PosZ = GrantPosZ,
        PlanName = "2-1-2 B Stack",
        Role = "Rotator",
        ScoreRoundId = roundId,
        LeaseOwner = $"slot_{slot}",
        FallbackStrategy = "RESUME_OR_REPLAN",
    };

    private static SafeRedirectEvaluation MakeSafeRedirect() => new()
    {
        Status = SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE,
        SafeToRedirect = true,
    };

    private static PreparedNeuralRoute BuildPreparedBShortRoute(NavMeshGraph nav, float sx = GrantPosX, float sy = GrantPosY, float sz = GrantPosZ)
    {
        bool ok = PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
            Spot, "Bombsite B", sx, sy, sz, TargetX, TargetY, TargetZ, nav, out var route, out string err);
        Assert.True(ok, err);
        Assert.NotNull(route);
        return route!;
    }

    private static AuthorityHandoffTransaction RunPreparedGrant(
        PositioningV3CtSingleAuthorityCoordinator coord,
        IAuthorityHandoffBackend backend,
        PreparedNeuralRoute? prepared,
        DiagnosticRouteParityResult? parity,
        bool requirePrepared = true,
        int roundId = 1,
        int slot = 3)
    {
        var (pred, rerank) = MakeSectorBPrediction();
        for (int i = 0; i < 4; i++)
        {
            coord.UpdateAndGetStabilityStreak(roundId, slot, pred.DecodedStateName, rerank.SectorMaskedTop5.SelectedSpotId);
        }
        var snap = MakeUtilitySnapshot(roundId, slot);
        var commitSnap = new CommitTriggerSnapshot
        {
            ExpectedRouteDurationMs = 10000.0,
            AvailableRouteTimeMs = 18000.0,
            InitialNavDistance = prepared?.ExpectedDistance ?? 3000.0,
            TotalWaypoints = prepared?.Waypoints.Count ?? 0,
            TargetX = TargetX,
            TargetY = TargetY,
            TargetZ = TargetZ,
            UtilitySectorRaw = snap.UtilitySectorRaw,
            UtilitySectorCanonical = snap.UtilitySectorCanonical,
            FrozenUtilitySectorRaw = snap.UtilitySectorRaw,
            FrozenUtilitySectorCanonical = snap.UtilitySectorCanonical,
        };
        return coord.TryExecuteTransactionalGrant(
            "run_2b1017_5", roundId, roundId, 1552, 1600.0, slot, $"p_{slot}", "CT",
            pred, rerank, MakeSafeRedirect(), snap,
            roleCompatible: true, spotOccupied: false, spotReserved: false, routeCertified: true, spotReachable: true,
            hasContact: false, tookDamage: false, hostileUtility: false, inCombat: false,
            planStable: true, roleStable: true, teamDistributionApproved: true,
            GrantPosX, GrantPosY, GrantPosZ, 1752.0, null, null,
            backend, commitSnapshot: commitSnap,
            preparedRoute: prepared, routeParity: parity, requirePreparedCandidateRoute: requirePrepared);
    }

    // ---------------------------------------------------------------- 1
    [Fact]
    public void PreparedNeuralRouteIsFrozenBeforeUtilityRelease()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);
        var parity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(prepared, nav, "Bombsite B", TargetX, TargetY, TargetZ);
        Assert.True(parity.RouteParity, parity.FailureReason);

        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
        var backend = new BoundMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();

        var tx = RunPreparedGrant(coord, backend, prepared, parity);

        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.Same(prepared, tx.FrozenPreparedRoute);

        var evNames = coord.Events.Select(e => e.EventType).ToList();
        int idxSelected = evNames.IndexOf("AUTHORITY_CANDIDATE_ROUTE_SELECTED");
        int idxPrepared = evNames.IndexOf("AUTHORITY_HANDOFF_ROUTE_PREPARED");
        int idxReleased = evNames.IndexOf("UTILITY_ROUTE_RELEASED");
        int idxBound = evNames.IndexOf("AUTHORITY_NEURAL_SESSION_ROUTE_BOUND");
        int idxGranted = evNames.IndexOf("AUTHORITY_GRANTED");

        Assert.True(idxSelected >= 0);
        Assert.True(idxPrepared > idxSelected);
        Assert.True(idxReleased > idxPrepared, "Utility nao pode ser liberada antes de AUTHORITY_HANDOFF_ROUTE_PREPARED");
        Assert.True(idxBound > idxReleased);
        Assert.True(idxGranted > idxBound);
    }

    // ---------------------------------------------------------------- 2
    [Fact]
    public void AuthoritySessionUsesPreparedRouteObject()
    {
        var nav = LoadMirageNav();
        PreparedNeuralRoute? prepared;
        lock (EnvLock)
        {
            string? oldFlag = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_V3_CANDIDATE_ROUTE");
            try
            {
                Environment.SetEnvironmentVariable("CSBOT_POSITIONING_V3_CANDIDATE_ROUTE", null);
                prepared = BuildPreparedBShortRoute(nav);
                var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
                Assert.False(guard.CandidateRouteEnabled);

                bool started = guard.TryStartPreparedNeuralRoute(
                    1, 3, "ct_3", "CT", "Rotator", prepared,
                    GrantPosX, GrantPosY, GrantPosZ, 1552,
                    isOpeningPhase: true, isBombPlanted: false, out var bound);

                Assert.True(started, guard.LastStartFailure);
                Assert.NotNull(bound);
                var session = guard.GetSessionForSlot(1, 3);
                Assert.NotNull(session);
                Assert.Same(prepared, session!.PreparedRoute);
                Assert.Equal(21, session.Route.OrderedWaypoints.Count);
                Assert.Equal(prepared.RouteId, session.Route.RouteId);
                Assert.Equal(prepared.WaypointSequenceSha256, bound!.WaypointSequenceSha256);
            }
            finally
            {
                Environment.SetEnvironmentVariable("CSBOT_POSITIONING_V3_CANDIDATE_ROUTE", oldFlag);
            }
        }
    }

    // ---------------------------------------------------------------- 3
    [Fact]
    public void AuthoritySessionCannotRebuildLegacyEightWaypointRoute()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);
        Assert.Equal(21, prepared.Waypoints.Count);

        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
        Assert.True(guard.TryStartPreparedNeuralRoute(
            1, 3, "ct_3", "CT", "Rotator", prepared,
            GrantPosX, GrantPosY, GrantPosZ, 1552,
            isOpeningPhase: true, isBombPlanted: false, out var bound));

        var session = guard.GetSessionForSlot(1, 3)!;
        Assert.NotEqual(8, session.Route.OrderedWaypoints.Count);
        Assert.DoesNotContain("_primary", session.Route.RouteId, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(21, bound!.WaypointCount);

        // Nulo nunca cai em fallback silencioso de 8 waypoints.
        Assert.False(guard.TryStartPreparedNeuralRoute(
            2, 3, "ct_3", "CT", "Rotator", null,
            GrantPosX, GrantPosY, GrantPosZ, 2000,
            isOpeningPhase: true, isBombPlanted: false, out var nullBound));
        Assert.Null(nullBound);
        Assert.Null(guard.GetSessionForSlot(2, 3));
        Assert.Equal("PREPARED_ROUTE_INVALID_OR_NULL", guard.LastStartFailure);
    }

    // ---------------------------------------------------------------- 4
    [Fact]
    public void CandidateRouteIdSurvivesHandoff()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);
        var parity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(prepared, nav, "Bombsite B", TargetX, TargetY, TargetZ);
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();

        var tx = RunPreparedGrant(coord, new BoundMockBackend(guard), prepared, parity);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);

        var chain = new[]
        {
            "AUTHORITY_CANDIDATE_ROUTE_SELECTED",
            "AUTHORITY_HANDOFF_ROUTE_PREPARED",
            "AUTHORITY_NEURAL_SESSION_ROUTE_BOUND",
            "AUTHORITY_GRANTED",
        };
        foreach (string evType in chain)
        {
            var ev = coord.Events.Single(e => e.EventType == evType);
            Assert.Equal(prepared.RouteId, ev.RouteId);
            Assert.Equal(prepared.RouteId, ev.CandidateRouteId);
            Assert.Equal(prepared.RouteVersion, ev.RouteVersion);
        }
    }

    // ---------------------------------------------------------------- 5
    [Fact]
    public void CandidateRouteHashSurvivesHandoff()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);
        var parity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(prepared, nav, "Bombsite B", TargetX, TargetY, TargetZ);
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();

        var tx = RunPreparedGrant(coord, new BoundMockBackend(guard), prepared, parity);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.Equal(64, prepared.WaypointSequenceSha256.Length);
        Assert.Equal(64, prepared.CandidateRouteSha256.Length);

        var chain = new[]
        {
            "AUTHORITY_CANDIDATE_ROUTE_SELECTED",
            "AUTHORITY_HANDOFF_ROUTE_PREPARED",
            "AUTHORITY_NEURAL_SESSION_ROUTE_BOUND",
            "AUTHORITY_GRANTED",
        };
        foreach (string evType in chain)
        {
            var ev = coord.Events.Single(e => e.EventType == evType);
            Assert.Equal(prepared.WaypointSequenceSha256, ev.WaypointSequenceSha256);
            Assert.Equal(prepared.CandidateRouteSha256, ev.CandidateRouteSha256);
        }
    }

    // ---------------------------------------------------------------- 6
    [Fact]
    public void CandidateWaypointCountSurvivesHandoff()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);
        var parity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(prepared, nav, "Bombsite B", TargetX, TargetY, TargetZ);
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();

        var tx = RunPreparedGrant(coord, new BoundMockBackend(guard), prepared, parity);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);

        var chain = new[]
        {
            "AUTHORITY_CANDIDATE_ROUTE_SELECTED",
            "AUTHORITY_HANDOFF_ROUTE_PREPARED",
            "AUTHORITY_NEURAL_SESSION_ROUTE_BOUND",
            "AUTHORITY_GRANTED",
        };
        foreach (string evType in chain)
        {
            var ev = coord.Events.Single(e => e.EventType == evType);
            Assert.Equal(21, ev.WaypointCount);
        }
        var granted = coord.Events.Single(e => e.EventType == "AUTHORITY_GRANTED");
        Assert.Equal(21, granted.TotalWaypoints);
        Assert.Equal(21, granted.SessionWaypointCount);
    }

    // ---------------------------------------------------------------- 7
    [Fact]
    public void ReplayAndAuthorityWaypointHashesMatch()
    {
        var nav = LoadMirageNav();
        var replayPrepared = BuildPreparedBShortRoute(nav, ReplaySpawnX, ReplaySpawnY, ReplaySpawnZ);
        var authorityPrepared = BuildPreparedBShortRoute(nav, GrantPosX, GrantPosY, GrantPosZ);

        var parity = DiagnosticRouteParity.Evaluate(replayPrepared, authorityPrepared);
        Assert.True(parity.RouteParity, parity.FailureReason);
        Assert.True(parity.RouteIdMatch);
        Assert.True(parity.VersionMatch);
        Assert.True(parity.TargetMatch);
        Assert.True(parity.WaypointCountMatch);
        Assert.True(parity.WaypointHashMatch);
        Assert.True(parity.RouteHashMatch);
        Assert.True(parity.BlockedAreasMatch);
        Assert.True(parity.BlockedEdgesMatch);
        Assert.True(parity.CertificationMatch);
        Assert.True(parity.CoordinatesWithinTolerance);
        Assert.Equal(0.0, parity.MaxCoordinateDeltaUnits);
        Assert.Equal(replayPrepared.WaypointSequenceSha256, authorityPrepared.WaypointSequenceSha256);
        Assert.Equal(21, authorityPrepared.Waypoints.Count);
    }

    // ---------------------------------------------------------------- 8
    [Fact]
    public void RouteBindingMismatchBlocksCommit()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);
        var parity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(prepared, nav, "Bombsite B", TargetX, TargetY, TargetZ);
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
        var backend = new BoundMockBackend(guard) { InjectEightWaypointMismatch = true };
        var coord = new PositioningV3CtSingleAuthorityCoordinator();

        var tx = RunPreparedGrant(coord, backend, prepared, parity);

        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx.State);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.Equal(1, coord.RolledBackHandoffCount);
        Assert.Equal(1, coord.BindingFailureCount);
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_ROUTE_BINDING_FAILED");
        Assert.DoesNotContain(coord.Events, e => e.EventType == "AUTHORITY_GRANTED");
        Assert.True(backend.UtilityRestored);
    }

    // ---------------------------------------------------------------- 9
    [Fact]
    public void MissingCandidateRouteRollsBackToUtility()
    {
        var nav = LoadMirageNav();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
        var backend = new BoundMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();

        // Caso A: rota preparada ausente antes do handoff -> bloqueia antes mesmo de soltar Utility.
        var txMissing = RunPreparedGrant(coord, backend, prepared: null, parity: null, requirePrepared: true, roundId: 1);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, txMissing.State);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.False(backend.UtilityReleased);
        Assert.Contains(coord.Events, e => e.EventType == "AUTHORITY_ROUTE_BINDING_FAILED");

        // Caso B: rota preparada nao pode ser iniciada durante handoff -> rollback completo para Utility.
        var prepared = BuildPreparedBShortRoute(nav);
        var parity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(prepared, nav, "Bombsite B", TargetX, TargetY, TargetZ);
        var backendFailStart = new BoundMockBackend(guard) { FailPreparedStart = true };
        var txFailStart = RunPreparedGrant(coord, backendFailStart, prepared, parity, requirePrepared: true, roundId: 2);
        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, txFailStart.State);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.True(backendFailStart.UtilityRestored);
    }

    // ---------------------------------------------------------------- 10
    [Fact]
    public void LegacyUtilitySuggestionCannotOverwritePreparedNeuralRoute()
    {
        var nav = LoadMirageNav();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        guard.LeaseManager.MaxConcurrentLeases = 10;

        // Pre-popula sessao Utility anterior no mesmo (round=1, slot=3) para spot B de 8 waypoints.
        Assert.True(guard.TryStartCanaryForRound(
            1, 3, "p_3", "CT", "Rotator",
            "b_site_default_plant_box", "Bombsite B",
            GrantPosX, GrantPosY, GrantPosZ, -1980f, 110f, -168f, 1000,
            isOpeningPhase: true, isBombPlanted: false));
        var legacySession = guard.GetSessionForSlot(1, 3)!;
        int legacyWpCount = legacySession.Route.OrderedWaypoints.Count;
        Assert.Equal(8, legacyWpCount);

        var prepared = BuildPreparedBShortRoute(nav);
        var parity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(prepared, nav, "Bombsite B", TargetX, TargetY, TargetZ);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var backend = new BoundMockBackend(guard);

        var tx = RunPreparedGrant(coord, backend, prepared, parity);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);

        var activeSession = guard.GetSessionForSlot(1, 3)!;
        Assert.Equal(21, activeSession.Route.OrderedWaypoints.Count);
        Assert.Equal(prepared.RouteId, activeSession.Route.RouteId);
        Assert.Equal(prepared.WaypointSequenceSha256, activeSession.WaypointSequenceSha256);
        Assert.NotEqual(legacySession.Route.RouteId, activeSession.Route.RouteId);
    }

    // ---------------------------------------------------------------- 11
    [Fact]
    public void AuthorityGrantedRequiresRouteParity()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);
        var badParity = new DiagnosticRouteParityResult
        {
            RouteParity = false,
            FailureReason = "INJECTED_PARITY_MISMATCH",
        };
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();

        var tx = RunPreparedGrant(coord, new BoundMockBackend(guard), prepared, badParity);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.Contains("ROUTE_PARITY_FAILED", tx.FailureReason);
        Assert.DoesNotContain(coord.Events, e => e.EventType == "AUTHORITY_GRANTED");
    }

    // ---------------------------------------------------------------- 12
    [Fact]
    public void CandidateRouteAvoidsArea1787()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);

        Assert.Contains(1787, prepared.BlockedAreas);
        Assert.All(prepared.TransitionWaypoints, tw => Assert.NotEqual(1787, tw.NavMeshArea));
        for (int i = 1; i < prepared.Waypoints.Count; i++)
        {
            var a = nav.ProjectPoint(prepared.Waypoints[i - 1].X, prepared.Waypoints[i - 1].Y, prepared.Waypoints[i - 1].Z, 120f);
            var b = nav.ProjectPoint(prepared.Waypoints[i].X, prepared.Waypoints[i].Y, prepared.Waypoints[i].Z, 120f);
            var (conn, _, path) = nav.FindShortestAreaPath(a.AreaId, b.AreaId, prepared.BlockedAreasSet);
            Assert.True(conn);
            Assert.DoesNotContain(1787, path);
        }
    }

    // ---------------------------------------------------------------- 13
    [Fact]
    public void CandidateRouteAvoidsEdge1787To1786()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);

        Assert.Contains("1787->1786", prepared.BlockedEdges);
        Assert.Contains("1786->1787", prepared.BlockedEdges);
        for (int i = 1; i < prepared.Waypoints.Count; i++)
        {
            var a = nav.ProjectPoint(prepared.Waypoints[i - 1].X, prepared.Waypoints[i - 1].Y, prepared.Waypoints[i - 1].Z, 120f);
            var b = nav.ProjectPoint(prepared.Waypoints[i].X, prepared.Waypoints[i].Y, prepared.Waypoints[i].Z, 120f);
            var (conn, _, path) = nav.FindShortestAreaPath(a.AreaId, b.AreaId, prepared.BlockedAreasSet);
            Assert.True(conn);
            for (int k = 0; k + 1 < path.Length; k++)
            {
                Assert.False(path[k] == 1787 && path[k + 1] == 1786);
                Assert.False(path[k] == 1786 && path[k + 1] == 1787);
            }
        }
    }

    // ---------------------------------------------------------------- 14
    [Fact]
    public void V2RoutePlanningRemainsUnchanged()
    {
        var nav = LoadMirageNav();
        lock (EnvLock)
        {
            string? oldFlag = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_V3_CANDIDATE_ROUTE");
            try
            {
                Environment.SetEnvironmentVariable("CSBOT_POSITIONING_V3_CANDIDATE_ROUTE", null);
                var guardOff = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
                Assert.True(guardOff.TryStartCanaryForRound(
                    1, 2, "u2", "CT", "Anchor", "ct_b_empty_pillar_jail", "Bombsite B",
                    GrantPosX, GrantPosY, GrantPosZ, -1980f, 180f, -168f, 100,
                    isOpeningPhase: true, isBombPlanted: false));
                var routeOff = guardOff.GetSessionForSlot(1, 2)!.Route;

                // Mesmo com CSBOT_POSITIONING_V3_CANDIDATE_ROUTE=1, rotas Utility/V2 NAO podem ser alteradas.
                Environment.SetEnvironmentVariable("CSBOT_POSITIONING_V3_CANDIDATE_ROUTE", "1");
                var guardOn = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
                Assert.True(guardOn.CandidateRouteEnabled);
                Assert.True(guardOn.TryStartCanaryForRound(
                    1, 2, "u2", "CT", "Anchor", "ct_b_empty_pillar_jail", "Bombsite B",
                    GrantPosX, GrantPosY, GrantPosZ, -1980f, 180f, -168f, 100,
                    isOpeningPhase: true, isBombPlanted: false));
                var routeOn = guardOn.GetSessionForSlot(1, 2)!.Route;

                Assert.Equal(routeOff.RouteId, routeOn.RouteId);
                Assert.Equal(routeOff.OrderedWaypoints.Count, routeOn.OrderedWaypoints.Count);
                Assert.False(guardOn.GetSessionForSlot(1, 2)!.CandidateFinalSegmentApplied);
            }
            finally
            {
                Environment.SetEnvironmentVariable("CSBOT_POSITIONING_V3_CANDIDATE_ROUTE", oldFlag);
            }
        }
    }

    // ---------------------------------------------------------------- 15
    [Fact]
    public void UtilityFallbackSnapshotRemainsIndependent()
    {
        var nav = LoadMirageNav();
        var prepared = BuildPreparedBShortRoute(nav);
        var parity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(prepared, nav, "Bombsite B", TargetX, TargetY, TargetZ);
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.CtSingle, nav);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var utilSnap = MakeUtilitySnapshot(roundId: 1, slot: 3);

        var (pred, rerank) = MakeSectorBPrediction();
        for (int i = 0; i < 4; i++)
        {
            coord.UpdateAndGetStabilityStreak(1, 3, pred.DecodedStateName, rerank.SectorMaskedTop5.SelectedSpotId);
        }
        var tx = coord.TryExecuteTransactionalGrant(
            "run_snap", 1, 1, 1552, 1600.0, 3, "p_3", "CT",
            pred, rerank, MakeSafeRedirect(), utilSnap,
            true, false, false, true, true, false, false, false, false, true, true, true,
            GrantPosX, GrantPosY, GrantPosZ, 1752.0, null, null,
            new BoundMockBackend(guard), preparedRoute: prepared, routeParity: parity, requirePreparedCandidateRoute: true);

        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.Same(utilSnap, tx.FallbackSnapshot);
        Assert.Equal("b_site_default_plant_box", tx.FallbackSnapshot.UtilitySpot);
        Assert.Equal("ct_b_fast_to_b_site_default_plant_box_primary", tx.FallbackSnapshot.RouteId);
        Assert.Equal(8, tx.FallbackSnapshot.TotalWaypoints);
        Assert.NotEqual(prepared.RouteId, tx.FallbackSnapshot.RouteId);
        Assert.NotEqual(prepared.Waypoints.Count, tx.FallbackSnapshot.TotalWaypoints);
    }

    // ---------------------------------------------------------------- 16
    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        string root = RepoRoot();
        var expectedHashes = new (string RelPath, string ExpectedSha256)[]
        {
            ("models/positioning/de_mirage_positioning_hybrid_v2.onnx",
             "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4"),
            ("models/positioning/de_mirage_positioning_hybrid_v3_candidate.onnx",
             "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a"),
            ("src/CsBotManager/MapProfiles/de_mirage.json",
             "7f36eff885dead88d1c868dc65340dbf47f9f38e1b5b06575ca185eccda4aed8"),
            ("src/CsBotManager/MapProfiles/de_mirage_nav_graph.json",
             "25f7d22beaf5fb85f9ff14f3f6f675786c2aaf3303e7325af22023d8cc062c13"),
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_authority_v1/ct_single_authority_final_report.md",
             "61bcf54d29e85084e92aac16c61d0eaccd56575b72f1d6f675e565bce6fd1b62"),
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_route_execution_diagnostic_v1/ct_single_route_execution_final_report.md",
             "38ca445da0c39efd0211ea2532ff99b7ffe47f0a70d90f2b76131d8404080e21"),
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_route_execution_fix_v1/ct_single_route_execution_fix_final_report.md",
             "e206207f0e17d1c11e344f2ff4adbdf9c561f29d641176ca41457e8d8b83b7a7"),
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_local_recovery_v1/ct_single_local_recovery_final_report.md",
             "87aa122e1cf7347c32038630f254366b4f7eded9b9f17cef52bb90855db86dfb"),
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1/ct_single_geometry_to_canary_final_report.md",
             "a320c286283d197ce835f0bb000c8b335c73dd449e617d7655dab8cd5ec84a98"),
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1/diagnostic_route_replay.json",
             "f76ac8c9fe27cbfb5170352903910f689fbb5829a475a699669d1e4ca6797fe6"),
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_geometry_to_canary_v1/short3_verification.json",
             "29849110a4060cb45f279e788c1920d99cbd3a3ae7cc36aff09d9821ae312a8a"),
        };

        foreach (var (relPath, expected) in expectedHashes)
        {
            string full = Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(full), $"Ausente: {relPath}");
            string actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full))).ToLowerInvariant();
            Assert.Equal(expected, actual);
        }
    }

    // -------------------------------- Probe de paridade para artefatos da fase
    [Fact]
    public void DumpRouteParityProbeForArtifacts()
    {
        var nav = LoadMirageNav();
        var replayPrepared = BuildPreparedBShortRoute(nav, ReplaySpawnX, ReplaySpawnY, ReplaySpawnZ);
        var authorityPrepared = BuildPreparedBShortRoute(nav, GrantPosX, GrantPosY, GrantPosZ);
        var parity = DiagnosticRouteParity.Evaluate(replayPrepared, authorityPrepared);
        Assert.True(parity.RouteParity, parity.FailureReason);

        string outDir = Path.Combine(RepoRoot(), "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "ct_single_authority_route_binding_v1");
        Directory.CreateDirectory(outDir);

        var payload = new
        {
            marco = "2B.10.17.5",
            generated_by = "PositioningV3AuthorityRouteBinding2B1017_5Tests.DumpRouteParityProbeForArtifacts",
            nature = "REAL",
            route_parity = parity.RouteParity,
            max_coordinate_delta_units = parity.MaxCoordinateDeltaUnits,
            target_spot_id = authorityPrepared.TargetSpotId,
            route_id = authorityPrepared.RouteId,
            route_version = authorityPrepared.RouteVersion,
            waypoint_count = authorityPrepared.Waypoints.Count,
            waypoint_sequence_sha256 = authorityPrepared.WaypointSequenceSha256,
            candidate_route_sha256 = authorityPrepared.CandidateRouteSha256,
            candidate_route_applied = authorityPrepared.CandidateRouteApplied,
            route_source = authorityPrepared.RouteSource,
            route_builder = authorityPrepared.RouteBuilder,
            route_certification_summary = authorityPrepared.RouteCertificationSummary,
            blocked_areas = authorityPrepared.BlockedAreas,
            blocked_edges = authorityPrepared.BlockedEdges,
            first_waypoint = authorityPrepared.FirstWaypoint,
            final_waypoint = authorityPrepared.FinalWaypoint,
            replay_expected_distance_from_spawn = replayPrepared.ExpectedDistance,
            authority_expected_distance_from_grant = authorityPrepared.ExpectedDistance,
            authority_expected_duration_ms_from_grant = authorityPrepared.ExpectedDurationMs,
            waypoints = authorityPrepared.Waypoints.Select((w, i) => new
            {
                index = i,
                name = w.Name,
                x = w.X,
                y = w.Y,
                z = w.Z,
                nav_area = authorityPrepared.TransitionWaypoints[i].NavMeshArea,
                transition_type = authorityPrepared.TransitionWaypoints[i].TransitionType.ToString(),
            }),
        };

        File.WriteAllText(
            Path.Combine(outDir, "route_parity_report.json"),
            JsonSerializer.Serialize(payload, new JsonSerializerOptions { WriteIndented = true }));
    }
}
