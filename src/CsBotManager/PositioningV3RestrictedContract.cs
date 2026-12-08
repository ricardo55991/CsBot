using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

public enum SafeRedirectSessionStatus
{
    OPENING_SESSION_ACTIVE_AND_SAFE,
    OPENING_SESSION_ACTIVE_BUT_UNSAFE,
    OPENING_SESSION_ALREADY_COMPLETED,
    OPENING_SESSION_MISSING,
    OPENING_SESSION_CONTEXT_UNKNOWN
}

public sealed record SafeRedirectInputState
{
    public bool OpeningSessionExists { get; init; }
    public bool OpeningSessionCompleted { get; init; }
    public bool DynamicContextKnown { get; init; }
    public bool OpeningRouteActive { get; init; }
    public string ExecutorState { get; init; } = CanaryExecutorState.NotStarted;
    public bool PortalTraversalPending { get; init; }
    public bool PortalCleared { get; init; }
    public bool QueueWaitActive { get; init; }
    public bool QueueHoldCritical { get; init; }
    public bool RecoveryActive { get; init; }
    public bool StepTransitionActive { get; init; }
    public string LastBlockCause { get; init; } = BlockCause.None;
    public int BlockedDurationMs { get; init; }
    public bool SafeRedirectPointPassed { get; init; }
    public bool HasContact { get; init; }
    public bool TookDamage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }
    public bool PlanChangedRecently { get; init; }
    public bool RoleChangedRecently { get; init; }
    public bool SpotReachable { get; init; }
    public bool RouteCertified { get; init; }
}

public sealed record SafeRedirectEvaluation
{
    public SafeRedirectSessionStatus Status { get; init; }
    public bool SafeToRedirect { get; init; }
    public bool CountsForRedirectGate => Status == SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE;
    public string ShadowEventTag => SafeToRedirect ? "SAFE_REDIRECT_ELIGIBLE_SHADOW" : "SAFE_REDIRECT_INELIGIBLE";
    public string[] BlockingReasons { get; init; } = Array.Empty<string>();
}

public static class PositioningV3SafeRedirectEvaluator
{
    public static SafeRedirectEvaluation Evaluate(SafeRedirectInputState s)
    {
        if (s == null || !s.OpeningSessionExists)
        {
            return new SafeRedirectEvaluation
            {
                Status = SafeRedirectSessionStatus.OPENING_SESSION_MISSING,
                SafeToRedirect = false,
                BlockingReasons = new[] { "OPENING_SESSION_MISSING" }
            };
        }

        if (s.OpeningSessionCompleted)
        {
            return new SafeRedirectEvaluation
            {
                Status = SafeRedirectSessionStatus.OPENING_SESSION_ALREADY_COMPLETED,
                SafeToRedirect = false,
                BlockingReasons = new[] { "OPENING_SESSION_ALREADY_COMPLETED" }
            };
        }

        if (!s.DynamicContextKnown)
        {
            return new SafeRedirectEvaluation
            {
                Status = SafeRedirectSessionStatus.OPENING_SESSION_CONTEXT_UNKNOWN,
                SafeToRedirect = false,
                BlockingReasons = new[] { "OPENING_SESSION_CONTEXT_UNKNOWN" }
            };
        }

        var blocks = new List<string>();
        if (!s.OpeningRouteActive) blocks.Add("OPENING_ROUTE_NOT_ACTIVE");

        bool execSafe = s.ExecutorState is CanaryExecutorState.CommandDispatched
            or CanaryExecutorState.Moving
            or CanaryExecutorState.WaypointReached
            or CanaryExecutorState.NextWaypoint;
        if (!execSafe) blocks.Add($"EXECUTOR_STATE:{s.ExecutorState}");

        bool blockSafe = s.LastBlockCause is BlockCause.None or BlockCause.TeammateCongestion;
        if (!blockSafe) blocks.Add($"BLOCK_CAUSE:{s.LastBlockCause}");

        if (s.BlockedDurationMs >= 800) blocks.Add("BLOCKED_DURATION_GE_800MS");
        if (s.PortalTraversalPending) blocks.Add("PORTAL_TRAVERSAL_PENDING");
        if (!s.PortalCleared) blocks.Add("PORTAL_NOT_CLEARED");
        if (s.QueueHoldCritical) blocks.Add("QUEUE_HOLD_CRITICAL");
        if (s.RecoveryActive) blocks.Add("RECOVERY_ACTIVE");
        if (s.StepTransitionActive) blocks.Add("STEP_TRANSITION_ACTIVE");
        if (s.SafeRedirectPointPassed) blocks.Add("SAFE_REDIRECT_POINT_PASSED");
        if (s.HasContact) blocks.Add("CONTACT_ACTIVE");
        if (s.TookDamage) blocks.Add("TOOK_DAMAGE");
        if (s.HostileUtility) blocks.Add("HOSTILE_UTILITY");
        if (s.InCombat) blocks.Add("IN_COMBAT");
        if (s.PlanChangedRecently) blocks.Add("PLAN_CHANGED_RECENTLY");
        if (s.RoleChangedRecently) blocks.Add("ROLE_CHANGED_RECENTLY");
        if (!s.RouteCertified) blocks.Add("ROUTE_NOT_CERTIFIED");
        if (!s.SpotReachable) blocks.Add("SPOT_UNREACHABLE");

        if (blocks.Count > 0)
        {
            return new SafeRedirectEvaluation
            {
                Status = SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE,
                SafeToRedirect = false,
                BlockingReasons = blocks.ToArray()
            };
        }

        return new SafeRedirectEvaluation
        {
            Status = SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE,
            SafeToRedirect = true,
            BlockingReasons = Array.Empty<string>()
        };
    }
}

