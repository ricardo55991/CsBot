using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.4 §12 — decodificação conjunta setor↔spot (Shadow-only), auditoria de viés MID,
/// distribuição do dataset, invariantes de threshold/ONNX/lease/identidade e resíduo contábil.
/// Determinístico: nenhuma dependência de runtime CS2.
/// </summary>
public sealed class JointDecoder2B104Tests
{
    private const int SpotCount = PositioningTransformerContract.CandidateSpotCount;

    // ------------------------------------------------------------------ helpers
    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? AppContext.BaseDirectory;
    }

    private static string AnalysisDir() => Path.Combine(
        RepoRoot(), "training_runs", "positioning_v2_real_temporal",
        "positioning_authority_canary_v1", "ct_single", "joint_decoder_analysis_v1");

    private static string Sha256OfFile(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    private static string Source(string file) =>
        File.ReadAllText(Path.Combine(RepoRoot(), "src", "CsBotManager", file));

    private static string CanonicalSector(int index) => PositioningSpotSemanticContract.NeuralSectors[index];

    /// <summary>Vetor de setores com valores nomeados; o restante fica com o valor residual informado.</summary>
    private static float[] SectorVector(float fallback, params (string Sector, float P)[] named)
    {
        var v = new float[] { fallback, fallback, fallback, fallback, fallback };
        foreach (var (sector, p) in named)
        {
            v[JointSectorSpotDecoder.SectorIndexOf(sector)] = p;
        }
        return v;
    }

    private static float[] SpotVector(int hotIndex, float hotProbability, int[]? secondary = null, float secondaryProbability = 0f)
    {
        var v = new float[SpotCount];
        float spread = (1f - hotProbability - secondaryProbability * (secondary?.Length ?? 0)) / (SpotCount - 1 - (secondary?.Length ?? 0));
        for (int i = 0; i < SpotCount; i++) v[i] = spread;
        v[hotIndex] = hotProbability;
        if (secondary != null)
        {
            foreach (int s in secondary) v[s] = secondaryProbability;
        }
        return v;
    }

    private static JointDecoderInput Input(
        float[] sectors,
        float[] spots,
        bool[]? eligible = null,
        bool[]? reachable = null,
        bool[]? certified = null,
        bool[]? roleCompatible = null,
        int independentSector = -1,
        int independentSpot = -1,
        float alpha = JointSectorSpotDecoder.DefaultAlpha,
        float beta = JointSectorSpotDecoder.DefaultBeta)
    {
        var canon = new string[SpotCount];
        for (int i = 0; i < SpotCount; i++) canon[i] = CanonicalSector(i);
        var elig = eligible ?? Enumerable.Repeat(true, SpotCount).ToArray();
        return new JointDecoderInput
        {
            SectorProbabilities = sectors,
            SpotProbabilities = spots,
            SpotCanonicalSectors = canon,
            SpotEligible = elig,
            SpotReachable = reachable,
            SpotRouteCertified = certified,
            SpotRoleCompatible = roleCompatible,
            IndependentSectorTop1Index = independentSector,
            IndependentSpotTop1Index = independentSpot,
            Alpha = alpha,
            Beta = beta
        };
    }

    private static string MethodBody(string source, string signature, string nextSignature)
    {
        int i = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "assinatura ausente: " + signature);
        int j = source.IndexOf(nextSignature, i, StringComparison.Ordinal);
        Assert.True(j > i, "limite final ausente: " + nextSignature);
        return source.Substring(i, j - i);
    }

    // ============================================================ §12.1
    [Fact]
    public void JointDecoderAlwaysReturnsCoherentSectorSpot()
    {
        var rnd = new Random(20261117);
        for (int trial = 0; trial < 200; trial++)
        {
            var sectors = new float[5];
            double sum = 0;
            for (int i = 0; i < 5; i++) { sectors[i] = (float)rnd.NextDouble(); sum += sectors[i]; }
            for (int i = 0; i < 5; i++) sectors[i] = (float)(sectors[i] / sum);

            var spots = new float[SpotCount];
            double ssum = 0;
            for (int i = 0; i < SpotCount; i++) { spots[i] = (float)rnd.NextDouble(); ssum += spots[i]; }
            for (int i = 0; i < SpotCount; i++) spots[i] = (float)(spots[i] / ssum);

            var result = JointSectorSpotDecoder.Decode(Input(sectors, spots, independentSector: 0, independentSpot: 1));
            Assert.True(result.Success);
            Assert.InRange(result.SelectedSpotIndex, 0, SpotCount - 1);
            Assert.Equal(CanonicalSector(result.SelectedSpotIndex), result.SelectedSector);
            Assert.Equal(JointSectorSpotDecoder.SectorIndexOf(result.SelectedSector), result.SelectedSectorIndex);
        }
    }

    // ============================================================ §12.2
    [Fact]
    public void JointDecoderUsesCanonicalSpotSector()
    {
        int midSpot = 37;   // mid_catwalk_short
        int aSpot = 27;     // a_firebox_ninja_hold
        Assert.Equal("MID", CanonicalSector(midSpot));
        Assert.Equal("A", CanonicalSector(aSpot));

        // Setor independente favorece A, mas o spot dominante é MID.
        var sectors = SectorVector(0.02f, ("A", 0.50f), ("MID", 0.44f), ("B", 0.02f));
        var spots = SpotVector(midSpot, 0.60f, new[] { aSpot }, 0.35f);

        var result = JointSectorSpotDecoder.Decode(Input(sectors, spots, independentSector: (int)NextSectorKind.A, independentSpot: midSpot));

        Assert.True(result.Success);
        Assert.Equal(midSpot, result.SelectedSpotIndex);
        Assert.Equal("MID", result.SelectedSector);
        Assert.Equal("A", result.IndependentSectorLabel);
        // O par independente (setor A + spot MID) é incoerente — é exatamente o defeito do 2B.10.3.
        Assert.False(result.IndependentPairCompatible);
        // O primeiro spot coerente com o setor independente (A) é o segundo colocado no ranking conjunto.
        Assert.Equal(2, result.FirstCoherentRank);
        Assert.Equal(aSpot, result.FirstCoherentSpotIndex);
    }

    // ============================================================ §12.3
    [Fact]
    public void JointDecoderAppliesAllMasksBeforeScoring()
    {
        int blocked = 5;
        var sectors = SectorVector(0.05f, (CanonicalSector(blocked), 0.80f));
        var spots = SpotVector(blocked, 0.95f);

        var eligible = Enumerable.Repeat(true, SpotCount).ToArray();
        eligible[blocked] = false;

        var result = JointSectorSpotDecoder.Decode(Input(sectors, spots, eligible));

        Assert.True(result.Success);
        Assert.NotEqual(blocked, result.SelectedSpotIndex);
        // Nunca seleciona spot fora da máscara aplicada.
        var input = Input(sectors, spots, eligible);
        var ranking = JointSectorSpotDecoder.BuildRanking(input);
        Assert.All(ranking, c => Assert.True(eligible[c.SpotIndex]));
        Assert.DoesNotContain(ranking, c => c.SpotIndex == blocked);
    }

    // ============================================================ §12.4
    [Fact]
    public void JointDecoderCannotSelectWrongSideSpot()
    {
        // Spot T_ONLY no contrato V2: nunca pode ser candidato de um bot CT.
        int tOnlySpot = Array.IndexOf(PositioningTransformerContract.V2SpotClassifications, "T_ONLY");
        Assert.True(tOnlySpot >= 0);

        // O contrato V2 já o remove da máscara de um bot CT (lado), antes de qualquer score.
        var ctMask = PositioningTransformerContract.BuildV2CandidateMask(isTerrorist: false);
        Assert.False(ctMask[tOnlySpot]);

        // Mesmo com probabilidade de spot dominante, um único setor T sem suporte não é escolhido.
        var sectors = SectorVector(0.10f, ("T", 0f), ("B", 0.60f), ("MID", 0.20f));
        var spots = SpotVector(tOnlySpot, 0.90f);

        var eligible = Enumerable.Repeat(true, SpotCount).ToArray();
        eligible[tOnlySpot] = false;   // máscara de lado aplicada

        var result = JointSectorSpotDecoder.Decode(Input(sectors, spots, eligible,
            independentSector: (int)NextSectorKind.B, independentSpot: tOnlySpot));

        Assert.True(result.Success);
        Assert.NotEqual(tOnlySpot, result.SelectedSpotIndex);
        Assert.NotEqual("T", result.SelectedSector);
        Assert.True(result.SelectedSectorProbability > 0f);
    }

    // ============================================================ §12.5
    [Fact]
    public void JointDecoderCannotSelectRoleIncompatibleSpot()
    {
        int best = 0;
        var sectors = SectorVector(0.05f, (CanonicalSector(best), 0.80f));
        var spots = SpotVector(best, 0.90f);

        var roleOk = Enumerable.Repeat(true, SpotCount).ToArray();
        roleOk[best] = false;

        var result = JointSectorSpotDecoder.Decode(Input(sectors, spots, eligible: null, reachable: null, certified: null, roleCompatible: roleOk));

        Assert.True(result.Success);
        Assert.NotEqual(best, result.SelectedSpotIndex);
    }

    // ============================================================ §12.6
    [Fact]
    public void JointDecoderCannotSelectUnreachableSpot()
    {
        int best = 1;
        var sectors = SectorVector(0.05f, (CanonicalSector(best), 0.80f));
        var spots = SpotVector(best, 0.90f);

        var reachable = Enumerable.Repeat(true, SpotCount).ToArray();
        reachable[best] = false;

        var result = JointSectorSpotDecoder.Decode(Input(sectors, spots, eligible: null, reachable: reachable));

        Assert.True(result.Success);
        Assert.NotEqual(best, result.SelectedSpotIndex);
        Assert.True(result.PhysicallyBlockedCount >= 1);
    }

    // ============================================================ §12.7
    [Fact]
    public void JointDecoderCannotSelectUncertifiedRoute()
    {
        int best = 2;
        var sectors = SectorVector(0.05f, (CanonicalSector(best), 0.80f));
        var spots = SpotVector(best, 0.90f);

        var certified = Enumerable.Repeat(true, SpotCount).ToArray();
        certified[best] = false;

        var result = JointSectorSpotDecoder.Decode(Input(sectors, spots, eligible: null, reachable: null, certified: certified));

        Assert.True(result.Success);
        Assert.NotEqual(best, result.SelectedSpotIndex);
        // A lista inteira de candidatos continua certificada.
        var input = Input(sectors, spots, eligible: null, reachable: null, certified: certified);
        Assert.All(JointSectorSpotDecoder.BuildRanking(input), c => Assert.True(certified[c.SpotIndex]));
    }

    // ============================================================ §12.8
    [Fact]
    public void EmptyCandidateSetFallsBackToUtility()
    {
        var sectors = SectorVector(0.20f);
        var spots = new float[SpotCount];
        spots[0] = 1f;
        var eligible = new bool[SpotCount];

        var result = JointSectorSpotDecoder.Decode(Input(sectors, spots, eligible));

        Assert.False(result.Success);
        Assert.Equal(JointSectorSpotDecoder.ReasonNoEligibleCandidate, result.Reason);
        Assert.Equal(-1, result.SelectedSpotIndex);
        Assert.Empty(result.SelectedSpotId);
        Assert.Equal(0, result.EligibleCandidateCount);
    }

    // ============================================================ §12.9
    [Fact]
    public void JointScoreUsesSectorAndSpotProbability()
    {
        int idx = 36;   // mid_underground_sub
        float pSector = 0.4123f;
        float pSpot = 0.2711f;
        var sectors = SectorVector(0.02f, (CanonicalSector(idx), pSector), ("A", 0.10f));
        var spots = SpotVector(idx, pSpot);

        var result = JointSectorSpotDecoder.Decode(Input(sectors, spots));
        Assert.True(result.Success);
        Assert.Equal(idx, result.SelectedSpotIndex);

        double expected = Math.Log(pSector) + Math.Log(pSpot);
        Assert.Equal(expected, result.JointScore, 4);
        Assert.Equal(pSector, result.SelectedSectorProbability, 6);
        Assert.Equal(pSpot, result.SelectedSpotProbability, 6);

        // alpha/beta ponderados.
        var weighted = JointSectorSpotDecoder.Decode(Input(sectors, spots, alpha: 1.5f, beta: 0.5f));
        double expectedWeighted = 1.5 * Math.Log(pSector) + 0.5 * Math.Log(pSpot);
        Assert.Equal(expectedWeighted, weighted.JointScore, 4);
    }

    // ============================================================ §12.10
    [Fact]
    public void JointMarginUsesBestAndSecondJointCandidate()
    {
        int a = 0, b = 1;
        var sectors = SectorVector(0.05f, (CanonicalSector(a), 0.70f));
        var spots = new float[SpotCount];
        for (int i = 0; i < SpotCount; i++) spots[i] = 0.001f;
        spots[a] = 0.50f;
        spots[b] = 0.30f;

        var result = JointSectorSpotDecoder.Decode(Input(sectors, spots));
        Assert.True(result.Success);
        Assert.Equal(a, result.SelectedSpotIndex);

        var ranking = JointSectorSpotDecoder.BuildRanking(Input(sectors, spots));
        Assert.True(ranking.Count >= 2);
        Assert.Equal(ranking[0].JointScore, result.JointScore, 5);
        Assert.Equal(ranking[1].JointScore, result.SecondJointScore, 5);
        Assert.Equal(result.JointScore - result.SecondJointScore, result.JointMargin, 5);
        Assert.True(result.JointMargin > 0f);
    }

    // ============================================================ §12.11
    [Fact]
    public void LowProbabilityCoherentPairIsNotForced()
    {
        // Caso A: o setor canônico do melhor spot tem probabilidade EXATA 0 (classe mascarada).
        int idx = 31;  // a_shadow_under_palace (A)
        var sectorsZeroA = new float[5];
        sectorsZeroA[(int)NextSectorKind.A] = 0f;
        sectorsZeroA[(int)NextSectorKind.MID] = 0.45f;
        sectorsZeroA[(int)NextSectorKind.B] = 0.45f;
        sectorsZeroA[(int)NextSectorKind.CT] = 0.10f;
        sectorsZeroA[(int)NextSectorKind.T] = 0f;
        var spots = SpotVector(idx, 0.80f);

        // Elegível apenas o spot cujo setor tem suporte zero.
        var eligible = new bool[SpotCount];
        eligible[idx] = true;

        var resultA = JointSectorSpotDecoder.Decode(Input(sectorsZeroA, spots, eligible));
        Assert.False(resultA.Success);
        Assert.Equal(JointSectorSpotDecoder.ReasonDegenerateSectorProbability, resultA.Reason);

        // Caso B: probabilidade de spot exatamente 0 apesar de elegível.
        var spotsZero = new float[SpotCount];
        var eligibleB = new bool[SpotCount];
        int only = 27;
        eligibleB[only] = true;
        var resultB = JointSectorSpotDecoder.Decode(Input(SectorVector(0.10f, ("A", 0.55f)), spotsZero, eligibleB));
        Assert.False(resultB.Success);
        Assert.Equal(JointSectorSpotDecoder.ReasonDegenerateSpotProbability, resultB.Reason);
    }

    // ============================================================ §12.12
    [Fact]
    public void IndependentDecoderRemainsBaselineOnly()
    {
        string gate = Source("PositioningAuthorityEligibilityGate.cs");
        string canary = Source("PositioningOneBotCanaryController.cs");
        string plugin = Source("CsBotManagerPlugin.cs");

        Assert.DoesNotContain("JointSectorSpotDecoder", gate);
        Assert.DoesNotContain("JointDecoder", gate);
        Assert.DoesNotContain("JointSectorSpotDecoder", canary);
        Assert.DoesNotContain("JointDecoder", canary);

        string batch = MethodBody(plugin,
            "private void EvaluateCtSingleAuthorityForBatch(",
            "private void RecordCalibrationSample(");
        // O corpo do batch não consome a decisão conjunta: apenas registra.
        Assert.DoesNotContain("joint.SelectedSpotId", batch);
        Assert.DoesNotContain("joint.SelectedSector", batch);

        // O caminho conjunto está isolado no método de registro.
        string record = MethodBody(plugin, "private void RecordJointDecoderSample(", "private static string NormalizePositioningSector(");
        Assert.Contains("JointSectorSpotDecoder.Decode", record);
    }

    // ============================================================ §12.13
    [Fact]
    public void MidSpotBiasAuditIsMaterialized()
    {
        string path = Path.Combine(AnalysisDir(), "mid_spot_bias_root_cause.json");
        Assert.True(File.Exists(path), "artefato ausente: " + path);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        Assert.Equal("REAL", root.GetProperty("nature").GetString());
        Assert.True(root.GetProperty("questions").GetArrayLength() >= 10);
        Assert.True(root.GetProperty("target_spots").GetArrayLength() >= 2);
        Assert.Equal(64, root.GetProperty("source_stream_sha256").GetString()!.Length);
    }

    // ============================================================ §12.14
    [Fact]
    public void DatasetDistributionAuditIsMaterialized()
    {
        string path = Path.Combine(AnalysisDir(), "training_label_distribution_audit.json");
        Assert.True(File.Exists(path), "artefato ausente: " + path);
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        var root = doc.RootElement;
        Assert.Equal("REAL", root.GetProperty("nature").GetString());
        Assert.Equal("train", root.GetProperty("split_used").GetString());
        Assert.True(root.GetProperty("by_spot").GetProperty("supervised_ct").GetArrayLength() > 0);
        Assert.True(root.GetProperty("classification").GetArrayLength() >= 1);
        Assert.Equal(0, root.GetProperty("test_rows_used").GetInt64());
    }

    // ============================================================ §12.15
    [Fact]
    public void ThresholdsRemainUnchanged()
    {
        Assert.Equal(0.75, PositioningTransformerContract.StateConfidenceThreshold, 6);
        Assert.Equal(0.80, PositioningTransformerContract.SectorConfidenceThreshold, 6);
        Assert.Equal(0.75, PositioningTransformerContract.SpotConfidenceThreshold, 6);
        Assert.Equal(0.10, PositioningTransformerContract.MarginThreshold, 6);

        string contract = Source("PositioningTransformerContract.cs");
        Assert.Contains("StateConfidenceThreshold = 0.75", contract);
        Assert.Contains("SectorConfidenceThreshold = 0.80", contract);
        Assert.Contains("SpotConfidenceThreshold = 0.75", contract);
        Assert.Contains("MarginThreshold = 0.10", contract);
    }

    // ============================================================ §12.16
    [Fact]
    public void OnnxHashesRemainUnchanged()
    {
        const string onnxSha = "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4";
        const string onnxDataSha = "bb2506c49dea2ee2ef6ade332b6ef2675d02325c19ba0644562ef8454f49ec69";

        string onnx = Path.Combine(RepoRoot(), "models", "positioning", "de_mirage_positioning_hybrid_v2.onnx");
        string onnxData = Path.Combine(RepoRoot(), "models", "positioning", "positioning_transformer_hybrid_v2.onnx.data");

        Assert.True(File.Exists(onnx));
        Assert.True(File.Exists(onnxData));
        Assert.Equal(onnxSha, Sha256OfFile(onnx));
        Assert.Equal(onnxDataSha, Sha256OfFile(onnxData));
    }

    // ============================================================ §12.17
    [Fact]
    public void NoNeuralLeaseIsAcquired()
    {
        string plugin = Source("CsBotManagerPlugin.cs");
        string record = MethodBody(plugin, "private void RecordJointDecoderSample(", "private static string NormalizePositioningSector(");

        foreach (string forbidden in new[]
                 {
                     "GrantAuthority", "TryStartCanaryForRound", "ReleaseLease",
                     "FinalizeSessionForSlot", "CanGrantCandidate", "AcquireLease", "_positioningOneBotCanary"
                 })
        {
            Assert.DoesNotContain(forbidden, record);
        }

        string decoder = Source("JointSectorSpotDecoder.cs");
        Assert.DoesNotContain("GrantAuthority", decoder);
        Assert.DoesNotContain("Lease", decoder);
        Assert.DoesNotContain("PositioningOneBotCanary", decoder);
    }

    // ============================================================ §12.18
    [Fact]
    public void RuntimeRoundIdentityRemainsValid()
    {
        var tracker = new RuntimeRoundIdentityTracker();
        const string runId = "run-2b104";

        // Stub sem FreezeEnd não consome RuntimeRoundInstanceId.
        Assert.Equal(RuntimeRoundStartOutcome.ProvisionalCreated,
            tracker.OnRoundStart(runId, false, 0, 0, 1, 1, 1, 64, false, "LIVE"));
        Assert.Equal(RuntimeRoundEndOutcome.RejectedStub, tracker.OnRoundEnd(74, 0, 0));
        Assert.Equal(0L, tracker.LastIssuedInstanceId);

        // Primeiro round canônico recebe exatamente o ID 1.
        Assert.Equal(RuntimeRoundStartOutcome.ProvisionalCreated,
            tracker.OnRoundStart(runId, false, 0, 0, 1, 2, 1, 266, false, "LIVE"));
        Assert.Equal(RuntimeRoundFreezeOutcome.Committed, tracker.OnFreezeEnd(203, 2.0, 6.0));
        Assert.Equal(1L, tracker.LastIssuedInstanceId);
        Assert.Equal(1, tracker.AdmittedRuntimeRounds);
        Assert.Equal(1, tracker.RejectedStubRounds);
    }

    // ============================================================ §12.19
    [Fact]
    public void OpeningPlannerHashesRemainUnchanged()
    {
        string snapshot = Path.Combine(AnalysisDir(), "input_snapshot.json");
        string protectedHashes = Path.Combine(AnalysisDir(), "protected_hashes.json");
        Assert.True(File.Exists(snapshot), "artefato ausente: " + snapshot);
        Assert.True(File.Exists(protectedHashes), "artefato ausente: " + protectedHashes);

        using var snapshotDoc = JsonDocument.Parse(File.ReadAllText(snapshot));
        using var protectedDoc = JsonDocument.Parse(File.ReadAllText(protectedHashes));

        var before = snapshotDoc.RootElement.GetProperty("files");
        var after = protectedDoc.RootElement.GetProperty("files");

        foreach (string key in new[] { "opening_route_controller_src", "nav_graph", "map_profile", "onnx", "onnx_data" })
        {
            string a = before.GetProperty(key).GetProperty("sha256").GetString()!;
            string b = after.GetProperty(key).GetProperty("sha256").GetString()!;
            Assert.Equal(64, a.Length);
            Assert.Equal(a, b);
        }
    }

    // ============================================================ §12.20
    [Fact]
    public void ZeroAccountingResidue()
    {
        string canaryStream = Path.Combine(AnalysisDir(), "positioning_one_bot_canary.jsonl");
        if (File.Exists(canaryStream))
        {
            int grants = 0;
            foreach (string line in File.ReadLines(canaryStream))
            {
                if (line.Contains("NEURAL_AUTHORITY_GRANTED", StringComparison.Ordinal) ||
                    line.Contains("NEURAL_ROUTE_STARTED", StringComparison.Ordinal))
                {
                    grants++;
                }
            }
            Assert.Equal(0, grants);
        }

        string verificationPath = Path.Combine(AnalysisDir(), "short_live_verification.json");
        Assert.True(File.Exists(verificationPath), "artefato ausente: " + verificationPath);
        using var doc = JsonDocument.Parse(File.ReadAllText(verificationPath));
        var root = doc.RootElement;
        Assert.Equal(0, root.GetProperty("neural_authority_grants").GetInt32());
        Assert.Equal(0, root.GetProperty("neural_leases").GetInt32());
        Assert.Equal(0, root.GetProperty("neural_route_started").GetInt32());
        Assert.Empty(root.GetProperty("blockers").EnumerateArray());
    }
}
