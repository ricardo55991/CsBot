using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

using CsTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CsBotManager;

public class MidRoundAdapter
{
    public Func<int, CsTeam?>? PlayerTeamResolver { get; set; }
    public List<ActiveAdaptationRecord> ActiveAdaptations { get; } = new();

    public static float CalculateDistanceToBomb(float botX, float botY, float botZ, float bombX, float bombY, float bombZ)
    {
        float dx = botX - bombX;
        float dy = botY - bombY;
        float dz = botZ - bombZ;
        return MathF.Sqrt(dx * dx + dy * dy + dz * dz);
    }

    public static int GetWeaponValue(string weaponName)
    {
        return weaponName.ToLowerInvariant() switch
        {
            "weapon_awp" or "awp" => 4750,
            "weapon_ak47" or "ak47" or "ak" => 2700,
            "weapon_m4a1_silencer" or "weapon_m4a1" or "m4a1_silencer" or "m4a1" => 2900,
            "weapon_m4a4" or "m4a4" or "m4" => 3100,
            "weapon_deagle" or "deagle" => 700,
            "weapon_glock" or "glock" or "weapon_usp_silencer" or "usp" or "weapon_hkp2000" => 200,
            _ => 500
        };
    }

    public bool CanSaveOnRound(int roundNumber, bool isOvertime)
    {
        if (roundNumber == 12 || roundNumber == 24) return false;
        return true;
    }

    public static TeamSaveDecision EvaluateSaveDecision(
        CsTeam team,
        int aliveTeamCount,
        int aliveEnemyCount,
        bool bombPlanted,
        float bombTimeRemaining,
        MatchRoundContext roundContext,
        List<CCSPlayerController> teamBots,
        int? deterministicSeed = null)
    {
        if (roundContext.IsFinalRoundOfHalf || roundContext.IsFinalRoundOfRegulation)
        {
            return new TeamSaveDecision(
                team,
                false,
                aliveTeamCount,
                aliveEnemyCount,
                bombPlanted,
                bombTimeRemaining,
                Array.Empty<BotSaveDecision>(),
                "ROUND_FINAL_PROIBIDO_SALVAR");
        }

        bool shouldSave = aliveTeamCount == 1 && aliveEnemyCount >= 4;
        return new TeamSaveDecision(
            team,
            shouldSave,
            aliveTeamCount,
            aliveEnemyCount,
            bombPlanted,
            bombTimeRemaining,
            Array.Empty<BotSaveDecision>(),
            shouldSave ? "DESVANTAGEM_SEVERA" : "CONTINUAR_LUTA");
    }

    public string DeterminePlantedBombsite(float x, float y, float z)
    {
        if (_mapProfileManager != null)
        {
            var zoneA = _mapProfileManager.GetPlantZone("A");
            var zoneB = _mapProfileManager.GetPlantZone("B");
            if (zoneA != null && zoneB != null)
            {
                return zoneA.Distance2DSquared(x, y) <= zoneB.Distance2DSquared(x, y) ? "A" : "B";
            }
        }
        return y > 0f ? "B" : "A";
    }

    public void CloseAllActiveAdaptations(AdaptationDisposition disposition, TacticalPlan? plan = null)
    {
        foreach (var adp in ActiveAdaptations)
        {
            adp.IsClosed = true;
            adp.Disposition = disposition;
        }
        ActiveAdaptations.Clear();
    }

    public void HandlePlayerDeath(
        CCSPlayerController victim,
        CCSPlayerController? killer,
        TacticalPlan? plan,
        List<CCSPlayerController> allies,
        List<CCSPlayerController> enemies,
        string contactSector)
    {
        // Safe dispatch overload
    }

    public void HandlePlayerDeath(
        CCSPlayerController? victim,
        CCSPlayerController? killer,
        List<CCSPlayerController> victimTeamBots,
        CsTeam victimTeam,
        CsTeam killerTeam,
        string? contactSector)
    {
        // V4.2.5 compatibility overload
    }

