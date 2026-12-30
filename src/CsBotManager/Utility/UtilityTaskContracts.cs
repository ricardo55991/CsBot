using BotControllerApi;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Utility;

public enum UtilityTaskStage
{
    Planned = 0,
    NavigatingToStandSpot = 1,
    DeceleratingAndStabilizing = 2,
    ExecutingReplay = 3,
    RestoringAndContinuing = 4,
    Completed = 5,
    Cancelled = 6
}

public sealed record UtilityTaskPreNavSnapshot(
    bool HadSavedState,
    TacticalSpot? TargetSpot,
    float TargetX,
    float TargetY,
    float TargetZ,
    float? LookX,
    float? LookY,
    float? LookZ,
    EngagementStance Stance,
    bool Hurry,
    BotOrderPriority Priority);

public sealed class UtilityTaskTraceRecord
{
    public string TaskId { get; init; } = string.Empty;
    public long RoundId { get; init; }
    public int Slot { get; init; }
    public string BotName { get; init; } = string.Empty;
    public string Side { get; init; } = string.Empty;
    public string UtilityKind { get; init; } = string.Empty;
    public int WeaponDefIndex { get; init; }
    public string? LineupId { get; init; }
    public string TargetSectorId { get; init; } = string.Empty;
    public string TargetSite { get; init; } = string.Empty;
    public string CallerSource { get; init; } = string.Empty;
    public bool IsLineupTask { get; init; }
    public float[] StartOrigin { get; init; } = Array.Empty<float>();
    public float[] StandSpotOrigin { get; init; } = Array.Empty<float>();
    public float WalkedDistance2D { get; set; }
    public bool ArrivedAtStandSpot { get; set; }
    public float? ArrivalError2D { get; set; }
    public bool StabilizedReady { get; set; }
    public float? PreSpeed2D { get; set; }
    public bool? PreOnGround { get; set; }
    public byte? PreMoveType { get; set; }
    public string? HeOutcomeClassification { get; set; }
    public int HeDamageObserved { get; set; }
    public bool ReplayStarted { get; set; }
    public bool GrenadeThrownConfirmed { get; set; }
    public bool DetonationConfirmed { get; set; }
    public float[]? LandingPosition { get; set; }
    public float? LandingError2D { get; set; }
    public bool TacticalEffectVerified { get; set; }
    public string TacticalEffectDetail { get; set; } = string.Empty;
    public int AlliesBlindedCount { get; set; }
    public float MaxAllyBlindDuration { get; set; }
    public bool AuthorityRestored { get; set; }
    public bool WeaponRestored { get; set; }
    public float ContinuityMovedUnits { get; set; }
    public bool ContinuityResumed { get; set; }
    public bool ControlResumed { get; set; }
    public bool PhysicalMovementObserved { get; set; }
    public string ContinuityStatus { get; set; } = "PENDING";
    public string ContinuityClassification { get; set; } = "PENDING";
    public string ActiveControllerAfterThrow { get; set; } = string.Empty;
    public bool HasLegitimateMovementOrderAfterThrow { get; set; }
    public bool LegitimateHoldObserved { get; set; }
    public float? ThrowerYawAtThrow { get; set; }
    public float? ThrowerYawAtDetonation { get; set; }
    public float? AntiFlashYawDeltaDeg { get; set; }
    public bool AntiFlashTurnObserved { get; set; }
    public bool AntiFlashPreempted { get; set; }
    public string AntiFlashWinningWriter { get; set; } = string.Empty;
    public string AntiFlashInterruptReason { get; set; } = string.Empty;
    public int AntiFlashStepsApplied { get; set; }
    public string? ReservationId { get; set; }
    public string? ThrowId { get; set; }
    public int? ProjectileEntityId { get; set; }
    public string? TacticalEffectStatus { get; set; }
    public float? IntendedTargetX { get; set; }
    public float? IntendedTargetY { get; set; }
    public float? IntendedTargetZ { get; set; }
    public float? IntendedTargetRadius { get; set; }
    // T02: Telemetria vetorial exata da soltura
    public float[]? ReleaseDeltaFromStandSpot { get; set; }
    public float[]? ReleaseVelocity { get; set; }
    public float? ReleasePitch { get; set; }
    public string? ReleasePosture { get; set; }
    public float? NearestAllyDistAtRelease { get; set; }
    // V01: Diagnóstico causal pós-arremesso
    public string? LastAppliedWinningSource { get; set; }
    public string? LastAppliedWinningReason { get; set; }
    public float? LastAppliedIntentAgeSeconds { get; set; }
    public int? LastAppliedOrderVersion { get; set; }
    public float? RemainingPathDistanceAfterThrow { get; set; }
    public float? MaxPostThrowSpeed2D { get; set; }
    public bool PostThrowRecoveryAttempted { get; set; }
    public string FinalStage { get; set; } = UtilityTaskStage.Planned.ToString();
    public string? CancelOrRejectCategory { get; set; }
    public string CancelOrRejectDetail { get; set; } = string.Empty;
    public PreThrowCancelWeaponAuditRecord? PreThrowCancelWeaponAudit { get; set; }
    public float CreatedAt { get; init; }
    public float FinishedAt { get; set; }
}

