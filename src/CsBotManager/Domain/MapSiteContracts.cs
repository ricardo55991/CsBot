using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Domain;

public enum ResolvedSite
{
    Unknown = 0,
    A = 1,
    B = 2,
    Mid = 3
}

public readonly record struct SiteResolutionResult(
    ResolvedSite Site,
    string CanonicalSectorId,
    string SourceKind,
    bool IsAmbiguous)
{
    public bool IsBombSite => Site is ResolvedSite.A or ResolvedSite.B;

    public static readonly SiteResolutionResult UnknownResult =
        new(ResolvedSite.Unknown, string.Empty, "Unresolved", false);
}

public enum CommandDomain
{
    Plan = 1,
    WeaponDrop = 2,
    UtilitySupport = 3,
    DebugNote = 4,
    MatchControl = 5
}

public readonly record struct PlanVersionTicket(
    string MatchId,
    long InternalRoundId,
    CsTeam Team,
    CommandDomain Domain,
    long Sequence,
    ulong AuthorSteamId,
    int AuthorSlot,
    int IssuedAtTick);
