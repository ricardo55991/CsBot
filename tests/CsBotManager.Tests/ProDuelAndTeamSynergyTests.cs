using CsBotManager.Combat;
using CsBotManager.Tactics;
using Xunit;

namespace CsBotManager.Tests;

public sealed class ProDuelAndTeamSynergyTests
{
    [Fact]
    public void Item05_CombatAdapter_BlocksFriendlyFireInCorridorLane()
    {
        var friendlies = new List<(float X, float Y, float Z)>
        {
            (150f, 5f, 0f) // Directly between shooter (0,0,0) and target (400,0,0)
        };
        bool blocked = CombatAdapter.HasFriendlyInFireLane(0f, 0f, 0f, 400f, 0f, 0f, friendlies);
        Assert.True(blocked);

        var safeFriendlies = new List<(float X, float Y, float Z)>
        {
            (150f, 180f, 0f), // Lateral wide offset
            (550f, 0f, 0f)    // Behind the target
        };
        Assert.False(CombatAdapter.HasFriendlyInFireLane(0f, 0f, 0f, 400f, 0f, 0f, safeFriendlies));
    }

    [Fact]
    public void Item06_ProDuelController_ComputesPreAimWeaponProfilesAndHonestTelemetry()
    {
        // Pre-aim never looks into ground; maintains eye-level projection along corridor
        var (_, _, preAimZ) = ProDuelAndPreAimController.ComputePreAimLookPoint(0f, 0f, -100f, 500f, 0f, -164f);
        Assert.True(preAimZ >= -140f && preAimZ <= -60f);

        // Weapon braking limits
        var rifle = ProDuelAndPreAimController.ClassifyWeaponProfile("weapon_ak47", 700f);
        var awp = ProDuelAndPreAimController.ClassifyWeaponProfile("weapon_awp", 900f);
        var smgClose = ProDuelAndPreAimController.ClassifyWeaponProfile("weapon_mp9", 350f);
        Assert.False(rifle.AllowCloseRunAndGun);
        Assert.True(awp.MaxSafeShotSpeedUnitsPerSec < rifle.MaxSafeShotSpeedUnitsPerSec);
        Assert.True(smgClose.AllowCloseRunAndGun);

        // Angular error calculation + honest bottleneck reporting
        float exactErr = ProDuelAndPreAimController.ComputeAngularErrorDegrees(0f, 0f, 0f, 0f, 0f, 500f, 0f, 0f);
        Assert.InRange(exactErr, 0f, 0.5f);

        var duelCtrl = new ProDuelAndPreAimController();
        duelCtrl.RecordVisualEncounterTick(1, "Bot1", 6, "weapon_ak47", 0f, 25f, 0f, 0f, 64f, 500f, 0f, 64f, 180f, 10.0f);
        duelCtrl.RecordShotFired(1, 180f, 10.3f);
        duelCtrl.RecordDeathOutcome(6, 1, 10.6f);

        duelCtrl.RecordVisualEncounterTick(2, "Bot2", 7, "weapon_ak47", 0f, 20f, 0f, 0f, 64f, 500f, 0f, 64f, 160f, 11.0f);
        duelCtrl.RecordShotFired(2, 160f, 11.2f);
        duelCtrl.RecordDeathOutcome(7, 2, 11.5f);

        duelCtrl.RecordVisualEncounterTick(3, "Bot3", 8, "weapon_ak47", 0f, 22f, 0f, 0f, 64f, 500f, 0f, 64f, 175f, 12.0f);
        duelCtrl.RecordShotFired(3, 175f, 12.3f);
        duelCtrl.RecordDeathOutcome(8, 3, 12.7f);

        var summary = duelCtrl.BuildSummarySnapshot();
        string json = System.Text.Json.JsonSerializer.Serialize(summary);
        Assert.Contains("\"native_aim_bottleneck_detected\":true", json);
        Assert.Contains("\"data_nature\":\"REAL\"", json);
    }

    [Fact]
    public void Item14_PlayerIntentTracker_RequiresTwoSecondsContinuousDwell()
    {
        Assert.False(PlayerIntentTracker.HasSustainedDwell("janela_meio", "janela_meio", 10.0f, 11.2f));
        Assert.False(PlayerIntentTracker.HasSustainedDwell("conector", "janela_meio", 10.0f, 13.0f));
        Assert.True(PlayerIntentTracker.HasSustainedDwell("janela_meio", "janela_meio", 10.0f, 12.1f));
    }

    [Fact]
    public void Item15_TrMacroPivot_ChecksViableTradePartnerDistanceBeforeEarlyPivot()
    {
        var nearbyPartner = new List<(int, float, float, float)> { (2, 150f, 100f, 0f) };
        Assert.True(TrMacroPivotController.HasViableTradePartnerNearby(0f, 0f, 0f, nearbyPartner));

        var distantOnly = new List<(int, float, float, float)> { (2, 950f, 400f, 0f) };
        Assert.False(TrMacroPivotController.HasViableTradePartnerNearby(0f, 0f, 0f, distantOnly));
    }

    [Fact]
    public void Item16_BuddyEntryAndTradeCoordinator_EnforcesSpacingSwingAndTradeWindow()
    {
        var coord = new BuddyEntryAndTradeCoordinator();
        coord.ResetForRound();

        var (_, _, _, tooClose) = coord.ComputeBuddyFollowPoint(
            entryX: 100f, entryY: 0f, entryZ: 0f,
            entryMoveDirX: 1f, entryMoveDirY: 0f,
            buddyX: 40f, buddyY: 0f, // only 60u behind entry -> too close!
            entryEngaging: false);
        Assert.True(tooClose);

        var (swingX, swingY, _, _) = coord.ComputeBuddyFollowPoint(
            entryX: 100f, entryY: 0f, entryZ: 0f,
            entryMoveDirX: 1f, entryMoveDirY: 0f,
            buddyX: -120f, buddyY: 60f,
            entryEngaging: true);
        Assert.True(MathF.Abs(swingY) > 100f); // Lateral swing around entry, not behind their back
        Assert.True(swingX > 100f);

        // Trade window opens only when trader is close enough (<= 520u) and lasts 1.8s
        Assert.Null(coord.OpenTradeWindowOnEntryDeath(1, 2, 700f, 300f, 0f, 0f, 20f));
        var opened = coord.OpenTradeWindowOnEntryDeath(1, 2, 240f, 300f, 0f, 0f, 20f);
        Assert.NotNull(opened);
        Assert.NotNull(coord.GetActiveTradeWindowForTrader(2, 21.0f));
        Assert.Null(coord.GetActiveTradeWindowForTrader(2, 22.0f)); // Expired after 1.8s
    }
}
