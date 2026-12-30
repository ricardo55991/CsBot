using System.Collections.Concurrent;
using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

public enum DeterministicThrowStage
{
    Idle = 0,
    ExecutingReplay = 1,
    ThrowConfirmed = 2,
    Cancelled = 3
}

public enum UtilityThrowRejectionReason
{
    MOVING_TOO_FAST = 1,
    OUTSIDE_LINEUP_ORIGIN = 2,
    WEAPON_NOT_READY = 3,
    INVENTORY_MISSING = 4,
    PHYSICAL_STATE_INVALID = 5,
    COMBAT_INTERRUPTION = 6,
    OBJECTIVE_LOCK = 7,
    REPLAY_PRECONDITION = 8,
    OTHER = 9
}

public sealed record UtilityThrowRejectionAudit(
    int Slot,
    string BotName,
    int WeaponDefIndex,
    string? LineupId,
    string ReservationId,
    UtilityThrowRejectionReason ReasonCategory,
    string RawDetail,
    string CallerSource,
    float Timestamp,
    float? Speed2D,
    float? VelZ,
    bool? OnGround,
    byte? MoveType,
    float? DistToStandSpot2D,
    int? BotActiveWeaponDef);

public sealed record UtilityThrowAttemptAudit(
    int Slot,
    string BotName,
    int WeaponDefIndex,
    string? LineupId,
    string ReservationId,
    bool IsCalibrationMode,
    float StartedAt,
    float FinishedAt,
    float ThrowPitch,
    float ThrowYaw,
    int BotActiveWeaponDefBefore,
    float[] PreOrigin,
    float[] PostOrigin,
    float OriginDriftUnits,
    float PreSpeed2D,
    float PostSpeed2D,
    byte PreMoveType,
    byte PostMoveType,
    byte PreActualMoveType,
    byte PostActualMoveType,
    uint PreFlags,
    uint PostFlags,
    float PreDuckAmount,
    float PostDuckAmount,
    bool GrenadeThrownConfirmed,
    float ThrowLatencyMs,
    bool IsReplayingAfterStop,
    string Outcome,
    string Detail,
    bool PreOnGround = true,
    bool PostOnGround = true,
    bool PreDuckFlag = false,
    bool PostDuckFlag = false,
    string InconsistencyReason = "NONE");

public sealed record UtilityThrowAuditSnapshot(
    long TotalRequested,
    long TotalStarted,
    long TotalRejectedPrecondition,
    long TotalConfirmedByEventGrenadeThrown,
    long TotalCancelledByEnemyVisible,
    long TotalCancelledByDamage,
    long TotalCancelledByDeath,
    long TotalCancelledByRoundEnd,
    long TotalCancelledByTimeout,
    long TotalCancelledByReplayEndedWithoutThrow,
    long StuckReplayDetectedCount,
    long PhysicalInconsistencyCount,
    float MaxOriginDriftUnits,
    int ActiveSlotCount,
    IReadOnlyDictionary<string, long> RejectionsByReason,
    IReadOnlyList<UtilityThrowRejectionAudit> RecentRejections,
    IReadOnlyList<UtilityThrowAttemptAudit> RecentAttempts);

/// <summary>
/// Abstração mínima de lado do servidor para permitir testes unitários determinísticos de runtime
/// sem acoplar diretamente a entidades nativas da engine.
/// </summary>
public interface IThrowCoordinatorRuntimeAdapter
{
    bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle);
    bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot);
    bool HasUtilityDefInInventory(int slot, int weaponDefIndex);
    bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady);
    void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw);
    void RestoreBestFirearm(int slot);
    void ClearMovementArbitration(int slot, IBotControllerApi api);
    int CurrentServerTick { get; }
    float CurrentServerTime { get; }
}

internal sealed class Cs2ThrowCoordinatorRuntimeAdapter : IThrowCoordinatorRuntimeAdapter
{
    private readonly BotLocomotionDriver _driver;

    public Cs2ThrowCoordinatorRuntimeAdapter(BotLocomotionDriver driver)
    {
        _driver = driver;
    }

    public int CurrentServerTick => Server.TickCount;
    public float CurrentServerTime => Server.CurrentTime;

    public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
    {
        botName = string.Empty;
        isEnemyVisible = false;
        pawnHandle = nint.Zero;

        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return false;
        var pawn = bot.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return false;

        botName = bot.PlayerName ?? $"slot_{slot}";
        isEnemyVisible = pawn.Bot?.IsEnemyVisible ?? false;
        if (!isEnemyVisible && _driver.PerceptionService != null)
        {
            float now = 0f;
            try { now = Server.CurrentTime; } catch { }
            isEnemyVisible = _driver.PerceptionService.HasConfirmedVisualEnemyThreatPure(bot, Utilities.GetPlayers(), now);
        }
        pawnHandle = pawn.Handle;
        return pawnHandle != nint.Zero;
    }

