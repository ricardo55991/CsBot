using System;

namespace CsBotManager.PositioningV4.CtFullTeam;

public enum CtDisciplineBehaviorClass
{
    TACTIC_FOLLOWED,
    VALID_HOLD,
    AUTHORIZED_REPOSITION,
    JUSTIFIED_ROTATION,
    COMBAT_INTERRUPTION,
    RETURNED_TO_POSITION,
    UNJUSTIFIED_ABANDONMENT,
    FAILED_TO_REACH,
    INSUFFICIENT_EVIDENCE,
}

public sealed record CtDisciplineObservation(
    bool HasOrder,
    bool ArrivedPhysically,
    float MinDist2D,
    float FinalDist2D,
    float? ArrivalTimeS,
    float HoldTimeS,
    float? FacingYawErrorDeg,
    bool ReturnedAfterCombat,
    string CausingEvent,
    string Decision,
    string Authority,
    string OriginalOrder,
    string SuccessorDestination,
    string PhysicalResult,
    bool HasJustifiedExit,
    bool IsRotation,
    bool IsCombatInterruption,
    bool IsReposition);

public sealed record CtDisciplineTransitionRecord(
    CtDisciplineBehaviorClass BehaviorClass,
    string OriginalOrder,
    string CausingEvent,
    string Decision,
    string Authority,
    string SuccessorDestination,
    string PhysicalResult);

/// <summary>
/// CT-D6: Classificador puro e deterministico de disciplina tatica CT.
/// Nao e um controlador paralelo: apenas rotula transicoes fisicas observadas.
/// </summary>
public static class CtDisciplineClassifier
{
    public const float ArrivalThresholdUnits2D = 95.0f;
    public const float ValidNearbyHoldRadiusUnits2D = 140.0f;
    public const float FacingSectorMaxYawErrorDeg = 28.0f;
    public const float HeldSustainedSeconds = 0.75f;

    public static CtDisciplineTransitionRecord Classify(CtDisciplineObservation obs)
    {
        CtDisciplineBehaviorClass cls;
        if (!obs.HasOrder || !float.IsFinite(obs.MinDist2D))
        {
            cls = CtDisciplineBehaviorClass.INSUFFICIENT_EVIDENCE;
        }
        else if (obs.ReturnedAfterCombat && obs.ArrivedPhysically)
        {
            cls = CtDisciplineBehaviorClass.RETURNED_TO_POSITION;
        }
        else if (obs.IsCombatInterruption)
        {
            cls = CtDisciplineBehaviorClass.COMBAT_INTERRUPTION;
        }
        else if (obs.IsRotation && obs.HasJustifiedExit)
        {
            cls = CtDisciplineBehaviorClass.JUSTIFIED_ROTATION;
        }
        else if (obs.IsReposition && obs.HasJustifiedExit)
        {
            cls = CtDisciplineBehaviorClass.AUTHORIZED_REPOSITION;
        }
        else if (obs.ArrivedPhysically && !obs.HasJustifiedExit && float.IsFinite(obs.FinalDist2D) && obs.FinalDist2D > ValidNearbyHoldRadiusUnits2D)
        {
            cls = CtDisciplineBehaviorClass.UNJUSTIFIED_ABANDONMENT;
        }
        else if (obs.ArrivedPhysically &&
                 obs.MinDist2D <= ValidNearbyHoldRadiusUnits2D &&
                 obs.HoldTimeS >= HeldSustainedSeconds &&
                 obs.FacingYawErrorDeg.HasValue &&
                 float.IsFinite(obs.FacingYawErrorDeg.Value) &&
                 obs.FacingYawErrorDeg.Value <= FacingSectorMaxYawErrorDeg)
        {
            cls = CtDisciplineBehaviorClass.VALID_HOLD;
        }
        else if (obs.ArrivedPhysically)
        {
            cls = CtDisciplineBehaviorClass.TACTIC_FOLLOWED;
        }
        else
        {
            cls = CtDisciplineBehaviorClass.FAILED_TO_REACH;
        }

        return new CtDisciplineTransitionRecord(
            cls,
            obs.OriginalOrder ?? string.Empty,
            obs.CausingEvent ?? string.Empty,
            obs.Decision ?? string.Empty,
            obs.Authority ?? string.Empty,
            obs.SuccessorDestination ?? string.Empty,
            obs.PhysicalResult ?? string.Empty);
    }
}