public sealed record AllowedSectorResolution
{
    public bool ContextValid { get; init; }
    public string AllowedSector { get; init; } = "UNKNOWN";
    public CanonicalSector AllowedCanonicalSector { get; init; } = CanonicalSector.Unknown;
    public string PlanConstraintStatus { get; init; } = "PLAN_NAMESPACE_UNRESOLVED";
    public string RejectionReason { get; init; } = string.Empty;
}

public sealed class RestrictedSpotContext
{
    public string Team { get; init; } = "CT";
    public string UtilitySector { get; init; } = "UNKNOWN";
    public string? PlanResolvedSector { get; init; }
    public bool PlanNamespaceResolved { get; init; }
    public bool[]? RoleCompatibleBySpot { get; init; }
    public bool[]? SpotOccupiedBySpot { get; init; }
    public bool[]? RouteCertifiedBySpot { get; init; }
    public bool[]? SpotReachableBySpot { get; init; }
    public bool[]? ContextualSiteAllowedBySpot { get; init; }
    public bool[]? ComplementaryBySpot { get; init; }
    public float MinStateConfidence { get; init; } = 0.0f;
    public float MinSectorConfidence { get; init; } = 0.0f;
    public float MinSpotConfidence { get; init; } = 0.0f;
    public float MinJointMargin { get; init; } = 0.0f;
    public bool TemporalStabilityPassed { get; init; } = true;
}

public sealed record RestrictedCandidateSpot
{
    public int SpotIndex { get; init; } = -1;
    public string SpotId { get; init; } = string.Empty;
    public string Sector { get; init; } = "UNKNOWN";
    public int GlobalRank { get; init; } = -1;
    public float GlobalProbability { get; init; }
    public float SectorRenormalizedProbability { get; init; }
    public double JointScore { get; init; }
}

public sealed class RestrictedRankingResult
{
    public string Method { get; init; } = string.Empty;
    public int K { get; init; }
    public bool HasCandidate { get; init; }
    public int SelectedSpotIndex { get; init; } = -1;
    public string SelectedSpotId { get; init; } = PositioningTransformerV3Service.NoValidCandidateCode;
    public string SelectedSector { get; init; } = "UNKNOWN";
    public int GlobalRank { get; init; } = -1;
    public float GlobalProbability { get; init; }
    public float SectorRenormalizedProbability { get; init; }
    public float SacrificeVsGlobalTop1 { get; init; }
    public int CandidatesEvaluatedInTopK { get; init; }
    public int CandidatesSurviving { get; init; }
    public IReadOnlyList<RestrictedCandidateSpot> SurvivingCandidates { get; init; } = Array.Empty<RestrictedCandidateSpot>();
    public string RejectionReason { get; init; } = string.Empty;
    public bool FallbackToUtility { get; init; } = true;
}

