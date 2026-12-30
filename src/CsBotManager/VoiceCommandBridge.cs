using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Commands;
using CsBotManager.Domain;

namespace CsBotManager;

public class VoiceCommandBridge
{
    private readonly BasePlugin _plugin;
    private readonly EconomyManager _economyManager;
    private readonly RoleManager _roleManager;
    private readonly OllamaIglService _iglService;
    private readonly MapProfileManager _mapProfileManager;
    private readonly PacingAndFallbackController _pacingController;
    private readonly CtDefenseController _ctController;
    private readonly MidRoundAdapter _midRoundAdapter;
    private readonly BotLocomotionDriver _locomotionDriver;
    private readonly Func<TacticalPlan> _getCurrentPlan;

    private TcpListener? _tcpListener;
    private CancellationTokenSource? _serverCts;
    private bool _isRunning = false;
    private const string ListenerUri = "http://127.0.0.1:27080/voice/";
    private readonly Queue<string> _recentCommandIds = new();
    private readonly HashSet<string> _recentCommandIdSet = new(StringComparer.Ordinal);
    private readonly object _cmdDedupLock = new();

    public string LastVoiceCommand { get; private set; } = string.Empty;
    public string LastVoiceAction { get; private set; } = string.Empty;
    public MatchTelemetryLogger? TelemetryLogger { get; set; }
    public LiveRadarTelemetryService? RadarTelemetry { get; set; }

    public VoiceCommandBridge(
        BasePlugin plugin,
        EconomyManager economyManager,
        RoleManager roleManager,
        OllamaIglService iglService,
        MapProfileManager mapProfileManager,
        PacingAndFallbackController pacingController,
        CtDefenseController ctController,
        MidRoundAdapter midRoundAdapter,
        BotLocomotionDriver locomotionDriver,
        Func<TacticalPlan> getCurrentPlan)
    {
        _plugin = plugin;
        _economyManager = economyManager;
        _roleManager = roleManager;
        _iglService = iglService;
        _mapProfileManager = mapProfileManager;
        _pacingController = pacingController;
        _ctController = ctController;
        _midRoundAdapter = midRoundAdapter;
        _locomotionDriver = locomotionDriver;
        _getCurrentPlan = getCurrentPlan;
    }

    public void Start()
    {
        try
        {
            _serverCts = new CancellationTokenSource();
            _tcpListener = new TcpListener(IPAddress.Loopback, 27080);
            _tcpListener.Start();
            _isRunning = true;

            Task.Run(async () => await ListenLoopAsync(_serverCts.Token));
            Server.PrintToConsole("[VoiceCommandBridge] Servidor TCP/HTTP de voz e radar iniciado com sucesso em http://127.0.0.1:27080/");
        }
        catch (Exception ex)
        {
            Server.PrintToConsole($"[VoiceCommandBridge] Aviso ao iniciar TCP Listener: {ex.Message}");
        }
    }

    public void Stop()
    {
        _isRunning = false;
        try
        {
            _serverCts?.Cancel();
            _tcpListener?.Stop();
        }
        catch { }
    }

    private async Task ListenLoopAsync(CancellationToken token)
    {
        while (_isRunning && !token.IsCancellationRequested && _tcpListener != null)
        {
            try
            {
                var client = await _tcpListener.AcceptTcpClientAsync(token);
                _ = Task.Run(async () => await HandleClientAsync(client));
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception)
            {
                if (!_isRunning) break;
            }
        }
    }

