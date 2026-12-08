using System;
using System.Collections.Generic;
using System.Linq;

namespace CsBotManager;

/// <summary>
/// MARCO 2B.10.2 — Contexto dinâmico REAL do candidato neural.
///
/// Nenhum gate dinâmico pode chegar ao EvaluateSlot como constante. Quando a
/// telemetria de runtime não estiver disponível, o chamador deve preencher
/// <see cref="DynamicContextKnown"/> = false; nesse caso a concessão é bloqueada
/// com NEURAL_DYNAMIC_CONTEXT_UNKNOWN e o campo ausente é registrado.
/// </summary>
public sealed record ShadowEligibilityContext
{
    // ---- relógio (§1) ----
    public bool FreezeEndTimeAvailable { get; init; } = true;
    public int FreezeEndRoundId { get; init; }
    /// <summary>
    /// 2B.10.3.1 §6 — chave CANÔNICA do relógio neural. Nunca recebe o ScoreRoundId:
    /// o relógio de FreezeEnd pertence à instância física admitida.
    /// </summary>
    public long FreezeEndRuntimeRoundInstanceId { get; init; }
    public int FreezeEndTick { get; init; } = -1;
    public double FreezeEndServerTime { get; init; }
    public double ElapsedPostFreezeTime { get; init; }
    public double GrantWindowSeconds { get; init; } = 6.0;

    // ---- rota de abertura / redirecionamento seguro (§9) ----
    public bool OpeningRouteActive { get; init; }
    public bool SafeToRedirectOpeningRoute { get; init; }
    public bool QueueHoldCritical { get; init; }
    public bool PortalTraversalActive { get; init; }
    public bool StepTransitionActive { get; init; }
    public bool RecoveryActive { get; init; }
    public bool SafeRedirectPointPassed { get; init; }
    public bool PortalStateKnown { get; init; } = true;
    public string ExecutorState { get; init; } = "UNKNOWN";
    public string LastBlockCause { get; init; } = "UNKNOWN";
    public int BlockedDurationMs { get; init; }
    public int PortalEnterTick { get; init; } = -1;
    public bool PortalCleared { get; init; }
    public bool PortalTraversalPending { get; init; }
    public bool QueueWaitActive { get; init; }
    public int? PredecessorSlot { get; init; }
    public bool PortalOccupied { get; init; }
    public bool WaitingForScheduledRelease { get; init; }
    public bool CorridorQueueTimeoutArmed { get; init; }

    // ---- combate / dano / ameaça ----
    public bool HasContact { get; init; }
    public bool TookDamage { get; init; }
    public bool HostileUtility { get; init; }
    public bool InCombat { get; init; }

    // ---- plano / papel ----
    public bool PlanChangedRecently { get; init; }
    public bool RoleChangedRecently { get; init; }
    public bool RoleCompatible { get; init; } = true;
    public bool C4Compatible { get; init; } = true;

    // ---- física ----
    public bool SpotReachable { get; init; } = true;
    public bool RouteCertified { get; init; } = true;
    public double NavDistance { get; init; } = -1.0;

    // ---- contrato de contexto ----
    public bool DynamicContextKnown { get; init; } = true;
    /// <summary>
    /// 2B.10.3 — correlação entre a instância física de round (RuntimeRoundInstanceId),
    /// o ScoreRoundId corrente e o InternalRoundId do lifecycle. Sem correlação o
    /// candidato é bloqueado (fail-closed) com ROUND_CORRELATION_UNKNOWN.
    /// </summary>
    public bool CorrelationKnown { get; init; } = true;
    /// <summary>Quando true, spot fora do contrato dos 53 é rejeitado (produção).</summary>
    public bool RequireCatalogSpot { get; init; }
    public string MissingContextFields { get; init; } = string.Empty;

