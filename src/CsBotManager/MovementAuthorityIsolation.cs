using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using BotControllerApi;
using CsBotManager.Serialization;

namespace CsBotManager;

public enum CanaryIsolationMode
{
    LeaseIsolated = 0,
    BaselineNoIsolation = 1,
    ExternalPluginsDisabled = 2,
    CanaryDisabled = 3,
}

public sealed class NativeBotStateSnapshot
{
    public float SafeTime { get; init; }
    public bool HasVisitedEnemySpawn { get; init; }
    public bool IsEnemySniperVisible { get; init; }
    public int Task { get; init; }
    public uint TaskEntityRaw { get; init; }
    public uint GoalEntityRaw { get; init; }
    public bool HasBeenControlledByPlayerThisRound { get; init; }
}

public sealed class MovementAuthorityLease
{
    [JsonPropertyName("round_id")] public int RoundId { get; init; }
    [JsonPropertyName("bot_slot")] public int BotSlot { get; init; }
    [JsonPropertyName("player_pseudonym")] public string PlayerPseudonym { get; init; } = string.Empty;
    [JsonPropertyName("team")] public string Team { get; init; } = "CT";
    [JsonPropertyName("route_id")] public string RouteId { get; init; } = string.Empty;
    [JsonPropertyName("owner")] public string Owner { get; init; } = "OPENING_ROUTE_CANARY";
    [JsonPropertyName("acquired_tick")] public int AcquiredTick { get; init; }
    [JsonPropertyName("expires_tick")] public int ExpiresTick { get; init; }
    [JsonPropertyName("allowed_scope")] public string AllowedScope { get; init; } = "opening_navigation_only";
    [JsonPropertyName("is_active")] public bool IsActive { get; set; }
    [JsonPropertyName("released_tick")] public int? ReleasedTick { get; set; }
    [JsonPropertyName("release_reason")] public string ReleaseReason { get; set; } = string.Empty;
    [JsonPropertyName("fallback_restored")] public bool FallbackRestored { get; set; }
    [JsonIgnore] public NativeBotStateSnapshot? OriginalState { get; set; }
}

public sealed class CompetingWriterAttemptRecord
{
    [JsonPropertyName("tick")] public int Tick { get; init; }
    [JsonPropertyName("round_id")] public int RoundId { get; init; }
    [JsonPropertyName("bot_slot")] public int BotSlot { get; init; }
    [JsonPropertyName("writer_id")] public string WriterId { get; init; } = string.Empty;
    [JsonPropertyName("field_or_command")] public string FieldOrCommand { get; init; } = string.Empty;
    [JsonPropertyName("suppressed")] public bool Suppressed { get; init; }
    [JsonPropertyName("reason")] public string Reason { get; init; } = string.Empty;
}

public sealed class GoalWriteAuditEntry
{
    [JsonPropertyName("writer_id")] public string WriterId { get; init; } = string.Empty;
    [JsonPropertyName("tick")] public int Tick { get; init; }
    [JsonPropertyName("round_id")] public int RoundId { get; init; }
    [JsonPropertyName("bot_slot")] public int BotSlot { get; init; }
    [JsonPropertyName("tick_phase")] public string TickPhase { get; init; } = string.Empty;
    [JsonPropertyName("previous_goal")] public float[] PreviousGoal { get; init; } = Array.Empty<float>();
    [JsonPropertyName("new_goal")] public float[] NewGoal { get; init; } = Array.Empty<float>();
    [JsonPropertyName("reason")] public string Reason { get; init; } = string.Empty;
    [JsonPropertyName("lease_active")] public bool LeaseActive { get; init; }
    [JsonPropertyName("write_accepted")] public bool WriteAccepted { get; init; }
    [JsonPropertyName("write_suppressed")] public bool WriteSuppressed { get; init; }
}

public sealed class CanaryTickAuthorityRecord
{
    [JsonPropertyName("tick")] public int Tick { get; init; }
    [JsonPropertyName("round_id")] public int RoundId { get; init; }
    [JsonPropertyName("bot_slot")] public int BotSlot { get; init; }
    [JsonPropertyName("player_pseudonym")] public string PlayerPseudonym { get; init; } = string.Empty;
    [JsonPropertyName("isolation_mode")] public string IsolationMode { get; init; } = "LEASE_ISOLATED";
    [JsonPropertyName("canary_active")] public bool CanaryActive { get; init; }
    [JsonPropertyName("lease_active")] public bool LeaseActive { get; init; }
    [JsonPropertyName("lease_owner")] public string LeaseOwner { get; init; } = "NONE";
    [JsonPropertyName("route_id")] public string RouteId { get; init; } = string.Empty;
    [JsonPropertyName("waypoint_index")] public int WaypointIndex { get; init; }
    [JsonPropertyName("active_waypoint")] public float[] ActiveWaypoint { get; init; } = Array.Empty<float>();
    [JsonPropertyName("goal_before_canary")] public float[] GoalBeforeCanary { get; init; } = Array.Empty<float>();
    [JsonPropertyName("goal_after_canary")] public float[] GoalAfterCanary { get; init; } = Array.Empty<float>();
    [JsonPropertyName("goal_end_of_tick")] public float[] GoalEndOfTick { get; init; } = Array.Empty<float>();
    [JsonPropertyName("subpath_goal_end_of_tick")] public float[] SubpathGoalEndOfTick { get; init; } = Array.Empty<float>();
    [JsonPropertyName("unauthorized_overwrite_detected")] public bool UnauthorizedOverwriteDetected { get; init; }
    [JsonPropertyName("competing_writers_detected")] public List<string> CompetingWritersDetected { get; init; } = new();
    [JsonPropertyName("movement_source_applied")] public string MovementSourceApplied { get; init; } = string.Empty;
    [JsonPropertyName("native_state")] public string NativeState { get; init; } = string.Empty;
    [JsonPropertyName("native_task")] public int NativeTask { get; init; }
    [JsonPropertyName("native_path_length")] public int NativePathLength { get; init; }
    [JsonPropertyName("bot_state_isolated")] public bool BotStateIsolated { get; init; }
    [JsonPropertyName("weapon_state")] public string WeaponState { get; init; } = string.Empty;
    [JsonPropertyName("velocity_xy")] public double VelocityXy { get; init; }
    [JsonPropertyName("continuous_jump_detected")] public bool ContinuousJumpDetected { get; init; }
    [JsonPropertyName("continuous_usercmd_detected")] public bool ContinuousUsercmdDetected { get; init; }
    [JsonPropertyName("tick_order_valid")] public bool TickOrderValid { get; init; } = true;
}

public sealed class AuthorityAccountingSummary
{
    [JsonPropertyName("leases_acquired")] public int LeasesAcquired { get; init; }
    [JsonPropertyName("leases_released")] public int LeasesReleased { get; init; }
    [JsonPropertyName("active_leases_at_round_end")] public int ActiveLeasesAtRoundEnd { get; init; }
    [JsonPropertyName("unauthorized_overwrites")] public int UnauthorizedOverwrites { get; init; }
    [JsonPropertyName("suppressed_writer_attempts")] public int SuppressedWriterAttempts { get; init; }
    [JsonPropertyName("fallback_restorations")] public int FallbackRestorations { get; init; }
    [JsonPropertyName("lease_release_failures")] public int LeaseReleaseFailures { get; init; }
    [JsonPropertyName("continuous_jump_detections")] public int ContinuousJumpDetections { get; init; }
    [JsonPropertyName("continuous_usercmd_detections")] public int ContinuousUsercmdDetections { get; init; }
    [JsonPropertyName("authority_residue")] public int AuthorityResidue { get; init; }
}

/// <summary>
/// Ponte nativa isolada para o estado MoveToState (+0x2e0) do CCSBot em server.dll (Windows x64).
/// Não utiliza UsercmdVector contínuo nem IN_JUMP contínuo: delega a locomoção ao seguidor nativo
/// de NavMesh (CCSBot::ComputePath FASTEST_ROUTE + CCSBot::UpdatePathMovement) enquanto protege
/// MoveToState::m_goalPosition (+0x2e8), m_taskEntity (+0x5d4) e o isolamento do plugin BotState.
/// </summary>
public static class NativeCcsBotLocomotionBridge
{
    public static CsBotManager.Native.INativeBotMemoryBridge MemoryBridge { get; set; } = CsBotManager.Native.UnsafeCcsBotMemoryBridge.Instance;
    public static void ResetMemoryBridgeToDefault() => MemoryBridge = CsBotManager.Native.UnsafeCcsBotMemoryBridge.Instance;

    private static bool IsSafeNativeHandle(nint h) => MemoryBridge.IsSafeHandle(h);
    public const int OffsetIdleState = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetIdleState;
    public const int OffsetHuntState = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetHuntState;
    public const int OffsetAttackState = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetAttackState;
    public const int OffsetInvestigateNoiseState = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetInvestigateNoiseState;
    public const int OffsetBuyState = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetBuyState;
    public const int OffsetMoveToState = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetMoveToState;
    public const int OffsetMoveToGoalX = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetMoveToGoalX;
    public const int OffsetMoveToGoalY = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetMoveToGoalY;
    public const int OffsetMoveToGoalZ = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetMoveToGoalZ;
    public const int OffsetMoveToRouteType = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetMoveToRouteType;
    public const int OffsetHideState = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetHideState;
    public const int OffsetCurrentStatePtr = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetCurrentStatePtr;
    public const int OffsetTask = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetTask;
    public const int OffsetTaskEntity = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetTaskEntity;
    public const int OffsetGoalPositionX = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetGoalPositionX;
    public const int OffsetGoalPositionY = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetGoalPositionY;
    public const int OffsetGoalPositionZ = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetGoalPositionZ;
    public const int OffsetGoalEntity = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetGoalEntity;
    public const int OffsetMoveToPathFlags = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetMoveToPathFlags;
    public const int OffsetPathLength = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetPathLength;
    public const int OffsetPathIndex = CsBotManager.Native.UnsafeCcsBotMemoryBridge.OffsetPathIndex;

    public const int RouteTypeFastest = 1;
    public const int TaskMoveToPosition = 1;
    public const int TaskHoldPosition = 10;

