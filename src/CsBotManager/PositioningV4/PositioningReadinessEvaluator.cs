using System;

namespace CsBotManager.PositioningV4;

public enum PositioningReadinessState
{
    MOVING = 0,
    ARRIVED = 1,
    FACING_SECTOR = 2,
    WEAPON_READY = 3,
    COVERAGE_READY = 4,
    INTERRUPTED = 5,
    UNKNOWN = 6,
}

public sealed record PositioningReadinessInput(
    bool IsAlive,
    bool HasAuthority,
    bool InterruptedByCombatOrObjective,
    float DistanceToSpot2D,
    float DeltaZ,
    float ArrivalToleranceUnits,
    float? CurrentYawDeg,
    float? TargetWatchYawDeg,
    float MaxFacingYawErrorDeg,
    bool HasFirearmEquipped,
    int? ClipAmmo,
    bool IsReloading,
    bool IsBlinded,
    bool HasVerifiableSector,
    bool HasVerifiableCoverageLine,
    bool OcclusionProofUnavailable);

public sealed record PositioningReadinessSnapshot(
    PositioningReadinessState State,
    string Reason,
    float? YawErrorDeg,
    bool Arrived,
    bool FacingSector,
    bool WeaponReady,
    bool CoverageVerified);

/// <summary>
/// P2A: Avalia prontidão real no posicionamento (chegar ao StandSpot != estar pronto para cobrir setor).
/// Nunca promove COVERAGE_READY quando a prova de oclusão/visibilidade (RayTrace) estiver indisponível.
/// </summary>
public static class PositioningReadinessEvaluator
{
    public const float MaxVerticalArrivalDeltaUnits = 96.0f;

    public static PositioningReadinessSnapshot Evaluate(PositioningReadinessInput inp)
    {
        if (!inp.IsAlive)
            return new(PositioningReadinessState.INTERRUPTED, "BOT_DEAD", null, false, false, false, false);
        if (!inp.HasAuthority)
            return new(PositioningReadinessState.INTERRUPTED, "AUTHORITY_NOT_HELD", null, false, false, false, false);
        if (inp.InterruptedByCombatOrObjective)
            return new(PositioningReadinessState.INTERRUPTED, "COMBAT_OR_OBJECTIVE_PREEMPT", null, false, false, false, false);

        if (inp.DistanceToSpot2D > inp.ArrivalToleranceUnits || MathF.Abs(inp.DeltaZ) > MaxVerticalArrivalDeltaUnits)
            return new(PositioningReadinessState.MOVING, "IN_TRANSIT_TO_SPOT", null, false, false, false, false);

        if (!inp.CurrentYawDeg.HasValue || !inp.TargetWatchYawDeg.HasValue)
            return new(PositioningReadinessState.UNKNOWN, "MISSING_ORIENTATION_TELEMETRY", null, true, false, false, false);

        float yawErr = MathF.Abs(NormalizeAngle180(inp.CurrentYawDeg.Value - inp.TargetWatchYawDeg.Value));
        if (yawErr > inp.MaxFacingYawErrorDeg)
            return new(PositioningReadinessState.ARRIVED, "AWAITING_SECTOR_ALIGNMENT", yawErr, true, false, false, false);

        if (inp.IsBlinded)
            return new(PositioningReadinessState.FACING_SECTOR, "BLINDED", yawErr, true, true, false, false);
        if (!inp.HasFirearmEquipped)
            return new(PositioningReadinessState.FACING_SECTOR, "NON_FIREARM_EQUIPPED", yawErr, true, true, false, false);
        if (inp.IsReloading)
            return new(PositioningReadinessState.FACING_SECTOR, "RELOADING", yawErr, true, true, false, false);
        if (!inp.ClipAmmo.HasValue || inp.ClipAmmo.Value <= 0)
            return new(PositioningReadinessState.FACING_SECTOR, "CLIP_EMPTY_OR_UNAVAILABLE", yawErr, true, true, false, false);

        if (!inp.HasVerifiableSector)
            return new(PositioningReadinessState.WEAPON_READY, "SECTOR_NOT_VERIFIED", yawErr, true, true, true, false);

        if (inp.OcclusionProofUnavailable || !inp.HasVerifiableCoverageLine)
            return new(PositioningReadinessState.UNKNOWN, "COVERAGE_UNVERIFIED_NO_RAYTRACE", yawErr, true, true, true, false);

        return new(PositioningReadinessState.COVERAGE_READY, "ALL_READINESS_CHECKS_PASSED", yawErr, true, true, true, true);
    }

    public static float NormalizeAngle180(float angleDeg)
    {
        float a = angleDeg % 360f;
        if (a > 180f) a -= 360f;
        if (a < -180f) a += 360f;
        return a;
    }
}
