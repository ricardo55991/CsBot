using System;
using System.Collections.Generic;
using System.Linq;
using CsBotManager.PositioningV4.Communication;
using CsBotManager.PositioningV4.Economy;
using CsBotManager.PositioningV4.FiveVFive;
using CsBotManager.PositioningV4.Information;
using CsBotManager.PositioningV4.Utility;

namespace CsBotManager.PositioningV4.GlobalRound;

/// <summary>
/// Coordenador global de decisao por time e por round.
/// Comanda os planejadores locais por contratos explicitos sem duplicar steering ou autoridade local.
/// </summary>
public sealed class PositioningV4GlobalRoundCoordinator
{
    public const int DefaultReplanCooldownTicks = 128;
    public const int DefaultMaxReplansPerRound = 3;

    private readonly Dictionary<FiveVFiveTeamSide, ActivePlanRecord> _activePlanByTeam = new();
    private readonly Dictionary<FiveVFiveTeamSide, int> _lastReplanTickByTeam = new();
    private readonly Dictionary<FiveVFiveTeamSide, int> _replanCountByTeam = new();
    private readonly Dictionary<FiveVFiveTeamSide, string> _previousRoundPlanByTeam = new();
    private readonly Dictionary<FiveVFiveTeamSide, StyleAndDifficultyProfile> _profileByTeam = new()
    {
        [FiveVFiveTeamSide.TR] = StyleAndDifficultyProfile.Create(TacticalStyle.BALANCED, DifficultyTier.LEVEL_2_BASELINE),
        [FiveVFiveTeamSide.CT] = StyleAndDifficultyProfile.Create(TacticalStyle.BALANCED, DifficultyTier.LEVEL_2_BASELINE),
    };
    private readonly Dictionary<int, PlayerEconomyState> _economyBySlot = new();
    private readonly Dictionary<string, (string BuildSha, string Status, bool Started)> _denominatorRounds = new();

    public PositioningV4TeamInformationModel InfoModel { get; } = new();
    public PositioningV4InternalCommBus CommBus { get; } = new();
    public PositioningV4UtilityCoordinator UtilityCoordinator { get; } = new();

    public string? LockedBuildSha { get; private set; }
    public int ReplanCooldownBlocks { get; private set; }
    public int IrreversibleStateReplanBlocks { get; private set; }
    public int SecurityContractViolationBlocks { get; private set; }
    public int UnauthorizedPromotionBlocks { get; private set; }
    public int HandoffSuccessCount { get; private set; }
    public int HandoffAttemptCount { get; private set; }

    public ActivePlanRecord? GetActivePlan(FiveVFiveTeamSide team) =>
        _activePlanByTeam.TryGetValue(team, out var p) ? p : null;

    public StyleAndDifficultyProfile GetProfile(FiveVFiveTeamSide team) => _profileByTeam[team];

    public IReadOnlyDictionary<int, PlayerEconomyState> EconomyBySlot => _economyBySlot;

    public bool TryActivateUnapprovedProductionPromotion(out string reason)
    {
        UnauthorizedPromotionBlocks++;
        reason = "PRODUCTION_PROMOTION_NOT_AUTHORIZED";
        return false;
    }

    public bool TryApplyStyleAndDifficulty(FiveVFiveTeamSide team, StyleAndDifficultyProfile profile, out string reason)
    {
        if (profile.AllowsUnauthorizedSpecialMovement || profile.AllowsCrossTeamInformationAccess || profile.OverridesMovementAuthority)
        {
            SecurityContractViolationBlocks++;
            reason = "DIFFICULTY_CANNOT_MODIFY_SECURITY_CONTRACT";
            return false;
        }
        _profileByTeam[team] = profile;
        reason = "STYLE_AND_DIFFICULTY_APPLIED";
        return true;
    }

    public bool TryStartRoundInDenominator(string roundId, string buildSha, out string reason)
    {
        if (string.IsNullOrWhiteSpace(roundId) || string.IsNullOrWhiteSpace(buildSha))
        {
            reason = "INVALID_ID";
            return false;
        }
        if (LockedBuildSha != null && !string.Equals(LockedBuildSha, buildSha, StringComparison.OrdinalIgnoreCase))
        {
            reason = "BUILD_MIXING_FORBIDDEN";
            return false;
        }
        if (_denominatorRounds.ContainsKey(roundId))
        {
            reason = "DUPLICATE_ROUND_ID_FORBIDDEN";
            return false;
        }
        LockedBuildSha ??= buildSha;
        _denominatorRounds[roundId] = (buildSha, "ROUND_STARTED", true);
        reason = "ROUND_STARTED";
        return true;
    }

    public bool TryDiscardRound(string roundId, out string reason)
    {
        if (_denominatorRounds.TryGetValue(roundId, out var r) && r.Started)
        {
            reason = "DISCARDING_STARTED_ROUND_FORBIDDEN";
            return false;
        }
        reason = "ROUND_NOT_STARTED";
        return false;
    }