    public static ShadowEligibilityContext Legacy(
        bool openingRouteActive, bool hasContact, bool tookDamage, bool hostileUtility,
        bool planChangedRecently, bool c4Compatible, bool roleCompatible, bool spotReachable,
        double elapsedPostFreezeTime) => new()
        {
            OpeningRouteActive = openingRouteActive,
            HasContact = hasContact,
            TookDamage = tookDamage,
            HostileUtility = hostileUtility,
            InCombat = hasContact || tookDamage,
            PlanChangedRecently = planChangedRecently,
            C4Compatible = c4Compatible,
            RoleCompatible = roleCompatible,
            SpotReachable = spotReachable,
            SafeToRedirectOpeningRoute = true,
            ElapsedPostFreezeTime = elapsedPostFreezeTime,
            DynamicContextKnown = true,
            RequireCatalogSpot = false,
        };
}

public sealed record ShadowEligibilityEvaluation
{
    public string Status { get; init; } = "INELIGIBLE"; // ELIGIBLE_FOR_FUTURE_CANARY | INELIGIBLE
    public string Reason { get; init; } = string.Empty;
    public int WindowSampleCount { get; init; }
    public int StableSectorCount { get; init; }
    public int StableSpotCount { get; init; }
    public string[] WindowSectorSequence { get; init; } = Array.Empty<string>();
    public string[] WindowSpotSequence { get; init; } = Array.Empty<string>();
    public string[] FailedGates { get; init; } = Array.Empty<string>();
    public float Margin { get; init; }
    public int OscillationCount { get; init; }
    public double CooldownRemainingSeconds { get; init; }
    public bool Expired { get; init; }

    // ---- 2B.10.2 ----
    public string CanonicalSpotSector { get; init; } = PositioningSpotSemanticContract.UnknownSector;
    public bool SectorSpotCompatible { get; init; }
    public string SpotSectorCompatibilitySource { get; init; } = PositioningSpotSemanticContract.SectorSource;
    public double ElapsedPostFreezeMs { get; init; } = -1.0;
    public double GrantWindowRemainingMs { get; init; } = -1.0;
    public int FreezeEndRoundId { get; init; }
    /// <summary>2B.10.3.1 - instancia fisica admitida dona do relogio neural.</summary>
    public long FreezeEndRuntimeRoundInstanceId { get; init; }
    public int FreezeEndTick { get; init; } = -1;
    public int EvaluationTick { get; init; } = -1;
    public bool DynamicContextKnown { get; init; } = true;
    public bool OpeningRouteActive { get; init; }
    public bool SafeToRedirectOpeningRoute { get; init; }
    public string RedirectRejectionReason { get; init; } = string.Empty;
    public string ConfidenceSemantic { get; init; } = PositioningTransformerContract.ThresholdConfidenceSemantic;
}

public sealed record TeamDistributionEvaluation
{
    public bool Accepted { get; init; }
    public string Classification { get; init; } = "VALID"; // VALID | CT_MID_COLLAPSE | CT_TEAM_DISTRIBUTION_INVALID
    public string Reason { get; init; } = string.Empty;
    public int NeuralCtCountA { get; init; }
    public int NeuralCtCountMid { get; init; }
    public int NeuralCtCountB { get; init; }
    public int PlannedCtCountA { get; init; }
    public int PlannedCtCountMid { get; init; }
    public int PlannedCtCountB { get; init; }
}

public sealed class PositioningAuthorityEligibilityGate
{
    private sealed class SlotWindow
    {
        public readonly Queue<(string Sector, string Spot)> History = new();
        public string LastStableSector = string.Empty;
        public int OscillationCount;
        public double CooldownUntilTime;
        public bool Expired;
        public bool ExpirationEmitted;
        public string LastEmittedReason = string.Empty;
        public bool EmittedAtFiveSamples;
    }

    private readonly Dictionary<(string RunId, long RuntimeRoundInstanceId, string Team, int BotSlot), SlotWindow> _windows = new();

    public void ResetSlot(string runId, long runtimeRoundInstanceId, string team, int botSlot)
    {
        _windows.Remove((runId, runtimeRoundInstanceId, team, botSlot));
    }