public sealed class PreThrowCancelWeaponAuditRecord
{
    public int CancelTick { get; init; }
    public float CancelServerTime { get; init; }
    public string CancelFromStage { get; init; } = string.Empty;
    public string CancelReasonCategory { get; init; } = string.Empty;
    public string CancelReasonDetail { get; init; } = string.Empty;
    public string ActiveWeaponAtCancel { get; init; } = string.Empty;
    public int? ActiveWeaponDefAtCancel { get; init; }
    public string RequestedWeaponAtCancel { get; init; } = string.Empty;
    public bool WeaponAuthorityAuthorized { get; init; }
    public string WeaponAuthorityReason { get; init; } = string.Empty;
    public bool WeaponDeployReadyAtCancel { get; init; }
    public bool IsFirearmAtCancel { get; init; }
    public int NextPrimaryAttackTickAtCancel { get; init; }
    public int ObservationTicksElapsed { get; set; }
    public string PostCancelActiveWeapon { get; set; } = string.Empty;
    public int? PostCancelActiveWeaponDef { get; set; }
    public bool PostCancelWeaponDeployReady { get; set; }
    public bool PostCancelIsFirearm { get; set; }
    public int? FirstFireOpportunityTick { get; set; }
    public int? TicksToFirearmEquipped { get; set; }
    public int? TicksToFirearmReady { get; set; }
    public int? NextPrimaryAttackTickAtEnd { get; set; }
    public int? PostCancelAttackTickDelta { get; set; }
    public string DeployDelayClassification { get; set; } = string.Empty;
    public string FinalStatus { get; set; } = "OBSERVING";
}

public readonly record struct UtilityWeaponEquipSnapshot(
    string ActiveWeaponName,
    int? ActiveWeaponDef,
    bool IsFirearm,
    bool DeployReady,
    int NextPrimaryAttackTick,
    bool AuthorityCanWrite,
    string AuthorityReason);

public sealed record ContextualHeEvaluation(
    float ExpectedTacticalValue,
    float InformationConfidence,
    string TargetArea,
    float ExpectedDetonationTime,
    float AllySplashRisk,
    float CombatExposureRisk,
    float ObjectiveUrgency,
    float PreservationValue,
    bool Approved,
    string ReasonCode,
    string Detail,
    long RoundId = 0,
    float Timestamp = 0f,
    float? EffectiveThrowPitchDeg = null);

public sealed class FlashContextualTacticalRecord
{
    public string TaskId { get; init; } = string.Empty;
    public long RoundId { get; init; }
    public string Side { get; init; } = string.Empty;
    public string CallerSource { get; init; } = string.Empty;
    public int ThrowerSlot { get; init; }
    public int? EntrySlot { get; set; }
    public int? TraderSlot { get; set; }
    public string IntendedSectorId { get; init; } = string.Empty;
    public float? WarningSentAt { get; set; }
    public float? ThrownAt { get; set; }
    public float? DetonatedAt { get; set; }
    public float[]? PredictedPop { get; set; }
    public float[]? ObservedPop { get; set; }
    public float? AntiFlashYawDeltaDeg { get; set; }
    public bool AntiFlashTurnObserved { get; set; }
    public int EnemiesBlindedCount { get; set; }
    public float MaxEnemyBlindDuration { get; set; }
    public int AlliesBlindedCount { get; set; }
    public float MaxAllyBlindDuration { get; set; }
    public float EntryBlindDuration { get; set; }
    public float? EntryRecoverySeconds { get; set; }
    public float? EntryWindowOpenedAt { get; set; }
    public Dictionary<int, float> BlindDurationsBySlot { get; } = new();
    public Dictionary<int, float> AllyBlindDurationsBySlot { get; } = new();
    public Dictionary<int, float> EnemyBlindDurationsBySlot { get; } = new();
    public bool SafetyGateApproved { get; init; }
    public string SafetyGateReason { get; init; } = string.Empty;
    public string CancelOrRejectReason { get; set; } = string.Empty;
    public string TacticalClassification { get; set; } = "INSUFFICIENT_EVIDENCE";
}

