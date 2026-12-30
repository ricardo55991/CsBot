using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Combat;
using CsBotManager.Domain;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class PostLoopTargetedClosureTests
{
    private sealed class FakeUtilityRuntime : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 10f;
        public int CurrentServerTick { get; set; } = 640;
        public long CurrentRoundId { get; set; } = 1;
        public PawnPhysicalSnapshot Snapshot { get; set; } = new(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        public CsTeam Team { get; set; } = CsTeam.CounterTerrorist;
        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        {
            botName = $"Bot{slot}"; team = Team; isEnemyVisible = false; return true;
        }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        {
            snapshot = Snapshot; return true;
        }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) { lockReason = string.Empty; return false; }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) =>
            new(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = 45; return true; }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private sealed class FakeThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public PawnPhysicalSnapshot Snap { get; set; } = new(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 65681u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = $"Bot{slot}"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = Snap; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = 45; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, IBotControllerApi api) { }
        public int CurrentServerTick => 640;
        public float CurrentServerTime => 10f;
    }

    // Reutiliza DeterministicUtilityThrowTests.FakeBotControllerApi

    // === FRENTE 1 ===
    [Fact]
    public void F1_ValidatePhysicalEligibility_RejectsDuckFlag65683ForStand_Accepts65681()
    {
        var snapDuckFlag = new PawnPhysicalSnapshot(-1340.4f, -964.7f, -168f, 0f, 0f, 0f, 0f, 0f, 65683u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        bool okDuck = SyntheticGrenadeReplayBuilder.ValidatePhysicalEligibilityForReplay(snapDuckFlag, "STAND", out string rejectDuck);
        Assert.False(okDuck);
        Assert.StartsWith("UnexpectedDuckFlag(", rejectDuck);

        var snapStand = snapDuckFlag with { EntityFlags = 65681u };
        bool okStand = SyntheticGrenadeReplayBuilder.ValidatePhysicalEligibilityForReplay(snapStand, "STAND", out string rejectStand);
        Assert.True(okStand, rejectStand);
    }

    [Fact]
    public void F1_ThrowCoordinator_PreservesOnGroundInvariant_AndRecordsInconsistencyReason()
    {
        var runtime = new FakeThrowRuntime
        {
            Snap = new PawnPhysicalSnapshot(-1340.4f, -964.7f, -168f, 0f, 0f, 0f, 0f, 0f, 65681u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f)
        };
        var api = new DeterministicUtilityThrowTests.FakeBotControllerApi();
        api.ActiveWeaponDefBySlot[7] = 45;
        var lifecycle = new UtilityLifecycleTracker();
        var coord = new DeterministicUtilityThrowCoordinator(() => api, lifecycle, runtime);

        bool started = coord.TryStartThrow(7, 45, -17f, -12f, "STAND", "res_f1", null, allowCalibrationOriginOverride: false, overrideOrigin: null, out string fail, callerSource: "UnitTest");
        Assert.True(started, fail);

        // Simula perda de FL_ONGROUND (65683 -> 65682) no encerramento do arremesso
        runtime.Snap = runtime.Snap with { EntityFlags = 65682u };
        bool confirmed = coord.OnGrenadeThrown(7, "smokegrenade", 11.2f);
        Assert.True(confirmed);

        var audit = coord.ExportAuditSnapshot();
        Assert.Equal(1, audit.PhysicalInconsistencyCount);
        var attempt = Assert.Single(audit.RecentAttempts);
        Assert.True(attempt.PreOnGround);
        Assert.False(attempt.PostOnGround);
        Assert.Contains("FLAGS_ONGROUND_CHANGED", attempt.InconsistencyReason);
    }

    [Fact]
    public void F1_ContextualThrow_InsideMirageCrouchVent_RejectedPhysically()
    {
        if (NavMeshGraph.Default == null) return;
        Assert.True(NavMeshGraph.Default.IsPointInCrouchNavArea(-1340.4f, -964.7f, -168f));

        var runtime = new FakeUtilityRuntime
        {
            Snapshot = new PawnPhysicalSnapshot(-1340.4f, -964.7f, -168f, 0f, 0f, 0f, 0f, 0f, 65681u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f)
        };
        var lifecycle = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new FakeThrowRuntime());
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, new UtilityLineupCatalog(), null, runtime);

        bool ok = coord.TryEnqueueContextualThrowTask(7, 45, -950f, -1050f, -140f, "CtAudioContainUtility", out _, out var cat, out string det);
        Assert.False(ok);
        Assert.Equal(UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, cat);
        Assert.Equal("ContextualThrowInCrouchNavArea", det);
    }

    // === FRENTE 2 ===
    [Fact]
    public void F2_NavGraph_WidestEscapeAndStepUpClamp_PreventVentAndWallJumps()
    {
        var g = NavMeshGraph.Default;
        Assert.NotNull(g);
        var ventIds = new HashSet<int> { 1295, 1304, 1326, 1350, 1359 };

        var pStart = g!.ProjectPoint(-1580f, -820f, -168f, 64f);
        var pGoal = g.ProjectPoint(-305f, -1606f, -168f, 64f);
        var (conn, _, path) = g.FindShortestAreaPathPreferringWidePortals(pStart.AreaId, pGoal.AreaId, null, 18.0, 36.0);
        Assert.True(conn);
        Assert.DoesNotContain(path, id => ventIds.Contains(id));

        // Escape aberto próximo aos 3 gargalos reais
        Assert.True(g.TryGetWidestWalkableEscapePoint(-1330f, -975f, -168f, -550f, -2100f, out float ex1, out float ey1, out float ez1));
        Assert.False(g.IsPointInCrouchNavArea(ex1, ey1, ez1));
        Assert.True(g.TryGetWidestWalkableEscapePoint(-959f, -1428f, -168f, -650f, -1100f, out _, out _, out _));
        Assert.True(g.TryGetWidestWalkableEscapePoint(-1623f, -703f, -168f, -1960f, 100f, out _, out _, out _));

        // ComputeCornerAndStepRecovery bloqueia salto em paredes > 38u (ex.: +56u Jungle) e quando agachado
        var wall = NativeCcsBotLocomotionBridge.ComputeCornerAndStepRecovery(1.0f, 2, 1, -168f, -112f, 0f, 2.0f, isDucked: false);
        Assert.False(wall.ApplyStepUpImpulse);
        var ducked = NativeCcsBotLocomotionBridge.ComputeCornerAndStepRecovery(1.0f, 2, 1, -168f, -148f, 0f, 2.0f, isDucked: true);
        Assert.False(ducked.ApplyStepUpImpulse);
        var step = NativeCcsBotLocomotionBridge.ComputeCornerAndStepRecovery(1.0f, 2, 1, -168f, -148f, 0f, 2.0f, isDucked: false);
        Assert.True(step.ApplyStepUpImpulse);
    }

    // === FRENTE 3 ===
    [Fact]
    public void F3_ContextualFlash_AllowsStrictlyBehindAllyBeyond415_StillBlocksForwardAndClose()
    {
        var allyBehindFar = new[]
        {
            new FlashAllyStateSnapshot(2, "Behind", CsTeam.CounterTerrorist, -500f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, false, true)
        };
        bool okBehind = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
            0f, 0f, 0f, 550f, 0f, 0f, 560f, hasNavProvider: true, hasReliableWallOcclusion: false,
            allyBehindFar, throwerSlot: 1, CsTeam.CounterTerrorist, out string rBehind);
        Assert.True(okBehind, rBehind);

        var allyBehindClose = new[]
        {
            new FlashAllyStateSnapshot(2, "BehindClose", CsTeam.CounterTerrorist, -300f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, false, true)
        };
        bool okClose = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
            0f, 0f, 0f, 550f, 0f, 0f, 560f, hasNavProvider: true, hasReliableWallOcclusion: false,
            allyBehindClose, throwerSlot: 1, CsTeam.CounterTerrorist, out string rClose);
        Assert.False(okClose);
        Assert.Equal("FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE", rClose);

        // Mirage target resolver retorna coordenadas corretas para B/A popflash e choke
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("b_site_popflash", "flashbang", out float bx, out float by, out float bz, out _));
        Assert.True(bx < -1500f && by > 100f);
        Assert.True(UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("a_site_popflash", "flashbang", out float ax, out float ay, out _, out _));
        Assert.True(ax < -200f && ay < -1500f);
    }

    // === FRENTE 4 ===
    [Fact]
    public void F4_HeadshotForensics_ComputesSignedPitchVsHeadAndStomachBias()
    {
        // Olho a z=64 mirando para estômago z=38 a 955u => pitch positivo olhando levemente para baixo vs cabeça z=62
        float eyePitchStomach = -MathF.Atan2(38f - 64f, 955f) * 180f / MathF.PI;
        float signedVsHead = ProDuelAndPreAimController.ComputeSignedPitchErrorVsHeadDeg(
            eyePitchStomach, 0f, 0f, 64f, 955f, 0f, 0f, enemyDucked: false);
        Assert.InRange(signedVsHead, 1.2f, 1.7f);

        var ctrl = new ProDuelAndPreAimController();
        for (int i = 0; i < 12; i++)
        {
            ctrl.RecordVisualEncounterTick(1, "Bot1", 2, "weapon_ak47", eyePitchStomach, 0f, 0f, 0f, 64f, 955f, 0f, 48f, 0f, 10f + i * 0.1f, enemyFloorZ: 0f, enemyDucked: false);
            ctrl.RecordDamageHit(1, 2, 30, hitgroup: i == 0 ? 1 : 3, 10.1f + i * 0.1f, weaponName: "ak47", tick: 640 + i, distanceUnits: 955f, targetStance: "Standing", targetDeltaZ: 0f);
        }
        ctrl.RecordDeathOutcome(1, 2, 12f, weaponName: "ak47", isHeadshot: true, tick: 700, distanceUnits: 955f, penetrated: 1);

        string tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_f4_{Guid.NewGuid():N}");
        try
        {
            string outPath = ctrl.ExportAuditJson(tmpDir);
            using var doc = JsonDocument.Parse(File.ReadAllText(outPath));
            var f = doc.RootElement.GetProperty("headshot_and_aim_forensics");
            Assert.Equal(12, f.GetProperty("firearm_hits_total").GetInt64());
            Assert.Equal(1, f.GetProperty("headshot_damage_hits_firearm").GetInt64());
            Assert.Equal(11, f.GetProperty("stomach_damage_hits_firearm").GetInt64());
            Assert.Equal(1, f.GetProperty("wallbang_penetrated_kills").GetInt64());
            Assert.True(f.GetProperty("native_stomach_aim_bias_detected").GetBoolean());
            Assert.True(f.GetProperty("signed_pitch_error_vs_head_deg_mean").GetSingle() > 1.0f);
            Assert.Equal(1, f.GetProperty("by_weapon_class").GetProperty("Rifle").GetProperty("headshot_kills").GetInt64());
            Assert.Equal(12, f.GetProperty("by_distance_bucket").GetProperty("Long_>900u").GetProperty("hits").GetInt64());
        }
        finally
        {
            try { if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true); } catch { }
        }
    }

    [Fact]
    public void F3_Gate2FlashTargetCheck_AcceptsContextualCoordsAndRejectsMissingTarget()
    {
        Assert.True(UtilityLineupTaskCoordinator.HasValidGeometricTargetForFlashGate(
            isLineupTask: false,
            targetSectorId: "",
            intendedTargetX: -1820f,
            intendedTargetY: 620f,
            intendedTargetZ: -150f));
        Assert.True(UtilityLineupTaskCoordinator.HasValidGeometricTargetForFlashGate(
            isLineupTask: true,
            targetSectorId: null,
            intendedTargetX: null,
            intendedTargetY: null,
            intendedTargetZ: null));
        Assert.True(UtilityLineupTaskCoordinator.HasValidGeometricTargetForFlashGate(
            isLineupTask: false,
            targetSectorId: "tapete_b",
            intendedTargetX: null,
            intendedTargetY: null,
            intendedTargetZ: null));
        Assert.False(UtilityLineupTaskCoordinator.HasValidGeometricTargetForFlashGate(
            isLineupTask: false,
            targetSectorId: "",
            intendedTargetX: -1820f,
            intendedTargetY: null,
            intendedTargetZ: -150f));
        Assert.False(UtilityLineupTaskCoordinator.HasValidGeometricTargetForFlashGate(
            isLineupTask: false,
            targetSectorId: "   ",
            intendedTargetX: null,
            intendedTargetY: null,
            intendedTargetZ: null));
    }
}
