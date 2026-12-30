using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.Diagnostics;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public class FlashAndLatencyClosureTests
{
    [Fact]
    public void AntiFlashLookOverride_SetGetClearByTaskAndRoundReset()
    {
        var arb = new MovementArbitrator();
        arb.SetAntiFlashLookOverride(3, 100f, 200f, 12f, 12.0f, throwerSlot: 3, taskId: "utask_3_7");
        arb.SetAntiFlashLookOverride(6, 110f, 210f, 12f, 12.0f, throwerSlot: 3, taskId: "utask_3_7");
        arb.SetAntiFlashLookOverride(8, 300f, 400f, 12f, 12.0f, throwerSlot: 6, taskId: "utask_12_57");

        Assert.True(arb.HasActiveAntiFlashLook(3, 10.5f));
        Assert.True(arb.HasActiveAntiFlashLook(6, 10.5f));
        Assert.False(arb.HasActiveAntiFlashLook(3, 12.1f));

        arb.ClearAntiFlashLookByTask("utask_3_7");
        Assert.False(arb.HasActiveAntiFlashLook(6, 10.5f));
        Assert.True(arb.HasActiveAntiFlashLook(8, 10.5f));

        arb.ResetRound(null);
        Assert.False(arb.HasActiveAntiFlashLook(8, 10.5f));
    }

    [Fact]
    public void FlashSafetyPolicy_BlocksAllyAt1356UnitsInFrontConeWithoutOcclusion()
    {
        var policy = new FlashSafetyPolicy(new FlashBallisticModel
        {
            DataNature = "REAL_CALIBRATED",
            InitialSpeedStand = 750f,
            Gravity = 320f,
            FuseSeconds = 1.625f,
            LaunchPitchBiasDeg = -10f,
            SampleCount = 6,
            MeanError3D = 68f
        });
        policy.TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => false;

        var pop = policy.PredictFlashPop(0f, 0f, 0f, -21f, 0f, "STAND");
        Assert.True(FlashSafetyPolicy.BlindMaxCheckDistanceUnits >= 1650f);

        // Aliado olhando na direção do pop a 1356u (cenário residual de utask_12_57)
        float allyX = pop.X - 1356f;
        var mates = new[]
        {
            new FlashAllyStateSnapshot(6, "Thrower", CsTeam.Terrorist, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -21f, false, true),
            new FlashAllyStateSnapshot(8, "AllyFar", CsTeam.Terrorist, allyX, pop.Y, 0f, 180f, 0f, 0f, 0f, 0f, false, true)
        };

        var eval = policy.Evaluate(6, CsTeam.Terrorist, true, 0f, 0f, 0f, -21f, 0f, "STAND", mates, isPreValidatedLineup: false);
        Assert.False(eval.Approved);
        Assert.Contains(8, eval.PotentiallyExposedAllySlots);
    }

    [Fact]
    public void FlashSafetyPolicy_RequiresDualEndpointOcclusion_NowAndFuture()
    {
        var policy = new FlashSafetyPolicy(new FlashBallisticModel
        {
            DataNature = "REAL_CALIBRATED",
            InitialSpeedStand = 750f,
            Gravity = 320f,
            FuseSeconds = 1.625f,
            LaunchPitchBiasDeg = -10f,
            SampleCount = 6,
            MeanError3D = 68f
        });
        var pop = policy.PredictFlashPop(0f, 0f, 0f, -20f, 0f, "STAND");
        var mates = new[]
        {
            new FlashAllyStateSnapshot(1, "Thrower", CsTeam.CounterTerrorist, 0f, 0f, 0f, 0f, 0f, 0f, 0f, -20f, false, true),
            new FlashAllyStateSnapshot(2, "Entry", CsTeam.CounterTerrorist, pop.X - 600f, pop.Y, 0f, 200f, 0f, 0f, 0f, 0f, false, true)
        };

        // 3 segments flight clear (false), ally NOW occluded (true), ally FUTURE exposed (false) => MUST BLOCK!
        int call = 0;
        policy.TryCheckReliableWallOcclusion = (_, _, _, _, _, _) =>
        {
            call++;
            if (call <= 3) return false;
            return call == 4 ? true : false;
        };
        var evalFail = policy.Evaluate(1, CsTeam.CounterTerrorist, true, 0f, 0f, 0f, -20f, 0f, "STAND", mates);
        Assert.False(evalFail.Approved);
        Assert.Contains(2, evalFail.PotentiallyExposedAllySlots);

        // Both ally NOW and FUTURE occluded => MUST APPROVE!
        call = 0;
        policy.TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => (++call >= 4);
        var evalPass = policy.Evaluate(1, CsTeam.CounterTerrorist, true, 0f, 0f, 0f, -20f, 0f, "STAND", mates);
        Assert.True(evalPass.Approved);
    }

    [Fact]
    public void FlashSafetyPolicy_BlocksThrowerUnder420uWithoutClearFlightOcclusion()
    {
        var policy = new FlashSafetyPolicy(new FlashBallisticModel
        {
            DataNature = "REAL_CALIBRATED",
            InitialSpeedStand = 220f,
            Gravity = 320f,
            FuseSeconds = 1.4f,
            LaunchPitchBiasDeg = -5f,
            SampleCount = 6,
            MeanError3D = 40f
        });
        policy.TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => null;
        var mates = new[]
        {
            new FlashAllyStateSnapshot(3, "Eldrin", CsTeam.CounterTerrorist, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, false, true)
        };
        var eval = policy.Evaluate(3, CsTeam.CounterTerrorist, true, 0f, 0f, 0f, 0f, 0f, "STAND", mates, isPreValidatedLineup: false);
        Assert.False(eval.Approved);
        Assert.Equal("FLASH_SELF_BLIND_RISK", eval.ReasonCode);
    }

    [Fact]
    public void FlashSafetyPolicy_RecordsEnemyBlindBySlot()
    {
        var policy = new FlashSafetyPolicy();
        var eval = new FlashSafetyEvaluation(true, "APPROVED_SAFE", "ok",
            new FlashPredictedPop(100f, 100f, 10f, 1.6f, "REAL_CALIBRATED", 100f),
            Array.Empty<int>(), 900f, -0.5f, true);
        var rec = policy.CreateAuditRecord("utask_99", null, "ExecutePhaseFlash", 6, CsTeam.Terrorist, 0f, 0f, 0f, 0f, -20f, "STAND", 10f, eval);
        policy.RecordObservedEnemyBlind(rec, 2, 2.41f);
        policy.RecordObservedEnemyBlind(rec, 4, 1.15f);
        policy.RecordObservedAllyBlind(rec, 7, 0.32f);

        Assert.Equal(2, rec.EnemiesBlindedCount);
        Assert.Equal(2.41f, rec.MaxEnemyBlindDuration);
        Assert.Equal(0.32f, rec.AllyBlindDurationsBySlot[7]);
        Assert.False(rec.PolicyFalseNegative);
    }

    [Fact]
    public void EvaluatePostFlashWaitRemaining_BoundsWaitProperly()
    {
        Assert.Equal(0f, PacingAndFallbackController.EvaluatePostFlashWaitRemaining(-999f, 50f));
        Assert.InRange(PacingAndFallbackController.EvaluatePostFlashWaitRemaining(10f, 10.5f, 2.2f), 1.69f, 1.71f);
        Assert.Equal(0f, PacingAndFallbackController.EvaluatePostFlashWaitRemaining(10f, 13.0f, 2.2f));
    }

    private sealed class StubUtilityRuntime : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 10f;
        public int CurrentServerTick { get; set; } = 640;
        public long CurrentRoundId { get; set; } = 1;
        public PawnPhysicalSnapshot Snapshot { get; set; } = new(
            -1888f, 250f, -160f, 0f, 0f, 0f, 0f, 80f, 65681u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        {
            botName = $"Bot{slot}";
            team = CsTeam.CounterTerrorist;
            isEnemyVisible = false;
            return true;
        }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        {
            snapshot = Snapshot;
            return true;
        }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) { lockReason = ""; return false; }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) => new(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = 7; return true; }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private sealed class FakeThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public PawnPhysicalSnapshot Snap { get; set; }
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = $"Bot{slot}"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = Snap; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = expectedDefIndex; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, IBotControllerApi api) { }
        public int CurrentServerTick => 640;
        public float CurrentServerTime => 10f;
    }

    [Fact]
    public void UtilityTaskCoordinator_ResetForRound_PreservesHeAndFlashAuditHistoryAndExportsBuildHash()
    {
        var rt = new StubUtilityRuntime { CurrentRoundId = 1, CurrentServerTime = 15f };
        var life = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, life, new FakeThrowRuntime { Snap = rt.Snapshot });
        var coord = new UtilityLineupTaskCoordinator(throwCoord, life, new UtilityLineupCatalog(), null, rt);
        coord.BuildDllSha256 = new string('a', 64);
        coord.GetTeammatesFlashSnapshot = (_, _) => Array.Empty<FlashAllyStateSnapshot>();
        coord.TryCheckContextualLaunchRayBlocked = (_, _, _, _, _, _) => false;

        coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "Bot1", "CtRetakeHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "tapete_b", -18f, 80f, Array.Empty<FlashAllyStateSnapshot>(), 0.85f, 0.2f, 0.1f);
        rt.CurrentRoundId = 2;
        coord.ResetForRound();
        coord.EvaluateContextualHe(2, CsTeam.CounterTerrorist, "Bot2", "CtRetakeHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "a_ramp", -18f, 80f, Array.Empty<FlashAllyStateSnapshot>(), 0.75f, 0.2f, 0.1f);
        rt.CurrentRoundId = 3;
        coord.ResetForRound();

        string tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_test_{Guid.NewGuid():N}");
        try
        {
            string auditPath = coord.ExportAuditJson(tmpDir);
            string flashAuditPath = Path.Combine(tmpDir, "flash_safety_contextual_audit.json");
            Assert.True(File.Exists(auditPath));
            Assert.True(File.Exists(flashAuditPath));

            using var doc = JsonDocument.Parse(File.ReadAllText(auditPath));
            var root = doc.RootElement;
            Assert.Equal(new string('a', 64), root.GetProperty("build_dll_sha256").GetString());
            var heList = root.GetProperty("he_contextual_audit").GetProperty("recent_evaluations");
            Assert.Equal(2, heList.GetArrayLength());
            Assert.Equal(2, root.GetProperty("round_summaries").GetArrayLength());

            // Explicit match reset clears buffers
            coord.ResetMatchMetrics();
            string afterResetPath = coord.ExportAuditJson(tmpDir);
            using var doc2 = JsonDocument.Parse(File.ReadAllText(afterResetPath));
            Assert.Equal(0, doc2.RootElement.GetProperty("he_contextual_audit").GetProperty("recent_evaluations").GetArrayLength());
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }

    [Fact]
    public void LatencyProfiler_ComputesPercentilesAndExportsValidJson()
    {
        var prof = new ServerTickAndPluginLatencyProfiler();
        prof.BuildDllSha256 = new string('b', 64);
        prof.Reset("unit_test", 1.0 / 64.0);

        for (int i = 0; i < 100; i++)
        {
            long t0 = prof.OnServerTickEnter(i + 1, 10);
            prof.RecordComponentSample(LatencyComponentId.BotLocomotionDriverTotal, i < 95 ? 1.0 : 8.5);
            prof.EndSpan(LatencyComponentId.OnTickTotal, t0);
        }

        string tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_prof_{Guid.NewGuid():N}");
        try
        {
            var (tickPath, compPath) = prof.ExportAuditJson(tmpDir, "ut");
            Assert.True(File.Exists(tickPath));
            Assert.True(File.Exists(compPath));

            using var tickDoc = JsonDocument.Parse(File.ReadAllText(tickPath));
            Assert.Equal(64.0, tickDoc.RootElement.GetProperty("nominal_tickrate_hz").GetDouble());
            Assert.Equal(15.625, tickDoc.RootElement.GetProperty("tick_budget_ms").GetDouble());
            Assert.Equal(99, tickDoc.RootElement.GetProperty("total_ticks_measured").GetInt64());

            using var compDoc = JsonDocument.Parse(File.ReadAllText(compPath));
            var comps = compDoc.RootElement.GetProperty("components");
            Assert.True(comps.GetArrayLength() >= 16);
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, recursive: true);
        }
    }
}
