using System;

namespace CsBotManager.PositioningV4;

public sealed record SynchronizationSchedule(
    bool Valid,
    string RejectReason,
    double HoldAMs,
    double HoldBMs,
    double CorridorTokenDelayBMs,
    double PredictedArrivalSkewMs,
    double PredictedReadyOverlapMs,
    double TargetReleaseMs);

public sealed record V4ToV3HandoffInput(
    bool BotAInStagingReady,
    bool BotBInStagingReady,
    bool BotAPrimaryReady,
    bool BotBPrimaryReady,
    bool FreshRoutesRecertified,
    bool C4AndObjectiveValid,
    bool OccupancyClean,
    bool ReservationsAvailable,
    double BotAFinalV3P95Ms,
    double BotBFinalV3P95Ms,
    double PredictedArrivalSkewMs,
    double PredictedReadyOverlapMs);

public sealed record V4ToV3HandoffDecision(
    bool Approved,
    string Reason,
    bool CollectiveCancelRequired);

/// <summary>
/// Fase 7: Sincronizacao de 2 bots (skew <= 3000ms, overlap >= 1000ms, hold <= 3000ms em staging segura,
/// corridor token exclusivo >= 850ms no gargalo B Apps).
/// </summary>
public sealed class PositioningV4SynchronizationController
{
    public const double MaxFinalArrivalSkewMs = 3000.0;
    public const double MinSimultaneousReadyMs = 1000.0;
    public const double MaxSafeHoldMs = 3000.0;
    public const double CorridorTokenSeparationMs = 850.0;

    public SynchronizationSchedule ComputeSchedule(PositioningV4GlobalRoute routeA, PositioningV4GlobalRoute routeB)
    {
        if (!routeA.Certified || !routeB.Certified || routeA.FinalV3Route == null || routeB.FinalV3Route == null)
            return Invalid("UNCERTIFIED_ROUTE");

        bool bothUseBAppsChoke = routeA.UsesBAppsChoke && routeB.UsesBAppsChoke;
        double tokenDelayB = bothUseBAppsChoke ? CorridorTokenSeparationMs : 0.0;

        double arrStgA = routeA.ArrivalAtStagingP50Ms;
        double arrStgB = routeB.ArrivalAtStagingP50Ms + tokenDelayB;
        double syncRelease = Math.Max(arrStgA, arrStgB);
        double holdA = syncRelease - arrStgA;
        double holdB = syncRelease - arrStgB;

        double rawFinA = syncRelease + routeA.FinalV3Route.DurationP50Ms;
        double rawFinB = syncRelease + routeB.FinalV3Route.DurationP50Ms;
        if (rawFinA < rawFinB)
            holdA += Math.Min(MaxSafeHoldMs - holdA, rawFinB - rawFinA);
        else if (rawFinB < rawFinA)
            holdB += Math.Min(MaxSafeHoldMs - holdB, rawFinA - rawFinB);

        if (holdA > MaxSafeHoldMs || holdB > MaxSafeHoldMs)
            return Invalid("SAFE_HOLD_EXCEEDED_3000MS");

        double finA = arrStgA + holdA + routeA.FinalV3Route.DurationP50Ms;
        double finB = arrStgB + holdB + routeB.FinalV3Route.DurationP50Ms;
        double skew = Math.Round(Math.Abs(finA - finB), 1);
        if (skew > MaxFinalArrivalSkewMs)
            return Invalid($"ARRIVAL_SKEW_EXCEEDED:{skew:F1}ms");

        double overlap = Math.Round(Math.Max(0.0, (PositioningV4TeamExecutionLifecycle.ReadyDwellMs + 1500.0) - skew), 1);
        if (overlap < MinSimultaneousReadyMs)
            return Invalid($"READY_OVERLAP_INSUFFICIENT:{overlap:F1}ms");

        if (routeA.TotalP95Ms + holdA > PositioningV4TeamExecutionLifecycle.GlobalTacticalDeadlineMs
            || routeB.TotalP95Ms + tokenDelayB + holdB > PositioningV4TeamExecutionLifecycle.GlobalTacticalDeadlineMs)
            return Invalid("GLOBAL_DEADLINE_EXCEEDED_WITH_HOLD");

        return new SynchronizationSchedule(
            Valid: true,
            RejectReason: string.Empty,
            HoldAMs: Math.Round(holdA, 1),
            HoldBMs: Math.Round(holdB, 1),
            CorridorTokenDelayBMs: tokenDelayB,
            PredictedArrivalSkewMs: skew,
            PredictedReadyOverlapMs: overlap,
            TargetReleaseMs: Math.Round(syncRelease, 1));
    }

    private static SynchronizationSchedule Invalid(string reason) =>
        new(false, reason, 0, 0, 0, 0, 0, 0);
}

/// <summary>
/// Fase 9: Handoff atomico V4 -> V3 exigindo todas as pre-condicoes frescas no snapshot atual de staging
/// (nunca reutilizando rota/hash/entry/occupancy/reserva/budget do freeze time).
/// </summary>
public sealed class PositioningV4ToV3Handoff
{
    public V4ToV3HandoffDecision EvaluateFreshHandoff(V4ToV3HandoffInput inp)
    {
        if (!inp.BotAInStagingReady || !inp.BotBInStagingReady)
            return new(false, "BOTH_BOTS_NOT_STAGING_READY", true);
        if (!inp.BotAPrimaryReady || !inp.BotBPrimaryReady)
            return new(false, "PRIMARY_WEAPON_NOT_CONFIRMED_AT_HANDOFF", true);
        if (!inp.FreshRoutesRecertified)
            return new(false, "FRESH_V3_ROUTES_NOT_RECERTIFIED", true);
        if (!inp.C4AndObjectiveValid)
            return new(false, "C4_OR_OBJECTIVE_INVALID_AT_HANDOFF", true);
        if (!inp.OccupancyClean)
            return new(false, "FINAL_SPOT_OCCUPIED_AT_HANDOFF", true);
        if (!inp.ReservationsAvailable)
            return new(false, "FINAL_SPOT_RESERVATION_UNAVAILABLE", true);
        if (inp.BotAFinalV3P95Ms > PositioningV4TeamExecutionLifecycle.FrozenV3RouteTimeoutMs
            || inp.BotBFinalV3P95Ms > PositioningV4TeamExecutionLifecycle.FrozenV3RouteTimeoutMs)
            return new(false, "V3_18S_BUDGET_EXCEEDED_AT_HANDOFF", true);
        if (inp.PredictedArrivalSkewMs > PositioningV4SynchronizationController.MaxFinalArrivalSkewMs)
            return new(false, "ARRIVAL_SKEW_EXCEEDED_AT_HANDOFF", true);
        if (inp.PredictedReadyOverlapMs < PositioningV4SynchronizationController.MinSimultaneousReadyMs)
            return new(false, "READY_OVERLAP_INSUFFICIENT_AT_HANDOFF", true);

        return new(true, "V4_TO_V3_FRESH_HANDOFF_APPROVED", false);
    }
}