    public void HandlePlayerDeath(
        CCSPlayerController? victim,
        CCSPlayerController? killer,
        List<CCSPlayerController> victimTeamBots,
        CsTeam victimTeam,
        CsTeam killerTeam,
        TacticalPlan? plan,
        string? contactSector = null)
    {
        if (victimTeam == CsTeam.None || killerTeam == CsTeam.None)
            return;
    }

    public ActiveAdaptationRecord StartTacticalAdaptation(
        TacticalPlan plan,
        TacticalAdaptationReason reason,
        List<int> affectedSlots,
        float duration,
        string description,
        CsTeam ownerTeam = CsTeam.None,
        string targetSite = "",
        int sourceEntrySlot = -1,
        string utilityEvidence = "")
    {
        CsTeam resolvedOwner = ownerTeam != CsTeam.None ? ownerTeam : plan.Team;
        if (resolvedOwner == CsTeam.None)
        {
            return null!;
        }

        if (PlayerTeamResolver != null && affectedSlots != null)
        {
            foreach (int slot in affectedSlots)
            {
                var slotTeam = PlayerTeamResolver(slot);
                if (slotTeam.HasValue && slotTeam.Value != resolvedOwner)
                {
                    return null!;
                }
            }
        }

        int prevRev = plan.TacticRevision;
        plan.TacticRevision++;
        var rec = new ActiveAdaptationRecord
        {
            AdaptationId = Guid.NewGuid().ToString("N")[..8],
            Reason = reason,
            Duration = duration,
            PreviousRevision = prevRev,
            FinalRevision = plan.TacticRevision,
            NewOrdersDescription = description,
            AffectedSlots = affectedSlots ?? new List<int>(),
            OwnerTeam = resolvedOwner,
            TargetSite = targetSite,
            InternalRoundId = 1,
            SourceEntrySlot = sourceEntrySlot,
            UtilityEvidence = utilityEvidence
        };
        ActiveAdaptations.Add(rec);
        return rec;
    }

    private readonly CsBotManagerPlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly RoleManager _roleManager;
    private readonly CtDefenseController _ctController;
    private readonly BotLocomotionDriver _locomotionDriver;
    private readonly Random _random = new();

    private CsTimer? _fakeTimer;

    public MidRoundAdapter(
        CsBotManagerPlugin plugin,
        MapProfileManager mapProfileManager,
        RoleManager roleManager,
        CtDefenseController ctController,
        BotLocomotionDriver locomotionDriver)
    {
        _plugin = plugin;
        _mapProfileManager = mapProfileManager;
        _roleManager = roleManager;
        _ctController = ctController;
        _locomotionDriver = locomotionDriver;
    }

    public void OnRoundStart(TacticalPlan plan, List<CCSPlayerController> trBots, CCSPlayerController? human)
    {
        _fakeTimer?.Kill();
        _fakeTimer = null;

        // Rematerializa ordens individuais dos 5 bots TR vivos (incluindo o carrier real após spawn)
        CCSPlayerController? bombCarrier = trBots.FirstOrDefault(b => HasC4(b));
        int carrierSlot = bombCarrier?.Slot ?? -1;
        TacticalOrderMaterializer.MaterializeTrOrders(plan, trBots, carrierSlot, _mapProfileManager, MatchTelemetryLogger.SafeTickCount);

        if (plan.TrTacticType == TrTacticType.SPLIT_FAKE)
        {
            if (string.IsNullOrEmpty(plan.FakeTargetSite)) plan.FakeTargetSite = "A";
            if (string.IsNullOrEmpty(plan.RealTargetSite)) plan.RealTargetSite = "B";
            Server.PrintToChatAll($" {ChatColors.Gold}[TR Tática]{ChatColors.Default} Plano definido: {ChatColors.Yellow}SPLIT FAKE (Simula {plan.FakeTargetSite} -> Executa {plan.RealTargetSite}){ChatColors.Default}!");
        }
    }