    public IReadOnlyList<BuyActionResult> RunEconomyAndBuyPhase(
        int roundNumber,
        FiveVFiveTeamSide team,
        IReadOnlyList<PlayerEconomyState> teamPlayers,
        int consecutiveLosses,
        bool opponentExpectedEco,
        bool priorSaveCarryover,
        bool buyWindowOpen,
        out EconomyClass econClass)
    {
        econClass = PositioningV4EconomyAndBuyPolicy.ClassifyTeamEconomy(
            roundNumber, teamPlayers, consecutiveLosses, opponentExpectedEco, priorSaveCarryover);
        var buyResults = PositioningV4EconomyAndBuyPolicy.ExecuteTeamBuyPolicy(econClass, teamPlayers, buyWindowOpen);
        foreach (var br in buyResults)
        {
            _economyBySlot[br.Slot] = br.FinalInventory;
        }
        return buyResults;
    }

    public TrStrategyPlan SelectTrStrategy(
        EconomyClass econClass,
        IReadOnlyList<PlayerEconomyState> trPlayers,
        int aliveCount,
        double roundTimeRemainingS,
        out string reason)
    {
        if (aliveCount <= 1 && roundTimeRemainingS < 25.0)
        {
            reason = "LOW_ALIVE_LOW_TIME_SAVE";
            return TrStrategyPlan.SAVE;
        }

        int totalSmokes = trPlayers.Sum(p => p.SmokeCount);
        int totalFlashes = trPlayers.Sum(p => p.FlashCount);
        var profile = _profileByTeam[FiveVFiveTeamSide.TR];
        string? prev = _previousRoundPlanByTeam.TryGetValue(FiveVFiveTeamSide.TR, out var pr) ? pr : null;

        if (econClass == EconomyClass.ECO || totalSmokes == 0)
        {
            reason = totalSmokes == 0 ? "NO_SMOKE_FALLBACK_TO_PRESSURE_OR_DEFAULT" : "ECO_FAST_PRESSURE";
            return prev == nameof(TrStrategyPlan.A_PRESSURE) ? TrStrategyPlan.B_PRESSURE : TrStrategyPlan.A_PRESSURE;
        }

        if (profile.Style == TacticalStyle.CONTROLLED_DEFAULT)
        {
            reason = "STYLE_CONTROLLED_DEFAULT";
            return TrStrategyPlan.DEFAULT_MAP_CONTROL;
        }

        if (profile.AllowedTacticalComplexity >= 3 && totalSmokes >= 2 && totalFlashes >= 2 && prev == nameof(TrStrategyPlan.EXECUTE_A))
        {
            reason = "ANTI_REPETITION_MECHANICAL_FAKE_A_TO_B";
            return TrStrategyPlan.MECHANICAL_FAKE_A_TO_B;
        }

        if (prev == nameof(TrStrategyPlan.EXECUTE_A))
        {
            reason = "ANTI_REPETITION_EXECUTE_B";
            return TrStrategyPlan.EXECUTE_B;
        }

        reason = "FULL_UTILITY_EXECUTE_A";
        return TrStrategyPlan.EXECUTE_A;
    }

    public CtStrategyPlan SelectCtStrategy(
        EconomyClass econClass,
        IReadOnlyList<PlayerEconomyState> ctPlayers,
        string? plantedSite,
        double bombRemainingS,
        int confirmedA,
        int confirmedMid,
        int confirmedB,
        out string reason)
    {
        if (!string.IsNullOrWhiteSpace(plantedSite))
        {
            bool anyKit = ctPlayers.Any(p => p.HasDefuseKit);
            double minReq = anyKit ? 5.5 : 10.5;
            if (bombRemainingS < minReq)
            {
                reason = "POST_PLANT_INSUFFICIENT_TIME_SAVE";
                return CtStrategyPlan.SAVE;
            }
            reason = $"POST_PLANT_RETAKE_{plantedSite}";
            return string.Equals(plantedSite, "A", StringComparison.OrdinalIgnoreCase)
                ? CtStrategyPlan.RETAKE_A
                : CtStrategyPlan.RETAKE_B;
        }

        if (confirmedA >= 3) { reason = "CONFIRMED_A_HEAVY"; return CtStrategyPlan.A_HEAVY_RESPONSE; }
        if (confirmedB >= 3) { reason = "CONFIRMED_B_HEAVY"; return CtStrategyPlan.B_HEAVY_RESPONSE; }
        if (confirmedMid >= 2) { reason = "CONFIRMED_MID_REINFORCEMENT"; return CtStrategyPlan.MID_REINFORCEMENT; }

        reason = "CERTIFIED_BASELINE_STANDARD_2A_1MID_2B";
        return CtStrategyPlan.STANDARD_2A_1MID_2B;
    }

