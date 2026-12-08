using System;
using System.IO;
using System.Linq;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Testes unitarios direcionados da Macrofase 2B.10.23 (Etapa 1):
/// validacao do carregamento isolado TR-Shadow-only para o candidato
/// de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx sem alterar CT/V2/thresholds.
/// </summary>
public sealed class PositioningV3TrShadowModelLoader2B1023Tests
{
    private static readonly string RepoRoot = FindRepoRoot();
    private static readonly string CtV3OnnxPath = Path.Combine(
        RepoRoot, "models", "positioning", PositioningTransformerV3Service.DefaultModelFileName);
    private static readonly string TrV32OnnxPath = Path.Combine(
        RepoRoot, "models", "positioning", "de_mirage_positioning_hybrid_v3_2_tr_candidate.onnx");
    private const string TrV32ExternalDataName = "positioning_transformer_hybrid_v3_2_tr_candidate.onnx.data";
    private const string TrV32ExpectedOnnxSha256 = "75ce17e19a660b5b79886df9f17f4ae6e717e1f92228e6d175ad2202543658be";
    private const string TrV32ExpectedExternalDataSha256 = "a08251b496a03440f2c5a448151c99c6d54f977dc2af37cefdc7fca33cadf89a";
    private const string CtExpectedOnnxSha256 = "4caad604911b1bf94a12ccc4fbd55277e072cb131314b52f3d17525f2fc7aa9a";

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

    private static PositioningShadowInferenceInput MakeValidTrBatch(int batchSize = 2)
    {
        int b = batchSize;
        var selfHist = new float[b * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.FeatureCount];
        var teammates = new float[b * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots * PositioningTransformerContract.FeatureCount];
        var tMask = Enumerable.Repeat(1.0f, b * PositioningTransformerContract.SequenceLength).ToArray();
        var tmMask = Enumerable.Repeat(1.0f, b * PositioningTransformerContract.SequenceLength * PositioningTransformerContract.TeammateSlots).ToArray();
        var candMask = Enumerable.Repeat(true, b * PositioningTransformerV3Service.SpotCount).ToArray();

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
            TeamIdx = Enumerable.Repeat(1L, b).ToArray(),
            RoleIdx = Enumerable.Range(0, b).Select(i => (long)(i % 5)).ToArray(),
            StageIdx = Enumerable.Range(0, b).Select(i => (long)(i % 6)).ToArray(),
            ObjectiveEligible = new bool[b],
            RetakeEligible = new bool[b],
            PlayerAlive = Enumerable.Repeat(true, b).ToArray()
        };
    }

    [Fact]
    public void TrV32OnnxLoadsWithVerifiedSha256AndZeroAuthority()
    {
        Assert.True(File.Exists(TrV32OnnxPath), $"Missing TR V3.2 ONNX: {TrV32OnnxPath}");
        string extPath = Path.Combine(Path.GetDirectoryName(TrV32OnnxPath)!, TrV32ExternalDataName);
        Assert.True(File.Exists(extPath), $"Missing TR V3.2 external data: {extPath}");

        using var svc = new PositioningTransformerV3Service();
        bool loaded = svc.LoadModel(
            TrV32OnnxPath,
            TrV32ExpectedOnnxSha256,
            TrV32ExpectedExternalDataSha256,
            TrV32ExternalDataName);

        Assert.True(loaded, $"Expected TR V3.2 ONNX load success, got error: {svc.LastLoadError}");
        Assert.True(svc.IsLoaded);
        Assert.True(svc.WarmupSuccess);
        Assert.Equal(TrV32ExpectedOnnxSha256, svc.LoadedModelSha256);
        Assert.Equal(TrV32ExpectedExternalDataSha256, svc.LoadedExternalDataSha256);
        Assert.Equal(0L, svc.AuthorityGrantsIssued);
        Assert.Equal(0L, svc.AuthorityLeasesIssued);

        var preds = svc.PredictShadowBatch(MakeValidTrBatch(2));
        Assert.Equal(2, preds.Length);
        foreach (var pred in preds)
        {
            Assert.True(pred.InferenceSuccess);
            Assert.Equal(PositioningTransformerV3Service.SpotCount, pred.MaskedSpotProbabilities.Length);
            Assert.All(pred.MaskedSpotProbabilities, v => Assert.False(float.IsNaN(v)));
            Assert.InRange(pred.DecodedSpotIndex, 0, PositioningTransformerV3Service.SpotCount - 1);
            Assert.False(string.IsNullOrWhiteSpace(pred.DecodedSpotId));
            Assert.False(string.IsNullOrWhiteSpace(pred.DecodedStateName));
            Assert.False(string.IsNullOrWhiteSpace(pred.DecodedSectorName));
            Assert.Equal(0L, svc.AuthorityGrantsIssued);
            Assert.Equal(0L, svc.AuthorityLeasesIssued);
        }
    }

    [Fact]
    public void TrV32LoaderRejectsMismatchedSha256()
    {
        using var svc = new PositioningTransformerV3Service();
        bool loaded = svc.LoadModel(
            TrV32OnnxPath,
            new string('0', 64),
            TrV32ExpectedExternalDataSha256,
            TrV32ExternalDataName);

        Assert.False(loaded);
        Assert.False(svc.IsLoaded);
        Assert.Equal("ONNX_SHA256_MISMATCH", svc.LastLoadError);
    }

    [Fact]
    public void CtBaselineRemainsFrozenAndUntouched()
    {
        Assert.Equal(CtExpectedOnnxSha256, PositioningTransformerV3Service.ExpectedOnnxSha256);
        Assert.True(File.Exists(CtV3OnnxPath));

        using var ctSvc = new PositioningTransformerV3Service();
        Assert.True(ctSvc.LoadModel(CtV3OnnxPath), $"CT baseline load error: {ctSvc.LastLoadError}");
        Assert.Equal(CtExpectedOnnxSha256, ctSvc.LoadedModelSha256);
    }
}
