using System.Text.Json;
using Xunit;

namespace CsBotManager.Tests;

public sealed class PlantAndRetakeClockTests
{
    [Fact]
    public void Item23_DeMirageJsonValidWithPlantSpotsAndAngularSafetyWorks()
    {
        string miragePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "MapProfiles", "de_mirage.json"));
        Assert.True(File.Exists(miragePath), $"Missing {miragePath}");

        using var doc = JsonDocument.Parse(File.ReadAllText(miragePath));
        Assert.True(doc.RootElement.TryGetProperty("plant_spots", out var spotsArr));
        Assert.True(spotsArr.GetArrayLength() >= 4);

        foreach (var spot in spotsArr.EnumerateArray())
        {
            Assert.True(spot.TryGetProperty("exposed_angles", out var angles));
            Assert.True(angles.GetArrayLength() >= 1);
            Assert.True(spot.TryGetProperty("data_nature", out _));
        }

        // Angular cover evaluation: blocked if recent damage or visible enemy
        Assert.False(SiteClearAndPlantController.EvaluateAngularPlantSafety(
            recentSiteDamage: true, visibleEnemyInSite: false, hasCoveringAllyInAngle: true, roundTimeRemaining: 40f, dwellSeconds: 5f));
        Assert.False(SiteClearAndPlantController.EvaluateAngularPlantSafety(
            recentSiteDamage: false, visibleEnemyInSite: true, hasCoveringAllyInAngle: true, roundTimeRemaining: 40f, dwellSeconds: 5f));

        // Allowed when covering ally holds exposed angle, or after 3.5s clean dwell, or under 12s desperation
        Assert.True(SiteClearAndPlantController.EvaluateAngularPlantSafety(
            recentSiteDamage: false, visibleEnemyInSite: false, hasCoveringAllyInAngle: true, roundTimeRemaining: 40f, dwellSeconds: 0.5f));
        Assert.False(SiteClearAndPlantController.EvaluateAngularPlantSafety(
            recentSiteDamage: false, visibleEnemyInSite: false, hasCoveringAllyInAngle: false, roundTimeRemaining: 40f, dwellSeconds: 1.5f));
        Assert.True(SiteClearAndPlantController.EvaluateAngularPlantSafety(
            recentSiteDamage: false, visibleEnemyInSite: true, hasCoveringAllyInAngle: false, roundTimeRemaining: 10.0f, dwellSeconds: 0.0f));
    }

    [Fact]
    public void Item24_DefuseClockEvaluation_ComputesExactKitNoKitTravelSlackAndFakeRules()
    {
        // With kit (5s) + 3s travel + 1.2s margin = 9.2s needed.
        // At 15s remaining: slack = 5.8s >= 5.5s => tap fake & half fake allowed
        var plentyKit = CtRetakeAndDefuseBrain.EvaluateDefuseClock(15.0f, hasKit: true, travelTimeSeconds: 3.0f);
        Assert.True(plentyKit.IsDefusePossible);
        Assert.True(plentyKit.CanClassicTapFake);
        Assert.True(plentyKit.CanHalfDefuseFake);
        Assert.False(plentyKit.MustSave);

        // At 10.0s remaining with kit + 3.0s travel: slack = 0.8s < 3.0s => NO fake allowed, stick!
        var tightKit = CtRetakeAndDefuseBrain.EvaluateDefuseClock(10.0f, hasKit: true, travelTimeSeconds: 3.0f);
        Assert.True(tightKit.IsDefusePossible);
        Assert.False(tightKit.CanClassicTapFake);
        Assert.False(tightKit.MustSave);

        // Without kit (10s) at 10.0s remaining + 3.0s travel: slack = -4.2s => mathematically impossible -> SAVE!
        var impossibleNoKit = CtRetakeAndDefuseBrain.EvaluateDefuseClock(10.0f, hasKit: false, travelTimeSeconds: 3.0f);
        Assert.False(impossibleNoKit.IsDefusePossible);
        Assert.True(impossibleNoKit.MustSave);
    }

    [Fact]
    public void Item24_NavMeshTravelEstimateAndShelterRelativeSaveLookWork()
    {
        string tmpNav = Path.Combine(Path.GetTempPath(), $"empty_nav_{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(tmpNav, "{\"version\":1,\"sub_version\":0,\"area_count\":0,\"ladder_count\":0,\"areas\":[]}");
            var nav = NavMeshGraph.LoadFromFile(tmpNav);
            float estSec = nav.EstimatePathTravelTimeSeconds(0f, 0f, 0f, 440f, 0f, 0f, speedUnitsPerSec: 220f);
            // Empty nav graph uses 1.25 * 440 / 220 = 2.5s
            Assert.InRange(estSec, 2.4f, 2.6f);
        }
        finally
        {
            if (File.Exists(tmpNav)) File.Delete(tmpNav);
        }

        // Save look points along vector toward bomb coordinates (never hardcoded Y > -1000 fallback angles)
        var (lxA, lyA, lzA) = BotLocomotionDriver.ComputeTacticalSaveShelterLook(-1200f, -1500f, -168f, -400f, -2100f, -170f);
        Assert.True(lxA > -1200f);
        Assert.True(lyA < -1500f);
        Assert.InRange(lzA, -120f, -100f);

        var (lxB, lyB, _) = BotLocomotionDriver.ComputeTacticalSaveShelterLook(-1600f, -500f, -168f, -1850f, 300f, -160f);
        Assert.True(lxB < -1600f);
        Assert.True(lyB > -500f);
    }
}
