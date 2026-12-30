using BotControllerApi;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class DeterministicUtilityThrowTests
{
    internal sealed class FakeBotControllerApi : IBotControllerApi
    {
        public int AbiVersion => 22;
        public Dictionary<int, int> ActiveWeaponDefBySlot { get; } = new() { [1] = 7 };
        public HashSet<int> ReplayingSlots { get; } = new();
        public List<string> CallLog { get; } = new();
        public ReplayTick[]? LastLoadedTicks { get; private set; }
        public SubtickMove[]? LastLoadedSubticks { get; private set; }
        public ReplayCommandFrame[]? LastLoadedCommands { get; private set; }
        public long NextHandle { get; private set; } = 100;
        public int CancelMovementCalls { get; private set; }
        public int SetReplayPawnCalls { get; private set; }
        public int LoadReplayCalls { get; private set; }
        public int StartReplayCalls { get; private set; }
        public int StopReplayCalls { get; private set; }
        public bool ForceSetReplayPawnFail { get; set; }
        public bool ForceLoadReplayFail { get; set; }
        public bool ForceStartReplayFail { get; set; }

        public bool Lock(int slot, LockKind kind) => true;
        public bool Lock(int slot, LockTarget target) => true;
        public bool Unlock(int slot, LockKind kind) => true;
        public bool UnlockAll(LockKind kind) => true;
        public bool IsLocked(int slot, LockKind kind) => false;
        public LockTarget GetWeaponLock(int slot) => LockTarget.None;
        public bool StartRecord(int slot) => true;
        public bool StopRecord(int slot) => true;
        public int RecordedTickCount(int slot) => 0;
        public (ReplayTick[] ticks, SubtickMove[] subs) GetRecordedMotion(int slot) => (Array.Empty<ReplayTick>(), Array.Empty<SubtickMove>());
        public (ReplayTick[] ticks, SubtickMove[] subs, ReplayCommandFrame[] commands) GetRecordedMotionExtended(int slot)
            => (Array.Empty<ReplayTick>(), Array.Empty<SubtickMove>(), Array.Empty<ReplayCommandFrame>());

        public bool LoadReplay(int slot, ReplayTick[] ticks, SubtickMove[] subs, ReplayCommandFrame[] commands)
        {
            LoadReplayCalls++;
            CallLog.Add($"LoadReplay({slot},{ticks.Length},{subs.Length})");
            if (ForceLoadReplayFail || ticks.Length == 0 || ticks.Length != commands.Length) return false;
            long sumSub = 0;
            foreach (var t in ticks)
            {
                if (t.NumSubtick > 36) return false;
                sumSub += t.NumSubtick;
            }
            if (sumSub != subs.Length) return false;
            LastLoadedTicks = ticks;
            LastLoadedSubticks = subs;
            LastLoadedCommands = commands;
            return true;
        }

        public bool TransferRecordingToReplay(int srcSlot, int dstSlot) => true;
        public bool SetReplayPawn(int slot, nint pawn)
        {
            SetReplayPawnCalls++;
            CallLog.Add($"SetReplayPawn({slot})");
            return !ForceSetReplayPawnFail && pawn != nint.Zero;
        }

        public bool StartReplay(int slot, bool loop = false)
        {
            StartReplayCalls++;
            CallLog.Add($"StartReplay({slot})");
            if (ForceStartReplayFail) return false;
            ReplayingSlots.Add(slot);
            return true;
        }

        public bool StopReplay(int slot)
        {
            StopReplayCalls++;
            CallLog.Add($"StopReplay({slot})");
            ReplayingSlots.Remove(slot);
            return true;
        }

        public int ReplayCursor(int slot) => ReplayingSlots.Contains(slot) ? 0 : -1;
        public int ReplayTotal(int slot) => LastLoadedTicks?.Length ?? 0;
        public bool IsReplaying(int slot) => ReplayingSlots.Contains(slot);
        public bool TryGetReplayTick(int slot, out ReplayTick tick) { tick = default; return false; }
        public bool SwitchBotWeapon(int slot, int defIndex) { ActiveWeaponDefBySlot[slot] = defIndex; return true; }
        public int BotActiveWeaponDef(int slot) => ActiveWeaponDefBySlot.TryGetValue(slot, out int d) ? d : -1;
        public long InjectUsercmd(int slot, ulong buttonMask, int durationMs = 0) => ++NextHandle;
        public bool CancelUsercmdInjection(int slot, long injectionId) => true;
        public long StartUsercmdMovement(int slot, float forwardMove, float leftMove) => ++NextHandle;
        public bool UpdateUsercmdMovement(int slot, long movementId, float forwardMove, float leftMove) => true;
        public bool CancelUsercmdMovement(int slot, long movementId) { CancelMovementCalls++; CallLog.Add($"CancelMovement({slot})"); return true; }
        public bool SuppressUsercmd(int slot, ulong buttonMask, int durationMs) => true;
        public long StartUsercmdSuppression(int slot, ulong buttonMask) => ++NextHandle;
        public bool CancelUsercmdSuppression(int slot, long suppressionId) => true;
        public bool GetBotProfile(int slot, out BotProfileData profile) { profile = default; return false; }
        public bool SetBuyPlan(int slot, string aliases) => true;
        public bool SetBuySkip(int slot) => true;
        public bool ClearBuyPlan(int slot) => true;
        public bool ClearAllBuyPlans() => true;
        public int BuyPlanItemCount(int slot) => -1;
        public bool CanSendVoice() => false;
        public int GetVoiceStatus() => -1;
        public int SendVoiceFrame(int recipientSlot, int senderClient, ulong senderXuid, byte[] audio, int audioBytes, int sampleRate, float voiceLevel, int sequenceBytes, int sectionNumber, int uncompressedSampleOffset, uint numPackets, uint[] packetOffsets, int packetOffsetCount, int tick, int audibleMask) => -1;
    }

    private sealed class FakeThrowRuntimeAdapter : IThrowCoordinatorRuntimeAdapter
    {
        public bool BotAlive { get; set; } = true;
        public bool EnemyVisible { get; set; }
        public bool HasUtility { get; set; } = true;
        public bool WeaponReady { get; set; }
        public int CurrentServerTick { get; set; } = 1000;
        public float CurrentServerTime { get; set; } = 25.0f;
        public int RestoreWeaponCalls { get; private set; }
        public int ClearArbitrationCalls { get; private set; }

        public PawnPhysicalSnapshot PhysicalSnapshot { get; set; } = new(
            OriginX: 320.0f, OriginY: -1590.0f, OriginZ: -168.0f,
            VelX: 0.0f, VelY: 0.0f, VelZ: 0.0f,
            Pitch: 0.0f, Yaw: 90.0f,
            EntityFlags: SyntheticGrenadeReplayBuilder.FlOnGround,
            MoveType: SyntheticGrenadeReplayBuilder.MoveTypeWalk,
            ActualMoveType: SyntheticGrenadeReplayBuilder.MoveTypeWalk,
            DuckAmount: 0.0f, DuckSpeed: 8.0f,
            Ducked: 0, Ducking: 0, DesiresDuck: 0,
            LadderNormalX: 0.0f, LadderNormalY: 0.0f, LadderNormalZ: 0.0f);

        public MovementArbitrator? ArbitratorToClear { get; set; }

        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        {
            botName = $"Bot_{slot}";
            isEnemyVisible = EnemyVisible;
            pawnHandle = BotAlive ? new nint(0x123456) : nint.Zero;
            return BotAlive;
        }

        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        {
            snapshot = PhysicalSnapshot;
            return BotAlive;
        }

        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => HasUtility;

        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        {
            activeDefIndex = WeaponReady ? expectedDefIndex : 7;
            deployReady = WeaponReady;
            return true;
        }

        public void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw)
        {
            PhysicalSnapshot = PhysicalSnapshot with { OriginX = origin.X, OriginY = origin.Y, OriginZ = origin.Z, Pitch = pitch, Yaw = yaw };
        }

        public void RestoreBestFirearm(int slot) => RestoreWeaponCalls++;

        public void ClearMovementArbitration(int slot, IBotControllerApi api)
        {
            ClearArbitrationCalls++;
            ArbitratorToClear?.ClearBotState(slot, api);
        }
    }

    private static PawnPhysicalSnapshot CreateGroundedStationarySnap(float x = 320f, float y = -1590f, float z = -168f) =>
        new(x, y, z, 0f, 0f, 0f, 0f, 90f,
            SyntheticGrenadeReplayBuilder.FlOnGround,
            SyntheticGrenadeReplayBuilder.MoveTypeWalk,
            SyntheticGrenadeReplayBuilder.MoveTypeWalk,
            0f, 8f, 0, 0, 0, 0f, 0f, 0f);

    [Fact]
    public void SyntheticReplayBuilder_SatisfiesBotControllerAbiAndSubtickPressReleaseInvariants()
    {
        var snap = CreateGroundedStationarySnap();
        var data = SyntheticGrenadeReplayBuilder.Build(
            in snap,
            weaponDefIndex: 45, // Smoke
            throwPitch: -28.0f,
            throwYaw: 195.0f, // > 180 para testar normalização [-180, 180)
            throwType: "STAND",
            alreadyEquippedAndReady: false);

        Assert.Equal(data.Ticks.Length, data.Commands.Length);
        Assert.Equal(74 + 24 + 1 + 22, data.Ticks.Length);

        long totalSubticks = 0;
        foreach (var t in data.Ticks)
        {
            Assert.True(t.NumSubtick <= 36);
            Assert.Equal(45, t.WeaponDefIndex);
            Assert.Equal(SyntheticGrenadeReplayBuilder.MoveTypeWalk, t.Pre.MoveType);
            Assert.Equal(SyntheticGrenadeReplayBuilder.MoveTypeWalk, t.Post.MoveType);
            Assert.Equal(SyntheticGrenadeReplayBuilder.FlOnGround, t.Pre.EntityFlags & SyntheticGrenadeReplayBuilder.FlOnGround);
            Assert.Equal(-165.0f, t.Pre.Yaw, 2);
            Assert.Equal(-28.0f, t.Pre.Pitch, 2);
            totalSubticks += t.NumSubtick;
        }
        Assert.Equal(data.Subticks.Length, totalSubticks);

        // Tick 0 NÃO define kCommandFieldWeaponSelect (1<<6) para disparar ReplayWeaponSelectForDef
        Assert.Equal(0u, data.Commands[0].Fields & (1u << 6));

        // Borda exata de press e release de IN_ATTACK + SubtickMove correspondente
        int pressTick = data.DeployTicks;
        int releaseTick = data.DeployTicks + data.HoldTicks;
        Assert.Equal(1UL, data.Commands[pressTick].Buttons & 1UL);
        Assert.Equal(1UL, data.Commands[pressTick].Buttons1 & 1UL);
        Assert.Equal(0UL, data.Commands[releaseTick].Buttons & 1UL);
        Assert.Equal(1UL, data.Commands[releaseTick].Buttons2 & 1UL);

        Assert.Equal(2, data.Subticks.Length);
        Assert.Equal(1u, data.Subticks[0].Button);
        Assert.Equal(1.0f, data.Subticks[0].Pressed);
        Assert.Equal(1u, data.Subticks[1].Button);
        Assert.Equal(0.0f, data.Subticks[1].Pressed);
    }

    [Fact]
    public void SyntheticReplayBuilder_RejectsIneligiblePhysicalStates_WithoutSynthesizingFlags()
    {
        // No ar (Flags = 0)
        var air = CreateGroundedStationarySnap() with { EntityFlags = 0u };
        Assert.False(SyntheticGrenadeReplayBuilder.ValidatePhysicalEligibilityForReplay(air, "STAND", out string rAir));
        Assert.Equal("NotOnGround", rAir);

        // Escada (MoveType = 8)
        var ladder = CreateGroundedStationarySnap() with { MoveType = 8, ActualMoveType = 8 };
        Assert.False(SyntheticGrenadeReplayBuilder.ValidatePhysicalEligibilityForReplay(ladder, "STAND", out string rLad));
        Assert.StartsWith("UnsupportedMoveType", rLad);

        // Em movimento horizontal > 15 u/s
        var moving = CreateGroundedStationarySnap() with { VelX = 120f, VelY = 0f };
        Assert.False(SyntheticGrenadeReplayBuilder.ValidatePhysicalEligibilityForReplay(moving, "STAND", out string rMov));
        Assert.StartsWith("PawnMoving", rMov);

        // Agachado inesperado num lineup STAND
        var ducked = CreateGroundedStationarySnap() with { Ducked = 1, DuckAmount = 1.0f };
        Assert.False(SyntheticGrenadeReplayBuilder.ValidatePhysicalEligibilityForReplay(ducked, "STAND", out string rDuck));
        Assert.StartsWith("UnexpectedDuckState", rDuck);

        // Legítimo estacionário em chão firme
        Assert.True(SyntheticGrenadeReplayBuilder.ValidatePhysicalEligibilityForReplay(CreateGroundedStationarySnap(), "STAND", out _));
    }

    [Fact]
    public void Coordinator_HappyPath_RequiresEventGrenadeThrown_AndRestoresAuthorityCleanly()
    {
        var api = new FakeBotControllerApi();
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(1);
        var runtime = new FakeThrowRuntimeAdapter();
        var coord = new DeterministicUtilityThrowCoordinator(() => api, tracker, runtime);

        var res = tracker.TryClaimReservation(1, CsTeam.Terrorist, "smoke", "escada_a", 25.0f);
        Assert.NotNull(res);

        bool started = coord.TryStartThrow(
            slot: 1, weaponDefIndex: 45, throwPitch: -28f, throwYaw: 170f, throwType: "STAND",
            reservationId: res!.ReservationId, lineupId: "tr_a_stairs",
            allowCalibrationOriginOverride: false, overrideOrigin: null, out string failReason);

        Assert.True(started, failReason);
        Assert.True(coord.IsSlotActive(1));
        Assert.True(api.IsReplaying(1));
        Assert.Equal(1, runtime.ClearArbitrationCalls);
        Assert.Equal(0, runtime.RestoreWeaponCalls);

        // Avança 0.5s: ainda não houve EventGrenadeThrown -> continua ativo, NÃO conclui antecipadamente
        runtime.CurrentServerTime = 25.5f;
        coord.OnTick(25.5f);
        Assert.True(coord.IsSlotActive(1));
        Assert.Equal(0, coord.ExportAuditSnapshot().TotalConfirmedByEventGrenadeThrown);

        // Evento real do motor chega
        runtime.CurrentServerTime = 26.4f;
        bool handled = coord.OnGrenadeThrown(1, "smokegrenade", 26.4f);
        Assert.True(handled);
        Assert.False(coord.IsSlotActive(1));
        Assert.False(api.IsReplaying(1));
        Assert.Equal(1, api.StopReplayCalls);
        Assert.Equal(1, runtime.RestoreWeaponCalls);

        var snap = coord.ExportAuditSnapshot();
        Assert.Equal(1, snap.TotalConfirmedByEventGrenadeThrown);
        Assert.Equal(0, snap.StuckReplayDetectedCount);
        Assert.Equal(0, snap.PhysicalInconsistencyCount);
        Assert.Equal(0.0f, snap.MaxOriginDriftUnits);
    }

    [Fact]
    public void Coordinator_RejectsUnprimedCache_AndCancelsOnEnemyDamageTimeoutAndRoundEnd()
    {
        var api = new FakeBotControllerApi();
        api.ActiveWeaponDefBySlot[1] = -1; // Cache g_slotToWs[1] não aquecido
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(1);
        var runtime = new FakeThrowRuntimeAdapter();
        var coord = new DeterministicUtilityThrowCoordinator(() => api, tracker, runtime);

        var res1 = tracker.TryClaimReservation(1, CsTeam.CounterTerrorist, "flashbang", "caverna", 10f)!;
        bool startedBad = coord.TryStartThrow(1, 43, -14f, -29f, "STAND", res1.ReservationId, "ct_flash", false, null, out string rej);
        Assert.False(startedBad);
        Assert.StartsWith("WEAPON_NOT_READY:", rej);
        Assert.Contains("WeaponCacheUnprimed", rej);
        tracker.CancelReservation(res1.ReservationId, rej);

        // Agora com cache pronto: testa cancelamento por dano, inimigo visível e timeout
        api.ActiveWeaponDefBySlot[1] = 7;

        var res2 = tracker.TryClaimReservation(1, CsTeam.CounterTerrorist, "flashbang", "caverna", 12f)!;
        Assert.True(coord.TryStartThrow(1, 43, -14f, -29f, "STAND", res2.ReservationId, "ct_flash", false, null, out _));
        runtime.EnemyVisible = true;
        runtime.CurrentServerTime = 12.2f;
        coord.OnTick(12.2f);
        Assert.False(coord.IsSlotActive(1));
        Assert.False(api.IsReplaying(1));
        Assert.Equal(1, runtime.RestoreWeaponCalls);

        runtime.EnemyVisible = false;
        var res3 = tracker.TryClaimReservation(1, CsTeam.CounterTerrorist, "flashbang", "caverna", 15f)!;
        runtime.CurrentServerTime = 15.0f;
        Assert.True(coord.TryStartThrow(1, 43, -14f, -29f, "STAND", res3.ReservationId, "ct_flash", false, null, out _));
        Assert.True(coord.CancelThrowForSlot(1, "PlayerHurtDuringThrow", restoreWeapon: true));
        Assert.False(coord.IsSlotActive(1));
        Assert.False(api.IsReplaying(1));

        var res4 = tracker.TryClaimReservation(1, CsTeam.CounterTerrorist, "flashbang", "caverna", 18f)!;
        runtime.CurrentServerTime = 18.0f;
        Assert.True(coord.TryStartThrow(1, 43, -14f, -29f, "STAND", res4.ReservationId, "ct_flash", false, null, out _));
        runtime.CurrentServerTime = 20.6f; // >= 2.4s timeout
        coord.OnTick(20.6f);
        Assert.False(coord.IsSlotActive(1));
        Assert.False(api.IsReplaying(1));

        var snap = coord.ExportAuditSnapshot();
        Assert.Equal(1, snap.TotalRejectedPrecondition);
        Assert.Equal(1, snap.TotalCancelledByEnemyVisible);
        Assert.Equal(1, snap.TotalCancelledByDamage);
        Assert.Equal(1, snap.TotalCancelledByTimeout);
        Assert.Equal(0, snap.TotalConfirmedByEventGrenadeThrown);
    }

    [Fact]
    public void MovementArbitrator_SkipsUtilityThrowActiveSlot_KeepingMlMoveResidualZero()
    {
        var api = new FakeBotControllerApi();
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(1);
        var arb = new MovementArbitrator();
        var runtime = new FakeThrowRuntimeAdapter { ArbitratorToClear = arb };
        var coord = new DeterministicUtilityThrowCoordinator(() => api, tracker, runtime);
        arb.IsUtilityThrowActiveSlot = coord.IsSlotActive;

        // Tick 100: MicroMove publica normalmente quando não está arremessando
        arb.BeginTick(100, 10.0f, 1);
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 1, GameTick = 100, CurrentTime = 10.0f, ExpiresAtTime = 10.5f,
            Source = MovementIntentSource.MicroMove, Kind = MovementCommandKind.UsercmdVector, Reason = "MM"
        });
        var d1 = arb.CollectAndResolveIntents(1, 100, 10.0f);
        Assert.NotNull(d1);
        arb.ApplyWinningIntent(d1!, null, api);
        arb.EndTick();

        // Inicia arremesso no slot 1 -> ClearBotState deve ocorrer
        var res = tracker.TryClaimReservation(1, CsTeam.Terrorist, "smoke", "escada_a", 10.1f)!;
        runtime.CurrentServerTime = 10.1f;
        Assert.True(coord.TryStartThrow(1, 45, -28f, 170f, "STAND", res.ReservationId, "tr_a_stairs", false, null, out _));

        // Tick 101: MicroMove publica durante throw -> Arbitrator suspende slot sem sujar identidade matemática
        arb.BeginTick(101, 10.116f, 1);
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 1, GameTick = 101, CurrentTime = 10.116f, ExpiresAtTime = 10.5f,
            Source = MovementIntentSource.MicroMove, Kind = MovementCommandKind.UsercmdVector, Reason = "MM_DuringThrow"
        });
        var d2 = arb.CollectAndResolveIntents(1, 101, 10.116f);
        Assert.Null(d2);
        arb.EndTick();

        Assert.Equal(1, arb.UtilityThrowSkippedTicks);
        var snap = arb.GetAuditSnapshot();
        long pub = snap.PublishedBySource.GetValueOrDefault("MicroMove", 0);
        long dw = snap.DirectWinsBySource.GetValueOrDefault("MicroMove", 0);
        long sup = snap.SuppressedPairs.Where(k => k.Key.StartsWith("MicroMove_suppressed_by_", StringComparison.Ordinal)).Sum(k => k.Value);
        long hyst = snap.HysteresisReappliedBySource.GetValueOrDefault("MicroMove", 0);
        long app = snap.AppliedBySource.GetValueOrDefault("MicroMove", 0);
        Assert.Equal(pub, dw + sup);
        Assert.Equal(app, dw + hyst);
    }

    [Fact]
    public void FlashbangDetonateFollowedByDelayedPlayerBlind_MustInvalidateAllySafe()
    {
        var target = UtilityLineupTacticalEvaluator.MirageTargets["caverna"];
        // Flash explode no ar acima da entrada da caverna
        var atDetonate = UtilityLineupTacticalEvaluator.EvaluateTacticalEffect(
            "flashbang",
            x: -100f, y: -1650f, z: 220f,
            err2D: 40f, dz: 388f, distThrower2D: 420f,
            target: target,
            alliesBlindedCount: 0,
            maxAllyBlindDuration: 0f);
        Assert.True(atDetonate.Verified);

        // 1 tick depois: EventPlayerBlind chega com aliado cego por 3.45s (>= 0.75s)
        var afterBlind = UtilityLineupTacticalEvaluator.EvaluateTacticalEffect(
            "flashbang",
            x: -100f, y: -1650f, z: 220f,
            err2D: 40f, dz: 388f, distThrower2D: 420f,
            target: target,
            alliesBlindedCount: 1,
            maxAllyBlindDuration: 3.45f);
        Assert.False(afterBlind.Verified);
        Assert.Contains("allySafe=False", afterBlind.Detail);
        Assert.Contains("alliesBlinded=1", afterBlind.Detail);
        Assert.Contains("maxAllyBlind=3.45s", afterBlind.Detail);
    }

    [Fact]
    public void RejectionTaxonomy_ClassifiesAllNineCategoriesAndExportsCounts()
    {
        Assert.Equal(UtilityThrowRejectionReason.MOVING_TOO_FAST, DeterministicUtilityThrowCoordinator.ClassifyRejection("PhysicalIneligible:PawnMoving(speed2D=120.5)"));
        Assert.Equal(UtilityThrowRejectionReason.OUTSIDE_LINEUP_ORIGIN, DeterministicUtilityThrowCoordinator.ClassifyRejection("NavigationTimeout(dist2D=240u)"));
        Assert.Equal(UtilityThrowRejectionReason.WEAPON_NOT_READY, DeterministicUtilityThrowCoordinator.ClassifyRejection("WeaponCacheUnprimed(BotActiveWeaponDef=-1)"));
        Assert.Equal(UtilityThrowRejectionReason.INVENTORY_MISSING, DeterministicUtilityThrowCoordinator.ClassifyRejection("UtilityMissingFromInventory"));
        Assert.Equal(UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, DeterministicUtilityThrowCoordinator.ClassifyRejection("PhysicalIneligible:NotOnGround"));
        Assert.Equal(UtilityThrowRejectionReason.COMBAT_INTERRUPTION, DeterministicUtilityThrowCoordinator.ClassifyRejection("EnemyVisibleBeforeThrow"));
        Assert.Equal(UtilityThrowRejectionReason.OBJECTIVE_LOCK, DeterministicUtilityThrowCoordinator.ClassifyRejection("ObjectiveLock:PositioningV4Lease"));
        Assert.Equal(UtilityThrowRejectionReason.REPLAY_PRECONDITION, DeterministicUtilityThrowCoordinator.ClassifyRejection("StartReplayFailed"));
        Assert.Equal(UtilityThrowRejectionReason.OTHER, DeterministicUtilityThrowCoordinator.ClassifyRejection("SomethingUnexpected"));

        var api = new FakeBotControllerApi();
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(1);
        var runtime = new FakeThrowRuntimeAdapter
        {
            PhysicalSnapshot = CreateGroundedStationarySnap() with { VelX = 140f }
        };
        var coord = new DeterministicUtilityThrowCoordinator(() => api, tracker, runtime);

        var res = tracker.TryClaimReservation(1, CsTeam.Terrorist, "smoke", "ct_a", 10f)!;
        Assert.False(coord.TryStartThrow(1, 45, -28f, -132f, "STAND", res.ReservationId, "tr_a_ct_smoke", false, null, out string fail, "TestCaller", 14.5f));
        Assert.StartsWith("MOVING_TOO_FAST:", fail);

        coord.RecordExternalRejection(2, "Bot_2", 43, "flash_x", "", UtilityThrowRejectionReason.OBJECTIVE_LOCK, "BombObjective:Plant", "TestCaller");

        var snap = coord.ExportAuditSnapshot();
        Assert.Equal(2, snap.TotalRejectedPrecondition);
        Assert.Equal(1, snap.RejectionsByReason["MOVING_TOO_FAST"]);
        Assert.Equal(1, snap.RejectionsByReason["OBJECTIVE_LOCK"]);
        Assert.Equal(9, snap.RejectionsByReason.Count);
        Assert.Equal(2, snap.RecentRejections.Count);
    }

    private sealed class FakeUtilityTaskRuntimeAdapter : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 10f;
        public int CurrentServerTick { get; set; } = 640;
        public long CurrentRoundId { get; set; } = 1;
        public bool TeamControlled { get; set; } = true;
        public bool BotAlive { get; set; } = true;
        public bool EnemyVisible { get; set; }
        public bool HasUtility { get; set; } = true;
        public bool ObjectiveLocked { get; set; }
        public int? ActiveWeaponDef { get; set; } = 7;
        public int HoldStopPublishCount { get; private set; }
        public int NavPublishCount { get; private set; }
        public int RestorePostNavCount { get; private set; }
        public PawnPhysicalSnapshot Snap { get; set; } = CreateGroundedStationarySnap(0f, 0f, 0f);

        public bool IsTeamControlled(CsTeam team) => TeamControlled;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        {
            botName = $"Bot_{slot}";
            team = CsTeam.Terrorist;
            isEnemyVisible = EnemyVisible;
            return BotAlive;
        }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot) { snapshot = Snap; return BotAlive; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => HasUtility;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) { lockReason = ObjectiveLocked ? "ObjectiveLock:Test" : string.Empty; return ObjectiveLocked; }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => !ObjectiveLocked;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) => new(true, null, 500f, 500f, 0f, null, null, null, EngagementStance.AGGRESSIVE_POKE, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) => NavPublishCount++;
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) => HoldStopPublishCount++;
        public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = ActiveWeaponDef; return true; }
        public void RestoreBestFirearm(int slot) { ActiveWeaponDef = 7; }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) => RestorePostNavCount++;
    }

    [Fact]
    public void UtilityLineupTaskCoordinator_NavToStandSpot_Brake_Throw_Restore_AndCombatCancel()
    {
        var api = new FakeBotControllerApi();
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(1);
        var catalog = new UtilityLineupCatalog();
        var lineup = new UtilityLineupEntry
        {
            LineupId = "tr_test_smoke",
            MapName = "de_mirage",
            Side = "TR",
            UtilityKind = "smoke",
            TargetSectorId = "ct_a",
            TargetSite = "A",
            ThrowOriginX = 200f,
            ThrowOriginY = 0f,
            ThrowOriginZ = 0f,
            ThrowPitch = -28f,
            ThrowYaw = -90f,
            OriginToleranceUnits = 120f,
            ThrowType = "STAND",
            Enabled = true,
            DataNature = "REAL_VALIDATED"
        };
        catalog.LoadEntries(new[] { lineup });

        var throwRuntime = new FakeThrowRuntimeAdapter();
        var taskRuntime = new FakeUtilityTaskRuntimeAdapter
        {
            Snap = CreateGroundedStationarySnap(0f, 0f, 0f) with { VelX = 200f }
        };
        throwRuntime.PhysicalSnapshot = taskRuntime.Snap;

        var throwCoord = new DeterministicUtilityThrowCoordinator(() => api, tracker, throwRuntime);
        var taskCoord = new UtilityLineupTaskCoordinator(throwCoord, tracker, catalog, null, taskRuntime);

        Assert.True(taskCoord.TryEnqueueLineupTask(1, lineup, "UnitTest", out string taskId, out _, out _));
        Assert.Equal(UtilityTaskStage.NavigatingToStandSpot, taskCoord.GetSlotStage(1));
        Assert.Equal(1, taskRuntime.NavPublishCount);

        // Bot caminha até StandSpot ainda em movimento (200 u/s) -> deve frear antes de StartReplay!
        taskRuntime.Snap = CreateGroundedStationarySnap(190f, 5f, 0f) with { VelX = 180f };
        throwRuntime.PhysicalSnapshot = taskRuntime.Snap;
        taskCoord.OnTick(10.5f, 672, api);
        Assert.Equal(UtilityTaskStage.DeceleratingAndStabilizing, taskCoord.GetSlotStage(1));
        Assert.True(taskCoord.IsSlotBrakingOrThrowing(1));
        Assert.False(throwCoord.IsSlotActive(1));

        // Após desacelerar para <= 15 u/s: inicia Replay e transita para ExecutingReplay
        taskRuntime.Snap = CreateGroundedStationarySnap(195f, 2f, 0f) with { VelX = 5f };
        throwRuntime.PhysicalSnapshot = taskRuntime.Snap;
        taskCoord.OnTick(10.8f, 691, api);
        Assert.Equal(UtilityTaskStage.ExecutingReplay, taskCoord.GetSlotStage(1));
        Assert.True(throwCoord.IsSlotActive(1));

        // EventGrenadeThrown confirma lançamento -> RestoringAndContinuing -> Completed!
        throwCoord.OnGrenadeThrown(1, "smokegrenade", 12.0f);
        taskCoord.OnGrenadeThrown(1, "smokegrenade", 12.0f);
        tracker.RecordGrenadeReleased(1, CsTeam.Terrorist, "smokegrenade", 12.0f);
        taskCoord.OnTick(12.05f, 770, api);
        Assert.False(taskCoord.IsSlotActive(1));
        Assert.Equal(1, taskRuntime.RestorePostNavCount);

        var trace = taskCoord.GetLatestTraceForTask(taskId)!;
        Assert.True(trace.ArrivedAtStandSpot);
        Assert.True(trace.StabilizedReady);
        Assert.True(trace.ReplayStarted);
        Assert.True(trace.GrenadeThrownConfirmed);
        Assert.True(trace.AuthorityRestored);
        Assert.True(trace.WeaponRestored);
        Assert.True(trace.ContinuityResumed);

        // Agora testa cancelamento imediato por combate (EnemyVisible) no slot 2
        taskRuntime.Snap = CreateGroundedStationarySnap(0f, 0f, 0f);
        Assert.True(taskCoord.TryEnqueueLineupTask(2, lineup, "UnitTestCombat", out string task2Id, out var c2, out string d2, ignoreSectorCooldown: true), $"{c2}:{d2}");
        taskRuntime.EnemyVisible = true;
        taskCoord.OnTick(13.0f, 832, api);
        Assert.False(taskCoord.IsSlotActive(2));
        var trace2 = taskCoord.GetLatestTraceForTask(task2Id)!;
        Assert.Equal("Cancelled", trace2.FinalStage);
        Assert.Equal("COMBAT_INTERRUPTION", trace2.CancelOrRejectCategory);
    }
}
