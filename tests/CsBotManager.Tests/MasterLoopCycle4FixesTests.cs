using System.IO;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public class MasterLoopCycle4FixesTests
{
    private static string FindRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "src", "CsBotManager", "MovementAuthorityIsolation.cs")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate CsBot repo root.");
    }

    [Fact]
    public void MovementAuthorityIsolation_NeverZeroesNativePathLengthOrIndex()
    {
        string path = Path.Combine(FindRepoRoot(), "src", "CsBotManager", "MovementAuthorityIsolation.cs");
        string content = File.ReadAllText(path);

        Assert.DoesNotContain("OffsetPathLength) = 0", content);
        Assert.DoesNotContain("OffsetPathIndex) = 0", content);
    }

    [Fact]
    public void EvaluateActivePlantAssist_RespectsLateGraceAndEquipTimeout()
    {
        // Normal (>12s): grace = 1.0s
        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.ReleaseNative,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, false, true, false, false, 0.7f, 30f));

        // Late round (<=12s): grace = 0.5s -> EquipC4 at 0.7s
        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.EquipC4,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, false, true, false, false, 0.7f, 10f));

        // Safety timeout: normal grace (1.0s) + 2.0s = 3.0s without C4 equipped -> ReleaseNative
        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.ReleaseNative,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, false, true, false, false, 3.0f, 30f));

        // Safety timeout: late grace (0.5s) + 2.0s = 2.5s without C4 equipped -> ReleaseNative
        Assert.Equal(
            BotLocomotionDriver.C4ActivePlantAssistAction.ReleaseNative,
            BotLocomotionDriver.EvaluateActivePlantAssist(true, true, false, false, true, false, false, 2.5f, 10f));
    }

    [Theory]
    [InlineData(50.0f, 0.0f, 3.0f, false)]
    [InlineData(120.0f, 12.0f, 3.0f, false)]
    [InlineData(120.0f, 0.0f, 1.79f, false)]
    [InlineData(120.0f, 0.0f, 1.8f, true)]
    [InlineData(200.0f, 4.5f, 2.5f, true)]
    public void ShouldInjectNativeFallbackUsercmdAssist_MatchesThresholds(
        float rawDist2D,
        float curSpeed2D,
        float nativeStallSeconds,
        bool expected)
    {
        Assert.Equal(
            expected,
            NativeCcsBotLocomotionBridge.ShouldInjectNativeFallbackUsercmdAssist(rawDist2D, curSpeed2D, nativeStallSeconds));
    }
}
