using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.PositioningV4.TrFullTeam;

namespace CsBotManager.PositioningV4.FiveVFive;

/// <summary>
/// Camada de integracao canonica do Stage 3 para 10 bots simultaneos (5 TR x 5 CT).
/// Garante:
/// - autoridade de movimento unica global (10 slots, zero escritor concorrente);
/// - isolamento estrito de estado entre TR e CT;
/// - contatos observaveis por ambos os times sem ignorar adversario ou congelar 10 bots;
/// - fonte unica de verdade da bomba (plant/defuse idempotentes, zero duplo plant/defuse/owner);
/// - trade & spacing mensuraveis;
/// - member loss nos 10 papeis em qualquer fase;
/// - rotacoes, fakes mecanicos e Retake A/B completos;
/// - denominador rigido sem descarte de falhas e sem mistura de builds;
/// - reset integral entre rounds sem vazamento de estado.
/// </summary>
public sealed class PositioningV4FiveVFiveIntegrationCoordinator
{
    public const double TradeWindowMaxSeconds = 3.5;
    public const double TradeMaxDistanceU = 650.0;
    public const double MinSafeSpacingU = 45.0;
    public const double DefuseTimeWithKitS = 5.5;
    public const double DefuseTimeWithoutKitS = 10.5;

    private readonly Dictionary<int, FiveVFiveAuthorityLease> _authorityBySlot = new();
    private readonly Dictionary<int, FiveVFiveTeamSide> _teamBySlot = new();
    private readonly HashSet<int> _deadSlots = new();
    private readonly Dictionary<int, FiveVFiveContactRecord> _activeContactsBySlot = new();
    private readonly List<FiveVFiveContactRecord> _contactHistory = new();
    private readonly Dictionary<string, FiveVFiveTradeEvent> _tradeEvents = new();
    private readonly Dictionary<string, FiveVFiveRoundDenominatorEntry> _denominatorLedger = new();

    public PositioningV4TrFullTeamCoordinator TrCoordinator { get; }
    public PositioningV4CtFullTeamExecutionCoordinator CtCoordinator { get; }

    public string? SessionBuildSha256 { get; private set; }
    public string? ActiveRoundUniqueId { get; private set; }
    public int ActiveRoundNumber { get; private set; }
    public FiveVFiveBombTruth? BombTruth { get; private set; }
    public FiveVFiveRetakePlan? ActiveRetakePlan { get; private set; }
    public FiveVFiveRotationDecision? LastRotationDecision { get; private set; }

    public int ActiveAuthorityCount => _authorityBySlot.Count;
    public int TrAuthorityCount => _authorityBySlot.Values.Count(a => a.Team == FiveVFiveTeamSide.TR);
    public int CtAuthorityCount => _authorityBySlot.Values.Count(a => a.Team == FiveVFiveTeamSide.CT);
    public int AuthorityCollisionBlocks { get; private set; }
    public int CrossTeamWriteBlocks { get; private set; }
    public int DuplicatePlantBlocks { get; private set; }
    public int DuplicateDefuseBlocks { get; private set; }
    public int LegacyProfileRejections { get; private set; }
    public int FriendlyBlockingDetections { get; private set; }
    public int TradeEligibleCount => _tradeEvents.Values.Count(e => e.Eligible);
    public int TradeSuccessCount => _tradeEvents.Values.Count(e => e.TradeSucceeded);
    public IReadOnlyList<FiveVFiveContactRecord> ContactHistory => _contactHistory;
    public IReadOnlyCollection<FiveVFiveRoundDenominatorEntry> DenominatorEntries => _denominatorLedger.Values;

    public PositioningV4FiveVFiveIntegrationCoordinator(
        PositioningV4TrFullTeamFeatureFlags trFlags,
        PositioningV4CtFeatureFlags ctFlags)
    {
        TrCoordinator = new PositioningV4TrFullTeamCoordinator(trFlags);
        CtCoordinator = new PositioningV4CtFullTeamExecutionCoordinator(ctFlags);
    }

