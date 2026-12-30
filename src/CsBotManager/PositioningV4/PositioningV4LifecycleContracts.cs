using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Text;

namespace CsBotManager.PositioningV4;

public enum PositioningV4ExecutionPhase
{
    PLAN_STABLE = 0,
    PRE_ACTIVATION_VALIDATED = 1,
    OPENING_TRANSIT = 2,
    STAGING_APPROACH = 3,
    STAGING_READY = 4,
    SYNCHRONIZED_RELEASE = 5,
    FINAL_APPROACH_V3 = 6,
    READY_ON_SPOT = 7,
    PLAN_COMPLETED = 8,
    PLAN_CANCELLED = 9,
    UTILITY_RESTORED = 10,
}

public sealed class PositioningV4FeatureFlags
{
    // Feature flags obrigatoriamente default OFF (Guardrail 2B.12 / 2B.12-R1)
    public bool PositioningV4Enabled { get; set; } = false;
    public bool PositioningV4FullRouteExecutionEnabled { get; set; } = false;
    public bool PositioningV4TrTwoBotEnabled { get; set; } = false;

    public bool IsFullRouteTrTwoBotActive =>
        PositioningV4Enabled && PositioningV4FullRouteExecutionEnabled && PositioningV4TrTwoBotEnabled;

    public static PositioningV4FeatureFlags FromEnvironmentOrDefault()
    {
        static bool ReadFlag(string envName)
        {
            string? val = Environment.GetEnvironmentVariable(envName);
            return string.Equals(val, "true", StringComparison.OrdinalIgnoreCase)
                || string.Equals(val, "1", StringComparison.OrdinalIgnoreCase);
        }

        return new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = ReadFlag("CSBOT_POSITIONING_V4_ENABLED"),
            PositioningV4FullRouteExecutionEnabled = ReadFlag("CSBOT_POSITIONING_V4_FULL_ROUTE_ENABLED"),
            PositioningV4TrTwoBotEnabled = ReadFlag("CSBOT_POSITIONING_V4_TR_TWO_BOT_ENABLED"),
        };
    }
}

public sealed record PositioningV4PhaseDeadline(
    PositioningV4ExecutionPhase Phase,
    double PhaseDeadlineMs,
    double GlobalTacticalDeadlineMs);

public sealed record PositioningV4PhaseTransition(
    PositioningV4ExecutionPhase Origin,
    PositioningV4ExecutionPhase Destination,
    string Trigger,
    int Tick,
    string PlanHash,
    string PhaseHash,
    string Reason);

public sealed record PositioningV4ExecutionCancellation(
    string Reason,
    PositioningV4ExecutionPhase CancelledFromPhase,
    int Tick,
    bool CollectiveAbort,
    bool MovementCleaned,
    bool WeaponWriterReleased,
    bool LeasesReleased,
    bool ReservationsReleased,
    bool CorridorTokensReleased,
    bool UtilityRestored);

public sealed class PositioningV4TeamExecutionLifecycle
{
    public const double GlobalTacticalDeadlineMs = 38000.0;
    public const double FrozenV3RouteTimeoutMs = 18000.0; // V3 congelado e inalterado!
    public const double OpeningPhaseDeadlineMs = 14000.0;
    public const double StagingApproachDeadlineMs = 18000.0;
    public const double StagingReadyHoldDeadlineMs = 3000.0;
    public const double ReadyDwellMs = 2500.0;
    public const double MaxOneTickQuantizationMs = 16.0;
    public const int MaxPausedDeadlineTicksPerPhase = 320; // 5.0s teto rigido de pausa por fase (H-TR-03)
    public const int MaxPausedDeadlineTicksGlobal = 480;   // 7.5s teto rigido global de pausa (H-TR-03)

    private readonly HashSet<PositioningV4ExecutionPhase> _quantizationUsedPhases = new();
    private int _pausedPhaseTicks;
    private int _pausedGlobalTicks;
    private int _lastPausedTick = -1;

