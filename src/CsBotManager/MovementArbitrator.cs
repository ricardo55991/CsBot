using System.Collections.Concurrent;
using CsBotManager.Telemetry;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using BotControllerApi;
using CsBotManager.Movement;
using CsBotManager.Perception;

namespace CsBotManager;

/// <summary>
/// Autoridade única de decisão e aplicação de movimento por bot e por game_tick (Regras 3 e 4).
/// Nenhuma outra classe pode escrever diretamente em CCSBot.IsStopping, CCSBot.GoalPosition,
/// CCSBot.WaitTimer, InjectUsercmd de movimento ou StartUsercmdMovement fora de ApplyWinningIntent.
/// </summary>
public sealed class MovementArbitrator
{
    public BotSystemConfig Config { get; set; } = BotSystemConfig.Default;
    public MatchTelemetryLogger? TelemetryLogger { get; set; }
    public Func<BombObjectiveState?>? GetActiveBombObjectiveState { get; set; }
    public MovementAuthorityLeaseManager? LeaseManager { get; set; }
    public Func<int, bool>? IsUtilityThrowActiveSlot { get; set; }
    public UnifiedJumpPolicy JumpPolicy { get; } = new();

    private readonly ConcurrentDictionary<MovementIntentSource, long> _publishedCountBySource = new();
    private readonly ConcurrentDictionary<MovementIntentSource, long> _directWinCountBySource = new();
    private readonly ConcurrentDictionary<MovementIntentSource, long> _hysteresisReappliedCountBySource = new();
    private readonly ConcurrentDictionary<MovementIntentSource, long> _sameTickSkippedCountBySource = new();
    private readonly ConcurrentDictionary<MovementIntentSource, long> _appliedCountBySource = new();
    private readonly ConcurrentDictionary<(MovementIntentSource Suppressed, MovementIntentSource Winner), long> _suppressedByWinnerWriter = new();
    private static readonly List<MovementIntent> EmptySuppressedIntents = new(0);
    private readonly object _resolveScratchLock = new();
    private readonly List<MovementIntent> _candidateBuffer = new(16);
    private readonly List<MovementIntent> _filteredBuffer = new(16);
    private readonly List<MovementIntent> _canaryBuffer = new(8);
    private readonly ConcurrentDictionary<int, AppliedIntentSnapshot> _lastAppliedBySlot = new();
    private readonly ConcurrentDictionary<int, (ulong Requested, ulong Applied, int Tick, int DurMs, string Reason)> _lastButtonsBySlot = new();
    /// <summary>OBS-01: Callback leve disparado somente em transição de vencedor/HoldStop por slot.</summary>
    public Action<int, string, string, bool, float, int>? OnArbitrationTransition { get; set; }
    /// <summary>
    /// OBS-01: Callback leve para estágio INTENT (publicação, rejeição, expiração, freeze ou preempção).
    /// Parâmetros: slot, intentSource, priority, leaseOwner, winningWriter, actionKind, resultStatus, detail, dedupByTransition.
    /// </summary>
    public Action<int, string, int, string, string, string, string, string, bool>? OnIntentTrace { get; set; }

    private void EmitIntentTrace(
        int slot,
        MovementIntentSource source,
        string winningWriter,
        string actionKind,
        string resultStatus,
        string detail,
        bool dedupByTransition)
    {
        var cb = OnIntentTrace;
        if (cb == null) return;
        string leaseOwner = LeaseManager?.IsSlotLeasedByCanary(slot) == true ? "CanaryLease" : "NONE";
        cb(slot, source.ToString(), (int)source, leaseOwner, winningWriter, actionKind, resultStatus, detail, dedupByTransition);
    }
    public readonly record struct AntiFlashLookOverride(
        int BotSlot,
        float LookX,
        float LookY,
        float LookZ,
        float ExpiresAt,
        int ThrowerSlot,
        string TaskId);
    public readonly record struct AntiFlashDiagSnapshot(
        int BotSlot,
        string TaskId,
        int StepsApplied,
        bool Preempted,
        string InterruptReason,
        string WinningWriter,
        float LastAppliedTime);
    private readonly ConcurrentDictionary<int, AntiFlashLookOverride> _antiFlashLookBySlot = new();
    private readonly ConcurrentDictionary<int, AntiFlashDiagSnapshot> _antiFlashDiagBySlot = new();

    /// <summary>
    /// Avança suavemente os ângulos de visão para longe da flashbang sem snap instantâneo em 1 tick.
    /// Com 8.0°/tick (~512°/s a 64 Hz), completa 180° em ~23 ticks (~0.36s), muito abaixo do fusível de 1.625s.
    /// </summary>
    public static (float NextPitch, float NextYaw) ComputeSmoothAntiFlashStepAngles(
        float currentPitch,
        float currentYaw,
        float targetPitch,
        float targetYaw,
        float maxStepDegPerTick = 8.0f)
    {
        float safeCurPitch = float.IsFinite(currentPitch) ? Math.Clamp(currentPitch, -89.0f, 89.0f) : 0.0f;
        float safeCurYaw = float.IsFinite(currentYaw) ? NormalizeYawDeg(currentYaw) : 0.0f;
        if (!float.IsFinite(currentPitch) || !float.IsFinite(currentYaw) ||
            !float.IsFinite(targetPitch) || !float.IsFinite(targetYaw) ||
            !float.IsFinite(maxStepDegPerTick))
        {
            return (safeCurPitch, safeCurYaw);
        }

        float maxStep = MathF.Max(0.1f, maxStepDegPerTick);
        float yawDelta = NormalizeYawDeg(targetYaw - safeCurYaw);
        float clampedTargetPitch = Math.Clamp(targetPitch, -89.0f, 89.0f);
        float pitchDelta = clampedTargetPitch - safeCurPitch;

        float nextYaw = MathF.Abs(yawDelta) <= maxStep
            ? NormalizeYawDeg(targetYaw)
            : NormalizeYawDeg(safeCurYaw + MathF.Sign(yawDelta) * maxStep);
        float nextPitch = MathF.Abs(pitchDelta) <= maxStep
            ? clampedTargetPitch
            : safeCurPitch + MathF.Sign(pitchDelta) * maxStep;
        return (Math.Clamp(nextPitch, -89.0f, 89.0f), nextYaw);
    }

    private static float NormalizeYawDeg(float yaw)
    {
        float r = yaw % 360.0f;
        if (r > 180.0f) r -= 360.0f;
        else if (r < -180.0f) r += 360.0f;
        return r;
    }

    public void SetAntiFlashLookOverride(int botSlot, float lookX, float lookY, float lookZ, float expiresAt, int throwerSlot, string taskId)
    {
        if (botSlot < 0 || !float.IsFinite(lookX) || !float.IsFinite(lookY) || !float.IsFinite(lookZ)) return;
        string tid = taskId ?? string.Empty;
        _antiFlashLookBySlot[botSlot] = new AntiFlashLookOverride(botSlot, lookX, lookY, lookZ, expiresAt, throwerSlot, tid);
        _antiFlashDiagBySlot[botSlot] = new AntiFlashDiagSnapshot(botSlot, tid, 0, false, string.Empty, string.Empty, 0f);
    }

    public bool TryGetAntiFlashDiag(int botSlot, out AntiFlashDiagSnapshot diag) =>
        _antiFlashDiagBySlot.TryGetValue(botSlot, out diag);

    /// <summary>
    /// Zero-alloc (PERF-02): copia slots que possuem intenções coletadas neste tick ou override anti-flash ativo
    /// para garantir que bots fora de _botStates ainda processem AntiFlashTurnAway e telemetria.
    /// </summary>
    public void CopySlotsWithCollectingIntentsOrAntiFlashInto(HashSet<int> destination, float now)
    {
        foreach (var kvp in _collectingIntentsBySlot)
        {
            var list = kvp.Value;
            lock (list)
            {
                if (list.Count > 0)
                    destination.Add(kvp.Key);
            }
        }
        foreach (var kvp in _antiFlashLookBySlot)
        {
            if (now < kvp.Value.ExpiresAt)
                destination.Add(kvp.Key);
        }
    }

    /// <summary>
    /// Aplica overlay look-only anti-flash para aliados elegíveis fora de _botStates sem intent de movimento no tick.
    /// Respeita estritamente combate visual, C4/defuse/plant e replay ativo.
    /// </summary>
    public bool ApplyStandaloneAntiFlashLookIfEligible(int slot, float now, CCSPlayerController? controller)
    {
        if (IsFreezeTimeThisTick || NativeCcsBotLocomotionBridge.IsFreezeTimeActive)
            return false;
        if (controller == null || !controller.IsValid || !controller.IsBot || !controller.PawnIsAlive)
            return false;
        if (IsUtilityThrowActiveSlot?.Invoke(slot) == true)
            return false;
        if (!TryGetAntiFlashLookOverride(slot, now, out var ov))
            return false;

        var pawn = controller.PlayerPawn.Value;
        var bot = pawn?.Bot;
        if (pawn == null || bot == null || pawn.AbsOrigin == null)
            return false;

        bool isDefusingPhysically = false;
        bool isArmingC4Physically = false;
        try
        {
            isDefusingPhysically = pawn.IsDefusing;
            var activeWpAf = pawn.WeaponServices?.ActiveWeapon.Value;
            if (activeWpAf != null && string.Equals(activeWpAf.DesignerName, "weapon_c4", StringComparison.OrdinalIgnoreCase))
            {
                var c4Af = activeWpAf.As<CC4>();
                isArmingC4Physically = c4Af != null && c4Af.IsValid && c4Af.StartedArming;
            }
        }
        catch { }

        if (bot.IsEnemyVisible || isDefusingPhysically || isArmingC4Physically)
        {
            bot.InhibitLookAroundTimestamp = 0f;
            string reason = bot.IsEnemyVisible ? "ENEMY_VISIBLE" : (isDefusingPhysically ? "DEFUSE_LOCK" : "PLANT_ARMING");
            var prev = _antiFlashDiagBySlot.TryGetValue(slot, out var existing)
                ? existing
                : new AntiFlashDiagSnapshot(slot, ov.TaskId, 0, false, string.Empty, string.Empty, 0f);
            _antiFlashDiagBySlot[slot] = prev with
            {
                TaskId = ov.TaskId,
                Preempted = true,
                InterruptReason = reason,
                WinningWriter = "AntiFlashLookOverride_Preempted",
                LastAppliedTime = now
            };
            _antiFlashLookBySlot.TryRemove(slot, out _);
            return false;
        }

        if (!TrySanitizeLookAtTarget(
                ov.LookX, ov.LookY, ov.LookZ,
                pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                bot.IsEnemyVisible,
                out float afLookX, out float afLookY, out float afLookZ))
        {
            return false;
        }

        Telemetry.MovementWriteAudit.RecordLookAtWrite(slot, "MOVEMENT_ARBITRATOR_ANTIFLASH_STANDALONE", authorized: true, path: "MovementArbitrator.ApplyAntiFlashLookOverrideIfActive");
        bot.LookAtSpot[0] = afLookX;
        bot.LookAtSpot[1] = afLookY;
        bot.LookAtSpot[2] = afLookZ;
        bot.LookAtSpotDuration = MathF.Max(0.25f, ov.ExpiresAt - now);
        bot.LookAtSpotTimestamp = now;
        bot.LookAtSpotAngleTolerance = 6.0f;
        bot.LookAtSpotClearIfClose = false;

        if (pawn.EyeAngles != null && float.IsFinite(pawn.EyeAngles.X) && float.IsFinite(pawn.EyeAngles.Y))
        {
            float ddx = afLookX - pawn.AbsOrigin.X;
            float ddy = afLookY - pawn.AbsOrigin.Y;
            float d2 = MathF.Sqrt(ddx * ddx + ddy * ddy);
            if (d2 > 1.0f && float.IsFinite(d2))
            {
                float targetYaw = MathF.Atan2(ddy, ddx) * (180.0f / MathF.PI);
                float targetPitch = Math.Clamp(-MathF.Atan2(afLookZ - (pawn.AbsOrigin.Z + 64.0f), d2) * (180.0f / MathF.PI), -25.0f, 25.0f);
                var (nextPitch, nextYaw) = ComputeSmoothAntiFlashStepAngles(
                    pawn.EyeAngles.X, pawn.EyeAngles.Y, targetPitch, targetYaw, maxStepDegPerTick: 8.0f);
                if (float.IsFinite(nextPitch) && float.IsFinite(nextYaw))
                {
                    var nextAng = new QAngle(nextPitch, nextYaw, 0f);
                    FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, nextAng, null, "MovementArbitrator.ApplyAntiFlashLookOverrideIfActive");
                    pawn.Teleport(null, nextAng, null);
                    bot.InhibitLookAroundTimestamp = MathF.Max(bot.InhibitLookAroundTimestamp, ov.ExpiresAt);
                    bot.LookYaw = nextYaw;
                    bot.LookPitch = nextPitch;
                    bot.LookYawVel = 0f;
                    bot.LookPitchVel = 0f;
                }
            }
        }