    // =========================================================================
    // 1. DENOMINADOR RIGIDO E ISOLAMENTO DE BUILD
    // =========================================================================

    public bool TryDeclareAndArmRound(string roundUniqueId, int roundNumber, string buildSha256, out string reason)
    {
        if (string.IsNullOrWhiteSpace(roundUniqueId) || string.IsNullOrWhiteSpace(buildSha256))
        {
            reason = "INVALID_ROUND_OR_BUILD_ID";
            return false;
        }
        if (SessionBuildSha256 != null && !string.Equals(SessionBuildSha256, buildSha256, StringComparison.OrdinalIgnoreCase))
        {
            reason = "BUILD_MIXING_FORBIDDEN";
            return false;
        }
        if (_denominatorLedger.ContainsKey(roundUniqueId))
        {
            reason = "DUPLICATE_ROUND_ID_FORBIDDEN";
            return false;
        }

        SessionBuildSha256 ??= buildSha256;
        _denominatorLedger[roundUniqueId] = new FiveVFiveRoundDenominatorEntry(
            roundUniqueId, roundNumber, buildSha256, FiveVFiveRoundState.ROUND_ARMED, null, false);
        ActiveRoundUniqueId = roundUniqueId;
        ActiveRoundNumber = roundNumber;
        reason = "ROUND_ARMED";
        return true;
    }

    public bool TryStartRound(string roundUniqueId, out string reason)
    {
        if (!_denominatorLedger.TryGetValue(roundUniqueId, out var entry) || entry.State != FiveVFiveRoundState.ROUND_ARMED)
        {
            reason = "ROUND_NOT_ARMED";
            return false;
        }
        _denominatorLedger[roundUniqueId] = entry with { State = FiveVFiveRoundState.ROUND_STARTED, IncludedInDenominator = true };
        reason = "ROUND_STARTED_IN_DENOMINATOR";
        return true;
    }

    public bool TryRecordRoundOutcome(string roundUniqueId, FiveVFiveRoundState outcomeState, string? failureCategory, out string reason)
    {
        if (!_denominatorLedger.TryGetValue(roundUniqueId, out var entry))
        {
            reason = "UNKNOWN_ROUND_ID";
            return false;
        }
        // Fail-closed: INFRASTRUCTURE_ABORT is strictly forbidden once ROUND_STARTED has entered denominator
        if (entry.IncludedInDenominator && outcomeState == FiveVFiveRoundState.ROUND_INFRASTRUCTURE_ABORT)
        {
            reason = "INFRASTRUCTURE_ABORT_FORBIDDEN_AFTER_ROUND_STARTED";
            return false;
        }
        if (entry.State == FiveVFiveRoundState.ROUND_CLOSED)
        {
            reason = "ROUND_ALREADY_CLOSED";
            return false;
        }
        _denominatorLedger[roundUniqueId] = entry with { State = outcomeState, FailureCategory = failureCategory };
        reason = $"ROUND_OUTCOME_{outcomeState}";
        return true;
    }

    public bool TryDiscardRoundFromDenominator(string roundUniqueId, out string reason)
    {
        // Permanently forbidden once ROUND_STARTED
        if (_denominatorLedger.TryGetValue(roundUniqueId, out var entry) && entry.IncludedInDenominator)
        {
            reason = "DISCARDING_STARTED_ROUND_FORBIDDEN";
            return false;
        }
        reason = "ROUND_NOT_IN_DENOMINATOR";
        return false;
    }

    // =========================================================================
    // 2. COMMIT ATOMICO 10 BOTS (5 TR x 5 CT) + AUTORIDADE UNICA GLOBAL
    // =========================================================================

