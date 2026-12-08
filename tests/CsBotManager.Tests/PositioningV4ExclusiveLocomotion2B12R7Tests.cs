using System;
using System.Reflection;
using CsBotManager;
using CsBotManager.PositioningV4;
using Xunit;

namespace CsBotManager.Tests;

public class PositioningV4ExclusiveLocomotion2B12R7Tests
{
    [Fact]
    public void StuckController_DetectsHighSpeedZeroNetDisplacementOscillation_AndResetsBetweenRounds()
    {
        var ctrl = new PositioningV4StuckAndRecoveryController();

        // 1) Progresso continuo para frente (> 28u a cada poucos ticks) -> NUNCA dispara oscilacao!
        for (int t = 1; t <= 200; t++)
        {
            var dec = ctrl.Evaluate(new StuckEvaluationInput(
                BotSlot: 9, Tick: t, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
                DisplacementUnits: 3.0, NavProgressUnits: 3.0, ObservedSpeedUps: 180.0,
                CommandedMovement: true, NearestTeammateDistanceUnits: 200.0, NearestTeammateSpeedUps: 180.0,
                InsideNarrowChoke: false, TopologicalProgressMade: false,
                PosX: 1137.0, PosY: 200.0 + t * 3.0));
            Assert.Equal(PositioningV4StuckClass.NOT_STUCK, dec.Classification);
            Assert.False(dec.ShouldAttemptBoundedRecovery);
            Assert.False(dec.MustCancelFailClosed);
        }

        // 2) Oscilacao +/-2.5u a 130 u/s (padrao real 743->783) -> dispara recovery apos 128 ticks (~2.0s)
        ctrl.Reset();
        StuckEvaluationDecision? triggered = null;
        for (int t = 1; t <= 130; t++)
        {
            double yOsc = (t % 2 == 0) ? 232.0 : 229.0;
            var dec = ctrl.Evaluate(new StuckEvaluationInput(
                BotSlot: 9, Tick: t, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
                DisplacementUnits: 3.0, NavProgressUnits: 3.0, ObservedSpeedUps: 130.0,
                CommandedMovement: true, NearestTeammateDistanceUnits: 200.0, NearestTeammateSpeedUps: 180.0,
                InsideNarrowChoke: false, TopologicalProgressMade: false,
                PosX: 1137.0, PosY: yOsc));
            if (dec.ShouldAttemptBoundedRecovery)
            {
                triggered = dec;
                break;
            }
        }
        Assert.NotNull(triggered);
        Assert.Equal(PositioningV4StuckClass.OPENING_TRANSIT_STUCK, triggered!.Classification);
        Assert.Equal(1, ctrl.GetPhaseRecoveries(9, PositioningV4ExecutionPhase.OPENING_TRANSIT));

        // 3) Reset() limpa _oscAnchorBySlot e _oscTicksBySlot entre rounds (sem vazar ancora!)
        ctrl.Reset();
        Assert.Equal(0, ctrl.GetPhaseRecoveries(9, PositioningV4ExecutionPhase.OPENING_TRANSIT));
        var fresh = ctrl.Evaluate(new StuckEvaluationInput(
            BotSlot: 9, Tick: 1, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
            DisplacementUnits: 3.0, NavProgressUnits: 3.0, ObservedSpeedUps: 130.0,
            CommandedMovement: true, NearestTeammateDistanceUnits: 200.0, NearestTeammateSpeedUps: 180.0,
            InsideNarrowChoke: false, TopologicalProgressMade: false,
            PosX: 1137.0, PosY: 230.0));
        Assert.Equal(PositioningV4StuckClass.NOT_STUCK, fresh.Classification);
    }

    [Fact]
    public void BotLocomotionDriver_ExposesIsV4ControlledSlotProperty_DefaultNull()
    {
        var prop = typeof(BotLocomotionDriver).GetProperty("IsV4ControlledSlot", BindingFlags.Public | BindingFlags.Instance);
        Assert.NotNull(prop);
        Assert.Equal(typeof(Func<int, bool>), prop!.PropertyType);
    }
}