    public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
    {
        snapshot = default;
        var bot = Utilities.GetPlayerFromSlot(slot);
        var pawn = bot?.PlayerPawn.Value;
        if (bot == null || !bot.IsValid || pawn == null || !pawn.IsValid || pawn.AbsOrigin == null) return false;

        var origin = pawn.AbsOrigin;
        var vel = pawn.AbsVelocity;
        var eye = pawn.EyeAngles;
        var ms = pawn.MovementServices as CCSPlayer_MovementServices;

        float duckAmount = 0.0f;
        float duckSpeed = 0.0f;
        byte ducked = 0;
        byte ducking = 0;
        byte desiresDuck = 0;
        float ladderX = 0.0f;
        float ladderY = 0.0f;
        float ladderZ = 0.0f;

        if (ms != null)
        {
            try
            {
                duckAmount = ms.DuckAmount;
                duckSpeed = ms.DuckSpeed;
                ducked = ms.Ducked ? (byte)1 : (byte)0;
                ducking = ms.Ducking ? (byte)1 : (byte)0;
                desiresDuck = ms.DesiresDuck ? (byte)1 : (byte)0;
                if (ms.LadderNormal != null)
                {
                    ladderX = ms.LadderNormal.X;
                    ladderY = ms.LadderNormal.Y;
                    ladderZ = ms.LadderNormal.Z;
                }
            }
            catch { }
        }

        snapshot = new PawnPhysicalSnapshot(
            OriginX: origin.X,
            OriginY: origin.Y,
            OriginZ: origin.Z,
            VelX: vel?.X ?? 0.0f,
            VelY: vel?.Y ?? 0.0f,
            VelZ: vel?.Z ?? 0.0f,
            Pitch: eye?.X ?? 0.0f,
            Yaw: eye?.Y ?? 0.0f,
            EntityFlags: pawn.Flags,
            MoveType: (byte)pawn.MoveType,
            ActualMoveType: (byte)pawn.ActualMoveType,
            DuckAmount: duckAmount,
            DuckSpeed: duckSpeed,
            Ducked: ducked,
            Ducking: ducking,
            DesiresDuck: desiresDuck,
            LadderNormalX: ladderX,
            LadderNormalY: ladderY,
            LadderNormalZ: ladderZ);
        return true;
    }

    public bool HasUtilityDefInInventory(int slot, int weaponDefIndex)
    {
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return false;
        return BotLocomotionDriver.HasUtilityDefIndexInInventory(bot, weaponDefIndex);
    }

    public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
    {
        activeDefIndex = null;
        deployReady = false;
        var bot = Utilities.GetPlayerFromSlot(slot);
        var active = bot?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value;
        if (active == null || !active.IsValid) return false;

        try
        {
            activeDefIndex = active.AttributeManager.Item.ItemDefinitionIndex;
            deployReady = UtilityLineupCatalog.IsWeaponDefMatchUtility(activeDefIndex, expectedDefIndex) &&
                          active.NextPrimaryAttackTick <= Server.TickCount;
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw)
    {
        var pawn = Utilities.GetPlayerFromSlot(slot)?.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return;
        var ang = new QAngle(pitch, yaw, 0.0f);
        var vel = new Vector(0.0f, 0.0f, 0.0f);
        CsBotManager.Telemetry.FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, origin, ang, vel, "DeterministicUtilityThrowCoordinator.PreparePreReplayTeleportIfCalibrating");
        pawn.Teleport(origin, ang, vel);
    }

    public void RestoreBestFirearm(int slot)
    {
        var bot = Utilities.GetPlayerFromSlot(slot);
        if (bot != null && bot.IsValid && bot.PawnIsAlive)
        {
            _driver.ForceEquipBestFirearm(bot, "UTILITY_THROW_COORDINATOR", authorizationChecked: true);
        }
    }

    public void ClearMovementArbitration(int slot, IBotControllerApi api)
    {
        _driver.Arbitrator.ClearBotState(slot, api);
    }
}

/// <summary>
/// Coordenador exclusivo por slot para execução determinística de arremessos de utilitária via Replay Sintético 64Hz.
/// Garante reserva única de arma/mira/movimento apenas durante a janela necessária, confirmação real por EventGrenadeThrown,
/// cancelamento seguro com StopReplay + restauração de autoridade e auditoria física completa.
/// </summary>
public sealed class DeterministicUtilityThrowCoordinator
{
    public const float MaxReplaySafetyTimeoutSeconds = 2.4f;
    public const float MaxAcceptableLiveDriftUnits = 2.0f;

    private sealed class ActiveThrowSession
    {
        public int Slot { get; init; }
        public string BotName { get; init; } = string.Empty;
        public int WeaponDefIndex { get; init; }
        public string ReservationId { get; init; } = string.Empty;
        public string? LineupId { get; init; }
        public bool IsCalibrationMode { get; init; }
        public float StartedAt { get; init; }
        public float ThrowPitch { get; init; }
        public float ThrowYaw { get; init; }
        public int BotActiveWeaponDefBefore { get; init; }
        public PawnPhysicalSnapshot PreSnapshot { get; init; }
        public DeterministicThrowStage Stage { get; set; } = DeterministicThrowStage.ExecutingReplay;
        public float MaxObservedDriftUnits { get; set; }
    }

