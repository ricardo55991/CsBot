using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Utility;

// ============================================================================
// FRENTE C: Sincronização de Executes TR por Eventos Reais (Ajuste C)
// ============================================================================

public enum ExecuteUtilityStage
{
    NotAssigned = 0,
    Requested = 1,
    Thrown = 2,
    Detonated = 3,
    TacticalEffectConfirmed = 4,
    ActiveCoverage = 5,
    EntryWindowOpen = 6,
    Failed = 7
}

public enum ExecuteSyncAction
{
    HoldUtilityCommit = 0,
    TriggerEntryFlash = 1,
    OpenEntryAndTrader = 2,
    ReassignDeadThrower = 3,
    AdaptContactSlowClear = 4,
    AdaptPivotOtherSite = 5
}

public sealed class TrExecuteCoordinationState
{
    public string PlanDecisionId { get; init; } = string.Empty;
    public string TargetSite { get; init; } = "A";
    public float UtilityCommitStartedAt { get; set; }
    public float? SmokeRequestedAt { get; set; }
    public float? SmokeThrownAt { get; set; }
    public float? SmokeDetonatedAt { get; set; }
    public float? TacticalEffectConfirmedAt { get; set; }
    public float? EntryWindowOpenedAt { get; set; }
    public int EntrySlot { get; set; } = -1;
    public int TraderSlot { get; set; } = -1;
    public int EntryFlashSlot { get; set; } = -1;
    public int ClearMolotovSlot { get; set; } = -1;
    public Dictionary<string, int> SmokeThrowerBySector { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, ExecuteUtilityStage> SmokeStageBySector { get; } = new(StringComparer.OrdinalIgnoreCase);
    public ExecuteUtilityStage EntryFlashStage { get; set; } = ExecuteUtilityStage.NotAssigned;
    public ExecuteUtilityStage ClearMolotovStage { get; set; } = ExecuteUtilityStage.NotAssigned;
    public float? FlashThrownAt { get; set; }
    public bool EntryWindowOpened { get; set; }
    public string? AdaptedFallbackAction { get; set; }
    public string? ReplanReason { get; set; }

    public void AdvanceSmokeStage(string sectorId, ExecuteUtilityStage nextStage, float? timestamp = null)
    {
        if (string.IsNullOrWhiteSpace(sectorId)) return;
        if (timestamp.HasValue)
        {
            if (nextStage == ExecuteUtilityStage.Requested && !SmokeRequestedAt.HasValue)
                SmokeRequestedAt = timestamp.Value;
            else if (nextStage == ExecuteUtilityStage.Thrown && !SmokeThrownAt.HasValue)
                SmokeThrownAt = timestamp.Value;
            else if (nextStage == ExecuteUtilityStage.Detonated && !SmokeDetonatedAt.HasValue)
                SmokeDetonatedAt = timestamp.Value;
            else if (nextStage is ExecuteUtilityStage.TacticalEffectConfirmed or ExecuteUtilityStage.ActiveCoverage)
            {
                if (!SmokeDetonatedAt.HasValue) SmokeDetonatedAt = timestamp.Value;
                if (!TacticalEffectConfirmedAt.HasValue) TacticalEffectConfirmedAt = timestamp.Value;
            }
            else if (nextStage == ExecuteUtilityStage.EntryWindowOpen && !EntryWindowOpenedAt.HasValue)
                EntryWindowOpenedAt = timestamp.Value;
        }
        if (!SmokeStageBySector.TryGetValue(sectorId, out var cur) ||
            nextStage == ExecuteUtilityStage.Failed ||
            nextStage > cur)
        {
            SmokeStageBySector[sectorId] = nextStage;
        }
    }

    public void AdvanceFlashStage(ExecuteUtilityStage nextStage, float now)
    {
        if (nextStage == ExecuteUtilityStage.Thrown && !FlashThrownAt.HasValue)
        {
            FlashThrownAt = now;
        }
        if (nextStage == ExecuteUtilityStage.Failed || nextStage > EntryFlashStage)
        {
            EntryFlashStage = nextStage;
        }
    }
}

public sealed record ExecuteSyncEvaluation(
    ExecuteSyncAction Action,
    string Reason,
    IReadOnlyList<string> CoveredSectors,
    IReadOnlyList<string> FailedSectors,
    bool AllCriticalSmokesActive,
    bool FlashReadyForEntry,
    float ElapsedSinceUtilityCommitSeconds = 0f,
    bool OpenedByTimeout = false);

public static class TrExecuteSyncEvaluator
{
    /// <summary>
    /// Avaliador determinístico de sincronização do Execute TR (Ajuste C).
    /// NUNCA libera Entry+Trader apenas porque EventGrenadeThrown ocorreu:
    /// distingue Requested -> Thrown -> Detonated -> TacticalEffectConfirmed -> ActiveCoverage -> EntryWindowOpen.
    /// </summary>
    public static ExecuteSyncEvaluation Evaluate(
        TrExecuteCoordinationState state,
        float now,
        float roundTimeRemaining,
        int aliveTrCount,
        bool hasSubstituteForFailedSmoke,
        TacticalUtilityTuningConfig? tuning = null)
    {
        var cfg = tuning ?? TacticalUtilityTuningConfig.Default;

        var covered = new List<string>();
        var failed = new List<string>();
        bool anyPendingSmoke = false;

        foreach (var kv in state.SmokeStageBySector)
        {
            if (kv.Value is ExecuteUtilityStage.TacticalEffectConfirmed or ExecuteUtilityStage.ActiveCoverage or ExecuteUtilityStage.EntryWindowOpen)
            {
                covered.Add(kv.Key);
            }
            else if (kv.Value == ExecuteUtilityStage.Failed)
            {
                failed.Add(kv.Key);
            }
            else
            {
                anyPendingSmoke = true;
            }
        }

        // Falha de smoke crítica: nunca finge cobertura! Decide entre substituto, pivot ou entrada de contato.
        if (failed.Count > 0)
        {
            if (hasSubstituteForFailedSmoke)
            {
                return new ExecuteSyncEvaluation(
                    ExecuteSyncAction.ReassignDeadThrower,
                    $"CriticalSmokeFailed({string.Join(",", failed)})->ReassignSubstitute",
                    covered, failed, false, false);
            }

            if (roundTimeRemaining >= cfg.ExecutePivotMinRoundTimeSeconds && aliveTrCount >= cfg.ExecutePivotMinAliveTrs)
            {
                return new ExecuteSyncEvaluation(
                    ExecuteSyncAction.AdaptPivotOtherSite,
                    $"CriticalSmokeFailedNoSub({string.Join(",", failed)},rem={roundTimeRemaining:F0}s,alive={aliveTrCount})->PivotOtherSite",
                    covered, failed, false, false);
            }

            return new ExecuteSyncEvaluation(
                ExecuteSyncAction.AdaptContactSlowClear,
                $"CriticalSmokeFailedNoSub({string.Join(",", failed)},rem={roundTimeRemaining:F0}s)->ContactSlowClear",
                covered, failed, false, false);
        }

        bool allCriticalSmokesActive = state.SmokeStageBySector.Count == 0 || (covered.Count == state.SmokeStageBySector.Count && !anyPendingSmoke);
        float elapsedCommit = Math.Max(0f, now - state.UtilityCommitStartedAt);

        // Não deixa o time esperando indefinidamente se alguma smoke atrasar além do timeout calibrável
        if (!allCriticalSmokesActive && elapsedCommit >= cfg.ExecuteSmokeSyncTimeoutSeconds)
        {
            return new ExecuteSyncEvaluation(
                ExecuteSyncAction.AdaptContactSlowClear,
                $"SmokeSyncTimeout({elapsedCommit:F2}s>={cfg.ExecuteSmokeSyncTimeoutSeconds:F2}s)->ContactSlowClear",
                covered, failed, false, false,
                ElapsedSinceUtilityCommitSeconds: MathF.Round(elapsedCommit, 3),
                OpenedByTimeout: true);
        }

        if (!allCriticalSmokesActive)
        {
            return new ExecuteSyncEvaluation(
                ExecuteSyncAction.HoldUtilityCommit,
                $"WaitingSmokeCoverage(covered={covered.Count}/{state.SmokeStageBySector.Count},elapsed={elapsedCommit:F2}s)",
                covered, failed, false, false,
                ElapsedSinceUtilityCommitSeconds: MathF.Round(elapsedCommit, 3),
                OpenedByTimeout: false);
        }

        // Bloco 2: Se havia smokes críticas e a cobertura só foi confirmada NO LIMITE ou APÓS o timeout (sem já ter aberto antes),
        // jamais declara abertura normal por cobertura dentro do prazo — exige fallback tático explícito!
        if (state.SmokeStageBySector.Count > 0 && !state.EntryWindowOpened)
        {
            float confirmAt = state.TacticalEffectConfirmedAt ?? now;
            float confirmElapsed = Math.Max(0f, confirmAt - state.UtilityCommitStartedAt);
            if (confirmElapsed >= cfg.ExecuteSmokeSyncTimeoutSeconds)
            {
                return new ExecuteSyncEvaluation(
                    ExecuteSyncAction.AdaptContactSlowClear,
                    $"SmokeCoverageConfirmedAfterTimeout({confirmElapsed:F2}s>={cfg.ExecuteSmokeSyncTimeoutSeconds:F2}s)->ContactSlowClear",
                    covered, failed, true, false,
                    ElapsedSinceUtilityCommitSeconds: MathF.Round(confirmElapsed, 3),
                    OpenedByTimeout: true);
            }
        }

        // Smokes ativas: agora sincroniza a flash de entrada se houver flash atribuída
        if (state.EntryFlashSlot >= 0)
        {
            if (state.EntryFlashStage is ExecuteUtilityStage.NotAssigned or ExecuteUtilityStage.Requested)
            {
                return new ExecuteSyncEvaluation(
                    ExecuteSyncAction.TriggerEntryFlash,
                    "SmokesActive->TriggerEntryFlash",
                    covered, failed, true, false,
                    ElapsedSinceUtilityCommitSeconds: MathF.Round(elapsedCommit, 3),
                    OpenedByTimeout: false);
            }

            bool flashPoppedOrElapsed =
                state.EntryFlashStage is ExecuteUtilityStage.Detonated or ExecuteUtilityStage.TacticalEffectConfirmed or ExecuteUtilityStage.ActiveCoverage or ExecuteUtilityStage.EntryWindowOpen ||
                (state.FlashThrownAt.HasValue && (now - state.FlashThrownAt.Value) >= cfg.ExecuteFlashFallbackAfterThrowSeconds) ||
                state.EntryFlashStage == ExecuteUtilityStage.Failed;

            if (!flashPoppedOrElapsed)
            {
                return new ExecuteSyncEvaluation(
                    ExecuteSyncAction.HoldUtilityCommit,
                    $"SmokesActive_WaitingFlashPop(stage={state.EntryFlashStage})",
                    covered, failed, true, false,
                    ElapsedSinceUtilityCommitSeconds: MathF.Round(elapsedCommit, 3),
                    OpenedByTimeout: false);
            }
        }

        return new ExecuteSyncEvaluation(
            ExecuteSyncAction.OpenEntryAndTrader,
            "CoverageConfirmedAndEntryWindowOpen",
            covered, failed, true, true,
            ElapsedSinceUtilityCommitSeconds: MathF.Round(elapsedCommit, 3),
            OpenedByTimeout: false);
    }
}

// ============================================================================
// FRENTE D: Percepção Auditiva e Contenção Defensiva CT (Ajuste B)
// ============================================================================

public enum AudioPressureLevel
{
    None = 0,
    IsolatedStep = 1,
    SustainedActivity = 2,
    EstimatedMultiSource = 3,
    VisualConfirmedContact = 4,
    ProbablePressure = 5,
    ConfirmedRush = 6,
    SuspectedFake = 7
}

public sealed record SectorAudioPressureAssessment(
    string SectorId,
    string Site,
    int CueCount,
    int EstimatedDistinctSources,
    float ClosestAudibleDistance,
    bool HasUtilitySound,
    bool HasVisualContact,
    float Confidence,
    AudioPressureLevel PressureLevel,
    string Reason);

public enum CtContainmentAction
{
    PreserveKeepWeapon = 0,
    HoldAngleAlert = 1,
    ContainSingleUtility = 2,
    ContainUrgentUtility = 3,
    AntiFakeHoldAll = 4,
    ForceFirearmSurvival = 5,
    PreserveForRetake = 6
}

public sealed record CtContainmentDecision(
    CtContainmentAction Action,
    bool ShouldThrowUtility,
    bool ShouldCancelEquippedGrenade,
    bool AllowMidSupportRotate,
    bool LockOppositeSiteAnchor,
    string Reason);

public static class CtDefensiveContainmentEvaluator
{
    /// <summary>
    /// Matriz determinística de contenção CT (Frente D / Ajustes B e D).
    /// Prioriza sobrevivência/arma em contato próximo, preserva utilitárias em passo isolado/retake
    /// e nunca permite que fake abandone o bombsite oposto.
    /// </summary>
    public static CtContainmentDecision Evaluate(
        SectorAudioPressureAssessment assessment,
        bool isEnemyVisibleNow,
        float secondsSinceLastVisualThreat,
        bool defenderHasGrenadeEquipped,
        bool hasCoveringAllyNearby,
        bool isBombPlanted,
        bool isRetakePassiveSetup,
        bool hasActiveUtilityInSector,
        TacticalUtilityTuningConfig? tuning = null)
    {
        var cfg = tuning ?? TacticalUtilityTuningConfig.Default;

        // 1. Contato próximo / ameaça visual imediata: sobrevivência e arma SEMPRE vencem utilitária!
        bool recentVisual = secondsSinceLastVisualThreat >= 0f && secondsSinceLastVisualThreat <= cfg.RecentVisualThreatSeconds;
        bool closeAudioNoCover = assessment.CueCount > 0 &&
                                 assessment.ClosestAudibleDistance > 0f &&
                                 assessment.ClosestAudibleDistance <= cfg.CloseThreatSurvivalDistanceUnits &&
                                 !hasCoveringAllyNearby;

        if (isEnemyVisibleNow || recentVisual || closeAudioNoCover)
        {
            return new CtContainmentDecision(
                CtContainmentAction.ForceFirearmSurvival,
                ShouldThrowUtility: false,
                ShouldCancelEquippedGrenade: defenderHasGrenadeEquipped,
                AllowMidSupportRotate: assessment.PressureLevel is AudioPressureLevel.ConfirmedRush or AudioPressureLevel.ProbablePressure,
                LockOppositeSiteAnchor: true,
                Reason: isEnemyVisibleNow
                    ? "EnemyVisibleNow->SurvivalFirearm"
                    : recentVisual
                        ? $"RecentVisualThreat({secondsSinceLastVisualThreat:F1}s)->SurvivalFirearm"
                        : $"CloseAudioNoCover({assessment.ClosestAudibleDistance:F0}u<={cfg.CloseThreatSurvivalDistanceUnits:F0}u)->SurvivalFirearm");
        }

        // 2. Preservação para Retake (C4 plantada ou setup passivo de retake)
        if (isBombPlanted || isRetakePassiveSetup)
        {
            return new CtContainmentDecision(
                CtContainmentAction.PreserveForRetake,
                ShouldThrowUtility: false,
                ShouldCancelEquippedGrenade: false,
                AllowMidSupportRotate: isBombPlanted,
                LockOppositeSiteAnchor: !isBombPlanted,
                Reason: isBombPlanted ? "BombPlanted->RetakeUtilityProtocol" : "RetakePassiveSetup->PreserveUtility");
        }

        // 3. Anti-Fake: pressão simultânea em A e B -> trava todas as rotações e preserva utilitárias
        if (assessment.PressureLevel == AudioPressureLevel.SuspectedFake)
        {
            return new CtContainmentDecision(
                CtContainmentAction.AntiFakeHoldAll,
                ShouldThrowUtility: false,
                ShouldCancelEquippedGrenade: false,
                AllowMidSupportRotate: false,
                LockOppositeSiteAnchor: true,
                Reason: "SimultaneousCrossSitePressure->AntiFakeHoldAll");
        }

        // 4. Passo isolado: jamais gasta granada nem rota!
        if (assessment.PressureLevel is AudioPressureLevel.None or AudioPressureLevel.IsolatedStep)
        {
            return new CtContainmentDecision(
                CtContainmentAction.PreserveKeepWeapon,
                ShouldThrowUtility: false,
                ShouldCancelEquippedGrenade: false,
                AllowMidSupportRotate: false,
                LockOppositeSiteAnchor: true,
                Reason: $"LowEvidence({assessment.PressureLevel},cues={assessment.CueCount})->KeepWeaponAndUtility");
        }

        // 5. Atividade sustentada (pode ser 1 único adversário fazendo barulho!): segura ângulo e preserva utilitária
        if (assessment.PressureLevel == AudioPressureLevel.SustainedActivity)
        {
            return new CtContainmentDecision(
                CtContainmentAction.HoldAngleAlert,
                ShouldThrowUtility: false,
                ShouldCancelEquippedGrenade: false,
                AllowMidSupportRotate: false,
                LockOppositeSiteAnchor: true,
                Reason: $"SustainedSingleActivity(cues={assessment.CueCount},estSrc={assessment.EstimatedDistinctSources})->HoldAnglePreserveUtility");
        }

        // 6. Rush confirmado por evidências suficientes: contenção urgente + apoio do Meio (sem destravar âncora oposta!)
        if (assessment.PressureLevel == AudioPressureLevel.ConfirmedRush)
        {
            bool canThrow = !hasActiveUtilityInSector && (hasCoveringAllyNearby || assessment.ClosestAudibleDistance > cfg.CloseThreatSurvivalDistanceUnits);
            return new CtContainmentDecision(
                CtContainmentAction.ContainUrgentUtility,
                ShouldThrowUtility: canThrow,
                ShouldCancelEquippedGrenade: !canThrow && defenderHasGrenadeEquipped,
                AllowMidSupportRotate: true,
                LockOppositeSiteAnchor: true,
                Reason: canThrow
                    ? $"ConfirmedRush(estSrc={assessment.EstimatedDistinctSources})->ContainUrgentAndMidSupport"
                    : "ConfirmedRush_AlreadyCoveredOrUnsafeToThrow");
        }

        // 7. Múltiplas fontes estimadas / Pressão provável / Contato visual à distância segura
        bool safeThrow = !hasActiveUtilityInSector && hasCoveringAllyNearby;
        return new CtContainmentDecision(
            safeThrow ? CtContainmentAction.ContainSingleUtility : CtContainmentAction.HoldAngleAlert,
            ShouldThrowUtility: safeThrow,
            ShouldCancelEquippedGrenade: !safeThrow && defenderHasGrenadeEquipped && assessment.ClosestAudibleDistance <= cfg.CloseThreatSurvivalDistanceUnits,
            AllowMidSupportRotate: assessment.PressureLevel is AudioPressureLevel.ProbablePressure or AudioPressureLevel.VisualConfirmedContact,
            LockOppositeSiteAnchor: true,
            Reason: safeThrow
                ? $"{assessment.PressureLevel}(estSrc={assessment.EstimatedDistinctSources},cover=true)->ContainSingleUtility"
                : $"{assessment.PressureLevel}(cover={hasCoveringAllyNearby},activeUtil={hasActiveUtilityInSector})->HoldAngle");
    }
}