    private async Task HandleClientAsync(TcpClient client)
    {
        using (client)
        using (var stream = client.GetStream())
        {
            try
            {
                byte[] buffer = new byte[8192];
                int bytesRead = await stream.ReadAsync(buffer, 0, buffer.Length);
                if (bytesRead <= 0) return;

                string requestText = Encoding.UTF8.GetString(buffer, 0, bytesRead);
                string firstLine = requestText.Split('\n')[0].Trim();
                string[] parts = firstLine.Split(' ');
                if (parts.Length < 2) return;

                string method = parts[0].ToUpperInvariant();
                string path = parts[1];

                // Trata CORS Preflight (OPTIONS)
                if (method == "OPTIONS")
                {
                    string res = "HTTP/1.1 204 No Content\r\nAccess-Control-Allow-Origin: *\r\nAccess-Control-Allow-Methods: GET, POST, OPTIONS\r\nAccess-Control-Allow-Headers: Content-Type\r\nConnection: close\r\n\r\n";
                    byte[] resBytes = Encoding.UTF8.GetBytes(res);
                    await stream.WriteAsync(resBytes, 0, resBytes.Length);
                    return;
                }

                // GET /radar/state -> Retorna telemetria ultrarrápida do mapa e jogadores
                if (method == "GET" && path.Contains("/radar/state"))
                {
                    byte[] data = RadarTelemetry?.GetLatestStateBytes() ?? Encoding.UTF8.GetBytes("{\"status\":\"no_telemetry\"}");
                    string header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nAccess-Control-Allow-Origin: *\r\nContent-Length: {data.Length}\r\nConnection: close\r\n\r\n";
                    byte[] headerBytes = Encoding.UTF8.GetBytes(header);
                    await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
                    await stream.WriteAsync(data, 0, data.Length);
                    return;
                }

                // POST /radar/command -> Executa ordens vindas da UI web (segunda tela) na main thread
                if (method == "POST" && path.Contains("/radar/command"))
                {
                    int bodyIndex = requestText.IndexOf("\r\n\r\n");
                    string jsonBody = bodyIndex >= 0 ? requestText.Substring(bodyIndex + 4) : "";
                    bool executedOnMainThread = false;
                    string? cmdText = null;
                    try
                    {
                        var cmdObj = JsonSerializer.Deserialize<Dictionary<string, string>>(jsonBody);
                        if (cmdObj != null && cmdObj.TryGetValue("command", out cmdText) && !string.IsNullOrWhiteSpace(cmdText))
                        {
                            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                            Server.NextFrame(() =>
                            {
                                try
                                {
                                    ProcessVoiceCommand(cmdText);
                                    tcs.TrySetResult(true);
                                }
                                catch
                                {
                                    tcs.TrySetResult(false);
                                }
                            });

                            var done = await Task.WhenAny(tcs.Task, Task.Delay(500));
                            executedOnMainThread = done == tcs.Task && tcs.Task.Result;
                        }
                    }
                    catch { }

                    var hostPlugin = _plugin as CsBotManagerPlugin;
                    bool isPausedNow = hostPlugin?.IsGameManuallyPaused ?? false;
                    bool isDebugNow = hostPlugin?.IsDebugCaptureActive ?? false;
                    var posSnap = hostPlugin?.GetHumanPositionSnapshotForRadar();
                    string responseJson = JsonSerializer.Serialize(new
                    {
                        status = "ok",
                        executed = executedOnMainThread,
                        command = cmdText ?? string.Empty,
                        is_paused = isPausedNow,
                        is_debug_active = isDebugNow,
                        human_position_mode = posSnap?.Mode ?? "auto",
                        human_locked_sector = posSnap?.LockedSector ?? string.Empty,
                        human_locked_label = posSnap?.LockedLabel ?? "Automático",
                        human_assigned_sector = posSnap?.AssignedSector ?? string.Empty,
                        human_assigned_detail = posSnap?.Detail ?? string.Empty,
                        last_action = LastVoiceAction
                    });
                    byte[] okBytes = Encoding.UTF8.GetBytes(responseJson);
                    string header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nAccess-Control-Allow-Origin: *\r\nContent-Length: {okBytes.Length}\r\nConnection: close\r\n\r\n";
                    byte[] headerBytes = Encoding.UTF8.GetBytes(header);
                    await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
                    await stream.WriteAsync(okBytes, 0, okBytes.Length);
                    return;
                }

                if (method == "POST" && path.Contains("/voice/"))
                {
                    int bodyIndex = requestText.IndexOf("\r\n\r\n");
                    string jsonBody = bodyIndex >= 0 ? requestText.Substring(bodyIndex + 4) : "";
                    try
                    {
                        var payload = JsonSerializer.Deserialize<VoiceCommandPayload>(jsonBody);
                        if (payload != null && !string.IsNullOrWhiteSpace(payload.Text))
                        {
                            Server.NextFrame(() =>
                            {
                                ProcessVoiceCommand(payload.Text, payload.SteamId, payload.CommandId);
                            });
                        }
                    }
                    catch { }

                    byte[] okBytes = Encoding.UTF8.GetBytes("{\"status\":\"ok\",\"message\":\"Comando processado com sucesso\"}");
                    string header = $"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nAccess-Control-Allow-Origin: *\r\nContent-Length: {okBytes.Length}\r\nConnection: close\r\n\r\n";
                    byte[] headerBytes = Encoding.UTF8.GetBytes(header);
                    await stream.WriteAsync(headerBytes, 0, headerBytes.Length);
                    await stream.WriteAsync(okBytes, 0, okBytes.Length);
                    return;
                }

                string notFound = "HTTP/1.1 404 Not Found\r\nConnection: close\r\n\r\n";
                byte[] notFoundBytes = Encoding.UTF8.GetBytes(notFound);
                await stream.WriteAsync(notFoundBytes, 0, notFoundBytes.Length);
            }
            catch { }
        }
    }

