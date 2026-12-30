using System.Collections.Concurrent;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Utils;
using BotControllerApi;
using CsBotManager.Combat;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.PositioningV4;
using CsBotManager.Tactics;
using CsBotManager.Telemetry;
using CsBotManager.Utility;

namespace CsBotManager;

public enum BotOrderPriority
{
    Low_Default = 10,
    Medium_Tactical = 30,
    High_CombatFallback = 50,
    Critical_SaveOrPivot = 80,
    Absolute_PlantOrDefuse = 100
}

public class TrackedBotNavState
{
    public int Slot { get; set; }
    public TacticalSpot? TargetSpot { get; set; }
    public float TargetX { get; set; }
    public float TargetY { get; set; }
    public float TargetZ { get; set; }
    public float? LookX { get; set; }
    public float? LookY { get; set; }
    public float? LookZ { get; set; }
    public EngagementStance Stance { get; set; } = EngagementStance.PASSIVE_HOLD;
    public bool Hurry { get; set; }
    public float LastRepathTime { get; set; }
    public float StanceActionTimer { get; set; }
    public int JiggleDirection { get; set; } = 1;
    public long ActiveMovementId { get; set; }
    public bool HasReachedDestination { get; set; }
    public bool IsHoldingSpot { get; set; }
    public bool IsDefuseLocked { get; set; }
    public float HoldingSinceTime { get; set; }
    public float HoldDurationRemaining { get; set; }
    public bool ForceCrouch { get; set; }
    public BotOrderPriority Priority { get; set; } = BotOrderPriority.Medium_Tactical;
    public float LastCheckX { get; set; }
    public float LastCheckY { get; set; }
    public float LastCheckDistToTarget2D { get; set; }
    public float LastCheckTime { get; set; }
    public int StuckCount { get; set; }
    public float LastEnemyVisibleTime { get; set; }
    public float UnstuckCooldownUntil { get; set; }
    public float UnstuckActiveUntil { get; set; }
    public bool PendingPostUnstuckRepath { get; set; }
    public float LastUnstuckJumpTime { get; set; } = -100f;
    public int CommandGeneration { get; set; } = 1;
    public Guid CurrentLogicalIntentId { get; set; } = Guid.Empty;
    public string CurrentLogicalActionType { get; set; } = string.Empty;
    public int LastJiggleDirection { get; set; } = 1;
    public bool UseExactPortalSteering { get; set; }
    public IReadOnlySet<int>? ForbiddenNavAreas { get; set; }
    public int? SingleJumpPulseTick { get; set; }
    public int? SingleAttackPulseTick { get; set; }
    public string C4ApproachSite { get; set; } = string.Empty;
    public int C4ApproachSpotIndex { get; set; }
    public int C4ApproachSwitchCount { get; set; }
    public float C4ApproachAnchorX { get; set; }
    public float C4ApproachAnchorY { get; set; }
    public float C4ApproachAnchorTime { get; set; }
    public float C4AuthorizedInZoneSinceTime { get; set; }
    public float LastC4SwitchAttemptTime { get; set; } = -100f;
    public float CtStackedSinceTime { get; set; }
    public float LastCtStackCheckTime { get; set; } = -100f;
    public PreAimSelectionState? LastPreAimSelection { get; set; }
    public float LastPreAimEvalTime { get; set; } = -10f;
    public PositioningReadinessSnapshot? LastReadiness { get; set; }
    public float CounterStrafeHoldUntilTime { get; set; }
    public float CounterStrafeWindowStartTime { get; set; }
    public float LastFirearmShotTime { get; set; }
    public float EnemyFirstSeenTime { get; set; }
    public float JiggleBlockedSinceTime { get; set; }
    public float JigglePauseHoldUntilTime { get; set; }
}

public enum C4AdvanceAction
{
    None = 0,
    InBombZoneProceed = 1,
    AdvanceToPlantSpot = 2,
    YieldForCombat = 3,
    SwitchToAlternateSpot = 4
}

public sealed class Stuck2DEvaluationResult
{
    public bool IsStuck2D { get; init; }
    public float ElapsedWindowSeconds { get; init; }
    public float Displacement2D { get; init; }
    public float TargetProgress2D { get; init; }
    public int NewStuckStage { get; init; }
    public bool ShouldBlacklistCurrentWaypoint { get; init; }
    public string ActionRecommended { get; init; } = "NONE";
}

public partial class BotLocomotionDriver
{
    private CsBotManagerPlugin? _plugin;
    public void SetPlugin(CsBotManagerPlugin plugin) => _plugin = plugin;

    public BotLocomotionDriver()
    {
        UtilityThrowCoordinator = new DeterministicUtilityThrowCoordinator(
            () => BotApi,
            UtilityLifecycle,
            new Cs2ThrowCoordinatorRuntimeAdapter(this));
        UtilityTaskCoordinator = new UtilityLineupTaskCoordinator(
            UtilityThrowCoordinator,
            UtilityLifecycle,
            LineupCatalog,
            MapProfileManager,
            new Cs2UtilityTaskRuntimeAdapter(this));
        Arbitrator.IsUtilityThrowActiveSlot = UtilityThrowCoordinator.IsSlotActive;
    }

    public BotSystemConfig Config { get; set; } = BotSystemConfig.Default;
    public PositioningV4AuthorityAuditLogger? V4AuthorityAuditLogger { get; set; }
    public MovementArbitrator Arbitrator { get; } = new();
    public MovementExecutionTracker ExecutionTracker { get; } = new();
    private float _currentTickDeltaTime = 0.015625f;
    public float CurrentTickDeltaTime => _currentTickDeltaTime;
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, Guid> _lastAppliedLogicalIntentBySlot = new();
    public System.Collections.Concurrent.ConcurrentDictionary<int, Guid> LastAppliedLogicalIntentBySlot => _lastAppliedLogicalIntentBySlot;

    public void BeginMovementTick(float currentTime, int gameTick)
    {
        float fallbackDelta = 0.015625f;
        _currentTickDeltaTime = _lastTickTime > 0f
            ? Math.Clamp(currentTime - _lastTickTime, 0.001f, 0.1f)
            : fallbackDelta;
        _lastTickTime = currentTime;
    }

    public void CollectLocomotionIntents(float currentTime, int gameTick)
    {
        // Snapshot intent tracking
    }
    public C4MismatchEpisodeTracker C4MismatchTracker { get; } = new();
    /// <summary>Macrofase 2B.10.25 Stage 1: consulta reservas neurais ativas do time para a Utility AI respeitar reservas.</summary>
    public Func<CsTeam, int, IReadOnlyCollection<string>>? GetReservedNeuralSpotIdsForOther { get; set; }
    private readonly System.Collections.Concurrent.ConcurrentDictionary<int, RecoveryAttempt> _activeRecoveryBySlot = new();
    public System.Collections.Concurrent.ConcurrentDictionary<int, RecoveryAttempt> ActiveRecoveryBySlot => _activeRecoveryBySlot;
    private readonly System.Collections.Concurrent.ConcurrentBag<RecoveryAttempt> _allRecoveryAttempts = new();
    public System.Collections.Generic.IEnumerable<RecoveryAttempt> AllRecoveryAttempts => _allRecoveryAttempts;
    public MatchTelemetryLogger? TelemetryLogger
    {
        get => Arbitrator.TelemetryLogger;
        set => Arbitrator.TelemetryLogger = value;
    }

    private readonly PluginCapability<IBotControllerApi> _botControllerApiCap = new("botcontroller:api");
    private readonly ConcurrentDictionary<int, TrackedBotNavState> _botStates = new();
    private readonly HashSet<int> _arbSlotsTickBuffer = new();
    public PositioningReadinessSnapshot? GetBotReadiness(int slot) =>
        _botStates.TryGetValue(slot, out var st) ? st.LastReadiness : null;
    private readonly ConcurrentDictionary<(int Slot, string SpotId), float> _waypointBlacklistUntil = new();
    private readonly ConcurrentDictionary<(int Slot, string SpotId), int> _waypointFailureCounts = new();
    private IBotControllerApi? _cachedApi;

    private bool _isBombPlanted = false;
    public bool IsBombPlanted => _isBombPlanted;