    public void OnRoundFreezeEnd(TacticalPlan plan, List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, CCSPlayerController? human)
    {
        // Re-sincroniza o portador real da C4 após o término do Freeze Time
        CCSPlayerController? bombCarrier = trBots.FirstOrDefault(b => HasC4(b));
        if (bombCarrier == null && human != null && HasC4(human))
        {
            bombCarrier = human;
        }
        int carrierSlot = bombCarrier?.Slot ?? -1;
        TacticalOrderMaterializer.MaterializeTrOrders(plan, trBots, carrierSlot, _mapProfileManager, MatchTelemetryLogger.SafeTickCount);

        if (plan.TrTacticType != TrTacticType.SPLIT_FAKE || trBots.Count < 2) return;

        string fakeSite = !string.IsNullOrEmpty(plan.FakeTargetSite) ? plan.FakeTargetSite : "A";
        string realSite = !string.IsNullOrEmpty(plan.RealTargetSite) ? plan.RealTargetSite : "B";
        string fakeArea = $"Bombsite {fakeSite}";
        string realArea = $"Bombsite {realSite}";

        // Separa Grupo Barulho (2 bots sem C4 — o portador da C4 NUNCA entra em noiseBots!)
        var noiseBots = trBots
            .Where(b => bombCarrier == null || b.Slot != bombCarrier.Slot)
            .Where(b => plan.TryGetOrderForBot(b.Slot, _roleManager.GetBotRole(b), out var ord) && ord.IsNoiseGroup)
            .ToList();

        if (noiseBots.Count == 0)
        {
            noiseBots = trBots
                .Where(b => bombCarrier == null || b.Slot != bombCarrier.Slot)
                .Take(2)
                .ToList();
        }

        foreach (var bot in noiseBots)
        {
            var role = _roleManager.GetBotRole(bot);
            if (plan.TryGetOrderForBot(bot.Slot, role, out var order))
            {
                order.IsNoiseGroup = true;
                order.HasBomb = false;
                order.TargetArea = fakeArea;
                order.Stance = EngagementStance.AGGRESSIVE_POKE;
            }
        }

        if (bombCarrier != null && bombCarrier.IsBot)
        {
            var carrierRole = _roleManager.GetBotRole(bombCarrier);
            if (plan.TryGetOrderForBot(bombCarrier.Slot, carrierRole, out var carrierOrd))
            {
                carrierOrd.IsNoiseGroup = false;
                carrierOrd.HasBomb = true;
                carrierOrd.TargetArea = realArea;
            }
        }

        Server.PrintToChatAll($" {ChatColors.Yellow}[TR Fake Group]{ChatColors.Default} Grupo Barulho ({string.Join(", ", noiseBots.Select(b => b.PlayerName))}) avançando para simular entrada no Bomb {fakeSite}!");

        // 6.0s após saída do spawn: Grupo Barulho faz barulho no site falso e em seguida recua (F-006: AddRoundTimer)
        _fakeTimer = _plugin.AddRoundTimer(6.0f, () =>
        {
            foreach (var bot in noiseBots)
            {
                if (!bot.IsValid || !bot.PawnIsAlive) continue;
                _locomotionDriver.ThrowUtility(bot, 45); // 45 = Smoke
            }

            // C-02B: Correção do bug de friendly-fire lógico. Passa ctBots para o CtDefenseController!
            _ctController.ReportBombPressure(fakeArea, plan, ctBots);
            Server.PrintToChatAll($" {ChatColors.Gold}[TR Fake]{ChatColors.Default} Utilitárias caíram no {fakeSite}! Barulho concluído. Grupo de barulho recuando com vida!");

            // 4.0s depois do fake: Grupo Silencioso com C4 explode no Bomb real (F-006: AddRoundTimer)
            _plugin.AddRoundTimer(4.0f, () =>
            {
                Server.PrintToChatAll($" {ChatColors.Green}[TR Fake]{ChatColors.Default} ⚡ {ChatColors.Gold}HORA DO VERDADEIRO EXECUTE NO BOMB {realSite}!{ChatColors.Default} Entrada coordenada!");

                foreach (var bot in trBots.Where(b => !noiseBots.Contains(b)))
                {
                    ApplyAction(bot, MidRoundAction.RUSH_TRADE, realArea);
                }
            });
        });
    }