    private readonly Func<IBotControllerApi?> _apiProvider;
    private readonly UtilityLifecycleTracker _lifecycleTracker;
    private readonly IThrowCoordinatorRuntimeAdapter _runtime;

    private readonly ConcurrentDictionary<int, ActiveThrowSession> _activeBySlot = new();
    private readonly ConcurrentQueue<UtilityThrowAttemptAudit> _recentAudits = new();
    private readonly ConcurrentQueue<UtilityThrowRejectionAudit> _recentRejections = new();
    private readonly ConcurrentDictionary<UtilityThrowRejectionReason, long> _rejectionsByReason = new();
    private readonly object _statsGate = new();

    private long _totalRequested;
    private long _totalStarted;
    private long _totalRejectedPrecondition;
    private long _totalConfirmedByEventGrenadeThrown;
    private long _totalCancelledByEnemyVisible;
    private long _totalCancelledByDamage;
    private long _totalCancelledByDeath;
    private long _totalCancelledByRoundEnd;
    private long _totalCancelledByTimeout;
    private long _totalCancelledByReplayEndedWithoutThrow;
    private long _stuckReplayDetectedCount;
    private long _physicalInconsistencyCount;
    private float _maxOriginDriftUnits;

    public DeterministicUtilityThrowCoordinator(
        Func<IBotControllerApi?> apiProvider,
        UtilityLifecycleTracker lifecycleTracker,
        IThrowCoordinatorRuntimeAdapter runtime)
    {
        _apiProvider = apiProvider;
        _lifecycleTracker = lifecycleTracker;
        _runtime = runtime;
        foreach (UtilityThrowRejectionReason reason in Enum.GetValues<UtilityThrowRejectionReason>())
        {
            _rejectionsByReason[reason] = 0;
        }
    }

    public bool IsSlotActive(int slot) => _activeBySlot.ContainsKey(slot);

    public int ActiveSlotCount => _activeBySlot.Count;

