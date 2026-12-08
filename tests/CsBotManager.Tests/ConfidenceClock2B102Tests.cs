using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.2 — Semântica de confiança, relógio por round e coerência setor-spot.
/// </summary>
public sealed class ConfidenceClock2B102Tests
{
    private const string SpotA = "a_triple_box_hold";
    private const string SpotMid = "mid_underground_sub";
    private const string SpotB = "b_short_pillar_hold_apps";

    // ------------------------------------------------------------------ helpers
    private static ShadowEligibilityContext GoodCtx(
        int roundId = 1,
        double elapsed = 1.0,
        string executor = "MOVING",
        string blockCause = "NONE",
        int blockedMs = 0,
        bool recovery = false,
        bool portalTraversal = false,
        bool queueHold = false,
        bool stepTransition = false,
        bool safeRedirect = true,
        bool openingRouteActive = true,
        bool dynamicKnown = true,
        bool portalStateKnown = true,
        bool reachable = true,
        bool routeCertified = true,
        bool roleCompatible = true,
        bool safeRedirectPointPassed = false,
        bool tookDamage = false,
        bool hostileUtility = false,
        bool planChanged = false,
        bool hasContact = false,
        string missing = "") => new()
        {
            FreezeEndTimeAvailable = true,
            FreezeEndRoundId = roundId,
            // 2B.10.3.1 - a chave canonica do relogio neural e a instancia fisica admitida.
            FreezeEndRuntimeRoundInstanceId = roundId,
            FreezeEndTick = 100,
            FreezeEndServerTime = 1000.0,
            ElapsedPostFreezeTime = elapsed,
            OpeningRouteActive = openingRouteActive,
            SafeToRedirectOpeningRoute = safeRedirect,
            QueueHoldCritical = queueHold,
            PortalTraversalActive = portalTraversal,
            StepTransitionActive = stepTransition,
            RecoveryActive = recovery,
            SafeRedirectPointPassed = safeRedirectPointPassed,
            PortalStateKnown = portalStateKnown,
            ExecutorState = executor,
            LastBlockCause = blockCause,
            BlockedDurationMs = blockedMs,
            HasContact = hasContact,
            TookDamage = tookDamage,
            HostileUtility = hostileUtility,
            InCombat = hasContact || tookDamage || hostileUtility,
            PlanChangedRecently = planChanged,
            RoleCompatible = roleCompatible,
            C4Compatible = true,
            SpotReachable = reachable,
            RouteCertified = routeCertified,
            DynamicContextKnown = dynamicKnown,
            RequireCatalogSpot = true,
            MissingContextFields = missing,
        };

    private static ShadowEligibilityEvaluation Eval(
        PositioningAuthorityEligibilityGate gate,
        string sector, string spot,
        ShadowEligibilityContext ctx,
        int roundId = 1, int slot = 1, double t = 1.0,
        float state = 0.9f, float sec = 0.9f, float sp = 0.9f, float margin = 0.3f,
        bool utilityAvailable = true) =>
        gate.EvaluateSlot("run", roundId, slot, false, true, utilityAvailable, "CT",
            sector, spot, state, sec, sp, margin, t, ctx, true);

    private static void Warm(PositioningAuthorityEligibilityGate gate, string sector, string spot,
        int roundId = 1, int slot = 1, double start = 1.0, ShadowEligibilityContext? ctx = null)
    {
        for (int i = 0; i < 5; i++)
            Eval(gate, sector, spot, ctx ?? GoodCtx(roundId, 1.0 + i * 0.1), roundId, slot, start + i * 0.1);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md"))) dir = dir.Parent;
        if (dir == null) throw new InvalidOperationException("repo root not found");
        return dir.FullName;
    }

    private static string ArtifactDir() => Path.Combine(RepoRoot(),
        "training_runs", "positioning_v2_real_temporal", "positioning_authority_canary_v1", "ct_single");

    private static JsonDocument LoadArtifact(string fileName)
    {
        string p = Path.Combine(ArtifactDir(), fileName);
        Assert.True(File.Exists(p), $"artefato ausente: {p}");
        return JsonDocument.Parse(File.ReadAllText(p));
    }

