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
/// MACROFASE 2B.10.19.1 — FASES D + E:
/// 18 testes [Fact] obrigatorios (telemetria finita, tolerancia a falha de logger, processamento
/// integral do lote) + replay diagnostico deterministico (7 cenarios, zero grant/lease real).
/// </summary>
public sealed class PositioningV3TrTelemetryAndBatch2B1019_1Tests
{
    private const int TrBAppsHouseIndex = 38; // tr_b_apps_house_staging
    private const string TrBAppsHouseId = "tr_b_apps_house_staging";
    private const string TrBAppsMacroSector = "B";

    private sealed class FakeTrBatchBackend : IAuthorityHandoffBackend
    {
        public int AcquirePositioningLeaseCalls { get; private set; }
        public int AcquireNeuralMovementCalls { get; private set; }
        public int ReleaseUtilityCalls { get; private set; }
        public int ActiveMovementOwnerCount { get; private set; } = 1;
        public int MaxObservedOverlap { get; private set; } = 1;

        public bool HasActiveMovementOwnerConflict(int botSlot) => ActiveMovementOwnerCount > 1;

        public bool CanAcquireNeuralMovementLease(int roundId, int botSlot, out string reason)
        {
            reason = string.Empty;
            return true;
        }

        public bool AcquirePositioningLease(
            string runId, long runtimeRoundId, int tick, int botSlot, string pseudo,
            string utilSector, string utilSpot, string neuralSector, string neuralSpot, out string leaseId)
        {
            AcquirePositioningLeaseCalls++;
            leaseId = $"sim_pos_r{runtimeRoundId}_s{botSlot}_{tick}";
            return true;
        }

        public bool ReleaseUtilityRouteAndLease(
            int roundId, int botSlot, int tick, string reason,
            out int ticksWithoutOwner, out double msWithoutOwner)
        {
            ReleaseUtilityCalls++;
            ticksWithoutOwner = 0;
            msWithoutOwner = 0.0;
            ActiveMovementOwnerCount = Math.Max(0, ActiveMovementOwnerCount - 1);
            return true;
        }

        public bool VerifyUtilityAccountingClosed(int roundId, int botSlot) => ActiveMovementOwnerCount == 0;

        public bool AcquireNeuralMovementLeaseAndStartRoute(
            int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            routeId = neuralSpot;
            return false;
        }

        public bool AcquireNeuralMovementLeaseAndStartPreparedRoute(
            int roundId, int botSlot, string pseudo, PreparedNeuralRoute preparedRoute, int tick,
            out BoundNeuralSessionRoute? boundRoute, out string failureReason)
        {
            AcquireNeuralMovementCalls++;
            ActiveMovementOwnerCount++;
            MaxObservedOverlap = Math.Max(MaxObservedOverlap, ActiveMovementOwnerCount);
            boundRoute = BoundNeuralSessionRoute.FromPrepared(preparedRoute, $"r{roundId}_T_s{botSlot}_{tick}");
            failureReason = string.Empty;
            return true;
        }