    public bool TryCommitTenBotRound(
        TrFullTeamPlan trPlan,
        PositioningV4CtFullTeamPlan ctPlan,
        int tick,
        out string reason)
    {
        if (trPlan == null || ctPlan == null || trPlan.Members.Count != 5 || ctPlan.Members.Count != 5)
        {
            reason = "INVALID_10_BOT_PLAN_CARDINALITY";
            return false;
        }

        // Verify zero slot overlap between TR and CT before committing anything
        var trSlots = trPlan.Members.Select(m => m.Slot).ToHashSet();
        var ctSlots = ctPlan.Members.Select(m => m.Slot).ToHashSet();
        if (trSlots.Count != 5 || ctSlots.Count != 5 || trSlots.Overlaps(ctSlots))
        {
            AuthorityCollisionBlocks++;
            reason = "SLOT_OVERLAP_OR_DUPLICATE_MOVEMENT_AUTHORITY";
            return false;
        }

        // Guard: reject any CT route containing legacy 1451->1449 or forbidden area 1733
        foreach (var cm in ctPlan.Members)
        {
            if (cm.CertifiedRoute != null)
            {
                if (cm.CertifiedRoute.OrderedNavAreas.Contains(1733))
                {
                    reason = "FORBIDDEN_AREA_1733_DETECTED";
                    return false;
                }
                if (cm.CertifiedRoute.Waypoints.Any(w => w.SourceAreaId == 1451 && w.AreaId == 1449 && w.ProfileKey != null))
                {
                    LegacyProfileRejections++;
                    reason = "LEGACY_1451_1449_SUPERSEDED_BY_PORTAL_CHAIN";
                    return false;
                }
            }
        }

        // Reset clean before commit
        ClearRuntimeStateOnly(tick - 1);

        bool trOk = TrCoordinator.TryCommitFreezePlan(trPlan, tick, slot => !_authorityBySlot.ContainsKey(slot));
        if (!trOk)
        {
            ClearRuntimeStateOnly(tick);
            reason = "TR_COMMIT_FAILED";
            return false;
        }

        foreach (var m in trPlan.Members)
        {
            if (!TryAcquireGlobalAuthority(m.Slot, FiveVFiveTeamSide.TR, FiveVFiveAuthorityOwner.TR_FULL_TEAM_V4, m.Role.ToString(), tick))
            {
                ClearRuntimeStateOnly(tick);
                reason = "TR_GLOBAL_AUTHORITY_COLLISION";
                return false;
            }
        }

        bool ctOk = CtCoordinator.TryCommitFreezePlan(ctPlan, tick, slot => !_authorityBySlot.ContainsKey(slot));
        if (!ctOk)
        {
            ClearRuntimeStateOnly(tick);
            reason = "CT_COMMIT_FAILED";
            return false;
        }

        foreach (var m in ctPlan.Members)
        {
            if (!TryAcquireGlobalAuthority(m.Slot, FiveVFiveTeamSide.CT, FiveVFiveAuthorityOwner.CT_FULL_TEAM_V4, m.Role.ToString(), tick))
            {
                ClearRuntimeStateOnly(tick);
                reason = "CT_GLOBAL_AUTHORITY_COLLISION";
                return false;
            }
        }

        BombTruth = new FiveVFiveBombTruth(
            FiveVFiveBombState.CARRIED,
            trPlan.BombCarrierSlot,
            null,
            null,
            null,
            trPlan.PlantTargetPoint.X,
            trPlan.PlantTargetPoint.Y,
            trPlan.PlantTargetPoint.Z,
            tick);

        reason = "TEN_BOT_COMMIT_OK";
        return true;
    }

    public bool TryAcquireGlobalAuthority(int slot, FiveVFiveTeamSide team, FiveVFiveAuthorityOwner owner, string roleName, int tick)
    {
        if (_deadSlots.Contains(slot)) return false;
        if (_authorityBySlot.ContainsKey(slot))
        {
            AuthorityCollisionBlocks++;
            return false;
        }
        _authorityBySlot[slot] = new FiveVFiveAuthorityLease(slot, team, owner, roleName, tick);
        _teamBySlot[slot] = team;
        return true;
    }

    public bool ValidateTeamWriteBoundary(FiveVFiveTeamSide writerTeam, int targetSlot)
    {
        if (!_teamBySlot.TryGetValue(targetSlot, out var slotTeam) || slotTeam != writerTeam)
        {
            CrossTeamWriteBlocks++;
            return false;
        }
        return true;
    }