        var prevOk = _antiFlashDiagBySlot.TryGetValue(slot, out var exOk)
            ? exOk
            : new AntiFlashDiagSnapshot(slot, ov.TaskId, 0, false, string.Empty, string.Empty, 0f);
        _antiFlashDiagBySlot[slot] = prevOk with
        {
            TaskId = ov.TaskId,
            StepsApplied = prevOk.StepsApplied + 1,
            WinningWriter = "AntiFlashLookOverride_Standalone",
            LastAppliedTime = now
        };
        return true;
    }

    public static (float LookX, float LookY, float LookZ) ComputeWatchLookPoint(
        float originX,
        float originY,
        float originZ,
        float yawDeg,
        float pitchDeg = 0f,
        float distance = 400f)
    {
        float dist = float.IsFinite(distance) && distance > 10f ? distance : 400f;
        float pitchRad = float.IsFinite(pitchDeg) ? pitchDeg * (MathF.PI / 180.0f) : 0f;
        float yawRad = float.IsFinite(yawDeg) ? yawDeg * (MathF.PI / 180.0f) : 0f;
        float cosPitch = MathF.Cos(pitchRad);
        float lookX = originX + cosPitch * MathF.Cos(yawRad) * dist;
        float lookY = originY + cosPitch * MathF.Sin(yawRad) * dist;
        float lookZ = originZ + 64.0f + MathF.Sin(-pitchRad) * dist;
        return (lookX, lookY, lookZ);
    }

    /// <summary>
    /// CT-D1 (AUTH-02): Orienta watch-yaw defensivo durante DEFENSIVE_HOLD do CT V4
    /// via CCSBot.LookAtSpot / InhibitLookAroundTimestamp e giro angular suave (max 6.0 deg/tick,
    /// pawn.Teleport(null, angle, null) — zero alteracao posicional ou de velocidade).
    /// </summary>
    public bool ApplyDefensiveWatchLookIfEligible(
        int slot,
        float now,
        CCSPlayerController? controller,
        float lookX,
        float lookY,
        float lookZ,
        float lookDuration = 0.35f,
        float lookTolerance = 6.0f)
    {
        if (controller == null || !controller.IsValid || !controller.PawnIsAlive) return false;
        if (HasActiveAntiFlashLook(slot, now)) return false;
        if (IsUtilityThrowActiveSlot?.Invoke(slot) == true) return false;

        var pawn = controller.PlayerPawn.Value;
        var bot = pawn?.Bot;
        if (pawn == null || bot == null || pawn.AbsOrigin == null) return false;
        if (IsFreezeTimeThisTick || NativeCcsBotLocomotionBridge.IsFreezeTimeActive) return false;

        bool isDefusingPhysically = false;
        try { isDefusingPhysically = pawn.IsDefusing; } catch { }
        bool isArmingC4Physically = false;
        try
        {
            var activeWp = pawn.WeaponServices?.ActiveWeapon.Value;
            if (activeWp != null && string.Equals(activeWp.DesignerName, "weapon_c4", StringComparison.OrdinalIgnoreCase))
            {
                var c4 = activeWp.As<CC4>();
                isArmingC4Physically = c4 != null && c4.IsValid && c4.StartedArming;
            }
        }
        catch { }

        if (bot.IsEnemyVisible || isDefusingPhysically || isArmingC4Physically)
            return false;

        if (!TrySanitizeLookAtTarget(
                lookX, lookY, lookZ,
                pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                bot.IsEnemyVisible,
                out float sX, out float sY, out float sZ))
        {
            return false;
        }

        float dur = float.IsFinite(lookDuration) ? MathF.Max(0.20f, lookDuration) : 0.35f;
        float tol = float.IsFinite(lookTolerance) ? MathF.Max(1.0f, lookTolerance) : 6.0f;
        Telemetry.MovementWriteAudit.RecordLookAtWrite(slot, "MOVEMENT_ARBITRATOR_DEFENSIVE_WATCH", authorized: true, path: "MovementArbitrator.ApplyDefensiveWatchLookIfEligible");
        bot.LookAtSpot[0] = sX;
        bot.LookAtSpot[1] = sY;
        bot.LookAtSpot[2] = sZ;
        bot.LookAtSpotDuration = dur;
        bot.LookAtSpotTimestamp = now;
        bot.LookAtSpotAngleTolerance = tol;
        bot.LookAtSpotClearIfClose = false;
        bot.InhibitLookAroundTimestamp = MathF.Max(bot.InhibitLookAroundTimestamp, now + MathF.Max(0.25f, dur));

        if (pawn.EyeAngles != null && float.IsFinite(pawn.EyeAngles.X) && float.IsFinite(pawn.EyeAngles.Y))
        {
            float ddx = sX - pawn.AbsOrigin.X;
            float ddy = sY - pawn.AbsOrigin.Y;
            float d2 = MathF.Sqrt(ddx * ddx + ddy * ddy);
            if (d2 > 1.0f && float.IsFinite(d2))
            {
                float targetYaw = MathF.Atan2(ddy, ddx) * (180.0f / MathF.PI);
                float targetPitch = Math.Clamp(-MathF.Atan2(sZ - (pawn.AbsOrigin.Z + 64.0f), d2) * (180.0f / MathF.PI), -25.0f, 25.0f);
                var (nextPitch, nextYaw) = ComputeSmoothAntiFlashStepAngles(
                    pawn.EyeAngles.X, pawn.EyeAngles.Y, targetPitch, targetYaw, maxStepDegPerTick: 6.0f);
                if (float.IsFinite(nextPitch) && float.IsFinite(nextYaw))
                {
                    var nextAng = new QAngle(nextPitch, nextYaw, 0f);
                    FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, nextAng, null, "MovementArbitrator.ApplyDefensiveWatchLookIfEligible");
                    pawn.Teleport(null, nextAng, null);
                    bot.LookYaw = nextYaw;
                    bot.LookPitch = nextPitch;
                    bot.LookYawVel = 0f;
                    bot.LookPitchVel = 0f;
                }
            }
        }
        return true;
    }

    public void ClearAntiFlashLookOverride(int botSlot, string? preemptReason = null, string? winningWriter = null)
    {
        if (_antiFlashLookBySlot.TryRemove(botSlot, out var removed) && !string.IsNullOrEmpty(preemptReason))
        {
            var prev = _antiFlashDiagBySlot.TryGetValue(botSlot, out var ex)
                ? ex
                : new AntiFlashDiagSnapshot(botSlot, removed.TaskId, 0, false, string.Empty, string.Empty, 0f);
            _antiFlashDiagBySlot[botSlot] = prev with
            {
                TaskId = removed.TaskId,
                Preempted = true,
                InterruptReason = preemptReason,
                WinningWriter = winningWriter ?? "StageB_Preemption",
                LastAppliedTime = CurrentTickTime
            };
        }
    }

    public void ClearAntiFlashLookByTask(string taskId)
    {
        if (string.IsNullOrEmpty(taskId)) return;
        foreach (var kv in _antiFlashLookBySlot)
        {
            if (string.Equals(kv.Value.TaskId, taskId, StringComparison.Ordinal))
            {
                _antiFlashLookBySlot.TryRemove(kv.Key, out _);
            }
        }
    }

    public bool HasActiveAntiFlashLook(int botSlot, float now)
    {
        if (!_antiFlashLookBySlot.TryGetValue(botSlot, out var af)) return false;
        if (now >= af.ExpiresAt)
        {
            _antiFlashLookBySlot.TryRemove(botSlot, out _);
            return false;
        }
        return true;
    }

    public bool TryGetAntiFlashLookOverride(int botSlot, float now, out AntiFlashLookOverride ov)
    {
        if (_antiFlashLookBySlot.TryGetValue(botSlot, out ov) && now < ov.ExpiresAt)
        {
            return true;
        }
        if (now >= ov.ExpiresAt)
        {
            _antiFlashLookBySlot.TryRemove(botSlot, out _);
        }
        ov = default;
        return false;
    }

    public (ulong Requested, ulong Applied, int Tick, int DurMs, string Reason)? GetLastButtonsForSlot(int slot) =>
        _lastButtonsBySlot.TryGetValue(slot, out var v) ? v : null;
    private readonly ConcurrentDictionary<int, int> _pendingJumpAirborneCheckTickBySlot = new();
    private readonly ConcurrentDictionary<int, bool> _inAirAfterJumpBySlot = new();
    private long _jumpPhysicalAuthorizedCount;
    private long _jumpPhysicalAppliedCount;
    private long _jumpAirborneObservedCount;
    private long _jumpLandingObservedCount;
    private long _totalJumpsRequested;

    public bool TryGetLastAppliedDecision(int slot, out AppliedIntentSnapshot snapshot) =>
        _lastAppliedBySlot.TryGetValue(slot, out snapshot!);

    public void RecordAppliedDecisionSnapshot(AppliedIntentSnapshot snapshot)
    {
        _lastAppliedBySlot[snapshot.BotSlot] = snapshot;
    }

    public void ObservePhysicalJumpGroundState(int slot, int tick, bool onGround)
    {
        if (!onGround && _pendingJumpAirborneCheckTickBySlot.TryGetValue(slot, out int appliedTick) && tick >= appliedTick && (tick - appliedTick) <= 24)
        {
            _pendingJumpAirborneCheckTickBySlot.TryRemove(slot, out _);
            _inAirAfterJumpBySlot[slot] = true;
            Interlocked.Increment(ref _jumpAirborneObservedCount);
        }
        else if (onGround && _inAirAfterJumpBySlot.TryRemove(slot, out _))
        {
            Interlocked.Increment(ref _jumpLandingObservedCount);
        }
    }

    public object ExportJumpLifecycleTelemetry() => new
    {
        jump_requested = Interlocked.Read(ref _totalJumpsRequested),
        jump_authorized = Interlocked.Read(ref _jumpPhysicalAuthorizedCount),
        jump_applied = Interlocked.Read(ref _jumpPhysicalAppliedCount),
        airborne_observed = Interlocked.Read(ref _jumpAirborneObservedCount),
        landing_observed = Interlocked.Read(ref _jumpLandingObservedCount)
    };
    private long _totalJumpsAllowed;
    private long _totalJumpsSuppressed;
    private long _totalNativeJumpSuppressionsSent;
    private long _usercmdUpdatedInPlaceCount;
    private long _usercmdRecreatedCount;
    private long _usercmdCancelledCleanlyCount;
    private long _effectiveOnnxDeltaAppliedCount;

    public sealed record ArbitratorAuditSnapshot(
        Dictionary<string, long> PublishedBySource,
        Dictionary<string, long> DirectWinsBySource,
        Dictionary<string, long> HysteresisReappliedBySource,
        Dictionary<string, long> SameTickSkippedBySource,
        Dictionary<string, long> AppliedBySource,
        Dictionary<string, long> SuppressedPairs,
        long JumpsRequested,
        long JumpsAllowed,
        long JumpsSuppressed,
        long NativeJumpSuppressionsSent,
        long UsercmdUpdatedInPlaceCount,
        long UsercmdRecreatedCount,
        long UsercmdCancelledCleanlyCount,
        long EffectiveOnnxDeltaAppliedCount);

    public ArbitratorAuditSnapshot GetAuditSnapshot() => new(
        _publishedCountBySource.ToDictionary(k => k.Key.ToString(), k => k.Value),
        _directWinCountBySource.ToDictionary(k => k.Key.ToString(), k => k.Value),
        _hysteresisReappliedCountBySource.ToDictionary(k => k.Key.ToString(), k => k.Value),
        _sameTickSkippedCountBySource.ToDictionary(k => k.Key.ToString(), k => k.Value),
        _appliedCountBySource.ToDictionary(k => k.Key.ToString(), k => k.Value),
        _suppressedByWinnerWriter.ToDictionary(k => $"{k.Key.Suppressed}_suppressed_by_{k.Key.Winner}", k => k.Value),
        Interlocked.Read(ref _totalJumpsRequested),
        Interlocked.Read(ref _totalJumpsAllowed),
        Interlocked.Read(ref _totalJumpsSuppressed),
        Interlocked.Read(ref _totalNativeJumpSuppressionsSent),
        Interlocked.Read(ref _usercmdUpdatedInPlaceCount),
        Interlocked.Read(ref _usercmdRecreatedCount),
        Interlocked.Read(ref _usercmdCancelledCleanlyCount),
        Interlocked.Read(ref _effectiveOnnxDeltaAppliedCount));

    public const int MaxQueuedIntentsPerSlot = 8;

    private readonly ConcurrentDictionary<int, List<MovementIntent>> _collectingIntentsBySlot = new();
    private readonly ConcurrentDictionary<int, List<MovementIntent>> _queuedIntentsForNextTickBySlot = new();
    private readonly ConcurrentDictionary<int, ArbitratedMovementDecision> _lastDecisionsBySlot = new();
    private readonly ConcurrentDictionary<int, long> _activeUsercmdHandleBySlot = new();
    private readonly ConcurrentDictionary<int, int> _lastAppliedTickBySlot = new();
    private readonly ConcurrentDictionary<int, int> _lastCanaryJumpTickBySlot = new();
    private readonly ConcurrentDictionary<int, int> _lastNonCanaryJumpTickBySlot = new();
    private readonly ConcurrentDictionary<int, int> _unconsumedAppliedCanaryJumpTickBySlot = new();

    public bool TryConsumeAppliedCanaryJumpTick(int slot, out int appliedTick)
    {
        return _unconsumedAppliedCanaryJumpTickBySlot.TryRemove(slot, out appliedTick);
    }
    private readonly ConcurrentDictionary<int, float> _lastConflictLogTimeBySlot = new();
    private readonly ConcurrentDictionary<int, float> _lastQueueFullWarnTimeBySlot = new();
    private readonly ConcurrentDictionary<int, float> _transitYieldCooldownUntilBySlot = new();
    private readonly ConcurrentDictionary<int, (float X, float Y, float StartTime)> _arbitratedTransitProgressBySlot = new();

    public void NotifyTransitYieldCooldown(int slot, float untilTime)
    {
        _transitYieldCooldownUntilBySlot.AddOrUpdate(slot, untilTime, (_, existing) => MathF.Max(existing, untilTime));
    }

    public bool IsTransitYieldCooldownActive(int slot, float currentTime)
    {
        if (_transitYieldCooldownUntilBySlot.TryGetValue(slot, out float until))
        {
            if (currentTime < until) return true;
            _transitYieldCooldownUntilBySlot.TryRemove(slot, out _);
        }
        return false;
    }

    /// <summary>
    /// Item 2: Monitora progresso 2D durante trânsito macro de TacticalNavigation (9).
    /// Se TradeSpacing (6) ou MicroMove (8) vencerem arbitragem fora de combate visual e houver &lt; 15u de progresso 2D em &gt;= 0.75s,
    /// ativa cooldown de yield (&gt;= 1.2s) para devolver autoridade ao NavMesh macro.
    /// </summary>
    public bool ObserveTransitProgressAndEvaluateYield(
        int slot,
        float curX,
        float curY,
        bool hasActiveTacticalNav,
        bool inVisualCombatOrDamage,
        MovementIntentSource winningSource,
        float currentTime,
        float yieldCooldownSeconds = 1.5f)
    {
        if (!hasActiveTacticalNav || inVisualCombatOrDamage)
        {
            _arbitratedTransitProgressBySlot.TryRemove(slot, out _);
            return false;
        }

        if (winningSource == MovementIntentSource.TradeSpacing || winningSource == MovementIntentSource.MicroMove)
        {
            if (!_arbitratedTransitProgressBySlot.TryGetValue(slot, out var win))
            {
                _arbitratedTransitProgressBySlot[slot] = (curX, curY, currentTime);
                return false;
            }

            float moved2D = MathF.Sqrt((curX - win.X) * (curX - win.X) + (curY - win.Y) * (curY - win.Y));
            float elapsed = currentTime - win.StartTime;
            if (moved2D >= 15.0f)
            {
                _arbitratedTransitProgressBySlot[slot] = (curX, curY, currentTime);
                return false;
            }

            if (elapsed >= 0.75f)
            {
                float cooldown = MathF.Max(1.2f, yieldCooldownSeconds);
                NotifyTransitYieldCooldown(slot, currentTime + cooldown);
                _arbitratedTransitProgressBySlot.TryRemove(slot, out _);
                return true;
            }
            return false;
        }

        _arbitratedTransitProgressBySlot.TryRemove(slot, out _);
        return false;
    }

    public static ulong FilterDefuseLockButtons(ulong buttons, bool allowStableCrouch = false)
    {
        const ulong moveMask =
            BotLocomotionDriver.IN_JUMP |
            BotLocomotionDriver.IN_FORWARD |
            BotLocomotionDriver.IN_BACK |
            BotLocomotionDriver.IN_MOVELEFT |
            BotLocomotionDriver.IN_MOVERIGHT;
        ulong filtered = buttons & ~moveMask;
        if (!allowStableCrouch)
        {
            filtered &= ~BotLocomotionDriver.IN_DUCK;
        }
        return filtered | BotLocomotionDriver.IN_USE;
    }

    private long _totalResolvedIntents = 0;
    private long _totalConflictsSuppressed = 0;
    private long _totalApplications = 0;
    private long _totalDiscardedQueueIntents = 0;
    private long _utilityThrowSkippedTicks = 0;

    public long TotalResolvedIntents => Interlocked.Read(ref _totalResolvedIntents);
    public long TotalConflictsSuppressed => Interlocked.Read(ref _totalConflictsSuppressed);
    public long TotalApplications => Interlocked.Read(ref _totalApplications);
    public long TotalDiscardedQueueIntents => Interlocked.Read(ref _totalDiscardedQueueIntents);
    public long UtilityThrowSkippedTicks => Interlocked.Read(ref _utilityThrowSkippedTicks);

    public long GetActiveUsercmdHandle(int slot) => _activeUsercmdHandleBySlot.TryGetValue(slot, out long h) ? h : 0L;

    public ArbitrationWindowPhase CurrentPhase { get; private set; } = ArbitrationWindowPhase.NotStarted;
    public int CurrentGameTick { get; private set; } = 0;
    public float CurrentTickTime { get; private set; } = 0f;
    public long CurrentInternalRoundId { get; private set; } = 0;
    private long _totalIntentsRejectedAfterResolution = 0;
    public long TotalIntentsRejectedAfterResolution => Interlocked.Read(ref _totalIntentsRejectedAfterResolution);

    // TR-04: Guarda autoritativa de freeze time no consumidor de movimento.
    public bool IsFreezeTimeThisTick { get; private set; }
    private long _freezeTimeMovementSuppressedCount = 0;
    public long FreezeTimeMovementSuppressedCount => Interlocked.Read(ref _freezeTimeMovementSuppressedCount);

    public int GetQueuedCount(int slot) => _queuedIntentsForNextTickBySlot.TryGetValue(slot, out var l) ? l.Count : 0;
    public int GetCollectingCount(int slot) => _collectingIntentsBySlot.TryGetValue(slot, out var l) ? l.Count : 0;

    public void BeginTick(long gameTick, float currentTime, long internalRoundId, bool isFreezeTime = false)
    {
        CurrentGameTick = (int)gameTick;
        CurrentTickTime = currentTime;
        CurrentInternalRoundId = internalRoundId;
        IsFreezeTimeThisTick = isFreezeTime;
        CurrentPhase = ArbitrationWindowPhase.Collecting;

        // PERF-02: limpa listas in-place por slot para evitar realocação de List<MovementIntent> a 64Hz.
        foreach (var kvp in _collectingIntentsBySlot)
        {
            var list = kvp.Value;
            lock (list)
            {
                list.Clear();
            }
        }

        // Importa intenções enfileiradas previamente para o tick atual
        foreach (var kvp in _queuedIntentsForNextTickBySlot)
        {
            int slot = kvp.Key;
            var queuedList = kvp.Value;
            lock (queuedList)
            {
                for (int i = queuedList.Count - 1; i >= 0; i--)
                {
                    var queued = queuedList[i];

                    if (internalRoundId > 0 && queued.InternalRoundId > 0 && queued.InternalRoundId != internalRoundId)
                    {
                        queued.Disposition = MovementIntentDisposition.RejectedWrongRound;
                        queuedList.RemoveAt(i);
                        Interlocked.Increment(ref _totalDiscardedQueueIntents);
                        continue;
                    }

                    if (queued.ExpiresAtTick > 0 && queued.ExpiresAtTick < gameTick)
                    {
                        queued.Disposition = MovementIntentDisposition.RejectedExpired;
                        queuedList.RemoveAt(i);
                        Interlocked.Increment(ref _totalDiscardedQueueIntents);
                        continue;
                    }

                    if (queued.ExpiresAtTime > 0f && queued.ExpiresAtTime < currentTime)
                    {
                        queued.Disposition = MovementIntentDisposition.RejectedExpired;
                        queuedList.RemoveAt(i);
                        Interlocked.Increment(ref _totalDiscardedQueueIntents);
                        continue;
                    }

                    if (queued.EarliestApplicableTick > gameTick)
                    {
                        // Intenção para tick futuro, mantém na fila
                        continue;
                    }

                    queued.Disposition = MovementIntentDisposition.PublishedDuringCollection;
                    var collecting = _collectingIntentsBySlot.GetOrAdd(slot, _ => new List<MovementIntent>(4));
                    lock (collecting)
                    {
                        collecting.Add(queued);
                    }
                    queuedList.RemoveAt(i);
                }
            }
        }
    }

    public void BeginTick(int gameTick, float currentTime, bool isFreezeTime = false)
    {
        BeginTick(gameTick, currentTime, CurrentInternalRoundId > 0 ? CurrentInternalRoundId : 1L, isFreezeTime);
    }

    /// <summary>
    /// TR-04: Durante freeze time, suprime todas as intencoes pendentes sem executar movimento fisico,
    /// cancela handles usercmd residuais e encerra a janela de arbitragem limpa.
    /// </summary>
    public int SuppressAndCloseTickForFreeze(
        IReadOnlyList<CCSPlayerController>? players,
        IBotControllerApi? api)
    {
        int suppressedNow = 0;
        foreach (var kvp in _collectingIntentsBySlot)
        {
            var list = kvp.Value;
            lock (list)
            {
                if (list.Count > 0)
                {
                    suppressedNow += list.Count;
                    for (int li = 0; li < list.Count; li++)
                    {
                        var fi = list[li];
                        EmitIntentTrace(fi.BotSlot, fi.Source, "FreezeTimeGuard", fi.Kind.ToString(), "SuppressedByFreezeTime", fi.Reason, dedupByTransition: true);
                    }
                    list.Clear();
                }
            }
        }
        if (suppressedNow > 0)
        {
            Interlocked.Add(ref _freezeTimeMovementSuppressedCount, suppressedNow);
        }

        if (api != null)
        {
            foreach (var kvp in _activeUsercmdHandleBySlot)
            {
                if (_activeUsercmdHandleBySlot.TryRemove(kvp.Key, out long oldHandle) && oldHandle != 0)
                {
                    try
                    {
                        api.CancelUsercmdMovement(kvp.Key, oldHandle);
                        Interlocked.Increment(ref _usercmdCancelledCleanlyCount);
                    }
                    catch { }
                }
            }
        }

        if (players != null)
        {
            for (int i = 0; i < players.Count; i++)
            {
                var p = players[i];
                if (p == null || !p.IsValid || !p.IsBot || !p.PawnIsAlive) continue;
                try
                {
                    var bot = p.PlayerPawn.Value?.Bot;
                    if (bot != null)
                    {
                        Telemetry.MovementWriteAudit.RecordIsStoppingWrite(p.Slot, "MOVEMENT_ARBITRATOR_FREEZE_CLEAR", true, authorized: true, path: "MovementArbitrator.SuppressAndClearIntents");
                        bot.IsStopping = true;
                    }
                }
                catch { }
            }
        }

        CurrentPhase = ArbitrationWindowPhase.Closed;
        return suppressedNow;
    }

    public void ClearPendingIntentsForFreeze(IBotControllerApi? api)
    {
        foreach (var kvp in _collectingIntentsBySlot)
        {
            var list = kvp.Value;
            lock (list) { list.Clear(); }
        }
        foreach (var kvp in _queuedIntentsForNextTickBySlot)
        {
            var list = kvp.Value;
            lock (list) { list.Clear(); }
        }
        if (api != null)
        {
            foreach (var kvp in _activeUsercmdHandleBySlot)
            {
                if (_activeUsercmdHandleBySlot.TryRemove(kvp.Key, out long oldHandle) && oldHandle != 0)
                {
                    try
                    {
                        api.CancelUsercmdMovement(kvp.Key, oldHandle);
                        Interlocked.Increment(ref _usercmdCancelledCleanlyCount);
                    }
                    catch { }
                }
            }
        }
    }

    public void ResetRound(IBotControllerApi? api)
    {
        CurrentPhase = ArbitrationWindowPhase.NotStarted;
        CurrentGameTick = 0;
        CurrentTickTime = 0f;
        CurrentInternalRoundId = 0;

        if (api != null)
        {
            foreach (var kvp in _activeUsercmdHandleBySlot)
            {
                if (kvp.Value != 0)
                {
                    try { api.CancelUsercmdMovement(kvp.Key, kvp.Value); } catch { }
                }
            }
        }

        _activeUsercmdHandleBySlot.Clear();
        // PERF-02: limpa listas in-place por slot para evitar realocação de List<MovementIntent> a 64Hz.
        foreach (var kvp in _collectingIntentsBySlot)
        {
            var list = kvp.Value;
            lock (list)
            {
                list.Clear();
            }
        }
        _queuedIntentsForNextTickBySlot.Clear();
        _lastDecisionsBySlot.Clear();
        _lastAppliedTickBySlot.Clear();
        _lastAppliedBySlot.Clear();
        _lastButtonsBySlot.Clear();
        _pendingJumpAirborneCheckTickBySlot.Clear();
        _inAirAfterJumpBySlot.Clear();
        _lastCanaryJumpTickBySlot.Clear();
        _unconsumedAppliedCanaryJumpTickBySlot.Clear();
        _lastNonCanaryJumpTickBySlot.Clear();
        _lastConflictLogTimeBySlot.Clear();
        _lastQueueFullWarnTimeBySlot.Clear();
        _transitYieldCooldownUntilBySlot.Clear();
        _arbitratedTransitProgressBySlot.Clear();
        _antiFlashLookBySlot.Clear();
        _antiFlashDiagBySlot.Clear();
        JumpPolicy.ResetRound();
    }

    public void ClearBotState(int slot, IBotControllerApi? api)
    {
        _collectingIntentsBySlot.TryRemove(slot, out _);
        _queuedIntentsForNextTickBySlot.TryRemove(slot, out _);
        _lastDecisionsBySlot.TryRemove(slot, out _);
        _lastAppliedTickBySlot.TryRemove(slot, out _);
        _lastNonCanaryJumpTickBySlot.TryRemove(slot, out _);
        _lastQueueFullWarnTimeBySlot.TryRemove(slot, out _);
        _transitYieldCooldownUntilBySlot.TryRemove(slot, out _);
        _arbitratedTransitProgressBySlot.TryRemove(slot, out _);
        _antiFlashLookBySlot.TryRemove(slot, out _);
        JumpPolicy.ResetBot(slot);
        if (_activeUsercmdHandleBySlot.TryRemove(slot, out long handle) && handle != 0 && api != null)
        {
            try { api.CancelUsercmdMovement(slot, handle); } catch { }
        }
    }

    public bool PublishDuringCollection(MovementIntent intent, long currentTick, long internalRoundId)
    {
        if (intent == null) return false;

        if (CurrentPhase != ArbitrationWindowPhase.Collecting)
        {
            Interlocked.Increment(ref _totalIntentsRejectedAfterResolution);
            intent.Disposition = MovementIntentDisposition.RejectedAfterResolution;
            EmitIntentTrace(intent.BotSlot, intent.Source, "", intent.Kind.ToString(), "RejectedAfterResolution", $"phase={CurrentPhase}", dedupByTransition: false);
            TelemetryLogger?.LogEvent(
                "ARBITRAGEM - REJEICAO",
                $"**[INTENT_REJECTED_AFTER_RESOLUTION]** Bot **{intent.BotName}** (`slot={intent.BotSlot}`) tentou PublishDuringCollection fora da fase Collecting (Fase `{CurrentPhase}`, tick `{currentTick}`)!");
            return false;
        }

        if (intent.InternalRoundId <= 0 && internalRoundId > 0)
        {
            intent.Disposition = MovementIntentDisposition.RejectedWrongRound;
            EmitIntentTrace(intent.BotSlot, intent.Source, "", intent.Kind.ToString(), "RejectedWrongRound", "InternalRoundId=0", dedupByTransition: false);
            TelemetryLogger?.LogEvent(
                "ARBITRAGEM - REJEICAO_SEM_ROUND",
                $"**[INTENT_REJECTED_ZERO_ROUND]** Bot **{intent.BotName}** (`slot={intent.BotSlot}`) intenção criada sem InternalRoundId!");
            return false;
        }

        if (intent.InternalRoundId > 0 && internalRoundId > 0 && intent.InternalRoundId != internalRoundId)
        {
            intent.Disposition = MovementIntentDisposition.RejectedWrongRound;
            EmitIntentTrace(intent.BotSlot, intent.Source, "", intent.Kind.ToString(), "RejectedWrongRound", $"{intent.InternalRoundId}!={internalRoundId}", dedupByTransition: false);
            TelemetryLogger?.LogEvent(
                "ARBITRAGEM - REJEICAO",
                $"**[INTENT_REJECTED_WRONG_ROUND]** Bot **{intent.BotName}** (`slot={intent.BotSlot}`) intenção com round incorreto ({intent.InternalRoundId} != {internalRoundId})!");
            return false;
        }

        if (intent.ExpiresAtTick > 0 && intent.ExpiresAtTick < currentTick)
        {
            intent.Disposition = MovementIntentDisposition.RejectedExpired;
            EmitIntentTrace(intent.BotSlot, intent.Source, "", intent.Kind.ToString(), "RejectedExpired", $"expTick={intent.ExpiresAtTick}<{currentTick}", dedupByTransition: true);
            return false;
        }

        if (intent.ExpiresAtTime > 0f && intent.ExpiresAtTime < CurrentTickTime)
        {
            intent.Disposition = MovementIntentDisposition.RejectedExpired;
            EmitIntentTrace(intent.BotSlot, intent.Source, "", intent.Kind.ToString(), "RejectedExpired", $"expTime={intent.ExpiresAtTime:F2}<{CurrentTickTime:F2}", dedupByTransition: true);
            return false;
        }

        // V4.2.6: Rejeição de STALE_BOMB_OBJECTIVE se a revisão do objetivo foi incrementada
        if (intent.Source == MovementIntentSource.BombObjective && intent.ObjectiveRevision != Guid.Empty)
        {
            var activeBombState = GetActiveBombObjectiveState?.Invoke();
            if (activeBombState != null && activeBombState.ObjectiveRevision != Guid.Empty && intent.ObjectiveRevision != activeBombState.ObjectiveRevision)
            {
                intent.Disposition = MovementIntentDisposition.RejectedExpired;
                EmitIntentTrace(intent.BotSlot, intent.Source, "", intent.Kind.ToString(), "RejectedExpired", "StaleObjectiveRevision", dedupByTransition: false);
                TelemetryLogger?.LogEvent(
                    "STALE_BOMB_OBJECTIVE",
                    $"intentRevision={intent.ObjectiveRevision} activeRevision={activeBombState.ObjectiveRevision} bot={intent.BotSlot} reason=StaleObjectiveRevisionRejected");
                return false;
            }
        }

        intent.Disposition = MovementIntentDisposition.PublishedDuringCollection;
        var list = _collectingIntentsBySlot.GetOrAdd(intent.BotSlot, _ => new List<MovementIntent>(4));
        lock (list)
        {
            list.Add(intent);
        }
        EmitIntentTrace(intent.BotSlot, intent.Source, "", intent.Kind.ToString(), "PUBLISHED", intent.Reason, dedupByTransition: true);
        return true;
    }

    public bool QueueForNextTick(
        MovementIntent intent,
        long currentTick,
        long internalRoundId,
        IntentPublishChannel channel = IntentPublishChannel.ExpectedBetweenTicks)
    {
        if (intent == null) return false;

        // Produtores síncronos que deveriam executar durante Collecting NÃO podem usar a fila futura para esconder erro de ordenação (Adendo 5)
        if (channel == IntentPublishChannel.UnexpectedAfterResolution)
        {
            Interlocked.Increment(ref _totalIntentsRejectedAfterResolution);
            intent.Disposition = MovementIntentDisposition.RejectedAfterResolution;
            TelemetryLogger?.LogEvent(
                "ARBITRAGEM - REJEICAO_ORDENACAO",
                $"**[UNEXPECTED_AFTER_RESOLUTION]** Produtor síncrono do Bot **{intent.BotName}** (`slot={intent.BotSlot}`) tentou enfileirar após resolução no tick `{currentTick}`!");
            return false;
        }

        if (intent.InternalRoundId <= 0 && internalRoundId > 0)
        {
            intent.Disposition = MovementIntentDisposition.RejectedWrongRound;
            return false;
        }

        if (intent.InternalRoundId > 0 && internalRoundId > 0 && intent.InternalRoundId != internalRoundId)
        {
            intent.Disposition = MovementIntentDisposition.RejectedWrongRound;
            return false;
        }

        if (intent.ExpiresAtTick > 0 && intent.ExpiresAtTick <= currentTick)
        {
            intent.Disposition = MovementIntentDisposition.RejectedExpired;
            return false;
        }

        var list = _queuedIntentsForNextTickBySlot.GetOrAdd(intent.BotSlot, _ => new List<MovementIntent>(MaxQueuedIntentsPerSlot));
        lock (list)
        {
            // Deduplicação: se já existe intenção equivalente (mesma Source, Kind e Scope), substitui pela mais recente ou mais prioritária
            int existingIndex = list.FindIndex(i => i.Source == intent.Source && i.Kind == intent.Kind && i.Scope == intent.Scope);
            if (existingIndex >= 0)
            {
                list[existingIndex] = intent;
                intent.Disposition = MovementIntentDisposition.QueuedForNextTick;
                return true;
            }

            if (list.Count >= MaxQueuedIntentsPerSlot)
            {
                Interlocked.Increment(ref _totalDiscardedQueueIntents);
                intent.Disposition = MovementIntentDisposition.RejectedQueueFull;
                EmitIntentTrace(intent.BotSlot, intent.Source, "", intent.Kind.ToString(), "RejectedQueueFull", $"max={MaxQueuedIntentsPerSlot}", dedupByTransition: true);
                float now = CurrentTickTime;
                if (!_lastQueueFullWarnTimeBySlot.TryGetValue(intent.BotSlot, out float lastWarn) || (now - lastWarn) >= 3.0f)
                {
                    _lastQueueFullWarnTimeBySlot[intent.BotSlot] = now;
                    TelemetryLogger?.LogEvent(
                        "ARBITRAGEM - FILA_CHEIA",
                        $"**[QUEUE_LIMIT_EXCEEDED]** Fila do bot {intent.BotName} ({intent.BotSlot}) excedeu {MaxQueuedIntentsPerSlot} intenções. Intenção descartada.");
                }
                return false;
            }

            intent.Disposition = MovementIntentDisposition.QueuedForNextTick;
            list.Add(intent);
        }
        EmitIntentTrace(intent.BotSlot, intent.Source, "", intent.Kind.ToString(), "QUEUED", intent.Reason, dedupByTransition: true);
        return true;
    }

    public bool PublishIntent(MovementIntent intent)
    {
        if (intent == null) return false;

        // Se InternalRoundId não foi preenchido explicitamente e o Arbitrator possui round ativo, vincula-o
        if (intent.InternalRoundId <= 0 && CurrentInternalRoundId > 0)
        {
            intent.InternalRoundId = CurrentInternalRoundId;
        }

        long effectiveRoundId = intent.InternalRoundId > 0 ? intent.InternalRoundId : CurrentInternalRoundId;

        if (CurrentPhase == ArbitrationWindowPhase.Collecting)
        {
            return PublishDuringCollection(intent, CurrentGameTick, effectiveRoundId);
        }

        if (CurrentPhase == ArbitrationWindowPhase.NotStarted)
        {
            return QueueForNextTick(intent, CurrentGameTick, effectiveRoundId, IntentPublishChannel.ExpectedBetweenTicks);
        }

        // Se a fase já é Resolved, Applied ou Closed, chamada genérica para PublishIntent após a resolução é rejeitada (Adendo 5)
        // Em testes unitários de janela de arbitragem (CurrentInternalRoundId > 0), chamadas no mesmo tick após CloseCollectionWindow são UnexpectedAfterResolution.
        // Fora do ciclo de tick (timers/eventos da engine com CurrentGameTick == 0 ou entre ticks), enfileira para o próximo tick.
        var channel = (CurrentInternalRoundId > 0 && intent.GameTick == CurrentGameTick)
            ? IntentPublishChannel.UnexpectedAfterResolution
            : IntentPublishChannel.ExpectedBetweenTicks;
        return QueueForNextTick(intent, CurrentGameTick, effectiveRoundId, channel);
    }

    public void CloseCollectionWindow()
    {
        if (CurrentPhase == ArbitrationWindowPhase.Collecting)
        {
            CurrentPhase = ArbitrationWindowPhase.Resolved;
        }
    }

    public Dictionary<int, ArbitratedMovementDecision> ResolveAllIntents(int gameTick, float currentTime)
    {
        CurrentPhase = ArbitrationWindowPhase.Resolved;
        var decisions = new Dictionary<int, ArbitratedMovementDecision>();

        var allSlots = new HashSet<int>();
        foreach (var kvp in _collectingIntentsBySlot)
        {
            var list = kvp.Value;
            bool hasItems;
            lock (list) { hasItems = list.Count > 0; }
            if (hasItems) allSlots.Add(kvp.Key);
        }
        foreach (var s in _lastDecisionsBySlot.Keys) allSlots.Add(s);

        foreach (int slot in allSlots)
        {
            var decision = CollectAndResolveIntents(slot, gameTick, currentTime);
            if (decision != null)
            {
                decisions[slot] = decision;
            }
        }

        return decisions;
    }

    public void ApplyAllDecisions(
        Dictionary<int, ArbitratedMovementDecision> decisions,
        Func<int, CCSPlayerController?> getPlayer,
        IBotControllerApi? api)
    {
        CurrentPhase = ArbitrationWindowPhase.Applied;
        foreach (var kvp in decisions)
        {
            var controller = getPlayer(kvp.Key);
            ApplyWinningIntent(kvp.Value, controller, api);
        }
    }

    public void EndTick()
    {
        CurrentPhase = ArbitrationWindowPhase.Closed;
    }

    /// <summary>
    /// Etapa 1 (Pura/Determinística): Coleta todas as intenções publicadas para o bot no tick atual,
    /// aplica hierarquia de prioridades e histerese anti-flip-flop e devolve a decisão vencedora.
    /// </summary>
    private static int CompareMovementIntents(MovementIntent a, MovementIntent b)
    {
        int srcCmp = ((int)a.Source).CompareTo((int)b.Source);
        if (srcCmp != 0) return srcCmp;

        int tickCmp = b.GameTick.CompareTo(a.GameTick);
        if (tickCmp != 0) return tickCmp;

        int aStop = a.Source == MovementIntentSource.CounterStrafe
            ? (a.IsStopping ? 0 : 1)
            : (a.IsStopping ? 1 : 0);
        int bStop = b.Source == MovementIntentSource.CounterStrafe
            ? (b.IsStopping ? 0 : 1)
            : (b.IsStopping ? 1 : 0);
        return aStop.CompareTo(bStop);
    }

    private static void StableInsertionSort(List<MovementIntent> list)
    {
        int count = list.Count;
        for (int i = 1; i < count; i++)
        {
            var key = list[i];
            int j = i - 1;
            // Comparação estrita (> 0) preserva ordem relativa em empates (equivalente a OrderBy estável).
            while (j >= 0 && CompareMovementIntents(list[j], key) > 0)
            {
                list[j + 1] = list[j];
                j--;
            }
            list[j + 1] = key;
        }
    }

    public ArbitratedMovementDecision? CollectAndResolveIntents(int botSlot, int gameTick, float currentTime)
    {
        lock (_resolveScratchLock)
        {
            var candidates = _candidateBuffer;
            candidates.Clear();

            var activeBombState = GetActiveBombObjectiveState?.Invoke();
            bool hasActiveBombRev = activeBombState != null && activeBombState.ObjectiveRevision != Guid.Empty;
            Guid activeBombRev = hasActiveBombRev ? activeBombState!.ObjectiveRevision : Guid.Empty;

            if (_collectingIntentsBySlot.TryGetValue(botSlot, out var rawList))
            {
                lock (rawList)
                {
                    int rawCount = rawList.Count;
                    for (int i = 0; i < rawCount; i++)
                    {
                        var intent = rawList[i];
                        if ((intent.ExpiresAtTime > 0f && currentTime > intent.ExpiresAtTime) ||
                            (intent.ExpiresAtTick > 0 && gameTick > intent.ExpiresAtTick))
                        {
                            continue;
                        }
                        if (hasActiveBombRev &&
                            intent.Source == MovementIntentSource.BombObjective &&
                            intent.ObjectiveRevision != Guid.Empty &&
                            intent.ObjectiveRevision != activeBombRev)
                        {
                            continue;
                        }
                        candidates.Add(intent);
                    }
                    rawList.Clear();
                }
            }

            bool isTransitYieldActive = IsTransitYieldCooldownActive(botSlot, currentTime);

            if (candidates.Count == 0)
            {
                // Se houver decisão anterior ainda dentro da janela de expiração e com histerese ativa, preserva
                if (_lastDecisionsBySlot.TryGetValue(botSlot, out var prevDec) &&
                    prevDec.WinningIntent.ExpiresAtTime > currentTime &&
                    (gameTick - prevDec.GameTick) <= Config.ArbitrationHysteresisTicks &&
                    prevDec.WinningIntent.Source <= MovementIntentSource.TradeSpacing &&
                    !(isTransitYieldActive && prevDec.WinningIntent.Source == MovementIntentSource.TradeSpacing))
                {
                    _hysteresisReappliedCountBySource.AddOrUpdate(prevDec.WinningIntent.Source, 1, (_, cur) => cur + 1);
                    return new ArbitratedMovementDecision
                    {
                        BotSlot = botSlot,
                        GameTick = gameTick,
                        WinningIntent = prevDec.WinningIntent,
                        SuppressedIntents = EmptySuppressedIntents,
                        HysteresisPreservedPreviousWinner = true
                    };
                }
                return null;
            }

            // Se o slot possui MovementAuthorityLease ativo (Opening Route Canary) e estamos em modo isolado,
            // suprime todas as intenções concorrentes que não sejam do Canary (Path A - Ownership autoritativo)
            if (LeaseManager != null && LeaseManager.IsSlotLeasedByCanary(botSlot) &&
                LeaseManager.GetIsolationMode() != CanaryIsolationMode.BaselineNoIsolation)
            {
                var canaryCandidates = _canaryBuffer;
                canaryCandidates.Clear();
                int activeRound = LeaseManager.ActiveLease?.RoundId ?? 1;

                for (int i = 0; i < candidates.Count; i++)
                {
                    var cand = candidates[i];
                    if (cand.Reason.StartsWith("OpeningCanary", StringComparison.OrdinalIgnoreCase))
                    {
                        canaryCandidates.Add(cand);
                    }
                    else
                    {
                        LeaseManager.AllowCompetingWriter(
                            activeRound,
                            botSlot,
                            gameTick,
                            $"Arbitrator:{cand.Source}",
                            $"{cand.Kind}:{cand.Reason}");
                        float[] compGoal = (cand.GoalX.HasValue && cand.GoalY.HasValue && cand.GoalZ.HasValue)
                            ? new[] { MathF.Round(cand.GoalX.Value, 1), MathF.Round(cand.GoalY.Value, 1), MathF.Round(cand.GoalZ.Value, 1) }
                            : Array.Empty<float>();
                        LeaseManager.RecordGoalWriteAudit(
                            writerId: $"Arbitrator:{cand.Source}",
                            tick: gameTick,
                            roundId: activeRound,
                            botSlot: botSlot,
                            tickPhase: "ARBITRATION_COLLECT",
                            previousGoal: Array.Empty<float>(),
                            newGoal: compGoal,
                            reason: $"{cand.Kind}:{cand.Reason}",
                            leaseActive: true,
                            writeAccepted: false,
                            writeSuppressed: true);
                    }
                }

                if (canaryCandidates.Count == 0)
                {
                    candidates.Clear();
                    canaryCandidates.Clear();
                    return null;
                }
                candidates.Clear();
                for (int i = 0; i < canaryCandidates.Count; i++) candidates.Add(canaryCandidates[i]);
                canaryCandidates.Clear();
            }

            if (IsUtilityThrowActiveSlot?.Invoke(botSlot) == true)
            {
                candidates.Clear();
                Interlocked.Increment(ref _utilityThrowSkippedTicks);
                return null;
            }

            // Item 2: Durante trânsito ativo de TacticalNavigation (9), TradeSpacing nunca pode emitir HoldStop,
            // e durante cooldown de yield anti-stall TradeSpacing (6) / MicroMove (8) cedem para TacticalNavigation (9).
            bool hasActiveForwardTacticalNav = false;
            for (int i = 0; i < candidates.Count; i++)
            {
                var c = candidates[i];
                if (c.Source == MovementIntentSource.TacticalNavigation &&
                    c.Kind == MovementCommandKind.NavigateNavMesh &&
                    !c.IsStopping &&
                    c.GoalX.HasValue)
                {
                    hasActiveForwardTacticalNav = true;
                    break;
                }
            }

            if (hasActiveForwardTacticalNav)
            {
                var filtered = _filteredBuffer;
                filtered.Clear();
                for (int i = 0; i < candidates.Count; i++)
                {
                    var c = candidates[i];
                    if (c.Source == MovementIntentSource.TradeSpacing && (c.Kind == MovementCommandKind.HoldStop || c.IsStopping))
                    {
                        continue;
                    }
                    if (isTransitYieldActive &&
                        (c.Source == MovementIntentSource.TradeSpacing || c.Source == MovementIntentSource.MicroMove) &&
                        !c.Reason.Contains("Combat", StringComparison.OrdinalIgnoreCase) &&
                        !c.Reason.Contains("CounterStrafe", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    filtered.Add(c);
                }

                if (filtered.Count > 0)
                {
                    candidates.Clear();
                    for (int i = 0; i < filtered.Count; i++) candidates.Add(filtered[i]);
                }
                filtered.Clear();
            }

            // Ordena deterministicamente: menor Source (maior prioridade) -> comando mais recente -> HoldStop vence em CounterStrafe, não-StandStill nas demais
            if (candidates.Count > 1)
            {
                StableInsertionSort(candidates);
            }

            for (int i = 0; i < candidates.Count; i++)
            {
                _publishedCountBySource.AddOrUpdate(candidates[i].Source, 1, (_, cur) => cur + 1);
            }

            var winner = candidates[0];
            bool hysteresisUsed = false;

            // Histerese anti-flip-flop: se havia um vencedor recente de prioridade próxima e ainda válido,
            // evita alternar entre MicroMove e TacticalNavigation a cada 1 tick se o vencedor atual for de baixa prioridade.
            if (_lastDecisionsBySlot.TryGetValue(botSlot, out var lastDec) &&
                lastDec.WinningIntent.ExpiresAtTime > currentTime &&
                (gameTick - lastDec.GameTick) < Config.ArbitrationHysteresisTicks)
            {
                var prevWinner = lastDec.WinningIntent;
                bool suppressPrevYielded = isTransitYieldActive &&
                    hasActiveForwardTacticalNav &&
                    (prevWinner.Source == MovementIntentSource.TradeSpacing || prevWinner.Source == MovementIntentSource.MicroMove);
                if (!suppressPrevYielded && (int)prevWinner.Source < (int)winner.Source)
                {
                    winner = prevWinner;
                    hysteresisUsed = true;
                }
            }

            int suppressedCount = 0;
            for (int i = 0; i < candidates.Count; i++)
            {
                if (!ReferenceEquals(candidates[i], winner)) suppressedCount++;
            }

            List<MovementIntent> suppressed = suppressedCount == 0
                ? EmptySuppressedIntents
                : new List<MovementIntent>(suppressedCount);
            MovementIntent? macroNav = null;
            MovementIntent? lookOnlyOverlay = null;
            bool needMacroNav = (winner.Source == MovementIntentSource.MicroMove ||
                                 winner.Source == MovementIntentSource.TradeSpacing ||
                                 winner.Source == MovementIntentSource.CounterStrafe) &&
                                !winner.IsStopping &&
                                !winner.GoalX.HasValue;
            bool needLookOverlay = !winner.LookX.HasValue && winner.Source == MovementIntentSource.CounterStrafe;

            if (suppressedCount > 0)
            {
                for (int i = 0; i < candidates.Count; i++)
                {
                    var cand = candidates[i];
                    if (ReferenceEquals(cand, winner)) continue;
                    suppressed.Add(cand);
                    _suppressedByWinnerWriter.AddOrUpdate((cand.Source, winner.Source), 1, (_, cur) => cur + 1);
                    EmitIntentTrace(cand.BotSlot, cand.Source, winner.Source.ToString(), cand.Kind.ToString(), "SuppressedByHigherPriority", cand.Reason, dedupByTransition: true);
                    if (needMacroNav && macroNav == null &&
                        cand.Source == MovementIntentSource.TacticalNavigation &&
                        !cand.IsStopping &&
                        cand.Kind == MovementCommandKind.NavigateNavMesh &&
                        cand.GoalX.HasValue && cand.GoalY.HasValue && cand.GoalZ.HasValue)
                    {
                        macroNav = cand;
                    }
                    if (needLookOverlay && lookOnlyOverlay == null &&
                        cand.Source == MovementIntentSource.EmergencyFallback &&
                        string.Equals(cand.Reason, "ImmediateThreatLookOnly", StringComparison.Ordinal) &&
                        cand.LookX.HasValue && cand.LookY.HasValue && cand.LookZ.HasValue)
                    {
                        lookOnlyOverlay = cand;
                    }
                }
            }

            candidates.Clear();

            if (hysteresisUsed)
            {
                _hysteresisReappliedCountBySource.AddOrUpdate(winner.Source, 1, (_, cur) => cur + 1);
            }
            else
            {
                _directWinCountBySource.AddOrUpdate(winner.Source, 1, (_, cur) => cur + 1);
            }

            // AUTH-02: preserva LookX/Y/Z de ImmediateThreatLookOnly quando CounterStrafe vence no mesmo tick (sem perder brake/stop).
            if (lookOnlyOverlay != null && macroNav == null)
            {
                winner = new MovementIntent
                {
                    InternalRoundId = winner.InternalRoundId,
                    BotSlot = winner.BotSlot,
                    BotName = winner.BotName,
                    GameTick = winner.GameTick,
                    CurrentTime = winner.CurrentTime,
                    CreatedAtTick = winner.CreatedAtTick,
                    EarliestApplicableTick = winner.EarliestApplicableTick,
                    ExpiresAtTick = winner.ExpiresAtTick,
                    ExpiresAtTime = winner.ExpiresAtTime,
                    IntentId = winner.IntentId,
                    TrajectoryId = winner.TrajectoryId,
                    StepIndex = winner.StepIndex,
                    CommandGeneration = winner.CommandGeneration,
                    LogicalActionId = winner.LogicalActionId,
                    Disposition = winner.Disposition,
                    Source = winner.Source,
                    Kind = winner.Kind,
                    Scope = winner.Scope,
                    Reason = winner.Reason,
                    GoalX = winner.GoalX,
                    GoalY = winner.GoalY,
                    GoalZ = winner.GoalZ,
                    UseUsercmdVelocity = winner.UseUsercmdVelocity,
                    ForwardMove = winner.ForwardMove,
                    SideMove = winner.SideMove,
                    Buttons = winner.Buttons,
                    ButtonsDurationMs = winner.ButtonsDurationMs,
                    Hurry = winner.Hurry,
                    Sneak = winner.Sneak,
                    IsStopping = winner.IsStopping,
                    IsHoldAuthorized = winner.IsHoldAuthorized,
                    ExpectedMovement = winner.ExpectedMovement,
                    WaitDurationSeconds = winner.WaitDurationSeconds,
                    LookX = lookOnlyOverlay.LookX,
                    LookY = lookOnlyOverlay.LookY,
                    LookZ = lookOnlyOverlay.LookZ,
                    LookDuration = lookOnlyOverlay.LookDuration,
                    LookTolerance = lookOnlyOverlay.LookTolerance,
                    ClearLookIfClose = lookOnlyOverlay.ClearLookIfClose
                };
            }

            // Preserva GoalPosition macro de TacticalNavigation quando MicroMove/TradeSpacing/CounterStrafe atua em paralelo
            if (macroNav != null)
            {
                winner = new MovementIntent
                {
                    InternalRoundId = winner.InternalRoundId,
                    BotSlot = winner.BotSlot,
                    BotName = winner.BotName,
                    GameTick = winner.GameTick,
                    CurrentTime = winner.CurrentTime,
                    CreatedAtTick = winner.CreatedAtTick,
                    EarliestApplicableTick = winner.EarliestApplicableTick,
                    ExpiresAtTick = winner.ExpiresAtTick,
                    ExpiresAtTime = winner.ExpiresAtTime,
                    IntentId = winner.IntentId,
                    TrajectoryId = winner.TrajectoryId,
                    StepIndex = winner.StepIndex,
                    CommandGeneration = winner.CommandGeneration,
                    LogicalActionId = winner.LogicalActionId,
                    Disposition = winner.Disposition,
                    Source = winner.Source,
                    Kind = winner.Kind,
                    Scope = MovementScope.MacroNavigation,
                    Reason = winner.Reason,
                    GoalX = macroNav.GoalX,
                    GoalY = macroNav.GoalY,
                    GoalZ = macroNav.GoalZ,
                    UseUsercmdVelocity = winner.UseUsercmdVelocity,
                    ForwardMove = winner.ForwardMove,
                    SideMove = winner.SideMove,
                    Buttons = winner.Buttons,
                    ButtonsDurationMs = winner.ButtonsDurationMs,
                    Hurry = macroNav.Hurry,
                    Sneak = macroNav.Sneak,
                    LookX = macroNav.LookX,
                    LookY = macroNav.LookY,
                    LookZ = macroNav.LookZ,
                    LookDuration = macroNav.LookDuration,
                    LookTolerance = macroNav.LookTolerance,
                    ClearLookIfClose = macroNav.ClearLookIfClose
                };
            }
            Interlocked.Increment(ref _totalResolvedIntents);
            if (suppressedCount > 0)
            {
                Interlocked.Add(ref _totalConflictsSuppressed, suppressedCount);
            }

            var decision = new ArbitratedMovementDecision
            {
                BotSlot = botSlot,
                GameTick = gameTick,
                WinningIntent = winner,
                SuppressedIntents = suppressed,
                HysteresisPreservedPreviousWinner = hysteresisUsed
            };

            _lastDecisionsBySlot[botSlot] = decision;
            return decision;
        }
    }

    public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api)
    {
        if (_activeUsercmdHandleBySlot.TryRemove(slot, out long oldHandle) && oldHandle != 0 && api != null)
        {
            try
            {
                api.CancelUsercmdMovement(slot, oldHandle);
                Interlocked.Increment(ref _usercmdCancelledCleanlyCount);
            }
            catch { }
        }
    }

    /// <summary>
    /// Etapa 2 (Única Autoridade de Escrita no Bot): Aplica a intenção vencedora exatamente 1 vez por bot e por tick.
    /// </summary>
    public bool ApplyWinningIntent(
        ArbitratedMovementDecision decision,
        CCSPlayerController? controller,
        IBotControllerApi? api)
    {
        if (decision == null) return false;

        int slot = decision.BotSlot;
        int tick = decision.GameTick;

        if (IsFreezeTimeThisTick || NativeCcsBotLocomotionBridge.IsFreezeTimeActive)
        {
            Interlocked.Increment(ref _freezeTimeMovementSuppressedCount);
            CancelActiveUsercmdMovement(slot, api);
            return false;
        }

        if (IsUtilityThrowActiveSlot?.Invoke(slot) == true)
        {
            CancelActiveUsercmdMovement(slot, api);
            return false;
        }

        // Garante aplicação exatamente 1 vez por bot e por tick (Regra 4)
        if (_lastAppliedTickBySlot.TryGetValue(slot, out int prevTick) && prevTick == tick)
        {
            _sameTickSkippedCountBySource.AddOrUpdate(decision.WinningIntent.Source, 1, (_, cur) => cur + 1);
            return false;
        }
        _lastAppliedTickBySlot[slot] = tick;
        decision.AppliedToEngine = true;
        Interlocked.Increment(ref _totalApplications);

        var intent = decision.WinningIntent;
        _appliedCountBySource.AddOrUpdate(intent.Source, 1, (_, cur) => cur + 1);

        // Log de auditoria quando há conflito real suprimido (ex.: MicroMove vs Unstuck ou Hold vs Objective)
        if (decision.SuppressedIntents.Count > 0 && TelemetryLogger != null && TelemetryLogger.IsEnabled)
        {
            bool hasDistinctSourceConflict = false;
            var sups = decision.SuppressedIntents;
            for (int i = 0; i < sups.Count; i++)
            {
                if (sups[i].Source != intent.Source)
                {
                    hasDistinctSourceConflict = true;
                    break;
                }
            }
            if (hasDistinctSourceConflict)
            {
                float now = intent.CurrentTime;
                if (!_lastConflictLogTimeBySlot.TryGetValue(slot, out float lastLog) || (now - lastLog) >= 2.5f)
                {
                    _lastConflictLogTimeBySlot[slot] = now;
                    string suppressedSummary = string.Join(", ", sups.Select(s => $"{s.Source}:{s.Kind}({s.Reason})"));
                    TelemetryLogger.LogEvent(
                        "ARBITRAGEM - MOVIMENTO",
                        $"**{intent.BotName}** (`slot={slot}`, `tick={tick}`): Vencedor=`{intent.Source}:{intent.Kind}` (`{intent.Reason}`) | Suprimidos=[`{suppressedSummary}`] | Histerese=`{decision.HysteresisPreservedPreviousWinner}`");
                }
            }
        }

        if (controller == null || !controller.IsValid || !controller.PawnIsAlive)
        {
            return true;
        }

        var pawn = controller.PlayerPawn.Value;
        var bot = pawn?.Bot;
        if (pawn == null || bot == null) return true;

        if (pawn.AbsOrigin != null)
        {
            bool hasTacticalTransit = intent.Source == MovementIntentSource.TacticalNavigation;
            if (!hasTacticalTransit)
            {
                var sups = decision.SuppressedIntents;
                for (int i = 0; i < sups.Count; i++)
                {
                    var s = sups[i];
                    if (s.Source == MovementIntentSource.TacticalNavigation && !s.IsStopping && s.Kind == MovementCommandKind.NavigateNavMesh)
                    {
                        hasTacticalTransit = true;
                        break;
                    }
                }
            }
            ObserveTransitProgressAndEvaluateYield(
                slot,
                pawn.AbsOrigin.X,
                pawn.AbsOrigin.Y,
                hasTacticalTransit,
                bot.IsEnemyVisible,
                intent.Source,
                intent.CurrentTime);
        }

        bool isBombDefuseLock = intent.Source == MovementIntentSource.BombObjective &&
            (intent.Buttons & BotLocomotionDriver.IN_USE) != 0UL &&
            (string.Equals(intent.Reason, "CT_DefuseObjective", StringComparison.Ordinal) ||
             intent.Kind == MovementCommandKind.HoldStop ||
             intent.IsStopping);

        // Frente A: Look-only anti-flash overlay (nunca bloqueia combate, C4, unstuck, counter-strafe ou humanos).
        bool hasAntiFlashLook = false;
        AntiFlashLookOverride antiFlashOv = default;
        if (controller.IsBot && TryGetAntiFlashLookOverride(slot, intent.CurrentTime, out antiFlashOv))
        {
            bool isDefusingPhysically = false;
            bool isArmingC4Physically = false;
            try
            {
                isDefusingPhysically = pawn.IsDefusing;
                var activeWpAf = pawn.WeaponServices?.ActiveWeapon.Value;
                if (activeWpAf != null && string.Equals(activeWpAf.DesignerName, "weapon_c4", StringComparison.OrdinalIgnoreCase))
                {
                    var c4Af = activeWpAf.As<CC4>();
                    isArmingC4Physically = c4Af != null && c4Af.IsValid && c4Af.StartedArming;
                }
            }
            catch { }

            if (bot.IsEnemyVisible || isBombDefuseLock || isDefusingPhysically || isArmingC4Physically ||
                string.Equals(intent.Reason, "SpotHold_CombatTurn", StringComparison.Ordinal) ||
                intent.Source is MovementIntentSource.RoundLifecycle or MovementIntentSource.BombObjective or MovementIntentSource.Unstuck or MovementIntentSource.CounterStrafe)
            {
                bot.InhibitLookAroundTimestamp = 0f;
                string intReason = bot.IsEnemyVisible ? "ENEMY_VISIBLE"
                    : (isBombDefuseLock || isDefusingPhysically) ? "DEFUSE_LOCK"
                    : isArmingC4Physically ? "PLANT_ARMING"
                    : string.Equals(intent.Reason, "SpotHold_CombatTurn", StringComparison.Ordinal) ? "COMBAT_TURN"
                    : $"PREEMPTED_BY_{intent.Source}";
                var prevDiag = _antiFlashDiagBySlot.TryGetValue(slot, out var exDiag)
                    ? exDiag
                    : new AntiFlashDiagSnapshot(slot, antiFlashOv.TaskId, 0, false, string.Empty, string.Empty, 0f);
                _antiFlashDiagBySlot[slot] = prevDiag with
                {
                    TaskId = antiFlashOv.TaskId,
                    Preempted = true,
                    InterruptReason = intReason,
                    WinningWriter = $"{intent.Source}:{intent.Kind}({intent.Reason})",
                    LastAppliedTime = intent.CurrentTime
                };
                _antiFlashLookBySlot.TryRemove(slot, out _);
                hasAntiFlashLook = false;
            }
            else
            {
                hasAntiFlashLook = true;
            }
        }

        bool isLeasedCanary = LeaseManager != null && LeaseManager.IsSlotLeasedByCanary(slot);
        var isolationMode = LeaseManager?.GetIsolationMode() ?? CanaryIsolationMode.LeaseIsolated;

        if (isLeasedCanary && isolationMode != CanaryIsolationMode.BaselineNoIsolation &&
            !intent.Reason.StartsWith("OpeningCanary", StringComparison.OrdinalIgnoreCase))
        {
            int activeRound = LeaseManager?.ActiveLease?.RoundId ?? 1;
            float[] compGoal = (intent.GoalX.HasValue && intent.GoalY.HasValue && intent.GoalZ.HasValue)
                ? new[] { MathF.Round(intent.GoalX.Value, 1), MathF.Round(intent.GoalY.Value, 1), MathF.Round(intent.GoalZ.Value, 1) }
                : Array.Empty<float>();
            LeaseManager?.RecordGoalWriteAudit(
                writerId: $"Arbitrator:{intent.Source}",
                tick: tick,
                roundId: activeRound,
                botSlot: slot,
                tickPhase: "APPLY_WINNING_INTENT",
                previousGoal: new[] { MathF.Round(bot.GoalPosition[0], 1), MathF.Round(bot.GoalPosition[1], 1), MathF.Round(bot.GoalPosition[2], 1) },
                newGoal: compGoal,
                reason: $"SUPPRESSED_NON_CANARY:{intent.Kind}:{intent.Reason}",
                leaseActive: true,
                writeAccepted: false,
                writeSuppressed: true);
            return false;
        }

        if (isLeasedCanary && intent.GoalX.HasValue && intent.GoalY.HasValue && intent.GoalZ.HasValue)
        {
            LeaseManager?.RecordGoalWriteAudit(
                writerId: "OPENING_ROUTE_CANARY",
                tick: tick,
                roundId: LeaseManager?.ActiveLease?.RoundId ?? 1,
                botSlot: slot,
                tickPhase: "APPLY_WINNING_INTENT",
                previousGoal: new[] { MathF.Round(bot.GoalPosition[0], 1), MathF.Round(bot.GoalPosition[1], 1), MathF.Round(bot.GoalPosition[2], 1) },
                newGoal: new[] { MathF.Round(intent.GoalX.Value, 1), MathF.Round(intent.GoalY.Value, 1), MathF.Round(intent.GoalZ.Value, 1) },
                reason: intent.Reason,
                leaseActive: true,
                writeAccepted: true,
                writeSuppressed: false);
        }

        // 1. Gerencia UsercmdMovement ativo via BotControllerApi (Proibido UsercmdVector contínuo no Canary - Seção 6)
        // Usa UpdateUsercmdMovement quando o handle já existe para preservar continuidade física sem recriação tick-a-tick.
        bool usercmdDrivenThisTick = false;
        if (intent.UseUsercmdVelocity && !isBombDefuseLock && !isLeasedCanary && api != null)
        {
            usercmdDrivenThisTick = true;
            // Clamp de velocidade 2D máxima (Bug 10: impede somar vetores artificiais > 250 u/s)
            float fMove = intent.ForwardMove;
            float sMove = intent.SideMove;
            float mag = MathF.Sqrt(fMove * fMove + sMove * sMove);
            if (mag > Config.MaxArtificialSpeed2D && mag > 0.001f)
            {
                float scale = Config.MaxArtificialSpeed2D / mag;
                fMove *= scale;
                sMove *= scale;
            }

            if (intent.Source == MovementIntentSource.MicroMove && (MathF.Abs(fMove) > 1.0f || MathF.Abs(sMove) > 1.0f))
            {
                Interlocked.Increment(ref _effectiveOnnxDeltaAppliedCount);
            }

            bool updatedInPlace = false;
            if (_activeUsercmdHandleBySlot.TryGetValue(slot, out long oldHandle) && oldHandle != 0)
            {
                try
                {
                    api.UpdateUsercmdMovement(slot, oldHandle, fMove, sMove);
                    Interlocked.Increment(ref _usercmdUpdatedInPlaceCount);
                    updatedInPlace = true;
                }
                catch
                {
                    try { api.CancelUsercmdMovement(slot, oldHandle); } catch { }
                    _activeUsercmdHandleBySlot.TryRemove(slot, out _);
                }
            }

            if (!updatedInPlace)
            {
                try
                {
                    long newHandle = api.StartUsercmdMovement(slot, fMove, sMove);
                    _activeUsercmdHandleBySlot[slot] = newHandle;
                    Interlocked.Increment(ref _usercmdRecreatedCount);
                }
                catch { }
            }
        }

        // 2. Aplica botões (IN_JUMP, IN_DUCK, IN_SPEED, IN_USE) unificados via UnifiedJumpPolicy (Item 08)
        bool isStepUpCanary = isLeasedCanary &&
                              (intent.Buttons & UnifiedJumpPolicy.InJumpMask) != 0 &&
                              intent.Reason.Contains("TransitionStepUpJumpPulse", StringComparison.Ordinal);

        JumpAuthorizationToken? jumpToken = JumpPolicy.GetValidToken(slot, tick);
        if (jumpToken == null && isStepUpCanary)
        {
            float tx = pawn.AbsOrigin?.X ?? 0f;
            float ty = pawn.AbsOrigin?.Y ?? 0f;
            float tz = pawn.AbsOrigin?.Z ?? 0f;
            jumpToken = new JumpAuthorizationToken(
                "canary_route",
                intent.Reason,
                tick / 44,
                JumpNeedKind.StepUp,
                tx, ty, tz,
                160.0f,
                intent.GoalX ?? tx,
                intent.GoalY ?? ty,
                intent.GoalZ ?? tz,
                tick + 16,
                IsCommittedEscape: false);
        }
        else if (jumpToken == null && !isLeasedCanary && (intent.Buttons & UnifiedJumpPolicy.InJumpMask) != 0)
        {
            string r = intent.Reason ?? string.Empty;
            bool explicitTransition = r.Contains("StepUp", StringComparison.OrdinalIgnoreCase)
                || r.Contains("TransitionStepUp", StringComparison.OrdinalIgnoreCase);
            bool gapTransition = r.Contains("GapTraverse", StringComparison.OrdinalIgnoreCase)
                || r.Contains("WindowToMid", StringComparison.OrdinalIgnoreCase);
            float tx = pawn.AbsOrigin?.X ?? 0f;
            float ty = pawn.AbsOrigin?.Y ?? 0f;
            float tz = pawn.AbsOrigin?.Z ?? 0f;
            bool hasVerticalStep = intent.GoalZ.HasValue && pawn.AbsOrigin != null && (intent.GoalZ.Value - pawn.AbsOrigin.Z) >= 20.0f;

            if (explicitTransition || gapTransition || (intent.Source != MovementIntentSource.MicroMove && hasVerticalStep))
            {
                jumpToken = new JumpAuthorizationToken(
                    "tactical_route",
                    explicitTransition ? "step_up" : (gapTransition ? "gap_traverse" : "vertical_step"),
                    tick / UnifiedJumpPolicy.DefaultCooldownTicks,
                    gapTransition ? JumpNeedKind.GapTraverse : JumpNeedKind.StepUp,
                    tx, ty, tz,
                    140.0f,
                    intent.GoalX ?? tx,
                    intent.GoalY ?? ty,
                    intent.GoalZ ?? tz,
                    tick + 16,
                    IsCommittedEscape: false);
            }
        }

        ulong effectiveButtons = intent.Buttons;
        bool allowSingleCanaryJumpPulse = false;

        if (isBombDefuseLock)
        {
            // PROVEN in CS2 DIAG_MATRIX: never force IN_DUCK during defuse lock — keep strictly IN_USE (32).
            effectiveButtons = FilterDefuseLockButtons(effectiveButtons, allowStableCrouch: false);
        }
        else if ((intent.Buttons & UnifiedJumpPolicy.InJumpMask) != 0)
        {
            Interlocked.Increment(ref _totalJumpsRequested);
            bool onGround = true;
            bool onLadder = false;
            try
            {
                onGround = (pawn.Flags & 1u) != 0u;
                onLadder = pawn.ActualMoveType == MoveType_t.MOVETYPE_LADDER;
            }
            catch { }

            var jumpDecision = JumpPolicy.Evaluate(
                slot,
                intent.Buttons,
                jumpToken,
                pawn.AbsOrigin?.X ?? 0f,
                pawn.AbsOrigin?.Y ?? 0f,
                pawn.AbsOrigin?.Z ?? 0f,
                onGround,
                onLadder,
                bot.IsEnemyVisible,
                landingClear: true,
                tick);

            effectiveButtons = jumpDecision.EffectiveButtons;
            if (jumpDecision.Allowed)
            {
                Interlocked.Increment(ref _totalJumpsAllowed);
                Interlocked.Increment(ref _jumpPhysicalAuthorizedCount);
                if (isLeasedCanary)
                {
                    allowSingleCanaryJumpPulse = true;
                    _lastCanaryJumpTickBySlot[slot] = tick;
                    _unconsumedAppliedCanaryJumpTickBySlot[slot] = tick;
                }
                else
                {
                    _lastNonCanaryJumpTickBySlot[slot] = tick;
                }
            }
            else
            {
                Interlocked.Increment(ref _totalJumpsSuppressed);
                if (jumpDecision.ShouldSuppressNativeJump && api != null)
                {
                    try
                    {
                        api.SuppressUsercmd(slot, UnifiedJumpPolicy.InJumpMask, 120);
                        Interlocked.Increment(ref _totalNativeJumpSuppressionsSent);
                    }
                    catch { }
                }
            }
        }

        if (effectiveButtons != 0UL && api != null)
        {
            try
            {
                int durMs = allowSingleCanaryJumpPulse ? 32 : Math.Clamp(intent.ButtonsDurationMs, 50, 1000);
                api.InjectUsercmd(slot, effectiveButtons, durMs);
                _lastButtonsBySlot[slot] = (intent.Buttons, effectiveButtons, tick, durMs, intent.Reason ?? string.Empty);
                if ((effectiveButtons & UnifiedJumpPolicy.InJumpMask) != 0)
                {
                    Interlocked.Increment(ref _jumpPhysicalAppliedCount);
                    _pendingJumpAirborneCheckTickBySlot[slot] = tick;
                }
            }
            catch { }
        }
        else if (isBombDefuseLock || intent.Source == MovementIntentSource.BombObjective)
        {
            _lastButtonsBySlot[slot] = (intent.Buttons, effectiveButtons, tick, 0, intent.Reason ?? string.Empty);
        }

        // V02: Observação física de saída do solo e aterrissagem após salto aplicado
        try
        {
            bool curOnGround = (pawn.Flags & 1u) != 0u;
            ObservePhysicalJumpGroundState(slot, tick, curOnGround);
        }
        catch { }

        // V01: Snapshot do último vencedor efetivamente aplicado por slot
        bool hadPrevApplied = _lastAppliedBySlot.TryGetValue(slot, out var prevApplied);
        string reasonStr = intent.Reason ?? string.Empty;
        _lastAppliedBySlot[slot] = new AppliedIntentSnapshot(
            slot,
            intent.Source,
            intent.Kind,
            reasonStr,
            tick,
            intent.CurrentTime,
            intent.ExpiresAtTime,
            intent.CommandGeneration,
            intent.GoalX,
            intent.GoalY,
            intent.GoalZ,
            intent.IsStopping,
            intent.IsHoldAuthorized,
            intent.ExpectedMovement,
            AppliedToEngine: true);
        if (OnArbitrationTransition != null &&
            (!hadPrevApplied || prevApplied.WinningSource != intent.Source || prevApplied.WinningKind != intent.Kind || prevApplied.IsStopping != intent.IsStopping))
        {
            OnArbitrationTransition(slot, intent.Source.ToString(), $"{intent.Kind}:{reasonStr}", intent.IsStopping, intent.CurrentTime, tick);
        }

        // 3. Aplica parada ou liberação no CCSBot
        if (!isBombDefuseLock && (intent.Kind == MovementCommandKind.HoldStop || intent.IsStopping))
        {
            Telemetry.MovementWriteAudit.RecordIsStoppingWrite(slot, "MOVEMENT_ARBITRATOR_WINNER", true, authorized: true, path: "MovementArbitrator.ApplyWinner");
            bot.IsStopping = true;
            float waitDur = Math.Max(0.10f, intent.WaitDurationSeconds);
            bot.WaitTimer.Duration = waitDur;
            bot.WaitTimer.Timestamp = intent.CurrentTime + waitDur;
            bool silenceNativeForHold =
                string.Equals(intent.Reason, "UtilityTaskStabilizeBrake", StringComparison.Ordinal) ||
                (!bot.IsEnemyVisible &&
                 intent.Kind == MovementCommandKind.HoldStop &&
                 intent.IsHoldAuthorized &&
                 intent.Reason != null &&
                 (intent.Reason.StartsWith("TimedHold(", StringComparison.Ordinal) ||
                  (intent.Reason.StartsWith("SpotHold_", StringComparison.Ordinal) &&
                   !string.Equals(intent.Reason, "SpotHold_CombatTurn", StringComparison.Ordinal))));
            if (silenceNativeForHold && pawn.AbsOrigin != null)
            {
                NativeCcsBotLocomotionBridge.SilenceNativePathingForUtilityBrake(bot, intent.CurrentTime, pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z);
            }
        }
        else
        {
            Telemetry.MovementWriteAudit.RecordIsStoppingWrite(slot, "MOVEMENT_ARBITRATOR_WINNER", false, authorized: true, path: "MovementArbitrator.ApplyWinner");
            bot.IsStopping = false;
            bot.WaitTimer.Duration = 0f;
            bot.WaitTimer.Timestamp = 0f;
        }

        // 4. Aplica GoalPosition e Repath no NavMesh apenas se Scope não for LocalMicroMove e não for TeamDeparturePassiveHold
        if (intent.Scope != MovementScope.LocalMicroMove && intent.Source != MovementIntentSource.TeamDeparturePassiveHold)
        {
            if (intent.GoalX.HasValue && intent.GoalY.HasValue && intent.GoalZ.HasValue)
            {
                var rawGoal = new Vector(intent.GoalX.Value, intent.GoalY.Value, intent.GoalZ.Value);
                Vector? currentOrigin = pawn.AbsOrigin;
                Vector worldGoal = rawGoal;

                if (intent.GoalCoordinateSpace != SuggestedGoalCoordinateSpace.WorldAbsolute &&
                    intent.GoalCoordinateSpace != SuggestedGoalCoordinateSpace.None &&
                    currentOrigin != null)
                {
                    float botYaw = pawn.EyeAngles?.Y ?? 0.0f;
                    worldGoal = MapPlayableBounds.TransformSuggestedGoalToWorld(rawGoal, intent.GoalCoordinateSpace, currentOrigin, botYaw);
                }

                var valResult = MapPlayableBounds.ValidateGoal(worldGoal, currentOrigin, null, $"{intent.Source}:{intent.Kind}");
                if (valResult.IsValid)
                {
                    if (isLeasedCanary && !intent.IsStopping &&
                        (isolationMode == CanaryIsolationMode.LeaseIsolated || isolationMode == CanaryIsolationMode.ExternalPluginsDisabled))
                    {
                        NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                            controller,
                            bot,
                            slot,
                            tick,
                            valResult.SanitizedGoal.X,
                            valResult.SanitizedGoal.Y,
                            valResult.SanitizedGoal.Z,
                            intent.ForceRepath,
                            isolateExternalBotState: isolationMode == CanaryIsolationMode.LeaseIsolated,
                            applyStepUpJumpImpulse: allowSingleCanaryJumpPulse);
                    }
                    else if (!intent.IsStopping &&
                             !isBombDefuseLock &&
                             !bot.IsEnemyVisible &&
                             intent.Source != MovementIntentSource.Unstuck)
                    {
                        bool isUtilityTransit = intent.Reason.StartsWith("UtilityStandSpotTransit", StringComparison.Ordinal);
                        bool hasBoundedSteer = false;
                        float steerFwd = 0f;
                        float steerLeft = 0f;
                        bool tacticalApplied = isUtilityTransit
                            ? NativeCcsBotLocomotionBridge.ApplyWalkableUtilityPortalDrive(
                                controller,
                                bot,
                                slot,
                                tick,
                                intent.CurrentTime,
                                valResult.SanitizedGoal.X,
                                valResult.SanitizedGoal.Y,
                                valResult.SanitizedGoal.Z,
                                isObjectiveLocked: false)
                            : NativeCcsBotLocomotionBridge.ApplyTacticalNavMeshMoveTo(
                                controller,
                                bot,
                                slot,
                                tick,
                                valResult.SanitizedGoal.X,
                                valResult.SanitizedGoal.Y,
                                valResult.SanitizedGoal.Z,
                                intent.Hurry,
                                intent.Sneak,
                                allowYawAlign: !intent.LookX.HasValue && !hasAntiFlashLook,
                                isObjectiveLocked: false,
                                out hasBoundedSteer,
                                out steerFwd,
                                out steerLeft,
                                currentTime: intent.CurrentTime);

                        if (hasBoundedSteer && !intent.UseUsercmdVelocity && api != null)
                        {
                            usercmdDrivenThisTick = true;
                            bool updatedSteerInPlace = false;
                            if (_activeUsercmdHandleBySlot.TryGetValue(slot, out long prevH) && prevH != 0)
                            {
                                try
                                {
                                    api.UpdateUsercmdMovement(slot, prevH, steerFwd, steerLeft);
                                    Interlocked.Increment(ref _usercmdUpdatedInPlaceCount);
                                    updatedSteerInPlace = true;
                                }
                                catch
                                {
                                    try { api.CancelUsercmdMovement(slot, prevH); } catch { }
                                    _activeUsercmdHandleBySlot.TryRemove(slot, out _);
                                }
                            }
                            if (!updatedSteerInPlace)
                            {
                                try
                                {
                                    long h = api.StartUsercmdMovement(slot, steerFwd, steerLeft);
                                    _activeUsercmdHandleBySlot[slot] = h;
                                    Interlocked.Increment(ref _usercmdRecreatedCount);
                                }
                                catch { }
                            }
                        }

                        if (!tacticalApplied)
                        {
                            bot.GoalPosition[0] = valResult.SanitizedGoal.X;
                            bot.GoalPosition[1] = valResult.SanitizedGoal.Y;
                            bot.GoalPosition[2] = valResult.SanitizedGoal.Z;
                        }
                    }
                    else
                    {
                        bot.GoalPosition[0] = valResult.SanitizedGoal.X;
                        bot.GoalPosition[1] = valResult.SanitizedGoal.Y;
                        bot.GoalPosition[2] = valResult.SanitizedGoal.Z;
                    }
                }
            }

            if (!isLeasedCanary && (intent.ForceRepath || intent.Kind == MovementCommandKind.ReleaseHoldAndRepath))
            {
                bot.RepathTimer.Timestamp = 0f;
            }
        }

        // Cancela handle Usercmd ativo imediatamente se nem UsercmdVector nem NavMesh steer atuaram neste tick (zero resíduo!)
        if (!usercmdDrivenThisTick && _activeUsercmdHandleBySlot.TryRemove(slot, out long staleHandle) && staleHandle != 0 && api != null)
        {
            try
            {
                api.CancelUsercmdMovement(slot, staleHandle);
                Interlocked.Increment(ref _usercmdCancelledCleanlyCount);
            }
            catch { }
        }

        if (intent.Hurry)
        {
            bot.HurryTimer.Duration = 2.5f;
            bot.HurryTimer.Timestamp = intent.CurrentTime + 2.5f;
            bot.MustRunTimer.Duration = 2.5f;
            bot.MustRunTimer.Timestamp = intent.CurrentTime + 2.5f;
            bot.SneakTimer.Timestamp = 0f;
        }
        else if (isLeasedCanary)
        {
            // Impede que o CCSBot nativo puxe a faca de volta após a transição para arma principal
            bot.HurryTimer.Timestamp = 0f;
            bot.MustRunTimer.Timestamp = 0f;
        }
        else if (intent.Sneak)
        {
            bot.SneakTimer.Duration = 1.5f;
            bot.SneakTimer.Timestamp = intent.CurrentTime + 1.5f;
        }

        // 5. Aplica LookAtSpot se presente (com sanitização anti -60° e proteção de mira em combate)
        if (bot.IsEnemyVisible)
        {
            if (bot.InhibitLookAroundTimestamp > intent.CurrentTime)
                bot.InhibitLookAroundTimestamp = 0f;
            bot.LookAtSpotClearIfClose = true;
            bot.LookAtSpotDuration = 0f;
            bot.LookAtSpotTimestamp = 0f;
        }
        else if (isBombDefuseLock)
        {
            // PROVEN in CS2 DIAG_MATRIX (V3-V8 vs V0): do NOT call pawn.Teleport(EyeAngles) or overwrite
            // LookAtSpot during active defuse lock — let native CCSBot aim smoothly down onto the C4.
            bot.LookAtSpotClearIfClose = false;
        }
        else if (hasAntiFlashLook &&
                 pawn.AbsOrigin != null &&
                 TrySanitizeLookAtTarget(
                     antiFlashOv.LookX,
                     antiFlashOv.LookY,
                     antiFlashOv.LookZ,
                     pawn.AbsOrigin.X,
                     pawn.AbsOrigin.Y,
                     pawn.AbsOrigin.Z,
                     bot.IsEnemyVisible,
                     out float afLookX,
                     out float afLookY,
                     out float afLookZ))
        {
            Telemetry.MovementWriteAudit.RecordLookAtWrite(slot, "MOVEMENT_ARBITRATOR_ANTIFLASH_WINNER", authorized: true, path: "MovementArbitrator.ApplyWinner");
            bot.LookAtSpot[0] = afLookX;
            bot.LookAtSpot[1] = afLookY;
            bot.LookAtSpot[2] = afLookZ;
            bot.LookAtSpotDuration = MathF.Max(0.25f, antiFlashOv.ExpiresAt - intent.CurrentTime);
            bot.LookAtSpotTimestamp = intent.CurrentTime;
            bot.LookAtSpotAngleTolerance = 6.0f;
            bot.LookAtSpotClearIfClose = false;

            if (pawn.EyeAngles != null && float.IsFinite(pawn.EyeAngles.X) && float.IsFinite(pawn.EyeAngles.Y))
            {
                float ddx = afLookX - pawn.AbsOrigin.X;
                float ddy = afLookY - pawn.AbsOrigin.Y;
                float d2 = MathF.Sqrt(ddx * ddx + ddy * ddy);
                if (d2 > 1.0f && float.IsFinite(d2))
                {
                    float targetYaw = MathF.Atan2(ddy, ddx) * (180.0f / MathF.PI);
                    float targetPitch = Math.Clamp(-MathF.Atan2(afLookZ - (pawn.AbsOrigin.Z + 64.0f), d2) * (180.0f / MathF.PI), -25.0f, 25.0f);
                    var (nextPitch, nextYaw) = ComputeSmoothAntiFlashStepAngles(
                        pawn.EyeAngles.X, pawn.EyeAngles.Y, targetPitch, targetYaw, maxStepDegPerTick: 8.0f);
                    if (float.IsFinite(nextPitch) && float.IsFinite(nextYaw))
                    {
                        var nextAng = new QAngle(nextPitch, nextYaw, 0f);
                        FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, nextAng, null, "MovementArbitrator.ApplyWinner.AntiFlashLook");
                        pawn.Teleport(null, nextAng, null);
                        bot.InhibitLookAroundTimestamp = MathF.Max(bot.InhibitLookAroundTimestamp, antiFlashOv.ExpiresAt);
                        bot.LookYaw = nextYaw;
                        bot.LookPitch = nextPitch;
                        bot.LookYawVel = 0f;
                        bot.LookPitchVel = 0f;
                    }
                }
            }

            var prevAppliedAf = _antiFlashDiagBySlot.TryGetValue(slot, out var exAf)
                ? exAf
                : new AntiFlashDiagSnapshot(slot, antiFlashOv.TaskId, 0, false, string.Empty, string.Empty, 0f);
            _antiFlashDiagBySlot[slot] = prevAppliedAf with
            {
                TaskId = antiFlashOv.TaskId,
                StepsApplied = prevAppliedAf.StepsApplied + 1,
                WinningWriter = $"{intent.Source}:{intent.Kind}({intent.Reason})",
                LastAppliedTime = intent.CurrentTime
            };
        }
        else if (intent.LookX.HasValue && intent.LookY.HasValue && intent.LookZ.HasValue &&
                 pawn.AbsOrigin != null &&
                 TrySanitizeLookAtTarget(
                     intent.LookX.Value,
                     intent.LookY.Value,
                     intent.LookZ.Value,
                     pawn.AbsOrigin.X,
                     pawn.AbsOrigin.Y,
                     pawn.AbsOrigin.Z,
                     bot.IsEnemyVisible,
                     out float safeLookX,
                     out float safeLookY,
                     out float safeLookZ))
        {
            Telemetry.MovementWriteAudit.RecordLookAtWrite(slot, "MOVEMENT_ARBITRATOR_INTENT_LOOK", authorized: true, path: "MovementArbitrator.ApplyWinner");
            bot.LookAtSpot[0] = safeLookX;
            bot.LookAtSpot[1] = safeLookY;
            bot.LookAtSpot[2] = safeLookZ;
            bot.LookAtSpotDuration = float.IsFinite(intent.LookDuration) ? intent.LookDuration : 0.35f;
            bot.LookAtSpotTimestamp = intent.CurrentTime;
            bot.LookAtSpotAngleTolerance = float.IsFinite(intent.LookTolerance) ? intent.LookTolerance : 6.0f;
            bot.LookAtSpotClearIfClose = intent.ClearLookIfClose;

            bool isDefensiveSpotHold =
                !hasAntiFlashLook &&
                intent.Kind == MovementCommandKind.HoldStop &&
                intent.IsHoldAuthorized &&
                intent.Reason != null &&
                ((intent.Reason.StartsWith("SpotHold_", StringComparison.Ordinal) &&
                  !string.Equals(intent.Reason, "SpotHold_CombatTurn", StringComparison.Ordinal)) ||
                 intent.Reason.StartsWith("TimedHold(", StringComparison.Ordinal)) &&
                IsUtilityThrowActiveSlot?.Invoke(slot) != true;
            if (isDefensiveSpotHold)
            {
                bool isDefusingNow = false;
                try { isDefusingNow = pawn.IsDefusing; } catch { }
                bool isArmingC4Now = false;
                try
                {
                    var activeWp = pawn.WeaponServices?.ActiveWeapon.Value;
                    if (activeWp != null && string.Equals(activeWp.DesignerName, "weapon_c4", StringComparison.OrdinalIgnoreCase))
                    {
                        var c4 = activeWp.As<CC4>();
                        isArmingC4Now = c4 != null && c4.IsValid && c4.StartedArming;
                    }
                }
                catch { }
                if (!isDefusingNow && !isArmingC4Now &&
                    pawn.EyeAngles != null && float.IsFinite(pawn.EyeAngles.X) && float.IsFinite(pawn.EyeAngles.Y))
                {
                    float safeDur = float.IsFinite(intent.LookDuration) ? MathF.Max(0.25f, intent.LookDuration) : 0.35f;
                    bot.InhibitLookAroundTimestamp = MathF.Max(bot.InhibitLookAroundTimestamp, intent.CurrentTime + safeDur);
                    float ddx = safeLookX - pawn.AbsOrigin.X;
                    float ddy = safeLookY - pawn.AbsOrigin.Y;
                    float d2 = MathF.Sqrt(ddx * ddx + ddy * ddy);
                    if (d2 > 1.0f && float.IsFinite(d2))
                    {
                        float targetYaw = MathF.Atan2(ddy, ddx) * (180.0f / MathF.PI);
                        float targetPitch = Math.Clamp(-MathF.Atan2(safeLookZ - (pawn.AbsOrigin.Z + 64.0f), d2) * (180.0f / MathF.PI), -25.0f, 25.0f);
                        var (nextPitch, nextYaw) = ComputeSmoothAntiFlashStepAngles(
                            pawn.EyeAngles.X, pawn.EyeAngles.Y, targetPitch, targetYaw, maxStepDegPerTick: 6.0f);
                        if (float.IsFinite(nextPitch) && float.IsFinite(nextYaw))
                        {
                            var nextAng = new QAngle(nextPitch, nextYaw, 0f);
                            FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, nextAng, null, "MovementArbitrator.ApplyWinner.DefensiveSpotHold");
                            pawn.Teleport(null, nextAng, null);
                            bot.LookYaw = nextYaw;
                            bot.LookPitch = nextPitch;
                            bot.LookYawVel = 0f;
                            bot.LookPitchVel = 0f;
                        }
                    }
                }
            }
        }
        else if (intent.ClearLookIfClose)
        {
            bot.LookAtSpotClearIfClose = true;
            bot.LookAtSpotDuration = 0f;
            bot.LookAtSpotTimestamp = 0f;
        }

        return true;
    }

    public static ulong FilterNonCanaryButtons(
        ulong buttons,
        bool isEnemyVisible,
        MovementIntentSource source,
        string? reason,
        float? goalZ,
        float? curZ,
        int currentTick,
        int? lastJumpTick)
    {
        if ((buttons & 0x2UL) == 0UL) return buttons;

        string r = reason ?? string.Empty;
        bool isCrouchJump = (buttons & 0x4UL) != 0UL;
        bool isMicroMove = source == MovementIntentSource.MicroMove;
        bool isExplicitStepUp = r.Contains("StepUp", StringComparison.OrdinalIgnoreCase)
            || r.Contains("TransitionStepUp", StringComparison.OrdinalIgnoreCase)
            || r.Contains("Window", StringComparison.OrdinalIgnoreCase);
        bool hasVerticalStep = goalZ.HasValue && curZ.HasValue && (goalZ.Value - curZ.Value) >= 20.0f;
        bool inCooldown = lastJumpTick.HasValue && (currentTick - lastJumpTick.Value) < 96;

        if (isEnemyVisible || isCrouchJump || (isMicroMove && !isExplicitStepUp) || (!isExplicitStepUp && !hasVerticalStep) || inCooldown)
        {
            return buttons & ~0x2UL;
        }

        return buttons;
    }

    public static bool TrySanitizeLookAtTarget(
        WorldAimPoint worldAim,
        EyePosition observerEye,
        bool isEnemyVisible,
        out float safeX,
        out float safeY,
        out float safeZ)
    {
        safeX = worldAim.X;
        safeY = worldAim.Y;
        safeZ = worldAim.Z;

        if (isEnemyVisible || float.IsNaN(worldAim.X) || float.IsNaN(worldAim.Y) || float.IsNaN(worldAim.Z))
        {
            return false;
        }

        float dx = worldAim.X - observerEye.X;
        float dy = worldAim.Y - observerEye.Y;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D < 15.0f || float.IsNaN(dist2D))
        {
            return false;
        }

        float maxDz = MathF.Max(40.0f, dist2D * 0.40f);
        safeZ = Math.Clamp(worldAim.Z, observerEye.Z - maxDz, observerEye.Z + maxDz);
        return true;
    }

    public static bool TrySanitizeLookAtTarget(
        float rawLookX,
        float rawLookY,
        float rawLookZ,
        float curX,
        float curY,
        float curZ,
        bool isEnemyVisible,
        out float safeX,
        out float safeY,
        out float safeZ)
    {
        safeX = rawLookX;
        safeY = rawLookY;
        safeZ = rawLookZ;

        if (isEnemyVisible ||
            !float.IsFinite(rawLookX) || !float.IsFinite(rawLookY) || !float.IsFinite(rawLookZ) ||
            !float.IsFinite(curX) || !float.IsFinite(curY) || !float.IsFinite(curZ))
        {
            return false;
        }

        float dx = rawLookX - curX;
        float dy = rawLookY - curY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D < 15.0f || !float.IsFinite(dist2D))
        {
            return false;
        }

        float eyeZ = curZ + 64.0f;
        float maxDz = MathF.Max(40.0f, dist2D * 0.40f);
        safeZ = Math.Clamp(rawLookZ, eyeZ - maxDz, eyeZ + maxDz);
        return true;
    }

    public ArbitratedMovementDecision? GetLastDecision(int botSlot)
    {
        return _lastDecisionsBySlot.TryGetValue(botSlot, out var d) ? d : null;
    }
}