    public void ResetRound(string runId, long runtimeRoundInstanceId)
    {
        var keys = _windows.Keys.Where(k => k.RunId == runId && k.RuntimeRoundInstanceId == runtimeRoundInstanceId).ToList();
        foreach (var k in keys) _windows.Remove(k);
    }

    // ------------------------------------------------------------------ 2B.10.2 core
    public ShadowEligibilityEvaluation EvaluateSlot(
        string runId,
        long runtimeRoundInstanceId,
        int slot,
        bool isFreezeTime,
        bool isAlive,
        bool utilityDecisionAvailable,
        string team,
        string neuralSector,
        string neuralSpot,
        float stateConfidence,
        float sectorConfidence,
        float spotConfidence,
        float margin,
        double currentTime,
        ShadowEligibilityContext ctx,
        bool spotCtAllowed = true)
    {
        ctx ??= new ShadowEligibilityContext();

        if (isFreezeTime)
            return new ShadowEligibilityEvaluation
            {
                Status = "INELIGIBLE",
                Reason = "FREEZETIME_OBSERVATION_ONLY",
                OpeningRouteActive = ctx.OpeningRouteActive,
                SafeToRedirectOpeningRoute = ctx.SafeToRedirectOpeningRoute,
            };

        var key = (runId, runtimeRoundInstanceId, team, slot);
        if (!isAlive)
        {
            _windows.Remove(key);
            return new ShadowEligibilityEvaluation
            {
                Status = "INELIGIBLE",
                Reason = "NEURAL_DYNAMIC_CONTEXT_INELIGIBLE",
                FailedGates = new[] { "NEURAL_DYNAMIC_CONTEXT_INELIGIBLE" },
            };
        }

        if ((team == "CT" && neuralSector == "T") || (team == "TR" && neuralSector == "CT"))
            return new ShadowEligibilityEvaluation
            {
                Status = "INELIGIBLE",
                Reason = "NEURAL_SIDE_MASK_REJECTED",
                FailedGates = new[] { "NEURAL_SIDE_MASK_REJECTED" },
            };

        // ---------------------------------------------------------------
        // 2B.10.3 — §1: sem correlação de identidade de round a janela neural
        // NÃO avança e nenhuma autoridade pode ser concedida (fail-closed).
        // ---------------------------------------------------------------
        if (!ctx.CorrelationKnown)
            return new ShadowEligibilityEvaluation
            {
                Status = "INELIGIBLE",
                Reason = "ROUND_CORRELATION_UNKNOWN",
                FailedGates = new[] { "ROUND_CORRELATION_UNKNOWN" },
                FreezeEndRoundId = ctx.FreezeEndRoundId,
                FreezeEndRuntimeRoundInstanceId = ctx.FreezeEndRuntimeRoundInstanceId,
                FreezeEndTick = ctx.FreezeEndTick,
                DynamicContextKnown = ctx.DynamicContextKnown,
                OpeningRouteActive = ctx.OpeningRouteActive,
                SafeToRedirectOpeningRoute = ctx.SafeToRedirectOpeningRoute,
                RedirectRejectionReason = "ROUND_CORRELATION_UNKNOWN",
            };

        if (team == "CT" && !spotCtAllowed)
            return new ShadowEligibilityEvaluation
            {
                Status = "INELIGIBLE",
                Reason = "NEURAL_SPOT_NOT_CT_ALLOWED",
                FailedGates = new[] { "NEURAL_SPOT_NOT_CT_ALLOWED" },
            };

        // ---------------------------------------------------------------
        // §5 — coerência setor↔spot ANTES de tocar a StabilityWindow.
        // Par incompatível não entra na janela, não entra no TeamDistributionGate,
        // não recebe lease e não inicia rota.
        // ---------------------------------------------------------------
        bool spotInContract = PositioningSpotSemanticContract.TryGetNeuralSector(neuralSpot, out string canonicalSector);
        bool sectorSpotCompatible = spotInContract &&
            string.Equals((neuralSector ?? string.Empty).Trim(), canonicalSector, StringComparison.OrdinalIgnoreCase);

        if (!spotInContract && ctx.RequireCatalogSpot)
            return new ShadowEligibilityEvaluation
            {
                Status = "INELIGIBLE",
                Reason = "NEURAL_SPOT_NOT_IN_CONTRACT",
                FailedGates = new[] { "NEURAL_SPOT_NOT_IN_CONTRACT" },
                CanonicalSpotSector = canonicalSector,
                SectorSpotCompatible = false,
                ElapsedPostFreezeMs = Math.Round(ctx.ElapsedPostFreezeTime * 1000.0, 3),
                FreezeEndRoundId = ctx.FreezeEndRoundId,
                FreezeEndRuntimeRoundInstanceId = ctx.FreezeEndRuntimeRoundInstanceId,
                FreezeEndTick = ctx.FreezeEndTick,
                DynamicContextKnown = ctx.DynamicContextKnown,
                OpeningRouteActive = ctx.OpeningRouteActive,
                SafeToRedirectOpeningRoute = ctx.SafeToRedirectOpeningRoute,
            };

        if (spotInContract && !sectorSpotCompatible)
            return new ShadowEligibilityEvaluation
            {
                Status = "INELIGIBLE",
                Reason = "NEURAL_SPOT_SECTOR_MISMATCH",
                FailedGates = new[] { "NEURAL_SPOT_SECTOR_MISMATCH" },
                CanonicalSpotSector = canonicalSector,
                SectorSpotCompatible = false,
                ElapsedPostFreezeMs = Math.Round(ctx.ElapsedPostFreezeTime * 1000.0, 3),
                FreezeEndRoundId = ctx.FreezeEndRoundId,
                FreezeEndRuntimeRoundInstanceId = ctx.FreezeEndRuntimeRoundInstanceId,
                FreezeEndTick = ctx.FreezeEndTick,
                DynamicContextKnown = ctx.DynamicContextKnown,
                OpeningRouteActive = ctx.OpeningRouteActive,
                SafeToRedirectOpeningRoute = ctx.SafeToRedirectOpeningRoute,
                RedirectRejectionReason = "NEURAL_SPOT_SECTOR_MISMATCH",
            };

        // ---------------------------------------------------------------
        // §1 — relógio exclusivo por RuntimeRoundInstanceId (instancia fisica admitida).
        // ---------------------------------------------------------------
        if (!ctx.FreezeEndTimeAvailable || ctx.FreezeEndRuntimeRoundInstanceId != runtimeRoundInstanceId)
            return new ShadowEligibilityEvaluation
            {
                Status = "INELIGIBLE",
                Reason = "NEURAL_FREEZE_END_TIME_MISSING",
                FailedGates = new[] { "NEURAL_FREEZE_END_TIME_MISSING" },
                CanonicalSpotSector = canonicalSector,
                SectorSpotCompatible = sectorSpotCompatible,
                ElapsedPostFreezeMs = -1.0,
                FreezeEndRoundId = ctx.FreezeEndRoundId,
                FreezeEndRuntimeRoundInstanceId = ctx.FreezeEndRuntimeRoundInstanceId,
                FreezeEndTick = ctx.FreezeEndTick,
                DynamicContextKnown = ctx.DynamicContextKnown,
            };

        if (ctx.ElapsedPostFreezeTime < 0.0)
            return new ShadowEligibilityEvaluation
            {
                Status = "INELIGIBLE",
                Reason = "NEURAL_FREEZE_END_TIME_INVALID",
                FailedGates = new[] { "NEURAL_FREEZE_END_TIME_INVALID" },
                CanonicalSpotSector = canonicalSector,
                SectorSpotCompatible = sectorSpotCompatible,
                ElapsedPostFreezeMs = -1.0,
                FreezeEndRoundId = ctx.FreezeEndRoundId,
                FreezeEndRuntimeRoundInstanceId = ctx.FreezeEndRuntimeRoundInstanceId,
                FreezeEndTick = ctx.FreezeEndTick,
            };

        if (!_windows.TryGetValue(key, out var win))
        {
            win = new SlotWindow();
            _windows[key] = win;
        }

        if (!string.IsNullOrEmpty(win.LastStableSector) && win.LastStableSector != neuralSector)
        {
            win.OscillationCount++;
            win.CooldownUntilTime = currentTime + 2.0;
        }
        win.LastStableSector = neuralSector ?? string.Empty;
        win.History.Enqueue((neuralSector ?? string.Empty, neuralSpot ?? string.Empty));
        while (win.History.Count > 5) win.History.Dequeue();

        int sampleCount = win.History.Count;
        int secCount = win.History.Count(h => h.Sector == neuralSector);
        int spotCount = win.History.Count(h => h.Spot == neuralSpot);
        string[] secSeq = win.History.Select(h => h.Sector).ToArray();
        string[] spotSeq = win.History.Select(h => h.Spot).ToArray();
        double cd = Math.Max(0.0, win.CooldownUntilTime - currentTime);

        var failed = new List<string>();
        // §7 — contexto dinâmico desconhecido impede concessão, mas a janela continua
        // sendo observada (a telemetria do diagnóstico precisa comprovar WindowSampleCount = 5).
        if (!ctx.DynamicContextKnown)
        {
            failed.Add("NEURAL_DYNAMIC_CONTEXT_UNKNOWN");
            if (!string.IsNullOrWhiteSpace(ctx.MissingContextFields))
                failed.Add("MISSING_CONTEXT:" + ctx.MissingContextFields);
        }
        if (!utilityDecisionAvailable) failed.Add("NEURAL_UTILITY_CONTEXT_UNKNOWN");
        if (sampleCount < 5) failed.Add("NEURAL_WINDOW_WARMING_UP");
        if (stateConfidence < PositioningTransformerContract.StateConfidenceThreshold) failed.Add("NEURAL_STATE_CONFIDENCE_LOW");
        if (sectorConfidence < PositioningTransformerContract.SectorConfidenceThreshold) failed.Add("NEURAL_SECTOR_CONFIDENCE_LOW");
        if (spotConfidence < PositioningTransformerContract.SpotConfidenceThreshold) failed.Add("NEURAL_SPOT_CONFIDENCE_LOW");
        if (margin < PositioningTransformerContract.MarginThreshold) failed.Add("NEURAL_MARGIN_LOW");
        if (cd > 0.0) failed.Add("NEURAL_COOLDOWN_ACTIVE");
        if (sampleCount >= 5 && secCount < 4) failed.Add("NEURAL_SECTOR_UNSTABLE");
        if (sampleCount >= 5 && spotCount < 3) failed.Add("NEURAL_SPOT_UNSTABLE");

        // §7/§8/§9 — gates dinâmicos reais
        if (ctx.HasContact) failed.Add("NEURAL_CONTACT_ACTIVE");
        if (ctx.TookDamage) failed.Add("NEURAL_TOOK_DAMAGE");
        if (ctx.HostileUtility) failed.Add("NEURAL_HOSTILE_UTILITY_ACTIVE");
        if (ctx.InCombat) failed.Add("NEURAL_IN_COMBAT");
        if (ctx.PlanChangedRecently) failed.Add("NEURAL_PLAN_CHANGED_RECENTLY");
        if (ctx.RoleChangedRecently) failed.Add("NEURAL_ROLE_CHANGED_RECENTLY");
        if (!ctx.C4Compatible) failed.Add("NEURAL_DYNAMIC_CONTEXT_INELIGIBLE");
        if (!ctx.RoleCompatible) failed.Add("NEURAL_ROLE_INCOMPATIBLE");
        if (!ctx.SpotReachable) failed.Add("NEURAL_SPOT_UNREACHABLE");
        if (!ctx.RouteCertified) failed.Add("NEURAL_ROUTE_NOT_CERTIFIED");
        if (ctx.SafeRedirectPointPassed) failed.Add("NEURAL_SAFE_REDIRECT_POINT_PASSED");

        // §9 — rota de abertura ativa NÃO bloqueia por si só; exige redirect seguro.
        if (ctx.OpeningRouteActive && !ctx.SafeToRedirectOpeningRoute)
            failed.Add("NEURAL_SAFE_REDIRECT_UNAVAILABLE");
        if (ctx.QueueHoldCritical) failed.Add("NEURAL_QUEUE_HOLD_CRITICAL");
        if (ctx.PortalTraversalActive) failed.Add("NEURAL_PORTAL_TRAVERSAL_ACTIVE");
        if (ctx.StepTransitionActive) failed.Add("NEURAL_STEP_TRANSITION_ACTIVE");
        if (ctx.RecoveryActive) failed.Add("NEURAL_RECOVERY_ACTIVE");

        if (ctx.ElapsedPostFreezeTime > ctx.GrantWindowSeconds)
        {
            win.Expired = true;
            failed.Add("NEURAL_GRANT_WINDOW_EXPIRED");
        }

        double elapsedMs = Math.Round(ctx.ElapsedPostFreezeTime * 1000.0, 3);
        double remainingMs = Math.Round(Math.Max(0.0, ctx.GrantWindowSeconds - ctx.ElapsedPostFreezeTime) * 1000.0, 3);

        return new ShadowEligibilityEvaluation
        {
            Status = failed.Count == 0 ? "ELIGIBLE_FOR_FUTURE_CANARY" : "INELIGIBLE",
            Reason = failed.Count == 0 ? "ELIGIBLE" : failed[0],
            WindowSampleCount = sampleCount,
            StableSectorCount = secCount,
            StableSpotCount = spotCount,
            WindowSectorSequence = secSeq,
            WindowSpotSequence = spotSeq,
            FailedGates = failed.ToArray(),
            Margin = margin,
            OscillationCount = win.OscillationCount,
            CooldownRemainingSeconds = cd,
            Expired = win.Expired,
            CanonicalSpotSector = canonicalSector,
            SectorSpotCompatible = sectorSpotCompatible,
            SpotSectorCompatibilitySource = PositioningSpotSemanticContract.SectorSource,
            ElapsedPostFreezeMs = elapsedMs,
            GrantWindowRemainingMs = remainingMs,
            FreezeEndRoundId = ctx.FreezeEndRoundId,
                FreezeEndRuntimeRoundInstanceId = ctx.FreezeEndRuntimeRoundInstanceId,
            FreezeEndTick = ctx.FreezeEndTick,
            EvaluationTick = (int)Math.Round(currentTime),
            DynamicContextKnown = ctx.DynamicContextKnown,
            OpeningRouteActive = ctx.OpeningRouteActive,
            SafeToRedirectOpeningRoute = ctx.SafeToRedirectOpeningRoute,
            RedirectRejectionReason = failed.Count == 0 ? string.Empty : failed[0],
        };
    }

