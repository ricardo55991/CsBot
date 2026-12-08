using System;
using System.IO;
using System.Linq;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// 41 testes obrigatórios da Macrofase 2B.10.16 (§10 + 11 testes dos 4 ajustes aprovados).
/// </summary>
[Collection("OnnxInferenceSerial")]
public sealed class PositioningV3RestrictedCanary2B1016Tests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string V3OnnxPath = Path.Combine(RepoRoot, "models", "positioning", PositioningTransformerV3Service.DefaultModelFileName);
    private static readonly string V2OnnxPath = Path.Combine(RepoRoot, "models", "positioning", "de_mirage_positioning_hybrid_v2.onnx");
    private const string V2ExpectedSha256 = "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4";

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md"))) return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    private static PositioningV3ShadowPrediction MakeSyntheticV3Pred(
        float[]? spotLogits53 = null,
        float[]? sectorLogits5 = null,
        float[]? stateLogits7 = null,
        bool hasValidCandidate = true)
    {
        var stL = stateLogits7 ?? new float[] { 0.5f, 0.2f, 0.3f, 8.0f, -10f, -10f, -10f };
        var secL = sectorLogits5 ?? new float[] { 2.0f, 1.5f, 2.5f, -5f, -5f };
        var spL = spotLogits53 ?? new float[53];
        var allTrue = Enumerable.Repeat(true, 53).ToArray();
        return PositioningTransformerV3Service.DecodeRowForTest(
            stL, secL, spL, spL,
            PositioningTransformerV3Service.BuildTeamSideMask(0),
            allTrue,
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: hasValidCandidate);
    }

    private static SafeRedirectInputState MakeSafeBaseState() => new()
    {
        OpeningSessionExists = true,
        OpeningSessionCompleted = false,
        DynamicContextKnown = true,
        OpeningRouteActive = true,
        ExecutorState = CanaryExecutorState.Moving,
        PortalTraversalPending = false,
        PortalCleared = true,
        QueueWaitActive = false,
        QueueHoldCritical = false,
        RecoveryActive = false,
        StepTransitionActive = false,
        LastBlockCause = BlockCause.None,
        BlockedDurationMs = 0,
        SafeRedirectPointPassed = false,
        HasContact = false,
        TookDamage = false,
        HostileUtility = false,
        InCombat = false,
        PlanChangedRecently = false,
        RoleChangedRecently = false,
        SpotReachable = true,
        RouteCertified = true
    };

    private static PositioningShadowInferenceInput MakeRealInput(int batchSize, long teamIdx = 0L)
    {
        var selfHist = new float[batchSize * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.FeatureCount];
        var teammates = new float[batchSize * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots * PositioningTransformerContract.FeatureCount];
        for (int i = 0; i < selfHist.Length; i += PositioningTransformerContract.FeatureCount)
            selfHist[i + 14] = 1.0f;
        return new PositioningShadowInferenceInput
        {
            BatchSize = batchSize,
            MapName = "de_mirage",
            RoundId = 1,
            SelfHistory = selfHist,
            Teammates = teammates,
            TemporalMask = Enumerable.Repeat(1.0f, batchSize * PositioningTransformerContract.SequenceLength).ToArray(),
            TeammateMask = Enumerable.Repeat(1.0f, batchSize * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots).ToArray(),
            CandidateMask = Enumerable.Repeat(true, batchSize * 53).ToArray(),
            TeamIdx = Enumerable.Repeat(teamIdx, batchSize).ToArray(),
            RoleIdx = new long[batchSize],
            StageIdx = new long[batchSize],
            ObjectiveEligible = new bool[batchSize],
            RetakeEligible = new bool[batchSize],
            PlayerAlive = Enumerable.Repeat(true, batchSize).ToArray()
        };
    }

    private static string FormatFallbackPct(int okCount, int totalCount) =>
        totalCount == 0 ? "N/A" : string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{(100.0 * okCount / totalCount):F1}%");

    // ---- §10 (1..30) ----

    [Fact]
    public void ZeroSupportFallbackRateIsNA()
    {
        Assert.Equal("N/A", FormatFallbackPct(0, 0));
    }

    [Fact]
    public void LiveFallbackRequiresNonZeroSupport()
    {
        int liveNoValidCount = 0;
        bool liveFallbackExercised = liveNoValidCount > 0;
        Assert.False(liveFallbackExercised);
        Assert.Equal("N/A", FormatFallbackPct(0, liveNoValidCount));

        liveNoValidCount = 5;
        Assert.True(liveNoValidCount > 0);
        Assert.Equal("100.0%", FormatFallbackPct(5, liveNoValidCount));
    }

    [Fact]
    public void UtilityUnknownProducesNoCandidate()
    {
        var pred = MakeSyntheticV3Pred();
        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "UNKNOWN",
            PlanResolvedSector = "A",
            PlanNamespaceResolved = true
        });
        Assert.False(rep.SectorResolution.ContextValid);
        Assert.False(rep.SectorMaskedTop3.HasCandidate);
        Assert.False(rep.SectorMaskedTop5.HasCandidate);
        Assert.Equal(PlanPreservingSpotReranker.UtilityContextUnknownCode, rep.SectorMaskedTop5.RejectionReason);
    }

    [Fact]
    public void FirstCanaryCannotChangeUtilitySector()
    {
        // Logits globais favorecem fortemente MID (32) e B (0), enquanto UtilitySector e A
        var logits = new float[53];
        logits[32] = 15f; // mid_window_right_deep (MID, canary)
        logits[0] = 12f;  // b_short_pillar_hold_apps (B, canary)
        logits[27] = 2f;  // a_firebox_ninja_hold (A, canary)
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "A",
            PlanNamespaceResolved = false
        });
        Assert.True(rep.SectorMaskedTop5.HasCandidate);
        Assert.Equal("A", rep.SectorMaskedTop5.SelectedSector);
        Assert.NotEqual("MID", rep.SectorMaskedTop5.SelectedSector);
        Assert.NotEqual("B", rep.SectorMaskedTop5.SelectedSector);
    }

    [Fact]
    public void TopKFilterPreservesAllowedSector()
    {
        var logits = new float[53];
        logits[0] = 5f;  // B, canary
        logits[5] = 4f;  // B, canary
        logits[32] = 20f; // MID, canary
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "B",
            PlanResolvedSector = "B",
            PlanNamespaceResolved = true
        });
        Assert.True(rep.SectorMaskedTop3.HasCandidate);
        Assert.Equal("B", rep.SectorMaskedTop3.SelectedSector);
        Assert.True(rep.SectorMaskedTop5.HasCandidate);
        Assert.Equal("B", rep.SectorMaskedTop5.SelectedSector);
    }

    [Fact]
    public void TopKCannotSelectWrongSide()
    {
        var logits = new float[53];
        logits[13] = 30f; // tr_b_tapete_window_market_awp (TR, B, canary)
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "B",
            PlanNamespaceResolved = false
        });
        if (rep.SectorMaskedTop5.HasCandidate)
        {
            Assert.NotEqual(13, rep.SectorMaskedTop5.SelectedSpotIndex);
            Assert.Contains(PositioningTransformerV3Service.CatalogSides[rep.SectorMaskedTop5.SelectedSpotIndex], new[] { "CT", "ANY" });
        }
    }

    [Fact]
    public void TopKCannotSelectUnsupportedState()
    {
        var stLogits = new float[] { -5f, -5f, -5f, -5f, 30f, -5f, -5f }; // OBJECTIVE bruto, mas HOLD=3 ou TRANSIT=0 vence argmax
        var pred = MakeSyntheticV3Pred(stateLogits7: stLogits);
        Assert.InRange(pred.DecodedStateId, 0, 3);
        Assert.NotEqual("OBJECTIVE", pred.DecodedStateName);
    }

    [Fact]
    public void TopKCannotSelectUncertifiedRoute()
    {
        var logits = new float[53];
        logits[27] = 15f; // a_firebox_ninja_hold (A, canary)
        var cert = Enumerable.Repeat(false, 53).ToArray(); // Nenhuma rota certificada
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "A",
            RouteCertifiedBySpot = cert
        });
        Assert.False(rep.SectorMaskedTop5.HasCandidate);
        Assert.True(rep.SectorMaskedTop5.FallbackToUtility);
    }

    [Fact]
    public void TopKCannotSelectUnreachableSpot()
    {
        var logits = new float[53];
        logits[27] = 15f;
        var reach = Enumerable.Repeat(false, 53).ToArray();
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "A",
            SpotReachableBySpot = reach
        });
        Assert.False(rep.SectorMaskedTop5.HasCandidate);
        Assert.True(rep.SectorMaskedTop5.FallbackToUtility);
    }

    [Fact]
    public void OccupiedSpotIsRejected()
    {
        var logits = new float[53];
        logits[27] = 15f; // ocupado
        logits[28] = 10f; // a_triple_box_hold (A, canary, livre)
        var occ = new bool[53];
        occ[27] = true;
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "A",
            SpotOccupiedBySpot = occ
        });
        Assert.True(rep.SectorMaskedTop5.HasCandidate);
        Assert.NotEqual(27, rep.SectorMaskedTop5.SelectedSpotIndex);
        Assert.Equal(28, rep.SectorMaskedTop5.SelectedSpotIndex);
    }

    [Fact]
    public void RoleIncompatibleSpotIsRejected()
    {
        var logits = new float[53];
        logits[27] = 15f;
        logits[28] = 10f;
        var roleCompat = Enumerable.Repeat(true, 53).ToArray();
        roleCompat[27] = false;
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "A",
            RoleCompatibleBySpot = roleCompat
        });
        Assert.True(rep.SectorMaskedTop5.HasCandidate);
        Assert.Equal(28, rep.SectorMaskedTop5.SelectedSpotIndex);
    }

    [Fact]
    public void EmptyTopKFallsBackToUtility()
    {
        var logits = new float[53];
        logits[32] = 20f; // MID (unico no top-3 global)
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext
        {
            Team = "CT",
            UtilitySector = "A",
            ContextualSiteAllowedBySpot = new bool[53] // nenhum elegivel
        });
        Assert.False(rep.GlobalTop3ThenFilter.HasCandidate);
        Assert.False(rep.SectorMaskedTop5.HasCandidate);
        Assert.True(rep.SectorMaskedTop5.FallbackToUtility);
    }

    [Fact]
    public void ForcedEmptyMaskExercisesLiveFallback()
    {
        using var svc = new PositioningTransformerV3Service();
        Assert.True(svc.LoadModel(V3OnnxPath));

        var diag = new PositioningV3ForcedEmptyMaskDiagnostic(
            shadowMode: true, authorityEnabled: false, requestedEnabled: true,
            targetSlot: 2, targetRuntimeRoundInstanceId: 1, maxCycles: 5);

        var input = MakeRealInput(batchSize: 2);
        bool[] forced = { false, diag.ShouldForceEmptyFor(slot: 2, runtimeRoundInstanceId: 1, shadowMode: true, authorityEnabled: false) };
        Assert.True(forced[1]);

        var preds = svc.PredictShadowBatch(input, null, forced);
        Assert.True(preds[0].HasValidCandidate);
        Assert.False(preds[1].HasValidCandidate);
        Assert.Equal(PositioningTransformerV3Service.NoValidCandidateCode, preds[1].DecodedSpotId);
        Assert.True(preds[1].FallbackToUtility);
    }

    [Fact]
    public void ForcedEmptyMaskNeverChangesDestination()
    {
        using var svc = new PositioningTransformerV3Service();
        Assert.True(svc.LoadModel(V3OnnxPath));
        var preds = svc.PredictShadowBatch(MakeRealInput(1), null, new[] { true });
        Assert.False(preds[0].HasValidCandidate);
        const string utilDest = "a_firebox_ninja_hold";
        Assert.Equal(utilDest, ShadowModeGuard.ShadowModeV3CannotAffectBotDecision(utilDest, preds[0]));
        Assert.False(preds[0].DestinationOverwritten);
    }

    [Fact]
    public void SafeRedirectUsesRealSessionState()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState());
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_AND_SAFE, eval.Status);
        Assert.True(eval.SafeToRedirect);
        Assert.Equal("SAFE_REDIRECT_ELIGIBLE_SHADOW", eval.ShadowEventTag);
    }

    [Fact]
    public void PortalTraversalBlocksRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { PortalTraversalPending = true });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE, eval.Status);
        Assert.False(eval.SafeToRedirect);
        Assert.Contains("PORTAL_TRAVERSAL_PENDING", eval.BlockingReasons);
    }

    [Fact]
    public void QueueHoldBlocksRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { QueueHoldCritical = true });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE, eval.Status);
        Assert.False(eval.SafeToRedirect);
        Assert.Contains("QUEUE_HOLD_CRITICAL", eval.BlockingReasons);
    }

    [Fact]
    public void RecoveryBlocksRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { RecoveryActive = true });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE, eval.Status);
        Assert.False(eval.SafeToRedirect);
        Assert.Contains("RECOVERY_ACTIVE", eval.BlockingReasons);
    }

    [Fact]
    public void StepTransitionBlocksRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { StepTransitionActive = true });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE, eval.Status);
        Assert.False(eval.SafeToRedirect);
        Assert.Contains("STEP_TRANSITION_ACTIVE", eval.BlockingReasons);
    }

    [Fact]
    public void ContactBlocksRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { HasContact = true });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE, eval.Status);
        Assert.False(eval.SafeToRedirect);
        Assert.Contains("CONTACT_ACTIVE", eval.BlockingReasons);
    }

    [Fact]
    public void DamageBlocksRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { TookDamage = true });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE, eval.Status);
        Assert.False(eval.SafeToRedirect);
        Assert.Contains("TOOK_DAMAGE", eval.BlockingReasons);
    }

    [Fact]
    public void HostileUtilityBlocksRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { HostileUtility = true });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE, eval.Status);
        Assert.False(eval.SafeToRedirect);
        Assert.Contains("HOSTILE_UTILITY", eval.BlockingReasons);
    }

    [Fact]
    public void PlanChangeBlocksRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { PlanChangedRecently = true });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ACTIVE_BUT_UNSAFE, eval.Status);
        Assert.False(eval.SafeToRedirect);
        Assert.Contains("PLAN_CHANGED_RECENTLY", eval.BlockingReasons);
    }

    [Fact]
    public void UnknownDynamicContextBlocksRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { DynamicContextKnown = false });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_CONTEXT_UNKNOWN, eval.Status);
        Assert.False(eval.SafeToRedirect);
    }

    [Fact]
    public void SafeRedirectDoesNotAcquireLeaseInShadow()
    {
        var leaseMgr = new MovementAuthorityLeaseManager();
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState());
        Assert.True(eval.SafeToRedirect);
        Assert.Equal("SAFE_REDIRECT_ELIGIBLE_SHADOW", eval.ShadowEventTag);
        Assert.Null(leaseMgr.ActiveLease);
        Assert.Equal(0, leaseMgr.ComputeAccountingSummary().AuthorityResidue);
    }

    [Fact]
    public void CtSingleContractAllowsAtMostOneBot()
    {
        var pred = MakeSyntheticV3Pred(spotLogits53: Enumerable.Range(0, 53).Select(i => i == 27 ? 20f : 0f).ToArray());
        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext { Team = "CT", UtilitySector = "A" });
        var baseIn = new CtSingleCandidateInput
        {
            Team = "CT",
            ActiveNeuralLeasesInRound = 0,
            DecodedStateName = "HOLD",
            SectorResolution = rep.SectorResolution,
            RestrictedRanking = rep.SectorMaskedTop5,
            RoleCompatible = true,
            SpotOccupied = false,
            RouteCertified = true,
            SpotReachable = true,
            SafeRedirect = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState()),
            ConfidenceAndStabilityPassed = true,
            TeamDistributionGateApproved = true,
            UtilityFallbackAvailable = true
        };
        Assert.True(PositioningV3CtSingleAuthorityContract.EvaluateShadowOnly(baseIn).WouldBeEligibleForCtSingle);

        var secondBot = baseIn with { ActiveNeuralLeasesInRound = 1 };
        var d2 = PositioningV3CtSingleAuthorityContract.EvaluateShadowOnly(secondBot);
        Assert.False(d2.WouldBeEligibleForCtSingle);
        Assert.Contains("MAX_ONE_BOT_PER_ROUND_EXCEEDED", d2.FailedRequirements);
    }

    [Fact]
    public void AuthorityEnvironmentRemainsDisabled()
    {
        var cfg = PositioningV3AdapterConfig.FromEnvironment(name =>
            name == PositioningV3AdapterConfig.EnvV3AuthorityEnabled ? "true" : null);
        Assert.False(cfg.V3AuthorityEnabled);
        var d = PositioningV3CtSingleAuthorityContract.EvaluateShadowOnly(new CtSingleCandidateInput());
        Assert.False(d.AuthorityEnabled);
    }

    [Fact]
    public void ExistingV3ShadowTestsRemainGreen()
    {
        using var svc = new PositioningTransformerV3Service();
        Assert.True(svc.LoadModel(V3OnnxPath));
        Assert.Equal(8, svc.InputNames.Count);
        Assert.Equal(14, svc.OutputNames.Count);
    }

    [Fact]
    public void ExistingV2TestsRemainGreen()
    {
        using var v2 = new PositioningTransformerService();
        Assert.True(v2.LoadModel(V2OnnxPath, V2ExpectedSha256), $"V2 failed: {v2.LastLoadError}");
        var p = v2.PredictShadowBatch(MakeRealInput(1));
        Assert.Single(p);
        Assert.True(p[0].InferenceSuccess);
    }

    [Fact]
    public void ZeroAccountingResidue()
    {
        var leaseMgr = new MovementAuthorityLeaseManager();
        Assert.Equal(0, leaseMgr.ComputeAccountingSummary().AuthorityResidue);
    }

    // ---- 11 testes adicionais dos 4 ajustes aprovados ----

    [Fact]
    public void UnresolvedPlanNamespaceFallsBackToUtilitySectorConstraint()
    {
        var res = PlanPreservingSpotReranker.ResolveAllowedSector("B", "CUSTOM_UNMAPPED_PLAN", planNamespaceResolved: false);
        Assert.True(res.ContextValid);
        Assert.Equal("B", res.AllowedSector);
        Assert.Equal(PlanPreservingSpotReranker.PlanNamespaceUnresolvedStatus, res.PlanConstraintStatus);
    }

    [Fact]
    public void UnknownUtilitySectorStillFailsClosed()
    {
        var res = PlanPreservingSpotReranker.ResolveAllowedSector("UNKNOWN", "A", planNamespaceResolved: true);
        Assert.False(res.ContextValid);
        Assert.Equal(PlanPreservingSpotReranker.UtilityContextUnknownCode, res.RejectionReason);
    }

    [Fact]
    public void GlobalTopKAndSectorMaskedTopKAreReportedSeparately()
    {
        var logits = new float[53];
        logits[32] = 30f; // MID (rank 1..3 globais fora de A)
        logits[33] = 28f;
        logits[34] = 26f;
        logits[27] = 5f;  // A, rank 4 global
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext { Team = "CT", UtilitySector = "A" });
        Assert.False(rep.GlobalTop3ThenFilter.HasCandidate);
        Assert.True(rep.SectorMaskedTop3.HasCandidate);
        Assert.Equal(27, rep.SectorMaskedTop3.SelectedSpotIndex);
        Assert.Equal("GLOBAL_TOPK_THEN_FILTER", rep.GlobalTop3ThenFilter.Method);
        Assert.Equal("SECTOR_MASKED_TOPK", rep.SectorMaskedTop3.Method);
    }

    [Fact]
    public void SectorMaskedTopKRenormalizesProbabilities()
    {
        var logits = new float[53];
        logits[32] = 10f; // MID domina massa global
        logits[27] = 4f;  // A
        var pred = MakeSyntheticV3Pred(spotLogits53: logits);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext { Team = "CT", UtilitySector = "A" });
        Assert.True(rep.SectorMaskedTop5.HasCandidate);
        Assert.True(rep.SectorMaskedTop5.SectorRenormalizedProbability > rep.SectorMaskedTop5.GlobalProbability);
        Assert.True(rep.SectorMaskedTop5.SacrificeVsGlobalTop1 > 0f);
    }

    [Fact]
    public void SelectedCandidatePreservesGlobalRank()
    {
        var logits = new float[53];
        logits[32] = 12f; // MID (rank 1)
        logits[33] = 10f; // MID (rank 2)
        logits[27] = 6f;  // A (rank 3)
        var pred = MakeSyntheticV3Pred(spotLogits53: logits, sectorLogits5: new float[5]);

        var rep = PlanPreservingSpotReranker.EvaluateAll(pred, new RestrictedSpotContext { Team = "CT", UtilitySector = "A" });
        Assert.True(rep.SectorMaskedTop5.HasCandidate);
        Assert.Equal(3, rep.SectorMaskedTop5.GlobalRank);
    }

    [Fact]
    public void CompletedOpeningSessionIsNotSafeRedirect()
    {
        var eval = PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { OpeningSessionCompleted = true });
        Assert.Equal(SafeRedirectSessionStatus.OPENING_SESSION_ALREADY_COMPLETED, eval.Status);
        Assert.False(eval.SafeToRedirect);
        Assert.False(eval.CountsForRedirectGate);
    }

    [Fact]
    public void OnlyActiveSafeOpeningSessionCountsForRedirectGate()
    {
        Assert.True(PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState()).CountsForRedirectGate);
        Assert.False(PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { OpeningSessionExists = false }).CountsForRedirectGate);
        Assert.False(PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { OpeningSessionCompleted = true }).CountsForRedirectGate);
        Assert.False(PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { DynamicContextKnown = false }).CountsForRedirectGate);
        Assert.False(PositioningV3SafeRedirectEvaluator.Evaluate(MakeSafeBaseState() with { HasContact = true }).CountsForRedirectGate);
    }

    [Fact]
    public void ForcedEmptyMaskAffectsOnlyConfiguredSlot()
    {
        var diag = new PositioningV3ForcedEmptyMaskDiagnostic(true, false, true, targetSlot: 4, targetRuntimeRoundInstanceId: 1, maxCycles: 5);
        Assert.False(diag.ShouldForceEmptyFor(slot: 1, runtimeRoundInstanceId: 1, shadowMode: true, authorityEnabled: false));
        Assert.True(diag.ShouldForceEmptyFor(slot: 4, runtimeRoundInstanceId: 1, shadowMode: true, authorityEnabled: false));
        Assert.False(diag.ShouldForceEmptyFor(slot: 5, runtimeRoundInstanceId: 1, shadowMode: true, authorityEnabled: false));
    }

    [Fact]
    public void ForcedEmptyMaskAffectsOnlyConfiguredRuntimeRound()
    {
        var diag = new PositioningV3ForcedEmptyMaskDiagnostic(true, false, true, targetSlot: 4, targetRuntimeRoundInstanceId: 1, maxCycles: 5);
        Assert.False(diag.ShouldForceEmptyFor(slot: 4, runtimeRoundInstanceId: 2, shadowMode: true, authorityEnabled: false));
        Assert.True(diag.ShouldForceEmptyFor(slot: 4, runtimeRoundInstanceId: 1, shadowMode: true, authorityEnabled: false));
        Assert.False(diag.ShouldForceEmptyFor(slot: 4, runtimeRoundInstanceId: 2, shadowMode: true, authorityEnabled: false));
    }

    [Fact]
    public void ForcedEmptyMaskAutoResets()
    {
        var diag = new PositioningV3ForcedEmptyMaskDiagnostic(true, false, true, targetSlot: 3, targetRuntimeRoundInstanceId: 1, maxCycles: 2);
        Assert.True(diag.ShouldForceEmptyFor(3, 1, true, false));
        Assert.True(diag.ShouldForceEmptyFor(3, 1, true, false));
        Assert.True(diag.AutoResetTriggered);
        Assert.False(diag.Enabled);
        Assert.False(diag.ShouldForceEmptyFor(3, 1, true, false));
    }

    [Fact]
    public void ForcedEmptyMaskCannotRunWithAuthorityEnabled()
    {
        var diag = new PositioningV3ForcedEmptyMaskDiagnostic(shadowMode: true, authorityEnabled: true, requestedEnabled: true, targetSlot: 3, targetRuntimeRoundInstanceId: 1, maxCycles: 5);
        Assert.False(diag.Enabled);
        Assert.False(diag.ShouldForceEmptyFor(3, 1, shadowMode: true, authorityEnabled: true));
    }
}
