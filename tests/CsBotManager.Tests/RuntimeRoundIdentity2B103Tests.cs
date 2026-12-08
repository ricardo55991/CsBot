using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// MARCO 2B.10.3.1 §9 — identidade física de round em dois estágios, separação de chaves
/// (RuntimeRoundInstanceId / InternalRoundId / ScoreRoundId) e relógio neural.
/// Testes determinísticos: nenhuma dependência de runtime CS2.
/// </summary>
public sealed class RuntimeRoundIdentity2B103Tests
{
    private const string RunId = "run-2b1031";
    private const string CatalogSpotA = "a_firebox_ninja_hold";

    // ------------------------------------------------------------------ helpers
    private static RuntimeRoundIdentityTracker NewTracker() => new();

    private static RuntimeRoundStartOutcome Start(
        RuntimeRoundIdentityTracker tracker,
        int tick,
        int ct = 0,
        int tr = 0,
        int scoreRoundId = 1,
        long internalId = 1,
        int official = 1,
        bool autoSealed = false,
        string autoSealedPhase = "LIVE",
        IReadOnlyList<string>? restartEvidence = null)
        => tracker.OnRoundStart(RunId, false, ct, tr, scoreRoundId, internalId, official,
            tick, autoSealed, autoSealedPhase, restartEvidence);

    private static ShadowEligibilityContext Ctx(long instanceId, double elapsedPostFreeze = 1.0) => new()
    {
        FreezeEndTimeAvailable = true,
        FreezeEndRuntimeRoundInstanceId = instanceId,
        FreezeEndTick = 100,
        ElapsedPostFreezeTime = elapsedPostFreeze,
        GrantWindowSeconds = 6.0,
        DynamicContextKnown = true,
        CorrelationKnown = true,
        RoleCompatible = true,
        SpotReachable = true,
        RouteCertified = true,
        SafeToRedirectOpeningRoute = true,
        RequireCatalogSpot = true,
    };

