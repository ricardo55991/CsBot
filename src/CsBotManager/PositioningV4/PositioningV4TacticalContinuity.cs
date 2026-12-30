using System;

namespace CsBotManager.PositioningV4;

/// <summary>
/// Decisao contextual de continuidade tatica para planos TR PositioningV4.
/// Substitui cancelamento coletivo cego por reacao proporcional baseada apenas em informacao legitima.
/// </summary>
public enum V4TacticalContinuityDecisionKind
{
    CONTINUE_PLAN = 0,
    LOCAL_COMBAT_PREEMPTION = 1,
    TEMPORARY_TEAM_HOLD = 2,
    ADAPT_OR_REPLAN = 3,
    COLLECTIVE_ABORT = 4,
}

public enum V4PartnerTacticalAction
{
    None = 0,
    ContinueSupport = 1,
    HoldCover = 2,
    ProtectC4Cover = 3,
}

/// <summary>
/// Contexto exclusivamente legitimo (observado pelo proprio bot, equipe viva, C4 aliada e tempo de round).
/// NUNCA recebe coordenadas ocultas de inimigos.
/// </summary>
public readonly record struct V4TacticalContinuityContext(
    int AliveTrAllies,
    int ConfirmedEnemiesInTargetSector,
    int TotalRecentlyConfirmedEnemies,
    bool SelfEnemyVisible,
    bool PartnerEnemyVisible,
    bool SelfInActiveCombat,
    bool PartnerInActiveCombat,
    bool SelfTookRecentDamage,
    float SelfSecondsSinceDamage,
    int SelfRecentDamageHp,
    bool SelfDamageWithoutVision,
    bool CriticalSoundNearSelf,
    float ThreatDistanceUnits,
    bool SelfIsEntry,
    bool SelfIsTrader,
    bool PartnerAlive,
    bool PartnerCanTrade,
    bool C4InTransit,
    bool C4NearTargetSite,
    bool C4Planted,
    bool C4DroppedUnsecured,
    float RoundTimeRemainingSeconds,
    double RemainingRouteEtaSeconds,
    int TeamSmokeCount,
    int TeamFlashCount,
    bool HasPrimaryFirearm,
    string ActiveStrategyIntent,
    PositioningV4ExecutionPhase SelfPhase,
    PositioningV4ExecutionPhase PartnerPhase,
    double TeamPhysicalProgressRatio,
    bool SelfCarryingC4 = false,
    bool PartnerCarryingC4 = false,
    bool PartnerInHysteresisTailOnly = false,
    int RecentRapidPreemptionCount = -1,
    bool IsAlreadyLocallyPreempted = false,
    int ConfirmedEnemiesInOtherSectors = 0,
    bool SelfInCoverOrSafeAngle = false);

public readonly record struct V4TacticalContinuityDecision(
    V4TacticalContinuityDecisionKind Kind,
    string Reason,
    bool SuspendSelfOnly,
    bool HoldPartnerInCover,
    bool AllowFutureResume,
    bool TriggerMacroReplan,
    V4PartnerTacticalAction PartnerAction = V4PartnerTacticalAction.None);

/// <summary>
/// Avaliador puro e deterministico de continuidade tatica TR V4.
/// Preserva reacao imediata a combate, mira, counter-strafe, plant/defuse e emergencias fail-closed.
/// </summary>
public static class PositioningV4TacticalContinuityEvaluator
{
    public const int ResumeHysteresisTicks = 48;            // ~0.75s a 64 Hz apos cessar ameaca
    public const int MaxLocalPreemptionTicks = 256;         // ~4.0s sem resolucao -> aborto/replan seguro
    public const int MaxTeamHoldTicks = 224;                // ~3.5s de hold para parceiro em combate
    public const int MaxTotalTeamHoldWithActiveDuelTicks = MaxLocalPreemptionTicks + ResumeHysteresisTicks; // 304t (4.75s) teto rigido durante duelo ativo do parceiro
    public const int MaxCumulativeTeamHoldTicksPerPlan = 384; // 6.0s teto acumulado por plano
    public const int MaxPreemptionsPerPlanSlot = 3;         // anti-oscilacao rapida
    public const int OscillationWindowTicks = 320;          // 5.0s janela deslizante de re-engajamento rapido
    public const int MaxSpacedPreemptionsPerPlanSlot = 6;   // teto rigido mesmo para duelos espacados
    public const float RecentDamageWindowSeconds = 1.25f;
    public const float CriticalSoundThreatDistUnits = 450.0f;
    public const float CriticalSoundMaxAgeSeconds = 0.75f;
    public const float CriticalSoundWallOcclusionNavDistLimit = 900.0f;
    public const float MultiEnemyReplanRangeUnits = 900.0f;
    public const float PartnerCombatFarOpenDistUnits = 500.0f;