    public void ApplyAction(CCSPlayerController bot, MidRoundAction action, string? targetArea = null)
    {
        if (!bot.IsValid || !bot.PawnIsAlive || bot.PlayerPawn.Value == null || bot.PlayerPawn.Value.AbsOrigin == null) return;
        var origin = bot.PlayerPawn.Value.AbsOrigin;

        switch (action)
        {
            case MidRoundAction.HIDE_COVER:
                _locomotionDriver.HoldPosition(bot, 4.0f, true);
                Server.PrintToChatAll($" {ChatColors.Yellow}[Micro Ação]{ChatColors.Default} {bot.PlayerName} adotou cobertura furtiva ({ChatColors.Gold}HIDE_COVER{ChatColors.Default}).");
                break;

            case MidRoundAction.JIGGLE_PEEK:
                _locomotionDriver.NavigateToPosition(bot, origin.X, origin.Y, origin.Z, stance: EngagementStance.JIGGLE_INFO);
                break;

            case MidRoundAction.ROTATE_SILENT:
                string targetSector = (targetArea != null && targetArea.Contains("A")) ? "Bombsite A" : "Bombsite B";
                var rotateSpot = _mapProfileManager.GetSpotsForSector(targetSector, bot.Team == CsTeam.CounterTerrorist ? "CT" : "TR").FirstOrDefault();
                if (rotateSpot != null)
                {
                    _locomotionDriver.NavigateToSpot(bot, rotateSpot, hurry: false, EngagementStance.AGGRESSIVE_POKE);
                }
                Server.PrintToChatAll($" {ChatColors.LightBlue}[Micro Ação]{ChatColors.Default} {bot.PlayerName} rotacionando em modo silencioso ({ChatColors.Green}ROTATE_SILENT{ChatColors.Default}) para {targetArea ?? "bomb alternativo"}!");
                break;

            case MidRoundAction.WATCH_FLANK:
                _locomotionDriver.HoldPosition(bot, 5.0f, false);
                Server.PrintToChatAll($" {ChatColors.Gold}[Micro Ação]{ChatColors.Default} {bot.PlayerName} assumiu a marcação de costas ({ChatColors.Yellow}WATCH_FLANK{ChatColors.Default})!");
                break;

            case MidRoundAction.RUSH_TRADE:
                string execSector = (targetArea != null && targetArea.Contains("A")) ? "Bombsite A" : "Bombsite B";
                var execSpot = _mapProfileManager.GetSpotsForSector(execSector, "TR").FirstOrDefault();
                if (execSpot != null)
                {
                    _locomotionDriver.NavigateToSpot(bot, execSpot, hurry: true, EngagementStance.AGGRESSIVE_POKE);
                }
                break;
        }
    }