public sealed class PlanPreservingRerankReport
{
    public AllowedSectorResolution SectorResolution { get; init; } = new();
    public RestrictedRankingResult GlobalTop3ThenFilter { get; init; } = new();
    public RestrictedRankingResult GlobalTop5ThenFilter { get; init; } = new();
    public RestrictedRankingResult SectorMaskedTop3 { get; init; } = new();
    public RestrictedRankingResult SectorMaskedTop5 { get; init; } = new();
}

public static class PlanPreservingSpotReranker
{
    public const string UtilityContextUnknownCode = "NEURAL_UTILITY_CONTEXT_UNKNOWN";
    public const string PlanNamespaceUnresolvedStatus = "PLAN_NAMESPACE_UNRESOLVED";
    public const string PlanNamespaceResolvedStatus = "PLAN_NAMESPACE_RESOLVED";
    public const string UtilityPlanConflictStatus = "UTILITY_PLAN_CONFLICT";

    public static AllowedSectorResolution ResolveAllowedSector(
        string? utilitySector,
        string? planResolvedSector,
        bool planNamespaceResolved)
    {
        CanonicalSector canonUtil = CanonicalSectorNormalizer.Normalize(utilitySector);
        if (canonUtil == CanonicalSector.Unknown)
        {
            return new AllowedSectorResolution
            {
                ContextValid = false,
                AllowedSector = "UNKNOWN",
                AllowedCanonicalSector = CanonicalSector.Unknown,
                PlanConstraintStatus = "UTILITY_SECTOR_UNKNOWN",
                RejectionReason = UtilityContextUnknownCode
            };
        }
        string canonUtilStr = CanonicalSectorNormalizer.ToCanonicalString(canonUtil);

        if (!planNamespaceResolved || string.IsNullOrWhiteSpace(planResolvedSector))
        {
            return new AllowedSectorResolution
            {
                ContextValid = true,
                AllowedSector = canonUtilStr,
                AllowedCanonicalSector = canonUtil,
                PlanConstraintStatus = PlanNamespaceUnresolvedStatus,
                RejectionReason = string.Empty
            };
        }

        CanonicalSector canonPlan = CanonicalSectorNormalizer.Normalize(planResolvedSector);
        if (canonPlan == CanonicalSector.Unknown)
        {
            return new AllowedSectorResolution
            {
                ContextValid = true,
                AllowedSector = canonUtilStr,
                AllowedCanonicalSector = canonUtil,
                PlanConstraintStatus = PlanNamespaceUnresolvedStatus,
                RejectionReason = string.Empty
            };
        }

        if (canonUtil != canonPlan)
        {
            return new AllowedSectorResolution
            {
                ContextValid = false,
                AllowedSector = "UNKNOWN",
                AllowedCanonicalSector = CanonicalSector.Unknown,
                PlanConstraintStatus = UtilityPlanConflictStatus,
                RejectionReason = UtilityContextUnknownCode
            };
        }

        return new AllowedSectorResolution
        {
            ContextValid = true,
            AllowedSector = canonUtilStr,
            AllowedCanonicalSector = canonUtil,
            PlanConstraintStatus = PlanNamespaceResolvedStatus,
            RejectionReason = string.Empty
        };
    }

    public static PlanPreservingRerankReport EvaluateAll(
        PositioningV3ShadowPrediction v3Pred,
        RestrictedSpotContext ctx)
    {
        var secRes = ResolveAllowedSector(ctx.UtilitySector, ctx.PlanResolvedSector, ctx.PlanNamespaceResolved);
        return new PlanPreservingRerankReport
        {
            SectorResolution = secRes,
            GlobalTop3ThenFilter = EvaluateMethod(v3Pred, ctx, secRes, k: 3, method: "GLOBAL_TOPK_THEN_FILTER"),
            GlobalTop5ThenFilter = EvaluateMethod(v3Pred, ctx, secRes, k: 5, method: "GLOBAL_TOPK_THEN_FILTER"),
            SectorMaskedTop3 = EvaluateMethod(v3Pred, ctx, secRes, k: 3, method: "SECTOR_MASKED_TOPK"),
            SectorMaskedTop5 = EvaluateMethod(v3Pred, ctx, secRes, k: 5, method: "SECTOR_MASKED_TOPK"),
        };
    }