    internal static readonly CsBotManager.Native.NativeLocomotionSlotStateStore SlotStore = new();
    private static Dictionary<int, int> _lastComputePathTickBySlot => SlotStore.LastComputePathTickBySlot;
    private static Dictionary<int, (float X, float Y, float Z)> _lastWrittenGoalBySlot => SlotStore.LastWrittenGoalBySlot;
    private static Dictionary<int, (float X, float Y, int Tick)> _progressAnchorBySlot => SlotStore.ProgressAnchorBySlot;
    private static Dictionary<int, (float SinceTime, float NudgeUntilTime, int Side, int EscalationStage, float LastStepUpTime)> _utilityCornerStuckBySlot => SlotStore.UtilityCornerStuckBySlot;
    private static Dictionary<int, (float AnchorX, float AnchorY, float AnchorTime, float NativeFallbackUntilTime)> _utilityProgressAnchorBySlot => SlotStore.UtilityProgressAnchorBySlot;
    private static Dictionary<int, (float SinceTime, float NudgeUntilTime, int Side, int EscalationStage, float LastStepUpTime)> _tacticalCornerStuckBySlot => SlotStore.TacticalCornerStuckBySlot;
    private static Dictionary<int, (float AnchorX, float AnchorY, float AnchorTime, float NativeFallbackUntilTime, float GoalX, float GoalY, int FallbackCount, float BestGoalDist2D)> _tacticalProgressAnchorBySlot => SlotStore.TacticalProgressAnchorBySlot;
    private static Dictionary<int, (int Tick, float BotX, float BotY, float GoalX, float GoalY, float SteerX, float SteerY, float SteerZ, bool HasSteer, bool RequiresNativeSpecial)> _lastNavSteerBySlot => SlotStore.LastNavSteerBySlot;
    private static Dictionary<int, float> _nativeFallbackStallSinceBySlot => SlotStore.NativeFallbackStallSinceBySlot;
    private static Dictionary<int, (float X, float Y, float Time, float RealSpeed2D)> _lastDispSampleBySlot => SlotStore.LastDispSampleBySlot;

    public static float ComputeEffectiveMovementSpeed2D(
        float absVelocitySpeed2D,
        float realDisplacementSpeed2D,
        bool hasDisplacementSample)
    {
        return hasDisplacementSample
            ? MathF.Min(absVelocitySpeed2D, realDisplacementSpeed2D)
            : absVelocitySpeed2D;
    }

    private static float SampleEffectiveSpeed2D(int slot, float posX, float posY, float now, float absVelocitySpeed2D)
    {
        if (!_lastDispSampleBySlot.TryGetValue(slot, out var sample))
        {
            _lastDispSampleBySlot[slot] = (posX, posY, now, absVelocitySpeed2D);
            return absVelocitySpeed2D;
        }
        float dt = now - sample.Time;
        if (dt >= 0.25f)
        {
            float dist = MathF.Sqrt((posX - sample.X) * (posX - sample.X) + (posY - sample.Y) * (posY - sample.Y));
            float realSpd = dist / dt;
            _lastDispSampleBySlot[slot] = (posX, posY, now, realSpd);
            return ComputeEffectiveMovementSpeed2D(absVelocitySpeed2D, realSpd, hasDisplacementSample: true);
        }
        return ComputeEffectiveMovementSpeed2D(absVelocitySpeed2D, sample.RealSpeed2D, hasDisplacementSample: true);
    }

    public static bool ShouldInjectNativeFallbackUsercmdAssist(
        float rawDist2D,
        float curSpeed2D,
        float nativeStallSeconds)
    {
        return rawDist2D > 55.0f && curSpeed2D < 12.0f && nativeStallSeconds >= 1.8f;
    }

    public static bool ComputeNativeFallbackLateralAssistMoves(
        float posX, float posY,
        float steerX, float steerY,
        float eyeYawDeg,
        float rawDist2D,
        float curSpeed2D,
        float nativeStallSeconds,
        bool hurry,
        out float forwardMove,
        out float leftMove)
    {
        forwardMove = 0f;
        leftMove = 0f;
        if (!ShouldInjectNativeFallbackUsercmdAssist(rawDist2D, curSpeed2D, nativeStallSeconds))
        {
            return false;
        }
        float sdx = steerX - posX;
        float sdy = steerY - posY;
        float sDist = MathF.Sqrt(sdx * sdx + sdy * sdy);
        if (sDist <= 1.0f)
        {
            return false;
        }
        // Alterna desvio lateral (+65° / -65°) a cada 1.2s para contornar batentes/quinos sem empurrar reto contra a parede.
        int phase = (int)MathF.Floor((nativeStallSeconds - 1.8f) / 1.2f);
        float sign = (phase % 2 == 0) ? 1.0f : -1.0f;
        float angleRad = (sign * 65.0f) * (MathF.PI / 180.0f);
        float cosA = MathF.Cos(angleRad);
        float sinA = MathF.Sin(angleRad);
        float nx = sdx / sDist;
        float ny = sdy / sDist;
        float rnx = nx * cosA - ny * sinA;
        float rny = nx * sinA + ny * cosA;
        ComputeBodyRelativeMoves(
            posX + rnx * 120.0f,
            posY + rny * 120.0f,
            posX,
            posY,
            eyeYawDeg,
            hurry ? 220.0f : 185.0f,
            out forwardMove,
            out leftMove);
        return true;
    }

    public static float ComputeEscalatingNativeFallbackDuration(int fallbackCount)
    {
        return fallbackCount <= 1 ? 4.5f : (fallbackCount == 2 ? 10.0f : 20.0f);
    }

    public static void ResetSlotTracking()
    {
        _lastComputePathTickBySlot.Clear();
        _lastWrittenGoalBySlot.Clear();
        _progressAnchorBySlot.Clear();
        _utilityCornerStuckBySlot.Clear();
        _utilityProgressAnchorBySlot.Clear();
        _tacticalCornerStuckBySlot.Clear();
        _tacticalProgressAnchorBySlot.Clear();
        _lastNavSteerBySlot.Clear();
        _nativeFallbackStallSinceBySlot.Clear();
        _lastDispSampleBySlot.Clear();
    }

    /// <summary>
    /// Decide se a locomoção horizontal limitada deve ceder temporariamente ao pathfinder nativo
    /// do CCSBot (ex.: escadas/batentes estreitos como B Apps ou looping circular em rampas).
    /// </summary>
    public static bool ShouldYieldToNativeNavFallback(
        float stuckDurationSeconds,
        float anchorStallSeconds,
        float progressFromAnchor2D,
        bool isCurrentlyInFallback)
    {
        if (isCurrentlyInFallback) return true;
        // Travamento direto prolongado (>= 1.2s sem avançar 48u)
        if (stuckDurationSeconds >= 1.20f && progressFromAnchor2D < 48.0f) return true;
        // Looping circular (alta velocidade mas preso no mesmo raio < 70u por >= 4.0s)
        if (anchorStallSeconds >= 4.0f && progressFromAnchor2D < 70.0f) return true;
        return false;
    }

    /// <summary>
    /// Escala o desvio lateral e o impulso vertical controlado de degrau quando um bot
    /// fica travado em quina ou degrau durante navegação horizontal limitada.
    /// Só dispara impulso vertical para degraus reais (>= 14u), evitando bater a cabeça
    /// em batentes baixos de escadas/portas como B Apps.
    /// </summary>
    public static (float NudgeDegrees, bool ApplyStepUpImpulse, float StepUpVz) ComputeCornerAndStepRecovery(
        float stuckDurationSeconds,
        int escalationStage,
        int sideSign,
        float curZ,
        float steerZ,
        float curVz,
        float secondsSinceLastStepUp,
        bool isDucked = false)
    {
        if (stuckDurationSeconds <= 0.45f)
        {
            return (0f, false, curVz);
        }

        int side = sideSign >= 0 ? 1 : -1;
        float nudgeMag = escalationStage <= 1 ? 45.0f : (escalationStage == 2 ? 70.0f : 95.0f);
        float dz = steerZ - curZ;
        bool wantsStepUp = !isDucked && dz >= 14.0f && dz <= 38.0f;
        bool applyStepUp = MathF.Abs(curVz) < 40.0f && secondsSinceLastStepUp >= 0.85f && wantsStepUp;
        float stepUpVz = applyStepUp ? 275.0f : curVz;
        return (side * nudgeMag, applyStepUp, stepUpVz);
    }

    /// <summary>
    /// Calcula um passo de velocidade horizontal fisicamente limitado (maxDeltaV = 28 u/tick)
    /// ao longo do sub-alvo caminhável do NavMesh, sem jamais alterar posição ou ângulo.
    /// </summary>
    public static bool ComputeBoundedWalkVelocityStep(
        float posX, float posY,
        float steerX, float steerY,
        float curVx, float curVy,
        float rawDist2D,
        bool hurry,
        bool sneak,
        float cornerNudgeDegrees,
        out float nextVx,
        out float nextVy)
    {
        nextVx = curVx;
        nextVy = curVy;

        if (rawDist2D <= 55.0f)
        {
            return false;
        }

        float sdx = steerX - posX;
        float sdy = steerY - posY;
        float sDist = MathF.Sqrt(sdx * sdx + sdy * sdy);
        if (sDist <= 1.0f)
        {
            return false;
        }

        float nx = sdx / sDist;
        float ny = sdy / sDist;
        if (MathF.Abs(cornerNudgeDegrees) > 0.1f)
        {
            float angleRad = cornerNudgeDegrees * (MathF.PI / 180.0f);
            float cosA = MathF.Cos(angleRad);
            float sinA = MathF.Sin(angleRad);
            float rnx = nx * cosA - ny * sinA;
            float rny = nx * sinA + ny * cosA;
            nx = rnx;
            ny = rny;
        }

        float maxRun = sneak ? 125.0f : (hurry ? 235.0f : 215.0f);
        float speedCap = rawDist2D < 90.0f
            ? Math.Clamp(rawDist2D * 2.0f, 36.0f, Math.Min(120.0f, maxRun))
            : maxRun;

        float desVx = nx * speedCap;
        float desVy = ny * speedCap;
        float dvx = desVx - curVx;
        float dvy = desVy - curVy;
        float dvMag = MathF.Sqrt(dvx * dvx + dvy * dvy);
        const float maxDeltaV = 28.0f;
        if (dvMag > maxDeltaV && dvMag > 0.001f)
        {
            float scale = maxDeltaV / dvMag;
            dvx *= scale;
            dvy *= scale;
        }

        nextVx = curVx + dvx;
        nextVy = curVy + dvy;
        return true;
    }

    public static void ComputeBodyRelativeMoves(
        float desiredWorldX,
        float desiredWorldY,
        float curX,
        float curY,
        float eyeYawDeg,
        float speedTarget,
        out float forwardMove,
        out float leftMove)
    {
        float dx = desiredWorldX - curX;
        float dy = desiredWorldY - curY;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (dist < 1.0f)
        {
            forwardMove = 0f;
            leftMove = 0f;
            return;
        }
        float inv = 1.0f / dist;
        float wx = dx * inv;
        float wy = dy * inv;

        float yawRad = eyeYawDeg * (MathF.PI / 180.0f);
        float fwdX = MathF.Cos(yawRad);
        float fwdY = MathF.Sin(yawRad);
        float leftX = -fwdY;
        float leftY = fwdX;

        forwardMove = (wx * fwdX + wy * fwdY) * speedTarget;
        leftMove = (wx * leftX + wy * leftY) * speedTarget;
    }

    public static bool EvaluatePhysicalSafetyGuards(uint pawnFlags, MoveType_t actualMoveType, bool isEnemyVisible, bool isObjectiveLocked)
    {
        bool onGround = (pawnFlags & 1u) != 0u;
        bool onLadder = actualMoveType == MoveType_t.MOVETYPE_LADDER;
        return onGround && !onLadder && !isEnemyVisible && !isObjectiveLocked;
    }

