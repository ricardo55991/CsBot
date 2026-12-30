using System;
using System.Collections.Generic;

namespace CsBotManager.PositioningV4;

public enum NavProgressClassification
{
    PROGRESSING = 0,
    LEGITIMATE_HOLD = 1,
    LATERAL_MOVEMENT = 2,
    BUDDY_BLOCK = 3,
    WORLD_BLOCK = 4,
    NO_WINNING_INTENT = 5,
    INSUFFICIENT_EVIDENCE = 6,
}

public sealed record NavProgressSample(
    string PlanId,
    int AssignmentVersion,
    int Slot,
    string CurrentPortal,
    double RemainingNavDistanceUnits,
    double NavProgressUnits,
    double CumulativeNavProgressUnits,
    string WinningIntentApplied,
    double PhysicalMovementObservedUnits,
    double TimeWithoutProgressSeconds,
    NavProgressClassification Classification,
    string Reason);

public sealed record NavProgressTickInput(
    string PlanId,
    int AssignmentVersion,
    int Slot,
    string RouteKey,
    string CurrentPortal,
    bool IsAlive,
    double RemainingNavDistanceUnits,
    double PhysicalMovementObservedUnits,
    double DeltaTimeSeconds,
    bool HasWinningMoveIntent,
    string WinningIntentApplied,
    bool IsLegitimateHold,
    bool TopologicalProgressMade,
    double NearestTeammateDistanceUnits,
    double NearestTeammateSpeedUps);

/// <summary>
/// P1A: Rastreia progresso navegável real (redução assinada da distância navegável restante),
/// diferenciando deslocamento lateral, oscilação, bloqueio por aliado, obstáculo físico, hold legítimo
/// e ausência de intent vencedor — sem recalcular A* completo a cada tick.
/// </summary>
public sealed class NavProgressTracker
{
    public const double MinNavStepReductionUnits = 1.5;
    public const double MinNetBestGainUnits = 0.5;
    public const double MinLateralPhysicalMoveUnits = 1.5;

    private sealed class SlotNavState
    {
        public string PlanId = string.Empty;
        public int AssignmentVersion = -1;
        public string RouteKey = string.Empty;
        public double LastRemainingNavDist;
        public double BestRemainingNavDist;
        public double CumulativeNavProgress;
        public double TimeWithoutProgressSeconds;
    }

    private readonly Dictionary<int, SlotNavState> _bySlot = new();

    public void Reset() => _bySlot.Clear();
    public void ResetSlot(int slot) => _bySlot.Remove(slot);