    public void ProcessVoiceCommand(string text, ulong? steamId = null, string? commandId = null)
    {
        if (!string.IsNullOrWhiteSpace(commandId))
        {
            lock (_cmdDedupLock)
            {
                if (_recentCommandIdSet.Contains(commandId))
                    return;
                _recentCommandIdSet.Add(commandId);
                _recentCommandIds.Enqueue(commandId);
                while (_recentCommandIds.Count > 128)
                {
                    _recentCommandIdSet.Remove(_recentCommandIds.Dequeue());
                }
            }
        }

        LastVoiceCommand = text;
        var parsed = UnifiedHumanCommandRouter.Parse(text, _mapProfileManager);
        var hostPlugin = _plugin as CsBotManagerPlugin;

        var players = Utilities.GetPlayers().Where(p => p != null && p.IsValid && !p.IsHLTV).ToList();

        // Comandos de controle da Central Web (!debug / !pos) rodam ANTES das guardas human == null e spectator,
        // garantindo resposta imediata mesmo antes de entrar em um time.
        string trimmedCmd = (text ?? string.Empty).Trim();
        if (trimmedCmd.StartsWith("!debug", StringComparison.OrdinalIgnoreCase))
        {
            string arg = trimmedCmd.Length > 6 ? trimmedCmd.Substring(6).Trim() : string.Empty;
            bool enable = !arg.Equals("stop", StringComparison.OrdinalIgnoreCase) &&
                          !arg.Equals("off", StringComparison.OrdinalIgnoreCase) &&
                          !arg.Equals("parar", StringComparison.OrdinalIgnoreCase) &&
                          !arg.Equals("0", StringComparison.OrdinalIgnoreCase) &&
                          !arg.Equals("false", StringComparison.OrdinalIgnoreCase);
            if (hostPlugin != null)
            {
                bool activeNow = hostPlugin.SetDebugCaptureFromRadar(enable);
                LastVoiceAction = activeNow ? "Debug forense ATIVADO via Radar Web" : "Debug forense ENCERRADO via Radar Web";
            }
            return;
        }
        if (trimmedCmd.StartsWith("!pos", StringComparison.OrdinalIgnoreCase))
        {
            string arg = trimmedCmd.Length > 4 ? trimmedCmd.Substring(4).Trim() : "auto";
            if (hostPlugin != null)
            {
                var res = hostPlugin.SetHumanPositionFromRadar(arg);
                LastVoiceAction = res.Mode == "auto"
                    ? "Posição CT definida como Automático"
                    : (res.Mode == "tactic_override"
                        ? $"Preferência fixa: {res.LockedLabel} (override neste round: {res.AssignedSector})"
                        : $"Posição CT fixa salva: {res.LockedLabel}");
            }
            return;
        }

        // PauseMatch e ResumeMatch rodam ANTES das guardas human == null e activeHumans.Count > 1,
        // garantindo funcionamento deterministico via Radar Web mesmo com 0 humanos, espectador ou multiplos humanos.
        if (TryDispatchPauseResumeCommand(parsed,
            onPause: () =>
            {
                var caller = ResolveOptionalCallerHuman(players, steamId);
                if (hostPlugin != null)
                    hostPlugin.PauseMatchInternal(caller, caller != null && caller.IsValid ? caller.PlayerName : "Radar Web");
                else
                    Server.ExecuteCommand("css_pause");
            },
            onResume: () =>
            {
                var caller = ResolveOptionalCallerHuman(players, steamId);
                if (hostPlugin != null)
                    hostPlugin.ResumeMatchInternal(caller, caller != null && caller.IsValid ? caller.PlayerName : "Radar Web");
                else
                    Server.ExecuteCommand("css_continue");
            }))
        {
            return;
        }

        var activeHumans = players.Where(p => !p.IsBot && (p.Team == CsTeam.CounterTerrorist || p.Team == CsTeam.Terrorist)).ToList();

        CCSPlayerController? human = null;
        if (steamId.HasValue && steamId.Value > 0UL)
        {
            human = players.FirstOrDefault(p => !p.IsBot && p.SteamID == steamId.Value);
        }
        else if (activeHumans.Count == 1)
        {
            human = activeHumans[0];
        }
        else if (activeHumans.Count > 1)
        {
            LastVoiceAction = "Voz ignorada: múltiplos humanos sem SteamId emissor";
            return;
        }
        else
        {
            human = players.FirstOrDefault(p => !p.IsBot);
        }

        if (human == null) return;

        bool isSpectator = human.Team != CsTeam.CounterTerrorist && human.Team != CsTeam.Terrorist;
        if (isSpectator && parsed.Intent is not (HumanCommandIntentKind.DebugNote or HumanCommandIntentKind.PauseMatch or HumanCommandIntentKind.ResumeMatch))
        {
            LastVoiceAction = "Espectador não pode emitir ordens táticas sem time ativo";
            human.PrintToChat($" {ChatColors.Red}[Voz IGL]{ChatColors.Default} Entre em CT ou TR antes de dar calls táticas.");
            return;
        }

        var teamBots = players.Where(p => p.Team == human.Team && p.IsBot).ToList();
        var activePlan = hostPlugin != null ? hostPlugin.GetIsolatedPlanForTeam(human.Team) : _getCurrentPlan();
        int roundNum = Math.Max(1, activePlan.RoundId);

        MatchTelemetryLogger.SafePrintToConsole($"[Voz IGL] \"{text}\"");

        switch (parsed.Intent)
        {
            case HumanCommandIntentKind.DebugNote:
            {
                string noteText = Regex.Replace(text, @"^(nota de debug|anota aí|anota ai|nota)\s*[:,-]?\s*", "", RegexOptions.IgnoreCase).Trim();
                if (string.IsNullOrEmpty(noteText)) noteText = text;
                var allPlayers = Utilities.GetPlayers().Where(p => p != null && p.IsValid && !p.IsHLTV).ToList();
                TelemetryLogger?.RecordPlayerNote(human, noteText, allPlayers, activePlan);
                LastVoiceAction = $"Nota forense registrada: {noteText}";
                HumanCommunicationLogger.RecordCommunication("VOICE", human.Team, roundNum, text, "DEBUG_NOTE", $"Nota registrada: {noteText}", 0.01);
                return;
            }
            case HumanCommandIntentKind.HoldExecute:
                LastVoiceAction = "Execução retida por ordem explícita";
                HumanCommunicationLogger.RecordCommunication("VOICE", human.Team, roundNum, text, "BUILTIN_COMMAND", "HoldExecute", 0.01);
                MatchTelemetryLogger.SafePrintToConsole($"[Voz IGL] {human.PlayerName}: Segurando entrada conforme call.");
                return;
            case HumanCommandIntentKind.ExecuteNow:
                _pacingController.TriggerExecute($"Voz do IGL: \"{text}\"", teamBots);
                LastVoiceAction = "Ordem de entrada rápida: bots aceleraram execução!";
                HumanCommunicationLogger.RecordCommunication("VOICE", human.Team, roundNum, text, "BUILTIN_COMMAND", "TriggerExecute", 0.01);
                return;
            case HumanCommandIntentKind.SilentRotate:
            {
                string targetSite = parsed.TargetSite switch
                {
                    ResolvedSite.A => "A",
                    ResolvedSite.B => "B",
                    _ => ResolveSilentRotateTargetSite(parsed.NormalizedText, activePlan.TacticName)
                };
                _midRoundAdapter.TriggerSilentRotate(targetSite, teamBots);
                LastVoiceAction = $"Rotação silenciosa (Shift) ordenada para o Bombsite {targetSite}";
                HumanCommunicationLogger.RecordCommunication("VOICE", human.Team, roundNum, text, "BUILTIN_COMMAND", $"TriggerSilentRotate({targetSite})", 0.01);
                return;
            }
            case HumanCommandIntentKind.SupportFlash:
            {
                string sector = !string.IsNullOrEmpty(parsed.SectorHint) ? parsed.SectorHint : "caverna";
                _ctController.RequestHumanDuoFlash(human, sector, teamBots);
                LastVoiceAction = $"Pop-Flash em dupla solicitada no setor {sector.ToUpper()}";
                HumanCommunicationLogger.RecordCommunication("VOICE", human.Team, roundNum, text, "BUILTIN_COMMAND", $"RequestHumanDuoFlash({sector})", 0.01);
                return;
            }
            case HumanCommandIntentKind.HideAndSave:
                foreach (var bot in teamBots.Where(b => b.PawnIsAlive))
                {
                    _midRoundAdapter.ApplyAction(bot, MidRoundAction.HIDE_COVER, null);
                }
                LastVoiceAction = "Ordem de cobertura: bots recuando e salvando equipamentos";
                HumanCommunicationLogger.RecordCommunication("VOICE", human.Team, roundNum, text, "BUILTIN_COMMAND", "HIDE_COVER", 0.01);
                return;
            case HumanCommandIntentKind.DropWeapon:
            {
                string? weapon = parsed.RequestedWeapon;
                bool dropped = _economyManager.DropWeaponForPlayer(human, weapon, teamBots);
                if (!dropped)
                {
                    human.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} Nenhum bot habilitado para drop no momento.");
                    LastVoiceAction = "Nenhum bot disponível para drop";
                }
                else
                {
                    LastVoiceAction = $"Drop processado ({weapon ?? "arma legal"})";
                }
                HumanCommunicationLogger.RecordCommunication("VOICE", human.Team, roundNum, text, "BUILTIN_COMMAND", $"DropWeapon({weapon ?? "auto"}, dropped={dropped})", 0.01);
                return;
            }
            case HumanCommandIntentKind.RespawnReassign:
                _roleManager.AssignPositionsBySpawn(teamBots, activePlan, _mapProfileManager);
                foreach (var bot in teamBots)
                {
                    if (!bot.IsValid || !bot.PawnIsAlive) continue;
                    var role = _roleManager.GetBotRole(bot);
                    if (activePlan.TryGetOrderForBot(bot.Slot, role, out var order))
                    {
                        var spot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                        if (spot != null)
                        {
                            _locomotionDriver.NavigateToSpot(bot, spot, hurry: false, order.Stance);
                        }
                    }
                }
                LastVoiceAction = "Posições recalculadas conforme spawn inicial mais próximo";
                HumanCommunicationLogger.RecordCommunication("VOICE", human.Team, roundNum, text, "BUILTIN_COMMAND", "AssignPositionsBySpawn", 0.01);
                return;
            case HumanCommandIntentKind.ClaimPosition when !string.IsNullOrEmpty(parsed.SectorHint):
            {
                bool isFixedLock = parsed.Scope == CommandTemporalScope.StickyAcrossRounds;
                if (isFixedLock)
                {
                    _roleManager.LockHumanPosition(parsed.SectorHint);
                    human.PrintToChat($" {ChatColors.Green}🎙️ [Voz Swap]{ChatColors.Default} Posição {parsed.SectorHint.ToUpper()} {ChatColors.Gold}TRAVADA COMO SUA POSIÇÃO FIXA{ChatColors.Default}!");
                }
                else
                {
                    human.PrintToChat($" {ChatColors.Green}🎙️ [Voz Swap]{ChatColors.Default} Posição {parsed.SectorHint.ToUpper()} assumida para este round!");
                }

                bool claimed = _roleManager.ClaimPositionForPlayer(human, parsed.SectorHint, teamBots, activePlan, _mapProfileManager);
                if (claimed)
                {
                    LastVoiceAction = $"Você assumiu {parsed.SectorHint.ToUpper()}: bots liberaram a posição e reajustaram os ângulos";
                    foreach (var bot in teamBots)
                    {
                        if (!bot.IsValid || !bot.PawnIsAlive) continue;
                        var role = _roleManager.GetBotRole(bot);
                        if (activePlan.TryGetOrderForBot(bot.Slot, role, out var order))
                        {
                            var spot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                            if (spot != null)
                            {
                                _locomotionDriver.NavigateToSpot(bot, spot, hurry: false, order.Stance);
                            }
                        }
                    }
                }

                HumanCommunicationLogger.RecordCommunication(
                    "VOICE", human.Team, roundNum, text, "VOICE_POSITION_SWAP",
                    $"ClaimPosition({parsed.SectorHint}, fixed={isFixedLock}, claimed={claimed})", 0.01);
                return;
            }
        }

