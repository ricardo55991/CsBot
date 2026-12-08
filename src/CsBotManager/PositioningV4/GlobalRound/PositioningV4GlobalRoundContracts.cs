using System;
using System.Collections.Generic;
using CsBotManager.PositioningV4.FiveVFive;

namespace CsBotManager.PositioningV4.GlobalRound;

public enum GlobalRoundState
{
    ROUND_INITIALIZATION,
    ECONOMY_ASSESSMENT,
    PLAN_SELECTION,
    ROLE_ASSIGNMENT,
    STAGING,
    EXECUTION_COMMITTED,
    CONTACT_RESPONSE,
    REPLAN_PENDING,
    REPLAN_COMMITTED,
    PLANT_TRANSITION,
    POST_PLANT,
    RETAKE,
    SAVE,
    ROUND_ENDED,
}

public enum EconomyClass
{
    PISTOL,
    FULL_BUY,
    FORCE_BUY,
    HALF_BUY,
    ECO,
    ANTI_ECO,
    SAVE_CARRYOVER,
}

public enum UtilityType
{
    SMOKE,
    FLASH,
    HE,
    MOLOTOV_INCENDIARY,
}

public enum UtilityAuditStatus
{
    IMPLEMENTED,
    PARTIAL,
    ABSENT,
    NOT_PHYSICALLY_CERTIFIED,
}

public enum UtilityExecutionState
{
    RESERVED,
    THROWN,
    DETONATED,
    FALLBACK_APPLIED,
    FAILED,
}

public enum InfoType
{
    ENEMY_SEEN,
    ENEMY_LOST,
    ENEMY_COUNT_ESTIMATE,
    BOMB_SEEN,
    BOMB_DROPPED,
    BOMB_RECOVERED,
    UTILITY_SEEN,
    AREA_CONTACT,
    AREA_CLEARED,
    AREA_UNCERTAIN,
    TEAMMATE_LOST,
    PLANT_HEARD_OR_OBSERVED,
    DEFUSE_STARTED,
    DEFUSE_INTERRUPTED,
}

public enum InfoOrigin
{
    OBSERVED,
    DERIVED,
    NOT_MEASURED,
}

public enum TrStrategyPlan
{
    EXECUTE_A,
    EXECUTE_B,
    DEFAULT_MAP_CONTROL,
    A_PRESSURE,
    B_PRESSURE,
    MECHANICAL_FAKE_A_TO_B,
    MECHANICAL_FAKE_B_TO_A,
    SAVE,
}

public enum CtStrategyPlan
{
    STANDARD_2A_1MID_2B,
    A_HEAVY_RESPONSE,
    B_HEAVY_RESPONSE,
    MID_REINFORCEMENT,
    PARTIAL_ROTATION,
    FULL_ROTATION,
    RETAKE_A,
    RETAKE_B,
    SAVE,
}

public enum CommMessageType
{
    CONTACT_A,
    CONTACT_MID,
    CONTACT_B,
    BOMB_SPOTTED,
    BOMB_DROPPED,
    NEED_ROTATION,
    ROTATION_STARTED,
    ROTATION_CANCELLED,
    EXECUTE_COMMITTED,
    PLANTING,
    POST_PLANT,
    RETAKE_STARTED,
    DEFUSING,
    SAVE_CALLED,
    MEMBER_LOST,
    ROLE_REASSIGNED,
}

public enum TacticalStyle
{
    BALANCED,
    AGGRESSIVE,
    PASSIVE,
    UTILITY_HEAVY,
    FAST_EXECUTE,
    CONTROLLED_DEFAULT,
}

public enum DifficultyTier
{
    LEVEL_1_CONSERVATIVE,
    LEVEL_2_BASELINE,
    LEVEL_3_REACTIVE,
    LEVEL_4_HIGH_TEMPO,
}

