using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

/// <summary>
/// Contexto imutavel usado como chave/invalidador do cache de rotas preparadas por ciclo/round.
/// Qualquer mudanca estrutural invalida imediatamente o cache para evitar reutilizacao obsoleta.
/// </summary>
public sealed record PreparedRouteCacheContext
{
    public long RuntimeRoundId { get; init; }
    public int BotSlot { get; init; }
    public string UtilitySectorCanonical { get; init; } = "UNKNOWN";
    public string TargetSpotId { get; init; } = string.Empty;
    public string TargetSector { get; init; } = string.Empty;
    public int PlanRevision { get; init; }
    public int RoleRevision { get; init; }
    public string UtilityRole { get; init; } = string.Empty;
    public bool SpotOccupied { get; init; }
    public bool SpotReachable { get; init; }
    public string RouteVersion { get; init; } = PreparedNeuralRoute.CurrentRouteVersion;
    public float StartX { get; init; }
    public float StartY { get; init; }
    public float StartZ { get; init; }
    public float TargetX { get; init; }
    public float TargetY { get; init; }
    public float TargetZ { get; init; }
    public int GrantStartAreaId { get; init; } = -1;
    public string FirstWaypointName { get; init; } = string.Empty;
    public int UtilityAreaId { get; init; } = -1;
}

public sealed record PreparedRouteCacheLookupResult
{
    public bool Success { get; init; }
    public bool CacheHit { get; init; }
    public bool Invalidated { get; init; }
    public string InvalidationReason { get; init; } = string.Empty;
    public string FailureReason { get; init; } = string.Empty;
    public PreparedNeuralRoute? Route { get; init; }
    public DiagnosticRouteParityResult? Parity { get; init; }
}

/// <summary>
/// Cache somente-leitura de PreparedNeuralRoute + certificacao + paridade por ciclo/round.
/// Nunca libera Utility, nunca adquire lease e nunca contabiliza grants.
/// </summary>
public sealed class PreparedRouteCache
{
    public const float PositionInvalidationToleranceUnits = 24.0f;

    private sealed class CacheEntry
    {
        public PreparedRouteCacheContext Context { get; init; } = new();
        public PreparedNeuralRoute Route { get; init; } = new();
        public DiagnosticRouteParityResult Parity { get; init; } = new();
    }

    private readonly object _gate = new();
    private readonly Dictionary<(long RoundId, int BotSlot, string SpotId), CacheEntry> _entries = new();
    private readonly Dictionary<string, int> _invalidationCounts = new(StringComparer.Ordinal);

    public int HitCount { get; private set; }
    public int MissCount { get; private set; }
    public int InvalidationCount { get; private set; }

    public IReadOnlyDictionary<string, int> GetInvalidationReasonsSnapshot()
    {
        lock (_gate)
        {
            return new Dictionary<string, int>(_invalidationCounts, StringComparer.Ordinal);
        }
    }

    public int EntryCount
    {
        get
        {
            lock (_gate)
            {
                return _entries.Count;
            }
        }
    }

    public void ClearRound(long runtimeRoundId)
    {
        lock (_gate)
        {
            var keys = _entries.Keys.Where(k => k.RoundId == runtimeRoundId).ToList();
            foreach (var k in keys)
            {
                _entries.Remove(k);
            }
        }
    }

    public void ClearAll()
    {
        lock (_gate)
        {
            _entries.Clear();
        }
    }