    public FiveVFiveAuthorityLease? GetAuthority(int slot) =>
        _authorityBySlot.TryGetValue(slot, out var lease) ? lease : null;

    public bool CheckFriendlyBlocking(int slotA, float ax, float ay, int slotB, float bx, float by)
    {
        if (!_teamBySlot.TryGetValue(slotA, out var ta) || !_teamBySlot.TryGetValue(slotB, out var tb) || ta != tb)
            return false;
        double d = Math.Sqrt((ax - bx) * (ax - bx) + (ay - by) * (ay - by));
        if (d < 28.0)
        {
            FriendlyBlockingDetections++;
            return true;
        }
        return false;
    }

    // =========================================================================
    // 3. CONTATO REAL OBSERVAVEL POR AMBOS OS TIMES
    // =========================================================================

    public bool RecordContact(int observerSlot, int enemySlot, int contactAreaId, string sector, FiveVFiveContactType type, int tick, out string reason)
    {
        if (_deadSlots.Contains(observerSlot) || _deadSlots.Contains(enemySlot))
        {
            reason = "DEAD_PARTICIPANT_IGNORED";
            return false;
        }
        if (!_teamBySlot.TryGetValue(observerSlot, out var obsTeam) || !_teamBySlot.TryGetValue(enemySlot, out var enTeam) || obsTeam == enTeam)
        {
            reason = "INVALID_CONTACT_TEAMS";
            return false;
        }

        var rec = new FiveVFiveContactRecord(observerSlot, obsTeam, enemySlot, contactAreaId, sector, type, tick);
        _activeContactsBySlot[observerSlot] = rec;
        _contactHistory.Add(rec);
        reason = "CONTACT_RECORDED";
        return true;
    }

    public bool RecordLosLost(int observerSlot, int tick)
    {
        if (!_activeContactsBySlot.TryGetValue(observerSlot, out var prev)) return false;
        var lost = prev with { ContactType = FiveVFiveContactType.LOS_LOST, Tick = tick };
        _activeContactsBySlot[observerSlot] = lost;
        _contactHistory.Add(lost);
        return true;
    }

    public FiveVFiveContactRecord? GetContactState(int slot) =>
        _activeContactsBySlot.TryGetValue(slot, out var c) ? c : null;

    // =========================================================================
    // 4. BOMBA (FONTE UNICA DE VERDADE), PLANT E DEFUSE IDEMPOTENTES
    // =========================================================================

    public bool TryStartPlant(int trSlot, string currentSite, float x, float y, float z, int tick, out string reason)
    {
        if (!ValidateTeamWriteBoundary(FiveVFiveTeamSide.TR, trSlot))
        {
            reason = "CROSS_TEAM_PLANT_FORBIDDEN";
            return false;
        }
        if (BombTruth == null)
        {
            reason = "NO_BOMB_TRUTH";
            return false;
        }
        if (BombTruth.State == FiveVFiveBombState.PLANTING && BombTruth.PlantingSlot != trSlot)
        {
            DuplicatePlantBlocks++;
            reason = "DUPLICATE_PLANT_BLOCKED";
            return false;
        }
        if (!TrCoordinator.TryStartPlant(trSlot, currentSite, x, y, z, tick, out reason))
        {
            if (reason == "DUPLICATE_PLANT_BLOCKED") DuplicatePlantBlocks++;
            return false;
        }

        BombTruth = new FiveVFiveBombTruth(FiveVFiveBombState.PLANTING, trSlot, trSlot, null, null, x, y, z, tick);
        return true;
    }

    public bool InterruptPlant(int trSlot, int tick, string interruptReason)
    {
        if (BombTruth == null || BombTruth.State != FiveVFiveBombState.PLANTING || BombTruth.PlantingSlot != trSlot)
            return false;
        TrCoordinator.InterruptPlant(trSlot, tick, interruptReason);
        bool alive = !_deadSlots.Contains(trSlot);
        BombTruth = new FiveVFiveBombTruth(
            alive ? FiveVFiveBombState.CARRIED : FiveVFiveBombState.DROPPED,
            alive ? trSlot : null,
            null,
            null,
            null,
            BombTruth.X, BombTruth.Y, BombTruth.Z,
            tick);
        return true;
    }