    private static RestrictedRankingResult EvaluateMethod(
        PositioningV3ShadowPrediction pred,
        RestrictedSpotContext ctx,
        AllowedSectorResolution secRes,
        int k,
        string method)
    {
        if (!secRes.ContextValid)
        {
            return MakeNoCandidate(method, k, UtilityContextUnknownCode);
        }

        // 1. has_valid_candidate
        if (!pred.InferenceSuccess || !pred.HasValidCandidate || pred.RawSpotProbabilities.Length != PositioningTransformerV3Service.SpotCount)
        {
            return MakeNoCandidate(method, k, PositioningTransformerV3Service.NoValidCandidateCode);
        }

        // 2. CausalStateCandidateMask (apenas 0..3)
        if (pred.DecodedStateId < 0 || pred.DecodedStateId > 3 || !PositioningTransformerV3Service.CausalStateCandidateMask[pred.DecodedStateId])
        {
            return MakeNoCandidate(method, k, "UNSUPPORTED_CAUSAL_STATE");
        }

        // 13-14. Confidence, margin & temporal stability gates
        if (pred.DecodedStateConfidence < ctx.MinStateConfidence ||
            (pred.RawNextSectorId >= 0 && pred.RawNextSectorId < pred.RawNextSectorProbabilities.Length && pred.RawNextSectorProbabilities[pred.RawNextSectorId] < ctx.MinSectorConfidence) ||
            pred.DecodedSpotMaskedProbability < ctx.MinSpotConfidence ||
            pred.JointScoreMargin < ctx.MinJointMargin ||
            !ctx.TemporalStabilityPassed)
        {
            return MakeNoCandidate(method, k, "CONFIDENCE_OR_STABILITY_BELOW_THRESHOLD");
        }

        long teamIdx = string.Equals(ctx.Team, "TR", StringComparison.OrdinalIgnoreCase) ? 1L : 0L;
        bool[] sideMask = PositioningTransformerV3Service.BuildTeamSideMask(teamIdx);

        // Calcula JointScore de cada spot valido globalmente e soma probabilistica do setor
        var globalRanked = new List<(int idx, double jScore, float gProb)>(53);
        double sectorProbMass = 0.0;
        float globalTop1Prob = 0f;

        double[] logpSpot = ComputeLogSoftmax(pred.RawSpotProbabilities);
        double[] logpSec = pred.RawNextSectorProbabilities.Length == 5
            ? ComputeLogSoftmax(pred.RawNextSectorProbabilities)
            : new double[5];

        for (int s = 0; s < PositioningTransformerV3Service.SpotCount; s++)
        {
            float gp = pred.RawSpotProbabilities[s];
            if (gp > globalTop1Prob) globalTop1Prob = gp;
            bool eff = pred.EffectiveCandidateMask.Length == 53 ? pred.EffectiveCandidateMask[s] : true;
            if (!eff) continue;

            int secIdx = PositioningTransformerV3Service.CanonicalSectorIndexOfSpot(s);
            double js = logpSpot[s] + ((secIdx >= 0 && secIdx < 5) ? logpSec[secIdx] : -20.0);
            globalRanked.Add((s, js, gp));

            CanonicalSector spotCanon = CanonicalSectorNormalizer.NormalizeSpotSector(
                PositioningSpotSemanticContract.CanonicalSpotIds[s],
                PositioningTransformerV3Service.CatalogMacros[s]);
            if (spotCanon == secRes.AllowedCanonicalSector && sideMask[s])
            {
                sectorProbMass += gp;
            }
        }

        globalRanked.Sort((a, b) => b.jScore.CompareTo(a.jScore));
        var globalRankBySpot = new Dictionary<int, int>(53);
        for (int r = 0; r < globalRanked.Count; r++)
            globalRankBySpot[globalRanked[r].idx] = r + 1;

        IEnumerable<(int idx, double jScore, float gProb)> pool;
        if (method == "GLOBAL_TOPK_THEN_FILTER")
        {
            pool = globalRanked.Take(k);
        }
        else
        {
            pool = globalRanked
                .Where(x => CanonicalSectorNormalizer.NormalizeSpotSector(
                    PositioningSpotSemanticContract.CanonicalSpotIds[x.idx],
                    PositioningTransformerV3Service.CatalogMacros[x.idx]) == secRes.AllowedCanonicalSector)
                .Take(k);
        }

        var poolList = pool.ToList();
        var surviving = new List<(int idx, double jScore, float gProb)>();
        string lastFail = PositioningTransformerV3Service.NoValidCandidateCode;

        foreach (var cand in poolList)
        {
            int s = cand.idx;
            // 3. AuthoritativeCanaryMask
            if (!PositioningTransformerV3Service.AuthoritativeCanaryMask[s]) { lastFail = "OUTSIDE_AUTHORITATIVE_CANARY_MASK"; continue; }
            // 4. TeamSideMask
            if (!sideMask[s]) { lastFail = "WRONG_SIDE_SPOT"; continue; }
            // 5. Utility/Plan AllowedSector (CanonicalSector == CanonicalSector)
            CanonicalSector candCanon = CanonicalSectorNormalizer.NormalizeSpotSector(
                PositioningSpotSemanticContract.CanonicalSpotIds[s],
                PositioningTransformerV3Service.CatalogMacros[s]);
            if (candCanon != secRes.AllowedCanonicalSector)
            {
                lastFail = "SECTOR_NOT_PRESERVED";
                continue;
            }
            // 6. Role compatibility
            if (ctx.RoleCompatibleBySpot != null && !ctx.RoleCompatibleBySpot[s]) { lastFail = "NEURAL_ROLE_INCOMPATIBLE"; continue; }
            // 7. Spot occupancy
            if (ctx.SpotOccupiedBySpot != null && ctx.SpotOccupiedBySpot[s]) { lastFail = "NEURAL_SPOT_OCCUPIED"; continue; }
            // 8. Route certified
            if (ctx.RouteCertifiedBySpot != null && !ctx.RouteCertifiedBySpot[s]) { lastFail = "NEURAL_ROUTE_NOT_CERTIFIED"; continue; }
            // 9. NavMesh reachable
            if (ctx.SpotReachableBySpot != null && !ctx.SpotReachableBySpot[s]) { lastFail = "NEURAL_SPOT_UNREACHABLE"; continue; }
            // 10. Contextual site filter
            if (ctx.ContextualSiteAllowedBySpot != null && !ctx.ContextualSiteAllowedBySpot[s]) { lastFail = "CONTEXTUAL_SITE_REJECTED"; continue; }
            // 11. Complementarity (quando disponivel)
            if (ctx.ComplementaryBySpot != null && !ctx.ComplementaryBySpot[s]) { lastFail = "COMPLEMENTARITY_REJECTED"; continue; }

            surviving.Add(cand);
        }

        if (surviving.Count == 0)
        {
            return new RestrictedRankingResult
            {
                Method = method,
                K = k,
                HasCandidate = false,
                CandidatesEvaluatedInTopK = poolList.Count,
                CandidatesSurviving = 0,
                RejectionReason = poolList.Count == 0 ? PositioningTransformerV3Service.NoValidCandidateCode : lastFail,
                FallbackToUtility = true
            };
        }

        var best = surviving[0];
        PositioningSpotSemanticContract.TryGetCanonicalId(best.idx, out string bestId);
        float renormProb = sectorProbMass > 1e-12 ? (float)(best.gProb / sectorProbMass) : 0f;

        var survivingList = new List<RestrictedCandidateSpot>(surviving.Count);
        foreach (var sCand in surviving)
        {
            PositioningSpotSemanticContract.TryGetCanonicalId(sCand.idx, out string candId);
            float candRenorm = sectorProbMass > 1e-12 ? (float)(sCand.gProb / sectorProbMass) : 0f;
            survivingList.Add(new RestrictedCandidateSpot
            {
                SpotIndex = sCand.idx,
                SpotId = candId,
                Sector = PositioningTransformerV3Service.CatalogMacros[sCand.idx],
                GlobalRank = globalRankBySpot.TryGetValue(sCand.idx, out int cgr) ? cgr : -1,
                GlobalProbability = sCand.gProb,
                SectorRenormalizedProbability = candRenorm,
                JointScore = sCand.jScore,
            });
        }

        return new RestrictedRankingResult
        {
            Method = method,
            K = k,
            HasCandidate = true,
            SelectedSpotIndex = best.idx,
            SelectedSpotId = bestId,
            SelectedSector = PositioningTransformerV3Service.CatalogMacros[best.idx],
            GlobalRank = globalRankBySpot.TryGetValue(best.idx, out int gr) ? gr : -1,
            GlobalProbability = best.gProb,
            SectorRenormalizedProbability = renormProb,
            SacrificeVsGlobalTop1 = Math.Max(0f, globalTop1Prob - best.gProb),
            CandidatesEvaluatedInTopK = poolList.Count,
            CandidatesSurviving = surviving.Count,
            SurvivingCandidates = survivingList,
            RejectionReason = string.Empty,
            FallbackToUtility = false
        };
    }

