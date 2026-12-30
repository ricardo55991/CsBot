namespace CsBotManager.Tactics;

public enum HumanEntryIntentState
{
    InsufficientEvidence = 0,
    HumanEntryConfirmed = 1,
    HumanHolding = 2,
    HumanFallingBack = 3,
    HumanRotating = 4
}

public enum TradeViabilityStatus
{
    TradeViable = 1,
    TradeNotReachable = 2,
    TradeNoLegitimateTarget = 3,
    TradeWeaponNotReady = 4,
    TradeWindowExpired = 5,
    TradeBlockedByObjective = 6
}

public sealed record HumanEntryObservationInput(
    int HumanSlot,
    float PosX,
    float PosY,
    float PosZ,
    float VelX,
    float VelY,
    float EyeYawDeg,
    string CurrentSector,
    string TargetSite,
    string ExecuteCorridorId,
    float ProgressAlongCorridorUnits,
    float DistanceToEntryObjectiveUnits,
    float PreviousDistanceToEntryObjectiveUnits,
    bool HasExplicitHumanEntryOrder,
    bool IsExecuteActive,
    bool RecentHumanFirearmShot,
    bool HasLegitimateSectorContactOrAudio,
    bool HasC4,
    bool IsAlive,
    float Now);

public sealed record HumanEntryClassificationResult(
    HumanEntryIntentState State,
    string CanonicalState,
    string ActiveCorridorId,
    bool ShouldAssignTrader,
    bool IsHumanActivelyEngaging,
    string Reason);

public sealed record TradeOpportunityInput(
    int FallenEntrySlot,
    int CandidateTraderSlot,
    float EntryX,
    float EntryY,
    float EntryZ,
    float TraderX,
    float TraderY,
    float TraderZ,
    float? NavPathDistanceToTradePointUnits,
    float? TargetX,
    float? TargetY,
    float? TargetZ,
    bool HasLegitimateTargetIntel,
    bool HasVerifiableSightlineOrOpening,
    bool TraderWeaponReady,
    bool TraderCarryingC4,
    bool TraderObjectiveLocked,
    bool TraderBlinded,
    float WeaponReadyDelaySeconds,
    float ElapsedSinceEntryDeathSeconds,
    float MoveSpeedUnitsPerSec = 215f,
    float MaxTradeWindowSeconds = 1.8f);

public sealed record TradeViabilityEvaluation(
    TradeViabilityStatus Status,
    string CanonicalStatus,
    bool IsViable,
    float EstimatedEtaSeconds,
    float RemainingWindowSeconds,
    float DetourRatio,
    float VerticalDeltaUnits,
    string Reason);

public sealed record TradeTelemetrySnapshot(
    long EvaluationsTotal,
    long ViableWindowsOpened,
    long RejectedNotReachable,
    long RejectedNoLegitimateTarget,
    long RejectedWeaponNotReady,
    long RejectedWindowExpired,
    long RejectedBlockedByObjective,
    long OrdersPublished,
    long OrdersConsumed,
    long PhysicalMovementObserved,
    long LegitimateSightAttempts,
    long TradesConverted,
    long FallbacksTriggered);

public sealed record BuddyPairAssignment(
    int EntrySlot,
    int TradeBuddySlot,
    string CorridorId,
    float AssignedAt);

public sealed record TradeWindowRecord(
    int FallenEntrySlot,
    int AssignedTraderSlot,
    float EnemyLastX,
    float EnemyLastY,
    float EnemyLastZ,
    float OpenedAt,
    float ExpiresAt,
    bool Consumed);

/// <summary>
/// Coordenação Entry + Trade Buddy (Item 16 / V3-T3 / V3-T4):
/// Mantém o trade buddy na janela ideal de 180u-320u com deslocamento lateral (sem colar nas costas na porta),
/// reconhece intenção real de Entry humano (T3), e só abre janela de trade quando realmente viável por ETA/arma/alvo legítimo (T4).
/// </summary>
public sealed class BuddyEntryAndTradeCoordinator
{
    public const float MinBuddySpacingUnits = 180f;
    public const float MaxBuddySpacingUnits = 320f;
    public const float TradeWindowSeconds = 1.8f;

