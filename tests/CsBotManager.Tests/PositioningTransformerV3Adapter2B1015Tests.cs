using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// 25 testes obrigatórios da Fase 10 (Macrofase 2B.10.15):
/// adaptador C# V3 8-in / 14-out em Shadow-only com preservação integral do V2 e Utility AI.
/// </summary>
[Collection("OnnxInferenceSerial")]
public sealed class PositioningTransformerV3Adapter2B1015Tests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string V3OnnxPath = Path.Combine(RepoRoot, "models", "positioning", PositioningTransformerV3Service.DefaultModelFileName);
    private static readonly string V3DataPath = Path.Combine(RepoRoot, "models", "positioning", PositioningTransformerV3Service.DefaultExternalDataFileName);
    private static readonly string V2OnnxPath = Path.Combine(RepoRoot, "models", "positioning", "de_mirage_positioning_hybrid_v2.onnx");
    private const string V2ExpectedSha256 = "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4";

    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException("Repository root not found.");
    }

    private static PositioningShadowInferenceInput MakeValidInput(
        int batchSize,
        long[]? teamIdx = null,
        bool allCandidates = true,
        bool[]? explicitCandidateMask = null)
    {
        int b = batchSize;
        var selfHist = new float[b * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.FeatureCount];
        var teammates = new float[b * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots * PositioningTransformerContract.FeatureCount];
        var tMask = Enumerable.Repeat(1.0f, b * PositioningTransformerContract.SequenceLength).ToArray();
        var tmMask = Enumerable.Repeat(1.0f, b * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots).ToArray();
        var candMask = explicitCandidateMask != null
            ? (bool[])explicitCandidateMask.Clone()
            : Enumerable.Repeat(allCandidates, b * PositioningTransformerV3Service.SpotCount).ToArray();

        for (int i = 0; i < b; i++)
        {
            for (int t = 0; t < PositioningTransformerContract.SequenceLength; t++)
            {
                int baseIdx = (i * PositioningTransformerContract.SequenceLength + t) * PositioningTransformerContract.FeatureCount;
                selfHist[baseIdx + 0] = 0.05f * (i + 1) + 0.002f * t;
                selfHist[baseIdx + 1] = -0.10f + 0.001f * t;
                selfHist[baseIdx + 14] = 1.0f;
            }
        }

        var teams = teamIdx ?? Enumerable.Range(0, b).Select(i => (long)(i % 2)).ToArray();
        var roles = Enumerable.Range(0, b).Select(i => (long)(i % 10)).ToArray();
        var stages = Enumerable.Range(0, b).Select(i => (long)(i % 6)).ToArray();

        return new PositioningShadowInferenceInput
        {
            BatchSize = b,
            MapName = "de_mirage",
            RoundId = 1,
            HasRoundBoundaryCrossing = false,
            SelfHistory = selfHist,
            Teammates = teammates,
            TemporalMask = tMask,
            TeammateMask = tmMask,
            CandidateMask = candMask,
            TeamIdx = teams,
            RoleIdx = roles,
            StageIdx = stages,
            ObjectiveEligible = new bool[b],
            RetakeEligible = new bool[b],
            PlayerAlive = Enumerable.Repeat(true, b).ToArray()
        };
    }

    private static PositioningTransformerV3Service LoadV3OrThrow(PositioningV3AdapterConfig? cfg = null)
    {
        var svc = new PositioningTransformerV3Service(cfg);
        bool loaded = svc.LoadModel(V3OnnxPath);
        Assert.True(loaded, $"V3 failed to load: {svc.LastLoadError}");
        return svc;
    }

    [Fact]
    public void V3LoadsWithExternalData()
    {
        Assert.True(File.Exists(V3OnnxPath));
        Assert.True(File.Exists(V3DataPath));

        using var svc = LoadV3OrThrow();
        Assert.True(svc.IsLoaded);
        Assert.True(svc.WarmupStarted);
        Assert.True(svc.WarmupSuccess);
        Assert.Equal(Path.GetFullPath(V3DataPath), Path.GetFullPath(svc.LoadedExternalDataPath));

        string tmpDir = Path.Combine(Path.GetTempPath(), "csbot_v3_missing_ext_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tmpDir);
        try
        {
            string copyOnnx = Path.Combine(tmpDir, PositioningTransformerV3Service.DefaultModelFileName);
            File.Copy(V3OnnxPath, copyOnnx, overwrite: true);
            using var missingSvc = new PositioningTransformerV3Service();
            Assert.False(missingSvc.LoadModel(copyOnnx));
            Assert.Equal("EXTERNAL_DATA_MISSING", missingSvc.LastLoadError);
        }
        finally
        {
            Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void V3HasEightInputs()
    {
        using var svc = LoadV3OrThrow();
        Assert.Equal(8, svc.InputNames.Count);
        foreach (string expected in PositioningTransformerV3Service.ExpectedInputNamesV3)
            Assert.Contains(expected, svc.InputNames);
    }

    [Fact]
    public void V3HasFourteenOutputs()
    {
        using var svc = LoadV3OrThrow();
        Assert.Equal(14, svc.OutputNames.Count);
        foreach (string expected in PositioningTransformerV3Service.ExpectedOutputNamesV3)
            Assert.Contains(expected, svc.OutputNames);
    }

    [Fact]
    public void HasValidCandidateIsRequired()
    {
        using var svc = LoadV3OrThrow();
        Assert.Contains("has_valid_candidate", svc.OutputNames);

        var validIn = MakeValidInput(1, new[] { 0L }, allCandidates: true);
        var validOut = svc.PredictShadowBatch(validIn);
        Assert.Single(validOut);
        Assert.True(validOut[0].InferenceSuccess);
        Assert.True(validOut[0].HasValidCandidate);

        var emptyIn = MakeValidInput(1, new[] { 0L }, allCandidates: false);
        var emptyOut = svc.PredictShadowBatch(emptyIn);
        Assert.Single(emptyOut);
        Assert.True(emptyOut[0].InferenceSuccess);
        Assert.False(emptyOut[0].HasValidCandidate);
    }

    [Fact]
    public void NoValidCandidateFallsBackToUtility()
    {
        using var svc = LoadV3OrThrow();
        var emptyIn = MakeValidInput(1, new[] { 0L }, allCandidates: false);
        var preds = svc.PredictShadowBatch(emptyIn);
        var p = preds[0];

        Assert.False(p.HasValidCandidate);
        Assert.Equal(-1, p.DecodedSpotIndex);
        Assert.Equal(PositioningTransformerV3Service.NoValidCandidateCode, p.DecodedSpotId);
        Assert.Equal(PositioningTransformerV3Service.NoValidCandidateCode, p.DecodedSectorName);
        Assert.Equal(PositioningTransformerV3Service.NoValidCandidateCode, p.RejectionReason);
        Assert.True(p.FallbackToUtility);
        Assert.Equal(0, p.GrantsIssued);
        Assert.Equal(0, p.LeasesAcquired);

        string utilityTarget = "b_short_pillar_hold_apps";
        string kept = ShadowModeGuard.ShadowModeV3CannotAffectBotDecision(utilityTarget, p);
        Assert.Equal(utilityTarget, kept);
    }

    [Fact]
    public void UnsupportedStateCannotWinDecodedArgmax()
    {
        var allTrue = Enumerable.Repeat(true, PositioningTransformerV3Service.SpotCount).ToArray();
        foreach (int unsupportedIdx in new[] { 4, 5, 6 })
        {
            var stateLogits = new float[7];
            Array.Fill(stateLogits, -5f);
            stateLogits[unsupportedIdx] = 25f;
            stateLogits[0] = 1.0f;

            var pred = PositioningTransformerV3Service.DecodeRowForTest(
                stateLogits,
                new float[5],
                new float[53],
                new float[53],
                PositioningTransformerV3Service.BuildTeamSideMask(0),
                allTrue,
                PositioningTransformerV3Service.BuildContextualStructuralMask(),
                onnxHasValidCandidate: true);

            Assert.InRange(pred.DecodedStateId, 0, 3);
            Assert.NotEqual("OBJECTIVE", pred.DecodedStateName);
            Assert.NotEqual("RETAKE", pred.DecodedStateName);
            Assert.NotEqual("SAVE", pred.DecodedStateName);
        }
    }

    [Fact]
    public void RawUnsupportedProbabilityIsRecorded()
    {
        var allTrue = Enumerable.Repeat(true, PositioningTransformerV3Service.SpotCount).ToArray();
        var stateLogits = new float[] { 0f, 0f, 0f, 0f, 15f, 1f, 0.5f };

        var pred = PositioningTransformerV3Service.DecodeRowForTest(
            stateLogits,
            new float[5],
            new float[53],
            new float[53],
            PositioningTransformerV3Service.BuildTeamSideMask(0),
            allTrue,
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);

        Assert.Equal(7, pred.RawStateProbabilities.Length);
        Assert.Equal(4, pred.RawStateId);
        Assert.Equal("OBJECTIVE", pred.RawStateName);
        Assert.True(pred.RawStateIsUnsupported);
        Assert.True(pred.UnsupportedRawStateMass > 0.99f);
        Assert.Equal(0, pred.DecodedStateId);
        Assert.Equal(0f, pred.MaskedStateProbabilities[4]);
        Assert.Equal(0f, pred.MaskedStateProbabilities[5]);
        Assert.Equal(0f, pred.MaskedStateProbabilities[6]);
    }

    [Fact]
    public void TeamSideMaskAppliesBeforeSpotSelection()
    {
        using var svc = LoadV3OrThrow();
        var ctAndTrInput = MakeValidInput(2, teamIdx: new[] { 0L, 1L }, allCandidates: true);
        var preds = svc.PredictShadowBatch(ctAndTrInput);

        Assert.Equal(2, preds.Length);
        Assert.Equal(42, preds[0].TeamSideEligibleCount);
        Assert.Equal(27, preds[1].TeamSideEligibleCount);

        string ctSide = PositioningTransformerV3Service.CatalogSides[preds[0].DecodedSpotIndex];
        string trSide = PositioningTransformerV3Service.CatalogSides[preds[1].DecodedSpotIndex];
        Assert.Contains(ctSide, new[] { "CT", "ANY" });
        Assert.Contains(trSide, new[] { "TR", "ANY" });
    }

    [Fact]
    public void JointDecoderUsesCanonicalSpotSector()
    {
        var allTrue = Enumerable.Repeat(true, PositioningTransformerV3Service.SpotCount).ToArray();
        var stateLogits = new float[] { 1f, 0f, 0f, 0f, -10f, -10f, -10f };
        // Favorecer fortemente o setor "B" (índice 1)
        var sectorLogits = new float[] { -10f, 10f, -10f, -10f, -10f };
        var spotLogits = new float[53];
        spotLogits[45] = 2.0f; // mid_ladder_room_control (MID)
        spotLogits[0] = 1.9f;  // b_short_pillar_hold_apps (B)

        var pred = PositioningTransformerV3Service.DecodeRowForTest(
            stateLogits,
            sectorLogits,
            spotLogits,
            spotLogits,
            PositioningTransformerV3Service.BuildTeamSideMask(0),
            allTrue,
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);

        Assert.Equal(0, pred.DecodedSpotIndex);
        Assert.Equal("b_short_pillar_hold_apps", pred.DecodedSpotId);
        Assert.True(PositioningSpotSemanticContract.TryGetNeuralSectorByIndex(pred.DecodedSpotIndex, out string canonicalSector));
        Assert.Equal(canonicalSector, pred.DecodedSectorName);
        Assert.Equal("B", pred.DecodedSectorName);
    }

    [Fact]
    public void WrongSideSpotCannotWin()
    {
        var allTrue = Enumerable.Repeat(true, PositioningTransformerV3Service.SpotCount).ToArray();
        var stateLogits = new float[] { 2f, 0f, 0f, 0f, -5f, -5f, -5f };
        var sectorLogits = new float[5];

        // CT recebendo logit extremo (+50) em spot exclusivo de TR (idx 13: tr_b_tapete_window_market_awp)
        var trSpikeLogits = new float[53];
        trSpikeLogits[13] = 50f;
        var ctPred = PositioningTransformerV3Service.DecodeRowForTest(
            stateLogits, sectorLogits, trSpikeLogits, trSpikeLogits,
            PositioningTransformerV3Service.BuildTeamSideMask(0),
            allTrue,
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);
        Assert.NotEqual(13, ctPred.DecodedSpotIndex);
        Assert.Contains(PositioningTransformerV3Service.CatalogSides[ctPred.DecodedSpotIndex], new[] { "CT", "ANY" });

        // TR recebendo logit extremo (+50) em spot exclusivo de CT (idx 5: b_van_behind_apps_hold)
        var ctSpikeLogits = new float[53];
        ctSpikeLogits[5] = 50f;
        var trPred = PositioningTransformerV3Service.DecodeRowForTest(
            stateLogits, sectorLogits, ctSpikeLogits, ctSpikeLogits,
            PositioningTransformerV3Service.BuildTeamSideMask(1),
            allTrue,
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);
        Assert.NotEqual(5, trPred.DecodedSpotIndex);
        Assert.Contains(PositioningTransformerV3Service.CatalogSides[trPred.DecodedSpotIndex], new[] { "TR", "ANY" });
    }

    [Fact]
    public void AuthoritativeCanaryMaskIsTelemetryOnlyInShadow()
    {
        // Spot 40 (ct_b_edward_under_apps) é CT, mas NÃO pertence a AuthoritativeCanaryMask (22).
        Assert.False(PositioningTransformerV3Service.AuthoritativeCanaryMask[40]);

        var allTrue = Enumerable.Repeat(true, PositioningTransformerV3Service.SpotCount).ToArray();
        var spotLogits = new float[53];
        spotLogits[40] = 30f; // Não-canary CT deve vencer o decoder Shadow

        var pred = PositioningTransformerV3Service.DecodeRowForTest(
            new float[] { 2f, 0f, 0f, 0f, -5f, -5f, -5f },
            new float[5],
            spotLogits,
            spotLogits,
            PositioningTransformerV3Service.BuildTeamSideMask(0),
            allTrue,
            PositioningTransformerV3Service.BuildContextualStructuralMask(),
            onnxHasValidCandidate: true);

        Assert.Equal(40, pred.DecodedSpotIndex);
        Assert.False(pred.SelectedSpotInAuthoritativeCanaryMask);
        Assert.True(pred.AuthoritativeCanaryEligibleCount > 0);
    }

    [Fact]
    public void V2AndV3CanRunSideBySide()
    {
        Assert.True(File.Exists(V2OnnxPath));
        using var v2 = new PositioningTransformerService();
        Assert.True(v2.LoadModel(V2OnnxPath, V2ExpectedSha256), $"V2 failed: {v2.LastLoadError}");

        using var v3 = LoadV3OrThrow();
        var input = MakeValidInput(5);

        var v2Preds = v2.PredictShadowBatch(input);
        var v3Preds = v3.PredictShadowBatch(input);

        Assert.Equal(5, v2Preds.Length);
        Assert.Equal(5, v3Preds.Length);
        Assert.All(v2Preds, p => Assert.True(p.InferenceSuccess));
        Assert.All(v3Preds, p =>
        {
            Assert.True(p.InferenceSuccess);
            Assert.True(p.HasValidCandidate);
            Assert.Equal(0, p.GrantsIssued);
            Assert.Equal(0, p.LeasesAcquired);
        });
    }

    [Fact]
    public void V2RemainsDefaultUnlessExplicitlyConfigured()
    {
        var defCfg = PositioningV3AdapterConfig.FromEnvironment(_ => null);
        Assert.Equal("V2", defCfg.ActiveModelVersion);
        Assert.True(defCfg.V3ShadowEnabled);
        Assert.False(defCfg.V3AuthorityEnabled);

        var v3Cfg = PositioningV3AdapterConfig.FromEnvironment(name => name switch
        {
            PositioningV3AdapterConfig.EnvModelVersion => "V3",
            PositioningV3AdapterConfig.EnvV3AuthorityEnabled => "true",
            _ => null
        });
        Assert.Equal("V3", v3Cfg.ActiveModelVersion);
        Assert.True(v3Cfg.RawAuthorityEnvRequested);
        Assert.False(v3Cfg.V3AuthorityEnabled);
    }

    [Fact]
    public void V3ShadowCannotAcquireLease()
    {
        var leaseMgr = new MovementAuthorityLeaseManager();
        var canaryCtrl = new PositioningOneBotCanaryController(PositioningAuthorityMode.Off, false);

        using var svc = LoadV3OrThrow();
        var preds = svc.PredictShadowBatch(MakeValidInput(5));

        Assert.Equal(0L, svc.AuthorityLeasesIssued);
        Assert.Equal(0L, svc.AuthorityGrantsIssued);
        Assert.All(preds, p =>
        {
            Assert.False(p.AuthorityGranted);
            Assert.Equal(0, p.GrantsIssued);
            Assert.Equal(0, p.LeasesAcquired);
        });
        Assert.Null(leaseMgr.ActiveLease);
        Assert.Equal(0, canaryCtrl.ActiveLeaseCount);
        Assert.Equal(0, leaseMgr.ComputeAccountingSummary().AuthorityResidue);
    }

    [Fact]
    public void V3ShadowCannotChangeDestination()
    {
        using var svc = LoadV3OrThrow();
        var pred = svc.PredictShadowBatch(MakeValidInput(1))[0];
        string utilityDest = "a_firebox_ninja_hold";
        string effectiveDest = ShadowModeGuard.ShadowModeV3CannotAffectBotDecision(utilityDest, pred);

        Assert.Equal(utilityDest, effectiveDest);
        Assert.False(pred.DestinationOverwritten);
    }

    [Fact]
    public void V3ShadowCannotOverwriteUtilityAi()
    {
        using var svc = LoadV3OrThrow();
        var pred = svc.PredictShadowBatch(MakeValidInput(1))[0];
        var utilityDec = new UtilityPositioningDecision
        {
            UtilityState = "Staging",
            UtilitySector = "B",
            UtilitySpot = "b_short_pillar_hold_apps",
            UtilityDestination = "b_short_pillar_hold_apps",
            UtilityPlanSite = "B",
            UtilityRole = "ANCHOR",
            UtilityDecisionTick = 420,
            UtilityDecisionSource = "_currentPlan",
            UtilityDecisionAvailable = true
        };

        var result = ShadowModeGuard.ShadowModeV3CannotAffectBotDecision(utilityDec, pred);
        Assert.Equal(utilityDec.UtilityState, result.UtilityState);
        Assert.Equal(utilityDec.UtilitySector, result.UtilitySector);
        Assert.Equal(utilityDec.UtilitySpot, result.UtilitySpot);
        Assert.Equal(utilityDec.UtilityDestination, result.UtilityDestination);
        Assert.False(pred.UtilityOverwritten);
        Assert.True(pred.FallbackToUtility);
    }

    [Fact]
    public void RuntimeRoundIdentityIsPreserved()
    {
        var tracker = new RuntimeRoundIdentityTracker();
        tracker.OnRoundStart("run_test", isWarmup: false, ctScore: 0, trScore: 0, scoreRoundId: 1, internalRoundId: 1, officialRoundNumber: 1, tick: 100, autoSealedPrevious: false, autoSealedPreviousMatchPhase: "NONE");
        tracker.OnFreezeEnd(tick: 200, serverTime: 10.0);
        Assert.Equal(1L, tracker.ActiveInstanceId);

        tracker.OnRoundEnd(tick: 500, ctScore: 1, trScore: 0);
        tracker.OnRoundStart("run_test", isWarmup: false, ctScore: 1, trScore: 0, scoreRoundId: 2, internalRoundId: 2, officialRoundNumber: 2, tick: 600, autoSealedPrevious: false, autoSealedPreviousMatchPhase: "LIVE");
        tracker.OnFreezeEnd(tick: 700, serverTime: 25.0);
        Assert.Equal(2L, tracker.ActiveInstanceId);

        var corr = tracker.BuildCorrelation("run_test", "CT", botSlot: 3);
        Assert.True(corr.Complete);
        Assert.Equal(2L, corr.RuntimeRoundInstanceId);
        Assert.Equal(2, corr.ScoreRoundId);

        using var svc = LoadV3OrThrow();
        var pred = svc.PredictShadowBatch(MakeValidInput(1))[0];
        var rec = PositioningV3ShadowTelemetryLogger.BuildRecord(
            "run_test", 12, 0, 1, 1, 710, corr.RuntimeRoundInstanceId, corr.ScoreRoundId, corr.Complete,
            "de_mirage", 3, "slot_p", "CT", svc.Config, V2ExpectedSha256,
            svc.LoadedModelSha256, svc.LoadedExternalDataSha256, null, pred, null, null);

        Assert.Equal(2L, rec.RuntimeRoundInstanceId);
        Assert.True(rec.RoundIdentityValid);
    }

    [Fact]
    public void BatchOneInferenceWorks()
    {
        using var svc = LoadV3OrThrow();
        var preds = svc.PredictShadowBatch(MakeValidInput(1, new[] { 0L }));
        Assert.Single(preds);
        var p = preds[0];
        Assert.True(p.InputValid);
        Assert.True(p.InferenceSuccess);
        Assert.True(p.HasValidCandidate);
        Assert.InRange(p.DecodedStateId, 0, 3);
        Assert.InRange(p.DecodedSpotIndex, 0, 52);
        Assert.True(PositioningSpotSemanticContract.TryGetNeuralSectorByIndex(p.DecodedSpotIndex, out string sec));
        Assert.Equal(sec, p.DecodedSectorName);
    }

    [Fact]
    public void BatchFiveInferenceWorks()
    {
        using var svc = LoadV3OrThrow();
        var preds = svc.PredictShadowBatch(MakeValidInput(5, new[] { 0L, 0L, 1L, 0L, 1L }));
        Assert.Equal(5, preds.Length);
        foreach (var (p, idx) in preds.Select((p, idx) => (p, idx)))
        {
            Assert.True(p.InferenceSuccess);
            Assert.True(p.HasValidCandidate);
            Assert.InRange(p.DecodedStateId, 0, 3);
            Assert.True(PositioningSpotSemanticContract.TryGetNeuralSectorByIndex(p.DecodedSpotIndex, out string sec));
            Assert.Equal(sec, p.DecodedSectorName);
            string expectedTeam = (idx == 2 || idx == 4) ? "TR" : "CT";
            Assert.Contains(PositioningTransformerV3Service.CatalogSides[p.DecodedSpotIndex], new[] { expectedTeam, "ANY" });
        }
    }

    [Fact]
    public void ExternalDataHashIsVerified()
    {
        using var svc = LoadV3OrThrow();
        Assert.Equal(PositioningTransformerV3Service.ExpectedOnnxSha256, svc.LoadedModelSha256);
        Assert.Equal(PositioningTransformerV3Service.ExpectedExternalDataSha256, svc.LoadedExternalDataSha256);

        using var badHashSvc = new PositioningTransformerV3Service();
        bool ok = badHashSvc.LoadModel(
            V3OnnxPath,
            PositioningTransformerV3Service.ExpectedOnnxSha256,
            new string('0', 64));
        Assert.False(ok);
        Assert.Equal("EXTERNAL_DATA_SHA256_MISMATCH", badHashSvc.LastLoadError);
    }

    [Fact]
    public void CausalStateContractHasSevenIndices()
    {
        Assert.Equal(7, PositioningTransformerV3Service.CausalStateCount);
        Assert.Equal(
            new[] { "TRANSIT", "CLEARANCE", "STAGING", "HOLD", "OBJECTIVE", "RETAKE", "SAVE" },
            PositioningTransformerV3Service.CausalStateNames);
        Assert.Equal(7, PositioningTransformerV3Service.CausalStateCandidateMask.Length);

        using var svc = LoadV3OrThrow();
        var pred = svc.PredictShadowBatch(MakeValidInput(1))[0];
        Assert.Equal(7, pred.RawStateProbabilities.Length);
        Assert.Equal(7, pred.MaskedStateProbabilities.Length);
    }

    [Fact]
    public void OnlyFourCausalStatesAreDecoded()
    {
        Assert.Equal(
            new[] { true, true, true, true, false, false, false },
            PositioningTransformerV3Service.CausalStateCandidateMask);

        var allTrue = Enumerable.Repeat(true, PositioningTransformerV3Service.SpotCount).ToArray();
        for (int peak = 0; peak < 7; peak++)
        {
            var logits = Enumerable.Repeat(-1f, 7).ToArray();
            logits[peak] = 10f;
            var pred = PositioningTransformerV3Service.DecodeRowForTest(
                logits, new float[5], new float[53], new float[53],
                PositioningTransformerV3Service.BuildTeamSideMask(0),
                allTrue,
                PositioningTransformerV3Service.BuildContextualStructuralMask(),
                onnxHasValidCandidate: true);

            Assert.InRange(pred.DecodedStateId, 0, 3);
            Assert.Equal(0f, pred.MaskedStateProbabilities[4]);
            Assert.Equal(0f, pred.MaskedStateProbabilities[5]);
            Assert.Equal(0f, pred.MaskedStateProbabilities[6]);
        }
    }

    [Fact]
    public void ObjectiveRetakeSaveFallBackToUtility()
    {
        var allTrue = Enumerable.Repeat(true, PositioningTransformerV3Service.SpotCount).ToArray();
        foreach (int idx in new[] { 4, 5, 6 })
        {
            var logits = Enumerable.Repeat(-5f, 7).ToArray();
            logits[idx] = 18f;
            var pred = PositioningTransformerV3Service.DecodeRowForTest(
                logits, new float[5], new float[53], new float[53],
                PositioningTransformerV3Service.BuildTeamSideMask(0),
                allTrue,
                PositioningTransformerV3Service.BuildContextualStructuralMask(),
                onnxHasValidCandidate: true);

            Assert.True(pred.RawStateIsUnsupported);
            Assert.True(pred.WouldTriggerUnsupportedStateFallbackIfAuthoritative);
            Assert.True(pred.FallbackToUtility);
            Assert.Equal(0, pred.GrantsIssued);
            Assert.Equal(0, pred.LeasesAcquired);
        }
    }

    [Fact]
    public void ZeroAccountingResidue()
    {
        var leaseMgr = new MovementAuthorityLeaseManager();
        var summary = leaseMgr.ComputeAccountingSummary();
        Assert.Equal(0, summary.AuthorityResidue);
        Assert.Equal(0, summary.LeasesAcquired);
        Assert.Equal(0, summary.ActiveLeasesAtRoundEnd);
        Assert.Equal(0, summary.UnauthorizedOverwrites);

        string tempLog = Path.Combine(Path.GetTempPath(), "csbot_v3_shadow_log_" + Guid.NewGuid().ToString("N") + ".jsonl");
        try
        {
            using var svc = LoadV3OrThrow();
            var pred = svc.PredictShadowBatch(MakeValidInput(1))[0];
            using (var logger = new PositioningV3ShadowTelemetryLogger(tempLog))
            {
                logger.Enqueue(PositioningV3ShadowTelemetryLogger.BuildRecord(
                    "run_zero", 1, 0, 1, 1, 100, 1, 1, true, "de_mirage", 0, "p0", "CT",
                    svc.Config, V2ExpectedSha256, svc.LoadedModelSha256, svc.LoadedExternalDataSha256,
                    null, pred, null, null));
            }

            string[] lines = File.ReadAllLines(tempLog);
            Assert.Single(lines);
            using var doc = JsonDocument.Parse(lines[0]);
            Assert.Equal(0, doc.RootElement.GetProperty("grants").GetInt32());
            Assert.Equal(0, doc.RootElement.GetProperty("leases").GetInt32());
            Assert.False(doc.RootElement.GetProperty("destination_overwritten").GetBoolean());
            Assert.False(doc.RootElement.GetProperty("v3_authority_enabled").GetBoolean());
        }
        finally
        {
            if (File.Exists(tempLog)) File.Delete(tempLog);
        }
    }

    [Fact]
    public void Existing284TestsRemainGreen()
    {
        string py311 = @"C:\Users\ricar\AppData\Local\Programs\Python\Python311\python.exe";
        string pythonExe = File.Exists(py311) ? py311 : "python";
        var suites = new[]
        {
            "tests/test_causal_state_full_2b1014.py",
            "tests/test_causal_state_pilot_2b1013.py",
            "tests/test_state_observability_2b1012.py",
            "tests/test_state_diagnostics_2b10111.py",
            "tests/test_state_diagnostics_2b1011.py",
            "tests/test_state_balance_2b1010.py",
            "tests/test_state_balance_2b109.py",
            "tests/test_v3_retrain_2b108.py",
            "tests/test_phase3a_1_forensic_reconciliation.py",
            "tests/test_phase3a_2_objective_save_enrichment.py",
            "tests/test_governance_1_2_lean.py"
        };

        var psi = new ProcessStartInfo
        {
            FileName = pythonExe,
            Arguments = "-m pytest -q " + string.Join(" ", suites),
            WorkingDirectory = RepoRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        psi.Environment["PYTHONPATH"] = RepoRoot;
        using var proc = Process.Start(psi)!;
        string stdout = proc.StandardOutput.ReadToEnd();
        string stderr = proc.StandardError.ReadToEnd();
        proc.WaitForExit(120_000);

        Assert.Equal(0, proc.ExitCode);
        Assert.Contains("284 passed", stdout, StringComparison.OrdinalIgnoreCase);
    }
}
