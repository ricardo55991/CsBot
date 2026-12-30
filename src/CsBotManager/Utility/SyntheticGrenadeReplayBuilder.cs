using BotControllerApi;

namespace CsBotManager.Utility;

/// <summary>
/// Snapshot físico legítimo capturado do pawn vivo antes de iniciar um replay determinístico de utilitária.
/// Nunca deve ter FL_ONGROUND, MoveType ou DuckAmount sintetizados artificialmente.
/// </summary>
public readonly record struct PawnPhysicalSnapshot(
    float OriginX,
    float OriginY,
    float OriginZ,
    float VelX,
    float VelY,
    float VelZ,
    float Pitch,
    float Yaw,
    uint EntityFlags,
    byte MoveType,
    byte ActualMoveType,
    float DuckAmount,
    float DuckSpeed,
    byte Ducked,
    byte Ducking,
    byte DesiresDuck,
    float LadderNormalX,
    float LadderNormalY,
    float LadderNormalZ);

public sealed record SyntheticGrenadeReplayData(
    ReplayTick[] Ticks,
    SubtickMove[] Subticks,
    ReplayCommandFrame[] Commands,
    int DeployTicks,
    int HoldTicks,
    int FollowThroughTicks);

/// <summary>
/// Construtor puro a 64Hz de sequências determinísticas (ReplayTick + SubtickMove + ReplayCommandFrame)
/// para execução via API existente do BotController v0.7.1 @ 0ae8f18.
/// </summary>
public static class SyntheticGrenadeReplayBuilder
{
    public const int TickRateHz = 64;
    public const ulong ButtonAttack = 1UL << 0;
    public const ulong ButtonJump = 1UL << 1;
    public const ulong ButtonDuck = 1UL << 2;

    public const uint FlOnGround = 1u << 0;
    public const uint FlDucking = 1u << 1;
    public const byte MoveTypeWalk = 2;

    // Constantes espelhadas de cs2bc::motion_recorder (MotionRecorder.h)
    public const uint CommandFieldForwardMove = 1u << 0;
    public const uint CommandFieldLeftMove = 1u << 1;
    public const uint CommandFieldUpMove = 1u << 2;
    public const uint CommandFieldViewAngles = 1u << 3;
    public const uint CommandFieldButtons = 1u << 4;

    public const float MaxLiveMatchHorizontalSpeedUnits = 15.0f;
    public const float MaxLiveMatchVerticalSpeedUnits = 5.0f;

    public static float NormalizeYawDegrees(float yaw)
    {
        float y = (yaw + 180.0f) % 360.0f;
        if (y < 0.0f) y += 360.0f;
        return y - 180.0f;
    }

    public static float ClampPitchDegrees(float pitch)
    {
        if (!float.IsFinite(pitch)) return 0.0f;
        return Math.Clamp(pitch, -89.0f, 89.0f);
    }

    /// <summary>
    /// Valida estritamente se o estado físico real do pawn é elegível para iniciar o replay em partida ao vivo.
    /// Rejeita ar, movimento ativo, escada ou estado não-caminhável sem fabricar flags.
    /// </summary>
    public static bool ValidatePhysicalEligibilityForReplay(
        in PawnPhysicalSnapshot snap,
        string throwType,
        out string rejectReason)
    {
        if (!float.IsFinite(snap.OriginX) || !float.IsFinite(snap.OriginY) || !float.IsFinite(snap.OriginZ) ||
            !float.IsFinite(snap.VelX) || !float.IsFinite(snap.VelY) || !float.IsFinite(snap.VelZ))
        {
            rejectReason = "NonFinitePhysicalState";
            return false;
        }

        if ((snap.EntityFlags & FlOnGround) == 0u)
        {
            rejectReason = "NotOnGround";
            return false;
        }

        if (snap.MoveType != MoveTypeWalk || snap.ActualMoveType != MoveTypeWalk)
        {
            rejectReason = $"UnsupportedMoveType({snap.MoveType}/{snap.ActualMoveType})";
            return false;
        }

        float speed2D = MathF.Sqrt(snap.VelX * snap.VelX + snap.VelY * snap.VelY);
        if (speed2D > MaxLiveMatchHorizontalSpeedUnits || MathF.Abs(snap.VelZ) > MaxLiveMatchVerticalSpeedUnits)
        {
            rejectReason = $"PawnMoving(speed2d={speed2D:F1},vz={snap.VelZ:F1})";
            return false;
        }

        bool wantCrouch = string.Equals(throwType, "CROUCH", StringComparison.OrdinalIgnoreCase);
        if (!wantCrouch && (snap.EntityFlags & FlDucking) != 0u)
        {
            rejectReason = $"UnexpectedDuckFlag(flags={snap.EntityFlags})";
            return false;
        }
        if (!wantCrouch && (snap.Ducked != 0 || snap.Ducking != 0 || snap.DuckAmount > 0.05f))
        {
            rejectReason = $"UnexpectedDuckState(duckAmount={snap.DuckAmount:F2})";
            return false;
        }

        if (string.Equals(throwType, "JUMPTHROW", StringComparison.OrdinalIgnoreCase))
        {
            // OnReplayCommit no v0.7.1 sobrescreve Origin/Vel/Flags no fim do tick;
            // jumpthrow estatico nao preserva parabola fisica real com Pre==Post estacionario.
            rejectReason = "UnsupportedStaticReplayJumpthrow";
            return false;
        }

        rejectReason = string.Empty;
        return true;
    }

    public static int ResolveDeployTicks(int weaponDefIndex, bool alreadyEquippedAndReady)
    {
        if (alreadyEquippedAndReady) return 8;
        return weaponDefIndex switch
        {
            45 => 74,        // smoke (~1.15s)
            46 or 48 => 72,  // molotov / incgrenade (~1.12s)
            _ => 54          // flashbang (43) / hegrenade (44) / decoy (47) (~0.84s)
        };
    }

