using System.Collections.Concurrent;

namespace CsBotManager.Movement;

public enum JumpNeedKind
{
    None = 0,
    StepUp = 1,       // degrau vertical (20..64u)
    GapTraverse = 2,  // travessia de vão onde destino final pode ter dz <= 0 (ex: Janela -> Meio)
    CrouchJump = 3    // obstáculo catalogado que exige IN_JUMP + IN_DUCK simultâneos
}

public readonly record struct JumpAuthorizationToken(
    string RouteId,
    string EdgeId,
    int AttemptId,
    JumpNeedKind NeedKind,
    float TakeoffX,
    float TakeoffY,
    float TakeoffZ,
    float TakeoffRadius,
    float LandingX,
    float LandingY,
    float LandingZ,
    int ExpiresAtTick,
    bool IsCommittedEscape)
{
    public bool IsPositionInTakeoffZone(float x, float y, float z)
    {
        float dx = x - TakeoffX;
        float dy = y - TakeoffY;
        float dist2D = MathF.Sqrt(dx * dx + dy * dy);
        return dist2D <= TakeoffRadius && MathF.Abs(z - TakeoffZ) <= 72.0f;
    }
}

public readonly record struct JumpDecisionResult(
    bool Allowed,
    ulong EffectiveButtons,
    bool ShouldSuppressNativeJump,
    string Reason);

/// <summary>
/// Política única e unificada de autorização de saltos (Item 08).
/// Substitui regras divergentes entre MicroMoveEngine e MovementArbitrator.
/// Exige JumpAuthorizationToken estruturado, chão físico real (FL_ONGROUND),
/// ausência de combate cosmético, pouso livre e pulso único por tentativa.
/// </summary>
public sealed class UnifiedJumpPolicy
{
    public const ulong InJumpMask = 0x2UL;
    public const ulong InDuckMask = 0x4UL;
    public const int DefaultCooldownTicks = 64; // ~1.0s após pouso a 64Hz

    private readonly ConcurrentDictionary<int, (string RouteEdgeKey, int LastIssuedTick)> _issuedAttemptsBySlot = new();
    private readonly ConcurrentDictionary<int, int> _lastJumpTickBySlot = new();
    private readonly ConcurrentDictionary<int, JumpAuthorizationToken> _activeTokensBySlot = new();

    public void ResetRound()
    {
        _issuedAttemptsBySlot.Clear();
        _lastJumpTickBySlot.Clear();
        _activeTokensBySlot.Clear();
    }

    public void ResetBot(int slot)
    {
        _issuedAttemptsBySlot.TryRemove(slot, out _);
        _lastJumpTickBySlot.TryRemove(slot, out _);
        _activeTokensBySlot.TryRemove(slot, out _);
    }

    public void AuthorizeToken(int slot, JumpAuthorizationToken token)
    {
        _activeTokensBySlot[slot] = token;
    }

    public JumpAuthorizationToken? GetValidToken(int slot, int currentTick)
    {
        if (_activeTokensBySlot.TryGetValue(slot, out var token))
        {
            if (currentTick <= token.ExpiresAtTick)
            {
                return token;
            }
            _activeTokensBySlot.TryRemove(slot, out _);
        }
        return null;
    }

    public JumpDecisionResult Evaluate(
        int slot,
        ulong requestedButtons,
        JumpAuthorizationToken? token,
        float posX, float posY, float posZ,
        bool isOnGround,
        bool isOnLadder,
        bool inCombat,
        bool landingClear,
        int currentTick)
    {
        bool jumpRequested = (requestedButtons & InJumpMask) != 0UL;
        if (!jumpRequested)
        {
            return new JumpDecisionResult(false, requestedButtons, false, "NO_JUMP_REQUESTED");
        }

        if (isOnLadder)
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, true, "BLOCKED_ON_LADDER");
        }

        if (!isOnGround)
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, false, "BLOCKED_AIRBORNE");
        }

        if (token == null || token.Value.NeedKind == JumpNeedKind.None)
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, true, "BLOCKED_NO_AUTH_TOKEN");
        }

        var tk = token.Value;
        if (currentTick > tk.ExpiresAtTick)
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, true, "BLOCKED_TOKEN_EXPIRED");
        }

        if (!tk.IsPositionInTakeoffZone(posX, posY, posZ))
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, true, "BLOCKED_OUTSIDE_TAKEOFF_ZONE");
        }

        if (!landingClear)
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, true, "BLOCKED_LANDING_OCCLUDED");
        }

        if (inCombat && !tk.IsCommittedEscape)
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, true, "BLOCKED_IN_COMBAT");
        }

        bool duckPressed = (requestedButtons & InDuckMask) != 0UL;
        if (duckPressed && tk.NeedKind != JumpNeedKind.CrouchJump)
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, true, "BLOCKED_CROUCH_JUMP_NOT_AUTHORIZED");
        }

        string attemptKey = $"{tk.RouteId}:{tk.EdgeId}:{tk.AttemptId}";
        if (_issuedAttemptsBySlot.TryGetValue(slot, out var prevAttempt) &&
            string.Equals(prevAttempt.RouteEdgeKey, attemptKey, StringComparison.Ordinal))
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, true, "BLOCKED_DUPLICATE_ATTEMPT_PULSE");
        }

        if (_lastJumpTickBySlot.TryGetValue(slot, out int prevTick) &&
            (currentTick - prevTick) < DefaultCooldownTicks)
        {
            return new JumpDecisionResult(false, requestedButtons & ~InJumpMask, true, "BLOCKED_COOLDOWN");
        }

        _issuedAttemptsBySlot[slot] = (attemptKey, currentTick);
        _lastJumpTickBySlot[slot] = currentTick;

        ulong finalButtons = requestedButtons;
        if (tk.NeedKind == JumpNeedKind.CrouchJump)
        {
            finalButtons |= InDuckMask;
        }
        return new JumpDecisionResult(true, finalButtons, false, $"ALLOWED_{tk.NeedKind}_{tk.EdgeId}");
    }
}
