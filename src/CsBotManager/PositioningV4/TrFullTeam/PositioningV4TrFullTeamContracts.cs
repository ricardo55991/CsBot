using System;
using System.Collections.Generic;

namespace CsBotManager.PositioningV4.TrFullTeam;

public enum TrFullTeamRole
{
    TR_ENTRY_1,
    TR_ENTRY_2,
    TR_SUPPORT,
    TR_LURK_OR_MAP_CONTROL,
    TR_BOMB_CARRIER,
}

public enum TrExecutionIntent
{
    TR_EXECUTE_A_BASELINE,
    TR_EXECUTE_B_BASELINE,
}

public enum TrExecutionPhase
{
    IDLE,
    SPAWN_EGRESS,
    STAGING,
    ENTRY_PUSH,
    SITE_CONTROL,
    PLANTING,
    POST_PLANT_HOLD,
    REGROUP_OR_CANCEL,
    ROUND_ENDED,
    ABORTED,
}

public enum TrBombLifecycleState
{
    CARRIED,
    DROPPED,
    PLANTING,
    PLANTED_A,
    PLANTED_B,
    DEFUSED,
}

public sealed record PositioningV4TrFullTeamFeatureFlags
{
    public bool PositioningV4TrFullTeamEnabled { get; init; } = false;
    public bool PositioningV4TrFiveBotEnabled { get; init; } = false;
    public bool PositioningV4TrPlantPostPlantEnabled { get; init; } = false;
    public bool PositioningV4TrShadowOnlyEnabled { get; init; } = false;

    public bool IsTrFullTeamActive => PositioningV4TrFullTeamEnabled && PositioningV4TrFiveBotEnabled;

    public static PositioningV4TrFullTeamFeatureFlags DefaultOff() => new();

    public static PositioningV4TrFullTeamFeatureFlags ActiveAll() => new()
    {
        PositioningV4TrFullTeamEnabled = true,
        PositioningV4TrFiveBotEnabled = true,
        PositioningV4TrPlantPostPlantEnabled = true,
        PositioningV4TrShadowOnlyEnabled = false,
    };
}

public sealed record TrFreezeBotInput(
    int Slot,
    bool IsAlive,
    bool HasC4,
    float SpawnX,
    float SpawnY,
    float SpawnZ);

public sealed record TrWaypoint(
    string Label,
    float X,
    float Y,
    float Z,
    float YawDeg);

public sealed record TrWatchIntent(
    string SpotId,
    string Sector,
    float ExpectedWatchYawDeg,
    float WatchArcDegrees,
    string ChokeCovered,
    bool FriendlyObstructionClear);

public sealed record TrMemberPlan(
    int Slot,
    TrFullTeamRole Role,
    int DepartureQueueIndex,
    int DepartureDelayTicks,
    bool IsBombCarrier,
    float MinSpacingU,
    int? TradePartnerSlot,
    string StagingSpotId,
    TrWaypoint StagingPoint,
    string EntryOrControlSpotId,
    TrWaypoint EntryOrControlPoint,
    string PostPlantSpotId,
    TrWaypoint PostPlantPoint,
    TrWatchIntent PostPlantWatchIntent,
    string FallbackSpotId,
    TrWaypoint FallbackPoint,
    string MemberPlanHash);

public sealed record TrFullTeamPlan(
    string PlanId,
    string PlanHash,
    int RoundId,
    string MapId,
    TrExecutionIntent Intent,
    string TargetBombsite,
    int BombCarrierSlot,
    string PlantTargetSpotId,
    TrWaypoint PlantTargetPoint,
    IReadOnlyList<TrMemberPlan> Members,
    double MaxExecutionTimeoutSeconds);

public sealed record TrBombStateSnapshot(
    TrBombLifecycleState State,
    int? CarrierSlot,
    int? PlantingSlot,
    string? PlantedSite,
    float X,
    float Y,
    float Z,
    int LastUpdateTick);

public sealed record TrMemberLossResult(
    int DeadSlot,
    TrFullTeamRole LostRole,
    bool AuthorityRevoked,
    bool BombDropped,
    int? NewCarrierSlot,
    int? PromotedEntrySlot,
    bool PlanCancelled,
    string Reason);

public sealed record TrTickDecision(
    int Slot,
    bool TrV4Controlling,
    TrFullTeamRole Role,
    TrExecutionPhase Phase,
    float TargetX,
    float TargetY,
    float TargetZ,
    float TargetYawDeg,
    bool HoldStop,
    bool RequestPlant,
    string Reason);
