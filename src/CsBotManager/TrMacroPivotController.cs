using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Tactics;

namespace CsBotManager;

public sealed class BombsiteClearanceEvaluation
{
    public bool IsCleared { get; init; }
    public string RejectionReason { get; init; } = "NONE";
    public string ClaimantSector { get; init; } = string.Empty;
    public string TargetBombSite { get; init; } = string.Empty;
    public bool InsidePlantPerimeter { get; init; }
    public float DwellSeconds { get; init; }
    public float TimeSinceLastDamageSeconds { get; init; }
    public int NearbyEnemiesCount { get; init; }
    public float Confidence { get; init; }
}

public sealed class PivotDecisionContext
{
    public string KillerName { get; init; } = string.Empty;
    public string KillerSector { get; init; } = string.Empty;
    public string VictimName { get; init; } = string.Empty;
    public string VictimSector { get; init; } = string.Empty;
    public string BombCarrierName { get; init; } = string.Empty;
    public string BombCarrierSector { get; init; } = string.Empty;
    public float DistanceC4ToSiteA2D { get; init; }
    public float DistanceC4ToSiteB2D { get; init; }
    public int AliveTrCount { get; init; }
    public int AliveCtCount { get; init; }
    public float RoundTimeRemaining { get; init; }
    public string PreviousTargetSite { get; init; } = "A";
    public string SelectedTargetSite { get; init; } = "A";
    public string SelectedTacticName { get; init; } = string.Empty;
    public float Confidence { get; init; }
}

public enum TrContextualPivotAction
{
    CONTINUE_EXECUTE = 0,
    ADAPT_SLOW_CLEAR = 1,
    WAIT_FOR_COVERAGE = 2,
    PIVOT_OTHER_SITE = 3,
    ABORT_UNSAFE_EXECUTE = 4
}

public sealed record TrPivotDecisionInput(
    string CurrentTargetSite,
    float RoundTimeRemainingSeconds,
    int AliveTrCount,
    int RemainingTeamSmokes,
    int RemainingTeamFlashes,
    int RemainingTeamMolotovs,
    bool CriticalSmokeCoverageConfirmed,
    bool CriticalSmokeInFlightOrQueued,
    float PerceivedEnemyPressureCurrentSite,
    float PerceivedEnemyPressureOtherSite,
    int ActiveBlockingUtilitiesAtChoke,
    bool HasMapControlForOtherSitePivot,
    float EstimatedPivotTravelSecondsToOtherSite,
    bool EntryAlive,
    bool ViableTraderAvailable,
    bool C4AvailableAndReachable,
    string? HumanExplicitOrder = null,
    int DeterministicSeed = 0);

public sealed record TrPivotDecisionResult(
    TrContextualPivotAction Action,
    string Reason,
    IReadOnlyDictionary<TrContextualPivotAction, float> Scores,
    bool UsedSeededTieBreak);

public sealed record V4MacroReplanOutcome(
    bool Dispatched,
    TrContextualPivotAction Action,
    string PreviousSite,
    string NewSite,
    int NewTacticRevision,
    string Reason,
    int BotsReassigned);

public class TrMacroPivotController
{
    private readonly CsBotManagerPlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly RoleManager _roleManager;
    private readonly MidRoundAdapter _midRoundAdapter;
    private readonly PacingAndFallbackController _pacingController;
    private readonly BotLocomotionDriver _locomotionDriver;
    public MatchTelemetryLogger? TelemetryLogger { get; set; }
    public BotSystemConfig Config { get; set; } = BotSystemConfig.Default;

    private readonly Random _random = new();

    private bool _hasPivotedThisRound = false;
    public bool HasPivotedThisRound => _hasPivotedThisRound;
    private float _executeStartTime = -100.0f;
    private bool _hasTriggeredFirstKillExploit = false;

    private readonly Dictionary<int, (float KillTime, string Bombsite, Vector KillPos)> _pendingLurkerChecks = new();
    private readonly Dictionary<int, float> _lastDamageTimeBySlot = new();

    private static readonly Vector DefaultMirageBombACenter = new(-400.0f, -2100.0f, -170.0f);
    private static readonly Vector DefaultMirageBombBCenter = new(-1800.0f, 300.0f, -160.0f);

    internal static Vector ResolveBombsiteCenter(string site, MapProfileManager? mapProfileManager)
    {
        var zone = mapProfileManager?.GetPlantZone(site);
        if (zone != null)
        {
            return new Vector(zone.Center.X, zone.Center.Y, zone.Center.Z);
        }
        return site.Equals("B", StringComparison.OrdinalIgnoreCase)
            ? DefaultMirageBombBCenter
            : DefaultMirageBombACenter;
    }

    public TrMacroPivotController(
        CsBotManagerPlugin plugin,
        MapProfileManager mapProfileManager,
        RoleManager roleManager,
        MidRoundAdapter midRoundAdapter,
        PacingAndFallbackController pacingController,
        BotLocomotionDriver locomotionDriver)
    {
        _plugin = plugin;
        _mapProfileManager = mapProfileManager;
        _roleManager = roleManager;
        _midRoundAdapter = midRoundAdapter;
        _pacingController = pacingController;
        _locomotionDriver = locomotionDriver;
    }

    public void OnRoundStart()
    {
        _hasPivotedThisRound = false;
        _executeStartTime = -100.0f;
        _hasTriggeredFirstKillExploit = false;
        _pendingLurkerChecks.Clear();
        _lastDamageTimeBySlot.Clear();
    }

    public void OnExecuteStarted(TacticalPlan plan)
    {
        _executeStartTime = Server.CurrentTime;
    }

    public void OnPlayerHurt(EventPlayerHurt @event)
    {
        var victim = @event.Userid;
        if (victim != null && victim.IsValid)
        {
            _lastDamageTimeBySlot[victim.Slot] = Server.CurrentTime;
        }
    }