    public NavProgressSample EvaluateTick(NavProgressTickInput inp)
    {
        double dt = Math.Max(0.0, double.IsNaN(inp.DeltaTimeSeconds) ? 0.0 : inp.DeltaTimeSeconds);
        double phys = double.IsNaN(inp.PhysicalMovementObservedUnits) ? 0.0 : Math.Max(0.0, inp.PhysicalMovementObservedUnits);

        if (!inp.IsAlive || double.IsNaN(inp.RemainingNavDistanceUnits) || double.IsInfinity(inp.RemainingNavDistanceUnits) || inp.RemainingNavDistanceUnits < 0.0)
        {
            _bySlot.Remove(inp.Slot);
            return new NavProgressSample(
                inp.PlanId, inp.AssignmentVersion, inp.Slot, inp.CurrentPortal,
                inp.RemainingNavDistanceUnits, 0.0, 0.0, inp.WinningIntentApplied,
                phys, 0.0, NavProgressClassification.INSUFFICIENT_EVIDENCE,
                !inp.IsAlive ? "BOT_NOT_ALIVE" : "INVALID_REMAINING_NAV_DISTANCE");
        }

        if (!_bySlot.TryGetValue(inp.Slot, out var st) ||
            !string.Equals(st.PlanId, inp.PlanId, StringComparison.Ordinal) ||
            st.AssignmentVersion != inp.AssignmentVersion)
        {
            st = new SlotNavState
            {
                PlanId = inp.PlanId,
                AssignmentVersion = inp.AssignmentVersion,
                RouteKey = inp.RouteKey,
                LastRemainingNavDist = inp.RemainingNavDistanceUnits,
                BestRemainingNavDist = inp.RemainingNavDistanceUnits,
                CumulativeNavProgress = 0.0,
                TimeWithoutProgressSeconds = 0.0,
            };
            _bySlot[inp.Slot] = st;
            return new NavProgressSample(
                inp.PlanId, inp.AssignmentVersion, inp.Slot, inp.CurrentPortal,
                inp.RemainingNavDistanceUnits, 0.0, 0.0, inp.WinningIntentApplied,
                phys, 0.0,
                inp.IsLegitimateHold ? NavProgressClassification.LEGITIMATE_HOLD : NavProgressClassification.INSUFFICIENT_EVIDENCE,
                "ANCHORED_PLAN_OR_ASSIGNMENT");
        }

        if (!string.Equals(st.RouteKey, inp.RouteKey, StringComparison.Ordinal))
        {
            // Troca de rota reancora referência para jamais fabricar progresso positivo artificial
            st.RouteKey = inp.RouteKey;
            st.LastRemainingNavDist = inp.RemainingNavDistanceUnits;
            st.BestRemainingNavDist = inp.RemainingNavDistanceUnits;
            return new NavProgressSample(
                inp.PlanId, inp.AssignmentVersion, inp.Slot, inp.CurrentPortal,
                inp.RemainingNavDistanceUnits, 0.0, st.CumulativeNavProgress, inp.WinningIntentApplied,
                phys, st.TimeWithoutProgressSeconds,
                inp.IsLegitimateHold ? NavProgressClassification.LEGITIMATE_HOLD : NavProgressClassification.INSUFFICIENT_EVIDENCE,
                "ROUTE_CHANGED_REANCHORED");
        }

        if (!inp.HasWinningMoveIntent)
        {
            st.LastRemainingNavDist = inp.RemainingNavDistanceUnits;
            if (inp.IsLegitimateHold)
            {
                st.TimeWithoutProgressSeconds = 0.0;
                return new NavProgressSample(
                    inp.PlanId, inp.AssignmentVersion, inp.Slot, inp.CurrentPortal,
                    inp.RemainingNavDistanceUnits, 0.0, st.CumulativeNavProgress, inp.WinningIntentApplied,
                    phys, 0.0, NavProgressClassification.LEGITIMATE_HOLD, "LEGITIMATE_HOLD");
            }

            st.TimeWithoutProgressSeconds += dt;
            return new NavProgressSample(
                inp.PlanId, inp.AssignmentVersion, inp.Slot, inp.CurrentPortal,
                inp.RemainingNavDistanceUnits, 0.0, st.CumulativeNavProgress, inp.WinningIntentApplied,
                phys, st.TimeWithoutProgressSeconds, NavProgressClassification.NO_WINNING_INTENT, "NO_WINNING_MOVE_INTENT");
        }

        double rawDelta = st.LastRemainingNavDist - inp.RemainingNavDistanceUnits;
        double netGain = st.BestRemainingNavDist - inp.RemainingNavDistanceUnits;
        st.LastRemainingNavDist = inp.RemainingNavDistanceUnits;

        bool realProgress = (rawDelta >= MinNavStepReductionUnits && netGain >= MinNetBestGainUnits)
            || (inp.TopologicalProgressMade && rawDelta >= -0.5);

        if (realProgress)
        {
            double stepGain = netGain > 0.0 ? netGain : (inp.TopologicalProgressMade && rawDelta > 0.0 ? rawDelta : 0.0);
            if (inp.RemainingNavDistanceUnits < st.BestRemainingNavDist)
                st.BestRemainingNavDist = inp.RemainingNavDistanceUnits;
            st.CumulativeNavProgress += stepGain;
            st.TimeWithoutProgressSeconds = 0.0;
            return new NavProgressSample(
                inp.PlanId, inp.AssignmentVersion, inp.Slot, inp.CurrentPortal,
                inp.RemainingNavDistanceUnits, stepGain, st.CumulativeNavProgress, inp.WinningIntentApplied,
                phys, 0.0, NavProgressClassification.PROGRESSING,
                inp.TopologicalProgressMade ? "TOPOLOGICAL_PORTAL_PROGRESS" : "NAV_DISTANCE_REDUCED");
        }

        double reportedDelta = Math.Min(0.0, rawDelta); // Jamais positivo sem ganho líquido real
        st.TimeWithoutProgressSeconds += dt;

        bool buddyBlock = inp.NearestTeammateDistanceUnits < PositioningV4StuckAndRecoveryController.BodyBlockDistanceThresholdUnits
            && inp.NearestTeammateSpeedUps < 80.0;

        NavProgressClassification cls;
        string reason;
        if (buddyBlock)
        {
            cls = NavProgressClassification.BUDDY_BLOCK;
            reason = "TEAMMATE_BLOCKING_PATH";
        }
        else if (phys >= MinLateralPhysicalMoveUnits)
        {
            cls = NavProgressClassification.LATERAL_MOVEMENT;
            reason = rawDelta < -MinNavStepReductionUnits ? "MOVING_AWAY_OR_OSCILLATING" : "LATERAL_WITHOUT_NAV_GAIN";
        }
        else
        {
            cls = NavProgressClassification.WORLD_BLOCK;
            reason = "WORLD_OBSTACLE_OR_STALL";
        }

        return new NavProgressSample(
            inp.PlanId, inp.AssignmentVersion, inp.Slot, inp.CurrentPortal,
            inp.RemainingNavDistanceUnits, reportedDelta, st.CumulativeNavProgress, inp.WinningIntentApplied,
            phys, st.TimeWithoutProgressSeconds, cls, reason);
    }
}

