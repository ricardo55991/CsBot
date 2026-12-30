using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Commands;
using CsBotManager.Domain;
using CsBotManager.Tactics;
using Xunit;

namespace CsBotManager.Tests;

public sealed class FormationAndCommandRouterTests
{
    [Fact]
    public void Item10_MapSiteResolver_ResolvesExactTokensAndRejectsSubstringBug()
    {
        // "Bombsite A" MUST resolve to A, never B despite containing letter 'b'
        var resA = MapSiteResolver.Resolve("Bombsite A");
        Assert.Equal(ResolvedSite.A, resA.Site);

        var resA2 = MapSiteResolver.Resolve("Rampa A / Caverna");
        Assert.Equal(ResolvedSite.A, resA2.Site);

        var resB = MapSiteResolver.Resolve("Apartamentos B");
        Assert.Equal(ResolvedSite.B, resB.Site);

        var resMid = MapSiteResolver.Resolve("Janela do Meio");
        Assert.Equal(ResolvedSite.Mid, resMid.Site);

        // Unknown sector or ambiguous composite must not guess A or B
        var resUnknown = MapSiteResolver.Resolve("Setor Inexistente XYZ");
        Assert.Equal(ResolvedSite.Unknown, resUnknown.Site);

        var resAmb = MapSiteResolver.Resolve("Caverna / Tapete");
        Assert.Equal(ResolvedSite.Unknown, resAmb.Site);
        Assert.True(resAmb.IsAmbiguous);

        // TacticId resolution without substring leakage
        Assert.Equal(ResolvedSite.A, MapSiteResolver.ResolveFromTacticIdOrOrder("ct_stack_a", null, "Bombsite A"));
        Assert.Equal(ResolvedSite.B, MapSiteResolver.ResolveFromTacticIdOrOrder("tr_exec_b_split", null, "Bombsite B"));
        Assert.Equal(ResolvedSite.Unknown, MapSiteResolver.ResolveFromTacticIdOrOrder("tactic_without_bombsite", null, null));
    }

