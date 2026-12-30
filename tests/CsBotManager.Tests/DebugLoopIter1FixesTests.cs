using System;
using System.Collections.Generic;
using BotControllerApi;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public sealed class DebugLoopIter1FixesTests
{
    private sealed class MinimalUtilityRuntime : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 10f;
        public int CurrentServerTick { get; set; } = 640;
        public long CurrentRoundId { get; set; } = 1;
        public PawnPhysicalSnapshot Snapshot { get; set; } = new(100f, 100f, 0f, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        public int NavPublishCount { get; private set; }
        public int ForceRepathCount { get; private set; }
        public int HoldStopCount { get; private set; }

        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        {
            botName = $"Bot{slot}";
            team = CsTeam.Terrorist;
            isEnemyVisible = false;
            return true;
        }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        {
            snapshot = Snapshot;
            return true;
        }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason)
        {
            lockReason = string.Empty;
            return false;
        }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) =>
            new(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) =>
            NavPublishCount++;
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry, bool forceRepath)
        {
            NavPublishCount++;
            if (forceRepath) ForceRepathCount++;
        }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) =>
            HoldStopCount++;
        public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex)
        {
            activeDefIndex = 45;
            return true;
        }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private sealed class MinimalThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = $"Bot{slot}"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        { snapshot = new(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f); return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = 9; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, CounterStrikeSharp.API.Modules.Utils.Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, IBotControllerApi api) { }
        public int CurrentServerTick => 640;
        public float CurrentServerTime => 10f;
    }

    [Fact]
    public void ContextualFlash_OutOfBallisticRange_Rejected()
    {
        // Reproduz utask_11_74 / utask_12_80: Kragor no TR Spawn (1140, 300, -253) mirando (-250, -200, -160) -> ~1477u
        bool ok = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
            1140.8f, 300.2f, -253.1f,
            -250f, -200f, -160f,
            navDistanceUnits: 1550f,
            hasNavProvider: true,
            hasReliableWallOcclusion: false,
            teammates: Array.Empty<FlashAllyStateSnapshot>(),
            throwerSlot: 1,
            team: CsTeam.Terrorist,
            out string reason);

        Assert.False(ok);
        Assert.Equal("FLASH_CONTEXTUAL_OUT_OF_BALLISTIC_RANGE", reason);
    }

    [Fact]
    public void ContextualFlash_WallDetourOrMissingNavPath_Rejected()
    {
        bool okDetour = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
            0f, 0f, 0f, 500f, 0f, 0f,
            navDistanceUnits: 950f, // > 500*1.30 + 120 = 770u
            hasNavProvider: true,
            hasReliableWallOcclusion: false,
            teammates: Array.Empty<FlashAllyStateSnapshot>(),
            throwerSlot: 1,
            team: CsTeam.Terrorist,
            out string reasonDetour);
        Assert.False(okDetour);
        Assert.Equal("FLASH_CONTEXTUAL_WALL_DETOUR_BLOCKED", reasonDetour);

        bool okNull = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
            0f, 0f, 0f, 500f, 0f, 0f,
            navDistanceUnits: null,
            hasNavProvider: true,
            hasReliableWallOcclusion: false,
            teammates: Array.Empty<FlashAllyStateSnapshot>(),
            throwerSlot: 1,
            team: CsTeam.Terrorist,
            out string reasonNull);
        Assert.False(okNull);
        Assert.Equal("FLASH_CONTEXTUAL_WALL_DETOUR_BLOCKED", reasonNull);
    }

    [Fact]
    public void ContextualFlash_RicochetFailSafe_Within1150Rejected_Beyond1150Allowed()
    {
        var allyClose = new[]
        {
            new FlashAllyStateSnapshot(2, "Bot2", CsTeam.Terrorist, 1050f, 0f, 0f, 0f, 0f, 0f, 180f, 0f, IsDucked: false, StateReliable: true)
        };
        bool okClose = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
            0f, 0f, 0f, 550f, 0f, 0f,
            navDistanceUnits: 560f,
            hasNavProvider: true,
            hasReliableWallOcclusion: false,
            teammates: allyClose,
            throwerSlot: 1,
            team: CsTeam.Terrorist,
            out string reasonClose);
        Assert.False(okClose);
        Assert.Equal("FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE", reasonClose);

        var allyFar = new[]
        {
            new FlashAllyStateSnapshot(2, "Bot2", CsTeam.Terrorist, 1250f, 0f, 0f, 0f, 0f, 0f, 180f, 0f, IsDucked: false, StateReliable: true)
        };
        bool okFar = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
            0f, 0f, 0f, 550f, 0f, 0f,
            navDistanceUnits: 560f,
            hasNavProvider: true,
            hasReliableWallOcclusion: false,
            teammates: allyFar,
            throwerSlot: 1,
            team: CsTeam.Terrorist,
            out string reasonFar);
        Assert.True(okFar);
        Assert.Equal(string.Empty, reasonFar);
    }

    [Fact]
    public void ContextualFlash_Gate2_CancelsWhenAllyEntersRicochetRadius()
    {
        var runtime = new MinimalUtilityRuntime();
        var lifecycle = new UtilityLifecycleTracker();
        var catalog = new UtilityLineupCatalog();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new MinimalThrowRuntime());
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, catalog, null, runtime);
        coord.NavDistanceProvider = (_, _, _, _, _, _) => 560f;

        var teammates = new List<FlashAllyStateSnapshot>
        {
            new(2, "Bot2", CsTeam.Terrorist, 1400f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, IsDucked: false, StateReliable: true)
        };
        coord.GetTeammatesFlashSnapshot = (_, _) => teammates;
        runtime.Snapshot = new(0f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);

        bool enq = coord.TryEnqueueContextualThrowTask(
            1, 43, 550f, 0f, 0f, "TestContextualFlash",
            out string taskId, out _, out string det);
        Assert.True(enq, det);

        // Aliado caminha para dentro de 1150u antes da soltura
        teammates[0] = new(2, "Bot2", CsTeam.Terrorist, 900f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, IsDucked: false, StateReliable: true);
        runtime.CurrentServerTime = 10.2f;
        coord.OnTick(10.2f, 650, null);

        var trace = coord.GetLatestTraceForTask(taskId);
        Assert.NotNull(trace);
        Assert.Equal("Cancelled", trace!.FinalStage);
        Assert.Equal("FLASH_CONTEXTUAL_NO_OCCLUSION_RICOCHET_FAIL_SAFE", trace.CancelOrRejectDetail);
    }

    [Fact]
    public void ViabilityEvaluator_ProtectsCtOppositeSiteDefender_AndRejects2000uAt10sDeadline()
    {
        var playA = new UtilityPlayContext(
            "smoke", 45, "ct_a_caverna_smoke_from_site", "caverna", ResolvedSite.A,
            -632f, -2183f, -180f, PlayDeadlineSeconds: 10.0f, RoundTimeRemaining: 90f,
            IsRetakeOnPlantedSite: false, AllowCrossSitePull: false, IsSectorAlreadyCovered: false,
            IsLineupOnCooldown: false, HasValidGeometricTarget: true, FlashSafetyApproved: true, "APPROVED_SAFE");

        var ctRotatorB = new UtilityCandidateContext(
            2, "Kaelen", CsTeam.CounterTerrorist, true, false, true, true, false, false, true, false, "",
            -2000f, 400f, -168f, 0f, 0f, 0f, "B", IsAnchorRole: false, IsEntryRole: false, HasSameSiteSubstitute: false);
        var denyOpp = UtilityViabilityEvaluator.Evaluate(ctRotatorB, playA, (_, _, _, _, _, _) => 2000f);
        Assert.False(denyOpp.IsViable);
        Assert.Equal("OPPOSITE_SITE_DEFENDER_PROTECTED", denyOpp.ReasonCode);

        var ctSameSiteFar = ctRotatorB with { AssignedSite = "A" };
        var denyEta = UtilityViabilityEvaluator.Evaluate(ctSameSiteFar, playA, (_, _, _, _, _, _) => 2000f);
        Assert.False(denyEta.IsViable);
        Assert.Equal("ETA_EXCEEDS_PLAY_DEADLINE", denyEta.ReasonCode);

        var allowNear = UtilityViabilityEvaluator.Evaluate(ctSameSiteFar, playA, (_, _, _, _, _, _) => 1100f);
        Assert.True(allowNear.IsViable);
    }

    [Fact]
    public void OutsideOrigin_AppliesBackoff_AndStallInsideValidatedToleranceTransitions_MarketStaysStrict()
    {
        var runtime = new MinimalUtilityRuntime();
        var lifecycle = new UtilityLifecycleTracker();
        var catalog = new UtilityLineupCatalog();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new MinimalThrowRuntime());
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, catalog, null, runtime);

        var rampSmoke = new UtilityLineupEntry
        {
            LineupId = "tr_a_ct_smoke_from_ramp_staging",
            MapName = "de_mirage",
            Side = "TR",
            UtilityKind = "smoke",
            TargetSectorId = "ct_a",
            TargetSite = "A",
            ThrowOriginX = 0f, ThrowOriginY = 0f, ThrowOriginZ = 0f,
            OriginToleranceUnits = 120f,
            Enabled = true,
            DataNature = "REAL_VALIDATED"
        };

        // 1) Bot trava a 51u (< 0.65 * 120 = 78u) por >= 1.4s -> transiciona para DeceleratingAndStabilizing
        runtime.Snapshot = new(51f, 0f, 0f, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
        bool enq1 = coord.TryEnqueueLineupTask(1, rampSmoke, "Test", out _, out _, out _, navigationTimeoutSeconds: 10f);
        Assert.True(enq1);
        runtime.CurrentServerTime = 11.5f;
        coord.OnTick(11.5f, 700, null);
        Assert.Equal(UtilityTaskStage.DeceleratingAndStabilizing, coord.GetSlotStage(1));

        // 2) Cancelamento por OUTSIDE_LINEUP_ORIGIN bloqueia re-enqueue imediato do mesmo (slot, lineupId)
        coord.CancelTaskForSlot(1, UtilityThrowRejectionReason.OUTSIDE_LINEUP_ORIGIN, "NavigationTimeout(dist2D=400u)", restoreNav: false, isLegitimateCancel: false);
        bool reEnq = coord.TryEnqueueLineupTask(1, rampSmoke, "Test", out _, out var rejCat, out string rejDet, ignoreSectorCooldown: true);
        Assert.False(reEnq);
        Assert.Equal(UtilityThrowRejectionReason.OBJECTIVE_LOCK, rejCat);
        Assert.Contains("SlotLineupBackoffActive", rejDet);

        // 3) tr_b_market_smoke_from_apps permanece estrito (não transiciona a 51u após stall de 1.4s)
        var marketSmoke = new UtilityLineupEntry
        {
            LineupId = "tr_b_market_smoke_from_apps",
            MapName = "de_mirage",
            Side = "TR",
            UtilityKind = "smoke",
            TargetSectorId = "mercado",
            TargetSite = "B",
            ThrowOriginX = 0f, ThrowOriginY = 0f, ThrowOriginZ = 0f,
            OriginToleranceUnits = 120f,
            Enabled = true,
            DataNature = "REAL_VALIDATED"
        };
        runtime.CurrentServerTime = 12.0f;
        Assert.True(coord.TryEnqueueLineupTask(2, marketSmoke, "Test", out _, out _, out _, ignoreSectorCooldown: true));
        runtime.CurrentServerTime = 13.6f;
        coord.OnTick(13.6f, 800, null);
        Assert.Equal(UtilityTaskStage.NavigatingToStandSpot, coord.GetSlotStage(2));
    }

    [Fact]
    public void CounterStrafeHoldWindow_AndAuthorizedStandstillHold_WorkAsDesigned()
    {
        // Ativo durante janela [0, 0.40s] sem tiro recente
        Assert.True(BotLocomotionDriver.IsCounterStrafeHoldWindowActive(
            enemyVisible: true, holdUntilTime: 10.28f, windowStartTime: 10.00f, lastFirearmShotTime: 0f, currentTime: 10.15f));
        // Liberado imediatamente após disparo
        Assert.False(BotLocomotionDriver.IsCounterStrafeHoldWindowActive(
            enemyVisible: true, holdUntilTime: 10.28f, windowStartTime: 10.00f, lastFirearmShotTime: 10.10f, currentTime: 10.15f));
        // Liberado quando inimigo some ou janela excede 0.40s
        Assert.False(BotLocomotionDriver.IsCounterStrafeHoldWindowActive(
            enemyVisible: false, holdUntilTime: 10.28f, windowStartTime: 10.00f, lastFirearmShotTime: 0f, currentTime: 10.15f));
        Assert.False(BotLocomotionDriver.IsCounterStrafeHoldWindowActive(
            enemyVisible: true, holdUntilTime: 10.60f, windowStartTime: 10.00f, lastFirearmShotTime: 0f, currentTime: 10.45f));

        // JIGGLE_INFO / AGGRESSIVE_POKE com IsHoldAuthorized=true não disparam STANDSTILL falso
        Assert.True(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            "AGGRESSIVE_POKE", false, null, false, MovementIntentSource.TacticalNavigation, winningIsHoldAuthorized: true));
        Assert.True(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            "JIGGLE_INFO", false, null, false, MovementIntentSource.TacticalNavigation, winningIsHoldAuthorized: true));
        // Trânsito travado sem IsHoldAuthorized continua sendo detectado
        Assert.False(MatchTelemetryLogger.IsAuthorizedStandstillHold(
            "AGGRESSIVE_POKE", false, null, false, MovementIntentSource.TacticalNavigation, winningIsHoldAuthorized: false));
    }

    [Fact]
    public void PositioningV4CtFullTeam_FiveBotStandard_EmitsComplementaryPairLogs()
    {
        var nav = NavMeshGraph.Default;
        Assert.NotNull(nav);
        var bots = new List<CtFreezeBotInput>
        {
            new(1, true, true, -1650, -1750, -168),
            new(2, true, false, -1640, -1740, -168),
            new(3, true, true, -1630, -1730, -168),
            new(4, true, false, -1620, -1720, -168),
            new(5, true, false, -1610, -1710, -168),
        };
        var spots = new List<CtSpotInput>
        {
            new("a_triple_box_hold", "A", -400, -1700, -168, 45.0, 9.5, true),
            new("a_shadow_under_palace", "A", -250, -1950, -168, 60.0, 10.2, true),
            new("ct_retake_a_ticket_hold_ramp", "A", -1020, -2489, -168, 25.0, 6.6, true),
            new("mid_connector_top_stairs", "Mid", -620, -1080, -168, 90.0, 16.2, true),
            new("b_short_pillar_hold_apps", "B", -1900, 150, -168, 180.0, 12.1, true),
            new("b_forest_bench_hold_apps", "B", -2100, 200, -168, 175.0, 15.0, true),
            new("ct_b_site_market_crossfire_1868", "B", -2080.0, -544.0, -164.0, 81.8, 11.63, true),
        };
        var flags = new PositioningV4CtFeatureFlags
        {
            PositioningV4CtFullTeamEnabled = true,
            PositioningV4CtFiveBotEnabled = true,
            PositioningV4CtRotationEnabled = true,
        };
        var planner = new PositioningV4CtFullTeamPlanner();
        var plan = planner.BuildFreezeTimePlan(
            1, "de_mirage", "iter1_p3a_snap", bots, spots, flags,
            targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B, nav: nav);

        Assert.NotNull(plan);
        Assert.Equal(5, plan!.Members.Count);
        Assert.NotNull(plan.ComplementaryPairLogs);
        Assert.Contains(plan.ComplementaryPairLogs!, s => s.StartsWith("sector=A pair=", StringComparison.Ordinal));
        Assert.Contains(plan.ComplementaryPairLogs!, s => s.StartsWith("sector=B pair=", StringComparison.Ordinal));
    }
}
