using System;
using System.Collections.Generic;
using System.IO;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4OpeningNavSteer2B12R6Tests
{
    private static NavMeshGraph LoadMirageNavMesh()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !File.Exists(Path.Combine(dir.FullName, "AGENTS.md")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var nav = NavMeshGraph.LoadFromFile(Path.Combine(dir!.FullName, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void OpeningTransit_KeepsInternalNavSteerFallbackEnabled_WhileStagingApproachEnforcesStrictCertifiedTraversal()
    {
        var nav = LoadMirageNavMesh();
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true,
        };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);

        var bots = new List<FreezeBotInput>
        {
            new(2, "SUPPORT", false, true, false, true, 1216f, 32f, -164f),
            new(5, "LURK", false, true, false, true, 1296f, 208f, -160f),
        };
        var spots = new List<TeamSpotInput>
        {
            new("tr_b_tapete_window_market_awp", CanonicalSector.B, true, true, -1200f, 680f, -64f),
            new("tr_b_apps_house_staging", CanonicalSector.B, true, true, -1040f, 600f, -64f),
        };

        var plan = coord.Planner.BuildFreezeTimePlan(nav, 1, "B", "hash_r6_test", bots, spots, true);
        Assert.NotNull(plan);
        Assert.True(coord.TryCommitFreezePlan(plan!, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(101, bothAlive: true, c4AndObjectiveValid: true));

        // 1) Em OPENING_TRANSIT dentro da area certificada inicial -> DisableInternalNavSteerFallback deve ser FALSE
        //    (mantendo useInternalNavSteerFallback = true para desvio de escadas/corrimoes no T-Spawn)
        int startArea = coord.BotA!.Route.OpeningRoute!.NavAreas[0];
        Assert.True(nav.TryGetAreaView(startArea, out var avStart));
        var cmdOpening = coord.EvaluateBotTick(
            botSlot: coord.BotA.BotSlot, tick: 102,
            x: avStart.Cx, y: avStart.Cy, z: avStart.Cz, speed2D: 215.0,
            activeWeapon: "weapon_ak47", weaponDeployReady: true,
            isAlive: true, enemyVisible: false, hasContact: false, tookDamage: false, criticalSound: false,
            c4Valid: true, objectiveValid: true, plantIntent: false,
            nearestTeammateDistU: 200.0, nearestTeammateSpeedUps: 215.0,
            occupancyCleanAtHandoff: true, nav: nav, currentNavAreaId: startArea,
            activeWeaponHandle: 42, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true);
        Assert.True(cmdOpening.V4Controlling);
        Assert.Equal(PositioningV4ExecutionPhase.OPENING_TRANSIT, cmdOpening.Phase);
        Assert.False(cmdOpening.DisableInternalNavSteerFallback);

        // 2) Em STAGING_APPROACH dentro de corredor certificado -> DisableInternalNavSteerFallback deve ser TRUE
        coord.BotA.Phase = PositioningV4ExecutionPhase.STAGING_APPROACH;
        coord.BotA.NavAreaIndex = 0;
        int stArea = coord.BotA.Route.StagingRoute!.NavAreas[0];
        Assert.True(nav.TryGetAreaView(stArea, out var avSt));
        var cmdStaging = coord.EvaluateBotTick(
            botSlot: coord.BotA.BotSlot, tick: 103,
            x: avSt.Cx, y: avSt.Cy, z: avSt.Cz, speed2D: 215.0,
            activeWeapon: "weapon_ak47", weaponDeployReady: true,
            isAlive: true, enemyVisible: false, hasContact: false, tookDamage: false, criticalSound: false,
            c4Valid: true, objectiveValid: true, plantIntent: false,
            nearestTeammateDistU: 200.0, nearestTeammateSpeedUps: 215.0,
            occupancyCleanAtHandoff: true, nav: nav, currentNavAreaId: stArea,
            activeWeaponHandle: 42, nextPrimaryAttackTick: 90, ammoOrSecondaryValid: true);
        Assert.True(cmdStaging.V4Controlling);
        Assert.Equal(PositioningV4ExecutionPhase.STAGING_APPROACH, cmdStaging.Phase);
        Assert.True(cmdStaging.DisableInternalNavSteerFallback);
    }
}
