using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class FlashSafetyPolicyTests
{
    private static FlashAllyStateSnapshot MakeAlly(
        int slot, float x, float y, float z, float yaw, float pitch = 0f,
        float vx = 0f, float vy = 0f, CsTeam team = CsTeam.Terrorist, bool reliable = true)
        => new(slot, $"Bot{slot}", team, x, y, z, vx, vy, 0f, yaw, pitch, IsDucked: false, StateReliable: reliable);

    [Fact]
    public void RejectsFlashWithoutGeometricTarget()
    {
        var policy = new FlashSafetyPolicy();
        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.Terrorist,
            hasValidGeometricTarget: false,
            throwOriginX: 0f, throwOriginY: 0f, throwOriginZ: 0f,
            throwPitchDeg: -25f, throwYawDeg: 0f, throwType: "STAND",
            teammates: Array.Empty<FlashAllyStateSnapshot>());

        Assert.False(eval.Approved);
        Assert.Equal("FLASH_MISSING_GEOMETRIC_TARGET", eval.ReasonCode);
    }

    [Fact]
    public void BlocksWhenAllyLooksAtPopWithoutOcclusionProofFailSafe()
    {
        var policy = new FlashSafetyPolicy();
        // Lançador olhando para +X; pop previsto fica à frente em +X (~800u+)
        var pop = policy.PredictFlashPop(0f, 0f, 0f, -20f, 0f, "STAND");
        // Aliado em x=300 olhando para +X (de frente para o pop)
        var ally = MakeAlly(slot: 2, x: 300f, y: 0f, z: 0f, yaw: 0f);

        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.Terrorist,
            hasValidGeometricTarget: true,
            throwOriginX: 0f, throwOriginY: 0f, throwOriginZ: 0f,
            throwPitchDeg: -20f, throwYawDeg: 0f, throwType: "STAND",
            teammates: new[] { ally });

        Assert.False(eval.Approved);
        Assert.Equal("FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE", eval.ReasonCode);
        Assert.Contains(2, eval.PotentiallyExposedAllySlots);
        Assert.False(eval.OcclusionProofAvailable);
        Assert.True(pop.X > 400f);
    }

    [Fact]
    public void ApprovesWhenAllyLooksAwayFromPopOutsideCloseRisk()
    {
        var policy = new FlashSafetyPolicy();
        // Aliado à frente do pop olhando na direção oposta (-X / yaw=180)
        var pop = policy.PredictFlashPop(0f, 0f, 0f, -20f, 0f, "STAND");
        var allyFacingAway = MakeAlly(slot: 2, x: pop.X - 420f, y: pop.Y, z: 0f, yaw: 180f);

        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.Terrorist,
            hasValidGeometricTarget: true,
            throwOriginX: 0f, throwOriginY: 0f, throwOriginZ: 0f,
            throwPitchDeg: -20f, throwYawDeg: 0f, throwType: "STAND",
            teammates: new[] { allyFacingAway });

        Assert.True(eval.Approved);
        Assert.Equal("APPROVED_SAFE", eval.ReasonCode);
        Assert.Empty(eval.PotentiallyExposedAllySlots);
    }

    [Fact]
    public void AllowsAllyOnlyWhenReliableWallOcclusionReturnsTrue()
    {
        int calls = 0;
        var policy = new FlashSafetyPolicy
        {
            // 3 segmentos da trajetória parabólica livres (false); raio aliado->pop bloqueado por parede sólida (true).
            TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => ++calls >= 4
        };
        var ally = MakeAlly(slot: 2, x: 300f, y: 0f, z: 0f, yaw: 0f);

        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.Terrorist,
            hasValidGeometricTarget: true,
            throwOriginX: 0f, throwOriginY: 0f, throwOriginZ: 0f,
            throwPitchDeg: -20f, throwYawDeg: 0f, throwType: "STAND",
            teammates: new[] { ally });

        Assert.True(eval.Approved);
        Assert.True(eval.OcclusionProofAvailable);
    }

    [Fact]
    public void BlocksUnreliableAllyStateFailSafe()
    {
        var policy = new FlashSafetyPolicy();
        var badAlly = MakeAlly(slot: 2, x: 300f, y: 0f, z: 0f, yaw: 180f, reliable: false);

        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.Terrorist,
            hasValidGeometricTarget: true,
            throwOriginX: 0f, throwOriginY: 0f, throwOriginZ: 0f,
            throwPitchDeg: -20f, throwYawDeg: 0f, throwType: "STAND",
            teammates: new[] { badAlly });

        Assert.False(eval.Approved);
        Assert.Equal("FLASH_UNRELIABLE_ALLY_STATE", eval.ReasonCode);
    }

    [Fact]
    public void RecordsPredictionErrorAndPolicyFalseNegative()
    {
        var policy = new FlashSafetyPolicy();
        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.Terrorist,
            hasValidGeometricTarget: true,
            throwOriginX: 0f, throwOriginY: 0f, throwOriginZ: 0f,
            throwPitchDeg: -20f, throwYawDeg: 0f, throwType: "STAND",
            teammates: Array.Empty<FlashAllyStateSnapshot>());

        Assert.True(eval.Approved);
        var rec = policy.CreateAuditRecord(
            "t1", "line_flash", "Test", 1, CsTeam.Terrorist,
            0f, 0f, 0f, 0f, -20f, "STAND", 10.0f, eval);

        policy.RecordObservedDetonation(rec, eval.PredictedPop.X + 100f, eval.PredictedPop.Y, eval.PredictedPop.Z, 11.6f);
        Assert.NotNull(rec.PredictionError3D);
        Assert.InRange(rec.PredictionError3D!.Value, 99f, 101f);
        Assert.Equal(1.6f, rec.ObservedFuseSeconds!.Value, 2);

        policy.RecordObservedAllyBlind(rec, victimSlot: 3, blindDuration: 1.85f);
        Assert.True(rec.PolicyFalseNegative);
        Assert.Contains(3, rec.ActuallyBlindedAllies);
    }

    [Fact]
    public void SupportFlashCoordinatorRejectsMissingTargetOrUnsafeFlash()
    {
        var coord = new SupportFlashCoordinator();
        var tracker = new UtilityLifecycleTracker();
        var cands = new[] { new FlashSupportCandidate(2, "Support", 0f, 0f, 0f, true, 120f) };

        var r1 = coord.TryBeginSupportFlash(tracker, 1, "Entry", cands, CsTeam.CounterTerrorist, ResolvedSite.A, "caverna", 10f, out string rej1);
        Assert.Null(r1);
        Assert.Equal("FLASH_MISSING_GEOMETRIC_TARGET", rej1);

        var r2 = coord.TryBeginSupportFlashWithTarget(
            tracker, 1, "Entry", cands, CsTeam.CounterTerrorist, ResolvedSite.A, "caverna",
            hasValidTarget: true, targetX: 100f, targetY: 200f, targetZ: 0f,
            friendlySafetyVerified: false, safetyReason: "FLASH_ALLY_EXPOSED_PREVENTED", 10f, out string rej2);
        Assert.Null(r2);
        Assert.Equal("FLASH_ALLY_EXPOSED_PREVENTED", rej2);
    }

    [Fact]
    public void BlocksMovingAllyWithin850uFacingAwayWithoutOcclusionProof()
    {
        var policy = new FlashSafetyPolicy();
        var pop = policy.PredictFlashPop(0f, 0f, 0f, -20f, 0f, "STAND");
        // Aliado a 600u de costas mas em movimento (pode girar durante fusível de 1.625s)
        var movingAlly = MakeAlly(slot: 2, x: pop.X - 600f, y: pop.Y, z: 0f, yaw: 180f, vx: 120f, vy: 0f);

        var eval = policy.Evaluate(
            throwerSlot: 1,
            throwerTeam: CsTeam.Terrorist,
            hasValidGeometricTarget: true,
            throwOriginX: 0f, throwOriginY: 0f, throwOriginZ: 0f,
            throwPitchDeg: -20f, throwYawDeg: 0f, throwType: "STAND",
            teammates: new[] { movingAlly });

        Assert.False(eval.Approved);
        Assert.Equal("FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE", eval.ReasonCode);
        Assert.Contains(2, eval.PotentiallyExposedAllySlots);
    }
}