public sealed record StyleAndDifficultyProfile(
    TacticalStyle Style,
    DifficultyTier Tier,
    double ReactionDelaySeconds,
    double CommitmentThreshold,
    double ReplanConfidenceThreshold,
    double MinSpacingU,
    int AllowedTacticalComplexity,
    double UtilityFrequencyWeight,
    double AggressionWeight,
    double HoldDurationSeconds,
    double RotationSensitivity,
    bool AllowsUnauthorizedSpecialMovement = false,
    bool AllowsCrossTeamInformationAccess = false,
    bool OverridesMovementAuthority = false)
{
    public static StyleAndDifficultyProfile Create(TacticalStyle style, DifficultyTier tier)
    {
        var (react, commit, replanConf, spacing, complexity, utilFreq, aggr, holdS, rotSens) = tier switch
        {
            DifficultyTier.LEVEL_1_CONSERVATIVE => (0.45, 0.72, 0.75, 110.0, 1, 0.55, 0.35, 14.0, 0.45),
            DifficultyTier.LEVEL_2_BASELINE     => (0.28, 0.65, 0.65, 95.0,  2, 0.75, 0.55, 11.0, 0.65),
            DifficultyTier.LEVEL_3_REACTIVE     => (0.18, 0.60, 0.58, 85.0,  3, 0.88, 0.68, 9.0,  0.78),
            _                                   => (0.12, 0.55, 0.52, 75.0,  3, 0.95, 0.80, 7.5,  0.88),
        };

        if (style == TacticalStyle.AGGRESSIVE) aggr = Math.Min(1.0, aggr + 0.18);
        else if (style == TacticalStyle.PASSIVE) { aggr = Math.Max(0.15, aggr - 0.18); holdS += 3.0; }
        else if (style == TacticalStyle.UTILITY_HEAVY) utilFreq = Math.Min(1.0, utilFreq + 0.15);
        else if (style == TacticalStyle.FAST_EXECUTE) { commit = Math.Max(0.45, commit - 0.10); holdS = Math.Max(5.0, holdS - 2.5); }
        else if (style == TacticalStyle.CONTROLLED_DEFAULT) { holdS += 2.0; rotSens = Math.Max(0.35, rotSens - 0.08); }

        return new StyleAndDifficultyProfile(
            style, tier, react, commit, replanConf, spacing, complexity, utilFreq, aggr, holdS, rotSens,
            AllowsUnauthorizedSpecialMovement: false,
            AllowsCrossTeamInformationAccess: false,
            OverridesMovementAuthority: false);
    }
}

public sealed record PlayerEconomyState(
    int Slot,
    FiveVFiveTeamSide Team,
    string Role,
    int Money,
    string PrimaryWeapon,
    string PistolWeapon,
    bool HasArmor,
    bool HasHelmet,
    bool HasDefuseKit,
    bool HasC4,
    int SmokeCount,
    int FlashCount,
    int HeCount,
    int MolotovCount,
    bool SurvivedPreviousRound);

public sealed record BuyActionResult(
    int Slot,
    string Role,
    EconomyClass RoundEconomyClass,
    int MoneyBefore,
    int MoneySpent,
    int MoneyAfter,
    IReadOnlyList<string> PurchasedItems,
    PlayerEconomyState FinalInventory,
    bool BuyWindowOpen,
    string Reason);

public sealed record UtilityContract(
    string UtilityId,
    string ScenarioTag,
    FiveVFiveTeamSide Team,
    int OwnerSlot,
    UtilityType Type,
    float ThrowX, float ThrowY, float ThrowZ,
    float TargetX, float TargetY, float TargetZ,
    int TargetAreaId,
    int TimingTickOffset,
    string Condition,
    bool FriendlySafetyVerified,
    string FallbackAction,
    UtilityExecutionState State);

public sealed record TeamInfoItem(
    string InfoId,
    FiveVFiveTeamSide Team,
    int SourceSlot,
    InfoType Type,
    int Tick,
    int AreaId,
    string Sector,
    double Confidence,
    int ExpiryTick,
    InfoOrigin Origin,
    int CorroborationCount,
    IReadOnlyList<int> Consumers);

public sealed record InternalCommMessage(
    string MessageId,
    string DedupeKey,
    FiveVFiveTeamSide Team,
    int OriginSlot,
    IReadOnlyList<int> RecipientSlots,
    CommMessageType Type,
    int Tick,
    int ExpiryTick,
    int Priority,
    string CorrelatedStateReason);

public sealed record ActivePlanRecord(
    FiveVFiveTeamSide Team,
    string PlanName,
    int PlanVersion,
    GlobalRoundState GlobalState,
    int CommittedTick,
    bool IsIrreversible,
    string Reason,
    IReadOnlyList<string> ReservedUtilityIds);
