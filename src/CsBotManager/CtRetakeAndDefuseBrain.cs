using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Utility;

namespace CsBotManager;

public enum C4SmokeCoverageState
{
    NONE = 0,
    REQUESTED = 1,
    THROWN = 2,
    DETONATED_NEAR_BOMB = 3,
    ACTIVE_COVERAGE = 4,
    EXPIRED = 5,
    FAILED = 6
}

public sealed class C4SmokeCoverageRecord
{
    public C4SmokeCoverageState State { get; set; } = C4SmokeCoverageState.NONE;
    public int SmokerSlot { get; set; } = -1;
    public string ReservationId { get; set; } = string.Empty;
    public string TaskId { get; set; } = string.Empty;
    public string ThrowId { get; set; } = string.Empty;
    public int ProjectileId { get; set; } = 0;
    public string DetonationEvent { get; set; } = string.Empty;
    public int BombEntityId { get; set; } = 0;
    public float BombX { get; set; }
    public float BombY { get; set; }
    public float BombZ { get; set; }
    public float RequestedAt { get; set; } = -100f;
    public float ThrownAt { get; set; } = -100f;
    public float DetonatedAt { get; set; } = -100f;
    public float ActiveCoverageSince { get; set; } = -100f;
    public float ExpiredAt { get; set; } = -100f;
    public float FailedAt { get; set; } = -100f;
    public float RetryAllowedAt { get; set; } = -100f;
    public int AttemptCount { get; set; } = 0;
    public string FailureReason { get; set; } = string.Empty;
    public float? LastDetonationDistance2D { get; set; }
    public float? LastDetonationDeltaZ { get; set; }
}

/// <summary>
/// T6: Máquina de estados causal para smoke na C4 durante retake/defuse.
/// Nunca assume cobertura apenas porque um lançamento foi solicitado ou um temporizador expirou.
/// Confirma cobertura somente após EventSmokegrenadeDetonate real com vínculo causal válido,
/// proximidade adequada da C4 e expansão efetiva da nuvem.
/// </summary>
public sealed class C4SmokeCoverageTracker
{
    public const float MaxCoverageDistance2DUnits = 165.0f;
    public const float MaxCoverageDeltaZUnits = 96.0f;
    public const float BloomConfirmationDelaySeconds = 0.35f;
    public const float MaxSmokeLifetimeSeconds = 18.0f;
    public const float RetryBackoffSeconds = 2.0f;
    public const float PendingRequestTimeoutSeconds = 5.5f;
    public const float PendingFlightTimeoutSeconds = 6.5f;
    public const int MaxAttemptsPerBomb = 3;

    private readonly object _gate = new();
    private readonly C4SmokeCoverageRecord _current = new();

    public C4SmokeCoverageState State
    {
        get { lock (_gate) return _current.State; }
    }

    public C4SmokeCoverageRecord GetSnapshot()
    {
        lock (_gate)
        {
            return new C4SmokeCoverageRecord
            {
                State = _current.State,
                SmokerSlot = _current.SmokerSlot,
                ReservationId = _current.ReservationId,
                TaskId = _current.TaskId,
                ThrowId = _current.ThrowId,
                ProjectileId = _current.ProjectileId,
                DetonationEvent = _current.DetonationEvent,
                BombEntityId = _current.BombEntityId,
                BombX = _current.BombX,
                BombY = _current.BombY,
                BombZ = _current.BombZ,
                RequestedAt = _current.RequestedAt,
                ThrownAt = _current.ThrownAt,
                DetonatedAt = _current.DetonatedAt,
                ActiveCoverageSince = _current.ActiveCoverageSince,
                ExpiredAt = _current.ExpiredAt,
                FailedAt = _current.FailedAt,
                RetryAllowedAt = _current.RetryAllowedAt,
                AttemptCount = _current.AttemptCount,
                FailureReason = _current.FailureReason,
                LastDetonationDistance2D = _current.LastDetonationDistance2D,
                LastDetonationDeltaZ = _current.LastDetonationDeltaZ
            };
        }
    }

    public void ResetForRound()
    {
        lock (_gate)
        {
            _current.State = C4SmokeCoverageState.NONE;
            _current.SmokerSlot = -1;
            _current.ReservationId = string.Empty;
            _current.TaskId = string.Empty;
            _current.ThrowId = string.Empty;
            _current.ProjectileId = 0;
            _current.DetonationEvent = string.Empty;
            _current.BombEntityId = 0;
            _current.BombX = 0f;
            _current.BombY = 0f;
            _current.BombZ = 0f;
            _current.RequestedAt = -100f;
            _current.ThrownAt = -100f;
            _current.DetonatedAt = -100f;
            _current.ActiveCoverageSince = -100f;
            _current.ExpiredAt = -100f;
            _current.FailedAt = -100f;
            _current.RetryAllowedAt = -100f;
            _current.AttemptCount = 0;
            _current.FailureReason = string.Empty;
            _current.LastDetonationDistance2D = null;
            _current.LastDetonationDeltaZ = null;
        }
    }

    public void AdvanceClock(float now)
    {
        lock (_gate)
        {
            AdvanceClockLocked(now);
        }
    }