    public bool CompletePlant(int trSlot, int tick, out string reason)
    {
        if (BombTruth == null)
        {
            reason = "NO_BOMB_TRUTH";
            return false;
        }
        if (BombTruth.State == FiveVFiveBombState.PLANTED_A || BombTruth.State == FiveVFiveBombState.PLANTED_B)
        {
            reason = "ALREADY_PLANTED_IDEMPOTENT";
            return false;
        }
        if (!TrCoordinator.CompletePlant(trSlot, tick, out reason))
            return false;

        string site = TrCoordinator.ActivePlan!.TargetBombsite;
        var st = string.Equals(site, "A", StringComparison.OrdinalIgnoreCase)
            ? FiveVFiveBombState.PLANTED_A
            : FiveVFiveBombState.PLANTED_B;
        BombTruth = new FiveVFiveBombTruth(st, null, null, null, site, BombTruth.X, BombTruth.Y, BombTruth.Z, tick);
        return true;
    }

    public bool TryPickupDroppedBomb(int trSlot, int tick, out string reason)
    {
        if (!ValidateTeamWriteBoundary(FiveVFiveTeamSide.TR, trSlot))
        {
            reason = "CT_CANNOT_CARRY_BOMB";
            return false;
        }
        if (BombTruth == null || BombTruth.State != FiveVFiveBombState.DROPPED)
        {
            reason = "BOMB_NOT_DROPPED";
            return false;
        }
        if (!TrCoordinator.TryPickupDroppedBomb(trSlot, tick, out reason))
            return false;

        BombTruth = new FiveVFiveBombTruth(FiveVFiveBombState.CARRIED, trSlot, null, null, null, BombTruth.X, BombTruth.Y, BombTruth.Z, tick);
        return true;
    }

    public bool TryStartDefuse(int ctSlot, int tick, out string reason)
    {
        if (!ValidateTeamWriteBoundary(FiveVFiveTeamSide.CT, ctSlot) || _deadSlots.Contains(ctSlot))
        {
            reason = "INVALID_DEFUSER_SLOT";
            return false;
        }
        if (BombTruth == null)
        {
            reason = "NO_BOMB_TRUTH";
            return false;
        }
        if (BombTruth.State == FiveVFiveBombState.DEFUSED)
        {
            reason = "ALREADY_DEFUSED_IDEMPOTENT";
            return false;
        }
        if (BombTruth.State == FiveVFiveBombState.DEFUSING)
        {
            if (BombTruth.DefusingSlot == ctSlot)
            {
                reason = "ALREADY_DEFUSING_IDEMPOTENT";
                return false;
            }
            DuplicateDefuseBlocks++;
            reason = "DUPLICATE_DEFUSE_BLOCKED";
            return false;
        }
        if (BombTruth.State != FiveVFiveBombState.PLANTED_A && BombTruth.State != FiveVFiveBombState.PLANTED_B)
        {
            reason = "BOMB_NOT_PLANTED";
            return false;
        }

        BombTruth = BombTruth with { State = FiveVFiveBombState.DEFUSING, DefusingSlot = ctSlot, LastUpdateTick = tick };
        reason = "DEFUSE_STARTED";
        return true;
    }

    public bool InterruptDefuse(int ctSlot, int tick)
    {
        if (BombTruth == null || BombTruth.State != FiveVFiveBombState.DEFUSING || BombTruth.DefusingSlot != ctSlot)
            return false;
        var plantedState = string.Equals(BombTruth.PlantedSite, "A", StringComparison.OrdinalIgnoreCase)
            ? FiveVFiveBombState.PLANTED_A
            : FiveVFiveBombState.PLANTED_B;
        BombTruth = BombTruth with { State = plantedState, DefusingSlot = null, LastUpdateTick = tick };
        return true;
    }