    public PreparedRouteCacheLookupResult TryGetOrBuild(
        PreparedRouteCacheContext ctx,
        NavMeshGraph? navMesh,
        Func<PreparedRouteCacheContext, NavMeshGraph?, (bool Ok, PreparedNeuralRoute? Route, DiagnosticRouteParityResult? Parity, string FailureReason)>? builderOverride = null)
    {
        if (ctx == null || string.IsNullOrWhiteSpace(ctx.TargetSpotId))
        {
            return new PreparedRouteCacheLookupResult
            {
                Success = false,
                FailureReason = "INVALID_CACHE_CONTEXT"
            };
        }

        var key = (ctx.RuntimeRoundId, ctx.BotSlot, ctx.TargetSpotId.Trim().ToLowerInvariant());
        bool invalidated = false;
        string invalidationReason = string.Empty;

        lock (_gate)
        {
            if (_entries.TryGetValue(key, out var cached))
            {
                string? inv = DetectInvalidationReason(cached.Context, ctx);
                if (inv == null)
                {
                    HitCount++;
                    var adjustedRoute = RecalculateFromStart(cached.Route, ctx.StartX, ctx.StartY, ctx.StartZ);
                    return new PreparedRouteCacheLookupResult
                    {
                        Success = true,
                        CacheHit = true,
                        Invalidated = false,
                        Route = adjustedRoute,
                        Parity = cached.Parity
                    };
                }

                invalidated = true;
                invalidationReason = inv;
                InvalidationCount++;
                _invalidationCounts[inv] = _invalidationCounts.TryGetValue(inv, out int cur) ? cur + 1 : 1;
                _entries.Remove(key);
            }

            MissCount++;
        }

        PreparedNeuralRoute? builtRoute = null;
        DiagnosticRouteParityResult? builtParity = null;
        string failReason = string.Empty;
        bool ok;

        if (builderOverride != null)
        {
            (ok, builtRoute, builtParity, failReason) = builderOverride(ctx, navMesh);
        }
        else
        {
            ok = PreparedNeuralRouteBuilder.TryBuildCtCandidateRoute(
                ctx.TargetSpotId,
                ctx.TargetSector,
                ctx.StartX, ctx.StartY, ctx.StartZ,
                ctx.TargetX, ctx.TargetY, ctx.TargetZ,
                navMesh,
                out builtRoute,
                out failReason);
            if (ok && builtRoute != null)
            {
                builtParity = DiagnosticRouteParity.VerifyAgainstCanonicalReplayReference(
                    builtRoute, navMesh, ctx.TargetSector, ctx.TargetX, ctx.TargetY, ctx.TargetZ);
            }
        }

        if (!ok || builtRoute == null || !builtRoute.IsValidForBinding || builtParity == null || !builtParity.RouteParity)
        {
            string reason = !string.IsNullOrWhiteSpace(failReason)
                ? failReason
                : (builtParity != null && !builtParity.RouteParity
                    ? "ROUTE_PARITY_FAILED:" + builtParity.FailureReason
                    : "PREPARED_ROUTE_BUILD_FAILED");
            return new PreparedRouteCacheLookupResult
            {
                Success = false,
                CacheHit = false,
                Invalidated = invalidated,
                InvalidationReason = invalidationReason,
                FailureReason = reason,
                Route = builtRoute,
                Parity = builtParity
            };
        }

        lock (_gate)
        {
            _entries[key] = new CacheEntry
            {
                Context = ctx,
                Route = builtRoute,
                Parity = builtParity
            };
        }

        return new PreparedRouteCacheLookupResult
        {
            Success = true,
            CacheHit = false,
            Invalidated = invalidated,
            InvalidationReason = invalidationReason,
            Route = builtRoute,
            Parity = builtParity
        };
    }