    private void AdvanceClockLocked(float now)
    {
        switch (_current.State)
        {
            case C4SmokeCoverageState.REQUESTED:
                if (_current.RequestedAt > -50f && (now - _current.RequestedAt) > PendingRequestTimeoutSeconds)
                {
                    MarkFailedLocked("RequestTimedOutBeforeRelease", now, clearPendingIds: true);
                }
                break;

            case C4SmokeCoverageState.THROWN:
                // Nunca assume cobertura porque o temporizador expirou!
                if (_current.ThrownAt > -50f && (now - _current.ThrownAt) > PendingFlightTimeoutSeconds)
                {
                    MarkFailedLocked("ThrownWithoutConfirmedDetonation", now, clearPendingIds: true);
                }
                break;

            case C4SmokeCoverageState.DETONATED_NEAR_BOMB:
                if (_current.DetonatedAt > -50f)
                {
                    float elapsed = now - _current.DetonatedAt;
                    if (elapsed > MaxSmokeLifetimeSeconds)
                    {
                        _current.State = C4SmokeCoverageState.EXPIRED;
                        _current.ExpiredAt = now;
                    }
                    else if (elapsed >= BloomConfirmationDelaySeconds)
                    {
                        _current.State = C4SmokeCoverageState.ACTIVE_COVERAGE;
                        _current.ActiveCoverageSince = now;
                    }
                }
                break;

            case C4SmokeCoverageState.ACTIVE_COVERAGE:
                if (_current.DetonatedAt > -50f && (now - _current.DetonatedAt) > MaxSmokeLifetimeSeconds)
                {
                    _current.State = C4SmokeCoverageState.EXPIRED;
                    _current.ExpiredAt = now;
                }
                break;
        }
    }

    public bool CanAttemptSmokeRequest(float now, out string blockReason)
    {
        lock (_gate)
        {
            AdvanceClockLocked(now);
            if (_current.State is C4SmokeCoverageState.DETONATED_NEAR_BOMB or C4SmokeCoverageState.ACTIVE_COVERAGE)
            {
                blockReason = "AlreadyCovered";
                return false;
            }
            if (_current.State is C4SmokeCoverageState.REQUESTED or C4SmokeCoverageState.THROWN)
            {
                blockReason = $"AlreadyInFlight({_current.State})";
                return false;
            }
            if (_current.AttemptCount >= MaxAttemptsPerBomb)
            {
                blockReason = "MaxAttemptsReached";
                return false;
            }
            if (now < _current.RetryAllowedAt)
            {
                blockReason = "RetryBackoffActive";
                return false;
            }
            blockReason = "Eligible";
            return true;
        }
    }

    public bool IsActiveCoverageConfirmed(float now)
    {
        lock (_gate)
        {
            AdvanceClockLocked(now);
            return _current.State == C4SmokeCoverageState.ACTIVE_COVERAGE;
        }
    }

    public void RecordRequestAccepted(
        int smokerSlot,
        string taskId,
        string reservationId,
        int bombEntityId,
        float bombX,
        float bombY,
        float bombZ,
        float now)
    {
        lock (_gate)
        {
            _current.State = C4SmokeCoverageState.REQUESTED;
            _current.SmokerSlot = smokerSlot;
            _current.TaskId = taskId ?? string.Empty;
            _current.ReservationId = reservationId ?? string.Empty;
            _current.ThrowId = string.Empty;
            _current.ProjectileId = 0;
            _current.DetonationEvent = string.Empty;
            _current.BombEntityId = bombEntityId;
            _current.BombX = bombX;
            _current.BombY = bombY;
            _current.BombZ = bombZ;
            _current.RequestedAt = now;
            _current.ThrownAt = -100f;
            _current.DetonatedAt = -100f;
            _current.ActiveCoverageSince = -100f;
            _current.ExpiredAt = -100f;
            _current.FailedAt = -100f;
            _current.FailureReason = string.Empty;
            _current.LastDetonationDistance2D = null;
            _current.LastDetonationDeltaZ = null;
            _current.AttemptCount++;
        }
    }

    public void RecordRequestRejected(int smokerSlot, int bombEntityId, string reason, float now)
    {
        lock (_gate)
        {
            _current.BombEntityId = bombEntityId;
            _current.SmokerSlot = smokerSlot;
            _current.AttemptCount++;
            MarkFailedLocked($"RequestRejected:{reason}", now, clearPendingIds: true);
        }
    }

    public bool RecordTaskCancelled(string? taskId, string? reservationId, int slot, string reason, float now)
    {
        lock (_gate)
        {
            if (_current.State != C4SmokeCoverageState.REQUESTED) return false;
            if (!MatchesPendingRequestLocked(slot, taskId, reservationId)) return false;

            MarkFailedLocked($"CancelledBeforeRelease:{reason}", now, clearPendingIds: true);
            return true;
        }
    }

    public bool RecordSmokerDied(int deadSlot, float now)
    {
        lock (_gate)
        {
            // Se o bot morre ANTES do release (REQUESTED), limpa pendência e aplica backoff curto.
            // Se já lançou (THROWN), o projétil segue no ar até detonar ou expirar voo!
            if (_current.State != C4SmokeCoverageState.REQUESTED || _current.SmokerSlot != deadSlot)
            {
                return false;
            }
            MarkFailedLocked("SmokerDiedBeforeRelease", now, clearPendingIds: true);
            return true;
        }
    }

