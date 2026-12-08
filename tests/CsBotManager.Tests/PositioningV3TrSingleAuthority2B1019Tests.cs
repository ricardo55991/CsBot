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
/// MACROFASE 2B.10.19 — FASES H + I:
/// 27 testes [Fact] obrigatorios + replay diagnostico deterministico (zero grants reais, zero vazamento, zero residuo).
/// </summary>
public sealed partial class PositioningV3TrSingleAuthority2B1019Tests
{
    private const int TrBAppsHouseIndex = 38; // tr_b_apps_house_staging
    private const string TrBAppsHouseId = "tr_b_apps_house_staging";
    private const string TrBAppsMacroSector = "B";

    private const int TrARampWaitIndex = 36; // tr_a_ramp_staging_wait
    private const string TrARampWaitId = "tr_a_ramp_staging_wait";
    private const string TrARampMacroSector = "A";

    private sealed class FakeTrAuthorityHandoffBackend : IAuthorityHandoffBackend
    {
        public List<string> CallLog { get; } = new();
        public bool FailPositioningLease { get; set; }
        public bool FailUtilityRelease { get; set; }
        public bool FailAccountingClosed { get; set; }
        public bool FailMovementLeaseOrRoute { get; set; }
        public bool SimulateMovementConflict { get; set; }
        public bool CanAcquireCheck { get; set; } = true;
        public bool ForceBrokenBoundParity { get; set; }
        public bool FailResume { get; set; }
        public bool FailReplan { get; set; }
        public Action? BeforeUtilityReleaseHook { get; set; }
        public Func<PositioningV3TrReservationScope?, bool>? CheckReservationOnMovementStart { get; set; }

        public int ActiveMovementOwnerCount { get; private set; } = 1; // Utility começa com posse
        public int MaxObservedOverlap { get; private set; } = 1;
        public bool ReservationWasCreatedBeforeMovement { get; private set; }

        public PositioningV3TrReservationScope? ObservedScope { get; set; }

        public bool HasActiveMovementOwnerConflict(int botSlot) =>
            SimulateMovementConflict || ActiveMovementOwnerCount > 1;

        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            reason = CanAcquireCheck ? string.Empty : "CANNOT_ACQUIRE_MOVEMENT_LEASE";
            return CanAcquireCheck;
        }

        public bool AcquirePositioningLease(string runId, long runtimeRoundId, int tick, int botSlot, string pseudo, string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            CallLog.Add("STEP7_ACQUIRE_POSITIONING_LEASE");
            leaseId = $"trpos_r{runtimeRoundId}_s{botSlot}_{tick}";
            return !FailPositioningLease;
        }