    // ------------------------------------------------------------------ legacy overloads
    public ShadowEligibilityEvaluation EvaluateSlot(
        string runId,
        long runtimeRoundInstanceId,
        int slot,
        bool isFreezeTime,
        bool isAlive,
        bool utilityDecisionAvailable,
        bool openingRouteActive,
        bool hasContact,
        bool tookDamage,
        bool hostileUtility,
        bool planChangedRecently,
        bool c4Compatible,
        bool roleCompatible,
        bool spotReachable,
        string team,
        string neuralSector,
        string neuralSpot,
        float sectorConfidence,
        float spotConfidence,
        float stateConfidence,
        float margin,
        double currentTime,
        double elapsedPostFreezeTime = 0.0,
        bool spotCtAllowed = true) =>
        EvaluateSlot(runId, runtimeRoundInstanceId, slot, isFreezeTime, isAlive, utilityDecisionAvailable, team,
            neuralSector, neuralSpot, stateConfidence, sectorConfidence, spotConfidence, margin, currentTime,
            ShadowEligibilityContext.Legacy(openingRouteActive, hasContact, tookDamage, hostileUtility,
                planChangedRecently, c4Compatible, roleCompatible, spotReachable, elapsedPostFreezeTime)
            with { FreezeEndRuntimeRoundInstanceId = runtimeRoundInstanceId, FreezeEndTick = 0, FreezeEndTimeAvailable = true },
            spotCtAllowed);

