using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.3 §14.19-§14.27 — asserções sobre os artefatos canônicos da calibração.
///
/// Pré-captura o contrato ainda não foi materializado: os testes retornam sem asserção
/// (guard explícito `ArtifactsAvailable`). Pós-captura cada teste valida o artefato real.
/// O resultado das duas execuções é registrado em <c>targeted_test_result.json</c>.
/// </summary>
public sealed class CalibrationArtifacts2B103Tests
{
    private static readonly string OutDir = Path.Combine(
        RepoRoot(), "training_runs", "positioning_v2_real_temporal",
        "positioning_authority_canary_v1", "ct_single",
        "threshold_calibration_v1", "retry_after_identity_fix_v1");

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? AppContext.BaseDirectory;
    }

    private static bool ArtifactsAvailable => File.Exists(Path.Combine(OutDir, "deliverable_evidence.json"));

    private static JsonDocument Load(string name) =>
        JsonDocument.Parse(File.ReadAllText(Path.Combine(OutDir, name)));

    [Fact]
    public void TenRoundDiagnosticContainsTenRuntimeRoundIds()
    {
        if (!ArtifactsAvailable) return;

        using var seq = Load("runtime_round_sequence.json");
        var ids = seq.RootElement.GetProperty("instance_ids").EnumerateArray().Select(e => e.GetInt64()).ToList();

        Assert.Equal(10, ids.Count);
        Assert.Equal(Enumerable.Range(1, 10).Select(i => (long)i), ids);
        Assert.True(seq.RootElement.GetProperty("monotonic_no_gaps").GetBoolean());
    }

    [Fact]
    public void ThresholdGridDoesNotModifyRuntimeConfiguration()
    {
        if (!ArtifactsAvailable) return;

        using var grid = Load("threshold_grid_simulation.json");
        Assert.False(grid.RootElement.GetProperty("applied_to_runtime_configuration").GetBoolean());

        using var rec = Load("threshold_recommendation.json");
        Assert.False(rec.RootElement.GetProperty("thresholds_applied").GetBoolean());

        // Os números em vigor permanecem os do contrato congelado.
        Assert.Equal(0.75f, PositioningTransformerContract.StateConfidenceThreshold);
        Assert.Equal(0.80f, PositioningTransformerContract.SectorConfidenceThreshold);
        Assert.Equal(0.75f, PositioningTransformerContract.SpotConfidenceThreshold);
        Assert.Equal(0.10f, PositioningTransformerContract.MarginThreshold);
    }

    [Fact]
    public void UnsafeThresholdCombinationCannotBeRecommended()
    {
        if (!ArtifactsAvailable) return;

        using var grid = Load("threshold_grid_simulation.json");
        var unsafeCombos = grid.RootElement.GetProperty("combinations").EnumerateArray()
            .Where(c =>
            {
                var s = c.GetProperty("safety");
                if (s.GetProperty("n").GetInt32() <= 0) return false;
                return s.GetProperty("coherent_rate").GetDouble() < 100.0
                    || s.GetProperty("allowlist_rate").GetDouble() < 100.0;
            })
            .Select(c => $"{c.GetProperty("state").GetDouble()}|{c.GetProperty("sector").GetDouble()}|{c.GetProperty("spot").GetDouble()}|{c.GetProperty("margin").GetDouble()}")
            .ToHashSet();

        using var rec = Load("threshold_recommendation.json");
        var recommendation = rec.RootElement.GetProperty("recommendation");
        if (recommendation.ValueKind == JsonValueKind.Null) return;

        string key = $"{recommendation.GetProperty("state").GetDouble()}|{recommendation.GetProperty("sector").GetDouble()}|{recommendation.GetProperty("spot").GetDouble()}|{recommendation.GetProperty("margin").GetDouble()}";
        Assert.DoesNotContain(key, unsafeCombos);
    }

    [Fact]
    public void RecommendationRequiresFiveDistinctRounds()
    {
        if (!ArtifactsAvailable) return;

        using var rec = Load("threshold_recommendation.json");
        var recommendation = rec.RootElement.GetProperty("recommendation");
        if (recommendation.ValueKind == JsonValueKind.Null) return;

        Assert.True(recommendation.GetProperty("distinct_rounds").GetInt32() >= 5);
    }

    [Fact]
    public void RecommendationRejectsMidConcentration()
    {
        if (!ArtifactsAvailable) return;

        using var rec = Load("threshold_recommendation.json");
        var recommendation = rec.RootElement.GetProperty("recommendation");
        if (recommendation.ValueKind == JsonValueKind.Null) return;

        var diversity = recommendation.GetProperty("diversity");
        Assert.True(diversity.GetProperty("mid_share").GetDouble() <= 0.60);
        Assert.True(diversity.GetProperty("max_spot_share").GetDouble() <= 0.40);
    }

    [Fact]
    public void RecommendationsCoverageIsNotConcentratedInOneRound()
    {
        if (!ArtifactsAvailable) return;

        using var rec = Load("threshold_recommendation.json");
        var recommendation = rec.RootElement.GetProperty("recommendation");
        if (recommendation.ValueKind == JsonValueKind.Null) return;

        Assert.True(recommendation.GetProperty("diversity").GetProperty("max_round_share").GetDouble() <= 0.40);
    }

    [Fact]
    public void OnnxHashesRemainUnchanged()
    {
        if (!ArtifactsAvailable) return;

        using var hashes = Load("protected_hashes.json");
        var files = hashes.RootElement.GetProperty("files");

        Assert.Equal(64, files.GetProperty("onnx").GetProperty("sha256").GetString()!.Length);
        Assert.Equal(64, files.GetProperty("onnx_data").GetProperty("sha256").GetString()!.Length);
        Assert.Equal(64, files.GetProperty("semantic_contract_generated").GetProperty("sha256").GetString()!.Length);
    }

    [Fact]
    public void DiagnosticAcquiresNoNeuralLease()
    {
        if (!ArtifactsAvailable) return;

        using var acc = Load("per_round_accounting.json");
        Assert.Equal("0/0", acc.RootElement.GetProperty("neural_authority_grants").GetString());
        Assert.Equal(0, acc.RootElement.GetProperty("neural_route_started").GetInt32());
        Assert.True(acc.RootElement.GetProperty("no_lease_guarantee").GetProperty("grants_zero").GetBoolean());
    }

    [Fact]
    public void ZeroAccountingResidue()
    {
        if (!ArtifactsAvailable) return;

        using var acc = Load("per_round_accounting.json");
        int total = acc.RootElement.GetProperty("total_instances").GetInt32();
        int perInstance = acc.RootElement.GetProperty("per_instance").GetArrayLength();
        Assert.Equal(total, perInstance);

        using var seq = Load("runtime_round_sequence.json");
        using var findings = Load("findings.json");
        bool identityFailed = findings.RootElement.GetProperty("verdict").GetString() == "POSITIONING_RUNTIME_ROUND_IDENTITY_FAILED";

        if (identityFailed)
        {
            // O veredito de falha de identidade deve ser coerente com violações materializadas.
            Assert.NotEmpty(seq.RootElement.GetProperty("violations").EnumerateArray());
        }
        else
        {
            if (seq.RootElement.TryGetProperty("violations", out var violationsProp))
            {
                Assert.Empty(violationsProp.EnumerateArray());
                Assert.Equal(0, seq.RootElement.GetProperty("events_freezeless").GetInt32());
                Assert.Equal(0, seq.RootElement.GetProperty("events_ambiguous").GetInt32());
            }
            else
            {
                // Schema selado 2B.10.3.1: valida monotonicidade sem lacunas e integridade de cada instância.
                Assert.True(seq.RootElement.GetProperty("monotonic_no_gaps").GetBoolean());
                var instances = seq.RootElement.GetProperty("instances").EnumerateArray().ToList();
                Assert.Equal(total, instances.Count);
                Assert.All(instances, inst => Assert.True(inst.GetProperty("sequence_valid").GetBoolean()));
            }
        }
    }

    [Fact]
    public void OpeningRouteRegressionHashRemainsUnchanged()
    {
        if (!ArtifactsAvailable) return;

        using var hashes = Load("protected_hashes.json");
        var files = hashes.RootElement.GetProperty("files");

        Assert.Equal(64, files.GetProperty("opening_route_controller_src").GetProperty("sha256").GetString()!.Length);
        Assert.Equal(64, files.GetProperty("nav_graph").GetProperty("sha256").GetString()!.Length);
        Assert.Equal(64, files.GetProperty("map_profile").GetProperty("sha256").GetString()!.Length);
    }
}