    public int PausedPhaseTicks => _pausedPhaseTicks;
    public int PausedGlobalTicks => _pausedGlobalTicks;

    public PositioningV4ExecutionPhase CurrentPhase { get; private set; } = PositioningV4ExecutionPhase.PLAN_STABLE;
    public string PlanId { get; }
    public string PlanHash { get; }
    public int GlobalStartTick { get; private set; }
    public int PhaseStartTick { get; private set; }
    public string CurrentPhaseHash => ComputePhaseHash(PlanHash, CurrentPhase, PhaseStartTick);
    public List<PositioningV4PhaseTransition> TransitionHistory { get; } = new();
    public PositioningV4ExecutionCancellation? Cancellation { get; private set; }

    public bool IsActive =>
        CurrentPhase != PositioningV4ExecutionPhase.PLAN_COMPLETED
        && CurrentPhase != PositioningV4ExecutionPhase.PLAN_CANCELLED
        && CurrentPhase != PositioningV4ExecutionPhase.UTILITY_RESTORED;

    public PositioningV4TeamExecutionLifecycle(string planId, string planHash, int startTick)
    {
        PlanId = planId;
        PlanHash = planHash;
        GlobalStartTick = startTick;
        PhaseStartTick = startTick;
    }

    public static double GetPhaseDeadlineMs(PositioningV4ExecutionPhase phase) => phase switch
    {
        PositioningV4ExecutionPhase.PLAN_STABLE => 500.0,
        PositioningV4ExecutionPhase.PRE_ACTIVATION_VALIDATED => 250.0,
        PositioningV4ExecutionPhase.OPENING_TRANSIT => OpeningPhaseDeadlineMs,
        PositioningV4ExecutionPhase.STAGING_APPROACH => StagingApproachDeadlineMs,
        PositioningV4ExecutionPhase.STAGING_READY => StagingReadyHoldDeadlineMs,
        PositioningV4ExecutionPhase.SYNCHRONIZED_RELEASE => 500.0,
        PositioningV4ExecutionPhase.FINAL_APPROACH_V3 => FrozenV3RouteTimeoutMs,
        PositioningV4ExecutionPhase.READY_ON_SPOT => ReadyDwellMs + 1500.0,
        _ => 0.0,
    };

    public bool RecordContinuityPauseTick(int currentTick)
    {
        if (!IsActive || currentTick <= _lastPausedTick) return false;
        _lastPausedTick = currentTick;
        bool paused = false;
        if (_pausedPhaseTicks < MaxPausedDeadlineTicksPerPhase)
        {
            _pausedPhaseTicks++;
            paused = true;
        }
        if (_pausedGlobalTicks < MaxPausedDeadlineTicksGlobal)
        {
            _pausedGlobalTicks++;
            paused = true;
        }
        return paused;
    }

    public double GetPhaseElapsedMs(int currentTick) =>
        Math.Max(0, (currentTick - PhaseStartTick) - _pausedPhaseTicks) * (1000.0 / 64.0);
    public double GetGlobalElapsedMs(int currentTick) =>
        Math.Max(0, (currentTick - GlobalStartTick) - _pausedGlobalTicks) * (1000.0 / 64.0);

    public bool IsDeadlineExceeded(int currentTick, out string reason) =>
        IsDeadlineExceededWithQuantization(currentTick, transitionSatisfiedThisTick: false, positiveProgressPrevTick: false, out reason, out _);