    public ShadowEligibilityEvaluation EvaluateSlot(
        int slot, bool isFreezeTime, bool isAlive, bool utilityDecisionAvailable, bool openingRouteActive,
        bool hasContact, bool tookDamage, bool hostileUtility, bool planChangedRecently, bool c4Compatible,
        bool roleCompatible, bool spotReachable, string team, string neuralSector, string neuralSpot,
        float sectorConfidence, float spotConfidence, float stateConfidence, float margin, double currentTime) =>
        EvaluateSlot("test", 1, slot, isFreezeTime, isAlive, utilityDecisionAvailable, openingRouteActive,
            hasContact, tookDamage, hostileUtility, planChangedRecently, c4Compatible, roleCompatible, spotReachable,
            team, neuralSector, neuralSpot, sectorConfidence, spotConfidence, stateConfidence, margin, currentTime, 1.0, true);

    public bool ShouldEmitTelemetry(string runId, long runtimeRoundInstanceId, string team, int slot, ShadowEligibilityEvaluation eval)
    {
        if (!_windows.TryGetValue((runId, runtimeRoundInstanceId, team, slot), out var win)) return false;
        if (eval.Reason == "NEURAL_GRANT_WINDOW_EXPIRED")
        {
            if (win.ExpirationEmitted) return false;
            win.ExpirationEmitted = true;
            win.LastEmittedReason = eval.Reason;
            return true;
        }
        if (eval.WindowSampleCount == 5 && !win.EmittedAtFiveSamples)
        {
            win.EmittedAtFiveSamples = true;
            win.LastEmittedReason = eval.Reason;
            return true;
        }
        if (win.LastEmittedReason != eval.Reason)
        {
            win.LastEmittedReason = eval.Reason;
            return true;
        }
        return false;
    }

