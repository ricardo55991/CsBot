using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class UtilityLifecycleAndLineupTests
{
    [Fact]
    public void Item17_UtilityLifecycle_NoDetonationWithoutRealEventAndDedupWorks()
    {
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(2);

        // Reservation blocks duplicate plan, but creates ZERO active spatial effects until real detonation!
        var res = tracker.TryClaimReservation(1, CsTeam.CounterTerrorist, "smoke", "caverna", 10.0f);
        Assert.NotNull(res);
        var dup = tracker.TryClaimReservation(2, CsTeam.CounterTerrorist, "smoke", "caverna", 10.2f);
        Assert.Null(dup);
        Assert.Empty(tracker.GetActiveEffects(10.5f));

        // Cancel on thrower death frees reservation cleanly
        tracker.CancelPendingByThrower(1, "ThrowerDied");
        Assert.Equal(1, tracker.TotalCancelled);

        // Real release -> EventInfernoStartburn (no Userid) correlated unambiguously
        tracker.TryClaimReservation(3, CsTeam.CounterTerrorist, "molotov", "caverna", 12.0f);
        tracker.RecordGrenadeReleased(3, CsTeam.CounterTerrorist, "weapon_incgrenade", 12.6f);
        var fire = tracker.RecordDetonated(501, "molotov", null, null, -250f, -200f, -160f, null, 13.8f, 7.0f);
        Assert.NotNull(fire);
        Assert.Equal(3, fire!.OwnerSlot);
        Assert.Equal(CsTeam.CounterTerrorist, fire.OwnerTeam);

        // Duplicate detonation entityId must not double-count
        var dupDet = tracker.RecordDetonated(501, "molotov", null, null, -250f, -200f, -160f, null, 14.0f, 7.0f);
        Assert.NotNull(dupDet);
        Assert.Equal(1, tracker.TotalDetonated);

        tracker.RecordExpired(501, "molotov");
        Assert.Empty(tracker.GetActiveEffects(14.5f));
    }

    [Fact]
    public void Item18_SupportFlashCoordinator_RequiresInventoryAndRealReleaseConfirmation()
    {
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(1);
        var flashCoord = new SupportFlashCoordinator();
        flashCoord.ResetForRound();

        var noFlashTeam = new List<FlashSupportCandidate>
        {
            new(2, "BotA", 0, 0, 0, HasFlashbang: false, DistanceToTarget: 150f),
            new(3, "BotB", 0, 0, 0, HasFlashbang: false, DistanceToTarget: 220f)
        };
        // Sobrecarga legada sem alvo geométrico deve ser recusada (Frente 2)
        var legacyRejected = flashCoord.TryBeginSupportFlash(tracker, 0, "Ricardo", noFlashTeam, CsTeam.CounterTerrorist, ResolvedSite.A, "caverna", 20.0f, out string legacyReason);
        Assert.Null(legacyRejected);
        Assert.Equal("FLASH_MISSING_GEOMETRIC_TARGET", legacyReason);

        var rejected = flashCoord.TryBeginSupportFlashWithTarget(tracker, 0, "Ricardo", noFlashTeam, CsTeam.CounterTerrorist, ResolvedSite.A, "caverna", true, 100f, -1500f, -160f, true, "APPROVED_SAFE", 20.0f, out string reason);
        Assert.Null(rejected);
        Assert.Equal("NoTeammateOwnsFlashbang", reason);

        var withFlash = new List<FlashSupportCandidate>
        {
            new(2, "BotA", 0, 0, 0, HasFlashbang: false, DistanceToTarget: 100f),
            new(4, "BotC", 0, 0, 0, HasFlashbang: true, DistanceToTarget: 260f)
        };
        var req = flashCoord.TryBeginSupportFlashWithTarget(tracker, 0, "Ricardo", withFlash, CsTeam.CounterTerrorist, ResolvedSite.A, "caverna", true, 100f, -1500f, -160f, true, "APPROVED_SAFE", 21.0f, out _);
        Assert.NotNull(req);
        Assert.Equal(4, req!.ThrowerSlot);
        Assert.False(req.ReleasedConfirmed);

        // Wrong thrower does not confirm
        Assert.Null(flashCoord.OnFlashReleased(2, 21.5f));
        var released = flashCoord.OnFlashReleased(4, 21.6f);
        Assert.NotNull(released);
        Assert.True(released!.ReleasedConfirmed);

        var det = flashCoord.OnFlashDetonated(4, 22.8f);
        Assert.NotNull(det);
        Assert.True(det!.DetonatedConfirmed);
    }

    [Fact]
    public void Item19_LineupCatalogAndToken_LoadsJsonProjectsAnglesAndBlocksWrongWeapon()
    {
        string jsonPath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "MapProfiles", "de_mirage_lineups.json"));
        var catalog = new UtilityLineupCatalog();
        int loaded = catalog.LoadFromJsonFile(jsonPath);
        Assert.True(loaded >= 8, $"Expected >= 8 lineups in {jsonPath}, got {loaded}");

        // Negative pitch in Source 2 points upward (+Z)
        var (_, _, lookZUp) = UtilityLineupCatalog.ComputeAimPointFromAngles(0f, 0f, -100f, pitchDeg: -24f, yawDeg: 0f, projectionDistance: 600f);
        Assert.True(lookZUp > -100f);

        // Throw execution token blocks shooting with wrong active weapon (AK-47 = 7 vs Smoke = 45)
        var smokeTok = new UtilityThrowExecutionToken("res_1", 2, expectedDefIndex: 45, "tr_a_stairs", 10.0f);
        Assert.False(smokeTok.CanInjectAttack(7));
        Assert.True(smokeTok.CanInjectAttack(45));

        // Molotov (46) accepts CT Incendiary (48)
        var moloTok = new UtilityThrowExecutionToken("res_2", 3, expectedDefIndex: 46, "ct_molo", 10.0f);
        Assert.True(moloTok.CanInjectAttack(48));
    }

    [Fact]
    public void Item20_SmokeTacticalImpact_OwnSmokeAndUnknownOriginNeverTriggerEnemyPressure()
    {
        var ctOwnSmoke = new ActiveUtilityEffect(101, 1, "smoke", CsTeam.CounterTerrorist, 1, -250f, -200f, -160f, ResolvedSite.A, "caverna", 15f, 33f);
        var ctViewOwn = UtilityLifecycleTracker.EvaluateSmokeTacticalImpact(ctOwnSmoke, CsTeam.CounterTerrorist);
        Assert.True(ctViewOwn.UpdatePhysicalOcclusion);
        Assert.False(ctViewOwn.TriggersEnemyPressure);

        var trViewCtSmoke = UtilityLifecycleTracker.EvaluateSmokeTacticalImpact(ctOwnSmoke, CsTeam.Terrorist);
        Assert.True(trViewCtSmoke.TriggersEnemyPressure);

        var unknownOriginSmoke = new ActiveUtilityEffect(102, 1, "smoke", null, null, 0f, 0f, 0f, ResolvedSite.Unknown, string.Empty, 16f, 34f);
        var unknownView = UtilityLifecycleTracker.EvaluateSmokeTacticalImpact(unknownOriginSmoke, CsTeam.CounterTerrorist);
        Assert.True(unknownView.UpdatePhysicalOcclusion);
        Assert.False(unknownView.TriggersEnemyPressure);
        Assert.Equal(ResolvedSite.Unknown, unknownView.Site);
    }

    [Fact]
    public void Item21_UtilityPlayScheduler_PreventsDuplicatesAndReassignsOnThrowerDeath()
    {
        var active = new List<ActiveUtilityEffect>
        {
            new(201, 1, "smoke", CsTeam.Terrorist, 1, 0, 0, 0, ResolvedSite.A, "escada_a", 20f, 38f)
        };
        var dupDecision = UtilityPlayScheduler.EvaluatePlayValue("smoke", "escada_a", CsTeam.Terrorist, true, false, 60f, active, 25f);
        Assert.False(dupDecision.ShouldThrow);

        var heNoInfo = UtilityPlayScheduler.EvaluatePlayValue("hegrenade", "caverna", CsTeam.CounterTerrorist, false, hasConfirmedEnemyPressureInSector: false, 60f, active, 25f);
        Assert.False(heNoInfo.ShouldThrow);

        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(1);
        var scheduler = new UtilityPlayScheduler();
        var r1 = tracker.TryClaimReservation(1, CsTeam.Terrorist, "smoke", "escada_a", 30f);
        Assert.NotNull(r1);
        scheduler.TrackPending(new PendingUtilityAssignment(r1!.ReservationId, 1, CsTeam.Terrorist, "smoke", "escada_a", 0, 30f));

        var reassigned = scheduler.OnThrowerDiedAndReassign(1, tracker, (_, _) => 2, 31f);
        Assert.NotNull(reassigned);
        Assert.Equal(2, reassigned!.ThrowerSlot);
        Assert.Equal(1, reassigned.ReassignAttempts);
    }

    [Fact]
    public void Item22_CompetitiveDropPolicy_EnforcesOptionAStrictCompetitiveRules()
    {
        // 1. CT CANNOT buy AK-47 from menu
        var ctBuyAk = EconomyManager.CompetitiveDropPolicy.EvaluateDropEligibility(
            CsTeam.CounterTerrorist, "ak47",
            buyTimeEnded: false, requesterInBuyZone: true, donorInBuyZone: true,
            donorPhysicallyOwnsWeapon: false, donorCash: 10000, isFinalRoundOfHalfOrMatch: false);
        Assert.False(ctBuyAk.Allowed);
        Assert.Contains("IllegalTeamWeapon", ctBuyAk.RejectReason);

        // 2. CT CAN transfer an AK-47 that a CT donor physically already recovered (cost = 0)
        var ctTransferSavedAk = EconomyManager.CompetitiveDropPolicy.EvaluateDropEligibility(
            CsTeam.CounterTerrorist, "ak47",
            buyTimeEnded: true, requesterInBuyZone: false, donorInBuyZone: false,
            donorPhysicallyOwnsWeapon: true, donorCash: 500, isFinalRoundOfHalfOrMatch: false);
        Assert.True(ctTransferSavedAk.Allowed);
        Assert.True(ctTransferSavedAk.TransferOwnedOnly);
        Assert.Equal(0, ctTransferSavedAk.Cost);

        // 3. Cannot buy drop after buytime or outside buyzone
        var lateBuy = EconomyManager.CompetitiveDropPolicy.EvaluateDropEligibility(
            CsTeam.CounterTerrorist, "m4a1",
            buyTimeEnded: true, requesterInBuyZone: true, donorInBuyZone: true,
            donorPhysicallyOwnsWeapon: false, donorCash: 9000, isFinalRoundOfHalfOrMatch: false);
        Assert.False(lateBuy.Allowed);
        Assert.Equal("BuyTimeEnded", lateBuy.RejectReason);

        var outZone = EconomyManager.CompetitiveDropPolicy.EvaluateDropEligibility(
            CsTeam.CounterTerrorist, "m4a1",
            buyTimeEnded: false, requesterInBuyZone: false, donorInBuyZone: true,
            donorPhysicallyOwnsWeapon: false, donorCash: 9000, isFinalRoundOfHalfOrMatch: false);
        Assert.False(outZone.Allowed);
        Assert.Equal("OutsideBuyZone", outZone.RejectReason);

        // 4. Donor must keep >= $2000 reserve on normal round, $0 on final round of half/match
        var normalReserveFail = EconomyManager.CompetitiveDropPolicy.EvaluateDropEligibility(
            CsTeam.Terrorist, "ak47",
            buyTimeEnded: false, requesterInBuyZone: true, donorInBuyZone: true,
            donorPhysicallyOwnsWeapon: false, donorCash: 4000, isFinalRoundOfHalfOrMatch: false);
        Assert.False(normalReserveFail.Allowed);

        var finalRoundPass = EconomyManager.CompetitiveDropPolicy.EvaluateDropEligibility(
            CsTeam.Terrorist, "ak47",
            buyTimeEnded: false, requesterInBuyZone: true, donorInBuyZone: true,
            donorPhysicallyOwnsWeapon: false, donorCash: 2800, isFinalRoundOfHalfOrMatch: true);
        Assert.True(finalRoundPass.Allowed);
        Assert.Equal(2700, finalRoundPass.Cost);
    }
}
