using BotControllerApi;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class CompetitiveContextualClosureTests
{
    private static UtilityLineupTaskCoordinator CreateCoordinator(out FakeTaskRuntime rt)
    {
        rt = new FakeTaskRuntime();
        var lifecycle = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new FakeThrowRuntime { Snap = rt.Snapshot });
        return new UtilityLineupTaskCoordinator(throwCoord, lifecycle, new UtilityLineupCatalog(), null, rt);
    }

    private sealed class FakeTaskRuntime : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 20f;
        public int CurrentServerTick { get; set; } = 1280;
        public long CurrentRoundId { get; set; } = 3;
        public CsTeam Team { get; set; } = CsTeam.CounterTerrorist;
        public bool EnemyVisible { get; set; }
        public bool Locked { get; set; }
        public string LockReason { get; set; } = string.Empty;
        public PawnPhysicalSnapshot Snapshot { get; set; } = new(
            -1888f, 250f, -160f, 0f, 0f, 0f, 0f, 80f, 65681u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        { botName = $"Bot{slot}"; team = Team; isEnemyVisible = EnemyVisible; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = Snapshot; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) =>
            IsSlotObjectiveOrLeaseLocked(slot, out lockReason, false);
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason, bool allowRetakeApproachCriticalNav)
        {
            if (Locked) { lockReason = LockReason; return true; }
            lockReason = string.Empty;
            return false;
        }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) =>
            new(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = 44; return true; }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private sealed class FakeThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public PawnPhysicalSnapshot Snap { get; set; }
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = $"Bot{slot}"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = Snap; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = expectedDefIndex; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, IBotControllerApi api) { }
        public int CurrentServerTick => 1280;
        public float CurrentServerTime => 20f;
    }

    [Fact]
    public void HE_12Cases_ContextualEvaluatorApprovesHighValueAndBlocksUnsafeOrLowValue()
    {
        var coord = CreateCoordinator(out _);
        var safeMates = Array.Empty<FlashAllyStateSnapshot>();
        coord.FlashSafety.TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => false;

        // 1. Low HP finisher (approved)
        var r1 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "ContextualLowHpFinisherHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "tapete_b", -18f, 80f, safeMates, 0.85f, 0.2f, 0.1f);
        Assert.True(r1.Approved);

        // 2. Hidden/unknown target (no target)
        var r2 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtAudioContainHE", -1888f, 250f, -160f, null, null, null, "", -18f, 80f, safeMates, 0.2f);
        Assert.False(r2.Approved);
        Assert.Equal("HE_NO_TARGET", r2.ReasonCode);

        // 3. Audio chokepoint legit
        var r3 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtAudioContainHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "tapete_b", -18f, 80f, safeMates, 0.65f, 0.2f, 0.1f);
        Assert.True(r3.Approved);

        // 4. Multi-enemy pressure (approved)
        var r4 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtAudioContainHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "caverna", -18f, 80f, safeMates, 0.80f, 0.2f, 0.1f);
        Assert.True(r4.Approved);

        // 5. Retake valid
        var r5 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtRetakeHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "b_site", -18f, 80f, safeMates, 0.70f, 0.55f, 0.15f);
        Assert.True(r5.Approved);

        // 6. Retake low time / high urgency preserved
        var r6 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtRetakeHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "b_site", -18f, 80f, safeMates, 0.60f, 0.95f, 0.2f);
        Assert.False(r6.Approved);
        Assert.Equal("HE_PRESERVED_LOW_VALUE", r6.ReasonCode);

        // 7. Ally entering blast zone (blocked even at 390u moving towards target)
        var advancingAlly = new[] { new FlashAllyStateSnapshot(2, "A2", CsTeam.CounterTerrorist, -1820f, 230f, -160f, 0f, 210f, 0f, 90f, 0f, false, true) };
        var r7 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtRetakeHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "b_site", -18f, 80f, advancingAlly, 0.75f, 0.2f, 0.1f);
        Assert.False(r7.Approved);
        Assert.Equal("HE_ALLY_SPLASH_RISK", r7.ReasonCode);

        // 8. Ally too close to thrower (<=140u)
        var closeAlly = new[] { new FlashAllyStateSnapshot(2, "A2", CsTeam.CounterTerrorist, -1850f, 290f, -160f, 0f, 0f, 0f, 90f, 0f, false, true) };
        var r8 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtRetakeHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "b_site", -18f, 80f, closeAlly, 0.75f, 0.2f, 0.1f);
        Assert.False(r8.Approved);
        Assert.Equal("HE_ALLY_SPLASH_RISK", r8.ReasonCode);

        // 9. Early wall bounce risk (s1 == true)
        coord.FlashSafety.TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => true;
        var r9 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtRetakeHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "b_site", -18f, 80f, safeMates, 0.85f, 0.2f, 0.1f);
        Assert.False(r9.Approved);
        Assert.Equal("HE_EARLY_WALL_BOUNCE_RISK", r9.ReasonCode);

        // 10. Null teammate snapshot -> fail-safe preserved
        coord.FlashSafety.TryCheckReliableWallOcclusion = (_, _, _, _, _, _) => false;
        var r10 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtRetakeHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "b_site", -18f, 80f, null, 0.85f, 0.2f, 0.1f);
        Assert.False(r10.Approved);
        Assert.Equal("HE_SAFETY_UNPROVEN_PRESERVED", r10.ReasonCode);

        // 11. Close combat exposure preserved
        var r11 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtAudioContainHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "tapete_b", -18f, 80f, safeMates, 0.65f, 0.2f, 0.90f);
        Assert.False(r11.Approved);
        Assert.Equal("HE_PRESERVED_LOW_VALUE", r11.ReasonCode);

        // 12. Low confidence preserved
        var r12 = coord.EvaluateContextualHe(1, CsTeam.CounterTerrorist, "B1", "CtAudioContainHE", -1888f, 250f, -160f, -1820f, 620f, -150f, "tapete_b", -18f, 80f, safeMates, 0.25f, 0.2f, 0.1f);
        Assert.False(r12.Approved);
        Assert.Equal("HE_PRESERVED_LOW_VALUE", r12.ReasonCode);
    }

    [Fact]
    public void HE_EnqueueBlockedDuringCloseCombatAndCriticalObjective()
    {
        var c1 = CreateCoordinator(out var rt1);
        rt1.EnemyVisible = true;
        Assert.False(c1.TryEnqueueContextualThrowTask(1, 44, -1820f, 620f, -150f, "CtRetakeHE", out _, out var cat1, out _));
        Assert.Equal(UtilityThrowRejectionReason.COMBAT_INTERRUPTION, cat1);

        var c2 = CreateCoordinator(out var rt2);
        rt2.Locked = true;
        rt2.LockReason = "BombObjective:Defusing";
        Assert.False(c2.TryEnqueueContextualThrowTask(1, 44, -1820f, 620f, -150f, "CtRetakeHE", out _, out var cat2, out _));
        Assert.Equal(UtilityThrowRejectionReason.OBJECTIVE_LOCK, cat2);
    }

    [Fact]
    public void Flash_All8TacticalClassificationsAndSafetySeparation()
    {
        // 1. UNSAFE_FLASH (safety gate violated regardless of outcome)
        Assert.Equal("UNSAFE_FLASH", UtilityLineupTaskCoordinator.ClassifyFlashTacticalOutcome(
            new FlashContextualTacticalRecord { SafetyGateApproved = false, DetonatedAt = 10f, EnemiesBlindedCount = 2 }));

        // 2. INSUFFICIENT_EVIDENCE
        Assert.Equal("INSUFFICIENT_EVIDENCE", UtilityLineupTaskCoordinator.ClassifyFlashTacticalOutcome(
            new FlashContextualTacticalRecord { SafetyGateApproved = true, DetonatedAt = null }));

        // 3. ALLY_BLIND_COMPROMISED_ENTRY
        Assert.Equal("ALLY_BLIND_COMPROMISED_ENTRY", UtilityLineupTaskCoordinator.ClassifyFlashTacticalOutcome(
            new FlashContextualTacticalRecord { SafetyGateApproved = true, DetonatedAt = 10f, EntryBlindDuration = 1.60f, MaxAllyBlindDuration = 1.60f, AlliesBlindedCount = 1, EnemiesBlindedCount = 1 }));

        // 4. UNCOORDINATED_FLASH
        Assert.Equal("UNCOORDINATED_FLASH", UtilityLineupTaskCoordinator.ClassifyFlashTacticalOutcome(
            new FlashContextualTacticalRecord { SafetyGateApproved = true, DetonatedAt = 10f, EntryBlindDuration = 0f, MaxAllyBlindDuration = 1.10f, AlliesBlindedCount = 1 }));

        // 5. TACTICALLY_SUCCESSFUL
        Assert.Equal("TACTICALLY_SUCCESSFUL", UtilityLineupTaskCoordinator.ClassifyFlashTacticalOutcome(
            new FlashContextualTacticalRecord { SafetyGateApproved = true, DetonatedAt = 10f, EnemiesBlindedCount = 1, AlliesBlindedCount = 0 }));

        // 6. TACTICALLY_USEFUL_WITH_MINOR_ALLY_BLIND
        Assert.Equal("TACTICALLY_USEFUL_WITH_MINOR_ALLY_BLIND", UtilityLineupTaskCoordinator.ClassifyFlashTacticalOutcome(
            new FlashContextualTacticalRecord { SafetyGateApproved = true, DetonatedAt = 10f, EnemiesBlindedCount = 1, AlliesBlindedCount = 1, MaxAllyBlindDuration = 0.25f, EntryBlindDuration = 0.20f }));

        // 7. VALID_PRECAUTION_NO_ENEMY_PRESENT
        Assert.Equal("VALID_PRECAUTION_NO_ENEMY_PRESENT", UtilityLineupTaskCoordinator.ClassifyFlashTacticalOutcome(
            new FlashContextualTacticalRecord { SafetyGateApproved = true, DetonatedAt = 10f, IntendedSectorId = "a_site_popflash", EnemiesBlindedCount = 0, AlliesBlindedCount = 0 }));

        // 8. NO_TACTICAL_GAIN
        Assert.Equal("NO_TACTICAL_GAIN", UtilityLineupTaskCoordinator.ClassifyFlashTacticalOutcome(
            new FlashContextualTacticalRecord { SafetyGateApproved = true, DetonatedAt = 10f, IntendedSectorId = "", EnemiesBlindedCount = 0, AlliesBlindedCount = 1, MaxAllyBlindDuration = 0.30f }));
    }
}