    public static SyntheticGrenadeReplayData Build(
        in PawnPhysicalSnapshot baseSnapshot,
        int weaponDefIndex,
        float throwPitch,
        float throwYaw,
        string throwType = "STAND",
        bool alreadyEquippedAndReady = false,
        int holdTicks = 24,
        int followThroughTicks = 22)
    {
        int deployTicks = Math.Max(4, ResolveDeployTicks(weaponDefIndex, alreadyEquippedAndReady));
        holdTicks = Math.Clamp(holdTicks, 12, 40);
        followThroughTicks = Math.Clamp(followThroughTicks, 10, 40);

        int releaseTick = deployTicks + holdTicks;
        int totalTicks = releaseTick + 1 + followThroughTicks;

        float safePitch = ClampPitchDegrees(throwPitch);
        float safeYaw = NormalizeYawDegrees(throwYaw);
        bool wantCrouch = string.Equals(throwType, "CROUCH", StringComparison.OrdinalIgnoreCase);

        var ticks = new ReplayTick[totalTicks];
        var commands = new ReplayCommandFrame[totalTicks];
        var subticks = new List<SubtickMove>(8);

        ulong prevHeld = 0UL;
        for (int i = 0; i < totalTicks; i++)
        {
            ulong held = 0UL;
            if (wantCrouch)
            {
                held |= ButtonDuck;
            }
            if (i >= deployTicks && i < releaseTick)
            {
                held |= ButtonAttack;
            }

            ulong pressedEdge = held & ~prevHeld;
            ulong releasedEdge = prevHeld & ~held;
            uint tickSubCount = 0u;

            if ((pressedEdge & ButtonAttack) != 0UL)
            {
                subticks.Add(new SubtickMove
                {
                    When = 0.0f,
                    Button = (uint)ButtonAttack,
                    Pressed = 1.0f,
                    AnalogForward = 0.0f,
                    AnalogLeft = 0.0f,
                    PitchDelta = 0.0f,
                    YawDelta = 0.0f
                });
                tickSubCount++;
            }

            if ((releasedEdge & ButtonAttack) != 0UL)
            {
                subticks.Add(new SubtickMove
                {
                    When = 0.0f,
                    Button = (uint)ButtonAttack,
                    Pressed = 0.0f,
                    AnalogForward = 0.0f,
                    AnalogLeft = 0.0f,
                    PitchDelta = 0.0f,
                    YawDelta = 0.0f
                });
                tickSubCount++;
            }

            if ((pressedEdge & ButtonDuck) != 0UL)
            {
                subticks.Add(new SubtickMove
                {
                    When = 0.0f,
                    Button = (uint)ButtonDuck,
                    Pressed = 1.0f,
                    AnalogForward = 0.0f,
                    AnalogLeft = 0.0f,
                    PitchDelta = 0.0f,
                    YawDelta = 0.0f
                });
                tickSubCount++;
            }

            var snapPre = new MovementSnapshot
            {
                OriginX = baseSnapshot.OriginX,
                OriginY = baseSnapshot.OriginY,
                OriginZ = baseSnapshot.OriginZ,
                VelX = 0.0f,
                VelY = 0.0f,
                VelZ = 0.0f,
                Pitch = safePitch,
                Yaw = safeYaw,
                Roll = 0.0f,
                EntityFlags = baseSnapshot.EntityFlags,
                MoveType = baseSnapshot.MoveType,
                ActualMoveType = baseSnapshot.ActualMoveType,
                Buttons = held,
                Buttons1 = pressedEdge,
                Buttons2 = releasedEdge,
                DuckAmount = baseSnapshot.DuckAmount,
                DuckSpeed = baseSnapshot.DuckSpeed,
                LadderNormalX = baseSnapshot.LadderNormalX,
                LadderNormalY = baseSnapshot.LadderNormalY,
                LadderNormalZ = baseSnapshot.LadderNormalZ,
                Ducked = baseSnapshot.Ducked,
                Ducking = baseSnapshot.Ducking,
                DesiresDuck = wantCrouch ? (byte)1 : baseSnapshot.DesiresDuck
            };

            ticks[i] = new ReplayTick
            {
                Pre = snapPre,
                Post = snapPre,
                WeaponDefIndex = weaponDefIndex,
                NumSubtick = tickSubCount,
                EventWeaponDefIndex = -1
            };

            // Deixa kCommandFieldWeaponSelect limpo no tick 0 para acionar ReplayWeaponSelectForDef
            // (MotionRecorder.cpp:860) que chama SelectWeaponRaw + preenche cmd.weaponselect.
            commands[i] = new ReplayCommandFrame
            {
                ForwardMove = 0.0f,
                LeftMove = 0.0f,
                UpMove = 0.0f,
                Pitch = safePitch,
                Yaw = safeYaw,
                Roll = 0.0f,
                Buttons = held,
                Buttons1 = pressedEdge,
                Buttons2 = releasedEdge,
                MouseDx = 0,
                MouseDy = 0,
                WeaponSelect = 0,
                Fields = CommandFieldForwardMove | CommandFieldLeftMove | CommandFieldViewAngles | CommandFieldButtons,
                LeftHandDesired = 0
            };

            prevHeld = held;
        }

        return new SyntheticGrenadeReplayData(
            Ticks: ticks,
            Subticks: subticks.ToArray(),
            Commands: commands,
            DeployTicks: deployTicks,
            HoldTicks: holdTicks,
            FollowThroughTicks: followThroughTicks);
    }
}
