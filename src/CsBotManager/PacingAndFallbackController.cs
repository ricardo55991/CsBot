using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Timers;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Tactics;
using CsBotManager.Utility;

using CsTimer = CounterStrikeSharp.API.Modules.Timers.Timer;

namespace CsBotManager;

public class PacingAndFallbackController
{
    private readonly CsBotManagerPlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly RoleManager _roleManager;
    private readonly BotLocomotionDriver _locomotionDriver;

    private TacticalPlan? _currentPlan;
    private CsTimer? _stagingTimer;
    private CsTimer? _execSyncTimer;
    private float _lastExecuteFlashWarningAt = -999f;
    private float _executeFlashWarningSentAt = -999f;
    private float _lastExecuteHeAttemptAt = -999f;
    private float _lastExecuteMolotovAttemptAt = -999f;
    private bool _executeHeDispatchedThisRound;
    private bool _executeMolotovDispatchedThisRound;
    private float _lastExecuteSmokeRetryAt = -999f;
    private int _executeSmokeRetryCount;
    private float _lastExecuteSupportTickAt = -999f;
    private readonly HashSet<int> _failedExecuteFlashSlots = new();
    private const int MaxCoordinatedFlashAttempts = 2;
    private float _stagingTimeRemaining = 0.0f;
    private bool _isExecuting = false;
    private readonly Random _random = new();
    private readonly HashSet<string> _missingCoverageReportedKeys = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<MissingCoverageEvent> _missingCoverageEvents = new();
    private readonly HashSet<int> _stagingReachedBots = new();
    private readonly Dictionary<int, (TacticalSpot StagingSpot, TacticalSpot ExecuteSpot)> _fastContactCorridorTargets = new();
    private readonly List<CCSPlayerController> _fastContactTeamBots = new();
    private float _fastContactStartedAt = -1f;
    private bool _isFastContactCorridorActive = false;
    public TacticalUtilityTuningConfig Tuning { get; set; } = TacticalUtilityTuningConfig.Default;

    public IReadOnlyCollection<int> StagingReachedBots => _stagingReachedBots;
    public bool HasBotReachedStaging(int slot) => _stagingReachedBots.Contains(slot);

    public enum FastContactCorridorAction
    {
        NavigateToStaging = 0,
        AdvanceToExecute = 1
    }

    public static FastContactCorridorAction EvaluateFastContactCorridorProgression(
        float botX,
        float botY,
        float stagingX,
        float stagingY,
        float execX,
        float execY,
        bool alreadyReachedStaging,
        float elapsedSeconds,
        float safetyTimeoutSeconds,
        float stagingArrivalRadius = 140.0f)
    {
        if (alreadyReachedStaging)
        {
            return FastContactCorridorAction.AdvanceToExecute;
        }

        float distToStaging = MathF.Sqrt((stagingX - botX) * (stagingX - botX) + (stagingY - botY) * (stagingY - botY));
        if (distToStaging <= stagingArrivalRadius)
        {
            return FastContactCorridorAction.AdvanceToExecute;
        }

        float distBotToExec = MathF.Sqrt((execX - botX) * (execX - botX) + (execY - botY) * (execY - botY));
        float distStagingToExec = MathF.Sqrt((execX - stagingX) * (execX - stagingX) + (execY - stagingY) * (execY - stagingY));
        if (distBotToExec < distStagingToExec && distToStaging <= stagingArrivalRadius * 1.8f)
        {
            return FastContactCorridorAction.AdvanceToExecute;
        }

        if (elapsedSeconds >= safetyTimeoutSeconds)
        {
            return FastContactCorridorAction.AdvanceToExecute;
        }

        return FastContactCorridorAction.NavigateToStaging;
    }

    private enum CoordinatedFlashDispatchResult
    {
        WaitingWarning = 0,
        Accepted = 1,
        Failed = 2
    }

    /// <summary>
    /// UTL-01: Seleciona deterministicamente o melhor suporte TR para flash coordenada,
    /// priorizando posição atrás de cobertura sólida e distância ótima [350u..720u].
    /// </summary>
    public static int? SelectBestCoordinatedFlasherSlot(
        IEnumerable<(int Slot, float Dist2D, bool BehindCover, bool LaunchRayClear)> candidates,
        IReadOnlySet<int> excludedSlots)
    {
        int? bestSlot = null;
        float bestScore = float.MinValue;
        foreach (var c in candidates)
        {
            if (excludedSlots.Contains(c.Slot)) continue;
            if (c.Dist2D < 240.0f || c.Dist2D > 860.0f) continue;
            float score = 0f;
            if (c.BehindCover) score += 100f;
            if (c.LaunchRayClear) score += 50f;
            // Distância ótima de pop-flash coordenada: 350u..720u
            if (c.Dist2D >= 350.0f && c.Dist2D <= 720.0f) score += 25f;
            else score -= MathF.Abs(c.Dist2D - 535.0f) * 0.05f;
            score -= MathF.Abs(c.Dist2D - 535.0f) * 0.01f;
            if (score > bestScore || (MathF.Abs(score - bestScore) < 1e-3f && c.Slot < (bestSlot ?? int.MaxValue)))
            {
                bestScore = score;
                bestSlot = c.Slot;
            }
        }
        return bestSlot;
    }