    public static bool IsCriticalSoundActionable(float cueAgeSeconds, float dist2D, bool wallOccluded, float? navDist)
    {
        if (cueAgeSeconds < 0f || cueAgeSeconds > CriticalSoundMaxAgeSeconds) return false;
        if (dist2D > CriticalSoundThreatDistUnits) return false;
        if (CsBotManagerPlugin.IsThickWallAcousticOcclusion(wallOccluded, navDist, CriticalSoundWallOcclusionNavDistLimit))
            return false;
        return true;
    }

    public static bool ComputePartnerCanTrade(
        bool partnerAlive,
        double pairDist2D,
        double pairDeltaZ,
        float? navDistToPartner,
        bool selfHasUsableFirearm,
        bool selfIsBlind,
        int selfHp)
    {
        if (!partnerAlive || !selfHasUsableFirearm || selfIsBlind || selfHp <= 0) return false;
        if (pairDist2D > 480.0 || Math.Abs(pairDeltaZ) > 128.0) return false;
        if (navDistToPartner.HasValue && navDistToPartner.Value > 620.0f) return false;
        return true;
    }

    public static bool HasImmediateSelfThreat(in V4TacticalContinuityContext ctx)
    {
        if (ctx.SelfEnemyVisible) return true;
        if (ctx.SelfTookRecentDamage && ctx.SelfSecondsSinceDamage <= RecentDamageWindowSeconds) return true;
        if (ctx.CriticalSoundNearSelf && ctx.ThreatDistanceUnits <= CriticalSoundThreatDistUnits) return true;
        return false;
    }