    private static RestrictedRankingResult MakeNoCandidate(string method, int k, string reason) => new()
    {
        Method = method,
        K = k,
        HasCandidate = false,
        RejectionReason = reason,
        FallbackToUtility = true
    };

    private static double[] ComputeLogSoftmax(float[] probs)
    {
        var outArr = new double[probs.Length];
        for (int i = 0; i < probs.Length; i++)
            outArr[i] = Math.Log(Math.Max(1e-12, probs[i]));
        return outArr;
    }
}

/// <summary>
/// Configuração explícita e auto-reset do modo diagnóstico controlled forced-empty-mask (§7 + Ajuste 4).
/// Nunca pode rodar com autoridade habilitada e nunca persiste após round/duração definidos.
/// </summary>
public sealed class PositioningV3ForcedEmptyMaskDiagnostic
{
    public const string EnvEnabled = "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_DIAGNOSTIC";
    public const string EnvSlot = "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_SLOT";
    public const string EnvRoundId = "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_ROUND_ID";
    public const string EnvMaxCycles = "CSBOT_POSITIONING_V3_FORCE_EMPTY_MASK_MAX_CYCLES";

    public bool Enabled { get; private set; }
    public int TargetSlot { get; }
    public long TargetRuntimeRoundInstanceId { get; }
    public int MaxCycles { get; }
    public int CyclesApplied { get; private set; }
    public bool AutoResetTriggered { get; private set; }