    [Fact]
    public void Item11_FormationSeatAllocator_ReservesHumanClaimAndAllocatesRealBotsOnlyWithoutFakeSlots()
    {
        var members = new List<RealRosterMember>
        {
            new(5, IsHuman: true, IsAlive: true, CsTeam.CounterTerrorist, "Ricardo", 0f, 0f, 0f, false, false, null),
            new(1, IsHuman: false, IsAlive: true, CsTeam.CounterTerrorist, "Bot1", -1200f, -1500f, 0f, false, false, BotRole.Anchor),
            new(2, IsHuman: false, IsAlive: true, CsTeam.CounterTerrorist, "Bot2", -1100f, -1600f, 0f, true, false, BotRole.AWPer),
            new(3, IsHuman: false, IsAlive: true, CsTeam.CounterTerrorist, "Bot3", -1300f, -1550f, 0f, false, false, BotRole.Rotator),
            new(4, IsHuman: false, IsAlive: true, CsTeam.CounterTerrorist, "Bot4", -1400f, -1400f, 0f, false, false, BotRole.EntryFragger),
        };

        var validClaims = new List<HumanSeatClaim>
        {
            new(5, 76561198000000001UL, ResolvedSite.Mid, "janela", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage")
        };

        var result = FormationSeatAllocator.AllocateCtSeats(
            FormationSeatAllocator.DefaultCt212Seats,
            members,
            validClaims,
            "de_mirage");

        Assert.True(result.IsValid);
        Assert.Equal(5, result.Entries.Count);
        Assert.Empty(result.UnfilledSeats);

        // No duplicate slots or seats
        var occupiedSlots = result.Entries.Where(e => e.Occupant != null).Select(e => e.Occupant!.Slot).ToList();
        Assert.Equal(5, occupiedSlots.Distinct().Count());
        Assert.All(occupiedSlots, slot => Assert.Contains(slot, new[] { 1, 2, 3, 4, 5 }));

        // Human took the Mid seat cleanly
        var midEntry = result.Entries.Single(e => e.Seat.Site == ResolvedSite.Mid);
        Assert.True(midEntry.IsHumanOccupied);
        Assert.Equal(5, midEntry.Occupant!.Slot);

        // 4 bots + 0 humans => 1 explicit declared gap, NO fake slot (10+i)
        var botsOnly = members.Where(m => !m.IsHuman).ToList();
        var gapped = FormationSeatAllocator.AllocateCtSeats(
            FormationSeatAllocator.DefaultCt212Seats,
            botsOnly,
            Array.Empty<HumanSeatClaim>(),
            "de_mirage");

        Assert.True(gapped.IsValid);
        Assert.Single(gapped.UnfilledSeats);
        Assert.All(gapped.Entries.Where(e => e.Occupant != null), e => Assert.InRange(e.Occupant!.Slot, 1, 4));
    }

    [Fact]
    public void Item11_FormationSeatAllocator_InvalidatesStickyClaimOnWrongTeamOrMap()
    {
        var members = new List<RealRosterMember>
        {
            new(5, IsHuman: true, IsAlive: true, CsTeam.CounterTerrorist, "Ricardo", 0f, 0f, 0f, false, false, null),
            new(1, IsHuman: false, IsAlive: true, CsTeam.CounterTerrorist, "Bot1", 0f, 0f, 0f, false, false, null),
            new(2, IsHuman: false, IsAlive: true, CsTeam.CounterTerrorist, "Bot2", 0f, 0f, 0f, true, false, null),
            new(3, IsHuman: false, IsAlive: true, CsTeam.CounterTerrorist, "Bot3", 0f, 0f, 0f, false, false, null),
            new(4, IsHuman: false, IsAlive: true, CsTeam.CounterTerrorist, "Bot4", 0f, 0f, 0f, false, false, null),
        };

        var staleClaims = new List<HumanSeatClaim>
        {
            new(5, 76561198000000001UL, ResolvedSite.Mid, "janela", HumanClaimScope.StickyMatch, CsTeam.Terrorist, "de_mirage"),
            new(5, 76561198000000001UL, ResolvedSite.B, "tapete", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_dust2")
        };

        var result = FormationSeatAllocator.AllocateCtSeats(
            FormationSeatAllocator.DefaultCt212Seats,
            members,
            staleClaims,
            "de_mirage");

        // Neither stale claim applied, and slot 5 did not crash or steal another seat illegitimately
        Assert.True(result.IsValid);
        Assert.DoesNotContain(result.Entries, e => e.IsHumanOccupied && e.Seat.Site == ResolvedSite.Mid);
        Assert.DoesNotContain(result.Entries, e => e.IsHumanOccupied && e.Seat.Site == ResolvedSite.B);
    }

    [Fact]
    public void Item12_TeamPlanStore_HumanTicketBlocksStaleAsyncLlmOverwrite()
    {
        var store = new TeamPlanStore();
        store.ResetForMatch("match_phase3");
        store.ResetForRound(3);

        var t1 = store.BeginTicket(CsTeam.Terrorist, CommandDomain.Plan, 76561198000000001UL, 5, 100);
        var t2 = store.BeginTicket(CsTeam.Terrorist, CommandDomain.Plan, 76561198000000001UL, 5, 110);

        var humanPlan = new TacticalPlan
        {
            SelectedTactic = "tr_rush_b",
            TacticName = "Rush B"
        };
        var staleLlmPlan = new TacticalPlan
        {
            SelectedTactic = "tr_default_a",
            TacticName = "Default A"
        };

        Assert.True(store.TryCommitPlan(t2, humanPlan, out string commitErr), commitErr);
        Assert.False(store.TryCommitPlan(t1, staleLlmPlan, out string rejectErr));
        Assert.Contains("SupersededTicket", rejectErr);
        Assert.Equal("tr_rush_b", store.GetPlanForTeam(CsTeam.Terrorist)?.SelectedTactic);
    }

    [Fact]
    public void Item13_UnifiedHumanCommandRouter_HandlesNegationAntonymsSitesAndDropSafely()
    {
        var hold = UnifiedHumanCommandRouter.Parse("segura agora");
        Assert.Equal(HumanCommandIntentKind.HoldExecute, hold.Intent);

        var dontEnter = UnifiedHumanCommandRouter.Parse("não entra");
        Assert.Equal(HumanCommandIntentKind.HoldExecute, dontEnter.Intent);
        Assert.True(dontEnter.HasNegation);

        var negHoldThenEnter = UnifiedHumanCommandRouter.Parse("não segura, entra");
        Assert.Equal(HumanCommandIntentKind.ExecuteNow, negHoldThenEnter.Intent);

        var flashA = UnifiedHumanCommandRouter.Parse("banga A");
        Assert.Equal(HumanCommandIntentKind.SupportFlash, flashA.Intent);
        Assert.Equal(ResolvedSite.A, flashA.TargetSite);

        var resume = UnifiedHumanCommandRouter.Parse("despausar");
        Assert.Equal(HumanCommandIntentKind.ResumeMatch, resume.Intent);

        var dropAk = UnifiedHumanCommandRouter.Parse("me dá uma AK");
        Assert.Equal(HumanCommandIntentKind.DropWeapon, dropAk.Intent);
        Assert.Equal("ak47", dropAk.RequestedWeapon);

        var ownWeapon = UnifiedHumanCommandRouter.Parse("estou com AK");
        Assert.NotEqual(HumanCommandIntentKind.DropWeapon, ownWeapon.Intent);

        var claimRound = UnifiedHumanCommandRouter.Parse("eu fico meio nesse round");
        Assert.Equal(HumanCommandIntentKind.ClaimPosition, claimRound.Intent);
        Assert.Equal(ResolvedSite.Mid, claimRound.TargetSite);
        Assert.Equal(CommandTemporalScope.CurrentRoundOnly, claimRound.Scope);

        var claimSticky = UnifiedHumanCommandRouter.Parse("fixo meio sempre");
        Assert.Equal(HumanCommandIntentKind.ClaimPosition, claimSticky.Intent);
        Assert.Equal(ResolvedSite.Mid, claimSticky.TargetSite);
        Assert.Equal(CommandTemporalScope.StickyAcrossRounds, claimSticky.Scope);

        var whenPop = UnifiedHumanCommandRouter.Parse("entra quando estourar");
        Assert.Equal(HumanCommandIntentKind.ExecuteNow, whenPop.Intent);
        Assert.Equal(CommandTriggerCondition.WhenUtilityPops, whenPop.Trigger);
    }
}