    public static V4TacticalContinuityDecision Evaluate(
        in V4TacticalContinuityContext ctx,
        bool isAlive,
        bool c4Valid,
        bool objectiveValid,
        bool plantIntent,
        int currentPreemptCount,
        int preemptElapsedTicks,
        int teamHoldElapsedTicks = 0,
        bool partnerWithinBoundedDuel = false,
        int cumulativeTeamHoldTicks = 0)
    {
        // 1. Fail-closed imediato para invariantes de objetivo/C4
        if (!c4Valid)
            return Abort("C4_REVISION_INCOMPATIBLE");
        if (ctx.C4Planted)
            return Abort("BOMB_PLANTED_OBJECTIVE_SHIFT");
        if (!objectiveValid)
            return Abort("OBJECTIVE_REVISION_INCOMPATIBLE");
        if (plantIntent)
            return Abort("PLANT_INTENT_PREEMPT");

        // 2. Perda do proprio bot ou do parceiro
        if (!isAlive)
        {
            if (ctx.PartnerAlive && ctx.AliveTrAllies >= 2 && (ctx.RoundTimeRemainingSeconds <= 0f || ctx.RoundTimeRemainingSeconds >= 18.0f))
                return Adapt("SELF_LOSS_ADAPT_WITH_TEAM");
            return Abort("BOT_DEATH_EXECUTION_INVIABLE");
        }
        if (!ctx.PartnerAlive)
        {
            if (ctx.AliveTrAllies >= 2 && (ctx.RoundTimeRemainingSeconds <= 0f || ctx.RoundTimeRemainingSeconds >= 18.0f))
                return Adapt("PARTNER_LOST_ADAPT_OR_REPLAN");
            return Abort("PARTNER_LOST_NO_VIABLE_PAIR");
        }

        // 3. C4 dropada sem protecao com tempo pressionado
        if (ctx.C4DroppedUnsecured && ctx.RoundTimeRemainingSeconds > 0f && ctx.RoundTimeRemainingSeconds < 25.0f)
            return Abort("C4_DROPPED_UNSECURED_LOW_TIME");

        // 4. Tempo critico sob ameaca -> abortar para liberar objetivo / plant / decisao macro imediata
        bool anyThreat = ctx.SelfEnemyVisible
            || (ctx.SelfTookRecentDamage && ctx.SelfSecondsSinceDamage <= RecentDamageWindowSeconds)
            || ctx.ConfirmedEnemiesInTargetSector > 0
            || ctx.PartnerEnemyVisible;
        if (ctx.RoundTimeRemainingSeconds > 0f)
        {
            double minNeeded = Math.Max(8.0, ctx.RemainingRouteEtaSeconds + 4.0);
            if (ctx.RoundTimeRemainingSeconds < minNeeded && anyThreat)
                return Abort("CRITICAL_TIME_UNDER_THREAT");
        }

        // 5. Execucao inviavel por desvantagem numerica confirmada no setor alvo
        if (ctx.ConfirmedEnemiesInTargetSector >= 3 && ctx.AliveTrAllies <= 2)
            return Abort("MULTI_ENEMY_OVERWHELMING_SECTOR");

        // 6. Limites anti-oscilacao / timeout de preempcao local e hold (T2 + T5)
        if (preemptElapsedTicks >= MaxLocalPreemptionTicks)
            return AdaptOrAbort(ctx, "LOCAL_PREEMPTION_TIMEOUT");
        if (!ctx.IsAlreadyLocallyPreempted && HasImmediateSelfThreat(in ctx))
        {
            int effectiveRapid = ctx.RecentRapidPreemptionCount >= 0 ? ctx.RecentRapidPreemptionCount : currentPreemptCount;
            if (effectiveRapid >= MaxPreemptionsPerPlanSlot)
                return Abort("PREEMPTION_OSCILLATION_LIMIT");
            if (currentPreemptCount >= MaxSpacedPreemptionsPerPlanSlot)
                return AdaptOrAbort(ctx, "PREEMPTION_HARD_LIMIT_EXCEEDED");
        }
        if (ctx.PartnerInActiveCombat || ctx.PartnerEnemyVisible)
        {
            if (cumulativeTeamHoldTicks >= MaxCumulativeTeamHoldTicksPerPlan)
                return AdaptOrAbort(ctx, "TEAM_HOLD_CUMULATIVE_TIMEOUT");
            int effectiveHoldLimit = partnerWithinBoundedDuel ? MaxTotalTeamHoldWithActiveDuelTicks : MaxTeamHoldTicks;
            if (teamHoldElapsedTicks >= effectiveHoldLimit)
                return AdaptOrAbort(ctx, "TEAM_HOLD_TIMEOUT");
        }

        // 7. Multiplos inimigos confirmados no setor relevante (T4: sem falsos positivos de outros setores)
        int nonOtherSectorEnemies = Math.Max(0, ctx.TotalRecentlyConfirmedEnemies - Math.Max(0, ctx.ConfirmedEnemiesInOtherSectors));
        bool multiConfirmedClose = ctx.ConfirmedEnemiesInTargetSector >= 2
            || (nonOtherSectorEnemies >= 2
                && ctx.ThreatDistanceUnits <= MultiEnemyReplanRangeUnits
                && (ctx.SelfEnemyVisible || ctx.PartnerEnemyVisible || ctx.ConfirmedEnemiesInTargetSector >= 1));
        if (multiConfirmedClose)
        {
            if (!ctx.C4NearTargetSite && ctx.AliveTrAllies >= 2 && (ctx.RoundTimeRemainingSeconds <= 0f || ctx.RoundTimeRemainingSeconds >= 22.0f))
                return Adapt("MULTI_ENEMY_CONFIRMED_REPLAN");
            if (ctx.RoundTimeRemainingSeconds > 0f && ctx.RoundTimeRemainingSeconds < 15.0f && ctx.TeamSmokeCount == 0 && ctx.TeamFlashCount == 0)
                return Abort("MULTI_ENEMY_NO_UTIL_LOW_TIME");
            if (!ctx.HasPrimaryFirearm && ctx.SelfRecentDamageHp >= 45 && !ctx.C4NearTargetSite && ctx.AliveTrAllies >= 2)
                return Adapt("MULTI_ENEMY_HEAVY_DAMAGE_NO_PRIMARY_REPLAN");
        }

        // 8. Ameaca direta ao proprio bot -> preempcao LOCAL (NUNCA ignora combate; preserva parceiro!)
        if (ctx.SelfEnemyVisible)
        {
            string who = ctx.SelfIsEntry ? "ENTRY" : (ctx.SelfIsTrader ? "TRADER" : "SELF");
            return new(
                V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION,
                $"LOCAL_ENEMY_VISIBLE_{who}",
                SuspendSelfOnly: true,
                HoldPartnerInCover: ctx.PartnerCanTrade || ctx.PartnerPhase >= PositioningV4ExecutionPhase.STAGING_APPROACH,
                AllowFutureResume: true,
                TriggerMacroReplan: false,
                PartnerAction: ctx.PartnerCanTrade ? V4PartnerTacticalAction.HoldCover : V4PartnerTacticalAction.ContinueSupport);
        }

        if (ctx.SelfTookRecentDamage && ctx.SelfSecondsSinceDamage <= RecentDamageWindowSeconds)
        {
            string dmgTag = ctx.SelfDamageWithoutVision ? "LOCAL_DAMAGE_NO_VISION" : "LOCAL_DAMAGE_PREEMPT";
            return new(
                V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION,
                dmgTag,
                SuspendSelfOnly: true,
                HoldPartnerInCover: ctx.PartnerCanTrade || ctx.PartnerPhase >= PositioningV4ExecutionPhase.STAGING_APPROACH,
                AllowFutureResume: true,
                TriggerMacroReplan: false,
                PartnerAction: ctx.PartnerCanTrade ? V4PartnerTacticalAction.HoldCover : V4PartnerTacticalAction.ContinueSupport);
        }

        if (ctx.CriticalSoundNearSelf && ctx.ThreatDistanceUnits <= CriticalSoundThreatDistUnits)
        {
            return new(
                V4TacticalContinuityDecisionKind.LOCAL_COMBAT_PREEMPTION,
                "LOCAL_CRITICAL_SOUND_PREEMPT",
                SuspendSelfOnly: true,
                HoldPartnerInCover: ctx.PartnerCanTrade,
                AllowFutureResume: true,
                TriggerMacroReplan: false,
                PartnerAction: ctx.PartnerCanTrade ? V4PartnerTacticalAction.HoldCover : V4PartnerTacticalAction.ContinueSupport);
        }

        // 9. Parceiro em combate/contato enquanto este bot nao ve inimigo (T1 + T6)
        if (ctx.PartnerInHysteresisTailOnly && !ctx.PartnerEnemyVisible)
        {
            return new(
                V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
                "PARTNER_HYSTERESIS_TAIL_CONTINUE_SUPPORT",
                SuspendSelfOnly: false,
                HoldPartnerInCover: false,
                AllowFutureResume: true,
                TriggerMacroReplan: false,
                PartnerAction: V4PartnerTacticalAction.ContinueSupport);
        }

        if (ctx.PartnerInActiveCombat || ctx.PartnerEnemyVisible)
        {
            // T6: C4 proxima ao bombsite -> protecao contextual diferenciada
            if (ctx.C4NearTargetSite)
            {
                if (ctx.SelfCarryingC4)
                {
                    if (ctx.RoundTimeRemainingSeconds > 0f && ctx.RoundTimeRemainingSeconds < 18.0f)
                        return Adapt("C4_CARRIER_LOW_TIME_REPLAN");
                    return new(
                        V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD,
                        "HOLD_COVER_C4_NEAR_SITE",
                        SuspendSelfOnly: false,
                        HoldPartnerInCover: true,
                        AllowFutureResume: true,
                        TriggerMacroReplan: false,
                        PartnerAction: V4PartnerTacticalAction.ProtectC4Cover);
                }

                if (ctx.PartnerCarryingC4)
                {
                    if (ctx.PartnerCanTrade)
                    {
                        return new(
                            V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD,
                            "ESCORT_COVER_C4_NEAR_SITE",
                            SuspendSelfOnly: false,
                            HoldPartnerInCover: true,
                            AllowFutureResume: true,
                            TriggerMacroReplan: false,
                            PartnerAction: V4PartnerTacticalAction.ProtectC4Cover);
                    }
                    return new(
                        V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
                        "ESCORT_ADVANCE_TO_COVER_C4",
                        SuspendSelfOnly: false,
                        HoldPartnerInCover: false,
                        AllowFutureResume: true,
                        TriggerMacroReplan: false,
                        PartnerAction: V4PartnerTacticalAction.ContinueSupport);
                }

                if (ctx.PartnerCanTrade || ctx.ConfirmedEnemiesInTargetSector >= 2)
                {
                    return new(
                        V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD,
                        "HOLD_COVER_C4_NEAR_SITE",
                        SuspendSelfOnly: false,
                        HoldPartnerInCover: true,
                        AllowFutureResume: true,
                        TriggerMacroReplan: false,
                        PartnerAction: V4PartnerTacticalAction.ProtectC4Cover);
                }

                return new(
                    V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
                    "CONTINUE_SUPPORT_C4_NEAR_SITE",
                    SuspendSelfOnly: false,
                    HoldPartnerInCover: false,
                    AllowFutureResume: true,
                    TriggerMacroReplan: false,
                    PartnerAction: V4PartnerTacticalAction.ContinueSupport);
            }

            // T1: Suporte capaz de trade segura cobertura; suporte sem trade progride sem congelar!
            if (ctx.PartnerCanTrade)
            {
                return new(
                    V4TacticalContinuityDecisionKind.TEMPORARY_TEAM_HOLD,
                    "HOLD_FOR_PARTNER_COMBAT",
                    SuspendSelfOnly: false,
                    HoldPartnerInCover: true,
                    AllowFutureResume: true,
                    TriggerMacroReplan: false,
                    PartnerAction: V4PartnerTacticalAction.HoldCover);
            }

            if (ctx.SelfPhase == PositioningV4ExecutionPhase.OPENING_TRANSIT
                && ctx.ThreatDistanceUnits > PartnerCombatFarOpenDistUnits
                && (ctx.C4InTransit || ctx.TeamPhysicalProgressRatio < 0.35))
            {
                return new(
                    V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
                    "PARTNER_DISTANT_CONTACT_CONTINUE_APPROACH",
                    SuspendSelfOnly: false,
                    HoldPartnerInCover: false,
                    AllowFutureResume: true,
                    TriggerMacroReplan: false,
                    PartnerAction: V4PartnerTacticalAction.ContinueSupport);
            }

            if (ctx.SelfPhase == PositioningV4ExecutionPhase.STAGING_READY)
            {
                return new(
                    V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
                    "STAGING_READY_AWAIT_PARTNER",
                    SuspendSelfOnly: false,
                    HoldPartnerInCover: false,
                    AllowFutureResume: true,
                    TriggerMacroReplan: false,
                    PartnerAction: V4PartnerTacticalAction.None);
            }

            return new(
                V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
                ctx.SelfPhase == PositioningV4ExecutionPhase.FINAL_APPROACH_V3
                    ? "FINAL_APPROACH_CONTINUE_SUPPORT"
                    : "PARTNER_COMBAT_CONTINUE_SUPPORT",
                SuspendSelfOnly: false,
                HoldPartnerInCover: false,
                AllowFutureResume: true,
                TriggerMacroReplan: false,
                PartnerAction: V4PartnerTacticalAction.ContinueSupport);
        }

        // 10. Nenhum sinal comprometedor ativo (ex.: dano antigo expirado, som distante) -> seguir plano
        return new(
            V4TacticalContinuityDecisionKind.CONTINUE_PLAN,
            "PLAN_VIABLE_CONTINUE",
            SuspendSelfOnly: false,
            HoldPartnerInCover: false,
            AllowFutureResume: true,
            TriggerMacroReplan: false,
            PartnerAction: V4PartnerTacticalAction.None);
    }

    private static V4TacticalContinuityDecision AdaptOrAbort(in V4TacticalContinuityContext ctx, string reason)
    {
        if (ctx.AliveTrAllies >= 2 && (ctx.RoundTimeRemainingSeconds <= 0f || ctx.RoundTimeRemainingSeconds >= 20.0f) && !ctx.C4Planted)
            return Adapt(reason);
        return Abort(reason);
    }

    private static V4TacticalContinuityDecision Adapt(string reason) =>
        new(V4TacticalContinuityDecisionKind.ADAPT_OR_REPLAN, reason, SuspendSelfOnly: false, HoldPartnerInCover: false, AllowFutureResume: false, TriggerMacroReplan: true);

    private static V4TacticalContinuityDecision Abort(string reason) =>
        new(V4TacticalContinuityDecisionKind.COLLECTIVE_ABORT, reason, SuspendSelfOnly: false, HoldPartnerInCover: false, AllowFutureResume: false, TriggerMacroReplan: false);
}
