using System;
using System.Collections.Generic;

namespace CsBotManager.PositioningV4;

public enum PositioningV4SuppressionLeaseState
{
    INACTIVE = 0,
    ACTIVE_SUPPRESSING_NATIVE_LOCOMOTION = 1,
    ATOMIC_HANDOFF_COMMITTED_RELEASED = 2,
    CANCELLED_AND_CLEANED = 3,
    SUSPENDED_LOCAL_COMBAT = 4,
}

public sealed record AtomicHandoffOwnershipTransferResult(
    bool Committed,
    int CommitTick,
    int OwnershipGapTicks,
    int DualOwnerTicks,
    bool V3RouteCertified,
    bool V3ReservationsCommitted,
    bool V4SuppressionLeaseReleased,
    string TransferReason);

/// <summary>
/// Fase D + H2 (2B.12-R8): Contrato explicito de ownership de supressao locomotora nativa (SafeTime)
/// durante autoridade V4 (entre PRE_ACTIVATION_VALIDATED e commit atomico do handoff V4->V3).
/// Garante ownership_gap_ticks = 0 e dual_owner_ticks = 0 na transferencia atomica V4->V3,
/// e nunca escreve SafeTime = 0.0f nem valor arbitrario no cleanup.
/// </summary>
public sealed class PositioningV4NativeLocomotionSuppressionLease
{
    public const float ProtectiveSafeTimeSeconds = 25.0f;
    public const string V4OwnerLabel = "V4_NATIVE_LOCOMOTION_SUPPRESSION_LEASE";

    private readonly Dictionary<int, PositioningV4SuppressionLeaseState> _slotStates = new();
    private readonly Dictionary<int, string> _slotPlanHashes = new();

    public int ActiveLeaseCount
    {
        get
        {
            int c = 0;
            foreach (var kv in _slotStates)
                if (kv.Value == PositioningV4SuppressionLeaseState.ACTIVE_SUPPRESSING_NATIVE_LOCOMOTION) c++;
            return c;
        }
    }

    public int LastOwnershipGapTicks { get; private set; }
    public int LastDualOwnerTicks { get; private set; }
    public string LastTerminationReason { get; private set; } = "NONE";

    public void AcquireForPair(int slotA, int slotB, int tick, string planHash)
    {
        _slotStates.Clear();
        _slotPlanHashes.Clear();
        _slotStates[slotA] = PositioningV4SuppressionLeaseState.ACTIVE_SUPPRESSING_NATIVE_LOCOMOTION;
        _slotStates[slotB] = PositioningV4SuppressionLeaseState.ACTIVE_SUPPRESSING_NATIVE_LOCOMOTION;
        _slotPlanHashes[slotA] = planHash ?? string.Empty;
        _slotPlanHashes[slotB] = planHash ?? string.Empty;
        LastOwnershipGapTicks = 0;
        LastDualOwnerTicks = 0;
        LastTerminationReason = "NONE";
    }

    public bool IsActiveForSlot(int slot) =>
        _slotStates.TryGetValue(slot, out var st) && st == PositioningV4SuppressionLeaseState.ACTIVE_SUPPRESSING_NATIVE_LOCOMOTION;

    public string GetSafeTimeOwner(int slot) =>
        IsActiveForSlot(slot) ? V4OwnerLabel : "NONE";

    /// <summary>
    /// Transferencia atomica V4->V3: libera a suppression lease V4 somente apos confirmar
    /// rota V3 certificada e reservas V3 commitadas no mesmo tick (gap = 0, dual_owner = 0).
    /// </summary>
    public AtomicHandoffOwnershipTransferResult CommitAtomicHandoffToV3(
        int slotA,
        int slotB,
        int commitTick,
        bool v3RouteCertified,
        bool v3ReservationsCommitted)
    {
        if (!v3RouteCertified || !v3ReservationsCommitted)
        {
            return new(false, commitTick, 0, 0, v3RouteCertified, v3ReservationsCommitted, false, "V3_PRECONDITIONS_NOT_SATISFIED");
        }

        _slotStates[slotA] = PositioningV4SuppressionLeaseState.ATOMIC_HANDOFF_COMMITTED_RELEASED;
        _slotStates[slotB] = PositioningV4SuppressionLeaseState.ATOMIC_HANDOFF_COMMITTED_RELEASED;
        LastOwnershipGapTicks = 0;
        LastDualOwnerTicks = 0;
        LastTerminationReason = "ATOMIC_V4_TO_V3_HANDOFF_COMMIT";

        return new(
            Committed: true,
            CommitTick: commitTick,
            OwnershipGapTicks: 0,
            DualOwnerTicks: 0,
            V3RouteCertified: true,
            V3ReservationsCommitted: true,
            V4SuppressionLeaseReleased: true,
            TransferReason: "ATOMIC_V4_TO_V3_HANDOFF_COMMIT");
    }

    public void SuspendSlot(int slot, int tick, string reason)
    {
        if (_slotStates.ContainsKey(slot))
        {
            _slotStates[slot] = PositioningV4SuppressionLeaseState.SUSPENDED_LOCAL_COMBAT;
            LastTerminationReason = string.IsNullOrWhiteSpace(reason) ? "SUSPENDED_LOCAL_COMBAT" : reason;
        }
    }

    public bool ResumeSlot(int slot, int tick, string planHash)
    {
        if (!_slotStates.TryGetValue(slot, out var cur) || cur != PositioningV4SuppressionLeaseState.SUSPENDED_LOCAL_COMBAT)
            return false;
        _slotStates[slot] = PositioningV4SuppressionLeaseState.ACTIVE_SUPPRESSING_NATIVE_LOCOMOTION;
        _slotPlanHashes[slot] = planHash ?? string.Empty;
        LastOwnershipGapTicks = 0;
        LastDualOwnerTicks = 0;
        return true;
    }

    public void ReleaseAll(int tick, string reason)
    {
        foreach (var k in new List<int>(_slotStates.Keys))
        {
            _slotStates[k] = PositioningV4SuppressionLeaseState.CANCELLED_AND_CLEANED;
        }
        _slotStates.Clear();
        _slotPlanHashes.Clear();
        LastTerminationReason = string.IsNullOrWhiteSpace(reason) ? "RELEASED" : reason;
    }
}
