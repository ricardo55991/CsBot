using CsBotManager.Perception;

namespace CsBotManager;

/// <summary>
/// Hierarquia de prioridades explícita da Arbitragem Centralizada de Movimento (Bug 3).
/// Menor valor numérico = maior precedência.
/// Extraído para arquivo dedicado de contratos sem alterar enums, valores ou comportamento (ARQ-03).
/// </summary>
public enum MovementIntentSource
{
    RoundLifecycle = 1,
    BombObjective = 2,
    Unstuck = 3,
    CounterStrafe = 4,
    EmergencyFallback = 5,
    TradeSpacing = 6,
    TeamDeparturePassiveHold = 7,
    MicroMove = 8,
    TacticalNavigation = 9
}

public enum MovementCommandKind
{
    NavigateNavMesh,
    HoldStop,
    UsercmdVector,
    ReleaseHoldAndRepath
}

public enum ArbitrationWindowPhase
{
    NotStarted,
    Collecting,
    Resolved,
    Applied,
    Closed
}

public enum MovementScope
{
    MacroNavigation,
    LocalMicroMove,
    FullStop,
    Recovery
}

public enum MovementIntentDisposition
{
    PublishedDuringCollection,
    QueuedForNextTick,
    RejectedWrongRound,
    RejectedExpired,
    RejectedAfterResolution,
    RejectedInvalidBot,
    RejectedRoundSealed,
    RejectedQueueFull
}

public enum IntentPublishChannel
{
    ExpectedBetweenTicks,
    UnexpectedAfterResolution
}

public sealed class MovementIntent
{
    public long InternalRoundId { get; set; }
    public int BotSlot { get; init; }
    public string BotName { get; init; } = string.Empty;
    public int GameTick { get; init; }
    public float CurrentTime { get; init; }
    public long CreatedAtTick { get; init; }
    public long EarliestApplicableTick { get; init; }
    public long ExpiresAtTick { get; init; }
    public float ExpiresAtTime { get; init; }
    public Guid IntentId { get; init; } = Guid.NewGuid();
    public Guid TrajectoryId { get; init; } = Guid.Empty;
    public int StepIndex { get; init; } = 0;
    public int CommandGeneration { get; init; } = 0;
    public Guid LogicalActionId { get; init; } = Guid.Empty;
    public MovementIntentDisposition Disposition { get; set; } = MovementIntentDisposition.PublishedDuringCollection;

    public MovementIntentSource Source { get; init; }
    public MovementCommandKind Kind { get; init; }
    public MovementScope Scope { get; init; } = MovementScope.MacroNavigation;
    public string Reason { get; init; } = string.Empty;

    // Parâmetros de NavMesh / Objetivo
    public float? GoalX { get; init; }
    public float? GoalY { get; init; }
    public float? GoalZ { get; init; }
    public SuggestedGoalCoordinateSpace GoalCoordinateSpace { get; init; } = SuggestedGoalCoordinateSpace.WorldAbsolute;
    public bool ForceRepath { get; init; }
    public bool Hurry { get; init; }
    public bool Sneak { get; init; }

    // V4.2.6: Rastreamento autoritativo de objetivo da C4 e Bombsite
    public string TargetSpotId { get; init; } = string.Empty;
    public BombsiteTarget TargetSpotAssociatedBombsite { get; init; } = BombsiteTarget.None;
    public Guid ObjectiveRevision { get; init; } = Guid.Empty;

    // Parâmetros de Parada / Hold
    public bool IsStopping { get; init; }
    public float WaitDurationSeconds { get; init; }
    public bool IsHoldAuthorized { get; init; } = false;
    public bool ExpectedMovement { get; init; } = true;

    // Parâmetros de Usercmd / BotControllerApi
    public bool UseUsercmdVelocity { get; init; }
    public float ForwardMove { get; init; }
    public float SideMove { get; init; }
    public ulong Buttons { get; init; }
    public int ButtonsDurationMs { get; init; } = 120;

    // Parâmetros de LookAt (opcional)
    public float? LookX { get; init; }
    public float? LookY { get; init; }
    public float? LookZ { get; init; }
    public float LookDuration { get; init; } = 0.5f;
    public float LookTolerance { get; init; } = 5.0f;
    public bool ClearLookIfClose { get; init; }
}

public sealed class ArbitratedMovementDecision
{
    public int BotSlot { get; init; }
    public int GameTick { get; init; }
    public MovementIntent WinningIntent { get; init; } = null!;
    public List<MovementIntent> SuppressedIntents { get; init; } = new();
    public bool HysteresisPreservedPreviousWinner { get; init; }
    public bool AppliedToEngine { get; set; }
}

/// <summary>
/// V01: Snapshot do último vencedor efetivamente aplicado pelo MovementArbitrator por slot.
/// </summary>
public sealed record AppliedIntentSnapshot(
    int BotSlot,
    MovementIntentSource WinningSource,
    MovementCommandKind WinningKind,
    string Reason,
    int AppliedTick,
    float AppliedTime,
    float ExpiresAtTime,
    int OrderVersion,
    float? GoalX,
    float? GoalY,
    float? GoalZ,
    bool IsStopping,
    bool IsHoldAuthorized,
    bool ExpectedMovement,
    bool AppliedToEngine);

/// <summary>
/// V02: Cadeia física de salto por slot (Request -> Authorized -> Applied -> Airborne -> Landed).
/// </summary>
public sealed class JumpPhysicalLifecycleCounters
{
    public long Requested;
    public long Authorized;
    public long Applied;
    public long AirborneObserved;
    public long LandingObserved;
}
