using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;

using CsTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CsBotManager;

public enum CornerEngagementIntent
{
    Probe = 0,
    Commit = 1,
    Fallback = 2,
    Reassess = 3
}

/// <summary>
/// V03: Controlador leve de abertura de quinas por (slot, vida) sem jitter aleatório.
/// Evita repetir a mesma exposição após dano sem suporte, a menos que exista nova informação,
/// parceiro pronto, utilitária efetiva ou urgência de relógio.
/// </summary>
public sealed class CornerEngagementTracker
{
    private readonly object _gate = new();
    private readonly Dictionary<int, (string CornerSector, float LastDamageAt, bool HadNewInfoOrUtil, CornerEngagementIntent State)> _stateBySlot = new();

    public void ResetForRound()
    {
        lock (_gate) _stateBySlot.Clear();
    }

    public void NotifyDamageAtCorner(int slot, string cornerSector, float now)
    {
        lock (_gate) _stateBySlot[slot] = (cornerSector, now, false, CornerEngagementIntent.Fallback);
    }

    public void NotifyNewInfoOrUtility(int slot, string cornerSector)
    {
        lock (_gate)
        {
            if (_stateBySlot.TryGetValue(slot, out var cur) &&
                string.Equals(cur.CornerSector, cornerSector, StringComparison.OrdinalIgnoreCase))
            {
                _stateBySlot[slot] = (cur.CornerSector, cur.LastDamageAt, true, CornerEngagementIntent.Reassess);
            }
        }
    }

    public CornerEngagementIntent EvaluateNextIntent(
        int slot,
        string cornerSector,
        bool partnerReady,
        bool isolatedDuel,
        bool effectiveUtilityActive,
        float roundTimeRemaining,
        float now)
    {
        bool clockForcesEntry = roundTimeRemaining <= 25.0f;
        lock (_gate)
        {
            if (_stateBySlot.TryGetValue(slot, out var prev) &&
                string.Equals(prev.CornerSector, cornerSector, StringComparison.OrdinalIgnoreCase) &&
                (now - prev.LastDamageAt) <= 10.0f &&
                !prev.HadNewInfoOrUtil &&
                !partnerReady &&
                !effectiveUtilityActive &&
                !clockForcesEntry)
            {
                return CornerEngagementIntent.Fallback;
            }

            var next = (partnerReady || isolatedDuel || clockForcesEntry || effectiveUtilityActive)
                ? CornerEngagementIntent.Commit
                : CornerEngagementIntent.Probe;
            _stateBySlot[slot] = (cornerSector, prev.LastDamageAt, prev.HadNewInfoOrUtil, next);
            return next;
        }
    }
}

public class MidRoundAdapter
{
    public CornerEngagementTracker CornerTracker { get; } = new();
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
        CornerTracker.ResetForRound();

        // Rematerializa ordens individuais dos 5 bots TR vivos (incluindo o carrier real após spawn)
        CCSPlayerController? bombCarrier = trBots.FirstOrDefault(b => HasC4(b));
        int carrierSlot = bombCarrier?.Slot ?? -1;
        TacticalOrderMaterializer.MaterializeTrOrders(plan, trBots, carrierSlot, _mapProfileManager, MatchTelemetryLogger.SafeTickCount);