    private readonly object _gate = new();
    private readonly Dictionary<int, BuddyPairAssignment> _pairByEntry = new();
    private readonly List<TradeWindowRecord> _openTradeWindows = new();
    private readonly Dictionary<int, float> _lastHumanFirearmShotAtBySlot = new();
    private readonly Dictionary<int, (float StartDist, float PrevDist, float CumulativeProgress, float LastUpdatedAt)> _humanEntryProgressBySlot = new();
    private readonly Dictionary<int, TradeWindowRecord> _recentlyOpenedByTrader = new();

    private long _evalTotal;
    private long _viableOpened;
    private long _rejNotReachable;
    private long _rejNoTarget;
    private long _rejWeaponNotReady;
    private long _rejExpired;
    private long _rejObjective;
    private long _ordersPublished;
    private long _ordersConsumed;
    private long _movementObserved;
    private long _sightAttempts;
    private long _tradesConverted;
    private long _fallbacksTriggered;
    private readonly HashSet<int> _movementCountedTraderSlots = new();
    private readonly HashSet<int> _sightCountedTraderSlots = new();

    public static string ToCanonicalHumanEntryState(HumanEntryIntentState state) => state switch
    {
        HumanEntryIntentState.HumanEntryConfirmed => "HUMAN_ENTRY_CONFIRMED",
        HumanEntryIntentState.HumanHolding => "HUMAN_HOLDING",
        HumanEntryIntentState.HumanFallingBack => "HUMAN_FALLING_BACK",
        HumanEntryIntentState.HumanRotating => "HUMAN_ROTATING",
        _ => "INSUFFICIENT_EVIDENCE"
    };

    public static string ToCanonicalTradeStatus(TradeViabilityStatus status) => status switch
    {
        TradeViabilityStatus.TradeViable => "TRADE_VIABLE",
        TradeViabilityStatus.TradeNotReachable => "TRADE_NOT_REACHABLE",
        TradeViabilityStatus.TradeNoLegitimateTarget => "TRADE_NO_LEGITIMATE_TARGET",
        TradeViabilityStatus.TradeWeaponNotReady => "TRADE_WEAPON_NOT_READY",
        TradeViabilityStatus.TradeWindowExpired => "TRADE_WINDOW_EXPIRED",
        TradeViabilityStatus.TradeBlockedByObjective => "TRADE_BLOCKED_BY_OBJECTIVE",
        _ => status.ToString().ToUpperInvariant()
    };

    public void ResetForRound()
    {
        lock (_gate)
        {
            _pairByEntry.Clear();
            _openTradeWindows.Clear();
            _lastHumanFirearmShotAtBySlot.Clear();
            _humanEntryProgressBySlot.Clear();
            _recentlyOpenedByTrader.Clear();
            _movementCountedTraderSlots.Clear();
            _sightCountedTraderSlots.Clear();
        }
    }

    public void RecordHumanFirearmShot(int humanSlot, float now)
    {
        lock (_gate)
        {
            _lastHumanFirearmShotAtBySlot[humanSlot] = now;
        }
    }

    public bool HasRecentHumanFirearmShot(int humanSlot, float now, float windowSeconds = 2.0f)
    {
        lock (_gate)
        {
            return _lastHumanFirearmShotAtBySlot.TryGetValue(humanSlot, out float t) &&
                   now >= t && (now - t) <= windowSeconds;
        }
    }

    public void UpdateHumanEntryProgress(int humanSlot, float distToObjective, float now, out float prevDist, out float cumulativeProgress)
    {
        lock (_gate)
        {
            if (!_humanEntryProgressBySlot.TryGetValue(humanSlot, out var st) || (now - st.LastUpdatedAt) > 4.0f)
            {
                _humanEntryProgressBySlot[humanSlot] = (distToObjective, distToObjective, 0f, now);
                prevDist = distToObjective;
                cumulativeProgress = 0f;
                return;
            }
            prevDist = st.PrevDist;
            float delta = st.PrevDist - distToObjective;
            float nextCum = delta > 0f
                ? st.CumulativeProgress + delta
                : MathF.Max(0f, st.CumulativeProgress + delta);
            _humanEntryProgressBySlot[humanSlot] = (st.StartDist, distToObjective, nextCum, now);
            cumulativeProgress = nextCum;
        }
    }