    /// <summary>
    /// Avalia de forma pura e determinística se um bot pode declarar `SITE CLEAR` em um Bombsite (Bug 6).
    /// Exige que o bot esteja fisicamente dentro do perímetro real de plant do Bombsite,
    /// sem inimigos próximos, com tempo de permanência >= `BombsiteClearMinDwellSeconds` (`2.0s`)
    /// e sem sofrer dano nos últimos `BombsiteClearNoDamageWindowSeconds` (`3.0s`).
    /// </summary>
    public static BombsiteClearanceEvaluation EvaluateSiteClearance(
        float botX,
        float botY,
        float botZ,
        string? nativeLastPlaceName,
        bool inBombZoneFlag,
        string claimedBombSite,
        float dwellSeconds,
        float timeSinceLastDamageSeconds,
        int nearbyEnemiesCount,
        BotSystemConfig? config = null)
    {
        var cfg = config ?? BotSystemConfig.Default;
        var sectorInfo = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(botX, botY, botZ, nativeLastPlaceName, inBombZoneFlag);
        bool insidePlantPerimeter = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.IsInsideBombsitePlantPerimeter(
            botX, botY, botZ, claimedBombSite, inBombZoneFlag, nativeLastPlaceName, out var testedVol, out var testedDist);

        if (!insidePlantPerimeter)
        {
            return new BombsiteClearanceEvaluation
            {
                IsCleared = false,
                RejectionReason = $"OUTSIDE_PLANT_PERIMETER(pos=({botX:F0},{botY:F0},{botZ:F0}),claimed={claimedBombSite},testedVolume={testedVol},dist={testedDist:F1}u,current_sector={sectorInfo.SectorName})",
                ClaimantSector = sectorInfo.SectorName,
                TargetBombSite = claimedBombSite,
                InsidePlantPerimeter = false,
                DwellSeconds = dwellSeconds,
                TimeSinceLastDamageSeconds = timeSinceLastDamageSeconds,
                NearbyEnemiesCount = nearbyEnemiesCount,
                Confidence = 0.0f
            };
        }

        if (nearbyEnemiesCount > 0)
        {
            return new BombsiteClearanceEvaluation
            {
                IsCleared = false,
                RejectionReason = $"ENEMIES_PRESENT_IN_SITE({nearbyEnemiesCount})",
                ClaimantSector = sectorInfo.SectorName,
                TargetBombSite = claimedBombSite,
                InsidePlantPerimeter = true,
                DwellSeconds = dwellSeconds,
                TimeSinceLastDamageSeconds = timeSinceLastDamageSeconds,
                NearbyEnemiesCount = nearbyEnemiesCount,
                Confidence = 0.1f
            };
        }

        if (dwellSeconds < cfg.BombsiteClearMinDwellSeconds)
        {
            return new BombsiteClearanceEvaluation
            {
                IsCleared = false,
                RejectionReason = $"INSUFFICIENT_DWELL_TIME({dwellSeconds:F2}s<{cfg.BombsiteClearMinDwellSeconds:F2}s)",
                ClaimantSector = sectorInfo.SectorName,
                TargetBombSite = claimedBombSite,
                InsidePlantPerimeter = true,
                DwellSeconds = dwellSeconds,
                TimeSinceLastDamageSeconds = timeSinceLastDamageSeconds,
                NearbyEnemiesCount = 0,
                Confidence = 0.45f
            };
        }

        if (timeSinceLastDamageSeconds < cfg.BombsiteClearNoDamageWindowSeconds)
        {
            return new BombsiteClearanceEvaluation
            {
                IsCleared = false,
                RejectionReason = $"RECENT_DAMAGE({timeSinceLastDamageSeconds:F2}s<{cfg.BombsiteClearNoDamageWindowSeconds:F2}s)",
                ClaimantSector = sectorInfo.SectorName,
                TargetBombSite = claimedBombSite,
                InsidePlantPerimeter = true,
                DwellSeconds = dwellSeconds,
                TimeSinceLastDamageSeconds = timeSinceLastDamageSeconds,
                NearbyEnemiesCount = 0,
                Confidence = 0.50f
            };
        }

        float confidence = Math.Clamp(0.75f + Math.Min(0.20f, (dwellSeconds - cfg.BombsiteClearMinDwellSeconds) * 0.08f), 0.75f, 0.98f);
        return new BombsiteClearanceEvaluation
        {
            IsCleared = confidence >= cfg.BombsiteClearMinConfidence,
            RejectionReason = "NONE",
            ClaimantSector = sectorInfo.SectorName,
            TargetBombSite = claimedBombSite,
            InsidePlantPerimeter = true,
            DwellSeconds = dwellSeconds,
            TimeSinceLastDamageSeconds = timeSinceLastDamageSeconds,
            NearbyEnemiesCount = 0,
            Confidence = confidence
        };
    }

    /// <summary>
    /// Resolve de forma pura e determinística qual Bombsite ("A" ou "B") deve ser o alvo de um pivô por First Kill,
    /// sem nenhum valor hardcoded `"o Meio"` ou `"A"`, considerando o setor real da vítima, do killer e a posição da C4 (Bug 6).
    /// </summary>
    public static PivotDecisionContext ResolveFirstKillExploitContext(
        string killerName,
        float killerX, float killerY, float killerZ, string? killerNativePlace,
        string victimName,
        float victimX, float victimY, float victimZ, string? victimNativePlace,
        string bombCarrierName,
        float c4X, float c4Y, float c4Z, string? c4NativePlace,
        int aliveTrCount,
        int aliveCtCount,
        float roundTimeRemaining,
        string currentTargetSite,
        MapProfileManager? mapProfileManager = null)
    {
        var killerSec = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(killerX, killerY, killerZ, killerNativePlace);
        var victimSec = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(victimX, victimY, victimZ, victimNativePlace);
        var c4Sec = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(c4X, c4Y, c4Z, c4NativePlace);

        var bombACenter = ResolveBombsiteCenter("A", mapProfileManager);
        var bombBCenter = ResolveBombsiteCenter("B", mapProfileManager);
        float distToA = MathF.Sqrt((c4X - bombACenter.X) * (c4X - bombACenter.X) + (c4Y - bombACenter.Y) * (c4Y - bombACenter.Y));
        float distToB = MathF.Sqrt((c4X - bombBCenter.X) * (c4X - bombBCenter.X) + (c4Y - bombBCenter.Y) * (c4Y - bombBCenter.Y));

        string selectedSite;
        if (victimSec.AssociatedBomb == "A" || victimSec.AssociatedBomb == "B")
        {
            selectedSite = victimSec.AssociatedBomb;
        }
        else if (killerSec.AssociatedBomb == "A" || killerSec.AssociatedBomb == "B")
        {
            selectedSite = killerSec.AssociatedBomb;
        }
        else if (victimSec.SectorName.Contains("Catwalk", StringComparison.OrdinalIgnoreCase) ||
                 victimSec.SectorName.Contains("Underpass", StringComparison.OrdinalIgnoreCase))
        {
            selectedSite = "B";
        }
        else if (victimSec.SectorName.Contains("Conector", StringComparison.OrdinalIgnoreCase) ||
                 victimSec.SectorName.Contains("Janela", StringComparison.OrdinalIgnoreCase))
        {
            selectedSite = distToB < distToA * 0.85f ? "B" : "A";
        }
        else
        {
            selectedSite = distToB < distToA ? "B" : "A";
        }

        string newTacticName = selectedSite == "B"
            ? $"Exploit 5v4 -> Execução Bomb B (Pick em {victimSec.SectorName})"
            : $"Exploit 5v4 -> Execução Bomb A (Pick em {victimSec.SectorName})";

        return new PivotDecisionContext
        {
            KillerName = killerName,
            KillerSector = killerSec.SectorName,
            VictimName = victimName,
            VictimSector = victimSec.SectorName,
            BombCarrierName = bombCarrierName,
            BombCarrierSector = c4Sec.SectorName,
            DistanceC4ToSiteA2D = distToA,
            DistanceC4ToSiteB2D = distToB,
            AliveTrCount = aliveTrCount,
            AliveCtCount = aliveCtCount,
            RoundTimeRemaining = roundTimeRemaining,
            PreviousTargetSite = string.IsNullOrEmpty(currentTargetSite) ? "A" : currentTargetSite,
            SelectedTargetSite = selectedSite,
            SelectedTacticName = newTacticName,
            Confidence = 0.88f
        };
    }

    public static bool HasViableTradePartnerNearby(
        float victimX, float victimY, float victimZ,
        IReadOnlyList<(int Slot, float X, float Y, float Z)> aliveTeammates,
        float maxTradeTimeSeconds = 2.2f,
        float moveSpeedUnitsPerSec = 215f)
    {
        float maxTradeDist = maxTradeTimeSeconds * moveSpeedUnitsPerSec; // ~473u reais (~2.2s)
        foreach (var (slot, tx, ty, tz) in aliveTeammates)
        {
            if (slot < 0) continue;
            float d = MathF.Sqrt((tx - victimX) * (tx - victimX) + (ty - victimY) * (ty - victimY) + (tz - victimZ) * (tz - victimZ));
            if (d <= maxTradeDist) return true;
        }
        return false;
    }

    public static bool HasViableTradePartner(
        IReadOnlyList<TradeOpportunityInput> candidates,
        out TradeViabilityEvaluation? bestEval)
    {
        bestEval = null;
        if (candidates == null || candidates.Count == 0) return false;
        foreach (var cand in candidates)
        {
            var eval = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(cand);
            if (eval.IsViable)
            {
                if (bestEval == null || eval.EstimatedEtaSeconds < bestEval.EstimatedEtaSeconds)
                {
                    bestEval = eval;
                }
            }
            else if (bestEval == null)
            {
                bestEval = eval;
            }
        }
        return bestEval != null && bestEval.IsViable;
    }