    public bool RecordGrenadeThrown(int slot, string? taskId, string? reservationId, string? throwId, float now)
    {
        lock (_gate)
        {
            AdvanceClockLocked(now);
            if (_current.State != C4SmokeCoverageState.REQUESTED) return false;
            if (!MatchesPendingRequestLocked(slot, taskId, reservationId)) return false;

            _current.State = C4SmokeCoverageState.THROWN;
            _current.ThrownAt = now;
            if (!string.IsNullOrEmpty(taskId)) _current.TaskId = taskId;
            if (!string.IsNullOrEmpty(reservationId)) _current.ReservationId = reservationId;
            _current.ThrowId = !string.IsNullOrEmpty(throwId) ? throwId : $"throw_c4_{slot}_{_current.AttemptCount}";
            return true;
        }
    }

    public bool RecordSmokeDetonated(
        int? throwerSlot,
        int projectileId,
        float detX,
        float detY,
        float detZ,
        float now,
        string? linkedTaskId = null,
        string? linkedReservationId = null,
        string? linkedThrowId = null)
    {
        lock (_gate)
        {
            AdvanceClockLocked(now);
            if (_current.State != C4SmokeCoverageState.THROWN)
            {
                return false;
            }

            // Associação causal obrigatória: TaskId/ReservationId/ThrowId ou lançador compatível na janela de voo
            bool causalMatch = false;
            if (!string.IsNullOrEmpty(linkedTaskId) && !string.IsNullOrEmpty(_current.TaskId))
            {
                causalMatch = string.Equals(linkedTaskId, _current.TaskId, StringComparison.OrdinalIgnoreCase);
            }
            else if (!string.IsNullOrEmpty(linkedReservationId) && !string.IsNullOrEmpty(_current.ReservationId))
            {
                causalMatch = string.Equals(linkedReservationId, _current.ReservationId, StringComparison.OrdinalIgnoreCase);
            }
            else if (!string.IsNullOrEmpty(linkedThrowId) && !string.IsNullOrEmpty(_current.ThrowId))
            {
                causalMatch = string.Equals(linkedThrowId, _current.ThrowId, StringComparison.OrdinalIgnoreCase);
            }
            else if (throwerSlot.HasValue && throwerSlot.Value == _current.SmokerSlot && (now - _current.ThrownAt) <= PendingFlightTimeoutSeconds)
            {
                causalMatch = true;
            }

            if (!causalMatch) return false;

            float dx = detX - _current.BombX;
            float dy = detY - _current.BombY;
            float dist2D = MathF.Sqrt(dx * dx + dy * dy);
            float dz = MathF.Abs(detZ - _current.BombZ);

            _current.ProjectileId = projectileId;
            _current.LastDetonationDistance2D = MathF.Round(dist2D, 1);
            _current.LastDetonationDeltaZ = MathF.Round(dz, 1);
            _current.DetonationEvent = $"EventSmokegrenadeDetonate(entity={projectileId},bomb={_current.BombEntityId},dist2D={dist2D:F1},dz={dz:F1},t={now:F2})";

            if (dist2D <= MaxCoverageDistance2DUnits && dz <= MaxCoverageDeltaZUnits)
            {
                _current.State = C4SmokeCoverageState.DETONATED_NEAR_BOMB;
                _current.DetonatedAt = now;
                _current.FailureReason = string.Empty;
                return true;
            }

            // Smoke detonou longe da C4 -> NÃO marca como coberta!
            MarkFailedLocked($"DetonatedFarFromBomb(dist2D={dist2D:F1},dz={dz:F1})", now, clearPendingIds: false);
            return false;
        }
    }

    public bool RecordSmokeExpired(int projectileId, float now)
    {
        lock (_gate)
        {
            if (_current.State is not (C4SmokeCoverageState.DETONATED_NEAR_BOMB or C4SmokeCoverageState.ACTIVE_COVERAGE))
            {
                return false;
            }
            if (projectileId > 0 && _current.ProjectileId > 0 && projectileId != _current.ProjectileId)
            {
                return false;
            }
            _current.State = C4SmokeCoverageState.EXPIRED;
            _current.ExpiredAt = now;
            return true;
        }
    }

    private bool MatchesPendingRequestLocked(int slot, string? taskId, string? reservationId)
    {
        if (!string.IsNullOrEmpty(taskId) && !string.IsNullOrEmpty(_current.TaskId))
            return string.Equals(taskId, _current.TaskId, StringComparison.OrdinalIgnoreCase);
        if (!string.IsNullOrEmpty(reservationId) && !string.IsNullOrEmpty(_current.ReservationId))
            return string.Equals(reservationId, _current.ReservationId, StringComparison.OrdinalIgnoreCase);
        return _current.SmokerSlot == slot;
    }