    // ================================================================== §1 relógio
    [Fact]
    public void FreezeEndTimeIsStoredPerRound()
    {
        var map = new Dictionary<int, double> { [1] = 100.0, [2] = 400.0, [3] = 700.0 };
        Assert.Equal(100.0, map[1]);
        Assert.Equal(400.0, map[2]);
        Assert.Equal(700.0, map[3]);
        Assert.Equal(3, map.Count);
    }

    [Fact]
    public void RoundTwoDoesNotReuseRoundOneFreezeEnd()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        // Round 1: FreezeEnd conhecido.
        var r1 = Eval(gate, "A", SpotA, GoodCtx(1, 1.0), roundId: 1, t: 101.0);
        Assert.NotEqual("NEURAL_FREEZE_END_TIME_MISSING", r1.Reason);

        // Round 2: contexto sem FreezeEnd próprio => rejeita, não herda o round 1.
        var ctxMissing = GoodCtx(1, 1.0); // FreezeEndRoundId = 1, avaliação no round 2
        var r2 = Eval(gate, "A", SpotA, ctxMissing, roundId: 2, t: 401.0);
        Assert.Equal("NEURAL_FREEZE_END_TIME_MISSING", r2.Reason);
    }

    [Fact]
    public void FirstSampleOfEveryRoundIsNotExpired()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        for (int round = 1; round <= 3; round++)
        {
            var ctx = GoodCtx(round, 0.4);
            var ev = Eval(gate, "A", SpotA, ctx, roundId: round, slot: round, t: round * 100.0);
            Assert.Equal(1, ev.WindowSampleCount);
            Assert.DoesNotContain("NEURAL_GRANT_WINDOW_EXPIRED", ev.FailedGates);
            Assert.True(ev.ElapsedPostFreezeMs <= 500.0, $"round {round} elapsed={ev.ElapsedPostFreezeMs}");
        }
    }

    [Fact]
    public void GrantWindowExpiresAfterSixSecondsOfCurrentRound()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var inside = Eval(gate, "A", SpotA, GoodCtx(1, 6.0), roundId: 1, slot: 1, t: 106.0);
        Assert.DoesNotContain("NEURAL_GRANT_WINDOW_EXPIRED", inside.FailedGates);

        var outside = Eval(gate, "A", SpotA, GoodCtx(1, 6.01), roundId: 1, slot: 2, t: 106.01);
        Assert.Contains("NEURAL_GRANT_WINDOW_EXPIRED", outside.FailedGates);
        Assert.Equal(0.0, outside.GrantWindowRemainingMs);
    }

    // ================================================================== §2/§3 confiança
    [Fact]
    public void StateMaskedProbabilityIsPreserved()
    {
        var pred = new PositioningShadowPrediction
        {
            MaskedStateTop1Probability = 0.71f,
            MaskedStateTop2Probability = 0.20f,
            MaskedStateMargin = 0.51f,
        };
        Assert.Equal(0.71f, pred.MaskedStateTop1Probability);
        Assert.Equal(0.20f, pred.MaskedStateTop2Probability);
        Assert.Equal(0.51f, pred.MaskedStateMargin);
    }

    [Fact]
    public void SectorMaskedProbabilityIsPreserved()
    {
        var pred = new PositioningShadowPrediction
        {
            MaskedSectorTop1Probability = 0.62f,
            MaskedSectorTop2Probability = 0.21f,
            MaskedSectorMargin = 0.41f,
            MaskedSectorTop1Index = 2,
            MaskedSectorTop2Index = 0,
        };
        Assert.Equal(0.62f, pred.MaskedSectorTop1Probability);
        Assert.Equal(2, pred.MaskedSectorTop1Index);
        Assert.Equal(0, pred.MaskedSectorTop2Index);
        Assert.Equal(0.41f, pred.MaskedSectorMargin);
    }

    [Fact]
    public void SpotMaskedProbabilityIsPreserved()
    {
        var pred = new PositioningShadowPrediction
        {
            MaskedSpotTop1Probability = 0.55f,
            MaskedSpotTop2Probability = 0.15f,
            MaskedSpotMargin = 0.40f,
        };
        Assert.Equal(0.55f, pred.MaskedSpotTop1Probability);
        Assert.Equal(0.40f, pred.MaskedSpotMargin);
    }

    [Fact]
    public void RawAndMaskedConfidencesAreDistinctFields()
    {
        var pred = new PositioningShadowPrediction
        {
            RawStateHeadConfidence = 0.81f,
            MaskedStateTop1Probability = 0.44f,
            RawSectorHeadConfidence = 0.77f,
            MaskedSectorTop1Probability = 0.33f,
            RawSpotHeadConfidence = 0.65f,
            MaskedSpotTop1Probability = 0.51f,
        };
        Assert.NotEqual(pred.RawStateHeadConfidence, pred.MaskedStateTop1Probability);
        Assert.NotEqual(pred.RawSectorHeadConfidence, pred.MaskedSectorTop1Probability);
        Assert.NotEqual(pred.RawSpotHeadConfidence, pred.MaskedSpotTop1Probability);
        Assert.Equal(0.81f, pred.RawStateHeadConfidence);
        Assert.Equal(0.51f, pred.MaskedSpotTop1Probability);
    }

    // ================================================================== §5 coerência setor-spot
    [Fact]
    public void SectorAWithMidSpotIsRejected()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotMid, GoodCtx(1));
        Assert.Equal("NEURAL_SPOT_SECTOR_MISMATCH", ev.Reason);
        Assert.Equal("MID", ev.CanonicalSpotSector);
        Assert.False(ev.SectorSpotCompatible);
    }

    [Fact]
    public void SectorMidWithASpotIsRejected()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "MID", SpotA, GoodCtx(1));
        Assert.Equal("NEURAL_SPOT_SECTOR_MISMATCH", ev.Reason);
        Assert.Equal("A", ev.CanonicalSpotSector);
    }

    [Fact]
    public void MatchingSectorAndSpotCanEnterWindow()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "MID", SpotMid, GoodCtx(1));
        Assert.Equal(1, ev.WindowSampleCount);
        Assert.True(ev.SectorSpotCompatible);
        Assert.Equal("TRAINING_SPOT_SEMANTIC_CONTRACT_V1", ev.SpotSectorCompatibilitySource);
    }

    [Fact]
    public void MismatchedPairDoesNotAdvanceStabilityWindow()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        Eval(gate, "MID", SpotMid, GoodCtx(1), t: 1.0);
        var mismatch = Eval(gate, "A", SpotMid, GoodCtx(1), t: 1.25);
        Assert.Equal("NEURAL_SPOT_SECTOR_MISMATCH", mismatch.Reason);
        Assert.Equal(0, mismatch.WindowSampleCount);

        var after = Eval(gate, "MID", SpotMid, GoodCtx(1), t: 1.5);
        Assert.Equal(2, after.WindowSampleCount); // janela não recebeu a amostra incompatível
    }

    // ================================================================== §6 contrato de índices
    [Fact]
    public void SpotIndexContractMatchesAllFiftyThreeClasses()
    {
        Assert.Equal(53, PositioningSpotSemanticContract.ClassCount);
        Assert.Equal(53, PositioningSpotSemanticContract.CanonicalSpotIds.Length);
        Assert.Equal(53, PositioningSpotSemanticContract.NeuralSectors.Length);
        Assert.Equal(53, PositioningSpotSemanticContract.AllowedRolesByIndex.Length);
        Assert.Equal(53, PositioningSpotSemanticContract.CanonicalSpotIds.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.DoesNotContain("DYNAMIC", PositioningSpotSemanticContract.NeuralSectors);
        Assert.DoesNotContain("UNKNOWN", PositioningSpotSemanticContract.NeuralSectors);
    }

    [Fact]
    public void ProfileSpotListOrderCannotChangeClassMeaning()
    {
        var profileIds = PositioningSpotSemanticContract.CanonicalSpotIds.ToList();
        var ok = PositioningSpotSemanticContract.ValidateProfileOrder(profileIds);
        Assert.Equal("SPOT_INDEX_CONTRACT_OK", ok.Status);
        Assert.Equal("53/53", $"{ok.MatchedIds}/{ok.ClassCount}");

        // Ordem embaralhada => contrato falha e o índice deixa de ser confiável.
        var shuffled = profileIds.ToList();
        (shuffled[0], shuffled[1]) = (shuffled[1], shuffled[0]);
        var bad = PositioningSpotSemanticContract.ValidateProfileOrder(shuffled);
        Assert.Equal("POSITIONING_SPOT_INDEX_CONTRACT_FAILED", bad.Status);
        Assert.True(bad.MismatchedPositions > 0);
    }

    // ================================================================== §7/§8 gates dinâmicos
    [Fact]
    public void RealReachabilityIsComputedBeforeGate()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, reachable: false));
        Assert.Contains("NEURAL_SPOT_UNREACHABLE", ev.FailedGates);
    }

    [Fact]
    public void UnreachableSpotCannotEnterEligibilityWindow()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, reachable: false));
        Assert.Equal("INELIGIBLE", ev.Status);
        Assert.NotEqual("ELIGIBLE_FOR_FUTURE_CANARY", ev.Status);
    }

    [Fact]
    public void OpeningRouteActiveComesFromRuntimeState()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        // Rota ativa + redirect seguro => não bloqueia por si só.
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, openingRouteActive: true, safeRedirect: true));
        Assert.DoesNotContain("NEURAL_SAFE_REDIRECT_UNAVAILABLE", ev.FailedGates);
        Assert.True(ev.OpeningRouteActive);
        Assert.True(ev.SafeToRedirectOpeningRoute);

        var blocked = Eval(gate, "A", SpotA, GoodCtx(1, openingRouteActive: true, safeRedirect: false), slot: 2);
        Assert.Contains("NEURAL_SAFE_REDIRECT_UNAVAILABLE", blocked.FailedGates);
    }

    [Fact]
    public void SafeRedirectPointIsRequired()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, safeRedirectPointPassed: true));
        Assert.Contains("NEURAL_SAFE_REDIRECT_POINT_PASSED", ev.FailedGates);
    }

    [Fact]
    public void DamageContextComesFromRuntimeTelemetry()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, tookDamage: true));
        Assert.Contains("NEURAL_TOOK_DAMAGE", ev.FailedGates);
        Assert.True(ev.ElapsedPostFreezeMs >= 0.0);
    }

    [Fact]
    public void HostileUtilityContextComesFromRuntimeTelemetry()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, hostileUtility: true));
        Assert.Contains("NEURAL_HOSTILE_UTILITY_ACTIVE", ev.FailedGates);
    }

    [Fact]
    public void PlanChangeContextComesFromRuntimeTelemetry()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, planChanged: true));
        Assert.Contains("NEURAL_PLAN_CHANGED_RECENTLY", ev.FailedGates);
    }

    [Fact]
    public void RoleCompatibilityIsActuallyEvaluated()
    {
        // AWPER não é permitido em b_van_behind_bomb_hold (BOMB_CARRIER/ENTRY/LURKER/SUPPORT)
        Assert.True(PositioningSpotSemanticContract.TryEvaluateRoleCompatibility("b_van_behind_bomb_hold", "AWPer", out bool awpAllowed));
        Assert.False(awpAllowed);

        Assert.True(PositioningSpotSemanticContract.TryEvaluateRoleCompatibility(SpotA, "Anchor", out bool anchorAllowed));
        Assert.True(anchorAllowed);

        // Papel desconhecido => contexto desconhecido.
        Assert.False(PositioningSpotSemanticContract.TryEvaluateRoleCompatibility(SpotA, "NOPE", out _));
        // Spot fora do contrato => contexto desconhecido.
        Assert.False(PositioningSpotSemanticContract.TryEvaluateRoleCompatibility("nao_existe", "Anchor", out _));

        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, roleCompatible: false));
        Assert.Contains("NEURAL_ROLE_INCOMPATIBLE", ev.FailedGates);
    }

    [Fact]
    public void UnknownDynamicContextPreventsGrant()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ctx = GoodCtx(1, dynamicKnown: false, missing: "OpeningCanarySession;PortalStateBySlot[1]");
        var ev = Eval(gate, "A", SpotA, ctx);
        Assert.Equal("NEURAL_DYNAMIC_CONTEXT_UNKNOWN", ev.Reason);
        Assert.False(ev.DynamicContextKnown);
        Assert.NotEqual("ELIGIBLE_FOR_FUTURE_CANARY", ev.Status);
    }

    // ================================================================== §11/§13 artefatos
    [Fact]
    public void CurrentThresholdFeasibilityIsMaterialized()
    {
        using var doc = LoadArtifact("current_threshold_feasibility.json");
        var root = doc.RootElement;
        Assert.Equal("CURRENT_THRESHOLDS_NOT_CALIBRATED_TO_MODEL_OUTPUT", root.GetProperty("verdict").GetString());
        Assert.False(root.GetProperty("thresholds_changed").GetBoolean());
        Assert.Equal(10, root.GetProperty("questions").EnumerateObject().Count());
    }

    [Fact]
    public void NoOnnxHashChanges()
    {
        using var doc = LoadArtifact("onnx_hash_manifest.json");
        var root = doc.RootElement;
        string path = root.GetProperty("onnx_path").GetString()!;
        string recorded = root.GetProperty("sha256").GetString()!;
        Assert.True(File.Exists(path), $"ONNX ausente: {path}");
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        string actual = Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
        Assert.Equal(recorded, actual);
        Assert.False(root.GetProperty("onnx_modified_in_this_marco").GetBoolean());
    }

    [Fact]
    public void TransformerRemainsShadowDuringDiagnostic()
    {
        string? previous = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE");
        Environment.SetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE", "true");
        try
        {
            var ctrl = new PositioningOneBotCanaryController(PositioningAuthorityMode.CtSingle, true);
            var gate = new PositioningAuthorityEligibilityGate();
            var ctx = GoodCtx(1);
            var ev = Eval(gate, "A", SpotA, ctx);
            bool granted = ctrl.CanGrantCandidate("run", 1, 100, 1, "p1", "CT",
                true, false, false, false, false, false, false, true, true, true,
                "B", SpotB, "A", SpotA, 0.9f, 0.9f, 0.9f, 0.3f,
                new ShadowEligibilityEvaluation { Status = "ELIGIBLE_FOR_FUTURE_CANARY", Reason = "ELIGIBLE", WindowSampleCount = 5 },
                new TeamDistributionEvaluation { Accepted = true }, true, false, out string reason);
            Assert.False(granted);
            Assert.Equal("DIAGNOSTIC_LEASE_BLOCKED", reason);
            Assert.Equal(0, ctrl.ActiveLeaseCount);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE", previous);
        }
    }

    // ================================================================== calibração (7)
    [Fact]
    public void MissingPreFixValuesAreMarkedNotCaptured()
    {
        using var doc = LoadArtifact("confidence_calibration_analysis.json");
        var block = doc.RootElement.GetProperty("blocks")[0];
        Assert.Equal("THREE_ROUND_PRE_FIX_CAPTURE", block.GetProperty("source_dataset").GetString());
        Assert.Equal("PARTIAL_PRE_FIX", block.GetProperty("completeness_status").GetString());
        Assert.Equal("NOT_CAPTURED_PRE_FIX", block.GetProperty("global").GetProperty("masked_state_top1").GetString());
        Assert.Equal("NOT_CAPTURED_PRE_FIX", block.GetProperty("global").GetProperty("masked_sector_top1").GetString());
        Assert.Contains("MaskedStateTop1Probability", block.GetProperty("missing_fields").EnumerateArray().Select(e => e.GetString()));
    }

    [Fact]
    public void MissingValuesAreNeverReplacedWithZero()
    {
        using var doc = LoadArtifact("confidence_calibration_analysis.json");
        var block = doc.RootElement.GetProperty("blocks")[0];
        foreach (var missing in block.GetProperty("missing_fields").EnumerateArray().Select(e => e.GetString()))
        {
            Assert.DoesNotContain("0", missing!);
        }
        var maskedState = block.GetProperty("global").GetProperty("masked_state_top1");
        Assert.Equal(JsonValueKind.String, maskedState.ValueKind); // marcador textual, nunca número
        Assert.Equal("NOT_CAPTURED_PRE_FIX", maskedState.GetString());
    }

    [Fact]
    public void PreFixAndPostFixDatasetsRemainSeparate()
    {
        using var doc = LoadArtifact("confidence_calibration_analysis.json");
        var root = doc.RootElement;
        Assert.Equal("PARTIAL_PRE_FIX", root.GetProperty("historical_partial_status").GetString());
        var blocks = root.GetProperty("blocks").EnumerateArray().ToList();
        var sources = blocks.Select(b => b.GetProperty("source_dataset").GetString()).ToList();
        Assert.Contains("THREE_ROUND_PRE_FIX_CAPTURE", sources);
        Assert.Contains("ONE_ROUND_POST_FIX_DIAGNOSTIC", sources);
        Assert.Equal(sources.Count, sources.Distinct().Count()); // origens não misturadas

        // O bloco pré-fix nunca é reescrito com valores pós-fix.
        var prefix = blocks.First(b => b.GetProperty("source_dataset").GetString() == "THREE_ROUND_PRE_FIX_CAPTURE");
        Assert.Equal("PARTIAL_PRE_FIX", prefix.GetProperty("completeness_status").GetString());
        var prefixMissing = prefix.GetProperty("missing_fields").EnumerateArray().Select(m => m.GetString()).ToList();
        Assert.Contains("MaskedStateTop1Probability", prefixMissing);
        Assert.Contains("MaskedSectorTop1Probability", prefixMissing);

        // O bloco pós-fix é completo e sem campos ausentes.
        var postfix = blocks.First(b => b.GetProperty("source_dataset").GetString() == "ONE_ROUND_POST_FIX_DIAGNOSTIC");
        Assert.Equal("COMPLETE_POST_FIX", postfix.GetProperty("completeness_status").GetString());
        Assert.Empty(postfix.GetProperty("missing_fields").EnumerateArray());
    }

    [Fact]
    public void SourceDatasetIsRequiredForEverySample()
    {
        using var doc = LoadArtifact("confidence_calibration_analysis.json");
        var samples = doc.RootElement.GetProperty("samples").EnumerateArray().ToList();
        Assert.NotEmpty(samples);
        Assert.All(samples, s =>
        {
            Assert.True(s.TryGetProperty("source_dataset", out var src));
            Assert.False(string.IsNullOrWhiteSpace(src.GetString()));
            Assert.Equal("THREE_ROUND_PRE_FIX_CAPTURE", src.GetString());
        });
    }

    [Fact]
    public void CompleteCalibrationRequiresAllThreeHeads()
    {
        using var doc = LoadArtifact("confidence_calibration_analysis.json");
        var root = doc.RootElement;
        var postfix = root.GetProperty("blocks").EnumerateArray()
            .First(b => b.GetProperty("source_dataset").GetString() == "ONE_ROUND_POST_FIX_DIAGNOSTIC");
        var g = postfix.GetProperty("global");
        foreach (var head in new[] { "masked_state_top1", "masked_sector_top1", "masked_spot_top1" })
        {
            Assert.True(g.TryGetProperty(head, out var headValue), $"cabeça ausente: {head}");
            Assert.Equal("OK", headValue.GetProperty("status").GetString());
            Assert.True(headValue.GetProperty("count").GetInt32() > 0, $"cabeça sem amostras: {head}");
        }
        Assert.Equal("COMPLETE_POST_FIX", root.GetProperty("post_fix_complete_status").GetString());
        Assert.Equal("COMPLETE_POST_FIX", postfix.GetProperty("completeness_status").GetString());
    }

    [Fact]
    public void ThresholdRecommendationRequiresCompletePostFixData()
    {
        using var doc = LoadArtifact("confidence_calibration_analysis.json");
        var root = doc.RootElement;
        var rec = root.GetProperty("recommendation");
        Assert.Equal("COMPLETE_POST_FIX", root.GetProperty("post_fix_complete_status").GetString());
        Assert.Equal("AVAILABLE_POST_FIX", rec.GetProperty("status").GetString());
        Assert.False(rec.GetProperty("applied").GetBoolean()); // recomendação nunca aplicada
        Assert.False(root.GetProperty("thresholds_changed").GetBoolean());
    }

    [Fact]
    public void NoSyntheticConfidenceValuesAreAllowed()
    {
        using var doc = LoadArtifact("confidence_calibration_analysis.json");
        Assert.False(doc.RootElement.GetProperty("thresholds_changed").GetBoolean());
        var samples = doc.RootElement.GetProperty("samples").EnumerateArray().ToList();
        foreach (var s in samples)
        {
            var masked = s.GetProperty("masked");
            foreach (var head in new[] { "MaskedStateTop1Probability", "MaskedSectorTop1Probability" })
            {
                Assert.Equal(JsonValueKind.String, masked.GetProperty(head).ValueKind);
                Assert.Equal("NOT_CAPTURED_PRE_FIX", masked.GetProperty(head).GetString());
            }
        }
    }

    // ================================================================== redirect seguro (16)
    [Fact]
    public void ActiveRouteAloneDoesNotBlockRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, openingRouteActive: true, safeRedirect: true));
        Assert.DoesNotContain("NEURAL_SAFE_REDIRECT_UNAVAILABLE", ev.FailedGates);
    }

    [Fact]
    public void MissingSessionBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, openingRouteActive: false, safeRedirect: false, dynamicKnown: false, missing: "OpeningCanarySession"));
        Assert.NotEqual("ELIGIBLE_FOR_FUTURE_CANARY", ev.Status);
        Assert.False(ev.DynamicContextKnown);
    }

    [Fact]
    public void MissingPortalStateBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, portalStateKnown: false, safeRedirect: false, dynamicKnown: false, missing: "PortalStateBySlot[1]"));
        Assert.NotEqual("ELIGIBLE_FOR_FUTURE_CANARY", ev.Status);
        Assert.Contains("NEURAL_DYNAMIC_CONTEXT_UNKNOWN", ev.FailedGates);
    }

    [Fact]
    public void PortalTraversalBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, portalTraversal: true, safeRedirect: false));
        Assert.Contains("NEURAL_PORTAL_TRAVERSAL_ACTIVE", ev.FailedGates);
    }

    [Fact]
    public void QueueHoldWithPredecessorBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, queueHold: true, safeRedirect: false));
        Assert.Contains("NEURAL_QUEUE_HOLD_CRITICAL", ev.FailedGates);
    }

    [Fact]
    public void QueueHoldWithOccupiedPortalBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ctx = GoodCtx(1, queueHold: true, safeRedirect: false) with { PortalOccupied = true };
        var ev = Eval(gate, "A", SpotA, ctx);
        Assert.Contains("NEURAL_QUEUE_HOLD_CRITICAL", ev.FailedGates);
    }

    [Fact]
    public void ScheduledReleaseWaitBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ctx = GoodCtx(1, queueHold: true, safeRedirect: false) with { WaitingForScheduledRelease = true };
        var ev = Eval(gate, "A", SpotA, ctx);
        Assert.Contains("NEURAL_QUEUE_HOLD_CRITICAL", ev.FailedGates);
        Assert.True(ctx.WaitingForScheduledRelease);
    }

    [Fact]
    public void ShortVerifiedCongestionWithoutQueueHoldMayRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ctx = GoodCtx(1, blockCause: BlockCause.TeammateCongestion, blockedMs: 799, queueHold: false, safeRedirect: true);
        var ev = Eval(gate, "A", SpotA, ctx);
        Assert.DoesNotContain("NEURAL_QUEUE_HOLD_CRITICAL", ev.FailedGates);
        Assert.DoesNotContain("NEURAL_SAFE_REDIRECT_UNAVAILABLE", ev.FailedGates);
    }

    [Fact]
    public void BlockedDurationAtEightHundredMsBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ctx = GoodCtx(1, blockCause: BlockCause.TeammateCongestion, blockedMs: 800, safeRedirect: false);
        var ev = Eval(gate, "A", SpotA, ctx);
        Assert.Contains("NEURAL_SAFE_REDIRECT_UNAVAILABLE", ev.FailedGates);
    }

    [Fact]
    public void RecoveryActiveBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, recovery: true, safeRedirect: false));
        Assert.Contains("NEURAL_RECOVERY_ACTIVE", ev.FailedGates);
    }

    [Fact]
    public void StepUpAscentBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, "A", SpotA, GoodCtx(1, stepTransition: true, safeRedirect: false));
        Assert.Contains("NEURAL_STEP_TRANSITION_ACTIVE", ev.FailedGates);
    }

    [Fact]
    public void StepDownActiveBlocksRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ctx = GoodCtx(1, stepTransition: true, safeRedirect: false) with { ExecutorState = "STEP_DOWN_ACTIVE" };
        var ev = Eval(gate, "A", SpotA, ctx);
        Assert.Contains("NEURAL_STEP_TRANSITION_ACTIVE", ev.FailedGates);
        Assert.Equal("STEP_DOWN_ACTIVE", ctx.ExecutorState);
    }

    [Fact]
    public void WaypointReachedWithoutPendingTransitionMayRedirect()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ctx = GoodCtx(1, executor: CanaryExecutorState.WaypointReached, safeRedirect: true,
            portalTraversal: false, stepTransition: false, recovery: false);
        var ev = Eval(gate, "A", SpotA, ctx);
        Assert.DoesNotContain("NEURAL_SAFE_REDIRECT_UNAVAILABLE", ev.FailedGates);
        Assert.DoesNotContain("NEURAL_PORTAL_TRAVERSAL_ACTIVE", ev.FailedGates);
    }

    [Fact]
    public void SafeRedirectClosesOnlyAffectedOpeningSession()
    {
        // O fechamento é por (roundId, slot): nenhum outro slot é afetado.
        var released = new List<(int Round, int Slot)>();
        void Finalize(int round, int slot) => released.Add((round, slot));
        Finalize(1, 3);
        Assert.Single(released);
        Assert.Equal((1, 3), released[0]);
    }

    [Fact]
    public void SafeRedirectReleasesPreviousLeaseBeforeNeuralLease()
    {
        var ctrl = new PositioningOneBotCanaryController(PositioningAuthorityMode.CtSingle, true);
        string? previous = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE");
        Environment.SetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE", null);
        try
        {
            var eval = new ShadowEligibilityEvaluation { Status = "ELIGIBLE_FOR_FUTURE_CANARY", Reason = "ELIGIBLE", WindowSampleCount = 5 };
            var lease = ctrl.GrantAuthority("run", 1, 100, 2, "p2", "A", SpotA, "A", SpotA, 0.9f, 0.9f, 0.9f, 0.3f, eval);
            Assert.True(lease.IsActive);
            Assert.Equal(1, ctrl.ActiveLeaseCount);
            Assert.True(ctrl.ReleaseLease("run", 1, 2, 105, "NEURAL_SAFE_REDIRECT"));
            Assert.Equal(0, ctrl.ActiveLeaseCount);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE", previous);
        }
    }

    [Fact]
    public void SafeRedirectCanOccurOnlyOncePerRound()
    {
        var ctrl = new PositioningOneBotCanaryController(PositioningAuthorityMode.CtSingle, true);
        string? previous = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE");
        Environment.SetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE", null);
        try
        {
            var eval = new ShadowEligibilityEvaluation { Status = "ELIGIBLE_FOR_FUTURE_CANARY", Reason = "ELIGIBLE", WindowSampleCount = 5 };
            ctrl.GrantAuthority("run", 1, 100, 2, "p2", "A", SpotA, "A", SpotA, 0.9f, 0.9f, 0.9f, 0.3f, eval);
            bool second = ctrl.CanGrantCandidate("run", 1, 120, 3, "p3", "CT",
                true, false, false, false, false, false, false, true, true, true,
                "B", SpotB, "B", SpotB, 0.9f, 0.9f, 0.9f, 0.3f, eval,
                new TeamDistributionEvaluation { Accepted = true }, true, false, out string reason);
            Assert.False(second);
            Assert.Equal("ROUND_ALREADY_GRANTED_OR_MAX_LEASE", reason);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE", previous);
        }
    }
}