    public bool CompleteDefuse(int ctSlot, int tick, out string reason)
    {
        if (BombTruth == null)
        {
            reason = "NO_BOMB_TRUTH";
            return false;
        }
        if (BombTruth.State == FiveVFiveBombState.DEFUSED)
        {
            reason = "ALREADY_DEFUSED_IDEMPOTENT";
            return false;
        }
        if (BombTruth.State != FiveVFiveBombState.DEFUSING || BombTruth.DefusingSlot != ctSlot || _deadSlots.Contains(ctSlot))
        {
            reason = "INVALID_DEFUSE_COMPLETION";
            return false;
        }
        BombTruth = BombTruth with { State = FiveVFiveBombState.DEFUSED, DefusingSlot = null, LastUpdateTick = tick };
        reason = "BOMB_DEFUSED";
        return true;
    }

    // =========================================================================
    // 5. TRADE & SPACING
    // =========================================================================

    public FiveVFiveTradeEvent EvaluateTradeEligibility(
        string eventId, FiveVFiveTeamSide team, int allySlot, int traderSlot, int enemySlot,
        double distanceU, int tick)
    {
        bool traderAlive = _authorityBySlot.TryGetValue(traderSlot, out var lease) && lease.Team == team && !_deadSlots.Contains(traderSlot);
        bool eligible = traderAlive && distanceU <= TradeMaxDistanceU && allySlot != traderSlot;
        var ev = new FiveVFiveTradeEvent(
            eventId, team, allySlot, traderSlot, enemySlot, distanceU, tick, eligible, false,
            eligible ? "TRADE_ELIGIBLE_EVENT" : "TRADE_NOT_ELIGIBLE");
        _tradeEvents[eventId] = ev;
        return ev;
    }

    public bool RegisterTradeResponse(string eventId, int traderSlot, double reactionSeconds, double spacingU, bool acquiredAngleOrContact, out string reason)
    {
        if (!_tradeEvents.TryGetValue(eventId, out var ev) || !ev.Eligible || ev.TraderSlot != traderSlot)
        {
            reason = "TRADE_EVENT_NOT_ELIGIBLE";
            return false;
        }
        if (_deadSlots.Contains(traderSlot) || !_authorityBySlot.ContainsKey(traderSlot))
        {
            reason = "TRADER_NO_VALID_AUTHORITY";
            return false;
        }
        if (reactionSeconds > TradeWindowMaxSeconds || spacingU < MinSafeSpacingU || !acquiredAngleOrContact)
        {
            reason = "TRADE_WINDOW_OR_SPACING_VIOLATED";
            return false;
        }
        _tradeEvents[eventId] = ev with { TradeSucceeded = true, Reason = "TRADE_SUCCESS" };
        reason = "TRADE_SUCCESS";
        return true;
    }

    // =========================================================================
    // 6. MEMBER LOSS NOS 10 PAPEIS (5 TR + 5 CT)
    // =========================================================================

