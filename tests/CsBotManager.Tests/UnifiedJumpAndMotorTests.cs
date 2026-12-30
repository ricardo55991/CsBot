using CounterStrikeSharp.API.Core;
using CsBotManager.Movement;
using Xunit;

namespace CsBotManager.Tests;

public class UnifiedJumpAndMotorTests
{
    [Fact]
    public void UnifiedJumpPolicy_AllowsGapTraverseEvenWhenDestinationIsLower_AndBlocksFlatOrWindowShopping()
    {
        var policy = new UnifiedJumpPolicy();
        policy.ResetRound();

        // 1. Sem token em chão plano ("WindowShopping" não basta!) -> bloqueado e suprime salto nativo
        var noToken = policy.Evaluate(
            slot: 3, requestedButtons: UnifiedJumpPolicy.InJumpMask, token: null,
            posX: 100f, posY: 200f, posZ: 0f,
            isOnGround: true, isOnLadder: false, inCombat: false, landingClear: true, currentTick: 500);
        Assert.False(noToken.Allowed);
        Assert.True(noToken.ShouldSuppressNativeJump);
        Assert.Equal(0UL, noToken.EffectiveButtons);

        // 2. Janela -> Meio (GapTraverse com destino mais baixo, Z_land = -168 < Z_takeoff = -40) -> permitido 1 pulso!
        var gapToken = new JumpAuthorizationToken(
            RouteId: "mid_window_jump",
            EdgeId: "window_to_mid",
            AttemptId: 1,
            NeedKind: JumpNeedKind.GapTraverse,
            TakeoffX: -1200f, TakeoffY: -500f, TakeoffZ: -40f, TakeoffRadius: 65f,
            LandingX: -950f, LandingY: -500f, LandingZ: -168f,
            ExpiresAtTick: 650,
            IsCommittedEscape: false);

        var gapOk = policy.Evaluate(
            slot: 3, requestedButtons: UnifiedJumpPolicy.InJumpMask, token: gapToken,
            posX: -1190f, posY: -505f, posZ: -40f,
            isOnGround: true, isOnLadder: false, inCombat: false, landingClear: true, currentTick: 520);
        Assert.True(gapOk.Allowed);
        Assert.Equal(UnifiedJumpPolicy.InJumpMask, gapOk.EffectiveButtons);

        // 3. Mesmo AttemptId no tick seguinte -> bloqueado (pulso único)
        var gapDup = policy.Evaluate(
            slot: 3, requestedButtons: UnifiedJumpPolicy.InJumpMask, token: gapToken,
            posX: -1188f, posY: -505f, posZ: -38f,
            isOnGround: true, isOnLadder: false, inCombat: false, landingClear: true, currentTick: 521);
        Assert.False(gapDup.Allowed);
    }

    [Fact]
    public void UnifiedJumpPolicy_EnforcesCombatLadderGroundAndCrouchJumpContracts()
    {
        var policy = new UnifiedJumpPolicy();
        policy.ResetRound();

        var stepToken = new JumpAuthorizationToken(
            RouteId: "a_tetris", EdgeId: "tetris_step", AttemptId: 1, NeedKind: JumpNeedKind.StepUp,
            TakeoffX: 0f, TakeoffY: 0f, TakeoffZ: 0f, TakeoffRadius: 80f,
            LandingX: 40f, LandingY: 0f, LandingZ: 36f, ExpiresAtTick: 900, IsCommittedEscape: false);

        // Em escada -> bloqueia
        Assert.False(policy.Evaluate(4, UnifiedJumpPolicy.InJumpMask, stepToken, 0f, 0f, 0f, true, true, false, true, 600).Allowed);
        // No ar -> bloqueia
        Assert.False(policy.Evaluate(4, UnifiedJumpPolicy.InJumpMask, stepToken, 0f, 0f, 0f, false, false, false, true, 600).Allowed);
        // Em combate -> bloqueia salto não-escape
        Assert.False(policy.Evaluate(4, UnifiedJumpPolicy.InJumpMask, stepToken, 0f, 0f, 0f, true, false, true, true, 600).Allowed);
        // Duck+Jump sem CrouchJump autorizado -> bloqueia
        Assert.False(policy.Evaluate(4, UnifiedJumpPolicy.InJumpMask | UnifiedJumpPolicy.InDuckMask, stepToken, 0f, 0f, 0f, true, false, false, true, 600).Allowed);
        // Pouso bloqueado -> bloqueia
        Assert.False(policy.Evaluate(4, UnifiedJumpPolicy.InJumpMask, stepToken, 0f, 0f, 0f, true, false, false, false, 600).Allowed);

        // Token CrouchJump explícito -> adiciona IN_DUCK + IN_JUMP
        var crouchToken = stepToken with { NeedKind = JumpNeedKind.CrouchJump, EdgeId = "vent_crouch", AttemptId = 2 };
        var res = policy.Evaluate(4, UnifiedJumpPolicy.InJumpMask | UnifiedJumpPolicy.InDuckMask, crouchToken, 0f, 0f, 0f, true, false, false, true, 700);
        Assert.True(res.Allowed);
        Assert.Equal(UnifiedJumpPolicy.InJumpMask | UnifiedJumpPolicy.InDuckMask, res.EffectiveButtons);
    }

    [Fact]
    public void ComputeBodyRelativeMoves_PreservesAimYawIndependence()
    {
        // Bot andando para o Norte (+Y, yaw=90°) mas olhando para Leste (+X, yaw=0°) -> precisa apertar leftMove (+speed), forwardMove=0
        NativeCcsBotLocomotionBridge.ComputeBodyRelativeMoves(
            desiredWorldX: 0f, desiredWorldY: 500f,
            curX: 0f, curY: 0f,
            eyeYawDeg: 0f, speedTarget: 205f,
            out float fwd, out float left);

        Assert.InRange(fwd, -1f, 1f);
        Assert.InRange(left, 204f, 206f);

        // Bot andando e olhando para a mesma direção (yaw=0°, alvo em +X) -> forwardMove=+205, leftMove=0
        NativeCcsBotLocomotionBridge.ComputeBodyRelativeMoves(
            desiredWorldX: 500f, desiredWorldY: 0f,
            curX: 0f, curY: 0f,
            eyeYawDeg: 0f, speedTarget: 205f,
            out float fwd2, out float left2);

        Assert.InRange(fwd2, 204f, 206f);
        Assert.InRange(left2, -1f, 1f);
    }

    [Fact]
    public void EvaluatePhysicalSafetyGuards_BlocksAirborneLadderCombatAndObjective()
    {
        Assert.True(NativeCcsBotLocomotionBridge.EvaluatePhysicalSafetyGuards(1u, MoveType_t.MOVETYPE_WALK, false, false));
        Assert.False(NativeCcsBotLocomotionBridge.EvaluatePhysicalSafetyGuards(0u, MoveType_t.MOVETYPE_WALK, false, false));
        Assert.False(NativeCcsBotLocomotionBridge.EvaluatePhysicalSafetyGuards(1u, MoveType_t.MOVETYPE_LADDER, false, false));
        Assert.False(NativeCcsBotLocomotionBridge.EvaluatePhysicalSafetyGuards(1u, MoveType_t.MOVETYPE_WALK, true, false));
        Assert.False(NativeCcsBotLocomotionBridge.EvaluatePhysicalSafetyGuards(1u, MoveType_t.MOVETYPE_WALK, false, true));
    }
}