    private void MarkFailedLocked(string reason, float now, bool clearPendingIds)
    {
        _current.State = C4SmokeCoverageState.FAILED;
        _current.FailedAt = now;
        _current.FailureReason = reason;
        _current.RetryAllowedAt = now + RetryBackoffSeconds;
        if (clearPendingIds)
        {
            _current.SmokerSlot = -1;
            _current.TaskId = string.Empty;
            _current.ReservationId = string.Empty;
            _current.ThrowId = string.Empty;
        }
    }
}

public enum DefuseAction
{
    Undecided = 0,
    NormalStick = 1,
    SmokeTapAndStepOut = 2,
    ClassicFakeTapAndBait = 3,
    HalfDefuseBait = 4,
    CriticalColdStick = 5,
    SaveInstead = 6
}

public sealed record DefuseClockDecision(
    float RequiredDefuseTimeSeconds,
    float TravelTimeSeconds,
    float SlackSeconds,
    bool IsDefusePossible,
    bool CanClassicTapFake,
    bool CanHalfDefuseFake,
    bool MustSave);

public class CtRetakeAndDefuseBrain
{
    private readonly CsBotManagerPlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly RoleManager _roleManager;
    private readonly BotLocomotionDriver _locomotionDriver;

    private readonly Random _random = new();

    // Estado do Retake atual (T6: rastreamento causal real da smoke na C4)
    public C4SmokeCoverageTracker SmokeCoverage { get; } = new();
    private bool _isFakeDefuseInProgress = false;
    private DefuseAction _chosenDefuseAction = DefuseAction.Undecided;
    private float _defuseStartTime = 0.0f;
    private int _defusingBotSlot = -1;
    private bool _lastDecidedHasKit = false;
    private int _attemptGeneration = 0;
    private int _fakeAttemptsUsed = 0;
    private readonly HashSet<int> _saveInsteadSlots = new();

    // Prioridade Inteligente de Defuse (Módulo 2)
    private int _blockedDefuserSlot = -1;
    private int _priorityKitCarrierSlot = -1;

    // T6: HasSmokedC4 só é true quando há cobertura ativa confirmada (nunca no pedido!)
    public bool HasSmokedC4 => SmokeCoverage.State == C4SmokeCoverageState.ACTIVE_COVERAGE;
    public C4SmokeCoverageState SmokeCoverageState => SmokeCoverage.State;
    public bool IsFakeDefuseInProgress => _isFakeDefuseInProgress;
    public DefuseAction CurrentDefuseAction => _chosenDefuseAction;
    public int DefusingBotSlot => _defusingBotSlot;
    public int BlockedDefuserSlot => _blockedDefuserSlot;
    public int PriorityKitCarrierSlot => _priorityKitCarrierSlot;
    public int AttemptGeneration => _attemptGeneration;
    public int FakeAttemptsUsed => _fakeAttemptsUsed;
    public bool IsSlotSaveInstead(int slot) => _saveInsteadSlots.Contains(slot);

    /// <summary>
    /// Garante propriedade única do defuse (evita dois CTs próximos alternando OnDefuseTapped e
    /// cancelando o IN_USE um do outro até a bomba explodir).
    /// </summary>
    public static bool CanClaimDefuseOwnership(
        int currentOwnerSlot,
        int candidateSlot,
        bool currentOwnerAlive,
        bool candidateHasKit,
        bool currentOwnerHasKit,
        int blockedSlot)
    {
        if (candidateSlot == blockedSlot) return false;
        if (currentOwnerSlot == -1 || !currentOwnerAlive) return true;
        if (currentOwnerSlot == candidateSlot) return true;
        return candidateHasKit && !currentOwnerHasKit;
    }

    /// <summary>
    /// Limita o fake defuse a no máximo 1 tentativa por round e apenas com TR vivo.
    /// </summary>
    public static bool ShouldAllowFakeDefuse(int aliveTrs, int fakeAttemptsUsed, bool canClassicTapFake)
    {
        return aliveTrs > 0 && fakeAttemptsUsed < 1 && canClassicTapFake;
    }

    public void ReleaseOwnerIfDeadOrInvalid(Func<int, bool> isSlotAliveAndValid)
    {
        if (_defusingBotSlot != -1 && !isSlotAliveAndValid(_defusingBotSlot))
        {
            _defusingBotSlot = -1;
            _chosenDefuseAction = DefuseAction.Undecided;
            _isFakeDefuseInProgress = false;
            _lastDecidedHasKit = false;
            _attemptGeneration++;
        }
        if (_blockedDefuserSlot != -1 && !isSlotAliveAndValid(_blockedDefuserSlot))
        {
            _blockedDefuserSlot = -1;
        }
        if (_priorityKitCarrierSlot != -1 && !isSlotAliveAndValid(_priorityKitCarrierSlot))
        {
            _priorityKitCarrierSlot = -1;
        }
    }

    public bool CanSlotClaimDefuse(int slot, bool candidateHasKit, bool currentOwnerAlive = true)
    {
        return CanClaimDefuseOwnership(
            _defusingBotSlot,
            slot,
            currentOwnerAlive,
            candidateHasKit,
            _lastDecidedHasKit,
            _blockedDefuserSlot);
    }