    public FiveVFiveMemberLossAudit HandleBotDeath(int deadSlot, string phaseAtDeath, float x, float y, float z, int tick, IReadOnlyDictionary<int, bool>? ctKits = null)
    {
        if (!_teamBySlot.TryGetValue(deadSlot, out var team))
        {
            return new FiveVFiveMemberLossAudit(deadSlot, FiveVFiveTeamSide.TR, phaseAtDeath, false, false, null, false, null, false, "UNKNOWN_SLOT");
        }

        _deadSlots.Add(deadSlot);
        bool revoked = _authorityBySlot.Remove(deadSlot);
        _activeContactsBySlot.Remove(deadSlot);

        bool bombAffected = false;
        int? newCarrier = null;
        bool defuseInterrupted = false;
        int? reassignedDefuser = null;

        if (team == FiveVFiveTeamSide.TR)
        {
            var trLoss = TrCoordinator.HandleMemberLoss(deadSlot, x, y, z, tick);
            if (trLoss.BombDropped && BombTruth != null)
            {
                bombAffected = true;
                newCarrier = trLoss.NewCarrierSlot;
                BombTruth = new FiveVFiveBombTruth(FiveVFiveBombState.DROPPED, null, null, null, null, x, y, z, tick);
            }
            return new FiveVFiveMemberLossAudit(
                deadSlot, team, phaseAtDeath, revoked, bombAffected, newCarrier, false, null, true, trLoss.Reason);
        }

        // CT member loss
        if (BombTruth != null && BombTruth.State == FiveVFiveBombState.DEFUSING && BombTruth.DefusingSlot == deadSlot)
        {
            InterruptDefuse(deadSlot, tick);
            defuseInterrupted = true;
        }
        if (ActiveRetakePlan != null && !ActiveRetakePlan.AbortSaveDueToTime)
        {
            var aliveCts = _authorityBySlot.Values
                .Where(a => a.Team == FiveVFiveTeamSide.CT && !_deadSlots.Contains(a.Slot))
                .Select(a => a.Slot)
                .OrderBy(s => s)
                .ToList();
            if (ActiveRetakePlan.DefuserSlot == deadSlot && aliveCts.Count > 0)
            {
                reassignedDefuser = aliveCts.FirstOrDefault(s => ctKits != null && ctKits.TryGetValue(s, out bool hk) && hk);
                if (reassignedDefuser == 0) reassignedDefuser = aliveCts[0];
                bool hasKit = ctKits != null && ctKits.TryGetValue(reassignedDefuser.Value, out bool k) && k;
                ActiveRetakePlan = ActiveRetakePlan with
                {
                    DefuserSlot = reassignedDefuser,
                    DefuserHasKit = hasKit,
                    StagingParticipants = aliveCts,
                    CoverSlots = aliveCts.Where(s => s != reassignedDefuser.Value).ToList(),
                    Reason = "RETAKE_DEFUSER_REASSIGNED_AFTER_LOSS",
                };
            }
        }

        return new FiveVFiveMemberLossAudit(
            deadSlot, team, phaseAtDeath, revoked, false, null, defuseInterrupted, reassignedDefuser, true, "CT_MEMBER_LOSS_REASSIGNED");
    }

    // =========================================================================
    // 7. ROTACOES & FAKES MECANICOS
    // =========================================================================

    public FiveVFiveRotationDecision EvaluateCtRotation(
        FiveVFiveRotationAction action,
        IReadOnlyList<int> sectorSlots,
        int confirmedEnemyCount,
        bool bombSpottedOrPlanted,
        bool cancelOrFakeDetected)
    {
        var aliveSector = sectorSlots.Where(s => _authorityBySlot.TryGetValue(s, out var l) && l.Team == FiveVFiveTeamSide.CT && !_deadSlots.Contains(s)).OrderBy(s => s).ToList();
        if (cancelOrFakeDetected || action is FiveVFiveRotationAction.CANCEL_ROTATION or FiveVFiveRotationAction.RETURN_AFTER_FAKE)
        {
            LastRotationDecision = new FiveVFiveRotationDecision(action, Array.Empty<int>(), aliveSector, true, "ROTATION_CANCELLED_OR_RETURNED_AFTER_FAKE");
            return LastRotationDecision;
        }

        // Preserve at least 1 anchor if bomb not yet confirmed/planted and < 3 enemies confirmed
        int keepAnchors = (!bombSpottedOrPlanted && confirmedEnemyCount < 3 && aliveSector.Count >= 1) ? 1 : 0;
        var anchors = aliveSector.Take(keepAnchors).ToList();
        var rotators = aliveSector.Skip(keepAnchors).ToList();

        LastRotationDecision = new FiveVFiveRotationDecision(
            rotators.Count > 0 ? action : FiveVFiveRotationAction.HOLD_ANCHOR,
            rotators,
            anchors,
            false,
            rotators.Count > 0 ? "CT_ROTATION_APPROVED_ANCHOR_PRESERVED" : "CT_HOLD_ANCHOR_ONLY");
        return LastRotationDecision;
    }