    public PositioningV3ForcedEmptyMaskDiagnostic(
        bool shadowMode,
        bool authorityEnabled,
        bool requestedEnabled,
        int targetSlot,
        long targetRuntimeRoundInstanceId,
        int maxCycles = 25)
    {
        TargetSlot = targetSlot;
        TargetRuntimeRoundInstanceId = targetRuntimeRoundInstanceId;
        MaxCycles = Math.Max(1, maxCycles);
        // Exige ShadowMode=true, AuthorityEnabled=false, slot explicito e RuntimeRoundInstanceId explicito
        Enabled = requestedEnabled && shadowMode && !authorityEnabled && targetSlot >= 0 && targetRuntimeRoundInstanceId > 0;
    }

    public static PositioningV3ForcedEmptyMaskDiagnostic FromEnvironment(bool shadowMode, bool authorityEnabled)
    {
        string rawEn = (Environment.GetEnvironmentVariable(EnvEnabled) ?? string.Empty).Trim();
        bool req = string.Equals(rawEn, "true", StringComparison.OrdinalIgnoreCase) || rawEn == "1";
        int slot = int.TryParse(Environment.GetEnvironmentVariable(EnvSlot), out int s) ? s : -1;
        long rid = long.TryParse(Environment.GetEnvironmentVariable(EnvRoundId), out long r) ? r : -1L;
        int maxC = int.TryParse(Environment.GetEnvironmentVariable(EnvMaxCycles), out int m) ? m : 25;
        return new PositioningV3ForcedEmptyMaskDiagnostic(shadowMode, authorityEnabled, req, slot, rid, maxC);
    }

    public bool ShouldForceEmptyFor(int slot, long runtimeRoundInstanceId, bool shadowMode, bool authorityEnabled)
    {
        if (!Enabled || !shadowMode || authorityEnabled)
        {
            if (authorityEnabled && Enabled)
            {
                Enabled = false;
                AutoResetTriggered = true;
            }
            return false;
        }
        if (runtimeRoundInstanceId != TargetRuntimeRoundInstanceId)
        {
            if (runtimeRoundInstanceId > TargetRuntimeRoundInstanceId && CyclesApplied > 0)
            {
                Enabled = false;
                AutoResetTriggered = true;
            }
            return false;
        }
        if (slot != TargetSlot) return false;

        if (CyclesApplied >= MaxCycles)
        {
            Enabled = false;
            AutoResetTriggered = true;
            return false;
        }

        CyclesApplied++;
        if (CyclesApplied >= MaxCycles)
        {
            Enabled = false;
            AutoResetTriggered = true;
        }
        return true;
    }
}