    public static string GetNativeStateName(nint botHandle)
    {
        if (!IsSafeNativeHandle(botHandle)) return "UNAVAILABLE";
        try
        {
            nint statePtr = MemoryBridge.ReadCurrentStatePtr(botHandle);
            return MemoryBridge.ResolveStateName(botHandle, statePtr);
        }
        catch
        {
            return "ERROR";
        }
    }

    public static float[] GetMoveToGoal(nint botHandle, CCSBot? fallbackBot = null)
    {
        if (IsSafeNativeHandle(botHandle))
        {
            try
            {
                var (gx, gy, gz) = MemoryBridge.ReadMoveToGoal(botHandle);
                return new[] { MathF.Round(gx, 1), MathF.Round(gy, 1), MathF.Round(gz, 1) };
            }
            catch { }
        }
        if (fallbackBot != null)
        {
            try
            {
                return new[]
                {
                    MathF.Round(fallbackBot.GoalPosition[0], 1),
                    MathF.Round(fallbackBot.GoalPosition[1], 1),
                    MathF.Round(fallbackBot.GoalPosition[2], 1)
                };
            }
            catch { }
        }
        return new[] { 0f, 0f, 0f };
    }

    public static float[] GetSubpathGoal(CCSBot? bot)
    {
        if (bot == null) return new[] { 0f, 0f, 0f };
        try
        {
            return new[]
            {
                MathF.Round(bot.GoalPosition[0], 1),
                MathF.Round(bot.GoalPosition[1], 1),
                MathF.Round(bot.GoalPosition[2], 1)
            };
        }
        catch
        {
            return new[] { 0f, 0f, 0f };
        }
    }

    public static int GetNativePathLength(nint botHandle)
    {
        if (!IsSafeNativeHandle(botHandle)) return 0;
        try { return MemoryBridge.ReadPathLength(botHandle); }
        catch { return 0; }
    }

    public static int GetNativeTask(nint botHandle)
    {
        if (!IsSafeNativeHandle(botHandle)) return 0;
        try { return MemoryBridge.ReadTask(botHandle); }
        catch { return 0; }
    }

    public static NativeBotStateSnapshot CaptureSnapshot(CCSPlayerController? controller, CCSBot? bot)
    {
        nint h = bot?.Handle ?? 0;
        int task = h != 0 ? GetNativeTask(h) : 0;
        uint taskEnt = uint.MaxValue;
        uint goalEnt = uint.MaxValue;
        float safeTime = 0f;
        bool visitedSpawn = false;
        bool sniperVis = false;
        bool controlled = false;
        try
        {
            if (controller != null && controller.IsValid)
            {
                controlled = controller.HasBeenControlledByPlayerThisRound;
            }
            if (bot != null)
            {
                safeTime = bot.SafeTime;
                visitedSpawn = bot.HasVisitedEnemySpawn;
                sniperVis = bot.IsEnemySniperVisible;
                taskEnt = bot.TaskEntity.Raw;
                goalEnt = bot.GoalEntity.Raw;
            }
        }
        catch { }

        return new NativeBotStateSnapshot
        {
            SafeTime = safeTime,
            HasVisitedEnemySpawn = visitedSpawn,
            IsEnemySniperVisible = sniperVis,
            Task = task,
            TaskEntityRaw = taskEnt,
            GoalEntityRaw = goalEnt,
            HasBeenControlledByPlayerThisRound = controlled,
        };
    }

    public static void RestoreSnapshot(CCSPlayerController? controller, CCSBot? bot, NativeBotStateSnapshot? snapshot)
    {
        if (snapshot == null) return;
        try
        {
            if (controller != null && controller.IsValid)
            {
                controller.HasBeenControlledByPlayerThisRound = snapshot.HasBeenControlledByPlayerThisRound;
            }
            if (bot != null)
            {
                bot.SafeTime = snapshot.SafeTime;
                bot.HasVisitedEnemySpawn = snapshot.HasVisitedEnemySpawn;
            }
        }
        catch { }
    }

    /// <summary>
    /// TR-04: Bloqueia qualquer aplicacao de movimento/velocidade fisica no bridge nativo durante freeze time.
    /// </summary>
    public static volatile bool IsFreezeTimeActive;

    public static bool ApplyIsolatedMoveTo(
        CCSPlayerController? controller,
        CCSBot? bot,
        int slot,
        int currentTick,
        float goalX,
        float goalY,
        float goalZ,
        bool forceRepath,
        bool isolateExternalBotState = true,
        bool applyStepUpJumpImpulse = false,
        bool useInternalNavSteerFallback = true,
        bool isFinalApproachTarget = true)
    {
        if (IsFreezeTimeActive) return false;
        if (bot == null) return false;
        nint botHandle = bot.Handle;
        if (!IsSafeNativeHandle(botHandle)) return false;

        try
        {
            if (isolateExternalBotState && controller != null && controller.IsValid)
            {
                // Isola cirurgicamente apenas o bot canary contra o plugin externo BotState (Smarter-Bot)
                controller.HasBeenControlledByPlayerThisRound = true;
            }

            // Mantem o bot atento a inimigos (SafeTime = 0 evita que passe reto por inimigos ao lado)
            bot.SafeTime = 0.0f;
            bot.HasVisitedEnemySpawn = false;
            bot.IsEnemySniperVisible = false;
            bot.SawEnemySniperTimer.Duration = 0f;
            bot.SawEnemySniperTimer.Timestamp = 0f;
            bot.IsStopping = false;
            bot.WaitTimer.Duration = 0f;
            bot.WaitTimer.Timestamp = 0f;
            bot.TaskEntity.Raw = uint.MaxValue;
            bot.GoalEntity.Raw = uint.MaxValue;

            nint moveToStatePtr = botHandle + OffsetMoveToState;
            nint currentStatePtr = MemoryBridge.ReadCurrentStatePtr(botHandle);

            var (curGoalX, curGoalY, curGoalZ) = MemoryBridge.ReadMoveToGoal(botHandle);

            float dx = curGoalX - goalX;
            float dy = curGoalY - goalY;
            float dz = curGoalZ - goalZ;
            bool goalChanged = (dx * dx + dy * dy + dz * dz) > 25.0f; // > 5.0u
            bool stateDrifted = currentStatePtr != moveToStatePtr;
            int pathLen = MemoryBridge.ReadPathLength(botHandle);
            bool pathEmpty = pathLen <= 0;

            // Atualiza MoveToState::m_goalPosition (+0x2e8..0x2f0) e bot.GoalPosition (+0x5e4)
            // preservando m_pathLength/m_pathIndex nativos (zerá-los causava 0xC0000005 em server.dll+0x3363a7).
            MemoryBridge.WriteMoveToGoalAndRouteType(botHandle, goalX, goalY, goalZ, RouteTypeFastest);
            bot.GoalPosition[0] = goalX;
            bot.GoalPosition[1] = goalY;
            bot.GoalPosition[2] = goalZ;
            bot.RepathTimer.Duration = 2.0f;
            bot.RepathTimer.Timestamp = Server.CurrentTime + 2.0f;

            // Alinha o EyeAngles do pawn com a direção do portal de NavMesh ativo e aplica
            // condução cinemática horizontal pelo NavMesh (<= 228 u/s, sem bunny-hop e sem UsercmdVector)
            var pawn = controller?.PlayerPawn.Value;
            var pos = pawn?.AbsOrigin;
            if (pawn != null && pos != null)
            {
                float steerX = goalX;
                float steerY = goalY;
                float rawDx = goalX - pos.X;
                float rawDy = goalY - pos.Y;
                float rawDist2D = MathF.Sqrt(rawDx * rawDx + rawDy * rawDy);
                if (useInternalNavSteerFallback && isolateExternalBotState && rawDist2D > 120.0f && NavMeshGraph.Default != null &&
                    NavMeshGraph.Default.TryGetNextSteerTargetAlongPath(pos.X, pos.Y, pos.Z, goalX, goalY, goalZ, out float navX, out float navY))
                {
                    steerX = navX;
                    steerY = navY;
                }

                float dirX = steerX - pos.X;
                float dirY = steerY - pos.Y;
                float dist2D = MathF.Sqrt(dirX * dirX + dirY * dirY);
                if (dist2D > 6.0f)
                {
                    float inv = 1.0f / dist2D;
                    float nx = dirX * inv;
                    float ny = dirY * inv;
                    float desiredYaw = MathF.Atan2(ny, nx) * (180.0f / MathF.PI);
                    float curVz = pawn.AbsVelocity?.Z ?? 0f;
                    float targetVz = applyStepUpJumpImpulse && MathF.Abs(curVz) < 40.0f ? 315.0f : curVz;
                    float speedTarget = !isFinalApproachTarget
                        ? 220.0f
                        : Math.Min(228.0f, Math.Max(applyStepUpJumpImpulse ? 165.0f : 140.0f, rawDist2D * 3.0f));
                    if (pawn.IsValid)
                    {
                        var tpAng = new QAngle(0f, desiredYaw, 0f);
                        var tpVel = new Vector(nx * speedTarget, ny * speedTarget, targetVz);
                        CsBotManager.Telemetry.FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, tpAng, tpVel, "MovementAuthorityIsolation.ApplyIsolatedMoveTo.Kinematics", currentTick);
                        pawn.Teleport(null, tpAng, tpVel);
                    }
                }
                else if (applyStepUpJumpImpulse)
                {
                    float curVz = pawn.AbsVelocity?.Z ?? 0f;
                    if (MathF.Abs(curVz) < 40.0f && pawn.IsValid)
                    {
                        var tpVelJump = new Vector(pawn.AbsVelocity?.X ?? 0f, pawn.AbsVelocity?.Y ?? 0f, 315.0f);
                        CsBotManager.Telemetry.FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, null, tpVelJump, "MovementAuthorityIsolation.ApplyIsolatedMoveTo.StepUpJump", currentTick);
                        pawn.Teleport(null, null, tpVelJump);
                    }
                }
            }

            _lastComputePathTickBySlot[slot] = currentTick;
            bot.TaskEntity.Raw = uint.MaxValue;
            bot.GoalEntity.Raw = uint.MaxValue;
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Ponte tática limpa para bots em trânsito (Item 09 + Ajuste MOVIMENTO):
    /// Preserva o pathfinder nativo do CCSBot sem zerar OffsetPathLength nem adiar RepathTimer todo tick;
    /// nunca aplica Teleport horizontal/angular em trânsito; só fornece steer usercmd relativo ao EyeAngles
    /// quando houver falta de progresso real mensurada em chão firme.
    /// </summary>
    public static bool ApplyTacticalNavMeshMoveTo(
        CCSPlayerController? controller,
        CCSBot? bot,
        int slot,
        int currentTick,
        float goalX,
        float goalY,
        float goalZ,
        bool hurry,
        bool sneak,
        bool allowYawAlign)
    {
        return ApplyTacticalNavMeshMoveTo(
            controller,
            bot,
            slot,
            currentTick,
            goalX,
            goalY,
            goalZ,
            hurry,
            sneak,
            allowYawAlign,
            isObjectiveLocked: false,
            out _,
            out _,
            out _);
    }

