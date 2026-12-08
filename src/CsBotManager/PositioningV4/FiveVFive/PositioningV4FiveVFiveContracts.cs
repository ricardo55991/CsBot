using System;
using System.Collections.Generic;

namespace CsBotManager.PositioningV4.FiveVFive;

public enum FiveVFiveTeamSide
{
    TR,
    CT,
}

public enum FiveVFiveAuthorityOwner
{
    NONE,
    TR_FULL_TEAM_V4,
    CT_FULL_TEAM_V4,
}

public enum FiveVFiveContactType
{
    NONE,
    ENGAGED_FRONTAL,
    ENGAGED_FLANK,
    ENGAGED_ROTATION,
    MULTI_CONTACT,
    LOS_LOST,
}

public enum FiveVFiveBombState
{
    CARRIED,
    DROPPED,
    PLANTING,
    PLANTED_A,
    PLANTED_B,
    DEFUSING,
    DEFUSED,
    DETONATED,
}

public enum FiveVFiveRotationAction
{
    HOLD_ANCHOR,
    CT_A_TO_B,
    CT_B_TO_A,
    CT_MID_TO_A,
    CT_MID_TO_B,
    CANCEL_ROTATION,
    RETURN_AFTER_FAKE,
    TR_CANCEL_AND_REGROUP,
}

public enum FiveVFiveRoundState
{
    ROUND_DECLARED,
    ROUND_ARMED,
    ROUND_STARTED,
    ROUND_COMPLETED,
    ROUND_STRUCTURAL_FAILURE,
    ROUND_INFRASTRUCTURE_ABORT,
    ROUND_INVALID_EVIDENCE,
    ROUND_CLOSED,
}

public sealed record FiveVFiveAuthorityLease(
    int Slot,
    FiveVFiveTeamSide Team,
    FiveVFiveAuthorityOwner Owner,
    string RoleName,
    int AcquiredTick);

public sealed record FiveVFiveContactRecord(
    int ObserverSlot,
    FiveVFiveTeamSide ObserverTeam,
    int EnemySlot,
    int ContactAreaId,
    string Sector,
    FiveVFiveContactType ContactType,
    int Tick);

public sealed record FiveVFiveBombTruth(
    FiveVFiveBombState State,
    int? CarrierSlot,
    int? PlantingSlot,
    int? DefusingSlot,
    string? PlantedSite,
    float X,
    float Y,
    float Z,
    int LastUpdateTick);

public sealed record FiveVFiveTradeEvent(
    string EventId,
    FiveVFiveTeamSide Team,
    int AllySlot,
    int TraderSlot,
    int EnemySlot,
    double DistanceU,
    int CreatedTick,
    bool Eligible,
    bool TradeSucceeded,
    string Reason);

public sealed record FiveVFiveRotationDecision(
    FiveVFiveRotationAction Action,
    IReadOnlyList<int> RotatingSlots,
    IReadOnlyList<int> PreservedAnchorSlots,
    bool Cancelled,
    string Reason);

public sealed record FiveVFiveRetakePlan(
    string Bombsite,
    bool AbortSaveDueToTime,
    int? DefuserSlot,
    bool DefuserHasKit,
    IReadOnlyList<int> StagingParticipants,
    IReadOnlyList<int> CoverSlots,
    double BombTimeRemainingS,
    string StagingZone,
    string Reason);

public sealed record FiveVFiveRoundDenominatorEntry(
    string RoundUniqueId,
    int RoundNumber,
    string BuildSha256,
    FiveVFiveRoundState State,
    string? FailureCategory,
    bool IncludedInDenominator);

public sealed record FiveVFiveMemberLossAudit(
    int DeadSlot,
    FiveVFiveTeamSide Team,
    string PhaseAtDeath,
    bool AuthorityRevoked,
    bool BombAffected,
    int? NewBombCarrierSlot,
    bool DefuseInterrupted,
    int? ReassignedDefuserSlot,
    bool ReplannedOrFallback,
    string Reason);
