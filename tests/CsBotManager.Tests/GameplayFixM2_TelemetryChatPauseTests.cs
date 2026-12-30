using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Commands;
using CsBotManager.Domain;
using Xunit;

namespace CsBotManager.Tests;

/// <summary>
/// Black-box acceptance & regression tests for Milestone M2a (SPEC.md §1 Items 3, 5, 7, 8, 9 C# contracts).
/// </summary>
public sealed class GameplayFixM2_TelemetryChatPauseTests
{
    private static string FindRepoRoot()
    {
        string current = AppContext.BaseDirectory;
        while (!string.IsNullOrEmpty(current) && !File.Exists(Path.Combine(current, "AGENTS.md")))
        {
            string? parent = Directory.GetParent(current)?.FullName;
            if (parent == current) break;
            current = parent ?? string.Empty;
        }
        return current;
    }

    // Item 3a: EnqueueSerializedLine é não-bloqueante em 1200 linhas e grava de forma assíncrona sem bloquear 64Hz
    [Fact]
    public async Task Item3_SpotTelemetryTracker_EnqueuesNonBlockingAndFlushesAsync()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"csbot_spot_m2_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string logPath = Path.Combine(tempDir, "spot_events.jsonl");

        string? prevEnv = Environment.GetEnvironmentVariable("CSBOT_SPOT_TELEMETRY_PATH");
        Environment.SetEnvironmentVariable("CSBOT_SPOT_TELEMETRY_PATH", logPath);
        try
        {
            using var tracker = new GameplaySpotTelemetryTracker(null);

            var sw = Stopwatch.StartNew();
            int accepted = 0;
            for (int i = 0; i < 1200; i++)
            {
                if (tracker.EnqueueSerializedLine($"{{\"seq\":{i},\"spot\":\"mid_window\"}}"))
                {
                    accepted++;
                }
            }
            sw.Stop();

            Assert.True(accepted > 0);
            Assert.True(sw.ElapsedMilliseconds < 500, $"Enqueue took too long: {sw.ElapsedMilliseconds}ms");

            await tracker.FlushAndStopAsync();

            Assert.True(File.Exists(logPath), $"Expected telemetry file at {logPath}");
            var lines = File.ReadAllLines(logPath);
            Assert.Equal(accepted, lines.Length);
        }
        finally
        {
            Environment.SetEnvironmentVariable("CSBOT_SPOT_TELEMETRY_PATH", prevEnv);
            if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
        }
    }

    // Item 3b: Arquivo pré-existente >= MaxFileSizeBytes rotaciona imediatamente na inicialização e rotação em runtime limita tamanho com no máx. 1 backup
    [Fact]
    public async Task Item3_SpotTelemetryTracker_RotatesOversizedStartupAndRuntimeFilesWithSingleBackup()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"csbot_spot_rot_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        string logPath = Path.Combine(tempDir, "spot_events.jsonl");
        string prevBackupPath = Path.Combine(tempDir, "spot_events.prev.jsonl");

        // 1. Arquivo pré-existente >= 4096 bytes rotaciona na inicialização
        File.WriteAllText(logPath, new string('x', 5000));

        using (var tracker = new GameplaySpotTelemetryTracker(null, logPath, maxFileSizeBytes: 2048, channelCapacity: 64))
        {
            Assert.True(File.Exists(prevBackupPath), "Oversized existing file must rotate immediately on startup");
            Assert.True(tracker.EnqueueSerializedLine("{\"event\":\"after_startup_rotation\"}"));
            for (int i = 0; i < 40; i++)
            {
                tracker.EnqueueSerializedLine($"{{\"seq\":{i},\"payload\":\"{new string('a', 120)}\"}}");
            }
            await tracker.FlushAndStopAsync();

            Assert.True(File.Exists(logPath));
            var activeLen = new FileInfo(logPath).Length;
            Assert.True(activeLen <= 2048 + 256, $"Active file exceeded cap: {activeLen} bytes");
            var backupFiles = Directory.GetFiles(tempDir, "spot_events*.jsonl");
            Assert.True(backupFiles.Length <= 2, $"Expected at most active + single .prev backup, found {backupFiles.Length}");
        }

        if (Directory.Exists(tempDir)) Directory.Delete(tempDir, recursive: true);
    }

    // Item 3c: Contrato fonte garante ausência de File.AppendAllText síncrono e remoção do path no OneDrive
    [Fact]
    public void Item3_SourceContract_RemovesOneDriveAndSyncFileAppendAllText()
    {
        string repoRoot = FindRepoRoot();
        string trackerSource = File.ReadAllText(Path.Combine(repoRoot, "src", "CsBotManager", "GameplaySpotTelemetryTracker.cs"));

        Assert.DoesNotContain("File.AppendAllText", trackerSource);
        Assert.DoesNotContain(@"C:\Users\ricar\Documents", trackerSource, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Channel", trackerSource);
    }

    // Item 7: HumanChatTacticalDispatcher e UnifiedHumanCommandRouter para prefixo, chat natural e silenciamento de banter casual
    [Theory]
    [InlineData("!rush b", HumanChatDispatchKind.PrefixCommand, HumanCommandIntentKind.ExecuteNow, ResolvedSite.B, true)]
    [InlineData("!eco", HumanChatDispatchKind.PrefixCommand, HumanCommandIntentKind.EconomyEco, ResolvedSite.Unknown, true)]
    [InlineData("!force", HumanChatDispatchKind.PrefixCommand, HumanCommandIntentKind.EconomyForce, ResolvedSite.Unknown, true)]
    [InlineData("rush b", HumanChatDispatchKind.NaturalTacticalCommand, HumanCommandIntentKind.ExecuteNow, ResolvedSite.B, true)]
    [InlineData("bora a", HumanChatDispatchKind.NaturalTacticalCommand, HumanCommandIntentKind.TacticalCallToLlmOrLexical, ResolvedSite.A, true)]
    [InlineData("vamos meio", HumanChatDispatchKind.NaturalTacticalCommand, HumanCommandIntentKind.ExecuteNow, ResolvedSite.Mid, true)]
    [InlineData("faz eco", HumanChatDispatchKind.NaturalTacticalCommand, HumanCommandIntentKind.EconomyEco, ResolvedSite.Unknown, true)]
    [InlineData("segura o bomb", HumanChatDispatchKind.NaturalTacticalCommand, HumanCommandIntentKind.HoldExecute, ResolvedSite.Unknown, true)]
    [InlineData("dropa m4", HumanChatDispatchKind.NaturalTacticalCommand, HumanCommandIntentKind.DropWeapon, ResolvedSite.Unknown, true)]
    [InlineData("gg", HumanChatDispatchKind.IgnoreCasual, HumanCommandIntentKind.None, ResolvedSite.Unknown, false)]
    [InlineData("kkkk", HumanChatDispatchKind.IgnoreCasual, HumanCommandIntentKind.None, ResolvedSite.Unknown, false)]
    [InlineData("boa", HumanChatDispatchKind.IgnoreCasual, HumanCommandIntentKind.None, ResolvedSite.Unknown, false)]
    [InlineData("oi galera tudo bem", HumanChatDispatchKind.IgnoreCasual, HumanCommandIntentKind.None, ResolvedSite.Unknown, false)]
    public void Item7_HumanChatTacticalDispatcher_RoutesTacticalAndIgnoresCasualBanter(
        string message,
        HumanChatDispatchKind expectedDispatchKind,
        HumanCommandIntentKind expectedIntent,
        ResolvedSite expectedSite,
        bool expectedShouldHandle)
    {
        var dispatcher = new HumanChatTacticalDispatcher();
        var decision = dispatcher.TryDispatchForPlayer(playerSlot: 5, currentTime: 20.0f, message, CsTeam.Terrorist);

        Assert.Equal(expectedShouldHandle, decision.ShouldHandle);
        Assert.Equal(expectedDispatchKind, decision.Kind);
        if (expectedShouldHandle)
        {
            Assert.Equal(expectedIntent, decision.ParsedCommand.Intent);
            if (expectedSite != ResolvedSite.Unknown)
            {
                Assert.Equal(expectedSite, decision.ParsedCommand.TargetSite);
            }
        }
    }

    [Fact]
    public void Item7_HumanChatTacticalDispatcher_EnforcesCooldownAndPluginIntegratesOnPlayerSay()
    {
        var dispatcher = new HumanChatTacticalDispatcher(cooldownSeconds: 1.5f);
        var first = dispatcher.TryDispatchForPlayer(playerSlot: 5, currentTime: 10.0f, "rush b", CsTeam.Terrorist);
        Assert.True(first.ShouldHandle);

        var spam = dispatcher.TryDispatchForPlayer(playerSlot: 5, currentTime: 10.5f, "bora a", CsTeam.Terrorist);
        Assert.False(spam.ShouldHandle);
        Assert.Equal(HumanChatDispatchKind.IgnoreCooldown, spam.Kind);

        string repoRoot = FindRepoRoot();
        string pluginSource = File.ReadAllText(Path.Combine(repoRoot, "src", "CsBotManager", "CsBotManagerPlugin.cs"));
        Assert.Contains("OnPlayerSay", pluginSource);
        Assert.Contains("HumanChatTacticalDispatcher", pluginSource);
        Assert.Contains("css_rush", pluginSource);
        Assert.Contains("css_eco", pluginSource);
        Assert.Contains("SpotHold_CombatTurn", File.ReadAllText(Path.Combine(repoRoot, "src", "CsBotManager", "BotLocomotionDriver.cs")));
        Assert.Contains("\"CHAT_HOLD\"", pluginSource);
    }

    // Item 8: Silenciar spam automático de táticas no chat do jogo preservando Radar web
    [Fact]
    public void Item8_PluginAndCtDefense_SilenceTacticChatSpam_WhileRadarPayloadIntact()
    {
        string repoRoot = FindRepoRoot();
        string pluginSource = File.ReadAllText(Path.Combine(repoRoot, "src", "CsBotManager", "CsBotManagerPlugin.cs"));
        string ctDefSource = File.ReadAllText(Path.Combine(repoRoot, "src", "CsBotManager", "CtDefenseController.cs"));

        Assert.DoesNotContain("⚡ Tática:", pluginSource);
        Assert.DoesNotContain("PrintToChatAll($\" {ChatColors.Gold}[CsBot IGL]", pluginSource);
        Assert.DoesNotContain("PrintToChatAll($\" {ChatColors.Yellow}[CsBot IGL]", pluginSource);
        Assert.DoesNotContain("PrintToChatAll($\" {ChatColors.Green}[CsBot IGL]", pluginSource);

        var ctAlertSpamLines = ctDefSource.Split('\n')
            .Where(l => (l.Contains("PrintTeamChat(") || l.Contains("PrintToChat")) && !l.Contains("requester.Team"))
            .ToList();
        Assert.Empty(ctAlertSpamLines);

        // Qualquer referência a [CsBot IGL] Tática / JOGADA CHEESE deve estar em SafePrintToConsole (nunca PrintToChat*)
        var chatSpamLines = pluginSource.Split('\n')
            .Where(l => (l.Contains("PrintToChat") || l.Contains("PrintTeamChat")) &&
                        (l.Contains("Tática:") || l.Contains("JOGADA CHEESE") || l.Contains("Recursos insuficientes")))
            .ToList();
        Assert.Empty(chatSpamLines);

        var dto = new RadarStateDto
        {
            IsPaused = true,
            TacticName = "Execução Rápida Tapete B",
            TacticSummary = "Explosão coordenada pelo Tapete B",
            Tempo = "FAST_CONTACT",
            Phase = "Executing",
            Alerts = new() { "SAVE TÁTICO" }
        };
        string json = JsonSerializer.Serialize(dto);
        using var doc = JsonDocument.Parse(json);
        Assert.True(doc.RootElement.GetProperty("is_paused").GetBoolean());
        Assert.Equal("Execução Rápida Tapete B", doc.RootElement.GetProperty("tactic_name").GetString());
        Assert.Equal("FAST_CONTACT", doc.RootElement.GetProperty("tempo").GetString());
        Assert.Equal("Executing", doc.RootElement.GetProperty("phase").GetString());
        Assert.Single(doc.RootElement.GetProperty("alerts").EnumerateArray());
    }

    // Item 9a: LiveRadarTelemetryService suporta force=true off-throttle e UpdatePausedStateImmediate
    [Fact]
    public void Item9_LiveRadarTelemetryService_ForceUpdatesIsPausedAcrossPauseAndResume()
    {
        var mapMgr = new MapProfileManager();
        var roleMgr = new RoleManager();
        var econMgr = new EconomyManager();
        var pacing = new PacingAndFallbackController(null!, mapMgr, roleMgr, new BotLocomotionDriver { MapProfileManager = mapMgr });
        var svc = new LiveRadarTelemetryService(mapMgr, roleMgr, econMgr, pacing, _ => new TacticalPlan(), null);

        // Verifica assinatura pública UpdateTick(..., bool isPaused, bool force = false)
        var updateTickMethod = typeof(LiveRadarTelemetryService).GetMethod("UpdateTick");
        Assert.NotNull(updateTickMethod);
        Assert.Contains(updateTickMethod!.GetParameters(), p => p.Name == "force" && p.ParameterType == typeof(bool) && p.HasDefaultValue);

        // tickCount = 1 (1 % 3 != 0): sem force ignora, com force: true atualiza imediatamente
        var dtoPaused = new RadarStateDto
        {
            TacticName = "Default Mirage",
            Tempo = "TIMED_EXECUTE",
            Phase = "Executing",
            IsPaused = true
        };
        Assert.False(svc.UpdateFromSnapshot(dtoPaused, tickCount: 1, force: false));
        Assert.True(svc.UpdateFromSnapshot(dtoPaused, tickCount: 1, force: true));
        using (var pausedDoc = JsonDocument.Parse(svc.GetLatestStateBytes()))
        {
            Assert.True(pausedDoc.RootElement.GetProperty("is_paused").GetBoolean());
            Assert.Equal("Default Mirage", pausedDoc.RootElement.GetProperty("tactic_name").GetString());
        }

        // UpdatePausedStateImmediate alterna para false instantaneamente
        svc.UpdatePausedStateImmediate(false);
        using (var resumedDoc = JsonDocument.Parse(svc.GetLatestStateBytes()))
        {
            Assert.False(resumedDoc.RootElement.GetProperty("is_paused").GetBoolean());
        }
    }

    // Item 9b: VoiceCommandBridge processa !pause / !continue sem depender de humano ativo nem travar em Server.NextFrame
    [Fact]
    public void Item9_VoiceCommandBridge_HandlesPauseAndContinueWithoutHumanAndWithoutDeadlock()
    {
        var mapMgr = new MapProfileManager();
        var roleMgr = new RoleManager();
        var econMgr = new EconomyManager();
        var driver = new BotLocomotionDriver { MapProfileManager = mapMgr };
        var pacing = new PacingAndFallbackController(null!, mapMgr, roleMgr, driver);
        var bridge = new VoiceCommandBridge(null!, econMgr, roleMgr, null!, mapMgr, pacing, null!, null!, driver, () => new TacticalPlan());

        int pauseCalls = 0, resumeCalls = 0;
        var pauseParsed = UnifiedHumanCommandRouter.Parse("!pause", mapMgr);
        Assert.Equal(HumanCommandIntentKind.PauseMatch, pauseParsed.Intent);
        Assert.True(bridge.TryDispatchPauseResumeCommand(pauseParsed, () => pauseCalls++, () => resumeCalls++));
        Assert.Equal(1, pauseCalls);
        Assert.Equal(0, resumeCalls);
        Assert.Contains("pausad", bridge.LastVoiceAction, StringComparison.OrdinalIgnoreCase);

        var continueParsed = UnifiedHumanCommandRouter.Parse("!continue", mapMgr);
        Assert.Equal(HumanCommandIntentKind.ResumeMatch, continueParsed.Intent);
        Assert.True(bridge.TryDispatchPauseResumeCommand(continueParsed, () => pauseCalls++, () => resumeCalls++));
        Assert.Equal(1, pauseCalls);
        Assert.Equal(1, resumeCalls);
        Assert.Contains("retomad", bridge.LastVoiceAction, StringComparison.OrdinalIgnoreCase);

        // Contrato fonte: PauseMatch/ResumeMatch antes de human == null e sem depender de Server.NextFrame bloqueado em pause
        string repoRoot = FindRepoRoot();
        string bridgeSource = File.ReadAllText(Path.Combine(repoRoot, "src", "CsBotManager", "VoiceCommandBridge.cs"));
        int tryDispatchIdx = bridgeSource.IndexOf("TryDispatchPauseResumeCommand(", StringComparison.Ordinal);
        int humanNullIdx = bridgeSource.IndexOf("if (human == null)", StringComparison.Ordinal);
        Assert.True(tryDispatchIdx >= 0 && humanNullIdx >= 0 && tryDispatchIdx < humanNullIdx,
            "TryDispatchPauseResumeCommand must run before human == null early return.");
    }

    // !debug stop / parar / off encerra na primeira chamada (sem toggle duplo)
    [Theory]
    [InlineData("stop", false, 0)]
    [InlineData("parar", false, 0)]
    [InlineData("off", false, 0)]
    [InlineData("0", false, 0)]
    [InlineData("on", true, 0)]
    [InlineData("start", true, 0)]
    [InlineData("12", true, 12)]
    [InlineData(null, null, 0)]
    public void DebugCommand_ParsesStopAndOffDirectlyWithoutDoubleToggle(string? arg, bool? expectedForce, int expectedRounds)
    {
        bool? force = CsBotManagerPlugin.ParseDebugCommandForceArg(arg, out int rounds);
        Assert.Equal(expectedForce, force);
        Assert.Equal(expectedRounds, rounds);
    }

    // "Vou mid fixo" no chat natural -> ClaimPosition(Mid, StickyAcrossRounds) + CT V4 com 4 bots fecha 2A - 0Mid - 2B
    [Fact]
    public void HumanMidFixedChat_RoutesStickyClaimAndBalancesCtV4To2A_0Mid_2B()
    {
        var dispatcher = new HumanChatTacticalDispatcher();
        var decision = dispatcher.TryDispatchForPlayer(playerSlot: 11, currentTime: 15.0f, "Vou mid fixo", CsTeam.CounterTerrorist);

        Assert.True(decision.ShouldHandle);
        Assert.Equal(HumanChatDispatchKind.NaturalTacticalCommand, decision.Kind);
        Assert.Equal(HumanCommandIntentKind.ClaimPosition, decision.ParsedCommand.Intent);
        Assert.Equal(ResolvedSite.Mid, decision.ParsedCommand.TargetSite);
        Assert.Equal(CommandTemporalScope.StickyAcrossRounds, decision.ParsedCommand.Scope);

        var (aMid, mMid, bMid, rolesMid) = CsBotManager.PositioningV4.CtFullTeam.PositioningV4CtFullTeamPlanner
            .ResolveDistributionAndRoles(CsBotManager.PositioningV4.CtFullTeam.CtTeamIntent.STANDARD_2A_1MID_2B, 4, "Mid");
        Assert.Equal((2, 0, 2), (aMid, mMid, bMid));
        Assert.Equal(4, rolesMid.Length);

        var (aA, mA, bA, _) = CsBotManager.PositioningV4.CtFullTeam.PositioningV4CtFullTeamPlanner
            .ResolveDistributionAndRoles(CsBotManager.PositioningV4.CtFullTeam.CtTeamIntent.STANDARD_2A_1MID_2B, 4, "A");
        Assert.Equal((1, 1, 2), (aA, mA, bA));

        var (aB, mB, bB, _) = CsBotManager.PositioningV4.CtFullTeam.PositioningV4CtFullTeamPlanner
            .ResolveDistributionAndRoles(CsBotManager.PositioningV4.CtFullTeam.CtTeamIntent.STANDARD_2A_1MID_2B, 4, "B");
        Assert.Equal((2, 1, 1), (aB, mB, bB));
    }

    [Fact]
    public void TeamBotIdentity_AssignsExactCtAndTrNamesAndAvatarsExist()
    {
        var ctMap = TeamBotIdentity.AssignNamesForTeam(CsTeam.CounterTerrorist, new[] { 9, 2, 7, 4, 6 });
        Assert.Equal("Braum", ctMap[2]);
        Assert.Equal("Eldrin", ctMap[4]);
        Assert.Equal("Gunter", ctMap[6]);
        Assert.Equal("Kaelen", ctMap[7]);
        Assert.Equal("Max", ctMap[9]);

        var trMap = TeamBotIdentity.AssignNamesForTeam(CsTeam.Terrorist, new[] { 10, 1, 5, 3, 8 });
        Assert.Equal("Kragor", trMap[1]);
        Assert.Equal("Mordecai", trMap[3]);
        Assert.Equal("Saurak", trMap[5]);
        Assert.Equal("Twitch", trMap[8]);
        Assert.Equal("Vex", trMap[10]);

        Assert.Equal("/static/icons/ct/Braum.jpg", TeamBotIdentity.ResolveAvatarPath("Braum", isHuman: false));
        Assert.Equal("/static/icons/tr/Vex.jpg", TeamBotIdentity.ResolveAvatarPath("vex", isHuman: false));
        Assert.Equal(string.Empty, TeamBotIdentity.ResolveAvatarPath("Braum", isHuman: true));

        string repoRoot = FindRepoRoot();
        foreach (var n in TeamBotIdentity.CtNames)
        {
            string p = Path.Combine(repoRoot, "src", "arsenal_web", "static", "icons", "ct", $"{n}.jpg");
            Assert.True(File.Exists(p) && new FileInfo(p).Length > 0, $"Missing CT avatar: {p}");
        }
        foreach (var n in TeamBotIdentity.TrNames)
        {
            string p = Path.Combine(repoRoot, "src", "arsenal_web", "static", "icons", "tr", $"{n}.jpg");
            Assert.True(File.Exists(p) && new FileInfo(p).Length > 0, $"Missing TR avatar: {p}");
        }
    }
}