    public static TeamDistributionEvaluation EvaluateCtTeamDistribution(
        IReadOnlyList<string> neuralCtSectors,
        IReadOnlyList<string> plannedCtSectors)
    {
        int nA = neuralCtSectors.Count(s => s == "A");
        int nMid = neuralCtSectors.Count(s => s == "MID");
        int nB = neuralCtSectors.Count(s => s == "B");
        int pA = plannedCtSectors.Count(s => s == "A");
        int pMid = plannedCtSectors.Count(s => s == "MID");
        int pB = plannedCtSectors.Count(s => s == "B");

        if (nMid >= 4 && pMid < 4)
        {
            return new TeamDistributionEvaluation
            {
                Accepted = false,
                Classification = "CT_MID_COLLAPSE",
                Reason = "TEAM_DISTRIBUTION_GATE_REJECTED",
                NeuralCtCountA = nA, NeuralCtCountMid = nMid, NeuralCtCountB = nB,
                PlannedCtCountA = pA, PlannedCtCountMid = pMid, PlannedCtCountB = pB,
            };
        }
        if ((pA > 0 && nA == 0) || (pB > 0 && nB == 0) || nMid > Math.Max(3, pMid))
        {
            return new TeamDistributionEvaluation
            {
                Accepted = false,
                Classification = "CT_TEAM_DISTRIBUTION_INVALID",
                Reason = "TEAM_DISTRIBUTION_GATE_REJECTED",
                NeuralCtCountA = nA, NeuralCtCountMid = nMid, NeuralCtCountB = nB,
                PlannedCtCountA = pA, PlannedCtCountMid = pMid, PlannedCtCountB = pB,
            };
        }
        return new TeamDistributionEvaluation
        {
            Accepted = true,
            Classification = "VALID",
            Reason = "VALID",
            NeuralCtCountA = nA, NeuralCtCountMid = nMid, NeuralCtCountB = nB,
            PlannedCtCountA = pA, PlannedCtCountMid = pMid, PlannedCtCountB = pB,
        };
    }
}