    public static UtilityThrowRejectionReason ClassifyRejection(string? rawReason)
    {
        if (string.IsNullOrWhiteSpace(rawReason)) return UtilityThrowRejectionReason.OTHER;

        if (rawReason.Contains("PawnMoving", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("MOVING_TOO_FAST", StringComparison.OrdinalIgnoreCase))
        {
            return UtilityThrowRejectionReason.MOVING_TOO_FAST;
        }

        if (rawReason.Contains("OutsideLineupOrigin", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("NavigationTimeout", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("StandSpot", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("OUTSIDE_LINEUP_ORIGIN", StringComparison.OrdinalIgnoreCase))
        {
            return UtilityThrowRejectionReason.OUTSIDE_LINEUP_ORIGIN;
        }

        if (rawReason.Contains("WeaponCacheUnprimed", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("WeaponNotReady", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("WEAPON_NOT_READY", StringComparison.OrdinalIgnoreCase))
        {
            return UtilityThrowRejectionReason.WEAPON_NOT_READY;
        }

        if (rawReason.Contains("UtilityMissingFromInventory", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("InventoryMissing", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("INVENTORY_MISSING", StringComparison.OrdinalIgnoreCase))
        {
            return UtilityThrowRejectionReason.INVENTORY_MISSING;
        }

        if (rawReason.Contains("NotOnGround", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("InvalidMoveType", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("InvalidActualMoveType", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("DuckTransition", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("PhysicalSnapshotUnavailable", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("BotInvalidOrDead", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("UnsupportedThrowType", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("PHYSICAL_STATE_INVALID", StringComparison.OrdinalIgnoreCase))
        {
            return UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID;
        }

        if (rawReason.Contains("EnemyVisible", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("Damage", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("Hurt", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("Combat", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("Died", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("COMBAT_INTERRUPTION", StringComparison.OrdinalIgnoreCase))
        {
            return UtilityThrowRejectionReason.COMBAT_INTERRUPTION;
        }

        if (rawReason.Contains("ObjectiveLock", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("V4WeaponWriterBlocked", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("OpeningCanaryLeaseBlocked", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("BombObjective", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("Plant", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("Defuse", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("OBJECTIVE_LOCK", StringComparison.OrdinalIgnoreCase))
        {
            return UtilityThrowRejectionReason.OBJECTIVE_LOCK;
        }

        if (rawReason.Contains("BotControllerApiUnavailable", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("SlotThrowAlreadyActive", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("SetReplayPawnFailed", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("LoadReplayFailed", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("StartReplayFailed", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("SlotRaceOnActivate", StringComparison.OrdinalIgnoreCase) ||
            rawReason.Contains("REPLAY_PRECONDITION", StringComparison.OrdinalIgnoreCase))
        {
            return UtilityThrowRejectionReason.REPLAY_PRECONDITION;
        }

        return UtilityThrowRejectionReason.OTHER;
    }

    public UtilityThrowRejectionReason RecordExternalRejection(
        int slot,
        string botName,
        int weaponDefIndex,
        string? lineupId,
        string reservationId,
        UtilityThrowRejectionReason reasonCategory,
        string rawDetail,
        string callerSource,
        PawnPhysicalSnapshot? snap = null,
        float? distToStandSpot2D = null,
        int? botActiveWeaponDef = null)
    {
        Interlocked.Increment(ref _totalRequested);
        Interlocked.Increment(ref _totalRejectedPrecondition);
        return RecordRejectionInternal(
            slot,
            botName,
            weaponDefIndex,
            lineupId,
            reservationId,
            reasonCategory,
            rawDetail,
            callerSource,
            snap,
            distToStandSpot2D,
            botActiveWeaponDef);
    }

    public bool TryStartThrow(
        int slot,
        int weaponDefIndex,
        float throwPitch,
        float throwYaw,
        string throwType,
        string reservationId,
        string? lineupId,
        bool allowCalibrationOriginOverride,
        Vector? overrideOrigin,
        out string failureReason,
        string callerSource = "Unknown",
        float? distToStandSpot2D = null)
    {
        Interlocked.Increment(ref _totalRequested);

        var api = _apiProvider();
        if (api == null)
        {
            return RejectPrecondition(
                slot, string.Empty, weaponDefIndex, lineupId, reservationId, callerSource,
                "BotControllerApiUnavailable", out failureReason);
        }

        if (_activeBySlot.ContainsKey(slot))
        {
            return RejectPrecondition(
                slot, string.Empty, weaponDefIndex, lineupId, reservationId, callerSource,
                "SlotThrowAlreadyActive", out failureReason);
        }

        if (!_runtime.IsBotValidAndAlive(slot, out string botName, out bool isEnemyVisible, out nint pawnHandle))
        {
            return RejectPrecondition(
                slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                "BotInvalidOrDead", out failureReason);
        }

        if (!allowCalibrationOriginOverride && isEnemyVisible)
        {
            _runtime.TryReadPhysicalSnapshot(slot, out var visSnap);
            return RejectPrecondition(
                slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                "EnemyVisibleBeforeThrow", out failureReason, visSnap, distToStandSpot2D);
        }

        if (!_runtime.HasUtilityDefInInventory(slot, weaponDefIndex))
        {
            _runtime.TryReadPhysicalSnapshot(slot, out var invSnap);
            return RejectPrecondition(
                slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                "UtilityMissingFromInventory", out failureReason, invSnap, distToStandSpot2D);
        }

        int botActiveWeaponDefBefore = -1;
        try { botActiveWeaponDefBefore = api.BotActiveWeaponDef(slot); } catch { botActiveWeaponDefBefore = -1; }
        if (botActiveWeaponDefBefore < 0)
        {
            _runtime.TryReadPhysicalSnapshot(slot, out var wpSnap);
            return RejectPrecondition(
                slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                $"WeaponCacheUnprimed(BotActiveWeaponDef={botActiveWeaponDefBefore})", out failureReason,
                wpSnap, distToStandSpot2D, botActiveWeaponDefBefore);
        }

        if (allowCalibrationOriginOverride && overrideOrigin != null)
        {
            if (!_runtime.TryReadPhysicalSnapshot(slot, out var curBeforeTp) ||
                MathF.Abs(curBeforeTp.OriginX - overrideOrigin.X) > 6.0f ||
                MathF.Abs(curBeforeTp.OriginY - overrideOrigin.Y) > 6.0f)
            {
                _runtime.PreparePreReplayTeleportIfCalibrating(slot, overrideOrigin, throwPitch, throwYaw);
            }
        }

        if (!_runtime.TryReadPhysicalSnapshot(slot, out var preSnap))
        {
            return RejectPrecondition(
                slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                "PhysicalSnapshotUnavailable", out failureReason, null, distToStandSpot2D, botActiveWeaponDefBefore);
        }

        if (!allowCalibrationOriginOverride)
        {
            if (!SyntheticGrenadeReplayBuilder.ValidatePhysicalEligibilityForReplay(preSnap, throwType, out string physReject))
            {
                return RejectPrecondition(
                    slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                    $"PhysicalIneligible:{physReject}", out failureReason,
                    preSnap, distToStandSpot2D, botActiveWeaponDefBefore);
            }
        }
        else if (overrideOrigin != null)
        {
            preSnap = preSnap with
            {
                VelX = 0.0f,
                VelY = 0.0f,
                VelZ = 0.0f,
                Pitch = SyntheticGrenadeReplayBuilder.ClampPitchDegrees(throwPitch),
                Yaw = SyntheticGrenadeReplayBuilder.NormalizeYawDegrees(throwYaw)
            };
        }

        _runtime.TryReadWeaponReadyState(slot, weaponDefIndex, out _, out bool alreadyEquippedAndReady);

        var replayData = SyntheticGrenadeReplayBuilder.Build(
            in preSnap,
            weaponDefIndex,
            throwPitch,
            throwYaw,
            throwType,
            alreadyEquippedAndReady: alreadyEquippedAndReady);

        // Limpa qualquer UsercmdMovement ativo antes de StartReplay (MotionRecorder.cpp:733 zera C++ side)
        _runtime.ClearMovementArbitration(slot, api);

        try
        {
            if (api.IsReplaying(slot))
            {
                api.StopReplay(slot);
            }
        }
        catch { }

        bool pawnSet = false;
        try { pawnSet = api.SetReplayPawn(slot, pawnHandle); } catch { pawnSet = false; }
        if (!pawnSet)
        {
            return RejectPrecondition(
                slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                "SetReplayPawnFailed", out failureReason, preSnap, distToStandSpot2D, botActiveWeaponDefBefore);
        }

        bool loaded = false;
        try { loaded = api.LoadReplay(slot, replayData.Ticks, replayData.Subticks, replayData.Commands); } catch { loaded = false; }
        if (!loaded)
        {
            return RejectPrecondition(
                slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                "LoadReplayFailed", out failureReason, preSnap, distToStandSpot2D, botActiveWeaponDefBefore);
        }

        bool started = false;
        try { started = api.StartReplay(slot, loop: false); } catch { started = false; }
        if (!started)
        {
            return RejectPrecondition(
                slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                "StartReplayFailed", out failureReason, preSnap, distToStandSpot2D, botActiveWeaponDefBefore);
        }

        var session = new ActiveThrowSession
        {
            Slot = slot,
            BotName = botName,
            WeaponDefIndex = weaponDefIndex,
            ReservationId = reservationId,
            LineupId = lineupId,
            IsCalibrationMode = allowCalibrationOriginOverride,
            StartedAt = _runtime.CurrentServerTime,
            ThrowPitch = throwPitch,
            ThrowYaw = throwYaw,
            BotActiveWeaponDefBefore = botActiveWeaponDefBefore,
            PreSnapshot = preSnap,
            Stage = DeterministicThrowStage.ExecutingReplay,
            MaxObservedDriftUnits = 0.0f
        };

        if (!_activeBySlot.TryAdd(slot, session))
        {
            try { api.StopReplay(slot); } catch { }
            return RejectPrecondition(
                slot, botName, weaponDefIndex, lineupId, reservationId, callerSource,
                "SlotRaceOnActivate", out failureReason, preSnap, distToStandSpot2D, botActiveWeaponDefBefore);
        }

        _lifecycleTracker.MarkEquipped(reservationId);
        Interlocked.Increment(ref _totalStarted);
        failureReason = string.Empty;
        return true;
    }

    public void OnTick(float now)
    {
        if (_activeBySlot.IsEmpty) return;

        var api = _apiProvider();
        foreach (var kvp in _activeBySlot.ToArray())
        {
            int slot = kvp.Key;
            var session = kvp.Value;
            if (session.Stage != DeterministicThrowStage.ExecutingReplay) continue;

            if (!_runtime.IsBotValidAndAlive(slot, out _, out bool enemyVisible, out _))
            {
                Interlocked.Increment(ref _totalCancelledByDeath);
                CompleteAndRelease(session, confirmed: false, outcome: "CancelledByDeath", detail: "BotInvalidOrDead", now, restoreWeapon: false);
                continue;
            }

            if (!session.IsCalibrationMode && enemyVisible)
            {
                Interlocked.Increment(ref _totalCancelledByEnemyVisible);
                CompleteAndRelease(session, confirmed: false, outcome: "CancelledByEnemyVisible", detail: "EnemySpottedDuringThrow", now, restoreWeapon: true);
                continue;
            }

            if (_runtime.TryReadPhysicalSnapshot(slot, out var curSnap))
            {
                float dx = curSnap.OriginX - session.PreSnapshot.OriginX;
                float dy = curSnap.OriginY - session.PreSnapshot.OriginY;
                float dz = curSnap.OriginZ - session.PreSnapshot.OriginZ;
                float drift = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
                if (drift > session.MaxObservedDriftUnits)
                {
                    session.MaxObservedDriftUnits = drift;
                }
            }

            float elapsed = now - session.StartedAt;
            if (elapsed >= MaxReplaySafetyTimeoutSeconds)
            {
                Interlocked.Increment(ref _totalCancelledByTimeout);
                CompleteAndRelease(session, confirmed: false, outcome: "CancelledByTimeout", detail: $"Elapsed={elapsed:F2}s", now, restoreWeapon: true);
                continue;
            }

            // Se o buffer terminou naturalmente antes do EventGrenadeThrown (com margem de 80ms para evento atrasado)
            if (api != null)
            {
                bool replaying = false;
                try { replaying = api.IsReplaying(slot); } catch { replaying = false; }
                if (!replaying && elapsed >= 0.25f)
                {
                    Interlocked.Increment(ref _totalCancelledByReplayEndedWithoutThrow);
                    CompleteAndRelease(session, confirmed: false, outcome: "ReplayEndedWithoutEventGrenadeThrown", detail: $"Elapsed={elapsed:F2}s", now, restoreWeapon: true);
                }
            }
        }
    }

    public bool OnGrenadeThrown(int slot, string weaponName, float now)
    {
        if (!_activeBySlot.TryGetValue(slot, out var session)) return false;
        if (session.Stage != DeterministicThrowStage.ExecutingReplay) return false;

        session.Stage = DeterministicThrowStage.ThrowConfirmed;
        Interlocked.Increment(ref _totalConfirmedByEventGrenadeThrown);
        CompleteAndRelease(session, confirmed: true, outcome: "ThrowConfirmed", detail: weaponName ?? string.Empty, now, restoreWeapon: !session.IsCalibrationMode);
        return true;
    }

    public bool CancelThrowForSlot(int slot, string reason, bool restoreWeapon = true)
    {
        if (!_activeBySlot.TryGetValue(slot, out var session)) return false;

        if (reason.Contains("Hurt", StringComparison.OrdinalIgnoreCase) || reason.Contains("Damage", StringComparison.OrdinalIgnoreCase))
            Interlocked.Increment(ref _totalCancelledByDamage);
        else if (reason.Contains("Death", StringComparison.OrdinalIgnoreCase) || reason.Contains("Died", StringComparison.OrdinalIgnoreCase))
            Interlocked.Increment(ref _totalCancelledByDeath);
        else if (reason.Contains("Round", StringComparison.OrdinalIgnoreCase))
            Interlocked.Increment(ref _totalCancelledByRoundEnd);

        CompleteAndRelease(session, confirmed: false, outcome: reason, detail: reason, _runtime.CurrentServerTime, restoreWeapon: restoreWeapon);
        return true;
    }

    public void CancelAll(string reason)
    {
        if (!_activeBySlot.IsEmpty)
        {
            foreach (int slot in _activeBySlot.Keys.ToArray())
            {
                CancelThrowForSlot(slot, reason, restoreWeapon: false);
            }
        }

        // Defesa adicional contra qualquer replay órfão na camada nativa
        var api = _apiProvider();
        if (api != null)
        {
            for (int s = 0; s < 64; s++)
            {
                try
                {
                    if (api.IsReplaying(s))
                    {
                        api.StopReplay(s);
                        Interlocked.Increment(ref _stuckReplayDetectedCount);
                    }
                }
                catch { }
            }
        }
    }

    public UtilityThrowAuditSnapshot ExportAuditSnapshot()
    {
        lock (_statsGate)
        {
            var reasonCounts = Enum.GetValues<UtilityThrowRejectionReason>()
                .ToDictionary(
                    r => r.ToString(),
                    r => _rejectionsByReason.TryGetValue(r, out long c) ? c : 0L,
                    StringComparer.Ordinal);

            return new UtilityThrowAuditSnapshot(
                TotalRequested: Interlocked.Read(ref _totalRequested),
                TotalStarted: Interlocked.Read(ref _totalStarted),
                TotalRejectedPrecondition: Interlocked.Read(ref _totalRejectedPrecondition),
                TotalConfirmedByEventGrenadeThrown: Interlocked.Read(ref _totalConfirmedByEventGrenadeThrown),
                TotalCancelledByEnemyVisible: Interlocked.Read(ref _totalCancelledByEnemyVisible),
                TotalCancelledByDamage: Interlocked.Read(ref _totalCancelledByDamage),
                TotalCancelledByDeath: Interlocked.Read(ref _totalCancelledByDeath),
                TotalCancelledByRoundEnd: Interlocked.Read(ref _totalCancelledByRoundEnd),
                TotalCancelledByTimeout: Interlocked.Read(ref _totalCancelledByTimeout),
                TotalCancelledByReplayEndedWithoutThrow: Interlocked.Read(ref _totalCancelledByReplayEndedWithoutThrow),
                StuckReplayDetectedCount: Interlocked.Read(ref _stuckReplayDetectedCount),
                PhysicalInconsistencyCount: Interlocked.Read(ref _physicalInconsistencyCount),
                MaxOriginDriftUnits: _maxOriginDriftUnits,
                ActiveSlotCount: _activeBySlot.Count,
                RejectionsByReason: reasonCounts,
                RecentRejections: _recentRejections.ToArray(),
                RecentAttempts: _recentAudits.ToArray());
        }
    }

    private void CompleteAndRelease(
        ActiveThrowSession session,
        bool confirmed,
        string outcome,
        string detail,
        float now,
        bool restoreWeapon)
    {
        if (!_activeBySlot.TryRemove(session.Slot, out _)) return;

        session.Stage = confirmed ? DeterministicThrowStage.ThrowConfirmed : DeterministicThrowStage.Cancelled;
        var api = _apiProvider();

        if (api != null)
        {
            try
            {
                if (api.IsReplaying(session.Slot))
                {
                    api.StopReplay(session.Slot);
                }
            }
            catch { }
        }

        if (!confirmed && !string.IsNullOrEmpty(session.ReservationId))
        {
            _lifecycleTracker.CancelReservation(session.ReservationId, outcome);
        }

        if (restoreWeapon)
        {
            _runtime.RestoreBestFirearm(session.Slot);
        }

        bool isReplayingAfterStop = false;
        if (api != null)
        {
            try
            {
                isReplayingAfterStop = api.IsReplaying(session.Slot);
                if (isReplayingAfterStop)
                {
                    Interlocked.Increment(ref _stuckReplayDetectedCount);
                    api.StopReplay(session.Slot);
                    isReplayingAfterStop = api.IsReplaying(session.Slot);
                }
            }
            catch { }
        }

        PawnPhysicalSnapshot postSnap = session.PreSnapshot;
        bool gotPost = _runtime.TryReadPhysicalSnapshot(session.Slot, out postSnap);

        float postSpeed2D = gotPost ? MathF.Sqrt(postSnap.VelX * postSnap.VelX + postSnap.VelY * postSnap.VelY) : 0.0f;
        float preSpeed2D = MathF.Sqrt(session.PreSnapshot.VelX * session.PreSnapshot.VelX + session.PreSnapshot.VelY * session.PreSnapshot.VelY);
        float dx = gotPost ? (postSnap.OriginX - session.PreSnapshot.OriginX) : 0.0f;
        float dy = gotPost ? (postSnap.OriginY - session.PreSnapshot.OriginY) : 0.0f;
        float dz = gotPost ? (postSnap.OriginZ - session.PreSnapshot.OriginZ) : 0.0f;
        float endDrift = MathF.Sqrt(dx * dx + dy * dy + dz * dz);
        float drift = MathF.Max(session.MaxObservedDriftUnits, endDrift);

        // Valida consistência física apenas quando vivo e em partida real (ou calibração normal sem morte)
        string inconsistencyReason = "NONE";
        if (!session.IsCalibrationMode && gotPost && outcome != "CancelledByDeath" && outcome != "CancelledByRoundEnd")
        {
            bool driftBad = drift > MaxAcceptableLiveDriftUnits;
            bool moveTypeChanged = postSnap.MoveType != session.PreSnapshot.MoveType ||
                                   postSnap.ActualMoveType != session.PreSnapshot.ActualMoveType;
            bool flagsChanged = (postSnap.EntityFlags & 1u) != (session.PreSnapshot.EntityFlags & 1u);
            if (driftBad || moveTypeChanged || flagsChanged || isReplayingAfterStop)
            {
                var reasons = new List<string>(4);
                if (driftBad) reasons.Add("ORIGIN_DRIFT");
                if (moveTypeChanged) reasons.Add("MOVETYPE_CHANGED");
                if (flagsChanged) reasons.Add("FLAGS_ONGROUND_CHANGED");
                if (isReplayingAfterStop) reasons.Add("REPLAY_STUCK");
                inconsistencyReason = string.Join("|", reasons);
                Interlocked.Increment(ref _physicalInconsistencyCount);
            }
        }

        lock (_statsGate)
        {
            if (!session.IsCalibrationMode && drift > _maxOriginDriftUnits)
            {
                _maxOriginDriftUnits = drift;
            }
        }

        var audit = new UtilityThrowAttemptAudit(
            Slot: session.Slot,
            BotName: session.BotName,
            WeaponDefIndex: session.WeaponDefIndex,
            LineupId: session.LineupId,
            ReservationId: session.ReservationId,
            IsCalibrationMode: session.IsCalibrationMode,
            StartedAt: session.StartedAt,
            FinishedAt: now,
            ThrowPitch: session.ThrowPitch,
            ThrowYaw: session.ThrowYaw,
            BotActiveWeaponDefBefore: session.BotActiveWeaponDefBefore,
            PreOrigin: new[] { MathF.Round(session.PreSnapshot.OriginX, 1), MathF.Round(session.PreSnapshot.OriginY, 1), MathF.Round(session.PreSnapshot.OriginZ, 1) },
            PostOrigin: new[] { MathF.Round(postSnap.OriginX, 1), MathF.Round(postSnap.OriginY, 1), MathF.Round(postSnap.OriginZ, 1) },
            OriginDriftUnits: MathF.Round(drift, 2),
            PreSpeed2D: MathF.Round(preSpeed2D, 2),
            PostSpeed2D: MathF.Round(postSpeed2D, 2),
            PreMoveType: session.PreSnapshot.MoveType,
            PostMoveType: postSnap.MoveType,
            PreActualMoveType: session.PreSnapshot.ActualMoveType,
            PostActualMoveType: postSnap.ActualMoveType,
            PreFlags: session.PreSnapshot.EntityFlags,
            PostFlags: postSnap.EntityFlags,
            PreDuckAmount: session.PreSnapshot.DuckAmount,
            PostDuckAmount: postSnap.DuckAmount,
            GrenadeThrownConfirmed: confirmed,
            ThrowLatencyMs: confirmed ? MathF.Round(MathF.Max(0f, (now - session.StartedAt) * 1000.0f), 1) : -1f,
            IsReplayingAfterStop: isReplayingAfterStop,
            Outcome: outcome,
            Detail: detail,
            PreOnGround: (session.PreSnapshot.EntityFlags & SyntheticGrenadeReplayBuilder.FlOnGround) != 0u,
            PostOnGround: (postSnap.EntityFlags & SyntheticGrenadeReplayBuilder.FlOnGround) != 0u,
            PreDuckFlag: (session.PreSnapshot.EntityFlags & SyntheticGrenadeReplayBuilder.FlDucking) != 0u,
            PostDuckFlag: (postSnap.EntityFlags & SyntheticGrenadeReplayBuilder.FlDucking) != 0u,
            InconsistencyReason: inconsistencyReason);

        _recentAudits.Enqueue(audit);
        while (_recentAudits.Count > 256)
        {
            _recentAudits.TryDequeue(out _);
        }
    }

    private bool RejectPrecondition(
        int slot,
        string botName,
        int weaponDefIndex,
        string? lineupId,
        string reservationId,
        string callerSource,
        string rawReason,
        out string failureReason,
        PawnPhysicalSnapshot? snap = null,
        float? distToStandSpot2D = null,
        int? botActiveWeaponDef = null)
    {
        Interlocked.Increment(ref _totalRejectedPrecondition);
        var category = ClassifyRejection(rawReason);
        RecordRejectionInternal(
            slot,
            botName,
            weaponDefIndex,
            lineupId,
            reservationId,
            category,
            rawReason,
            callerSource,
            snap,
            distToStandSpot2D,
            botActiveWeaponDef);
        failureReason = $"{category}:{rawReason}";
        return false;
    }

    private UtilityThrowRejectionReason RecordRejectionInternal(
        int slot,
        string botName,
        int weaponDefIndex,
        string? lineupId,
        string reservationId,
        UtilityThrowRejectionReason reasonCategory,
        string rawDetail,
        string callerSource,
        PawnPhysicalSnapshot? snap,
        float? distToStandSpot2D,
        int? botActiveWeaponDef)
    {
        _rejectionsByReason.AddOrUpdate(reasonCategory, 1, (_, c) => c + 1);
        float? speed2D = snap.HasValue
            ? MathF.Round(MathF.Sqrt(snap.Value.VelX * snap.Value.VelX + snap.Value.VelY * snap.Value.VelY), 2)
            : null;
        var entry = new UtilityThrowRejectionAudit(
            Slot: slot,
            BotName: botName ?? string.Empty,
            WeaponDefIndex: weaponDefIndex,
            LineupId: lineupId,
            ReservationId: reservationId,
            ReasonCategory: reasonCategory,
            RawDetail: rawDetail,
            CallerSource: callerSource,
            Timestamp: _runtime.CurrentServerTime,
            Speed2D: speed2D,
            VelZ: snap.HasValue ? MathF.Round(snap.Value.VelZ, 2) : null,
            OnGround: snap.HasValue ? (snap.Value.EntityFlags & 1u) != 0u : null,
            MoveType: snap?.MoveType,
            DistToStandSpot2D: distToStandSpot2D.HasValue ? MathF.Round(distToStandSpot2D.Value, 1) : null,
            BotActiveWeaponDef: botActiveWeaponDef);

        _recentRejections.Enqueue(entry);
        while (_recentRejections.Count > 256)
        {
            _recentRejections.TryDequeue(out _);
        }
        return reasonCategory;
    }

    public string ExportAuditJson(string outputDir = @"E:\CS2_AI_Server\debug_logs")
    {
        Directory.CreateDirectory(outputDir);
        string path = Path.Combine(outputDir, $"utility_throw_audit_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        var snap = ExportAuditSnapshot();
        var payload = new
        {
            schema = "csbot.utility_throw_audit.v2",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            total_requested = snap.TotalRequested,
            total_started = snap.TotalStarted,
            total_rejected_precondition = snap.TotalRejectedPrecondition,
            rejections_by_reason = snap.RejectionsByReason,
            total_confirmed_by_event_grenade_thrown = snap.TotalConfirmedByEventGrenadeThrown,
            total_cancelled_by_enemy_visible = snap.TotalCancelledByEnemyVisible,
            total_cancelled_by_damage = snap.TotalCancelledByDamage,
            total_cancelled_by_death = snap.TotalCancelledByDeath,
            total_cancelled_by_round_end = snap.TotalCancelledByRoundEnd,
            total_cancelled_by_timeout = snap.TotalCancelledByTimeout,
            total_cancelled_by_replay_ended_without_throw = snap.TotalCancelledByReplayEndedWithoutThrow,
            stuck_replay_detected_count = snap.StuckReplayDetectedCount,
            physical_inconsistency_count = snap.PhysicalInconsistencyCount,
            max_origin_drift_units = MathF.Round(snap.MaxOriginDriftUnits, 2),
            active_slot_count = snap.ActiveSlotCount,
            recent_rejections = snap.RecentRejections.Select(r => new
            {
                r.Slot,
                r.BotName,
                r.WeaponDefIndex,
                r.LineupId,
                r.ReservationId,
                reason_category = r.ReasonCategory.ToString(),
                r.RawDetail,
                r.CallerSource,
                r.Timestamp,
                r.Speed2D,
                r.VelZ,
                r.OnGround,
                r.MoveType,
                r.DistToStandSpot2D,
                r.BotActiveWeaponDef
            }),
            recent_attempts = snap.RecentAttempts
        };
        File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        return path;
    }
}
