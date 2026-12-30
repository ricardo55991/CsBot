using BotControllerApi;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class CompetitiveAimUtilityClosureTests
{
    private sealed class FakeTaskRuntime : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 10f;
        public int CurrentServerTick { get; set; } = 640;
        public long CurrentRoundId { get; set; } = 1;
        public CsTeam Team { get; set; } = CsTeam.CounterTerrorist;
        public bool Locked { get; set; }
        public string LockReason { get; set; } = string.Empty;
        public bool LastAllowRetakeFlag { get; set; }
        public PawnPhysicalSnapshot Snapshot { get; set; } = new(
            -1220f, -1100f, -168f, 0f, 0f, 0f, 0f, 0f, 65681u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        { botName = $"Bot{slot}"; team = Team; isEnemyVisible = false; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = Snapshot; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) =>
            IsSlotObjectiveOrLeaseLocked(slot, out lockReason, allowRetakeApproachCriticalNav: false);
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason, bool allowRetakeApproachCriticalNav)
        {
            LastAllowRetakeFlag = allowRetakeApproachCriticalNav;
            if (Locked)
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
        public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = 43; return true; }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private sealed class FakeThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public PawnPhysicalSnapshot Snap { get; set; } = new(
            -1220f, -1100f, -168f, 0f, 0f, 0f, 0f, 0f, 65681u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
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
    public void F2_F3_WallObstructionCallback_BlocksContextualFlashAndHeWithoutRelaxingSafety()
    {
        var runtime = new FakeTaskRuntime
        {
            Snapshot = new PawnPhysicalSnapshot(
                OriginX: -1960f, OriginY: 260f, OriginZ: -165f,
                VelX: 0f, VelY: 0f, VelZ: 0f,
                Pitch: 0f, Yaw: 70f,
                EntityFlags: 65681u, MoveType: 2, ActualMoveType: 2,
                DuckAmount: 0f, DuckSpeed: 8f, Ducked: 0, Ducking: 0, DesiresDuck: 0,
                LadderNormalX: 0f, LadderNormalY: 0f, LadderNormalZ: 0f)
        };
        var lifecycle = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new FakeThrowRuntime());
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, new UtilityLineupCatalog(), null, runtime)
        {
            TryCheckContextualLaunchRayBlocked = (_, _, _, _, _, _) => true
        };

        bool flashOk = coord.TryEnqueueContextualThrowTask(1, 43, -1820f, 620f, -150f, "F2_Wall", out _, out var fCat, out string fDet);
        Assert.False(flashOk);
        Assert.Equal(UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, fCat);
        Assert.Equal("CONTEXTUAL_THROW_WALL_OBSTRUCTION", fDet);

        bool heOk = coord.TryEnqueueContextualThrowTask(1, 44, -1820f, 620f, -150f, "F3_Wall", out _, out var hCat, out string hDet);
        Assert.False(heOk);
        Assert.Equal(UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, hCat);
        Assert.Equal("CONTEXTUAL_THROW_WALL_OBSTRUCTION", hDet);
    }

    [Fact]
    public void F3_HeFollowUpAfterMolotov_RespectsDelayCooldownAndPressure()
    {
        float now = 100f;
        Assert.False(CtDefenseController.CanDispatchHeFollowUpAfterMolotov(now, now - 1.5f, -999f, AudioPressureLevel.SustainedActivity));
        Assert.True(CtDefenseController.CanDispatchHeFollowUpAfterMolotov(now, now - 3.5f, -999f, AudioPressureLevel.SustainedActivity));
        Assert.True(CtDefenseController.CanDispatchHeFollowUpAfterMolotov(now, now - 4.0f, -999f, AudioPressureLevel.VisualConfirmedContact));
        Assert.False(CtDefenseController.CanDispatchHeFollowUpAfterMolotov(now, now - 4.0f, now - 5.0f, AudioPressureLevel.ConfirmedRush));
        Assert.False(CtDefenseController.CanDispatchHeFollowUpAfterMolotov(now, now - 4.0f, -999f, AudioPressureLevel.IsolatedStep));
    }

    [Fact]
    public void F2_F3_RetakeCallerExemption_OnlyAllowsCtRetakeCallsAndKeepsObjectiveLocks()
    {
        var runtime = new FakeTaskRuntime
        {
            Locked = true,
            LockReason = "BombObjective:Defusing"
        };
        var lifecycle = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new FakeThrowRuntime());
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, new UtilityLineupCatalog(), null, runtime);

        bool ok = coord.TryEnqueueContextualThrowTask(1, 44, -720f, -1100f, -165f, "CtRetakeHE", out _, out var cat, out string det);
        Assert.False(ok);
        Assert.True(runtime.LastAllowRetakeFlag);
        Assert.Equal(UtilityThrowRejectionReason.OBJECTIVE_LOCK, cat);
        Assert.Equal("BombObjective:Defusing", det);

        bool normalOk = coord.TryEnqueueContextualThrowTask(1, 44, -720f, -1100f, -165f, "CtAudioContainHE", out _, out _, out _);
        Assert.False(normalOk);
        Assert.False(runtime.LastAllowRetakeFlag);
    }

    [Fact]
    public void F3_RecordHeDamageObserved_NoPendingIsSafeNoOp()
    {
        var runtime = new FakeTaskRuntime();
        var lifecycle = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new FakeThrowRuntime());
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, new UtilityLineupCatalog(), null, runtime);
        coord.RecordHeDamageObserved(attackerSlot: 5, damage: 42, now: 12f);
        Assert.Equal(0, coord.ExportAuditSnapshot().TacticalEffectsVerified);
    }

    [Fact]
    public void Tick_DoesNotCancelRetakeHeOrFlashDuringCriticalSaveOrPivotApproach_ButCancelsOnDefusing()
    {
        var snap = new PawnPhysicalSnapshot(
            OriginX: -1960f, OriginY: 260f, OriginZ: -165f,
            VelX: 0f, VelY: 0f, VelZ: 0f,
            Pitch: 0f, Yaw: 70f,
            EntityFlags: 65681u, MoveType: 2, ActualMoveType: 2,
            DuckAmount: 0f, DuckSpeed: 8f, Ducked: 0, Ducking: 0, DesiresDuck: 0,
            LadderNormalX: 0f, LadderNormalY: 0f, LadderNormalZ: 0f);
        var lifecycle = new UtilityLifecycleTracker();
        var retakeRuntime = new RetakeLockFakeTaskRuntime { Snapshot = snap, LockReason = "BombObjective:NavPriority(Critical_SaveOrPivot)" };
        var retakeThrow = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new FakeThrowRuntime { Snap = retakeRuntime.Snapshot });
        var retakeCoord = new UtilityLineupTaskCoordinator(retakeThrow, lifecycle, new UtilityLineupCatalog(), null, retakeRuntime)
        {
            GetTeammatesFlashSnapshot = (_, _) => Array.Empty<FlashAllyStateSnapshot>()
        };

        bool enqHe = retakeCoord.TryEnqueueContextualThrowTask(1, 44, -1820f, 620f, -150f, "CtRetakeHE", out string heTaskId, out _, out _);
        Assert.True(enqHe);
        Assert.True(retakeRuntime.LastAllowRetakeFlag);

        retakeRuntime.CurrentServerTime += 0.05f;
        retakeRuntime.CurrentServerTick += 3;
        retakeCoord.OnTick(retakeRuntime.CurrentServerTime, retakeRuntime.CurrentServerTick, null);
        var traceAfterApproachTick = retakeCoord.GetLatestTraceForTask(heTaskId);
        Assert.True(traceAfterApproachTick == null || traceAfterApproachTick.FinalStage != "Cancelled");
        Assert.True(retakeRuntime.LastAllowRetakeFlag);

        // Quando o objetivo vira BombObjective:Defusing, OnTick cancela imediatamente mesmo para CtRetakeHE.
        retakeRuntime.LockReason = "BombObjective:Defusing";
        retakeRuntime.CurrentServerTime += 0.05f;
        retakeRuntime.CurrentServerTick += 3;
        retakeCoord.OnTick(retakeRuntime.CurrentServerTime, retakeRuntime.CurrentServerTick, null);
        var traceAfterDefuseTick = retakeCoord.GetLatestTraceForTask(heTaskId);
        Assert.NotNull(traceAfterDefuseTick);
        Assert.Equal("Cancelled", traceAfterDefuseTick!.FinalStage);
        Assert.Equal("OBJECTIVE_LOCK", traceAfterDefuseTick.CancelOrRejectCategory);
        Assert.Equal("BombObjective:Defusing", traceAfterDefuseTick.CancelOrRejectDetail);
    }

    private sealed class RetakeLockFakeTaskRuntime : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 10f;
        public int CurrentServerTick { get; set; } = 640;
        public long CurrentRoundId { get; set; } = 1;
        public string LockReason { get; set; } = string.Empty;
        public bool LastAllowRetakeFlag { get; set; }
        public PawnPhysicalSnapshot Snapshot { get; set; } = new(
            -1960f, 260f, -165f, 0f, 0f, 0f, 0f, 70f, 65681u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        { botName = $"Bot{slot}"; team = CsTeam.CounterTerrorist; isEnemyVisible = false; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = Snapshot; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) =>
            IsSlotObjectiveOrLeaseLocked(slot, out lockReason, allowRetakeApproachCriticalNav: false);
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason, bool allowRetakeApproachCriticalNav)
        {
            LastAllowRetakeFlag = allowRetakeApproachCriticalNav;
            if (allowRetakeApproachCriticalNav && LockReason == "BombObjective:NavPriority(Critical_SaveOrPivot)")
            {
                lockReason = string.Empty;
                return false;
            }
            lockReason = LockReason;
            return !string.IsNullOrEmpty(LockReason);
        }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) =>
            new(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Critical_SaveOrPivot);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = 44; return true; }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    [Fact]
    public void FlashSafety_BlocksExposedAlly_WhenFlightPathHitsWallBeforePredictedPop()
    {
        int calls = 0;
        var policy = new FlashSafetyPolicy
        {
            TryCheckReliableWallOcclusion = (ax, ay, az, bx, by, bz) =>
            {
                calls++;
                // Primeiro segmento de voo bate em parede (ricochete!), enquanto checagem ally->pop retornaria true enganosamente.
                if (calls == 1) return true;
                return true;
            }
        };

        var mates = new[]
        {
            new FlashAllyStateSnapshot(2, "Ally2", CsTeam.CounterTerrorist, -1840f, 520f, -165f, 0f, 0f, 0f, 70f, 0f, false, true)
        };
        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.CounterTerrorist,
            hasValidGeometricTarget: true,
            throwOriginX: -1960f, throwOriginY: 260f, throwOriginZ: -165f,
            throwPitchDeg: -22f, throwYawDeg: 70f,
            throwType: "STAND",
            teammates: mates);

        Assert.False(eval.Approved);
        Assert.Contains(2, eval.PotentiallyExposedAllySlots);
    }

    [Fact]
    public void FlashSafety_ApprovesOccludedAlly_OnlyWhenFlightPathIsVerifiedClearAndWallSeparatesAlly()
    {
        int calls = 0;
        var policy = new FlashSafetyPolicy
        {
            TryCheckReliableWallOcclusion = (ax, ay, az, bx, by, bz) =>
            {
                calls++;
                // Os 3 segmentos da trajetória parabólica estão livres (false); a 4a chamada (ally -> pop) confirma parede sólida (true).
                return calls >= 4;
            }
        };

        var mates = new[]
        {
            new FlashAllyStateSnapshot(2, "Ally2", CsTeam.CounterTerrorist, -1840f, 520f, -165f, 0f, 0f, 0f, 70f, 0f, false, true)
        };
        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.CounterTerrorist,
            hasValidGeometricTarget: true,
            throwOriginX: -1960f, throwOriginY: 260f, throwOriginZ: -165f,
            throwPitchDeg: -22f, throwYawDeg: 70f,
            throwType: "STAND",
            teammates: mates);

        Assert.True(eval.Approved);
        Assert.Empty(eval.PotentiallyExposedAllySlots);
        Assert.True(calls >= 4);
    }

    [Fact]
    public void FlashSafety_BlocksContextualSelfBounce_WhenEarlyFlightHitsWallEvenWithoutOtherAllies()
    {
        int calls = 0;
        var policy = new FlashSafetyPolicy
        {
            TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => ++calls == 1
        };
        var onlyThrower = new[]
        {
            new FlashAllyStateSnapshot(1, "Thrower1", CsTeam.CounterTerrorist, -1835f, 313f, -161f, 0f, 0f, 0f, 87f, -19f, false, true)
        };
        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.CounterTerrorist,
            hasValidGeometricTarget: true,
            throwOriginX: -1835f, throwOriginY: 313f, throwOriginZ: -161f,
            throwPitchDeg: -19.2f, throwYawDeg: 87.1f,
            throwType: "STAND",
            teammates: onlyThrower,
            isPreValidatedLineup: false);

        Assert.False(eval.Approved);
        Assert.Contains(1, eval.PotentiallyExposedAllySlots);
    }
}
