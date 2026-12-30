using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class PostPlantMolotovAndBackoffTests
{
    [Fact]
    public void TrMolotovPostPlant_NoPressure_Preserved()
    {
        var dec = UtilityPlayScheduler.EvaluatePlayValue(
            "molotov", "a_default_plant", CsTeam.Terrorist,
            isAttackExecutePhase: false,
            hasConfirmedEnemyPressureInSector: false,
            roundTimeRemaining: 28f,
            activeEffects: Array.Empty<ActiveUtilityEffect>(),
            now: 100f,
            isBombPlanted: true,
            isDefuseThreatConfirmed: false,
            bombTimeRemaining: 28f,
            isThrowerInSafePostPlantPosition: true);

        Assert.False(dec.ShouldThrow);
        Assert.Equal(0.28f, dec.UtilityScore, 2);
        Assert.Equal("PreserveMolotovForPostPlantDefuse", dec.Reason);
    }

    [Fact]
    public void TrMolotovPostPlant_DefuseThreatConfirmed_Throws()
    {
        var dec = UtilityPlayScheduler.EvaluatePlayValue(
            "molotov", "a_default_plant", CsTeam.Terrorist,
            isAttackExecutePhase: false,
            hasConfirmedEnemyPressureInSector: false,
            roundTimeRemaining: 20f,
            activeEffects: Array.Empty<ActiveUtilityEffect>(),
            now: 100f,
            isBombPlanted: true,
            isDefuseThreatConfirmed: true,
            bombTimeRemaining: 20f,
            isThrowerInSafePostPlantPosition: false);

        Assert.True(dec.ShouldThrow);
        Assert.Equal(0.95f, dec.UtilityScore, 2);
    }

    [Fact]
    public void TrMolotovPostPlant_FinalDelayWindow_Throws()
    {
        var dec = UtilityPlayScheduler.EvaluatePlayValue(
            "molotov", "a_default_plant", CsTeam.Terrorist,
            isAttackExecutePhase: false,
            hasConfirmedEnemyPressureInSector: false,
            roundTimeRemaining: 9f,
            activeEffects: Array.Empty<ActiveUtilityEffect>(),
            now: 100f,
            isBombPlanted: true,
            isDefuseThreatConfirmed: false,
            bombTimeRemaining: 9.0f,
            isThrowerInSafePostPlantPosition: true);

        Assert.True(dec.ShouldThrow);
        Assert.Equal(0.72f, dec.UtilityScore, 2);
    }

    [Fact]
    public void TrMolotovPostPlant_UnsafePosition_KeepsFirearm()
    {
        var dec = UtilityPlayScheduler.EvaluatePlayValue(
            "molotov", "a_default_plant", CsTeam.Terrorist,
            isAttackExecutePhase: false,
            hasConfirmedEnemyPressureInSector: true,
            roundTimeRemaining: 18f,
            activeEffects: Array.Empty<ActiveUtilityEffect>(),
            now: 100f,
            isBombPlanted: true,
            isDefuseThreatConfirmed: false,
            bombTimeRemaining: 18f,
            isThrowerInSafePostPlantPosition: false);

        Assert.False(dec.ShouldThrow);
        Assert.Equal(0.35f, dec.UtilityScore, 2);
    }

    [Fact]
    public void TrMolotovPrePlant_ExecutePhase_ThrowsAndNoExecutePreserved()
    {
        var execDec = UtilityPlayScheduler.EvaluatePlayValue(
            "molotov", "a_ct_ticket", CsTeam.Terrorist,
            isAttackExecutePhase: true,
            hasConfirmedEnemyPressureInSector: false,
            roundTimeRemaining: 50f,
            activeEffects: Array.Empty<ActiveUtilityEffect>(),
            now: 50f);
        var idleDec = UtilityPlayScheduler.EvaluatePlayValue(
            "molotov", "a_ct_ticket", CsTeam.Terrorist,
            isAttackExecutePhase: false,
            hasConfirmedEnemyPressureInSector: false,
            roundTimeRemaining: 50f,
            activeEffects: Array.Empty<ActiveUtilityEffect>(),
            now: 50f);

        Assert.True(execDec.ShouldThrow);
        Assert.False(idleDec.ShouldThrow);
    }

    [Fact]
    public void ObjectiveLockCancel_AppliesSlotBackoff_PreventsReEnqueueLoop()
    {
        var rt = new FakeUtilityRuntime();
        var lifecycle = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new FakeThrowRuntime());
        var catalog = new UtilityLineupCatalog();
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, catalog, null, rt);

        var lineup = new UtilityLineupEntry
        {
            LineupId = "ct_a_caverna_smoke_from_site",
            MapName = "de_mirage",
            Side = "CT",
            UtilityKind = "smoke",
            TargetSectorId = "caverna",
            TargetSite = "A",
            ThrowOriginX = -632f,
            ThrowOriginY = -2183f,
            ThrowOriginZ = -180f,
            ThrowYaw = 38.5f,
            ThrowPitch = -68.5f,
            Enabled = true,
            DataNature = "REAL_VALIDATED"
        };

        // Slot 7 aceito inicialmente
        Assert.True(coord.TryEnqueueLineupTask(7, lineup, "TestLoop", out var tid1, out _, out _));
        Assert.False(string.IsNullOrEmpty(tid1));

        // Slot 7 entra em defuse -> OnTick cancela com OBJECTIVE_LOCK e aplica backoff de 10s no slot 7
        rt.LockedSlot = 7;
        rt.LockReason = "BombObjective:Defusing";
        rt.Now += 0.2f;
        coord.OnTick(rt.Now, 100, null);

        var trace1 = coord.GetLatestTraceForTask(tid1);
        Assert.NotNull(trace1);
        Assert.Equal("Cancelled", trace1!.FinalStage);
        Assert.Equal(nameof(UtilityThrowRejectionReason.OBJECTIVE_LOCK), trace1.CancelOrRejectCategory);

        // Mesmo que o defuse oscile para false 0.5s depois, o backoff impede spam de re-enqueue no slot 7!
        rt.LockedSlot = -1;
        rt.Now += 0.5f;
        Assert.False(coord.TryEnqueueLineupTask(7, lineup, "TestLoop", out _, out var cat, out var det));
        Assert.Equal(UtilityThrowRejectionReason.OBJECTIVE_LOCK, cat);
        Assert.Contains("SlotObjectiveBackoffActive", det);
    }

    [Fact]
    public void X2_Subcases_A_Through_F_UseProductionCommitClockWithoutRelaxingTimeout()
    {
        var cfg = TacticalUtilityTuningConfig.Default; // 5.5s

        // X2-A: cobertura confirmada antes do timeout (5.10s < 5.50s) -> OpenEntryAndTrader
        var stA = new TrExecuteCoordinationState { PlanDecisionId = "X2A", TargetSite = "A", UtilityCommitStartedAt = 100f };
        stA.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.Requested, 100f);
        stA.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.Thrown, 101.2f);
        stA.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.ActiveCoverage, 105.1f);
        var evA = TrExecuteSyncEvaluator.Evaluate(stA, 105.1f, 65f, 5, false, cfg);
        Assert.Equal(ExecuteSyncAction.OpenEntryAndTrader, evA.Action);
        Assert.False(evA.OpenedByTimeout);
        Assert.True(evA.ElapsedSinceUtilityCommitSeconds < cfg.ExecuteSmokeSyncTimeoutSeconds);

        // X2-B: cobertura confirmada exatamente no limite (5.50s >= 5.50s) -> fallback explícito, NÃO abertura normal
        var stB = new TrExecuteCoordinationState { PlanDecisionId = "X2B", TargetSite = "A", UtilityCommitStartedAt = 100f };
        stB.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.ActiveCoverage, 105.5f);
        var evB = TrExecuteSyncEvaluator.Evaluate(stB, 105.5f, 65f, 5, false, cfg);
        Assert.Equal(ExecuteSyncAction.AdaptContactSlowClear, evB.Action);
        Assert.True(evB.OpenedByTimeout);

        // X2-C: cobertura confirmada depois do timeout (6.45s > 5.50s) -> fallback explícito (fecha o bug antigo do X2!)
        var stC = new TrExecuteCoordinationState { PlanDecisionId = "X2C", TargetSite = "A", UtilityCommitStartedAt = 100f };
        stC.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.ActiveCoverage, 106.45f);
        var evC = TrExecuteSyncEvaluator.Evaluate(stC, 106.45f, 65f, 5, false, cfg);
        Assert.Equal(ExecuteSyncAction.AdaptContactSlowClear, evC.Action);
        Assert.True(evC.OpenedByTimeout);

        // X2-D: smoke lançada sem detonação além do timeout -> fallback explícito
        var stD = new TrExecuteCoordinationState { PlanDecisionId = "X2D", TargetSite = "A", UtilityCommitStartedAt = 100f };
        stD.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.Thrown, 101.2f);
        var evD = TrExecuteSyncEvaluator.Evaluate(stD, 105.8f, 65f, 5, false, cfg);
        Assert.Equal(ExecuteSyncAction.AdaptContactSlowClear, evD.Action);
        Assert.True(evD.OpenedByTimeout);
        Assert.False(evD.AllCriticalSmokesActive);

        // X2-E: smoke detonada sem cobertura tática -> Entry NÃO avança assumindo cobertura
        var stE = new TrExecuteCoordinationState { PlanDecisionId = "X2E", TargetSite = "A", UtilityCommitStartedAt = 100f };
        stE.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.Detonated, 104.0f);
        var evE = TrExecuteSyncEvaluator.Evaluate(stE, 104.1f, 65f, 5, false, cfg);
        Assert.Equal(ExecuteSyncAction.HoldUtilityCommit, evE.Action);
        Assert.False(evE.AllCriticalSmokesActive);

        // X2-F: lançador morto antes do release -> ReassignDeadThrower com substituto, Pivot sem substituto
        var stF = new TrExecuteCoordinationState { PlanDecisionId = "X2F", TargetSite = "A", UtilityCommitStartedAt = 100f };
        stF.AdvanceSmokeStage("ct_a", ExecuteUtilityStage.Failed, 100.8f);
        Assert.Equal(ExecuteSyncAction.ReassignDeadThrower, TrExecuteSyncEvaluator.Evaluate(stF, 100.9f, 65f, 5, true, cfg).Action);
        Assert.Equal(ExecuteSyncAction.AdaptPivotOtherSite, TrExecuteSyncEvaluator.Evaluate(stF, 100.9f, 65f, 5, false, cfg).Action);
    }

    [Fact]
    public void PositioningV4AuthorityAuditLogger_RecordsFullCausalChainIncludingMovement()
    {
        var logger = new CsBotManager.PositioningV4.PositioningV4AuthorityAuditLogger();
        logger.RecordStage("PlanningRequested", 10f, 640, 1, "CT", -1, "", true, "FreezeEnd", "CtCoord");
        logger.RecordStage("CandidateGenerated", 10f, 640, 1, "CT", -1, "P1", true, "5bots", "CtPlanner");
        logger.RecordStage("PlanValidated", 10f, 640, 1, "CT", -1, "P1", true, "Valid", "CtPlanner");
        logger.RecordStage("PlanCommitted", 10f, 640, 1, "CT", -1, "P1", true, "Committed", "CtCoord");
        logger.RegisterOrderPublishedAndObserveMovement(10.1f, 646, 1, "CT", 3, "P1", "CtCoord", 0f, 0f, true, "MoveTo:OPENING");
        logger.RegisterOrderPublishedAndObserveMovement(11.0f, 704, 1, "CT", 3, "P1", "CtCoord", 120f, 0f, true, "MoveTo:OPENING");

        string tmpDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"v4_audit_test_{Guid.NewGuid():N}");
        try
        {
            string jsonPath = logger.ExportAuditJson(tmpDir);
            string json = System.IO.File.ReadAllText(jsonPath);
            Assert.Contains("\"PlanningRequested\": 1", json);
            Assert.Contains("\"PlanCommitted\": 1", json);
            Assert.Contains("\"OrdersPublished\": 1", json);
            Assert.Contains("\"OrdersConsumed\": 1", json);
            Assert.Contains("\"MovementObserved\": 1", json);
        }
        finally
        {
            if (System.IO.Directory.Exists(tmpDir)) System.IO.Directory.Delete(tmpDir, true);
        }
    }

    [Fact]
    public void ContinuityTelemetry_DistinguishesControlResumedFromPhysicalMovement()
    {
        var trace = new UtilityTaskTraceRecord
        {
            AuthorityRestored = true,
            WeaponRestored = true,
            ContinuityMovedUnits = 0f,
            ControlResumed = true,
            PhysicalMovementObserved = false,
            ContinuityStatus = "CONTROL_RESUMED_NO_MOVEMENT_OBSERVED"
        };

        Assert.True(trace.ControlResumed);
        Assert.False(trace.PhysicalMovementObserved);
        Assert.Equal("CONTROL_RESUMED_NO_MOVEMENT_OBSERVED", trace.ContinuityStatus);
    }

    private sealed class FakeUtilityRuntime : IUtilityTaskRuntimeAdapter
    {
        public float Now { get; set; } = 10f;
        public int LockedSlot { get; set; } = -1;
        public string LockReason { get; set; } = string.Empty;

        public float CurrentServerTime => Now;
        public int CurrentServerTick => 100;
        public long CurrentRoundId => 1;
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
            snapshot = new PawnPhysicalSnapshot(-632f, -2183f, -180f, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
            return true;
        }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason)
        {
            if (slot == LockedSlot)
            {
                lockReason = LockReason;
                return true;
            }
            lockReason = string.Empty;
            return false;
        }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) =>
            new(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, BotControllerApi.IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = 9; return true; }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private sealed class FakeThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = $"Bot{slot}"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = new PawnPhysicalSnapshot(-632f, -2183f, -180f, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f); return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = 9; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, CounterStrikeSharp.API.Modules.Utils.Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, BotControllerApi.IBotControllerApi api) { }
        public int CurrentServerTick => 100;
        public float CurrentServerTime => 10f;
    }
}