    private static ShadowEligibilityEvaluation Eval(
        PositioningAuthorityEligibilityGate gate,
        long runtimeRoundInstanceId,
        int slot,
        ShadowEligibilityContext ctx,
        double now = 1.0)
        => gate.EvaluateSlot(RunId, runtimeRoundInstanceId, slot, false, true, true, "CT",
            "A", CatalogSpotA, 0.9f, 0.9f, 0.9f, 0.3f, now, ctx);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
        {
            dir = dir.Parent;
        }
        return dir?.FullName ?? AppContext.BaseDirectory;
    }

    private static string PluginSource() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "src", "CsBotManager", "CsBotManagerPlugin.cs"));

    private static string GateSource() =>
        File.ReadAllText(Path.Combine(RepoRoot(), "src", "CsBotManager", "PositioningAuthorityEligibilityGate.cs"));

    private static string MethodBody(string source, string signature, string nextSignature)
    {
        int i = source.IndexOf(signature, StringComparison.Ordinal);
        Assert.True(i >= 0, "assinatura ausente: " + signature);
        int j = source.IndexOf(nextSignature, i, StringComparison.Ordinal);
        Assert.True(j > i, "limite do metodo ausente: " + nextSignature);
        return source.Substring(i, j - i);
    }

    private static string Sha256OfFile(string path)
    {
        using var sha = SHA256.Create();
        using var fs = File.OpenRead(path);
        return Convert.ToHexString(sha.ComputeHash(fs)).ToLowerInvariant();
    }

    private static string AttemptDir() => Path.Combine(
        RepoRoot(), "training_runs", "positioning_v2_real_temporal",
        "positioning_authority_canary_v1", "ct_single",
        "threshold_calibration_v1", "retry_after_identity_fix_v1");

    // ============================================================ §9.1 — token provisório
    [Fact]
    public void RoundStartCreatesProvisionalTokenOnly()
    {
        var tracker = NewTracker();

        Assert.Equal(RuntimeRoundStartOutcome.ProvisionalCreated, Start(tracker, tick: 266));

        Assert.Equal(1, tracker.ProvisionalRoundsSeen);
        Assert.Equal(0, tracker.AdmittedRuntimeRounds);
        Assert.Equal(0L, tracker.LastIssuedInstanceId);
        Assert.Equal(0L, tracker.ActiveInstanceId);
        Assert.Null(tracker.Active);
        Assert.NotNull(tracker.ActiveToken);
        Assert.Equal(ProvisionalAdmissionState.PROVISIONAL, tracker.ActiveToken!.AdmissionState);
    }

    [Fact]
    public void FreezeEndCommitsRuntimeRoundInstance()
    {
        var tracker = NewTracker();
        Start(tracker, tick: 266);
        var outcome = tracker.OnFreezeEnd(1450, 22.65, 6.0);

        Assert.Equal(RuntimeRoundFreezeOutcome.Committed, outcome);
        Assert.Equal(1L, tracker.ActiveInstanceId);

        var instance = tracker.Get(1L);
        Assert.NotNull(instance);
        Assert.Equal(266, instance!.RoundStartTick);
        Assert.Equal(1450, instance.FreezeEndTick);
        Assert.True(instance.HasFreezeEnd);
        Assert.True(instance.WindowValid);
        Assert.Equal(ProvisionalAdmissionState.ADMITTED, tracker.ActiveToken!.AdmissionState);
    }

    // ============================================================ §9.2 — stub sem FreezeEnd
    [Fact]
    public void StubWithoutFreezeEndDoesNotConsumeRuntimeId()
    {
        var tracker = NewTracker();
        Start(tracker, tick: 64);
        var outcome = tracker.OnRoundEnd(74, 0, 0);

        Assert.Equal(RuntimeRoundEndOutcome.RejectedStub, outcome);
        Assert.Equal(0L, tracker.LastIssuedInstanceId);
        Assert.Equal(0, tracker.AdmittedRuntimeRounds);
        Assert.Equal(1, tracker.RejectedStubRounds);
        Assert.Equal(ProvisionalAdmissionState.REJECTED_STUB, tracker.ActiveToken!.AdmissionState);
        Assert.Equal("ROUND_ENDED_WITHOUT_FREEZE_END", tracker.ActiveToken.SequenceReason);
    }

    [Fact]
    public void StubWithoutFreezeEndDoesNotIncrementDebugSealedRounds()
    {
        var tracker = NewTracker();
        Start(tracker, tick: 64);
        tracker.OnRoundEnd(74, 0, 0);

        Assert.Equal(0, tracker.AdmittedEndedCount);
        Assert.Empty(tracker.AdmittedInstanceIds);
    }

    [Fact]
    public void Stub64_74DoesNotConsumeFirstCanonicalInstance()
    {
        // Caso integrado do defeito A comprovado no servidor.
        var tracker = NewTracker();

        Start(tracker, tick: 64, scoreRoundId: 1, internalId: 1);
        Assert.Equal(RuntimeRoundEndOutcome.RejectedStub, tracker.OnRoundEnd(74, 0, 0));

        Start(tracker, tick: 266, scoreRoundId: 1, internalId: 2);
        Assert.Equal(RuntimeRoundFreezeOutcome.Committed, tracker.OnFreezeEnd(1450, 22.65, 6.0));
        Assert.Equal(RuntimeRoundEndOutcome.AdmittedRoundEnded, tracker.OnRoundEnd(2100, 1, 0));

        var stub = tracker.Tokens[0];
        Assert.Equal(ProvisionalAdmissionState.REJECTED_STUB, stub.AdmissionState);
        Assert.Null(stub.RuntimeRoundInstanceId);

        var admitted = tracker.Get(1L);
        Assert.NotNull(admitted);
        Assert.Equal(266, admitted!.RoundStartTick);
        Assert.Equal(1450, admitted.FreezeEndTick);
        Assert.Equal(2100, admitted.RoundEndTick);
    }

    // ============================================================ §9.3 — 10 rounds / provisório
    [Fact]
    public void TenAdmittedRoundsProduceIdsOneThroughTen()
    {
        var tracker = NewTracker();
        int tick = 200;
        for (int r = 1; r <= 10; r++)
        {
            Assert.Equal(RuntimeRoundStartOutcome.ProvisionalCreated,
                Start(tracker, tick: tick, scoreRoundId: r, internalId: r, official: r));
            Assert.Equal(RuntimeRoundFreezeOutcome.Committed, tracker.OnFreezeEnd(tick + 100, tick * 0.015625, 6.0));
            Assert.Equal(RuntimeRoundEndOutcome.AdmittedRoundEnded, tracker.OnRoundEnd(tick + 400, 0, 0));
            tick += 1000;
        }

        Assert.Equal(10, tracker.AdmittedRuntimeRounds);
        Assert.Equal(10, tracker.AdmittedEndedCount);
        Assert.Equal(Enumerable.Range(1, 10).Select(i => (long)i), tracker.AdmittedInstanceIds);
        Assert.Equal(0, tracker.RejectedStubRounds);
    }

    [Fact]
    public void ProvisionalRoundMayExistBeforeRuntimeRoundOne()
    {
        var tracker = NewTracker();
        Start(tracker, tick: 266);

        Assert.NotNull(tracker.ActiveToken);
        Assert.Null(tracker.Active);
        Assert.Equal(0L, tracker.ActiveInstanceId);
        Assert.Empty(tracker.AdmittedInstanceIds);
        Assert.Equal(1, tracker.ProvisionalRoundsSeen);
    }

    // ============================================================ §9.4 — relógio neural
    [Fact]
    public void BuildContextUsesRuntimeInstanceForFreezeClock()
    {
        var gate = new PositioningAuthorityEligibilityGate();

        var matching = Eval(gate, 3L, 1, Ctx(3L));
        Assert.DoesNotContain("NEURAL_FREEZE_END_TIME_MISSING", matching.FailedGates);

        var wrongClock = Eval(gate, 4L, 2, Ctx(3L));
        Assert.Equal("NEURAL_FREEZE_END_TIME_MISSING", wrongClock.Reason);
    }

    [Fact]
    public void ScoreRoundIdCannotLookupNeuralFreezeClock()
    {
        string plugin = PluginSource();
        string body = MethodBody(plugin,
            "BuildCtEligibilityContext(",
            "private void EvaluateCtSingleAuthorityForBatch(");

        Assert.Contains("FreezeEndRuntimeRoundInstanceId = runtimeRoundInstanceId", body);
        Assert.DoesNotContain("FreezeEndRuntimeRoundInstanceId = scoreRoundId", body);
        Assert.DoesNotContain("FreezeEndRoundId = runtimeRoundInstanceId", body);
        Assert.DoesNotContain("_freezeEndTimeByRound", plugin);

        string gate = GateSource();
        Assert.Contains("ctx.FreezeEndRuntimeRoundInstanceId != runtimeRoundInstanceId", gate);
        Assert.DoesNotContain("ctx.FreezeEndRoundId != runtimeRoundInstanceId", gate);
    }

    [Fact]
    public void RuntimeRoundAndScoreRoundAreRecordedSeparately()
    {
        var tracker = NewTracker();
        Start(tracker, tick: 266, scoreRoundId: 7, internalId: 42, official: 7);
        tracker.OnFreezeEnd(1450, 22.65, 6.0);

        var instance = tracker.Get(1L)!;
        Assert.Equal(1L, instance.RuntimeRoundInstanceId);
        Assert.Equal(42L, instance.InternalRoundId);
        Assert.Equal(7, instance.ScoreRoundId);
        Assert.NotEqual(instance.ScoreRoundId, (int)instance.RuntimeRoundInstanceId);
    }

    // ============================================================ §9.5 — FreezeEnd duplicado
    [Fact]
    public void DuplicateFreezeEndDoesNotIncrementRuntimeId()
    {
        var tracker = NewTracker();
        Start(tracker, tick: 266);
        tracker.OnFreezeEnd(1450, 22.65, 6.0);
        var duplicate = tracker.OnFreezeEnd(1500, 24.0, 6.0);

        Assert.Equal(RuntimeRoundFreezeOutcome.DuplicateFreezeEnd, duplicate);
        Assert.Equal(1L, tracker.LastIssuedInstanceId);
        Assert.Equal(1, tracker.AdmittedRuntimeRounds);
    }

    [Fact]
    public void DuplicateFreezeEndDoesNotRewriteClock()
    {
        var tracker = NewTracker();
        Start(tracker, tick: 266);
        tracker.OnFreezeEnd(1450, 22.65, 6.0);
        double originalDeadline = tracker.Get(1L)!.GrantWindowDeadlineTime;
        tracker.OnFreezeEnd(1500, 24.0, 6.0);

        var instance = tracker.Get(1L)!;
        Assert.Equal(1450, instance.FreezeEndTick);
        Assert.Equal(22.65, instance.FreezeEndServerTime);
        Assert.Equal(originalDeadline, instance.GrantWindowDeadlineTime);
        Assert.Equal(1, instance.DuplicateFreezeEndCount);
        Assert.Contains("DUPLICATE_FREEZE_END_EVENT", instance.Flags);
    }

    // ============================================================ §9.6 — janela de estabilidade
    [Fact]
    public void FirstSampleUsesCurrentRuntimeInstanceClock()
    {
        var tracker = NewTracker();
        Start(tracker, tick: 266);
        tracker.OnFreezeEnd(1450, 22.65, 6.0);
        var instance = tracker.Get(1L)!;

        var gate = new PositioningAuthorityEligibilityGate();
        var ctx = Ctx(instance.RuntimeRoundInstanceId, 0.25);
        ctx = ctx with { FreezeEndTick = instance.FreezeEndTick, FreezeEndServerTime = instance.FreezeEndServerTime };
        var ev = Eval(gate, instance.RuntimeRoundInstanceId, 3, ctx, 22.9);

        Assert.DoesNotContain("NEURAL_FREEZE_END_TIME_MISSING", ev.FailedGates);
        Assert.Equal(1, ev.WindowSampleCount);
    }

    [Fact]
    public void StabilityWindowUsesRuntimeInstanceKey()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        for (int i = 0; i < 5; i++)
        {
            Eval(gate, 1L, 1, Ctx(1L, 1.0 + i * 0.1), 1.0 + i * 0.1);
        }
        var instanceOne = Eval(gate, 1L, 1, Ctx(1L, 5.0), 5.0);
        Assert.Equal(5, instanceOne.WindowSampleCount);

        var instanceTwo = Eval(gate, 2L, 1, Ctx(2L, 0.2), 0.2);
        Assert.Equal(1, instanceTwo.WindowSampleCount);
        Assert.Equal(1, instanceTwo.StableSectorCount);
        Assert.Equal(1, instanceTwo.StableSpotCount);
    }

    [Fact]
    public void PreviousRuntimeWindowCannotLeak()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        for (int i = 0; i < 5; i++)
        {
            Eval(gate, 11L, 2, Ctx(11L, 1.0 + i * 0.1), 1.0 + i * 0.1);
        }

        gate.ResetRound(RunId, 11L);

        var fresh = Eval(gate, 12L, 2, Ctx(12L, 0.3), 0.3);
        Assert.Equal(1, fresh.WindowSampleCount);
        Assert.Contains("NEURAL_WINDOW_WARMING_UP", fresh.FailedGates);
    }

    [Fact]
    public void ExpirationCannotLeakAcrossRuntimeInstances()
    {
        var gate = new PositioningAuthorityEligibilityGate();

        var expired = Eval(gate, 1L, 1, Ctx(1L, 7.0), 7.0);
        Assert.True(expired.Expired);
        Assert.Contains("NEURAL_GRANT_WINDOW_EXPIRED", expired.FailedGates);

        var nextRound = Eval(gate, 2L, 1, Ctx(2L, 0.5), 0.5);
        Assert.False(nextRound.Expired);
        Assert.DoesNotContain("NEURAL_GRANT_WINDOW_EXPIRED", nextRound.FailedGates);
    }

    // ============================================================ §9.7 — correlação
    [Fact]
    public void RoundCorrelationContainsAllThreeIds()
    {
        var tracker = NewTracker();
        Start(tracker, tick: 266, scoreRoundId: 7, internalId: 42, official: 7);
        tracker.OnFreezeEnd(1450, 22.65, 6.0);

        var correlation = tracker.BuildCorrelation(RunId, "CT", 3);

        Assert.True(correlation.Complete);
        Assert.Equal(RunId, correlation.RunId);
        Assert.Equal(1L, correlation.RuntimeRoundInstanceId);
        Assert.Equal(42L, correlation.InternalRoundId);
        Assert.Equal(7, correlation.ScoreRoundId);
        Assert.Equal("CT", correlation.Team);
        Assert.Equal(3, correlation.BotSlot);
    }

    [Fact]
    public void AmbiguousRoundCorrelationFailsClosed()
    {
        var gate = new PositioningAuthorityEligibilityGate();
        var ev = Eval(gate, 1L, 1, Ctx(1L) with { CorrelationKnown = false });
        Assert.Equal("ROUND_CORRELATION_UNKNOWN", ev.Reason);

        var tracker = NewTracker();
        Assert.Equal(RuntimeRoundStartOutcome.AmbiguousIdentity,
            Start(tracker, tick: 266, autoSealed: true, autoSealedPhase: "LIVE"));
        tracker.OnFreezeEnd(1450, 22.65, 6.0);

        Assert.True(tracker.IsNeuralBlocked);
        Assert.Equal("ROUND_IDENTITY_AMBIGUOUS", tracker.NeuralBlockReason);

        // Correlação incompleta (sem instância commitada) nunca é aceita.
        var uncommitted = NewTracker();
        Start(uncommitted, tick: 300);
        Assert.False(uncommitted.BuildCorrelation(RunId, "CT", 1).Complete);
    }

    [Fact]
    public void OpeningPlannerStillUsesScoreRoundId()
    {
        string plugin = PluginSource();

        Assert.Contains("GetSessionForSlot(scoreRoundId, bot.Slot)", plugin);
        Assert.Contains("_fullTeamScheduleByRound.TryGetValue((scoreRoundId,", plugin);
        Assert.Contains("_corridorQueuesByRound.TryGetValue((scoreRoundId,", plugin);
        Assert.Contains("_passiveDepartureHolds.TryGetValue((scoreRoundId,", plugin);
        Assert.DoesNotContain("GetSessionForSlot(runtimeRoundInstanceId,", plugin);
        Assert.DoesNotContain("_fullTeamScheduleByRound.TryGetValue((runtimeRoundInstanceId,", plugin);
    }

    // ============================================================ §9.8 — contagem e resíduo
    [Fact]
    public void CalibrationExcludesRejectedStubRound()
    {
        var tracker = NewTracker();

        Start(tracker, tick: 64, scoreRoundId: 1, internalId: 1);
        tracker.OnRoundEnd(74, 0, 0);

        Start(tracker, tick: 3306, scoreRoundId: 1, internalId: 2);
        tracker.OnFreezeEnd(3434, 53.65, 6.0);
        tracker.OnRoundEnd(4100, 1, 0);

        Assert.Equal(1, tracker.AdmittedRuntimeRounds);
        Assert.Equal(1, tracker.RejectedStubRounds);
        Assert.Equal(new[] { 1L }, tracker.AdmittedInstanceIds);
        Assert.Equal(2, tracker.ProvisionalRoundsSeen);
    }

    [Fact]
    public void DebugTargetCountsOnlyAdmittedEndedInstances()
    {
        var tracker = NewTracker();

        Start(tracker, tick: 64, scoreRoundId: 1, internalId: 1);
        tracker.OnRoundEnd(74, 0, 0);

        int tick = 266;
        for (int r = 1; r <= 2; r++)
        {
            Start(tracker, tick: tick, scoreRoundId: r, internalId: r + 1);
            tracker.OnFreezeEnd(tick + 200, tick * 0.015625, 6.0);
            tracker.OnRoundEnd(tick + 700, 0, 0);
            tick += 1000;
        }

        Assert.Equal(3, tracker.ProvisionalRoundsSeen);
        Assert.Equal(2, tracker.AdmittedEndedCount);
        Assert.Equal(2, tracker.AdmittedRuntimeRounds);

        // A admissão do plugin usa AdmittedEndedCount, nunca Instances.Count.
        string plugin = PluginSource();
        Assert.Contains("_debugRoundsSealed = _runtimeRound.AdmittedEndedCount;", plugin);
        Assert.DoesNotContain("_debugRoundsSealed = _runtimeRound.Instances.Count", plugin);
    }

    [Fact]
    public void EleventhPostClosureInstanceHasNoCalibrationSamples()
    {
        var tracker = NewTracker();
        int tick = 200;
        for (int r = 1; r <= 10; r++)
        {
            Start(tracker, tick: tick, scoreRoundId: r, internalId: r);
            tracker.OnFreezeEnd(tick + 100, tick * 0.015625, 6.0);
            tracker.OnRoundEnd(tick + 400, 0, 0);
            tick += 1000;
        }

        tracker.MarkAdmissionClosed(tracker.LastIssuedInstanceId);
        Assert.True(tracker.Get(10L)!.AdmissionClosed);

        Start(tracker, tick: tick, scoreRoundId: 11, internalId: 11);
        tracker.OnFreezeEnd(tick + 100, tick * 0.015625, 6.0);

        var eleventh = tracker.Get(11L)!;
        Assert.Equal(11L, eleventh.RuntimeRoundInstanceId);
        Assert.False(eleventh.AdmissionClosed);
        Assert.True(tracker.Get(10L)!.AdmissionClosed);

        // O corte operacional é do plugin: EvaluateCtSingleAuthorityForBatch só roda
        // enquanto a captura não foi fechada e a instância ativa está dentro do alvo.
        string plugin = PluginSource();
        Assert.Contains("if (!_debugCaptureAdmissionClosed &&", plugin);
        Assert.Contains("_runtimeRound.ActiveInstanceId <= _debugLastAdmittedInstanceId", plugin);
    }

    [Fact]
    public void DiagnosticNoLeaseRemainsEnforced()
    {
        string? previous = Environment.GetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE");
        Environment.SetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE", "true");
        try
        {
            var canary = new PositioningOneBotCanaryController(PositioningAuthorityMode.CtSingle, true);
            bool granted = canary.CanGrantCandidate(RunId, 1, 100, 1, "p1", "CT",
                true, false, false, false, false, false, false, true, true, true,
                "B", "b_apps_house_staging", "A", CatalogSpotA, 0.9f, 0.9f, 0.9f, 0.3f,
                new ShadowEligibilityEvaluation
                {
                    Status = "ELIGIBLE_FOR_FUTURE_CANARY",
                    Reason = "ELIGIBLE",
                    WindowSampleCount = 5,
                },
                new TeamDistributionEvaluation { Accepted = true }, true, false, out string reason);

            Assert.False(granted);
            Assert.Equal("DIAGNOSTIC_LEASE_BLOCKED", reason);
            Assert.Equal(0, canary.ActiveLeaseCount);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CSBOT_POSITIONING_DIAGNOSTIC_NO_LEASE", previous);
        }
    }

    [Fact]
    public void ZeroAccountingResidue()
    {
        var tracker = NewTracker();
        int tick = 64;
        for (int r = 0; r < 12; r++)
        {
            Start(tracker, tick: tick, scoreRoundId: r + 1, internalId: r + 1);
            if (r % 4 != 0)
            {
                tracker.OnFreezeEnd(tick + 100, tick * 0.015625, 6.0);
            }
            tracker.OnRoundEnd(tick + 400, 0, 0);
            tick += 1000;
        }

        // Todo token provisório está em exatamente um estado terminal.
        foreach (var token in tracker.Tokens)
        {
            Assert.True(token.Closed);
            Assert.True(token.RoundEndReceived);
            Assert.True(token.AdmissionState is ProvisionalAdmissionState.ADMITTED
                or ProvisionalAdmissionState.REJECTED_STUB);
        }

        Assert.Equal(tracker.ProvisionalRoundsSeen,
            tracker.AdmittedRuntimeRounds + tracker.RejectedStubRounds);
        Assert.Equal(tracker.AdmittedRuntimeRounds,
            tracker.AdmittedRuntimeRounds is 0 ? 0 : tracker.AdmittedInstanceIds.Distinct().Count());
        Assert.Equal(Enumerable.Range(1, tracker.AdmittedRuntimeRounds).Select(i => (long)i),
            tracker.AdmittedInstanceIds);
        Assert.Empty(tracker.Violations.Where(v => v.Contains("ROUND_ENDED_WITHOUT_FREEZE_END") == false
            && v.Contains("FREEZE_END_WITHOUT_PROVISIONAL_ROUND") == false));
    }

    // ============================================================ §9.9 — artefatos protegidos
    [Fact]
    public void OnnxHashesRemainUnchanged()
    {
        const string onnxSha = "72689b2200065a44a8d7e346a7dcc81b6a670f7f7e2797cb94f676f4d17725a4";
        const string onnxDataSha = "bb2506c49dea2ee2ef6ade332b6ef2675d02325c19ba0644562ef8454f49ec69";

        string onnx = @"H:\CS2_AI_Server\models\positioning\de_mirage_positioning_hybrid_v2.onnx";
        string onnxData = @"H:\CS2_AI_Server\models\positioning\positioning_transformer_hybrid_v2.onnx.data";

        if (File.Exists(onnx) && File.Exists(onnxData))
        {
            Assert.Equal(onnxSha, Sha256OfFile(onnx));
            Assert.Equal(onnxDataSha, Sha256OfFile(onnxData));
        }

        string recorded = Path.Combine(AttemptDir(), "protected_hashes.json");
        if (File.Exists(recorded))
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(recorded));
            var files = doc.RootElement.GetProperty("files");
            Assert.Equal(64, files.GetProperty("onnx").GetProperty("sha256").GetString()!.Length);
            Assert.Equal(64, files.GetProperty("onnx_data").GetProperty("sha256").GetString()!.Length);
            Assert.Equal(onnxSha, files.GetProperty("onnx").GetProperty("sha256").GetString());
            Assert.Equal(onnxDataSha, files.GetProperty("onnx_data").GetProperty("sha256").GetString());
        }
    }

    [Fact]
    public void OpeningRouteRegressionHashesRemainUnchanged()
    {
        string snapshot = Path.Combine(AttemptDir(), "input_snapshot.json");
        string protectedHashes = Path.Combine(AttemptDir(), "protected_hashes.json");
        if (!File.Exists(snapshot) || !File.Exists(protectedHashes)) return;

        using var snapshotDoc = JsonDocument.Parse(File.ReadAllText(snapshot));
        using var protectedDoc = JsonDocument.Parse(File.ReadAllText(protectedHashes));

        var before = snapshotDoc.RootElement.GetProperty("files");
        var after = protectedDoc.RootElement.GetProperty("files");

        foreach (var key in new[]
                 {
                     "opening_route_controller_src",
                     "nav_graph",
                     "map_profile",
                 })
        {
            string a = before.GetProperty(key).GetProperty("sha256").GetString()!;
            string b = after.GetProperty(key).GetProperty("sha256").GetString()!;
            Assert.Equal(64, a.Length);
            Assert.Equal(a, b);
        }
    }
}