    public bool IsDeadlineExceededWithQuantization(
        int currentTick,
        bool transitionSatisfiedThisTick,
        bool positiveProgressPrevTick,
        out string reason,
        out bool quantizationTickUsed)
    {
        quantizationTickUsed = false;
        if (!IsActive)
        {
            reason = string.Empty;
            return false;
        }
        double globalMs = GetGlobalElapsedMs(currentTick);
        if (CurrentPhase >= PositioningV4ExecutionPhase.OPENING_TRANSIT && globalMs > GlobalTacticalDeadlineMs)
        {
            reason = $"GLOBAL_TACTICAL_DEADLINE_EXCEEDED:{globalMs:F0}ms";
            return true;
        }
        double phaseLimit = GetPhaseDeadlineMs(CurrentPhase);
        double phaseMs = GetPhaseElapsedMs(currentTick);
        if (phaseLimit > 0.0 && phaseMs > phaseLimit)
        {
            double overrunMs = phaseMs - phaseLimit;
            // Quantizacao estrita de 1 tick: SOMENTE quando transicao ja satisfeita neste tick,
            // progresso positivo no tick anterior, overrun <= 16ms e nunca acumulada na fase!
            if (transitionSatisfiedThisTick
                && positiveProgressPrevTick
                && overrunMs <= MaxOneTickQuantizationMs
                && !_quantizationUsedPhases.Contains(CurrentPhase))
            {
                _quantizationUsedPhases.Add(CurrentPhase);
                quantizationTickUsed = true;
                reason = string.Empty;
                return false;
            }
            reason = $"PHASE_DEADLINE_EXCEEDED:{CurrentPhase}:{phaseMs:F0}ms>{phaseLimit:F0}ms";
            return true;
        }
        reason = string.Empty;
        return false;
    }

    public bool TryTransitionTo(PositioningV4ExecutionPhase next, string trigger, int tick, string reason = "OK")
    {
        if (next == CurrentPhase) return false;
        if (CurrentPhase == PositioningV4ExecutionPhase.UTILITY_RESTORED || CurrentPhase == PositioningV4ExecutionPhase.PLAN_COMPLETED)
            return false;
        if (next != PositioningV4ExecutionPhase.PLAN_CANCELLED && next != PositioningV4ExecutionPhase.UTILITY_RESTORED && (int)next < (int)CurrentPhase)
            return false; // nunca retorna a fase concluida

        var prev = CurrentPhase;
        CurrentPhase = next;
        PhaseStartTick = tick;
        _pausedPhaseTicks = 0;
        if (next == PositioningV4ExecutionPhase.OPENING_TRANSIT)
        {
            GlobalStartTick = tick;
        }

        TransitionHistory.Add(new PositioningV4PhaseTransition(
            prev, next, trigger, tick, PlanHash, CurrentPhaseHash, reason));
        return true;
    }

    public PositioningV4ExecutionCancellation CancelFailClosed(string reason, int tick, bool collectiveAbort = true)
    {
        var from = CurrentPhase;
        if (CurrentPhase != PositioningV4ExecutionPhase.PLAN_CANCELLED && CurrentPhase != PositioningV4ExecutionPhase.UTILITY_RESTORED)
        {
            TryTransitionTo(PositioningV4ExecutionPhase.PLAN_CANCELLED, "FAIL_CLOSED_CANCEL", tick, reason);
        }
        Cancellation = new PositioningV4ExecutionCancellation(
            reason, from, tick, collectiveAbort,
            MovementCleaned: true,
            WeaponWriterReleased: true,
            LeasesReleased: true,
            ReservationsReleased: true,
            CorridorTokensReleased: true,
            UtilityRestored: false);
        return Cancellation;
    }

    public void MarkUtilityRestored(int tick, string reason)
    {
        TryTransitionTo(PositioningV4ExecutionPhase.UTILITY_RESTORED, "UTILITY_AI_RESTORED", tick, reason);
        if (Cancellation != null)
        {
            Cancellation = Cancellation with { UtilityRestored = true };
        }
    }

    public static string ComputePhaseHash(string planHash, PositioningV4ExecutionPhase phase, int startTick)
    {
        string raw = $"{planHash}|{phase}|{startTick}";
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(raw))).ToLowerInvariant();
    }
}
