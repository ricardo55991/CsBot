namespace CsBotManager.Native;

/// <summary>
/// Armazenamento encapsulado de estado por slot usado por <see cref="NativeCcsBotLocomotionBridge"/> (ARQ-03).
/// Facilita reset determinístico e auditoria sem alterar chaves, valores ou concorrência.
/// </summary>
public sealed class NativeLocomotionSlotStateStore
{
    public Dictionary<int, int> LastComputePathTickBySlot { get; } = new();
    public Dictionary<int, (float X, float Y, float Z)> LastWrittenGoalBySlot { get; } = new();
    public Dictionary<int, (float X, float Y, int Tick)> ProgressAnchorBySlot { get; } = new();
    public Dictionary<int, (float SinceTime, float NudgeUntilTime, int Side, int EscalationStage, float LastStepUpTime)> UtilityCornerStuckBySlot { get; } = new();
    public Dictionary<int, (float AnchorX, float AnchorY, float AnchorTime, float NativeFallbackUntilTime)> UtilityProgressAnchorBySlot { get; } = new();
    public Dictionary<int, (float SinceTime, float NudgeUntilTime, int Side, int EscalationStage, float LastStepUpTime)> TacticalCornerStuckBySlot { get; } = new();
    public Dictionary<int, (float AnchorX, float AnchorY, float AnchorTime, float NativeFallbackUntilTime, float GoalX, float GoalY, int FallbackCount, float BestGoalDist2D)> TacticalProgressAnchorBySlot { get; } = new();
    public Dictionary<int, (int Tick, float BotX, float BotY, float GoalX, float GoalY, float SteerX, float SteerY, float SteerZ, bool HasSteer, bool RequiresNativeSpecial)> LastNavSteerBySlot { get; } = new();
    public Dictionary<int, float> NativeFallbackStallSinceBySlot { get; } = new();
    public Dictionary<int, (float X, float Y, float Time, float RealSpeed2D)> LastDispSampleBySlot { get; } = new();

    public void ClearAll()
    {
        LastComputePathTickBySlot.Clear();
        LastWrittenGoalBySlot.Clear();
        ProgressAnchorBySlot.Clear();
        UtilityCornerStuckBySlot.Clear();
        UtilityProgressAnchorBySlot.Clear();
        TacticalCornerStuckBySlot.Clear();
        TacticalProgressAnchorBySlot.Clear();
        LastNavSteerBySlot.Clear();
        NativeFallbackStallSinceBySlot.Clear();
        LastDispSampleBySlot.Clear();
    }

    public void ClearSlot(int slot)
    {
        LastComputePathTickBySlot.Remove(slot);
        LastWrittenGoalBySlot.Remove(slot);
        ProgressAnchorBySlot.Remove(slot);
        UtilityCornerStuckBySlot.Remove(slot);
        UtilityProgressAnchorBySlot.Remove(slot);
        TacticalCornerStuckBySlot.Remove(slot);
        TacticalProgressAnchorBySlot.Remove(slot);
        LastNavSteerBySlot.Remove(slot);
        NativeFallbackStallSinceBySlot.Remove(slot);
        LastDispSampleBySlot.Remove(slot);
    }
}