        // 8. Roteador Tático V4.3 com Ticket de Versão Atômico por Time (Item 12)
        var pTeam = human.Team;
        int currentTick = Server.TickCount;
        var voiceTicket = hostPlugin != null
            ? hostPlugin.TeamPlanStore.BeginTicket(pTeam, CommandDomain.Plan, human.SteamID, human.Slot, currentTick)
            : new PlanVersionTicket("fallback", activePlan.RoundId, pTeam, CommandDomain.Plan, 1, human.SteamID, human.Slot, currentTick);

        if (_iglService.UtilityEngine.TryRouteHumanCommandLexically(pTeam, text, out string lexicalTacticId, out string lexicalReason))
        {
            var lexicalPlan = _iglService.UtilityEngine.TryMaterializeById(
                pTeam,
                lexicalTacticId,
                activePlan.RoundId,
                activePlan.RoundId,
                teamBots,
                _mapProfileManager,
                currentTick,
                TacticalDecisionSource.FAST_LEXICAL_ROUTER,
                0.01);

            if (lexicalPlan != null)
            {
                lexicalPlan.SelectionReason = $"{lexicalReason} (voice=\"{text}\")";
                if (hostPlugin != null)
                {
                    hostPlugin.TryApplyHumanPlanWithTicket(voiceTicket, human, lexicalPlan, teamBots);
                }
                else
                {
                    if (pTeam == CsTeam.CounterTerrorist) _ctController.OnRoundStart(lexicalPlan, teamBots);
                    else _midRoundAdapter.OnRoundStart(lexicalPlan, teamBots, human);
                }

                HumanCommunicationLogger.RecordCommunication(
                    "VOICE", pTeam, roundNum, text, "FAST_LEXICAL_ROUTER",
                    $"{lexicalPlan.SelectedTactic} ({lexicalReason})", lexicalPlan.LatencyMs);
                return;
            }
        }