    // =========================================================================
    // 8. RETAKE A & RETAKE B COMPLETOS
    // =========================================================================

    public FiveVFiveRetakePlan BuildRetakePlan(
        string plantedSite,
        IReadOnlyDictionary<int, bool> kitByCtSlot,
        double bombTimeRemainingS,
        int tick)
    {
        string site = string.Equals(plantedSite, "A", StringComparison.OrdinalIgnoreCase) ? "A" : "B";
        var aliveCts = _authorityBySlot.Values
            .Where(a => a.Team == FiveVFiveTeamSide.CT && !_deadSlots.Contains(a.Slot))
            .Select(a => a.Slot)
            .OrderBy(s => s)
            .ToList();

        if (aliveCts.Count == 0)
        {
            ActiveRetakePlan = new FiveVFiveRetakePlan(site, true, null, false, Array.Empty<int>(), Array.Empty<int>(), bombTimeRemainingS, "NONE", "NO_ALIVE_CT_FOR_RETAKE");
            return ActiveRetakePlan;
        }

        int defuserSlot = aliveCts.FirstOrDefault(s => kitByCtSlot.TryGetValue(s, out bool hk) && hk);
        bool hasKit = defuserSlot > 0;
        if (!hasKit) defuserSlot = aliveCts[0];

        double requiredDefuseS = hasKit ? DefuseTimeWithKitS : DefuseTimeWithoutKitS;
        bool abortSave = bombTimeRemainingS < requiredDefuseS;
        var coverSlots = aliveCts.Where(s => s != defuserSlot).ToList();
        string staging = site == "A" ? "CT_TICKET_AND_JUNGLE_STAGING" : "MARKET_DOOR_PORTAL_CHAIN_AND_SHORT_STAGING";

        ActiveRetakePlan = new FiveVFiveRetakePlan(
            Bombsite: site,
            AbortSaveDueToTime: abortSave,
            DefuserSlot: abortSave ? null : defuserSlot,
            DefuserHasKit: hasKit,
            StagingParticipants: abortSave ? Array.Empty<int>() : aliveCts,
            CoverSlots: abortSave ? Array.Empty<int>() : coverSlots,
            BombTimeRemainingS: bombTimeRemainingS,
            StagingZone: staging,
            Reason: abortSave ? "ABORT_SAVE_INSUFFICIENT_BOMB_TIME" : $"RETAKE_{site}_COMMITTED_WITH_STAGING");
        return ActiveRetakePlan;
    }

    // =========================================================================
    // 9. RESET INTEGRAL ENTRE ROUNDS (ZERO ESTADO VAZANDO)
    // =========================================================================

    public void EndRoundAndReset(string roundUniqueId, FiveVFiveRoundState finalState, int tick, string? failureCategory = null)
    {
        if (_denominatorLedger.TryGetValue(roundUniqueId, out var entry) && entry.State != FiveVFiveRoundState.ROUND_CLOSED)
        {
            if (entry.State == FiveVFiveRoundState.ROUND_STARTED)
            {
                _denominatorLedger[roundUniqueId] = entry with { State = finalState, FailureCategory = failureCategory };
            }
            _denominatorLedger[roundUniqueId] = _denominatorLedger[roundUniqueId] with { State = FiveVFiveRoundState.ROUND_CLOSED };
        }
        ClearRuntimeStateOnly(tick);
        ActiveRoundUniqueId = null;
    }

    private void ClearRuntimeStateOnly(int tick)
    {
        TrCoordinator.OnRoundEndOrUnload(tick, "FIVE_V_FIVE_ROUND_RESET");
        CtCoordinator.OnRoundEndOrUnload(tick, "FIVE_V_FIVE_ROUND_RESET");
        _authorityBySlot.Clear();
        _teamBySlot.Clear();
        _deadSlots.Clear();
        _activeContactsBySlot.Clear();
        _contactHistory.Clear();
        _tradeEvents.Clear();
        BombTruth = null;
        ActiveRetakePlan = null;
        LastRotationDecision = null;
    }
}