    public static bool ApplyTacticalNavMeshMoveTo(
        CCSPlayerController? controller,
        CCSBot? bot,
        int slot,
        int currentTick,
        float goalX,
        float goalY,
        float goalZ,
        bool hurry,
        bool sneak,
        bool allowYawAlign,
        bool isObjectiveLocked,
        out bool hasBoundedSteerCmd,
        out float forwardMove,
        out float leftMove,
        float currentTime = -1.0f)
    {
        hasBoundedSteerCmd = false;
        forwardMove = 0f;
        leftMove = 0f;

        if (IsFreezeTimeActive)
        {
            _tacticalCornerStuckBySlot.Remove(slot);
            return false;
        }

        if (bot == null || controller == null || !controller.IsValid || !controller.PawnIsAlive)
        {
            _tacticalCornerStuckBySlot.Remove(slot);
            return false;
        }
        var pawn = controller.PlayerPawn.Value;
        var pos = pawn?.AbsOrigin;
        if (pawn == null || pos == null)
        {
            _tacticalCornerStuckBySlot.Remove(slot);
            return false;
        }
        if (bot.IsEnemyVisible || isObjectiveLocked)
        {
            _tacticalCornerStuckBySlot.Remove(slot);
            return false;
        }

        uint flags = 1u;
        MoveType_t moveType = MoveType_t.MOVETYPE_WALK;
        try
        {
            flags = pawn.Flags;
            moveType = pawn.ActualMoveType;
        }
        catch { }

        bool onGround = (flags & 1u) != 0u;
        bool onLadder = moveType == MoveType_t.MOVETYPE_LADDER;

        nint botHandle = bot.Handle;
        if (!IsSafeNativeHandle(botHandle)) return false;

        try
        {
            bot.SafeTime = 0.0f;
            bot.HasVisitedEnemySpawn = false;
            bot.IsStopping = false;
            bot.WaitTimer.Duration = 0f;
            bot.WaitTimer.Timestamp = 0f;
            bot.TaskEntity.Raw = uint.MaxValue;
            bot.GoalEntity.Raw = uint.MaxValue;

            // Se fora do chão ou em escada, cede o controle motor físico totalmente ao motor CS2
            if (!onGround || onLadder)
            {
                _tacticalCornerStuckBySlot.Remove(slot);
                return true;
            }

            float effectiveTime = currentTime > 0f ? currentTime : Server.CurrentTime;
            float rawDist2D = MathF.Sqrt((goalX - pos.X) * (goalX - pos.X) + (goalY - pos.Y) * (goalY - pos.Y));

            float steerX = goalX;
            float steerY = goalY;
            float steerZ = goalZ;
            bool hasNavSteer = false;
            bool requiresNativeSpecial = false;

            if (rawDist2D > 55.0f)
            {
                if (_lastNavSteerBySlot.TryGetValue(slot, out var cachedSteer) &&
                    (currentTick - cachedSteer.Tick) >= 0 &&
                    (currentTick - cachedSteer.Tick) < 8 &&
                    MathF.Abs(cachedSteer.GoalX - goalX) <= 48.0f &&
                    MathF.Abs(cachedSteer.GoalY - goalY) <= 48.0f &&
                    ((cachedSteer.BotX - pos.X) * (cachedSteer.BotX - pos.X) + (cachedSteer.BotY - pos.Y) * (cachedSteer.BotY - pos.Y)) <= (96.0f * 96.0f))
                {
                    steerX = cachedSteer.SteerX;
                    steerY = cachedSteer.SteerY;
                    steerZ = cachedSteer.SteerZ;
                    hasNavSteer = cachedSteer.HasSteer;
                    requiresNativeSpecial = cachedSteer.RequiresNativeSpecial;
                }
                else if (NavMeshGraph.Default != null)
                {
                    hasNavSteer = NavMeshGraph.Default.TryGetWalkableSteerTargetAlongPath(
                        pos.X, pos.Y, pos.Z, goalX, goalY, goalZ, out steerX, out steerY, out steerZ, out requiresNativeSpecial);
                    _lastNavSteerBySlot[slot] = (currentTick, pos.X, pos.Y, goalX, goalY, steerX, steerY, steerZ, hasNavSteer, requiresNativeSpecial);
                }
            }

            float curVx = pawn.AbsVelocity?.X ?? 0f;
            float curVy = pawn.AbsVelocity?.Y ?? 0f;
            float curVz = pawn.AbsVelocity?.Z ?? 0f;
            float curSpeed2D = MathF.Sqrt(curVx * curVx + curVy * curVy);
            float effectiveSpeed2D = SampleEffectiveSpeed2D(slot, pos.X, pos.Y, effectiveTime, curSpeed2D);

            bool useNativeFallbackWindow = false;
            float progressFromAnchor2D = 999f;
            float anchorStallSeconds = 0f;
            if (rawDist2D > 55.0f)
            {
                if (!_tacticalProgressAnchorBySlot.TryGetValue(slot, out var anc))
                {
                    anc = (pos.X, pos.Y, effectiveTime, -1f, goalX, goalY, 0, rawDist2D);
                    _tacticalProgressAnchorBySlot[slot] = anc;
                }
                else
                {
                    float gdx = goalX - anc.GoalX;
                    float gdy = goalY - anc.GoalY;
                    bool goalChangedSignificantly = MathF.Sqrt(gdx * gdx + gdy * gdy) > 160.0f;
                    if (goalChangedSignificantly)
                    {
                        anc = (pos.X, pos.Y, effectiveTime, -1f, goalX, goalY, 0, rawDist2D);
                        _tacticalProgressAnchorBySlot[slot] = anc;
                        anchorStallSeconds = 0f;
                    }
                    else
                    {
                        float newBestGoalDist = MathF.Min(anc.BestGoalDist2D, rawDist2D);
                        if (anc.BestGoalDist2D - rawDist2D >= 260.0f)
                        {
                            anc = (pos.X, pos.Y, effectiveTime, anc.NativeFallbackUntilTime, anc.GoalX, anc.GoalY, 0, rawDist2D);
                            _tacticalProgressAnchorBySlot[slot] = anc;
                            anchorStallSeconds = 0f;
                        }
                        else
                        {
                            float adx = pos.X - anc.AnchorX;
                            float ady = pos.Y - anc.AnchorY;
                            progressFromAnchor2D = MathF.Sqrt(adx * adx + ady * ady);
                            anchorStallSeconds = MathF.Max(0f, effectiveTime - anc.AnchorTime);
                            if (progressFromAnchor2D >= 64.0f)
                            {
                                // Preserva FallbackCount e BestGoalDist2D durante desvios laterais do fallback nativo
                                anc = (pos.X, pos.Y, effectiveTime, anc.NativeFallbackUntilTime, anc.GoalX, anc.GoalY, anc.FallbackCount, newBestGoalDist);
                                _tacticalProgressAnchorBySlot[slot] = anc;
                                anchorStallSeconds = 0f;
                            }
                            else if (newBestGoalDist < anc.BestGoalDist2D)
                            {
                                anc = (anc.AnchorX, anc.AnchorY, anc.AnchorTime, anc.NativeFallbackUntilTime, anc.GoalX, anc.GoalY, anc.FallbackCount, newBestGoalDist);
                                _tacticalProgressAnchorBySlot[slot] = anc;
                            }
                        }
                    }
                }

                // Todos os corredores (incluindo batentes/flags=65536 no CT Spawn) usam primeiro a condução
                // limitada com ComputeCornerAndStepRecovery (45°/70°/95°); só cedem ao fallback nativo escalonado
                // (4.5s -> 10.0s -> 20.0s) diante de travamento real mensurado.
                bool currentlyInFallback = effectiveTime < anc.NativeFallbackUntilTime;
                float curStuckDur = _tacticalCornerStuckBySlot.TryGetValue(slot, out var cstCheck)
                    ? MathF.Max(0f, effectiveTime - cstCheck.SinceTime)
                    : 0f;

                if (ShouldYieldToNativeNavFallback(curStuckDur, anchorStallSeconds, progressFromAnchor2D, currentlyInFallback))
                {
                    if (!currentlyInFallback)
                    {
                        int nextFallbackCount = anc.FallbackCount + 1;
                        float dur = ComputeEscalatingNativeFallbackDuration(nextFallbackCount);
                        _tacticalProgressAnchorBySlot[slot] = (pos.X, pos.Y, effectiveTime, effectiveTime + dur, anc.GoalX, anc.GoalY, nextFallbackCount, anc.BestGoalDist2D);
                        _tacticalCornerStuckBySlot.Remove(slot);
                    }
                    useNativeFallbackWindow = true;
                }
            }
            else
            {
                _tacticalProgressAnchorBySlot.Remove(slot);
            }

            if (!useNativeFallbackWindow && rawDist2D > 55.0f && (hasNavSteer || rawDist2D <= 320.0f))
            {
                _nativeFallbackStallSinceBySlot.Remove(slot);
                // Conduz por velocidade limitada preservando m_pathLength/m_pathIndex nativos
                // (zerá-los violava invariante do CCSBot e causava crash 0xC0000005 em server.dll+0x3363a7).
                MemoryBridge.WriteMoveToGoalAndRouteType(botHandle, goalX, goalY, goalZ, RouteTypeFastest);
                bot.GoalPosition[0] = goalX;
                bot.GoalPosition[1] = goalY;
                bot.GoalPosition[2] = goalZ;
                bot.RepathTimer.Duration = 2.0f;
                bot.RepathTimer.Timestamp = effectiveTime + 2.0f;
                _lastWrittenGoalBySlot[slot] = (goalX, goalY, goalZ);
                _lastComputePathTickBySlot[slot] = currentTick;

                bool inCrouchNavArea = NavMeshGraph.Default?.IsPointInCrouchNavArea(pos.X, pos.Y, pos.Z) == true;
                if (inCrouchNavArea &&
                    rawDist2D > 45.0f &&
                    effectiveSpeed2D < 18.0f &&
                    NavMeshGraph.Default!.TryGetWidestWalkableEscapePoint(pos.X, pos.Y, pos.Z, goalX, goalY, out float cEscX, out float cEscY, out float cEscZ))
                {
                    steerX = cEscX;
                    steerY = cEscY;
                    steerZ = cEscZ;
                    hasNavSteer = true;
                }

                float cornerNudgeDegrees = 0f;
                bool applyStepUpImpulse = false;
                float targetVz = curVz;
                bool observerDuckedNow = (flags & 2u) != 0u;
                if (rawDist2D > 45.0f && effectiveSpeed2D < 22.0f)
                {
                    if (!_tacticalCornerStuckBySlot.TryGetValue(slot, out var cst))
                    {
                        _tacticalCornerStuckBySlot[slot] = (effectiveTime, -1f, 1, 0, -100f);
                    }
                    else
                    {
                        float stuckDuration = MathF.Max(0f, effectiveTime - cst.SinceTime);
                        float sinceLastStepUp = effectiveTime - cst.LastStepUpTime;
                        if (inCrouchNavArea && stuckDuration >= 0.35f)
                        {
                            // Em duto de agachar (ex.: Vents CT flags=0x10000), cede ao pathfinder nativo rapidamente
                            // em vez de tentar forçar velocidade em pé sob teto baixo.
                            int prevFb = _tacticalProgressAnchorBySlot.TryGetValue(slot, out var cAnc) ? cAnc.FallbackCount : 0;
                            float prevBest = _tacticalProgressAnchorBySlot.TryGetValue(slot, out var cAnc2) ? cAnc2.BestGoalDist2D : rawDist2D;
                            _tacticalProgressAnchorBySlot[slot] = (pos.X, pos.Y, effectiveTime, effectiveTime + 3.5f, goalX, goalY, prevFb + 1, prevBest);
                            _tacticalCornerStuckBySlot.Remove(slot);
                            useNativeFallbackWindow = true;
                        }
                        else if (effectiveTime < cst.NudgeUntilTime)
                        {
                            var rec = ComputeCornerAndStepRecovery(
                                stuckDuration, Math.Max(1, cst.EscalationStage), cst.Side,
                                pos.Z, steerZ, curVz, sinceLastStepUp, isDucked: observerDuckedNow);
                            cornerNudgeDegrees = rec.NudgeDegrees;
                            applyStepUpImpulse = rec.ApplyStepUpImpulse;
                            targetVz = rec.StepUpVz;
                            if (applyStepUpImpulse)
                            {
                                _tacticalCornerStuckBySlot[slot] = (cst.SinceTime, cst.NudgeUntilTime, cst.Side, cst.EscalationStage, effectiveTime);
                            }
                        }
                        else if (stuckDuration > 0.45f)
                        {
                            int nextStage = cst.EscalationStage + 1;
                            int nextSide = -cst.Side;
                            var rec = ComputeCornerAndStepRecovery(
                                stuckDuration, nextStage, nextSide,
                                pos.Z, steerZ, curVz, sinceLastStepUp, isDucked: observerDuckedNow);
                            cornerNudgeDegrees = rec.NudgeDegrees;
                            applyStepUpImpulse = rec.ApplyStepUpImpulse;
                            targetVz = rec.StepUpVz;
                            float newLastStep = applyStepUpImpulse ? effectiveTime : cst.LastStepUpTime;
                            _tacticalCornerStuckBySlot[slot] = (cst.SinceTime, effectiveTime + 0.45f, nextSide, nextStage, newLastStep);
                        }
                    }
                }
                else if (effectiveSpeed2D >= 25.0f || rawDist2D <= 45.0f)
                {
                    _tacticalCornerStuckBySlot.Remove(slot);
                }

                bool stepComputed = ComputeBoundedWalkVelocityStep(
                    pos.X, pos.Y,
                    steerX, steerY,
                    curVx, curVy,
                    rawDist2D,
                    hurry,
                    sneak,
                    cornerNudgeDegrees,
                    out float nextVx,
                    out float nextVy);
                if ((stepComputed || applyStepUpImpulse) && pawn.IsValid)
                {
                    var tpVelSteer = new Vector(nextVx, nextVy, targetVz);
                    CsBotManager.Telemetry.FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, null, tpVelSteer, "MovementAuthorityIsolation.ApplyCorridorSteer");
                    pawn.Teleport(null, null, tpVelSteer);
                }

                if (allowYawAlign)
                {
                    bool observerDucked = (flags & 2u) != 0u;
                    var headAim = CsBotManager.Combat.ContextualPreAimPlanner.ComputeWalkHeadHeightLookPoint(
                        pos.X, pos.Y, pos.Z, steerX, steerY, steerZ, observerDucked);
                    if (headAim.HasValue)
                    {
                        Telemetry.MovementWriteAudit.RecordLookAtWrite(slot, "MOVEMENT_AUTHORITY_ISOLATION_PREAIM", authorized: true, path: "MovementAuthorityIsolation.ApplyCorridorSteer");
                        bot.LookAtSpot[0] = headAim.Value.LookX;
                        bot.LookAtSpot[1] = headAim.Value.LookY;
                        bot.LookAtSpot[2] = headAim.Value.LookZ;
                        bot.LookAtSpotDuration = 0.25f;
                        bot.LookAtSpotTimestamp = effectiveTime;
                        bot.LookAtSpotAngleTolerance = 4.0f;
                        bot.LookAtSpotClearIfClose = false;
                    }
                }
            }
            else
            {
                _tacticalCornerStuckBySlot.Remove(slot);
                if (rawDist2D > 55.0f && effectiveSpeed2D < 12.0f)
                {
                    if (!_nativeFallbackStallSinceBySlot.TryGetValue(slot, out float stallSince))
                    {
                        _nativeFallbackStallSinceBySlot[slot] = effectiveTime;
                    }
                    else
                    {
                        float nativeStall = MathF.Max(0f, effectiveTime - stallSince);
                        int assistPhase = nativeStall >= 1.8f ? (int)MathF.Floor((nativeStall - 1.8f) / 1.2f) : 0;
                        if (nativeStall >= 2.2f &&
                            assistPhase % 2 == 1 &&
                            NavMeshGraph.Default?.TryGetWidestWalkableEscapePoint(pos.X, pos.Y, pos.Z, goalX, goalY, out float escX, out float escY, out _) == true)
                        {
                            ComputeBodyRelativeMoves(
                                escX, escY,
                                pos.X, pos.Y,
                                pawn.EyeAngles?.Y ?? 0f,
                                hurry ? 220.0f : 185.0f,
                                out forwardMove,
                                out leftMove);
                            hasBoundedSteerCmd = true;
                            bot.RepathTimer.Duration = 0f;
                            bot.RepathTimer.Timestamp = 0f;
                        }
                        else if (ComputeNativeFallbackLateralAssistMoves(
                                pos.X, pos.Y,
                                steerX, steerY,
                                pawn.EyeAngles?.Y ?? 0f,
                                rawDist2D,
                                effectiveSpeed2D,
                                nativeStall,
                                hurry,
                                out forwardMove,
                                out leftMove))
                        {
                            hasBoundedSteerCmd = true;
                            bot.RepathTimer.Duration = 0f;
                            bot.RepathTimer.Timestamp = 0f;
                        }
                    }
                }
                else if (effectiveSpeed2D >= 25.0f || rawDist2D <= 55.0f)
                {
                    _nativeFallbackStallSinceBySlot.Remove(slot);
                }
                // Fallback nativo (sem caminho no grafo e destino distante > 320u ou já próximo <= 55u)
                var (curCppGoalX, curCppGoalY, _) = MemoryBridge.ReadMoveToGoal(botHandle);
                bool cppGoalDrifted = MathF.Abs(curCppGoalX - goalX) > 32.0f || MathF.Abs(curCppGoalY - goalY) > 32.0f;
                bool goalChanged = cppGoalDrifted;
                if (!goalChanged && _lastWrittenGoalBySlot.TryGetValue(slot, out var prevGoal))
                {
                    float gdx = goalX - prevGoal.X;
                    float gdy = goalY - prevGoal.Y;
                    float gdz = goalZ - prevGoal.Z;
                    goalChanged = (gdx * gdx + gdy * gdy + gdz * gdz) > (48.0f * 48.0f);
                }
                int pathLen = MemoryBridge.ReadPathLength(botHandle);
                int lastPathTick = _lastComputePathTickBySlot.TryGetValue(slot, out int lt) ? lt : -9999;
                if (goalChanged || pathLen <= 0 || (currentTick - lastPathTick) >= 24)
                {
                    MemoryBridge.WriteMoveToGoalAndRouteType(botHandle, goalX, goalY, goalZ, RouteTypeFastest);
                    bot.GoalPosition[0] = goalX;
                    bot.GoalPosition[1] = goalY;
                    bot.GoalPosition[2] = goalZ;
                    bot.RepathTimer.Duration = 0f;
                    bot.RepathTimer.Timestamp = 0f;
                    _lastWrittenGoalBySlot[slot] = (goalX, goalY, goalZ);
                    _lastComputePathTickBySlot[slot] = currentTick;
                }
            }

            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool ApplyWalkableUtilityPortalDrive(
        CCSPlayerController? controller,
        CCSBot? bot,
        int slot,
        int currentTick,
        float currentTime,
        float goalX,
        float goalY,
        float goalZ,
        bool isObjectiveLocked)
    {
        if (IsFreezeTimeActive)
        {
            _utilityCornerStuckBySlot.Remove(slot);
            return false;
        }
        if (bot == null || controller == null || !controller.IsValid || !controller.PawnIsAlive ||
            bot.IsEnemyVisible || isObjectiveLocked)
        {
            _utilityCornerStuckBySlot.Remove(slot);
            return false;
        }

        var pawn = controller.PlayerPawn.Value;
        var pos = pawn?.AbsOrigin;
        if (pawn == null || pos == null)
        {
            return false;
        }

        nint botHandle = bot.Handle;
        if (!IsSafeNativeHandle(botHandle))
        {
            return false;
        }

        uint flags = 1u;
        MoveType_t moveType = MoveType_t.MOVETYPE_WALK;
        try
        {
            flags = pawn.Flags;
            moveType = pawn.ActualMoveType;
        }
        catch { }

        bool onGround = (flags & 1u) != 0u;
        bool onLadder = moveType == MoveType_t.MOVETYPE_LADDER;

        try
        {
            bot.SafeTime = 0.0f;
            bot.HasVisitedEnemySpawn = false;
            bot.IsStopping = false;
            bot.WaitTimer.Duration = 0f;
            bot.WaitTimer.Timestamp = 0f;
            bot.TaskEntity.Raw = uint.MaxValue;
            bot.GoalEntity.Raw = uint.MaxValue;

            float rawDx = goalX - pos.X;
            float rawDy = goalY - pos.Y;
            float rawDist2D = MathF.Sqrt(rawDx * rawDx + rawDy * rawDy);

            float curVx = pawn.AbsVelocity?.X ?? 0f;
            float curVy = pawn.AbsVelocity?.Y ?? 0f;
            float curVz = pawn.AbsVelocity?.Z ?? 0f;
            float curSpeed2D = MathF.Sqrt(curVx * curVx + curVy * curVy);

            // Objetivo 2: quando preso em quina/obstáculo longe da tolerância fina (> 42u, ex.: area 1862 na Van B ou quina 58u no Bomb A),
            // cede temporariamente (2.5s) ao pathfinder nativo do CCSBot em vez de manter OffsetPathLength = 0 para sempre.
            if (rawDist2D > 42.0f)
            {
                if (!_utilityProgressAnchorBySlot.TryGetValue(slot, out var uAnc))
                {
                    uAnc = (pos.X, pos.Y, currentTime, -1f);
                    _utilityProgressAnchorBySlot[slot] = uAnc;
                }
                else
                {
                    float uadx = pos.X - uAnc.AnchorX;
                    float uady = pos.Y - uAnc.AnchorY;
                    float uProg = MathF.Sqrt(uadx * uadx + uady * uady);
                    float uStall = MathF.Max(0f, currentTime - uAnc.AnchorTime);
                    if (uProg >= 48.0f)
                    {
                        uAnc = (pos.X, pos.Y, currentTime, uAnc.NativeFallbackUntilTime);
                        _utilityProgressAnchorBySlot[slot] = uAnc;
                        uStall = 0f;
                    }

                    bool uInFallback = currentTime < uAnc.NativeFallbackUntilTime;
                    float uStuckDur = _utilityCornerStuckBySlot.TryGetValue(slot, out var uCstCheck)
                        ? MathF.Max(0f, currentTime - uCstCheck.SinceTime)
                        : 0f;
                    if (ShouldYieldToNativeNavFallback(uStuckDur, uStall, uProg, uInFallback))
                    {
                        if (!uInFallback)
                        {
                            _utilityProgressAnchorBySlot[slot] = (pos.X, pos.Y, currentTime, currentTime + 2.5f);
                            _utilityCornerStuckBySlot.Remove(slot);
                        }
                        MemoryBridge.WriteMoveToGoalAndRouteType(botHandle, goalX, goalY, goalZ, RouteTypeFastest);
                        bot.GoalPosition[0] = goalX;
                        bot.GoalPosition[1] = goalY;
                        bot.GoalPosition[2] = goalZ;
                        bot.RepathTimer.Duration = 0f;
                        bot.RepathTimer.Timestamp = 0f;
                        _lastWrittenGoalBySlot[slot] = (goalX, goalY, goalZ);
                        _lastComputePathTickBySlot[slot] = currentTick;
                        return true;
                    }
                }
            }
            else
            {
                _utilityProgressAnchorBySlot.Remove(slot);
            }

            // Preserva m_pathLength/m_pathIndex nativos (zerá-los causava 0xC0000005 em server.dll+0x3363a7).
            MemoryBridge.WriteMoveToGoalAndRouteType(botHandle, goalX, goalY, goalZ, RouteTypeFastest);
            bot.GoalPosition[0] = goalX;
            bot.GoalPosition[1] = goalY;
            bot.GoalPosition[2] = goalZ;
            bot.RepathTimer.Duration = 2.0f;
            bot.RepathTimer.Timestamp = currentTime + 2.0f;
            _lastWrittenGoalBySlot[slot] = (goalX, goalY, goalZ);
            _lastComputePathTickBySlot[slot] = currentTick;

            if (!onGround || onLadder)
            {
                return true;
            }

            float steerX = goalX;
            float steerY = goalY;
            float steerZ = goalZ;
            if (rawDist2D > 42.0f && NavMeshGraph.Default != null &&
                NavMeshGraph.Default.TryGetWalkableSteerTargetAlongPath(
                    pos.X, pos.Y, pos.Z,
                    goalX, goalY, goalZ,
                    out float navX, out float navY, out float navZ))
            {
                steerX = navX;
                steerY = navY;
                steerZ = navZ;
            }

            float sdx = steerX - pos.X;
            float sdy = steerY - pos.Y;
            float sDist = MathF.Sqrt(sdx * sdx + sdy * sdy);
            if (sDist <= 1.0f && rawDist2D > 42.0f)
            {
                // Se o midpoint do portal coincidir com a posição atual, direciona diretamente ao StandSpot
                sdx = rawDx;
                sdy = rawDy;
                sDist = rawDist2D;
            }
            if (sDist <= 1.0f)
            {
                return true;
            }

            float nx = sdx / sDist;
            float ny = sdy / sDist;

            float targetVz = curVz;
            float effectiveUtilSpeed2D = SampleEffectiveSpeed2D(slot, pos.X, pos.Y, currentTime, curSpeed2D);
            if (rawDist2D > 42.0f && effectiveUtilSpeed2D < 35.0f)
            {
                if (!_utilityCornerStuckBySlot.TryGetValue(slot, out var cst))
                {
                    _utilityCornerStuckBySlot[slot] = (currentTime, -1f, 1, 0, -100f);
                }
                else
                {
                    float stuckDuration = MathF.Max(0f, currentTime - cst.SinceTime);
                    float sinceLastStep = currentTime - cst.LastStepUpTime;
                    if (currentTime < cst.NudgeUntilTime)
                    {
                        var rec = ComputeCornerAndStepRecovery(stuckDuration, Math.Max(1, cst.EscalationStage), cst.Side, pos.Z, steerZ, curVz, sinceLastStep);
                        if (MathF.Abs(rec.NudgeDegrees) > 0.1f)
                        {
                            float angleRad = rec.NudgeDegrees * (MathF.PI / 180.0f);
                            float cosA = MathF.Cos(angleRad);
                            float sinA = MathF.Sin(angleRad);
                            float rnx = nx * cosA - ny * sinA;
                            float rny = nx * sinA + ny * cosA;
                            nx = rnx;
                            ny = rny;
                        }
                        if (rec.ApplyStepUpImpulse)
                        {
                            targetVz = rec.StepUpVz;
                            _utilityCornerStuckBySlot[slot] = (cst.SinceTime, cst.NudgeUntilTime, cst.Side, cst.EscalationStage, currentTime);
                        }
                    }
                    else if (stuckDuration > 0.30f)
                    {
                        int nextStage = cst.EscalationStage + 1;
                        int nextSide = -cst.Side;
                        var rec = ComputeCornerAndStepRecovery(stuckDuration, nextStage, nextSide, pos.Z, steerZ, curVz, sinceLastStep);
                        if (MathF.Abs(rec.NudgeDegrees) > 0.1f)
                        {
                            float angleRad = rec.NudgeDegrees * (MathF.PI / 180.0f);
                            float cosA = MathF.Cos(angleRad);
                            float sinA = MathF.Sin(angleRad);
                            float rnx = nx * cosA - ny * sinA;
                            float rny = nx * sinA + ny * cosA;
                            nx = rnx;
                            ny = rny;
                        }
                        float newLastStep = cst.LastStepUpTime;
                        if (rec.ApplyStepUpImpulse)
                        {
                            targetVz = rec.StepUpVz;
                            newLastStep = currentTime;
                        }
                        _utilityCornerStuckBySlot[slot] = (cst.SinceTime, currentTime + 0.55f, nextSide, nextStage, newLastStep);
                    }
                }
            }
            else if (effectiveUtilSpeed2D >= 45.0f || rawDist2D <= 42.0f)
            {
                _utilityCornerStuckBySlot.Remove(slot);
            }

            float speedCap = rawDist2D < 90.0f
                ? Math.Clamp(rawDist2D * 2.0f, 36.0f, 120.0f)
                : 215.0f;
            float desVx = nx * speedCap;
            float desVy = ny * speedCap;
            float dvx = desVx - curVx;
            float dvy = desVy - curVy;
            float dvMag = MathF.Sqrt(dvx * dvx + dvy * dvy);
            const float maxDeltaV = 28.0f;
            if (dvMag > maxDeltaV && dvMag > 0.001f)
            {
                float scale = maxDeltaV / dvMag;
                dvx *= scale;
                dvy *= scale;
            }

            if (pawn.IsValid)
            {
                var tpVelDelta = new Vector(curVx + dvx, curVy + dvy, targetVz);
                CsBotManager.Telemetry.FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, null, tpVelDelta, "MovementAuthorityIsolation.ApplyVelocityNudge");
                pawn.Teleport(null, null, tpVelDelta);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static void SilenceNativePathingForUtilityBrake(CCSBot? bot, float currentTime, float curX, float curY, float curZ)
    {
        if (bot == null) return;
        nint botHandle = bot.Handle;
        if (!IsSafeNativeHandle(botHandle)) return;

        try
        {
            // Preserva m_pathLength/m_pathIndex nativos; usa IsStopping + goal=curPos para freio estável sem crash.
            bot.IsStopping = true;
            MemoryBridge.WriteMoveToGoal(botHandle, curX, curY, curZ);
            bot.GoalPosition[0] = curX;
            bot.GoalPosition[1] = curY;
            bot.GoalPosition[2] = curZ;
            bot.RepathTimer.Duration = 1.0f;
            bot.RepathTimer.Timestamp = currentTime + 1.0f;
        }
        catch { }
    }
}

public sealed class MovementAuthorityLeaseManager
{
    private readonly Dictionary<int, MovementAuthorityLease> _leasesByRound = new();
    private readonly List<CompetingWriterAttemptRecord> _suppressedAttempts = new();
    private readonly List<CanaryTickAuthorityRecord> _tickRecords = new();

    private bool? _killSwitchRuntimeOverride;
    private CanaryIsolationMode? _isolationModeRuntimeOverride;
    private int _leasesAcquired;
    private int _leasesReleased;
    private int _activeLeasesAtRoundEnd;
    private int _unauthorizedOverwrites;
    private int _fallbackRestorations;
    private int _leaseReleaseFailures;
    private int _continuousJumpDetections;
    private int _continuousUsercmdDetections;

    private readonly Dictionary<int, int> _consecutiveJumpTicksBySlot = new();
    private readonly Dictionary<int, int> _consecutiveUsercmdTicksBySlot = new();

    public MovementAuthorityLease? ActiveLease { get; private set; }
    public IReadOnlyDictionary<int, MovementAuthorityLease> LeasesByRound => _leasesByRound;
    public IReadOnlyList<CompetingWriterAttemptRecord> SuppressedAttempts => _suppressedAttempts;
    public IReadOnlyList<CanaryTickAuthorityRecord> TickRecords => _tickRecords;

    public int LeasesAcquired => _leasesAcquired;
    public int LeasesReleased => _leasesReleased;
    public int ActiveLeasesAtRoundEnd => _activeLeasesAtRoundEnd;
    public int UnauthorizedOverwrites => _unauthorizedOverwrites;
    public int FallbackRestorations => _fallbackRestorations;
    public int LeaseReleaseFailures => _leaseReleaseFailures;
    public int ContinuousJumpDetections => _continuousJumpDetections;
    public int ContinuousUsercmdDetections => _continuousUsercmdDetections;

    public void SetKillSwitchOverride(bool? enabled, int currentTick = 0, Action<MovementAuthorityLease>? restoreAction = null)
    {
        _killSwitchRuntimeOverride = enabled;
        if (enabled == false && ActiveLease != null && ActiveLease.IsActive)
        {
            ReleaseLease(ActiveLease.RoundId, currentTick, "KILL_SWITCH_DISABLED", restoreAction);
        }
    }

    public void SetIsolationModeOverride(CanaryIsolationMode? mode)
    {
        _isolationModeRuntimeOverride = mode;
    }

    public bool IsCanaryEnabled()
    {
        if (_killSwitchRuntimeOverride.HasValue)
        {
            return _killSwitchRuntimeOverride.Value;
        }

        const string flagPath = @"E:\CS2_AI_Server\debug_logs\canary_enabled.flag";
        try
        {
            if (File.Exists(flagPath))
            {
                string val = File.ReadAllText(flagPath).Trim().ToLowerInvariant();
                if (val == "false" || val == "0" || val == "off") return false;
                if (val == "true" || val == "1" || val == "on") return true;
            }
        }
        catch { }

        string? env = Environment.GetEnvironmentVariable("CSBOT_OPENING_CANARY_ENABLED");
        if (!string.IsNullOrWhiteSpace(env))
        {
            string norm = env.Trim().ToLowerInvariant();
            if (norm == "false" || norm == "0" || norm == "off") return false;
        }
        return true;
    }

    public CanaryIsolationMode GetIsolationMode()
    {
        if (!IsCanaryEnabled())
        {
            return CanaryIsolationMode.CanaryDisabled;
        }
        if (_isolationModeRuntimeOverride.HasValue)
        {
            return _isolationModeRuntimeOverride.Value;
        }

        const string modeFlagPath = @"E:\CS2_AI_Server\debug_logs\canary_isolation_mode.flag";
        try
        {
            if (File.Exists(modeFlagPath))
            {
                string rawFlag = File.ReadAllText(modeFlagPath).Trim().ToUpperInvariant();
                return ParseIsolationMode(rawFlag);
            }
        }
        catch { }

        string? env = Environment.GetEnvironmentVariable("CSBOT_CANARY_ISOLATION_MODE");
        if (!string.IsNullOrWhiteSpace(env))
        {
            return ParseIsolationMode(env.Trim().ToUpperInvariant());
        }
        return CanaryIsolationMode.LeaseIsolated;
    }

    private static CanaryIsolationMode ParseIsolationMode(string raw)
    {
        return raw switch
        {
            "BASELINE" or "BASELINE_NO_ISOLATION" or "EXP_A" => CanaryIsolationMode.BaselineNoIsolation,
            "EXTERNAL_DISABLED" or "EXTERNAL_PLUGINS_DISABLED" or "EXP_B" => CanaryIsolationMode.ExternalPluginsDisabled,
            "DISABLED" or "CANARY_DISABLED" or "OFF" or "EXP_D" => CanaryIsolationMode.CanaryDisabled,
            _ => CanaryIsolationMode.LeaseIsolated,
        };
    }

    public bool IsSlotLeasedByCanary(int botSlot, int? roundId = null)
    {
        if (_activeLeasesBySlot.TryGetValue(botSlot, out var slotLease) && slotLease.IsActive)
        {
            if (!roundId.HasValue || slotLease.RoundId == roundId.Value)
            {
                return true;
            }
        }
        if (ActiveLease == null || !ActiveLease.IsActive) return false;
        if (ActiveLease.BotSlot != botSlot) return false;
        if (roundId.HasValue && ActiveLease.RoundId != roundId.Value) return false;
        return true;
    }

    public bool HasActiveLease(int botSlot) => IsSlotLeasedByCanary(botSlot);
    public int ActiveLeaseCount => _activeLeasesBySlot.Values.Count(l => l.IsActive);
    public IReadOnlyCollection<MovementAuthorityLease> ActiveLeases => _activeLeasesBySlot.Values.Where(l => l.IsActive).ToList();
    public MovementAuthorityLease? GetActiveLeaseForSlot(int botSlot) =>
        _activeLeasesBySlot.TryGetValue(botSlot, out var l) && l.IsActive ? l : null;
    public int MaxConcurrentLeases { get; set; } = 1;
    public int MaxConcurrentCtLeases { get; set; } = 5;
    public int MaxConcurrentTrLeases { get; set; } = 5;
    public int MaxConcurrentTotalLeases { get; set; } = 10;

    public int ActiveLeaseCountByTeam(string team)
    {
        string norm = (team ?? string.Empty).Trim().ToUpperInvariant();
        if (norm == "TR") norm = "T";
        if (norm == "CT") norm = "CT";
        return _activeLeasesBySlot.Values.Count(l => l.IsActive && string.Equals(l.Team, norm, StringComparison.OrdinalIgnoreCase));
    }

    public int ActiveLeaseCountTotal => ActiveLeaseCount;
    public int AccountingResidue => Math.Max(0, _leasesAcquired - _leasesReleased);
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, MovementAuthorityLease> _activeLeasesBySlot = new();

    private readonly List<GoalWriteAuditEntry> _goalWriteAudit = new();
    public IReadOnlyList<GoalWriteAuditEntry> GoalWriteAudit => _goalWriteAudit;

    public void RecordGoalWriteAudit(
        string writerId,
        int tick,
        int roundId,
        int botSlot,
        string tickPhase,
        float[] previousGoal,
        float[] newGoal,
        string reason,
        bool leaseActive,
        bool writeAccepted,
        bool writeSuppressed)
    {
        _goalWriteAudit.Add(new GoalWriteAuditEntry
        {
            WriterId = writerId,
            Tick = tick,
            RoundId = roundId,
            BotSlot = botSlot,
            TickPhase = tickPhase,
            PreviousGoal = previousGoal,
            NewGoal = newGoal,
            Reason = reason,
            LeaseActive = leaseActive,
            WriteAccepted = writeAccepted,
            WriteSuppressed = writeSuppressed,
        });
    }

    public bool TryAcquireLease(
        int roundId,
        int botSlot,
        string playerPseudonym,
        string team,
        string routeId,
        int acquiredTick,
        int maxDurationTicks,
        bool isOpeningPhase,
        CanaryTeamMode teamMode,
        NativeBotStateSnapshot? originalState,
        out MovementAuthorityLease? lease,
        out string rejectionReason)
    {
        lease = null;
        if (!IsCanaryEnabled() || GetIsolationMode() == CanaryIsolationMode.CanaryDisabled)
        {
            rejectionReason = "KILL_SWITCH_DISABLED";
            return false;
        }
        if (teamMode == CanaryTeamMode.Off)
        {
            rejectionReason = "CANARY_MODE_OFF";
            return false;
        }
        string normTeam = (team.Equals("T", StringComparison.OrdinalIgnoreCase) || team.Equals("TR", StringComparison.OrdinalIgnoreCase)) ? "T" : "CT";
        if (teamMode == CanaryTeamMode.CtSingle && normTeam != "CT")
        {
            rejectionReason = "TR_BOT_FORBIDDEN_IN_CT_CANARY";
            return false;
        }
        if (teamMode == CanaryTeamMode.TrSingle && normTeam != "T")
        {
            rejectionReason = "CT_BOT_FORBIDDEN_IN_TR_CANARY";
            return false;
        }
        if (!isOpeningPhase)
        {
            rejectionReason = "NOT_OPENING_PHASE";
            return false;
        }
        if (MaxConcurrentLeases <= 1)
        {
            if (ActiveLease != null && ActiveLease.IsActive)
            {
                rejectionReason = "ACTIVE_LEASE_ALREADY_EXISTS";
                return false;
            }
            if (_leasesByRound.ContainsKey(roundId))
            {
                rejectionReason = "MAX_ONE_LEASE_PER_ROUND";
                return false;
            }
        }
        else
        {
            if (_activeLeasesBySlot.TryGetValue(botSlot, out var existingSlot) && existingSlot.IsActive)
            {
                rejectionReason = "SLOT_ALREADY_HAS_ACTIVE_LEASE";
                return false;
            }
            if (ActiveLeaseCount >= MaxConcurrentLeases)
            {
                rejectionReason = "MAX_CONCURRENT_LEASES_REACHED";
                return false;
            }
            if (ActiveLeaseCountTotal >= MaxConcurrentTotalLeases)
            {
                rejectionReason = "MAX_TOTAL_LEASES_REACHED";
                return false;
            }
            if (normTeam == "CT" && ActiveLeaseCountByTeam("CT") >= MaxConcurrentCtLeases)
            {
                rejectionReason = "MAX_CT_LEASES_REACHED";
                return false;
            }
            if (normTeam == "T" && ActiveLeaseCountByTeam("T") >= MaxConcurrentTrLeases)
            {
                rejectionReason = "MAX_TR_LEASES_REACHED";
                return false;
            }
        }

        int clampedDuration = Math.Clamp(maxDurationTicks, 64, 64 * 22);
        var created = new MovementAuthorityLease
        {
            RoundId = roundId,
            BotSlot = botSlot,
            PlayerPseudonym = playerPseudonym,
            Team = normTeam,
            RouteId = routeId,
            Owner = "OPENING_ROUTE_CANARY",
            AcquiredTick = acquiredTick,
            ExpiresTick = acquiredTick + clampedDuration,
            AllowedScope = "opening_navigation_only",
            IsActive = true,
            OriginalState = originalState,
        };

        ActiveLease = created;
        _activeLeasesBySlot[botSlot] = created;
        _leasesByRound[roundId] = created;
        _leasesAcquired++;
        rejectionReason = "OK";
        lease = created;
        return true;
    }

    public bool ValidateLeaseOnTick(
        int roundId,
        int botSlot,
        int currentTick,
        bool isOpeningPhase,
        string? cancelTriggerReason,
        Action<MovementAuthorityLease>? restoreAction,
        out string releaseReason)
    {
        releaseReason = string.Empty;
        MovementAuthorityLease? targetLease = null;
        if (_activeLeasesBySlot.TryGetValue(botSlot, out var slotLease) && slotLease.IsActive)
        {
            targetLease = slotLease;
        }
        else if (ActiveLease != null && ActiveLease.IsActive && ActiveLease.BotSlot == botSlot)
        {
            targetLease = ActiveLease;
        }

        if (targetLease == null)
        {
            releaseReason = "NO_ACTIVE_LEASE";
            return false;
        }
        if (targetLease.RoundId != roundId || targetLease.BotSlot != botSlot)
        {
            releaseReason = "LEASE_SLOT_OR_ROUND_MISMATCH";
            return false;
        }
        if (!IsCanaryEnabled())
        {
            releaseReason = "KILL_SWITCH_DISABLED";
            ReleaseLeaseForSlot(roundId, botSlot, currentTick, releaseReason, restoreAction);
            return false;
        }
        if (!string.IsNullOrEmpty(cancelTriggerReason))
        {
            releaseReason = cancelTriggerReason;
            ReleaseLeaseForSlot(roundId, botSlot, currentTick, releaseReason, restoreAction);
            return false;
        }
        if (!isOpeningPhase)
        {
            releaseReason = "OPENING_PHASE_ENDED";
            ReleaseLeaseForSlot(roundId, botSlot, currentTick, releaseReason, restoreAction);
            return false;
        }
        if (currentTick >= targetLease.ExpiresTick)
        {
            releaseReason = "LEASE_EXPIRED_TIMEOUT";
            ReleaseLeaseForSlot(roundId, botSlot, currentTick, releaseReason, restoreAction);
            return false;
        }
        return true;
    }

    /// <summary>
    /// Retorna false quando o writer concorrente deve ser suprimido porque o botSlot possui lease ativo.
    /// Retorna true para todos os outros 9 bots ou após liberação do lease.
    /// </summary>
    public bool AllowCompetingWriter(
        int roundId,
        int botSlot,
        int currentTick,
        string writerId,
        string fieldOrCommand,
        bool isEmergencyReleaseTrigger = false,
        Action<MovementAuthorityLease>? restoreAction = null)
    {
        if (!IsSlotLeasedByCanary(botSlot, roundId))
        {
            return true;
        }

        if (isEmergencyReleaseTrigger)
        {
            ReleaseLease(roundId, currentTick, $"EMERGENCY_PREEMPT:{writerId}", restoreAction);
            return true;
        }

        bool suppress = GetIsolationMode() != CanaryIsolationMode.BaselineNoIsolation;
        _suppressedAttempts.Add(new CompetingWriterAttemptRecord
        {
            Tick = currentTick,
            RoundId = roundId,
            BotSlot = botSlot,
            WriterId = writerId,
            FieldOrCommand = fieldOrCommand,
            Suppressed = suppress,
            Reason = suppress ? "SUPPRESSED_BY_MOVEMENT_AUTHORITY_LEASE" : "OBSERVED_IN_BASELINE_MODE",
        });

        return !suppress;
    }

    public bool ReleaseLease(
        int roundId,
        int currentTick,
        string reason,
        Action<MovementAuthorityLease>? restoreAction = null)
    {
        if (!_leasesByRound.TryGetValue(roundId, out var lease))
        {
            if (ActiveLease != null && ActiveLease.IsActive)
            {
                lease = ActiveLease;
            }
            else
            {
                return false;
            }
        }

        return ReleaseLeaseInternal(lease, currentTick, reason, restoreAction);
    }

    public bool ReleaseLeaseForSlot(
        int roundId,
        int botSlot,
        int currentTick,
        string reason,
        Action<MovementAuthorityLease>? restoreAction = null)
    {
        if (_activeLeasesBySlot.TryGetValue(botSlot, out var slotLease) && slotLease.IsActive)
        {
            if (slotLease.RoundId == roundId || roundId <= 0)
            {
                return ReleaseLeaseInternal(slotLease, currentTick, reason, restoreAction);
            }
        }
        if (ActiveLease != null && ActiveLease.IsActive && ActiveLease.BotSlot == botSlot)
        {
            return ReleaseLeaseInternal(ActiveLease, currentTick, reason, restoreAction);
        }
        return false;
    }

    public void ReleaseAllLeases(
        int currentTick,
        string reason,
        Action<MovementAuthorityLease>? restoreAction = null)
    {
        foreach (var kv in _activeLeasesBySlot.ToArray())
        {
            if (kv.Value.IsActive)
            {
                ReleaseLeaseInternal(kv.Value, currentTick, reason, restoreAction);
            }
        }
        if (ActiveLease != null && ActiveLease.IsActive)
        {
            ReleaseLeaseInternal(ActiveLease, currentTick, reason, restoreAction);
        }
    }

    private bool ReleaseLeaseInternal(
        MovementAuthorityLease lease,
        int currentTick,
        string reason,
        Action<MovementAuthorityLease>? restoreAction)
    {
        if (!lease.IsActive)
        {
            return true; // Idempotente
        }

        lease.IsActive = false;
        lease.ReleasedTick = currentTick;
        lease.ReleaseReason = string.IsNullOrWhiteSpace(reason) ? "UNSPECIFIED_RELEASE" : reason;
        _leasesReleased++;
        _activeLeasesBySlot.TryRemove(lease.BotSlot, out _);

        if (ReferenceEquals(ActiveLease, lease))
        {
            ActiveLease = null;
        }

        try
        {
            if (!lease.FallbackRestored)
            {
                restoreAction?.Invoke(lease);
                lease.FallbackRestored = true;
                _fallbackRestorations++;
            }
        }
        catch
        {
            _leaseReleaseFailures++;
            return false;
        }

        return true;
    }

    public void OnRoundEnd(int roundId, int currentTick, Action<MovementAuthorityLease>? restoreAction = null)
    {
        ReleaseAllLeases(currentTick, "ROUND_END", restoreAction);
        if (ActiveLeaseCount > 0 || (ActiveLease != null && ActiveLease.IsActive))
        {
            _activeLeasesAtRoundEnd++;
        }
    }

    public void OnPluginUnload(int currentTick, Action<MovementAuthorityLease>? restoreAction = null)
    {
        ReleaseAllLeases(currentTick, "PLUGIN_UNLOAD", restoreAction);
    }

    public CanaryTickAuthorityRecord RecordTickVerification(
        int tick,
        int roundId,
        int botSlot,
        string playerPseudonym,
        string routeId,
        int waypointIndex,
        float[] activeWaypoint,
        float[] goalBeforeCanary,
        float[] goalAfterCanary,
        float[] goalEndOfTick,
        float[] subpathGoalEndOfTick,
        string movementSourceApplied,
        string nativeState,
        int nativeTask,
        int nativePathLength,
        bool botStateIsolated,
        string weaponState,
        double velocityXy,
        bool jumpButtonActive,
        bool usercmdVectorActive,
        bool tickOrderValid = true)
    {
        bool leaseActive = IsSlotLeasedByCanary(botSlot, roundId);
        var mode = GetIsolationMode();

        bool overwriteDetected = false;
        if (leaseActive && activeWaypoint.Length == 3 && goalEndOfTick.Length == 3)
        {
            double dx = goalEndOfTick[0] - activeWaypoint[0];
            double dy = goalEndOfTick[1] - activeWaypoint[1];
            double dz = Math.Abs(goalEndOfTick[2] - activeWaypoint[2]);
            double errXy = Math.Sqrt(dx * dx + dy * dy);
            if (errXy > 4.0 || dz > 4.0)
            {
                overwriteDetected = true;
                _unauthorizedOverwrites++;
            }
        }

        int jumpStreak = jumpButtonActive ? (_consecutiveJumpTicksBySlot.GetValueOrDefault(botSlot, 0) + 1) : 0;
        _consecutiveJumpTicksBySlot[botSlot] = jumpStreak;
        bool contJump = jumpStreak > 2;
        if (contJump) _continuousJumpDetections++;

        int ucmdStreak = usercmdVectorActive ? (_consecutiveUsercmdTicksBySlot.GetValueOrDefault(botSlot, 0) + 1) : 0;
        _consecutiveUsercmdTicksBySlot[botSlot] = ucmdStreak;
        bool contUcmd = ucmdStreak > 2;
        if (contUcmd) _continuousUsercmdDetections++;

        var competingThisTick = _suppressedAttempts
            .Where(a => a.RoundId == roundId && a.BotSlot == botSlot && a.Tick == tick)
            .Select(a => $"{a.WriterId}:{a.FieldOrCommand}")
            .Distinct()
            .ToList();
        if (overwriteDetected && competingThisTick.Count == 0)
        {
            competingThisTick.Add("UNKNOWN_POST_CANARY_WRITER");
            RecordGoalWriteAudit(
                writerId: "UNKNOWN_POST_CANARY_WRITER",
                tick: tick,
                roundId: roundId,
                botSlot: botSlot,
                tickPhase: "END_OF_TICK_VERIFY",
                previousGoal: activeWaypoint,
                newGoal: goalEndOfTick,
                reason: "POST_CANARY_GOAL_DRIFT_DETECTED",
                leaseActive: leaseActive,
                writeAccepted: false,
                writeSuppressed: false);
        }

        var rec = new CanaryTickAuthorityRecord
        {
            Tick = tick,
            RoundId = roundId,
            BotSlot = botSlot,
            PlayerPseudonym = playerPseudonym,
            IsolationMode = mode.ToString(),
            CanaryActive = leaseActive,
            LeaseActive = leaseActive,
            LeaseOwner = leaseActive ? "OPENING_ROUTE_CANARY" : "UTILITY_AI",
            RouteId = routeId,
            WaypointIndex = waypointIndex,
            ActiveWaypoint = activeWaypoint,
            GoalBeforeCanary = goalBeforeCanary,
            GoalAfterCanary = goalAfterCanary,
            GoalEndOfTick = goalEndOfTick,
            SubpathGoalEndOfTick = subpathGoalEndOfTick,
            UnauthorizedOverwriteDetected = overwriteDetected,
            CompetingWritersDetected = competingThisTick,
            MovementSourceApplied = movementSourceApplied,
            NativeState = nativeState,
            NativeTask = nativeTask,
            NativePathLength = nativePathLength,
            BotStateIsolated = botStateIsolated,
            WeaponState = weaponState,
            VelocityXy = Math.Round(velocityXy, 2),
            ContinuousJumpDetected = contJump,
            ContinuousUsercmdDetected = contUcmd,
            TickOrderValid = tickOrderValid,
        };

        _tickRecords.Add(rec);
        return rec;
    }

    public AuthorityAccountingSummary ComputeAccountingSummary()
    {
        int activeNow = (ActiveLease != null && ActiveLease.IsActive) ? 1 : 0;
        int residue = Math.Abs(_leasesAcquired - _leasesReleased - activeNow) + _activeLeasesAtRoundEnd + _leaseReleaseFailures;
        return new AuthorityAccountingSummary
        {
            LeasesAcquired = _leasesAcquired,
            LeasesReleased = _leasesReleased,
            ActiveLeasesAtRoundEnd = _activeLeasesAtRoundEnd,
            UnauthorizedOverwrites = _unauthorizedOverwrites,
            SuppressedWriterAttempts = _suppressedAttempts.Count(a => a.Suppressed),
            FallbackRestorations = _fallbackRestorations,
            LeaseReleaseFailures = _leaseReleaseFailures,
            ContinuousJumpDetections = _continuousJumpDetections,
            ContinuousUsercmdDetections = _continuousUsercmdDetections,
            AuthorityResidue = residue,
        };
    }

    public void FlushAuthorityArtifacts(string logDir)
    {
        try
        {
            Directory.CreateDirectory(logDir);
            string tickPath = Path.Combine(logDir, "canary_authority_ticks.jsonl");
            using (var sw = new StreamWriter(tickPath, append: false))
            {
                foreach (var r in _tickRecords)
                {
                    sw.WriteLine(JsonSerializer.Serialize(r));
                }
            }

            string acctPath = Path.Combine(logDir, "canary_authority_accounting.json");
            var payload = new
            {
                summary = ComputeAccountingSummary(),
                leases = _leasesByRound.Values.ToList(),
                competing_writer_attempts = _suppressedAttempts,
                goal_write_audit = _goalWriteAudit,
            };
            File.WriteAllText(acctPath, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        }
        catch { }
    }
}
