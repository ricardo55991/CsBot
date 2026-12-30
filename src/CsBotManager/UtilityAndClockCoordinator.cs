using System.IO;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Utility;

namespace CsBotManager;

public class UtilityAndClockCoordinator
{
    private readonly BasePlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly RoleManager _roleManager;
    public BotLocomotionDriver? LocomotionDriver { get; set; }

    private readonly Dictionary<string, ChokepointBlockState> _activeBlocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly Random _random = new();
    private float _lastReactiveMolotovTime = -100.0f;
    private float _bombPlantedAt = -100.0f;
    private Vector? _plantedBombPos;
    private string _plantedSiteCode = "";
    private float _lastLegitDefuseHeardAt = -100.0f;
    private int _defuseListenerSlot = -1;
    private float _lastPostPlantMolotovEvalAt = -100.0f;
    private float _lastPostPlantMolotovThrowAt = -100.0f;
    private int _currentRoundId;
    private readonly object _postPlantGate = new();
    private readonly List<TrPostPlantMolotovDecisionRecord> _postPlantMolotovDecisions = new();
    private bool _hasAnnouncedDesperation = false;
    private bool _hasAnnouncedLateSilence = false;
    private bool _hasAnnouncedSave = false;

    public sealed record TrPostPlantMolotovDecisionRecord(
        float ServerTime,
        int Tick,
        int RoundId,
        int Slot,
        string BotName,
        string Site,
        float BombTimeRemaining,
        bool LegitDefuseThreatHeard,
        bool EnemyPressureInSector,
        bool SafePostPlantPosition,
        float Score,
        bool ShouldThrow,
        string SchedulerReason,
        string Outcome,
        float? DistanceToBomb2D);

    public IReadOnlyList<TrPostPlantMolotovDecisionRecord> GetPostPlantMolotovDecisions()
    {
        lock (_postPlantGate) return _postPlantMolotovDecisions.ToList();
    }

    public void SetCurrentRoundId(int roundId) => _currentRoundId = roundId;

    public void NotifyBombPlanted(float now, Vector? bombPos, string siteCode)
    {
        _bombPlantedAt = now;
        _plantedBombPos = bombPos;
        _plantedSiteCode = siteCode;
        _lastLegitDefuseHeardAt = -100.0f;
        _defuseListenerSlot = -1;
        _lastPostPlantMolotovEvalAt = -100.0f;
        _lastPostPlantMolotovThrowAt = -100.0f;
    }

    public bool NotifyLegitimateDefuseAudioHeard(Vector? bombPos, List<CCSPlayerController> trBots, float now, float audibleRangeUnits = 950.0f)
    {
        var refPos = bombPos ?? _plantedBombPos;
        if (refPos == null) return false;
        CCSPlayerController? listener = null;
        float bestDist = float.MaxValue;
        foreach (var b in trBots)
        {
            var o = b?.PlayerPawn.Value?.AbsOrigin;
            if (b == null || !b.IsValid || !b.PawnIsAlive || o == null) continue;
            float d = (o - refPos).Length();
            if (d <= audibleRangeUnits && d < bestDist)
            {
                bestDist = d;
                listener = b;
            }
        }
        if (listener == null) return false;
        _lastLegitDefuseHeardAt = now;
        _defuseListenerSlot = listener.Slot;
        return true;
    }

