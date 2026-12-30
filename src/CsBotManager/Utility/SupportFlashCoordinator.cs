using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;

namespace CsBotManager.Utility;

public sealed record FlashSupportCandidate(
    int Slot,
    string Name,
    float X,
    float Y,
    float Z,
    bool HasFlashbang,
    float DistanceToTarget);

public sealed record PendingSupportFlashRequest(
    string ReservationId,
    int RequesterSlot,
    string RequesterName,
    int ThrowerSlot,
    string ThrowerName,
    CsTeam Team,
    ResolvedSite TargetSite,
    string SectorName,
    float TargetX,
    float TargetY,
    float TargetZ,
    bool FriendlySafetyVerified,
    string SafetyReason,
    float RequestedAt,
    bool ReleasedConfirmed,
    bool DetonatedConfirmed);

/// <summary>
/// Coordenador dedicado de Pop-Flash de suporte para humano/equipe (Item 18 + Frente 2).
/// 1) Exige posse real de flashbang no inventário;
/// 2) Exige alvo geométrico explícito (sem fallback aimX==null);
/// 3) Exige aprovação preventiva na FlashSafetyPolicy;
/// 4) Reserva via UtilityLifecycleTracker para impedir duplicação;
/// 5) Só exibe "FLASH NO AR!" quando EventGrenadeThrown confirmar saída real;
/// 6) Todas as mensagens táticas ficam restritas à equipe (nunca PrintToChatAll).
/// </summary>
public sealed class SupportFlashCoordinator
{
    private readonly object _gate = new();
    private readonly Dictionary<int, PendingSupportFlashRequest> _pendingByThrower = new();
    private float _lastTeamFlashCooldownAt = -999f;

    public void ResetForRound()
    {
        lock (_gate)
        {
            _pendingByThrower.Clear();
            _lastTeamFlashCooldownAt = -999f;
        }
    }

    public static FlashSupportCandidate? SelectEligibleThrower(
        IReadOnlyList<FlashSupportCandidate> candidates)
    {
        return candidates
            .Where(c => c.HasFlashbang && c.Slot >= 0)
            .OrderBy(c => c.DistanceToTarget)
            .FirstOrDefault();
    }

    public PendingSupportFlashRequest? TryBeginSupportFlash(
        UtilityLifecycleTracker tracker,
        int requesterSlot,
        string requesterName,
        IReadOnlyList<FlashSupportCandidate> candidates,
        CsTeam team,
        ResolvedSite site,
        string sectorName,
        float now,
        out string rejectReason)
    {
        // Compatibilidade: chamadas sem alvo geométrico explícito são recusadas (Frente 2).
        return TryBeginSupportFlashWithTarget(
            tracker,
            requesterSlot,
            requesterName,
            candidates,
            team,
            site,
            sectorName,
            hasValidTarget: false,
            targetX: 0f,
            targetY: 0f,
            targetZ: 0f,
            friendlySafetyVerified: false,
            safetyReason: "FLASH_MISSING_GEOMETRIC_TARGET",
            now,
            out rejectReason);
    }

    public PendingSupportFlashRequest? TryBeginSupportFlashWithTarget(
        UtilityLifecycleTracker tracker,
        int requesterSlot,
        string requesterName,
        IReadOnlyList<FlashSupportCandidate> candidates,
        CsTeam team,
        ResolvedSite site,
        string sectorName,
        bool hasValidTarget,
        float targetX,
        float targetY,
        float targetZ,
        bool friendlySafetyVerified,
        string safetyReason,
        float now,
        out string rejectReason)
    {
        lock (_gate)
        {
            if (!hasValidTarget)
            {
                rejectReason = "FLASH_MISSING_GEOMETRIC_TARGET";
                return null;
            }

            if (!friendlySafetyVerified)
            {
                rejectReason = string.IsNullOrEmpty(safetyReason) ? "FLASH_ALLY_EXPOSED_PREVENTED" : safetyReason;
                return null;
            }

            if (now - _lastTeamFlashCooldownAt < 4.5f)
            {
                rejectReason = "SupportFlashCooldown";
                return null;
            }

            var thrower = SelectEligibleThrower(candidates);
            if (thrower == null)
            {
                rejectReason = "NoTeammateOwnsFlashbang";
                return null;
            }

            var res = tracker.TryClaimReservation(thrower.Slot, team, "flashbang", sectorName, now, ttlSeconds: 3.5f);
            if (res == null)
            {
                rejectReason = "FlashReservationAlreadyActive";
                return null;
            }

            var req = new PendingSupportFlashRequest(
                res.ReservationId,
                requesterSlot,
                requesterName,
                thrower.Slot,
                thrower.Name,
                team,
                site,
                sectorName,
                targetX,
                targetY,
                targetZ,
                friendlySafetyVerified,
                safetyReason,
                now,
                ReleasedConfirmed: false,
                DetonatedConfirmed: false);

            _pendingByThrower[thrower.Slot] = req;
            _lastTeamFlashCooldownAt = now;
            rejectReason = string.Empty;
            return req;
        }
    }

    public PendingSupportFlashRequest? OnFlashReleased(int throwerSlot, float now)
    {
        lock (_gate)
        {
            if (!_pendingByThrower.TryGetValue(throwerSlot, out var cur)) return null;
            if ((now - cur.RequestedAt) > 6.0f)
            {
                _pendingByThrower.Remove(throwerSlot);
                return null;
            }
            var updated = cur with { ReleasedConfirmed = true };
            _pendingByThrower[throwerSlot] = updated;
            return updated;
        }
    }

    public PendingSupportFlashRequest? OnFlashDetonated(int? throwerSlot, float now)
    {
        lock (_gate)
        {
            if (!throwerSlot.HasValue) return null;
            if (!_pendingByThrower.TryGetValue(throwerSlot.Value, out var cur)) return null;
            _pendingByThrower.Remove(throwerSlot.Value);
            if ((now - cur.RequestedAt) > 7.5f) return null;
            return cur with { DetonatedConfirmed = true };
        }
    }

    public void CancelForThrower(int throwerSlot)
    {
        lock (_gate)
        {
            _pendingByThrower.Remove(throwerSlot);
        }
    }
}