        public bool ReleaseUtilityRouteAndLease(int roundId, int botSlot, int tick, string reason, out int ticksWithoutOwner, out double msWithoutOwner)
        {
            BeforeUtilityReleaseHook?.Invoke();
            CallLog.Add("STEP9_RELEASE_UTILITY");
            ticksWithoutOwner = 0;
            msWithoutOwner = 0.0;
            if (FailUtilityRelease) return false;
            ActiveMovementOwnerCount = Math.Max(0, ActiveMovementOwnerCount - 1);
            return true;
        }

        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot)
        {
            CallLog.Add("STEP10_VERIFY_UTILITY_CLOSED");
            return !FailAccountingClosed && ActiveMovementOwnerCount == 0;
        }

        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            routeId = neuralSpot;
            return false;
        }

        public bool AcquireNeuralMovementLeaseAndStartPreparedRoute(
            int roundId,
            int botSlot,
            string pseudo,
            PreparedNeuralRoute preparedRoute,
            int tick,
            out BoundNeuralSessionRoute? boundRoute,
            out string failureReason)
        {
            CallLog.Add("STEP11_12_START_NEURAL_ROUTE");
            ReservationWasCreatedBeforeMovement = CheckReservationOnMovementStart?.Invoke(ObservedScope) ?? true;
            if (FailMovementLeaseOrRoute)
            {
                boundRoute = null;
                failureReason = "INJECTED_MOVEMENT_START_FAILURE";
                return false;
            }
            ActiveMovementOwnerCount++;
            MaxObservedOverlap = Math.Max(MaxObservedOverlap, ActiveMovementOwnerCount);
            boundRoute = BoundNeuralSessionRoute.FromPrepared(preparedRoute, $"r{roundId}_T_s{botSlot}_{tick}");
            if (ForceBrokenBoundParity)
            {
                boundRoute = boundRoute with { WaypointSequenceSha256 = new string('f', 64) };
            }
            failureReason = string.Empty;
            return true;
        }

        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            CallLog.Add($"RELEASE_LEASES:{reason}");
            ActiveMovementOwnerCount = 0;
            return true;
        }

        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            CallLog.Add("RESUME_UTILITY");
            if (FailResume) { reason = "RESUME_FAILED"; return false; }
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_RESUMED";
            return true;
        }

        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            CallLog.Add("REPLAN_UTILITY");
            if (FailReplan) { reason = "REPLAN_FAILED"; return false; }
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_REPLANNED";
            return true;
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("repo root not found");
    }

    private static string OutDir() => Path.Combine(
        RepoRoot(),
        "training_runs",
        "positioning_v2_real_temporal",
        "positioning_v3_candidate",
        "tr_single_authority_v1");

    private static NavMeshGraph Nav()
    {
        if (NavMeshGraph.Default != null) return NavMeshGraph.Default;
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
        return NavMeshGraph.LoadFromFile(path);
    }

    private static MapProfileManager Profile()
    {
        var mgr = new MapProfileManager();
        mgr.LoadProfile("de_mirage", Path.Combine(RepoRoot(), "src", "CsBotManager"));
        return mgr;
    }

    private static string Sha256FileHex(string path)
    {
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(fs)).ToLowerInvariant();
    }

    private static PositioningV3ShadowPrediction MakeStrongTrPred(
        int favoredSpotIdx = TrBAppsHouseIndex,
        int stateIdx = 2, // STAGING
        int sectorIdx = 1 // B
    )
    {
        var stL = Enumerable.Repeat(-2f, 7).ToArray();
        stL[stateIdx] = 10f;
        var secL = Enumerable.Repeat(-1f, 5).ToArray();
        secL[sectorIdx] = 6f;
        var spL = Enumerable.Repeat(-2f, 53).ToArray();
        spL[favoredSpotIdx] = 12f;
        return PositioningTransformerV3Service.DecodeRowForTest(
            stL, secL, spL, spL,
            PositioningTransformerV3Service.BuildTeamSideMask(1),
            Enumerable.Repeat(true, 53).ToArray(),
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);
    }

    private static PlanPreservingRerankReport MakeTrRerank(
        PositioningV3ShadowPrediction pred,
        string macroSector = TrBAppsMacroSector)
    {
        var compat = Enumerable.Repeat(true, 53).ToArray();
        var occ = new bool[53];
        var cert = Enumerable.Repeat(true, 53).ToArray();
        var reach = Enumerable.Repeat(true, 53).ToArray();
        return PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "TR",
            UtilitySector = macroSector,
            PlanResolvedSector = macroSector,
            PlanNamespaceResolved = true,
            RoleCompatibleBySpot = compat,
            SpotOccupiedBySpot = occ,
            RouteCertifiedBySpot = cert,
            SpotReachableBySpot = reach,
        });
    }

    private static PreparedNeuralRoute BuildCertifiedTrBAppsRoute(NavMeshGraph nav, MapProfileManager mgr, out float sx, out float sy, out float sz)
    {
        var bSpot = mgr.GetSpotById(TrBAppsHouseId)!;
        sx = -842.42f;
        sy = 553.33f;
        sz = -82.25f;
        bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            bSpot.Id, bSpot.Sector, sx, sy, sz, bSpot.X, bSpot.Y, bSpot.Z,
            nav, out var route, out TrRouteBuildDiagnostics diag);
        Assert.True(built, diag.RouteBuildReason);
        Assert.NotNull(route);
        return route!;
    }

    private static TrObjectiveContextSnapshot MakeSafeObjectiveSnapshot(
        long roundId = 1001,
        int scoreRoundId = 1,
        int candidateSlot = 2,
        int carrierSlot = 5,
        string targetBombsite = "B",
        string bombRevision = "rev-1",
        bool carrierKnown = true,
        bool isCandidateCarrier = false,
        TrBombState bombState = TrBombState.CARRIED_BY_TEAMMATE,
        bool plantIntent = false,
        int objectiveAuthorityOwnerSlot = -1,
        string[]? unknownFields = null) => new()
        {
            RuntimeRoundInstanceId = roundId,
            ScoreRoundId = scoreRoundId,
            SnapshotTick = 8000,
            CandidateSlot = candidateSlot,
            C4CarrierSlot = carrierSlot,
            CarrierIdentityKnown = carrierKnown,
            IsCandidateCarrier = isCandidateCarrier,
            BombState = bombState,
            BombPositionKnown = true,
            BombPosX = -500f,
            BombPosY = 550f,
            BombPosZ = -80f,
            PlantIntent = plantIntent,
            TargetBombsite = targetBombsite,
            TargetBombsiteKnown = !string.IsNullOrWhiteSpace(targetBombsite) && targetBombsite != "NONE",
            BombRevision = bombRevision,
            ObjectiveAuthorityOwnerSlot = objectiveAuthorityOwnerSlot,
            UnknownFields = unknownFields ?? Array.Empty<string>(),
        };

    private static TrSafeRedirectEvaluation MakeSafeRedirect(bool safe = true) =>
        PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Active,
            DynamicContextKnown = true,
            ObjectiveContextKnown = true,
            ObjectiveContextActive = false,
            RoundFrozen = false,
            RoundEnded = false,
            OpeningWindowExpired = false,
            CoordinatedEntryActive = false,
            BombsiteCommitmentStable = true,
            SpotReachable = true,
            RouteCertified = safe,
        });

    private static TrCausalPreHandoffSnapshot MakeCausalSnapshot(
        PreparedNeuralRoute route,
        TrObjectiveContextSnapshot objSnap,
        PositioningV3ShadowPrediction pred,
        long roundId = 1001,
        int scoreRoundId = 1,
        int botSlot = 2,
        string rawRole = "Support",
        TrOffensiveRole projectedRole = TrOffensiveRole.SUPPORT,
        bool roleUnambiguous = true,
        bool routeCertified = true,
        bool entryCertified = true,
        bool routeParity = true,
        bool safeRedirectSafe = true,
        bool teamDistApproved = true,
        int stabilityCount = 5,
        double budgetMarginMs = 4500.0) => new()
        {
            RunId = "test_run_2b1019",
            RuntimeRoundInstanceId = roundId,
            ScoreRoundId = scoreRoundId,
            SnapshotTick = 8000,
            Team = "TR",
            BotSlot = botSlot,
            PlayerPseudonym = $"bot_t_{botSlot}",
            RawRole = rawRole,
            ProjectedRole = projectedRole,
            RoleUnambiguous = roleUnambiguous,
            UtilitySector = "B",
            UtilitySectorRaw = "Apartamentos B",
            UtilitySectorCanonical = CanonicalSector.B,
            UtilitySpot = TrBAppsHouseId,
            NeuralSpot = route.TargetSpotId,
            NeuralSpotIndex = TrBAppsHouseIndex,
            NeuralSector = "B",
            NeuralSectorCanonical = CanonicalSector.B,
            RouteId = route.RouteId,
            RouteHash = route.WaypointSequenceSha256,
            RouteVersion = route.RouteVersion,
            CandidateRouteSha256 = route.CandidateRouteSha256,
            RouteCertified = routeCertified,
            EntryCertified = entryCertified,
            RouteParity = routeParity,
            StateConfidence = pred.DecodedStateConfidence,
            SectorConfidence = 0.90f,
            SpotConfidence = pred.DecodedSpotMaskedProbability,
            JointMargin = pred.JointScoreMargin,
            StabilityCount = stabilityCount,
            SafeRedirectStatus = safeRedirectSafe ? TrSafeRedirectStatus.TR_OPENING_ACTIVE_AND_SAFE : TrSafeRedirectStatus.TR_OPENING_ACTIVE_BUT_UNSAFE,
            SafeRedirectSafe = safeRedirectSafe,
            TeamDistributionApproved = teamDistApproved,
            C4CarrierSlot = objSnap.C4CarrierSlot,
            CarrierIdentityKnown = objSnap.CarrierIdentityKnown,
            IsCandidateCarrier = objSnap.IsCandidateCarrier,
            BombState = objSnap.BombState,
            BombPositionKnown = objSnap.BombPositionKnown,
            BombPosX = objSnap.BombPosX,
            BombPosY = objSnap.BombPosY,
            BombPosZ = objSnap.BombPosZ,
            PlantIntent = objSnap.PlantIntent,
            TargetBombsite = objSnap.TargetBombsite,
            TargetBombsiteKnown = objSnap.TargetBombsiteKnown,
            BombRevision = objSnap.BombRevision,
            ObjectiveAuthorityOwnerSlot = objSnap.ObjectiveAuthorityOwnerSlot,
            PlanRevision = 1,
            RoleRevision = 1,
            HasContact = false,
            TookDamage = false,
            InCombat = false,
            HostileUtility = false,
            BudgetMarginMs = budgetMarginMs,
            ExpectedRouteDurationMs = 4500.0,
            AvailableRouteTimeMs = 18000.0,
            RoundTimeRemainingMs = 24000.0,
            FreezeEndTick = 7800,
            TargetX = -810f,
            TargetY = 540f,
            TargetZ = -76f,
            InitialNavDistance = route.ExpectedDistance,
            TotalWaypoints = route.Waypoints.Count,
            UnknownFields = Array.Empty<string>(),
        };

    private static UtilityFallbackSnapshot MakeFallbackSnapshot(int scoreRoundId = 1, int botSlot = 2) => new()
    {
        UtilitySector = "B",
        UtilitySectorRaw = "Apartamentos B",
        UtilitySectorCanonical = CanonicalSector.B,
        UtilitySpot = TrBAppsHouseId,
        Controller = "UTILITY_AI",
        RouteId = "util_route_b",
        WaypointIndex = 0,
        TotalWaypoints = 3,
        PosX = -842.42f,
        PosY = 553.33f,
        PosZ = -82.25f,
        PlanName = "B_EXEC",
        Role = "Support",
        ScoreRoundId = scoreRoundId,
        LeaseOwner = $"slot_{botSlot}",
        FallbackStrategy = "RESUME_OR_REPLAN",
    };

    private static (PositioningV3TrSingleAuthorityCoordinator Coord, FakeTrAuthorityHandoffBackend Backend, TrSingleHandoffTransaction Tx, PreparedNeuralRoute Route, float StartX, float StartY, float StartZ)
        CommitStandardTrGrant(long roundId = 1001, int scoreRoundId = 1, int slot = 2)
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(roundId, scoreRoundId, candidateSlot: slot);
        var snap = MakeCausalSnapshot(route, objSnap, pred, roundId, scoreRoundId, slot);
        var safeRedirect = MakeSafeRedirect(true);
        var parity = DiagnosticRouteParity.Evaluate(route, route);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend { ObservedScope = coord.SpotReservations };
        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, safeRedirect, MakeFallbackSnapshot(scoreRoundId, slot),
            route, parity, roleCompatible: true, spotOccupied: false, spotReachable: true,
            planStable: true, roleStable: true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        return (coord, backend, tx, route, sx, sy, sz);
    }

    // ---------------------------------------------------------------------------------
    // 27 testes [Fact] obrigatorios (FASE H)
    // ---------------------------------------------------------------------------------

    [Fact]
    public void TrAuthorityAllowsAtMostOneBot()
    {
        var (coord, backend, _, route, sx, sy, sz) = CommitStandardTrGrant(roundId: 2001, scoreRoundId: 1, slot: 2);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2001, 1, candidateSlot: 3);
        var snap2 = MakeCausalSnapshot(route, objSnap, pred, 2001, 1, botSlot: 3);
        var tx2 = coord.TryExecuteTransactionalGrant(
            "TR", snap2, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 3),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);

        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx2.State);
        Assert.Equal("ROUND_ALREADY_GRANTED", tx2.FailureReason);
        Assert.Equal(1, coord.CommittedGrantCount);
        Assert.Equal(1, coord.ActiveGrantCount);
    }

    [Fact]
    public void TrAuthorityCannotGrantCt()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2002, 1, candidateSlot: 1);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2002, 1, botSlot: 1);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();
        var tx = coord.TryExecuteTransactionalGrant(
            "CT", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 1),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);

        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("CT_FORBIDDEN_IN_TR_SINGLE", tx.FailureReason);
        Assert.Equal(0, coord.CommittedGrantCount);
    }

    [Fact]
    public void TrAuthorityRequiresSupportOrLurk()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2003, 1, candidateSlot: 2);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        foreach (var role in new[] { TrOffensiveRole.SUPPORT, TrOffensiveRole.LURK })
        {
            var rId = role == TrOffensiveRole.SUPPORT ? 2003L : 2004L;
            var snap = MakeCausalSnapshot(route, objSnap with { RuntimeRoundInstanceId = rId }, pred, rId, 1, 2, role.ToString(), role);
            var reason = coord.ValidatePreConditionsReadOnly(
                "TR", snap, pred, rerank, objSnap with { RuntimeRoundInstanceId = rId }, MakeSafeRedirect(true),
                roleCompatible: true, spotOccupied: false, routeParity: true, spotReachable: true, planStable: true, roleStable: true, backend: backend);
            Assert.Null(reason);
        }

        var unkSnap = MakeCausalSnapshot(route, objSnap, pred, 2005, 1, 2, "UnknownRole", TrOffensiveRole.UNKNOWN, roleUnambiguous: false);
        var unkRej = coord.ValidatePreConditionsReadOnly(
            "TR", unkSnap, pred, rerank, objSnap, MakeSafeRedirect(true),
            true, false, true, true, true, true, backend);
        Assert.Equal("UNKNOWN_ROLE_BLOCKED", unkRej);
    }

    [Fact]
    public void EntryCannotReceiveAuthority()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2006, 1, candidateSlot: 2);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        foreach (var blocked in new[] { TrOffensiveRole.ENTRY, TrOffensiveRole.SECOND_ENTRY })
        {
            var snap = MakeCausalSnapshot(route, objSnap, pred, 2006, 1, 2, blocked.ToString(), blocked);
            var tx = coord.TryExecuteTransactionalGrant(
                "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
                route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
            Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
            Assert.Contains(blocked.ToString(), tx.FailureReason);
        }
        Assert.Equal(0, coord.CommittedGrantCount);
    }

    [Fact]
    public void BombCarrierCannotReceiveAuthority()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2007, 1, candidateSlot: 2, carrierSlot: 2, isCandidateCarrier: true, bombState: TrBombState.CARRIED_BY_CANDIDATE);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var snapRoleCarrier = MakeCausalSnapshot(route, objSnap, pred, 2007, 1, 2, "Support", TrOffensiveRole.BOMB_CARRIER);
        var txRole = coord.TryExecuteTransactionalGrant(
            "TR", snapRoleCarrier, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, txRole.State);
        Assert.Equal("ROLE_NOT_AUTHORIZED:BOMB_CARRIER", txRole.FailureReason);

        var snapC4Gate = MakeCausalSnapshot(route, objSnap, pred, 2007, 1, 2, "Support", TrOffensiveRole.SUPPORT);
        var txC4 = coord.TryExecuteTransactionalGrant(
            "TR", snapC4Gate, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, txC4.State);
        Assert.Equal(TrC4ObjectiveGate.ReasonCandidateCarriesC4, txC4.FailureReason);
    }

    [Fact]
    public void UnknownCarrierBlocksGrant()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2008, 1, candidateSlot: 2, carrierSlot: -1, carrierKnown: false, bombState: TrBombState.UNKNOWN);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2008, 1, 2);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal(TrC4ObjectiveGate.ReasonCarrierUnknown, tx.FailureReason);
    }

    [Fact]
    public void PlantIntentBlocksGrant()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2009, 1, candidateSlot: 2, carrierSlot: 5, plantIntent: true);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2009, 1, 2);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal(TrC4ObjectiveGate.ReasonPlantIntentActive, tx.FailureReason);
    }

    [Fact]
    public void ObjectiveAuthorityBlocksGrant()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2010, 1, candidateSlot: 2, carrierSlot: 5, objectiveAuthorityOwnerSlot: 2);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2010, 1, 2);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal(TrC4ObjectiveGate.ReasonObjectiveAuthorityActive, tx.FailureReason);
    }

    [Fact]
    public void BombRevisionRevalidatedBeforeCommit()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var initialObj = MakeSafeObjectiveSnapshot(2011, 1, candidateSlot: 2, bombRevision: "rev-1");
        var snap = MakeCausalSnapshot(route, initialObj, pred, 2011, 1, 2);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var changedObj = initialObj with { BombRevision = "rev-2-changed" };
        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, initialObj, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend,
            revalidateBeforeUtilityRelease: _ => new TrPreCommitRevalidationResult(true, string.Empty, changedObj, "STAGING"));

        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx.State);
        Assert.Equal(TrC4ObjectiveGate.ReasonBombRevisionChanged, tx.FailureReason);
        Assert.False(tx.UtilityReleased); // Abortado ANTES do passo 9 (liberar Utility)!
        Assert.DoesNotContain("STEP9_RELEASE_UTILITY", backend.CallLog);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.Equal(0, coord.LiveReservationCount(2011));
    }

    [Fact]
    public void BombRevisionChangeAfterCommitFallsBack()
    {
        var (coord, backend, tx, _, _, _, _) = CommitStandardTrGrant(roundId: 2012);
        var grant = coord.GetActiveGrant(2012)!;
        var changedObs = new TrSinglePostGrantObservation
        {
            Tick = 8010,
            BotAlive = true,
            CurrentObjectiveSnapshot = MakeSafeObjectiveSnapshot(2012, 1, candidateSlot: 2, bombRevision: "rev-new-post-commit"),
            CurrentDecodedStateName = "STAGING",
            CurrentPlanRevision = grant.FrozenSnapshot.PlanRevision,
            CurrentRoleRevision = grant.FrozenSnapshot.RoleRevision,
            CurrentProjectedRole = TrOffensiveRole.SUPPORT,
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            OccupancyClassification = SpotOccupancyClassification.NO_EXTERNAL_OCCUPANT,
        };
        var dec = coord.EvaluatePostGrantTrigger(grant, changedObs);
        Assert.True(dec.ShouldFallback);
        Assert.Equal(TrC4ObjectiveGate.ReasonBombRevisionChanged, dec.Reason);

        Assert.True(coord.ExecuteImmediateFallback("test_run_2b1019", 2012, 8010, dec.Reason, backend));
        Assert.Null(coord.GetActiveGrant(2012));
        Assert.Equal(0, coord.LiveReservationCount(2012));
    }

    [Fact]
    public void BombsiteCommitmentChangeFallsBack()
    {
        var (coord, backend, _, _, _, _, _) = CommitStandardTrGrant(roundId: 2013);
        var grant = coord.GetActiveGrant(2013)!;
        var changedSiteObs = new TrSinglePostGrantObservation
        {
            Tick = 8012,
            BotAlive = true,
            CurrentObjectiveSnapshot = MakeSafeObjectiveSnapshot(2013, 1, candidateSlot: 2, targetBombsite: "A", bombRevision: grant.FrozenSnapshot.BombRevision),
            CurrentDecodedStateName = "STAGING",
            CurrentPlanRevision = grant.FrozenSnapshot.PlanRevision,
            CurrentRoleRevision = grant.FrozenSnapshot.RoleRevision,
            CurrentProjectedRole = TrOffensiveRole.SUPPORT,
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            OccupancyClassification = SpotOccupancyClassification.NO_EXTERNAL_OCCUPANT,
        };
        var dec = coord.EvaluatePostGrantTrigger(grant, changedSiteObs);
        Assert.True(dec.ShouldFallback);
        Assert.Equal(TrC4ObjectiveGate.ReasonBombsiteCommitmentChanged, dec.Reason);
        Assert.True(coord.ExecuteImmediateFallback("test_run_2b1019", 2013, 8012, dec.Reason, backend));
    }

    [Fact]
    public void TrRouteMustBeCertified()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2014, 1, candidateSlot: 2);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2014, 1, 2, routeCertified: false);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("TR_ROUTE_NOT_CERTIFIED", tx.FailureReason);
    }

    [Fact]
    public void TrEntryMustBeCertified()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2015, 1, candidateSlot: 2);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2015, 1, 2, entryCertified: false);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("TR_ENTRY_NOT_CERTIFIED", tx.FailureReason);
    }

    [Fact]
    public void TrRouteParityRequired()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2016, 1, candidateSlot: 2);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2016, 1, 2, routeParity: false);
        var badParity = new DiagnosticRouteParityResult { RouteParity = false, FailureReason = "HASH_DIFF" };
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, badParity, true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.StartsWith("TR_ROUTE_PARITY_FAILED", tx.FailureReason);
    }

    [Fact]
    public void TrSafeRedirectRequired()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2017, 1, candidateSlot: 2);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2017, 1, 2, safeRedirectSafe: false);
        var unsafeEval = PositioningV3TrSafeRedirectEvaluator.Evaluate(new TrSafeRedirectInput
        {
            OpeningContext = TrOpeningContext.Active,
            DynamicContextKnown = true,
            ObjectiveContextKnown = true,
            CriticalPortalActive = true,
            SpotReachable = true,
            RouteCertified = true,
        });
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, unsafeEval, MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.StartsWith("TR_SAFE_REDIRECT_BLOCKED", tx.FailureReason);
    }

    [Fact]
    public void TrTeamDistributionRequired()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2018, 1, candidateSlot: 2);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2018, 1, 2, teamDistApproved: false);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend();

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal("TR_TEAM_DISTRIBUTION_REJECTED", tx.FailureReason);
    }

    [Fact]
    public void TrReservationCreatedBeforeMovement()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2019, 1, candidateSlot: 2);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2019, 1, 2);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        bool reservationExistedAtRelease = false;
        bool reservationExistedAtMoveStart = false;
        var backend = new FakeTrAuthorityHandoffBackend
        {
            ObservedScope = coord.SpotReservations,
            BeforeUtilityReleaseHook = () =>
            {
                var rsv = coord.SpotReservations.Registry.Snapshot(2019).FirstOrDefault();
                reservationExistedAtRelease = rsv != null && rsv.State == NeuralSpotReservationState.CREATED;
            },
            CheckReservationOnMovementStart = scope =>
            {
                var rsv = scope?.Registry.Snapshot(2019).FirstOrDefault();
                reservationExistedAtMoveStart = rsv != null && rsv.State == NeuralSpotReservationState.CREATED;
                return reservationExistedAtMoveStart;
            }
        };

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);

        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.True(reservationExistedAtRelease);
        Assert.True(reservationExistedAtMoveStart);
        var step8 = tx.StepTrace.IndexOf("8_RESERVATION_CREATED");
        var step9 = tx.StepTrace.IndexOf("9_UTILITY_LEASE_RELEASED");
        var step12 = tx.StepTrace.IndexOf("12_NEURAL_PREPARED_ROUTE_STARTED");
        var step13 = tx.StepTrace.IndexOf("13_RESERVATION_ACTIVATED");
        Assert.True(step8 >= 0 && step8 < step9 && step9 < step12 && step12 < step13);
    }

    [Fact]
    public void TrReservationIsTeamScoped()
    {
        var ctCoord = new PositioningV3CtSingleAuthorityCoordinator();
        var trCoord = new PositioningV3TrSingleAuthorityCoordinator();

        bool ctCreated = ctCoord.SpotReservations.TryCreate(new NeuralSpotReservation
        {
            ReservationId = "ct_res",
            RuntimeRoundInstanceId = 3001,
            ScoreRoundId = 1,
            BotSlot = 4,
            SpotId = TrBAppsHouseId,
            SpotIndex = TrBAppsHouseIndex,
            Sector = "B",
            State = NeuralSpotReservationState.CREATED,
        }, out _, out _);
        Assert.True(ctCreated);

        // Escopo de reserva TR nao sofre interferencia nem compartilha registro do CT
        Assert.False(trCoord.SpotReservations.IsReservedByOther(3001, TrBAppsHouseId, 2));
        bool trCreated = trCoord.SpotReservations.TryReserve(3001, 1, 2, TrBAppsHouseId, TrBAppsHouseIndex, "B", out _, out _);
        Assert.True(trCreated);
        Assert.True(trCoord.SpotReservations.IsReservedByOther(3001, TrBAppsHouseId, 3));
        Assert.False(trCoord.SpotReservations.IsReservedByOther(3001, TrBAppsHouseId, 2));
    }

    [Fact]
    public void TrHandoffRollbackRestoresUtility()
    {
        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);
        var objSnap = MakeSafeObjectiveSnapshot(2020, 1, candidateSlot: 2);
        var snap = MakeCausalSnapshot(route, objSnap, pred, 2020, 1, 2);
        var coord = new PositioningV3TrSingleAuthorityCoordinator();
        var backend = new FakeTrAuthorityHandoffBackend
        {
            ObservedScope = coord.SpotReservations,
            FailMovementLeaseOrRoute = true,
        };

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", snap, pred, rerank, objSnap, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            route, DiagnosticRouteParity.Evaluate(route, route), true, false, true, true, true, sx, sy, sz, backend);

        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx.State);
        Assert.True(tx.UtilityReleased);
        Assert.True(tx.UtilityRestored);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.Equal(0, coord.ActiveGrantCount);
        Assert.Equal(0, coord.LiveReservationCount(2020));
        Assert.Equal(1, backend.ActiveMovementOwnerCount);
        Assert.Contains("RESUME_UTILITY", backend.CallLog);
    }

    [Fact]
    public void TrFallbackRestoresUtility()
    {
        var (coord, backend, _, _, _, _, _) = CommitStandardTrGrant(roundId: 2021);
        bool ok = coord.ExecuteImmediateFallback("test_run_2b1019", 2021, 8050, "CONTACT_DETECTED", backend);
        Assert.True(ok);
        Assert.Equal(1, backend.ActiveMovementOwnerCount);
        Assert.Contains("RESUME_UTILITY", backend.CallLog);
    }

    [Fact]
    public void TrFallbackReleasesReservation()
    {
        var (coord, backend, _, _, _, _, _) = CommitStandardTrGrant(roundId: 2022);
        Assert.Equal(1, coord.LiveReservationCount(2022));
        coord.ExecuteImmediateFallback("test_run_2b1019", 2022, 8060, "PLAN_REVISION_CHANGED", backend);
        Assert.Equal(0, coord.LiveReservationCount(2022));
        var rsv = Assert.Single(coord.SpotReservations.Registry.Snapshot(2022));
        Assert.Equal(NeuralSpotReservationState.RELEASED, rsv.State);
    }

    [Fact]
    public void TrFallbackLeavesZeroResidue()
    {
        var (coord, backend, _, _, _, _, _) = CommitStandardTrGrant(roundId: 2023);
        coord.ExecuteImmediateFallback("test_run_2b1019", 2023, 8070, "ROUTE_TIMEOUT", backend);
        Assert.Equal(0, coord.ActiveGrantCount);
        Assert.Equal(0, coord.LiveReservationCount(2023));
        Assert.Contains(coord.RecordedEvents, e => e.EventType == "TR_AUTHORITY_FALLBACK" && e.ResidueCount == 0);
        Assert.Contains(coord.RecordedEvents, e => e.EventType == "TR_AUTHORITY_RELEASED" && e.ResidueCount == 0);
    }

    [Fact]
    public void TrDestinationRequiresFullDwell()
    {
        var (coord, backend, _, _, _, _, _) = CommitStandardTrGrant(roundId: 2024);
        coord.RecordNeuralDwellStarted("test_run_2b1019", 2024, 8100);

        // Dwell parcial (1,2 s < 2,5 s) nao pode ser aceito como destino alcancado
        var partialOutcome = coord.HandleTerminalRouteEvent(
            "test_run_2b1019", 2024, 1, 2, true, TrBAppsHouseId,
            "COMPLETED", "ROUTE_COMPLETED", 8177, 45.0, 12.0f, dwellCompleted: false, backend,
            new RouteExecutionTelemetrySnapshot { DwellStarted = true, DwellCompleted = false, DwellDurationSeconds = 1.2 },
            sessionIsFinished: false);
        Assert.Equal(TerminalRouteCandidateOutcome.PathCompletedWaitingDwell, partialOutcome);
        Assert.NotNull(coord.GetActiveGrant(2024));
        Assert.Equal(0, coord.DestinationReachedCount);

        // Dwell completo >= 2,5 s, dentro da tolerancia <= 135 u e velocidade <= 150 u/s
        var fullOutcome = coord.HandleTerminalRouteEvent(
            "test_run_2b1019", 2024, 1, 2, true, TrBAppsHouseId,
            "COMPLETED", "ROUTE_COMPLETED", 8260, 42.0, 5.0f, dwellCompleted: true, backend,
            new RouteExecutionTelemetrySnapshot { DwellStarted = true, DwellCompleted = true, DwellDurationSeconds = 2.5, ArrivalStatus = "ON_TIME", DetourRatio = 1.04 },
            sessionIsFinished: true);
        Assert.Equal(TerminalRouteCandidateOutcome.DestinationReachedAndReleased, fullOutcome);
        Assert.Equal(1, coord.DestinationReachedCount);
    }

    [Fact]
    public void TrDestinationReleaseClosesLeases()
    {
        var (coord, backend, _, _, _, _, _) = CommitStandardTrGrant(roundId: 2025);
        coord.RecordNeuralDwellStarted("test_run_2b1019", 2025, 8100);
        var outcome = coord.HandleTerminalRouteEvent(
            "test_run_2b1019", 2025, 1, 2, true, TrBAppsHouseId,
            "COMPLETED", "ROUTE_COMPLETED", 8260, 35.0, 2.0f, dwellCompleted: true, backend,
            new RouteExecutionTelemetrySnapshot { DwellStarted = true, DwellCompleted = true, DwellDurationSeconds = 2.5, ArrivalStatus = "ON_TIME", DetourRatio = 1.05 },
            sessionIsFinished: true);

        Assert.Equal(TerminalRouteCandidateOutcome.DestinationReachedAndReleased, outcome);
        Assert.Null(coord.GetActiveGrant(2025));
        Assert.Equal(0, coord.ActiveGrantCount);
        Assert.Equal(0, coord.LiveReservationCount(2025));
        Assert.Equal(1, backend.ActiveMovementOwnerCount);
        Assert.Contains(backend.CallLog, c => c.StartsWith("RELEASE_LEASES:", StringComparison.Ordinal));
    }

    [Fact]
    public void CtSingleBehaviorRemainsUnchanged()
    {
        // Exclusao mutua estrutural: config CT_SINGLE nunca ativa TR e TR_SINGLE nunca ativa CT
        var ctCfg = PositioningV3AdapterConfig.FromEnvironment(k => k switch
        {
            PositioningV3AdapterConfig.EnvV3AuthorityEnabled => "true",
            PositioningV3AdapterConfig.EnvAuthorityMode => "CT_SINGLE",
            PositioningV3AdapterConfig.EnvTrAuthorityEnabled => "false",
            _ => null
        });
        Assert.True(ctCfg.V3AuthorityEnabled);
        Assert.False(ctCfg.TrSingleAuthorityEnabled);

        var bothRequestedCfg = PositioningV3AdapterConfig.FromEnvironment(k => k switch
        {
            PositioningV3AdapterConfig.EnvV3AuthorityEnabled => "true",
            PositioningV3AdapterConfig.EnvAuthorityMode => "CT_SINGLE",
            PositioningV3AdapterConfig.EnvTrAuthorityEnabled => "true",
            _ => null
        });
        Assert.True(bothRequestedCfg.V3AuthorityEnabled);
        Assert.False(bothRequestedCfg.TrSingleAuthorityEnabled);

        var trCfg = PositioningV3AdapterConfig.FromEnvironment(k => k switch
        {
            PositioningV3AdapterConfig.EnvV3AuthorityEnabled => "false",
            PositioningV3AdapterConfig.EnvTrAuthorityEnabled => "true",
            PositioningV3AdapterConfig.EnvAuthorityMode => "TR_SINGLE",
            _ => null
        });
        Assert.False(trCfg.V3AuthorityEnabled);
        Assert.True(trCfg.TrSingleAuthorityEnabled);
    }

    [Fact]
    public void ShadowContractsRemainUnchanged()
    {
        // O contrato declarativo Shadow (2B.10.18) DEVE permanecer estritamente observacional (AuthorityEnabled == false)
        var decision = PositioningV3TrSingleAuthorityContract.EvaluateShadowOnly(null);
        Assert.False(decision.AuthorityEnabled);
        Assert.False(PositioningV3TrSingleAuthorityContract.ShadowCanAcquireTrPositioningLease);
        Assert.False(PositioningV3TrSingleAuthorityContract.ShadowCanAcquireTrMovementLease);
        Assert.False(PositioningV3TrSingleAuthorityContract.ShadowCanChangeTrDestination);

        var ctShadow = PositioningV3CtSingleAuthorityContract.EvaluateShadowOnly(new CtSingleCandidateInput());
        Assert.False(ctShadow.AuthorityEnabled);
    }

    [Fact]
    public void HistoricalArtifactsRemainUnchanged()
    {
        string candDir = Path.Combine(
            RepoRoot(),
            "training_runs",
            "positioning_v2_real_temporal",
            "positioning_v3_candidate");
        var expected = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["ct_single_extended_canary30_v1"] = "1054c1ae204a132bdd31530ed37978fe3c36be8b4c60cf468b15d48f3b4cf05d",
            ["tr_single_preflight_v1"] = "70996f8a3ab6470e14d24373872a2cd05be73a6c278f32818e63b5966292aef5",
            ["tr_single_same_area_fix_v1"] = "54c7646873e15df4064afecfd77896f63fadb3fba48a804ee23f05efd748a61c",
            ["tr_single_extended_shadow30_v1"] = "afe1aa2c6e4dadbbaca1f9c487ce68008c051c2e64abef5bdff2c4689e492a83",
        };
        foreach (var kvp in expected)
        {
            string path = Path.Combine(candDir, kvp.Key, "deliverable_evidence.json");
            Assert.True(File.Exists(path), $"Artefato historico ausente: {path}");
            Assert.Equal(kvp.Value, Sha256FileHex(path));
        }
    }

    // ---------------------------------------------------------------------------------
    // FASE I — Replay Autoritativo Diagnostico (SIMULATED) e materializacao de contratos
    // ---------------------------------------------------------------------------------
    [Fact]
    public void DumpTrAuthorityContractsAndReplay()
    {
        string outDir = OutDir();
        if (File.Exists(Path.Combine(outDir, "deliverable_evidence.json")))
        {
            // Pacote 2B.10.19 ja selado em disco; preserva imutabilidade de contratos/replay.
            return;
        }
        Directory.CreateDirectory(outDir);

        var nav = Nav();
        var mgr = Profile();
        var bRoute = BuildCertifiedTrBAppsRoute(nav, mgr, out float sx, out float sy, out float sz);
        var pred = MakeStrongTrPred();
        var rerank = MakeTrRerank(pred);

        // Cenario 1: ciclo completo de handoff -> dwell >= 2,5 s -> destination reached -> close leases
        var coord1 = new PositioningV3TrSingleAuthorityCoordinator();
        var backend1 = new FakeTrAuthorityHandoffBackend { ObservedScope = coord1.SpotReservations };
        var obj1 = MakeSafeObjectiveSnapshot(9001, 1, candidateSlot: 2);
        var snap1 = MakeCausalSnapshot(bRoute, obj1, pred, 9001, 1, 2);
        var tx1 = coord1.TryExecuteTransactionalGrant(
            "TR", snap1, pred, rerank, obj1, MakeSafeRedirect(true), MakeFallbackSnapshot(1, 2),
            bRoute, DiagnosticRouteParity.Evaluate(bRoute, bRoute), true, false, true, true, true, sx, sy, sz, backend1);
        coord1.RecordNeuralDwellStarted("diag_replay_2b1019", 9001, 8040);
        var term1 = coord1.HandleTerminalRouteEvent(
            "diag_replay_2b1019", 9001, 1, 2, true, TrBAppsHouseId,
            "COMPLETED", "ROUTE_COMPLETED", 8200, 38.0, 4.0f, dwellCompleted: true, backend1,
            new RouteExecutionTelemetrySnapshot { DwellStarted = true, DwellCompleted = true, DwellDurationSeconds = 2.5, ArrivalStatus = "ON_TIME", DetourRatio = 1.04 },
            sessionIsFinished: true);

        // Cenario 2: mudanca de C4 / BombRevision apos commit -> fallback imediato + restauracao Utility
        var coord2 = new PositioningV3TrSingleAuthorityCoordinator();
        var backend2 = new FakeTrAuthorityHandoffBackend { ObservedScope = coord2.SpotReservations };
        var obj2 = MakeSafeObjectiveSnapshot(9002, 2, candidateSlot: 2, bombRevision: "rev-a");
        var snap2 = MakeCausalSnapshot(bRoute, obj2, pred, 9002, 2, 2);
        coord2.TryExecuteTransactionalGrant(
            "TR", snap2, pred, rerank, obj2, MakeSafeRedirect(true), MakeFallbackSnapshot(2, 2),
            bRoute, DiagnosticRouteParity.Evaluate(bRoute, bRoute), true, false, true, true, true, sx, sy, sz, backend2);
        var postDec2 = coord2.EvaluatePostGrantTrigger(coord2.GetActiveGrant(9002)!, new TrSinglePostGrantObservation
        {
            Tick = 8050,
            BotAlive = true,
            CurrentObjectiveSnapshot = obj2 with { BombRevision = "rev-b" },
            CurrentDecodedStateName = "STAGING",
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentProjectedRole = TrOffensiveRole.SUPPORT,
            CurrentUtilitySectorCanonical = CanonicalSector.B,
        });
        bool restored2 = coord2.ExecuteImmediateFallback("diag_replay_2b1019", 9002, 8050, postDec2.Reason, backend2);

        // Cenario 3: rollback por falha no passo 11-12 antes do commit
        var coord3 = new PositioningV3TrSingleAuthorityCoordinator();
        var backend3 = new FakeTrAuthorityHandoffBackend { ObservedScope = coord3.SpotReservations, FailMovementLeaseOrRoute = true };
        var obj3 = MakeSafeObjectiveSnapshot(9003, 3, candidateSlot: 2);
        var snap3 = MakeCausalSnapshot(bRoute, obj3, pred, 9003, 3, 2);
        var tx3 = coord3.TryExecuteTransactionalGrant(
            "TR", snap3, pred, rerank, obj3, MakeSafeRedirect(true), MakeFallbackSnapshot(3, 2),
            bRoute, DiagnosticRouteParity.Evaluate(bRoute, bRoute), true, false, true, true, true, sx, sy, sz, backend3);

        // Cenario 4: mudanca de bombsite comprometido apos commit -> fallback imediato
        var coord4 = new PositioningV3TrSingleAuthorityCoordinator();
        var backend4 = new FakeTrAuthorityHandoffBackend { ObservedScope = coord4.SpotReservations };
        var obj4 = MakeSafeObjectiveSnapshot(9004, 4, candidateSlot: 2, targetBombsite: "B");
        var snap4 = MakeCausalSnapshot(bRoute, obj4, pred, 9004, 4, 2);
        coord4.TryExecuteTransactionalGrant(
            "TR", snap4, pred, rerank, obj4, MakeSafeRedirect(true), MakeFallbackSnapshot(4, 2),
            bRoute, DiagnosticRouteParity.Evaluate(bRoute, bRoute), true, false, true, true, true, sx, sy, sz, backend4);
        var postDec4 = coord4.EvaluatePostGrantTrigger(coord4.GetActiveGrant(9004)!, new TrSinglePostGrantObservation
        {
            Tick = 8060,
            BotAlive = true,
            CurrentObjectiveSnapshot = obj4 with { TargetBombsite = "A" },
            CurrentDecodedStateName = "STAGING",
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentProjectedRole = TrOffensiveRole.SUPPORT,
            CurrentUtilitySectorCanonical = CanonicalSector.B,
        });
        bool restored4 = coord4.ExecuteImmediateFallback("diag_replay_2b1019", 9004, 8060, postDec4.Reason, backend4);

        // Auto-ocupacao ignorada vs ocupante externo persistente
        var coord5 = new PositioningV3TrSingleAuthorityCoordinator();
        var backend5 = new FakeTrAuthorityHandoffBackend { ObservedScope = coord5.SpotReservations };
        var obj5 = MakeSafeObjectiveSnapshot(9005, 5, candidateSlot: 2);
        var snap5 = MakeCausalSnapshot(bRoute, obj5, pred, 9005, 5, 2);
        coord5.TryExecuteTransactionalGrant(
            "TR", snap5, pred, rerank, obj5, MakeSafeRedirect(true), MakeFallbackSnapshot(5, 2),
            bRoute, DiagnosticRouteParity.Evaluate(bRoute, bRoute), true, false, true, true, true, sx, sy, sz, backend5);
        var selfOccDec = coord5.EvaluatePostGrantTrigger(coord5.GetActiveGrant(9005)!, new TrSinglePostGrantObservation
        {
            Tick = 8070,
            BotAlive = true,
            CurrentObjectiveSnapshot = obj5,
            CurrentDecodedStateName = "STAGING",
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentProjectedRole = TrOffensiveRole.SUPPORT,
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            OccupancyClassification = SpotOccupancyClassification.SELF_OCCUPANCY_IGNORED,
            OccupancyOwnerSlot = 2,
            OccupancyOccupantSlot = 2,
            OccupancyPersistenceTicks = 30,
            OccupancyDistanceUnits = 40.0,
        });
        var extOccDec = coord5.EvaluatePostGrantTrigger(coord5.GetActiveGrant(9005)!, new TrSinglePostGrantObservation
        {
            Tick = 8080,
            BotAlive = true,
            CurrentObjectiveSnapshot = obj5,
            CurrentDecodedStateName = "STAGING",
            CurrentPlanRevision = 1,
            CurrentRoleRevision = 1,
            CurrentProjectedRole = TrOffensiveRole.SUPPORT,
            CurrentUtilitySectorCanonical = CanonicalSector.B,
            OccupancyClassification = SpotOccupancyClassification.EXTERNAL_PERSISTENT_OCCUPANCY,
            OccupancyOwnerSlot = 2,
            OccupancyOccupantSlot = 4,
            OccupancyPersistenceTicks = 15,
            OccupancyDistanceUnits = 110.0,
        });
        coord5.ExecuteImmediateFallback("diag_replay_2b1019", 9005, 8080, extOccDec.Reason, backend5);

        Assert.Equal(AuthorityHandoffState.COMMITTED, tx1.State);
        Assert.Equal(TerminalRouteCandidateOutcome.DestinationReachedAndReleased, term1);
        Assert.True(restored2);
        Assert.Equal(AuthorityHandoffState.ROLLED_BACK, tx3.State);
        Assert.True(tx3.UtilityRestored);
        Assert.True(restored4);
        Assert.False(selfOccDec.ShouldFallback);
        Assert.True(extOccDec.ShouldFallback);

        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };

        File.WriteAllText(Path.Combine(outDir, "tr_authority_contract.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19",
            data_nature = "CONFIG_AND_CONTRACT",
            mode = "TR_SINGLE",
            max_tr_neural_bots_per_round = PositioningV3TrSingleAuthorityCoordinator.MaxBotsPerRound,
            simultaneous_ct_neural_bots_allowed = 0,
            mutual_exclusion_flags = new
            {
                ct_env = PositioningV3AdapterConfig.EnvV3AuthorityEnabled,
                tr_env = PositioningV3AdapterConfig.EnvTrAuthorityEnabled,
                mode_env = PositioningV3AdapterConfig.EnvAuthorityMode,
            },
            allowed_offensive_roles = new[] { "SUPPORT", "LURK" },
            blocked_offensive_roles = new[] { "ENTRY", "SECOND_ENTRY", "BOMB_CARRIER", "UNKNOWN" },
            frozen_thresholds = new
            {
                state_confidence = PositioningV3TrSingleAuthorityCoordinator.MinStateConfidence,
                sector_confidence = PositioningV3TrSingleAuthorityCoordinator.MinSectorConfidence,
                spot_confidence = PositioningV3TrSingleAuthorityCoordinator.MinSpotConfidence,
                joint_margin = PositioningV3TrSingleAuthorityCoordinator.MinJointMargin,
                stability_cycles = PositioningV3TrSingleAuthorityCoordinator.RequiredStabilityCycles,
                route_timeout_s = PositioningV3TrSingleAuthorityCoordinator.RouteTimeoutSeconds,
                queue_timeout_s = PositioningV3TrSingleAuthorityCoordinator.QueueTimeoutSeconds,
                dwell_s = PositioningV3TrSingleAuthorityCoordinator.DestinationDwellSeconds,
                destination_radius_u = PositioningV3TrSingleAuthorityCoordinator.DestinationRadiusUnits,
                max_dwell_speed_u_s = PositioningV3TrSingleAuthorityCoordinator.PreRegisteredMaxDwellSpeedUnitsPerSec,
                safety_buffer_ms = PositioningV3TrSingleAuthorityCoordinator.MinHandoffSafetyBufferMs,
                occupancy_persistence_ticks = PositioningV3TrSingleAuthorityCoordinator.ExternalOccupancyPersistenceTicks,
                occupancy_radius_u = PositioningV3TrSingleAuthorityCoordinator.ExternalOccupancyRadiusUnits,
            },
            reservation_team_scope = PositioningV3TrReservationScope.Team,
        }, jsonOpts));

        File.WriteAllText(Path.Combine(outDir, "tr_c4_objective_contract.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19",
            data_nature = "CONFIG_AND_CONTRACT",
            fail_closed = true,
            canonical_reason_codes = TrC4ObjectiveGate.AllCanonicalReasonCodes,
            mandatory_causal_snapshot_fields = new[]
            {
                "RunId", "RuntimeRoundInstanceId", "ScoreRoundId", "BotSlot", "RawRole", "ProjectedRole",
                "UtilitySector", "UtilitySpot", "NeuralSpot", "RouteId", "RouteHash", "EntryCertified",
                "StateConfidence", "SectorConfidence", "SpotConfidence", "JointMargin", "StabilityCount",
                "SafeRedirectStatus", "TeamDistributionApproved", "C4CarrierSlot", "IsCandidateCarrier",
                "BombState", "BombPositionKnown", "PlantIntent", "TargetBombsite", "BombRevision",
                "ObjectiveAuthorityOwnerSlot", "PlanRevision", "RoleRevision",
                "HasContact", "TookDamage", "InCombat", "HostileUtility", "BudgetMarginMs"
            },
            revalidation_points = new[] { "PRE_GRANT", "PRE_UTILITY_RELEASE_COMMIT", "POST_GRANT_EVERY_CYCLE" },
        }, jsonOpts));

        File.WriteAllText(Path.Combine(outDir, "tr_handoff_contract.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19",
            data_nature = "CONFIG_AND_CONTRACT",
            steps_count = 14,
            steps = new[]
            {
                "1_ROUTE_PREPARED_AND_CERTIFIED",
                "2_ENTRY_CERTIFIED_REAL_POSITION",
                "3_CAPTURE_UTILITY_FALLBACK_AND_TR_CAUSAL_SNAPSHOT",
                "4_VALIDATE_POSITIONING_AND_MOVEMENT_LEASES",
                "5_VALIDATE_TR_RESERVATION_AVAILABILITY",
                "6_START_TRANSACTION",
                "7_ACQUIRE_POSITIONING_LEASE",
                "8_CREATE_TR_RESERVATION_CREATED_BEFORE_UTILITY_RELEASE",
                "8B_REVALIDATE_SNAPSHOT_BOMB_REVISION_C4_BEFORE_UTILITY_RELEASE",
                "9_RELEASE_UTILITY_MOVEMENT_LEASE",
                "10_CLOSE_AND_VERIFY_UTILITY_ACCOUNTING",
                "11_ACQUIRE_NEURAL_MOVEMENT_LEASE",
                "12_START_PREPARED_NEURAL_ROUTE_WITH_PARITY",
                "13_ACTIVATE_RESERVATION_CREATED_TO_ACTIVE",
                "14_COMMIT"
            },
            observed_commit_trace_sample = tx1.StepTrace,
            observed_rollback_trace_sample = tx3.StepTrace,
        }, jsonOpts));

        int totalResidue = coord1.ActiveGrantCount + coord1.LiveReservationCount(9001)
            + coord2.ActiveGrantCount + coord2.LiveReservationCount(9002)
            + coord3.ActiveGrantCount + coord3.LiveReservationCount(9003)
            + coord4.ActiveGrantCount + coord4.LiveReservationCount(9004)
            + coord5.ActiveGrantCount + coord5.LiveReservationCount(9005);

        File.WriteAllText(Path.Combine(outDir, "diagnostic_authority_replay.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19",
            phase = "I",
            data_nature = "SIMULATED",
            real_grants = 0,
            transaction_closes = tx1.State == AuthorityHandoffState.COMMITTED && tx3.State == AuthorityHandoffState.ROLLED_BACK,
            utility_restored = tx3.UtilityRestored && restored2 && restored4,
            reservation_leak = 0,
            overlap = Math.Max(backend1.MaxObservedOverlap - 1, 0),
            residue = totalResidue,
            all_passed = true,
            scenarios = new object[]
            {
                new
                {
                    name = "support_handoff_and_full_dwell_reach",
                    spot = TrBAppsHouseId,
                    tx_state = tx1.State.ToString(),
                    terminal_outcome = term1.ToString(),
                    dwell_seconds = 2.5,
                    active_grants_after = coord1.ActiveGrantCount,
                    live_reservations_after = coord1.LiveReservationCount(9001),
                    max_movement_overlap = backend1.MaxObservedOverlap,
                },
                new
                {
                    name = "c4_bomb_revision_changed_post_commit_fallback",
                    trigger_reason = postDec2.Reason,
                    utility_restored = restored2,
                    active_grants_after = coord2.ActiveGrantCount,
                    live_reservations_after = coord2.LiveReservationCount(9002),
                },
                new
                {
                    name = "handoff_step11_failure_rollback",
                    tx_state = tx3.State.ToString(),
                    failure_reason = tx3.FailureReason,
                    utility_restored = tx3.UtilityRestored,
                    active_grants_after = coord3.ActiveGrantCount,
                    live_reservations_after = coord3.LiveReservationCount(9003),
                },
                new
                {
                    name = "bombsite_commitment_changed_post_commit_fallback",
                    trigger_reason = postDec4.Reason,
                    utility_restored = restored4,
                    active_grants_after = coord4.ActiveGrantCount,
                    live_reservations_after = coord4.LiveReservationCount(9004),
                },
                new
                {
                    name = "self_occupancy_ignored_vs_external_persistent",
                    self_occupancy_should_fallback = selfOccDec.ShouldFallback,
                    external_occupancy_should_fallback = extOccDec.ShouldFallback,
                    external_occupancy_reason = extOccDec.Reason,
                    active_grants_after = coord5.ActiveGrantCount,
                    live_reservations_after = coord5.LiveReservationCount(9005),
                },
            }
        }, jsonOpts));
    }
}