    /// <summary>
    /// Bloco 5: Integra UtilityPlayScheduler.EvaluatePlayValue (pós-plant TR) ao pipeline real de produção.
    /// Usa exclusivamente informações legítimas: C4 plantada pelos TRs, áudio legítimo de defuse, pressão percebida e segurança local.
    /// </summary>
    public TrPostPlantMolotovDecisionRecord? EvaluateTrPostPlantMolotov(
        List<CCSPlayerController> trBots,
        float now,
        bool forceDefuseThreatCheck = false)
    {
        if (_bombPlantedAt < 0f || _plantedBombPos == null) return null;
        if (!forceDefuseThreatCheck && (now - _lastPostPlantMolotovEvalAt) < 1.5f) return null;
        _lastPostPlantMolotovEvalAt = now;

        var driver = LocomotionDriver;
        if (driver == null) return null;

        float bombRem = Math.Max(0f, 40.0f - (now - _bombPlantedAt));
        bool legitDefuseThreat = _lastLegitDefuseHeardAt > 0f && (now - _lastLegitDefuseHeardAt) <= 4.5f;
        var cp = _mapProfileManager.FindChokepointAt(_plantedBombPos.X, _plantedBombPos.Y, _plantedBombPos.Z);
        string sectorId = cp?.Id ?? (_plantedSiteCode == "B" ? "b_default_plant" : "a_default_plant");
        string site = !string.IsNullOrWhiteSpace(_plantedSiteCode) ? _plantedSiteCode : (cp?.AssociatedBomb ?? "A");

        var aliveTrs = trBots.Where(b => b != null && b.IsValid && b.PawnIsAlive && b.PlayerPawn.Value?.AbsOrigin != null).ToList();
        var origins = new Dictionary<int, CsBotManager.Perception.GroundOrigin>();
        foreach (var b in aliveTrs)
        {
            var o = b.PlayerPawn.Value!.AbsOrigin!;
            origins[b.Slot] = new CsBotManager.Perception.GroundOrigin(o.X, o.Y, o.Z);
        }

        var audioAssessment = driver.PerceptionService.EvaluateSectorAudioPressure(
            CsTeam.Terrorist, sectorId, site, origins, now, hasOtherSitePressureRecent: false);
        bool enemyPressure = audioAssessment.PressureLevel >= AudioPressureLevel.SustainedActivity;
        var activeEffects = driver.UtilityLifecycle.GetActiveEffects(now);

        int trMolotovDef = UtilityLineupTaskCoordinator.ResolveDefIndex("molotov", CsTeam.Terrorist);
        var molotovHolders = aliveTrs
            .Where(b => BotLocomotionDriver.HasUtilityDefIndexInInventory(b, trMolotovDef))
            .OrderBy(b => (b.PlayerPawn.Value!.AbsOrigin! - _plantedBombPos).Length())
            .ToList();

        TrPostPlantMolotovDecisionRecord? lastRec = null;
        foreach (var bot in molotovHolders)
        {
            var pos = bot.PlayerPawn.Value!.AbsOrigin!;
            float dx = _plantedBombPos.X - pos.X;
            float dy = _plantedBombPos.Y - pos.Y;
            float dist2D = MathF.Sqrt(dx * dx + dy * dy);
            bool enemyVisible = bot.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
            bool hasCoveringAlly = aliveTrs.Any(other =>
                other.Slot != bot.Slot &&
                (other.PlayerPawn.Value!.AbsOrigin! - pos).Length() <= TacticalUtilityTuningConfig.Default.CoveringAllyMaxDistanceUnits);
            bool safePostPlantPos = !enemyVisible || hasCoveringAlly;

            var playDecision = UtilityPlayScheduler.EvaluatePlayValue(
                "molotov", sectorId, CsTeam.Terrorist,
                isAttackExecutePhase: false,
                hasConfirmedEnemyPressureInSector: enemyPressure,
                roundTimeRemaining: driver.RoundTimeRemaining,
                activeEffects,
                now,
                isBombPlanted: true,
                isDefuseThreatConfirmed: legitDefuseThreat,
                bombTimeRemaining: bombRem,
                isThrowerInSafePostPlantPosition: safePostPlantPos);

            float estTimeToFireSec = EstimatePostPlantMolotovTimeToFireSeconds(dist2D);
            const float minAssumedDefuseWindowSec = 5.0f; // assume possibilidade conservadora de kit

            string outcome;
            if (!playDecision.ShouldThrow)
            {
                outcome = "PRESERVED";
            }
            else if (enemyVisible && !hasCoveringAlly)
            {
                outcome = "BLOCKED_CLOSE_CONTACT_NO_COVER";
            }
            else if (legitDefuseThreat && estTimeToFireSec >= (minAssumedDefuseWindowSec - 0.5f))
            {
                outcome = $"OUTCOME_TOO_LATE_CONTEST_FIREARM(ttf={estTimeToFireSec:F2}s)";
            }
            else if ((now - _lastPostPlantMolotovThrowAt) < 7.5f)
            {
                outcome = "COOLDOWN_ACTIVE";
            }
            else if (driver.UtilityTaskCoordinator.IsSlotActive(bot.Slot) ||
                     driver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(bot.Slot, out _))
            {
                outcome = "BLOCKED_SLOT_BUSY_OR_LOCKED";
            }
            else if (dist2D > 950.0f || dist2D < 140.0f)
            {
                outcome = $"HONEST_FALLBACK_NO_VALID_RANGE(dist2D={dist2D:F0}u)";
            }
            else
            {
                bool enq = driver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    bot.Slot, trMolotovDef,
                    _plantedBombPos.X, _plantedBombPos.Y, _plantedBombPos.Z,
                    "TrPostPlantMolotovDeny", out _, out var rejCat, out var rejDet);
                if (enq)
                {
                    _lastPostPlantMolotovThrowAt = now;
                    outcome = "ENQUEUED_POST_PLANT_MOLOTOV";
                }
                else
                {
                    outcome = $"ENQUEUE_REJECTED({rejCat}:{rejDet})";
                }
            }

            var rec = new TrPostPlantMolotovDecisionRecord(
                MathF.Round(now, 3),
                Server.TickCount,
                _currentRoundId,
                bot.Slot,
                bot.PlayerName ?? $"Slot{bot.Slot}",
                site,
                MathF.Round(bombRem, 2),
                legitDefuseThreat,
                enemyPressure,
                safePostPlantPos,
                MathF.Round(playDecision.UtilityScore, 2),
                playDecision.ShouldThrow,
                playDecision.Reason,
                outcome,
                MathF.Round(dist2D, 1));
            lock (_postPlantGate)
            {
                if (_postPlantMolotovDecisions.Count < 256) _postPlantMolotovDecisions.Add(rec);
            }
            lastRec = rec;
            if (outcome == "ENQUEUED_POST_PLANT_MOLOTOV") break;
        }
        return lastRec;
    }

    public static float EstimatePostPlantMolotovTimeToFireSeconds(float dist2DUnits)
    {
        // Física conservadora CS2: molotov explode em voo após ~2.0s (~1440u máx de arremesso direto).
        // Acima de 1440u o lançador precisa se deslocar (~215u/s) antes de entrar em alcance útil.
        const float maxDirectThrowRangeUnits = 1440.0f;
        float approachSec = dist2DUnits > maxDirectThrowRangeUnits
            ? (dist2DUnits - maxDirectThrowRangeUnits) / 215.0f
            : 0.0f;
        float effectiveThrowDist = Math.Min(dist2DUnits, maxDirectThrowRangeUnits);
        float flightSec = Math.Clamp(effectiveThrowDist / 720.0f, 0.25f, 2.0f);
        return approachSec + 0.90f + 0.70f + flightSec + 0.35f; // approach + equip + prep/aim + flight + ignition
    }

    public UtilityAndClockCoordinator(BasePlugin plugin, MapProfileManager mapProfileManager, RoleManager roleManager)
    {
        _plugin = plugin;
        _mapProfileManager = mapProfileManager;
        _roleManager = roleManager;
    }

    public void OnRoundStart()
    {
        _activeBlocks.Clear();
        _lastReactiveMolotovTime = -100.0f;
        _bombPlantedAt = -100.0f;
        _plantedBombPos = null;
        _plantedSiteCode = "";
        _lastLegitDefuseHeardAt = -100.0f;
        _defuseListenerSlot = -1;
        _lastPostPlantMolotovEvalAt = -100.0f;
        _lastPostPlantMolotovThrowAt = -100.0f;
        _hasAnnouncedDesperation = false;
        _hasAnnouncedLateSilence = false;
        _hasAnnouncedSave = false;
    }

    public bool CanThrowUtilityAt(string chokepointId, string utilityType)
    {
        float now = Server.CurrentTime;
        if (_activeBlocks.TryGetValue(chokepointId, out var state))
        {
            // Se o bloqueio ainda tem mais de 2.5s de duração, proíbe gastar outra granada (Anti-Duplicação)
            if (now < state.BlockedUntilTime - 2.5f)
            {
                return false;
            }

            // Se faltam menos de 2.5s para a smoke dissipar, permite renovação (Ciclo de Contenção)
            if (now >= state.BlockedUntilTime - 2.5f && now < state.BlockedUntilTime)
            {
                return true;
            }
        }
        return true;
    }

    public bool HasActiveUtilityAtOrNear(float x, float y, float z, float maxDist = 700.0f)
    {
        float now = Server.CurrentTime;
        var cp = _mapProfileManager.FindChokepointAt(x, y, z);
        if (cp != null && _activeBlocks.TryGetValue(cp.Id, out var state) && state.BlockedUntilTime > now)
        {
            return true;
        }

        foreach (var kvp in _activeBlocks)
        {
            if (kvp.Value.BlockedUntilTime > now)
            {
                var blockCp = _mapProfileManager.GetChokepoints().FirstOrDefault(c => c.Id.Equals(kvp.Key, StringComparison.OrdinalIgnoreCase));
                if (blockCp != null)
                {
                    float dx = blockCp.X - x;
                    float dy = blockCp.Y - y;
                    if ((dx * dx + dy * dy) <= maxDist * maxDist)
                    {
                        return true;
                    }
                }
            }
        }
        return false;
    }

    public void RegisterUtilityDetonation(float x, float y, float z, string utilityType, int throwerSlot = -1)
    {
        var cp = _mapProfileManager.FindChokepointAt(x, y, z);
        if (cp == null) return;

        float duration = utilityType.Equals("Molotov", StringComparison.OrdinalIgnoreCase) ? 7.0f : 18.0f;
        float now = Server.CurrentTime;

        _activeBlocks[cp.Id] = new ChokepointBlockState
        {
            ChokepointId = cp.Id,
            BlockType = utilityType,
            BlockedUntilTime = now + duration,
            PlacedByBotSlot = throwerSlot
        };

        Server.PrintToConsole($"[UtilityCoordinator] {utilityType} registrado em '{cp.Name}'. Bloqueado por {duration}s até {now + duration:F1}s.");
    }

    public void CheckReactiveMolotovOnSmokeDetonation(float smokeX, float smokeY, float smokeZ, List<CCSPlayerController> ctBots)
    {
        var cp = _mapProfileManager.FindChokepointAt(smokeX, smokeY, smokeZ);
        if (cp == null) return;

        float now = Server.CurrentTime;
        // Cooldown de 8 segundos entre molotovs reativas
        if (now - _lastReactiveMolotovTime < 8.0f) return;

        // Item 17/21: Exige posse real de molotov/incendiary (defIndex 46/48) e valor positivo no scheduler
        var driver = LocomotionDriver;
        if (driver != null)
        {
            var activeEffects = driver.UtilityLifecycle.GetActiveEffects(now);
            var playDecision = CsBotManager.Utility.UtilityPlayScheduler.EvaluatePlayValue(
                "molotov", cp.Id, CsTeam.CounterTerrorist,
                isAttackExecutePhase: false,
                hasConfirmedEnemyPressureInSector: true,
                roundTimeRemaining: driver.RoundTimeRemaining,
                activeEffects,
                now);
            if (!playDecision.ShouldThrow) return;
        }

        // Procura bot CT próximo que realmente possua Incendiary/Molotov (CT=48, TR=46) no inventário e não esteja bloqueado
        int ctMolotovDef = CsBotManager.Utility.UtilityLineupTaskCoordinator.ResolveDefIndex("molotov", CsTeam.CounterTerrorist);
        var candidateBot = ctBots
            .Where(b => b.PawnIsAlive && b.PlayerPawn.Value?.AbsOrigin != null &&
                        (driver == null || (!driver.UtilityTaskCoordinator.IsSlotActive(b.Slot) && !driver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _))) &&
                        BotLocomotionDriver.HasUtilityDefIndexInInventory(b, ctMolotovDef))
            .OrderBy(b => (b.PlayerPawn.Value!.AbsOrigin! - new Vector(cp.X, cp.Y, cp.Z)).Length())
            .FirstOrDefault();

        if (candidateBot != null && candidateBot.PlayerPawn.Value?.AbsOrigin != null)
        {
            float dist = (candidateBot.PlayerPawn.Value.AbsOrigin - new Vector(cp.X, cp.Y, cp.Z)).Length();
            if (dist < 1200.0f)
            {
                _lastReactiveMolotovTime = now;
                // Dispara exclusivamente pela fila controlada do Driver; NUNCA registra detonação antes de EventInfernoStartburn!
                driver?.ThrowUtility(candidateBot, ctMolotovDef, cp.X, cp.Y, cp.Z);
            }
        }
    }

    public void UpdateClockSense(float roundTimeRemaining, bool isBombPlanted, TacticalPlan plan, List<CCSPlayerController> ctBots, List<CCSPlayerController> trBots)
    {
        bool previousSaveState = plan.IsTacticalSaveActive;

        if (isBombPlanted)
        {
            plan.IsClockDesperationActive = false;
            plan.IsLateRoundSilenceActive = false;
            if (previousSaveState != plan.IsTacticalSaveActive)
            {
                LocomotionDriver?.NotifySaveState(plan.IsTacticalSaveActive);
            }
            EvaluateTrPostPlantMolotov(trBots, Server.CurrentTime, forceDefuseThreatCheck: false);
            return;
        }

        // 1. Silêncio e Disciplina de Late-Round (entre 65s e 22s)
        if (roundTimeRemaining <= 65.0f && roundTimeRemaining > 22.0f)
        {
            plan.IsLateRoundSilenceActive = true;
            if (!_hasAnnouncedLateSilence)
            {
                _hasAnnouncedLateSilence = true;
                Server.PrintToConsole("[ClockCoordinator] Late-Round Silencioso ativo: CTs mantêm disciplina e off-angles.");
            }
        }
        else
        {
            plan.IsLateRoundSilenceActive = false;
        }

        // 2. Desespero de Relógio (< 22s sem plant) vs. Lógica Orgânica de Save Tático
        if (roundTimeRemaining < 22.0f && roundTimeRemaining > 0.0f)
        {
            var aliveTrs = trBots.Where(b => b.PawnIsAlive).ToList();
            var aliveCts = ctBots.Where(b => b.PawnIsAlive).ToList();
            var speakerBot = aliveTrs.FirstOrDefault();
            var speaker = speakerBot?.PlayerName ?? "IGL";

            // Situação de desvantagem crítica (ex: 1v3, 1v4, 1v5, 2v4, 2v5)
            bool isSevereDisadvantage = aliveTrs.Count <= 2 && aliveCts.Count >= (aliveTrs.Count + 2);

            if (isSevereDisadvantage)
            {
                // Chance remota de 6% de tentativa heroica conjunta
                int roll = _random.Next(100);
                if (roll < 6)
                {
                    plan.IsHeroicAttempt = true;
                    plan.IsClockDesperationActive = true;
                    plan.IsTacticalSaveActive = false;

                    if (!_hasAnnouncedDesperation)
                    {
                        _hasAnnouncedDesperation = true;
                        PrintTeamChatAndRadio(speakerBot, CsTeam.Terrorist, speaker, "Faltam menos de 20s e tamo em desvantagem, mas vamo tentar o milagre juntos! RUSH B!", "go");
                        foreach (var bot in aliveTrs)
                        {
                            var role = _roleManager.GetBotRole(bot);
                            if (role != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role.Value), out var order))
                            {
                                order.IsFallingBack = false;
                                order.Stance = EngagementStance.AGGRESSIVE_POKE;
                            }
                        }
                    }
                }
                else
                {
                    // 94% das vezes: Inteligência de Save Competitivo
                    plan.IsTacticalSaveActive = true;
                    plan.IsClockDesperationActive = false;

                    if (!_hasAnnouncedSave)
                    {
                        _hasAnnouncedSave = true;
                        PrintTeamChatAndRadio(speakerBot, CsTeam.Terrorist, speaker, $"Menos de 20s e {aliveTrs.Count}x{aliveCts.Count}! Não dá tempo... GUARDA AS ARMAS PRO PRÓXIMO ROUND! (SAVE)", "fallback");
                        foreach (var bot in aliveTrs)
                        {
                            var role = _roleManager.GetBotRole(bot);
                            if (role != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role.Value), out var order))
                            {
                                order.IsFallingBack = true;
                                order.Stance = EngagementStance.PASSIVE_HOLD;
                                order.MidRoundAction = MidRoundAction.HIDE_COVER;
                            }
                        }
                    }
                }
            }
            else
            {
                // Paridade ou vantagem numérica: avanço para o plant da C4
                plan.IsClockDesperationActive = true;
                plan.IsTacticalSaveActive = false;

                if (!_hasAnnouncedDesperation)
                {
                    _hasAnnouncedDesperation = true;
                    PrintTeamChatAndRadio(speakerBot, CsTeam.Terrorist, speaker, "⏰ Menos de 20s galera, avanço total pra plantar a C4!", "go");
                    foreach (var bot in aliveTrs)
                    {
                        var role = _roleManager.GetBotRole(bot);
                        if (role != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role.Value), out var order))
                        {
                            order.IsFallingBack = false;
                            order.Stance = EngagementStance.AGGRESSIVE_POKE;
                        }
                    }
                }
            }
        }
        else if (roundTimeRemaining >= 22.0f)
        {
            plan.IsClockDesperationActive = false;
            plan.IsTacticalSaveActive = false;
        }

        if (previousSaveState != plan.IsTacticalSaveActive)
        {
            LocomotionDriver?.NotifySaveState(plan.IsTacticalSaveActive);
        }
    }

    public static void PrintTeamChat(CsTeam team, string speakerName, string message)
    {
        string prefix = team == CsTeam.Terrorist
            ? $" {ChatColors.Yellow}(Terrorista) {ChatColors.Green}{speakerName}{ChatColors.Default}: "
            : $" {ChatColors.LightBlue}(Contraterrorista) {ChatColors.Green}{speakerName}{ChatColors.Default}: ";

        try
        {
            var players = Utilities.GetPlayers();
            foreach (var p in players)
            {
                if (p != null && p.IsValid && !p.IsHLTV && !p.IsBot && p.Team == team)
                {
                    try { p.PrintToChat(prefix + message); } catch { }
                }
            }
        }
        catch { }
    }

    public static void PrintTeamChatAndRadio(CCSPlayerController? speakerBot, CsTeam team, string speakerName, string message, string? radioCommand = null)
    {
        PrintTeamChat(team, speakerName, message);
        if (speakerBot != null && speakerBot.IsValid && !speakerBot.IsBot && !string.IsNullOrEmpty(radioCommand))
        {
            try { speakerBot.ExecuteClientCommand(radioCommand); } catch { }
        }
    }
}