    public void HandlePlayerDeath(EventPlayerDeath @event, TacticalPlan plan, List<CCSPlayerController> teamBots)
    {
        var victim = @event.Userid;
        var killer = @event.Attacker;

        // Só ordena rotação silenciosa se EntryFragger morreu E não há aliado próximo (< 700u) para tentar trade kill
        if (victim != null && victim.IsValid && victim.IsBot && _roleManager.GetBotRole(victim) == BotRole.EntryFragger)
        {
            var victimOrigin = victim.PlayerPawn.Value?.AbsOrigin;
            bool hasTradeTeammateNearby = victimOrigin != null && teamBots.Any(b =>
                b != null && b.IsValid && b.PawnIsAlive && b.Slot != victim.Slot &&
                b.PlayerPawn.Value?.AbsOrigin != null &&
                (b.PlayerPawn.Value.AbsOrigin - victimOrigin).Length() <= 700.0f);

            if (!hasTradeTeammateNearby)
            {
                var speaker = teamBots.FirstOrDefault(b => b.PawnIsAlive && b.Slot != victim.Slot)?.PlayerName ?? "IGL";
                UtilityAndClockCoordinator.PrintTeamChat(victim.Team, speaker, "Entry Fragger caiu sem cobertura! Rotação no SHIFT pro outro bomb!");
                foreach (var bot in teamBots.Where(b => b.PawnIsAlive && b.Slot != victim.Slot))
                {
                    ApplyAction(bot, MidRoundAction.ROTATE_SILENT, "Bomb Alternativo");
                }
            }
        }

        // Senso de Sobrevivência pós-kill do Bot (Reposiciona SEM virar as costas e SEM puxar granada no meio de duelo)
        if (killer != null && killer.IsValid && killer.IsBot && killer.PawnIsAlive && killer.PlayerPawn.Value != null)
        {
            var pawn = killer.PlayerPawn.Value;
            var origin = pawn.AbsOrigin;
            var victimOrigin = victim?.PlayerPawn.Value?.AbsOrigin;
            bool enemyStillVisible = pawn.Bot?.IsEnemyVisible ?? false;

            if (!enemyStillVisible && origin != null && pawn.EyeAngles != null)
            {
                bool anotherEnemyNear = Utilities.GetPlayers().Any(e =>
                    e != null && e.IsValid && e.PawnIsAlive && e.Team != killer.Team &&
                    e.Slot != (victim?.Slot ?? -1) &&
                    e.PlayerPawn.Value?.AbsOrigin != null &&
                    (e.PlayerPawn.Value.AbsOrigin - origin).Length() <= 750.0f);

                if (!anotherEnemyNear)
                {
                    float yawRad = (float)(pawn.EyeAngles.Y * Math.PI / 180.0);
                    float backX = origin.X - (float)Math.Cos(yawRad) * 120.0f;
                    float backY = origin.Y - (float)Math.Sin(yawRad) * 120.0f;
                    float? lookX = victimOrigin?.X ?? (origin.X + (float)Math.Cos(yawRad) * 400.0f);
                    float? lookY = victimOrigin?.Y ?? (origin.Y + (float)Math.Sin(yawRad) * 400.0f);
                    float? lookZ = (victimOrigin?.Z ?? origin.Z) + 56.0f;

                    _locomotionDriver.NavigateToPosition(
                        killer,
                        backX,
                        backY,
                        origin.Z,
                        lookX: lookX,
                        lookY: lookY,
                        lookZ: lookZ,
                        hurry: false,
                        stance: EngagementStance.AGGRESSIVE_POKE);
                    Server.PrintToConsole($"[MidRoundAdapter] {killer.PlayerName} reposicionou 120u mantendo mira no angulo apos abate.");
                }
            }
        }
    }

    public void HandleBombPlanted(EventBombPlanted @event, TacticalPlan plan, List<CCSPlayerController> ctBots, List<CCSPlayerController> trBots)
    {
        string site = @event.Site == 0 ? "A" : "B";
        _ctController.ReportBombConfirmed(site, plan, ctBots);

        var aliveCts = ctBots.Where(b => b.PawnIsAlive).ToList();
        var aliveTrs = trBots.Where(b => b.PawnIsAlive).ToList();
        var ctSpeaker = aliveCts.FirstOrDefault()?.PlayerName ?? "CT IGL";

        // Decisão orgânica de Retake CT vs. Save com 6% de heroísmo
        bool isCtSevereDisadvantage = aliveCts.Count <= 2 && aliveTrs.Count >= 3;

        if (isCtSevereDisadvantage)
        {
            int roll = _random.Next(100);
            var ctSpeakerBot = aliveCts.FirstOrDefault();
            if (roll < 6)
            {
                // 6%: Tentativa heroica de retake no clutch
                plan.IsHeroicAttempt = true;
                plan.IsTacticalSaveActive = false;
                _locomotionDriver.NotifySaveState(false);
                UtilityAndClockCoordinator.PrintTeamChatAndRadio(ctSpeakerBot, CsTeam.CounterTerrorist, ctSpeaker, $"Bomba plantada no {site}! Tamo em {aliveCts.Count}x{aliveTrs.Count}, mas vamo tentar o retake heroico no clutch!", "go");
            }
            else
            {
                // 94%: Save inteligente de CT
                plan.IsTacticalSaveActive = true;
                _locomotionDriver.NotifySaveState(true);
                UtilityAndClockCoordinator.PrintTeamChatAndRadio(ctSpeakerBot, CsTeam.CounterTerrorist, ctSpeaker, $"Bomba plantada no {site} e tamo em {aliveCts.Count}x{aliveTrs.Count}... Impossível retake! SALVA AS ARMAS E KITS! (SAVE)", "fallback");

                foreach (var bot in aliveCts)
                {
                    ApplyAction(bot, MidRoundAction.HIDE_COVER, "Base CT (Save)");
                }
            }
        }
        else
        {
            plan.IsTacticalSaveActive = false;
            _locomotionDriver.NotifySaveState(false);
            UtilityAndClockCoordinator.PrintTeamChatAndRadio(aliveCts.FirstOrDefault(), CsTeam.CounterTerrorist, ctSpeaker, $"Bomba plantada no {site}! Retake coordenado com kits e utilitárias!", "needbackup");
        }

        // Marcação de costas após o plant
        var flankBot = trBots.FirstOrDefault(b => b.PawnIsAlive);
        if (flankBot != null)
        {
            ApplyAction(flankBot, MidRoundAction.WATCH_FLANK, null);
        }
    }

