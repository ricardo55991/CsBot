using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.PositioningV4;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class Wave4_2FunctionalClosureTests
{
    private static string FindMirageNavGraphPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            var cand = Path.Combine(dir.FullName, "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json");
            if (File.Exists(cand)) return cand;
            var candLocal = Path.Combine(dir.FullName, "MapProfiles", "de_mirage_nav_graph.json");
            if (File.Exists(candLocal)) return candLocal;
            dir = dir.Parent;
        }
        throw new FileNotFoundException("de_mirage_nav_graph.json not found");
    }

    private static NavMeshGraph LoadMirageNav()
    {
        var nav = NavMeshGraph.LoadFromFile(FindMirageNavGraphPath());
        Assert.NotNull(nav);
        return nav!;
    }

    [Fact]
    public void W4F2_Arbitrator_CopiesSlotsOutsideBotStates_AndRecordsAntiFlashDiag()
    {
        var arb = new MovementArbitrator();
        arb.BeginTick(100, 10.0f);
        arb.SetAntiFlashLookOverride(7, -1000f, -2000f, -160f, 12.0f, 7, "utask_10_1");

        var slots = new HashSet<int>();
        arb.CopySlotsWithCollectingIntentsOrAntiFlashInto(slots, 10.5f);
        Assert.Contains(7, slots);

        // Quando expirado, não inclui
        slots.Clear();
        arb.CopySlotsWithCollectingIntentsOrAntiFlashInto(slots, 12.5f);
        Assert.DoesNotContain(7, slots);

        // Intent coletado fora de _botStates também é incluído
        arb.PublishIntent(new MovementIntent
        {
            BotSlot = 9,
            BotName = "Bot9",
            GameTick = 100,
            CurrentTime = 10.0f,
            Source = MovementIntentSource.TacticalNavigation,
            Kind = MovementCommandKind.HoldStop,
            Reason = "AntiFlashTurnAway",
            ExpiresAtTime = 11.8f,
            IsStopping = true,
            IsHoldAuthorized = true
        });
        slots.Clear();
        arb.CopySlotsWithCollectingIntentsOrAntiFlashInto(slots, 10.5f);
        Assert.Contains(9, slots);

        // Preempção na Etapa B via ClearAntiFlashLookOverride deve registrar motivo real
        arb.ClearAntiFlashLookOverride(7, "ENEMY_VISIBLE", "StageB_CombatThreat");
        Assert.True(arb.TryGetAntiFlashDiag(7, out var diag));
        Assert.True(diag.Preempted);
        Assert.Equal("ENEMY_VISIBLE", diag.InterruptReason);
        Assert.Equal("StageB_CombatThreat", diag.WinningWriter);
        Assert.Equal("utask_10_1", diag.TaskId);
    }

    [Fact]
    public void W4F2_SmoothAntiFlashAngles_Respects60DegThresholdLogicAndRateLimit()
    {
        var (p1, y1) = MovementArbitrator.ComputeSmoothAntiFlashStepAngles(0f, 15f, 0f, -165f, 8.0f);
        Assert.InRange(p1, -89f, 89f);
        // Deve avançar exatamente 8° no primeiro tick (sem snap instantâneo!)
        Assert.Equal(7.0f, y1, precision: 2);
        // Após 23 ticks (~0.36s a 64Hz), completa 180° (muito acima de 60° e abaixo de 1.625s)
        float curY = 15f;
        for (int t = 0; t < 23; t++)
        {
            (_, curY) = MovementArbitrator.ComputeSmoothAntiFlashStepAngles(0f, curY, 0f, -165f, 8.0f);
        }
        float delta = MathF.Abs(SyntheticGrenadeReplayBuilder.NormalizeYawDegrees(curY - 15f));
        Assert.True(delta >= 179.0f, $"Expected ~180° turn after 23 ticks, got {delta:F1}°");
    }

    [Fact]
    public void Mov01_R03_SelectTopologicalRecoveryNode_NeverLandsBehind709To747InArea697()
    {
        var nav = LoadMirageNav();
        var steering = new PositioningV4CorridorSteeringController();
        var route = new PositioningV4PhaseRoute(
            "OPENING_TRANSIT",
            "r03_route",
            "r03_hash",
            new[] { 697, 709, 747, 746 },
            Array.Empty<PositioningV4Waypoint>(),
            NavLengthUnits: 300.0,
            DurationP50Ms: 1200.0,
            DurationP95Ms: 2500.0,
            DeadlineMs: 8000.0);

        for (int attempt = 0; attempt <= 2; attempt++)
        {
            var rec = steering.SelectTopologicalRecoveryNode(nav, route, currentAreaIndex: 1, attemptIndex: attempt);
            Assert.True(rec.Valid);
            Assert.False(rec.BehindCompletedPortal);
            var proj = nav.ProjectPoint(rec.TargetX, rec.TargetY, rec.TargetZ, 32.0f);
            Assert.True(proj.IsValid, $"Recovery point ({rec.TargetX:F1},{rec.TargetY:F1},{rec.TargetZ:F1}) outside NavMesh");
            Assert.NotEqual(697, proj.AreaId);
            Assert.Contains(proj.AreaId, new[] { 709, 747, 746 });
        }
    }

    [Fact]
    public void Mov01_R12_StepUpJumpGuard_BlocksSpuriousJumpOnSmoothRampOrDescending()
    {
        // Rampa suave correndo a 138 u/s -> NUNCA pular
        Assert.False(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(
            curZ: -251f, targetZ: -248f, stepDispUnits: 2.15, speed2D: 138.0));
        // Em cima de mureta tentando descer (curZ = -193, targetZ = -243) -> NUNCA pular
        Assert.False(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(
            curZ: -193f, targetZ: -243f, stepDispUnits: 0.1, speed2D: 0.0));
        // Travado em degrau ascendente real (+14u) -> autoriza step-up
        Assert.True(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(
            curZ: -260f, targetZ: -246f, stepDispUnits: 0.2, speed2D: 12.0));
        // Travado no mesmo nível (dz = 0u, piso plano) -> Onda 4.3 PROÍBE salto para evitar loop contra vergas/portas!
        Assert.False(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(
            curZ: -250f, targetZ: -250f, stepDispUnits: 0.1, speed2D: 5.0));

        // Budgets continuam inalterados (Regra de não mascarar defeitos)
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);
    }

    [Fact]
    public void Mov01_R12_ActiveRecovery_ClearsImmediatelyOnTopologicalProgress()
    {
        var nav = LoadMirageNav();
        var flags = new PositioningV4FeatureFlags
        {
            PositioningV4Enabled = true,
            PositioningV4FullRouteExecutionEnabled = true,
            PositioningV4TrTwoBotEnabled = true
        };
        var coord = new PositioningV4AtomicExecutionCoordinator(flags);
        var planner = coord.Planner;

        var routeA = planner.Certifier.BuildAndCertify(
            nav, 1185.5f, -135.6f, -162.5f,
            "a_tetris_corner_ramp_palace", CanonicalSector.A, -220f, -1820f, -168f,
            "A_EXECUTE", v4FlagsEnabled: true, botSlot: 2);
        var routeB = planner.Certifier.BuildAndCertify(
            nav, 1216f, -115f, -164f,
            "a_palace_deep_room", CanonicalSector.A, -120f, -1960f, -96f,
            "A_EXECUTE", v4FlagsEnabled: true, botSlot: 7);
        Assert.True(routeA.Certified, $"Expected routeA certified, got: {routeA.RejectReason}");
        Assert.True(routeB.Certified, $"Expected routeB certified, got: {routeB.RejectReason}");
        var sched = new SynchronizationSchedule(true, "OK", 0, 0, 0, 0, 4000, 0);
        var plan = new PositioningV4TeamPlan("p1", "h1", "ph1", "fs1", 1, "A", "A_EXECUTE", 2, "SUPPORT", routeA, 7, "LURK", routeB, sched);
        Assert.True(coord.TryCommitFreezePlan(plan, 100));
        Assert.True(coord.TryActivateOnFreezeEnd(101, true, true));

        coord.BotA!.ActiveRecoveryUntilTick = 150;
        coord.BotA.ActiveRecoveryStrategy = "UNCROSSED_PORTAL_MIDPOINT:area_747";
        var opening = routeA.OpeningRoute!;
        Assert.True(opening.NavAreas.Length >= 2);
        int secondArea = opening.NavAreas[1];
        Assert.True(nav.TryGetAreaView(secondArea, out var av2));

        var cmd = coord.EvaluateBotTick(
            botSlot: 2, tick: 105,
            x: av2.Cx, y: av2.Cy, z: av2.Cz, speed2D: 150.0,
            activeWeapon: "weapon_ak47", weaponDeployReady: true,
            isAlive: true, enemyVisible: false, hasContact: false, tookDamage: false, criticalSound: false,
            c4Valid: true, objectiveValid: true, plantIntent: false,
            nearestTeammateDistU: 200.0, nearestTeammateSpeedUps: 150.0,
            nav: nav, currentNavAreaId: secondArea);

        Assert.True(cmd.V4Controlling);
        Assert.Equal(-1, coord.BotA.ActiveRecoveryUntilTick);
        Assert.Equal("NONE", coord.BotA.ActiveRecoveryStrategy);
    }

    [Fact]
    public void Item4_MapProfileManager_ResolvesRealMirageDetonationCoordinatesWithoutExposingEnemyCoords()
    {
        var mgr = new MapProfileManager();
        var navDir = Path.GetDirectoryName(FindMirageNavGraphPath())!;
        mgr.LoadProfile("de_mirage", Path.GetDirectoryName(navDir)!);

        var cases = new (float X, float Y, float Z, string ExpectedSite)[]
        {
            (-1091.5f, -2394.3f, -166f, "A"), // Smoke CT A
            (-1916.0f, -691.1f, -108.9f, "B"), // Smoke Mercado B
            (204.4f, -1476.2f, -176f, "A"),    // Molotov Rampa A
            (-639.6f, -1667.5f, -113.4f, "A"), // HE Escadas A
            (-2004.8f, 701.1f, -18.4f, "B"),   // HE Van B
            (-1134.8f, 707.5f, -78f, "B"),     // Molotov Apps B
        };

        foreach (var c in cases)
        {
            bool ok = mgr.TryResolveAudioSectorAt(c.X, c.Y, c.Z, out var rs);
            Assert.True(ok, $"Expected audio sector resolution for ({c.X},{c.Y},{c.Z})");
            Assert.False(string.IsNullOrWhiteSpace(rs.SectorId));
            Assert.Equal(c.ExpectedSite, rs.AssociatedBomb);
            // A âncora deve ser estática (chokepoint/spot/volume), nunca cópia idêntica da coordenada do inimigo
            float anchorDiff = MathF.Abs(rs.AnchorX - c.X) + MathF.Abs(rs.AnchorY - c.Y) + MathF.Abs(rs.AnchorZ - c.Z);
            Assert.True(anchorDiff > 0.5f, $"Anchor matched raw enemy coordinate for ({c.X},{c.Y},{c.Z})!");
        }

        // Coordenada fora do mapa não deve registrar setor fictício
        Assert.False(mgr.TryResolveAudioSectorAt(99999f, 99999f, 99999f, out _));

        // Smoke TR em Bomb A / CT A agora dispara TriggersEnemyPressure = true para CT e false para próprio time / desconhecido
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(1);
        var effTr = tracker.RecordDetonated(501, "smoke", 6, CsTeam.Terrorist, -1091.5f, -2394.3f, -166f, mgr, 20.0f, 18.0f);
        Assert.NotNull(effTr);
        Assert.Equal(ResolvedSite.A, effTr!.ObservedSite);
        Assert.True(UtilityLifecycleTracker.EvaluateSmokeTacticalImpact(effTr, CsTeam.CounterTerrorist).TriggersEnemyPressure);
        Assert.False(UtilityLifecycleTracker.EvaluateSmokeTacticalImpact(effTr, CsTeam.Terrorist).TriggersEnemyPressure);

        var effUnk = tracker.RecordDetonated(502, "smoke", null, null, -1091.5f, -2394.3f, -166f, mgr, 21.0f, 18.0f);
        Assert.NotNull(effUnk);
        Assert.False(UtilityLifecycleTracker.EvaluateSmokeTacticalImpact(effUnk!, CsTeam.CounterTerrorist).TriggersEnemyPressure);

        // Invariante de âncora estática em PerceptionAndIntelService.RecordSoundForEligibleListeners
        var pSvc = new PerceptionAndIntelService();
        pSvc.ResetForRound(1);
        var rawEnemyPos = new GroundOrigin(204.4f, -1476.2f, -176f);
        var staticAnchor = new GroundOrigin(-250f, -200f, -160f);
        pSvc.RecordSoundForEligibleListeners(
            sourceSlot: 11, sourceTeam: CsTeam.Terrorist, sourceOrigin: rawEnemyPos,
            sectorId: "caverna", kind: AudioCueKind.GrenadeDetonation, audibleRangeUnits: 1100f, now: 10.0f,
            aliveListeners: new[] { (Slot: 2, Team: CsTeam.CounterTerrorist, Origin: new GroundOrigin(0f, -1400f, -168f)) },
            storedAnchorOrigin: staticAnchor);
        var cues = pSvc.GetFreshHostileAudioCues(2, CsTeam.CounterTerrorist, 10.1f);
        Assert.Single(cues);
        Assert.Equal(staticAnchor.X, cues[0].EstimatedOrigin.X);
        Assert.Equal(staticAnchor.Y, cues[0].EstimatedOrigin.Y);
        Assert.NotEqual(rawEnemyPos.X, cues[0].EstimatedOrigin.X);
    }

    [Fact]
    public void Item5_WeaponAuthorityGate_RecordsSuppressionDetailsAndAllowsCombatEmergency()
    {
        var gate = new BotWeaponAuthorityGate
        {
            TryAuthorizeV4ExternalWrite = (slot, writer, isEmerg) => isEmerg || slot != 15,
            IsUtilityThrowOrBrakeLocked = slot => slot == 16
        };

        Assert.False(gate.TryAuthorizeWrite(15, "BOT_LOCOMOTION_GRENADE_WATCHDOG", false, tick: 107000, detail: "knife_watchdog_w=weapon_knife"));
        Assert.False(gate.TryAuthorizeWrite(16, "BOT_LOCOMOTION_INLINE_GRENADE_WATCHDOG", false, tick: 107100, detail: "weapon=weapon_smokegrenade"));
        Assert.True(gate.TryAuthorizeWrite(15, "COMBAT_ADAPTER_EMERGENCY_PISTOL_SWAP", true, tick: 107200, detail: "enemy_visible"));

        var snap = gate.GetAuditSnapshot();
        Assert.Equal(2, snap.WriteAttemptsSuppressed);
        Assert.Equal(1, snap.CombatEmergenciesAuthorized);
        Assert.Equal(1, snap.WriteAttemptsAuthorized);
        Assert.NotNull(snap.RecentSuppressions);
        Assert.Equal(2, snap.RecentSuppressions!.Count);
        Assert.Equal("V4_WEAPON_AUTHORITY_LEASE", snap.RecentSuppressions[0].Reason);
        Assert.Equal(107000, snap.RecentSuppressions[0].Tick);
        Assert.Equal("UTILITY_THROW_OR_BRAKE_LOCKED", snap.RecentSuppressions[1].Reason);
        Assert.Equal(16, snap.RecentSuppressions[1].BotSlot);
    }

    [Fact]
    public void Item6_MatchCompletedFlagPayload_IsValidStructuredJson()
    {
        string raw = CsBotManagerPlugin.BuildMatchCompletedFlagPayload(
            "WIN_PANEL_MATCH", "match_20261227_120000", 13, 7, 20, "debug_match_20261227_120000.md");
        using var doc = JsonDocument.Parse(raw);
        Assert.Equal("WIN_PANEL_MATCH", doc.RootElement.GetProperty("reason").GetString());
        Assert.Equal("match_20261227_120000", doc.RootElement.GetProperty("match_id").GetString());
        Assert.Equal(13, doc.RootElement.GetProperty("ct_score").GetInt32());
        Assert.Equal(7, doc.RootElement.GetProperty("tr_score").GetInt32());
        Assert.Equal(20, doc.RootElement.GetProperty("official_rounds").GetInt32());
        Assert.Equal("debug_match_20261227_120000.md", doc.RootElement.GetProperty("debug_match_file").GetString());
    }

    [Fact]
    public void Item4_ThickWallAcousticOcclusion_HandlesDisconnectedAndLongNavPaths()
    {
        Assert.False(CsBotManagerPlugin.IsThickWallAcousticOcclusion(false, 5000f));
        Assert.False(CsBotManagerPlugin.IsThickWallAcousticOcclusion(true, 960f));
        Assert.True(CsBotManagerPlugin.IsThickWallAcousticOcclusion(true, 3286f));
        Assert.True(CsBotManagerPlugin.IsThickWallAcousticOcclusion(true, null));
    }
}
