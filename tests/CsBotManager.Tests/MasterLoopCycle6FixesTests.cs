using System.IO;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public class MasterLoopCycle6FixesTests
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
    public void ComputeEffectiveMovementSpeed2D_CapsByRealDisplacementWhenSampleExists()
    {
        Assert.Equal(161.9f, NativeCcsBotLocomotionBridge.ComputeEffectiveMovementSpeed2D(161.9f, 0.0f, false));
        Assert.Equal(0.0f, NativeCcsBotLocomotionBridge.ComputeEffectiveMovementSpeed2D(161.9f, 0.0f, true));
        Assert.Equal(45.0f, NativeCcsBotLocomotionBridge.ComputeEffectiveMovementSpeed2D(45.0f, 180.0f, true));
        Assert.Equal(18.0f, NativeCcsBotLocomotionBridge.ComputeEffectiveMovementSpeed2D(210.0f, 18.0f, true));
    }

    [Fact]
    public void MovementAuthorityIsolation_PreservesNativePathInvariants()
    {
        string path = Path.Combine(FindRepoRoot(), "src", "CsBotManager", "MovementAuthorityIsolation.cs");
        string content = File.ReadAllText(path);

        Assert.DoesNotContain("OffsetPathLength) = 0", content);
        Assert.DoesNotContain("OffsetPathIndex) = 0", content);
        Assert.DoesNotContain("if (requiresNativeSpecial)", content);
    }
}