    public bool ShouldReevaluateForSlot(int slot, bool currentHasKit)
    {
        if (_chosenDefuseAction == DefuseAction.Undecided) return true;
        if (_defusingBotSlot == -1) return true;
        if (_defusingBotSlot == slot) return _lastDecidedHasKit != currentHasKit;
        return currentHasKit && !_lastDecidedHasKit && slot != _blockedDefuserSlot;
    }

    public CtRetakeAndDefuseBrain(
        CsBotManagerPlugin plugin,
        MapProfileManager mapProfileManager,
        RoleManager roleManager,
        BotLocomotionDriver locomotionDriver)
    {
        _plugin = plugin;
        _mapProfileManager = mapProfileManager;
        _roleManager = roleManager;
        _locomotionDriver = locomotionDriver;
    }

    public void OnRoundStart()
    {
        SmokeCoverage.ResetForRound();
        _isFakeDefuseInProgress = false;
        _chosenDefuseAction = DefuseAction.Undecided;
        _defuseStartTime = 0.0f;
        _defusingBotSlot = -1;
        _lastDecidedHasKit = false;
        _attemptGeneration++;
        _fakeAttemptsUsed = 0;
        _saveInsteadSlots.Clear();
        _blockedDefuserSlot = -1;
        _priorityKitCarrierSlot = -1;
    }