public sealed record CtSingleCandidateInput
{
    public string Team { get; init; } = "CT";
    public int ActiveNeuralLeasesInRound { get; init; }
    public string DecodedStateName { get; init; } = "HOLD";
    public AllowedSectorResolution SectorResolution { get; init; } = new();
    public RestrictedRankingResult RestrictedRanking { get; init; } = new();
    public bool RoleCompatible { get; init; }
    public bool SpotOccupied { get; init; }
    public bool RouteCertified { get; init; }
    public bool SpotReachable { get; init; }
    public SafeRedirectEvaluation SafeRedirect { get; init; } = new() { Status = SafeRedirectSessionStatus.OPENING_SESSION_MISSING };
    public bool ConfidenceAndStabilityPassed { get; init; }
    public bool HasContact { get; init; }
    public bool TookDamage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }
    public bool TeamDistributionGateApproved { get; init; }
    public bool UtilityFallbackAvailable { get; init; } = true;
}

public sealed record CtSingleContractDecision
{
    public bool AuthorityEnabled => false; // Mantem CSBOT_POSITIONING_V3_AUTHORITY_ENABLED=false
    public bool WouldBeEligibleForCtSingle { get; init; }
    public string[] FailedRequirements { get; init; } = Array.Empty<string>();
}

/// <summary>
/// Contrato proposto de CT_SINGLE (Macrofase 2B.10.16 §8) — somente validação declarativa/Shadow, sem autoridade ativa.
/// </summary>
public static class PositioningV3CtSingleAuthorityContract
{
    public const int MaxBotsPerRound = 1;

    public static CtSingleContractDecision EvaluateShadowOnly(CtSingleCandidateInput c)
    {
        var fails = new List<string>();
        if (!string.Equals(c.Team, "CT", StringComparison.OrdinalIgnoreCase)) fails.Add("TEAM_NOT_CT");
        if (c.ActiveNeuralLeasesInRound >= MaxBotsPerRound) fails.Add("MAX_ONE_BOT_PER_ROUND_EXCEEDED");
        if (c.DecodedStateName is not ("TRANSIT" or "CLEARANCE" or "STAGING" or "HOLD")) fails.Add("UNSUPPORTED_CAUSAL_STATE");
        if (!c.SectorResolution.ContextValid) fails.Add("UTILITY_SECTOR_UNAVAILABLE");
        if (!c.RestrictedRanking.HasCandidate) fails.Add("NO_RESTRICTED_CANDIDATE");
        else
        {
            if (CanonicalSectorNormalizer.NormalizeSpotSector(c.RestrictedRanking.SelectedSpotId, c.RestrictedRanking.SelectedSector) != CanonicalSectorNormalizer.Normalize(c.SectorResolution.AllowedSector))
                fails.Add("SECTOR_NOT_PRESERVED");
            if (c.RestrictedRanking.SelectedSpotIndex < 0 || !PositioningTransformerV3Service.AuthoritativeCanaryMask[c.RestrictedRanking.SelectedSpotIndex])
                fails.Add("OUTSIDE_AUTHORITATIVE_CANARY_MASK");
        }
        if (!c.RoleCompatible) fails.Add("ROLE_INCOMPATIBLE");
        if (c.SpotOccupied) fails.Add("SPOT_OCCUPIED");
        if (!c.RouteCertified) fails.Add("ROUTE_NOT_CERTIFIED");
        if (!c.SpotReachable) fails.Add("SPOT_UNREACHABLE");
        if (!c.SafeRedirect.CountsForRedirectGate) fails.Add($"SAFE_REDIRECT_BLOCKED:{c.SafeRedirect.Status}");
        if (!c.ConfidenceAndStabilityPassed) fails.Add("CONFIDENCE_OR_STABILITY_FAILED");
        if (c.HasContact || c.TookDamage || c.HostileUtility || c.InCombat) fails.Add("COMBAT_OR_THREAT_ACTIVE");
        if (!c.TeamDistributionGateApproved) fails.Add("TEAM_DISTRIBUTION_GATE_REJECTED");
        if (!c.UtilityFallbackAvailable) fails.Add("UTILITY_FALLBACK_UNAVAILABLE");

        return new CtSingleContractDecision
        {
            WouldBeEligibleForCtSingle = fails.Count == 0,
            FailedRequirements = fails.ToArray()
        };
    }
}
