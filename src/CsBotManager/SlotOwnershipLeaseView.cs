using System;
using System.Threading;

namespace CsBotManager;

public enum SlotOwnerKind
{
    None = 0,
    BombObjective = 1,
    UtilityThrow = 2,
    PositioningV4Tr = 3,
    PositioningV4Ct = 4,
    OpeningCanary = 5,
    UtilityTask = 6,
    LegacyNav = 7
}

public readonly record struct SlotOwnershipSnapshot(
    int Slot,
    SlotOwnerKind EffectiveOwner,
    int ExclusiveOwnerCount,
    bool HasDoubleOwnership,
    string ActiveOwnersDetail);

public sealed record SlotOwnershipAuditSummary(
    long OwnershipEvaluations,
    long DoubleOwnershipConflictsDetected,
    long LifecycleReleasesCount,
    long DeathImmediateReleasesCount,
    long BombPlantedTrReleasesCount,
    long BombInteractReleasesCount);

/// <summary>
/// AUTH-05: Projeção determinística e auditoria de ciclo de vida de ownership por slot
/// diretamente sobre os coordenadores reais existentes (sem criar segundo gerenciador paralelo).
/// Precedência: BombObjective > UtilityThrow > PositioningV4Tr / PositioningV4Ct > OpeningCanary > UtilityTask > LegacyNav.
/// </summary>
public sealed class SlotOwnershipLeaseView
{
    private long _evaluations;
    private long _doubleOwnershipConflicts;
    private long _lifecycleReleases;
    private long _deathImmediateReleases;
    private long _bombPlantedTrReleases;
    private long _bombInteractReleases;

    public long OwnershipConflictsDetected => Interlocked.Read(ref _doubleOwnershipConflicts);

    public SlotOwnershipSnapshot EvaluateOwnership(
        int slot,
        bool isBombDefuseOrPlantLocked,
        bool isUtilityThrowActive,
        bool isV4TrOwned,
        bool isV4CtOwned,
        bool isOpeningCanaryOwned,
        bool isUtilityTaskActive,
        bool recordConflict = true)
    {
        Interlocked.Increment(ref _evaluations);

        int exclusiveCount = (isV4TrOwned ? 1 : 0) + (isV4CtOwned ? 1 : 0) + (isOpeningCanaryOwned ? 1 : 0);
        bool hasDouble = exclusiveCount > 1;
        if (hasDouble && recordConflict)
        {
            Interlocked.Increment(ref _doubleOwnershipConflicts);
        }

        SlotOwnerKind effective =
            isBombDefuseOrPlantLocked ? SlotOwnerKind.BombObjective
            : isUtilityThrowActive ? SlotOwnerKind.UtilityThrow
            : isV4TrOwned ? SlotOwnerKind.PositioningV4Tr
            : isV4CtOwned ? SlotOwnerKind.PositioningV4Ct
            : isOpeningCanaryOwned ? SlotOwnerKind.OpeningCanary
            : isUtilityTaskActive ? SlotOwnerKind.UtilityTask
            : SlotOwnerKind.LegacyNav;

        string detail;
        if (!hasDouble && !isBombDefuseOrPlantLocked && !isUtilityThrowActive && !isUtilityTaskActive)
        {
            detail = effective.ToString();
        }
        else
        {
            detail = string.Concat(
                isBombDefuseOrPlantLocked ? "BombObj," : "",
                isUtilityThrowActive ? "UtilThrow," : "",
                isV4TrOwned ? "V4TR," : "",
                isV4CtOwned ? "V4CT," : "",
                isOpeningCanaryOwned ? "Canary," : "",
                isUtilityTaskActive ? "UtilTask," : "").TrimEnd(',');
            if (detail.Length == 0) detail = "LegacyNav";
        }

        return new SlotOwnershipSnapshot(slot, effective, exclusiveCount, hasDouble, detail);
    }

    public void RecordLifecycleRelease() => Interlocked.Increment(ref _lifecycleReleases);
    public void RecordDeathImmediateRelease() => Interlocked.Increment(ref _deathImmediateReleases);
    public void RecordBombPlantedTrRelease() => Interlocked.Increment(ref _bombPlantedTrReleases);
    public void RecordBombInteractRelease() => Interlocked.Increment(ref _bombInteractReleases);

    public SlotOwnershipAuditSummary GetAuditSummary() => new(
        Interlocked.Read(ref _evaluations),
        Interlocked.Read(ref _doubleOwnershipConflicts),
        Interlocked.Read(ref _lifecycleReleases),
        Interlocked.Read(ref _deathImmediateReleases),
        Interlocked.Read(ref _bombPlantedTrReleases),
        Interlocked.Read(ref _bombInteractReleases));
}