public enum PositioningV4StuckClass
{
    NOT_STUCK = 0,
    TEMPORARY_BODY_BLOCK = 1,
    OPENING_TRANSIT_STUCK = 2,
    STAGING_APPROACH_STUCK = 3,
    FINAL_APPROACH_STUCK = 4,
    RECOVERY_EXHAUSTED = 5,
}

public sealed record StuckEvaluationInput(
    int BotSlot,
    int Tick,
    PositioningV4ExecutionPhase Phase,
    double DisplacementUnits,
    double NavProgressUnits,
    double ObservedSpeedUps,
    bool CommandedMovement,
    double NearestTeammateDistanceUnits,
    double NearestTeammateSpeedUps,
    bool InsideNarrowChoke,
    bool TopologicalProgressMade = false,
    double PosX = double.NaN,
    double PosY = double.NaN,
    bool InActiveRecovery = false,
    bool RecoveryPhysicalProgressMade = false);

public sealed record StuckEvaluationDecision(
    PositioningV4StuckClass Classification,
    bool ShouldYieldForBodyBlock,
    bool ShouldAttemptBoundedRecovery,
    bool MustCancelFailClosed,
    string Reason);

/// <summary>
/// Fase 6 + Item 5: Detector causal multi-sinal de BodyBlock e Stuck por fase, com limites estritos:
/// - BodyBlock exige distancia < 48u + queda simultanea de progresso + janela continua >= 250ms (16 ticks)
/// - Yield temporario <= 600ms (38 ticks) antes de promover para STUCK
/// - Recovery maximo 1 por fase, maximo 2 global, NUNCA dentro do gargalo B Apps (cancela fail-closed!)
/// </summary>
public sealed class PositioningV4StuckAndRecoveryController
{
    public const double BodyBlockDistanceThresholdUnits = 48.0;
    public const int BodyBlockContinuousWindowTicks = 16; // ~250ms
    public const int MaxBodyBlockYieldTicks = 38;         // ~600ms
    public const int StuckContinuousTicksThreshold = 64;  // ~1000ms sem progresso
    public const double OscillationNetRadiusUnits = 28.0;
    public const int OscillationContinuousTicksThreshold = 128; // ~2000ms preso no mesmo raio liquido
    public const int MaxRecoveriesPerPhase = 1;
    public const int MaxRecoveriesGlobal = 2;

    private readonly Dictionary<int, int> _bodyBlockTicks = new();
    private readonly Dictionary<int, int> _yieldTicks = new();
    private readonly Dictionary<(int Slot, PositioningV4ExecutionPhase Phase), int> _yieldTicksTotalByPhase = new();
    private readonly Dictionary<int, int> _noProgressTicks = new();
    private readonly Dictionary<int, (double X, double Y)> _oscAnchorBySlot = new();
    private readonly Dictionary<int, int> _oscTicksBySlot = new();
    private readonly Dictionary<(int Slot, PositioningV4ExecutionPhase Phase), int> _recoveriesByPhase = new();
    private readonly Dictionary<int, int> _recoveriesGlobal = new();

    public void Reset()
    {
        _bodyBlockTicks.Clear();
        _yieldTicks.Clear();
        _yieldTicksTotalByPhase.Clear();
        _noProgressTicks.Clear();
        _oscAnchorBySlot.Clear();
        _oscTicksBySlot.Clear();
        _recoveriesByPhase.Clear();
        _recoveriesGlobal.Clear();
    }