    public static string? DetectInvalidationReason(PreparedRouteCacheContext prev, PreparedRouteCacheContext cur)
    {
        if (prev.RuntimeRoundId != cur.RuntimeRoundId) return "ROUND_CHANGED";
        if (!string.Equals(prev.UtilitySectorCanonical, cur.UtilitySectorCanonical, StringComparison.OrdinalIgnoreCase))
            return "UTILITY_SECTOR_CHANGED";
        if (!string.Equals(prev.TargetSpotId, cur.TargetSpotId, StringComparison.OrdinalIgnoreCase))
            return "SPOT_CHANGED";
        if (prev.PlanRevision != cur.PlanRevision) return "PLAN_CHANGED";
        if (prev.RoleRevision != cur.RoleRevision || !string.Equals(prev.UtilityRole, cur.UtilityRole, StringComparison.OrdinalIgnoreCase))
            return "ROLE_CHANGED";
        if (prev.SpotOccupied != cur.SpotOccupied) return "OCCUPANCY_CHANGED";
        if (prev.SpotReachable != cur.SpotReachable) return "REACHABILITY_CHANGED";
        if (prev.GrantStartAreaId != cur.GrantStartAreaId) return "START_AREA_CHANGED";
        if (!string.Equals(prev.FirstWaypointName, cur.FirstWaypointName, StringComparison.Ordinal))
            return "FIRST_WAYPOINT_CHANGED";
        if (prev.UtilityAreaId != cur.UtilityAreaId) return "UTILITY_AREA_CHANGED";
        if (!string.Equals(prev.RouteVersion, cur.RouteVersion, StringComparison.Ordinal))
            return "ROUTE_VERSION_CHANGED";

        float dx = cur.StartX - prev.StartX;
        float dy = cur.StartY - prev.StartY;
        float dz = cur.StartZ - prev.StartZ;
        double shift = Math.Sqrt(dx * dx + dy * dy + dz * dz);
        if (shift > PositionInvalidationToleranceUnits)
            return "POSITION_SHIFT_EXCEEDED";

        return null;
    }

    private static PreparedNeuralRoute RecalculateFromStart(PreparedNeuralRoute cached, float startX, float startY, float startZ)
    {
        if (cached.Waypoints == null || cached.Waypoints.Count == 0)
            return cached;

        double total = 0.0;
        float px = startX, py = startY, pz = startZ;
        foreach (var w in cached.Waypoints)
        {
            double dx = w.X - px;
            double dy = w.Y - py;
            double dz = w.Z - pz;
            total += Math.Sqrt(dx * dx + dy * dy + dz * dz);
            px = w.X;
            py = w.Y;
            pz = w.Z;
        }
        double expSec = Math.Max(2.0, total / 235.0);
        return new PreparedNeuralRoute
        {
            RouteId = cached.RouteId,
            RouteVersion = cached.RouteVersion,
            TargetSpotId = cached.TargetSpotId,
            TargetSector = cached.TargetSector,
            AllowedCorridor = cached.AllowedCorridor,
            ForbiddenCorridors = cached.ForbiddenCorridors,
            Waypoints = cached.Waypoints,
            TransitionWaypoints = cached.TransitionWaypoints,
            WaypointSequenceSha256 = cached.WaypointSequenceSha256,
            CandidateRouteSha256 = cached.CandidateRouteSha256,
            CandidateRouteApplied = cached.CandidateRouteApplied,
            RouteSource = cached.RouteSource,
            RouteBuilder = cached.RouteBuilder,
            SegmentCertification = cached.SegmentCertification,
            RouteCertificationSummary = cached.RouteCertificationSummary,
            BlockedAreas = cached.BlockedAreas,
            BlockedEdges = cached.BlockedEdges,
            BlockedAreasSet = cached.BlockedAreasSet,
            FirstWaypoint = cached.FirstWaypoint,
            FinalWaypoint = cached.FinalWaypoint,
            ExpectedDistance = Math.Round(total, 1),
            ExpectedDuration = TimeSpan.FromSeconds(expSec),
            DeadlineSeconds = cached.DeadlineSeconds,
            KnifeAllowedUntil = cached.KnifeAllowedUntil,
            WeaponReadyWaypoint = cached.WeaponReadyWaypoint,
            FirstThreatLine = cached.FirstThreatLine,
            FirstPreaimTarget = cached.FirstPreaimTarget,
            ConflictGroup = cached.ConflictGroup
        };
    }
}

