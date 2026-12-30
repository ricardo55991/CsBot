using System.IO;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public class MasterLoopCycle5FixesTests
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
    public void ComputeNativeFallbackLateralAssistMoves_DeflectsAndAlternatesAfterThreshold()
    {
        // Antes de 1.8s: não injeta desvio lateral
        Assert.False(NativeCcsBotLocomotionBridge.ComputeNativeFallbackLateralAssistMoves(
            0f, 0f, 100f, 0f, 0f, 200f, 0f, 1.5f, false, out float f0, out float l0));
        Assert.Equal(0f, f0);
        Assert.Equal(0f, l0);

        // Fase 0 (2.0s): desvio +65° -> com yaw=0° e alvo em +X, leftMove > 0
        Assert.True(NativeCcsBotLocomotionBridge.ComputeNativeFallbackLateralAssistMoves(
            0f, 0f, 100f, 0f, 0f, 200f, 0f, 2.0f, false, out float f1, out float l1));
        Assert.True(f1 > 0f);
        Assert.True(l1 > 100f);

        // Fase 1 (3.2s): alterna para -65° -> leftMove < 0
        Assert.True(NativeCcsBotLocomotionBridge.ComputeNativeFallbackLateralAssistMoves(
            0f, 0f, 100f, 0f, 0f, 200f, 0f, 3.2f, true, out float f2, out float l2));
        Assert.True(f2 > 0f);
        Assert.True(l2 < -100f);
    }

    [Fact]
    public void MovementAuthorityIsolation_NoPrematureFlagBypassAndNoPathZeroing()
    {
        string path = Path.Combine(FindRepoRoot(), "src", "CsBotManager", "MovementAuthorityIsolation.cs");
        string content = File.ReadAllText(path);

        Assert.DoesNotContain("OffsetPathLength) = 0", content);
        Assert.DoesNotContain("OffsetPathIndex) = 0", content);
        Assert.DoesNotContain("if (requiresNativeSpecial)", content);
    }
}