    public HashSet<string> GetOccupiedSpotIdsExcept(int excludeSlot)
    {
        var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kv in _botStates)
        {
            if (kv.Key != excludeSlot && kv.Value.TargetSpot != null && !string.IsNullOrEmpty(kv.Value.TargetSpot.Id))
            {
                occupied.Add(kv.Value.TargetSpot.Id);
            }
        }
        return occupied;
    }
    private Vector? _bombPosition = null;
    private int _bombEntityId = 0;
    private int _droppedBombRecoverySlot = -1;
    private Vector? _droppedBombCoord = null;
    private int _lastDroppedBombCheckTick = -100;
    private bool _isTacticalSaveActive = false;
    public bool IsTacticalSaveActive => _isTacticalSaveActive;
    private float _lastTickTime = 0f;
    private readonly ConcurrentDictionary<int, float> _grenadeHoldStartTime = new();
    private readonly ConcurrentDictionary<int, float> _badPitchSinceBySlot = new();

    public SiteClearAndPlantController? PlantController { get; set; }
    public CtRetakeAndDefuseBrain? RetakeBrain { get; set; }
    public UtilityAndClockCoordinator? UtilityCoordinator { get; set; }
    public MapProfileManager? MapProfileManager { get; set; }
    public PerceptionAndIntelService PerceptionService { get; } = new();
    public LegitimateTradeAlertService TradeAlertService { get; } = new();
    public UtilityLifecycleTracker UtilityLifecycle { get; } = new();
    public UtilityLineupCatalog LineupCatalog { get; } = new();
    public SupportFlashCoordinator SupportFlash { get; } = new();
    public UtilityPlayScheduler PlayScheduler { get; } = new();
    public ProDuelAndPreAimController ProDuelController { get; } = new();
    public BuddyEntryAndTradeCoordinator BuddyCoordinator { get; } = new();
    public DeterministicUtilityThrowCoordinator UtilityThrowCoordinator { get; }
    public UtilityLineupTaskCoordinator UtilityTaskCoordinator { get; }
    private readonly ConcurrentDictionary<int, UtilityThrowExecutionToken> _activeThrowTokens = new();
    public GameplaySpotTelemetryTracker? SpotTelemetryTracker { get; set; }
    public Func<int, bool>? IsOpeningCanaryActiveSlot { get; set; }
    public Func<int, bool>? IsV4ControlledSlot { get; set; }
    public Func<int, bool>? IsSlotInActiveV4Plan { get; set; }
    public Func<int, bool>? IsCtV4ControlledSlot { get; set; }
    public Func<int, string, bool, bool>? TryAuthorizeExternalWeaponWriterForV4 { get; set; }
    public Func<int, string, bool, bool>? CanExternalWriterModifyWeaponForV4 { get; set; }
    public BotWeaponAuthorityGate WeaponAuthorityGate { get; } = new();
    public SlotOwnershipLeaseView OwnershipView { get; } = new();
    internal bool IsAnyV4ControlledSlot(int slot) =>
        IsV4ControlledSlot?.Invoke(slot) == true || IsCtV4ControlledSlot?.Invoke(slot) == true;
    /// <summary>
    /// Consulta pura read-only (AUTH-03): NÃO incrementa SuppressedWeaponWritesCount nos coordenadores V4.
    /// </summary>
    public bool TryAuthorizeWeaponWrite(int slot, string writerId, bool isCombatEmergency)
    {
        if (WeaponAuthorityGate.TryAuthorizeV4ExternalWrite == null && TryAuthorizeExternalWeaponWriterForV4 != null)
        {
            WeaponAuthorityGate.TryAuthorizeV4ExternalWrite = TryAuthorizeExternalWeaponWriterForV4;
        }
        return WeaponAuthorityGate.TryAuthorizeWrite(slot, writerId, isCombatEmergency);
    }

    public bool CanExternalWriterModifyWeapon(int slot, string writerId, bool isCombatEmergency)
    {
        if (isCombatEmergency) return true;
        if (CanExternalWriterModifyWeaponForV4 != null)
            return CanExternalWriterModifyWeaponForV4(slot, writerId, false);
        return WeaponAuthorityGate.CanExternalWriterModify(slot, writerId, false);
    }
    public MovementAuthorityLeaseManager? LeaseManager { get; set; }
    public CsBotManager.Diagnostics.ServerTickAndPluginLatencyProfiler? LatencyProfiler { get; set; }
    public Func<int>? GetCurrentRoundId { get; set; }
    public Func<CsTeam, bool>? IsTeamControlledByCsBot { get; set; }
    public Func<CsTeam?>? GetIntegratedVerifierHeldOpposingTeam { get; set; }

    private MicroMoveEngine? _microMoveEngine;
    public MicroMoveEngine? MicroMoveEngine
    {
        get => _microMoveEngine;
        set
        {
            _microMoveEngine = value;
            if (_microMoveEngine != null)
            {
                _microMoveEngine.Arbitrator = Arbitrator;
                _microMoveEngine.Config = Config;
                _microMoveEngine.IsSlotProtectedFromOverride = s => IsOpeningCanaryActiveSlot?.Invoke(s) == true || IsCtV4ControlledSlot?.Invoke(s) == true;
                _microMoveEngine.IsUtilityTaskActive = s => UtilityTaskCoordinator.IsSlotActive(s);
                _microMoveEngine.IsUtilityTaskBrakingOrThrowing = s => UtilityTaskCoordinator.IsSlotBrakingOrThrowing(s);
                _microMoveEngine.HasRecentCombatDamage = (s, t) => HasRecentCombatDamageForSlot(s, t, 2.5f);
            }
        }
    }

    public float RoundTimeRemaining { get; set; } = 115.0f;
    public float RoundStartTime { get; set; } = 0f;
    private readonly ConcurrentDictionary<int, float> _lastHurtTime = new();
    private readonly ConcurrentDictionary<int, (float X, float Y, float Z, float Time)> _lastAttackerCoordBySlot = new();
    private readonly Dictionary<int, (TacticalSpot Spot, EngagementStance Stance, float AssignedAt)> _assignedCtDefensiveSpotBySlot = new();
    private readonly Dictionary<int, float> _ctReturnRetryAfterBySlot = new();
    private readonly Dictionary<int, float> _lastCtEnemyVisibleTimeBySlot = new();

    public void RegisterAssignedCtDefensiveSpot(int slot, TacticalSpot spot, EngagementStance stance, float now, bool markCombatActiveNow = false)
    {
        if (spot == null || _isBombPlanted) return;
        if (spot.Id.Contains("spawn", StringComparison.OrdinalIgnoreCase)) return;
        _assignedCtDefensiveSpotBySlot[slot] = (spot, stance, now);
        if (markCombatActiveNow)
        {
            _lastCtEnemyVisibleTimeBySlot[slot] = now;
        }
    }

    public static bool ShouldReturnCtToAssignedDefensiveSpot(
        bool isCt,
        bool isBombPlanted,
        bool isV4Controlled,
        bool isUtilityTaskActive,
        bool isEnemyVisible,
        bool recentCombatDamage,
        float secondsSinceCombatClear,
        bool hasActiveNavState,
        bool isHoldingAssignedSpot,
        float distToAssignedSpot2D)
    {
        if (!isCt || isBombPlanted || isV4Controlled || isUtilityTaskActive || isEnemyVisible || recentCombatDamage)
            return false;
        if (secondsSinceCombatClear < 2.0f)
            return false;
        return !hasActiveNavState || (!isHoldingAssignedSpot && distToAssignedSpot2D > 120.0f);
    }

    /// <summary>
    /// Item 5: Hook canônico chamado em EventPlayerHurt para registrar dano de combate e coordenadas opcionais do atacante
    /// sem colidir com (0, 0, 0) quando atacante/AbsOrigin for nulo.
    /// </summary>
    public void NotifyCombatDamage(int slot, float? attackerX, float? attackerY, float? attackerZ, float currentTime)
    {
        _lastHurtTime[slot] = currentTime;
        if (attackerX.HasValue && attackerY.HasValue && attackerZ.HasValue &&
            float.IsFinite(attackerX.Value) && float.IsFinite(attackerY.Value) && float.IsFinite(attackerZ.Value))
        {
            _lastAttackerCoordBySlot[slot] = (attackerX.Value, attackerY.Value, attackerZ.Value, currentTime);
        }
        else
        {
            _lastAttackerCoordBySlot.TryRemove(slot, out _);
        }
    }

    public bool HasRecentCombatDamageForSlot(int slot, float currentTime, float windowSeconds = 2.5f)
    {
        return _lastHurtTime.TryGetValue(slot, out float hurtAt) &&
               (currentTime - hurtAt) >= -0.05f &&
               (currentTime - hurtAt) <= windowSeconds;
    }

    public bool TryGetRecentCombatAttackerCoords(int slot, float currentTime, out float attackerX, out float attackerY, out float attackerZ, float windowSeconds = 2.5f)
    {
        if (_lastAttackerCoordBySlot.TryGetValue(slot, out var info) &&
            (currentTime - info.Time) >= -0.05f &&
            (currentTime - info.Time) <= windowSeconds)
        {
            attackerX = info.X;
            attackerY = info.Y;
            attackerZ = info.Z;
            return true;
        }
        attackerX = 0f;
        attackerY = 0f;
        attackerZ = 0f;
        return false;
    }

    public static bool ShouldBreakSpotHoldOnBackstab(bool isEnemyVisible, bool hasRecentCombatDamage)
    {
        return !isEnemyVisible && hasRecentCombatDamage;
    }

    public const ulong IN_ATTACK = 1UL << 0;
    public const ulong IN_JUMP = 1UL << 1;
    public const ulong IN_DUCK = 1UL << 2;
    public const ulong IN_FORWARD = 1UL << 3;
    public const ulong IN_BACK = 1UL << 4;
    public const ulong IN_USE = 1UL << 5;
    public const ulong IN_MOVELEFT = 1UL << 9;
    public const ulong IN_MOVERIGHT = 1UL << 10;
    public const ulong IN_SPEED = 1UL << 16;

    public IBotControllerApi? BotApi
    {
        get
        {
            if (_cachedApi != null) return _cachedApi;
            try
            {
                _cachedApi = _botControllerApiCap.Get();
            }
            catch
            {
                _cachedApi = null;
            }
            return _cachedApi;
        }
    }

    /// <summary>
    /// Avalia de forma pura e determinística se o bot está travado no plano 2D (XY),
    /// ignorando completamente oscilações verticais (Z) de pulo na mesma parede/caixa (Bug 3).
    /// </summary>
    public static Stuck2DEvaluationResult EvaluateStuck2DWindow(
        float curX,
        float curY,
        float targetX,
        float targetY,
        float checkStartX,
        float checkStartY,
        float checkStartDistToTarget2D,
        float elapsedSeconds,
        int previousStuckCount,
        BotSystemConfig? config = null,
        float? windowOverrideSeconds = null)
    {
        var cfg = config ?? BotSystemConfig.Default;
        float effectiveWindow = windowOverrideSeconds.HasValue && windowOverrideSeconds.Value > 0f
            ? windowOverrideSeconds.Value
            : cfg.StuckTimeWindowSeconds;
        float dxMoved = curX - checkStartX;
        float dyMoved = curY - checkStartY;
        float displacement2D = MathF.Sqrt(dxMoved * dxMoved + dyMoved * dyMoved);

        float curDxTarget = targetX - curX;
        float curDyTarget = targetY - curY;
        float curDistToTarget2D = MathF.Sqrt(curDxTarget * curDxTarget + curDyTarget * curDyTarget);
        float targetProgress2D = checkStartDistToTarget2D - curDistToTarget2D;

        if (elapsedSeconds < effectiveWindow)
        {
            return new Stuck2DEvaluationResult
            {
                IsStuck2D = false,
                ElapsedWindowSeconds = elapsedSeconds,
                Displacement2D = displacement2D,
                TargetProgress2D = targetProgress2D,
                NewStuckStage = previousStuckCount,
                ShouldBlacklistCurrentWaypoint = false,
                ActionRecommended = "WINDOW_NOT_ELAPSED"
            };
        }

        bool isStuck = displacement2D < cfg.StuckMinDisplacement2D &&
                       targetProgress2D < cfg.StuckMinTargetProgress2D &&
                       curDistToTarget2D > 85.0f;

        if (!isStuck)
        {
            return new Stuck2DEvaluationResult
            {
                IsStuck2D = false,
                ElapsedWindowSeconds = elapsedSeconds,
                Displacement2D = displacement2D,
                TargetProgress2D = targetProgress2D,
                NewStuckStage = 0,
                ShouldBlacklistCurrentWaypoint = false,
                ActionRecommended = "MOVING_NORMALLY_2D"
            };
        }

        int newStage = previousStuckCount + 1;
        bool shouldBlacklist = newStage >= cfg.MaxWaypointFailuresBeforeEscalate;
        string action = newStage switch
        {
            1 => "STAGE1_CANCEL_MICROMOVE_AND_STRAFE_UNSTUCK",
            2 => "STAGE2_BLACKLIST_WAYPOINT_AND_SELECT_ALTERNATIVE",
            _ => "STAGE3_FALLBACK_SECTOR_REPATH"
        };

        return new Stuck2DEvaluationResult
        {
            IsStuck2D = true,
            ElapsedWindowSeconds = elapsedSeconds,
            Displacement2D = displacement2D,
            TargetProgress2D = targetProgress2D,
            NewStuckStage = newStage,
            ShouldBlacklistCurrentWaypoint = shouldBlacklist,
            ActionRecommended = action
        };
    }

    public bool IsWaypointBlacklisted(int botSlot, string? spotId, float currentTime)
    {
        if (string.IsNullOrEmpty(spotId)) return false;
        if (_waypointBlacklistUntil.TryGetValue((botSlot, spotId), out float until))
        {
            if (currentTime < until) return true;
            _waypointBlacklistUntil.TryRemove((botSlot, spotId), out _);
        }
        return false;
    }

    public void BlacklistWaypoint(int botSlot, string? spotId, float currentTime)
    {
        if (string.IsNullOrEmpty(spotId)) return;
        var key = (botSlot, spotId);
        int failures = _waypointFailureCounts.AddOrUpdate(key, 1, (_, c) => c + 1);
        float cooldown = Config.WaypointBlacklistCooldownSeconds * Math.Min(3, failures);
        _waypointBlacklistUntil[key] = currentTime + cooldown;
    }

    public static Guid EnsureLogicalActionId(TrackedBotNavState state, string actionType, bool forceNew = false)
    {
        if (forceNew || state.CurrentLogicalIntentId == Guid.Empty || !string.Equals(state.CurrentLogicalActionType, actionType, StringComparison.Ordinal))
        {
            if (state.CurrentLogicalIntentId != Guid.Empty)
            {
                state.CommandGeneration++;
            }
            state.CurrentLogicalIntentId = Guid.NewGuid();
            state.CurrentLogicalActionType = actionType;
        }
        return state.CurrentLogicalIntentId;
    }

    public static bool ShouldMonitorForStuck(
        bool isHoldingSpot,
        float holdDurationRemaining,
        EngagementStance stance,
        float dist2DToTarget,
        bool isBombPlanted,
        bool isDefusing,
        bool isPlanting,
        bool hasReachedDestination)
    {
        if (isDefusing || isPlanting) return false;
        if (hasReachedDestination && dist2DToTarget <= 85f) return false;
        if (isHoldingSpot && holdDurationRemaining > 0f && stance != EngagementStance.AGGRESSIVE_POKE) return false;
        return dist2DToTarget > 85f;
    }

    public TacticalSpot? FindAlternativeWaypointForRecovery(
        int botSlot,
        string? currentSpotId,
        string teamSide,
        string bombsite,
        float botX,
        float botY,
        float minDistanceFromCurrent,
        float currentTime)
    {
        if (MapProfileManager == null) return null;
        var candidates = MapProfileManager.GetSpotsForTeam(teamSide);
        foreach (var spot in candidates)
        {
            if (string.Equals(spot.Id, currentSpotId, StringComparison.OrdinalIgnoreCase)) continue;
            if (IsWaypointBlacklisted(botSlot, spot.Id, currentTime)) continue;
            string spotSite = PresetSpatialValidator.DetermineSpotBombsite(spot);
            if (!string.IsNullOrEmpty(bombsite) && bombsite != "None" && !string.Equals(spotSite, bombsite, StringComparison.OrdinalIgnoreCase))
                continue;
            return spot;
        }
        return null;
    }

    public RecoveryAttempt? RequestRecovery(int botSlot, long internalRoundId, string triggerReason, float currentTime, int gameTick)
    {
        if (_activeRecoveryBySlot.TryGetValue(botSlot, out var existing) && !existing.Recovered && string.IsNullOrEmpty(existing.FailureReason))
        {
            return existing;
        }
        var attempt = new RecoveryAttempt
        {
            BotSlot = botSlot,
            InternalRoundId = internalRoundId,
            TriggerReason = triggerReason,
            TriggerTime = currentTime,
            TriggerTick = gameTick,
            Stage = 1
        };
        _activeRecoveryBySlot[botSlot] = attempt;
        _allRecoveryAttempts.Add(attempt);
        return attempt;
    }

    public void NotifyBombState(bool isPlanted, Vector? bombPosition, bool isSaveActive, List<CCSPlayerController>? ctBots = null, int bombEntityId = 0)
    {
        _isBombPlanted = isPlanted;
        _bombPosition = bombPosition;
        _bombEntityId = isPlanted ? bombEntityId : 0;
        _isTacticalSaveActive = isSaveActive;

        if (isPlanted)
        {
            _assignedCtDefensiveSpotBySlot.Clear();
            _ctReturnRetryAfterBySlot.Clear();
            _lastCtEnemyVisibleTimeBySlot.Clear();
            _droppedBombRecoverySlot = -1;
            _droppedBombCoord = null;
            float now = Server.CurrentTime;
            int tick = Server.TickCount;

            foreach (var kvp in _botStates)
            {
                var s = kvp.Value;
                s.HoldDurationRemaining = 0f;
                s.HasReachedDestination = false;
                s.IsHoldingSpot = false;
                s.LastCheckTime = 0f;
                s.StuckCount = 0;
                s.UnstuckActiveUntil = 0f;
                s.PendingPostUnstuckRepath = false;
                Arbitrator.ClearBotState(kvp.Key, BotApi);
            }

            var allPlayers = Utilities.GetPlayers();
            foreach (var p in allPlayers)
            {
                if (p != null && p.IsValid && p.IsBot && p.PawnIsAlive)
                {
                    Arbitrator.PublishIntent(new MovementIntent
                    {
                        BotSlot = p.Slot,
                        BotName = p.PlayerName,
                        GameTick = tick,
                        CurrentTime = now,
                        Source = MovementIntentSource.RoundLifecycle,
                        Kind = MovementCommandKind.ReleaseHoldAndRepath,
                        Reason = "BombPlanted_ReleaseAllHolds",
                        ExpiresAtTime = now + 0.15f,
                        IsStopping = false,
                        ForceRepath = true
                    });
                }
            }

            if (!isSaveActive && bombPosition != null && ctBots != null)
            {
                foreach (var ct in ctBots)
                {
                    if (ct == null || !ct.IsValid || !ct.PawnIsAlive || ct.PlayerPawn.Value?.AbsOrigin == null) continue;
                    float dist = (ct.PlayerPawn.Value.AbsOrigin - bombPosition).Length();
                    if (dist > 350.0f)
                    {
                        NavigateToPosition(ct, bombPosition.X, bombPosition.Y, bombPosition.Z, hurry: true, stance: EngagementStance.AGGRESSIVE_POKE, priority: BotOrderPriority.Critical_SaveOrPivot);
                    }
                }
            }
        }
    }

    public void NotifySaveState(bool isSaveActive)
    {
        _isTacticalSaveActive = isSaveActive;
    }

    public void ResetRound()
    {
        _isBombPlanted = false;
        _bombPosition = null;
        _bombEntityId = 0;
        _droppedBombRecoverySlot = -1;
        _droppedBombCoord = null;
        _lastDroppedBombCheckTick = -100;
        _isTacticalSaveActive = false;
        _lastTickTime = 0f;
        _currentTickDeltaTime = 1.0f / Math.Max(1f, Config.ServerTickRate);

        foreach (var kvp in _activeRecoveryBySlot)
        {
            if (!kvp.Value.Recovered && string.IsNullOrEmpty(kvp.Value.FailureReason))
            {
                kvp.Value.FailureReason = "CancelledRoundEnd";
            }
        }
        _activeRecoveryBySlot.Clear();
        _lastAppliedLogicalIntentBySlot.Clear();

        var api = BotApi;
        UtilityTaskCoordinator.ResetForRound();
        UtilityThrowCoordinator.CancelAll("RoundEndReset");
        Arbitrator.ResetRound(api);
        _botStates.Clear();
        _waypointBlacklistUntil.Clear();
        _waypointFailureCounts.Clear();
        _grenadeHoldStartTime.Clear();
        _badPitchSinceBySlot.Clear();
        _lastHurtTime.Clear();
        _lastAttackerCoordBySlot.Clear();
        _assignedCtDefensiveSpotBySlot.Clear();
        _ctReturnRetryAfterBySlot.Clear();
        _lastCtEnemyVisibleTimeBySlot.Clear();
        TradeAlertService.ResetRound();
        ProDuelController.ResetForRound();
        BuddyCoordinator.ResetForRound();
        SpotTelemetryTracker?.OnRoundEnd();
        MicroMoveEngine?.ResetRound(api);
    }

    public readonly record struct DefuseObjectiveDecision(
        bool ShouldLockDefuse,
        MovementCommandKind Kind,
        string Reason,
        bool IsStopping,
        bool UseUsercmdVelocity,
        ulong Buttons,
        int ButtonsDurationMs,
        bool ClearLookIfClose);

    /// <summary>
    /// Item 4: Separa fase de aproximação (dist2D > 44f sem churn de IN_USE) do bloqueio ativo de defuse
    /// (dist2D <= 44f, |dz| <= 72f, histerese até 64f) com HoldStop + IsStopping + IN_USE|IN_DUCK contínuo.
    /// </summary>
    /// <summary>
    /// Decide a elegibilidade e o avanço do portador da C4 usando pawn.InBombZone como fonte
    /// autoritativa (sem zona morta geométrica de 120u que permitia cair em SpotHold fora do trigger).
    /// </summary>
    public static CsBotManager.Domain.ResolvedSite ResolveEffectiveC4TargetSite(
        CsBotManager.Domain.ResolvedSite plannedSite,
        float roundTimeRemaining,
        float curX,
        float curY,
        float? siteAX,
        float? siteAY,
        float? siteBX,
        float? siteBY)
    {
        if (roundTimeRemaining <= 0f || roundTimeRemaining > 25.0f) return plannedSite;
        if (!siteAX.HasValue || !siteAY.HasValue || !siteBX.HasValue || !siteBY.HasValue) return plannedSite;
        if (plannedSite is not (CsBotManager.Domain.ResolvedSite.A or CsBotManager.Domain.ResolvedSite.B)) return plannedSite;

        float distA = MathF.Sqrt((curX - siteAX.Value) * (curX - siteAX.Value) + (curY - siteAY.Value) * (curY - siteAY.Value));
        float distB = MathF.Sqrt((curX - siteBX.Value) * (curX - siteBX.Value) + (curY - siteBY.Value) * (curY - siteBY.Value));
        float maxReachable = MathF.Max(900.0f, roundTimeRemaining * 165.0f);

        if (plannedSite == CsBotManager.Domain.ResolvedSite.B && distA <= 450.0f && distB > maxReachable)
            return CsBotManager.Domain.ResolvedSite.A;
        if (plannedSite == CsBotManager.Domain.ResolvedSite.A && distB <= 450.0f && distA > maxReachable)
            return CsBotManager.Domain.ResolvedSite.B;

        return plannedSite;
    }

    public static C4AdvanceAction EvaluateC4AdvanceDecision(
        bool hasC4,
        bool inBombZone,
        bool isExecuting,
        float roundTimeRemaining,
        bool hasValidTargetSite,
        bool isEnemyVisible,
        float stallSecondsAtCurrentSpot,
        int spotCountForSite,
        int switchCount,
        float urgencyTimeThreshold = 45.0f,
        float stallSwitchThresholdSeconds = 2.5f)
    {
        if (!hasC4) return C4AdvanceAction.None;
        if (inBombZone) return C4AdvanceAction.InBombZoneProceed;
        if (!isExecuting && roundTimeRemaining > urgencyTimeThreshold) return C4AdvanceAction.None;
        if (!hasValidTargetSite) return C4AdvanceAction.None;
        if (isEnemyVisible) return C4AdvanceAction.YieldForCombat;
        if (stallSecondsAtCurrentSpot >= stallSwitchThresholdSeconds &&
            spotCountForSite > 1 &&
            switchCount < spotCountForSite)
        {
            return C4AdvanceAction.SwitchToAlternateSpot;
        }
        return C4AdvanceAction.AdvanceToPlantSpot;
    }

    public enum C4ActivePlantAssistAction
    {
        ReleaseNative,
        YieldForCombat,
        EquipC4,
        HoldAndInjectAttack
    }

    public static C4ActivePlantAssistAction EvaluateActivePlantAssist(
        bool inBombZone,
        bool isAuthorized,
        bool isEnemyVisible,
        bool recentDamage,
        bool isOnGround,
        bool hasC4Equipped,
        bool isAlreadyArming,
        float authorizedElapsedSeconds,
        float roundTimeRemaining)
    {
        if (!inBombZone || !isAuthorized) return C4ActivePlantAssistAction.ReleaseNative;
        if (isEnemyVisible || (recentDamage && roundTimeRemaining > 8.0f)) return C4ActivePlantAssistAction.YieldForCombat;
        if (isAlreadyArming) return C4ActivePlantAssistAction.HoldAndInjectAttack;
        float nativeGrace = roundTimeRemaining <= 12.0f ? 0.5f : 1.0f;
        if (authorizedElapsedSeconds < nativeGrace) return C4ActivePlantAssistAction.ReleaseNative;
        if (!isOnGround) return C4ActivePlantAssistAction.ReleaseNative;
        if (!hasC4Equipped)
        {
            // Safety timeout: se após 2.0s tentando equipar C4 a arma ainda não trocou, cede ao nativo em vez de travar.
            if (authorizedElapsedSeconds >= nativeGrace + 2.0f) return C4ActivePlantAssistAction.ReleaseNative;
            return C4ActivePlantAssistAction.EquipC4;
        }
        return C4ActivePlantAssistAction.HoldAndInjectAttack;
    }

    public static bool ShouldRelocateStackedCtHolder(
        bool isCt,
        bool isBombPlanted,
        bool isEnemyVisible,
        bool isHoldingSpot,
        int selfSlot,
        int? nearestStackedAllySlot,
        float nearestStackedAllyDist2D,
        float stackedDurationSeconds)
    {
        return isCt
               && !isBombPlanted
               && !isEnemyVisible
               && isHoldingSpot
               && nearestStackedAllySlot.HasValue
               && selfSlot > nearestStackedAllySlot.Value
               && nearestStackedAllyDist2D <= 115.0f
               && stackedDurationSeconds >= 2.0f;
    }

    private static void ResetC4ApproachTracking(TrackedBotNavState state)
    {
        state.C4ApproachSite = string.Empty;
        state.C4ApproachSpotIndex = 0;
        state.C4ApproachSwitchCount = 0;
        state.C4ApproachAnchorX = 0f;
        state.C4ApproachAnchorY = 0f;
        state.C4ApproachAnchorTime = 0f;
        state.C4AuthorizedInZoneSinceTime = 0f;
        state.LastC4SwitchAttemptTime = -100f;
    }

    public static bool ShouldRunBadPitchWatchdog(
        bool isGrenadeWeapon,
        bool isEnemyVisible,
        bool isDefusingOrDefuseLocked,
        bool isPlantingC4,
        float pitchDeg)
    {
        if (isGrenadeWeapon || isEnemyVisible || isDefusingOrDefuseLocked || isPlantingC4)
        {
            return false;
        }
        return MathF.Abs(pitchDeg) > 35.0f;
    }

    public static DefuseObjectiveDecision EvaluateDefuseObjectiveCommand(
        float curX,
        float curY,
        float curZ,
        float bombX,
        float bombY,
        float bombZ,
        bool isAlreadyLocked,
        bool isEngineDefusing,
        bool shouldInjectDefuseInput,
        float enterDefuseDist = 44.0f,
        float exitDefuseDist = 64.0f,
        float maxVerticalDelta = 72.0f)
    {
        if (!shouldInjectDefuseInput)
        {
            return new DefuseObjectiveDecision(
                ShouldLockDefuse: false,
                Kind: MovementCommandKind.NavigateNavMesh,
                Reason: "CT_DefuseApproach",
                IsStopping: false,
                UseUsercmdVelocity: false,
                Buttons: 0UL,
                ButtonsDurationMs: 0,
                ClearLookIfClose: true);
        }

        float dx = bombX - curX;
        float dy = bombY - curY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        float absDz = MathF.Abs(bombZ - curZ);

        bool shouldLock = isAlreadyLocked
            ? (isEngineDefusing || (dist2D <= exitDefuseDist && absDz <= maxVerticalDelta))
            : (isEngineDefusing || (dist2D <= enterDefuseDist && absDz <= maxVerticalDelta));

        if (shouldLock)
        {
            // PROVEN in CS2 DIAG_MATRIX (V3-V8 vs V0): IsStopping=true + WaitTimer + IN_DUCK + Teleport(EyeAngles)
            // freezes CCSBot's native defuse state machine (0/11 defuses). Keeping NavigateNavMesh + IsStopping=false
            // + IN_USE (32) only lets CS2 engage EventBombBegindefuse in 0.22s and progress cleanly to EventBombDefused.
            return new DefuseObjectiveDecision(
                ShouldLockDefuse: true,
                Kind: MovementCommandKind.NavigateNavMesh,
                Reason: "CT_DefuseObjective",
                IsStopping: false,
                UseUsercmdVelocity: false,
                Buttons: IN_USE,
                ButtonsDurationMs: 300,
                ClearLookIfClose: false);
        }

        return new DefuseObjectiveDecision(
            ShouldLockDefuse: false,
            Kind: MovementCommandKind.NavigateNavMesh,
            Reason: "CT_DefuseApproach",
            IsStopping: false,
            UseUsercmdVelocity: false,
            Buttons: 0UL,
            ButtonsDurationMs: 0,
            ClearLookIfClose: true);
    }

    /// <summary>
    /// Item 1: Seleciona o spot seguro de fuga/save evitando rota que cruze &lt;= 750u da C4 plantada.
    /// </summary>
    public static TacticalSpot SelectTacticalSaveEscapeSpot(
        float curX,
        float curY,
        float curZ,
        float? bombX,
        float? bombY,
        float? bombZ,
        MapProfileManager? mapProfileManager)
    {
        if (mapProfileManager != null)
        {
            return mapProfileManager.SelectSafeEscapeSpot(curX, curY, curZ, "CT", bombX, bombY, bombZ, 750.0f);
        }

        return MapProfileManager.GetBuiltInSafeSpot("CT");
    }

    public static (float LookX, float LookY, float LookZ) ComputeTacticalSaveShelterLook(
        float curX, float curY, float curZ,
        float? bombX, float? bombY, float? bombZ)
    {
        if (bombX.HasValue && bombY.HasValue && bombZ.HasValue)
        {
            float dx = bombX.Value - curX;
            float dy = bombY.Value - curY;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > 20f)
            {
                float scale = MathF.Min(500f, d) / d;
                return (curX + dx * scale, curY + dy * scale, curZ + 56.0f);
            }
        }
        return (curX + 250f, curY, curZ + 56.0f);
    }

    public static bool ShouldDeferBombTransitForActiveUnstuck(
        bool isHoldingObjective,
        float currentTime,
        float unstuckActiveUntil)
    {
        return !isHoldingObjective && unstuckActiveUntil > currentTime;
    }

    public static bool ClampPlantTargetIntoTriggerBounds(
        float targetX,
        float targetY,
        float minX,
        float minY,
        float maxX,
        float maxY,
        float marginUnits,
        out float outX,
        out float outY)
    {
        float safeMinX = MathF.Min(minX + marginUnits, (minX + maxX) * 0.5f);
        float safeMaxX = MathF.Max(maxX - marginUnits, (minX + maxX) * 0.5f);
        float safeMinY = MathF.Min(minY + marginUnits, (minY + maxY) * 0.5f);
        float safeMaxY = MathF.Max(maxY - marginUnits, (minY + maxY) * 0.5f);
        outX = Math.Clamp(targetX, safeMinX, safeMaxX);
        outY = Math.Clamp(targetY, safeMinY, safeMaxY);
        return MathF.Abs(outX - targetX) > 0.5f || MathF.Abs(outY - targetY) > 0.5f;
    }

    public static bool ShouldAllowUnstuckJump(float dzTarget, bool enemyVisible, int stuckStage, float secondsSinceLastJump)
    {
        if (enemyVisible) return false;
        if (stuckStage < 2) return false;
        if (secondsSinceLastJump < 4.5f) return false;
        // Somente permite pulo se houver degrau/desnivel vertical real acima do bot (20u..62u), nunca em chao plano
        return dzTarget >= 20.0f && dzTarget <= 62.0f;
    }

    public void ClearNavigation(int slot)
    {
        if (_activeRecoveryBySlot.TryRemove(slot, out var rec))
        {
            if (!rec.Recovered && string.IsNullOrEmpty(rec.FailureReason))
            {
                rec.FailureReason = "CancelledBotDeath";
            }
        }
        _lastAppliedLogicalIntentBySlot.TryRemove(slot, out _);
        _badPitchSinceBySlot.TryRemove(slot, out _);
        _lastHurtTime.TryRemove(slot, out _);
        _lastAttackerCoordBySlot.TryRemove(slot, out _);
        _botStates.TryRemove(slot, out _);
        UtilityTaskCoordinator.CancelTaskForSlot(slot, UtilityThrowRejectionReason.OTHER, "NavigationCleared", restoreNav: false, isLegitimateCancel: false);
        UtilityThrowCoordinator.CancelThrowForSlot(slot, "NavigationCleared", restoreWeapon: false);
        Arbitrator.ClearBotState(slot, BotApi);
    }

    public TrackedBotNavState? GetNavState(int slot)
    {
        return _botStates.TryGetValue(slot, out var s) ? s : null;
    }

    public void NavigateToSpot(CCSPlayerController controller, TacticalSpot spot, bool hurry = false, EngagementStance? stanceOverride = null, BotOrderPriority priority = BotOrderPriority.Medium_Tactical, bool isCertifiedCtDefensiveHandoff = false)
    {
        if (controller == null || !controller.IsValid || !controller.PawnIsAlive) return;
        if (IsTeamControlledByCsBot != null && !IsTeamControlledByCsBot(controller.Team)) return;
        if (GetIntegratedVerifierHeldOpposingTeam?.Invoke() == controller.Team) return;
        if (UtilityTaskCoordinator.IsSlotActive(controller.Slot) && priority < BotOrderPriority.Critical_SaveOrPivot) return;
        if (IsAnyV4ControlledSlot(controller.Slot)) return;
        if (IsOpeningCanaryActiveSlot?.Invoke(controller.Slot) == true && priority < BotOrderPriority.Critical_SaveOrPivot)
        {
            int rnd = GetCurrentRoundId?.Invoke() ?? 1;
            if (LeaseManager == null || !LeaseManager.AllowCompetingWriter(rnd, controller.Slot, Server.TickCount, "BotLocomotionDriver.NavigateToSpot", $"Spot:{spot.Id}"))
            {
                return;
            }
        }

        float now = Server.CurrentTime;
        UtilitySpotValidationOutcome? validationOutcome = null;
        if (MapProfileManager != null)
        {
            var occupied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in _botStates)
            {
                if (kv.Key != controller.Slot && kv.Value.TargetSpot != null)
                {
                    occupied.Add(kv.Value.TargetSpot.Id);
                }
            }
            var reservedNeural = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (GetReservedNeuralSpotIdsForOther != null)
            {
                foreach (var sid in GetReservedNeuralSpotIdsForOther(controller.Team, controller.Slot))
                {
                    if (!string.IsNullOrWhiteSpace(sid))
                    {
                        reservedNeural.Add(sid);
                        occupied.Add(sid);
                    }
                }
            }
            var valCtx = SpotTelemetryTracker != null
                ? SpotTelemetryTracker.BuildValidationContext(controller, controller.PlayerPawn.Value?.AbsOrigin, occupied)
                : new UtilitySpotValidationContext
                {
                    MapName = "de_mirage",
                    RequestedSide = controller.Team == CsTeam.Terrorist ? "TR" : "CT",
                    OccupiedSpotIds = occupied,
                };
            foreach (var rsid in reservedNeural)
            {
                valCtx.ReservedNeuralSpotIds.Add(rsid);
            }
            valCtx.IsCertifiedCtDefensiveHandoff = isCertifiedCtDefensiveHandoff && controller.Team == CsTeam.CounterTerrorist;
            validationOutcome = UtilitySpotAssignmentValidator.ValidateAndResolve(spot, valCtx, MapProfileManager.CurrentProfile.Spots);
            if (validationOutcome.ApprovedSpot != null)
            {
                spot = validationOutcome.ApprovedSpot;
            }
            else if (validationOutcome.FallbackUsed)
            {
                return; // NO_VALID_ALTERNATIVE: nunca atribuir spot inválido
            }
        }

        if (IsWaypointBlacklisted(controller.Slot, spot.Id, now) && !string.IsNullOrEmpty(spot.FallbackSpotId))
        {
            var alt = MapProfileManager?.GetSpotById(spot.FallbackSpotId);
            if (alt != null && !IsWaypointBlacklisted(controller.Slot, alt.Id, now) && MapProfileManager != null)
            {
                var altCheck = UtilitySpotAssignmentValidator.ValidateCandidate(
                    alt,
                    SpotTelemetryTracker != null
                        ? SpotTelemetryTracker.BuildValidationContext(controller, controller.PlayerPawn.Value?.AbsOrigin)
                        : new UtilitySpotValidationContext { RequestedSide = controller.Team == CsTeam.Terrorist ? "TR" : "CT" });
                if (altCheck.IsValid)
                {
                    spot = alt;
                }
            }
        }

        if (_botStates.TryGetValue(controller.Slot, out var existingState))
        {
            if (existingState.Priority > priority && (existingState.HoldDurationRemaining > 0 || !existingState.HasReachedDestination))
            {
                return;
            }
        }

        float? lookX = null;
        float? lookY = null;
        float? lookZ = null;

        if (spot.Yaw != 0 || spot.Pitch != 0)
        {
            double pitchRad = spot.Pitch * Math.PI / 180.0;
            double yawRad = spot.Yaw * Math.PI / 180.0;
            lookX = spot.X + (float)(Math.Cos(pitchRad) * Math.Cos(yawRad) * 400.0);
            lookY = spot.Y + (float)(Math.Cos(pitchRad) * Math.Sin(yawRad) * 400.0);
            lookZ = spot.Z + 64.0f + (float)(Math.Sin(-pitchRad) * 400.0);
        }

        var state = new TrackedBotNavState
        {
            Slot = controller.Slot,
            TargetSpot = spot,
            TargetX = spot.X,
            TargetY = spot.Y,
            TargetZ = spot.Z,
            LookX = lookX,
            LookY = lookY,
            LookZ = lookZ,
            Stance = stanceOverride ?? spot.RecommendedStance,
            Hurry = hurry,
            LastRepathTime = 0,
            StanceActionTimer = 0,
            JiggleDirection = 1,
            ActiveMovementId = 0,
            HasReachedDestination = false,
            HoldDurationRemaining = 0,
            ForceCrouch = spot.IsOffAngle && spot.RecommendedStance == EngagementStance.PASSIVE_HOLD,
            Priority = priority
        };

        _botStates[controller.Slot] = state;
        if (controller.Team == CsTeam.CounterTerrorist &&
            !_isBombPlanted &&
            priority <= BotOrderPriority.Medium_Tactical &&
            spot != null &&
            !spot.Id.Contains("spawn", StringComparison.OrdinalIgnoreCase))
        {
            _assignedCtDefensiveSpotBySlot[controller.Slot] = (spot, state.Stance, now);
        }
        if (priority >= BotOrderPriority.Critical_SaveOrPivot)
        {
            ProDuelController.InvalidatePendingSniperRetreat(controller.Slot, "CriticalOrderOverride");
        }
        if (SpotTelemetryTracker != null && controller.PlayerPawn.Value?.AbsOrigin != null)
        {
            SpotTelemetryTracker.OnSpotAssigned(controller.Slot, controller, spot, controller.PlayerPawn.Value.AbsOrigin, Server.TickCount, now, validationOutcome);
        }
        PublishImmediateNavmeshIntent(controller, state);
    }

    public void NavigateToPosition(CCSPlayerController controller, float x, float y, float z, float? lookX = null, float? lookY = null, float? lookZ = null, bool hurry = false, EngagementStance stance = EngagementStance.PASSIVE_HOLD, BotOrderPriority priority = BotOrderPriority.Medium_Tactical)
    {
        NavigateToPositionInternal(controller, x, y, z, lookX, lookY, lookZ, hurry, stance, priority, forceForUtilityTask: false);
    }

    internal void NavigateToUtilityStandSpot(CCSPlayerController controller, float x, float y, float z, float? lookX, float? lookY, float? lookZ, bool hurry)
    {
        NavigateToPositionInternal(controller, x, y, z, lookX, lookY, lookZ, hurry, EngagementStance.AGGRESSIVE_POKE, BotOrderPriority.Medium_Tactical, forceForUtilityTask: true);
    }

    private void NavigateToPositionInternal(CCSPlayerController controller, float x, float y, float z, float? lookX, float? lookY, float? lookZ, bool hurry, EngagementStance stance, BotOrderPriority priority, bool forceForUtilityTask)
    {
        if (controller == null || !controller.IsValid || !controller.PawnIsAlive) return;
        if (IsTeamControlledByCsBot != null && !IsTeamControlledByCsBot(controller.Team)) return;
        if (GetIntegratedVerifierHeldOpposingTeam?.Invoke() == controller.Team) return;
        if (!forceForUtilityTask && UtilityTaskCoordinator.IsSlotActive(controller.Slot) && priority < BotOrderPriority.Critical_SaveOrPivot) return;
        if (!forceForUtilityTask && IsAnyV4ControlledSlot(controller.Slot)) return;
        if (IsOpeningCanaryActiveSlot?.Invoke(controller.Slot) == true && priority < BotOrderPriority.Critical_SaveOrPivot)
        {
            int rnd = GetCurrentRoundId?.Invoke() ?? 1;
            if (LeaseManager == null || !LeaseManager.AllowCompetingWriter(rnd, controller.Slot, Server.TickCount, "BotLocomotionDriver.NavigateToPosition", $"Pos:({x:F0},{y:F0},{z:F0})"))
            {
                return;
            }
        }

        if (!forceForUtilityTask && _botStates.TryGetValue(controller.Slot, out var existingState))
        {
            if (existingState.Priority > priority && (existingState.HoldDurationRemaining > 0 || !existingState.HasReachedDestination))
            {
                return;
            }
        }

        var state = new TrackedBotNavState
        {
            Slot = controller.Slot,
            TargetSpot = null,
            TargetX = x,
            TargetY = y,
            TargetZ = z,
            LookX = lookX,
            LookY = lookY,
            LookZ = lookZ,
            Stance = stance,
            Hurry = hurry,
            LastRepathTime = 0,
            StanceActionTimer = 0,
            JiggleDirection = 1,
            ActiveMovementId = 0,
            HasReachedDestination = false,
            HoldDurationRemaining = 0,
            ForceCrouch = false,
            Priority = priority
        };

        _botStates[controller.Slot] = state;
        PublishImmediateNavmeshIntent(controller, state);
    }

    public void NavigateToPoint(CCSPlayerController controller, Vector point, bool hurry = false, EngagementStance stance = EngagementStance.PASSIVE_HOLD, BotOrderPriority priority = BotOrderPriority.Medium_Tactical)
    {
        NavigateToPosition(controller, point.X, point.Y, point.Z, null, null, null, hurry, stance, priority);
    }

    public void DispatchOpeningCanaryWaypoint(
        CCSPlayerController controller,
        float x, float y, float z,
        TacticalSpot? finalSpot,
        bool hurry,
        EngagementStance stance = EngagementStance.PASSIVE_HOLD)
    {
        if (controller == null || !controller.IsValid || !controller.PawnIsAlive) return;
        float? lookX = null;
        float? lookY = null;
        float? lookZ = null;
        if (finalSpot != null && (finalSpot.Yaw != 0 || finalSpot.Pitch != 0))
        {
            double pitchRad = finalSpot.Pitch * Math.PI / 180.0;
            double yawRad = finalSpot.Yaw * Math.PI / 180.0;
            lookX = finalSpot.X + (float)(Math.Cos(pitchRad) * Math.Cos(yawRad) * 400.0);
            lookY = finalSpot.Y + (float)(Math.Cos(pitchRad) * Math.Sin(yawRad) * 400.0);
            lookZ = finalSpot.Z + 64.0f + (float)(Math.Sin(-pitchRad) * 400.0);
        }

        var state = new TrackedBotNavState
        {
            Slot = controller.Slot,
            TargetSpot = finalSpot,
            TargetX = x,
            TargetY = y,
            TargetZ = z,
            LookX = lookX,
            LookY = lookY,
            LookZ = lookZ,
            Stance = stance,
            Hurry = hurry,
            LastRepathTime = 0f,
            StanceActionTimer = 0f,
            JiggleDirection = 1,
            ActiveMovementId = 0,
            HasReachedDestination = false,
            IsHoldingSpot = false,
            HoldDurationRemaining = 0f,
            ForceCrouch = false,
            Priority = BotOrderPriority.High_CombatFallback
        };
        _botStates[controller.Slot] = state;
        PublishImmediateNavmeshIntent(controller, state);
    }

    public void ConfigureCanaryTransitionState(
        int slot,
        bool hurry,
        bool forceCrouch,
        bool useExactPortalSteering,
        IReadOnlySet<int>? forbiddenAreas,
        int? singleJumpPulseTick = null,
        int? singleAttackPulseTick = null)
    {
        if (_botStates.TryGetValue(slot, out var state))
        {
            state.Hurry = hurry;
            state.ForceCrouch = forceCrouch;
            state.UseExactPortalSteering = useExactPortalSteering;
            state.ForbiddenNavAreas = forbiddenAreas;
            state.SingleJumpPulseTick = singleJumpPulseTick;
            state.SingleAttackPulseTick = singleAttackPulseTick;
        }
    }

    public void HoldOpeningCanaryForStagger(CCSPlayerController controller, float holdSeconds = 0.06f)
    {
        if (controller == null || !controller.IsValid || !controller.PawnIsAlive) return;
        var origin = controller.PlayerPawn.Value?.AbsOrigin;
        float x = origin?.X ?? 0f;
        float y = origin?.Y ?? 0f;
        float z = origin?.Z ?? 0f;
        if (!_botStates.TryGetValue(controller.Slot, out var state))
        {
            state = new TrackedBotNavState
            {
                Slot = controller.Slot,
                TargetX = x,
                TargetY = y,
                TargetZ = z,
                Priority = BotOrderPriority.High_CombatFallback
            };
            _botStates[controller.Slot] = state;
        }
        state.HoldDurationRemaining = Math.Max(state.HoldDurationRemaining, holdSeconds);
        state.IsHoldingSpot = false;
        state.HasReachedDestination = false;
        state.ForceCrouch = false;
    }

    public void HoldPosition(CCSPlayerController controller, float duration = 3.0f, bool crouch = false, BotOrderPriority priority = BotOrderPriority.Medium_Tactical)
    {
        if (controller == null || !controller.IsValid || !controller.PawnIsAlive) return;
        if (UtilityTaskCoordinator.IsSlotActive(controller.Slot) && priority < BotOrderPriority.Critical_SaveOrPivot) return;
        if (IsAnyV4ControlledSlot(controller.Slot)) return;
        if (IsOpeningCanaryActiveSlot?.Invoke(controller.Slot) == true && priority < BotOrderPriority.Critical_SaveOrPivot)
        {
            int rnd = GetCurrentRoundId?.Invoke() ?? 1;
            if (LeaseManager == null || !LeaseManager.AllowCompetingWriter(rnd, controller.Slot, Server.TickCount, "BotLocomotionDriver.HoldPosition", $"Hold:{duration:F1}s"))
            {
                return;
            }
        }

        if (_botStates.TryGetValue(controller.Slot, out var state))
        {
            if (state.Priority > priority && state.HoldDurationRemaining > 0)
            {
                return;
            }
            state.HoldDurationRemaining = duration;
            state.ForceCrouch = crouch;
            state.Priority = priority;
            state.IsHoldingSpot = true;
        }
        else
        {
            var pawn = controller.PlayerPawn.Value;
            if (pawn != null && pawn.AbsOrigin != null)
            {
                var curPos = pawn.AbsOrigin;
                NavigateToPosition(controller, curPos.X, curPos.Y, curPos.Z, null, null, null, false, EngagementStance.PASSIVE_HOLD, priority);
                if (_botStates.TryGetValue(controller.Slot, out var created))
                {
                    created.HoldDurationRemaining = duration;
                    created.ForceCrouch = crouch;
                    created.Priority = priority;
                    created.IsHoldingSpot = true;
                }
            }
        }

        float now = Server.CurrentTime;
        Arbitrator.PublishIntent(new MovementIntent
        {
            BotSlot = controller.Slot,
            BotName = controller.PlayerName,
            GameTick = Server.TickCount,
            CurrentTime = now,
            Source = priority >= BotOrderPriority.High_CombatFallback
                ? MovementIntentSource.EmergencyFallback
                : MovementIntentSource.TacticalNavigation,
            Kind = MovementCommandKind.HoldStop,
            Reason = $"HoldPosition({duration:F1}s,crouch={crouch})",
            ExpiresAtTime = now + Math.Min(duration, 0.25f),
            IsStopping = true,
            WaitDurationSeconds = duration,
            Buttons = crouch ? IN_DUCK : 0UL,
            ButtonsDurationMs = (int)Math.Clamp(duration * 1000f, 150f, 800f)
        });
    }

    private void PublishImmediateNavmeshIntent(CCSPlayerController controller, TrackedBotNavState state)
    {
        float now = Server.CurrentTime;
        var source = state.Priority switch
        {
            >= BotOrderPriority.Absolute_PlantOrDefuse => MovementIntentSource.BombObjective,
            >= BotOrderPriority.Critical_SaveOrPivot => MovementIntentSource.EmergencyFallback,
            _ => MovementIntentSource.TacticalNavigation
        };

        bool isCanary = IsOpeningCanaryActiveSlot?.Invoke(controller.Slot) == true;
        Arbitrator.PublishIntent(new MovementIntent
        {
            BotSlot = controller.Slot,
            BotName = controller.PlayerName,
            GameTick = Server.TickCount,
            CurrentTime = now,
            Source = source,
            Kind = MovementCommandKind.NavigateNavMesh,
            Reason = isCanary ? $"OpeningCanaryImmediate({state.TargetSpot?.Id ?? "Waypoint"})" : $"NavigateImmediate({state.TargetSpot?.Id ?? "Pos"})",
            ExpiresAtTime = now + 0.15f,
            GoalX = state.TargetX,
            GoalY = state.TargetY,
            GoalZ = state.TargetZ,
            ForceRepath = true,
            IsStopping = false,
            Hurry = state.Hurry,
            Sneak = !state.Hurry && state.Stance == EngagementStance.AGGRESSIVE_POKE
        });
    }

    /// <summary>
    /// Seleciona um substituto seguro quando um spot é colocado em blacklist por Stuck 2D.
    /// Impede que TRs em fase ofensiva ou portadores da C4 sejam redirecionados de volta para tr_spawn_safe.
    /// </summary>
    public static TacticalSpot? SelectSafeStuckReplacementSpot(
        TacticalSpot currentSpot,
        string side,
        bool isBombCarrier,
        bool isBombPlanted,
        float curX,
        float curY,
        IReadOnlyList<TacticalSpot> allSpots,
        Func<string, TacticalSpot?> resolveSpotById,
        Func<string, bool> isBlacklisted,
        IReadOnlySet<string> occupiedSpotIds)
    {
        static bool IsSpawnSafeId(string? id) =>
            string.Equals(id, "tr_spawn_safe", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(id, "ct_spawn_safe", StringComparison.OrdinalIgnoreCase);

        static float Dist2D(float ax, float ay, float bx, float by)
        {
            float dx = ax - bx;
            float dy = ay - by;
            return MathF.Sqrt(dx * dx + dy * dy);
        }

        string normSide = string.Equals(side, "TR", StringComparison.OrdinalIgnoreCase) ? "TR" : "CT";
        bool forbidSpawnSafe = normSide == "TR" && (isBombCarrier || !isBombPlanted);

        TacticalSpot? candidate = !string.IsNullOrEmpty(currentSpot.FallbackSpotId)
            ? resolveSpotById(currentSpot.FallbackSpotId)
            : null;

        if (candidate != null &&
            !IsSpawnSafeId(candidate.Id) &&
            !string.Equals(candidate.Id, currentSpot.Id, StringComparison.OrdinalIgnoreCase) &&
            !isBlacklisted(candidate.Id) &&
            !occupiedSpotIds.Contains(candidate.Id))
        {
            return candidate;
        }

        string desiredSite = currentSpot.AssociatedBombsite ?? string.Empty;
        var eligible = allSpots
            .Where(s => s != null &&
                        string.Equals(s.Side, normSide, StringComparison.OrdinalIgnoreCase) &&
                        !IsSpawnSafeId(s.Id) &&
                        !string.Equals(s.Id, currentSpot.Id, StringComparison.OrdinalIgnoreCase) &&
                        !isBlacklisted(s.Id) &&
                        !occupiedSpotIds.Contains(s.Id))
            .ToList();

        if (!string.IsNullOrWhiteSpace(desiredSite) && !string.Equals(desiredSite, "None", StringComparison.OrdinalIgnoreCase))
        {
            var sameSite = eligible
                .Where(s => string.Equals(s.AssociatedBombsite, desiredSite, StringComparison.OrdinalIgnoreCase))
                .OrderBy(s => Dist2D(curX, curY, s.X, s.Y) < 120.0f ? 1 : 0)
                .ThenBy(s => Dist2D(curX, curY, s.X, s.Y))
                .FirstOrDefault();
            if (sameSite != null)
            {
                return sameSite;
            }
        }

        if (forbidSpawnSafe)
        {
            return eligible
                .OrderBy(s => Dist2D(curX, curY, s.X, s.Y) < 120.0f ? 1 : 0)
                .ThenBy(s => Dist2D(curX, curY, s.X, s.Y))
                .FirstOrDefault();
        }

        return candidate ?? currentSpot;
    }

    public static bool HasC4(CCSPlayerController controller)
    {
        var pawn = controller.PlayerPawn.Value;
        if (pawn?.WeaponServices?.MyWeapons == null) return false;
        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var w = handle.Value;
            if (w != null && w.IsValid && !string.IsNullOrEmpty(w.DesignerName) && w.DesignerName.Contains("c4", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private CPlantedC4? _tickPlantedC4Cached;
    private bool _hasTickPlantedC4Cached;

    private CPlantedC4? GetPlantedC4ForCurrentTick()
    {
        if (!_hasTickPlantedC4Cached)
        {
            _hasTickPlantedC4Cached = true;
            _tickPlantedC4Cached = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4")
                .FirstOrDefault(c => c != null && c.IsValid && c.AbsOrigin != null);
        }
        return _tickPlantedC4Cached;
    }

    internal static bool ShouldPublishPhysicalLocomotionIntents(bool isFreezeTime) => !isFreezeTime;

    public void UpdateTick(float currentTime, IReadOnlyList<CCSPlayerController>? preFetchedPlayers = null, bool isFreezeTime = false)
    {
        _hasTickPlantedC4Cached = false;
        _tickPlantedC4Cached = null;
        try
        {
            UpdateTickCore(currentTime, preFetchedPlayers, isFreezeTime);
        }
        finally
        {
            _hasTickPlantedC4Cached = false;
            _tickPlantedC4Cached = null;
        }
    }

    private void UpdateTickCore(float currentTime, IReadOnlyList<CCSPlayerController>? preFetchedPlayers, bool isFreezeTime)
    {
        var api = BotApi;
        int gameTick = Server.TickCount;
        float dt = _lastTickTime > 0f ? Math.Clamp(currentTime - _lastTickTime, 0.001f, 0.1f) : 0.015625f;
        _lastTickTime = currentTime;
        var tickPlayers = preFetchedPlayers ?? Utilities.GetPlayers();

        if (Arbitrator.CurrentPhase != ArbitrationWindowPhase.Collecting)
        {
            Arbitrator.BeginTick(gameTick, currentTime, isFreezeTime);
        }
        ProDuelController.TickExpireStale(currentTime);

        var _prof = LatencyProfiler;
        long _tTotal = _prof?.BeginSpan() ?? 0;

        // TR-04: Durante freeze time, preserva _botStates / planejamento mas NUNCA publica nem aplica movimento fisico.
        if (!ShouldPublishPhysicalLocomotionIntents(isFreezeTime))
        {
            Arbitrator.SuppressAndCloseTickForFreeze(tickPlayers, api);
            if (_prof != null)
            {
                _prof.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.BotLocomotionDriverTotal, _tTotal);
            }
            return;
        }

        // Etapa 0.5: Coordenador tático de tarefas completas de utilitária (navegação até StandSpot -> freio -> Replay -> restauração)
        long _tUtil = _prof?.BeginSpan() ?? 0;
        UtilityTaskCoordinator.OnTick(currentTime, gameTick, api);
        if (_prof != null) _prof.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.UtilityTaskCoordinatorOnTick, _tUtil);

        // Etapa 0.6: Recuperação contínua de C4 caída (reavalia a cada 16 ticks quando não plantada)
        if (_plugin?.IsSpotTestActive != true &&
            !_isBombPlanted &&
            (IsTeamControlledByCsBot == null || IsTeamControlledByCsBot(CsTeam.Terrorist)) &&
            (gameTick - _lastDroppedBombCheckTick) >= 16)
        {
            _lastDroppedBombCheckTick = gameTick;
            try
            {
                var aliveTrs = new List<(int Slot, float X, float Y, bool IsEnemyVisible)>();
                bool anyAliveTrHasC4 = false;
                foreach (var p in tickPlayers)
                {
                    if (p == null || !p.IsValid || !p.PawnIsAlive || p.Team != CsTeam.Terrorist) continue;
                    if (HasC4(p))
                    {
                        anyAliveTrHasC4 = true;
                        break;
                    }
                    var pp = p.PlayerPawn.Value;
                    if (pp?.AbsOrigin != null && p.IsBot)
                    {
                        aliveTrs.Add((p.Slot, pp.AbsOrigin.X, pp.AbsOrigin.Y, pp.Bot?.IsEnemyVisible ?? false));
                    }
                }

                if (anyAliveTrHasC4 || aliveTrs.Count == 0)
                {
                    _droppedBombRecoverySlot = -1;
                    _droppedBombCoord = null;
                }
                else
                {
                    CC4? droppedC4 = null;
                    foreach (var c4 in Utilities.FindAllEntitiesByDesignerName<CC4>("weapon_c4"))
                    {
                        if (c4 == null || !c4.IsValid || c4.AbsOrigin == null) continue;
                        if (!c4.OwnerEntity.IsValid || c4.OwnerEntity.Value == null)
                        {
                            droppedC4 = c4;
                            break;
                        }
                    }

                    if (droppedC4?.AbsOrigin != null)
                    {
                        _droppedBombCoord = new Vector(droppedC4.AbsOrigin.X, droppedC4.AbsOrigin.Y, droppedC4.AbsOrigin.Z);
                        _droppedBombRecoverySlot = SelectDroppedC4RetrieverSlot(
                            aliveTrs,
                            _droppedBombCoord.X,
                            _droppedBombCoord.Y,
                            _droppedBombRecoverySlot);
                    }
                    else
                    {
                        _droppedBombRecoverySlot = -1;
                        _droppedBombCoord = null;
                    }
                }
            }
            catch
            {
                _droppedBombRecoverySlot = -1;
                _droppedBombCoord = null;
            }
        }

        // Etapa A: Coleta intenções do MicroMoveEngine (16Hz / 64Hz interpolation)
        if (_plugin?.IsSpotTestActive != true && (IsTeamControlledByCsBot == null || IsTeamControlledByCsBot(CsTeam.Terrorist) || IsTeamControlledByCsBot(CsTeam.CounterTerrorist)))
        {
            long _tMm = _prof?.BeginSpan() ?? 0;
            MicroMoveEngine?.UpdateTick(currentTime, RoundTimeRemaining, _isBombPlanted, _botStates, api, tickPlayers);
            if (_prof != null) _prof.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.MicroMoveEngineOnTick, _tMm);
        }

        // Etapa B: Garante que nenhum portador TR vivo da C4 fique órfão fora de _botStates após ClearNavigation (isolado de SpotTest)
        if (_plugin?.IsSpotTestActive != true &&
            (IsTeamControlledByCsBot == null || IsTeamControlledByCsBot(CsTeam.Terrorist)) &&
            GetIntegratedVerifierHeldOpposingTeam?.Invoke() != CsTeam.Terrorist)
        {
            foreach (var p in tickPlayers)
            {
                if (p == null || !p.IsValid || !p.IsBot || !p.PawnIsAlive || p.Team != CsTeam.Terrorist) continue;
                if (!HasC4(p)) continue;
                int c4Slot = p.Slot;
                if (_botStates.ContainsKey(c4Slot)) continue;
                if (IsAnyV4ControlledSlot(c4Slot)) continue;
                if (UtilityThrowCoordinator.IsSlotActive(c4Slot) || UtilityTaskCoordinator.IsSlotBrakingOrThrowing(c4Slot)) continue;
                var c4Org = p.PlayerPawn.Value?.AbsOrigin;
                if (c4Org == null) continue;
                _botStates.TryAdd(c4Slot, new TrackedBotNavState
                {
                    Slot = c4Slot,
                    TargetX = c4Org.X,
                    TargetY = c4Org.Y,
                    TargetZ = c4Org.Z,
                    Priority = BotOrderPriority.Absolute_PlantOrDefuse
                });
            }
        }

        // Avalia estado de navegação, objetivos de C4 e Stuck 2D de cada bot e publica intenções no Arbitrator
        long _tNav = _prof?.BeginSpan() ?? 0;

        // CT-D4: Recuperacao leve e throttled (16 ticks) para CTs livres que perderam/expiraram ordem defensiva apos combate.
        if (_plugin?.IsSpotTestActive != true &&
            !_isBombPlanted &&
            !_isTacticalSaveActive &&
            gameTick % 16 == 0 &&
            _assignedCtDefensiveSpotBySlot.Count > 0 &&
            (IsTeamControlledByCsBot == null || IsTeamControlledByCsBot(CsTeam.CounterTerrorist)) &&
            GetIntegratedVerifierHeldOpposingTeam?.Invoke() != CsTeam.CounterTerrorist)
        {
            for (int pi = 0; pi < tickPlayers.Count; pi++)
            {
                var p = tickPlayers[pi];
                if (p == null || !p.IsValid || !p.IsBot || p.Team != CsTeam.CounterTerrorist) continue;
                int ctSlot = p.Slot;
                if (!p.PawnIsAlive)
                {
                    _assignedCtDefensiveSpotBySlot.Remove(ctSlot);
                    _ctReturnRetryAfterBySlot.Remove(ctSlot);
                    _lastCtEnemyVisibleTimeBySlot.Remove(ctSlot);
                    continue;
                }
                if (!_assignedCtDefensiveSpotBySlot.TryGetValue(ctSlot, out var assigned)) continue;
                if (_ctReturnRetryAfterBySlot.TryGetValue(ctSlot, out float retryAt) && currentTime < retryAt) continue;
                bool isV4 = IsAnyV4ControlledSlot(ctSlot);
                bool isUtil = UtilityThrowCoordinator.IsSlotActive(ctSlot) || UtilityTaskCoordinator.IsSlotActive(ctSlot);
                var ctPawn = p.PlayerPawn.Value;
                var ctOrigin = ctPawn?.AbsOrigin;
                if (ctPawn == null || ctOrigin == null) continue;
                bool isDefusingNow = false;
                try { isDefusingNow = ctPawn.IsDefusing; } catch { }
                if (isDefusingNow) continue;
                bool visNow = ctPawn.Bot?.IsEnemyVisible ?? false;
                if (visNow)
                {
                    _lastCtEnemyVisibleTimeBySlot[ctSlot] = currentTime;
                    continue;
                }
                bool recentDmg = HasRecentCombatDamageForSlot(ctSlot, currentTime, 2.0f);
                float lastClearRef = MathF.Max(
                    _lastCtEnemyVisibleTimeBySlot.TryGetValue(ctSlot, out float lv) ? lv : -100f,
                    _lastHurtTime.TryGetValue(ctSlot, out float lh) ? lh : -100f);
                float secSinceClear = currentTime - lastClearRef;
                bool hasNav = _botStates.TryGetValue(ctSlot, out var ctNavSt);
                if (hasNav && (ctNavSt!.Priority > BotOrderPriority.Medium_Tactical || ctNavSt.IsDefuseLocked))
                {
                    continue; // Ordem de prioridade superior ou defuse lock ativa
                }
                if (hasNav && ctNavSt!.TargetSpot == null && !ctNavSt.HasReachedDestination)
                {
                    continue; // Ordem NavigateToPosition / NavigateToPoint ativa em transito
                }
                if (hasNav && ctNavSt!.TargetSpot != null &&
                    !string.Equals(ctNavSt.TargetSpot.Id, assigned.Spot.Id, StringComparison.OrdinalIgnoreCase))
                {
                    continue; // Bot possui outra ordem ativa explicita (ex.: rotacao ou reposicionamento)
                }
                if (hasNav && ctNavSt!.TargetSpot != null &&
                    string.Equals(ctNavSt.TargetSpot.Id, assigned.Spot.Id, StringComparison.OrdinalIgnoreCase) &&
                    !ctNavSt.HasReachedDestination)
                {
                    continue; // Ja esta em transito para o spot defensivo atribuido (evita forceRepath a cada 16t)
                }
                float dist2D = MathF.Sqrt(
                    (assigned.Spot.X - ctOrigin.X) * (assigned.Spot.X - ctOrigin.X) +
                    (assigned.Spot.Y - ctOrigin.Y) * (assigned.Spot.Y - ctOrigin.Y));
                bool isHoldingAssigned = hasNav && ctNavSt!.IsHoldingSpot && ctNavSt.HasReachedDestination && dist2D <= 120.0f;
                if (ShouldReturnCtToAssignedDefensiveSpot(
                        isCt: true,
                        isBombPlanted: _isBombPlanted,
                        isV4Controlled: isV4,
                        isUtilityTaskActive: isUtil,
                        isEnemyVisible: false,
                        recentCombatDamage: recentDmg,
                        secondsSinceCombatClear: secSinceClear,
                        hasActiveNavState: hasNav,
                        isHoldingAssignedSpot: isHoldingAssigned,
                        distToAssignedSpot2D: dist2D))
                {
                    NavigateToSpot(p, assigned.Spot, hurry: false, EngagementStance.PASSIVE_HOLD, BotOrderPriority.Medium_Tactical, isCertifiedCtDefensiveHandoff: true);
                    bool materialized = _botStates.TryGetValue(ctSlot, out var afterSt) &&
                        afterSt.TargetSpot != null &&
                        string.Equals(afterSt.TargetSpot.Id, assigned.Spot.Id, StringComparison.OrdinalIgnoreCase);
                    if (!materialized)
                    {
                        _ctReturnRetryAfterBySlot[ctSlot] = currentTime + 2.0f;
                    }
                    else
                    {
                        _ctReturnRetryAfterBySlot.Remove(ctSlot);
                    }
                }
            }
        }

        foreach (var kvp in _botStates)
        {
            int slot = kvp.Key;
            if (IsAnyV4ControlledSlot(slot))
            {
                continue;
            }
            if (UtilityTaskCoordinator.IsSlotBrakingOrThrowing(slot))
            {
                continue;
            }
            var state = kvp.Value;

            var controller = Utilities.GetPlayerFromSlot(slot);
            if (controller == null || !controller.IsValid || !controller.PawnIsAlive)
            {
                ClearNavigation(slot);
                continue;
            }
            if (IsTeamControlledByCsBot != null && !IsTeamControlledByCsBot(controller.Team))
            {
                ClearNavigation(slot);
                continue;
            }
            if (GetIntegratedVerifierHeldOpposingTeam?.Invoke() == controller.Team)
            {
                Arbitrator.ClearBotState(slot, api);
                continue;
            }

            var pawn = controller.PlayerPawn.Value;
            var bot = pawn?.Bot;
            if (pawn == null || bot == null || pawn.AbsOrigin == null) continue;

            float curX = pawn.AbsOrigin.X;
            float curY = pawn.AbsOrigin.Y;
            float curZ = pawn.AbsOrigin.Z;

            // Watchdog de granada na mão
            var activeWp = pawn.WeaponServices?.ActiveWeapon.Value;
            string currentWpName = activeWp?.DesignerName ?? "";
            if (IsGrenadeWeapon(currentWpName))
            {
                if (!UtilityThrowCoordinator.IsSlotActive(slot) && !UtilityTaskCoordinator.IsSlotBrakingOrThrowing(slot))
                {
                    if (!_grenadeHoldStartTime.TryGetValue(slot, out float gStart))
                    {
                        _grenadeHoldStartTime[slot] = currentTime;
                    }
                    else if ((currentTime - gStart) >= 2.2f || bot.IsEnemyVisible)
                    {
                        bool isEmerg = bot.IsEnemyVisible;
                        if (WeaponAuthorityGate.TryAuthorizeWrite(slot, "BOT_LOCOMOTION_INLINE_GRENADE_WATCHDOG", isEmerg, Server.TickCount, $"weapon={currentWpName},vis={bot.IsEnemyVisible}"))
                        {
                            ForceSwitchToBestCombatWeapon(controller);
                            _grenadeHoldStartTime.TryRemove(slot, out _);
                        }
                    }
                }
            }
            else
            {
                _grenadeHoldStartTime.TryRemove(slot, out _);
            }

            // Watchdog anti -60° Pitch (Round 11): se não está com granada, inimigo visível, plantando ou DESARMANDO C4
            // e o pitch travou olhando para o céu/chão, limpa LookAtSpot e restaura horizontal.
            // CRÍTICO (provado em defuse_trace.jsonl!): durante defuse/plant o bot PRECISA olhar para baixo (+62°..+67°).
            // Restaurar pitch=0° após 0.35s arrancava a mira da C4 e disparava EventBombAbortdefuse em loop!
            bool isDefusingNowWatchdog = state.IsDefuseLocked;
            if (!isDefusingNowWatchdog)
            {
                try { isDefusingNowWatchdog = pawn.IsDefusing; } catch { }
            }
            if (!isDefusingNowWatchdog && _isBombPlanted && controller.Team == CsTeam.CounterTerrorist && _bombPosition != null)
            {
                float bdx = curX - _bombPosition.X;
                float bdy = curY - _bombPosition.Y;
                isDefusingNowWatchdog = (bdx * bdx + bdy * bdy) <= (72.0f * 72.0f);
            }
            bool isPlantingNowWatchdog = false;
            if (string.Equals(currentWpName, "weapon_c4", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var activeC4 = pawn.WeaponServices?.ActiveWeapon.Value?.As<CC4>();
                    isPlantingNowWatchdog = activeC4 != null && activeC4.IsValid && activeC4.StartedArming;
                }
                catch { }
            }
            float curPitchWatchdog = pawn.EyeAngles?.X ?? 0f;
            bool skipPitchWatchdog = Arbitrator.HasActiveAntiFlashLook(slot, currentTime)
                || UtilityThrowCoordinator.IsSlotActive(slot)
                || UtilityTaskCoordinator.IsSlotBrakingOrThrowing(slot);
            if (!skipPitchWatchdog &&
                pawn.EyeAngles != null &&
                ShouldRunBadPitchWatchdog(
                    IsGrenadeWeapon(currentWpName),
                    bot.IsEnemyVisible,
                    isDefusingNowWatchdog,
                    isPlantingNowWatchdog,
                    curPitchWatchdog))
            {
                bot.LookAtSpotDuration = 0f;
                bot.LookAtSpotTimestamp = 0f;
                bot.LookAtSpotClearIfClose = true;
                float since = _badPitchSinceBySlot.GetOrAdd(slot, currentTime);
                if (!isFreezeTime && !NativeCcsBotLocomotionBridge.IsFreezeTimeActive
                    && MathF.Abs(curPitchWatchdog) > 45.0f && (currentTime - since) >= 0.35f)
                {
                    var resetAng = new QAngle(0f, pawn.EyeAngles.Y, 0f);
                    FreezeTimeC4AuditLogger.NotifyPawnTeleport(slot, null, resetAng, null, "BotLocomotionDriver.BadPitchWatchdog");
                    pawn.Teleport(null, resetAng, null);
                    _badPitchSinceBySlot[slot] = currentTime;
                }
            }
            else
            {
                _badPitchSinceBySlot.TryRemove(slot, out _);
            }

            // =========================================================================
            // 1. PRIORIDADE MÁXIMA DE OBJETIVO - C4 PLANT (TR) & C4 DEFUSE/SAVE (CT)
            // =========================================================================
            bool objectivePublished = false;
            bool objectiveIsHolding = false;
            bool hasC4Now = controller.Team == CsTeam.Terrorist && HasC4(controller);
            if (!hasC4Now && state.C4ApproachAnchorTime > 0f)
            {
                ResetC4ApproachTracking(state);
            }

            if (_plugin?.IsSpotTestActive == true)
            {
                // Isola o teste A/B de spot contra lógica de C4/Plant/Save
            }
            else if (hasC4Now)
            {
                bool inBombZoneNow = false;
                try { inBombZoneNow = pawn.InBombZone; } catch { }

                var teamPlan = _plugin?.GetIsolatedPlanForTeam(controller.Team) ?? _plugin?.CurrentPlan;
                bool isExecuting = _plugin?.PacingController?.IsExecuting == true || teamPlan?.CurrentPhase == RoundPhase.Executing;
                var resolvedPlantSite = ResolveTeamTargetSite(controller.Team);
                if (!inBombZoneNow && RoundTimeRemaining is > 0f and <= 25.0f && MapProfileManager != null)
                {
                    var zoneA = MapProfileManager.GetPlantZone("A");
                    var zoneB = MapProfileManager.GetPlantZone("B");
                    resolvedPlantSite = ResolveEffectiveC4TargetSite(
                        resolvedPlantSite,
                        RoundTimeRemaining,
                        curX, curY,
                        zoneA?.Center.X, zoneA?.Center.Y,
                        zoneB?.Center.X, zoneB?.Center.Y);
                }
                bool hasValidSite = resolvedPlantSite is CsBotManager.Domain.ResolvedSite.A or CsBotManager.Domain.ResolvedSite.B;
                string targetSite = resolvedPlantSite == CsBotManager.Domain.ResolvedSite.B ? "B" : "A";
                IReadOnlyList<MapPlantSpot> siteSpots = hasValidSite && MapProfileManager != null
                    ? MapProfileManager.GetPlantSpotsForSite(targetSite)
                    : Array.Empty<MapPlantSpot>();
                int spotCount = siteSpots.Count;

                if (!inBombZoneNow && hasValidSite)
                {
                    if (!string.Equals(state.C4ApproachSite, targetSite, StringComparison.OrdinalIgnoreCase) ||
                        state.C4ApproachAnchorTime <= 0f)
                    {
                        state.C4ApproachSite = targetSite;
                        state.C4ApproachSpotIndex = 0;
                        state.C4ApproachSwitchCount = 0;
                        state.C4ApproachAnchorX = curX;
                        state.C4ApproachAnchorY = curY;
                        state.C4ApproachAnchorTime = currentTime;
                    }
                    else
                    {
                        float adx = curX - state.C4ApproachAnchorX;
                        float ady = curY - state.C4ApproachAnchorY;
                        if ((adx * adx + ady * ady) >= (32.0f * 32.0f))
                        {
                            state.C4ApproachAnchorX = curX;
                            state.C4ApproachAnchorY = curY;
                            state.C4ApproachAnchorTime = currentTime;
                        }
                    }
                }

                float stallSec = (!inBombZoneNow && state.C4ApproachAnchorTime > 0f)
                    ? MathF.Max(0f, currentTime - state.C4ApproachAnchorTime)
                    : 0f;

                var c4Action = EvaluateC4AdvanceDecision(
                    hasC4: true,
                    inBombZone: inBombZoneNow,
                    isExecuting: isExecuting,
                    roundTimeRemaining: RoundTimeRemaining,
                    hasValidTargetSite: hasValidSite,
                    isEnemyVisible: bot.IsEnemyVisible,
                    stallSecondsAtCurrentSpot: stallSec,
                    spotCountForSite: spotCount,
                    switchCount: state.C4ApproachSwitchCount);

                if (c4Action == C4AdvanceAction.InBombZoneProceed)
                {
                    state.C4ApproachSite = string.Empty;
                    state.C4ApproachSpotIndex = 0;
                    state.C4ApproachSwitchCount = 0;
                    state.C4ApproachAnchorX = 0f;
                    state.C4ApproachAnchorY = 0f;
                    state.C4ApproachAnchorTime = 0f;
                    var allPlayers = Utilities.GetPlayers();
                    bool isAuthorized = PlantController == null || PlantController.IsSiteSafeToPlant(controller, RoundTimeRemaining, allPlayers);
                    bool hasC4Equipped = string.Equals(currentWpName, "weapon_c4", StringComparison.OrdinalIgnoreCase);

                    if (isAuthorized)
                    {
                        if (state.C4AuthorizedInZoneSinceTime <= 0f)
                        {
                            state.C4AuthorizedInZoneSinceTime = currentTime;
                        }

                        if (PlantController != null && !PlantController.HasAnnouncedPlant)
                        {
                            int aliveTrs = allPlayers.Count(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.Terrorist);
                            int aliveCts = allPlayers.Count(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist);
                            var sectorAtPlant = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(curX, curY, curZ);
                            string plantSiteCode = sectorAtPlant.IsPlantZone && sectorAtPlant.AssociatedBomb is "A" or "B"
                                ? sectorAtPlant.AssociatedBomb
                                : targetSite;
                            PlantController.AnnounceAndStartPlant(controller, plantSiteCode, aliveTrs, aliveCts);
                        }

                        bool isOnGroundNow = false;
                        try { isOnGroundNow = (pawn.Flags & 1u) != 0u; } catch { }
                        bool recentDmgNow = HasRecentCombatDamageForSlot(slot, currentTime, 1.5f);
                        float authElapsed = MathF.Max(0f, currentTime - state.C4AuthorizedInZoneSinceTime);
                        var assistAction = EvaluateActivePlantAssist(
                            inBombZone: true,
                            isAuthorized: true,
                            isEnemyVisible: bot.IsEnemyVisible,
                            recentDamage: recentDmgNow,
                            isOnGround: isOnGroundNow,
                            hasC4Equipped: hasC4Equipped,
                            isAlreadyArming: isPlantingNowWatchdog,
                            authorizedElapsedSeconds: authElapsed,
                            roundTimeRemaining: RoundTimeRemaining);

                        switch (assistAction)
                        {
                            case C4ActivePlantAssistAction.YieldForCombat:
                                state.C4AuthorizedInZoneSinceTime = 0f;
                                if (hasC4Equipped)
                                {
                                    ForceSwitchToBestCombatWeapon(controller);
                                }
                                objectivePublished = false;
                                break;

                            case C4ActivePlantAssistAction.EquipC4:
                                if ((currentTime - state.LastC4SwitchAttemptTime) >= 0.5f)
                                {
                                    state.LastC4SwitchAttemptTime = currentTime;
                                    try
                                    {
                                        var apiEquip = BotApi;
                                        if (apiEquip != null) apiEquip.SwitchBotWeapon(slot, 49);
                                        else controller.ExecuteClientCommand("slot5");
                                    }
                                    catch { }
                                }
                                Arbitrator.PublishIntent(new MovementIntent
                                {
                                    BotSlot = slot,
                                    BotName = controller.PlayerName,
                                    GameTick = gameTick,
                                    CurrentTime = currentTime,
                                    Source = MovementIntentSource.BombObjective,
                                    Kind = MovementCommandKind.HoldStop,
                                    Reason = "C4Carrier_EquippingC4",
                                    ExpiresAtTime = currentTime + 0.15f,
                                    IsStopping = true,
                                    IsHoldAuthorized = true,
                                    ExpectedMovement = false,
                                    WaitDurationSeconds = 0.25f,
                                    Buttons = 0UL
                                });
                                objectivePublished = true;
                                objectiveIsHolding = true;
                                break;

                            case C4ActivePlantAssistAction.HoldAndInjectAttack:
                                Arbitrator.PublishIntent(new MovementIntent
                                {
                                    BotSlot = slot,
                                    BotName = controller.PlayerName,
                                    GameTick = gameTick,
                                    CurrentTime = currentTime,
                                    Source = MovementIntentSource.BombObjective,
                                    Kind = MovementCommandKind.HoldStop,
                                    Reason = "C4Carrier_ActivePlantHold",
                                    ExpiresAtTime = currentTime + 0.20f,
                                    IsStopping = true,
                                    IsHoldAuthorized = true,
                                    ExpectedMovement = false,
                                    WaitDurationSeconds = 0.30f,
                                    Buttons = 1UL,
                                    ButtonsDurationMs = 250
                                });
                                objectivePublished = true;
                                objectiveIsHolding = true;
                                break;

                            default:
                                Arbitrator.PublishIntent(new MovementIntent
                                {
                                    BotSlot = slot,
                                    BotName = controller.PlayerName,
                                    GameTick = gameTick,
                                    CurrentTime = currentTime,
                                    Source = MovementIntentSource.BombObjective,
                                    Kind = MovementCommandKind.ReleaseHoldAndRepath,
                                    Reason = "C4Carrier_InBombZone_AuthorizedToPlant",
                                    ExpiresAtTime = currentTime + 0.10f,
                                    IsStopping = false
                                });
                                objectivePublished = true;
                                break;
                        }
                    }
                    else
                    {
                        state.C4AuthorizedInZoneSinceTime = 0f;
                        if (hasC4Equipped)
                        {
                            ForceSwitchToBestCombatWeapon(controller);
                        }
                    }
                }
                else if (c4Action is C4AdvanceAction.AdvanceToPlantSpot or C4AdvanceAction.SwitchToAlternateSpot)
                {
                    if (c4Action == C4AdvanceAction.SwitchToAlternateSpot && spotCount > 1)
                    {
                        state.C4ApproachSpotIndex = (state.C4ApproachSpotIndex + 1) % spotCount;
                        state.C4ApproachSwitchCount++;
                        state.C4ApproachAnchorX = curX;
                        state.C4ApproachAnchorY = curY;
                        state.C4ApproachAnchorTime = currentTime;
                    }

                    Vector plantCoord = spotCount > 0
                        ? new Vector(
                            siteSpots[Math.Clamp(state.C4ApproachSpotIndex, 0, spotCount - 1)].X,
                            siteSpots[Math.Clamp(state.C4ApproachSpotIndex, 0, spotCount - 1)].Y,
                            siteSpots[Math.Clamp(state.C4ApproachSpotIndex, 0, spotCount - 1)].Z)
                        : GetPlantZoneCoordinate(resolvedPlantSite);

                    if (TryClampPlantCoordIntoLiveBombTarget(targetSite, plantCoord.X, plantCoord.Y, plantCoord.Z, out float clX, out float clY, out float clZ))
                    {
                        plantCoord = new Vector(clX, clY, clZ);
                    }
                    else if (targetSite == "B" && MapProfileManager?.GetSpotById("b_site_default_plant_box") is { } innerB)
                    {
                        var zoneB = MapProfileManager.GetPlantZone("B");
                        bool outsideProfileZoneB = zoneB != null &&
                            (plantCoord.X < zoneB.BoundsMin.X || plantCoord.X > zoneB.BoundsMax.X ||
                             plantCoord.Y < zoneB.BoundsMin.Y || plantCoord.Y > zoneB.BoundsMax.Y);
                        if (spotCount == 0 || outsideProfileZoneB || (state.C4ApproachSpotIndex == 0 && plantCoord.X > -1900.0f))
                        {
                            plantCoord = new Vector(innerB.X, innerB.Y, innerB.Z);
                        }
                    }

                    state.TargetSpot = null;
                    state.IsHoldingSpot = false;
                    state.HasReachedDestination = false;
                    state.TargetX = plantCoord.X;
                    state.TargetY = plantCoord.Y;
                    state.TargetZ = plantCoord.Z;
                    state.Stance = EngagementStance.PASSIVE_HOLD;
                    state.Hurry = true;
                    state.Priority = BotOrderPriority.Absolute_PlantOrDefuse;

                    if (ShouldDeferBombTransitForActiveUnstuck(objectiveIsHolding, currentTime, state.UnstuckActiveUntil))
                    {
                        // TAC-04 (R04/R18): permite janela curta (0.40s) para Unstuck vencer no Arbitrator sem bloquear Hold/Plant/Defuse.
                        objectivePublished = false;
                    }
                    else
                    {
                        bool forcePostUnstuckRepath = state.PendingPostUnstuckRepath;
                        state.PendingPostUnstuckRepath = false;
                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.BombObjective,
                            Kind = MovementCommandKind.NavigateNavMesh,
                            Reason = c4Action == C4AdvanceAction.SwitchToAlternateSpot
                                ? $"C4Carrier_ReplanAltPlantSpot_{targetSite}"
                                : $"C4Carrier_AdvanceToSite_{targetSite}",
                            ExpiresAtTime = currentTime + 0.15f,
                            GoalX = plantCoord.X,
                            GoalY = plantCoord.Y,
                            GoalZ = plantCoord.Z,
                            ForceRepath = forcePostUnstuckRepath,
                            Hurry = true,
                            IsStopping = false,
                            IsHoldAuthorized = false,
                            ExpectedMovement = true
                        });
                        objectivePublished = true;
                    }
                }
            }
            else if (controller.Team == CsTeam.Terrorist &&
                     !_isBombPlanted &&
                     slot == _droppedBombRecoverySlot &&
                     _droppedBombCoord != null &&
                     !bot.IsEnemyVisible)
            {
                state.IsHoldingSpot = false;
                state.HoldDurationRemaining = 0f;
                state.HasReachedDestination = false;
                state.TargetSpot = null;
                state.TargetX = _droppedBombCoord.X;
                state.TargetY = _droppedBombCoord.Y;
                state.TargetZ = _droppedBombCoord.Z;
                state.Priority = BotOrderPriority.Absolute_PlantOrDefuse;
                state.Hurry = true;

                if (ShouldDeferBombTransitForActiveUnstuck(objectiveIsHolding, currentTime, state.UnstuckActiveUntil))
                {
                    objectivePublished = false;
                }
                else
                {
                    bool forcePostUnstuckRepath = state.PendingPostUnstuckRepath;
                    state.PendingPostUnstuckRepath = false;
                    Arbitrator.PublishIntent(new MovementIntent
                    {
                        BotSlot = slot,
                        BotName = controller.PlayerName,
                        GameTick = gameTick,
                        CurrentTime = currentTime,
                        Source = MovementIntentSource.BombObjective,
                        Kind = MovementCommandKind.NavigateNavMesh,
                        Reason = "C4Recovery_DroppedBomb",
                        ExpiresAtTime = currentTime + 0.15f,
                        GoalX = _droppedBombCoord.X,
                        GoalY = _droppedBombCoord.Y,
                        GoalZ = _droppedBombCoord.Z,
                        ForceRepath = forcePostUnstuckRepath,
                        Hurry = true,
                        IsStopping = false,
                        IsHoldAuthorized = false,
                        ExpectedMovement = true
                    });
                    objectivePublished = true;
                }
            }
            else if (controller.Team == CsTeam.CounterTerrorist)
            {
                if (_isTacticalSaveActive)
                {
                    state.IsDefuseLocked = false;
                    bool isDefusing = false;
                    try { isDefusing = pawn.IsDefusing; } catch { }
                    if (isDefusing) controller.ExecuteClientCommand("-use; slot1");

                    bool hasRecentDamageNow = HasRecentCombatDamageForSlot(slot, currentTime, 2.5f);
                    if (bot.IsEnemyVisible || hasRecentDamageNow)
                    {
                        // Item 5: Suspende CT_TacticalSave_Hold imediatamente para reagir/virar em direção ao atacante
                        bot.IsStopping = false;
                        bot.WaitTimer.Duration = 0f;
                        bot.WaitTimer.Timestamp = 0f;
                        state.HoldDurationRemaining = 0f;
                        state.IsHoldingSpot = false;

                        if (!bot.IsEnemyVisible &&
                            TryGetRecentCombatAttackerCoords(slot, currentTime, out float atkX, out float atkY, out float atkZ, 2.5f))
                        {
                            Arbitrator.PublishIntent(new MovementIntent
                            {
                                BotSlot = slot,
                                BotName = controller.PlayerName,
                                GameTick = gameTick,
                                CurrentTime = currentTime,
                                Source = MovementIntentSource.EmergencyFallback,
                                Kind = MovementCommandKind.ReleaseHoldAndRepath,
                                Reason = "CT_TacticalSave_CombatTurn",
                                ExpiresAtTime = currentTime + 0.25f,
                                GoalX = state.TargetX,
                                GoalY = state.TargetY,
                                GoalZ = state.TargetZ,
                                ForceRepath = true,
                                IsStopping = false,
                                LookX = atkX,
                                LookY = atkY,
                                LookZ = atkZ,
                                LookDuration = 0.6f,
                                LookTolerance = 6.0f,
                                ClearLookIfClose = false
                            });
                        }
                        else
                        {
                            bot.LookAtSpotDuration = 0f;
                            bot.LookAtSpotTimestamp = 0f;
                            bot.LookAtSpotClearIfClose = true;
                        }
                        // Não define objectivePublished = true para não congelar mira e permitir Bloco 3/combate nativo
                    }
                    else
                    {
                        float? saveLookX = null;
                        float? saveLookY = null;
                        float? saveLookZ = null;
                        if (!bot.IsEnemyVisible)
                        {
                            (float sX, float sY, float sZ) = ComputeTacticalSaveShelterLook(
                                curX, curY, curZ,
                                _bombPosition?.X, _bombPosition?.Y, _bombPosition?.Z);
                            saveLookX = sX;
                            saveLookY = sY;
                            saveLookZ = sZ;
                        }

                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.EmergencyFallback,
                            Kind = MovementCommandKind.HoldStop,
                            Reason = "CT_TacticalSave_Hold",
                            ExpiresAtTime = currentTime + 0.25f,
                            IsStopping = true,
                            IsHoldAuthorized = true,
                            ExpectedMovement = false,
                            WaitDurationSeconds = 0.8f,
                            LookX = saveLookX,
                            LookY = saveLookY,
                            LookZ = saveLookZ,
                            LookDuration = 1.0f,
                            LookTolerance = 5.0f
                        });
                        objectivePublished = true;
                        objectiveIsHolding = true;
                    }
                }
                else if (_isBombPlanted)
                {
                    bool isDefusing = false;
                    try { isDefusing = pawn.IsDefusing; } catch { }

                    float distToBombSq = float.MaxValue;
                    if (_bombPosition != null)
                    {
                        float bx = curX - _bombPosition.X;
                        float by = curY - _bombPosition.Y;
                        float bz = curZ - _bombPosition.Z;
                        distToBombSq = (bx * bx) + (by * by) + (bz * bz);
                    }

                    if (isDefusing || distToBombSq <= (220.0f * 220.0f))
                    {
                        var allPlayers = tickPlayers;
                        int aliveTrs = allPlayers.Count(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.Terrorist);
                        var ctBots = allPlayers.Where(p => p != null && p.IsValid && p.IsBot && p.Team == CsTeam.CounterTerrorist).ToList();
                        bool shouldInjectDefuse = true;

                        if (RetakeBrain != null && _bombPosition != null)
                        {
                            RetakeBrain.ReleaseOwnerIfDeadOrInvalid(s =>
                                ctBots.Any(b => b.Slot == s && b.IsValid && b.PawnIsAlive));

                            float bombTimeRemaining = GetBombTimeRemaining();
                            RetakeBrain.TryDeploySmokeOnC4(controller, _bombPosition, bombTimeRemaining, ctBots, _bombEntityId);
                            if (!CtRetakeAndDefuseBrain.HasDefuser(controller))
                            {
                                RetakeBrain.CheckAndEnforceSmartDefusePriority(controller, _bombPosition, ctBots, bombTimeRemaining);
                            }

                            bool candidateHasKit = CtRetakeAndDefuseBrain.HasDefuser(controller);
                            bool currentOwnerAlive = RetakeBrain.DefusingBotSlot != -1 &&
                                ctBots.Any(b => b.Slot == RetakeBrain.DefusingBotSlot && b.IsValid && b.PawnIsAlive);
                            bool canClaim = RetakeBrain.CanSlotClaimDefuse(controller.Slot, candidateHasKit, currentOwnerAlive);

                            // A06: Propriedade única do defuse (evita dois CTs disputando e resetando IN_USE em loop!)
                            if (canClaim && RetakeBrain.ShouldReevaluateForSlot(controller.Slot, candidateHasKit))
                            {
                                RetakeBrain.OnDefuseTapped(controller, _bombPosition, bombTimeRemaining, aliveTrs, alreadyDefusing: isDefusing);
                            }

                            // Segundo CT próximo da bomba enquanto o dono vivo desarma -> mantém cobertura sem disputar IN_USE!
                            if (!canClaim && currentOwnerAlive && RetakeBrain.DefusingBotSlot != controller.Slot &&
                                RetakeBrain.CurrentDefuseAction != DefuseAction.SaveInstead)
                            {
                                state.IsDefuseLocked = false;
                                Arbitrator.PublishIntent(new MovementIntent
                                {
                                    BotSlot = slot,
                                    BotName = controller.PlayerName,
                                    GameTick = gameTick,
                                    CurrentTime = currentTime,
                                    Source = MovementIntentSource.TacticalNavigation,
                                    Kind = MovementCommandKind.HoldStop,
                                    Reason = "CT_CoverActiveDefuser",
                                    ExpiresAtTime = currentTime + 0.25f,
                                    IsStopping = true,
                                    IsHoldAuthorized = true,
                                    ExpectedMovement = false,
                                    WaitDurationSeconds = 0.5f,
                                    Buttons = 0UL
                                });
                                objectivePublished = true;
                                objectiveIsHolding = true;
                                continue;
                            }

                            if (RetakeBrain.CurrentDefuseAction == DefuseAction.SaveInstead && RetakeBrain.IsSlotSaveInstead(controller.Slot))
                            {
                                state.IsDefuseLocked = false;
                                var saveSpot = SelectTacticalSaveEscapeSpot(
                                    curX, curY, curZ,
                                    _bombPosition?.X, _bombPosition?.Y, _bombPosition?.Z,
                                    MapProfileManager);
                                state.TargetSpot = saveSpot;
                                state.TargetX = saveSpot.X;
                                state.TargetY = saveSpot.Y;
                                state.TargetZ = saveSpot.Z;
                                state.Hurry = true;
                                Arbitrator.PublishIntent(new MovementIntent
                                {
                                    BotSlot = slot,
                                    BotName = controller.PlayerName,
                                    GameTick = gameTick,
                                    CurrentTime = currentTime,
                                    Source = MovementIntentSource.EmergencyFallback,
                                    Kind = MovementCommandKind.NavigateNavMesh,
                                    Reason = "SaveInsteadAbortDefuse",
                                    ExpiresAtTime = currentTime + 0.35f,
                                    GoalX = saveSpot.X,
                                    GoalY = saveSpot.Y,
                                    GoalZ = saveSpot.Z,
                                    Hurry = true,
                                    IsStopping = false,
                                    Buttons = 0UL
                                });
                                objectivePublished = true;
                                continue;
                            }

                            shouldInjectDefuse = RetakeBrain.ShouldInjectDefuseInput(controller);
                        }

                        var bombX = _bombPosition?.X ?? curX;
                        var bombY = _bombPosition?.Y ?? curY;
                        var bombZ = _bombPosition?.Z ?? curZ;
                        var defuseCmd = EvaluateDefuseObjectiveCommand(
                            curX, curY, curZ,
                            bombX, bombY, bombZ,
                            state.IsDefuseLocked,
                            isDefusing,
                            shouldInjectDefuse);

                        state.IsDefuseLocked = defuseCmd.ShouldLockDefuse;
                        if (defuseCmd.ShouldLockDefuse)
                        {
                            state.HasReachedDestination = true;
                            state.IsHoldingSpot = true;
                        }

                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.BombObjective,
                            Kind = defuseCmd.Kind,
                            Reason = defuseCmd.Reason,
                            ExpiresAtTime = currentTime + 0.25f,
                            GoalX = bombX,
                            GoalY = bombY,
                            GoalZ = bombZ,
                            IsStopping = defuseCmd.IsStopping,
                            IsHoldAuthorized = defuseCmd.ShouldLockDefuse,
                            ExpectedMovement = !defuseCmd.ShouldLockDefuse,
                            UseUsercmdVelocity = defuseCmd.UseUsercmdVelocity,
                            WaitDurationSeconds = 0f,
                            Hurry = !defuseCmd.ShouldLockDefuse,
                            LookX = null,
                            LookY = null,
                            LookZ = null,
                            LookDuration = 0f,
                            LookTolerance = 5.0f,
                            ClearLookIfClose = defuseCmd.ClearLookIfClose,
                            Buttons = defuseCmd.Buttons,
                            ButtonsDurationMs = defuseCmd.ButtonsDurationMs
                        });
                        objectivePublished = true;
                        objectiveIsHolding = defuseCmd.ShouldLockDefuse;

                        string defStatus = isDefusing
                            ? "DEFUSE_PROGRESSING"
                            : (defuseCmd.ShouldLockDefuse ? "DEFUSE_REQUESTED" : "DEFUSE_APPROACH");
                        int lastTrTick = _lastDefuseTraceTickBySlot.TryGetValue(slot, out int ltt) ? ltt : -999;
                        string lastTrStatus = _lastDefuseTraceStatusBySlot.TryGetValue(slot, out string? lts) ? (lts ?? "") : "";
                        if (defStatus != lastTrStatus || (gameTick - lastTrTick) >= 16)
                        {
                            _lastDefuseTraceTickBySlot[slot] = gameTick;
                            _lastDefuseTraceStatusBySlot[slot] = defStatus;
                            RecordDefuseTraceEvent(defStatus, controller, $"cmd={defuseCmd.Reason}|lock={defuseCmd.ShouldLockDefuse}|btn={defuseCmd.Buttons}|inj={shouldInjectDefuse}");
                        }
                    }
                    else
                    {
                        state.IsDefuseLocked = false;
                        // Frente 3: durante aproximação de retake (320..950u), permite HE/Flash contextual legítima fora de combate.
                        if (RetakeBrain != null && _bombPosition != null &&
                            !bot.IsEnemyVisible && !UtilityTaskCoordinator.IsSlotActive(slot) &&
                            distToBombSq >= (320.0f * 320.0f) && distToBombSq <= (950.0f * 950.0f))
                        {
                            var ctBotsRetake = tickPlayers
                                .Where(p => p != null && p.IsValid && p.IsBot && p.Team == CsTeam.CounterTerrorist)
                                .ToList();
                            RetakeBrain.TryDeployRetakeHeOrFlash(
                                controller, _bombPosition, GetBombTimeRemaining(), ctBotsRetake, PerceptionService, currentTime);
                        }
                    }
                }
                else
                {
                    state.IsDefuseLocked = false;
                }
            }

            // =========================================================================
            // 2. DETECTOR DE STUCK 2D CONTÍNUO (Bug 3: NUNCA é silenciado pelo MicroMove/ONNX!)
            // =========================================================================
            float dxTarget = state.TargetX - curX;
            float dyTarget = state.TargetY - curY;
            float dzTarget = state.TargetZ - curZ;
            float dist2DToTarget = MathF.Sqrt(dxTarget * dxTarget + dyTarget * dyTarget);
            float distSq3D = (dxTarget * dxTarget) + (dyTarget * dyTarget) + (dzTarget * dzTarget);

            // Se TradeSpacing sugeriu um offset lateral no NavMesh, aplica ao destino tático do bot (nunca sobrepor tarefa ativa de utilitária)
            bool isCanarySlot = IsOpeningCanaryActiveSlot?.Invoke(slot) == true;
            if (UtilityTaskCoordinator.IsSlotBrakingOrThrowing(slot))
            {
                continue;
            }
            bool isUtilityTaskSlot = UtilityTaskCoordinator.GetSlotStage(slot) == CsBotManager.Utility.UtilityTaskStage.NavigatingToStandSpot;
            var microTraj = MicroMoveEngine?.GetTrajectory(slot);
            if (!isCanarySlot && !isUtilityTaskSlot && _plugin?.IsSpotTestActive != true && microTraj != null &&
                microTraj.IsOverrideActive && microTraj.SuggestedGoalOverride != null &&
                state.TargetSpot == null && microTraj.IntentPriority != MovementIntentSource.TradeSpacing)
            {
                state.TargetX = microTraj.SuggestedGoalOverride.X;
                state.TargetY = microTraj.SuggestedGoalOverride.Y;
                state.TargetZ = microTraj.SuggestedGoalOverride.Z;
            }

            bool inRecentCombat = bot.IsEnemyVisible || (currentTime - state.LastEnemyVisibleTime < 2.0f);
            bool isIntendingToMove = !isCanarySlot && !inRecentCombat && !state.IsHoldingSpot && state.HoldDurationRemaining <= 0f && dist2DToTarget > 85.0f;
            if (isIntendingToMove)
            {
                if (state.LastCheckTime <= 0f)
                {
                    state.LastCheckX = curX;
                    state.LastCheckY = curY;
                    state.LastCheckDistToTarget2D = dist2DToTarget;
                    state.LastCheckTime = currentTime;
                }
                else
                {
                    float elapsedCheck = currentTime - state.LastCheckTime;
                    float proactiveStuckWindow = MathF.Min(3.0f, Config.StuckTimeWindowSeconds * 0.5f);
                    if (elapsedCheck >= proactiveStuckWindow)
                    {
                        var stuckEval = EvaluateStuck2DWindow(
                            curX: curX,
                            curY: curY,
                            targetX: state.TargetX,
                            targetY: state.TargetY,
                            checkStartX: state.LastCheckX,
                            checkStartY: state.LastCheckY,
                            checkStartDistToTarget2D: state.LastCheckDistToTarget2D,
                            elapsedSeconds: elapsedCheck,
                            previousStuckCount: state.StuckCount,
                            config: Config,
                            windowOverrideSeconds: proactiveStuckWindow);

                        state.LastCheckX = curX;
                        state.LastCheckY = curY;
                        state.LastCheckDistToTarget2D = dist2DToTarget;
                        state.LastCheckTime = currentTime;
                        state.StuckCount = stuckEval.NewStuckStage;

                        if (stuckEval.IsStuck2D)
                        {
                            // Cancela imediatamente qualquer override do MicroMove/ONNX que esteja prendendo o bot
                            if (microTraj != null)
                            {
                                microTraj.IsOverrideActive = false;
                            }

                            string oldSpotId = state.TargetSpot?.Id ?? $"({state.TargetX:F0},{state.TargetY:F0})";
                            string newSpotId = oldSpotId;

                            if (_plugin?.IsSpotTestActive != true && stuckEval.ShouldBlacklistCurrentWaypoint && state.TargetSpot != null)
                            {
                                BlacklistWaypoint(slot, state.TargetSpot.Id, currentTime);
                                TacticalSpot? replacementSpot = null;
                                UtilitySpotValidationOutcome? repOutcome = null;
                                if (MapProfileManager != null)
                                {
                                    var occupied = _botStates.Where(kv => kv.Key != slot && kv.Value.TargetSpot != null).Select(kv => kv.Value.TargetSpot!.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
                                    var bl = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { state.TargetSpot.Id };
                                    var valCtx = SpotTelemetryTracker != null
                                        ? SpotTelemetryTracker.BuildValidationContext(controller, pawn.AbsOrigin, occupied, bl)
                                        : new UtilitySpotValidationContext { RequestedSide = controller.Team == CsTeam.Terrorist ? "TR" : "CT", OccupiedSpotIds = occupied, BlacklistedSpotIds = bl };
                                    var requestedForRep = SelectSafeStuckReplacementSpot(
                                        currentSpot: state.TargetSpot,
                                        side: controller.Team == CsTeam.Terrorist ? "TR" : "CT",
                                        isBombCarrier: controller.Team == CsTeam.Terrorist && HasC4(controller),
                                        isBombPlanted: _isBombPlanted,
                                        curX: curX,
                                        curY: curY,
                                        allSpots: MapProfileManager.CurrentProfile.Spots,
                                        resolveSpotById: MapProfileManager.GetSpotById,
                                        isBlacklisted: id => IsWaypointBlacklisted(slot, id, currentTime),
                                        occupiedSpotIds: occupied);
                                    if (requestedForRep != null)
                                    {
                                        repOutcome = UtilitySpotAssignmentValidator.ValidateAndResolve(requestedForRep, valCtx, MapProfileManager.CurrentProfile.Spots);
                                        if (repOutcome.ApprovedSpot != null && !IsWaypointBlacklisted(slot, repOutcome.ApprovedSpot.Id, currentTime))
                                        {
                                            replacementSpot = repOutcome.ApprovedSpot;
                                        }
                                    }
                                }

                                if (replacementSpot != null)
                                {
                                    state.TargetSpot = replacementSpot;
                                    state.TargetX = replacementSpot.X;
                                    state.TargetY = replacementSpot.Y;
                                    state.TargetZ = replacementSpot.Z;
                                    newSpotId = replacementSpot.Id;
                                    if (SpotTelemetryTracker != null && pawn.AbsOrigin != null)
                                    {
                                        SpotTelemetryTracker.OnSpotReplaced(slot, controller, replacementSpot, pawn.AbsOrigin, gameTick, currentTime, "Stuck2DBlacklist", repOutcome);
                                    }
                                }
                            }

                            // V02: Classifica causa real antes de aplicar salto/unstuck
                            float nearestAllyAhead = 9999f;
                            bool allyAheadSameCorridor = false;
                            if (dist2DToTarget > 1f)
                            {
                                float dirX = dxTarget / dist2DToTarget;
                                float dirY = dyTarget / dist2DToTarget;
                                foreach (var other in Utilities.GetPlayers())
                                {
                                    if (other == null || !other.IsValid || !other.PawnIsAlive || other.Slot == slot || other.Team != controller.Team) continue;
                                    var oo = other.PlayerPawn.Value?.AbsOrigin;
                                    if (oo == null) continue;
                                    float ox = oo.X - curX;
                                    float oy = oo.Y - curY;
                                    float proj = ox * dirX + oy * dirY;
                                    if (proj <= 0f) continue;
                                    float d2 = MathF.Sqrt(ox * ox + oy * oy);
                                    if (d2 < nearestAllyAhead)
                                    {
                                        nearestAllyAhead = d2;
                                        allyAheadSameCorridor = proj > 0.65f * d2;
                                    }
                                }
                            }
                            bool hasFreshAppliedMove = Arbitrator.TryGetLastAppliedDecision(slot, out var lastApp) &&
                                (currentTime - lastApp.AppliedTime) <= 0.60f &&
                                lastApp.ExpectedMovement && !lastApp.IsStopping;
                            var (congCause, congAction) = MicroMoveEngine.ClassifyCongestionEpisode(
                                isLegitimateHoldOrObjective: state.IsHoldingSpot || objectiveIsHolding,
                                hasFreshWinningMoveIntent: hasFreshAppliedMove,
                                hasPathRemaining: dist2DToTarget > 45f,
                                displacement2D: stuckEval.Displacement2D,
                                nearestAllyDistAheadUnits: nearestAllyAhead,
                                allyAheadAlreadyInCorridor: allyAheadSameCorridor);

                            if (congCause == MicroMoveEngine.CongestionCause.NoWinningIntent ||
                                congCause == MicroMoveEngine.CongestionCause.LegitimateHold)
                            {
                                // V02: Não declara bloqueio geométrico nem salta quando não há vencedor de movimento ou é hold!
                                continue;
                            }

                            float strafeSpeed = (state.StuckCount % 2 == 0) ? 220f : -220f;
                            state.UnstuckCooldownUntil = currentTime + 1.15f;
                            state.UnstuckActiveUntil = currentTime + 0.40f;
                            state.PendingPostUnstuckRepath = true;
                            if (congCause == MicroMoveEngine.CongestionCause.BuddyBlock &&
                                (hasC4Now || slot == _droppedBombRecoverySlot) &&
                                dist2DToTarget > 1f)
                            {
                                float cDirX = dxTarget / dist2DToTarget;
                                float cDirY = dyTarget / dist2DToTarget;
                                foreach (var otherAlly in tickPlayers)
                                {
                                    if (otherAlly == null || !otherAlly.IsValid || !otherAlly.IsBot || !otherAlly.PawnIsAlive || otherAlly.Slot == slot || otherAlly.Team != controller.Team) continue;
                                    var ao = otherAlly.PlayerPawn.Value?.AbsOrigin;
                                    if (ao == null) continue;
                                    float ax = ao.X - curX, ay = ao.Y - curY;
                                    float ad = MathF.Sqrt(ax * ax + ay * ay);
                                    if (ad <= 80.0f && (ax * cDirX + ay * cDirY) > 0f && _botStates.TryGetValue(otherAlly.Slot, out var aState))
                                    {
                                        if (!(otherAlly.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false))
                                        {
                                            aState.IsHoldingSpot = false;
                                            aState.HoldDurationRemaining = 0f;
                                            aState.HasReachedDestination = false;
                                        }
                                    }
                                }
                            }
                            // Frente 2: nunca usa deltaZ global do objetivo distante (ex.: a_tetris_top_control +114u) para autorizar pulo contra parede plana!
                            float localStepDz = dist2DToTarget <= 180f ? dzTarget : 0f;
                            bool hasEscPoint = false;
                            float escX = 0f, escY = 0f;
                            if (NavMeshGraph.Default != null)
                            {
                                if (NavMeshGraph.Default.TryGetWalkableSteerTargetAlongPath(
                                        curX, curY, curZ, state.TargetX, state.TargetY, state.TargetZ,
                                        out _, out _, out float navSteerZ))
                                {
                                    localStepDz = navSteerZ - curZ;
                                }
                                if (congCause == MicroMoveEngine.CongestionCause.WorldBlock)
                                {
                                    hasEscPoint = NavMeshGraph.Default.TryGetWidestWalkableEscapePoint(
                                        curX, curY, curZ, state.TargetX, state.TargetY,
                                        out escX, out escY, out _);
                                }
                            }
                            bool inCrouchArea = NavMeshGraph.Default?.IsPointInCrouchNavArea(curX, curY, curZ) == true;
                            bool allowUnstuckJump = !inCrouchArea &&
                                congCause != MicroMoveEngine.CongestionCause.BuddyBlock &&
                                ShouldAllowUnstuckJump(
                                    localStepDz,
                                    bot.IsEnemyVisible,
                                    stuckEval.NewStuckStage,
                                    currentTime - state.LastUnstuckJumpTime);
                            if (allowUnstuckJump)
                            {
                                state.LastUnstuckJumpTime = currentTime;
                            }
                            if (state.TargetSpot == null && stuckEval.NewStuckStage >= 3 && state.Priority < BotOrderPriority.Critical_SaveOrPivot)
                            {
                                // Alvo raw sem TacticalSpot está inalcançável após múltiplas recuperações: limpa para reavaliação tática
                                state.IsHoldingSpot = false;
                                state.HasReachedDestination = true;
                                state.LastCheckTime = 0f;
                                state.StuckCount = 0;
                                continue;
                            }
                            ulong unstuckButtons = allowUnstuckJump ? (IN_JUMP | IN_FORWARD) : IN_FORWARD;
                            float fwdUnstuck = congCause == MicroMoveEngine.CongestionCause.BuddyBlock ? 40f : 140f;
                            float sideUnstuck = strafeSpeed;
                            if (hasEscPoint)
                            {
                                NativeCcsBotLocomotionBridge.ComputeBodyRelativeMoves(
                                    escX, escY, curX, curY, pawn.EyeAngles?.Y ?? 0f, 210f,
                                    out fwdUnstuck, out sideUnstuck);
                            }
                            if (SpotTelemetryTracker != null && pawn.AbsOrigin != null)
                            {
                                SpotTelemetryTracker.OnSpotRecovery(slot, controller, pawn.AbsOrigin, gameTick, currentTime);
                            }

                            TelemetryLogger?.LogEvent(
                                "UNSTUCK - 2D RECOVERY",
                                $"**{controller.PlayerName}** (`slot={slot}`) detectado em **Stuck 2D** após `{stuckEval.ElapsedWindowSeconds:F1}s` (`cause={congCause}/{congAction}`, `deslocamento_2d={stuckEval.Displacement2D:F1}u < {Config.StuckMinDisplacement2D:F0}u`, `progresso_alvo={stuckEval.TargetProgress2D:F1}u`, `jump={allowUnstuckJump}`, `localDz={localStepDz:F1}u`, `esc={hasEscPoint}`, `crouchArea={inCrouchArea}`) em `({curX:F0}, {curY:F0}, {curZ:F0})` | Estágio=`{stuckEval.NewStuckStage}` (`{stuckEval.ActionRecommended}`) | Waypoint: `{oldSpotId}` -> `{newSpotId}`.");

                            Arbitrator.PublishIntent(new MovementIntent
                            {
                                BotSlot = slot,
                                BotName = controller.PlayerName,
                                GameTick = gameTick,
                                CurrentTime = currentTime,
                                Source = MovementIntentSource.Unstuck,
                                Kind = MovementCommandKind.UsercmdVector,
                                Reason = $"{congCause}:{congAction}",
                                ExpiresAtTime = currentTime + 0.40f,
                                UseUsercmdVelocity = true,
                                ForwardMove = fwdUnstuck,
                                SideMove = sideUnstuck,
                                Buttons = unstuckButtons,
                                ButtonsDurationMs = allowUnstuckJump ? 120 : 200,
                                GoalX = state.TargetX,
                                GoalY = state.TargetY,
                                GoalZ = state.TargetZ,
                                ForceRepath = true,
                                Hurry = true,
                                IsStopping = false
                            });
                        }
                    }
                }
            }
            else
            {
                state.LastCheckTime = 0f;
            }

            if (objectivePublished)
            {
                continue;
            }

            // =========================================================================
            // 3. HOLD EXPLICITO COM TETO DE DURAÇÃO (quebrado imediatamente se houver inimigo ou bomba plantada para CT)
            // =========================================================================
            // Se ha ameaca imediata/lateral legítima, combate visivel ou dano recente, nao forcar transito cego: virar e duelar!
            WorldAimPoint? immediateAimPoint = null;
            CCSPlayerController? immediateThreatPlayer = null;
            bool yieldToNativeCombat = false;
            long _tPerc = (_prof != null && !isCanarySlot && !isUtilityTaskSlot) ? _prof.BeginSpan() : 0L;
            bool immediateThreatNow = !isCanarySlot && !isUtilityTaskSlot && CombatThreatDetector.FindImmediateThreat(
                controller,
                PerceptionService,
                MapProfileManager,
                currentTime,
                gameTick,
                out immediateThreatPlayer,
                out immediateAimPoint,
                out yieldToNativeCombat,
                preFetchedPlayers: tickPlayers);
            if (_prof != null && !isCanarySlot && !isUtilityTaskSlot)
                _prof.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.PerceptionAndIntelService, _tPerc);
            bool recentCombatDamage = !isCanarySlot && HasRecentCombatDamageForSlot(slot, currentTime, 2.5f);
            bool isVisualCombatThreat = ShouldInterruptTransitForThreat(
                bot.IsEnemyVisible,
                yieldToNativeCombat,
                immediateThreatPlayer != null,
                recentCombatDamage);
            bool isAudioOnlyInvestigation = immediateThreatNow && !isVisualCombatThreat;
            if (isVisualCombatThreat)
            {
                state.LastEnemyVisibleTime = currentTime;
                bot.SafeTime = 0.0f;
                if (state.HoldDurationRemaining > 0f)
                {
                    state.HoldDurationRemaining = 0f;
                }
                if (bot.IsEnemyVisible)
                {
                    Arbitrator.ClearAntiFlashLookOverride(slot, "ENEMY_VISIBLE", "StageB_CombatThreat");
                    bot.LookAtSpotDuration = 0f;
                    bot.LookAtSpotTimestamp = 0f;
                    bot.LookAtSpotClearIfClose = true;
                }
            }
            if (_isBombPlanted && controller.Team == CsTeam.CounterTerrorist && state.HoldDurationRemaining > 0f)
            {
                state.HoldDurationRemaining = 0f;
                state.IsHoldingSpot = false;
            }

            if (isUtilityTaskSlot && state.HoldDurationRemaining > 0f)
            {
                state.HoldDurationRemaining = 0f;
                state.IsHoldingSpot = false;
            }

            if (state.HoldDurationRemaining > 0f)
            {
                state.HoldDurationRemaining = Math.Max(0f, state.HoldDurationRemaining - dt);
                bool recentDmgTimed = _lastHurtTime.TryGetValue(slot, out float lhtTimed) && (currentTime - lhtTimed) <= 2.5f;
                bool allowHoldWatchLook = !bot.IsEnemyVisible && !recentDmgTimed &&
                    state.LookX.HasValue && state.LookY.HasValue && state.LookZ.HasValue;
                Arbitrator.PublishIntent(new MovementIntent
                {
                    BotSlot = slot,
                    BotName = controller.PlayerName,
                    GameTick = gameTick,
                    CurrentTime = currentTime,
                    Source = state.Priority >= BotOrderPriority.High_CombatFallback
                        ? MovementIntentSource.EmergencyFallback
                        : MovementIntentSource.TacticalNavigation,
                    Kind = MovementCommandKind.HoldStop,
                    Reason = $"TimedHold({state.HoldDurationRemaining:F1}s)",
                    ExpiresAtTime = currentTime + 0.10f,
                    IsStopping = true,
                    IsHoldAuthorized = true,
                    ExpectedMovement = false,
                    WaitDurationSeconds = state.HoldDurationRemaining,
                    Buttons = state.ForceCrouch ? IN_DUCK : 0UL,
                    ButtonsDurationMs = 200,
                    LookX = allowHoldWatchLook ? state.LookX : null,
                    LookY = allowHoldWatchLook ? state.LookY : null,
                    LookZ = allowHoldWatchLook ? state.LookZ : null,
                    LookDuration = allowHoldWatchLook ? 0.5f : 0f
                });
                continue;
            }

            // =========================================================================
            // 4. URGÊNCIA CRÍTICA DE FIM DE ROUND (<= 45s TR / RETAKE CT)
            // =========================================================================
            if (_plugin?.IsSpotTestActive != true && controller.Team == CsTeam.Terrorist && RoundTimeRemaining <= 45.0f && !_isBombPlanted)
            {
                if (state.TargetSpot != null && SpotTelemetryTracker != null && pawn.AbsOrigin != null)
                {
                    SpotTelemetryTracker.OnSpotAbandoned(slot, controller, pawn.AbsOrigin, gameTick, currentTime, "TimePressureFallback");
                }
                state.IsHoldingSpot = false;
                state.HasReachedDestination = false;
                state.HoldingSinceTime = 0f;

                Vector? targetSitePos = null;
                var allPls = Utilities.GetPlayers();
                var c4Holder = allPls.FirstOrDefault(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.Terrorist && HasC4(p));
                if (c4Holder != null && c4Holder.Slot != controller.Slot && c4Holder.PlayerPawn.Value?.AbsOrigin != null)
                {
                    float distToCarrier = pawn.AbsOrigin != null ? (c4Holder.PlayerPawn.Value.AbsOrigin - pawn.AbsOrigin).Length() : 999f;
                    if (distToCarrier <= 180.0f)
                    {
                        // TAC-04 (R04): aliado próximo ao portador não deve congelar em SpotHold bloqueando o corredor;
                        // avança/escolta diretamente até o bombsite alvo para abrir passagem.
                        var resolvedEscortSite = ResolveTeamTargetSite(controller.Team);
                        targetSitePos = resolvedEscortSite is CsBotManager.Domain.ResolvedSite.A or CsBotManager.Domain.ResolvedSite.B
                            ? GetPlantZoneCoordinate(resolvedEscortSite)
                            : c4Holder.PlayerPawn.Value.AbsOrigin;
                    }
                    else
                    {
                        targetSitePos = c4Holder.PlayerPawn.Value.AbsOrigin;
                    }
                }
                else
                {
                    var resolvedSite = ResolveTeamTargetSite(controller.Team);
                    targetSitePos = resolvedSite is CsBotManager.Domain.ResolvedSite.A or CsBotManager.Domain.ResolvedSite.B
                        ? GetPlantZoneCoordinate(resolvedSite)
                        : null;
                }

                if (targetSitePos != null && pawn.AbsOrigin != null && (targetSitePos - pawn.AbsOrigin).Length() > 150f)
                {
                    state.TargetSpot = null;
                    state.TargetX = targetSitePos.X;
                    state.TargetY = targetSitePos.Y;
                    state.TargetZ = targetSitePos.Z;
                    state.Stance = EngagementStance.PASSIVE_HOLD;
                    state.Hurry = true;
                    state.Priority = BotOrderPriority.Critical_SaveOrPivot;
                }
            }

            if (controller.Team == CsTeam.CounterTerrorist && _isBombPlanted && !_isTacticalSaveActive)
            {
                Vector? bombPos = _bombPosition;
                if (bombPos == null)
                {
                    var pC4 = GetPlantedC4ForCurrentTick();
                    if (pC4 != null && pC4.IsValid && pC4.AbsOrigin != null) bombPos = pC4.AbsOrigin;
                }

                if (bombPos != null && pawn.AbsOrigin != null && (bombPos - pawn.AbsOrigin).Length() > 350.0f)
                {
                    state.IsHoldingSpot = false;
                    state.HasReachedDestination = false;
                    state.HoldingSinceTime = 0f;
                    state.TargetX = bombPos.X;
                    state.TargetY = bombPos.Y;
                    state.TargetZ = bombPos.Z;
                    state.Hurry = true;
                    state.Priority = BotOrderPriority.Critical_SaveOrPivot;
                }
            }

            // Expiração rigorosa de IsHoldingSpot APENAS para Terroristas (CTs mantêm o ângulo no spot até rotação/retake!)
            if (_plugin?.IsSpotTestActive != true && state.IsHoldingSpot && controller.Team == CsTeam.Terrorist && !_isBombPlanted)
            {
                float holdDuration = currentTime - state.HoldingSinceTime;
                float maxHoldTime = (!bot.IsEnemyVisible || state.Stance == EngagementStance.AGGRESSIVE_POKE)
                    ? Config.StandStillMaxDefensiveSeconds
                    : 12.0f;

                if (state.HoldingSinceTime > 0f && holdDuration >= maxHoldTime)
                {
                    if (SpotTelemetryTracker != null && pawn.AbsOrigin != null)
                    {
                        SpotTelemetryTracker.OnSpotHoldEnded(slot, controller, pawn.AbsOrigin, gameTick, currentTime, "TrHoldTimeout");
                    }
                    state.IsHoldingSpot = false;
                    state.HasReachedDestination = false;
                    state.HoldingSinceTime = 0f;

                    var resolvedGoalSite = ResolveTeamTargetSite(controller.Team);
                    Vector nextTarget = resolvedGoalSite is CsBotManager.Domain.ResolvedSite.A or CsBotManager.Domain.ResolvedSite.B
                        ? GetPlantZoneCoordinate(resolvedGoalSite)
                        : new Vector(state.TargetX, state.TargetY, state.TargetZ);
                    state.TargetX = nextTarget.X;
                    state.TargetY = nextTarget.Y;
                    state.TargetZ = nextTarget.Z;
                    state.Hurry = true;
                }
            }

            // V3-M3: Recuo pós-disparo de sniper ligado a tiro confirmado na vida atual (funciona mesmo se o alvo já sumiu!)
            {
                string activeWpForSniper = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                bool sniperCriticalLocked = isCanarySlot || isUtilityTaskSlot || objectivePublished || state.IsDefuseLocked
                    || state.Priority >= BotOrderPriority.Critical_SaveOrPivot
                    || HasC4(controller)
                    || IsV4ControlledSlot?.Invoke(slot) == true
                    || IsCtV4ControlledSlot?.Invoke(slot) == true;
                TacticalSpot? sniperCoverSpot = !string.IsNullOrEmpty(state.TargetSpot?.FallbackSpotId)
                    ? MapProfileManager?.GetSpotById(state.TargetSpot.FallbackSpotId)
                    : null;
                bool hasValidSniperCover = sniperCoverSpot != null
                    && !string.Equals(sniperCoverSpot.Id, state.TargetSpot?.Id, StringComparison.OrdinalIgnoreCase);

                var sniperEval = ProDuelController.EvaluatePendingSniperRetreat(
                    slot, activeWpForSniper, hasValidSniperCover, sniperCriticalLocked, currentTime);
                if (sniperEval.ShouldRetreat && sniperCoverSpot != null)
                {
                    ProDuelController.ConsumePendingSniperRetreat(slot, currentTime, curX, curY);
                    NavigateToSpot(controller, sniperCoverSpot, hurry: true, EngagementStance.PASSIVE_HOLD, priority: BotOrderPriority.High_CombatFallback);
                    Arbitrator.PublishIntent(new MovementIntent
                    {
                        BotSlot = slot,
                        BotName = controller.PlayerName,
                        GameTick = gameTick,
                        CurrentTime = currentTime,
                        Source = MovementIntentSource.EmergencyFallback,
                        Kind = MovementCommandKind.NavigateNavMesh,
                        Reason = $"SniperPostShotCoverRetreat({sniperCoverSpot.Id})",
                        ExpiresAtTime = currentTime + 0.15f,
                        GoalX = sniperCoverSpot.X,
                        GoalY = sniperCoverSpot.Y,
                        GoalZ = sniperCoverSpot.Z,
                        ForceRepath = true,
                        Hurry = true,
                        IsStopping = false
                    });
                }
                else
                {
                    ProDuelController.RecordSniperRetreatLosObservation(slot, bot.IsEnemyVisible, curX, curY, currentTime);
                }
            }

            // =========================================================================
            // 5. INTENÇÃO DE NAVEGAÇÃO TÁTICA (EM TRÂNSITO vs. NO SPOT)
            // =========================================================================
            // Se ha ameaca imediata/lateral, combate ativo ou dano recente, nao forcar transito cego: virar e duelar!
            if (!isCanarySlot && isVisualCombatThreat && state.Priority < BotOrderPriority.Absolute_PlantOrDefuse)
            {
                bot.SafeTime = 0.0f;
                if (bot.IsEnemyVisible)
                {
                    if (state.EnemyFirstSeenTime <= 0f)
                    {
                        state.EnemyFirstSeenTime = currentTime;
                    }
                }
                else
                {
                    state.EnemyFirstSeenTime = 0f;
                    state.CounterStrafeHoldUntilTime = 0f;
                    state.CounterStrafeWindowStartTime = 0f;
                }
                bool isCounterStrafeHoldActive = IsCounterStrafeHoldWindowActive(
                    bot.IsEnemyVisible,
                    state.CounterStrafeHoldUntilTime,
                    state.CounterStrafeWindowStartTime,
                    state.LastFirearmShotTime,
                    currentTime);
                bool freshFirstShotHoldWindow = bot.IsEnemyVisible
                    && state.EnemyFirstSeenTime > 0f
                    && (currentTime - state.EnemyFirstSeenTime) <= 0.35f
                    && state.LastFirearmShotTime < state.EnemyFirstSeenTime;
                if (!isCounterStrafeHoldActive && !freshFirstShotHoldWindow)
                {
                    bot.IsStopping = false;
                }

                // Item 06: Instrumentação de duelo e frenagem por perfil de arma (sem alterar aiming nativo nem treinar rede neural)
                if (immediateThreatPlayer != null && immediateAimPoint.HasValue && pawn.AbsOrigin != null && pawn.EyeAngles != null)
                {
                    bool observerDucked = (pawn.Flags & 2u) != 0u;
                    var eyePos = new GroundOrigin(curX, curY, curZ).ToEyePosition(observerDucked);
                    float speed2D = pawn.AbsVelocity != null
                        ? MathF.Sqrt(pawn.AbsVelocity.X * pawn.AbsVelocity.X + pawn.AbsVelocity.Y * pawn.AbsVelocity.Y)
                        : 0f;
                    string wpName = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                    bool isControlledTeam = IsTeamControlledByCsBot?.Invoke(controller.Team) ?? true;
                    float? enemyFloorZ = null;
                    bool? enemyDucked = null;
                    try
                    {
                        var ePawn = immediateThreatPlayer.PlayerPawn.Value;
                        if (ePawn != null && ePawn.IsValid && ePawn.AbsOrigin != null)
                        {
                            enemyFloorZ = ePawn.AbsOrigin.Z;
                            enemyDucked = (ePawn.Flags & 2u) != 0u;
                        }
                    }
                    catch { }
                    ProDuelController.RecordVisualEncounterTick(
                        slot, controller.PlayerName, immediateThreatPlayer.Slot, wpName,
                        pawn.EyeAngles.X, pawn.EyeAngles.Y,
                        eyePos.X, eyePos.Y, eyePos.Z,
                        immediateAimPoint.Value.X, immediateAimPoint.Value.Y, immediateAimPoint.Value.Z,
                        speed2D, currentTime, api,
                        botControlledByCsBot: isControlledTeam,
                        tick: gameTick,
                        stance: observerDucked ? "Crouching" : "Standing",
                        actorPopulation: isControlledTeam ? CombatActorPopulation.ControlledBot : CombatActorPopulation.NativeBot,
                        enemyFloorZ: enemyFloorZ,
                        enemyDucked: enemyDucked);
                }

                // Counter-strafe desacoplado de immediateThreatPlayer != null para cobrir também YieldToNativeCombat.
                if (bot.IsEnemyVisible && pawn.AbsOrigin != null && pawn.EyeAngles != null)
                {
                    bool observerDucked = (pawn.Flags & 2u) != 0u;
                    var eyePos = new GroundOrigin(curX, curY, curZ).ToEyePosition(observerDucked);
                    float speed2D = pawn.AbsVelocity != null
                        ? MathF.Sqrt(pawn.AbsVelocity.X * pawn.AbsVelocity.X + pawn.AbsVelocity.Y * pawn.AbsVelocity.Y)
                        : 0f;
                    string wpName = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                    float threatDist2D = immediateAimPoint.HasValue
                        ? MathF.Sqrt(
                            (immediateAimPoint.Value.X - eyePos.X) * (immediateAimPoint.Value.X - eyePos.X) +
                            (immediateAimPoint.Value.Y - eyePos.Y) * (immediateAimPoint.Value.Y - eyePos.Y))
                        : 900.0f;
                    var wpProfile = ProDuelAndPreAimController.ClassifyWeaponProfile(wpName, threatDist2D);
                    bool holdForFirstShot = ShouldHoldStableBeforeFirstShot(
                        bot.IsEnemyVisible,
                        wpProfile.AllowCloseRunAndGun,
                        speed2D,
                        wpProfile.MaxSafeShotSpeedUnitsPerSec,
                        state.EnemyFirstSeenTime,
                        state.CounterStrafeHoldUntilTime,
                        state.CounterStrafeWindowStartTime,
                        state.LastFirearmShotTime,
                        currentTime);
                    if (!wpProfile.AllowCloseRunAndGun && speed2D > wpProfile.MaxSafeShotSpeedUnitsPerSec)
                    {
                        if (state.CounterStrafeHoldUntilTime <= currentTime)
                        {
                            state.CounterStrafeWindowStartTime = currentTime;
                        }
                        state.CounterStrafeHoldUntilTime = currentTime + 0.28f;
                        // M1: Registra pedido de freio SEM atribuir vencedor antes da arbitragem!
                        ProDuelController.RecordBrakeRequested(slot, string.Empty, currentTime);
                        float vx = pawn.AbsVelocity?.X ?? 0f;
                        float vy = pawn.AbsVelocity?.Y ?? 0f;
                        var (csFwd, csLeft) = ComputeCounterStrafeUsercmdMoves(
                            vx, vy, pawn.EyeAngles.Y, speed2D, wpProfile.MaxSafeShotSpeedUnitsPerSec);
                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.CounterStrafe,
                            Kind = MovementCommandKind.HoldStop,
                            Reason = $"WeaponBrake({wpProfile.WeaponClass}:{speed2D:F0}u/s)",
                            ExpiresAtTime = currentTime + 0.08f,
                            UseUsercmdVelocity = true,
                            ForwardMove = csFwd,
                            // MovementArbitrator repassa SideMove diretamente como leftMove (Source 2 CBaseUserCmdPB.leftmove).
                            SideMove = csLeft,
                            Buttons = 0UL,
                            IsStopping = true,
                            IsHoldAuthorized = true,
                            ExpectedMovement = false,
                            WaitDurationSeconds = 0.08f
                        });
                    }
                    else if (holdForFirstShot)
                    {
                        // Mantém estabilidade pré-primeiro-tiro até o 1º tiro ou fim da janela (impede ONNX de arremessar rifler parado!)
                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.CounterStrafe,
                            Kind = MovementCommandKind.HoldStop,
                            Reason = $"FirstShotStabilityHold({wpProfile.WeaponClass}:{speed2D:F0}u/s)",
                            ExpiresAtTime = currentTime + 0.08f,
                            UseUsercmdVelocity = true,
                            ForwardMove = 0f,
                            SideMove = 0f,
                            Buttons = 0UL,
                            IsStopping = true,
                            IsHoldAuthorized = true,
                            ExpectedMovement = false,
                            WaitDurationSeconds = 0.08f
                        });
                    }
                }

                if (bot.IsEnemyVisible || yieldToNativeCombat)
                {
                    Arbitrator.ClearAntiFlashLookOverride(
                        slot,
                        bot.IsEnemyVisible ? "ENEMY_VISIBLE" : "YIELD_TO_NATIVE_COMBAT",
                        "StageB_NativeCombat");
                    bot.LookAtSpotDuration = 0f;
                    bot.LookAtSpotTimestamp = 0f;
                    bot.LookAtSpotClearIfClose = true;
                }
                else if (immediateAimPoint.HasValue &&
                         pawn.AbsOrigin != null &&
                         !state.IsDefuseLocked &&
                         !Arbitrator.HasActiveAntiFlashLook(slot, currentTime))
                {
                    bool observerDucked = (pawn.Flags & 2u) != 0u;
                    var eyePos = new GroundOrigin(curX, curY, curZ).ToEyePosition(observerDucked);
                    // Altura ja resolvida em WorldAimPoint: nunca soma +56 novamente! (Item 02)
                    // AUTH-02: publica o look através do MovementArbitrator para não conflitar com ApplyWinningIntent/AntiFlash/Defuse.
                    if (MovementArbitrator.TrySanitizeLookAtTarget(
                            immediateAimPoint.Value,
                            eyePos,
                            false,
                            out float sX,
                            out float sY,
                            out float sZ))
                    {
                        if (immediateThreatPlayer != null)
                        {
                            Arbitrator.ClearAntiFlashLookOverride(slot, "IMMEDIATE_THREAT_PLAYER", "EmergencyFallback:ImmediateThreatLookOnly");
                        }
                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.EmergencyFallback,
                            Kind = MovementCommandKind.NavigateNavMesh,
                            Scope = MovementScope.LocalMicroMove,
                            Reason = "ImmediateThreatLookOnly",
                            ExpiresAtTime = currentTime + 0.04f,
                            IsStopping = state.IsHoldingSpot,
                            IsHoldAuthorized = state.IsHoldingSpot,
                            WaitDurationSeconds = state.IsHoldingSpot ? 0.12f : 0f,
                            LookX = sX,
                            LookY = sY,
                            LookZ = sZ,
                            LookDuration = 0.45f,
                            LookTolerance = 6.0f,
                            ClearLookIfClose = false
                        });
                    }
                }
                continue;
            }

            // A04 / V3-T3 / V3-T4: Se o bot é Trade Buddy livre (sem V4/utilitária/C4/combate), mantém espaçamento lateral e swing pelo BuddyCoordinator!
            if (!isCanarySlot && !isUtilityTaskSlot && !objectivePublished && !bot.IsEnemyVisible && !HasC4(controller) &&
                IsV4ControlledSlot?.Invoke(slot) != true && IsCtV4ControlledSlot?.Invoke(slot) != true)
            {
                var tradeWin = BuddyCoordinator.GetActiveTradeWindowForTrader(slot, currentTime);
                if (tradeWin != null)
                {
                    string activeWep = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                    bool wepReady = ProDuelAndPreAimController.IsFirearmWeapon(activeWep);
                    bool objLock = UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(slot, out _);
                    if (!wepReady || objLock || HasC4(controller))
                    {
                        BuddyCoordinator.CancelTradeWindowForTrader(slot, !wepReady ? "WeaponNotReady" : "ObjectiveLock");
                    }
                    else
                    {
                        BuddyCoordinator.RecordTradeOrderPublished();
                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.TradeSpacing,
                            Kind = MovementCommandKind.NavigateNavMesh,
                            Reason = $"BuddyTradeSwing(fallen={tradeWin.FallenEntrySlot})",
                            ExpiresAtTime = currentTime + 0.15f,
                            GoalX = tradeWin.EnemyLastX,
                            GoalY = tradeWin.EnemyLastY,
                            GoalZ = tradeWin.EnemyLastZ,
                            Hurry = true,
                            IsStopping = false
                        });
                    }
                }
                else
                {
                    var buddyPair = BuddyCoordinator.GetPairForTrader(slot);
                    if (buddyPair != null)
                    {
                        var entryCtrl = Utilities.GetPlayerFromSlot(buddyPair.EntrySlot);
                        var entryPawn = entryCtrl?.PlayerPawn.Value;
                        if (entryCtrl != null && entryCtrl.IsValid && entryCtrl.PawnIsAlive && entryCtrl.Team == controller.Team &&
                            entryPawn?.AbsOrigin != null)
                        {
                            var ep = entryPawn.AbsOrigin;
                            float eDist = MathF.Sqrt((ep.X - curX) * (ep.X - curX) + (ep.Y - curY) * (ep.Y - curY));
                            float evx = entryPawn.AbsVelocity?.X ?? 0f;
                            float evy = entryPawn.AbsVelocity?.Y ?? 0f;
                            float dirX = evx, dirY = evy;
                            if (MathF.Sqrt(evx * evx + evy * evy) < 25f && entryPawn.EyeAngles != null)
                            {
                                float r = entryPawn.EyeAngles.Y * (MathF.PI / 180f);
                                dirX = MathF.Cos(r);
                                dirY = MathF.Sin(r);
                            }

                            bool shouldFollow = true;
                            bool entryEng = entryPawn.Bot?.IsEnemyVisible ?? false;

                            // V3-T3: Reconhecimento legítimo de Entry humano (não depende de entryPawn.Bot?.IsEnemyVisible!)
                            if (!entryCtrl.IsBot)
                            {
                                var targetSiteEnum = ResolveTeamTargetSite(controller.Team);
                                string targetSiteStr = targetSiteEnum == CsBotManager.Domain.ResolvedSite.B ? "B" : "A";
                                var objCenter = GetPlantZoneCoordinate(targetSiteEnum is CsBotManager.Domain.ResolvedSite.A or CsBotManager.Domain.ResolvedSite.B
                                    ? targetSiteEnum
                                    : CsBotManager.Domain.ResolvedSite.A);
                                float distToObj = MathF.Sqrt((objCenter.X - ep.X) * (objCenter.X - ep.X) + (objCenter.Y - ep.Y) * (objCenter.Y - ep.Y));
                                BuddyCoordinator.UpdateHumanEntryProgress(entryCtrl.Slot, distToObj, currentTime, out float prevDist, out float cumProg);
                                var entrySec = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(ep.X, ep.Y, ep.Z);
                                bool hasRecentShot = BuddyCoordinator.HasRecentHumanFirearmShot(entryCtrl.Slot, currentTime, 2.0f);
                                bool hasLegitIntel = PerceptionService.GetFreshHostileAudioCues(slot, controller.Team, currentTime).Count > 0
                                    || PerceptionService.GetMostRecentVisualContactByObserver(slot, 1.5f, currentTime).HasValue;

                                var cls = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
                                    HumanSlot: entryCtrl.Slot,
                                    PosX: ep.X, PosY: ep.Y, PosZ: ep.Z,
                                    VelX: evx, VelY: evy,
                                    EyeYawDeg: entryPawn.EyeAngles?.Y ?? 0f,
                                    CurrentSector: entrySec.SectorName,
                                    TargetSite: targetSiteStr,
                                    ExecuteCorridorId: buddyPair.CorridorId,
                                    ProgressAlongCorridorUnits: cumProg,
                                    DistanceToEntryObjectiveUnits: distToObj,
                                    PreviousDistanceToEntryObjectiveUnits: prevDist,
                                    HasExplicitHumanEntryOrder: false,
                                    IsExecuteActive: false,
                                    RecentHumanFirearmShot: hasRecentShot,
                                    HasLegitimateSectorContactOrAudio: hasLegitIntel,
                                    HasC4: HasC4(entryCtrl),
                                    IsAlive: entryCtrl.PawnIsAlive,
                                    Now: currentTime));

                                if (cls.State == HumanEntryIntentState.HumanEntryConfirmed)
                                {
                                    entryEng = cls.IsHumanActivelyEngaging;
                                }
                                else
                                {
                                    shouldFollow = false;
                                    if (cls.State is HumanEntryIntentState.HumanFallingBack or HumanEntryIntentState.HumanRotating)
                                    {
                                        BuddyCoordinator.UnregisterPairForEntry(entryCtrl.Slot);
                                    }
                                }
                            }

                            if (shouldFollow && eDist <= 680f && eDist >= 80f)
                            {
                                var (gx, gy, gz, holdSp) = BuddyCoordinator.ComputeBuddyFollowPoint(
                                    ep.X, ep.Y, ep.Z, dirX, dirY, curX, curY, entryEng);
                                bool suppressHoldInTransit = !state.IsHoldingSpot && !state.HasReachedDestination && dist2DToTarget > 85.0f;
                                bool effectiveHold = holdSp && !suppressHoldInTransit;
                                Arbitrator.PublishIntent(new MovementIntent
                                {
                                    BotSlot = slot,
                                    BotName = controller.PlayerName,
                                    GameTick = gameTick,
                                    CurrentTime = currentTime,
                                    Source = MovementIntentSource.TradeSpacing,
                                    Kind = effectiveHold ? MovementCommandKind.HoldStop : MovementCommandKind.NavigateNavMesh,
                                    Reason = entryEng ? "BuddyEntrySupportSwing" : "BuddyEntrySpacing",
                                    ExpiresAtTime = currentTime + 0.12f,
                                    GoalX = gx,
                                    GoalY = gy,
                                    GoalZ = gz,
                                    IsStopping = effectiveHold,
                                    IsHoldAuthorized = effectiveHold,
                                    ExpectedMovement = !effectiveHold,
                                    WaitDurationSeconds = effectiveHold ? 0.12f : 0f
                                });
                            }
                        }
                    }
                }
            }

            if (isCanarySlot || isUtilityTaskSlot || distSq3D > (85.0f * 85.0f))
            {
                state.HasReachedDestination = false;
                state.IsHoldingSpot = false;

                float? lookX = null;
                float? lookY = null;
                float? lookZ = null;
                bool clearLook = false;

                if (isCanarySlot)
                {
                    float steerX = state.TargetX;
                    float steerY = state.TargetY;
                    float steerZ = state.TargetZ;
                    var navGraph = NavMeshGraph.Default;
                    if (!state.UseExactPortalSteering && navGraph != null)
                    {
                        (steerX, steerY, steerZ) = navGraph.GetNextSteerTarget(
                            curX, curY, curZ,
                            state.TargetX, state.TargetY, state.TargetZ,
                            minLookaheadUnits: 42f,
                            forbiddenAreas: state.ForbiddenNavAreas);
                    }
                    lookX = steerX;
                    lookY = steerY;
                    lookZ = curZ + 62.0f;
                    clearLook = false;
                }
                else if (bot.IsEnemyVisible)
                {
                    state.LastEnemyVisibleTime = currentTime;
                    state.LastPreAimSelection = null;
                }
                else if (currentTime - state.LastEnemyVisibleTime > 1.5f)
                {
                    clearLook = true;
                    // M02 / V3-M2: Pré-mira contextual para abertura/chokepoint exposto e não coberto por aliado (zero inimigo oculto!)
                    bool observerDucked = (pawn.Flags & 2u) != 0u;
                    var eyePos = new GroundOrigin(curX, curY, curZ).ToEyePosition(observerDucked);
                    if (pawn.EyeAngles != null)
                    {
                        float transitSpeed2D = pawn.AbsVelocity != null
                            ? MathF.Sqrt(pawn.AbsVelocity.X * pawn.AbsVelocity.X + pawn.AbsVelocity.Y * pawn.AbsVelocity.Y)
                            : 0f;
                        ProDuelController.RecordPreContactAimTick(
                            slot, pawn.EyeAngles.Y, pawn.EyeAngles.X, currentTime,
                            tick: gameTick,
                            stance: observerDucked ? "TransitCrouch" : "Transit",
                            movementSpeed: transitSpeed2D);
                    }
                    MapChokepoint? threatCp = null;
                    var allChokepoints = MapProfileManager?.CurrentProfile?.Chokepoints;
                    if (allChokepoints != null && allChokepoints.Count > 0)
                    {
                        var filteredCps = new List<MapChokepoint>(8);
                        foreach (var cp in allChokepoints)
                        {
                            float ddx = cp.X - curX;
                            float ddy = cp.Y - curY;
                            float d = MathF.Sqrt(ddx * ddx + ddy * ddy);
                            if (d < 160f || d > 1150f) continue;
                            if (dist2DToTarget > 80f)
                            {
                                float toGoalDot = (ddx * dxTarget + ddy * dyTarget) / (d * dist2DToTarget);
                                if (toGoalDot < 0.40f) continue;
                            }
                            filteredCps.Add(cp);
                        }

                        if (filteredCps.Count > 0)
                        {
                            string? prevId = state.LastPreAimSelection?.SelectedCandidateId;
                            if (!string.IsNullOrEmpty(prevId) && (currentTime - state.LastPreAimEvalTime) < 0.25f)
                            {
                                threatCp = filteredCps.FirstOrDefault(c => string.Equals(c.Id, prevId, StringComparison.Ordinal));
                            }
                            if (threatCp == null)
                            {
                                float[]? navDists = null;
                                if (NavMeshGraph.Default != null)
                                {
                                    var targets = filteredCps.Select(c => (c.X, c.Y, c.Z)).ToList();
                                    navDists = new float[targets.Count];
                                    NavMeshGraph.Default.GetNavDistanceBatch(curX, curY, curZ, targets, navDists);
                                }
                                var preAimCandidates = new List<PreAimCandidate>(filteredCps.Count);
                                for (int ci = 0; ci < filteredCps.Count; ci++)
                                {
                                    var cp = filteredCps[ci];
                                    float? nd = (navDists != null && navDists[ci] >= 0f) ? navDists[ci] : null;
                                    preAimCandidates.Add(new PreAimCandidate(cp.Id, cp.Sector, cp.X, cp.Y, cp.Z, NavPathDistanceUnits: nd));
                                }

                                var allySamples = new List<TeammateCoverageSample>(4);
                                foreach (var ally in Utilities.GetPlayers())
                                {
                                    if (ally == null || !ally.IsValid || !ally.PawnIsAlive || ally.Slot == slot || ally.Team != controller.Team) continue;
                                    var ap = ally.PlayerPawn.Value;
                                    if (ap?.AbsOrigin == null || ap.EyeAngles == null) continue;
                                    float adx = ap.AbsOrigin.X - curX;
                                    float ady = ap.AbsOrigin.Y - curY;
                                    if ((adx * adx + ady * ady) > (420f * 420f)) continue;
                                    allySamples.Add(new TeammateCoverageSample(ally.Slot, ap.AbsOrigin.X, ap.AbsOrigin.Y, ap.AbsOrigin.Z, ap.EyeAngles.Y));
                                }

                                var intelHints = new List<LegitimateIntelHint>();
                                if (PerceptionService != null)
                                {
                                    foreach (var cue in PerceptionService.GetFreshHostileAudioCues(slot, controller.Team, currentTime))
                                    {
                                        intelHints.Add(new LegitimateIntelHint(
                                            cue.HeardSectorId,
                                            cue.EstimatedOrigin.X,
                                            cue.EstimatedOrigin.Y,
                                            cue.EstimatedOrigin.Z,
                                            MathF.Max(0f, currentTime - cue.HeardAt),
                                            cue.Confidence));
                                    }
                                }

                                var sel = ContextualPreAimPlanner.SelectBestOpeningPreAimCandidate(
                                    curX, curY, curZ,
                                    state.TargetX, state.TargetY,
                                    pawn.EyeAngles?.Y ?? 0f,
                                    preAimCandidates,
                                    allySamples,
                                    intelHints,
                                    state.LastPreAimSelection,
                                    currentTime);
                                state.LastPreAimSelection = sel.NextState;
                                state.LastPreAimEvalTime = currentTime;
                                ProDuelController.RecordPreAimSelectionDecision(sel.KeptPreviousByHysteresis, sel.WasAimReversal);
                                if (sel.Selected != null)
                                {
                                    threatCp = filteredCps.FirstOrDefault(c => string.Equals(c.Id, sel.Selected.Id, StringComparison.Ordinal));
                                }
                            }
                        }
                    }

                    if (threatCp != null)
                    {
                        var aim = ContextualPreAimPlanner.ComputeFloorAnchoredThreatAim(
                            eyePos.X, eyePos.Y, eyePos.Z, threatCp.X, threatCp.Y, threatCp.Z, isAlreadyResolvedWorldAimPoint: false);
                        if (aim.HasValue)
                        {
                            lookX = aim.Value.LookX;
                            lookY = aim.Value.LookY;
                            lookZ = aim.Value.LookZ;
                            clearLook = false;
                        }
                    }
                    else
                    {
                        // Crosshair Placement contínuo: usa portal real do NavMesh (com desnível de piso),
                        // direção de movimento ou direção atual nivelada na altura da cabeça (zero leitura de inimigo oculto).
                        float steerX = state.TargetX;
                        float steerY = state.TargetY;
                        float steerZ = state.TargetZ;
                        bool hasPortalTarget = NavMeshGraph.Default != null &&
                            NavMeshGraph.Default.TryGetWalkableSteerTargetAlongPath(
                                curX, curY, curZ, state.TargetX, state.TargetY, state.TargetZ,
                                out steerX, out steerY, out steerZ);

                        (float LookX, float LookY, float LookZ)? headAim = null;
                        if (hasPortalTarget)
                        {
                            headAim = ContextualPreAimPlanner.ComputeWalkHeadHeightLookPoint(
                                curX, curY, curZ, steerX, steerY, steerZ, observerDucked);
                        }
                        else if (pawn.AbsVelocity != null && pawn.AbsVelocity.Length() > 25.0f)
                        {
                            headAim = ContextualPreAimPlanner.ComputeWalkHeadHeightLookPoint(
                                curX, curY, curZ,
                                curX + pawn.AbsVelocity.X,
                                curY + pawn.AbsVelocity.Y,
                                curZ,
                                observerDucked);
                        }
                        else if (pawn.EyeAngles != null)
                        {
                            float yawRad = pawn.EyeAngles.Y * (MathF.PI / 180.0f);
                            headAim = ContextualPreAimPlanner.ComputeWalkHeadHeightLookPoint(
                                curX, curY, curZ,
                                curX + MathF.Cos(yawRad) * ContextualPreAimPlanner.DefaultHorizonLookProjectionUnits,
                                curY + MathF.Sin(yawRad) * ContextualPreAimPlanner.DefaultHorizonLookProjectionUnits,
                                curZ,
                                observerDucked);
                        }

                        if (headAim.HasValue)
                        {
                            lookX = headAim.Value.LookX;
                            lookY = headAim.Value.LookY;
                            lookZ = headAim.Value.LookZ;
                            clearLook = false;
                        }
                    }

                    // Áudio sem visão/dano pré-mira na direção do som sem congelar rotação/trânsito.
                    if (isAudioOnlyInvestigation && immediateAimPoint.HasValue && pawn.AbsOrigin != null)
                    {
                        bool audioObserverDucked = (pawn.Flags & 2u) != 0u;
                        var audioEyePos = new GroundOrigin(curX, curY, curZ).ToEyePosition(audioObserverDucked);
                        if (MovementArbitrator.TrySanitizeLookAtTarget(
                                immediateAimPoint.Value,
                                audioEyePos,
                                false,
                                out float aX,
                                out float aY,
                                out float aZ))
                        {
                            lookX = aX;
                            lookY = aY;
                            lookZ = aZ;
                            clearLook = false;
                        }
                    }
                }

                bool shouldRepath = false;
                float repathInterval = (isCanarySlot || isUtilityTaskSlot) ? 0.25f : 1.2f;
                if (currentTime - state.LastRepathTime > repathInterval)
                {
                    shouldRepath = true;
                    state.LastRepathTime = currentTime;
                    if (SpotTelemetryTracker != null && pawn.AbsOrigin != null)
                    {
                        SpotTelemetryTracker.OnSpotRepath(slot, controller, pawn.AbsOrigin, gameTick, currentTime);
                    }
                }

                float intentGoalX = state.TargetX;
                float intentGoalY = state.TargetY;
                float intentGoalZ = state.TargetZ;

                if (isUtilityTaskSlot)
                {
                    float udx = state.TargetX - curX;
                    float udy = state.TargetY - curY;
                    float dist2D = MathF.Sqrt(udx * udx + udy * udy);
                    float steerX = state.TargetX;
                    float steerY = state.TargetY;
                    float steerZ = state.TargetZ;
                    var navGraph = NavMeshGraph.Default;
                    if (dist2D > 42f && navGraph != null &&
                        navGraph.TryGetWalkableSteerTargetAlongPath(
                            curX, curY, curZ,
                            state.TargetX, state.TargetY, state.TargetZ,
                            out float navX, out float navY, out float navZ))
                    {
                        steerX = navX;
                        steerY = navY;
                        steerZ = navZ;
                    }
                    bool utilDucked = (pawn.Flags & 2u) != 0u;
                    var utilHeadAim = ContextualPreAimPlanner.ComputeWalkHeadHeightLookPoint(
                        curX, curY, curZ, steerX, steerY, steerZ, utilDucked);
                    lookX = utilHeadAim?.LookX ?? steerX;
                    lookY = utilHeadAim?.LookY ?? steerY;
                    lookZ = utilHeadAim?.LookZ ?? (curZ + ContextualPreAimPlanner.DefaultStandingHeadOffset);
                    clearLook = false;

                    Arbitrator.PublishIntent(new MovementIntent
                    {
                        BotSlot = slot,
                        BotName = controller.PlayerName,
                        GameTick = gameTick,
                        CurrentTime = currentTime,
                        Source = MovementIntentSource.TacticalNavigation,
                        Kind = MovementCommandKind.NavigateNavMesh,
                        Reason = $"UtilityStandSpotTransit({state.TargetSpot?.Id ?? "StandSpot"})",
                        ExpiresAtTime = currentTime + 0.10f,
                        UseUsercmdVelocity = false,
                        GoalX = state.TargetX,
                        GoalY = state.TargetY,
                        GoalZ = state.TargetZ,
                        ForceRepath = false,
                        IsStopping = false,
                        Hurry = state.Hurry,
                        LookX = lookX,
                        LookY = lookY,
                        LookZ = lookZ,
                        LookDuration = 0.25f,
                        LookTolerance = 3.0f
                    });
                    continue;
                }

                if (isCanarySlot)
                {
                    var navGraph = NavMeshGraph.Default;
                    if (!state.UseExactPortalSteering && navGraph != null)
                    {
                        (intentGoalX, intentGoalY, intentGoalZ) = navGraph.GetNextSteerTarget(
                            curX, curY, curZ,
                            state.TargetX, state.TargetY, state.TargetZ,
                            minLookaheadUnits: 42f,
                            forbiddenAreas: state.ForbiddenNavAreas);
                    }
                    float[] moveToGoal = NativeCcsBotLocomotionBridge.GetMoveToGoal(bot.Handle, bot);
                    bool goalDrifted = MathF.Abs(moveToGoal[0] - intentGoalX) > 15.0f
                        || MathF.Abs(moveToGoal[1] - intentGoalY) > 15.0f;
                    if (goalDrifted)
                    {
                        shouldRepath = true;
                    }
                }

                bool emitJumpNow = isCanarySlot && state.SingleJumpPulseTick.HasValue && state.SingleJumpPulseTick.Value == gameTick;
                bool emitAttackNow = isCanarySlot && state.SingleAttackPulseTick.HasValue && state.SingleAttackPulseTick.Value == gameTick;
                ulong canaryButtons = IN_FORWARD;
                if (state.ForceCrouch)
                {
                    canaryButtons |= IN_DUCK;
                }
                if (emitJumpNow)
                {
                    canaryButtons |= 0x2UL;
                    state.SingleJumpPulseTick = null;
                }
                if (emitAttackNow)
                {
                    canaryButtons |= 0x1UL;
                    state.SingleAttackPulseTick = null;
                }

                string canaryReason = emitJumpNow
                    ? $"OpeningCanaryTransit({state.TargetSpot?.Id ?? "Waypoint"})|TransitionStepUpJumpPulse"
                    : $"OpeningCanaryTransit({state.TargetSpot?.Id ?? "Waypoint"})";

                Arbitrator.PublishIntent(new MovementIntent
                {
                    BotSlot = slot,
                    BotName = controller.PlayerName,
                    GameTick = gameTick,
                    CurrentTime = currentTime,
                    Source = state.Priority >= BotOrderPriority.Critical_SaveOrPivot
                        ? MovementIntentSource.EmergencyFallback
                        : MovementIntentSource.TacticalNavigation,
                    Kind = MovementCommandKind.NavigateNavMesh,
                    Reason = isCanarySlot ? canaryReason : $"TransitTo({state.TargetSpot?.Id ?? "Target"})",
                    ExpiresAtTime = currentTime + 0.08f,
                    GoalX = intentGoalX,
                    GoalY = intentGoalY,
                    GoalZ = intentGoalZ,
                    ForceRepath = shouldRepath,
                    IsStopping = false,
                    Hurry = state.Hurry,
                    Sneak = !state.Hurry && state.Stance == EngagementStance.AGGRESSIVE_POKE,
                    Buttons = isCanarySlot ? canaryButtons : 0UL,
                    ButtonsDurationMs = isCanarySlot ? 64 : 0,
                    LookX = lookX,
                    LookY = lookY,
                    LookZ = lookZ,
                    LookDuration = 0.25f,
                    LookTolerance = isCanarySlot ? 1.5f : 3.0f,
                    ClearLookIfClose = clearLook
                });
            }
            else
            {
                state.HasReachedDestination = true;
                if (!state.IsHoldingSpot)
                {
                    state.IsHoldingSpot = true;
                    state.HoldingSinceTime = currentTime;
                    if (SpotTelemetryTracker != null && pawn.AbsOrigin != null)
                    {
                        SpotTelemetryTracker.OnSpotReached(slot, controller, pawn.AbsOrigin, gameTick, currentTime);
                    }
                }
                state.LastCheckTime = 0f;
                state.StuckCount = 0;

                // P2A: Avalia prontidão real no spot (nunca promove COVERAGE_READY sem prova confiável de oclusão/RayTrace).
                try
                {
                    float spotDist2D = MathF.Sqrt((state.TargetX - curX) * (state.TargetX - curX) + (state.TargetY - curY) * (state.TargetY - curY));
                    float spotDeltaZ = state.TargetZ - curZ;
                    float? curYaw = pawn.EyeAngles?.Y;
                    float? tgtYaw = state.TargetSpot != null
                        ? state.TargetSpot.Yaw
                        : (state.LookX.HasValue && state.LookY.HasValue
                            ? MathF.Atan2(state.LookY.Value - curY, state.LookX.Value - curX) * (180f / MathF.PI)
                            : null);
                    var activeWep = pawn.WeaponServices?.ActiveWeapon.Value;
                    string wepDn = activeWep?.DesignerName ?? string.Empty;
                    bool isFirearm = !string.IsNullOrEmpty(wepDn) &&
                        !wepDn.Contains("knife", StringComparison.OrdinalIgnoreCase) &&
                        !wepDn.Contains("grenade", StringComparison.OrdinalIgnoreCase) &&
                        !wepDn.Contains("flashbang", StringComparison.OrdinalIgnoreCase) &&
                        !wepDn.Contains("molotov", StringComparison.OrdinalIgnoreCase) &&
                        !wepDn.Contains("incgrenade", StringComparison.OrdinalIgnoreCase) &&
                        !wepDn.Contains("decoy", StringComparison.OrdinalIgnoreCase) &&
                        !wepDn.Contains("c4", StringComparison.OrdinalIgnoreCase);
                    int? clipAmmo = activeWep != null ? activeWep.Clip1 : null;
                    bool isReloading = false;
                    try
                    {
                        var baseWep = activeWep?.As<CCSWeaponBase>();
                        isReloading = baseWep != null && baseWep.InReload;
                    }
                    catch { }
                    float flashDurNow = 0f;
                    try { flashDurNow = pawn.FlashDuration; } catch { }
                    bool isBlinded = PerceptionService.IsObserverBlind(slot, flashDurNow, currentTime);
                    bool hasVerifiableSector = state.TargetSpot != null && !string.IsNullOrWhiteSpace(state.TargetSpot.Sector);
                    bool interrupted = bot.IsEnemyVisible || recentCombatDamage || state.IsDefuseLocked;

                    var readiness = PositioningReadinessEvaluator.Evaluate(new PositioningReadinessInput(
                        IsAlive: controller.PawnIsAlive,
                        HasAuthority: true,
                        InterruptedByCombatOrObjective: interrupted,
                        DistanceToSpot2D: spotDist2D,
                        DeltaZ: spotDeltaZ,
                        ArrivalToleranceUnits: 95.0f,
                        CurrentYawDeg: curYaw,
                        TargetWatchYawDeg: tgtYaw,
                        MaxFacingYawErrorDeg: PositioningV4AuthorityAuditLogger.FacingSectorMaxYawErrorDeg,
                        HasFirearmEquipped: isFirearm,
                        ClipAmmo: clipAmmo,
                        IsReloading: isReloading,
                        IsBlinded: isBlinded,
                        HasVerifiableSector: hasVerifiableSector,
                        HasVerifiableCoverageLine: false,
                        OcclusionProofUnavailable: true));
                    state.LastReadiness = readiness;
                    V4AuthorityAuditLogger?.RecordReadinessState(readiness.State);
                }
                catch { }

                // M4: Registra amostra pré-contato também em espera/hold e saída de cobertura (sem inimigo visível),
                // preservando postura, tick e velocidade para reduzir ausência de amostras pré-contato.
                if (!bot.IsEnemyVisible && pawn.EyeAngles != null)
                {
                    bool holdDucked = (pawn.Flags & 2u) != 0u;
                    float holdSpeed2D = pawn.AbsVelocity != null
                        ? MathF.Sqrt(pawn.AbsVelocity.X * pawn.AbsVelocity.X + pawn.AbsVelocity.Y * pawn.AbsVelocity.Y)
                        : 0f;
                    string holdStance = holdSpeed2D > 15f
                        ? (holdDucked ? "ExitingCoverCrouch" : "ExitingCover")
                        : (holdDucked ? "HoldCrouch" : "HoldSpot");
                    ProDuelController.RecordPreContactAimTick(
                        slot, pawn.EyeAngles.Y, pawn.EyeAngles.X, currentTime,
                        tick: gameTick,
                        stance: holdStance,
                        movementSpeed: holdSpeed2D);
                }

                // Item 5 (SpotHold): se tomou tiro nas costas/flanco enquanto segurava um spot normal (ex: L/Short),
                // NUNCA continuar travando LookAtSpot para o ângulo antigo; virar imediatamente na direção do atacante.
                if (ShouldBreakSpotHoldOnBackstab(bot.IsEnemyVisible, recentCombatDamage))
                {
                    bot.IsStopping = false;
                    bot.WaitTimer.Duration = 0f;
                    bot.WaitTimer.Timestamp = 0f;
                    state.HoldDurationRemaining = 0f;

                    if (TryGetRecentCombatAttackerCoords(slot, currentTime, out float atkX, out float atkY, out float atkZ, 2.5f))
                    {
                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.EmergencyFallback,
                            Kind = MovementCommandKind.ReleaseHoldAndRepath,
                            Reason = "SpotHold_CombatTurn",
                            ExpiresAtTime = currentTime + 0.25f,
                            GoalX = curX,
                            GoalY = curY,
                            GoalZ = curZ,
                            ForceRepath = false,
                            IsStopping = false,
                            LookX = atkX,
                            LookY = atkY,
                            LookZ = atkZ,
                            LookDuration = 0.6f,
                            LookTolerance = 6.0f,
                            ClearLookIfClose = false
                        });
                    }
                    else if (bot.IsEnemyVisible || !Arbitrator.HasActiveAntiFlashLook(slot, currentTime))
                    {
                        if (bot.IsEnemyVisible) Arbitrator.ClearAntiFlashLookOverride(slot, "ENEMY_VISIBLE", "StageB_RecentDamageOrVisual");
                        bot.LookAtSpotDuration = 0f;
                        bot.LookAtSpotTimestamp = 0f;
                        bot.LookAtSpotClearIfClose = true;
                    }
                    continue;
                }

                float? lookX = (!bot.IsEnemyVisible && !recentCombatDamage && state.LookX.HasValue) ? state.LookX : null;
                float? lookY = (!bot.IsEnemyVisible && !recentCombatDamage && state.LookY.HasValue) ? state.LookY : null;
                float? lookZ = (!bot.IsEnemyVisible && !recentCombatDamage && state.LookZ.HasValue) ? state.LookZ : null;
                if (isAudioOnlyInvestigation && immediateAimPoint.HasValue && pawn.AbsOrigin != null)
                {
                    bool audioObserverDucked = (pawn.Flags & 2u) != 0u;
                    var audioEyePos = new GroundOrigin(curX, curY, curZ).ToEyePosition(audioObserverDucked);
                    if (MovementArbitrator.TrySanitizeLookAtTarget(
                            immediateAimPoint.Value,
                            audioEyePos,
                            false,
                            out float aX,
                            out float aY,
                            out float aZ))
                    {
                        lookX = aX;
                        lookY = aY;
                        lookZ = aZ;
                    }
                }

                if (controller.Team == CsTeam.CounterTerrorist &&
                    !_isBombPlanted &&
                    !bot.IsEnemyVisible &&
                    state.IsHoldingSpot &&
                    MapProfileManager?.CurrentProfile?.Spots != null &&
                    (currentTime - state.LastCtStackCheckTime) >= 0.5f)
                {
                    state.LastCtStackCheckTime = currentTime;
                    int? nearestLowerAllySlot = null;
                    float nearestLowerAllyDist = float.MaxValue;
                    var aliveCtAllies = new List<(float X, float Y)>();
                    foreach (var ally in Utilities.GetPlayers())
                    {
                        if (ally == null || !ally.IsValid || !ally.PawnIsAlive || ally.Slot == slot || ally.Team != CsTeam.CounterTerrorist) continue;
                        var ap = ally.PlayerPawn.Value;
                        if (ap?.AbsOrigin == null) continue;
                        aliveCtAllies.Add((ap.AbsOrigin.X, ap.AbsOrigin.Y));
                        float aSpd = ap.AbsVelocity != null
                            ? MathF.Sqrt(ap.AbsVelocity.X * ap.AbsVelocity.X + ap.AbsVelocity.Y * ap.AbsVelocity.Y)
                            : 0f;
                        if (aSpd >= 25f) continue;
                        float dx = ap.AbsOrigin.X - curX;
                        float dy = ap.AbsOrigin.Y - curY;
                        float d2 = MathF.Sqrt(dx * dx + dy * dy);
                        if (d2 <= 115.0f && ally.Slot < slot && d2 < nearestLowerAllyDist)
                        {
                            nearestLowerAllyDist = d2;
                            nearestLowerAllySlot = ally.Slot;
                        }
                    }

                    if (nearestLowerAllySlot.HasValue)
                    {
                        if (state.CtStackedSinceTime <= 0f) state.CtStackedSinceTime = currentTime;
                        float stackedDur = MathF.Max(0f, currentTime - state.CtStackedSinceTime);
                        if (ShouldRelocateStackedCtHolder(
                                isCt: true,
                                isBombPlanted: false,
                                isEnemyVisible: false,
                                isHoldingSpot: true,
                                selfSlot: slot,
                                nearestStackedAllySlot: nearestLowerAllySlot,
                                nearestStackedAllyDist2D: nearestLowerAllyDist,
                                stackedDurationSeconds: stackedDur))
                        {
                            var desiredSite = state.TargetSpot != null
                                ? MapSiteResolver.Resolve(state.TargetSpot.Sector, MapProfileManager).Site
                                : MapSiteResolver.ResolveSiteCodeOnly(UtilityTaskCoordinator.GetBotTacticalContext?.Invoke(slot).AssignedSite);
                            var altSpot = MapProfileManager.CurrentProfile.Spots
                                .Where(s =>
                                    (string.Equals(s.Side, "CT", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(s.Side, "CounterTerrorist", StringComparison.OrdinalIgnoreCase) ||
                                     string.Equals(s.Side, "ANY", StringComparison.OrdinalIgnoreCase)) &&
                                    (desiredSite is not (ResolvedSite.A or ResolvedSite.B or ResolvedSite.Mid) ||
                                     MapSiteResolver.Resolve(s.Sector, MapProfileManager).Site == desiredSite) &&
                                    !string.Equals(s.Id, state.TargetSpot?.Id, StringComparison.OrdinalIgnoreCase) &&
                                    aliveCtAllies.All(a => MathF.Sqrt((a.X - s.X) * (a.X - s.X) + (a.Y - s.Y) * (a.Y - s.Y)) >= 220.0f))
                                .OrderBy(s => MathF.Sqrt((s.X - curX) * (s.X - curX) + (s.Y - curY) * (s.Y - curY)))
                                .FirstOrDefault();
                            if (altSpot != null)
                            {
                                state.CtStackedSinceTime = 0f;
                                NavigateToSpot(controller, altSpot, hurry: false, EngagementStance.PASSIVE_HOLD, BotOrderPriority.Medium_Tactical);
                                continue;
                            }
                        }
                    }
                    else
                    {
                        state.CtStackedSinceTime = 0f;
                    }
                }

                switch (state.Stance)
                {
                    case EngagementStance.PASSIVE_HOLD:
                    case EngagementStance.ONE_AND_DONE:
                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.TacticalNavigation,
                            Kind = MovementCommandKind.HoldStop,
                            Reason = $"SpotHold_{state.Stance}",
                            ExpiresAtTime = currentTime + 0.10f,
                            GoalX = curX,
                            GoalY = curY,
                            GoalZ = curZ,
                            IsStopping = true,
                            IsHoldAuthorized = true,
                            ExpectedMovement = false,
                            WaitDurationSeconds = 1.5f,
                            Buttons = state.ForceCrouch ? IN_DUCK : 0UL,
                            ButtonsDurationMs = 200,
                            LookX = lookX,
                            LookY = lookY,
                            LookZ = lookZ,
                            LookDuration = 1.5f
                        });
                        break;

                    case EngagementStance.JIGGLE_INFO:
                    {
                        float jiggleSpd = pawn.AbsVelocity != null
                            ? MathF.Sqrt(pawn.AbsVelocity.X * pawn.AbsVelocity.X + pawn.AbsVelocity.Y * pawn.AbsVelocity.Y)
                            : 0f;
                        if (currentTime < state.JigglePauseHoldUntilTime)
                        {
                            Arbitrator.PublishIntent(new MovementIntent
                            {
                                BotSlot = slot,
                                BotName = controller.PlayerName,
                                GameTick = gameTick,
                                CurrentTime = currentTime,
                                Source = MovementIntentSource.TacticalNavigation,
                                Kind = MovementCommandKind.HoldStop,
                                Reason = "SpotJiggleBlockedHold",
                                ExpiresAtTime = currentTime + 0.12f,
                                GoalX = curX,
                                GoalY = curY,
                                GoalZ = curZ,
                                IsStopping = true,
                                IsHoldAuthorized = true,
                                ExpectedMovement = false,
                                WaitDurationSeconds = 1.0f,
                                LookX = lookX,
                                LookY = lookY,
                                LookZ = lookZ,
                                LookDuration = 1.0f
                            });
                            break;
                        }
                        if (jiggleSpd < 5.0f)
                        {
                            if (state.JiggleBlockedSinceTime <= 0f) state.JiggleBlockedSinceTime = currentTime;
                            else if ((currentTime - state.JiggleBlockedSinceTime) >= 1.0f)
                            {
                                state.JiggleDirection = -state.JiggleDirection;
                                state.JigglePauseHoldUntilTime = currentTime + 1.5f;
                                state.JiggleBlockedSinceTime = 0f;
                                Arbitrator.PublishIntent(new MovementIntent
                                {
                                    BotSlot = slot,
                                    BotName = controller.PlayerName,
                                    GameTick = gameTick,
                                    CurrentTime = currentTime,
                                    Source = MovementIntentSource.TacticalNavigation,
                                    Kind = MovementCommandKind.HoldStop,
                                    Reason = "SpotJiggleBlockedHold",
                                    ExpiresAtTime = currentTime + 0.12f,
                                    GoalX = curX,
                                    GoalY = curY,
                                    GoalZ = curZ,
                                    IsStopping = true,
                                    IsHoldAuthorized = true,
                                    ExpectedMovement = false,
                                    WaitDurationSeconds = 1.5f,
                                    LookX = lookX,
                                    LookY = lookY,
                                    LookZ = lookZ,
                                    LookDuration = 1.0f
                                });
                                break;
                            }
                        }
                        else
                        {
                            state.JiggleBlockedSinceTime = 0f;
                        }
                        if (currentTime - state.StanceActionTimer > 0.35f)
                        {
                            state.JiggleDirection = -state.JiggleDirection;
                            state.StanceActionTimer = currentTime;
                        }
                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.TacticalNavigation,
                            Kind = MovementCommandKind.UsercmdVector,
                            Reason = "SpotJiggleInfo",
                            ExpiresAtTime = currentTime + 0.12f,
                            GoalX = curX,
                            GoalY = curY,
                            GoalZ = curZ,
                            UseUsercmdVelocity = true,
                            ForwardMove = 0f,
                            SideMove = state.JiggleDirection * 220f,
                            IsStopping = false,
                            IsHoldAuthorized = true,
                            ExpectedMovement = false,
                            LookX = lookX,
                            LookY = lookY,
                            LookZ = lookZ,
                            LookDuration = 1.0f
                        });
                        break;
                    }

                    case EngagementStance.AGGRESSIVE_POKE:
                        Arbitrator.PublishIntent(new MovementIntent
                        {
                            BotSlot = slot,
                            BotName = controller.PlayerName,
                            GameTick = gameTick,
                            CurrentTime = currentTime,
                            Source = MovementIntentSource.TacticalNavigation,
                            Kind = MovementCommandKind.HoldStop,
                            Reason = "SpotAggressivePokeHold",
                            ExpiresAtTime = currentTime + 0.10f,
                            GoalX = curX,
                            GoalY = curY,
                            GoalZ = curZ,
                            IsStopping = true,
                            IsHoldAuthorized = true,
                            ExpectedMovement = false,
                            Sneak = true,
                            WaitDurationSeconds = 1.2f,
                            LookX = lookX,
                            LookY = lookY,
                            LookZ = lookZ,
                            LookDuration = 1.0f
                        });
                        break;
                }
            }
        }

        if (_prof != null) _prof.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.BotLocomotionDriverNavAndObjectives, _tNav);

        // Etapa C (Única Autoridade Final - Regra 3 e 4): Resolve e aplica exatamente 1 decisão por bot e por tick.
        // PERF-02 / W4F2: Reutiliza _arbSlotsTickBuffer (zero-alloc) incluindo slots fora de _botStates que
        // possuem intents coletados ou override AntiFlashLookOverride ativo.
        long _tArb = _prof?.BeginSpan() ?? 0;
        _arbSlotsTickBuffer.Clear();
        foreach (var kvp in _botStates)
        {
            _arbSlotsTickBuffer.Add(kvp.Key);
        }
        Arbitrator.CopySlotsWithCollectingIntentsOrAntiFlashInto(_arbSlotsTickBuffer, currentTime);

        foreach (int slot in _arbSlotsTickBuffer)
        {
            bool inBotStates = _botStates.ContainsKey(slot);
            if (!inBotStates && (IsAnyV4ControlledSlot(slot) || UtilityThrowCoordinator.IsSlotActive(slot)))
            {
                continue;
            }
            var controller = Utilities.GetPlayerFromSlot(slot);
            if (!inBotStates && controller != null && GetIntegratedVerifierHeldOpposingTeam?.Invoke() == controller.Team)
            {
                continue;
            }
            var decision = Arbitrator.CollectAndResolveIntents(slot, gameTick, currentTime);
            if (decision != null)
            {
                if (UtilityTaskCoordinator.IsSlotActive(slot))
                {
                    UtilityTaskCoordinator.RecordArbitratorDiag(slot, $"{decision.WinningIntent.Source}:{decision.WinningIntent.Kind}({decision.WinningIntent.Reason})|stop={decision.WinningIntent.IsStopping}|sup={decision.SuppressedIntents.Count}");
                }
                // M1: Registra o vencedor REAL da arbitragem para telemetria causal de counter-strafe
                ProDuelController.RecordWinningBrakeIntent(slot, decision.WinningIntent.Source.ToString(), currentTime);
                if (decision.WinningIntent.Source == MovementIntentSource.BombObjective)
                {
                    ProDuelController.RecordInterruptedByObjective(slot, currentTime);
                }
                if (decision.WinningIntent.Source == MovementIntentSource.TradeSpacing &&
                    decision.WinningIntent.Reason.StartsWith("BuddyTradeSwing", StringComparison.Ordinal))
                {
                    var tp = controller?.PlayerPawn.Value;
                    float moved = 0f;
                    if (tp?.AbsVelocity != null)
                    {
                        moved = MathF.Sqrt(tp.AbsVelocity.X * tp.AbsVelocity.X + tp.AbsVelocity.Y * tp.AbsVelocity.Y) * (1f / 64f);
                    }
                    bool enemyVis = tp?.Bot?.IsEnemyVisible ?? false;
                    BuddyCoordinator.RecordTradeExecutionTick(slot, orderConsumed: true, movedUnits2D: moved, enemyVisibleNow: enemyVis, now: currentTime);
                }
                Arbitrator.ApplyWinningIntent(decision, controller, api);
            }
            else if (!inBotStates && Arbitrator.HasActiveAntiFlashLook(slot, currentTime))
            {
                Arbitrator.ApplyStandaloneAntiFlashLookIfEligible(slot, currentTime, controller);
            }
            else if (inBotStates && !UtilityThrowCoordinator.IsSlotActive(slot))
            {
                // Cancela imediatamente qualquer handle Usercmd órfão quando nenhum controlador publicou intent neste tick
                Arbitrator.CancelActiveUsercmdMovement(slot, api);
            }
        }
        Arbitrator.EndTick();
        if (_prof != null)
        {
            _prof.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.MovementArbitratorResolveAndApply, _tArb);
            _prof.EndSpan(CsBotManager.Diagnostics.LatencyComponentId.BotLocomotionDriverTotal, _tTotal);
        }
    }

    public void OnBotFirearmShot(int slot, float currentTime)
    {
        if (_botStates.TryGetValue(slot, out var state))
        {
            state.CounterStrafeHoldUntilTime = 0f;
            state.CounterStrafeWindowStartTime = 0f;
            state.LastFirearmShotTime = currentTime;
        }
    }

    public static bool IsCounterStrafeHoldWindowActive(
        bool enemyVisible,
        float holdUntilTime,
        float windowStartTime,
        float lastFirearmShotTime,
        float currentTime)
    {
        return enemyVisible
            && holdUntilTime > currentTime
            && (currentTime - windowStartTime) <= 0.40f
            && (currentTime - lastFirearmShotTime) > 0.12f;
    }

    public static bool ShouldHoldStableBeforeFirstShot(
        bool enemyVisible,
        bool allowCloseRunAndGun,
        float speed2D,
        float maxSafeSpeed,
        float enemyFirstSeenTime,
        float holdUntilTime,
        float windowStartTime,
        float lastFirearmShotTime,
        float currentTime)
    {
        if (!enemyVisible || allowCloseRunAndGun) return false;
        if (lastFirearmShotTime > 0f && (currentTime - lastFirearmShotTime) <= 0.35f) return false;
        if (speed2D > maxSafeSpeed) return true;
        if (IsCounterStrafeHoldWindowActive(enemyVisible, holdUntilTime, windowStartTime, lastFirearmShotTime, currentTime)) return true;
        return enemyFirstSeenTime > 0f
            && (currentTime - enemyFirstSeenTime) <= 0.35f
            && lastFirearmShotTime < enemyFirstSeenTime;
    }

    public static bool ShouldInterruptTransitForThreat(
        bool isEnemyVisible,
        bool yieldToNativeCombat,
        bool hasVisualThreatController,
        bool recentCombatDamage)
        => isEnemyVisible || yieldToNativeCombat || hasVisualThreatController || recentCombatDamage;

    public static int SelectDroppedC4RetrieverSlot(
        IReadOnlyList<(int Slot, float X, float Y, bool IsEnemyVisible)> aliveTrCandidates,
        float bombX,
        float bombY,
        int currentRetrieverSlot)
    {
        if (aliveTrCandidates.Count == 0) return -1;

        float bestDist = float.MaxValue;
        int bestAnySlot = -1;
        float bestSafeDist = float.MaxValue;
        int bestSafeSlot = -1;
        float currentDist = float.MaxValue;
        bool currentValidAndSafe = false;

        foreach (var c in aliveTrCandidates)
        {
            float d = MathF.Sqrt((c.X - bombX) * (c.X - bombX) + (c.Y - bombY) * (c.Y - bombY));
            if (d < bestDist)
            {
                bestDist = d;
                bestAnySlot = c.Slot;
            }
            if (!c.IsEnemyVisible && d < bestSafeDist)
            {
                bestSafeDist = d;
                bestSafeSlot = c.Slot;
            }
            if (c.Slot == currentRetrieverSlot && !c.IsEnemyVisible)
            {
                currentDist = d;
                currentValidAndSafe = true;
            }
        }

        float refMin = bestSafeSlot >= 0 ? bestSafeDist : bestDist;
        if (currentValidAndSafe && currentDist <= refMin + 200.0f)
        {
            return currentRetrieverSlot;
        }
        return bestSafeSlot >= 0 ? bestSafeSlot : bestAnySlot;
    }

    public static (float ForwardMove, float LeftMove) ComputeCounterStrafeUsercmdMoves(
        float vx,
        float vy,
        float eyeYawDeg,
        float speed2D,
        float maxSafeSpeed)
    {
        if (speed2D <= maxSafeSpeed || speed2D <= 1.0f)
            return (0f, 0f);

        float revX = -vx / speed2D;
        float revY = -vy / speed2D;
        float yawRad = eyeYawDeg * (MathF.PI / 180.0f);
        float fwdX = MathF.Cos(yawRad);
        float fwdY = MathF.Sin(yawRad);
        // Source 2 CBaseUserCmdPB.leftmove / BotControllerApi.StartUsercmdMovement(slot, forwardMove, leftMove): +left = (-sin, cos)
        float leftX = -MathF.Sin(yawRad);
        float leftY = MathF.Cos(yawRad);

        float forwardMove = (revX * fwdX + revY * fwdY) * 250.0f;
        float leftMove = (revX * leftX + revY * leftY) * 250.0f;
        return (forwardMove, leftMove);
    }

    public static bool ShouldAlertTeammateForTrade(float distToThreat, float radius, float? distToVictim = null, float victimRadius = 950f)
    {
        if (distToThreat <= radius) return true;
        return distToVictim.HasValue && distToVictim.Value <= victimRadius;
    }

    public void AlertTeammateTradeLegitimately(CCSPlayerController victim, MapProfileManager? mapProfile, long planVersion)
    {
        if (victim == null || !victim.IsValid) return;
        var victimPos = victim.PlayerPawn.Value?.AbsOrigin;
        if (victimPos == null) return;

        float now = Server.CurrentTime;
        int tick = Server.TickCount;
        var victimGround = new GroundOrigin(victimPos.X, victimPos.Y, victimPos.Z);
        string sectorId = mapProfile?.FindChokepointAt(victimPos.X, victimPos.Y, victimPos.Z)?.Id ?? string.Empty;

        var allPlayers = Utilities.GetPlayers();
        var candidates = allPlayers
            .Where(p => p != null && p.IsValid && p.IsBot && p.Team == victim.Team && p.Slot != victim.Slot)
            .Select(p =>
            {
                var pPawn = p.PlayerPawn.Value;
                var o = pPawn?.AbsOrigin;
                bool objLocked = _botStates.TryGetValue(p.Slot, out var st) && st.Priority >= BotOrderPriority.Absolute_PlantOrDefuse;
                bool inDuel = pPawn?.Bot?.IsEnemyVisible ?? false;
                return (
                    p.Slot,
                    p.Team,
                    o != null ? new GroundOrigin(o.X, o.Y, o.Z) : new GroundOrigin(0, 0, 0),
                    p.PawnIsAlive && o != null,
                    objLocked,
                    inDuel
                );
            })
            .ToList();

        var assignment = TradeAlertService.BuildTradeAlert(
            PerceptionService,
            victim.Slot,
            victim.Team,
            victimGround,
            sectorId,
            candidates,
            planVersion,
            now);

        if (assignment == null) return;

        var trader = allPlayers.FirstOrDefault(p => p != null && p.IsValid && p.Slot == assignment.TraderSlot && p.PawnIsAlive);
        var traderPawn = trader?.PlayerPawn.Value;
        if (trader == null || traderPawn?.AbsOrigin == null) return;

        var traderBot = traderPawn.Bot;
        bool traderDucked = (traderPawn.Flags & 2u) != 0u;
        var traderEye = new GroundOrigin(traderPawn.AbsOrigin.X, traderPawn.AbsOrigin.Y, traderPawn.AbsOrigin.Z).ToEyePosition(traderDucked);
        var aim = assignment.FrozenTargetPoint;

        // AUTH-02: Zero escrita direta em LookAtSpot/SafeTime/IsStopping fora do Arbitrator —
        // respeita AntiFlashLookOverride, IsDefuseLocked e leases V4/Canary via PublishIntent abaixo.
        if (MovementArbitrator.TrySanitizeLookAtTarget(aim, traderEye, false, out float safeX, out float safeY, out float safeZ))
        {
            Arbitrator.PublishIntent(new MovementIntent
            {
                BotSlot = trader.Slot,
                BotName = trader.PlayerName,
                GameTick = tick,
                CurrentTime = now,
                Source = MovementIntentSource.EmergencyFallback,
                Kind = MovementCommandKind.NavigateNavMesh,
                Reason = $"LegitimateTradeAlert_Incident_{assignment.IncidentId}",
                ExpiresAtTime = assignment.ExpiresAt,
                GoalX = aim.X,
                GoalY = aim.Y,
                GoalZ = victimPos.Z,
                ForceRepath = true,
                Hurry = true,
                IsStopping = false,
                LookX = safeX,
                LookY = safeY,
                LookZ = safeZ,
                LookDuration = 1.5f,
                LookTolerance = 5.0f
            });
            return;
        }

        Arbitrator.PublishIntent(new MovementIntent
        {
            BotSlot = trader.Slot,
            BotName = trader.PlayerName,
            GameTick = tick,
            CurrentTime = now,
            Source = MovementIntentSource.EmergencyFallback,
            Kind = MovementCommandKind.NavigateNavMesh,
            Reason = $"LegitimateTradeAlert_Incident_{assignment.IncidentId}",
            ExpiresAtTime = assignment.ExpiresAt,
            GoalX = aim.X,
            GoalY = aim.Y,
            GoalZ = victimPos.Z,
            ForceRepath = true,
            Hurry = true,
            IsStopping = false,
            LookX = null,
            LookY = null,
            LookZ = null,
            LookDuration = 1.5f,
            LookTolerance = 5.0f
        });
    }

    public void AlertNearbyTeammatesOfThreat(Vector threatPos, int victimSlot, CsTeam team, float radius = 1100f, Vector? victimPos = null, float victimRadius = 950f)
    {
        float now = Server.CurrentTime;
        int tick = Server.TickCount;
        var allPlayers = Utilities.GetPlayers();
        foreach (var p in allPlayers)
        {
            if (p == null || !p.IsValid || !p.IsBot || !p.PawnIsAlive || p.Team != team || p.Slot == victimSlot) continue;
            var pawn = p.PlayerPawn.Value;
            if (pawn?.AbsOrigin == null) continue;

            float distToThreat = (pawn.AbsOrigin - threatPos).Length();
            float? distToVictim = victimPos != null ? (pawn.AbsOrigin - victimPos).Length() : (float?)null;
            if (!ShouldAlertTeammateForTrade(distToThreat, radius, distToVictim, victimRadius)) continue;

            // AUTH-02: evita sobrescrever LookAtSpot/SafeTime/IsStopping diretamente (respeita AntiFlash, Defuse e leases V4/Canary).
            float lookZ = threatPos.Z + ContextualPreAimPlanner.DefaultStandingHeadOffset;
            if (MovementArbitrator.TrySanitizeLookAtTarget(
                    threatPos.X, threatPos.Y, lookZ,
                    pawn.AbsOrigin.X, pawn.AbsOrigin.Y, pawn.AbsOrigin.Z,
                    false, out _, out _, out float safeZ))
            {
                lookZ = safeZ;
            }

            if (_botStates.TryGetValue(p.Slot, out var state))
            {
                state.LookX = threatPos.X;
                state.LookY = threatPos.Y;
                state.LookZ = lookZ;
                state.TargetX = threatPos.X;
                state.TargetY = threatPos.Y;
                state.TargetZ = threatPos.Z;
                state.Stance = EngagementStance.AGGRESSIVE_POKE;
                state.Priority = BotOrderPriority.High_CombatFallback;
                state.HoldDurationRemaining = 0f;
                state.Hurry = true;
            }

            Arbitrator.PublishIntent(new MovementIntent
            {
                BotSlot = p.Slot,
                BotName = p.PlayerName,
                GameTick = tick,
                CurrentTime = now,
                Source = MovementIntentSource.EmergencyFallback,
                Kind = MovementCommandKind.NavigateNavMesh,
                Reason = "AlertNearbyTeammatesOfThreat_TradeFocus",
                ExpiresAtTime = now + 1.50f,
                GoalX = threatPos.X,
                GoalY = threatPos.Y,
                GoalZ = threatPos.Z,
                ForceRepath = true,
                Hurry = true,
                IsStopping = false,
                LookX = threatPos.X,
                LookY = threatPos.Y,
                LookZ = lookZ,
                LookDuration = 1.5f,
                LookTolerance = 5.0f
            });
        }
    }

    public static bool HasUtilityDefIndexInInventory(CCSPlayerController controller, int weaponDefIndex)
    {
        var weapons = controller.PlayerPawn.Value?.WeaponServices?.MyWeapons;
        if (weapons == null) return false;
        foreach (var handle in weapons)
        {
            var w = handle.Value;
            if (w == null || !w.IsValid) continue;
            try
            {
                int def = (int)w.AttributeManager.Item.ItemDefinitionIndex;
                if (UtilityLineupCatalog.IsWeaponDefMatchUtility(def, weaponDefIndex))
                    return true;
            }
            catch { }
        }
        return false;
    }

    public static string DefIndexToUtilityKind(int weaponDefIndex) => weaponDefIndex switch
    {
        43 => "flashbang",
        44 => "hegrenade",
        45 => "smoke",
        46 or 48 => "molotov",
        47 => "decoy",
        _ => "unknown"
    };

    public void CancelPendingUtilityForSlot(int slot, string reason)
    {
        UtilityTaskCoordinator.CancelTaskForSlot(slot, DeterministicUtilityThrowCoordinator.ClassifyRejection(reason), reason, restoreNav: false, isLegitimateCancel: true);
        UtilityThrowCoordinator.CancelThrowForSlot(slot, reason, restoreWeapon: false);
        if (_activeThrowTokens.TryRemove(slot, out var tok))
        {
            tok.AdvanceTo(UtilityExecutionStage.Aborted, Server.CurrentTime, reason);
            UtilityLifecycle.CancelReservation(tok.ReservationId, reason);
        }
        UtilityLifecycle.CancelPendingByThrower(slot, reason);
        SupportFlash.CancelForThrower(slot);
    }

    public void ThrowUtility(CCSPlayerController controller, int weaponDefIndex, Vector target)
    {
        ThrowUtility(controller, weaponDefIndex, target.X, target.Y, target.Z);
    }

    public void ThrowUtility(CCSPlayerController controller, int weaponDefIndex, float? aimX = null, float? aimY = null, float? aimZ = null)
    {
        TryThrowUtility(controller, weaponDefIndex, aimX, aimY, aimZ, "BotLocomotionDriver.ThrowUtility", out _, out _, out _, out _);
    }

    public bool TryThrowUtility(
        CCSPlayerController controller,
        int weaponDefIndex,
        float? aimX,
        float? aimY,
        float? aimZ,
        string callerSource,
        out string taskId,
        out string reservationId,
        out UtilityThrowRejectionReason rejectCategory,
        out string rejectDetail)
    {
        taskId = string.Empty;
        reservationId = string.Empty;
        if (controller == null || !controller.IsValid || !controller.PawnIsAlive)
        {
            rejectCategory = UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID;
            rejectDetail = "ControllerInvalidOrDead";
            return false;
        }

        bool accepted = UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
            controller.Slot,
            weaponDefIndex,
            aimX,
            aimY,
            aimZ,
            callerSource,
            out taskId,
            out rejectCategory,
            out rejectDetail);

        if (accepted)
        {
            UtilityTaskCoordinator.TryGetActiveTaskIdentifiers(controller.Slot, out var activeTaskId, out reservationId);
            if (string.IsNullOrEmpty(taskId)) taskId = activeTaskId;
        }

        return accepted;
    }

    public static bool IsGrenadeWeapon(string weaponName)
    {
        if (string.IsNullOrEmpty(weaponName)) return false;
        return weaponName.Contains("grenade", StringComparison.OrdinalIgnoreCase) ||
               weaponName.Contains("flashbang", StringComparison.OrdinalIgnoreCase) ||
               weaponName.Contains("molotov", StringComparison.OrdinalIgnoreCase) ||
               weaponName.Contains("incgrenade", StringComparison.OrdinalIgnoreCase) ||
               weaponName.Contains("decoy", StringComparison.OrdinalIgnoreCase);
    }

    public void CheckGrenadeEquipWatchdog(CCSPlayerController controller, float currentTime)
    {
        if (controller == null || !controller.IsValid || !controller.PawnIsAlive) return;
        int slot = controller.Slot;
        if (UtilityThrowCoordinator.IsSlotActive(slot) || UtilityTaskCoordinator.IsSlotBrakingOrThrowing(slot)) return;
        var pawn = controller.PlayerPawn.Value;
        var activeWeapon = pawn?.WeaponServices?.ActiveWeapon.Value;
        string wName = activeWeapon?.DesignerName ?? "";

        // AUTH-03: Só consulta o gate com efeito colateral imediatamente antes de uma tentativa REAL de escrita de arma.
        if (string.IsNullOrEmpty(wName))
        {
            if (pawn != null && !pawn.IsDefusing &&
                WeaponAuthorityGate.TryAuthorizeWrite(slot, "BOT_LOCOMOTION_GRENADE_WATCHDOG", true, Server.TickCount, "empty_active_weapon_recovery"))
            {
                ForceEquipBestFirearm(controller, "BOT_LOCOMOTION_GRENADE_WATCHDOG", authorizationChecked: true);
            }
            _grenadeHoldStartTime.TryRemove(slot, out _);
            return;
        }

        bool isKnife = wName.Contains("knife", StringComparison.OrdinalIgnoreCase) || wName.Contains("bayonet", StringComparison.OrdinalIgnoreCase);
        if (isKnife && (_isBombPlanted || (currentTime - RoundStartTime >= 10.0f) || RoundTimeRemaining <= 105.0f))
        {
            if (!WeaponAuthorityGate.TryAuthorizeWrite(slot, "BOT_LOCOMOTION_GRENADE_WATCHDOG", false, Server.TickCount, $"knife_watchdog_w={wName}"))
            {
                return;
            }
            if (IsOpeningCanaryActiveSlot?.Invoke(slot) == true && !_isBombPlanted)
            {
                int rnd = GetCurrentRoundId?.Invoke() ?? 1;
                if (LeaseManager == null || !LeaseManager.AllowCompetingWriter(rnd, slot, Server.TickCount, "BotLocomotionDriver.CheckGrenadeEquipWatchdog", "ForceEquipBestFirearmOnKnife"))
                {
                    return;
                }
            }
            ForceEquipBestFirearm(controller, "BOT_LOCOMOTION_GRENADE_WATCHDOG", authorizationChecked: true);
            return;
        }

        bool isGrenade = IsGrenadeWeapon(wName);
        if (isGrenade)
        {
            bool wasHurtRecently = _lastHurtTime.TryGetValue(slot, out float hTime) && (currentTime - hTime) <= 3.0f;
            if (!_grenadeHoldStartTime.TryGetValue(slot, out float gStart))
            {
                _grenadeHoldStartTime[slot] = currentTime;
            }
            else
            {
                float heldTime = currentTime - gStart;
                bool enemyVisible = pawn?.Bot?.IsEnemyVisible ?? false;

                if (heldTime >= 2.0f || enemyVisible || wasHurtRecently)
                {
                    bool isCombatEmergency = enemyVisible || wasHurtRecently;
                    if (!WeaponAuthorityGate.TryAuthorizeWrite(slot, "BOT_LOCOMOTION_GRENADE_WATCHDOG", isCombatEmergency, Server.TickCount, $"grenade_watchdog_w={wName},held={heldTime:F2}s,vis={enemyVisible},hurt={wasHurtRecently}"))
                    {
                        return;
                    }
                    ForceEquipBestFirearm(controller, "BOT_LOCOMOTION_GRENADE_WATCHDOG", authorizationChecked: true);

                    if (heldTime >= 2.8f || enemyVisible || wasHurtRecently)
                    {
                        _grenadeHoldStartTime.TryRemove(slot, out _);
                    }
                }
            }
        }
        else
        {
            _grenadeHoldStartTime.TryRemove(slot, out _);
        }
    }

    public void CheckGrenadeHurtWatchdog(CCSPlayerController controller)
    {
        if (controller == null || !controller.IsValid || !controller.PawnIsAlive) return;
        _lastHurtTime[controller.Slot] = Server.CurrentTime;
        bool cancelledTask = UtilityTaskCoordinator.CancelTaskForSlot(controller.Slot, UtilityThrowRejectionReason.COMBAT_INTERRUPTION, "PlayerHurtDuringThrow", restoreNav: true, isLegitimateCancel: true);
        bool cancelledThrow = UtilityThrowCoordinator.CancelThrowForSlot(controller.Slot, "PlayerHurtDuringThrow", restoreWeapon: true);

        var pawn = controller.PlayerPawn.Value;
        var activeWeapon = pawn?.WeaponServices?.ActiveWeapon.Value;
        string wName = activeWeapon?.DesignerName ?? "";
        if (IsGrenadeWeapon(wName) || string.IsNullOrEmpty(wName))
        {
            if (!cancelledTask && !cancelledThrow &&
                WeaponAuthorityGate.TryAuthorizeWrite(controller.Slot, "BOT_LOCOMOTION_HURT_WATCHDOG", true, Server.TickCount, $"hurt_watchdog_w={wName}"))
            {
                ForceEquipBestFirearm(controller, "BOT_LOCOMOTION_HURT_WATCHDOG", authorizationChecked: true);
            }
            _grenadeHoldStartTime.TryRemove(controller.Slot, out _);
        }
    }

    public void ForceSwitchToBestCombatWeapon(CCSPlayerController controller)
    {
        ForceEquipBestFirearm(controller, "BOT_LOCOMOTION_FORCE_SWITCH", authorizationChecked: false, isCombatEmergency: true);
    }

    public void ForceEquipKnifeForCanary(CCSPlayerController bot)
    {
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return;
        // AUTH-03 / Regra 7: um único mecanismo de troca (sem dupla escrita SwitchBotWeapon + slot3).
        var api = BotApi;
        if (api != null)
        {
            api.SwitchBotWeapon(bot.Slot, 9001);
        }
        else
        {
            bot.ExecuteClientCommand("slot3");
        }
    }

    public void ForceEquipBestFirearm(
        CCSPlayerController bot,
        string writerId = "UNKNOWN_WRITER",
        bool authorizationChecked = false,
        bool isCombatEmergency = false)
    {
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return;

        bool writeAuthorized = authorizationChecked;
        if (!writeAuthorized)
        {
            writeAuthorized = TryAuthorizeWeaponWrite(bot.Slot, writerId, isCombatEmergency);
            if (!writeAuthorized)
            {
                Telemetry.MovementWriteAudit.RecordForceEquipRequest(bot.Slot, writerId, authorizationChecked: false, "BotLocomotionDriver.ForceEquipBestFirearm_Suppressed");
                return;
            }
        }

        Telemetry.MovementWriteAudit.RecordForceEquipRequest(bot.Slot, writerId, authorizationChecked: writeAuthorized, "BotLocomotionDriver.ForceEquipBestFirearm");
        var pawn = bot.PlayerPawn.Value;
        if (pawn?.WeaponServices?.MyWeapons == null) return;

        ushort? primaryDefIndex = null;
        ushort? secondaryDefIndex = null;

        foreach (var handle in pawn.WeaponServices.MyWeapons)
        {
            var w = handle.Value;
            if (w == null || !w.IsValid || string.IsNullOrEmpty(w.DesignerName)) continue;
            string dName = w.DesignerName;

            if (CombatAdapter.IsPrimaryWeapon(dName))
            {
                primaryDefIndex = (ushort)w.AttributeManager.Item.ItemDefinitionIndex;
                break;
            }
            else if (CombatAdapter.IsSecondaryWeapon(dName) && !secondaryDefIndex.HasValue)
            {
                secondaryDefIndex = (ushort)w.AttributeManager.Item.ItemDefinitionIndex;
            }
        }

        ushort? targetDef = primaryDefIndex ?? secondaryDefIndex;
        if (targetDef.HasValue)
        {
            var api = BotApi;
            bool activeWeaponMissing = pawn.WeaponServices.ActiveWeapon.Value == null;
            if (api != null && !activeWeaponMissing)
            {
                api.SwitchBotWeapon(bot.Slot, (int)targetDef.Value);
            }
            else if (api != null)
            {
                api.SwitchBotWeapon(bot.Slot, (int)targetDef.Value);
                bot.ExecuteClientCommand(primaryDefIndex.HasValue ? "slot1" : "slot2");
            }
            else
            {
                bot.ExecuteClientCommand(primaryDefIndex.HasValue ? "slot1" : "slot2");
            }
        }
    }

    private readonly Dictionary<CsTeam, CsBotManager.Domain.ResolvedSite> _lastResolvedSiteByTeam = new();

    private CsBotManager.Domain.ResolvedSite ResolveTeamTargetSite(CsTeam team)
    {
        if (_isBombPlanted && _bombPosition != null)
        {
            var plantedSite = CsBotManager.Tactics.MapSiteResolver.ResolveSiteCodeOnly(
                MapProfileManager?.FindChokepointAt(_bombPosition.X, _bombPosition.Y, _bombPosition.Z)?.AssociatedBomb);
            if (plantedSite is CsBotManager.Domain.ResolvedSite.A or CsBotManager.Domain.ResolvedSite.B)
            {
                _lastResolvedSiteByTeam[team] = plantedSite;
                return plantedSite;
            }
        }

        var plan = _plugin?.GetIsolatedPlanForTeam(team) ?? _plugin?.CurrentPlan;
        var resolved = CsBotManager.Tactics.MapSiteResolver.ResolveFromTacticIdOrOrder(
            plan?.SelectedTactic ?? plan?.TacticName,
            plan?.CurrentTargetSite,
            null,
            MapProfileManager);
        if (resolved is CsBotManager.Domain.ResolvedSite.A or CsBotManager.Domain.ResolvedSite.B)
        {
            _lastResolvedSiteByTeam[team] = resolved;
            return resolved;
        }
        return _lastResolvedSiteByTeam.TryGetValue(team, out var lastValid) ? lastValid : CsBotManager.Domain.ResolvedSite.Unknown;
    }

    private readonly ConcurrentDictionary<string, (float MinX, float MinY, float MaxX, float MaxY, float CenterZ)> _cachedBombTargetBounds = new(StringComparer.OrdinalIgnoreCase);
    private string _cachedBombTargetMap = string.Empty;

    private bool TryClampPlantCoordIntoLiveBombTarget(string site, float tx, float ty, float tz, out float outX, out float outY, out float outZ)
    {
        outX = tx; outY = ty; outZ = tz;
        try
        {
            string mapName = Server.MapName ?? string.Empty;
            if (!string.Equals(_cachedBombTargetMap, mapName, StringComparison.OrdinalIgnoreCase) || _cachedBombTargetBounds.IsEmpty)
            {
                _cachedBombTargetBounds.Clear();
                var zoneA = MapProfileManager?.GetPlantZone("A");
                var zoneB = MapProfileManager?.GetPlantZone("B");
                foreach (var ent in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("func_bomb_target"))
                {
                    if (ent == null || !ent.IsValid || ent.AbsOrigin == null || ent.Collision == null) continue;
                    var o = ent.AbsOrigin;
                    var mins = ent.Collision.Mins;
                    var maxs = ent.Collision.Maxs;
                    if (mins == null || maxs == null) continue;
                    float minX = o.X + mins.X, maxX = o.X + maxs.X;
                    float minY = o.Y + mins.Y, maxY = o.Y + maxs.Y;
                    if ((maxX - minX) < 30f || (maxY - minY) < 30f) continue;
                    float cx = (minX + maxX) * 0.5f, cy = (minY + maxY) * 0.5f;
                    float cz = o.Z + (mins.Z + maxs.Z) * 0.5f;
                    float dA = zoneA != null ? MathF.Sqrt((cx - zoneA.Center.X) * (cx - zoneA.Center.X) + (cy - zoneA.Center.Y) * (cy - zoneA.Center.Y)) : MathF.Abs(cx - (-400f)) + MathF.Abs(cy - (-2100f));
                    float dB = zoneB != null ? MathF.Sqrt((cx - zoneB.Center.X) * (cx - zoneB.Center.X) + (cy - zoneB.Center.Y) * (cy - zoneB.Center.Y)) : MathF.Abs(cx - (-1800f)) + MathF.Abs(cy - 300f);
                    string code = dB < dA ? "B" : "A";
                    _cachedBombTargetBounds[code] = (minX, minY, maxX, maxY, cz);
                }
                if (!_cachedBombTargetBounds.IsEmpty)
                {
                    _cachedBombTargetMap = mapName;
                }
            }
            if (_cachedBombTargetBounds.TryGetValue(site, out var b))
            {
                ClampPlantTargetIntoTriggerBounds(tx, ty, b.MinX, b.MinY, b.MaxX, b.MaxY, 24.0f, out outX, out outY);
                outZ = MathF.Abs(tz - b.CenterZ) <= 96f ? tz : b.CenterZ;
                if (NavMeshGraph.Default != null)
                {
                    var proj = NavMeshGraph.Default.ProjectPoint(outX, outY, outZ, 64.0f);
                    if (proj.IsValid &&
                        proj.ProjectedX >= b.MinX && proj.ProjectedX <= b.MaxX &&
                        proj.ProjectedY >= b.MinY && proj.ProjectedY <= b.MaxY)
                    {
                        outX = proj.ProjectedX;
                        outY = proj.ProjectedY;
                        outZ = proj.ProjectedZ;
                    }
                }
                return true;
            }
        }
        catch { }
        return false;
    }

    internal string GetBombTargetBoundsDiagnostic()
    {
        if (_cachedBombTargetBounds.IsEmpty) return $"map={_cachedBombTargetMap} count=0";
        var parts = _cachedBombTargetBounds
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => $"{kv.Key}:[{kv.Value.MinX:F0}..{kv.Value.MaxX:F0},{kv.Value.MinY:F0}..{kv.Value.MaxY:F0},z={kv.Value.CenterZ:F0}]");
        return $"map={_cachedBombTargetMap} count={_cachedBombTargetBounds.Count} {string.Join(" ", parts)}";
    }

    private Vector GetPlantZoneCoordinate(CsBotManager.Domain.ResolvedSite site)
    {
        string code = site == CsBotManager.Domain.ResolvedSite.B ? "B" : "A";
        var zone = MapProfileManager?.GetPlantZone(code);
        if (zone != null)
        {
            return new Vector(zone.Center.X, zone.Center.Y, zone.Center.Z);
        }
        return code == "B" ? new Vector(-1800.0f, 300.0f, -160.0f) : new Vector(-400.0f, -2100.0f, -170.0f);
    }

}