public sealed class CtAdmissionCandidateEvaluation
{
    public int BotSlot { get; init; }
    public string PlayerPseudonym { get; init; } = string.Empty;
    public string UtilitySector { get; init; } = "UNKNOWN";
    public string UtilitySpot { get; init; } = "UNKNOWN";
    public string AllowedSector { get; init; } = "UNKNOWN";
    public int SelectedSpotIndex { get; init; } = -1;
    public string SelectedSpotId { get; init; } = PositioningTransformerV3Service.NoValidCandidateCode;
    public string SelectedSector { get; init; } = "UNKNOWN";
    public string OriginalRank1SpotId { get; init; } = PositioningTransformerV3Service.NoValidCandidateCode;
    public bool Top5AlternativeUsed { get; init; }
    public PlanPreservingRerankReport EffectiveRerank { get; init; } = new();
    public CommitTriggerSnapshot CommitSnapshot { get; init; } = new();
    public UtilityFallbackSnapshot FallbackSnapshot { get; init; } = new();
    public PreparedNeuralRoute? PreparedRoute { get; init; }
    public DiagnosticRouteParityResult? RouteParity { get; init; }
    public double ExpectedRouteDurationMs { get; init; }
    public double AvailableRouteTimeMs { get; init; }
    public double RouteBudgetMarginMs { get; init; } = double.NegativeInfinity;
    public double JointScoreMargin { get; init; }
    public double SpotConfidence { get; init; }
    public int StabilityCount { get; init; }
    public int GlobalRank { get; init; } = int.MaxValue;
    public bool RoleCompatible { get; init; }
    public bool SpotOccupied { get; init; }
    public bool RouteCertified { get; init; }
    public bool SpotReachable { get; init; }
    public double DistanceToSpot { get; init; } = -1.0;
    public IReadOnlyList<string> PlannedCtSectors { get; init; } = Array.Empty<string>();
    public IReadOnlyList<string> ResultingCtSectors { get; init; } = Array.Empty<string>();
    public bool TeamDistributionApproved { get; init; }
    public bool CacheHit { get; init; }
    public bool CacheInvalidated { get; init; }
    public string CacheInvalidationReason { get; init; } = string.Empty;
    public int EvaluationOrderIndex { get; init; }
    public bool AllGatesPassed { get; init; }
    public string RejectionReason { get; init; } = string.Empty;
}

public sealed class CtCycleSelectionResult
{
    public int TotalEvaluatedCount { get; init; }
    public int EligibleCount { get; init; }
    public CtAdmissionCandidateEvaluation? Winner { get; init; }
    public IReadOnlyList<CtAdmissionCandidateEvaluation> OrderedEligible { get; init; } = Array.Empty<CtAdmissionCandidateEvaluation>();
    public IReadOnlyList<CtAdmissionCandidateEvaluation> AllEvaluated { get; init; } = Array.Empty<CtAdmissionCandidateEvaluation>();
}

public static class CtTop5AlternativeSelector
{
    public delegate string? PreConditionValidator(
        PlanPreservingRerankReport effectiveRerank,
        bool roleCompatible,
        bool spotOccupied,
        bool routeCertified,
        bool spotReachable,
        int streak,
        CommitTriggerSnapshot commitSnap,
        bool teamDistributionApproved);

    public sealed record SpotMetadata(string Id, string Sector, float X, float Y, float Z);