        MatchTelemetryLogger.SafePrintToConsole($"[Ollama IGL] Classificando call de voz complexa via IA: \"{text}\"");
        int humanSlot = human.Slot;
        var ownEcon = _economyManager.GetTeamSnapshot(pTeam);
        var enemyEcon = _economyManager.GetTeamSnapshot(pTeam == CsTeam.CounterTerrorist ? CsTeam.Terrorist : CsTeam.CounterTerrorist);
        int capturedRoundId = activePlan.RoundId;

        Task.Run(async () =>
        {
            var classifiedPlan = await _iglService.ProcessHumanCommandAsync(
                pTeam,
                text,
                capturedRoundId,
                capturedRoundId,
                ownEcon,
                enemyEcon,
                null,
                _mapProfileManager,
                currentTick);

            HumanCommunicationLogger.RecordCommunication(
                "VOICE", pTeam, roundNum, text,
                classifiedPlan.Source.ToString(),
                $"{classifiedPlan.SelectedTactic} ({classifiedPlan.SelectionReason})",
                classifiedPlan.LatencyMs);

            Server.NextFrame(() =>
            {
                var freshHuman = Utilities.GetPlayerFromSlot(humanSlot);
                if (freshHuman == null || !freshHuman.IsValid || freshHuman.Team != pTeam) return;
                var freshBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.Team == pTeam).ToList();
                if (hostPlugin != null)
                {
                    hostPlugin.TryApplyHumanPlanWithTicket(voiceTicket, freshHuman, classifiedPlan, freshBots);
                }
                else
                {
                    if (pTeam == CsTeam.CounterTerrorist) _ctController.OnRoundStart(classifiedPlan, freshBots);
                    else _midRoundAdapter.OnRoundStart(classifiedPlan, freshBots, freshHuman);
                }
            });
        });
    }

    internal bool TryDispatchPauseResumeCommand(ParsedHumanCommand parsed, Action onPause, Action onResume)
    {
        if (parsed.Intent == HumanCommandIntentKind.PauseMatch)
        {
            onPause();
            LastVoiceAction = "Partida pausada via comando tático";
            return true;
        }
        if (parsed.Intent == HumanCommandIntentKind.ResumeMatch)
        {
            onResume();
            LastVoiceAction = "Partida retomada via comando tático";
            return true;
        }
        return false;
    }

    private static CCSPlayerController? ResolveOptionalCallerHuman(List<CCSPlayerController> players, ulong? steamId)
    {
        if (steamId.HasValue && steamId.Value > 0UL)
        {
            return players.FirstOrDefault(p => !p.IsBot && p.SteamID == steamId.Value);
        }
        return players.FirstOrDefault(p => !p.IsBot && (p.Team == CsTeam.CounterTerrorist || p.Team == CsTeam.Terrorist))
            ?? players.FirstOrDefault(p => !p.IsBot);
    }

    public static string ResolveSilentRotateTargetSite(string lowerCommand, string? currentTacticName)
    {
        if (Regex.IsMatch(lowerCommand, @"\b(pro\s+a|para\s+a|bomb\s*a|site\s*a|no\s+a|ir\s+a|vai\s+a)\b"))
            return "A";
        if (Regex.IsMatch(lowerCommand, @"\b(pro\s+b|para\s+b|bomb\s*b|site\s*b|no\s+b|ir\s+b|vai\s+b)\b"))
            return "B";

        string tacticUpper = (currentTacticName ?? string.Empty).ToUpperInvariant();
        if (Regex.IsMatch(tacticUpper, @"\bA\b") && !Regex.IsMatch(tacticUpper, @"\bB\b"))
            return "B";
        if (Regex.IsMatch(tacticUpper, @"\bB\b") && !Regex.IsMatch(tacticUpper, @"\bA\b"))
            return "A";

        return "B";
    }
}