        public bool ReleasePositioningAndNeuralMovementLease(
            string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            ActiveMovementOwnerCount = 0;
            return true;
        }

        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            ActiveMovementOwnerCount = 1;
            reason = "UTILITY_ROUTE_RESUMED";
            return true;
        }

        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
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
        "tr_single_authority_telemetry_fix_v1");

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

    private static string TempJsonlPath(string tag) =>
        Path.Combine(Path.GetTempPath(), $"csbot_2b1019_1_{tag}_{Guid.NewGuid():N}.jsonl");

    private static PositioningV3ShadowPrediction MakeStrongTrPred(
        int favoredSpotIdx = TrBAppsHouseIndex,
        float stateConfidenceLogit = 10f)
    {
        var stL = Enumerable.Repeat(-2f, 7).ToArray();
        stL[2] = stateConfidenceLogit; // STAGING
        var secL = Enumerable.Repeat(-1f, 5).ToArray();
        secL[1] = 6f; // B
        var spL = Enumerable.Repeat(-2f, 53).ToArray();
        spL[favoredSpotIdx] = 12f;
        return PositioningTransformerV3Service.DecodeRowForTest(
            stL, secL, spL, spL,
            PositioningTransformerV3Service.BuildTeamSideMask(1),
            Enumerable.Repeat(true, 53).ToArray(),
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);
    }

    private static PlanPreservingRerankReport MakeTrRerank(PositioningV3ShadowPrediction pred)
    {
        var compat = Enumerable.Repeat(true, 53).ToArray();
        var occ = new bool[53];
        var cert = Enumerable.Repeat(true, 53).ToArray();
        var reach = Enumerable.Repeat(true, 53).ToArray();
        return PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "TR",
            UtilitySector = TrBAppsMacroSector,
            PlanResolvedSector = TrBAppsMacroSector,
            PlanNamespaceResolved = true,
            RoleCompatibleBySpot = compat,
            SpotOccupiedBySpot = occ,
            RouteCertifiedBySpot = cert,
            SpotReachableBySpot = reach,
        });
    }

    private static PreparedNeuralRoute BuildCertifiedRoute(NavMeshGraph nav, MapProfileManager mgr, out float sx, out float sy, out float sz)
    {
        var spot = mgr.GetSpotById(TrBAppsHouseId)!;
        sx = -842.42f;
        sy = 553.33f;
        sz = -82.25f;
        bool built = PreparedNeuralRouteBuilder.TryBuildTrCandidateRoute(
            spot.Id, spot.Sector, sx, sy, sz, spot.X, spot.Y, spot.Z,
            nav, out var route, out TrRouteBuildDiagnostics diag);
        Assert.True(built, diag.RouteBuildReason);
        Assert.NotNull(route);
        return route!;
    }

    private static TrObjectiveContextSnapshot MakeSafeObjective(
        long roundId = 1001,
        int candidateSlot = 2,
        bool isCarrier = false,
        TrBombState bombState = TrBombState.CARRIED_BY_TEAMMATE,
        bool plantIntent = false) => new()
        {
            RuntimeRoundInstanceId = roundId,
            ScoreRoundId = 1,
            SnapshotTick = 8000,
            CandidateSlot = candidateSlot,
            C4CarrierSlot = isCarrier ? candidateSlot : 5,
            CarrierIdentityKnown = true,
            IsCandidateCarrier = isCarrier,
            BombState = bombState,
            BombPositionKnown = true,
            BombPosX = -500f,
            BombPosY = 550f,
            BombPosZ = -80f,
            PlantIntent = plantIntent,
            TargetBombsite = "B",
            TargetBombsiteKnown = true,
            BombRevision = "rev-1",
            ObjectiveAuthorityOwnerSlot = -1,
            UnknownFields = Array.Empty<string>(),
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

    private static TrCandidateBatchItem MakeBatchCandidate(
        int botSlot,
        PreparedNeuralRoute? preparedRoute,
        long roundId = 1001,
        double? budgetMarginMs = 4500.0,
        string? budgetMarginStatus = null,
        TrOffensiveRole role = TrOffensiveRole.SUPPORT,
        bool roleCompatible = true,
        bool spotReachable = true,
        bool routeCertified = true,
        bool entryCertified = true,
        bool routeParity = true,
        bool safeRedirect = true,
        TrObjectiveContextSnapshot? objOverride = null,
        float jointBoost = 12f)
    {
        var pred = MakeStrongTrPred(stateConfidenceLogit: jointBoost);
        var rerank = MakeTrRerank(pred);
        var obj = objOverride ?? MakeSafeObjective(roundId, botSlot);
        bool hasRoute = preparedRoute != null;
        var (normBudget, autoStatus) = FiniteTelemetryNumber.NormalizeBudgetMargin(budgetMarginMs, hasRoute);
        string status = budgetMarginStatus ?? autoStatus;

        var snap = new TrCausalPreHandoffSnapshot
        {
            RunId = "test_2b1019_1",
            RuntimeRoundInstanceId = roundId,
            ScoreRoundId = 1,
            SnapshotTick = 8200,
            Team = "TR",
            BotSlot = botSlot,
            PlayerPseudonym = $"bot_t_{botSlot}",
            RawRole = role.ToString(),
            ProjectedRole = role,
            RoleUnambiguous = true,
            UtilitySector = TrBAppsMacroSector,
            UtilitySectorRaw = "Apartamentos B",
            UtilitySectorCanonical = CanonicalSector.B,
            UtilitySpot = TrBAppsHouseId,
            NeuralSpot = TrBAppsHouseId,
            NeuralSpotIndex = TrBAppsHouseIndex,
            NeuralSector = TrBAppsMacroSector,
            NeuralSectorCanonical = CanonicalSector.B,
            RouteId = preparedRoute?.RouteId ?? string.Empty,
            RouteHash = preparedRoute?.WaypointSequenceSha256 ?? string.Empty,
            RouteVersion = preparedRoute?.RouteVersion ?? string.Empty,
            CandidateRouteSha256 = preparedRoute?.CandidateRouteSha256 ?? string.Empty,
            RouteCertified = hasRoute && routeCertified,
            EntryCertified = hasRoute && entryCertified,
            RouteParity = hasRoute && routeParity,
            StateConfidence = pred.DecodedStateConfidence,
            SectorConfidence = 0.90f,
            SpotConfidence = pred.DecodedSpotMaskedProbability,
            JointMargin = pred.JointScoreMargin,
            StabilityCount = 5,
            SafeRedirectStatus = safeRedirect ? TrSafeRedirectStatus.TR_OPENING_ACTIVE_AND_SAFE : TrSafeRedirectStatus.TR_OPENING_ACTIVE_BUT_UNSAFE,
            SafeRedirectSafe = safeRedirect,
            TeamDistributionApproved = true,
            C4CarrierSlot = obj.C4CarrierSlot,
            CarrierIdentityKnown = obj.CarrierIdentityKnown,
            IsCandidateCarrier = obj.IsCandidateCarrier,
            BombState = obj.BombState,
            BombPositionKnown = obj.BombPositionKnown,
            BombPosX = obj.BombPosX,
            BombPosY = obj.BombPosY,
            BombPosZ = obj.BombPosZ,
            PlantIntent = obj.PlantIntent,
            TargetBombsite = obj.TargetBombsite,
            TargetBombsiteKnown = obj.TargetBombsiteKnown,
            BombRevision = obj.BombRevision,
            ObjectiveAuthorityOwnerSlot = obj.ObjectiveAuthorityOwnerSlot,
            PlanRevision = 1,
            RoleRevision = 1,
            HasContact = false,
            TookDamage = false,
            InCombat = false,
            HostileUtility = false,
            BudgetMarginMs = normBudget,
            BudgetMarginStatus = status,
            ExpectedRouteDurationMs = hasRoute ? 4500.0 : 0.0,
            AvailableRouteTimeMs = 18000.0,
            RoundTimeRemainingMs = 24000.0,
            FreezeEndTick = 7800,
            TargetX = -810f,
            TargetY = 540f,
            TargetZ = -76f,
            InitialNavDistance = preparedRoute?.ExpectedDistance ?? -1.0,
            TotalWaypoints = preparedRoute?.Waypoints.Count ?? 0,
            UnknownFields = Array.Empty<string>(),
        };

        var fb = new UtilityFallbackSnapshot
        {
            UtilitySector = TrBAppsMacroSector,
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
            Role = role.ToString(),
            ScoreRoundId = 1,
            LeaseOwner = $"slot_{botSlot}",
            FallbackStrategy = "RESUME_OR_REPLAN",
        };

        var parityRes = hasRoute && routeParity
            ? DiagnosticRouteParity.Evaluate(preparedRoute!, preparedRoute!)
            : new DiagnosticRouteParityResult { RouteParity = false, FailureReason = "NO_ROUTE" };

        return new TrCandidateBatchItem
        {
            Snapshot = snap,
            V3Pred = pred,
            RerankReport = rerank,
            ObjectiveSnapshot = obj,
            SafeRedirect = MakeSafeRedirect(safeRedirect),
            FallbackSnapshot = fb,
            PreparedRoute = preparedRoute,
            RouteParity = parityRes,
            RoleCompatible = roleCompatible,
            SpotOccupied = false,
            SpotReachable = spotReachable,
            PlanStable = true,
            RoleStable = true,
            BotPosX = -842.42f,
            BotPosY = 553.33f,
            BotPosZ = -82.25f,
        };
    }

    private static string[] ReadNonEmptyLinesAndDelete(string path)
    {
        try
        {
            return File.Exists(path)
                ? File.ReadAllLines(path).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray()
                : Array.Empty<string>();
        }
        finally
        {
            try { if (File.Exists(path)) File.Delete(path); } catch { }
        }
    }

    // ---------------------------------------------------------------------------------
    // FASE D — 18 testes [Fact] obrigatorios
    // ---------------------------------------------------------------------------------

    [Fact]
    public void NegativeInfinityIsNeverSerialized()
    {
        Assert.Null(FiniteTelemetryNumber.NormalizeDouble(double.NegativeInfinity));
        string path = TempJsonlPath("neginf");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var badEv = new TrSingleAuthorityTelemetryEvent
        {
            EventType = "TR_AUTHORITY_REJECTED",
            RunId = "test_neginf",
            BotSlot = 6,
            BudgetMarginMs = double.NegativeInfinity,
        };
        bool enq = logger.TryEnqueue(badEv, out string? reason);
        logger.Dispose();

        Assert.False(enq);
        Assert.Contains("BudgetMarginMs", reason);
        string[] lines = ReadNonEmptyLinesAndDelete(path);
        Assert.Single(lines);
        Assert.DoesNotContain("-Infinity", lines[0]);
        Assert.DoesNotContain("Infinity", lines[0]);
        using var doc = JsonDocument.Parse(lines[0]);
        Assert.Equal("TR_TELEMETRY_SERIALIZATION_DIAGNOSTIC", doc.RootElement.GetProperty("event_type").GetString());
    }

    [Fact]
    public void PositiveInfinityIsNeverSerialized()
    {
        Assert.Null(FiniteTelemetryNumber.NormalizeDouble(double.PositiveInfinity));
        string path = TempJsonlPath("posinf");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var badEv = new TrSingleAuthorityTelemetryEvent
        {
            EventType = "TR_AUTHORITY_REJECTED",
            RunId = "test_posinf",
            BotSlot = 3,
            DetourRatio = double.PositiveInfinity,
        };
        bool enq = logger.TryEnqueue(badEv, out string? reason);
        logger.Dispose();

        Assert.False(enq);
        Assert.Contains("DetourRatio", reason);
        string[] lines = ReadNonEmptyLinesAndDelete(path);
        Assert.Single(lines);
        Assert.DoesNotContain("Infinity", lines[0]);
        using var doc = JsonDocument.Parse(lines[0]);
        Assert.Equal("TR_TELEMETRY_SERIALIZATION_DIAGNOSTIC", doc.RootElement.GetProperty("event_type").GetString());
    }

    [Fact]
    public void NaNIsNeverSerialized()
    {
        Assert.Null(FiniteTelemetryNumber.NormalizeDouble(double.NaN));
        Assert.Null(FiniteTelemetryNumber.NormalizeFloat(float.NaN));
        string path = TempJsonlPath("nan");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var badEv = new TrSingleAuthorityTelemetryEvent
        {
            EventType = "TR_AUTHORITY_REJECTED",
            RunId = "test_nan",
            BotSlot = 4,
            StateConfidence = float.NaN,
            ElapsedAuthorityMs = double.NaN,
        };
        bool enq = logger.TryEnqueue(badEv, out string? reason);
        logger.Dispose();

        Assert.False(enq);
        Assert.Contains("StateConfidence", reason);
        Assert.Contains("ElapsedAuthorityMs", reason);
        string[] lines = ReadNonEmptyLinesAndDelete(path);
        Assert.Single(lines);
        Assert.DoesNotContain("NaN", lines[0]);
    }

    [Fact]
    public void MissingPreparedRouteUsesNullBudgetMargin()
    {
        var cand = MakeBatchCandidate(botSlot: 6, preparedRoute: null, budgetMarginMs: double.NegativeInfinity);
        Assert.Null(cand.Snapshot.BudgetMarginMs);

        string path = TempJsonlPath("null_budget");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        bool emitted = coord.EmitCycleRejectionAudit(cand.Snapshot, "TR_ROUTE_NOT_CERTIFIED", 8200);
        logger.Dispose();

        Assert.True(emitted);
        Assert.Equal(0, logger.TelemetrySerializationRejected);
        string[] lines = ReadNonEmptyLinesAndDelete(path);
        Assert.Single(lines);
        using var doc = JsonDocument.Parse(lines[0]);
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("budget_margin_ms").ValueKind);
    }

    [Fact]
    public void MissingRouteCarriesRouteNotPreparedStatus()
    {
        var (val, status) = FiniteTelemetryNumber.NormalizeBudgetMargin(double.NegativeInfinity, hasPreparedRoute: false);
        Assert.Null(val);
        Assert.Equal(FiniteTelemetryNumber.StatusRouteNotPrepared, status);

        var cand = MakeBatchCandidate(botSlot: 6, preparedRoute: null);
        Assert.Equal("ROUTE_NOT_PREPARED", cand.Snapshot.BudgetMarginStatus);

        string path = TempJsonlPath("route_status");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        coord.EmitCycleRejectionAudit(cand.Snapshot, "TR_ROUTE_NOT_CERTIFIED", 8200);
        logger.Dispose();

        string[] lines = ReadNonEmptyLinesAndDelete(path);
        Assert.Single(lines);
        using var doc = JsonDocument.Parse(lines[0]);
        Assert.Equal("ROUTE_NOT_PREPARED", doc.RootElement.GetProperty("budget_margin_status").GetString());
        Assert.Equal(JsonValueKind.Null, doc.RootElement.GetProperty("budget_margin_ms").ValueKind);
    }

    [Fact]
    public void FiniteNegativeMarginIsPreserved()
    {
        var (val, status) = FiniteTelemetryNumber.NormalizeBudgetMargin(-342.75, hasPreparedRoute: true);
        Assert.NotNull(val);
        Assert.Equal(-342.75, val!.Value, 3);
        Assert.Equal(FiniteTelemetryNumber.StatusFinite, status);

        var route = BuildCertifiedRoute(Nav(), Profile(), out _, out _, out _);
        var cand = MakeBatchCandidate(botSlot: 7, preparedRoute: route, budgetMarginMs: -342.75);
        string path = TempJsonlPath("neg_finite");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        Assert.True(coord.EmitCycleRejectionAudit(cand.Snapshot, "POSITIONING_V3_TR_BUDGET_INSUFFICIENT", 8200));
        logger.Dispose();

        string[] lines = ReadNonEmptyLinesAndDelete(path);
        Assert.Single(lines);
        using var doc = JsonDocument.Parse(lines[0]);
        Assert.Equal(-342.75, doc.RootElement.GetProperty("budget_margin_ms").GetDouble(), 3);
        Assert.Equal("FINITE", doc.RootElement.GetProperty("budget_margin_status").GetString());
    }

    [Fact]
    public void TelemetryFailureDoesNotAbortCandidateBatch()
    {
        var route = BuildCertifiedRoute(Nav(), Profile(), out _, out _, out _);
        var cand1Rejected = MakeBatchCandidate(botSlot: 1, preparedRoute: null);
        var cand2Winner = MakeBatchCandidate(botSlot: 7, preparedRoute: route, budgetMarginMs: 4500.0);

        string path = TempJsonlPath("tel_fail_batch");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path)
        {
            SerializerOverride = ev =>
            {
                if (ev.BotSlot == 1 && ev.EventType == "TR_AUTHORITY_REJECTED")
                    throw new ArgumentException("INJECTED_FLOAT_SERIALIZATION_ERROR");
                return JsonSerializer.Serialize(ev, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                    WriteIndented = false
                });
            }
        };
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var backend = new FakeTrBatchBackend();

        var report = coord.ProcessCandidateBatch(
            "run_tel_fail", 2001, 1, 8200,
            new[] { cand1Rejected, cand2Winner },
            backend, roundEnded: false, globalContextUnsafe: false,
            winner => coord.TryExecuteTransactionalGrant(
                "TR", winner.Snapshot, winner.V3Pred, winner.RerankReport,
                winner.ObjectiveSnapshot, winner.SafeRedirect, winner.FallbackSnapshot,
                winner.PreparedRoute, winner.RouteParity, winner.RoleCompatible,
                winner.SpotOccupied, winner.SpotReachable, winner.PlanStable, winner.RoleStable,
                winner.BotPosX, winner.BotPosY, winner.BotPosZ, backend));

        logger.Dispose();
        string[] lines = ReadNonEmptyLinesAndDelete(path);

        Assert.True(report.BatchCompleted);
        Assert.Equal(2, report.CandidatesCollected);
        Assert.Equal(2, report.CandidatesEvaluated);
        Assert.Equal(1, report.CandidatesRejected);
        Assert.Equal(1, report.CandidatesRemainingAfterRejection);
        Assert.Equal(7, report.WinningCandidateSlot);
        Assert.Equal(1, report.TelemetryErrors);
        Assert.True(report.GrantAttempted);
        Assert.True(report.GrantCommitted);
        Assert.Equal(1, logger.TelemetrySerializationRejected);
        Assert.Contains(lines, l => l.Contains("TR_TELEMETRY_SERIALIZATION_DIAGNOSTIC"));
    }

    [Fact]
    public void FirstRejectedCandidateCannotHideLaterWinner()
    {
        var route = BuildCertifiedRoute(Nav(), Profile(), out _, out _, out _);
        var cand1 = MakeBatchCandidate(botSlot: 1, preparedRoute: null);
        var cand2 = MakeBatchCandidate(botSlot: 3, preparedRoute: route, role: TrOffensiveRole.ENTRY, roleCompatible: false);
        var cand3Winner = MakeBatchCandidate(botSlot: 8, preparedRoute: route, budgetMarginMs: 4200.0);

        string path = TempJsonlPath("later_winner");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var backend = new FakeTrBatchBackend();

        var report = coord.ProcessCandidateBatch(
            "run_later_win", 2002, 1, 8200,
            new[] { cand1, cand2, cand3Winner },
            backend, roundEnded: false, globalContextUnsafe: false,
            winner => coord.TryExecuteTransactionalGrant(
                "TR", winner.Snapshot, winner.V3Pred, winner.RerankReport,
                winner.ObjectiveSnapshot, winner.SafeRedirect, winner.FallbackSnapshot,
                winner.PreparedRoute, winner.RouteParity, winner.RoleCompatible,
                winner.SpotOccupied, winner.SpotReachable, winner.PlanStable, winner.RoleStable,
                winner.BotPosX, winner.BotPosY, winner.BotPosZ, backend));

        logger.Dispose();
        ReadNonEmptyLinesAndDelete(path);

        Assert.Equal(3, report.CandidatesCollected);
        Assert.Equal(3, report.CandidatesEvaluated);
        Assert.Equal(2, report.CandidatesRejected);
        Assert.Equal(1, report.CandidatesRemainingAfterRejection);
        Assert.Equal(8, report.WinningCandidateSlot);
        Assert.True(report.BatchCompleted);
        Assert.True(report.GrantCommitted);
    }

    [Fact]
    public void EveryCollectedCandidateIsEvaluated()
    {
        var route = BuildCertifiedRoute(Nav(), Profile(), out _, out _, out _);
        var items = new[]
        {
            MakeBatchCandidate(botSlot: 1, preparedRoute: null),
            MakeBatchCandidate(botSlot: 2, preparedRoute: route, role: TrOffensiveRole.BOMB_CARRIER, roleCompatible: false,
                objOverride: MakeSafeObjective(2003, 2, isCarrier: true, bombState: TrBombState.CARRIED_BY_CANDIDATE)),
            MakeBatchCandidate(botSlot: 4, preparedRoute: route, safeRedirect: false),
            MakeBatchCandidate(botSlot: 5, preparedRoute: route, budgetMarginMs: -150.0),
        };

        string path = TempJsonlPath("every_eval");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var backend = new FakeTrBatchBackend();

        var report = coord.ProcessCandidateBatch(
            "run_all_eval", 2003, 1, 8200,
            items, backend, roundEnded: false, globalContextUnsafe: false,
            _ => throw new InvalidOperationException("No winner expected"));

        logger.Dispose();
        string[] lines = ReadNonEmptyLinesAndDelete(path);

        Assert.Equal(items.Length, report.CandidatesCollected);
        Assert.Equal(items.Length, report.CandidatesEvaluated);
        Assert.Equal(items.Length, report.CandidatesRejected);
        Assert.Equal(0, report.CandidatesRemainingAfterRejection);
        Assert.Null(report.WinningCandidateSlot);
        Assert.True(report.BatchCompleted);
        Assert.False(report.GrantAttempted);
        Assert.Equal(4, lines.Count(l => l.Contains("\"TR_AUTHORITY_REJECTED\"")));
    }

    [Fact]
    public void BatchCompletionIsRecorded()
    {
        var items = new[] { MakeBatchCandidate(botSlot: 1, preparedRoute: null) };
        string path = TempJsonlPath("batch_summary");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var backend = new FakeTrBatchBackend();

        var report = coord.ProcessCandidateBatch(
            "run_summary", 2004, 1, 8200,
            items, backend, roundEnded: false, globalContextUnsafe: false,
            _ => throw new InvalidOperationException("No winner"));

        logger.Dispose();
        string[] lines = ReadNonEmptyLinesAndDelete(path);

        Assert.True(report.BatchCompleted);
        Assert.Equal(1, coord.CompletedBatchCount);
        string? summaryLine = lines.FirstOrDefault(l => l.Contains("\"TR_CANDIDATE_BATCH_SUMMARY\""));
        Assert.NotNull(summaryLine);
        using var doc = JsonDocument.Parse(summaryLine!);
        Assert.True(doc.RootElement.GetProperty("batch_completed").GetBoolean());
        Assert.Equal(1, doc.RootElement.GetProperty("candidates_collected").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("candidates_evaluated").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("candidates_rejected").GetInt32());
        Assert.Equal(0, doc.RootElement.GetProperty("candidates_remaining_after_rejection").GetInt32());
        Assert.False(doc.RootElement.GetProperty("grant_attempted").GetBoolean());
        Assert.False(doc.RootElement.GetProperty("grant_committed").GetBoolean());
    }

    [Fact]
    public void MinimalTelemetryDiagnosticIsSerializable()
    {
        var ev = new TrSingleAuthorityTelemetryEvent
        {
            EventType = "TR_AUTHORITY_REJECTED",
            RunId = "run_diag",
            RuntimeRoundInstanceId = 3001,
            ScoreRoundId = 3,
            BotSlot = 9,
            BudgetMarginMs = double.NegativeInfinity,
        };
        string json = PositioningV3TrSingleAuthorityLogger.SerializeMinimalDiagnostic(
            ev, "NON_FINITE_FIELDS:BudgetMarginMs", new[] { "BudgetMarginMs" }, 1);
        Assert.DoesNotContain("Infinity", json);
        Assert.DoesNotContain("NaN", json);
        using var doc = JsonDocument.Parse(json);
        Assert.Equal("TR_TELEMETRY_SERIALIZATION_DIAGNOSTIC", doc.RootElement.GetProperty("event_type").GetString());
        Assert.Equal(9, doc.RootElement.GetProperty("bot_slot").GetInt32());
        Assert.Equal(1, doc.RootElement.GetProperty("telemetry_serialization_rejected").GetInt64());
    }

    [Fact]
    public void SerializationErrorCounterIncrements()
    {
        string path = TempJsonlPath("err_counter");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);

        var e1 = new TrSingleAuthorityTelemetryEvent { EventType = "TR_AUTHORITY_REJECTED", BotSlot = 1, BudgetMarginMs = double.NegativeInfinity };
        var e2 = new TrSingleAuthorityTelemetryEvent { EventType = "TR_AUTHORITY_REJECTED", BotSlot = 2, DetourRatio = double.NaN };

        Assert.False(logger.TryEnqueue(e1, out _));
        Assert.Equal(1, logger.TelemetrySerializationRejected);
        Assert.False(logger.TryEnqueue(e2, out _));
        Assert.Equal(2, logger.TelemetrySerializationRejected);

        logger.Dispose();
        ReadNonEmptyLinesAndDelete(path);
    }

    [Fact]
    public void SerializationFailureCannotCreateGrant()
    {
        var route = BuildCertifiedRoute(Nav(), Profile(), out _, out _, out _);
        var winner = MakeBatchCandidate(botSlot: 2, preparedRoute: route, roundId: 2005);
        string path = TempJsonlPath("fail_no_grant");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path)
        {
            SerializerOverride = ev =>
            {
                if (ev.EventType == "TR_AUTHORITY_HANDOFF_STARTED")
                    throw new JsonException("INJECTED_HANDOFF_TELEMETRY_FAILURE");
                return JsonSerializer.Serialize(ev, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                    WriteIndented = false
                });
            }
        };
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var backend = new FakeTrBatchBackend();

        var report = coord.ProcessCandidateBatch(
            "run_fail_grant", 2005, 1, 8200,
            new[] { winner }, backend, roundEnded: false, globalContextUnsafe: false,
            w => coord.TryExecuteTransactionalGrant(
                "TR", w.Snapshot, w.V3Pred, w.RerankReport, w.ObjectiveSnapshot,
                w.SafeRedirect, w.FallbackSnapshot, w.PreparedRoute, w.RouteParity,
                w.RoleCompatible, w.SpotOccupied, w.SpotReachable, w.PlanStable, w.RoleStable,
                w.BotPosX, w.BotPosY, w.BotPosZ, backend));

        logger.Dispose();
        ReadNonEmptyLinesAndDelete(path);

        Assert.True(report.GrantAttempted);
        Assert.False(report.GrantCommitted);
        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, report.Transaction?.State);
        Assert.Equal("TELEMETRY_EVIDENCE_SERIALIZATION_FAILED", report.Transaction?.FailureReason);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.Equal(0, coord.ActiveGrantCount);
    }

    [Fact]
    public void SerializationFailureCannotAcquireLease()
    {
        var route = BuildCertifiedRoute(Nav(), Profile(), out _, out _, out _);
        var winner = MakeBatchCandidate(botSlot: 2, preparedRoute: route, roundId: 2006);
        string path = TempJsonlPath("fail_no_lease");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path)
        {
            SerializerOverride = ev =>
            {
                if (ev.EventType == "TR_AUTHORITY_HANDOFF_STARTED")
                    throw new ArgumentException("INJECTED_MANDATORY_EVIDENCE_FAILURE");
                return JsonSerializer.Serialize(ev, new JsonSerializerOptions
                {
                    PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                    WriteIndented = false
                });
            }
        };
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var backend = new FakeTrBatchBackend();

        var tx = coord.TryExecuteTransactionalGrant(
            "TR", winner.Snapshot, winner.V3Pred, winner.RerankReport, winner.ObjectiveSnapshot,
            winner.SafeRedirect, winner.FallbackSnapshot, winner.PreparedRoute, winner.RouteParity,
            winner.RoleCompatible, winner.SpotOccupied, winner.SpotReachable, winner.PlanStable, winner.RoleStable,
            winner.BotPosX, winner.BotPosY, winner.BotPosZ, backend);

        logger.Dispose();
        ReadNonEmptyLinesAndDelete(path);

        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal(0, backend.AcquirePositioningLeaseCalls);
        Assert.Equal(0, backend.ReleaseUtilityCalls);
        Assert.Equal(0, backend.AcquireNeuralMovementCalls);
        Assert.Equal(0, coord.LiveReservationCount(2006));
        Assert.Equal(1, backend.ActiveMovementOwnerCount);
    }

    [Fact]
    public void ValidLaterCandidateMayStillCommit()
    {
        var route = BuildCertifiedRoute(Nav(), Profile(), out _, out _, out _);
        var firstMissing = MakeBatchCandidate(botSlot: 1, preparedRoute: null, roundId: 2007);
        var secondEntry = MakeBatchCandidate(botSlot: 4, preparedRoute: route, roundId: 2007, role: TrOffensiveRole.ENTRY, roleCompatible: false);
        var thirdValid = MakeBatchCandidate(botSlot: 9, preparedRoute: route, roundId: 2007, budgetMarginMs: 4100.0);

        string path = TempJsonlPath("valid_later_commit");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var backend = new FakeTrBatchBackend();

        var report = coord.ProcessCandidateBatch(
            "run_later_commit", 2007, 1, 8200,
            new[] { firstMissing, secondEntry, thirdValid },
            backend, roundEnded: false, globalContextUnsafe: false,
            w => coord.TryExecuteTransactionalGrant(
                "TR", w.Snapshot, w.V3Pred, w.RerankReport, w.ObjectiveSnapshot,
                w.SafeRedirect, w.FallbackSnapshot, w.PreparedRoute, w.RouteParity,
                w.RoleCompatible, w.SpotOccupied, w.SpotReachable, w.PlanStable, w.RoleStable,
                w.BotPosX, w.BotPosY, w.BotPosZ, backend));

        logger.Dispose();
        string[] lines = ReadNonEmptyLinesAndDelete(path);

        Assert.True(report.BatchCompleted);
        Assert.True(report.GrantCommitted);
        Assert.Equal(9, report.WinningCandidateSlot);
        Assert.Equal(1, coord.CommittedGrantCount);
        Assert.NotNull(coord.GetActiveGrant(2007));
        Assert.Contains(lines, l => l.Contains("\"TR_AUTHORITY_GRANT_COMMITTED\""));
    }

    [Fact]
    public void TrC4AndObjectiveGatesRemainFailClosed()
    {
        var route = BuildCertifiedRoute(Nav(), Profile(), out _, out _, out _);
        var carrierCand = MakeBatchCandidate(botSlot: 3, preparedRoute: route, roundId: 2008,
            objOverride: MakeSafeObjective(2008, 3, isCarrier: true, bombState: TrBombState.CARRIED_BY_CANDIDATE));
        var plantCand = MakeBatchCandidate(botSlot: 6, preparedRoute: route, roundId: 2008,
            objOverride: MakeSafeObjective(2008, 6, isCarrier: false, plantIntent: true));

        string path = TempJsonlPath("c4_fail_closed");
        using var logger = new PositioningV3TrSingleAuthorityLogger(path);
        var coord = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var backend = new FakeTrBatchBackend();

        var report = coord.ProcessCandidateBatch(
            "run_c4_closed", 2008, 1, 8200,
            new[] { carrierCand, plantCand }, backend, roundEnded: false, globalContextUnsafe: false,
            _ => throw new InvalidOperationException("C4/plant candidates must be rejected"));

        logger.Dispose();
        string[] lines = ReadNonEmptyLinesAndDelete(path);

        Assert.Equal(2, report.CandidatesEvaluated);
        Assert.Equal(2, report.CandidatesRejected);
        Assert.Equal(0, report.CandidatesRemainingAfterRejection);
        Assert.False(report.GrantAttempted);
        Assert.False(report.GrantCommitted);
        Assert.Contains(lines, l => l.Contains(TrC4ObjectiveGate.ReasonCandidateCarriesC4));
        Assert.Contains(lines, l => l.Contains(TrC4ObjectiveGate.ReasonPlantIntentActive));
    }

    [Fact]
    public void CtSingleBehaviorRemainsUnchanged()
    {
        var ctCfg = PositioningV3AdapterConfig.FromEnvironment(k => k switch
        {
            PositioningV3AdapterConfig.EnvV3AuthorityEnabled => "true",
            PositioningV3AdapterConfig.EnvAuthorityMode => "CT_SINGLE",
            _ => null
        });
        Assert.True(ctCfg.V3AuthorityEnabled);
        Assert.False(ctCfg.TrSingleAuthorityEnabled);

        var ctDecision = PositioningV3CtSingleAuthorityContract.EvaluateShadowOnly(new CtSingleCandidateInput());
        Assert.False(ctDecision.AuthorityEnabled);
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
            ["tr_single_authority_v1"] = "64b58e1b66f6d19da94cceee76b953110bbc278e639dd878b01cffe4c2267f3a",
        };
        foreach (var kvp in expected)
        {
            string path = Path.Combine(candDir, kvp.Key, "deliverable_evidence.json");
            Assert.True(File.Exists(path), $"Artefato historico ausente: {path}");
            Assert.Equal(kvp.Value, Sha256FileHex(path));
        }
    }

    // ---------------------------------------------------------------------------------
    // FASE E — Replay Diagnostico Simulado (7 cenarios) e materializacao de contratos
    // ---------------------------------------------------------------------------------
    [Fact]
    public void DumpTelemetryAndBatchContractsAndReplay()
    {
        string outDir = OutDir();
        if (File.Exists(Path.Combine(outDir, "deliverable_evidence.json")))
        {
            return;
        }
        Directory.CreateDirectory(outDir);

        var nav = Nav();
        var mgr = Profile();
        var route = BuildCertifiedRoute(nav, mgr, out _, out _, out _);

        string jsonlPath = Path.Combine(outDir, "diagnostic_batch_replay_events.jsonl");
        if (File.Exists(jsonlPath)) File.Delete(jsonlPath);

        using var logger = new PositioningV3TrSingleAuthorityLogger(jsonlPath);

        // Cenario 1: Cand 1 sem rota preparada (ROUTE_NOT_PREPARED) -> Cand 2 SUPPORT valido com handoff simulado e release
        var c1 = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var b1 = new FakeTrBatchBackend();
        var r1 = c1.ProcessCandidateBatch(
            "diag_replay_2b1019_1", 9101, 1, 8100,
            new[]
            {
                MakeBatchCandidate(botSlot: 1, preparedRoute: null, roundId: 9101),
                MakeBatchCandidate(botSlot: 2, preparedRoute: route, roundId: 9101, budgetMarginMs: 4200.0),
            },
            b1, roundEnded: false, globalContextUnsafe: false,
            w => c1.TryExecuteTransactionalGrant(
                "TR", w.Snapshot, w.V3Pred, w.RerankReport, w.ObjectiveSnapshot,
                w.SafeRedirect, w.FallbackSnapshot, w.PreparedRoute, w.RouteParity,
                w.RoleCompatible, w.SpotOccupied, w.SpotReachable, w.PlanStable, w.RoleStable,
                w.BotPosX, w.BotPosY, w.BotPosZ, b1));
        c1.ExecuteImmediateFallback("diag_replay_2b1019_1", 9101, 8600, "SIMULATED_REPLAY_CLOSE", b1);

        // Cenario 2: Todos rejeitados
        var c2 = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var b2 = new FakeTrBatchBackend();
        var r2 = c2.ProcessCandidateBatch(
            "diag_replay_2b1019_1", 9102, 2, 8100,
            new[]
            {
                MakeBatchCandidate(botSlot: 1, preparedRoute: null, roundId: 9102),
                MakeBatchCandidate(botSlot: 3, preparedRoute: route, roundId: 9102, safeRedirect: false),
            },
            b2, roundEnded: false, globalContextUnsafe: false,
            _ => throw new InvalidOperationException("unexpected"));

        // Cenario 3: Winner no inicio
        var c3 = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var b3 = new FakeTrBatchBackend();
        var r3 = c3.ProcessCandidateBatch(
            "diag_replay_2b1019_1", 9103, 3, 8100,
            new[]
            {
                MakeBatchCandidate(botSlot: 2, preparedRoute: route, roundId: 9103, budgetMarginMs: 4100.0),
                MakeBatchCandidate(botSlot: 4, preparedRoute: null, roundId: 9103),
            },
            b3, roundEnded: false, globalContextUnsafe: false,
            w => c3.TryExecuteTransactionalGrant(
                "TR", w.Snapshot, w.V3Pred, w.RerankReport, w.ObjectiveSnapshot,
                w.SafeRedirect, w.FallbackSnapshot, w.PreparedRoute, w.RouteParity,
                w.RoleCompatible, w.SpotOccupied, w.SpotReachable, w.PlanStable, w.RoleStable,
                w.BotPosX, w.BotPosY, w.BotPosZ, b3));
        c3.ExecuteImmediateFallback("diag_replay_2b1019_1", 9103, 8500, "SIMULATED_REPLAY_CLOSE", b3);

        // Cenario 4: Winner no fim
        var c4 = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var b4 = new FakeTrBatchBackend();
        var r4 = c4.ProcessCandidateBatch(
            "diag_replay_2b1019_1", 9104, 4, 8100,
            new[]
            {
                MakeBatchCandidate(botSlot: 1, preparedRoute: null, roundId: 9104),
                MakeBatchCandidate(botSlot: 2, preparedRoute: route, roundId: 9104, role: TrOffensiveRole.ENTRY, roleCompatible: false),
                MakeBatchCandidate(botSlot: 6, preparedRoute: route, roundId: 9104, budgetMarginMs: 4300.0),
            },
            b4, roundEnded: false, globalContextUnsafe: false,
            w => c4.TryExecuteTransactionalGrant(
                "TR", w.Snapshot, w.V3Pred, w.RerankReport, w.ObjectiveSnapshot,
                w.SafeRedirect, w.FallbackSnapshot, w.PreparedRoute, w.RouteParity,
                w.RoleCompatible, w.SpotOccupied, w.SpotReachable, w.PlanStable, w.RoleStable,
                w.BotPosX, w.BotPosY, w.BotPosZ, b4));
        c4.ExecuteImmediateFallback("diag_replay_2b1019_1", 9104, 8500, "SIMULATED_REPLAY_CLOSE", b4);

        // Cenario 5: Erro de telemetria em rejeicao nao impede candidato posterior
        logger.SerializerOverride = ev =>
        {
            if (ev.RuntimeRoundInstanceId == 9105 && ev.BotSlot == 1 && ev.EventType == "TR_AUTHORITY_REJECTED")
                throw new ArgumentException("SIMULATED_SERIALIZATION_ERROR");
            return JsonSerializer.Serialize(ev, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
                WriteIndented = false
            });
        };
        var c5 = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var b5 = new FakeTrBatchBackend();
        var r5 = c5.ProcessCandidateBatch(
            "diag_replay_2b1019_1", 9105, 5, 8100,
            new[]
            {
                MakeBatchCandidate(botSlot: 1, preparedRoute: null, roundId: 9105),
                MakeBatchCandidate(botSlot: 7, preparedRoute: route, roundId: 9105, budgetMarginMs: 4000.0),
            },
            b5, roundEnded: false, globalContextUnsafe: false,
            w => c5.TryExecuteTransactionalGrant(
                "TR", w.Snapshot, w.V3Pred, w.RerankReport, w.ObjectiveSnapshot,
                w.SafeRedirect, w.FallbackSnapshot, w.PreparedRoute, w.RouteParity,
                w.RoleCompatible, w.SpotOccupied, w.SpotReachable, w.PlanStable, w.RoleStable,
                w.BotPosX, w.BotPosY, w.BotPosZ, b5));
        logger.SerializerOverride = null;
        c5.ExecuteImmediateFallback("diag_replay_2b1019_1", 9105, 8500, "SIMULATED_REPLAY_CLOSE", b5);

        // Cenario 6: Kill switch ativo -> abort legitimo
        var c6 = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var b6 = new FakeTrBatchBackend();
        c6.TripKillSwitch("diag_replay_2b1019_1", 0, 8100, "DIAG_KILL_SWITCH", b6);
        var r6 = c6.ProcessCandidateBatch(
            "diag_replay_2b1019_1", 9106, 6, 8100,
            new[] { MakeBatchCandidate(botSlot: 2, preparedRoute: route, roundId: 9106) },
            b6, roundEnded: false, globalContextUnsafe: false,
            _ => throw new InvalidOperationException("unexpected"));

        // Cenario 7: Round end -> abort legitimo
        var c7 = new PositioningV3TrSingleAuthorityCoordinator(logger);
        var b7 = new FakeTrBatchBackend();
        var r7 = c7.ProcessCandidateBatch(
            "diag_replay_2b1019_1", 9107, 7, 8100,
            new[] { MakeBatchCandidate(botSlot: 2, preparedRoute: route, roundId: 9107) },
            b7, roundEnded: true, globalContextUnsafe: false,
            _ => throw new InvalidOperationException("unexpected"));

        logger.Dispose();

        string[] replayLines = File.ReadAllLines(jsonlPath).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        int nonFiniteCount = 0;
        foreach (string line in replayLines)
        {
            if (line.Contains("NaN", StringComparison.Ordinal) || line.Contains("Infinity", StringComparison.Ordinal))
                nonFiniteCount++;
            using var _ = JsonDocument.Parse(line);
        }

        int residue = c1.ActiveGrantCount + c1.LiveReservationCount(9101)
            + c2.ActiveGrantCount + c2.LiveReservationCount(9102)
            + c3.ActiveGrantCount + c3.LiveReservationCount(9103)
            + c4.ActiveGrantCount + c4.LiveReservationCount(9104)
            + c5.ActiveGrantCount + c5.LiveReservationCount(9105)
            + c6.ActiveGrantCount + c6.LiveReservationCount(9106)
            + c7.ActiveGrantCount + c7.LiveReservationCount(9107);

        Assert.True(r1.BatchCompleted && r1.GrantCommitted && r1.WinningCandidateSlot == 2);
        Assert.True(r2.BatchCompleted && !r2.GrantCommitted && r2.CandidatesRejected == 2);
        Assert.True(r3.BatchCompleted && r3.GrantCommitted && r3.WinningCandidateSlot == 2);
        Assert.True(r4.BatchCompleted && r4.GrantCommitted && r4.WinningCandidateSlot == 6);
        Assert.True(r5.BatchCompleted && r5.GrantCommitted && r5.WinningCandidateSlot == 7 && r5.TelemetryErrors == 1);
        Assert.True(r6.BatchCompleted && r6.BatchAbortReason == "KILL_SWITCH_ACTIVE");
        Assert.True(r7.BatchCompleted && r7.BatchAbortReason == "ROUND_ENDED");
        Assert.Equal(0, nonFiniteCount);
        Assert.Equal(0, residue);

        var jsonOpts = new JsonSerializerOptions { WriteIndented = true };

        File.WriteAllText(Path.Combine(outDir, "finite_telemetry_contract.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19.1",
            data_nature = "CONFIG_AND_CONTRACT",
            normalizer = nameof(FiniteTelemetryNumber),
            statuses = new[]
            {
                FiniteTelemetryNumber.StatusFinite,
                FiniteTelemetryNumber.StatusRouteNotPrepared,
                FiniteTelemetryNumber.StatusUnavailable,
                FiniteTelemetryNumber.StatusNotApplicable,
                FiniteTelemetryNumber.StatusNonFiniteRejected,
            },
            rules = new
            {
                finite_positive_or_zero = "PRESERVED_EXACTLY",
                finite_negative = "PRESERVED_EXACTLY",
                missing_or_not_applicable = "NULL_WITH_EXPLICIT_STATUS",
                route_not_prepared_budget = new { budget_margin_ms = (double?)null, budget_margin_status = FiniteTelemetryNumber.StatusRouteNotPrepared },
                non_finite_values = "FORBIDDEN_NEVER_SERIALIZED_NEVER_COERCED_TO_ZERO",
                diagnostic_event_on_rejection = "TR_TELEMETRY_SERIALIZATION_DIAGNOSTIC",
            }
        }, jsonOpts));

        File.WriteAllText(Path.Combine(outDir, "candidate_batch_contract.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19.1",
            data_nature = "CONFIG_AND_CONTRACT",
            summary_event_type = "TR_CANDIDATE_BATCH_SUMMARY",
            required_fields = new[]
            {
                "candidates_collected",
                "candidates_evaluated",
                "candidates_rejected",
                "candidates_remaining_after_rejection",
                "winning_candidate_slot",
                "batch_completed",
                "batch_abort_reason",
                "telemetry_errors",
                "grant_attempted",
                "grant_committed",
            },
            legitimate_global_abort_reasons = new[]
            {
                "KILL_SWITCH_ACTIVE",
                "ROUND_ENDED",
                "GLOBAL_CONTEXT_UNSAFE",
                "ROUND_ALREADY_GRANTED",
            },
            invariant = "candidates_evaluated == candidates_collected whenever no legitimate global abort applies",
            fail_closed_mandatory_evidence = "Serialization failure on TR_AUTHORITY_HANDOFF_STARTED aborts handoff before lease/reservation",
        }, jsonOpts));

        File.WriteAllText(Path.Combine(outDir, "diagnostic_batch_replay.json"), JsonSerializer.Serialize(new
        {
            marco = "2B.10.19.1",
            phase = "E",
            data_nature = "SIMULATED",
            real_grants = 0,
            real_leases = 0,
            residue,
            non_finite_values = nonFiniteCount,
            jsonl_events_written = replayLines.Length,
            logger_serialization_rejected_counter = logger.TelemetrySerializationRejected,
            all_passed = r1.BatchCompleted && r1.GrantCommitted
                && r2.BatchCompleted && !r2.GrantCommitted
                && r3.BatchCompleted && r3.GrantCommitted
                && r4.BatchCompleted && r4.GrantCommitted
                && r5.BatchCompleted && r5.GrantCommitted
                && r6.BatchCompleted && r6.BatchAbortReason == "KILL_SWITCH_ACTIVE"
                && r7.BatchCompleted && r7.BatchAbortReason == "ROUND_ENDED"
                && nonFiniteCount == 0 && residue == 0,
            scenarios = new object[]
            {
                new { name = "ordered_batch_cand1_no_route_cand2_valid", collected = r1.CandidatesCollected, evaluated = r1.CandidatesEvaluated, rejected = r1.CandidatesRejected, winner_slot = r1.WinningCandidateSlot, completed = r1.BatchCompleted, grant_committed = r1.GrantCommitted },
                new { name = "all_candidates_rejected", collected = r2.CandidatesCollected, evaluated = r2.CandidatesEvaluated, rejected = r2.CandidatesRejected, winner_slot = r2.WinningCandidateSlot, completed = r2.BatchCompleted, grant_committed = r2.GrantCommitted },
                new { name = "winner_at_start", collected = r3.CandidatesCollected, evaluated = r3.CandidatesEvaluated, winner_slot = r3.WinningCandidateSlot, completed = r3.BatchCompleted, grant_committed = r3.GrantCommitted },
                new { name = "winner_at_end", collected = r4.CandidatesCollected, evaluated = r4.CandidatesEvaluated, winner_slot = r4.WinningCandidateSlot, completed = r4.BatchCompleted, grant_committed = r4.GrantCommitted },
                new { name = "telemetry_error_on_rejected_candidate", collected = r5.CandidatesCollected, evaluated = r5.CandidatesEvaluated, telemetry_errors = r5.TelemetryErrors, winner_slot = r5.WinningCandidateSlot, completed = r5.BatchCompleted, grant_committed = r5.GrantCommitted },
                new { name = "kill_switch_abort", collected = r6.CandidatesCollected, evaluated = r6.CandidatesEvaluated, abort_reason = r6.BatchAbortReason, completed = r6.BatchCompleted },
                new { name = "round_end_abort", collected = r7.CandidatesCollected, evaluated = r7.CandidatesEvaluated, abort_reason = r7.BatchAbortReason, completed = r7.BatchCompleted },
            }
        }, jsonOpts));
    }
}