public sealed record UtilityTaskAuditSnapshot(
    long TasksPlanned,
    long TasksAccepted,
    long StandSpotArrivals,
    long StabilizedReadyCount,
    long ThrowsStarted,
    long ThrowsConfirmed,
    long DetonationsConfirmed,
    long TacticalEffectsVerified,
    long LegitimateCancellations,
    long ContinuityResumedCount,
    long ControlResumedCount,
    long PhysicalMovementObservedCount,
    int AlliesBlindedInMatch,
    float MaxAllyBlindDurationInMatch,
    int ActiveTaskCount,
    IReadOnlyDictionary<string, long> RejectionsByReason,
    IReadOnlyList<UtilityTaskTraceRecord> Tasks);

public interface IUtilityTaskRuntimeAdapter
{
    float CurrentServerTime { get; }
    int CurrentServerTick { get; }
    long CurrentRoundId { get; }
    bool IsTeamControlled(CsTeam team);
    bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible);
    bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot);
    bool HasUtilityDefInInventory(int slot, int weaponDefIndex);
    bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason);
    bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason, bool allowRetakeApproachCriticalNav) =>
        IsSlotObjectiveOrLeaseLocked(slot, out lockReason);
    bool IsSlotLockedForUtilityLineup(int slot, out string lockReason, bool allowRetakeApproachCriticalNav = false) =>
        IsSlotObjectiveOrLeaseLocked(slot, out lockReason, allowRetakeApproachCriticalNav);
    bool CanAuthorizeWeaponWriter(int slot, string writerId) => true;
    bool TryAuthorizeWeaponWriter(int slot, string writerId);
    UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot);
    void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry);
    void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry, bool forceRepath) =>
        PublishStandSpotNavigation(slot, targetX, targetY, targetZ, lookX, lookY, lookZ, hurry);
    void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ);
    void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api);
    bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex);
    bool TryReadWeaponEquipSnapshot(int slot, out UtilityWeaponEquipSnapshot snapshot, bool isCombatEmergency = false) { snapshot = default; return false; }
    void RestoreBestFirearm(int slot);
    void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ);
    void PublishAntiFlashTurnAway(int slot, string botName, int gameTick, float now, float throwYawDeg, float originX, float originY, float originZ) { }
    void SetAntiFlashLookOverride(int slot, float lookX, float lookY, float lookZ, float expiresAt, int throwerSlot, string taskId) { }
    void ClearAntiFlashLookByTask(string taskId) { }
    bool TryGetAntiFlashDiag(int slot, out MovementArbitrator.AntiFlashDiagSnapshot diag) { diag = default; return false; }
    (string ControllerName, bool HasMovementOrder, bool IsLegitimateHold) GetPostThrowControllerState(int slot) => ("Unknown", false, false);
    PostThrowDiagnosticState GetPostThrowDiagnosticState(int slot, float now)
    {
        var (ctrl, hasMove, isHold) = GetPostThrowControllerState(slot);
        return new PostThrowDiagnosticState(ctrl, hasMove, isHold, false, false, null, null, null, null, null, 0f);
    }
}

public sealed record PostThrowDiagnosticState(
    string ControllerName,
    bool HasMovementOrder,
    bool IsLegitimateHold,
    bool IsCombatOverride,
    bool IsObjectiveLock,
    string? WinningSource,
    string? WinningReason,
    float? IntentAgeSeconds,
    int? OrderVersion,
    float? RemainingPathDistance,
    float ActualSpeed2D);

public sealed record UnattributedDetonationRecord(
    float ServerTime,
    long RoundId,
    string UtilityKind,
    int EntityId,
    int? OwnerSlot,
    float X,
    float Y,
    float Z,
    string Reason);
