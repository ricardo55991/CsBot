using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Attributes.Registration;
using CounterStrikeSharp.API.Modules.Commands;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Combat;
using CsBotManager.Commands;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.Serialization;
using CsBotManager.Tactics;
using CsBotManager.Telemetry;
using CsBotManager.Utility;

namespace CsBotManager;

public partial class CsBotManagerPlugin
{
    [ConsoleCommand("css_respawn", "Posiciona os bots de acordo com a proximidade do spawn")]
    public void CommandRespawn(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        if (player.Team != CsTeam.CounterTerrorist)
        {
            player.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} O comando de jogar pelo respawn é exclusivo do lado CT!");
            return;
        }

        var ctBots = GetActivePlayers().Where(p => p.Team == CsTeam.CounterTerrorist && p.IsBot).ToList();
        _roleManager.AssignPositionsBySpawn(ctBots, _currentPlan, _mapProfileManager);

        foreach (var bot in ctBots)
        {
            if (!bot.IsValid || !bot.PawnIsAlive) continue;
            var role = _roleManager.GetBotRole(bot);
            if (role != null && _currentPlan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role.Value), out var order))
            {
                var spot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                if (spot != null)
                {
                    _locomotionDriver.NavigateToSpot(bot, spot, hurry: false, order.Stance);
                }
            }
        }
    }

    [ConsoleCommand("css_executar", "Dispara o avanco imediato da equipe")]
    [ConsoleCommand("css_go", "Dispara o avanco imediato da equipe")]
    public void CommandExecutar(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        if (_isFreezeTime)
        {
            player.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} Aguarde o fim do congelamento para disparar o execute!");
            return;
        }

        var teamBots = GetActivePlayers().Where(p => p.Team == player.Team && p.IsBot).ToList();
        _pacingController?.TriggerExecute($"Ordem do Capitão Humano ({player.PlayerName})", teamBots);
    }

    [ConsoleCommand("css_flash", "Pede pop-flash em dupla para o bot mais proximo")]
    public void CommandFlash(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        string sector = info.ArgCount >= 2 ? info.GetArg(1) : "setor";
        var teamBots = GetActivePlayers().Where(p => p.Team == player.Team && p.IsBot).ToList();

        if (_ctController == null)
        {
            player.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} Controlador de suporte indisponível.");
            return;
        }
        bool asked = _ctController.TryScheduleValidatedSupportFlash(player, sector, teamBots, out _);
        if (!asked) return;
    }

    [ConsoleCommand("css_miou", "Dispara rotacao silenciosa para o outro bomb")]
    public void CommandMiou(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        string targetSite = info.ArgCount >= 2 ? info.GetArg(1) : "B";
        var teamBots = GetActivePlayers().Where(p => p.Team == player.Team && p.IsBot).ToList();

        _midRoundAdapter?.TriggerSilentRotate(targetSite, teamBots);
    }

    [ConsoleCommand("css_rush", "Ordena rush ou entrada rapida para um bombsite")]
    public void CommandRush(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;
        string args = ExtractCommandArgs(info);
        string raw = string.IsNullOrWhiteSpace(args) ? "!rush" : $"!rush {args}";
        var decision = HumanChatTacticalDispatcher.EvaluateStateless(raw, player.Team, _mapProfileManager);
        ExecuteHumanChatDecision(player, decision, raw);
    }

    [ConsoleCommand("css_eco", "Ordena economia (Full Eco) para o time")]
    public void CommandEco(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;
        string args = ExtractCommandArgs(info);
        string raw = string.IsNullOrWhiteSpace(args) ? "!eco" : $"!eco {args}";
        var decision = HumanChatTacticalDispatcher.EvaluateStateless(raw, player.Team, _mapProfileManager);
        ExecuteHumanChatDecision(player, decision, raw);
    }

    [ConsoleCommand("css_force", "Ordena compra forcada (Force Buy) para o time")]
    public void CommandForce(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;
        string args = ExtractCommandArgs(info);
        string raw = string.IsNullOrWhiteSpace(args) ? "!force" : $"!force {args}";
        var decision = HumanChatTacticalDispatcher.EvaluateStateless(raw, player.Team, _mapProfileManager);
        ExecuteHumanChatDecision(player, decision, raw);
    }

    private static string ExtractCommandArgs(CommandInfo info)
    {
        if (info.ArgCount < 2) return string.Empty;
        var sb = new System.Text.StringBuilder();
        for (int i = 1; i < info.ArgCount; i++)
        {
            if (i > 1) sb.Append(' ');
            sb.Append(info.GetArg(i));
        }
        return sb.ToString().Trim();
    }

    private bool ExecuteHumanChatDecision(CCSPlayerController player, HumanChatDispatchDecision decision, string rawText)
    {
        if (player == null || !player.IsValid || !decision.ShouldHandle) return false;

        var parsed = decision.ParsedCommand;
        if (player.Team != CsTeam.CounterTerrorist && player.Team != CsTeam.Terrorist &&
            parsed.Intent is not (HumanCommandIntentKind.PauseMatch or HumanCommandIntentKind.ResumeMatch or HumanCommandIntentKind.DebugNote))
        {
            return false;
        }

        CsTeam pTeam = player.Team;
        int pSlot = player.Slot;
        int capturedRound = Math.Max(1, _currentRound);
        int capturedInternalId = (int)_lifecycle.CurrentInternalRoundId;
        int currentTick = Server.TickCount;
        var activePlayers = GetActivePlayers();
        var teamBots = activePlayers.Where(p => p.IsBot && p.Team == pTeam).ToList();

        if (parsed.Intent == HumanCommandIntentKind.PauseMatch)
        {
            PauseMatchInternal(player, player.PlayerName);
            return true;
        }
        if (parsed.Intent == HumanCommandIntentKind.ResumeMatch)
        {
            ResumeMatchInternal(player, player.PlayerName);
            return true;
        }
        if (parsed.Intent == HumanCommandIntentKind.DebugNote)
        {
            _telemetryLogger?.RecordPlayerNote(player, rawText, activePlayers, _currentPlan);
            return true;
        }

        if (decision.RequestedBuyState.HasValue)
        {
            _humanRequestedBuyStateByTeam[pTeam] = decision.RequestedBuyState.Value;
            HumanCommunicationLogger.RecordCommunication(
                "CHAT_ECON",
                pTeam,
                capturedRound,
                rawText,
                "HUMAN_BUY_OVERRIDE",
                decision.RequestedBuyState.Value.ToString(),
                0.01);
            MatchTelemetryLogger.SafePrintToConsole($"[CsBot Economy] {player.PlayerName} definiu {decision.RequestedBuyState.Value} para {pTeam}.");
            if (_isFreezeTime && !_economyManager.IsBuyTimeEnded && IsTeamControlledByCsBot(pTeam))
            {
                var teamPlan = GetIsolatedPlanForTeam(pTeam);
                _economyManager.ExecuteDeterministicBuys(teamBots, decision.RequestedBuyState.Value, pTeam, _roleManager, teamPlan, _locomotionDriver);
            }
        }

        switch (parsed.Intent)
        {
            case HumanCommandIntentKind.HoldExecute:
                HumanCommunicationLogger.RecordCommunication(
                    "CHAT_HOLD",
                    pTeam,
                    capturedRound,
                    rawText,
                    "BUILTIN_COMMAND",
                    "HoldExecute",
                    0.01);
                foreach (var bot in teamBots.Where(b => b != null && b.IsValid && b.PawnIsAlive))
                {
                    _locomotionDriver?.HoldPosition(bot, duration: 6.0f, crouch: false, priority: BotOrderPriority.High_CombatFallback);
                }
                MatchTelemetryLogger.SafePrintToConsole($"[CsBot] Ordem de contenção aplicada ({player.PlayerName}, bots={teamBots.Count(b => b != null && b.IsValid && b.PawnIsAlive)}): {parsed.NormalizedText}");
                return true;

            case HumanCommandIntentKind.SilentRotate:
            {
                string targetSite = parsed.TargetSite switch
                {
                    ResolvedSite.A => "A",
                    ResolvedSite.B => "B",
                    _ => VoiceCommandBridge.ResolveSilentRotateTargetSite(parsed.NormalizedText, GetIsolatedPlanForTeam(pTeam).TacticName)
                };
                _midRoundAdapter?.TriggerSilentRotate(targetSite, teamBots);
                return true;
            }

            case HumanCommandIntentKind.SupportFlash:
            {
                string sector = string.IsNullOrEmpty(parsed.SectorHint) ? "caverna" : parsed.SectorHint;
                _ctController?.TryScheduleValidatedSupportFlash(player, sector, teamBots, out _);
                return true;
            }

            case HumanCommandIntentKind.HideAndSave:
                foreach (var bot in teamBots.Where(b => b.PawnIsAlive))
                {
                    _midRoundAdapter?.ApplyAction(bot, MidRoundAction.HIDE_COVER, null);
                }
                return true;

            case HumanCommandIntentKind.DropWeapon:
            {
                bool isFinalRound = (_ctScore == 11 && _trScore == 11) || _ctScore >= 12 || _trScore >= 12;
                bool dropped = _economyManager.DropWeaponForPlayer(player, parsed.RequestedWeapon, teamBots, isFinalRoundOfHalfOrMatch: isFinalRound);
                if (!dropped)
                {
                    player.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} Nenhum bot habilitado para drop ({parsed.RequestedWeapon ?? "arma"}) no momento.");
                }
                return true;
            }

            case HumanCommandIntentKind.RespawnReassign:
                if (pTeam == CsTeam.CounterTerrorist)
                {
                    var teamPlan = GetIsolatedPlanForTeam(pTeam);
                    _roleManager.AssignPositionsBySpawn(teamBots, teamPlan, _mapProfileManager);
                    DispatchBotsToPlanSpots(teamBots, teamPlan);
                }
                return true;

            case HumanCommandIntentKind.ClaimPosition when !string.IsNullOrEmpty(parsed.SectorHint):
            {
                var teamPlan = GetIsolatedPlanForTeam(pTeam);
                bool isSticky = parsed.Scope == CommandTemporalScope.StickyAcrossRounds;
                if (isSticky)
                    _roleManager.LockHumanPosition(parsed.SectorHint);
                bool claimed = _roleManager.ClaimPositionForPlayer(player, parsed.SectorHint, teamBots, teamPlan, _mapProfileManager);
                DispatchBotsToPlanSpots(teamBots, teamPlan);
                HumanCommunicationLogger.RecordCommunication(
                    "CHAT_POS",
                    pTeam,
                    capturedRound,
                    rawText,
                    "CLAIM_POSITION",
                    $"sector={parsed.SectorHint},site={parsed.TargetSite},fixed={isSticky},claimed={claimed}",
                    0.01);
                string scopeLabel = isSticky ? "FIXO (todos os rounds)" : "neste round";
                player.PrintToChat($" {ChatColors.Green}[CsBot]{ChatColors.Default} Entendido! Você fica no {ChatColors.Gold}{parsed.SectorHint}{ChatColors.Default} ({scopeLabel}) — bots ajustados para fechar a formação.");
                return true;
            }
        }

        if (!string.IsNullOrEmpty(decision.SuggestedTacticId))
        {
            var planTicket = _teamPlanStore.BeginTicket(pTeam, CommandDomain.Plan, player.SteamID, pSlot, currentTick);
            var tacticPlan = _iglService.UtilityEngine.TryMaterializeById(
                pTeam,
                decision.SuggestedTacticId,
                capturedInternalId,
                capturedRound,
                teamBots,
                _mapProfileManager,
                currentTick,
                TacticalDecisionSource.FAST_LEXICAL_ROUTER,
                0.01);

            if (tacticPlan != null)
            {
                tacticPlan.IsCustomPlayerCall = true;
                tacticPlan.SelectionReason = $"ChatTactical({decision.Reason}) input=\"{rawText}\"";
                HumanCommunicationLogger.RecordCommunication(
                    "CHAT_TATICA",
                    pTeam,
                    capturedRound,
                    rawText,
                    "FAST_LEXICAL_ROUTER",
                    $"{tacticPlan.SelectedTactic} ({decision.Reason})",
                    tacticPlan.LatencyMs);
                TryApplyHumanPlanWithTicket(planTicket, player, tacticPlan, teamBots);

                if (parsed.Intent == HumanCommandIntentKind.ExecuteNow && !_isFreezeTime)
                {
                    _pacingController?.TriggerExecute($"Chat: \"{rawText}\"", teamBots);
                }
                return true;
            }
        }

        if (parsed.Intent == HumanCommandIntentKind.ExecuteNow)
        {
            if (!_isFreezeTime)
            {
                _pacingController?.TriggerExecute($"Chat: \"{rawText}\"", teamBots);
            }
            return true;
        }

        return decision.RequestedBuyState.HasValue;
    }

    [ConsoleCommand("css_tatica", "Define call tatica para os bots")]
    public void CommandTatica(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        if (info.ArgCount < 2)
        {
            player.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} Uso correto: !tatica <sua call aqui>");
            return;
        }

        string call = info.GetArg(1);
        for (int i = 2; i < info.ArgCount; i++)
        {
            call += " " + info.GetArg(i);
        }

        var parsed = UnifiedHumanCommandRouter.Parse(call, _mapProfileManager);
        if (player.Team != CsTeam.CounterTerrorist && player.Team != CsTeam.Terrorist &&
            parsed.Intent is not (HumanCommandIntentKind.PauseMatch or HumanCommandIntentKind.ResumeMatch or HumanCommandIntentKind.DebugNote))
        {
            player.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} Espectadores não podem dar ordens táticas sem time ativo.");
            return;
        }

        CsTeam pTeam = player.Team;
        int pSlot = player.Slot;
        int capturedRound = Math.Max(1, _currentRound);
        int capturedInternalId = (int)_lifecycle.CurrentInternalRoundId;
        int currentTick = Server.TickCount;
        var activePlayers = GetActivePlayers();
        var teamBots = activePlayers.Where(p => p.IsBot && p.Team == pTeam).ToList();

        // Comandos diretos resolvidos pelo router unificado (evita enviar "não entra" ou "segura agora" ao IGL como rush)
        switch (parsed.Intent)
        {
            case HumanCommandIntentKind.HoldExecute:
                HumanCommunicationLogger.RecordCommunication(
                    "CHAT_HOLD",
                    pTeam,
                    capturedRound,
                    call,
                    "BUILTIN_COMMAND",
                    "HoldExecute",
                    0.01);
                foreach (var bot in teamBots.Where(b => b != null && b.IsValid && b.PawnIsAlive))
                {
                    _locomotionDriver?.HoldPosition(bot, duration: 6.0f, crouch: false, priority: BotOrderPriority.High_CombatFallback);
                }
                MatchTelemetryLogger.SafePrintToConsole($"[CsBot] Ordem de contenção aplicada (!tatica): segurando execução ({parsed.NormalizedText}).");
                return;
            case HumanCommandIntentKind.ExecuteNow when parsed.TargetSite == ResolvedSite.Unknown:
                _pacingController?.TriggerExecute($"Chat !tatica: \"{call}\"", teamBots);
                return;
            case HumanCommandIntentKind.SupportFlash:
                _ctController?.RequestHumanDuoFlash(player, string.IsNullOrEmpty(parsed.SectorHint) ? "caverna" : parsed.SectorHint, teamBots);
                return;
            case HumanCommandIntentKind.PauseMatch:
                PauseMatchInternal(player, player.PlayerName);
                return;
            case HumanCommandIntentKind.ResumeMatch:
                ResumeMatchInternal(player, player.PlayerName);
                return;
            case HumanCommandIntentKind.EconomyEco:
            case HumanCommandIntentKind.EconomyForce:
            {
                var econDecision = HumanChatTacticalDispatcher.EvaluateStateless($"!tatica {call}", pTeam, _mapProfileManager);
                ExecuteHumanChatDecision(player, econDecision, call);
                return;
            }
            case HumanCommandIntentKind.ClaimPosition when !string.IsNullOrEmpty(parsed.SectorHint):
            {
                var teamPlan = GetIsolatedPlanForTeam(pTeam);
                if (parsed.Scope == CommandTemporalScope.StickyAcrossRounds)
                    _roleManager.LockHumanPosition(parsed.SectorHint);
                _roleManager.ClaimPositionForPlayer(player, parsed.SectorHint, teamBots, teamPlan, _mapProfileManager);
                DispatchBotsToPlanSpots(teamBots, teamPlan);
                return;
            }
        }

        // Reserva ticket monotônico ANTES de avaliar léxico ou LLM assíncrono (Item 12)
        var planTicket = _teamPlanStore.BeginTicket(pTeam, CommandDomain.Plan, player.SteamID, pSlot, currentTick);

        if (_iglService.UtilityEngine.TryRouteHumanCommandLexically(pTeam, call, out string lexicalTacticId, out string lexicalReason))
        {
            var lexicalPlan = _iglService.UtilityEngine.TryMaterializeById(
                pTeam,
                lexicalTacticId,
                capturedInternalId,
                capturedRound,
                teamBots,
                _mapProfileManager,
                currentTick,
                TacticalDecisionSource.FAST_LEXICAL_ROUTER,
                0.01);

            if (lexicalPlan != null)
            {
                lexicalPlan.SelectionReason = $"{lexicalReason} (input=\"{call}\")";
                HumanCommunicationLogger.RecordCommunication(
                    "CHAT_TATICA",
                    pTeam,
                    capturedRound,
                    call,
                    "FAST_LEXICAL_ROUTER",
                    $"{lexicalPlan.SelectedTactic} ({lexicalReason})",
                    lexicalPlan.LatencyMs);
                TryApplyHumanPlanWithTicket(planTicket, player, lexicalPlan, teamBots);
                if (parsed.Intent == HumanCommandIntentKind.ExecuteNow && !_isFreezeTime)
                {
                    _pacingController?.TriggerExecute($"Chat !tatica: \"{call}\"", teamBots);
                }
                return;
            }
        }

        MatchTelemetryLogger.SafePrintToConsole($"[CsBot IGL] Classificando call complexa via IA: \"{call}\"");

        var ownEcon = _economyManager.GetTeamSnapshot(pTeam);
        var enemyEcon = _economyManager.GetTeamSnapshot(pTeam == CsTeam.CounterTerrorist ? CsTeam.Terrorist : CsTeam.CounterTerrorist);
        int requestSeq = Interlocked.Increment(ref _iglRequestSequence);
        var token = _roundCts?.Token ?? CancellationToken.None;

        Task.Run(async () =>
        {
            TacticalPlan newPlan;
            try
            {
                newPlan = await _iglService.ProcessHumanCommandAsync(
                    pTeam,
                    call,
                    capturedInternalId,
                    capturedRound,
                    ownEcon,
                    enemyEcon,
                    null,
                    _mapProfileManager,
                    currentTick,
                    token);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            HumanCommunicationLogger.RecordCommunication(
                "CHAT_TATICA",
                pTeam,
                capturedRound,
                call,
                newPlan.Source.ToString(),
                $"{newPlan.SelectedTactic} ({newPlan.SelectionReason})",
                newPlan.LatencyMs);

            Server.NextFrame(() =>
            {
                if (capturedRound != Math.Max(1, _currentRound) || requestSeq != _iglRequestSequence)
                {
                    return;
                }

                var targetPlayer = Utilities.GetPlayerFromSlot(pSlot);
                if (targetPlayer == null || !targetPlayer.IsValid || targetPlayer.Team != pTeam)
                {
                    return;
                }
                var freshBots = GetActivePlayers().Where(p => p.IsBot && p.Team == pTeam).ToList();
                TryApplyHumanPlanWithTicket(planTicket, targetPlayer, newPlan, freshBots);
            });
        });
    }

    public bool TryApplyHumanPlanWithTicket(PlanVersionTicket ticket, CCSPlayerController? humanPlayer, TacticalPlan newPlan, List<CCSPlayerController> teamBots)
    {
        if (!_teamPlanStore.TryCommitPlan(ticket, newPlan, out _))
        {
            return false;
        }

        ApplyHumanSelectedPlan(humanPlayer, ticket.Team, newPlan, teamBots, commitStore: false);
        return true;
    }

    private void DispatchBotsToPlanSpots(List<CCSPlayerController> teamBots, TacticalPlan plan)
    {
        if (_isFreezeTime) return;
        foreach (var bot in teamBots)
        {
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive) continue;
            var role = _roleManager.GetBotRole(bot);
            if (plan.TryGetOrderForBot(bot.Slot, role, out var order))
            {
                var spot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                if (spot != null)
                {
                    _locomotionDriver.NavigateToSpot(bot, spot, hurry: false, order.Stance);
                }
            }
        }
    }

    private void ApplyHumanSelectedPlan(CCSPlayerController? humanPlayer, CsTeam team, TacticalPlan newPlan, List<CCSPlayerController> teamBots, bool commitStore = true)
    {
        newPlan.CurrentPhase = _isFreezeTime ? RoundPhase.FreezeTime : RoundPhase.Staging;
        _currentPlan = newPlan;
        _lastPlanChangeTime = Server.CurrentTime;
        if (commitStore)
        {
            _teamPlanStore.SetSystemPlan(team, newPlan);
        }
        if (team == CsTeam.CounterTerrorist)
        {
            _ctPlanRevision++;
            _currentCtPlan = newPlan;
            _ctController?.OnRoundStart(newPlan, teamBots);
        }
        else
        {
            _trPlanRevision++;
            _currentTrPlan = newPlan;
            _midRoundAdapter?.OnRoundStart(newPlan, teamBots, humanPlayer);
        }

        DispatchBotsToPlanSpots(teamBots, newPlan);

        MatchTelemetryLogger.SafePrintToConsole($"[CsBot IGL] Call aplicada ({newPlan.Source}, {newPlan.LatencyMs:F2}ms): {newPlan.TacticName} | Ritmo: {newPlan.RoundTempo}");
    }

    [ConsoleCommand("css_rejeitar", "Pede uma tatica alternativa para a IA")]
    public void CommandRejeitar(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        CsTeam pTeam = player.Team;
        var teamBots = GetActivePlayers().Where(p => p.IsBot && p.Team == pTeam).ToList();
        var ownEcon = _economyManager.GetTeamSnapshot(pTeam);
        var enemyEcon = _economyManager.GetTeamSnapshot(pTeam == CsTeam.CounterTerrorist ? CsTeam.Terrorist : CsTeam.CounterTerrorist);
        string currentTacticId = (pTeam == CsTeam.CounterTerrorist ? _currentCtPlan : _currentTrPlan).SelectedTactic;

        var altPlan = _iglService.UtilityEngine.DecideTeamPlan(
            pTeam,
            _lifecycle.CurrentInternalRoundId,
            Math.Max(1, _currentRound),
            ownEcon,
            enemyEcon,
            teamBots,
            _mapProfileManager,
            Server.TickCount,
            excludeTacticId: currentTacticId);

        altPlan.IsCustomPlayerCall = true;
        ApplyHumanSelectedPlan(player, pTeam, altPlan, teamBots);
    }

    [ConsoleCommand("css_drop", "Pede arma para o bot mais rico")]
    public void CommandDrop(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        bool isFinalRound = (_ctScore == 11 && _trScore == 11) || _ctScore >= 12 || _trScore >= 12;
        if (_economyManager.IsBuyTimeEnded && !_isFreezeTime)
        {
            player.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} Janela de compra encerrada! Apenas armas já recuperadas podem ser transferidas fora da compra.");
        }

        string? weapon = info.ArgCount >= 2 ? info.GetArg(1) : null;
        var teamBots = GetActivePlayers().Where(p => p.Team == player.Team && p.IsBot).ToList();

        bool dropped = _economyManager.DropWeaponForPlayer(player, weapon, teamBots, isFinalRoundOfHalfOrMatch: isFinalRound);
        if (!dropped)
        {
            player.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} Drop indisponível (verifique Buy Zone, tempo de compra, legalidade da arma no time ou reserva econômica dos bots).");
        }
    }

    [ConsoleCommand("css_pos", "Assume um setor no mapa e os bots cedem a posicao")]
    public void CommandPos(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        if (info.ArgCount < 2)
        {
            player.PrintToChat($" {ChatColors.Red}[CsBot]{ChatColors.Default} Uso correto: !pos <setor> (ex: !pos janela, !pos b, !pos a, !pos conector)");
            return;
        }

        string sector = info.GetArg(1);
        var teamBots = GetActivePlayers().Where(p => p.Team == player.Team && p.IsBot).ToList();
        bool claimed = _roleManager.ClaimPositionForPlayer(player, sector, teamBots, _currentPlan, _mapProfileManager);
        HumanCommunicationLogger.RecordCommunication(
            "CHAT_POS",
            player.Team,
            Math.Max(1, _currentRound),
            $"!pos {sector}",
            "CHAT_POSITION_SWAP",
            $"ClaimPosition({sector}, claimed={claimed})",
            0.01);

        if (claimed)
        {
            // Move os bots afetados usando a ordem individual do slot (V4.3)
            foreach (var bot in teamBots)
            {
                if (!bot.IsValid || !bot.PawnIsAlive) continue;
                var role = _roleManager.GetBotRole(bot);
                var activePlan = bot.TeamNum == 3 ? _currentPlan : _currentTrPlan;
                if (activePlan.TryGetOrderForBot(bot.Slot, role, out var order))
                {
                    var spot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                    if (spot != null)
                    {
                        _locomotionDriver.NavigateToSpot(bot, spot, hurry: false, order.Stance);
                    }
                }
            }
            player.PrintToChat($" {ChatColors.Green}[CsBot Dynamic Swap]{ChatColors.Default} Posição {ChatColors.Gold}{sector.ToUpper()}{ChatColors.Default} assumida por você. Os bots reorganizaram a defesa!");
        }
        else
        {
            player.PrintToChat($" {ChatColors.Yellow}[CsBot Dynamic Swap]{ChatColors.Default} Setor {sector.ToUpper()} registrado. Bots alinhados.");
        }
    }

    internal static bool? ParseDebugCommandForceArg(string? rawArg, out int targetRounds)
    {
        targetRounds = 0;
        if (string.IsNullOrWhiteSpace(rawArg)) return null;
        string arg = rawArg.Trim().ToLowerInvariant();
        if (arg is "on" or "1" or "true" or "start" or "iniciar") return true;
        if (arg is "off" or "0" or "false" or "stop" or "parar" or "fim" or "end" or "close" or "encerrar") return false;
        if (int.TryParse(arg, out int rounds) && rounds > 0)
        {
            targetRounds = rounds;
            return true;
        }
        return null;
    }

    [ConsoleCommand("css_debug", "Liga ou desliga a telemetria forense da partida")]
    public void CommandDebug(CCSPlayerController? player, CommandInfo info)
    {
        string? rawArg = info.ArgCount >= 2 ? info.GetArg(1) : null;
        bool? force = ParseDebugCommandForceArg(rawArg, out int parsedRounds);
        if (parsedRounds > 0)
        {
            // !debug <N>: captura N rounds oficiais e encerra automaticamente com rodapé
            _debugCaptureAdmissionClosed = false;
            _debugTargetRounds = parsedRounds;
            _debugRoundsSealed = 0;
            _debugLastAdmittedRoundId = int.MaxValue;
            _matchCompletedFlagWritten = false;
        }

        if (force == false)
        {
            _debugTargetRounds = 0;
            _debugCaptureAdmissionClosed = true;
            try
            {
                const string autoFlag = @"E:\CS2_AI_Server\debug_logs\auto_debug.flag";
                if (File.Exists(autoFlag)) File.Delete(autoFlag);
            }
            catch { }

            if (_telemetryLogger != null && _telemetryLogger.IsEnabled)
            {
                _telemetryLogger.CloseCapture(CaptureEndReason.MANUAL_STOP, _lifecycle);
                Server.PrintToChatAll($" {ChatColors.Red}[CsBot Debug]{ChatColors.Default} Telemetria forense {ChatColors.Grey}ENCERRADA E SALVA{ChatColors.Default}.");
            }
            else if (player != null && player.IsValid)
            {
                player.PrintToChat($" {ChatColors.Yellow}[CsBot Debug]{ChatColors.Default} A telemetria forense já está desativada.");
            }
            return;
        }

        _telemetryLogger?.ToggleLogging(force);
    }

    [ConsoleCommand("css_nota", "Registra uma nota do jogador no log de debug com snapshot instantâneo")]
    public void CommandNota(CCSPlayerController? player, CommandInfo info)
    {
        if (player == null || !player.IsValid) return;

        if (info.ArgCount < 2)
        {
            player.PrintToChat($" {ChatColors.Red}[CsBot Debug]{ChatColors.Default} Uso correto: !nota <sua observação>");
            return;
        }

        string noteText = string.Join(" ", Enumerable.Range(1, info.ArgCount - 1).Select(i => info.GetArg(i)));
        _telemetryLogger?.RecordPlayerNote(player, noteText, GetActivePlayers(), _currentPlan);
    }

    [ConsoleCommand("css_mlmove", "Exibe status e benchmark do motor MLMove 16Hz / ONNX")]
    [ConsoleCommand("css_mlmove_status", "Exibe status e benchmark do motor MLMove 16Hz / ONNX")]
    public void CommandMlMoveStatus(CCSPlayerController? player, CommandInfo info)
    {
        if (_microMoveEngine == null) return;
        _microMoveEngine.TryLoadMapModel(Server.MapName);
        string status = _microMoveEngine.BackendName;
        string msg = $"[CsBot MLMove 16Hz] Status: {status} | Inferências Totais: {_microMoveEngine.TotalOnnxInferences} | Última Latência CPU: {_microMoveEngine.LastInferenceLatencyMs:F2}ms";
        Server.PrintToConsole(msg);
        if (player != null && player.IsValid)
        {
            player.PrintToChat($" {ChatColors.Green}[CsBot MLMove]{ChatColors.Default} {status} (Inferências: {_microMoveEngine.TotalOnnxInferences})");
        }
        else
        {
            Server.PrintToChatAll($" {ChatColors.Green}[CsBot MLMove]{ChatColors.Default} {status}");
        }
    }

    [ConsoleCommand("css_mlmove_toggle", "Liga ou desliga o motor MLMove em runtime (on/off)")]
    public void CommandMlMoveToggle(CCSPlayerController? player, CommandInfo info)
    {
        if (_microMoveEngine == null) return;
        bool next = !_microMoveEngine.IsEnabledByConfig;
        if (info.ArgCount >= 2)
        {
            string arg = info.GetArg(1).Trim().ToLowerInvariant();
            if (arg is "on" or "1" or "true") next = true;
            else if (arg is "off" or "0" or "false") next = false;
        }
        _microMoveEngine.IsEnabledByConfig = next;
        string stateStr = next ? "ON" : "OFF";
        Server.PrintToConsole($"[CsBot MLMove] Toggle => {stateStr}");
        if (player != null && player.IsValid)
        {
            player.PrintToChat($" {ChatColors.Green}[CsBot MLMove]{ChatColors.Default} Motor MLMove definido para: {stateStr}");
        }
    }

    [ConsoleCommand("css_gravardemo", "Inicia ou para gravacao de demo CSTV para o pipeline MLMove")]
    public void CommandGravarDemo(CCSPlayerController? player, CommandInfo info)
    {
        string arg = info.ArgCount >= 2 ? info.GetArg(1).ToLowerInvariant() : "start";
        if (arg == "stop" || arg == "parar" || arg == "0")
        {
            Server.ExecuteCommand("tv_stoprecord");
            Server.PrintToChatAll($" {ChatColors.Yellow}[CsBot CSTV]{ChatColors.Default} Gravação de demo CSTV encerrada.");
        }
        else
        {
            string demoName = $"csbot_{Server.MapName}_{DateTime.Now:yyyyMMdd_HHmmss}";
            Server.ExecuteCommand($"tv_record {demoName}");
            Server.PrintToChatAll($" {ChatColors.Green}[CsBot CSTV]{ChatColors.Default} Gravando demo CSTV: {ChatColors.Gold}{demoName}.dem{ChatColors.Default}");
        }
    }

    [ConsoleCommand("css_pause", "Pausa o jogo por completo sem limite de tempo")]
    [ConsoleCommand("css_pausar", "Pausa o jogo por completo sem limite de tempo")]
    public void CommandPause(CCSPlayerController? player, CommandInfo info)
    {
        string caller = player != null && player.IsValid ? player.PlayerName : "Servidor";
        PauseMatchInternal(player, caller);
    }

    [ConsoleCommand("css_continue", "Retoma o jogo pausado")]
    [ConsoleCommand("css_unpause", "Retoma o jogo pausado")]
    [ConsoleCommand("css_despausar", "Retoma o jogo pausado")]
    [ConsoleCommand("css_retomar", "Retoma o jogo pausado")]
    public void CommandContinue(CCSPlayerController? player, CommandInfo info)
    {
        string caller = player != null && player.IsValid ? player.PlayerName : "Servidor";
        ResumeMatchInternal(player, caller);
    }

    internal void PauseMatchInternal(CCSPlayerController? player, string callerLabel = "Servidor")
    {
        // Idempotencia explicita: nunca alterna para Resume em chamadas duplicadas de !pause.
        if (_isGameManuallyPaused)
        {
            _radarTelemetryService?.UpdatePausedStateImmediate(true);
            _radarTelemetryService?.UpdateTick(
                Server.CurrentTime,
                Server.TickCount,
                Math.Max(1, _currentRound),
                _ctScore,
                _trScore,
                IsEngineWarmup(),
                _isFreezeTime,
                isPaused: true,
                force: true);
            return;
        }

        _isGameManuallyPaused = true;
        _manualPauseStartedAt = Server.CurrentTime;

        // Atualiza Radar Web imediatamente antes de congelar pawns/estado.
        _radarTelemetryService?.UpdatePausedStateImmediate(true);
        _radarTelemetryService?.UpdateTick(
            Server.CurrentTime,
            Server.TickCount,
            Math.Max(1, _currentRound),
            _ctScore,
            _trScore,
            IsEngineWarmup(),
            _isFreezeTime,
            isPaused: true,
            force: true);

        // Congela pawns/bots imediatamente no meio do round SEM usar `pause` (que trava OnTick/Server.NextFrame) e sem `sv_cheats 1`.
        EnforceManualPauseFreezeTick();
        Server.ExecuteCommand("mp_pause_match;");

        string caller = player != null && player.IsValid ? player.PlayerName : callerLabel;
        Server.PrintToChatAll($" {ChatColors.Green}[CsBot]{ChatColors.Default} Jogo {ChatColors.DarkRed}PAUSADO{ChatColors.Default} por {ChatColors.Gold}{caller}{ChatColors.Default} (sem tempo limite).");
        Server.PrintToChatAll($" {ChatColors.Green}[CsBot]{ChatColors.Default} Para retomar a partida, digite {ChatColors.Green}!continue{ChatColors.Default} ou clique em Retomar no Radar.");
    }

    internal void ResumeMatchInternal(CCSPlayerController? player, string callerLabel = "Servidor")
    {
        // Idempotencia explicita: se nao esta pausado, garante radar sincronizado e sai sem alterar estado.
        if (!_isGameManuallyPaused)
        {
            _radarTelemetryService?.UpdatePausedStateImmediate(false);
            _radarTelemetryService?.UpdateTick(
                Server.CurrentTime,
                Server.TickCount,
                Math.Max(1, _currentRound),
                _ctScore,
                _trScore,
                IsEngineWarmup(),
                _isFreezeTime,
                isPaused: false,
                force: true);
            if (player != null && player.IsValid)
            {
                player.PrintToChat($" {ChatColors.Yellow}[CsBot]{ChatColors.Default} O jogo nao esta pausado no momento.");
            }
            return;
        }

        _isGameManuallyPaused = false;
        if (_manualPauseStartedAt > 0.0f)
        {
            _roundFreezeEndTime += Math.Max(0.0f, Server.CurrentTime - _manualPauseStartedAt);
            _manualPauseStartedAt = 0.0f;
        }

        RestorePausedPawns();

        if (!_isHudEnabled && _cachedHumanSlot != -1)
        {
            var cachedHuman = Utilities.GetPlayerFromSlot(_cachedHumanSlot);
            if (cachedHuman != null && cachedHuman.IsValid && !cachedHuman.IsBot)
            {
                try { cachedHuman.PrintToCenterHtml(""); } catch { }
            }
        }

        Server.ExecuteCommand("mp_unpause_match;");

        _radarTelemetryService?.UpdatePausedStateImmediate(false);
        _radarTelemetryService?.UpdateTick(
            Server.CurrentTime,
            Server.TickCount,
            Math.Max(1, _currentRound),
            _ctScore,
            _trScore,
            IsEngineWarmup(),
            _isFreezeTime,
            isPaused: false,
            force: true);

        string caller = player != null && player.IsValid ? player.PlayerName : callerLabel;
        Server.PrintToChatAll($" {ChatColors.Green}[CsBot]{ChatColors.Default} Jogo {ChatColors.Green}RETOMADO{ChatColors.Default} por {ChatColors.Gold}{caller}{ChatColors.Default}. Bom jogo!");
    }

    private void EnforceManualPauseFreezeTick()
    {
        float now = Server.CurrentTime;
        foreach (var p in GetActivePlayers())
        {
            if (!p.PawnIsAlive) continue;
            var pawn = p.PlayerPawn.Value;
            if (pawn == null || !pawn.IsValid) continue;

            if (!_pausedPawnSnapshots.ContainsKey(p.Slot))
            {
                MoveType_t prevMove = MoveType_t.MOVETYPE_WALK;
                bool prevDamage = true;
                try { prevMove = pawn.MoveType; } catch { }
                try { prevDamage = pawn.TakesDamage; } catch { }
                if (prevMove == MoveType_t.MOVETYPE_NONE) prevMove = MoveType_t.MOVETYPE_WALK;
                _pausedPawnSnapshots[p.Slot] = (prevMove, prevDamage);
            }

            try
            {
                if (pawn.MoveType != MoveType_t.MOVETYPE_NONE)
                {
                    pawn.MoveType = MoveType_t.MOVETYPE_NONE;
                    Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
                }
            }
            catch { }

            try { pawn.TakesDamage = false; } catch { }

            try
            {
                if (pawn.AbsVelocity != null && pawn.AbsVelocity.LengthSqr() > 1.0f)
                {
                    var zeroVel = new Vector(0f, 0f, 0f);
                    CsBotManager.Telemetry.FreezeTimeC4AuditLogger.NotifyPawnTeleport(p.Slot, null, null, zeroVel, "CsBotManagerPlugin.ChatCommands.PauseZeroVel");
                    pawn.Teleport(null, null, zeroVel);
                }
            }
            catch { }

            if (p.IsBot && pawn.Bot != null)
            {
                try
                {
                    pawn.Bot.IsStopping = true;
                    pawn.Bot.WaitTimer.Duration = 1.0f;
                    pawn.Bot.WaitTimer.Timestamp = now + 1.0f;
                }
                catch { }
            }
        }
    }

    private void RestorePausedPawns()
    {
        foreach (var p in GetActivePlayers())
        {
            var pawn = p.PlayerPawn.Value;
            if (pawn == null || !pawn.IsValid) continue;

            if (_pausedPawnSnapshots.TryGetValue(p.Slot, out var snap))
            {
                try
                {
                    pawn.MoveType = snap.MoveType;
                    Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
                }
                catch { }
                try { pawn.TakesDamage = snap.TakesDamage; } catch { }
            }
            else
            {
                try
                {
                    if (pawn.MoveType == MoveType_t.MOVETYPE_NONE)
                    {
                        pawn.MoveType = MoveType_t.MOVETYPE_WALK;
                        Utilities.SetStateChanged(pawn, "CBaseEntity", "m_MoveType");
                    }
                }
                catch { }
                try { pawn.TakesDamage = true; } catch { }
            }

            if (p.IsBot && pawn.Bot != null)
            {
                try
                {
                    pawn.Bot.IsStopping = false;
                    pawn.Bot.WaitTimer.Duration = 0f;
                    pawn.Bot.WaitTimer.Timestamp = 0f;
                }
                catch { }
            }
        }
        _pausedPawnSnapshots.Clear();
    }

    [ConsoleCommand("css_spottest", "Executa teste A/B de spots (!spottest <profileVersion> <spotId> <attempts>)")]
    public void CommandSpotTest(CCSPlayerController? player, CommandInfo info)
    {
        string profileArg = info.ArgCount >= 2 ? info.GetArg(1) : "all";
        string spotIdArg = info.ArgCount >= 3 ? info.GetArg(2) : "all";
        int attempts = 3;
        if (info.ArgCount >= 4 && int.TryParse(info.GetArg(3), out int parsedAttempts) && parsedAttempts > 0)
        {
            attempts = parsedAttempts;
        }

        bool clearFile = profileArg.Equals("all", StringComparison.OrdinalIgnoreCase) && spotIdArg.Equals("all", StringComparison.OrdinalIgnoreCase);
        int count = _spotTestRunner?.EnqueueSpotTests(profileArg, spotIdArg, attempts, ModuleDirectory, clearFile) ?? 0;

        string msg = $"[SpotTest] Enfileiradas {count} tentativas (profile={profileArg}, spot={spotIdArg}, attempts={attempts}).";
        Server.PrintToConsole(msg);
        if (player != null && player.IsValid)
        {
            player.PrintToChat($" {ChatColors.Green}[SpotTest]{ChatColors.Default} {msg}");
        }
    }

    [ConsoleCommand("css_hud", "Liga ou desliga o HUD central na tela")]
    public void CommandToggleHud(CCSPlayerController? player, CommandInfo info)
    {
        if (info.ArgCount > 1)
        {
            string arg = info.GetArg(1).ToLowerInvariant();
            if (arg == "on" || arg == "1" || arg == "true" || arg == "ligar")
            {
                _isHudEnabled = true;
            }
            else if (arg == "off" || arg == "0" || arg == "false" || arg == "desligar")
            {
                _isHudEnabled = false;
                if (player != null && player.IsValid)
                {
                    player.PrintToCenterHtml("");
                }
            }
        }
        else
        {
            _isHudEnabled = !_isHudEnabled;
            if (!_isHudEnabled && player != null && player.IsValid)
            {
                player.PrintToCenterHtml("");
            }
        }

        string status = _isHudEnabled ? $"{ChatColors.Green}ATIVADO{ChatColors.Default}" : $"{ChatColors.Red}DESATIVADO{ChatColors.Default} (modo limpo para segunda tela)";
        if (player != null && player.IsValid)
        {
            player.PrintToChat($" {ChatColors.Green}[CsBot]{ChatColors.Default} HUD central na tela {status}.");
        }
    }

}