    public void CheckBrickWallOnEntryDeath(CCSPlayerController victim, CCSPlayerController? killer, TacticalPlan plan, List<CCSPlayerController> trBots)
    {
        if (_hasPivotedThisRound) return;
        if (plan.CurrentPhase != RoundPhase.Executing && !_pacingController.IsExecuting) return;

        float now = Server.CurrentTime;
        float timeSinceExecute = now - _executeStartTime;
        bool isEarlyEntryDeath = timeSinceExecute >= 0.0f && timeSinceExecute <= 3.5f;

        var role = _roleManager.GetBotRole(victim);
        bool isEntry = role == BotRole.EntryFragger || role == BotRole.Rotator || !victim.IsBot;
        if (!isEarlyEntryDeath || !isEntry) return;

        // Item 15 / V3-T4: Avalia viabilidade real (ETA navegável, nível vertical, arma pronta, C4, objetivo, cegueira e alvo legítimo)
        var vp = victim.PlayerPawn.Value?.AbsOrigin;
        if (vp != null)
        {
            if (_locomotionDriver?.BuddyCoordinator.HasActiveTradeWindowForEntry(victim.Slot, now) == true)
            {
                return;
            }

            var lastSeenByVictim = _locomotionDriver?.PerceptionService.GetMostRecentVisualContactByObserver(victim.Slot, 1.5f, now);
            var tradeCandidates = new List<TradeOpportunityInput>();
            foreach (var b in trBots)
            {
                if (b == null || !b.IsValid || !b.PawnIsAlive || b.Slot == victim.Slot) continue;
                var bp = b.PlayerPawn.Value;
                var bo = bp?.AbsOrigin;
                if (bo == null) continue;
                double? navDist = NavMeshGraph.Default?.GetNavDistance(bo.X, bo.Y, bo.Z, vp.X, vp.Y, vp.Z);
                string activeWep = bp?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? string.Empty;
                bool wepReady = Combat.ProDuelAndPreAimController.IsFirearmWeapon(activeWep);
                bool hasC4 = BotLocomotionDriver.HasC4(b);
                bool objLock = _locomotionDriver?.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _) == true;
                float flashDur = 0f;
                try { flashDur = bp?.FlashDuration ?? 0f; } catch { }
                bool blinded = _locomotionDriver?.PerceptionService.IsObserverBlind(b.Slot, flashDur, now) == true;
                var seenByTrader = _locomotionDriver?.PerceptionService.GetMostRecentVisualContactByObserver(b.Slot, 1.0f, now);
                var legit = seenByTrader ?? lastSeenByVictim;

                tradeCandidates.Add(new TradeOpportunityInput(
                    FallenEntrySlot: victim.Slot,
                    CandidateTraderSlot: b.Slot,
                    EntryX: vp.X, EntryY: vp.Y, EntryZ: vp.Z,
                    TraderX: bo.X, TraderY: bo.Y, TraderZ: bo.Z,
                    NavPathDistanceToTradePointUnits: navDist.HasValue ? (float)navDist.Value : null,
                    TargetX: legit?.TargetGround.X,
                    TargetY: legit?.TargetGround.Y,
                    TargetZ: legit?.TargetGround.Z,
                    HasLegitimateTargetIntel: legit.HasValue,
                    HasVerifiableSightlineOrOpening: seenByTrader.HasValue,
                    TraderWeaponReady: wepReady,
                    TraderCarryingC4: hasC4,
                    TraderObjectiveLocked: objLock,
                    TraderBlinded: blinded,
                    WeaponReadyDelaySeconds: wepReady ? 0.12f : 0.75f,
                    ElapsedSinceEntryDeathSeconds: 0f));
            }

            if (HasViableTradePartner(tradeCandidates, out _))
            {
                return;
            }
        }