    /// <summary>
    /// Avalia primeiro o rank-1 do Top-5 setorial e, somente se o rank-1 falhar orcamento temporal,
    /// certificacao ou estabilidade, avalia demais opcoes sobreviventes ja presentes no Top-5 do mesmo setor.
    /// Nunca inventa spot, nunca sai do Top-5 setorial, nunca muda o setor Utility e nunca reduz thresholds.
    /// </summary>
    public static CtAdmissionCandidateEvaluation SelectBestCandidateForBot(
        long runtimeRoundId,
        int botSlot,
        string pseudo,
        float startX, float startY, float startZ,
        string utilitySector,
        string utilitySpot,
        string utilityRole,
        int planRevision,
        int roleRevision,
        PositioningV3ShadowPrediction v3Pred,
        PlanPreservingRerankReport rerank,
        SafeRedirectEvaluation safeRedirect,
        CommitTriggerSnapshot baseCommitSnap,
        UtilityFallbackSnapshot fallbackSnap,
        bool[] roleCompatBySpot,
        bool[] occBySpot,
        bool[] certBySpot,
        bool[] reachBySpot,
        IReadOnlyDictionary<string, int> streaksBySpot,
        PreparedRouteCache routeCache,
        NavMeshGraph? navMesh,
        Func<string, SpotMetadata?> spotResolver,
        Func<string, bool> evalTeamDistributionForSector,
        IReadOnlyList<string> plannedCtSectors,
        double availableRouteTimeMs,
        PreConditionValidator validatePreConditionsReadOnly,
        int evaluationOrderIndex,
        Func<PreparedRouteCacheContext, NavMeshGraph?, (bool Ok, PreparedNeuralRoute? Route, DiagnosticRouteParityResult? Parity, string FailureReason)>? routeBuilderOverride = null)
    {
        var sm5 = rerank.SectorMaskedTop5;
        string allowedSector = rerank.SectorResolution.AllowedSector;
        string utilSecCanon = CanonicalSectorNormalizer.ToCanonicalString(
            CanonicalSectorNormalizer.Normalize(utilitySector));

        var pool = new List<RestrictedCandidateSpot>();
        if (sm5.SurvivingCandidates != null && sm5.SurvivingCandidates.Count > 0)
        {
            pool.AddRange(sm5.SurvivingCandidates);
        }
        else if (sm5.HasCandidate && sm5.SelectedSpotIndex >= 0)
        {
            pool.Add(new RestrictedCandidateSpot
            {
                SpotIndex = sm5.SelectedSpotIndex,
                SpotId = sm5.SelectedSpotId,
                Sector = sm5.SelectedSector,
                GlobalRank = sm5.GlobalRank,
                GlobalProbability = sm5.GlobalProbability,
                SectorRenormalizedProbability = sm5.SectorRenormalizedProbability
            });
        }

        if (pool.Count == 0)
        {
            int fallbackStreak = streaksBySpot.TryGetValue(sm5.SelectedSpotId, out int fs) ? fs : 0;
            bool distOk = evalTeamDistributionForSector(utilitySector);
            string? rej = validatePreConditionsReadOnly(
                rerank, false, false, false, false, fallbackStreak, baseCommitSnap, distOk);
            return new CtAdmissionCandidateEvaluation
            {
                BotSlot = botSlot,
                PlayerPseudonym = pseudo,
                UtilitySector = utilitySector,
                UtilitySpot = utilitySpot,
                AllowedSector = allowedSector,
                OriginalRank1SpotId = sm5.SelectedSpotId,
                EffectiveRerank = rerank,
                CommitSnapshot = baseCommitSnap,
                FallbackSnapshot = fallbackSnap,
                AvailableRouteTimeMs = availableRouteTimeMs,
                JointScoreMargin = v3Pred.JointScoreMargin,
                SpotConfidence = v3Pred.DecodedSpotMaskedProbability,
                StabilityCount = fallbackStreak,
                PlannedCtSectors = plannedCtSectors,
                ResultingCtSectors = plannedCtSectors,
                TeamDistributionApproved = distOk,
                EvaluationOrderIndex = evaluationOrderIndex,
                AllGatesPassed = false,
                RejectionReason = string.IsNullOrWhiteSpace(rej) ? "NO_CANDIDATE_IN_SECTOR_TOP5" : rej
            };
        }

        string originalRank1SpotId = pool[0].SpotId;
        CtAdmissionCandidateEvaluation? baselineRank0 = null;
        var viableAlternatives = new List<CtAdmissionCandidateEvaluation>();

        for (int idx = 0; idx < pool.Count; idx++)
        {
            var cand = pool[idx];
            int sIdx = cand.SpotIndex;
            string sid = cand.SpotId;

            if (sIdx < 0 || sIdx >= PositioningTransformerV3Service.SpotCount)
                continue;

            // Garantia absoluta de invariantes: spot dentro da CanaryMask e mesmo setor Utility.
            if (!PositioningTransformerV3Service.AuthoritativeCanaryMask[sIdx])
                continue;

            CanonicalSector candSecCanon = CanonicalSectorNormalizer.NormalizeSpotSector(
                sid, PositioningTransformerV3Service.CatalogMacros[sIdx]);
            CanonicalSector allowedCanon = rerank.SectorResolution.AllowedCanonicalSector;
            if (allowedCanon == CanonicalSector.Unknown || candSecCanon != allowedCanon)
                continue;

            bool roleOk = sIdx < roleCompatBySpot.Length && roleCompatBySpot[sIdx];
            bool occ = sIdx < occBySpot.Length && occBySpot[sIdx];
            bool reach = sIdx < reachBySpot.Length && reachBySpot[sIdx];
            bool baseCert = sIdx < certBySpot.Length && certBySpot[sIdx];

            var meta = spotResolver(sid);
            double distToSpot = meta != null
                ? Math.Sqrt(Math.Pow(startX - meta.X, 2) + Math.Pow(startY - meta.Y, 2) + Math.Pow(startZ - meta.Z, 2))
                : -1.0;

            PreparedRouteCacheLookupResult cacheRes;
            if (meta != null)
            {
                var cacheCtx = new PreparedRouteCacheContext
                {
                    RuntimeRoundId = runtimeRoundId,
                    BotSlot = botSlot,
                    UtilitySectorCanonical = utilSecCanon,
                    TargetSpotId = sid,
                    TargetSector = meta.Sector,
                    PlanRevision = planRevision,
                    RoleRevision = roleRevision,
                    UtilityRole = utilityRole,
                    SpotOccupied = occ,
                    SpotReachable = reach,
                    RouteVersion = PreparedNeuralRoute.CurrentRouteVersion,
                    StartX = startX, StartY = startY, StartZ = startZ,
                    TargetX = meta.X, TargetY = meta.Y, TargetZ = meta.Z,
                    GrantStartAreaId = navMesh != null
                        ? navMesh.ProjectPoint(startX, startY, startZ, 120f).AreaId
                        : -1,
                    UtilityAreaId = PositioningV3AdmissionAreaResolver.ResolveUtilityArea(navMesh, spotResolver, utilitySpot),
                };
                cacheRes = routeCache.TryGetOrBuild(cacheCtx, navMesh, routeBuilderOverride);
            }
            else
            {
                cacheRes = new PreparedRouteCacheLookupResult
                {
                    Success = false,
                    FailureReason = "SPOT_METADATA_MISSING"
                };
            }

            var prepared = cacheRes.Route;
            var parity = cacheRes.Parity;
            bool certOk = baseCert
                && prepared != null
                && prepared.IsValidForBinding
                && prepared.SegmentCertification.AllCertified
                && prepared.SegmentCertification.FinalSegmentCertified;

            double expDist = prepared != null ? prepared.ExpectedDistance : distToSpot;
            double expDurMs = prepared != null ? prepared.ExpectedDurationMs : 0.0;
            int totalWps = prepared != null ? prepared.Waypoints.Count : 0;
            double budgetMarginMs = PositioningV3CtSingleAuthorityCoordinator.ComputeRouteBudgetMarginMs(expDurMs, availableRouteTimeMs);

            var effCommitSnap = baseCommitSnap with
            {
                ExpectedRouteDurationMs = expDurMs,
                AvailableRouteTimeMs = availableRouteTimeMs,
                InitialNavDistance = expDist,
                TargetX = meta?.X ?? 0f,
                TargetY = meta?.Y ?? 0f,
                TargetZ = meta?.Z ?? 0f,
                TotalWaypoints = totalWps,
                OccupiedAtGrant = occ
            };

            var effSm5 = new RestrictedRankingResult
            {
                Method = sm5.Method,
                K = sm5.K,
                HasCandidate = true,
                SelectedSpotIndex = cand.SpotIndex,
                SelectedSpotId = cand.SpotId,
                SelectedSector = cand.Sector,
                GlobalRank = cand.GlobalRank,
                GlobalProbability = cand.GlobalProbability,
                SectorRenormalizedProbability = cand.SectorRenormalizedProbability,
                SacrificeVsGlobalTop1 = idx == 0 ? sm5.SacrificeVsGlobalTop1 : Math.Max(0f, sm5.GlobalProbability + sm5.SacrificeVsGlobalTop1 - cand.GlobalProbability),
                CandidatesEvaluatedInTopK = sm5.CandidatesEvaluatedInTopK,
                CandidatesSurviving = sm5.CandidatesSurviving,
                SurvivingCandidates = sm5.SurvivingCandidates,
                RejectionReason = string.Empty,
                FallbackToUtility = false
            };

            var effRerank = new PlanPreservingRerankReport
            {
                SectorResolution = rerank.SectorResolution,
                GlobalTop3ThenFilter = rerank.GlobalTop3ThenFilter,
                GlobalTop5ThenFilter = rerank.GlobalTop5ThenFilter,
                SectorMaskedTop3 = rerank.SectorMaskedTop3,
                SectorMaskedTop5 = effSm5
            };

            var resultingSectors = new List<string>(plannedCtSectors);
            if (resultingSectors.Count > 0) resultingSectors[0] = effSm5.SelectedSector;
            bool distApproved = evalTeamDistributionForSector(effSm5.SelectedSector);
            int streak = streaksBySpot.TryGetValue(sid, out int stVal) ? stVal : 1;

            string? rej = validatePreConditionsReadOnly(
                effRerank, roleOk, occ, certOk, reach, streak, effCommitSnap, distApproved);

            if (rej == null && !cacheRes.Success)
                rej = string.IsNullOrWhiteSpace(cacheRes.FailureReason) ? "PREPARED_ROUTE_BUILD_FAILED" : cacheRes.FailureReason;
            if (rej == null && (parity == null || !parity.RouteParity))
                rej = "ROUTE_PARITY_FAILED:" + (parity?.FailureReason ?? "PARITY_NOT_EVALUATED");
            if (rej == null && (!double.IsFinite(budgetMarginMs) || budgetMarginMs < 0.0))
                rej = "POSITIONING_V3_GRANT_TIME_BUDGET_INSUFFICIENT";

            var evalItem = new CtAdmissionCandidateEvaluation
            {
                BotSlot = botSlot,
                PlayerPseudonym = pseudo,
                UtilitySector = utilitySector,
                UtilitySpot = utilitySpot,
                AllowedSector = allowedSector,
                SelectedSpotIndex = cand.SpotIndex,
                SelectedSpotId = cand.SpotId,
                SelectedSector = cand.Sector,
                OriginalRank1SpotId = originalRank1SpotId,
                Top5AlternativeUsed = idx > 0,
                EffectiveRerank = effRerank,
                CommitSnapshot = effCommitSnap,
                FallbackSnapshot = fallbackSnap,
                PreparedRoute = prepared,
                RouteParity = parity,
                ExpectedRouteDurationMs = expDurMs,
                AvailableRouteTimeMs = availableRouteTimeMs,
                RouteBudgetMarginMs = budgetMarginMs,
                JointScoreMargin = v3Pred.JointScoreMargin,
                SpotConfidence = v3Pred.DecodedSpotMaskedProbability,
                StabilityCount = streak,
                GlobalRank = cand.GlobalRank > 0 ? cand.GlobalRank : int.MaxValue,
                RoleCompatible = roleOk,
                SpotOccupied = occ,
                RouteCertified = certOk,
                SpotReachable = reach,
                DistanceToSpot = distToSpot,
                PlannedCtSectors = plannedCtSectors,
                ResultingCtSectors = resultingSectors,
                TeamDistributionApproved = distApproved,
                CacheHit = cacheRes.CacheHit,
                CacheInvalidated = cacheRes.Invalidated,
                CacheInvalidationReason = cacheRes.InvalidationReason,
                EvaluationOrderIndex = evaluationOrderIndex,
                AllGatesPassed = rej == null,
                RejectionReason = rej ?? string.Empty
            };

            if (idx == 0)
            {
                baselineRank0 = evalItem;
                // Fase B #5: se rank-1 ja passa integralmente (inclusive orcamento), mantem rank-1 para este bot.
                if (evalItem.AllGatesPassed)
                {
                    return evalItem;
                }
            }
            else if (evalItem.AllGatesPassed)
            {
                viableAlternatives.Add(evalItem);
            }
        }

        if (viableAlternatives.Count > 0)
        {
            return viableAlternatives
                .OrderByDescending(e => e.RouteBudgetMarginMs)
                .ThenBy(e => e.ExpectedRouteDurationMs)
                .ThenByDescending(e => e.EffectiveRerank.SectorMaskedTop5.GlobalProbability)
                .ThenByDescending(e => e.StabilityCount)
                .ThenBy(e => e.GlobalRank)
                .First();
        }

        return baselineRank0 ?? new CtAdmissionCandidateEvaluation
        {
            BotSlot = botSlot,
            PlayerPseudonym = pseudo,
            UtilitySector = utilitySector,
            UtilitySpot = utilitySpot,
            AllowedSector = allowedSector,
            OriginalRank1SpotId = originalRank1SpotId,
            EffectiveRerank = rerank,
            CommitSnapshot = baseCommitSnap,
            FallbackSnapshot = fallbackSnap,
            AvailableRouteTimeMs = availableRouteTimeMs,
            EvaluationOrderIndex = evaluationOrderIndex,
            AllGatesPassed = false,
            RejectionReason = "NO_CANDIDATE_IN_SECTOR_TOP5"
        };
    }
}

