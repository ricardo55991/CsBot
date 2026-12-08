using System;
using System.Collections.Generic;

namespace CsBotManager.PositioningV4;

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
    double PosY = double.NaN);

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
    private readonly Dictionary<int, int> _noProgressTicks = new();
    private readonly Dictionary<int, (double X, double Y)> _oscAnchorBySlot = new();
    private readonly Dictionary<int, int> _oscTicksBySlot = new();
    private readonly Dictionary<(int Slot, PositioningV4ExecutionPhase Phase), int> _recoveriesByPhase = new();
    private readonly Dictionary<int, int> _recoveriesGlobal = new();

    public void Reset()
    {
        _bodyBlockTicks.Clear();
        _yieldTicks.Clear();
        _noProgressTicks.Clear();
        _oscAnchorBySlot.Clear();
        _oscTicksBySlot.Clear();
        _recoveriesByPhase.Clear();
        _recoveriesGlobal.Clear();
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

        bool stalled = (!inp.TopologicalProgressMade && inp.DisplacementUnits < 1.2 && inp.NavProgressUnits < 2.0 && inp.ObservedSpeedUps < 35.0)
            || oscillationStalled;
        if (!stalled)
        {
            _noProgressTicks[inp.BotSlot] = 0;
            _bodyBlockTicks[inp.BotSlot] = 0;
            _yieldTicks[inp.BotSlot] = 0;
            return new(PositioningV4StuckClass.NOT_STUCK, false, false, false, "MAKING_PROGRESS");
        }

        int noProg = oscillationStalled
            ? StuckContinuousTicksThreshold
            : _noProgressTicks.GetValueOrDefault(inp.BotSlot) + 1;
        _noProgressTicks[inp.BotSlot] = noProg;

        // 1) Detector causal de BodyBlock (nunca apenas por proximidade: exige queda simultanea de progresso + janela continua)
        bool causalBodyBlock = inp.NearestTeammateDistanceUnits < BodyBlockDistanceThresholdUnits
                            && inp.NearestTeammateSpeedUps < 80.0
                            && stalled;
        if (causalBodyBlock)
        {
            int bb = _bodyBlockTicks.GetValueOrDefault(inp.BotSlot) + 1;
            _bodyBlockTicks[inp.BotSlot] = bb;
            if (bb >= BodyBlockContinuousWindowTicks)
            {
                int yd = _yieldTicks.GetValueOrDefault(inp.BotSlot) + 1;
                _yieldTicks[inp.BotSlot] = yd;
                if (yd <= MaxBodyBlockYieldTicks && !inp.InsideNarrowChoke)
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