        var victimSec = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.ClassifyPlayer(victim);
        TriggerBrickWallPivot(plan, trBots, $"Entry Fragger ({victim.PlayerName}) eliminado sem trade viável em {victimSec.SectorName}", "EntryDeathNoTrade");
    }

    /// <summary>
    /// T7: Avaliador puro, determinístico e sem informação oculta para decidir reação TR a bloqueios,
    /// baixas e perda de utilitárias. Usa aleatoriedade com seed apenas para desempates exatos.
    /// </summary>
    public static TrPivotDecisionResult EvaluateContextualPivot(TrPivotDecisionInput input)
    {
        var scores = new Dictionary<TrContextualPivotAction, float>
        {
            [TrContextualPivotAction.CONTINUE_EXECUTE] = 0f,
            [TrContextualPivotAction.ADAPT_SLOW_CLEAR] = 0f,
            [TrContextualPivotAction.WAIT_FOR_COVERAGE] = 0f,
            [TrContextualPivotAction.PIVOT_OTHER_SITE] = 0f,
            [TrContextualPivotAction.ABORT_UNSAFE_EXECUTE] = 0f
        };

        // 1. Ordens humanas explícitas fisicamente viáveis têm precedência
        if (!string.IsNullOrWhiteSpace(input.HumanExplicitOrder))
        {
            string ord = input.HumanExplicitOrder.Trim().ToUpperInvariant();
            if (ord == "FORCE_EXECUTE" && input.AliveTrCount > 0 && input.C4AvailableAndReachable)
            {
                scores[TrContextualPivotAction.CONTINUE_EXECUTE] = 100f;
                return new(TrContextualPivotAction.CONTINUE_EXECUTE, "HUMAN_EXPLICIT_FORCE_EXECUTE", scores, false);
            }
            if (ord == "PIVOT_OTHER" && input.C4AvailableAndReachable &&
                input.RoundTimeRemainingSeconds >= input.EstimatedPivotTravelSecondsToOtherSite + 10f)
            {
                scores[TrContextualPivotAction.PIVOT_OTHER_SITE] = 100f;
                return new(TrContextualPivotAction.PIVOT_OTHER_SITE, "HUMAN_EXPLICIT_PIVOT_OTHER", scores, false);
            }
            if (ord == "ABORT_SAVE")
            {
                scores[TrContextualPivotAction.ABORT_UNSAFE_EXECUTE] = 100f;
                return new(TrContextualPivotAction.ABORT_UNSAFE_EXECUTE, "HUMAN_EXPLICIT_ABORT_SAVE", scores, false);
            }
        }

        float pressureCur = Math.Clamp(input.PerceivedEnemyPressureCurrentSite, 0f, 1f);
        float pressureOther = Math.Clamp(input.PerceivedEnemyPressureOtherSite, 0f, 1f);
        bool pivotFeasible = input.C4AvailableAndReachable &&
                             input.RoundTimeRemainingSeconds >= input.EstimatedPivotTravelSecondsToOtherSite + 12f;

        // 2. CONTINUE_EXECUTE: saudável com cobertura confirmada, Entry/Trader e tempo ou pressão controlada
        float cont = 1.0f;
        if (input.CriticalSmokeCoverageConfirmed) cont += 2.6f;
        if (input.EntryAlive) cont += 0.9f;
        if (input.ViableTraderAvailable) cont += 0.8f;
        if (input.RemainingTeamFlashes > 0) cont += 0.4f;
        if (input.ActiveBlockingUtilitiesAtChoke == 0) cont += 0.9f;
        else if (input.ActiveBlockingUtilitiesAtChoke == 1) cont += 0.2f;
        else cont -= 1.8f * input.ActiveBlockingUtilitiesAtChoke;
        cont -= pressureCur * 2.2f;
        if (input.RoundTimeRemainingSeconds <= 18f && input.C4AvailableAndReachable && input.AliveTrCount >= 1)
            cont += 2.8f; // Obrigado a tentar finalizar com relógio crítico
        if (!input.CriticalSmokeCoverageConfirmed && !input.CriticalSmokeInFlightOrQueued && input.RemainingTeamSmokes == 0 && pressureCur >= 0.45f)
            cont -= 1.8f;
        if (input.AliveTrCount <= 2 && input.ActiveBlockingUtilitiesAtChoke >= 2)
            cont -= 2.0f;
        scores[TrContextualPivotAction.CONTINUE_EXECUTE] = MathF.Round(cont, 3);

        // 3. WAIT_FOR_COVERAGE: smoke crítica em voo/fila ou utilitária bloqueando temporariamente com tempo suficiente
        float wait = 0.5f;
        if (input.CriticalSmokeInFlightOrQueued && !input.CriticalSmokeCoverageConfirmed) wait += 3.2f;
        if (input.ActiveBlockingUtilitiesAtChoke >= 1 && input.RoundTimeRemainingSeconds >= 30f && input.RemainingTeamSmokes > 0)
            wait += 1.6f;
        if (input.RoundTimeRemainingSeconds < 24f) wait -= 2.8f;
        if (!input.CriticalSmokeInFlightOrQueued && input.RemainingTeamSmokes == 0) wait -= 1.6f;
        if (pressureCur >= 0.80f && input.ActiveBlockingUtilitiesAtChoke >= 2) wait -= 1.4f;
        scores[TrContextualPivotAction.WAIT_FOR_COVERAGE] = MathF.Round(wait, 3);

        // 4. ADAPT_SLOW_CLEAR: sem smokes suficientes ou Entry caído, mas com tempo e jogadores para limpar no padrão
        float slow = 0.4f;
        if (input.RemainingTeamSmokes == 0 && !input.CriticalSmokeCoverageConfirmed && !input.CriticalSmokeInFlightOrQueued)
            slow += 2.3f;
        if (!input.EntryAlive) slow += 1.1f;
        if (input.RoundTimeRemainingSeconds >= 35f) slow += 1.2f;
        else if (input.RoundTimeRemainingSeconds < 25f) slow -= 2.4f;
        if (input.AliveTrCount >= 3) slow += 0.7f;
        if (pressureCur >= 0.70f && pivotFeasible && input.HasMapControlForOtherSitePivot) slow -= 0.8f;
        if (input.RemainingTeamMolotovs > 0 || input.RemainingTeamFlashes > 0) slow += 0.5f;
        scores[TrContextualPivotAction.ADAPT_SLOW_CLEAR] = MathF.Round(slow, 3);

        // 5. PIVOT_OTHER_SITE: exige C4 acessível e tempo real; recompensa alta pressão aqui + controle de mapa + outro site mais leve
        if (!pivotFeasible)
        {
            scores[TrContextualPivotAction.PIVOT_OTHER_SITE] = -999f;
        }
        else
        {
            float piv = -0.3f;
            piv += (pressureCur - pressureOther) * 3.8f;
            if (input.ActiveBlockingUtilitiesAtChoke >= 2) piv += 1.4f;
            if (input.HasMapControlForOtherSitePivot) piv += 1.8f;
            else piv -= 1.2f;
            if (input.RoundTimeRemainingSeconds >= input.EstimatedPivotTravelSecondsToOtherSite + 22f) piv += 0.9f;
            if (input.AliveTrCount <= 1) piv -= 1.5f;
            if (input.CriticalSmokeCoverageConfirmed && pressureCur < 0.65f) piv -= 1.6f;
            scores[TrContextualPivotAction.PIVOT_OTHER_SITE] = MathF.Round(piv, 3);
        }

        // 6. ABORT_UNSAFE_EXECUTE: poucos TRs sem utilitária/cobertura e alta pressão ou C4 perdida
        float abort = -0.5f;
        if (!input.C4AvailableAndReachable) abort += 4.5f;
        if (input.AliveTrCount <= 2 && input.RemainingTeamSmokes == 0 && input.RemainingTeamFlashes == 0 && pressureCur >= 0.65f)
            abort += 3.6f;
        if (input.ActiveBlockingUtilitiesAtChoke >= 2 && !input.EntryAlive && !input.ViableTraderAvailable && input.RemainingTeamSmokes == 0)
            abort += 2.1f;
        if (input.RoundTimeRemainingSeconds <= 18f && input.C4AvailableAndReachable && pressureCur < 0.85f)
            abort -= 2.5f;
        if (input.CriticalSmokeCoverageConfirmed && input.AliveTrCount >= 3)
            abort -= 2.8f;
        scores[TrContextualPivotAction.ABORT_UNSAFE_EXECUTE] = MathF.Round(abort, 3);

        // 7. Seleção máxima com desempate determinístico por seed
        float maxScore = scores.Values.Max();
        var tied = scores
            .Where(kv => MathF.Abs(kv.Value - maxScore) <= 1e-4f)
            .Select(kv => kv.Key)
            .OrderBy(a => (int)a)
            .ToList();

        TrContextualPivotAction chosen;
        bool usedTieBreak = false;
        if (tied.Count > 1)
        {
            var seededRng = new Random(input.DeterministicSeed);
            chosen = tied[seededRng.Next(tied.Count)];
            usedTieBreak = true;
        }
        else
        {
            chosen = tied[0];
        }

        string reason = !pivotFeasible && pressureCur >= 0.70f && chosen != TrContextualPivotAction.PIVOT_OTHER_SITE
            ? $"PIVOT_INFEASIBLE_SELECTED_{chosen}"
            : $"CONTEXTUAL_SCORE_{chosen}";
        return new(chosen, reason, scores, usedTieBreak);
    }

    /// <summary>
    /// Constroi de forma pura e deterministica o input contextual para replanejamento macro oriundo de ADAPT_OR_REPLAN do TR V4 (T3).
    /// Usa apenas informacoes legitimas observadas pela equipe TR.
    /// </summary>
    public static TrPivotDecisionInput BuildV4MacroReplanInput(
        string currentSite,
        float roundTimeRemainingSeconds,
        int aliveTrCount,
        int remainingTeamSmokes,
        int remainingTeamFlashes,
        int remainingTeamMolotovs,
        int confirmedEnemiesCurrentSite,
        int confirmedEnemiesOtherSite,
        bool c4AvailableAndReachable,
        bool entryAlive,
        float estimatedPivotTravelSecondsToOtherSite,
        bool criticalSmokeConfirmed = false,
        bool criticalSmokeInFlight = false,
        int deterministicSeed = 0,
        int activeBlockingUtilitiesAtChoke = 0)
    {
        float pressureCur = Math.Clamp(0.32f * Math.Max(0, confirmedEnemiesCurrentSite) + (entryAlive ? 0f : 0.22f), 0f, 1f);
        float pressureOther = Math.Clamp(0.32f * Math.Max(0, confirmedEnemiesOtherSite), 0f, 1f);
        return new TrPivotDecisionInput(
            CurrentTargetSite: string.Equals(currentSite, "B", StringComparison.OrdinalIgnoreCase) ? "B" : "A",
            RoundTimeRemainingSeconds: roundTimeRemainingSeconds,
            AliveTrCount: aliveTrCount,
            RemainingTeamSmokes: remainingTeamSmokes,
            RemainingTeamFlashes: remainingTeamFlashes,
            RemainingTeamMolotovs: remainingTeamMolotovs,
            CriticalSmokeCoverageConfirmed: criticalSmokeConfirmed,
            CriticalSmokeInFlightOrQueued: criticalSmokeInFlight,
            PerceivedEnemyPressureCurrentSite: pressureCur,
            PerceivedEnemyPressureOtherSite: pressureOther,
            ActiveBlockingUtilitiesAtChoke: Math.Max(0, activeBlockingUtilitiesAtChoke),
            HasMapControlForOtherSitePivot: aliveTrCount >= 3 || (aliveTrCount >= 2 && confirmedEnemiesOtherSite == 0),
            EstimatedPivotTravelSecondsToOtherSite: Math.Clamp(estimatedPivotTravelSecondsToOtherSite, 8.0f, 35.0f),
            EntryAlive: entryAlive,
            ViableTraderAvailable: aliveTrCount >= 2,
            C4AvailableAndReachable: c4AvailableAndReachable,
            HumanExplicitOrder: null,
            DeterministicSeed: deterministicSeed);
    }

    /// <summary>
    /// Despacha ADAPT_OR_REPLAN do TR V4 para o IGL/Pivot/Pacing existente (T3), preservando TAC-05 (DecisionId imutavel).
    /// </summary>
    public V4MacroReplanOutcome TryHandleV4MacroReplan(
        TacticalPlan plan,
        List<CCSPlayerController> trBots,
        string currentSite,
        string replanReason,
        int confirmedEnemiesCurrentSite,
        int confirmedEnemiesOtherSite,
        bool c4AvailableAndReachable,
        float roundTimeRemaining)
    {
        string normCur = string.Equals(currentSite, "B", StringComparison.OrdinalIgnoreCase) ? "B" : "A";
        if (_hasPivotedThisRound)
        {
            return new V4MacroReplanOutcome(false, TrContextualPivotAction.CONTINUE_EXECUTE, normCur, normCur, plan.TacticRevision, "ALREADY_PIVOTED_THIS_ROUND", 0);
        }

        var aliveTrs = trBots.Where(b => b != null && b.IsValid && b.PawnIsAlive).ToList();
        if (aliveTrs.Count == 0)
        {
            return new V4MacroReplanOutcome(false, TrContextualPivotAction.ABORT_UNSAFE_EXECUTE, normCur, normCur, plan.TacticRevision, "NO_ALIVE_TRS", 0);
        }

        string otherSite = normCur == "A" ? "B" : "A";
        int smokes = 0, flashes = 0, molotovs = 0;
        bool entryAlive = false;
        float pivotTravelSeconds = 18.0f;
        var otherCenter = ResolveBombsiteCenter(otherSite, _mapProfileManager);
        foreach (var b in aliveTrs)
        {
            if (_roleManager.GetBotRole(b) == BotRole.EntryFragger) entryAlive = true;
            if (BotLocomotionDriver.HasC4(b))
            {
                var bp = b.PlayerPawn.Value?.AbsOrigin;
                if (bp != null)
                {
                    float dist = MathF.Sqrt((bp.X - otherCenter.X) * (bp.X - otherCenter.X) + (bp.Y - otherCenter.Y) * (bp.Y - otherCenter.Y));
                    pivotTravelSeconds = Math.Clamp(dist / 215.0f, 8.0f, 35.0f);
                }
            }
            try
            {
                var weps = b.PlayerPawn.Value?.WeaponServices?.MyWeapons;
                if (weps != null)
                {
                    foreach (var w in weps)
                    {
                        string dn = w.Value?.DesignerName ?? string.Empty;
                        if (dn.Contains("smokegrenade", StringComparison.OrdinalIgnoreCase)) smokes++;
                        else if (dn.Contains("flashbang", StringComparison.OrdinalIgnoreCase)) flashes++;
                        else if (dn.Contains("molotov", StringComparison.OrdinalIgnoreCase) || dn.Contains("incgrenade", StringComparison.OrdinalIgnoreCase)) molotovs++;
                    }
                }
            }
            catch { }
        }

        bool smokeConfirmed = plan.ExecuteCoordination != null &&
            (plan.ExecuteCoordination.TacticalEffectConfirmedAt.HasValue || plan.ExecuteCoordination.SmokeDetonatedAt.HasValue);
        bool smokeInFlight = plan.ExecuteCoordination != null && !smokeConfirmed &&
            (plan.ExecuteCoordination.SmokeThrownAt.HasValue || plan.ExecuteCoordination.SmokeRequestedAt.HasValue);
        int seed = HashCode.Combine(plan.TacticRevision, Server.TickCount / 64, normCur, replanReason);

        var decision = EvaluateContextualPivot(BuildV4MacroReplanInput(
            normCur, roundTimeRemaining, aliveTrs.Count, smokes, flashes, molotovs,
            confirmedEnemiesCurrentSite, confirmedEnemiesOtherSite, c4AvailableAndReachable,
            entryAlive, pivotTravelSeconds, smokeConfirmed, smokeInFlight, seed));

        var iglBot = aliveTrs[0];
        string iglName = iglBot.PlayerName ?? "IGL";
        string fullReason = $"V4:{replanReason} [{decision.Reason}]";
        string newSite = normCur;

        switch (decision.Action)
        {
            case TrContextualPivotAction.PIVOT_OTHER_SITE:
                _hasPivotedThisRound = true;
                newSite = otherSite;
                ExecuteHardPivotSilent(iglBot, iglName, plan, aliveTrs, otherSite, fullReason, "V4AdaptOrReplan");
                break;
            case TrContextualPivotAction.ADAPT_SLOW_CLEAR:
                _hasPivotedThisRound = true;
                ExecuteResetToDefault(iglBot, iglName, plan, aliveTrs, normCur, fullReason, "V4AdaptOrReplan");
                break;
            case TrContextualPivotAction.WAIT_FOR_COVERAGE:
                _hasPivotedThisRound = true;
                ExecuteHoldAndReExecute(iglBot, iglName, plan, aliveTrs, normCur, fullReason, "V4AdaptOrReplan");
                break;
            case TrContextualPivotAction.ABORT_UNSAFE_EXECUTE:
                _hasPivotedThisRound = true;
                ExecuteAbortUnsafeExecute(iglBot, iglName, plan, aliveTrs, normCur, fullReason, "V4AdaptOrReplan");
                break;
            case TrContextualPivotAction.CONTINUE_EXECUTE:
            default:
                _pacingController.TriggerExecute($"V4AdaptContinue:{replanReason}", aliveTrs);
                break;
        }

        TelemetryLogger?.LogEvent("V4_MACRO_REPLAN",
            $"Action={decision.Action} | `{normCur}->{newSite}` | `rev={plan.TacticRevision}` | `reason={fullReason}` | `bots={aliveTrs.Count}` | `confCur={confirmedEnemiesCurrentSite}` | `confOther={confirmedEnemiesOtherSite}`");

        return new V4MacroReplanOutcome(true, decision.Action, normCur, newSite, plan.TacticRevision, fullReason, aliveTrs.Count);
    }

    public void CheckBrickWallOnHeavyUtility(float utilX, float utilY, float utilZ, TacticalPlan plan, List<CCSPlayerController> trBots)
    {
        if (_hasPivotedThisRound) return;
        if (plan.CurrentPhase != RoundPhase.Executing && !_pacingController.IsExecuting) return;

        var utilSec = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(utilX, utilY, utilZ);
        var resolvedSite = MapSiteResolver.ResolveFromTacticIdOrOrder(plan.SelectedTactic, plan.CurrentTargetSite, null, _mapProfileManager);
        string currentSite = resolvedSite == ResolvedSite.B ? "B" : "A";

        if (utilSec.AssociatedBomb.Equals(currentSite, StringComparison.OrdinalIgnoreCase))
        {
            int trsNearBlock = trBots.Count(b => b.PawnIsAlive && b.PlayerPawn.Value?.AbsOrigin != null &&
                (b.PlayerPawn.Value.AbsOrigin - new Vector(utilX, utilY, utilZ)).Length() <= 650.0f);

            if (trsNearBlock >= 2)
            {
                TriggerBrickWallPivot(plan, trBots, $"Paredão de utilitárias em {utilSec.SectorName} bloqueando Bomb {currentSite}", "HeavyUtilityBlock", activeBlockingUtilities: 1);
            }
        }
    }

    private void TriggerBrickWallPivot(
        TacticalPlan plan,
        List<CCSPlayerController> trBots,
        string reason,
        string triggerEvent,
        int activeBlockingUtilities = 1)
    {
        if (_hasPivotedThisRound) return;

        var aliveTrs = trBots.Where(b => b.PawnIsAlive).ToList();
        if (aliveTrs.Count == 0) return;

        var iglBot = aliveTrs.FirstOrDefault();
        string iglName = iglBot?.PlayerName ?? "IGL";
        var resolvedPivotSite = MapSiteResolver.ResolveFromTacticIdOrOrder(plan.SelectedTactic, plan.CurrentTargetSite, null, _mapProfileManager);
        string currentSite = resolvedPivotSite == ResolvedSite.B ? "B" : "A";
        string otherSite = currentSite == "A" ? "B" : "A";

        int smokes = 0, flashes = 0, molotovs = 0;
        bool entryAlive = false;
        bool c4Reachable = false;
        float pivotTravelSeconds = 18.0f;
        foreach (var b in aliveTrs)
        {
            if (_roleManager.GetBotRole(b) == BotRole.EntryFragger) entryAlive = true;
            if (BotLocomotionDriver.HasC4(b))
            {
                c4Reachable = true;
                var bp = b.PlayerPawn.Value?.AbsOrigin;
                if (bp != null)
                {
                    var otherCenter = ResolveBombsiteCenter(otherSite, _mapProfileManager);
                    float dist = MathF.Sqrt((bp.X - otherCenter.X) * (bp.X - otherCenter.X) + (bp.Y - otherCenter.Y) * (bp.Y - otherCenter.Y));
                    pivotTravelSeconds = Math.Clamp(dist / 215.0f, 8.0f, 35.0f);
                }
            }
            try
            {
                var weps = b.PlayerPawn.Value?.WeaponServices?.MyWeapons;
                if (weps != null)
                {
                    foreach (var w in weps)
                    {
                        string dn = w.Value?.DesignerName ?? string.Empty;
                        if (dn.Contains("smokegrenade", StringComparison.OrdinalIgnoreCase)) smokes++;
                        else if (dn.Contains("flashbang", StringComparison.OrdinalIgnoreCase)) flashes++;
                        else if (dn.Contains("molotov", StringComparison.OrdinalIgnoreCase) || dn.Contains("incgrenade", StringComparison.OrdinalIgnoreCase)) molotovs++;
                    }
                }
            }
            catch { }
        }

        bool smokeConfirmed = plan.ExecuteCoordination != null &&
            (plan.ExecuteCoordination.TacticalEffectConfirmedAt.HasValue || plan.ExecuteCoordination.SmokeDetonatedAt.HasValue);
        bool smokeInFlight = plan.ExecuteCoordination != null && !smokeConfirmed &&
            (plan.ExecuteCoordination.SmokeThrownAt.HasValue || plan.ExecuteCoordination.SmokeRequestedAt.HasValue);
        float timeRem = _locomotionDriver.RoundTimeRemaining;
        float pressureCur = Math.Clamp(0.25f * activeBlockingUtilities + (entryAlive ? 0f : 0.25f), 0f, 1f);
        float pressureOther = 0.20f;
        bool hasMidOrMapControl = aliveTrs.Count >= 3;
        int seed = HashCode.Combine(plan.TacticRevision, Server.TickCount / 64, currentSite);

        var decision = EvaluateContextualPivot(new TrPivotDecisionInput(
            CurrentTargetSite: currentSite,
            RoundTimeRemainingSeconds: timeRem,
            AliveTrCount: aliveTrs.Count,
            RemainingTeamSmokes: smokes,
            RemainingTeamFlashes: flashes,
            RemainingTeamMolotovs: molotovs,
            CriticalSmokeCoverageConfirmed: smokeConfirmed,
            CriticalSmokeInFlightOrQueued: smokeInFlight,
            PerceivedEnemyPressureCurrentSite: pressureCur,
            PerceivedEnemyPressureOtherSite: pressureOther,
            ActiveBlockingUtilitiesAtChoke: activeBlockingUtilities,
            HasMapControlForOtherSitePivot: hasMidOrMapControl,
            EstimatedPivotTravelSecondsToOtherSite: pivotTravelSeconds,
            EntryAlive: entryAlive,
            ViableTraderAvailable: aliveTrs.Count >= 2,
            C4AvailableAndReachable: c4Reachable,
            HumanExplicitOrder: null,
            DeterministicSeed: seed));

        if (decision.Action == TrContextualPivotAction.CONTINUE_EXECUTE)
        {
            TelemetryLogger?.LogEvent("PIVOT TÁTICO TR",
                $"Brick Wall avaliado em Bomb {currentSite}: `CONTINUE_EXECUTE` (não pivotou) | `reason={decision.Reason}` | `smokes={smokes}` | `time={timeRem:F1}s`.");
            return;
        }

        _hasPivotedThisRound = true;
        switch (decision.Action)
        {
            case TrContextualPivotAction.WAIT_FOR_COVERAGE:
                ExecuteHoldAndReExecute(iglBot, iglName, plan, aliveTrs, currentSite, $"{reason} [{decision.Reason}]", triggerEvent);
                break;
            case TrContextualPivotAction.ADAPT_SLOW_CLEAR:
                ExecuteResetToDefault(iglBot, iglName, plan, aliveTrs, currentSite, $"{reason} [{decision.Reason}]", triggerEvent);
                break;
            case TrContextualPivotAction.PIVOT_OTHER_SITE:
                ExecuteHardPivotSilent(iglBot, iglName, plan, aliveTrs, otherSite, $"{reason} [{decision.Reason}]", triggerEvent);
                break;
            case TrContextualPivotAction.ABORT_UNSAFE_EXECUTE:
                ExecuteAbortUnsafeExecute(iglBot, iglName, plan, aliveTrs, currentSite, $"{reason} [{decision.Reason}]", triggerEvent);
                break;
        }
    }

    private void ExecuteAbortUnsafeExecute(
        CCSPlayerController? iglBot,
        string iglName,
        TacticalPlan plan,
        List<CCSPlayerController> aliveTrs,
        string currentSite,
        string reason,
        string triggerEvent)
    {
        string newTactic = $"Abort Unsafe Execute -> Save/Regroup (Ex-Bomb {currentSite})";
        plan.ApplyPivotRevision(
            newTacticName: newTactic,
            newTargetSite: currentSite,
            changeReason: reason,
            triggeringEvent: triggerEvent,
            gameTick: Server.TickCount,
            roundTime: TelemetryLogger?.GetRoundClockFormatted() ?? "00:35",
            confidence: 0.82f);

        UtilityAndClockCoordinator.PrintTeamChatAndRadio(
            iglBot,
            CsTeam.Terrorist,
            iglName,
            "Execução inviável sem utilitária/entrada! Recua e preserva equipamento!",
            "fallback");

        TelemetryLogger?.LogEvent("PIVOT TÁTICO TR",
            $"Brick Wall em Bomb {currentSite}: `ABORT_UNSAFE_EXECUTE` | `rev={plan.TacticRevision}` | `motivo={reason}`.");

        foreach (var bot in aliveTrs)
        {
            var role = _roleManager.GetBotRole(bot);
            if (role != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role.Value), out var order))
            {
                order.Stance = EngagementStance.PASSIVE_HOLD;
                var fallbackSpot = _mapProfileManager.GetSpotById(order.FallbackSpotId)
                    ?? _mapProfileManager.GetSpotById(order.StagingSpotId);
                if (fallbackSpot != null)
                {
                    _locomotionDriver.NavigateToSpot(bot, fallbackSpot, hurry: false, EngagementStance.PASSIVE_HOLD);
                }
            }
        }
    }

    private void ExecuteHoldAndReExecute(
        CCSPlayerController? iglBot,
        string iglName,
        TacticalPlan plan,
        List<CCSPlayerController> aliveTrs,
        string currentSite,
        string reason,
        string triggerEvent)
    {
        string newTactic = $"Hold & Re-Execute Bomb {currentSite}";
        plan.ApplyPivotRevision(
            newTacticName: newTactic,
            newTargetSite: currentSite,
            changeReason: reason,
            triggeringEvent: triggerEvent,
            gameTick: Server.TickCount,
            roundTime: TelemetryLogger?.GetRoundClockFormatted() ?? "01:00",
            confidence: 0.80f);

        UtilityAndClockCoordinator.PrintTeamChatAndRadio(
            iglBot,
            CsTeam.Terrorist,
            iglName,
            "Muitas granadas! Segura no safe, marca avanço e espera a fumaça abrir pra repicar!",
            "holdpos");

        TelemetryLogger?.LogEvent("PIVOT TÁTICO TR",
            $"Brick Wall em Bomb {currentSite}: `HOLD_AND_RE_EXECUTE` | `rev={plan.TacticRevision}` | `initial={plan.InitialTactic}` -> `current={plan.CurrentTactic}` | `motivo={reason}`.");

        foreach (var bot in aliveTrs)
        {
            var role = _roleManager.GetBotRole(bot);
            if (role != null && plan.BotOrders.TryGetValue(RoleManager.GetOrderKey(role.Value), out var order))
            {
                order.Stance = EngagementStance.PASSIVE_HOLD;
                var stagingSpot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                if (stagingSpot != null)
                {
                    _locomotionDriver.NavigateToSpot(bot, stagingSpot, hurry: false, EngagementStance.PASSIVE_HOLD);
                }
            }
        }

        _plugin.AddRoundTimer(16.0f, () =>
        {
            var currentAlive = aliveTrs.Where(b => b.IsValid && b.PawnIsAlive).ToList();
            if (currentAlive.Count > 0 && !plan.IsTacticalSaveActive)
            {
                var speaker = currentAlive.FirstOrDefault();
                UtilityAndClockCoordinator.PrintTeamChatAndRadio(
                    speaker,
                    CsTeam.Terrorist,
                    speaker?.PlayerName ?? "IGL",
                    "Fumaça abriu! Bora repicar o bomb agora, avanço total!",
                    "go");
                _pacingController.TriggerExecute("Repique coordenado pós-utilitárias", currentAlive);
            }
        });
    }

    private void ExecuteResetToDefault(
        CCSPlayerController? iglBot,
        string iglName,
        TacticalPlan plan,
        List<CCSPlayerController> aliveTrs,
        string currentSite,
        string reason,
        string triggerEvent)
    {
        string newTactic = $"Reset Default & Pick (Ex-Bomb {currentSite})";
        plan.ApplyPivotRevision(
            newTacticName: newTactic,
            newTargetSite: currentSite,
            changeReason: reason,
            triggeringEvent: triggerEvent,
            gameTick: Server.TickCount,
            roundTime: TelemetryLogger?.GetRoundClockFormatted() ?? "01:00",
            confidence: 0.78f);

        UtilityAndClockCoordinator.PrintTeamChatAndRadio(
            iglBot,
            CsTeam.Terrorist,
            iglName,
            "O bomb tá intransponível, recua geral e vamo jogar padrão buscando kill solto!",
            "fallback");

        TelemetryLogger?.LogEvent("PIVOT TÁTICO TR",
            $"Brick Wall em Bomb {currentSite}: `RESET_TO_DEFAULT` | `rev={plan.TacticRevision}` | `initial={plan.InitialTactic}` -> `current={plan.CurrentTactic}` | `motivo={reason}`.");

        plan.CurrentPhase = RoundPhase.Staging;
        plan.RoundTempo = RoundTempo.SLOW_DEFAULT;

        string[] neutralSectors = { "Mid", "Bombsite A", "Bombsite B" };
        int idx = 0;
        foreach (var bot in aliveTrs)
        {
            string sec = neutralSectors[idx % neutralSectors.Length];
            idx++;
            var spot = _mapProfileManager.GetSpotsForSector(sec, "TR").FirstOrDefault();
            if (spot != null)
            {
                _locomotionDriver.NavigateToSpot(bot, spot, hurry: false, EngagementStance.JIGGLE_INFO);
            }
        }
    }

    private void ExecuteHardPivotSilent(
        CCSPlayerController? iglBot,
        string iglName,
        TacticalPlan plan,
        List<CCSPlayerController> aliveTrs,
        string otherSite,
        string reason,
        string triggerEvent)
    {
        string newTactic = $"Hard Pivot Silencioso -> Bomb {otherSite}";
        plan.ApplyPivotRevision(
            newTacticName: newTactic,
            newTargetSite: otherSite,
            changeReason: reason,
            triggeringEvent: triggerEvent,
            gameTick: Server.TickCount,
            roundTime: TelemetryLogger?.GetRoundClockFormatted() ?? "01:00",
            confidence: 0.85f);

        UtilityAndClockCoordinator.PrintTeamChatAndRadio(
            iglBot,
            CsTeam.Terrorist,
            iglName,
            $"Esquece esse bomb! Vira tudo pro Bomb {otherSite} no Shift!",
            "go");

        TelemetryLogger?.LogEvent("PIVOT TÁTICO TR",
            $"Brick Wall: `HARD_PIVOT_SILENT` para Bomb {otherSite} | `rev={plan.TacticRevision}` | `initial={plan.InitialTactic}` -> `current={plan.CurrentTactic}` | `motivo={reason}`.");

        string targetSector = otherSite == "B" ? "Bombsite B" : "Bombsite A";
        foreach (var bot in aliveTrs)
        {
            _midRoundAdapter.ApplyAction(bot, MidRoundAction.ROTATE_SILENT, targetSector);
        }
    }

    // ==============================================================================
    // 2. Oportunismo do Lurker com Validação Real de Bombsite (Bug 6)
    // ==============================================================================
    public void CheckLurkerSiteClearance(CCSPlayerController killer, CCSPlayerController victim, TacticalPlan plan, List<CCSPlayerController> trBots)
    {
        if (killer.Team != CsTeam.Terrorist || victim.Team != CsTeam.CounterTerrorist) return;

        var killerPawn = killer.PlayerPawn.Value;
        if (killerPawn?.AbsOrigin == null) return;

        string? placeName = null;
        bool inBombZone = false;
        try { placeName = killerPawn.LastPlaceName; } catch { }
        try { inBombZone = killerPawn.InBombZone; } catch { }

        var killerSec = CsBotManager.Domain.Maps.SectorClassifierRegistry.Active.Classify(
            killerPawn.AbsOrigin.X,
            killerPawn.AbsOrigin.Y,
            killerPawn.AbsOrigin.Z,
            placeName,
            inBombZone);

        // Só agenda verificação de "Bomb Limpo" se o killer estiver de fato no Bomb A ou Bomb B
        if (killerSec.AssociatedBomb == "A" || killerSec.AssociatedBomb == "B")
        {
            string bombCandidate = killerSec.AssociatedBomb;
            _pendingLurkerChecks[killer.Slot] = (
                Server.CurrentTime,
                bombCandidate,
                new Vector(killerPawn.AbsOrigin.X, killerPawn.AbsOrigin.Y, killerPawn.AbsOrigin.Z));

            float waitSeconds = Math.Max(2.2f, Config.BombsiteClearMinDwellSeconds + 0.2f);
            _plugin.AddRoundTimer(waitSeconds, () =>
            {
                ValidateLurkerClearance(killer, bombCandidate, plan, trBots);
            });
        }
    }

    private void ValidateLurkerClearance(CCSPlayerController lurker, string clearedBomb, TacticalPlan plan, List<CCSPlayerController> trBots)
    {
        if (!lurker.IsValid || !lurker.PawnIsAlive || lurker.PlayerPawn.Value?.AbsOrigin == null) return;
        if (!_pendingLurkerChecks.TryGetValue(lurker.Slot, out var checkInfo)) return;

        float now = Server.CurrentTime;
        float dwellSeconds = now - checkInfo.KillTime;
        float lastDmg = _lastDamageTimeBySlot.GetValueOrDefault(lurker.Slot, -100.0f);
        float timeSinceDamage = now - lastDmg;

        var lurkerPawn = lurker.PlayerPawn.Value;
        var lurkerPos = lurkerPawn.AbsOrigin!;
        string? nativePlace = null;
        bool inBombZone = false;
        try { nativePlace = lurkerPawn.LastPlaceName; } catch { }
        try { inBombZone = lurkerPawn.InBombZone; } catch { }

        var allPlayers = Utilities.GetPlayers();
        int nearbyEnemies = allPlayers
            .Count(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist &&
                        p.PlayerPawn.Value?.AbsOrigin != null &&
                        (p.PlayerPawn.Value.AbsOrigin - lurkerPos).Length() <= 800.0f);

        var eval = EvaluateSiteClearance(
            botX: lurkerPos.X,
            botY: lurkerPos.Y,
            botZ: lurkerPos.Z,
            nativeLastPlaceName: nativePlace,
            inBombZoneFlag: inBombZone,
            claimedBombSite: clearedBomb,
            dwellSeconds: dwellSeconds,
            timeSinceLastDamageSeconds: timeSinceDamage,
            nearbyEnemiesCount: nearbyEnemies,
            config: Config);

        if (!eval.IsCleared)
        {
            TelemetryLogger?.LogEvent("PIVOT TÁTICO TR - REJEITADO",
                $"Declaração de `SITE CLEAR` em `Bomb {clearedBomb}` por **{lurker.PlayerName}** rejeitada: `{eval.RejectionReason}` (`setor_atual={eval.ClaimantSector}`, `dwell={eval.DwellSeconds:F1}s`, `inimigos_proximos={eval.NearbyEnemiesCount}`).");
            return;
        }

        _hasPivotedThisRound = true;
        string newTactic = $"Convergência C4 -> Bomb {clearedBomb} Limpo por {lurker.PlayerName}";
        plan.ApplyPivotRevision(
            newTacticName: newTactic,
            newTargetSite: clearedBomb,
            changeReason: $"Lurker {lurker.PlayerName} confirmed Bomb {clearedBomb} clear (dwell={eval.DwellSeconds:F1}s, conf={eval.Confidence:F2})",
            triggeringEvent: "LurkerSiteClearance",
            gameTick: Server.TickCount,
            roundTime: TelemetryLogger?.GetRoundClockFormatted() ?? "01:00",
            confidence: eval.Confidence);

        UtilityAndClockCoordinator.PrintTeamChatAndRadio(
            lurker,
            CsTeam.Terrorist,
            lurker.PlayerName,
            $"Limpei o Bomb {clearedBomb} ({eval.ClaimantSector}) e tá livre! Traz a C4 rápido, tô marcando a rotação!",
            "sectorclear");

        TelemetryLogger?.LogEvent("PIVOT TÁTICO TR",
            $"Lurker (**{lurker.PlayerName}**, setor=`{eval.ClaimantSector}`, `in_plant_zone={eval.InsidePlantPerimeter}`, `dwell={eval.DwellSeconds:F1}s`, `conf={eval.Confidence:F2}`) confirmou **Bomb {clearedBomb} limpo** | `rev={plan.TacticRevision}` | `initial={plan.InitialTactic}` -> `current={plan.CurrentTactic}`.");

        var retakeHoldSpot = _mapProfileManager.GetSpotsForSector(clearedBomb == "B" ? "Bombsite B" : "Bombsite A", "TR").FirstOrDefault();
        if (retakeHoldSpot != null)
        {
            _locomotionDriver.NavigateToSpot(lurker, retakeHoldSpot, hurry: false, EngagementStance.PASSIVE_HOLD);
        }

        string targetSector = clearedBomb == "B" ? "Bombsite B" : "Bombsite A";
        foreach (var bot in trBots.Where(b => b.PawnIsAlive && b.Slot != lurker.Slot))
        {
            _locomotionDriver.HoldPosition(bot, 0.15f);
            _midRoundAdapter.ApplyAction(bot, MidRoundAction.RUSH_TRADE, targetSector);
        }
    }

    // ==============================================================================
    // 3. Conversão de Pick em Execução Sem Hardcode (Bug 6)
    // ==============================================================================
    public void CheckMidRoundExploitPick(CCSPlayerController killer, CCSPlayerController victim, TacticalPlan plan, List<CCSPlayerController> trBots)
    {
        if (_hasTriggeredFirstKillExploit) return;
        if (killer.Team != CsTeam.Terrorist || victim.Team != CsTeam.CounterTerrorist) return;

        if (plan.RoundTempo != RoundTempo.SLOW_DEFAULT && plan.CurrentPhase != RoundPhase.Staging) return;

        var allPlayers = Utilities.GetPlayers();
        int deadCts = allPlayers.Count(p => p != null && p.IsValid && !p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist);
        if (deadCts != 1) return;

        _hasTriggeredFirstKillExploit = true;

        var killerPawn = killer.PlayerPawn.Value;
        var victimPawn = victim.PlayerPawn.Value;
        if (killerPawn?.AbsOrigin == null || victimPawn?.AbsOrigin == null) return;

        var aliveTrs = trBots.Where(b => b.PawnIsAlive).ToList();
        var aliveCts = allPlayers.Count(p => p != null && p.IsValid && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist);
        var c4Carrier = aliveTrs.FirstOrDefault(b => BotLocomotionDriver.HasC4(b)) ?? killer;
        var c4Origin = c4Carrier.PlayerPawn.Value?.AbsOrigin ?? killerPawn.AbsOrigin;

        string? killerPlace = null, victimPlace = null, c4Place = null;
        try { killerPlace = killerPawn.LastPlaceName; } catch { }
        try { victimPlace = victimPawn.LastPlaceName; } catch { }
        try { c4Place = c4Carrier.PlayerPawn.Value?.LastPlaceName; } catch { }

        var ctx = ResolveFirstKillExploitContext(
            killerName: killer.PlayerName,
            killerX: killerPawn.AbsOrigin.X, killerY: killerPawn.AbsOrigin.Y, killerZ: killerPawn.AbsOrigin.Z, killerNativePlace: killerPlace,
            victimName: victim.PlayerName,
            victimX: victimPawn.AbsOrigin.X, victimY: victimPawn.AbsOrigin.Y, victimZ: victimPawn.AbsOrigin.Z, victimNativePlace: victimPlace,
            bombCarrierName: c4Carrier.PlayerName,
            c4X: c4Origin.X, c4Y: c4Origin.Y, c4Z: c4Origin.Z, c4NativePlace: c4Place,
            aliveTrCount: aliveTrs.Count,
            aliveCtCount: aliveCts,
            roundTimeRemaining: _locomotionDriver.RoundTimeRemaining,
            currentTargetSite: plan.CurrentTargetSite,
            mapProfileManager: _mapProfileManager);

        plan.ApplyPivotRevision(
            newTacticName: ctx.SelectedTacticName,
            newTargetSite: ctx.SelectedTargetSite,
            changeReason: $"First Kill by {ctx.KillerName} ({ctx.KillerSector}) on {ctx.VictimName} ({ctx.VictimSector}); C4 with {ctx.BombCarrierName} in {ctx.BombCarrierSector}",
            triggeringEvent: "FirstKillMidRoundExploit",
            gameTick: Server.TickCount,
            roundTime: TelemetryLogger?.GetRoundClockFormatted() ?? "01:15",
            confidence: ctx.Confidence);

        var iglBot = aliveTrs.FirstOrDefault();
        string iglName = iglBot?.PlayerName ?? "IGL";

        UtilityAndClockCoordinator.PrintTeamChatAndRadio(
            iglBot,
            CsTeam.Terrorist,
            iglName,
            $"First kill em {ctx.VictimSector}! C4 em {ctx.BombCarrierSector}, junta todo mundo e Executa Bomb {ctx.SelectedTargetSite} agora!",
            "go");

        TelemetryLogger?.LogEvent("PIVOT TÁTICO TR",
            $"First Kill conquistado por **{ctx.KillerName}** (`setor_killer={ctx.KillerSector}`) sobre **{ctx.VictimName}** (`setor_vitima={ctx.VictimSector}`) | C4: **{ctx.BombCarrierName}** (`setor_c4={ctx.BombCarrierSector}`, `distA={ctx.DistanceC4ToSiteA2D:F0}u`, `distB={ctx.DistanceC4ToSiteB2D:F0}u`) | Vivos: `{ctx.AliveTrCount}v{ctx.AliveCtCount}` | Transição imediata `rev={plan.TacticRevision}`: `{plan.InitialTactic}` -> `{plan.CurrentTactic}` (Alvo: **Bomb {ctx.SelectedTargetSite}**, `conf={ctx.Confidence:F2}`).");

        _pacingController.TriggerExecute($"Pick de abertura em {ctx.VictimSector} -> Bomb {ctx.SelectedTargetSite}", aliveTrs);
    }
}
