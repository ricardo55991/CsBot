using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using CsBotManager.PositioningV4.FiveVFive;
using CsBotManager.PositioningV4.HumanCoordination;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4HumanDebugAndNamingTests
{
    private static string ResolveRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "AGENTS.md")) && Directory.Exists(Path.Combine(dir.FullName, "src", "CsBotManager")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate CsBot repository root.");
    }

    [Fact]
    public void NamingGuard_01_NoStageGateMacroPhaseCouplingInProductionCode()
    {
        string srcDir = Path.Combine(ResolveRepoRoot(), "src", "CsBotManager");
        var csFiles = Directory.GetFiles(srcDir, "*.cs", SearchOption.AllDirectories);
        Assert.NotEmpty(csFiles);

        var forbiddenDirOrFile = new Regex(@"(Stage[0-9]|Gate[0-9]|MacroPhase|Macrofase)", RegexOptions.IgnoreCase);
        var forbiddenDecl = new Regex(@"\b(namespace|class|record|struct|enum|interface)\s+[A-Za-z0-9_.]*(Stage[0-9]|Gate[0-9]|MacroPhase|Macrofase)", RegexOptions.IgnoreCase);
        var forbiddenMethodOrParam = new Regex(@"\b(TryActivateStage[0-9]|enforceCertifiedStage[0-9]|IsSpotActiveForStage[0-9]|IsIntentionExecutableForStage[0-9]|ACTIVE_STAGE[0-9])", RegexOptions.IgnoreCase);

        var violations = new List<string>();
        foreach (string file in csFiles)
        {
            string rel = Path.GetRelativePath(srcDir, file).Replace('\\', '/');
            if (forbiddenDirOrFile.IsMatch(rel))
                violations.Add($"PATH:{rel}");

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i];
                if (forbiddenDecl.IsMatch(line))
                    violations.Add($"DECL:{rel}:{i + 1}:{line.Trim()}");
                if (forbiddenMethodOrParam.IsMatch(line))
                    violations.Add($"MEMBER:{rel}:{i + 1}:{line.Trim()}");
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void HumanCoord_01_HumanJoinReplacesExactlyOneBot_AndNeverAllowsMovementAuthorityOverHuman()
    {
        var coord = new PositioningV4HumanMatchCoordinator();
        coord.RegisterTeamBots(FiveVFiveTeamSide.CT, new[] { 6, 7, 8, 9, 10 });
        coord.RegisterTeamBots(FiveVFiveTeamSide.TR, new[] { 1, 2, 3, 4, 5 });

        var (replaced, activeBots, role) = coord.RegisterHumanJoin(humanSlot: 0, FiveVFiveTeamSide.CT, targetTeamSize: 5);
        Assert.Equal(10, replaced);
        Assert.Equal(4, activeBots.Count);
        Assert.Equal(5, activeBots.Count + 1);
        Assert.Equal("CT_MID_FLEX_HUMAN", role);
        Assert.True(coord.IsHumanSlot(0));

        // Bot authority MUST be strictly rejected on human slot, allowed on bot slots
        Assert.False(coord.CanBotAcquireMovementAuthority(0));
        Assert.Equal(1, coord.HumanAuthorityViolationBlocks);
        Assert.True(coord.CanBotAcquireMovementAuthority(6));

        // Switch team to TR replaces 1 TR bot and frees CT
        Assert.True(coord.HandleHumanDisconnectOrTeamSwitch(0, FiveVFiveTeamSide.TR));
        Assert.Equal(FiveVFiveTeamSide.TR, coord.GetHumanState(0)!.Team);
        Assert.False(coord.CanBotAcquireMovementAuthority(0));
    }

    [Fact]
    public void HumanCoord_02_RoleDeviationInfersIntentAndReplansWithoutThrashing()
    {
        var coord = new PositioningV4HumanMatchCoordinator();
        coord.RegisterTeamBots(FiveVFiveTeamSide.CT, new[] { 6, 7, 8, 9, 10 });
        coord.RegisterHumanJoin(0, FiveVFiveTeamSide.CT);

        // Near anchor -> following assigned role
        var r0 = coord.ObserveHumanPositionAndInferIntent(0, -510f, -1020f, tick: 100);
        Assert.Equal(HumanInferredIntent.FOLLOWING_ASSIGNED_ROLE, r0.Intent);
        Assert.False(r0.TriggeredBotReplan);

        // Human pushes B -> infers PUSH_B and triggers bot replan
        var r1 = coord.ObserveHumanPositionAndInferIntent(0, -1800f, -200f, tick: 300);
        Assert.Equal(HumanInferredIntent.PUSH_B, r1.Intent);
        Assert.True(r1.Confidence >= 0.8);
        Assert.True(r1.TriggeredBotReplan);
        Assert.Equal(1, coord.DeviationReplansTriggered);

        // Immediately shifts to A within cooldown (192 ticks) -> NO thrashing replan
        var r2 = coord.ObserveHumanPositionAndInferIntent(0, -400f, -2100f, tick: 360);
        Assert.Equal(HumanInferredIntent.PUSH_A, r2.Intent);
        Assert.False(r2.TriggeredBotReplan);
        Assert.Equal(1, coord.DeviationReplansTriggered);

        // After cooldown expires -> replan allowed
        var r3 = coord.ObserveHumanPositionAndInferIntent(0, -1850f, -150f, tick: 600);
        Assert.Equal(HumanInferredIntent.PUSH_B, r3.Intent);
        Assert.True(r3.TriggeredBotReplan);
        Assert.Equal(2, coord.DeviationReplansTriggered);
    }

    [Fact]
    public void HumanCoord_03_All22CommandsAccepted_AndCrossTeamStrictlyRejected()
    {
        var coord = new PositioningV4HumanMatchCoordinator();
        coord.RegisterTeamBots(FiveVFiveTeamSide.CT, new[] { 6, 7, 8, 9, 10 });
        coord.RegisterTeamBots(FiveVFiveTeamSide.TR, new[] { 1, 2, 3, 4, 5 });
        coord.RegisterHumanJoin(0, FiveVFiveTeamSide.CT);

        string[] all22 =
        {
            "!csbot help",
            "!csbot status",
            "!csbot debug on",
            "!csbot debug off",
            "!csbot debug team",
            "!csbot debug bot 6",
            "!csbot follow",
            "!csbot hold",
            "!csbot go a",
            "!csbot go b",
            "!csbot mid",
            "!csbot rotate",
            "!csbot fallback",
            "!csbot wait",
            "!csbot rush",
            "!csbot cover",
            "!csbot plant",
            "!csbot defuse",
            "!csbot save",
            "!csbot cancel",
            "!csbot bug",
            "!csbot bug pathing travou na porta do market",
        };

        Assert.Equal(22, all22.Length);
        int tick = 1000;
        foreach (string cmd in all22)
        {
            var rec = coord.ProcessCommand(0, FiveVFiveTeamSide.CT, null, cmd, tick);
            Assert.True(rec.Accepted, $"Expected accepted for {cmd}, got {rec.Reason}");
            Assert.Equal(FiveVFiveTeamSide.CT, rec.SenderTeam);
            Assert.All(rec.RecipientBotSlots, s => Assert.InRange(s, 6, 10));
            tick += 10;
        }

        // Cross-team command via targetTeamOverride rejected
        var crossTeam = coord.ProcessCommand(0, FiveVFiveTeamSide.CT, FiveVFiveTeamSide.TR, "!csbot go a", 2000);
        Assert.False(crossTeam.Accepted);
        Assert.Equal("REJECTED_CROSS_TEAM_COMMAND", crossTeam.Reason);

        // Cross-team debug bot targeting enemy TR slot rejected
        var crossBot = coord.ProcessCommand(0, FiveVFiveTeamSide.CT, null, "!csbot debug bot 2", 2010);
        Assert.False(crossBot.Accepted);
        Assert.Equal("REJECTED_CROSS_TEAM_BOT_SLOT", crossBot.Reason);
        Assert.Equal(2, coord.CrossTeamCommandRejections);
    }

    [Fact]
    public void HumanCoord_04_IncidentCapture_Records10sPre10sPost_AndTagsMatchEndTruncation()
    {
        var coord = new PositioningV4HumanMatchCoordinator();
        coord.RegisterTeamBots(FiveVFiveTeamSide.CT, new[] { 6, 7, 8, 9, 10 });
        coord.RegisterHumanJoin(0, FiveVFiveTeamSide.CT);

        DebugTelemetrySnapshot MakeSnap(int tick, int round) =>
            new(tick, round, 4, 3, "STANDARD_2A_1MID_2B", "EXECUTE_A", 0, "CT", "CT_MID_FLEX_HUMAN", "CONTROL_MID",
                -520f, -1034f, -167f, 90f, 0f, "CARRIED", null, 9);

        // Feed 15s of pre-history (960 ticks at step 32)
        for (int t = 0; t <= 960; t += 32)
            coord.IncidentRecorder.RecordTickSnapshot(MakeSnap(t, 8));

        // Mark incident #1 at t=960
        var bug1 = coord.ProcessCommand(0, FiveVFiveTeamSide.CT, null, "!csbot bug aim bot errou spray", 960, MakeSnap(960, 8));
        Assert.True(bug1.Accepted);
        Assert.Equal("aim", bug1.BugCategory);
        Assert.Equal(1, coord.IncidentRecorder.PendingIncidentCount);

        // Feed full 10s post-window (t=992..1600)
        for (int t = 992; t <= 1600; t += 32)
            coord.IncidentRecorder.RecordTickSnapshot(MakeSnap(t, 8));

        Assert.Equal(0, coord.IncidentRecorder.PendingIncidentCount);
        Assert.Single(coord.IncidentRecorder.ClosedIncidents);
        var inc1 = coord.IncidentRecorder.ClosedIncidents[0];
        Assert.False(inc1.PostWindowTruncatedByMatchEnd);
        Assert.Equal("COMPLETE_10S_PRE_AND_10S_POST", inc1.StatusTag);
        Assert.True(inc1.PreWindowSamples >= 15);
        Assert.True(inc1.PostWindowSamples >= 15);

        // Mark incident #2 at t=1600 and end match only 2s later (t=1728)
        coord.ProcessCommand(0, FiveVFiveTeamSide.CT, null, "!csbot bug", 1600, MakeSnap(1600, 8));
        for (int t = 1632; t <= 1728; t += 32)
            coord.IncidentRecorder.RecordTickSnapshot(MakeSnap(t, 8));
        coord.IncidentRecorder.FlushOnMatchEnd();

        Assert.Equal(2, coord.IncidentRecorder.ClosedIncidents.Count);
        var inc2 = coord.IncidentRecorder.ClosedIncidents[1];
        Assert.True(inc2.PostWindowTruncatedByMatchEnd);
        Assert.Equal("POST_WINDOW_TRUNCATED_BY_MATCH_END", inc2.StatusTag);
        Assert.Equal("UNSPECIFIED", inc2.Category);
    }

    [Fact]
    public void Warmup_01_CountdownMilestonesEmitExactlyOnceWithoutFlood_120_60_30_10_5_MatchStarting()
    {
        var w = new HumanDebugWarmupCoordinator("sess_w1", HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG, 120);
        Assert.Equal(120, w.ConfiguredWarmupSeconds);
        Assert.Equal(MatchTelemetryPhase.WARMUP, w.CurrentPhase);
        w.BeginWarmup(64, "2026-12-07T20:00:00Z");

        var emitted = new List<string>();
        // Simula polling continuo a cada 0.5s de 120s ate 0s (240 iteracoes) -> zero flood!
        for (int halfSec = 240; halfSec >= 0; halfSec--)
        {
            string? m = w.EvaluateCountdownMilestone(halfSec / 2.0);
            if (m != null) emitted.Add(m);
        }

        Assert.Equal(new[] { "120s", "60s", "30s", "10s", "5s" }, emitted);
    }

    [Fact]
    public void Warmup_02_SpectatorJoinDoesNotReplaceBot_Maintains5Tr5Ct_AndBlocksMovementAuthority()
    {
        var coord = new PositioningV4HumanMatchCoordinator();
        coord.RegisterTeamBots(FiveVFiveTeamSide.CT, new[] { 6, 7, 8, 9, 10 });
        coord.RegisterTeamBots(FiveVFiveTeamSide.TR, new[] { 1, 2, 3, 4, 5 });

        var (accepted, ctCount, trCount, reason) = coord.RegisterSpectatorJoin(spectatorSlot: 0);
        Assert.True(accepted);
        Assert.Equal(5, ctCount);
        Assert.Equal(5, trCount);
        Assert.Equal("SPECTATOR_REGISTERED_ZERO_BOTS_REPLACED", reason);
        Assert.True(coord.IsSpectatorSlot(0));
        Assert.False(coord.IsHumanSlot(0));
        Assert.False(coord.IsAnySpectatorInTeamSlots());

        // Espectador nunca recebe MovementAuthority
        Assert.False(coord.CanBotAcquireMovementAuthority(0));
        Assert.Equal(1, coord.HumanAuthorityViolationBlocks);
        Assert.True(coord.CanBotAcquireMovementAuthority(6));
    }

    [Fact]
    public void Warmup_03_WarmupIncidentsClassifiedAsWarmupIncident_AndExcludedFromOfficialMatch()
    {
        var coord = new PositioningV4HumanMatchCoordinator();
        var w = new HumanDebugWarmupCoordinator("sess_w3", HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG, 120);
        w.BeginWarmup(100, "2026-12-07T20:00:00Z");

        var snap = new DebugTelemetrySnapshot(200, 0, 0, 0, "WARMUP", "WARMUP", 0, "SPECTATOR", "SPECTATOR", null, 0, 0, 0, 0, 0, "DROPPED", "!csbot bug", 10);
        coord.IncidentRecorder.RecordTickSnapshot(snap);
        string incId = coord.IncidentRecorder.MarkIncident("warmup_bug", "teste durante warmup", 200, snap, MatchTelemetryPhase.WARMUP);
        w.RecordWarmupActivity(deaths: 3, purchases: 5, utilityThrown: 2, bombState: "PLANTED", tempPlan: "WARMUP_PLAN", tempAuthoritySlot: 6, tempInfo: "CONTACT_A", tempCommand: "!csbot hold", isWarmupIncident: true);

        Assert.StartsWith("INC_", incId);
        Assert.Equal(1, coord.IncidentRecorder.PendingIncidentCount);

        coord.RegisterTeamBots(FiveVFiveTeamSide.CT, new[] { 6, 7, 8, 9, 10 });
        coord.RegisterTeamBots(FiveVFiveTeamSide.TR, new[] { 1, 2, 3, 4, 5 });
        coord.RegisterSpectatorJoin(0);
        w.RecordSpectatorConnected(0, "2026-12-07T20:00:15Z");

        var lc = w.ExecuteWarmupToOfficialMatchTransition(
            warmupEndTick: 7780,
            warmupEndedAtUtc: "2026-12-07T20:02:00Z",
            officialMatchStartTick: 7781,
            actualWarmupDurationS: 120.0,
            ctBotCount: 5,
            trBotCount: 5,
            humanCoord: coord);

        Assert.Equal(MatchTelemetryPhase.OFFICIAL_MATCH, w.CurrentPhase);
        Assert.True(lc.SpectatorPresentAtMatchStart);
        Assert.Equal("2026-12-07T20:00:15Z", lc.SpectatorConnectedAt);
        Assert.Equal("CLEAN_ZERO_LEAK", lc.WarmupStateCleanupResult.CleanupStatus);
        Assert.Equal(0, lc.WarmupStateCleanupResult.OfficialInitialCtScore);
        Assert.Equal(0, lc.WarmupStateCleanupResult.OfficialInitialTrScore);
        Assert.Equal(0, lc.WarmupStateCleanupResult.LeakedDeathsCount);
        Assert.Equal(0, lc.WarmupStateCleanupResult.LeakedPlansCount);
        Assert.Equal(0, lc.WarmupStateCleanupResult.LeakedAuthorityLeasesCount);
        Assert.Equal(0, lc.WarmupStateCleanupResult.LeakedCommandsCount);
        Assert.Equal(0, lc.WarmupStateCleanupResult.LeakedIncidentsCount);
        Assert.Equal(0, coord.IncidentRecorder.PendingIncidentCount);
        Assert.Single(coord.IncidentRecorder.ClosedIncidents);
        Assert.Equal("WARMUP_INCIDENT", coord.IncidentRecorder.ClosedIncidents[0].IncidentClass);
        Assert.True(coord.IncidentRecorder.ClosedIncidents[0].ExcludedFromOfficialStats);
        Assert.Contains("MATCH_STARTING", lc.EmittedCountdownMilestones);
    }

    [Fact]
    public void Warmup_04_AbsentSpectatorAtMatchStart_RecordedExplicitlyAsFalseWithoutBlockingMatch()
    {
        var coord = new PositioningV4HumanMatchCoordinator();
        coord.RegisterTeamBots(FiveVFiveTeamSide.CT, new[] { 6, 7, 8, 9, 10 });
        coord.RegisterTeamBots(FiveVFiveTeamSide.TR, new[] { 1, 2, 3, 4, 5 });
        var w = new HumanDebugWarmupCoordinator("sess_w4", HumanDebugMatchMode.SPECTATOR_5V5_FULL_MATCH_DEBUG, 120);
        w.BeginWarmup(64, "2026-12-07T20:00:00Z");

        var lc = w.ExecuteWarmupToOfficialMatchTransition(7744, "2026-12-07T20:02:00Z", 7745, 120.0, 5, 5, coord);
        Assert.False(lc.SpectatorPresentAtMatchStart);
        Assert.Null(lc.SpectatorConnectedAt);
        Assert.Equal(MatchTelemetryPhase.OFFICIAL_MATCH, w.CurrentPhase);
        Assert.Equal("CLEAN_ZERO_LEAK", lc.WarmupStateCleanupResult.CleanupStatus);
    }

    [Fact]
    public void ProBehavior_01_CombatThreatDetector_DetectsClosePeripheralAndAudibleEnemies()
    {
        // Inimigo colado ao lado (180u, 90 graus de diferenca de yaw) -> DEVE interromper deslocamento!
        Assert.True(CombatThreatDetector.ShouldInterruptMovementForEnemy(
            isEnemyVisible: false, botX: 0f, botY: 0f, botZ: 0f, botYawDeg: 0f,
            enemyX: 0f, enemyY: 180f, enemyZ: 0f, enemySpeed2D: 0f, out _));

        // Inimigo correndo perto (350u, 150 graus atras, speed 220 u/s -> passos audiveis) -> DEVE interromper!
        Assert.True(CombatThreatDetector.ShouldInterruptMovementForEnemy(
            isEnemyVisible: false, botX: 0f, botY: 0f, botZ: 0f, botYawDeg: 0f,
            enemyX: -300f, enemyY: 180f, enemyZ: 0f, enemySpeed2D: 220f, out _));

        // Inimigo longe e silencioso atras de parede/costas (700u, 180 graus, parado) -> NAO gera wallhack!
        Assert.False(CombatThreatDetector.ShouldInterruptMovementForEnemy(
            isEnemyVisible: false, botX: 0f, botY: 0f, botZ: 0f, botYawDeg: 0f,
            enemyX: -700f, enemyY: 0f, enemyZ: 0f, enemySpeed2D: 0f, out _));

        // Diferenca vertical excessiva (outro andar, dz=140u) -> NAO dispara
        Assert.False(CombatThreatDetector.ShouldInterruptMovementForEnemy(
            isEnemyVisible: false, botX: 0f, botY: 0f, botZ: 0f, botYawDeg: 0f,
            enemyX: 100f, enemyY: 0f, enemyZ: 140f, enemySpeed2D: 200f, out _));
    }

    [Fact]
    public void ProBehavior_02_UnstuckJump_BlockedOnFlatGroundAndInCombat_AllowedOnlyOnStepUpWithCooldown()
    {
        // Chao plano (dz = 2u): NUNCA pular, mesmo em stuck stage 3 com cooldown vencido
        Assert.False(BotLocomotionDriver.ShouldAllowUnstuckJump(dzTarget: 2f, enemyVisible: false, stuckStage: 3, secondsSinceLastJump: 10f));

        // Primeiro stuck (stage 1): sempre tentar strafe + repath antes de pular
        Assert.False(BotLocomotionDriver.ShouldAllowUnstuckJump(dzTarget: 36f, enemyVisible: false, stuckStage: 1, secondsSinceLastJump: 10f));

        // Em combate (enemyVisible = true): NUNCA pular
        Assert.False(BotLocomotionDriver.ShouldAllowUnstuckJump(dzTarget: 36f, enemyVisible: true, stuckStage: 3, secondsSinceLastJump: 10f));

        // Cooldown < 4.5s: bloqueado
        Assert.False(BotLocomotionDriver.ShouldAllowUnstuckJump(dzTarget: 36f, enemyVisible: false, stuckStage: 2, secondsSinceLastJump: 2.0f));

        // Degrau real (36u), fora de combate, stage >= 2, cooldown >= 4.5s: permitido
        Assert.True(BotLocomotionDriver.ShouldAllowUnstuckJump(dzTarget: 36f, enemyVisible: false, stuckStage: 2, secondsSinceLastJump: 5.0f));
    }

    [Fact]
    public void ProBehavior_03_MirageProfileDeserializesCleanlyAndContainsAll5ActiveCertifiedCtSpots()
    {
        string profileDir = Path.Combine(ResolveRepoRoot(), "src", "CsBotManager");
        var mgr = new MapProfileManager();
        mgr.LoadProfile("de_mirage", profileDir);
        Assert.True(mgr.CurrentProfile.Spots.Count >= 54, $"Expected >=54 spots from de_mirage.json, got {mgr.CurrentProfile.Spots.Count}");
        foreach (string spotId in CsBotManager.PositioningV4.CtFullTeam.PositioningV4CtActiveScope.ActiveCertifiedSpotSet)
        {
            Assert.NotNull(mgr.GetSpotById(spotId));
        }
    }
}
