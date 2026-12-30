using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.Diagnostics;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Telemetry;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class PreHomologationResidualClosureTests : IDisposable
{
    private readonly string _tempDir;

    public PreHomologationResidualClosureTests()
    {
        _tempDir = Path.Combine(Path.GetTempPath(), $"csbot_ph_tests_{Guid.NewGuid():N}");
        Directory.CreateDirectory(_tempDir);
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_tempDir)) Directory.Delete(_tempDir, recursive: true); } catch { }
    }

    [Fact]
    public void UTL01_FireBallisticSolver_ResolvesLowArcForMidDistance_AndRejectsOutOfRange()
    {
        // utask_11_44: (-539, -1782.5, -179.9) -> (-540.6, -1443.6, -73.9) com viés nativo CS2 (-9.0°)
        bool ok = UtilityLineupTaskCoordinator.TrySolveContextualFireBallisticAngles(
            -539.0f, -1782.5f, -179.9f,
            -540.6f, -1443.6f, -73.9f,
            out float yaw, out float pitch, out _, out _, out _, out float tFlight);
        Assert.True(ok);
        Assert.InRange(pitch, -10.0f, 5.0f);
        Assert.InRange(yaw, 88.0f, 92.0f);
        Assert.True(tFlight > 0.3f && tFlight < 1.2f);

        // Valida aterrissagem prevista proxima ao alvo (com inversao exata do vies -9.0°)
        Assert.True(UtilityLineupTaskCoordinator.TryPredictBallisticLanding2D(
            -539.0f, -1782.5f, -179.9f + 64.0f, yaw, pitch, -73.9f, out float lx, out float ly, out _));
        float err = MathF.Sqrt((lx + 540.6f) * (lx + 540.6f) + (ly + 1443.6f) * (ly + 1443.6f));
        Assert.True(err < 25.0f, $"Expected predicted landing error <25u, got {err:F1}u");

        // Fora do alcance fisico (2000u) -> fail-closed
        Assert.False(UtilityLineupTaskCoordinator.TrySolveContextualFireBallisticAngles(
            0f, 0f, 0f, 2000f, 0f, 0f,
            out _, out _, out _, out _, out _, out _));
    }

    [Fact]
    public void UTL01_ParabolicArcClearance_DetectsMidFlightObstructionBeyond140u()
    {
        bool ok = UtilityLineupTaskCoordinator.TrySolveContextualFireBallisticAngles(
            0f, 0f, 0f, 500f, 0f, 0f,
            out float yaw, out float pitch, out _, out _, out _, out float tFlight);
        Assert.True(ok);

        // Livre nos primeiros 140u, bloqueado entre 180u e 260u (caso real B Apartments)
        bool clear = UtilityLineupTaskCoordinator.IsContextualParabolicArcClear(
            0f, 0f, 64f, yaw, pitch, tFlight,
            (x0, y0, z0, x1, y1, z1) => x1 >= 180f && x0 <= 260f,
            segments: 6);
        Assert.False(clear);

        // Totalmente livre
        bool clearFree = UtilityLineupTaskCoordinator.IsContextualParabolicArcClear(
            0f, 0f, 64f, yaw, pitch, tFlight,
            (_, _, _, _, _, _) => false,
            segments: 6);
        Assert.True(clearFree);
    }

    [Fact]
    public void CT01_WindowControl_WaitForAllActiveHoldDwell_BeforeCompletingPlan()
    {
        var flags = new PositioningV4CtFeatureFlags
        {
            PositioningV4CtFullTeamEnabled = true,
            PositioningV4CtFiveBotEnabled = true,
            PositioningV4CtRotationEnabled = true,
            PositioningV4CtShadowOnlyEnabled = false
        };
        var coord = new PositioningV4CtFullTeamExecutionCoordinator(flags);
        var spots = new List<CtSpotInput>
        {
            new("a_triple_box_hold", "A", -432, -2176, -176, 35, 8.0, true),
            new("ct_retake_a_ticket_hold_ramp", "A", -1012, -2485, -168, 22, 7.0, true),
            new("mid_connector_top_hold_underpass", "Mid", -520.1, -1034.8, -168, 130.5, 11.0, true),
            new("ct_b_site_market_crossfire_1868", "B", -2080, -544, -164, 81.8, 11.6, true),
            new("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -164, 15, 9.5, true),
        };
        var bots = Enumerable.Range(1, 5)
            .Select(i => new CtFreezeBotInput(i, true, true, -1620 - i * 40, -1920, -268))
            .ToList();
        var plan = coord.Planner.BuildFreezeTimePlan(
            77, "de_mirage", "hash77", bots, spots, flags,
            targetParticipants: 5,
            forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
            nav: null,
            enforceCertifiedActiveScope: false);
        Assert.NotNull(plan);
        Assert.True(coord.TryCommitFreezePlan(plan!, 100));

        var last = plan!.Members.First(m => m.Role == CtRoleType.WINDOW_CONTROL);
        foreach (var m in plan.Members.Where(x => x.Slot != last.Slot))
        {
            var wp0 = m.CertifiedRoute!.Waypoints[0];
            coord.EvaluateBotTick(m.Slot, 105, wp0.X, wp0.Y, wp0.Z, "weapon_m4a1_silencer", true, false, false, false);
            coord.EvaluateBotTick(m.Slot, 110, m.TargetX, m.TargetY, m.TargetZ, "weapon_m4a1_silencer", true, false, false, false);
        }

        // Ultimo bot chega em tick 180 (os outros ja tem 70 >= 64 ticks de hold!)
        var wpLast = last.CertifiedRoute!.Waypoints[0];
        coord.EvaluateBotTick(last.Slot, 105, wpLast.X, wpLast.Y, wpLast.Z, "weapon_m4a1_silencer", true, false, false, false);
        var atArrival = coord.EvaluateBotTick(last.Slot, 180, last.TargetX, last.TargetY, last.TargetZ, "weapon_m4a1_silencer", true, false, false, false);
        Assert.True(atArrival.V4Controlling);
        Assert.Equal(CtExecutionPhase.DEFENSIVE_HOLD, atArrival.Phase);

        // Em tick 243 (63 ticks apos chegada do ultimo bot), ainda nao deve completar
        var at63 = coord.EvaluateBotTick(last.Slot, 243, last.TargetX, last.TargetY, last.TargetZ, "weapon_m4a1_silencer", true, false, false, false);
        Assert.Equal(CtExecutionPhase.DEFENSIVE_HOLD, at63.Phase);

        // Em tick 244 (64 ticks completos), deve completar limpo
        var at64 = coord.EvaluateBotTick(last.Slot, 244, last.TargetX, last.TargetY, last.TargetZ, "weapon_m4a1_silencer", true, false, false, false);
        Assert.Equal(CtExecutionPhase.PLAN_COMPLETED, at64.Phase);
        Assert.Equal(0, coord.ActiveLeaseCount);
    }

    [Fact]
    public void OBS01_DecisionTraceDedup_IsolatesStageAndSubsystemPerSlot()
    {
        string fp;
        using (var logger = new DecisionTraceAuditLogger(_tempDir, "obs_dedup_test"))
        {
            fp = logger.FilePath;
            Assert.True(logger.Record(1, 10, 1.0f, 3, "TR", false,
                DecisionTraceStage.INTENT, DecisionTraceSubsystem.MOVEMENT_ARBITRATOR,
                "c1", "TacticalNavigation", "", "NONE", "MoveTo", "PUBLISHED", "d1", dedupByTransition: true));
            // Emissao AUTHORITY no mesmo slot nao deve suprimir nem quebrar dedup de INTENT
            Assert.True(logger.Record(1, 10, 1.0f, 3, "TR", false,
                DecisionTraceStage.AUTHORITY, DecisionTraceSubsystem.MOVEMENT_ARBITRATOR,
                "c2", "TacticalNavigation", "TacticalNavigation", "NONE", "MoveTo", "MOVING", "d2", dedupByTransition: true));
            // Mesma assinatura de INTENT no mesmo slot continua deduplicada!
            Assert.False(logger.Record(1, 11, 1.02f, 3, "TR", false,
                DecisionTraceStage.INTENT, DecisionTraceSubsystem.MOVEMENT_ARBITRATOR,
                "c3", "TacticalNavigation", "", "NONE", "MoveTo", "PUBLISHED", "d3", dedupByTransition: true));
            Assert.True(logger.Flush(1500));
        }
        var lines = File.ReadAllLines(fp);
        Assert.Equal(2, lines.Length);
    }

    [Fact]
    public void PERF10_LatencyAlertBuffer_EnforcesCap32_RingWrap_AndUtf8NoBom()
    {
        using (var buf = new LatencyAlertCorrelationBuffer(_tempDir, "perf10_unit"))
        {
            Assert.False(buf.DetectsClientHudColor);
            // Testa wrap do ring buffer (>1024 amostras)
            for (int t = 1; t <= 1100; t++)
            {
                buf.RecordTick(1, t, 15.6, 3.0, 0.8, 0.2, 0.3, 1.1, 0.7, 0, 0, 0, 4.0, 10, allowAutoTrigger: false);
            }
            Assert.Equal(LatencyAlertCorrelationBuffer.RingCapacity, buf.SampleCount);

            // Testa cap estrito de 32 janelas
            int accepted = 0;
            for (int i = 0; i < 40; i++)
            {
                if (buf.TriggerAlertWindow($"m_{i}", "UNIT_TEST", DateTime.UtcNow.Ticks, 1, 1100, "test", flushImmediately: true))
                    accepted++;
            }
            Assert.Equal(LatencyAlertCorrelationBuffer.MaxWindowsPerMatch, accepted);
        }

        string fp = Path.Combine(_tempDir, "perf10_latency_windows_perf10_unit.jsonl");
        Assert.True(File.Exists(fp));
        byte[] raw = File.ReadAllBytes(fp);
        Assert.False(raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF);
        var lines = File.ReadAllLines(fp).Where(l => !string.IsNullOrWhiteSpace(l)).ToList();
        Assert.Equal(LatencyAlertCorrelationBuffer.MaxWindowsPerMatch, lines.Count);
        using var doc = JsonDocument.Parse(lines[0]);
        Assert.Equal(LatencyAlertCorrelationBuffer.PreWindowTicks, doc.RootElement.GetProperty("pre_count").GetInt32());
        Assert.False(doc.RootElement.GetProperty("detects_client_hud_color").GetBoolean());
    }

    [Fact]
    public void X7_CombatInterruptionDuringNavigating_RestoresBestFirearmWithoutThrowActive()
    {
        var rt = new TestUtilityRuntime();
        var lifecycle = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new TestThrowRuntime());
        var catalog = new UtilityLineupCatalog();
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, catalog, null, rt);

        var lineup = new UtilityLineupEntry
        {
            LineupId = "tr_a_ct_smoke_from_ramp_staging",
            MapName = "de_mirage",
            Side = "TR",
            UtilityKind = "smoke",
            TargetSectorId = "ct_a",
            TargetSite = "A",
            ThrowOriginX = -120f,
            ThrowOriginY = -1660f,
            ThrowOriginZ = -168f,
            ThrowYaw = -136.5f,
            ThrowPitch = -26.0f,
            OriginToleranceUnits = 120f,
            ThrowType = "STAND",
            Enabled = true,
            DataNature = "REAL_VALIDATED"
        };

        // Caso 1: ActiveDef = 45 (smoke) -> restaura arma (1 vez)
        rt.ActiveDef = 45;
        bool enq1 = coord.TryEnqueueLineupTask(4, lineup, "TEST:X7_Smoke", out string taskId1, out _, out _, navigationTimeoutSeconds: 12f, ignoreSectorCooldown: true);
        Assert.True(enq1);
        Assert.False(throwCoord.IsSlotActive(4));
        Assert.Equal(0, rt.RestoreBestFirearmCalls);
        Assert.True(coord.CancelTaskForSlot(4, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "PlayerHurtDuringThrow", restoreNav: true, isLegitimateCancel: true));
        Assert.Equal(1, rt.RestoreBestFirearmCalls);
        Assert.Equal(4, rt.LastRestoredSlot);
        Assert.Equal("Cancelled", coord.GetLatestTraceForTask(taskId1)?.FinalStage);

        // Caso 2: ActiveDef = null (ActiveWeapon vazia) -> restaura arma (2ª vez)
        rt.ActiveDef = null;
        bool enq2 = coord.TryEnqueueLineupTask(4, lineup, "TEST:X7_Null", out _, out _, out _, navigationTimeoutSeconds: 12f, ignoreSectorCooldown: true);
        Assert.True(enq2);
        Assert.True(coord.CancelTaskForSlot(4, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "PlayerHurtDuringThrow", restoreNav: true, isLegitimateCancel: true));
        Assert.Equal(2, rt.RestoreBestFirearmCalls);

        // Caso 3: ActiveDef = 7 (AK-47 já equipada) -> não dispara troca redundante
        rt.ActiveDef = 7;
        bool enq3 = coord.TryEnqueueLineupTask(4, lineup, "TEST:X7_Rifle", out _, out _, out _, navigationTimeoutSeconds: 12f, ignoreSectorCooldown: true);
        Assert.True(enq3);
        Assert.True(coord.CancelTaskForSlot(4, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "PlayerHurtDuringThrow", restoreNav: true, isLegitimateCancel: true));
        Assert.Equal(2, rt.RestoreBestFirearmCalls);
    }

    [Fact]
    public void FrozenInvariants_RemainStrictlyUnchanged()
    {
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
        Assert.Equal(38, PositioningV4StuckAndRecoveryController.MaxBodyBlockYieldTicks);
        Assert.Equal(64, PositioningV4StuckAndRecoveryController.StuckContinuousTicksThreshold);
        Assert.Equal(0.75f, FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds);
    }

    private sealed class TestUtilityRuntime : IUtilityTaskRuntimeAdapter
    {
        public int RestoreBestFirearmCalls { get; private set; }
        public int LastRestoredSlot { get; private set; } = -1;
        public int? ActiveDef { get; set; } = 45;
        public float CurrentServerTime => 10f;
        public int CurrentServerTick => 100;
        public long CurrentRoundId => 1;
        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        { botName = $"Bot{slot}"; team = CsTeam.Terrorist; isEnemyVisible = false; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = new PawnPhysicalSnapshot(-420f, -1990f, -170f, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f); return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) { lockReason = string.Empty; return false; }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) =>
            new(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = ActiveDef; return ActiveDef.HasValue; }
        public void RestoreBestFirearm(int slot) { RestoreBestFirearmCalls++; LastRestoredSlot = slot; }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private sealed class TestThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = $"Bot{slot}"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = new PawnPhysicalSnapshot(-420f, -1990f, -170f, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f); return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = 7; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, IBotControllerApi api) { }
        public int CurrentServerTick => 100;
        public float CurrentServerTime => 10f;
    }
}
