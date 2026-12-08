using System;
using System.Collections.Generic;
using CsBotManager.PositioningV4.GlobalRound;

namespace CsBotManager.PositioningV4.Utility;

/// <summary>
/// Coordenador de utilitarias por contrato (ownership, friendly safety, fallback e denominador integral).
/// </summary>
public sealed class PositioningV4UtilityCoordinator
{
    private readonly Dictionary<string, UtilityContract> _contracts = new(StringComparer.Ordinal);
    public int UtilityThrowsAttempted { get; private set; }
    public int UtilityDetonatedCount { get; private set; }
    public int UtilityFailureCount { get; private set; }
    public int UtilityFallbackCount { get; private set; }
    public IReadOnlyCollection<UtilityContract> Contracts => _contracts.Values;

    public bool TryReserveUtility(UtilityContract contract, PlayerEconomyState ownerInventory, out string reason)
    {
        if (contract == null || ownerInventory.Slot != contract.OwnerSlot || ownerInventory.Team != contract.Team)
        {
            reason = "UTILITY_OWNER_MISMATCH";
            return false;
        }
        bool hasItem = contract.Type switch
        {
            UtilityType.SMOKE => ownerInventory.SmokeCount > 0,
            UtilityType.FLASH => ownerInventory.FlashCount > 0,
            UtilityType.HE => ownerInventory.HeCount > 0,
            UtilityType.MOLOTOV_INCENDIARY => ownerInventory.MolotovCount > 0,
            _ => false,
        };
        if (!hasItem)
        {
            UtilityFallbackCount++;
            _contracts[contract.UtilityId] = contract with { State = UtilityExecutionState.FALLBACK_APPLIED };
            reason = "UTILITY_UNAVAILABLE_FALLBACK_APPLIED";
            return false;
        }
        if (!contract.FriendlySafetyVerified)
        {
            reason = "UTILITY_FRIENDLY_SAFETY_NOT_VERIFIED";
            return false;
        }
        _contracts[contract.UtilityId] = contract with { State = UtilityExecutionState.RESERVED };
        reason = "UTILITY_RESERVED";
        return true;
    }

    public bool RecordThrowOutcome(string utilityId, bool detonatedValidly, bool friendlySafe, out string reason)
    {
        if (!_contracts.TryGetValue(utilityId, out var c))
        {
            reason = "UNKNOWN_UTILITY_ID";
            return false;
        }
        UtilityThrowsAttempted++;
        if (detonatedValidly && friendlySafe)
        {
            UtilityDetonatedCount++;
            _contracts[utilityId] = c with { State = UtilityExecutionState.DETONATED };
            reason = "UTILITY_DETONATED_OK";
            return true;
        }
        UtilityFailureCount++;
        _contracts[utilityId] = c with { State = UtilityExecutionState.FAILED };
        reason = friendlySafe ? "UTILITY_DETONATION_FAILED" : "UTILITY_FRIENDLY_SAFETY_VIOLATION";
        return false;
    }

    public void Reset()
    {
        _contracts.Clear();
    }
}
