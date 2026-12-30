using System;
using System.IO;
using System.Text;
using System.Text.Json;
using CsBotManager;
using CsBotManager.PositioningV4;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public class Wave4_3NavigationClosureTests
{
    private static NavMeshGraph LoadMirageNav()
    {
        string path = Path.GetFullPath(Path.Combine(
            AppContext.BaseDirectory, "..", "..", "..", "..", "..",
            "src", "CsBotManager", "MapProfiles", "de_mirage_nav_graph.json"));
        return NavMeshGraph.LoadFromFile(path);
    }

    private static PositioningV4PhaseRoute MakeRoute(int[] areas) =>
        new(
            PhaseName: "OPENING_TRANSIT",
            PhaseRouteId: "w43_test_route",
            PhaseRouteHash: "w43test",
            NavAreas: areas,
            Waypoints: Array.Empty<PositioningV4Waypoint>(),
            NavLengthUnits: 400.0,
            DurationP50Ms: 2000.0,
            DurationP95Ms: 2500.0,
            DeadlineMs: 12000.0);

    [Fact]
    public void FlatFloorPortal_389To504_DoesNotTriggerSpuriousPermissibleStep()
    {
        var nav = LoadMirageNav();
        var trav = new PositioningV4CertifiedPortalTraversalController("de_mirage");
        var route = MakeRoute(new[] { 389, 504 });

        // Posicao real da MR12 R01 onde botZ=-81.5 e navMesh Z=-78 (diferenca +3.5u em corredor 100% plano)
        var res = trav.EvaluateTraversal(nav, route, 0, -686.2f, 571.0f, -81.5f, 389);
        Assert.False(res.PermissibleStepAhead);
    }

    [Fact]
    public void StepUpJump_BlocksFlatFloor_Cooldown_Airborne_And_BlockedCeiling()
    {
        // Piso plano (dz=+3.5u) -> nunca salta
        Assert.False(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(-81.5f, -78.0f, 0.1, 0.0, 0f, headClear: true));
        // Descida (dz=-12u) -> nunca salta
        Assert.False(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(-180.0f, -192.0f, 0.1, 0.0, 0f, headClear: true));
        // Teto/verga bloqueada (headClear=false) -> nunca salta mesmo com degrau +12u
        Assert.False(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(-78.0f, -66.0f, 0.1, 0.0, 0f, headClear: false));
        // Ja no ar (velZ=200) -> nunca salta
        Assert.False(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(-78.0f, -66.0f, 0.1, 0.0, 200.0f, headClear: true));
        // Degrau real +12u, parado no chao, teto livre -> autorizado
        Assert.True(PositioningV4AtomicExecutionCoordinator.ShouldAuthorizeRecoveryStepUpJump(-78.0f, -66.0f, 0.1, 0.0, 0f, headClear: true));
    }

    [Fact]
    public void BodyBlockYield_DoesNotBurnRecoveryBudgetDuringValidYield_AndKeepsCaps()
    {
        Assert.Equal(1, PositioningV4StuckAndRecoveryController.MaxRecoveriesPerPhase);
        Assert.Equal(2, PositioningV4StuckAndRecoveryController.MaxRecoveriesGlobal);

        var ctrl = new PositioningV4StuckAndRecoveryController();
        // 15 ticks antes da janela + 38 ticks de yield = 53 ticks com parceiro a 29u (tick 54 ja sai do yield)
        StuckEvaluationDecision last = default!;
        for (int t = 1; t <= 53; t++)
        {
            last = ctrl.Evaluate(new StuckEvaluationInput(
                BotSlot: 1, Tick: t, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
                DisplacementUnits: 0.2, NavProgressUnits: 0.0, ObservedSpeedUps: 10.0,
                CommandedMovement: true, NearestTeammateDistanceUnits: 29.1,
                NearestTeammateSpeedUps: 10.0, InsideNarrowChoke: false));
            Assert.False(last.ShouldAttemptBoundedRecovery);
            Assert.False(last.MustCancelFailClosed);
        }
        Assert.Equal(PositioningV4StuckClass.TEMPORARY_BODY_BLOCK, last.Classification);
        Assert.True(last.ShouldYieldForBodyBlock);

        // Quando o parceiro sai da frente e o bot ainda esta travado por apenas 10 ticks (total noProg=25 < 64), NAO queima budget!
        for (int t = 54; t <= 63; t++)
        {
            last = ctrl.Evaluate(new StuckEvaluationInput(
                BotSlot: 1, Tick: t, Phase: PositioningV4ExecutionPhase.OPENING_TRANSIT,
                DisplacementUnits: 0.2, NavProgressUnits: 0.0, ObservedSpeedUps: 10.0,
                CommandedMovement: true, NearestTeammateDistanceUnits: 200.0,
                NearestTeammateSpeedUps: 200.0, InsideNarrowChoke: false));
            Assert.False(last.ShouldAttemptBoundedRecovery);
        }
        Assert.Equal(0, ctrl.GetPhaseRecoveries(1, PositioningV4ExecutionPhase.OPENING_TRANSIT));
        Assert.Equal(0, ctrl.GetGlobalRecoveries(1));
    }

    [Theory]
    [InlineData(1216, 1133, 360.5f, -1547.8f, -178.0f)]
    [InlineData(757, 981, 1309.7f, -391.7f, -168.0f)]
    [InlineData(389, 504, -690.8f, 561.4f, -81.5f)]
    [InlineData(611, 693, -903.9f, 565.0f, -77.0f)]
    public void TangentialRecoveryBypass_NeverGoesBehindCompletedPortal_WhenDirectPathBlocked(
        int srcArea, int dstArea, float botX, float botY, float botZ)
    {
        var nav = LoadMirageNav();
        var steering = new PositioningV4CorridorSteeringController();
        var route = MakeRoute(new[] { srcArea, dstArea });

        // Simula obstaculo solido exatamente no segmento direto bot -> portal (sem desabilitar validacao NavMesh)
        bool? MockWall(float ax, float ay, float az, float bx, float by, float bz) =>
            nav.TryGetPortalMidpoint(srcArea, dstArea, out float pmx, out float pmy, out _)
            && MathF.Sqrt((bx - pmx) * (bx - pmx) + (by - pmy) * (by - pmy)) < 18.0f;

        var rec = steering.SelectTopologicalRecoveryNode(nav, route, 0, 1, botX, botY, botZ, MockWall);
        Assert.True(rec.Valid);
        Assert.False(rec.BehindCompletedPortal);
        Assert.True(rec.NodeStrategy is "TANGENTIAL_OBSTACLE_BYPASS" or "CURRENT_CORRIDOR_SAFE_CENTER" or "UNCROSSED_PORTAL_MIDPOINT" or "NEXT_CORRIDOR_LOOKAHEAD");
    }

    [Fact]
    public void TopologicalRemainingDistance_DecreasesMonotonicallyAlongStairs541To540()
    {
        var nav = LoadMirageNav();
        var route = MakeRoute(new[] { 541, 540, 523 });
        double d1 = PositioningV4AtomicExecutionCoordinator.ComputeRemainingTopologicalDistanceUnits(nav, route, 0, 887f, 576f, 709f, 638f);
        double d2 = PositioningV4AtomicExecutionCoordinator.ComputeRemainingTopologicalDistanceUnits(nav, route, 0, 775f, 599f, 709f, 638f);
        Assert.True(d2 < d1 - 80.0, $"Expected progress > 80u, got d1={d1:F1} d2={d2:F1}");
    }

    [Fact]
    public void SessionJsonlRotation_TwoSessions_NoBom_ValidJson_LegacyUntouched()
    {
        string tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_w43_jsonl_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tmpDir);
        try
        {
            string legacyPath = Path.Combine(tmpDir, "positioning_one_bot_canary.jsonl");
            string legacyContent = "{\"legacy\":true}\n";
            File.WriteAllText(legacyPath, legacyContent, new UTF8Encoding(false));

            var canary = new PositioningOneBotCanaryController();
            canary.ConfigureLogPath(tmpDir, "session_a");
            string pathA = canary.LogFilePath;
            canary.RecordGrantWindowOpened("runA", 1, 100, 1.0, 2.0, "OK");
            canary.DisposeLogWriter();

            canary.ConfigureLogPath(tmpDir, "session_b");
            string pathB = canary.LogFilePath;
            canary.RecordGrantWindowOpened("runB", 1, 200, 2.0, 3.0, "OK");
            canary.DisposeLogWriter();

            Assert.NotEqual(pathA, pathB);
            Assert.Equal(legacyContent, File.ReadAllText(legacyPath, Encoding.UTF8));

            foreach (var p in new[] { pathA, pathB })
            {
                byte[] bytes = File.ReadAllBytes(p);
                Assert.True(bytes.Length > 0);
                Assert.False(bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF);
                foreach (var line in Encoding.UTF8.GetString(bytes).Split('\n', StringSplitOptions.RemoveEmptyEntries))
                {
                    using var doc = JsonDocument.Parse(line);
                    Assert.Equal(JsonValueKind.Object, doc.RootElement.ValueKind);
                }
            }

            var planner = new OpeningRoutePlanner();
            string srsPath = Path.Combine(tmpDir, "shadow_route_suggestions_session_a.jsonl");
            planner.FlushJsonl(srsPath);
            byte[] srsBytes = File.ReadAllBytes(srsPath);
            Assert.False(srsBytes.Length >= 3 && srsBytes[0] == 0xEF && srsBytes[1] == 0xBB && srsBytes[2] == 0xBF);
        }
        finally
        {
            try { Directory.Delete(tmpDir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ContextualHe_WallBlockedHighArc_UsesShallowArcFallback_AndKeepsTeammateFailSafe()
    {
        var runtime = new FakeTaskRuntimeW43();
        var lifecycle = new UtilityLifecycleTracker();
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => null, lifecycle, new FakeThrowRuntimeW43());
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, new UtilityLineupCatalog(), null, runtime)
        {
            // Bloqueia apenas arco alto (dirZ > 0.30), libera arco raso (-14 deg => dirZ ~ 0.24)
            TryCheckContextualLaunchRayBlocked = (_, _, ez, _, _, tz) => (tz - ez) > 42.0f
        };

        // Com teammates == null, deve cair no fail-safe HE_SAFETY_UNPROVEN_PRESERVED (sem relaxar seguranca!)
        bool okNoTeammates = coord.TryEnqueueContextualThrowTask(1, 44, -1820f, 620f, -150f, "F3_LowCeiling", out _, out var cat, out string det);
        Assert.False(okNoTeammates);
        Assert.NotEqual(UtilityThrowRejectionReason.PHYSICAL_STATE_INVALID, cat);
        Assert.Equal("HE_SAFETY_UNPROVEN_PRESERVED", det);

        // Com teammates seguro (lista vazia) e caller legitimo TrExecuteHE, o fallback de arco raso (-14 deg) aprova!
        coord.GetTeammatesFlashSnapshot = (_, _) => Array.Empty<FlashAllyStateSnapshot>();
        bool okShallow = coord.TryEnqueueContextualThrowTask(1, 44, -1820f, 620f, -150f, "TrExecuteHE", out _, out var catOk, out string detOk);
        Assert.True(okShallow, $"Expected shallow arc HE approval, got cat={catOk} det={detOk}");
    }

    private sealed class FakeTaskRuntimeW43 : IUtilityTaskRuntimeAdapter
    {
        public float CurrentServerTime { get; set; } = 10f;
        public int CurrentServerTick { get; set; } = 640;
        public long CurrentRoundId { get; set; } = 1;
        public PawnPhysicalSnapshot Snapshot { get; set; } = new(
            -1960f, 260f, -165f, 0f, 0f, 0f, 0f, 70f, 65681u, 2, 2, 0f, 8f, 0, 0, 0, 0f, 0f, 0f);
        public bool IsTeamControlled(CounterStrikeSharp.API.Modules.Utils.CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CounterStrikeSharp.API.Modules.Utils.CsTeam team, out bool isEnemyVisible)
        { botName = $"Bot{slot}"; team = CounterStrikeSharp.API.Modules.Utils.CsTeam.CounterTerrorist; isEnemyVisible = false; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot) { snapshot = Snapshot; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) { lockReason = string.Empty; return false; }
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason, bool allowRetakeApproachCriticalNav) { lockReason = string.Empty; return false; }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) =>
            new(false, null, 0f, 0f, 0f, null, null, null, EngagementStance.PASSIVE_HOLD, false, BotOrderPriority.Medium_Tactical);
        public void PublishStandSpotNavigation(int slot, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string botName, int gameTick, float now, float targetX, float targetY, float targetZ, float lookX, float lookY, float lookZ) { }
        public void CancelActiveUsercmdMovement(int slot, BotControllerApi.IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = 44; return true; }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? overrideX, float? overrideY, float? overrideZ) { }
    }

    private sealed class FakeThrowRuntimeW43 : IThrowCoordinatorRuntimeAdapter
    {
        public PawnPhysicalSnapshot Snap { get; } = new(
            -1960f, 260f, -165f, 0f, 0f, 0f, 0f, 70f, 65681u, 2, 2, 0f, 8f, 0, 0, 0, 0f, 0f, 0f);
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        { botName = $"Bot{slot}"; isEnemyVisible = false; pawnHandle = 1; return true; }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot) { snapshot = Snap; return true; }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        { activeDefIndex = expectedDefIndex; deployReady = true; return true; }
        public void PreparePreReplayTeleportIfCalibrating(int slot, CounterStrikeSharp.API.Modules.Utils.Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, BotControllerApi.IBotControllerApi api) { }
        public int CurrentServerTick => 640;
        public float CurrentServerTime => 10f;
    }
}
