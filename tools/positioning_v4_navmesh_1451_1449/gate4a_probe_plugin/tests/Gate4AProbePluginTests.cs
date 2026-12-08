using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MarketDoorGate4AProbePlugin;
using Xunit;

namespace Gate4AProbePluginTests;

public sealed class MarketDoorGate4AProbeCoreTests : IDisposable
{
    private readonly string _tmpDir;

    public MarketDoorGate4AProbeCoreTests()
    {
        _tmpDir = Path.Combine(Path.GetTempPath(), "gate4a_probe_test_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_tmpDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tmpDir)) Directory.Delete(_tmpDir, true); } catch { }
    }

    private static Gate4APawnSample Sample(int tick, double x, double y, int area, double z = -164, double vz = 0, bool onGround = true, bool duck = false, string map = "de_mirage", int cts = 1) =>
        new(tick, 1, map, cts, x, y, z, -100, 190, vz, 118, onGround, duck, area);

    [Fact]
    public void P01_DefaultOff_Arm_ScopeRestrictions_StartWithoutArm_DuplicateStart_KillSwitch()
    {
        var core = new MarketDoorGate4AProbeCore(_tmpDir);
        Assert.Equal(Gate4ASessionState.OFF, core.State);
        Assert.False(core.TeleportAllowedNow);

        // Start sem arm -> rejeitado
        Assert.False(core.StartRun(100, -164, "de_mirage", 1, out string rNoArm));
        Assert.Contains("START_WITHOUT_ARM", rNoArm);

        // Restrição de mapa e 1 CT
        Assert.False(core.Arm("de_dust2", 1, out string rMap));
        Assert.Contains("MAP_NOT_AUTHORIZED", rMap);
        Assert.False(core.Arm("de_mirage", 2, out string rCt));
        Assert.Contains("CT_COUNT_NOT_AUTHORIZED", rCt);

        // Arm válido -> Prepare -> Teleport permitido somente em PREPARING
        Assert.True(core.Arm("de_mirage", 1, out _));
        Assert.True(core.BeginPrepare(out _));
        Assert.True(core.TeleportAllowedNow);

        // Start válido -> Teleport proibido após RUN_STARTED!
        Assert.True(core.StartRun(100, -164, "de_mirage", 1, out _));
        Assert.False(core.TeleportAllowedNow);

        // Start duplicado -> rejeitado
        Assert.False(core.StartRun(101, -164, "de_mirage", 1, out string rDup));
        Assert.Contains("DUPLICATE_START", rDup);

        // Kill switch interrompe imediatamente e registra INVALID_EVIDENCE_AFTER_START
        core.TriggerKillSwitch("TEST_KILL");
        Assert.True(core.KillSwitchTriggered);
        Assert.Equal(Gate4ASessionState.KILLED, core.State);
        Assert.Equal(1, core.InvalidEvidenceAfterStart);
        Assert.False(core.Arm("de_mirage", 1, out _));
    }

    [Fact]
    public void P02_ValidRun_EmitsAll27Fields_Flushes_AndConfirms1446Plus1531()
    {
        var core = new MarketDoorGate4AProbeCore(_tmpDir);
        Assert.Equal(22, core.TotalProfiles);
        Assert.True(core.Arm("de_mirage", 1, out _));
        Assert.True(core.BeginPrepare(out _));
        Assert.True(core.StartRun(100, -164, "de_mirage", 1, out _));

        // 1451 -> 1448 -> 1445 -> 1446 (confirma PortalChain) -> 1531 (continuidade)
        var o1 = core.Tick(Sample(100, -1614, -715, 1451));
        Assert.True(o1.ApplySteering);
        Assert.False(o1.RunFinished);
        var o2 = core.Tick(Sample(104, -1634, -665, 1448));
        Assert.False(o2.RunFinished);
        var o3 = core.Tick(Sample(108, -1652, -650, 1446));
        Assert.False(o3.RunFinished); // Ainda falta continuidade 1531!
        var o4 = core.Tick(Sample(112, -1720, -640, 1531));
        Assert.True(o4.RunFinished);
        Assert.Equal("SUCCESS", o4.RunClassification);

        Assert.Equal(1, core.TotalAttempted);
        Assert.Equal(1, core.ValidAttempts);
        Assert.Equal(1, core.Successes);
        Assert.Equal(0, core.StructuralFailures);
        Assert.True(core.FlushCount >= 1);
        Assert.Equal(0, core.BufferedTickCount);

        // Verificar schema exato dos 27 campos no portal_chain_tick_trace.jsonl
        var lines = File.ReadAllLines(Path.Combine(_tmpDir, "portal_chain_tick_trace.jsonl"));
        Assert.Equal(4, lines.Length);
        var required27 = new[]
        {
            "run_id", "tick", "slot", "position", "velocity", "speed_2d", "yaw",
            "current_nav_area", "previous_nav_area", "expected_chain_index", "highest_chain_index",
            "PortalPlaneCrossed", "PendingOffChainDeviation", "signed_progress", "lateral_offset",
            "backtrack", "distance_to_anchor", "steering_target", "fsm_state", "LocalRecoveryStep",
            "reason", "waypoint_index", "elapsed_local", "elapsed_total", "jump_detected",
            "crouch_detected", "edge_state",
        };
        foreach (var l in lines)
        {
            using var doc = JsonDocument.Parse(l);
            foreach (var f in required27)
                Assert.True(doc.RootElement.TryGetProperty(f, out _), $"Missing field {f}");
        }

        // NextProfile + Finalize
        Assert.True(core.NextProfile(out _));
        Assert.True(core.FinalizeSession(out _));
        Assert.Equal(Gate4ASessionState.FINALIZED, core.State);
    }

    [Theory]
    [InlineData(1435)]
    [InlineData(1459)]
    public void P03_StructuralFailure_OffChain1435And1459_CountedInDenominatorAndNeverDiscarded(int badArea)
    {
        var core = new MarketDoorGate4AProbeCore(_tmpDir);
        core.Arm("de_mirage", 1, out _);
        core.BeginPrepare(out _);
        core.StartRun(100, -164, "de_mirage", 1, out _);
        core.Tick(Sample(100, -1614, -715, 1451));
        var oFail = core.Tick(Sample(104, -1614, -624, badArea));
        Assert.True(oFail.RunFinished);
        Assert.Equal("STRUCTURAL_FAILURE", oFail.RunClassification);
        Assert.Contains(badArea.ToString(), oFail.Reason);
        Assert.Equal(1, core.ValidAttempts);
        Assert.Equal(1, core.StructuralFailures);
        Assert.Equal(0, core.Successes);
    }

    [Fact]
    public void P04_JumpAndCrouchDetected_TriggerStructuralFailure()
    {
        // Jump
        var cJump = new MarketDoorGate4AProbeCore(_tmpDir);
        cJump.Arm("de_mirage", 1, out _);
        cJump.BeginPrepare(out _);
        cJump.StartRun(100, -164, "de_mirage", 1, out _);
        var oJ = cJump.Tick(Sample(100, -1614, -715, 1451, z: -145, vz: 200, onGround: false));
        Assert.True(oJ.RunFinished);
        Assert.Equal("STRUCTURAL_FAILURE", oJ.RunClassification);
        Assert.Equal("JUMP_DETECTED", oJ.Reason);

        // Crouch
        var cDuck = new MarketDoorGate4AProbeCore(_tmpDir);
        cDuck.Arm("de_mirage", 1, out _);
        cDuck.BeginPrepare(out _);
        cDuck.StartRun(100, -164, "de_mirage", 1, out _);
        var oD = cDuck.Tick(Sample(100, -1614, -715, 1451, duck: true));
        Assert.True(oD.RunFinished);
        Assert.Equal("STRUCTURAL_FAILURE", oD.RunClassification);
        Assert.Equal("CROUCH_DETECTED", oD.Reason);
    }

    [Fact]
    public void P05_InfrastructureAbort_BeforeStart_Vs_InvalidEvidenceAfterStart_AndNonMonotonicTick()
    {
        var core = new MarketDoorGate4AProbeCore(_tmpDir);
        core.Arm("de_mirage", 1, out _);
        core.BeginPrepare(out _);
        // Abort antes de RUN_STARTED -> INFRASTRUCTURE_ABORT
        Assert.True(core.AbortRun("PRE_START_RESET", out string c1));
        Assert.Equal("INFRASTRUCTURE_ABORT", c1);
        Assert.Equal(1, core.InfrastructureAborts);
        Assert.Equal(0, core.ValidAttempts);

        // Start -> tick regressivo -> INVALID_EVIDENCE_AFTER_START
        core.BeginPrepare(out _);
        core.StartRun(200, -164, "de_mirage", 1, out _);
        core.Tick(Sample(200, -1614, -715, 1451));
        var oReg = core.Tick(Sample(199, -1614, -715, 1451));
        Assert.True(oReg.RunFinished);
        Assert.Equal("INVALID_EVIDENCE_AFTER_START", oReg.RunClassification);
        Assert.Equal(1, core.InvalidEvidenceAfterStart);
        Assert.Equal(1, core.ValidAttempts);
    }

    [Fact]
    public void P06_UniqueRunIds_AcrossMultipleRuns_AndDenominatorNeverResets()
    {
        var core = new MarketDoorGate4AProbeCore(_tmpDir);
        core.Arm("de_mirage", 1, out _);
        var ids = new HashSet<string>();
        for (int i = 0; i < 3; i++)
        {
            core.BeginPrepare(out _);
            Assert.True(core.StartRun(100 + i * 50, -164, "de_mirage", 1, out _));
            core.Tick(Sample(100 + i * 50, -1614, -715, 1451));
            core.Tick(Sample(104 + i * 50, -1634, -665, 1448));
            core.Tick(Sample(108 + i * 50, -1652, -650, 1446));
            core.Tick(Sample(112 + i * 50, -1720, -640, 1531));
            ids.Add(core.CompletedRuns[^1]["run_id"]!.ToString()!);
            core.NextProfile(out _);
        }
        Assert.Equal(3, ids.Count);
        Assert.Equal(3, core.ValidAttempts);
        Assert.Equal(3, core.Successes);
    }
}