    // =========================================================================
    // INTELIGÊNCIA CONTRA FAKE DEFUSE NO PÓS-PLANT (PARTE A - ITEM 4)
    // =========================================================================
    public void HandleBombBeginDefuse(EventBombBegindefuse @event, TacticalPlan plan, List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots)
    {
        var aliveTrs = trBots.Where(b => b.IsValid && b.PawnIsAlive && b.PlayerPawn.Value?.AbsOrigin != null).ToList();
        if (aliveTrs.Count == 0) return;

        var defuser = @event.Userid;
        bool hasKit = @event.Haskit;

        // Delay humano calculado: 70% chance de esperar 1.8s a 2.4s (anti-fake); 30% checagem rápida após 1.1s se sem kit
        float delay = (_random.Next(100) < 70)
            ? (1.8f + (float)_random.NextDouble() * 0.6f)
            : (1.1f + (float)_random.NextDouble() * 0.3f);

        Vector? defuserPos = defuser?.PlayerPawn.Value?.AbsOrigin;

        // Encontra o bot Terrorista vivo mais próximo da C4/defuser
        var checkerBot = (defuserPos != null)
            ? aliveTrs.OrderBy(b => (b.PlayerPawn.Value!.AbsOrigin! - defuserPos).Length()).First()
            : aliveTrs.First();

        // Demais defensores TR mantêm postura firme e ângulo travado
        foreach (var bot in aliveTrs.Where(b => b.Slot != checkerBot.Slot))
        {
            _locomotionDriver.HoldPosition(bot, 4.0f, false);
        }

        UtilityAndClockCoordinator.PrintTeamChatAndRadio(
            checkerBot,
            CsTeam.Terrorist,
            checkerBot.PlayerName,
            "CT tocou na defuse! Segura o pixel que pode ser fake... vou espiar no tempo!",
            "holdpos");

        _plugin.AddRoundTimer(delay, () =>
        {
            if (checkerBot.IsValid && checkerBot.PawnIsAlive)
            {
                ApplyAction(checkerBot, MidRoundAction.JIGGLE_PEEK, null);
            }
        });
    }

    public void TriggerSilentRotate(string targetSite, List<CCSPlayerController> teamBots)
    {
        Server.PrintToChatAll($" {ChatColors.Yellow}[Voz Tática]{ChatColors.Default} Ordem de rotação silenciosa recebida! Todo o time no {ChatColors.Gold}SHIFT para o Bomb {targetSite.ToUpper()}{ChatColors.Default}!");
        foreach (var bot in teamBots.Where(b => b.PawnIsAlive))
        {
            ApplyAction(bot, MidRoundAction.ROTATE_SILENT, $"Bomb {targetSite.ToUpper()}");
        }
    }

    private bool HasC4(CCSPlayerController player)
    {
        if (player.PlayerPawn.Value == null || player.PlayerPawn.Value.WeaponServices == null) return false;
        var weapons = player.PlayerPawn.Value.WeaponServices.MyWeapons;
        if (weapons == null) return false;

        foreach (var w in weapons)
        {
            if (w.Value != null && w.Value.DesignerName.Contains("c4", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }
}