        if (plan.TrTacticType == TrTacticType.SPLIT_FAKE)
        {
            if (string.IsNullOrEmpty(plan.FakeTargetSite)) plan.FakeTargetSite = "A";
            if (string.IsNullOrEmpty(plan.RealTargetSite)) plan.RealTargetSite = "B";
            UtilityAndClockCoordinator.PrintTeamChat(CsTeam.Terrorist, "TR Tática", $"Plano definido: SPLIT FAKE (Simula {plan.FakeTargetSite} -> Executa {plan.RealTargetSite})!");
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

        UtilityAndClockCoordinator.PrintTeamChat(CsTeam.Terrorist, "TR Fake Group", $"Grupo Barulho ({string.Join(", ", noiseBots.Select(b => b.PlayerName))}) avançando para simular entrada no Bomb {fakeSite}!");

        // 6.0s após saída do spawn: Grupo Barulho faz barulho no site falso e em seguida recua (F-006: AddRoundTimer)
        _fakeTimer = _plugin.AddRoundTimer(6.0f, () =>
        {
            // Frente 1: seleciona no máximo 1 bot viável com smoke real e alvo geométrico do site falso (sem loop cego).
            var fakeCp = _mapProfileManager.FindChokepointByNameOrSynonym(fakeSite.Equals("B", StringComparison.OrdinalIgnoreCase) ? "mercado" : "caverna");
            var fakeSmoker = noiseBots.FirstOrDefault(b =>
                b != null && b.IsValid && b.PawnIsAlive &&
                !_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot) &&
                !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _) &&
                BotLocomotionDriver.HasUtilityDefIndexInInventory(b, 45));
            if (fakeSmoker != null && fakeCp != null)
            {
                _locomotionDriver.ThrowUtility(fakeSmoker, 45, fakeCp.X, fakeCp.Y, fakeCp.Z);
            }

            // CT-D3: Removido vazamento cross-team (_ctController.ReportBombPressure direto pelo timer TR de fake).
            // Os CTs reagem apenas quando percebem legitimamente smoke/passos/tiros pelos eventos reais do jogo.
            if (fakeSmoker != null)
            {
                UtilityAndClockCoordinator.PrintTeamChat(CsTeam.Terrorist, "TR Fake", $"Barulho no {fakeSite} iniciado! Grupo de barulho se preparando para recuar com vida!");
            }

            // 4.0s depois do fake: Grupo Silencioso com C4 explode no Bomb real (F-006: AddRoundTimer)
            _plugin.AddRoundTimer(4.0f, () =>
            {
                UtilityAndClockCoordinator.PrintTeamChat(CsTeam.Terrorist, "TR Fake", $"HORA DO VERDADEIRO EXECUTE NO BOMB {realSite}! Entrada coordenada!");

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
                UtilityAndClockCoordinator.PrintTeamChat(bot.Team, bot.PlayerName, "Adotou cobertura furtiva (HIDE_COVER).");
                break;

            case MidRoundAction.JIGGLE_PEEK:
                _locomotionDriver.NavigateToPosition(bot, origin.X, origin.Y, origin.Z, stance: EngagementStance.JIGGLE_INFO);
                break;

            case MidRoundAction.ROTATE_SILENT:
                var rotSiteRes = CsBotManager.Tactics.MapSiteResolver.Resolve(targetArea, _mapProfileManager).Site;
                string targetSector = rotSiteRes == CsBotManager.Domain.ResolvedSite.A ? "Bombsite A"
                    : rotSiteRes == CsBotManager.Domain.ResolvedSite.B ? "Bombsite B"
                    : "Middle";
                var rotateSpot = _mapProfileManager.GetSpotsForSector(targetSector, bot.Team == CsTeam.CounterTerrorist ? "CT" : "TR").FirstOrDefault();
                if (rotateSpot != null)
                {
                    _locomotionDriver.NavigateToSpot(bot, rotateSpot, hurry: false, EngagementStance.AGGRESSIVE_POKE);
                }
                UtilityAndClockCoordinator.PrintTeamChat(bot.Team, bot.PlayerName, $"Rotacionando em modo silencioso (ROTATE_SILENT) para {targetArea ?? "bomb alternativo"}!");
                break;

            case MidRoundAction.WATCH_FLANK:
                _locomotionDriver.HoldPosition(bot, 5.0f, false);
                UtilityAndClockCoordinator.PrintTeamChat(bot.Team, bot.PlayerName, "Assumiu a marcação de costas (WATCH_FLANK)!");
                break;

            case MidRoundAction.RUSH_TRADE:
                var execSiteRes = CsBotManager.Tactics.MapSiteResolver.Resolve(targetArea, _mapProfileManager).Site;
                string execSector = execSiteRes == CsBotManager.Domain.ResolvedSite.A ? "Bombsite A"
                    : execSiteRes == CsBotManager.Domain.ResolvedSite.B ? "Bombsite B"
                    : "Middle";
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

        // Item 07: Senso de sobrevivência pós-kill SEM varredura onisciente de 750u e SEM andar às cegas 120u para trás.
        // Só recua para cobertura conhecida no mapa quando não há inimigo visualmente confirmado nem contato ativo no PerceptionService.
        if (killer != null && killer.IsValid && killer.IsBot && killer.PawnIsAlive && killer.PlayerPawn.Value != null)
        {
            var pawn = killer.PlayerPawn.Value;
            var origin = pawn.AbsOrigin;
            var victimOrigin = victim?.PlayerPawn.Value?.AbsOrigin;
            bool enemyStillVisible = pawn.Bot?.IsEnemyVisible ?? false;

            if (!enemyStillVisible && origin != null && pawn.EyeAngles != null)
            {
                float nowTime = Server.CurrentTime;
                bool hasKnownRecentThreat =
                    _locomotionDriver.PerceptionService.GetMostRecentVisualContactByObserver(killer.Slot, 2.0f, nowTime) != null ||
                    _locomotionDriver.PerceptionService.GetFreshHostileAudioCues(killer.Slot, killer.Team, nowTime).Count > 0;

                if (!hasKnownRecentThreat)
                {
                    // Usa fallback spot de cobertura do próprio mapa ao invés de andar às cegas para trás do yaw
                    var coverSpot = _mapProfileManager.GetSpotsForSector(
                            CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(origin.X, origin.Y, origin.Z).SectorName,
                            killer.Team == CsTeam.CounterTerrorist ? "CT" : "TR")
                        .FirstOrDefault(s => !string.IsNullOrEmpty(s.FallbackSpotId));
                    var fallbackSpot = coverSpot != null ? _mapProfileManager.GetSpotById(coverSpot.FallbackSpotId!) : null;
                    if (fallbackSpot != null &&
                        !(killer.Team == CsTeam.CounterTerrorist && fallbackSpot.Id.Contains("spawn", StringComparison.OrdinalIgnoreCase)))
                    {
                        float yawRad = (float)(pawn.EyeAngles.Y * Math.PI / 180.0);
                        float? lookX = victimOrigin?.X ?? (origin.X + (float)Math.Cos(yawRad) * 400.0f);
                        float? lookY = victimOrigin?.Y ?? (origin.Y + (float)Math.Sin(yawRad) * 400.0f);
                        float? lookZ = (victimOrigin?.Z ?? origin.Z) + CsBotManager.Combat.ContextualPreAimPlanner.DefaultStandingHeadOffset;

                        _locomotionDriver.NavigateToPosition(
                            killer,
                            fallbackSpot.X,
                            fallbackSpot.Y,
                            fallbackSpot.Z,
                            lookX: lookX,
                            lookY: lookY,
                            lookZ: lookZ,
                            hurry: false,
                            stance: EngagementStance.AGGRESSIVE_POKE);
                    }
                }
            }
        }
    }

    /// <summary>
    /// Decide se o CT deve fazer Save pós-plant em desvantagem numérica severa (1x3+ ou 2x4+).
    /// Em 2x3 e 3x4, mantém tentativa de retake coordenado.
    /// </summary>
    public static bool ShouldCtSavePostPlant(int aliveCts, int aliveTrs)
    {
        return (aliveCts <= 1 && aliveTrs >= 3) || (aliveCts <= 2 && aliveTrs >= 4);
    }

    public void HandleBombPlanted(EventBombPlanted @event, TacticalPlan plan, List<CCSPlayerController> ctBots, List<CCSPlayerController> trBots)
    {
        string site = @event.Site == 0 ? "A" : "B";
        _ctController.ReportBombConfirmed(site, plan, ctBots);

        var aliveCts = ctBots.Where(b => b.PawnIsAlive).ToList();
        var aliveTrs = trBots.Where(b => b.PawnIsAlive).ToList();
        var ctSpeaker = aliveCts.FirstOrDefault()?.PlayerName ?? "CT IGL";

        // Decisão orgânica de Retake CT vs. Save com 6% de heroísmo (2x3 e 3x4 tentam retake; 1x3+ e 2x4+ fazem save)
        bool isCtSevereDisadvantage = ShouldCtSavePostPlant(aliveCts.Count, aliveTrs.Count);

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
        Vector? defuserPos = defuser?.PlayerPawn.Value?.AbsOrigin;

        // T03: Remove vazamento global — exige alcance auditivo legítimo (<= 950u) por algum TR vivo
        // e NÃO lê @event.Haskit como certeza conhecida pelo TR!
        const float maxAudibleDefuseDist = 950.0f;
        CCSPlayerController? checkerBot = null;
        if (defuserPos != null)
        {
            checkerBot = aliveTrs
                .Select(b => (Bot: b, Dist: (b.PlayerPawn.Value!.AbsOrigin! - defuserPos).Length()))
                .Where(x => x.Dist <= maxAudibleDefuseDist)
                .OrderBy(x => x.Dist)
                .Select(x => x.Bot)
                .FirstOrDefault();
        }
        if (checkerBot == null)
        {
            // Defuse inaudível: não reage com conhecimento onisciente!
            return;
        }

        // Delay humano calculado: 70% espera 1.8s–2.4s (anti-fake); 30% checagem rápida 1.1s–1.4s
        float delay = (_random.Next(100) < 70)
            ? (1.8f + (float)_random.NextDouble() * 0.6f)
            : (1.1f + (float)_random.NextDouble() * 0.3f);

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
        var team = teamBots.FirstOrDefault()?.Team ?? CsTeam.Terrorist;
        UtilityAndClockCoordinator.PrintTeamChat(team, "Voz Tática", $"Ordem de rotação silenciosa recebida! Todo o time no SHIFT para o Bomb {targetSite.ToUpper()}!");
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
