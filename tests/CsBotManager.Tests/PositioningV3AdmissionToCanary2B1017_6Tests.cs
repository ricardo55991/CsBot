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
/// MARCO 2B.10.17.6 - Admissao temporal CT_SINGLE, priorizacao por RouteBudgetMarginMs,
/// cache somente-leitura, alternativas certificadas no Top-5 setorial e invariantes congelados
/// (20 testes nominais obrigatorios + catalogo canonico de paridade).
/// </summary>
public sealed class PositioningV3AdmissionToCanary2B1017_6Tests
{
    private const float SpawnX = -1654.0f, SpawnY = -1436.9f, SpawnZ = -263.8f;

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

    private static Dictionary<string, CtTop5AlternativeSelector.SpotMetadata> LoadMirageSpots()
    {
        string path = Path.Combine(RepoRoot(), "src", "CsBotManager", "MapProfiles", "de_mirage.json");
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var map = new Dictionary<string, CtTop5AlternativeSelector.SpotMetadata>(StringComparer.OrdinalIgnoreCase);
        foreach (var el in doc.RootElement.GetProperty("spots").EnumerateArray())
        {
            string id = el.GetProperty("id").GetString() ?? string.Empty;
            string sec = el.GetProperty("sector").GetString() ?? string.Empty;
            float x = el.GetProperty("x").GetSingle();
            float y = el.GetProperty("y").GetSingle();
            float z = el.GetProperty("z").GetSingle();
            if (!string.IsNullOrEmpty(id))
            {
                map[id] = new CtTop5AlternativeSelector.SpotMetadata(id, sec, x, y, z);
            }
        }
        return map;
    }

    private sealed class CountingMockBackend : IAuthorityHandoffBackend
    {
        public OpeningRouteCanaryGuard Guard { get; }
        public List<int> HandoffAttemptSlots { get; } = new();
        public int UtilityReleaseCount { get; private set; }
        public int LeaseAcquireCount { get; private set; }
        public int PreparedStartCount { get; private set; }

        public CountingMockBackend(OpeningRouteCanaryGuard guard)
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
            UtilityReleaseCount++;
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
            LeaseAcquireCount++;
            HandoffAttemptSlots.Add(botSlot);
            leaseId = $"pos_{runtimeRoundId}_{botSlot}_{tick}";
            return true;
        }

        public bool AcquireNeuralMovementLeaseAndStartRoute(int roundId, int botSlot, string pseudo, string neuralSpot, int tick, out string routeId)
        {
            routeId = neuralSpot;
            return false;
        }

        public bool AcquireNeuralMovementLeaseAndStartPreparedRoute(
            int roundId, int botSlot, string pseudo, PreparedNeuralRoute preparedRoute, int tick,
            out BoundNeuralSessionRoute? boundRoute, out string failureReason)
        {
            PreparedStartCount++;
            failureReason = string.Empty;
            if (!Guard.TryStartPreparedNeuralRoute(
                    roundId, botSlot, pseudo, "CT", "Rotator",
                    preparedRoute, SpawnX, SpawnY, SpawnZ, tick,
                    isOpeningPhase: true, isBombPlanted: false, out boundRoute))
            {
                failureReason = Guard.LastStartFailure;
                return false;
            }
            return true;
        }

        public bool ReleasePositioningAndNeuralMovementLease(string runId, long runtimeRoundId, int scoreRoundId, int botSlot, int tick, string reason)
        {
            Guard.FinalizeSessionForSlot(scoreRoundId, botSlot, reason, tick, fireTerminalHook: false);
            Guard.LeaseManager.ReleaseLeaseForSlot(scoreRoundId, botSlot, tick, reason, _ => { });
            return true;
        }

        public bool ResumeUtilityRoute(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            reason = "UTILITY_ROUTE_RESUMED";
            return true;
        }