    // ==============================================================================
    // 1. Smoke na C4 Antes do Defuse (Smoke Defuse - T6 Causal)
    // ==============================================================================
    public bool TryDeploySmokeOnC4(
        CCSPlayerController defuserBot,
        Vector bombPos,
        float bombTimeRemaining,
        List<CCSPlayerController> ctBots,
        int bombEntityId = 0)
    {
        float now = Server.CurrentTime;
        if (!SmokeCoverage.CanAttemptSmokeRequest(now, out _))
        {
            return false;
        }

        bool hasKit = HasDefuser(defuserBot);
        float minTimeNeeded = hasKit ? 8.0f : 13.0f;

        // Se tempo restante da C4 não permitir, não joga smoke (stick de desespero)
        if (bombTimeRemaining < minTimeNeeded) return false;

        // Frente 1: prefere aliado de cobertura próximo (nunca interrompe defuser já travado em Absolute_PlantOrDefuse/IsDefusing!)
        CCSPlayerController? smokerBot = ctBots.FirstOrDefault(b =>
            b != null && b.IsValid && b.PawnIsAlive &&
            b.Slot != defuserBot.Slot &&
            b.PlayerPawn.Value?.AbsOrigin != null &&
            (b.PlayerPawn.Value.AbsOrigin - bombPos).Length() <= 550.0f &&
            !_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot) &&
            !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _) &&
            HasSmokeGrenade(b));

        if (smokerBot == null &&
            !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(defuserBot.Slot, out _) &&
            !_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(defuserBot.Slot) &&
            HasSmokeGrenade(defuserBot))
        {
            smokerBot = defuserBot;
        }

        if (smokerBot == null) return false;

        // T6: Verifica retorno real de TryThrowUtility; NUNCA marca C4 como coberta no pedido!
        bool accepted = _locomotionDriver.TryThrowUtility(
            smokerBot,
            45,
            bombPos.X,
            bombPos.Y,
            bombPos.Z,
            "CtRetakeAndDefuseBrain.TryDeploySmokeOnC4",
            out string taskId,
            out string reservationId,
            out var rejectCategory,
            out string rejectDetail);

        if (!accepted)
        {
            SmokeCoverage.RecordRequestRejected(smokerBot.Slot, bombEntityId, $"{rejectCategory}:{rejectDetail}", now);
            return false;
        }

        SmokeCoverage.RecordRequestAccepted(
            smokerBot.Slot,
            taskId,
            reservationId,
            bombEntityId,
            bombPos.X,
            bombPos.Y,
            bombPos.Z,
            now);
        return true;
    }

    private float _lastRetakeUtilAt = -999f;
    private readonly Dictionary<int, float> _lastRetakeUtilAttemptBySlot = new();

    public bool TryDeployRetakeHeOrFlash(
        CCSPlayerController bot,
        Vector bombPos,
        float bombTimeRemaining,
        IReadOnlyList<CCSPlayerController> ctBots,
        CsBotManager.Perception.PerceptionAndIntelService? perception,
        float now)
    {
        if (bot == null || !bot.IsValid || !bot.PawnIsAlive) return false;
        if (bot.Slot == _defusingBotSlot) return false;
        if ((now - _lastRetakeUtilAt) < 5.0f && now >= _lastRetakeUtilAt) return false;
        if (_lastRetakeUtilAttemptBySlot.TryGetValue(bot.Slot, out float lastAttempt) &&
            now >= lastAttempt && (now - lastAttempt) < 2.5f) return false;

        bool hasKit = false;
        try { hasKit = bot.PlayerPawn.Value?.ItemServices?.As<CCSPlayer_ItemServices>()?.HasDefuser == true; } catch { }
        // ObjectiveUrgency: prioriza arma/defuse imediato quando o relógio da C4 está apertado
        float minTimeForUtil = hasKit ? 10.5f : 15.0f;
        if (bombTimeRemaining < minTimeForUtil) return false;

        var pawn = bot.PlayerPawn.Value;
        var origin = pawn?.AbsOrigin;
        if (pawn == null || origin == null || (pawn.Bot?.IsEnemyVisible ?? false)) return false;
        if (_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(bot.Slot) ||
            _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(bot.Slot, out _, allowRetakeApproachCriticalNav: true)) return false;

        float dx = bombPos.X - origin.X;
        float dy = bombPos.Y - origin.Y;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        if (dist2D < 320.0f || dist2D > 680.0f) return false;

        var clock = EvaluateDefuseClock(bombTimeRemaining, hasKit, travelTimeSeconds: dist2D / 215.0f);
        if (clock.MustSave) return false;

        _lastRetakeUtilAttemptBySlot[bot.Slot] = now;

        // Usa apenas intel legítima (C4 plantada + eventual cue auditivo/visual recente do próprio observador)
        float tx = bombPos.X;
        float ty = bombPos.Y;
        float tz = bombPos.Z;
        if (BotLocomotionDriver.HasUtilityDefIndexInInventory(bot, 44))
        {
            if (_locomotionDriver.TryThrowUtility(bot, 44, tx, ty, tz, "CtRetakeHE", out _, out _, out _, out _))
            {
                _lastRetakeUtilAt = now;
                return true;
            }
        }

        if (BotLocomotionDriver.HasUtilityDefIndexInInventory(bot, 43) && dist2D <= 680.0f)
        {
            if (UtilityLineupTaskCoordinator.IsContextualFlashThrowerExposedOpenLos(
                    origin.X, origin.Y, origin.Z, tx, ty, tz,
                    _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion))
            {
                return false;
            }
            if (_locomotionDriver.TryThrowUtility(bot, 43, tx, ty, tz + 60.0f, "CtRetakeFlash", out _, out _, out _, out _))
            {
                _lastRetakeUtilAt = now;
                return true;
            }
        }

        return false;
    }

    public static DefuseClockDecision EvaluateDefuseClock(
        float bombTimeRemaining,
        bool hasKit,
        float travelTimeSeconds,
        float safetyMarginSeconds = 1.2f,
        float alreadyDefusingElapsedSeconds = 0f)
    {
        float fullDuration = hasKit ? 5.0f : 10.0f;
        float remainingDuration = MathF.Max(0f, fullDuration - MathF.Max(0f, alreadyDefusingElapsedSeconds));
        float effectiveTravel = alreadyDefusingElapsedSeconds > 0f ? 0f : MathF.Max(0f, travelTimeSeconds);
        float totalRequired = remainingDuration + effectiveTravel;
        float slack = bombTimeRemaining - totalRequired - safetyMarginSeconds;
        bool possible = bombTimeRemaining >= (totalRequired - 0.1f);
        bool canTapFake = slack >= 3.0f;
        bool canHalfFake = slack >= 5.5f;
        bool mustSave = slack < -0.5f;
        return new DefuseClockDecision(remainingDuration, effectiveTravel, slack, possible, canTapFake, canHalfFake, mustSave);
    }

    /// <summary>
    /// T6: Núcleo puro de decisão de estratégia de defuse, respeitando estritamente cobertura confirmada de smoke.
    /// </summary>
    public static DefuseAction SelectDefuseActionForCoverage(
        DefuseClockDecision clock,
        int aliveTrs,
        int fakeAttemptsUsed,
        bool isConfirmedSmokeCoverage,
        int roll0To99)
    {
        if (clock.MustSave)
        {
            return DefuseAction.SaveInstead;
        }

        if (!ShouldAllowFakeDefuse(aliveTrs, fakeAttemptsUsed, clock.CanClassicTapFake))
        {
            return DefuseAction.CriticalColdStick;
        }

        int roll = Math.Clamp(roll0To99, 0, 99);
        if (isConfirmedSmokeCoverage)
        {
            return roll < 55 ? DefuseAction.NormalStick : DefuseAction.SmokeTapAndStepOut;
        }

        if (roll < 60)
        {
            return DefuseAction.ClassicFakeTapAndBait;
        }
        if (roll < 85 && clock.CanHalfDefuseFake)
        {
            return DefuseAction.HalfDefuseBait;
        }
        return DefuseAction.CriticalColdStick;
    }

    // ==============================================================================
    // 2. Roleta Estatística de Fake Defuse vs. Stick Defuse + Viabilidade Real (Item 24 / A06 / T6)
    // ==============================================================================
    public DefuseAction DecideDefuseStrategy(
        CCSPlayerController defuserBot,
        Vector bombPos,
        float bombTimeRemaining,
        int aliveTrs,
        float? pathTravelTimeSec = null,
        float alreadyDefusingElapsedSeconds = 0f)
    {
        bool hasKit = HasDefuser(defuserBot);
        float travelSec = alreadyDefusingElapsedSeconds > 0f ? 0f : (pathTravelTimeSec ?? EstimateTravelSeconds(defuserBot, bombPos));
        var clock = EvaluateDefuseClock(bombTimeRemaining, hasKit, travelSec, alreadyDefusingElapsedSeconds: alreadyDefusingElapsedSeconds);
        _lastDecidedHasKit = hasKit;

        if (clock.MustSave)
        {
            _chosenDefuseAction = DefuseAction.SaveInstead;
            _saveInsteadSlots.Add(defuserBot.Slot);
            return _chosenDefuseAction;
        }
        _saveInsteadSlots.Remove(defuserBot.Slot);

        float now = Server.CurrentTime;
        // T6: Só considera C4 sob smoke quando há ACTIVE_COVERAGE confirmado por EventSmokegrenadeDetonate próximo da C4!
        bool isUnderSmoke = SmokeCoverage.IsActiveCoverageConfirmed(now);
        int roll = _random.Next(100);

        _chosenDefuseAction = SelectDefuseActionForCoverage(clock, aliveTrs, _fakeAttemptsUsed, isUnderSmoke, roll);
        return _chosenDefuseAction;
    }

    private float EstimateTravelSeconds(CCSPlayerController defuserBot, Vector bombPos)
    {
        var origin = defuserBot.PlayerPawn.Value?.AbsOrigin;
        if (origin == null) return 0f;
        var nav = NavMeshGraph.Default;
        if (nav != null)
        {
            return nav.EstimatePathTravelTimeSeconds(origin.X, origin.Y, origin.Z, bombPos.X, bombPos.Y, bombPos.Z);
        }
        float d = (origin - bombPos).Length();
        return (d * 1.25f) / 220f;
    }

    public void OnDefuseTapped(CCSPlayerController defuserBot, Vector bombPos, float bombTimeRemaining, int aliveTrs, bool alreadyDefusing = false)
    {
        float now = Server.CurrentTime;
        float elapsedDefusing = alreadyDefusing && _defusingBotSlot == defuserBot.Slot && _defuseStartTime > 0f
            ? MathF.Max(0f, now - _defuseStartTime)
            : 0f;

        if (!alreadyDefusing || _defusingBotSlot != defuserBot.Slot)
        {
            _defuseStartTime = now;
            _defusingBotSlot = defuserBot.Slot;
            _attemptGeneration++;
        }
        int capturedGen = _attemptGeneration;
        int capturedSlot = defuserBot.Slot;

        var action = DecideDefuseStrategy(defuserBot, bombPos, bombTimeRemaining, aliveTrs, alreadyDefusingElapsedSeconds: elapsedDefusing);
        if (action == DefuseAction.SaveInstead)
        {
            _isFakeDefuseInProgress = false;
            return;
        }

        if (action == DefuseAction.SmokeTapAndStepOut)
        {
            // Mantém IN_USE nos primeiros 0.5s para o toque sonoro real, depois recua 80u e volta em Cold Stick
            _fakeAttemptsUsed++;
            _isFakeDefuseInProgress = false;
            _plugin.AddRoundTimer(0.5f, () =>
            {
                if (_attemptGeneration != capturedGen || _defusingBotSlot != capturedSlot) return;
                if (!defuserBot.IsValid || !defuserBot.PawnIsAlive) return;

                _isFakeDefuseInProgress = true;
                var botPawn = defuserBot.PlayerPawn.Value;
                if (botPawn?.AbsOrigin != null)
                {
                    Vector stepOut = new Vector(botPawn.AbsOrigin.X + 80.0f, botPawn.AbsOrigin.Y - 60.0f, botPawn.AbsOrigin.Z);
                    _locomotionDriver.NavigateToPoint(defuserBot, stepOut, hurry: false, EngagementStance.PASSIVE_HOLD);
                }

                _plugin.AddRoundTimer(2.0f, () =>
                {
                    if (_attemptGeneration != capturedGen || _defusingBotSlot != capturedSlot) return;
                    _isFakeDefuseInProgress = false; // Retoma o defuse real até o fim
                    _chosenDefuseAction = DefuseAction.CriticalColdStick;
                });
            });
        }
        else if (action == DefuseAction.ClassicFakeTapAndBait)
        {
            // Mantém IN_USE nos primeiros 0.5s para fazer o som real do tap, cancela por 2.5s e depois segura até o fim
            _fakeAttemptsUsed++;
            _isFakeDefuseInProgress = false;
            _plugin.AddRoundTimer(0.5f, () =>
            {
                if (_attemptGeneration != capturedGen || _defusingBotSlot != capturedSlot) return;
                if (!defuserBot.IsValid || !defuserBot.PawnIsAlive) return;

                _isFakeDefuseInProgress = true;
                var botPawn = defuserBot.PlayerPawn.Value;
                if (botPawn?.AbsOrigin != null)
                {
                    _locomotionDriver.HoldPosition(defuserBot, duration: 2.5f, crouch: true);
                }

                _plugin.AddRoundTimer(2.5f, () =>
                {
                    if (_attemptGeneration != capturedGen || _defusingBotSlot != capturedSlot) return;
                    _isFakeDefuseInProgress = false; // Retoma o defuse real até o fim
                    _chosenDefuseAction = DefuseAction.CriticalColdStick;
                });
            });
        }
        else if (action == DefuseAction.HalfDefuseBait)
        {
            // Segura por 2.8s, solta por 2.0s e depois segura até o fim
            _fakeAttemptsUsed++;
            _isFakeDefuseInProgress = false;
            _plugin.AddRoundTimer(2.8f, () =>
            {
                if (_attemptGeneration != capturedGen || _defusingBotSlot != capturedSlot) return;
                if (!defuserBot.IsValid || !defuserBot.PawnIsAlive) return;

                _isFakeDefuseInProgress = true;
                _locomotionDriver.HoldPosition(defuserBot, duration: 2.0f, crouch: false);

                _plugin.AddRoundTimer(2.0f, () =>
                {
                    if (_attemptGeneration != capturedGen || _defusingBotSlot != capturedSlot) return;
                    _isFakeDefuseInProgress = false; // Retoma defuse final
                    _chosenDefuseAction = DefuseAction.CriticalColdStick;
                });
            });
        }
        else
        {
            // Stick até o fim
            _isFakeDefuseInProgress = false;
        }
    }

    // ==============================================================================
    // 3. Prioridade Inteligente de Defuse (Módulo 2)
    // ==============================================================================
    public bool CheckAndEnforceSmartDefusePriority(CCSPlayerController currentDefuser, Vector bombPos, List<CCSPlayerController> ctBots, float? bombTimeRemaining = null)
    {
        if (currentDefuser == null || !currentDefuser.IsValid || !currentDefuser.PawnIsAlive) return false;

        // Se o bot desarmador já possui kit, ninguém compete/interrompe o defuse viável! (Item 24)
        if (HasDefuser(currentDefuser)) return false;

        // Se há tempo conhecido > 11.5s, não interromper um defuse já viável sem kit; só cede se realmente precisar de kit (< 10.5s e >= 5.5s) ou kit estiver colado (<= 260u)
        float maxDistToSwap = bombTimeRemaining.HasValue && bombTimeRemaining.Value < 10.5f && bombTimeRemaining.Value >= 5.5f
            ? 420.0f
            : 260.0f;

        var kitCarrier = ctBots.FirstOrDefault(b =>
            b.IsValid &&
            b.PawnIsAlive &&
            b.Slot != currentDefuser.Slot &&
            b.PlayerPawn.Value?.AbsOrigin != null &&
            HasDefuser(b) &&
            (b.PlayerPawn.Value.AbsOrigin - bombPos).Length() <= maxDistToSwap);

        if (kitCarrier == null) return false;

        // Bloqueia o bot sem kit e transfere a responsabilidade para o bot com kit
        _blockedDefuserSlot = currentDefuser.Slot;
        _priorityKitCarrierSlot = kitCarrier.Slot;
        _defusingBotSlot = kitCarrier.Slot;

        // Força o bot sem kit a cancelar a defusação e adotar postura de cobertura protegendo a C4
        _locomotionDriver.HoldPosition(currentDefuser, duration: 4.0f, crouch: true);

        // Manda o bot com kit navegar urgentemente até a coordenada da C4
        _locomotionDriver.NavigateToPoint(kitCarrier, bombPos, hurry: true, EngagementStance.PASSIVE_HOLD);

        // Comunicação tática orgânica no chat de equipe e rádio nativo
        UtilityAndClockCoordinator.PrintTeamChatAndRadio(
            kitCarrier,
            CsTeam.CounterTerrorist,
            kitCarrier.PlayerName,
            "Deixa pra mim que eu tenho Kit! Cobre a defuse!",
            "affirmative");

        // Comunicação já enviada exclusivamente ao time CT acima via PrintTeamChatAndRadio.

        return true;
    }

    public bool ShouldInjectDefuseInput(CCSPlayerController defuserBot)
    {
        return ShouldInjectDefuseInputForSlot(defuserBot.Slot);
    }

    public bool ShouldInjectDefuseInputForSlot(int slot)
    {
        // A06: Se a decisão para este slot ou global é SaveInstead, NUNCA injeta IN_USE!
        if (_saveInsteadSlots.Contains(slot) || (_chosenDefuseAction == DefuseAction.SaveInstead && slot == _defusingBotSlot))
        {
            return false;
        }

        // Se o bot foi bloqueado para ceder o defuse para quem tem kit, NÃO injeta IN_USE
        if (slot == _blockedDefuserSlot)
        {
            return false;
        }

        // Se outro CT já é o dono ativo do defuse, o aliado cobre em vez de disputar IN_USE
        if (_defusingBotSlot != -1 && _defusingBotSlot != slot)
        {
            return false;
        }

        // Se estiver em fake defuse (soltou a bomba para caçar), NÃO injeta IN_USE
        if (_isFakeDefuseInProgress && slot == _defusingBotSlot)
        {
            return false;
        }
        return true;
    }

    public static bool HasDefuser(CCSPlayerController player)
    {
        var itemServices = player.PlayerPawn.Value?.ItemServices as CCSPlayer_ItemServices;
        if (itemServices == null) return false;
        try
        {
            return itemServices.HasDefuser;
        }
        catch
        {
            return false;
        }
    }

    private static bool HasSmokeGrenade(CCSPlayerController player)
    {
        var weaponServices = player.PlayerPawn.Value?.WeaponServices;
        if (weaponServices?.MyWeapons == null) return false;

        foreach (var handle in weaponServices.MyWeapons)
        {
            var w = handle.Value;
            if (w != null && w.IsValid && w.DesignerName != null && w.DesignerName.Contains("smoke", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