    public bool TryCommitInitialPlan(
        FiveVFiveTeamSide team,
        string planName,
        IReadOnlyList<string> reservedUtilities,
        bool structuralHandoffOk,
        int tick,
        out string reason)
    {
        HandoffAttemptCount++;
        if (!structuralHandoffOk)
        {
            reason = "STRUCTURAL_HANDOFF_FAILED";
            return false;
        }
        if (_activePlanByTeam.ContainsKey(team))
        {
            reason = "ACTIVE_PLAN_ALREADY_COMMITTED_USE_REPLAN";
            return false;
        }

        _activePlanByTeam[team] = new ActivePlanRecord(
            team, planName, 1, GlobalRoundState.EXECUTION_COMMITTED, tick, false, "INITIAL_COMMIT", reservedUtilities);
        _lastReplanTickByTeam[team] = tick;
        _replanCountByTeam[team] = 0;
        HandoffSuccessCount++;
        reason = "INITIAL_PLAN_COMMITTED_V1";
        return true;
    }

    public void MarkPlanIrreversible(FiveVFiveTeamSide team, GlobalRoundState newState)
    {
        if (_activePlanByTeam.TryGetValue(team, out var cur))
        {
            _activePlanByTeam[team] = cur with { GlobalState = newState, IsIrreversible = true };
        }
    }

    public bool TryReplan(
        FiveVFiveTeamSide team,
        string newPlanName,
        string triggerReason,
        double triggerConfidence,
        int expectedNewVersion,
        bool structuralHandoffOk,
        int tick,
        bool bombDroppedEmergencyOverride,
        out string reason)
    {
        if (!_activePlanByTeam.TryGetValue(team, out var cur))
        {
            reason = "NO_ACTIVE_PLAN_TO_REPLAN";
            return false;
        }
        if (expectedNewVersion != cur.PlanVersion + 1)
        {
            reason = "NON_MONOTONIC_OR_DUPLICATE_PLAN_VERSION_BLOCKED";
            return false;
        }
        if (cur.IsIrreversible && !bombDroppedEmergencyOverride)
        {
            IrreversibleStateReplanBlocks++;
            reason = "REPLAN_BLOCKED_IRREVERSIBLE_STATE";
            return false;
        }

        var profile = _profileByTeam[team];
        if (!bombDroppedEmergencyOverride && triggerConfidence < profile.ReplanConfidenceThreshold)
        {
            reason = "REPLAN_BELOW_CONFIDENCE_THRESHOLD";
            return false;
        }

        int lastTick = _lastReplanTickByTeam.TryGetValue(team, out var lt) ? lt : -9999;
        if (!bombDroppedEmergencyOverride && (tick - lastTick) < DefaultReplanCooldownTicks)
        {
            ReplanCooldownBlocks++;
            reason = "REPLAN_COOLDOWN_ACTIVE";
            return false;
        }

        int count = _replanCountByTeam.TryGetValue(team, out var c) ? c : 0;
        if (!bombDroppedEmergencyOverride && count >= DefaultMaxReplansPerRound)
        {
            reason = "MAX_REPLANS_PER_ROUND_REACHED";
            return false;
        }

        HandoffAttemptCount++;
        if (!structuralHandoffOk)
        {
            reason = "REPLAN_HANDOFF_FAILED";
            return false;
        }

        _activePlanByTeam[team] = cur with
        {
            PlanName = newPlanName,
            PlanVersion = cur.PlanVersion + 1,
            GlobalState = GlobalRoundState.REPLAN_COMMITTED,
            CommittedTick = tick,
            Reason = triggerReason,
        };
        _lastReplanTickByTeam[team] = tick;
        _replanCountByTeam[team] = count + 1;
        HandoffSuccessCount++;
        reason = $"REPLAN_COMMITTED_V{cur.PlanVersion + 1}";
        return true;
    }

    public bool HandleBombDroppedTrigger(int tick, out string reason)
    {
        var cur = GetActivePlan(FiveVFiveTeamSide.TR);
        if (cur == null)
        {
            reason = "NO_TR_PLAN";
            return false;
        }
        return TryReplan(
            FiveVFiveTeamSide.TR,
            "RECOVER_DROPPED_BOMB",
            "BOMB_DROPPED_MANDATORY_REPLAN",
            1.0,
            cur.PlanVersion + 1,
            structuralHandoffOk: true,
            tick: tick,
            bombDroppedEmergencyOverride: true,
            out reason);
    }

    public void EndRoundAndReset(string? roundId = null, string finalStatus = "ROUND_COMPLETED", bool resetEconomyCarryover = false)
    {
        if (roundId != null && _denominatorRounds.TryGetValue(roundId, out var r))
        {
            _denominatorRounds[roundId] = (r.BuildSha, finalStatus, r.Started);
        }
        foreach (var kv in _activePlanByTeam)
        {
            _previousRoundPlanByTeam[kv.Key] = kv.Value.PlanName;
        }
        _activePlanByTeam.Clear();
        _lastReplanTickByTeam.Clear();
        _replanCountByTeam.Clear();
        InfoModel.Reset();
        CommBus.Reset();
        UtilityCoordinator.Reset();
        if (resetEconomyCarryover)
        {
            _economyBySlot.Clear();
            _previousRoundPlanByTeam.Clear();
        }
    }
}