    public static HumanEntryClassificationResult ClassifyHumanEntryIntent(HumanEntryObservationInput inp)
    {
        if (!inp.IsAlive)
        {
            return new HumanEntryClassificationResult(
                HumanEntryIntentState.InsufficientEvidence,
                ToCanonicalHumanEntryState(HumanEntryIntentState.InsufficientEvidence),
                inp.ExecuteCorridorId,
                ShouldAssignTrader: false,
                IsHumanActivelyEngaging: false,
                Reason: "HumanNotAlive");
        }

        float speed2D = MathF.Sqrt(inp.VelX * inp.VelX + inp.VelY * inp.VelY);
        float distDelta = inp.DistanceToEntryObjectiveUnits - inp.PreviousDistanceToEntryObjectiveUnits;
        string sec = inp.CurrentSector ?? string.Empty;

        bool isAEntrySector =
            sec.Contains("Rampa", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Ramp", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Palacio", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Palácio", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Palace", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Bomb A", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Site A", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Tetris", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Stairs", StringComparison.OrdinalIgnoreCase);

        bool isBEntrySector =
            sec.Contains("Apart", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Apps", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Tapete", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("B_Apps", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Bomb B", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Site B", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Van", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Short", StringComparison.OrdinalIgnoreCase) ||
            sec.Contains("Catwalk", StringComparison.OrdinalIgnoreCase);

        bool targetIsB = string.Equals(inp.TargetSite, "B", StringComparison.OrdinalIgnoreCase);
        bool inTargetEntryCorridor = targetIsB ? isBEntrySector : isAEntrySector;
        bool inOppositeEntryCorridor = targetIsB ? isAEntrySector : isBEntrySector;
        string corrId = string.IsNullOrEmpty(inp.ExecuteCorridorId)
            ? (targetIsB ? "b_entry" : "a_entry")
            : inp.ExecuteCorridorId;

        // 1. Recuo explícito do objetivo de entrada
        if (distDelta >= 55f || (speed2D >= 80f && distDelta >= 30f && !inp.HasExplicitHumanEntryOrder))
        {
            return new HumanEntryClassificationResult(
                HumanEntryIntentState.HumanFallingBack,
                ToCanonicalHumanEntryState(HumanEntryIntentState.HumanFallingBack),
                corrId,
                ShouldAssignTrader: false,
                IsHumanActivelyEngaging: false,
                Reason: "RetreatingFromEntryObjective");
        }

        // 2. Rotação / mudança para o outro bombsite
        if (inOppositeEntryCorridor && (speed2D >= 65f || inp.ProgressAlongCorridorUnits >= 70f))
        {
            return new HumanEntryClassificationResult(
                HumanEntryIntentState.HumanRotating,
                ToCanonicalHumanEntryState(HumanEntryIntentState.HumanRotating),
                targetIsB ? "a_entry" : "b_entry",
                ShouldAssignTrader: false,
                IsHumanActivelyEngaging: false,
                Reason: "MovingTowardOppositeBombsite");
        }

        // 3. Segurando posição / flanco sem progressão
        if (!inp.HasExplicitHumanEntryOrder && speed2D < 55f && inp.ProgressAlongCorridorUnits < 70f)
        {
            return new HumanEntryClassificationResult(
                HumanEntryIntentState.HumanHolding,
                ToCanonicalHumanEntryState(HumanEntryIntentState.HumanHolding),
                corrId,
                ShouldAssignTrader: false,
                IsHumanActivelyEngaging: false,
                Reason: inTargetEntryCorridor ? "HoldingEntryWithoutProgression" : "HoldingFlankOutsideEntry");
        }

        // 4. Entry confirmado (exige corredor alvo, sem C4 e evidência real de avanço ou ordem explícita)
        bool hasEntryProgression = inp.HasExplicitHumanEntryOrder ||
                                   ((inp.IsExecuteActive || inp.ProgressAlongCorridorUnits >= 70f) &&
                                    (distDelta <= -35f || (speed2D >= 65f && inp.ProgressAlongCorridorUnits >= 70f)));

        if (!inp.HasC4 && inTargetEntryCorridor && hasEntryProgression)
        {
            bool engaging = inp.RecentHumanFirearmShot && inp.HasLegitimateSectorContactOrAudio;
            return new HumanEntryClassificationResult(
                HumanEntryIntentState.HumanEntryConfirmed,
                ToCanonicalHumanEntryState(HumanEntryIntentState.HumanEntryConfirmed),
                corrId,
                ShouldAssignTrader: true,
                IsHumanActivelyEngaging: engaging,
                Reason: inp.HasExplicitHumanEntryOrder ? "ExplicitEntryOrderInCorridor" : "VerifiedCorridorProgression");
        }

        return new HumanEntryClassificationResult(
            HumanEntryIntentState.InsufficientEvidence,
            ToCanonicalHumanEntryState(HumanEntryIntentState.InsufficientEvidence),
            corrId,
            ShouldAssignTrader: false,
            IsHumanActivelyEngaging: false,
            Reason: inp.HasC4 ? "HumanCarryingC4" : "MovementNotAlignedWithEntry");
    }

    public static int SelectEligibleTraderSlot(
        int entrySlot,
        IReadOnlyList<(int Slot, float NavEtaSeconds, bool HasC4, bool ObjectiveLocked, bool WeaponReady, bool V4Locked)> candidates)
    {
        if (candidates == null || candidates.Count == 0) return -1;
        return candidates
            .Where(c => c.Slot >= 0 && c.Slot != entrySlot && !c.HasC4 && !c.ObjectiveLocked && c.WeaponReady && !c.V4Locked && c.NavEtaSeconds >= 0f)
            .OrderBy(c => c.NavEtaSeconds)
            .Select(c => c.Slot)
            .DefaultIfEmpty(-1)
            .First();
    }

    public static TradeViabilityEvaluation EvaluateTradeOpportunity(TradeOpportunityInput inp)
    {
        float remaining = MathF.Max(0f, inp.MaxTradeWindowSeconds - MathF.Max(0f, inp.ElapsedSinceEntryDeathSeconds));
        float dz = MathF.Abs(inp.TraderZ - inp.EntryZ);
        float dx = inp.TraderX - inp.EntryX;
        float dy = inp.TraderY - inp.EntryY;
        float euclid2D = MathF.Sqrt(dx * dx + dy * dy);

        if (inp.CandidateTraderSlot < 0 || inp.CandidateTraderSlot == inp.FallenEntrySlot)
        {
            return new TradeViabilityEvaluation(
                TradeViabilityStatus.TradeNotReachable,
                ToCanonicalTradeStatus(TradeViabilityStatus.TradeNotReachable),
                false, float.PositiveInfinity, remaining, 1f, dz, "InvalidTraderSlot");
        }

        if (inp.ElapsedSinceEntryDeathSeconds > inp.MaxTradeWindowSeconds)
        {
            return new TradeViabilityEvaluation(
                TradeViabilityStatus.TradeWindowExpired,
                ToCanonicalTradeStatus(TradeViabilityStatus.TradeWindowExpired),
                false, float.PositiveInfinity, 0f, 1f, dz, "WindowExpired");
        }

        if (inp.TraderCarryingC4 || inp.TraderObjectiveLocked)
        {
            return new TradeViabilityEvaluation(
                TradeViabilityStatus.TradeBlockedByObjective,
                ToCanonicalTradeStatus(TradeViabilityStatus.TradeBlockedByObjective),
                false, float.PositiveInfinity, remaining, 1f, dz,
                inp.TraderCarryingC4 ? "TraderCarryingC4" : "TraderObjectiveLocked");
        }

        if (!inp.TraderWeaponReady || inp.TraderBlinded)
        {
            return new TradeViabilityEvaluation(
                TradeViabilityStatus.TradeWeaponNotReady,
                ToCanonicalTradeStatus(TradeViabilityStatus.TradeWeaponNotReady),
                false, float.PositiveInfinity, remaining, 1f, dz,
                inp.TraderBlinded ? "TraderBlinded" : "TraderWeaponNotReady");
        }

        if (!inp.HasLegitimateTargetIntel || !inp.TargetX.HasValue || !inp.TargetY.HasValue || !inp.TargetZ.HasValue)
        {
            return new TradeViabilityEvaluation(
                TradeViabilityStatus.TradeNoLegitimateTarget,
                ToCanonicalTradeStatus(TradeViabilityStatus.TradeNoLegitimateTarget),
                false, float.PositiveInfinity, remaining, 1f, dz, "NoLegitimateTargetIntel");
        }

        if (dz > 96f && !inp.HasVerifiableSightlineOrOpening)
        {
            return new TradeViabilityEvaluation(
                TradeViabilityStatus.TradeNotReachable,
                ToCanonicalTradeStatus(TradeViabilityStatus.TradeNotReachable),
                false, float.PositiveInfinity, remaining, 1f, dz, "DifferentVerticalLevel");
        }

        float effectiveDist;
        float detourRatio = 1.0f;
        if (inp.NavPathDistanceToTradePointUnits.HasValue)
        {
            float navDist = inp.NavPathDistanceToTradePointUnits.Value;
            if (navDist < 0f && !inp.HasVerifiableSightlineOrOpening)
            {
                return new TradeViabilityEvaluation(
                    TradeViabilityStatus.TradeNotReachable,
                    ToCanonicalTradeStatus(TradeViabilityStatus.TradeNotReachable),
                    false, float.PositiveInfinity, remaining, -1f, dz, "NavDisconnected");
            }
            detourRatio = euclid2D > 1e-2f ? MathF.Max(0f, navDist) / euclid2D : 1.0f;
            if (euclid2D > 80f && detourRatio > 2.0f && !inp.HasVerifiableSightlineOrOpening)
            {
                return new TradeViabilityEvaluation(
                    TradeViabilityStatus.TradeNotReachable,
                    ToCanonicalTradeStatus(TradeViabilityStatus.TradeNotReachable),
                    false, navDist / MathF.Max(100f, inp.MoveSpeedUnitsPerSec), remaining, detourRatio, dz, "WallOrDetourBlocked");
            }
            effectiveDist = MathF.Max(0f, navDist);
        }
        else
        {
            effectiveDist = euclid2D * 1.15f;
            detourRatio = 1.15f;
        }

        float travelEta = inp.HasVerifiableSightlineOrOpening ? 0f : (effectiveDist / MathF.Max(100f, inp.MoveSpeedUnitsPerSec));
        float totalEta = travelEta + MathF.Max(0f, inp.WeaponReadyDelaySeconds);

        if (totalEta > remaining)
        {
            return new TradeViabilityEvaluation(
                TradeViabilityStatus.TradeNotReachable,
                ToCanonicalTradeStatus(TradeViabilityStatus.TradeNotReachable),
                false, totalEta, remaining, detourRatio, dz, "EtaExceedsTradeWindow");
        }

        return new TradeViabilityEvaluation(
            TradeViabilityStatus.TradeViable,
            ToCanonicalTradeStatus(TradeViabilityStatus.TradeViable),
            true, totalEta, remaining, detourRatio, dz,
            inp.HasVerifiableSightlineOrOpening ? "ViableImmediateSightline" : "ViableNavigableTrade");
    }

    public BuddyPairAssignment RegisterPair(int entrySlot, int traderSlot, string corridorId, float now)
    {
        var pair = new BuddyPairAssignment(entrySlot, traderSlot, corridorId, now);
        lock (_gate)
        {
            _pairByEntry[entrySlot] = pair;
        }
        return pair;
    }

    public void UnregisterPairForEntry(int entrySlot)
    {
        lock (_gate)
        {
            _pairByEntry.Remove(entrySlot);
            _humanEntryProgressBySlot.Remove(entrySlot);
        }
    }

    public BuddyPairAssignment? GetPairForTrader(int traderSlot)
    {
        lock (_gate)
        {
            return _pairByEntry.Values.FirstOrDefault(p => p.TradeBuddySlot == traderSlot);
        }
    }

    public BuddyPairAssignment? GetPairForEntry(int entrySlot)
    {
        lock (_gate)
        {
            return _pairByEntry.TryGetValue(entrySlot, out var pair) ? pair : null;
        }
    }

    public bool HasActiveTradeWindowForEntry(int fallenEntrySlot, float now)
    {
        lock (_gate)
        {
            _openTradeWindows.RemoveAll(w => w.ExpiresAt <= now || w.Consumed);
            return _openTradeWindows.Any(w => w.FallenEntrySlot == fallenEntrySlot);
        }
    }

    public (float GoalX, float GoalY, float GoalZ, bool ShouldHoldSpacing) ComputeBuddyFollowPoint(
        float entryX, float entryY, float entryZ,
        float entryMoveDirX, float entryMoveDirY,
        float buddyX, float buddyY,
        bool entryEngaging)
    {
        float norm = MathF.Sqrt(entryMoveDirX * entryMoveDirX + entryMoveDirY * entryMoveDirY);
        float fx = norm > 1e-3f ? entryMoveDirX / norm : 1f;
        float fy = norm > 1e-3f ? entryMoveDirY / norm : 0f;

        // Se o entry abriu duelo, buddy dá passo lateral (swing em ângulo distinto) sem ficar atrás na mesma linha de tiro!
        float lx = -fy;
        float ly = fx;

        float dx = buddyX - entryX;
        float dy = buddyY - entryY;
        float dist = MathF.Sqrt(dx * dx + dy * dy);

        if (entryEngaging)
        {
            float swingX = entryX + fx * 65f + lx * 145f;
            float swingY = entryY + fy * 65f + ly * 145f;
            return (swingX, swingY, entryZ, false);
        }

        // Mantém distância de trade (240u atrás + 75u deslocado lateralmente)
        float idealX = entryX - fx * 240f + lx * 75f;
        float idealY = entryY - fy * 240f + ly * 75f;
        bool holdSpacing = dist < MinBuddySpacingUnits;
        return (idealX, idealY, entryZ, holdSpacing);
    }

    public TradeWindowRecord? TryOpenVerifiedTradeWindow(
        TradeOpportunityInput inp,
        float now,
        out TradeViabilityEvaluation evaluation)
    {
        evaluation = EvaluateTradeOpportunity(inp);
        lock (_gate)
        {
            _evalTotal++;
            switch (evaluation.Status)
            {
                case TradeViabilityStatus.TradeViable:
                    _viableOpened++;
                    var rec = new TradeWindowRecord(
                        inp.FallenEntrySlot,
                        inp.CandidateTraderSlot,
                        inp.TargetX!.Value, inp.TargetY!.Value, inp.TargetZ!.Value,
                        now,
                        now + evaluation.RemainingWindowSeconds,
                        Consumed: false);
                    _openTradeWindows.RemoveAll(w => w.ExpiresAt <= now || w.AssignedTraderSlot == inp.CandidateTraderSlot);
                    _openTradeWindows.Add(rec);
                    _recentlyOpenedByTrader[inp.CandidateTraderSlot] = rec;
                    _movementCountedTraderSlots.Remove(inp.CandidateTraderSlot);
                    _sightCountedTraderSlots.Remove(inp.CandidateTraderSlot);
                    return rec;
                case TradeViabilityStatus.TradeNotReachable:
                    _rejNotReachable++;
                    _fallbacksTriggered++;
                    return null;
                case TradeViabilityStatus.TradeNoLegitimateTarget:
                    _rejNoTarget++;
                    _fallbacksTriggered++;
                    return null;
                case TradeViabilityStatus.TradeWeaponNotReady:
                    _rejWeaponNotReady++;
                    _fallbacksTriggered++;
                    return null;
                case TradeViabilityStatus.TradeWindowExpired:
                    _rejExpired++;
                    _fallbacksTriggered++;
                    return null;
                case TradeViabilityStatus.TradeBlockedByObjective:
                    _rejObjective++;
                    _fallbacksTriggered++;
                    return null;
                default:
                    _fallbacksTriggered++;
                    return null;
            }
        }
    }

    public void CancelTradeWindowForTrader(int traderSlot, string reason = "")
    {
        lock (_gate)
        {
            int removed = _openTradeWindows.RemoveAll(w => w.AssignedTraderSlot == traderSlot);
            if (removed > 0)
            {
                _fallbacksTriggered++;
            }
            _recentlyOpenedByTrader.Remove(traderSlot);
        }
    }

    public void RecordTradeOrderPublished()
    {
        lock (_gate)
        {
            _ordersPublished++;
        }
    }

    public void RecordTradeExecutionTick(int traderSlot, bool orderConsumed, float movedUnits2D, bool enemyVisibleNow, float now)
    {
        lock (_gate)
        {
            if (orderConsumed) _ordersConsumed++;
            if (movedUnits2D >= 2.0f && _movementCountedTraderSlots.Add(traderSlot))
            {
                _movementObserved++;
            }
            if (enemyVisibleNow && _sightCountedTraderSlots.Add(traderSlot))
            {
                _sightAttempts++;
            }
        }
    }

    public void RecordTradeKillConverted(int killerSlot, float now)
    {
        lock (_gate)
        {
            if (_recentlyOpenedByTrader.TryGetValue(killerSlot, out var rec) && now <= rec.ExpiresAt + 0.25f)
            {
                _tradesConverted++;
                _recentlyOpenedByTrader.Remove(killerSlot);
                _openTradeWindows.RemoveAll(w => w.AssignedTraderSlot == killerSlot);
            }
        }
    }

    public TradeTelemetrySnapshot GetTradeTelemetrySnapshot()
    {
        lock (_gate)
        {
            return new TradeTelemetrySnapshot(
                _evalTotal,
                _viableOpened,
                _rejNotReachable,
                _rejNoTarget,
                _rejWeaponNotReady,
                _rejExpired,
                _rejObjective,
                _ordersPublished,
                _ordersConsumed,
                _movementObserved,
                _sightAttempts,
                _tradesConverted,
                _fallbacksTriggered);
        }
    }

    public TradeWindowRecord? OpenTradeWindowOnEntryDeath(
        int fallenEntrySlot,
        int candidateTraderSlot,
        float traderDistToEntry,
        float enemyX, float enemyY, float enemyZ,
        float now)
    {
        if (candidateTraderSlot < 0 || candidateTraderSlot == fallenEntrySlot) return null;
        // Se o trader está muito longe para chegar a tempo (<~2.2s a 215u/s = 475u), não forçar trade suicida atrasado
        if (traderDistToEntry > 520f) return null;

        var rec = new TradeWindowRecord(
            fallenEntrySlot,
            candidateTraderSlot,
            enemyX, enemyY, enemyZ,
            now,
            now + TradeWindowSeconds,
            Consumed: false);

        lock (_gate)
        {
            _openTradeWindows.RemoveAll(w => w.ExpiresAt <= now || w.AssignedTraderSlot == candidateTraderSlot);
            _openTradeWindows.Add(rec);
            _recentlyOpenedByTrader[candidateTraderSlot] = rec;
        }
        return rec;
    }

    public TradeWindowRecord? GetActiveTradeWindowForTrader(int traderSlot, float now)
    {
        lock (_gate)
        {
            _openTradeWindows.RemoveAll(w => w.ExpiresAt <= now || w.Consumed);
            return _openTradeWindows.FirstOrDefault(w => w.AssignedTraderSlot == traderSlot);
        }
    }
}