    /// <summary>
    /// P1 #4: Limpa apenas contadores transitorios de progresso/oscilacao/body-block ao retomar de preempcao local,
    /// preservando estritamente os recovery budgets congelados (MaxRecoveriesPerPhase=1, MaxRecoveriesGlobal=2).
    /// </summary>
    public void ResetTransientCountersForSlot(int botSlot)
    {
        _bodyBlockTicks.Remove(botSlot);
        _yieldTicks.Remove(botSlot);
        _noProgressTicks.Remove(botSlot);
        _oscAnchorBySlot.Remove(botSlot);
        _oscTicksBySlot.Remove(botSlot);
    }

    public int GetGlobalRecoveries(int botSlot) => _recoveriesGlobal.GetValueOrDefault(botSlot);
    public int GetPhaseRecoveries(int botSlot, PositioningV4ExecutionPhase phase) => _recoveriesByPhase.GetValueOrDefault((botSlot, phase));

    public StuckEvaluationDecision Evaluate(StuckEvaluationInput inp)
    {
        if (!inp.CommandedMovement)
        {
            _noProgressTicks[inp.BotSlot] = 0;
            _bodyBlockTicks[inp.BotSlot] = 0;
            _yieldTicks[inp.BotSlot] = 0;
            _oscAnchorBySlot.Remove(inp.BotSlot);
            _oscTicksBySlot[inp.BotSlot] = 0;
            return new(PositioningV4StuckClass.NOT_STUCK, false, false, false, "NO_MOVEMENT_COMMANDED");
        }

        // M2: Recuo/desvio intencional com progresso fisico real durante recovery ativo
        // NAO contabiliza como falha normal de navegacao (_noProgressTicks / _oscTicksBySlot),
        // enquanto recovery SEM progresso fisico segue contabilizando normalmente (nunca infinito!).
        if (inp.InActiveRecovery && inp.RecoveryPhysicalProgressMade && !inp.InsideNarrowChoke)
        {
            _bodyBlockTicks[inp.BotSlot] = 0;
            _yieldTicks[inp.BotSlot] = 0;
            return new(PositioningV4StuckClass.NOT_STUCK, false, false, false, "ACTIVE_RECOVERY_MAKING_PHYSICAL_PROGRESS");
        }

        // Detector de oscilacao por deslocamento liquido (2B.12-R7): pega vai-e-volta com velocidade instantanea alta
        bool oscillationStalled = false;
        if (inp.TopologicalProgressMade)
        {
            _oscAnchorBySlot.Remove(inp.BotSlot);
            _oscTicksBySlot[inp.BotSlot] = 0;
        }
        else if (!double.IsNaN(inp.PosX) && !double.IsNaN(inp.PosY))
        {
            if (!_oscAnchorBySlot.TryGetValue(inp.BotSlot, out var anchor))
            {
                _oscAnchorBySlot[inp.BotSlot] = (inp.PosX, inp.PosY);
                _oscTicksBySlot[inp.BotSlot] = 1;
            }
            else
            {
                double netDist2D = Math.Sqrt((inp.PosX - anchor.X) * (inp.PosX - anchor.X) + (inp.PosY - anchor.Y) * (inp.PosY - anchor.Y));
                if (netDist2D > OscillationNetRadiusUnits)
                {
                    _oscAnchorBySlot[inp.BotSlot] = (inp.PosX, inp.PosY);
                    _oscTicksBySlot[inp.BotSlot] = 1;
                }
                else
                {
                    int oscTicks = _oscTicksBySlot.GetValueOrDefault(inp.BotSlot) + 1;
                    _oscTicksBySlot[inp.BotSlot] = oscTicks;
                    oscillationStalled = oscTicks >= OscillationContinuousTicksThreshold;
                }
            }
        }

        // P1A: Deslocamento lateral com NavProgressUnits <= 0 NÃO conta como progresso real
        bool stalled = (!inp.TopologicalProgressMade && inp.NavProgressUnits < 1.5 &&
                (inp.DisplacementUnits < 1.2 || inp.ObservedSpeedUps < 35.0 || inp.NavProgressUnits <= 0.0))
            || oscillationStalled;
        if (!stalled)
        {
            _noProgressTicks[inp.BotSlot] = 0;
            _bodyBlockTicks[inp.BotSlot] = 0;
            _yieldTicks[inp.BotSlot] = 0;
            _yieldTicksTotalByPhase.Remove((inp.BotSlot, inp.Phase));
            return new(PositioningV4StuckClass.NOT_STUCK, false, false, false, "MAKING_PROGRESS");
        }

        // 1) Detector causal de BodyBlock (nunca apenas por proximidade: exige queda simultanea de progresso + janela continua)
        // MOV-01 (Onda 4.3): Avalia BodyBlock ANTES de incrementar _noProgressTicks para que yield legitimo
        // (<= 600ms) nao queime o orcamento de STUCK/recovery quando um parceiro cruza na frente (ex: R06 641->637).
        // Limite acumulado _yieldTicksTotalByPhase impede ciclos infinitos se parceiro oscilar no limiar.
        // Invariante estrutural: BodyBlockYield NAO pode congelar (HoldStop + reset ActiveRecoveryStalledTicks)
        // um bot que ja esta executando manobra ativa de recovery; preserva literalmente 1/2/38/64.
        bool causalBodyBlock = !inp.InActiveRecovery
                            && inp.NearestTeammateDistanceUnits < BodyBlockDistanceThresholdUnits
                            && inp.NearestTeammateSpeedUps < 80.0
                            && stalled;
        if (causalBodyBlock)
        {
            int bb = _bodyBlockTicks.GetValueOrDefault(inp.BotSlot) + 1;
            _bodyBlockTicks[inp.BotSlot] = bb;
            if (bb >= BodyBlockContinuousWindowTicks)
            {
                int yd = _yieldTicks.GetValueOrDefault(inp.BotSlot) + 1;
                var yKey = (inp.BotSlot, inp.Phase);
                int ydTotal = _yieldTicksTotalByPhase.GetValueOrDefault(yKey) + 1;
                _yieldTicks[inp.BotSlot] = yd;
                _yieldTicksTotalByPhase[yKey] = ydTotal;
                if (yd <= MaxBodyBlockYieldTicks && ydTotal <= MaxBodyBlockYieldTicks && !inp.InsideNarrowChoke)
                {
                    return new(PositioningV4StuckClass.TEMPORARY_BODY_BLOCK,
                        ShouldYieldForBodyBlock: true,
                        ShouldAttemptBoundedRecovery: false,
                        MustCancelFailClosed: false,
                        Reason: "TEMPORARY_BODY_BLOCK_YIELD_LE_600MS");
                }
                // Persistiu alem de 600ms ou dentro do gargalo -> promove para STUCK / cancela
            }
        }
        else
        {
            _bodyBlockTicks[inp.BotSlot] = 0;
            _yieldTicks[inp.BotSlot] = 0;
        }

        int noProg = oscillationStalled
            ? StuckContinuousTicksThreshold
            : _noProgressTicks.GetValueOrDefault(inp.BotSlot) + 1;
        _noProgressTicks[inp.BotSlot] = noProg;

        if (noProg < StuckContinuousTicksThreshold)
        {
            return new(PositioningV4StuckClass.NOT_STUCK, false, false, false, "STALL_BELOW_WINDOW");
        }

        // Item 5: Se preso DENTRO do gargalo estreito B Apps -> NAO executar recovery lateral agressivo; cancelar fail-closed!
        if (inp.InsideNarrowChoke)
        {
            return new(PositioningV4StuckClass.RECOVERY_EXHAUSTED, false, false, true, "STUCK_INSIDE_NARROW_CHOKE_CANCEL_FAIL_CLOSED");
        }

        int phaseRec = _recoveriesByPhase.GetValueOrDefault((inp.BotSlot, inp.Phase));
        int globalRec = _recoveriesGlobal.GetValueOrDefault(inp.BotSlot);
        if (phaseRec >= MaxRecoveriesPerPhase || globalRec >= MaxRecoveriesGlobal)
        {
            return new(PositioningV4StuckClass.RECOVERY_EXHAUSTED, false, false, true, "V4_RECOVERY_BUDGET_EXHAUSTED");
        }

        _recoveriesByPhase[(inp.BotSlot, inp.Phase)] = phaseRec + 1;
        _recoveriesGlobal[inp.BotSlot] = globalRec + 1;
        _noProgressTicks[inp.BotSlot] = 0;
        _oscAnchorBySlot.Remove(inp.BotSlot);
        _oscTicksBySlot[inp.BotSlot] = 0;

        var cls = inp.Phase switch
        {
            PositioningV4ExecutionPhase.OPENING_TRANSIT => PositioningV4StuckClass.OPENING_TRANSIT_STUCK,
            PositioningV4ExecutionPhase.STAGING_APPROACH => PositioningV4StuckClass.STAGING_APPROACH_STUCK,
            _ => PositioningV4StuckClass.FINAL_APPROACH_STUCK,
        };
        return new(cls, false, ShouldAttemptBoundedRecovery: true, MustCancelFailClosed: false, Reason: $"BOUNDED_RECOVERY_{phaseRec + 1}_PHASE_{globalRec + 1}_GLOBAL");
    }
}
