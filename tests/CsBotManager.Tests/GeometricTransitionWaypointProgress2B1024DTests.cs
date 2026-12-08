using System;
using System.Collections.Generic;
using System.IO;
using CsBotManager;
using Xunit;

namespace CsBotManager.Tests;

public class GeometricTransitionWaypointProgress2B1024DTests
{
    private static NavMeshGraph LoadMirageNavMesh()
    {
        if (NavMeshGraph.Default != null) return NavMeshGraph.Default;
        string repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        string navPath = Path.Combine(repoRoot, "src", "CsBotManager", "NavMesh", "de_mirage.nav.json");
        Assert.True(File.Exists(navPath), $"NavMesh nao encontrado em {navPath}");
        var nav = NavMeshGraph.LoadFromFile(navPath);
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void RampWaypointAdvancesWhenBotMatchesProjectedNavMeshGroundZ()
    {
        var nav = LoadMirageNavMesh();
        var transitions = new List<RouteTransitionWaypoint>
        {
            new()
            {
                Name = "t_a_ramp_mid",
                X = 500.0f, Y = -1555.0f, Z = -215.0f,
                NavMeshArea = 0,
                TransitionType = TransitionWaypointType.RAMP,
                ArrivalRadius = 80f, ExitRadius = 98f,
                IsFinalApproachReachable = true,
                NextWaypoint = "t_a_ramp_entry",
            },
            new()
            {
                Name = "t_a_ramp_entry",
                X = 320.0f, Y = -1590.0f, Z = -168.0f,
                NavMeshArea = 1133,
                TransitionType = TransitionWaypointType.RAMP,
                ArrivalRadius = 72f, ExitRadius = 88f,
                IsFinalApproachReachable = true,
                NextWaypoint = string.Empty,
            }
        };

        var exec = new GeometricTransitionExecutor();
        int idx = 0;
        var res = exec.EvaluateStep(
            roundId: 36,
            tick: 99000,
            elapsedSeconds: 3.0,
            transitions: transitions,
            currentIndex: ref idx,
            x: 499.0f, y: -1559.1f, z: -261.4f,
            speed2D: 120.0,
            teammateBlocking: false,
            exitPathValid: true,
            navMesh: nav);

        Assert.True(res.SubwaypointAdvanced);
        Assert.Equal(1, idx);
    }

    [Fact]
    public void StepUpWaypointDoesNotAdvanceWithoutRealVerticalGain()
    {
        var nav = LoadMirageNavMesh();
        var transitions = new List<RouteTransitionWaypoint>
        {
            new()
            {
                Name = "a_tetris_top_control",
                X = 500.0f, Y = -1555.0f, Z = -215.0f,
                NavMeshArea = 1185,
                TransitionType = TransitionWaypointType.STEP_UP,
                ArrivalRadius = 58f, ExitRadius = 88f,
                IsFinalApproachReachable = true,
                NextWaypoint = "next_wp",
            },
            new()
            {
                Name = "next_wp",
                X = 320.0f, Y = -1590.0f, Z = -168.0f,
                NavMeshArea = 1133,
                TransitionType = TransitionWaypointType.SITE_ENTRY,
                ArrivalRadius = 72f, ExitRadius = 88f,
                IsFinalApproachReachable = true,
                NextWaypoint = string.Empty,
            }
        };

        var exec = new GeometricTransitionExecutor();
        int idx = 0;
        var res = exec.EvaluateStep(
            roundId: 36,
            tick: 99000,
            elapsedSeconds: 3.0,
            transitions: transitions,
            currentIndex: ref idx,
            x: 499.0f, y: -1559.1f, z: -261.4f,
            speed2D: 120.0,
            teammateBlocking: false,
            exitPathValid: true,
            navMesh: nav);

        Assert.False(res.SubwaypointAdvanced);
        Assert.Equal(0, idx);
    }

    [Fact]
    public void DifferentFloorBotStillBlockedByVerticalTolerance()
    {
        var nav = LoadMirageNavMesh();
        var transitions = new List<RouteTransitionWaypoint>
        {
            new()
            {
                Name = "t_a_ramp_mid",
                X = 500.0f, Y = -1555.0f, Z = -215.0f,
                NavMeshArea = 0,
                TransitionType = TransitionWaypointType.RAMP,
                ArrivalRadius = 80f, ExitRadius = 98f,
                IsFinalApproachReachable = true,
                NextWaypoint = "t_a_ramp_entry",
            },
            new()
            {
                Name = "t_a_ramp_entry",
                X = 320.0f, Y = -1590.0f, Z = -168.0f,
                NavMeshArea = 1133,
                TransitionType = TransitionWaypointType.RAMP,
                ArrivalRadius = 72f, ExitRadius = 88f,
                IsFinalApproachReachable = true,
                NextWaypoint = string.Empty,
            }
        };

        var exec = new GeometricTransitionExecutor();
        int idx = 0;
        var res = exec.EvaluateStep(
            roundId: 36,
            tick: 99000,
            elapsedSeconds: 3.0,
            transitions: transitions,
            currentIndex: ref idx,
            x: 499.0f, y: -1559.1f, z: -120.0f, // 138u acima do chão NavMesh (-258.5) e 95u acima de -215
            speed2D: 120.0,
            teammateBlocking: false,
            exitPathValid: true,
            navMesh: nav);

        Assert.False(res.SubwaypointAdvanced);
        Assert.Equal(0, idx);
    }
}