        public bool ReplanUtilityFromCurrentPosition(UtilityFallbackSnapshot snapshot, int tick, out string reason)
        {
            reason = "UTILITY_ROUTE_REPLANNED";
            return true;
        }
    }

    private static int IndexOfSpot(string spotId) =>
        Array.FindIndex(PositioningSpotSemanticContract.CanonicalSpotIds,
            s => string.Equals(s, spotId, StringComparison.OrdinalIgnoreCase));

    private static PositioningV3ShadowPrediction BuildPredictionWithSpotProbs(
        string stateName,
        int stateId,
        float stateConf,
        float jointMargin,
        params (string SpotId, float MaskedProb)[] spotWeights)
    {
        var rawProbs = new float[PositioningTransformerV3Service.SpotCount];
        var effMask = new bool[PositioningTransformerV3Service.SpotCount];
        foreach (var (spotId, w) in spotWeights)
        {
            int idx = IndexOfSpot(spotId);
            Assert.True(idx >= 0, $"spot unknown: {spotId}");
            rawProbs[idx] = w;
            effMask[idx] = true;
        }
        float sum = rawProbs.Sum();
        if (sum > 0f && sum < 0.99f)
        {
            // Mantem massa extra em spot T-only fora do mask para preservar escala realista sem inflar top-1.
            int dumpIdx = IndexOfSpot("tr_a_ramp_staging_wait");
            rawProbs[dumpIdx] = Math.Max(0f, 1.0f - sum);
        }

        var secProbs = new float[5];
        for (int i = 0; i < 5; i++) secProbs[i] = 0.15f;
        int secIdx = 1; // B
        if (spotWeights.Length > 0)
        {
            int firstIdx = IndexOfSpot(spotWeights[0].SpotId);
            secIdx = PositioningTransformerV3Service.CanonicalSectorIndexOfSpot(firstIdx);
            if (secIdx < 0) secIdx = 1;
        }
        secProbs[secIdx] = 0.40f;

        float topProb = spotWeights.Length > 0 ? spotWeights[0].MaskedProb : 0.0f;
        int topIdx = spotWeights.Length > 0 ? IndexOfSpot(spotWeights[0].SpotId) : -1;
        string topId = spotWeights.Length > 0 ? spotWeights[0].SpotId : PositioningTransformerV3Service.NoValidCandidateCode;

        return new PositioningV3ShadowPrediction
        {
            InputValid = true,
            InferenceSuccess = true,
            HasValidCandidate = spotWeights.Length > 0,
            OnnxHasValidCandidate = spotWeights.Length > 0,
            DecodedStateId = stateId,
            DecodedStateName = stateName,
            DecodedStateConfidence = stateConf,
            RawNextSectorId = secIdx,
            RawNextSectorName = PositioningTransformerV3Service.NextSectorNames[secIdx],
            RawNextSectorProbabilities = secProbs,
            DecodedSpotIndex = topIdx,
            DecodedSpotId = topId,
            DecodedSpotMaskedProbability = topProb,
            JointScoreMargin = jointMargin,
            RawSpotProbabilities = rawProbs,
            MaskedSpotProbabilities = rawProbs,
            EffectiveCandidateMask = effMask,
            SelectedSpotInAuthoritativeCanaryMask = true,
        };
    }

    private static (bool[] roleOk, bool[] occ, bool[] cert, bool[] reach) DefaultCtArrays(bool reachAll = true)
    {
        int n = PositioningTransformerV3Service.SpotCount;
        var role = new bool[n];
        var occ = new bool[n];
        var cert = new bool[n];
        var reach = new bool[n];
        for (int i = 0; i < n; i++)
        {
            role[i] = true;
            cert[i] = OpeningRouteCanaryAllowlist.IsAllowlisted("CT", PositioningSpotSemanticContract.CanonicalSpotIds[i]);
            reach[i] = reachAll;
        }
        return (role, occ, cert, reach);
    }

    private static SafeRedirectEvaluation SafeActive() => new()
    {
        Status = SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE,
        SafeToRedirect = true,
    };

    private static CtAdmissionCandidateEvaluation EvaluateBotThroughPolicy(
        PositioningV3CtSingleAuthorityCoordinator coord,
        IAuthorityHandoffBackend backend,
        PreparedRouteCache cache,
        NavMeshGraph nav,
        Dictionary<string, CtTop5AlternativeSelector.SpotMetadata> spots,
        int botSlot,
        string utilitySector,
        string utilitySpot,
        float startX, float startY, float startZ,
        PositioningV3ShadowPrediction v3Pred,
        SafeRedirectEvaluation safeEval,
        IReadOnlyDictionary<string, int> streaksBySpot,
        double availableRouteTimeMs = 18000.0,
        double remainingWindowMs = 4500.0,
        int evalOrderIdx = 0,
        bool[]? occOverride = null,
        bool[]? certOverride = null,
        bool[]? reachOverride = null,
        bool[]? roleOverride = null,
        long roundId = 1,
        int planRev = 0,
        int roleRev = 0)
    {
        var (roleOk, occ, cert, reach) = DefaultCtArrays();
        if (occOverride != null) occ = occOverride;
        if (certOverride != null) cert = certOverride;
        if (reachOverride != null) reach = reachOverride;
        if (roleOverride != null) roleOk = roleOverride;

        var rerank = PlanPreservingSpotReranker.EvaluateAll(v3Pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = utilitySector,
            PlanResolvedSector = utilitySector,
            PlanNamespaceResolved = true,
            RoleCompatibleBySpot = roleOk,
            SpotOccupiedBySpot = occ,
            RouteCertifiedBySpot = cert,
            SpotReachableBySpot = reach
        });

        var commitSnap = new CommitTriggerSnapshot
        {
            FreezeEndTick = 1000,
            RoundTimeRemainingMs = 50000.0,
            AvailableRouteTimeMs = availableRouteTimeMs,
            UtilitySectorRaw = utilitySector,
            UtilitySectorCanonical = CanonicalSectorNormalizer.Normalize(utilitySector),
            FrozenUtilitySectorRaw = utilitySector,
            FrozenUtilitySectorCanonical = CanonicalSectorNormalizer.Normalize(utilitySector),
        };
        var fbSnap = new UtilityFallbackSnapshot
        {
            UtilitySector = utilitySector,
            UtilitySectorRaw = utilitySector,
            UtilitySectorCanonical = CanonicalSectorNormalizer.Normalize(utilitySector),
            UtilitySpot = utilitySpot,
            RouteId = $"ct_{utilitySector.ToLowerInvariant()}_legacy",
            WaypointIndex = 1,
            TotalWaypoints = 8,
            Role = "Rotator",
            ScoreRoundId = (int)roundId,
            LeaseOwner = $"slot_{botSlot}"
        };

        return CtTop5AlternativeSelector.SelectBestCandidateForBot(
            runtimeRoundId: roundId,
            botSlot: botSlot,
            pseudo: $"p_{botSlot}",
            startX: startX, startY: startY, startZ: startZ,
            utilitySector: utilitySector,
            utilitySpot: utilitySpot,
            utilityRole: "Rotator",
            planRevision: planRev,
            roleRevision: roleRev,
            v3Pred: v3Pred,
            rerank: rerank,
            safeRedirect: safeEval,
            baseCommitSnap: commitSnap,
            fallbackSnap: fbSnap,
            roleCompatBySpot: roleOk,
            occBySpot: occ,
            certBySpot: cert,
            reachBySpot: reach,
            streaksBySpot: streaksBySpot,
            routeCache: cache,
            navMesh: nav,
            spotResolver: sid => spots.TryGetValue(sid, out var m) ? m : null,
            evalTeamDistributionForSector: _ => true,
            plannedCtSectors: new[] { "A", "A", "MID", "B", "B" },
            availableRouteTimeMs: availableRouteTimeMs,
            validatePreConditionsReadOnly: (effRr, rOk, o, cOk, rch, st, cSnap, dOk) =>
                coord.ValidatePreConditionsReadOnly(
                    roundId, botSlot, "CT", v3Pred, effRr, safeEval,
                    rOk, o, spotReserved: false, cOk, rch,
                    hasContact: false, tookDamage: false, hostileUtility: false, inCombat: false,
                    planStable: true, roleStable: true, teamDistributionApproved: dOk,
                    streak: st, remainingMs: remainingWindowMs, backend: backend, scoreRoundId: (int)roundId, commitSnapshot: cSnap),
            evaluationOrderIndex: evalOrderIdx);
    }

    // ---------------------------------------------------------------- 1
    [Fact]
    public void AllEligibleCtsAreEvaluatedBeforeSelection()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        guard.LeaseManager.MaxConcurrentLeases = 10;
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        var predB = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f, ("b_short_pillar_bomb_control", 0.37f));
        var predA = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.68f, ("a_triple_box_hold", 0.38f));

        // Slot 1 (iterado primeiro) tem margem curta (+73ms em y=-1331); Slot 9 (iterado por ultimo) tem margem ampla (>+7000ms).
        var e1 = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 1, utilitySector: "B", utilitySpot: "b_short_pillar_hold_apps",
            startX: -1642.2f, startY: -1330.8f, startZ: -263.8f,
            v3Pred: predB, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["b_short_pillar_bomb_control"] = 6 },
            evalOrderIdx: 0);

        var e9 = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 9, utilitySector: "A", utilitySpot: "a_shadow_under_palace",
            startX: -1655.0f, startY: -1800.0f, startZ: -264.0f,
            v3Pred: predA, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["a_triple_box_hold"] = 5 },
            evalOrderIdx: 1);

        var res = CtCycleCandidateRanker.RankEligibleCandidates(new[] { e1, e9 });
        Assert.Equal(2, res.TotalEvaluatedCount);
        Assert.Equal(2, res.EligibleCount);
        Assert.NotNull(res.Winner);
        Assert.Equal(9, res.Winner!.BotSlot);
        Assert.True(e9.RouteBudgetMarginMs > e1.RouteBudgetMarginMs);
    }

    private static PreparedNeuralRoute MakeValidStubPreparedRoute(string routeId, string spotId)
    {
        var wp0 = new RouteWaypoint { Name = "wp_0", X = -1654.0f, Y = -1400.0f, Z = -264.0f };
        var wp1 = new RouteWaypoint { Name = "wp_1", X = -1800.0f, Y = -400.0f, Z = -168.0f };
        var tw0 = new RouteTransitionWaypoint { Name = "wp_0", X = wp0.X, Y = wp0.Y, Z = wp0.Z, NavMeshArea = 1, TransitionType = TransitionWaypointType.FLAT_PORTAL, IsFinalApproachReachable = true };
        var tw1 = new RouteTransitionWaypoint { Name = "wp_1", X = wp1.X, Y = wp1.Y, Z = wp1.Z, NavMeshArea = 2, TransitionType = TransitionWaypointType.SITE_ENTRY, IsFinalApproachReachable = true };
        return new PreparedNeuralRoute
        {
            RouteId = routeId,
            RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
            TargetSpotId = spotId,
            WaypointSequenceSha256 = new string('a', 64),
            CandidateRouteSha256 = new string('b', 64),
            Waypoints = new[] { wp0, wp1 },
            TransitionWaypoints = new[] { tw0, tw1 },
            SegmentCertification = new RouteCertificationReport { AllCertified = true, FinalSegmentCertified = true },
        };
    }

    // ---------------------------------------------------------------- 2
    [Fact]
    public void CandidateWithLargestTimeMarginWins()
    {
        var a = new CtAdmissionCandidateEvaluation
        {
            BotSlot = 2,
            AllGatesPassed = true,
            RouteBudgetMarginMs = 150.0,
            ExpectedRouteDurationMs = 15100.0,
            PreparedRoute = MakeValidStubPreparedRoute("r1", "b_short_pillar_bomb_control"),
            RouteParity = new DiagnosticRouteParityResult { RouteParity = true },
        };
        var b = new CtAdmissionCandidateEvaluation
        {
            BotSlot = 8,
            AllGatesPassed = true,
            RouteBudgetMarginMs = 2400.0,
            ExpectedRouteDurationMs = 12850.0,
            PreparedRoute = MakeValidStubPreparedRoute("r2", "b_site_default_plant_box"),
            RouteParity = new DiagnosticRouteParityResult { RouteParity = true },
        };

        var res = CtCycleCandidateRanker.RankEligibleCandidates(new[] { a, b });
        Assert.Equal(8, res.Winner!.BotSlot);
    }

    // ---------------------------------------------------------------- 3
    [Fact]
    public void SlotIterationOrderCannotChooseWorseCandidate()
    {
        var p = MakeValidStubPreparedRoute("rx", "b_site_default_plant_box");
        var par = new DiagnosticRouteParityResult { RouteParity = true };
        var worseLowSlot = new CtAdmissionCandidateEvaluation { BotSlot = 1, AllGatesPassed = true, RouteBudgetMarginMs = 80.0, ExpectedRouteDurationMs = 15170.0, JointScoreMargin = 0.85, SpotConfidence = 0.45, StabilityCount = 8, GlobalRank = 1, PreparedRoute = p, RouteParity = par };
        var betterHighSlot = new CtAdmissionCandidateEvaluation { BotSlot = 10, AllGatesPassed = true, RouteBudgetMarginMs = 1800.0, ExpectedRouteDurationMs = 13450.0, JointScoreMargin = 0.55, SpotConfidence = 0.36, StabilityCount = 5, GlobalRank = 4, PreparedRoute = p, RouteParity = par };

        var orderForward = CtCycleCandidateRanker.RankEligibleCandidates(new[] { worseLowSlot, betterHighSlot });
        var orderReverse = CtCycleCandidateRanker.RankEligibleCandidates(new[] { betterHighSlot, worseLowSlot });
        Assert.Equal(10, orderForward.Winner!.BotSlot);
        Assert.Equal(10, orderReverse.Winner!.BotSlot);
    }

    // ---------------------------------------------------------------- 4
    [Fact]
    public void PreparedRouteMayBeBuiltBeforeGrant()
    {
        var nav = LoadMirageNav();
        var cache = new PreparedRouteCache();
        var spots = LoadMirageSpots();
        var meta = spots["b_short_pillar_bomb_control"];

        var lookup = cache.TryGetOrBuild(new PreparedRouteCacheContext
        {
            RuntimeRoundId = 1, BotSlot = 8, UtilitySectorCanonical = "B",
            TargetSpotId = meta.Id, TargetSector = meta.Sector,
            StartX = SpawnX, StartY = SpawnY, StartZ = SpawnZ,
            TargetX = meta.X, TargetY = meta.Y, TargetZ = meta.Z,
            SpotReachable = true
        }, nav);

        Assert.True(lookup.Success, lookup.FailureReason);
        Assert.NotNull(lookup.Route);
        Assert.True(lookup.Parity!.RouteParity);
        Assert.Equal(21, lookup.Route!.Waypoints.Count);
    }

    // ---------------------------------------------------------------- 5
    [Fact]
    public void PreparedRouteDoesNotAcquireLease()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        var pred = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f, ("b_short_pillar_bomb_control", 0.37f));
        // Stab=3 ainda abaixo de 5, mas rota preparada e cacheada em somente-leitura!
        var eval = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 8, utilitySector: "B", utilitySpot: "b_short_pillar_hold_apps",
            startX: SpawnX, startY: SpawnY, startZ: SpawnZ,
            v3Pred: pred, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["b_short_pillar_bomb_control"] = 3 });

        Assert.NotNull(eval.PreparedRoute);
        Assert.Null(guard.LeaseManager.GetActiveLeaseForSlot(8));
        Assert.Equal(0, backend.LeaseAcquireCount);
        Assert.Equal(0, backend.UtilityReleaseCount);
        Assert.Equal(0, backend.PreparedStartCount);
    }

    // ---------------------------------------------------------------- 6
    [Fact]
    public void PreparedRouteDoesNotCountAsGrant()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        var pred = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.75f, ("b_short_pillar_bomb_control", 0.38f), ("b_site_default_plant_box", 0.12f));
        _ = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 9, utilitySector: "B", utilitySpot: "b_short_pillar_hold_apps",
            startX: SpawnX, startY: SpawnY, startZ: SpawnZ,
            v3Pred: pred, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["b_short_pillar_bomb_control"] = 5, ["b_site_default_plant_box"] = 5 });

        Assert.Equal(0, coord.GrantAttemptCount);
        Assert.Equal(0, coord.CommittedGrantCount);
        Assert.Null(coord.GetActiveGrant(1));
    }

    // ---------------------------------------------------------------- 7
    [Fact]
    public void PreparedRouteCacheInvalidatesOnContextChange()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var cache = new PreparedRouteCache();
        var mB = spots["b_site_default_plant_box"];
        var mA = spots["a_triple_box_hold"];

        var baseCtx = new PreparedRouteCacheContext
        {
            RuntimeRoundId = 1, BotSlot = 8, UtilitySectorCanonical = "B",
            TargetSpotId = mB.Id, TargetSector = mB.Sector,
            PlanRevision = 1, RoleRevision = 1, UtilityRole = "Anchor",
            SpotOccupied = false, SpotReachable = true,
            RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
            StartX = SpawnX, StartY = SpawnY, StartZ = SpawnZ,
            TargetX = mB.X, TargetY = mB.Y, TargetZ = mB.Z
        };

        var r0 = cache.TryGetOrBuild(baseCtx, nav);
        Assert.True(r0.Success);
        Assert.False(r0.CacheHit);

        // Hit dentro da tolerancia de posicao (<= 24u) e mesmo contexto
        var rHit = cache.TryGetOrBuild(baseCtx with { StartY = SpawnY + 10.0f }, nav);
        Assert.True(rHit.Success);
        Assert.True(rHit.CacheHit);

        // Todos os 9 invalidadores obrigatorios:
        var changes = new (string ExpectedCode, PreparedRouteCacheContext Mutated)[]
        {
            ("POSITION_SHIFT_EXCEEDED", baseCtx with { StartY = SpawnY + 30.0f }),
            ("UTILITY_SECTOR_CHANGED", baseCtx with { UtilitySectorCanonical = "A" }),
            ("SPOT_CHANGED", baseCtx with { TargetSpotId = mA.Id, TargetSector = mA.Sector, TargetX = mA.X, TargetY = mA.Y, TargetZ = mA.Z }),
            ("PLAN_CHANGED", baseCtx with { PlanRevision = 2 }),
            ("ROLE_CHANGED", baseCtx with { RoleRevision = 2 }),
            ("OCCUPANCY_CHANGED", baseCtx with { SpotOccupied = true }),
            ("REACHABILITY_CHANGED", baseCtx with { SpotReachable = false }),
            ("ROUND_CHANGED", baseCtx with { RuntimeRoundId = 2 }),
            ("ROUTE_VERSION_CHANGED", baseCtx with { RouteVersion = "2b1017_6_alt_ver" }),
        };

        foreach (var (code, mutated) in changes)
        {
            // Para SPOT_CHANGED ou ROUND_CHANGED a chave do dicionario muda, entao validamos DetectInvalidationReason
            // E no caso de chave identica (posicao, setor, plano, role, occup, reach, routeVersion), validamos TryGetOrBuild!
            Assert.Equal(code, PreparedRouteCache.DetectInvalidationReason(baseCtx, mutated));
            if (mutated.RuntimeRoundId == baseCtx.RuntimeRoundId && mutated.TargetSpotId == baseCtx.TargetSpotId)
            {
                cache.TryGetOrBuild(baseCtx, nav); // repopula chave
                var res = cache.TryGetOrBuild(mutated, nav);
                Assert.False(res.CacheHit);
                Assert.True(res.Invalidated);
                Assert.Equal(code, res.InvalidationReason);
            }
        }
    }

    // ---------------------------------------------------------------- 8
    [Fact]
    public void PreparedRouteHashMustMatchAtCommit()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var m = spots["b_site_default_plant_box"];
        Assert.True(PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
            m.Id, m.Sector, SpawnX, SpawnY, SpawnZ, m.X, m.Y, m.Z, nav, out var prepared, out _));
        Assert.NotNull(prepared);

        var forgedParity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(prepared, nav, m.Sector, m.X, m.Y, m.Z);
        Assert.True(forgedParity.RouteParity);

        // Corrompe hash da rota preparada para garantir bloqueio no commit
        var corrupted = new PreparedNeuralRoute
        {
            RouteId = prepared!.RouteId,
            RouteVersion = prepared.RouteVersion,
            TargetSpotId = prepared.TargetSpotId,
            TargetSector = prepared.TargetSector,
            AllowedCorridor = prepared.AllowedCorridor,
            Waypoints = prepared.Waypoints,
            TransitionWaypoints = prepared.TransitionWaypoints,
            WaypointSequenceSha256 = new string('0', 64),
            CandidateRouteSha256 = prepared.CandidateRouteSha256,
            CandidateRouteApplied = prepared.CandidateRouteApplied,
            RouteSource = prepared.RouteSource,
            RouteBuilder = prepared.RouteBuilder,
            SegmentCertification = prepared.SegmentCertification,
            RouteCertificationSummary = prepared.RouteCertificationSummary,
            BlockedAreas = prepared.BlockedAreas,
            BlockedEdges = prepared.BlockedEdges,
            BlockedAreasSet = prepared.BlockedAreasSet,
            FirstWaypoint = prepared.FirstWaypoint,
            FinalWaypoint = prepared.FinalWaypoint,
            ExpectedDistance = prepared.ExpectedDistance,
            ExpectedDuration = prepared.ExpectedDuration
        };

        var recomputedParity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(corrupted, nav, m.Sector, m.X, m.Y, m.Z);
        Assert.False(recomputedParity.RouteParity);

        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var pred = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f, (m.Id, 0.38f));
        var (roleOk, occ, cert, reach) = DefaultCtArrays();
        var rr = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT", UtilitySector = "B", PlanResolvedSector = "B", PlanNamespaceResolved = true,
            RoleCompatibleBySpot = roleOk, SpotOccupiedBySpot = occ, RouteCertifiedBySpot = cert, SpotReachableBySpot = reach
        });
        int idx = IndexOfSpot(m.Id);
        var tx = coord.TryExecuteTransactionalGrant(
            "run_h", 1, 1, 1000, 100.0, 8, "p_8", "CT",
            pred, rr, SafeActive(),
            new UtilityFallbackSnapshot { UtilitySector = "B", UtilitySpot = m.Id, ScoreRoundId = 1 },
            true, false, false, true, true, false, false, false, false, true, true, true,
            SpawnX, SpawnY, SpawnZ, prepared.ExpectedDistance, null, null,
            backend,
            commitSnapshot: new CommitTriggerSnapshot
            {
                ExpectedRouteDurationMs = prepared.ExpectedDurationMs,
                AvailableRouteTimeMs = 18000.0,
                TargetX = m.X, TargetY = m.Y, TargetZ = m.Z,
                TotalWaypoints = prepared.Waypoints.Count,
                OccupiedAtGrant = occ[idx]
            },
            preparedRoute: corrupted,
            routeParity: recomputedParity,
            requirePreparedCandidateRoute: true,
            precomputedStabilityOverride: 5);

        Assert.Equal(AuthorityHandoffState.FAILED_CLOSED, tx.State);
        Assert.Equal(0, coord.CommittedGrantCount);
    }

    // ---------------------------------------------------------------- 9
    [Fact]
    public void NegativeBudgetMarginBlocksGrant()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        // Posicao inicial recuada (-1720, -1896) para b_short_pillar_bomb_control sem alternativa -> duracao > 15250ms => margem negativa!
        var pred = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.74f, ("b_short_pillar_bomb_control", 0.37f));
        var eval = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 8, utilitySector: "B", utilitySpot: "b_van_behind_apps_hold",
            startX: -1720.0f, startY: -1896.0f, startZ: -264.0f,
            v3Pred: pred, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["b_short_pillar_bomb_control"] = 6 });

        Assert.False(eval.AllGatesPassed);
        Assert.True(eval.RouteBudgetMarginMs < 0.0);
        Assert.Equal("POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT", eval.RejectionReason);
        Assert.Null(CtCycleCandidateRanker.RankEligibleCandidates(new[] { eval }).Winner);
    }

    // ---------------------------------------------------------------- 10
    [Fact]
    public void TopFiveAlternativeMayBeSelectedWithinUtilitySector()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        // R2 S8 cenario real: pos (-1654, -1437) no setor B onde b_short_pillar_bomb_control estoura 15250ms,
        // mas b_site_default_plant_box esta dentro do top-5 setorial B e cabe com margem positiva!
        var pred = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f,
            ("b_short_pillar_bomb_control", 0.36f),
            ("b_site_default_plant_box", 0.14f));
        var eval = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 8, utilitySector: "B", utilitySpot: "b_forest_bench_hold_apps",
            startX: -1654.0f, startY: -1436.9f, startZ: -263.8f,
            v3Pred: pred, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int>
            {
                ["b_short_pillar_bomb_control"] = 5,
                ["b_site_default_plant_box"] = 5
            });

        Assert.True(eval.AllGatesPassed, eval.RejectionReason);
        Assert.True(eval.Top5AlternativeUsed);
        Assert.Equal("b_short_pillar_bomb_control", eval.OriginalRank1SpotId);
        Assert.Equal("b_site_default_plant_box", eval.SelectedSpotId);
        Assert.Equal("B", eval.SelectedSector);
        Assert.True(eval.RouteBudgetMarginMs > 0.0);
    }

    // ---------------------------------------------------------------- 11
    [Fact]
    public void AlternativeOutsideTopFiveIsRejected()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        // Mesmo que haja 6 spots em B no vetor de entrada, um spot em rank 6 dentro do setor NAO pode ser selecionado pelo top-5.
        var pred = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f,
            ("b_short_pillar_bomb_control", 0.36f),
            ("b_short_pillar_hold_apps", 0.15f),
            ("b_van_behind_apps_hold", 0.14f),
            ("ct_b_empty_pillar_jail", 0.13f),
            ("tr_b_tapete_window_market_awp", 0.12f),
            ("b_site_default_plant_box", 0.01f)); // rank 6 no setor B -> fora do k=5!

        var eval = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 8, utilitySector: "B", utilitySpot: "b_forest_bench_hold_apps",
            startX: -1720.0f, startY: -1896.0f, startZ: -264.0f,
            v3Pred: pred, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int>
            {
                ["b_short_pillar_bomb_control"] = 6,
                ["b_short_pillar_hold_apps"] = 6,
                ["b_van_behind_apps_hold"] = 6,
                ["ct_b_empty_pillar_jail"] = 6,
                ["ct_b_short_arch_hold_mid"] = 6,
                ["b_site_default_plant_box"] = 6,
            });

        Assert.NotEqual("b_site_default_plant_box", eval.SelectedSpotId);
        Assert.False(eval.AllGatesPassed);
    }

    // ---------------------------------------------------------------- 12
    [Fact]
    public void AlternativeMustBeCertified()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        var (_, _, cert, _) = DefaultCtArrays();
        cert[IndexOfSpot("b_site_default_plant_box")] = false; // marca alternativa como nao certificada!

        var pred = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f,
            ("b_short_pillar_bomb_control", 0.36f),
            ("b_site_default_plant_box", 0.14f));

        var eval = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 8, utilitySector: "B", utilitySpot: "b_forest_bench_hold_apps",
            startX: -1720.0f, startY: -1896.0f, startZ: -264.0f,
            v3Pred: pred, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["b_short_pillar_bomb_control"] = 6, ["b_site_default_plant_box"] = 6 },
            certOverride: cert);

        Assert.NotEqual("b_site_default_plant_box", eval.SelectedSpotId);
        Assert.False(eval.AllGatesPassed);
    }

    // ---------------------------------------------------------------- 13
    [Fact]
    public void AlternativeMustPreserveUtilitySector()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        // Utility esta em B; alternativa rapida a_triple_box_hold esta em A -> NUNCA pode atravessar setor!
        var pred = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f,
            ("a_triple_box_hold", 0.45f),
            ("b_short_pillar_bomb_control", 0.36f));

        var eval = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 8, utilitySector: "B", utilitySpot: "b_forest_bench_hold_apps",
            startX: -1720.0f, startY: -1896.0f, startZ: -264.0f,
            v3Pred: pred, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["a_triple_box_hold"] = 6, ["b_short_pillar_bomb_control"] = 6 });

        Assert.NotEqual("a_triple_box_hold", eval.SelectedSpotId);
        Assert.False(eval.AllGatesPassed);
    }

    // ---------------------------------------------------------------- 14
    [Fact]
    public void AlternativeMustPassAllThresholds()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        // Spot confidence abaixo do limiar congelado (0.34 < 0.35): mesmo com b_site_default_plant_box no top-5, deve bloquear!
        var predLowConf = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f,
            ("b_short_pillar_bomb_control", 0.34f),
            ("b_site_default_plant_box", 0.14f));
        var evalConf = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 8, utilitySector: "B", utilitySpot: "b_forest_bench_hold_apps",
            startX: -1642.2f, startY: -1330.8f, startZ: -263.8f,
            v3Pred: predLowConf, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["b_short_pillar_bomb_control"] = 6, ["b_site_default_plant_box"] = 6 });
        Assert.False(evalConf.AllGatesPassed);
        Assert.Equal("SPOT_CONF_BELOW_THRESHOLD", evalConf.RejectionReason);

        // Confianca >= 0.35 mas stability < 5 na alternativa -> tambem deve bloquear!
        var predOkConf = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f,
            ("b_short_pillar_bomb_control", 0.37f),
            ("b_site_default_plant_box", 0.14f));
        var evalLowStab = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 8, utilitySector: "B", utilitySpot: "b_forest_bench_hold_apps",
            startX: -1720.0f, startY: -1896.0f, startZ: -264.0f,
            v3Pred: predOkConf, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["b_short_pillar_bomb_control"] = 6, ["b_site_default_plant_box"] = 4 });
        Assert.False(evalLowStab.AllGatesPassed);
    }

    // ---------------------------------------------------------------- 15
    [Fact]
    public void AdmissionPolicyDoesNotLowerThresholds()
    {
        Assert.Equal(0.80f, PositioningV3CtSingleAuthorityCoordinator.MinStateConfidence);
        Assert.Equal(0.35f, PositioningV3CtSingleAuthorityCoordinator.MinSectorConfidence);
        Assert.Equal(0.35f, PositioningV3CtSingleAuthorityCoordinator.MinSpotConfidence);
        Assert.Equal(0.30f, PositioningV3CtSingleAuthorityCoordinator.MinJointMargin);
        Assert.Equal(5, PositioningV3CtSingleAuthorityCoordinator.RequiredStabilityCycles);
    }

    // ---------------------------------------------------------------- 16
    [Fact]
    public void AdmissionPolicyDoesNotIncreaseTimeout()
    {
        Assert.Equal(18.0, PositioningV3CtSingleAuthorityCoordinator.RouteTimeoutSeconds);
        Assert.Equal(6.0, PositioningV3CtSingleAuthorityCoordinator.QueueTimeoutSeconds);
        Assert.Equal(6000.0, PositioningV3CtSingleAuthorityCoordinator.GrantDeadlinePostFreezeMs);
    }

    // ---------------------------------------------------------------- 17
    [Fact]
    public void AdmissionPolicyDoesNotReduceDwell()
    {
        Assert.Equal(2.5, PositioningV3CtSingleAuthorityCoordinator.DestinationDwellSeconds);
        Assert.Equal(250.0, PositioningV3CtSingleAuthorityCoordinator.MinHandoffSafetyBufferMs);
        Assert.Equal(135.0, PositioningV3CtSingleAuthorityCoordinator.DestinationRadiusUnits);
        Assert.Equal(150.0f, PositioningV3CtSingleAuthorityCoordinator.PreRegisteredMaxDwellSpeedUnitsPerSec);
    }

    // ---------------------------------------------------------------- 18
    [Fact]
    public void DiagnosticSimulationCannotChangeDestination()
    {
        var nav = LoadMirageNav();
        var cache = new PreparedRouteCache();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        Assert.True(guard.TryStartCanaryForRound(
            1, 8, "p_8", "CT", "Anchor",
            "b_forest_bench_hold_apps", "Bombsite B",
            SpawnX, SpawnY, SpawnZ, -2340f, 200f, -164f, 1000,
            isOpeningPhase: true, isBombPlanted: false));
        var sessBefore = guard.GetSessionForSlot(1, 8)!;
        string routeBefore = sessBefore.Route.RouteId;
        string spotBefore = sessBefore.Route.TargetSpot;

        var spots = LoadMirageSpots();
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var pred = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f, ("b_short_pillar_bomb_control", 0.37f), ("b_site_default_plant_box", 0.14f));
        _ = EvaluateBotThroughPolicy(
            coord, backend, cache, nav, spots,
            botSlot: 8, utilitySector: "B", utilitySpot: "b_forest_bench_hold_apps",
            startX: SpawnX, startY: SpawnY, startZ: SpawnZ,
            v3Pred: pred, safeEval: SafeActive(),
            streaksBySpot: new Dictionary<string, int> { ["b_short_pillar_bomb_control"] = 5, ["b_site_default_plant_box"] = 5 });

        var sessAfter = guard.GetSessionForSlot(1, 8)!;
        Assert.Equal(routeBefore, sessAfter.Route.RouteId);
        Assert.Equal(spotBefore, sessAfter.Route.TargetSpot);
        Assert.Equal(0, coord.CommittedGrantCount);
    }

    // ---------------------------------------------------------------- 19
    [Fact]
    public void ExactlyOneBestCandidateMayAttemptHandoff()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();
        var guard = new OpeningRouteCanaryGuard(CanaryTeamMode.Combined, nav);
        guard.LeaseManager.MaxConcurrentLeases = 10;
        var backend = new CountingMockBackend(guard);
        var coord = new PositioningV3CtSingleAuthorityCoordinator();
        var cache = new PreparedRouteCache();

        foreach (int sl in new[] { 1, 8 })
        {
            var m = spots[sl == 1 ? "a_shadow_under_palace" : "b_forest_bench_hold_apps"];
            Assert.True(guard.TryStartCanaryForRound(1, sl, $"p_{sl}", "CT", "Rotator", m.Id, m.Sector, SpawnX, SpawnY, SpawnZ, m.X, m.Y, m.Z, 1000, true, false));
        }

        var predA = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.70f, ("a_triple_box_hold", 0.38f));
        var predB = BuildPredictionWithSpotProbs("TRANSIT", 1, 0.99f, 0.72f, ("b_site_default_plant_box", 0.37f));

        var e1 = EvaluateBotThroughPolicy(coord, backend, cache, nav, spots, 1, "A", "a_shadow_under_palace", SpawnX, SpawnY, SpawnZ, predA, SafeActive(), new Dictionary<string, int> { ["a_triple_box_hold"] = 6 }, evalOrderIdx: 0);
        var e8 = EvaluateBotThroughPolicy(coord, backend, cache, nav, spots, 8, "B", "b_forest_bench_hold_apps", SpawnX, SpawnY, SpawnZ, predB, SafeActive(), new Dictionary<string, int> { ["b_site_default_plant_box"] = 6 }, evalOrderIdx: 1);

        var selection = CtCycleCandidateRanker.RankEligibleCandidates(new[] { e1, e8 });
        Assert.Equal(2, selection.EligibleCount);
        var winner = selection.Winner!;

        // Executa exatamente 1 handoff somente para o melhor vencedor
        var tx = coord.TryExecuteTransactionalGrant(
            "run_one", 1, 1, 1500, 1200.0, winner.BotSlot, winner.PlayerPseudonym, "CT",
            winner.BotSlot == 1 ? predA : predB, winner.EffectiveRerank, SafeActive(), winner.FallbackSnapshot,
            winner.RoleCompatible, winner.SpotOccupied, false, winner.RouteCertified, winner.SpotReachable,
            false, false, false, false, true, true, winner.TeamDistributionApproved,
            SpawnX, SpawnY, SpawnZ, winner.DistanceToSpot, winner.PlannedCtSectors, winner.ResultingCtSectors,
            backend, commitSnapshot: winner.CommitSnapshot, preparedRoute: winner.PreparedRoute, routeParity: winner.RouteParity,
            requirePreparedCandidateRoute: true, precomputedStabilityOverride: winner.StabilityCount,
            top5AlternativeUsed: winner.Top5AlternativeUsed, top5OriginalRank1SpotId: winner.OriginalRank1SpotId,
            candidateOrderRankInCycle: 1, cycleEligibleCtCount: selection.EligibleCount, preparedRouteCacheHit: winner.CacheHit);

        Assert.Equal(AuthorityHandoffState.COMMITTED, tx.State);
        Assert.Single(backend.HandoffAttemptSlots);
        Assert.Equal(winner.BotSlot, backend.HandoffAttemptSlots[0]);
        Assert.Equal(1, coord.CommittedGrantCount);
    }

    // ---------------------------------------------------------------- 20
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
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_authority_route_binding_v1/ct_single_authority_route_binding_final_report.md",
             "7bfe759acd0f322d074bb46d75b6f5d12c6b9e06e9079b3bb6a89132226b2693"),
            ("training_runs/positioning_v2_real_temporal/positioning_v3_candidate/ct_single_authority_route_binding_v1/short3_verification.json",
             "c0f011be698acac85869e3af6ce62b6034a74991a45ffc4e660accfcc90cf608"),
        };

        foreach (var (relPath, expected) in expectedHashes)
        {
            string full = Path.Combine(root, relPath.Replace('/', Path.DirectorySeparatorChar));
            Assert.True(File.Exists(full), $"Ausente: {relPath}");
            string actual = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(full))).ToLowerInvariant();
            Assert.Equal(expected, actual);
        }
    }

    // -------------------------------- Probe do catalogo de rotas CT certificadas para auditoria e simulacao
    [Fact]
    public void DumpCertifiedCtRouteCatalogForArtifacts()
    {
        var nav = LoadMirageNav();
        var spots = LoadMirageSpots();

        var entries = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (string spotId in OpeningRouteCanaryAllowlist.CtAllowedSpots.OrderBy(x => x, StringComparer.Ordinal))
        {
            if (!spots.TryGetValue(spotId, out var meta)) continue;
            bool built = PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
                meta.Id, meta.Sector, meta.X, meta.Y, meta.Z, meta.X, meta.Y, meta.Z,
                nav, out var route, out string failReason);
            if (!built || route == null)
            {
                entries[spotId] = new
                {
                    spot_id = spotId,
                    sector = meta.Sector,
                    canonical_sector = CanonicalSectorNormalizer.ToCanonicalString(CanonicalSectorNormalizer.NormalizeSpotSector(meta.Id, meta.Sector)),
                    in_authoritative_canary_mask = IndexOfSpot(spotId) >= 0 && PositioningTransformerV3Service.AuthoritativeCanaryMask[IndexOfSpot(spotId)],
                    certified = false,
                    failure_reason = failReason
                };
                continue;
            }

            var parity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(route, nav, meta.Sector, meta.X, meta.Y, meta.Z);
            double internalUnits = 0.0;
            for (int i = 1; i < route.Waypoints.Count; i++)
            {
                var a = route.Waypoints[i - 1];
                var b = route.Waypoints[i];
                internalUnits += Math.Sqrt((b.X - a.X) * (b.X - a.X) + (b.Y - a.Y) * (b.Y - a.Y) + (b.Z - a.Z) * (b.Z - a.Z));
            }
            var wp0 = route.Waypoints[0];

            // Regra de bloqueio do plano: b_short_pillar_bomb_control nao pode mudar hashes!
            if (spotId == "b_short_pillar_bomb_control")
            {
                Assert.Equal(21, route.Waypoints.Count);
                Assert.Equal("606e41a72464923b2b542f2787b7180d33c6b41042fd0b0404b33b60bd0cb7e8", route.WaypointSequenceSha256);
                Assert.Equal("dc47d8f012a4a680184ef5cb3b69c80bf77ae36650b9f2b406d544ca7be0545e", route.CandidateRouteSha256);
            }

            entries[spotId] = new
            {
                spot_id = spotId,
                sector = meta.Sector,
                canonical_sector = CanonicalSectorNormalizer.ToCanonicalString(CanonicalSectorNormalizer.NormalizeSpotSector(meta.Id, meta.Sector)),
                in_authoritative_canary_mask = IndexOfSpot(spotId) >= 0 && PositioningTransformerV3Service.AuthoritativeCanaryMask[IndexOfSpot(spotId)],
                certified = true,
                route_parity = parity.RouteParity,
                route_id = route.RouteId,
                route_version = route.RouteVersion,
                allowed_corridor = route.AllowedCorridor,
                waypoint_count = route.Waypoints.Count,
                waypoint_sequence_sha256 = route.WaypointSequenceSha256,
                candidate_route_sha256 = route.CandidateRouteSha256,
                candidate_route_applied = route.CandidateRouteApplied,
                route_certification_summary = route.RouteCertificationSummary,
                first_waypoint = route.FirstWaypoint,
                final_waypoint = route.FinalWaypoint,
                blocked_areas = route.BlockedAreas,
                blocked_edges = route.BlockedEdges,
                wp0 = new { x = wp0.X, y = wp0.Y, z = wp0.Z, name = wp0.Name },
                internal_polyline_units = Math.Round(internalUnits, 3)
            };
        }

        string outDir = Path.Combine(RepoRoot(), "training_runs", "positioning_v2_real_temporal",
            "positioning_v3_candidate", "ct_single_admission_to_canary_v1");
        Directory.CreateDirectory(outDir);
        File.WriteAllText(
            Path.Combine(outDir, "route_parity_catalog.json"),
            JsonSerializer.Serialize(new
            {
                marco = "2B.10.17.6",
                generated_by = "PositioningV3AdmissionToCanary2B1017_6Tests.DumpCertifiedCtRouteCatalogForArtifacts",
                nature = "REAL",
                routes = entries
            }, new JsonSerializerOptions { WriteIndented = true }));
    }
}