    private int? PickCoordinatedFlasherSlot(
        IReadOnlyList<CCSPlayerController> aliveAll,
        int entrySlot,
        IReadOnlyCollection<int> smokeSlots,
        float targetX,
        float targetY,
        float targetZ)
    {
        var wallFn = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion;
        var launchFn = _locomotionDriver.UtilityTaskCoordinator.TryCheckContextualLaunchRayBlocked;
        var cands = new List<(int Slot, float Dist2D, bool BehindCover, bool LaunchRayClear)>();
        foreach (var b in aliveAll)
        {
            if (b == null || !b.IsValid || !b.PawnIsAlive) continue;
            if (BotLocomotionDriver.HasC4(b)) continue;
            if (b.Slot == entrySlot || smokeSlots.Contains(b.Slot)) continue;
            if (_failedExecuteFlashSlots.Contains(b.Slot)) continue;
            if (_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot)) continue;
            if (_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _)) continue;
            if (!_locomotionDriver.CanExternalWriterModifyWeapon(b.Slot, "BOT_LOCOMOTION_THROW_GRENADE", false)) continue;
            if (b.PlayerPawn.Value?.Bot?.IsEnemyVisible == true) continue;
            if (!BotLocomotionDriver.HasUtilityDefIndexInInventory(b, 43)) continue;
            var p = b.PlayerPawn.Value?.AbsOrigin;
            if (p == null) continue;
            float d2 = MathF.Sqrt((p.X - targetX) * (p.X - targetX) + (p.Y - targetY) * (p.Y - targetY));
            bool behindCover = !UtilityLineupTaskCoordinator.IsContextualFlashThrowerExposedOpenLos(
                p.X, p.Y, p.Z, targetX, targetY, targetZ, wallFn);
            UtilityLineupTaskCoordinator.ComputeContextualParabolicAngles(
                p.X, p.Y, p.Z, targetX, targetY, targetZ, out float yaw, out float pitch, out _, out _, out _);
            float wp = Math.Clamp(pitch, -38f, 35f) * (MathF.PI / 180f);
            float wy = yaw * (MathF.PI / 180f);
            bool launchClear = launchFn == null || launchFn(
                p.X, p.Y, p.Z + 64f,
                p.X + MathF.Cos(wy) * MathF.Cos(wp) * 140f,
                p.Y + MathF.Sin(wy) * MathF.Cos(wp) * 140f,
                p.Z + 64f - MathF.Sin(wp) * 140f) != true;
            cands.Add((b.Slot, d2, behindCover, launchClear));
        }
        return SelectBestCoordinatedFlasherSlot(cands, _failedExecuteFlashSlots);
    }

    private CoordinatedFlashDispatchResult TryExecuteCoordinatedEntryFlash(
        CCSPlayerController? fBot,
        string flashTargetSector,
        float now)
    {
        if (fBot == null || !fBot.IsValid || !fBot.PawnIsAlive || !BotLocomotionDriver.HasUtilityDefIndexInInventory(fBot, 43))
        {
            _executeFlashWarningSentAt = -999f;
            return CoordinatedFlashDispatchResult.Failed;
        }
        if (!UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget(flashTargetSector, "flashbang", out float fx, out float fy, out float fz, out _))
        {
            _executeFlashWarningSentAt = -999f;
            return CoordinatedFlashDispatchResult.Failed;
        }

        var fOrigin = fBot.PlayerPawn.Value?.AbsOrigin;
        if (fOrigin != null)
        {
            // UTL-01: rejeita imediatamente se exposto em LOS aberta sem desperdiçar 0.35s de pré-aviso
            if (UtilityLineupTaskCoordinator.IsContextualFlashThrowerExposedOpenLos(
                    fOrigin.X, fOrigin.Y, fOrigin.Z, fx, fy, fz,
                    _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion))
            {
                _executeFlashWarningSentAt = -999f;
                return CoordinatedFlashDispatchResult.Failed;
            }
            if (_executeFlashWarningSentAt < 0f || now < _executeFlashWarningSentAt)
            {
                UtilityLineupTaskCoordinator.ComputeContextualParabolicAngles(
                    fOrigin.X, fOrigin.Y, fOrigin.Z, fx, fy, fz,
                    out float yaw, out float pitch, out _, out _, out _);
                var pop = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.PredictFlashPop(
                    fOrigin.X, fOrigin.Y, fOrigin.Z, pitch, yaw, "STAND",
                    fBot.PlayerPawn.Value?.AbsVelocity?.X ?? 0f,
                    fBot.PlayerPawn.Value?.AbsVelocity?.Y ?? 0f,
                    fBot.PlayerPawn.Value?.AbsVelocity?.Z ?? 0f);
                _executeFlashWarningSentAt = now;
                _lastExecuteFlashWarningAt = now;
                _locomotionDriver.UtilityTaskCoordinator.OnContextualFlashWarning?.Invoke(
                    fBot.Slot, fBot.Team, pop.X, pop.Y, pop.Z, pop.FuseSeconds, now, "exec_prewarn");
                return CoordinatedFlashDispatchResult.WaitingWarning;
            }
            if ((now - _executeFlashWarningSentAt) < 0.35f)
            {
                return CoordinatedFlashDispatchResult.WaitingWarning;
            }
        }

        bool accepted = _locomotionDriver.TryThrowUtility(
            fBot, 43, fx, fy, fz, "ExecutePhaseFlash",
            out _, out _, out _, out _);
        _executeFlashWarningSentAt = -999f;
        return accepted ? CoordinatedFlashDispatchResult.Accepted : CoordinatedFlashDispatchResult.Failed;
    }

    public static float EvaluatePostFlashWaitRemaining(float warningAt, float now, float maxWaitSeconds = 2.2f)
    {
        if (warningAt < 0f || now < warningAt) return 0f;
        return MathF.Max(0f, maxWaitSeconds - (now - warningAt));
    }

    private static float SafeCurrentTime()
    {
        try { return Server.CurrentTime; }
        catch { return 0f; }
    }

    public sealed record MissingCoverageEvent(
        float ServerTime,
        string SectorId,
        string UtilityKind,
        string Reason,
        string FallbackAction);

    public IReadOnlyList<MissingCoverageEvent> MissingCoverageEvents => _missingCoverageEvents;

    /// <summary>
    /// T04: Registra ausência definitiva de substituto viável para cobertura crítica (deduplicado por setor/tipo no round)
    /// e aciona adaptação explícita sem deixar a equipe aguardando indefinidamente.
    /// </summary>
    public bool NotifyMissingCoverage(string sectorId, string utilityKind, string reason, float now, long roundId = 1)
    {
        string key = $"{roundId}:{sectorId}:{utilityKind}";
        if (!_missingCoverageReportedKeys.Add(key)) return false;

        string fallback = _isExecuting ? "AdaptEntryWithoutCoverage" : "ReplanOrUseSecondaryOpening";
        _missingCoverageEvents.Add(new MissingCoverageEvent(now, sectorId, utilityKind, reason, fallback));
        NotifyExecuteUtilityFailed(utilityKind, sectorId);
        return true;
    }

    public void ResetMissingCoverageForRound()
    {
        _missingCoverageReportedKeys.Clear();
        _missingCoverageEvents.Clear();
    }

    public float StagingTimeRemaining => _stagingTimeRemaining;
    public bool IsExecuting => _isExecuting;
    public Action<TacticalPlan>? OnExecuteStarted { get; set; }

    public void NotifyExecuteUtilityThrown(int slot, string utilityKind, string sectorId, float now)
    {
        var state = _currentPlan?.ExecuteCoordination;
        if (state == null) return;
        string norm = UtilityLifecycleTracker.NormalizeUtilityKind(utilityKind);
        if (norm == "smoke" && !string.IsNullOrEmpty(sectorId))
        {
            state.AdvanceSmokeStage(sectorId, ExecuteUtilityStage.Thrown, now);
        }
        else if (norm == "flashbang" && (state.EntryFlashSlot == slot || state.EntryFlashSlot < 0))
        {
            state.AdvanceFlashStage(ExecuteUtilityStage.Thrown, now);
        }
    }

    public void NotifyExecuteUtilityDetonated(string utilityKind, string sectorId, bool tacticalEffectConfirmed, float now)
    {
        var state = _currentPlan?.ExecuteCoordination;
        if (state == null) return;
        string norm = UtilityLifecycleTracker.NormalizeUtilityKind(utilityKind);
        if (norm == "smoke" && !string.IsNullOrEmpty(sectorId))
        {
            state.AdvanceSmokeStage(sectorId, tacticalEffectConfirmed ? ExecuteUtilityStage.ActiveCoverage : ExecuteUtilityStage.Detonated, now);
        }
        else if (norm == "flashbang")
        {
            state.AdvanceFlashStage(tacticalEffectConfirmed ? ExecuteUtilityStage.TacticalEffectConfirmed : ExecuteUtilityStage.Detonated, now);
        }
    }

    public void NotifyExecuteUtilityFailed(string utilityKind, string sectorId)
    {
        var state = _currentPlan?.ExecuteCoordination;
        if (state == null) return;
        string norm = UtilityLifecycleTracker.NormalizeUtilityKind(utilityKind);
        if (norm == "smoke" && !string.IsNullOrEmpty(sectorId))
        {
            state.AdvanceSmokeStage(sectorId, ExecuteUtilityStage.Failed);
        }
        else if (norm == "flashbang")
        {
            state.AdvanceFlashStage(ExecuteUtilityStage.Failed, Server.CurrentTime);
        }
    }

    public PacingAndFallbackController(
        CsBotManagerPlugin plugin,
        MapProfileManager mapProfileManager,
        RoleManager roleManager,
        BotLocomotionDriver locomotionDriver)
    {
        _plugin = plugin;
        _mapProfileManager = mapProfileManager;
        _roleManager = roleManager;
        _locomotionDriver = locomotionDriver;
    }

    public void OnRoundFreezeEnd(TacticalPlan plan, List<CCSPlayerController> teamBots, List<CCSPlayerController> enemyBots)
    {
        _currentPlan = plan;
        ResetMissingCoverageForRound();
        _stagingReachedBots.Clear();
        _fastContactCorridorTargets.Clear();
        _fastContactTeamBots.Clear();
        _fastContactStartedAt = -1f;
        _isFastContactCorridorActive = false;
        _stagingTimer?.Kill();
        _stagingTimer = null;

        // V4.2.1: Despacha movimentação física via NavMesh para a equipe adversária (enemyBots)
        // usando o plano oficial do seu próprio time (sem spots aleatórios descasados)
        var enemyPlan = enemyBots.FirstOrDefault()?.Team == CsTeam.Terrorist
            ? (_plugin.CurrentTrPlan ?? plan)
            : (_plugin.CurrentCtPlan ?? plan);

        foreach (var enemyBot in enemyBots)
        {
            if (!enemyBot.IsValid || !enemyBot.PawnIsAlive) continue;
            var role = _roleManager.GetBotRole(enemyBot);
            TacticalSpot? enemySpot = null;
            if (enemyPlan.TryGetOrderForBot(enemyBot.Slot, role, out var order))
            {
                enemySpot = _mapProfileManager.GetSpotById(order.StagingSpotId);
            }
            if (enemySpot == null)
            {
                enemySpot = _roleManager.GetEnemyBotSpot(enemyBot.Slot);
            }
            if (enemySpot != null && !_plugin.IsCtV4ControllingSlot(enemyBot.Slot))
            {
                _locomotionDriver.NavigateToSpot(enemyBot, enemySpot, hurry: false, enemySpot.RecommendedStance);
            }
        }

        // Defensores CT nunca executam fase de Staging -> Execute ofensivo (anti-rush defensivo)
        bool isTeamCtDefense = teamBots.Count > 0 && teamBots.All(b => b.Team == CsTeam.CounterTerrorist);
        if (isTeamCtDefense)
        {
            foreach (var ctBot in teamBots)
            {
                if (!ctBot.IsValid || !ctBot.PawnIsAlive || _plugin.IsCtV4ControllingSlot(ctBot.Slot)) continue;
                var role = _roleManager.GetBotRole(ctBot);
                if (plan.TryGetOrderForBot(ctBot.Slot, role, out var order))
                {
                    var defSpot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                    if (defSpot != null)
                    {
                        _locomotionDriver.NavigateToSpot(ctBot, defSpot, hurry: false, EngagementStance.PASSIVE_HOLD);
                    }
                }
            }
            return;
        }

        if (plan.RoundTempo == RoundTempo.FAST_CONTACT || plan.StagingDurationSeconds <= 0)
        {
            _currentPlan.CurrentPhase = RoundPhase.Executing;
            _isExecuting = true;
            _stagingTimeRemaining = 0.0f;
            _fastContactStartedAt = SafeCurrentTime();
            _fastContactTeamBots.AddRange(teamBots.Where(b => b != null));

            MatchTelemetryLogger.SafePrintToConsole(
                $"[Pacing] FAST CONTACT iniciado para '{plan.PlayId}' ({plan.TacticName}) (progressão obrigatória por corredor StagingSpot -> ExecuteSpot).");

            ApplyFastContactCorridorOrExecute(teamBots);
            return;
        }

        if (enemyPlan != null)
        {
            enemyPlan.CurrentPhase = RoundPhase.Staging;
        }
        _currentPlan.CurrentPhase = RoundPhase.Staging;
        _isExecuting = false;
        _stagingTimeRemaining = plan.StagingDurationSeconds;

        // C-01A: Despacha movimentação física via NavMesh para os bots aliados (teamBots) até seus StagingSpots
        foreach (var bot in teamBots)
        {
            if (!bot.IsValid || !bot.PawnIsAlive) continue;
            // Invariante defensiva: CTs nunca recebem ordem ofensiva de Execute/Rush
            if (bot.Team == CsTeam.CounterTerrorist) continue;
            var role = _roleManager.GetBotRole(bot);
            if (plan.TryGetOrderForBot(bot.Slot, role, out var order))
            {
                var stagingSpot = _mapProfileManager.GetSpotById(order.StagingSpotId);
                if (stagingSpot != null)
                {
                    _locomotionDriver.NavigateToSpot(bot, stagingSpot, hurry: false, order.Stance);
                }
            }
        }

        // Marcação de Costas (Anti-Rush) no TR
        var firstBot = teamBots.FirstOrDefault(b => b.PawnIsAlive);
        if (firstBot != null && firstBot.Team == CsTeam.Terrorist && teamBots.Count >= 2 && _random.Next(100) < 75)
        {
            var flankBot = teamBots.FirstOrDefault(b => _roleManager.GetBotRole(b) == BotRole.Anchor) ?? teamBots.Last();
            var role = _roleManager.GetBotRole(flankBot);
            if (plan.TryGetOrderForBot(flankBot.Slot, role, out var order) && !order.HasBomb)
            {
                order.IsWatchingFlank = true;
                order.Stance = EngagementStance.PASSIVE_HOLD;
                plan.IsFlankCoverActive = true;
                MatchTelemetryLogger.SafePrintToConsole($"[Pacing] {flankBot.PlayerName} designado para segurar costas (Anti-Rush).");
            }
        }

        MatchTelemetryLogger.SafePrintToConsole($"[Pacing] Fase de Staging iniciada ({_stagingTimeRemaining:F0}s).");

        // Loop de verificação a cada 1 segundo (F-006: timer central de round)
        _stagingTimer = _plugin.AddRoundTimer(1.0f, () =>
        {
            _stagingTimeRemaining -= 1.0f;

            if (_stagingTimeRemaining <= 0)
            {
                TriggerExecute("Tempo de Staging concluído", teamBots);
            }
        }, TimerFlags.REPEAT);
    }

    public void TriggerExecute(string reason, List<CCSPlayerController> teamBots)
    {
        if (_isExecuting) return;

        _stagingTimer?.Kill();
        _stagingTimer = null;
        _isExecuting = true;
        _stagingTimeRemaining = 0.0f;

        if (_currentPlan != null)
        {
            _currentPlan.CurrentPhase = RoundPhase.Executing;
            OnExecuteStarted?.Invoke(_currentPlan);

            // Frente C (Ajuste C): sincronização orientada por eventos reais (Requested -> Thrown -> Detonated -> ActiveCoverage -> EntryWindowOpen).
            var execSite = MapSiteResolver.ResolveSiteCodeOnly(_currentPlan.RealTargetSite);
            float roundRem = _locomotionDriver.RoundTimeRemaining;
            var aliveAll = teamBots.Where(b => b != null && b.IsValid && b.PawnIsAlive).ToList();
            string siteCode = execSite == ResolvedSite.B ? "B" : "A";
            float now = Server.CurrentTime;

            var coord = new TrExecuteCoordinationState
            {
                PlanDecisionId = _currentPlan.DecisionId,
                TargetSite = siteCode,
                UtilityCommitStartedAt = now
            };

            // Pareamento explícito Entry + Trader
            var entryBot = _roleManager.GetBotByRole(aliveAll, BotRole.EntryFragger)
                           ?? aliveAll.FirstOrDefault(b => !BotLocomotionDriver.HasC4(b));
            if (entryBot != null)
            {
                coord.EntrySlot = entryBot.Slot;
                var traderBot = aliveAll.FirstOrDefault(b => b.Slot != entryBot.Slot && !BotLocomotionDriver.HasC4(b));
                if (traderBot != null) coord.TraderSlot = traderBot.Slot;
            }

            // Atribuição individual de smokes críticas (lineups REAL_VALIDATED disponíveis para o site) via UtilityViabilityEvaluator
            var criticalSectors = execSite == ResolvedSite.B ? new[] { "mercado" } : new[] { "ct_a" };
            foreach (var sec in criticalSectors)
            {
                var lineup = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e =>
                    e.Enabled && e.DataNature == "REAL_VALIDATED" &&
                    e.Side.Equals("TR", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.UtilityKind, "smoke", StringComparison.OrdinalIgnoreCase) &&
                    string.Equals(e.TargetSectorId, sec, StringComparison.OrdinalIgnoreCase));
                if (lineup == null) continue;

                CCSPlayerController? bestSmoker = null;
                float bestScore = float.MinValue;
                float bestEta = 10.0f;
                var entrySite = MapSiteResolver.ResolveSiteCodeOnly(lineup.TargetSite);

                foreach (var b in aliveAll)
                {
                    if (BotLocomotionDriver.HasC4(b)) continue;
                    if (coord.SmokeThrowerBySector.ContainsValue(b.Slot)) continue;
                    if (_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot)) continue;
                    bool objLocked = _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out string lockReason);
                    bool hasInv = BotLocomotionDriver.HasUtilityDefIndexInInventory(b, 45);
                    var pos = b.PlayerPawn.Value?.AbsOrigin;
                    if (pos == null) continue;
                    var tacCtx = _locomotionDriver.UtilityTaskCoordinator.GetBotTacticalContext?.Invoke(b.Slot) ?? ("", false, false);
                    var candCtx = new UtilityCandidateContext(
                        Slot: b.Slot,
                        BotName: b.PlayerName,
                        Team: b.Team,
                        IsAlive: true,
                        IsEnemyVisible: b.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false,
                        IsTeamControlled: true,
                        HasRequiredUtilityInInventory: hasInv,
                        IsC4Carrier: false,
                        HasActiveUtilityTask: false,
                        WeaponWriterAuthorized: true,
                        IsObjectiveOrLeaseLocked: objLocked,
                        ObjectiveLockReason: lockReason,
                        OriginX: pos.X,
                        OriginY: pos.Y,
                        OriginZ: pos.Z,
                        VelX: b.PlayerPawn.Value?.AbsVelocity?.X ?? 0f,
                        VelY: b.PlayerPawn.Value?.AbsVelocity?.Y ?? 0f,
                        VelZ: b.PlayerPawn.Value?.AbsVelocity?.Z ?? 0f,
                        AssignedSite: tacCtx.AssignedSite,
                        IsAnchorRole: tacCtx.IsAnchor,
                        IsEntryRole: tacCtx.IsEntry,
                        HasSameSiteSubstitute: false);
                    var playCtx = new UtilityPlayContext(
                        UtilityKind: "smoke",
                        WeaponDefIndex: 45,
                        LineupId: lineup.LineupId,
                        TargetSectorId: lineup.TargetSectorId,
                        TargetSite: entrySite,
                        StandX: lineup.ThrowOriginX,
                        StandY: lineup.ThrowOriginY,
                        StandZ: lineup.ThrowOriginZ,
                        PlayDeadlineSeconds: roundRem >= 35.0f ? 14.5f : 10.5f,
                        RoundTimeRemaining: roundRem,
                        IsRetakeOnPlantedSite: false,
                        AllowCrossSitePull: true,
                        IsSectorAlreadyCovered: false,
                        IsLineupOnCooldown: false,
                        HasValidGeometricTarget: true,
                        FlashSafetyApproved: true,
                        FlashSafetyReason: "APPROVED_SAFE");

                    var viability = UtilityViabilityEvaluator.Evaluate(candCtx, playCtx, _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider);
                    if (viability.IsViable && viability.PriorityScore > bestScore)
                    {
                        bestScore = viability.PriorityScore;
                        bestSmoker = b;
                        bestEta = Math.Clamp((viability.EstimatedEtaSeconds ?? 10.0f) + 3.5f, 8.0f, 15.0f);
                    }
                }

                if (bestSmoker != null && _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                        bestSmoker.Slot, lineup, "ExecutePhaseScheduler", out _, out _, out _,
                        navigationTimeoutSeconds: bestEta))
                {
                    coord.SmokeThrowerBySector[sec] = bestSmoker.Slot;
                    coord.AdvanceSmokeStage(sec, ExecuteUtilityStage.Requested, now);
                }
            }

            // Atribui flash de entrada usando seleção inteligente coberta (UTL-01)
            string initFlashTargetSector = execSite == ResolvedSite.B ? "b_site_popflash" : "a_site_popflash";
            bool hasInitFlashTarget = UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget(
                initFlashTargetSector, "flashbang", out float initFx, out float initFy, out float initFz, out _);
            int? chosenFlashSlot = hasInitFlashTarget
                ? PickCoordinatedFlasherSlot(aliveAll, coord.EntrySlot, coord.SmokeThrowerBySector.Values.ToList(), initFx, initFy, initFz)
                : null;
            if (chosenFlashSlot.HasValue)
            {
                coord.EntryFlashSlot = chosenFlashSlot.Value;
                coord.EntryFlashStage = ExecuteUtilityStage.Requested;
            }

            _currentPlan.ExecuteCoordination = coord;

            var execTeamEarly = teamBots.FirstOrDefault()?.Team ?? CsTeam.Terrorist;
            MatchTelemetryLogger.SafePrintToConsole(
                $"[Pacing] EXECUTE {siteCode} ({execTeamEarly}) iniciado ({coord.SmokeStageBySector.Count} smokes solicitadas).");

            _execSyncTimer?.Kill();
            _execSyncTimer = _plugin.AddRoundTimer(0.25f, () =>
            {
                if (_currentPlan?.ExecuteCoordination == null) { _execSyncTimer?.Kill(); return; }
                var st = _currentPlan.ExecuteCoordination;
                if (st.EntryWindowOpened) { _execSyncTimer?.Kill(); return; }

                var curAlive = teamBots.Where(b => b != null && b.IsValid && b.PawnIsAlive).ToList();
                // TAC-03 (Smoke B): reavalia agendamento dinâmico caso os bots tenham acabado de sair do V4 TR e entrado em ETA viável.
                float nowRetry = SafeCurrentTime();
                if (st.SmokeThrowerBySector.Count == 0 &&
                    _executeSmokeRetryCount < 3 &&
                    (nowRetry < _lastExecuteSmokeRetryAt || (nowRetry - _lastExecuteSmokeRetryAt) >= 1.0f))
                {
                    _lastExecuteSmokeRetryAt = nowRetry;
                    _executeSmokeRetryCount++;
                    float retryRem = _locomotionDriver.RoundTimeRemaining;
                    foreach (var secRetry in criticalSectors)
                    {
                        var retryLineup = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e =>
                            e.Enabled && e.DataNature == "REAL_VALIDATED" &&
                            e.Side.Equals("TR", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(e.UtilityKind, "smoke", StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(e.TargetSectorId, secRetry, StringComparison.OrdinalIgnoreCase));
                        if (retryLineup == null) continue;
                        var retrySite = MapSiteResolver.ResolveSiteCodeOnly(retryLineup.TargetSite);
                        CCSPlayerController? rBest = null;
                        float rScore = float.MinValue;
                        float rEta = 10.0f;
                        foreach (var b in curAlive)
                        {
                            if (BotLocomotionDriver.HasC4(b)) continue;
                            if (_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot)) continue;
                            bool objLocked = _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out string lReason);
                            bool hasInv = BotLocomotionDriver.HasUtilityDefIndexInInventory(b, 45);
                            var p = b.PlayerPawn.Value?.AbsOrigin;
                            if (p == null) continue;
                            var tCtx = _locomotionDriver.UtilityTaskCoordinator.GetBotTacticalContext?.Invoke(b.Slot) ?? ("", false, false);
                            var vRes = UtilityViabilityEvaluator.Evaluate(
                                new UtilityCandidateContext(
                                    b.Slot, b.PlayerName, b.Team, true,
                                    b.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false, true,
                                    hasInv, false, false, true, objLocked, lReason,
                                    p.X, p.Y, p.Z,
                                    b.PlayerPawn.Value?.AbsVelocity?.X ?? 0f,
                                    b.PlayerPawn.Value?.AbsVelocity?.Y ?? 0f,
                                    b.PlayerPawn.Value?.AbsVelocity?.Z ?? 0f,
                                    tCtx.AssignedSite, tCtx.IsAnchor, tCtx.IsEntry, false),
                                new UtilityPlayContext(
                                    "smoke", 45, retryLineup.LineupId, retryLineup.TargetSectorId, retrySite,
                                    retryLineup.ThrowOriginX, retryLineup.ThrowOriginY, retryLineup.ThrowOriginZ,
                                    retryRem >= 35.0f ? 14.5f : 10.5f, retryRem,
                                    false, true, false, false, true, true, "APPROVED_SAFE"),
                                _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider);
                            if (vRes.IsViable && vRes.PriorityScore > rScore)
                            {
                                rScore = vRes.PriorityScore;
                                rBest = b;
                                rEta = Math.Clamp((vRes.EstimatedEtaSeconds ?? 10.0f) + 3.5f, 8.0f, 18.0f);
                            }
                        }
                        if (rBest != null && _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                                rBest.Slot, retryLineup, "ExecutePhaseScheduler", out _, out _, out _,
                                navigationTimeoutSeconds: rEta))
                        {
                            st.SmokeThrowerBySector[secRetry] = rBest.Slot;
                            st.AdvanceSmokeStage(secRetry, ExecuteUtilityStage.Requested, nowRetry);
                        }
                    }
                }
                // Reavaliação dinâmica: usa PickCoordinatedFlasherSlot (cobertura, raio livre, !IsEnemyVisible, faixa [240..860]u).
                if (st.EntryFlashSlot < 0 && st.EntryFlashStage == ExecuteUtilityStage.NotAssigned && hasInitFlashTarget)
                {
                    int? dynSlot = PickCoordinatedFlasherSlot(
                        curAlive,
                        st.EntrySlot,
                        st.SmokeThrowerBySector.Values.ToList(),
                        initFx, initFy, initFz);
                    if (dynSlot.HasValue)
                    {
                        st.EntryFlashSlot = dynSlot.Value;
                        st.EntryFlashStage = ExecuteUtilityStage.Requested;
                    }
                }
                bool hasSub = curAlive.Any(b =>
                    !BotLocomotionDriver.HasC4(b) &&
                    !st.SmokeThrowerBySector.ContainsValue(b.Slot) &&
                    BotLocomotionDriver.HasUtilityDefIndexInInventory(b, 45));

                var sync = TrExecuteSyncEvaluator.Evaluate(st, Server.CurrentTime, _locomotionDriver.RoundTimeRemaining, curAlive.Count, hasSub, Tuning);
                switch (sync.Action)
                {
                    case ExecuteSyncAction.HoldUtilityCommit:
                        return;

                    case ExecuteSyncAction.TriggerEntryFlash:
                    {
                        string flashTargetSector = execSite == ResolvedSite.B ? "b_site_popflash" : "a_site_popflash";
                        var fBot = curAlive.FirstOrDefault(b => b.Slot == st.EntryFlashSlot);
                        var res = TryExecuteCoordinatedEntryFlash(fBot, flashTargetSector, Server.CurrentTime);
                        if (res == CoordinatedFlashDispatchResult.Failed)
                        {
                            if (st.EntryFlashSlot >= 0) _failedExecuteFlashSlots.Add(st.EntryFlashSlot);
                            int? retrySlot = (_failedExecuteFlashSlots.Count < MaxCoordinatedFlashAttempts && hasInitFlashTarget)
                                ? PickCoordinatedFlasherSlot(curAlive, st.EntrySlot, st.SmokeThrowerBySector.Values.ToList(), initFx, initFy, initFz)
                                : null;
                            if (retrySlot.HasValue)
                            {
                                st.EntryFlashSlot = retrySlot.Value;
                                st.EntryFlashStage = ExecuteUtilityStage.Requested;
                            }
                            else
                            {
                                st.AdvanceFlashStage(ExecuteUtilityStage.Failed, Server.CurrentTime);
                            }
                        }
                        // Quando Accepted, mantém EntryFlashStage = Requested; EventGrenadeThrown/detonação avançam para Thrown/Detonated.
                        return;
                    }

                    case ExecuteSyncAction.OpenEntryAndTrader:
                        if (st.EntryFlashSlot >= 0 && st.EntryFlashStage is ExecuteUtilityStage.NotAssigned or ExecuteUtilityStage.Requested)
                        {
                            string openFlashSector = execSite == ResolvedSite.B ? "b_site_popflash" : "a_site_popflash";
                            var openFlashBot = curAlive.FirstOrDefault(b => b.Slot == st.EntryFlashSlot);
                            var resOpen = TryExecuteCoordinatedEntryFlash(openFlashBot, openFlashSector, Server.CurrentTime);
                            if (resOpen == CoordinatedFlashDispatchResult.WaitingWarning)
                            {
                                return; // Aguarda aviso prévio anti-flash (0.35s) antes de lançar e abrir
                            }
                            if (resOpen == CoordinatedFlashDispatchResult.Failed)
                            {
                                st.AdvanceFlashStage(ExecuteUtilityStage.Failed, Server.CurrentTime);
                            }
                            else if (EvaluatePostFlashWaitRemaining(_lastExecuteFlashWarningAt, Server.CurrentTime) > 0f)
                            {
                                return; // Flash aceita/no ar — aguarda detonação/falha (<= 2.2s) para abrir Entry/Trader no tempo certo
                            }
                        }
                        else if (st.EntryFlashStage == ExecuteUtilityStage.Thrown &&
                                 EvaluatePostFlashWaitRemaining(_lastExecuteFlashWarningAt, Server.CurrentTime) > 0f)
                        {
                            return;
                        }
                        st.EntryWindowOpened = true;
                        st.EntryWindowOpenedAt = Server.CurrentTime;
                        _execSyncTimer?.Kill();
                        ApplyExecuteOrders(curAlive);
                        MatchTelemetryLogger.SafePrintToConsole(
                            $"[Pacing] COBERTURA CONFIRMADA! Entry+Trader abrindo no Bomb {siteCode}.");
                        return;

                    case ExecuteSyncAction.ReassignDeadThrower:
                    case ExecuteSyncAction.AdaptPivotOtherSite:
                    case ExecuteSyncAction.AdaptContactSlowClear:
                        if (sync.Action == ExecuteSyncAction.AdaptContactSlowClear &&
                            st.EntryFlashSlot >= 0 &&
                            st.EntryFlashStage is ExecuteUtilityStage.NotAssigned or ExecuteUtilityStage.Requested)
                        {
                            string adaptFlashSector = execSite == ResolvedSite.B ? "b_site_popflash" : "a_site_popflash";
                            var adaptFlashBot = curAlive.FirstOrDefault(b => b.Slot == st.EntryFlashSlot);
                            var resAdapt = TryExecuteCoordinatedEntryFlash(adaptFlashBot, adaptFlashSector, Server.CurrentTime);
                            if (resAdapt == CoordinatedFlashDispatchResult.WaitingWarning)
                            {
                                return;
                            }
                            if (resAdapt == CoordinatedFlashDispatchResult.Failed)
                            {
                                st.AdvanceFlashStage(ExecuteUtilityStage.Failed, Server.CurrentTime);
                            }
                        }
                        st.EntryWindowOpened = true;
                        st.EntryWindowOpenedAt = Server.CurrentTime;
                        st.AdaptedFallbackAction = sync.Action.ToString();
                        st.ReplanReason = sync.Reason;
                        _execSyncTimer?.Kill();
                        ApplyExecuteOrders(curAlive);
                        MatchTelemetryLogger.SafePrintToConsole(
                            $"[Pacing] Adaptação de execute ({sync.Action}): {sync.Reason}");
                        return;
                }
            }, TimerFlags.REPEAT);
            return;
        }

        MatchTelemetryLogger.SafePrintToConsole($"[Pacing] EXECUTE DISPARADO ({reason})!");

        ApplyExecuteOrders(teamBots);
    }

    /// <summary>
    /// Impede recuo automático por baixo HP para tr_spawn_safe quando o TR carrega a C4,
    /// está em pós-plant ou sob pressão de relógio.
    /// </summary>
    public static bool ShouldSuppressLowHpFallback(
        bool isTerrorist,
        bool hasC4,
        bool isBombPlanted,
        RoundPhase currentPhase,
        bool isClockDesperationActive)
    {
        if (!isTerrorist) return false;
        return isClockDesperationActive || hasC4 || isBombPlanted || currentPhase == RoundPhase.PostPlant;
    }

    public void HandlePlayerHurt(EventPlayerHurt @event, List<CCSPlayerController> teamBots)
    {
        var victim = @event.Userid;
        if (victim == null || !victim.IsValid || !victim.IsBot || !victim.PawnIsAlive) return;

        var role = _roleManager.GetBotRole(victim);
        if (role == null || _currentPlan == null) return;

        if (!_currentPlan.TryGetOrderForBot(victim.Slot, role, out var order)) return;

        if (order.IsFallingBack) return;

        bool isTr = victim.Team == CsTeam.Terrorist;
        if (_currentPlan.IsClockDesperationActive && isTr)
        {
            return;
        }

        int currentHp = @event.Health;
        bool isOneAndDone = order.Stance == EngagementStance.ONE_AND_DONE;
        bool isLowHp = currentHp < 55;

        if (isOneAndDone || isLowHp)
        {
            bool hasC4 = isTr && BotLocomotionDriver.HasC4(victim);
            bool isBombPlanted = _locomotionDriver.IsBombPlanted;
            if (ShouldSuppressLowHpFallback(isTr, hasC4, isBombPlanted, _currentPlan.CurrentPhase, _currentPlan.IsClockDesperationActive))
            {
                order.Stance = EngagementStance.PASSIVE_HOLD;
                MatchTelemetryLogger.SafePrintToConsole($"[Pacing] {victim.PlayerName} ({currentHp} HP) manteve PASSIVE_HOLD sem recuar ao spawn (C4/pós-plant).");
                return;
            }

            order.IsFallingBack = true;
            order.Stance = EngagementStance.PASSIVE_HOLD;

            var fallbackSpot = _mapProfileManager.GetFallbackSpot(order.StagingSpotId) ??
                               _mapProfileManager.GetSpotById(order.FallbackSpotId) ??
                               _mapProfileManager.GetFallbackSpot(order.ExecuteSpotId);

            if (isTr && fallbackSpot != null &&
                string.Equals(fallbackSpot.Id, "tr_spawn_safe", StringComparison.OrdinalIgnoreCase))
            {
                var pawnOrigin = victim.PlayerPawn.Value?.AbsOrigin;
                float now = SafeCurrentTime();
                var occupied = _locomotionDriver.GetOccupiedSpotIdsExcept(victim.Slot);
                fallbackSpot = BotLocomotionDriver.SelectSafeStuckReplacementSpot(
                    currentSpot: fallbackSpot,
                    side: "TR",
                    isBombCarrier: hasC4,
                    isBombPlanted: isBombPlanted,
                    curX: pawnOrigin?.X ?? fallbackSpot.X,
                    curY: pawnOrigin?.Y ?? fallbackSpot.Y,
                    allSpots: _mapProfileManager.CurrentProfile.Spots,
                    resolveSpotById: _mapProfileManager.GetSpotById,
                    isBlacklisted: id => _locomotionDriver.IsWaypointBlacklisted(victim.Slot, id, now),
                    occupiedSpotIds: occupied);

                if (fallbackSpot == null)
                {
                    MatchTelemetryLogger.SafePrintToConsole($"[Pacing] {victim.PlayerName} ({currentHp} HP) manteve PASSIVE_HOLD (sem fallback TR seguro fora de tr_spawn_safe).");
                    return;
                }
            }

            string spotName = fallbackSpot?.Name ?? "cobertura segura";

            if (isOneAndDone)
            {
                MatchTelemetryLogger.SafePrintToConsole($"[Pacing] {victim.PlayerName} recuou (ONE_AND_DONE) para {spotName}.");
            }
            else
            {
                MatchTelemetryLogger.SafePrintToConsole($"[Pacing] {victim.PlayerName} tomou dano ({currentHp} HP) e recuou para {spotName}.");
            }

            // C-01C: Recuo físico via NavMesh no lugar de Teleport()
            if (fallbackSpot != null)
            {
                _locomotionDriver.NavigateToSpot(victim, fallbackSpot, hurry: true, EngagementStance.PASSIVE_HOLD);
            }
        }
    }

    public void UpdateTick(float currentTime)
    {
        if (!_isFastContactCorridorActive || _currentPlan == null || _fastContactCorridorTargets.Count == 0)
        {
            return;
        }

        if (_fastContactStartedAt < 0f)
        {
            _fastContactStartedAt = currentTime;
        }

        float elapsed = MathF.Max(0f, currentTime - _fastContactStartedAt);
        float safetyTimeout = MathF.Max(_currentPlan.StagingDurationSeconds, 8.0f);

        foreach (var bot in _fastContactTeamBots)
        {
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive || bot.Team == CsTeam.CounterTerrorist) continue;
            if (_stagingReachedBots.Contains(bot.Slot)) continue;
            if (!_fastContactCorridorTargets.TryGetValue(bot.Slot, out var targets)) continue;

            var origin = bot.PlayerPawn.Value?.AbsOrigin;
            if (origin == null)
            {
                if (elapsed >= safetyTimeout)
                {
                    _stagingReachedBots.Add(bot.Slot);
                    _locomotionDriver.NavigateToSpot(bot, targets.ExecuteSpot, hurry: true, EngagementStance.AGGRESSIVE_POKE);
                }
                continue;
            }

            var action = EvaluateFastContactCorridorProgression(
                origin.X,
                origin.Y,
                targets.StagingSpot.X,
                targets.StagingSpot.Y,
                targets.ExecuteSpot.X,
                targets.ExecuteSpot.Y,
                alreadyReachedStaging: false,
                elapsedSeconds: elapsed,
                safetyTimeoutSeconds: safetyTimeout);

            if (action == FastContactCorridorAction.AdvanceToExecute)
            {
                _stagingReachedBots.Add(bot.Slot);
                _locomotionDriver.NavigateToSpot(bot, targets.ExecuteSpot, hurry: true, EngagementStance.AGGRESSIVE_POKE);
            }
        }

        if (_fastContactCorridorTargets.Keys.All(s => _stagingReachedBots.Contains(s)))
        {
            _isFastContactCorridorActive = false;
        }
    }

    public void ResetRound()
    {
        _stagingTimer?.Kill();
        _stagingTimer = null;
        _execSyncTimer?.Kill();
        _execSyncTimer = null;
        _isExecuting = false;
        _stagingTimeRemaining = 0.0f;
        _stagingReachedBots.Clear();
        _fastContactCorridorTargets.Clear();
        _fastContactTeamBots.Clear();
        _fastContactStartedAt = -1f;
        _isFastContactCorridorActive = false;
        _lastExecuteFlashWarningAt = -999f;
        _executeFlashWarningSentAt = -999f;
        _failedExecuteFlashSlots.Clear();
        _lastExecuteHeAttemptAt = -999f;
        _lastExecuteMolotovAttemptAt = -999f;
        _executeHeDispatchedThisRound = false;
        _executeMolotovDispatchedThisRound = false;
        _lastExecuteSmokeRetryAt = -999f;
        _executeSmokeRetryCount = 0;
        _lastExecuteSupportTickAt = -999f;
    }

    private void ApplyFastContactCorridorOrExecute(List<CCSPlayerController> teamBots)
    {
        if (_currentPlan == null) return;

        foreach (var bot in teamBots)
        {
            if (bot == null || !bot.IsValid || !bot.PawnIsAlive) continue;
            if (bot.Team == CsTeam.CounterTerrorist) continue;

            var role = _roleManager.GetBotRole(bot);
            if (!_currentPlan.TryGetOrderForBot(bot.Slot, role, out var order) || order.IsFallingBack)
            {
                continue;
            }

            order.Stance = EngagementStance.AGGRESSIVE_POKE;
            var execSpot = _mapProfileManager.GetSpotById(order.ExecuteSpotId);
            var stagingSpot = !string.IsNullOrWhiteSpace(order.StagingSpotId)
                ? _mapProfileManager.GetSpotById(order.StagingSpotId)
                : null;

            if (stagingSpot != null &&
                execSpot != null &&
                !string.Equals(stagingSpot.Id, execSpot.Id, StringComparison.OrdinalIgnoreCase))
            {
                var origin = bot.PlayerPawn.Value?.AbsOrigin;
                bool alreadyReached = false;
                if (origin != null)
                {
                    alreadyReached = EvaluateFastContactCorridorProgression(
                        origin.X,
                        origin.Y,
                        stagingSpot.X,
                        stagingSpot.Y,
                        execSpot.X,
                        execSpot.Y,
                        alreadyReachedStaging: false,
                        elapsedSeconds: 0f,
                        safetyTimeoutSeconds: MathF.Max(_currentPlan.StagingDurationSeconds, 8.0f)) == FastContactCorridorAction.AdvanceToExecute;
                }

                if (alreadyReached)
                {
                    _stagingReachedBots.Add(bot.Slot);
                    _locomotionDriver.NavigateToSpot(bot, execSpot, hurry: true, EngagementStance.AGGRESSIVE_POKE);
                }
                else
                {
                    _fastContactCorridorTargets[bot.Slot] = (stagingSpot, execSpot);
                    _isFastContactCorridorActive = true;
                    _locomotionDriver.NavigateToSpot(bot, stagingSpot, hurry: true, EngagementStance.AGGRESSIVE_POKE);
                }
            }
            else if (execSpot != null)
            {
                _stagingReachedBots.Add(bot.Slot);
                _locomotionDriver.NavigateToSpot(bot, execSpot, hurry: true, EngagementStance.AGGRESSIVE_POKE);
            }
        }
    }

    public static bool CanDispatchExecuteSupportUtility(
        bool alreadyDispatchedThisRound,
        float now,
        float lastAttemptAt,
        bool isBombPlanted,
        float roundTimeRemaining,
        float cooldownSeconds = 2.0f)
    {
        if (alreadyDispatchedThisRound || isBombPlanted || roundTimeRemaining <= 20.0f)
            return false;
        return now < lastAttemptAt || (now - lastAttemptAt) >= cooldownSeconds;
    }

    public static string[] GetExecuteEnemyHoldTargets(ResolvedSite execSite) =>
        execSite == ResolvedSite.B
            ? new[] { "mercado", "b_short_pillar", "b_van" }
            : new[] { "escada_a", "ct_a" };

    public void UpdateExecuteSupportUtilityTick(float currentTime, bool isBombPlanted, List<CCSPlayerController> teamBots)
    {
        if (!_isExecuting || _currentPlan == null || isBombPlanted) return;
        if (_executeHeDispatchedThisRound && _executeMolotovDispatchedThisRound) return;
        if (_locomotionDriver.RoundTimeRemaining <= 20.0f) return;
        if (currentTime >= _lastExecuteSupportTickAt && (currentTime - _lastExecuteSupportTickAt) < 2.0f) return;
        _lastExecuteSupportTickAt = currentTime;
        TryDispatchExecuteSupportUtilityForActiveExecute(teamBots, isBombPlanted);
    }

    private void TryDispatchExecuteSupportUtilityForActiveExecute(List<CCSPlayerController> teamBots, bool isBombPlanted = false)
    {
        if (_currentPlan == null || isBombPlanted) return;

        var execSite = MapSiteResolver.ResolveSiteCodeOnly(_currentPlan.RealTargetSite);
        string[] enemyHoldTargets = GetExecuteEnemyHoldTargets(execSite);

        void TryDispatchExecuteSupportUtility(int weaponDef, string callerSource, ref float lastAttempt, ref bool dispatchedFlag)
        {
            float nowUtil = SafeCurrentTime();
            if (!CanDispatchExecuteSupportUtility(dispatchedFlag, nowUtil, lastAttempt, isBombPlanted, _locomotionDriver.RoundTimeRemaining, 2.0f))
                return;
            lastAttempt = nowUtil;

            foreach (var targetSector in enemyHoldTargets)
            {
                if (!UtilityLineupTaskCoordinator.TryResolveTacticalUtilityTarget(
                        targetSector, weaponDef == 46 ? "molotov" : "hegrenade",
                        out float tx, out float ty, out float tz, out _))
                    continue;

                // UTL-01: itera todos os candidatos elegíveis (preferindo fora de área de agachar e distância moderada)
                // em vez de tentar apenas o FirstOrDefault que pode estar atrás de parede/janela obstruída.
                var candidates = teamBots
                    .Where(b =>
                        b != null && b.IsValid && b.PawnIsAlive && b.Team == CsTeam.Terrorist &&
                        !BotLocomotionDriver.HasC4(b) &&
                        !(b.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false) &&
                        !_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot) &&
                        !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _) &&
                        _locomotionDriver.CanExternalWriterModifyWeapon(b.Slot, "BOT_LOCOMOTION_THROW_GRENADE", false) &&
                        BotLocomotionDriver.HasUtilityDefIndexInInventory(b, weaponDef) &&
                        b.PlayerPawn.Value?.AbsOrigin != null &&
                        MathF.Sqrt(
                            (b.PlayerPawn.Value.AbsOrigin.X - tx) * (b.PlayerPawn.Value.AbsOrigin.X - tx) +
                            (b.PlayerPawn.Value.AbsOrigin.Y - ty) * (b.PlayerPawn.Value.AbsOrigin.Y - ty)) is >= 280f and <= 950f)
                    .OrderBy(b =>
                    {
                        var o = b.PlayerPawn.Value!.AbsOrigin!;
                        bool inCrouch = NavMeshGraph.Default?.IsPointInCrouchNavArea(o.X, o.Y, o.Z) == true;
                        float d2 = MathF.Sqrt((o.X - tx) * (o.X - tx) + (o.Y - ty) * (o.Y - ty));
                        return (inCrouch ? 10000f : 0f) + MathF.Abs(d2 - 580f);
                    })
                    .ToList();
                if (candidates.Count == 0) continue;

                bool allyNear = teamBots.Any(a =>
                    a != null && a.IsValid && a.PawnIsAlive &&
                    a.PlayerPawn.Value?.AbsOrigin != null &&
                    MathF.Sqrt(
                        (a.PlayerPawn.Value.AbsOrigin.X - tx) * (a.PlayerPawn.Value.AbsOrigin.X - tx) +
                        (a.PlayerPawn.Value.AbsOrigin.Y - ty) * (a.PlayerPawn.Value.AbsOrigin.Y - ty)) <= 280f);
                if (allyNear) continue;

                foreach (var candidate in candidates)
                {
                    if (_locomotionDriver.TryThrowUtility(candidate, weaponDef, tx, ty, tz, callerSource, out _, out _, out _, out _))
                    {
                        dispatchedFlag = true;
                        break;
                    }
                }
                if (dispatchedFlag) break;
            }
        }

        TryDispatchExecuteSupportUtility(44, "TrExecuteHE", ref _lastExecuteHeAttemptAt, ref _executeHeDispatchedThisRound);
        TryDispatchExecuteSupportUtility(46, "TrExecuteMolotov", ref _lastExecuteMolotovAttemptAt, ref _executeMolotovDispatchedThisRound);
    }

    private void ApplyExecuteOrders(List<CCSPlayerController> teamBots)
    {
        if (_currentPlan == null) return;

        // TAC-03: mira posições defensivas CT legítimas (escada_a/ct_a em A; mercado/b_short_pillar/b_van em B).
        TryDispatchExecuteSupportUtilityForActiveExecute(teamBots, isBombPlanted: false);

        foreach (var bot in teamBots)
        {
            if (!bot.IsValid || !bot.PawnIsAlive) continue;
            // Invariante defensiva: CTs nunca recebem ordem ofensiva de Execute/Rush
            if (bot.Team == CsTeam.CounterTerrorist) continue;
            var role = _roleManager.GetBotRole(bot);
            if (_currentPlan.TryGetOrderForBot(bot.Slot, role, out var order))
            {
                if (!order.IsFallingBack)
                {
                    order.Stance = EngagementStance.AGGRESSIVE_POKE;
                    var execSpot = _mapProfileManager.GetSpotById(order.ExecuteSpotId);
                    // C-01C: Avanço físico via NavMesh no lugar de Teleport()
                    if (execSpot != null)
                    {
                        _locomotionDriver.NavigateToSpot(bot, execSpot, hurry: true, EngagementStance.AGGRESSIVE_POKE);
                    }
                }
            }
        }
    }
}