public static class CtCycleCandidateRanker
{
    public const string LostByCandidateOrderReason = "LOST_BY_CANDIDATE_ORDER";

    /// <summary>
    /// Avalia TODOS os CTs coletados no ciclo e escolhe exatamente o candidato viavel com maior
    /// RouteBudgetMarginMs (e desempates deterministicos da Fase B #1). Nunca concede por ordem de slot.
    /// </summary>
    public static CtCycleSelectionResult RankEligibleCandidates(IReadOnlyList<CtAdmissionCandidateEvaluation> evals)
    {
        if (evals == null || evals.Count == 0)
        {
            return new CtCycleSelectionResult();
        }

        var eligible = evals
            .Where(e => e.AllGatesPassed
                && double.IsFinite(e.RouteBudgetMarginMs)
                && e.RouteBudgetMarginMs >= 0.0
                && e.PreparedRoute != null
                && e.PreparedRoute.IsValidForBinding
                && e.RouteParity != null
                && e.RouteParity.RouteParity)
            .OrderByDescending(e => e.RouteBudgetMarginMs)
            .ThenBy(e => e.ExpectedRouteDurationMs)
            .ThenByDescending(e => e.JointScoreMargin)
            .ThenByDescending(e => e.SpotConfidence)
            .ThenByDescending(e => e.StabilityCount)
            .ThenBy(e => e.GlobalRank)
            .ThenBy(e => e.BotSlot)
            .ToList();

        return new CtCycleSelectionResult
        {
            TotalEvaluatedCount = evals.Count,
            EligibleCount = eligible.Count,
            Winner = eligible.Count > 0 ? eligible[0] : null,
            OrderedEligible = eligible,
            AllEvaluated = evals
        };
    }
}

/// <summary>Resolve a area NavMesh do destino Utility para a chave de invalidacao de cache.</summary>
public static class PositioningV3AdmissionAreaResolver
{
    public static int ResolveUtilityArea(
        NavMeshGraph? navMesh,
        Func<string, CtTop5AlternativeSelector.SpotMetadata?> spotResolver,
        string utilitySpot)
    {
        if (navMesh == null || string.IsNullOrWhiteSpace(utilitySpot)) return -1;
        var meta = spotResolver(utilitySpot);
        if (meta == null) return -1;
        return navMesh.ProjectPoint(meta.X, meta.Y, meta.Z, 120f).AreaId;
    }
}