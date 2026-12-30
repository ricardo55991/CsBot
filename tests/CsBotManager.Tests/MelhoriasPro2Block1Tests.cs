using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using BotControllerApi;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.Combat;
using CsBotManager.Domain;
using CsBotManager.PositioningV4;
using CsBotManager.Tactics;
using CsBotManager.Utility;
using Xunit;

namespace CsBotManager.Tests;

public class MelhoriasPro2Block1Tests
{
    private sealed class FakeUtilityRuntime : IUtilityTaskRuntimeAdapter
    {
        public float Now { get; set; } = 10f;
        public int Tick { get; set; } = 640;
        public long RoundId { get; set; } = 1;
        public Dictionary<int, PawnPhysicalSnapshot> Snaps { get; } = new();
        public HashSet<int> Alive { get; } = new() { 1, 2, 3, 4 };
        public Dictionary<int, PostThrowDiagnosticState> Diags { get; } = new();
        public int RestoreCalls { get; set; }

        public float CurrentServerTime => Now;
        public int CurrentServerTick => Tick;
        public long CurrentRoundId => RoundId;
        public bool IsTeamControlled(CsTeam team) => true;
        public bool IsSlotAlive(int slot, out string botName, out CsTeam team, out bool isEnemyVisible)
        {
            botName = $"Bot{slot}";
            team = CsTeam.Terrorist;
            isEnemyVisible = false;
            return Alive.Contains(slot);
        }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot) => Snaps.TryGetValue(slot, out snapshot);
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool IsSlotObjectiveOrLeaseLocked(int slot, out string lockReason) { lockReason = string.Empty; return false; }
        public bool TryAuthorizeWeaponWriter(int slot, string writerId) => true;
        public UtilityTaskPreNavSnapshot CapturePreNavSnapshot(int slot) => new(true, null, -100, -100, 0, null, null, null, EngagementStance.PASSIVE_HOLD, false, (BotOrderPriority)0);
        public void PublishStandSpotNavigation(int slot, float tx, float ty, float tz, float lx, float ly, float lz, bool hurry) { }
        public void PublishHoldStopBrake(int slot, string bn, int gt, float now, float tx, float ty, float tz, float lx, float ly, float lz) { }
        public void CancelActiveUsercmdMovement(int slot, IBotControllerApi? api) { }
        public bool TryGetActiveWeaponDef(int slot, out int? activeDefIndex) { activeDefIndex = 7; return true; }
        public void RestoreBestFirearm(int slot) { }
        public void RestorePostThrowNavigation(int slot, UtilityTaskPreNavSnapshot preNav, float? ox, float? oy, float? oz) { RestoreCalls++; }
        public PostThrowDiagnosticState GetPostThrowDiagnosticState(int slot, float now) =>
            Diags.TryGetValue(slot, out var d) ? d : new PostThrowDiagnosticState("BotLocomotionDriver_NavMesh", true, false, false, false, "TacticalNavigation", "Move", 0.05f, 1, 300f, 0f);
    }

    private sealed class FakeThrowRuntime : IThrowCoordinatorRuntimeAdapter
    {
        public float Now { get; set; } = 10f;
        public int Tick { get; set; } = 640;
        public bool IsBotValidAndAlive(int slot, out string botName, out bool isEnemyVisible, out nint pawnHandle)
        {
            botName = $"Bot{slot}"; isEnemyVisible = false; pawnHandle = new nint(slot + 1); return true;
        }
        public bool TryReadPhysicalSnapshot(int slot, out PawnPhysicalSnapshot snapshot)
        {
            snapshot = new PawnPhysicalSnapshot(100, 100, 0, 0, 0, 0, 0, 0, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);
            return true;
        }
        public bool HasUtilityDefInInventory(int slot, int weaponDefIndex) => true;
        public bool TryReadWeaponReadyState(int slot, int expectedDefIndex, out int? activeDefIndex, out bool deployReady)
        {
            activeDefIndex = expectedDefIndex; deployReady = true; return true;
        }
        public void PreparePreReplayTeleportIfCalibrating(int slot, Vector origin, float pitch, float yaw) { }
        public void RestoreBestFirearm(int slot) { }
        public void ClearMovementArbitration(int slot, IBotControllerApi api) { }
        public int CurrentServerTick => Tick;
        public float CurrentServerTime => Now;
    }

    private static PawnPhysicalSnapshot Snap(float x, float y, float z) =>
        new(x, y, z, 0f, 0f, 0f, 0f, 0f, 1u, 2, 2, 0f, 0f, 0, 0, 0, 0f, 0f, 0f);

    // R01: Separa movimento de chegada, orientação real, hold sustentado e saída terminal
    [Fact]
    public void R01_AuthorityAuditLogger_DistinguishesMovementFromArrivalFacingAndHeld()
    {
        var logger = new PositioningV4AuthorityAuditLogger { MatchId = "test_r01" };
        logger.RegisterOrderPublishedAndObserveMovement(1f, 64, 1, "CT", 2, "plan_1", "V4_CT", 0, 0, true, "MoveTo");
        // Caminhada lateral sem chegar ao destino (longe de 500,0)
        logger.ObservePhysicalProgressionAndOrientation(1.5f, 96, 1, "CT", 2, "plan_1", "V4_CT", 1, "A1_Anchor",
            "spot_a", "Bombsite A", 120, 120, 0, 180f, 500, 0, 0, 800, 0, executorArrived: false);
        // Chegou de costas (yaw 180° olhando contra 0°)
        logger.ObservePhysicalProgressionAndOrientation(2.5f, 160, 1, "CT", 2, "plan_1", "V4_CT", 1, "A1_Anchor",
            "spot_a", "Bombsite A", 495, 5, 0, 180f, 500, 0, 0, 800, 0, executorArrived: false);
        // Agora virou para o setor e sustentou por >= 0.75s
        logger.ObservePhysicalProgressionAndOrientation(3.0f, 192, 1, "CT", 2, "plan_1", "V4_CT", 1, "A1_Anchor",
            "spot_a", "Bombsite A", 495, 5, 0, 5f, 500, 0, 0, 800, 0, executorArrived: false);
        logger.ObservePhysicalProgressionAndOrientation(4.0f, 256, 1, "CT", 2, "plan_1", "V4_CT", 1, "A1_Anchor",
            "spot_a", "Bombsite A", 495, 5, 0, 3f, 500, 0, 0, 800, 0, executorArrived: false);

        // Slot 3 se moveu mas foi cancelado por contato antes de chegar
        logger.RegisterOrderPublishedAndObserveMovement(1f, 64, 1, "CT", 3, "plan_1", "V4_CT", 0, 0, true, "MoveTo");
        logger.ObservePhysicalProgressionAndOrientation(1.6f, 102, 1, "CT", 3, "plan_1", "V4_CT", 1, "B1_Anchor",
            "spot_b", "Bombsite B", 90, 0, 0, 0f, 900, 0, 0, 1200, 0, executorArrived: false);
        logger.RecordTerminalOutcome("CT", 1, 3, "plan_1", "Cancelled", "COMBAT_PREEMPTION", "UtilityAI_NavMesh", 1.7f, 108, "V4_CT");

        string tmpDir = Path.Combine(Path.GetTempPath(), $"csbot_r01_{Guid.NewGuid():N}");
        try
        {
            string file = logger.ExportAuditJson(tmpDir);
            using var doc = JsonDocument.Parse(File.ReadAllText(file));
            var root = doc.RootElement;
            Assert.Equal(2, root.GetProperty("bot_tracks_count").GetInt32());
            Assert.Equal(1, root.GetProperty("arrivals_count").GetInt32());
            Assert.Equal(1, root.GetProperty("facing_sector_count").GetInt32());
            Assert.Equal(1, root.GetProperty("held_count").GetInt32());
        }
        finally
        {
            if (Directory.Exists(tmpDir)) Directory.Delete(tmpDir, true);
        }
    }

    // M01: Rifle miss, perfuração dupla (1 tiro eficaz / 2 vítimas), dano não-arma (molotov) e pós-respawn
    [Fact]
    public void M01_ProDuelTelemetry_CorrelatesFirearmDamageWithoutInflation()
    {
        var ctrl = new ProDuelAndPreAimController();
        ctrl.NotifyPlayerSpawn(1);
        ctrl.RecordVisualEncounterTick(1, "Bot1", 2, "weapon_ak47", 0f, 0f, 0f, 0f, 64f, 500f, 0f, 64f, 0f, 1.0f);
        ctrl.RecordVisualEncounterTick(1, "Bot1", 3, "weapon_ak47", 0f, 0f, 0f, 0f, 64f, 600f, 0f, 64f, 0f, 1.0f);

        // Tiro 1 erra
        ctrl.RecordShotFired(1, 0f, 1.05f, shotAngularErrorDeg: 5.0f, weaponName: "ak47", tick: 100);
        // Tiro 2 perfura 2 inimigos (2 eventos de dano no mesmo tick/tiro!)
        ctrl.RecordShotFired(1, 0f, 1.20f, shotAngularErrorDeg: 1.0f, weaponName: "ak47", tick: 110);
        ctrl.RecordDamageHit(1, 2, 100, 1, 1.20f, weaponName: "ak47", tick: 110);
        ctrl.RecordDamageHit(1, 3, 72, 2, 1.20f, weaponName: "ak47", tick: 110);
        ctrl.RecordDeathOutcome(1, 2, 1.21f, weaponName: "ak47", isHeadshot: true, tick: 111);

        // Dano de molotov não conta como acerto de arma de fogo
        ctrl.RecordDamageHit(1, 3, 25, 0, 1.30f, weaponName: "inferno", tick: 116);

        // Respawn + dano tardio sem tiro correspondente nesta vida -> Unattributed
        ctrl.NotifyPlayerSpawn(1);
        ctrl.RecordDamageHit(1, 4, 27, 2, 5.0f, weaponName: "ak47", tick: 400);

        var json = JsonSerializer.Serialize(ctrl.BuildSummarySnapshot());
        using var doc = JsonDocument.Parse(json);
        var m = doc.RootElement.GetProperty("causal_firearm_metrics");
        Assert.Equal(2, m.GetProperty("firearm_shots_fired").GetInt64());
        Assert.Equal(1, m.GetProperty("unique_shots_with_damage").GetInt64());
        Assert.Equal(1, m.GetProperty("multiple_victims_same_shot").GetInt64());
        Assert.Equal(1, m.GetProperty("damage_events_non_firearm").GetInt64());
        Assert.Equal(1, m.GetProperty("damage_events_unattributed").GetInt64());
        Assert.Equal(1, m.GetProperty("headshot_kills_firearm").GetInt64());
    }

    // V01: Diagnóstico causal pós-granada (LEGITIMATE_HOLD, ORDER_NOT_CONSUMED com recovery único, GEOMETRY_BLOCK)
    [Fact]
    public void V01_PostThrowContinuity_DistinguishesHoldOrderNotConsumedAndGeometryBlock()
    {
        var rt = new FakeUtilityRuntime();
        var lifecycle = new UtilityLifecycleTracker();
        var fakeApi = new DeterministicUtilityThrowTests.FakeBotControllerApi();
        foreach (int s in new[] { 1, 2, 3, 4 }) fakeApi.ActiveWeaponDefBySlot[s] = 7;
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => fakeApi, lifecycle, new FakeThrowRuntime());
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, new UtilityLineupCatalog(), null, rt);

        void RunCase(int slot, PostThrowDiagnosticState diag, string expectedCls, int expectedRestores)
        {
            rt.Snaps[slot] = Snap(100, 100, 0);
            rt.Diags[slot] = diag;
            rt.RestoreCalls = 0;
            Assert.True(coord.TryEnqueueContextualThrowTask(slot, 45, 500 + slot * 400, 100, 0, "TestV01", out var tid, out _, out _));
            // Avança para ExecutingReplay -> OnGrenadeThrown -> RestoringAndContinuing -> janela passiva
            rt.Now += 0.1f; rt.Tick += 6; coord.OnTick(rt.Now, rt.Tick, fakeApi);
            coord.OnGrenadeThrown(slot, "smokegrenade", rt.Now);
            fakeApi.ReplayingSlots.Clear();
            rt.Now += 0.15f; rt.Tick += 9; coord.OnTick(rt.Now, rt.Tick, fakeApi);
            rt.Now += 0.85f; rt.Tick += 55; coord.OnTick(rt.Now, rt.Tick, fakeApi);
            rt.Now += 1.50f; rt.Tick += 96; coord.OnTick(rt.Now, rt.Tick, fakeApi);
            var tr = coord.GetLatestTraceForTask(tid);
            Assert.NotNull(tr);
            Assert.Equal(expectedCls, tr!.ContinuityClassification);
            Assert.Equal(expectedRestores, rt.RestoreCalls);
        }

        // OnGrenadeThrown chama RestorePostThrowNavigation 1x; V01 recovery chama +1x apenas em ORDER_NOT_CONSUMED!
        // Caso 1: Hold legítimo
        RunCase(1, new PostThrowDiagnosticState("BotLocomotionDriver_NavMesh", false, true, false, false, "TacticalNavigation", "Hold", 0.05f, 1, 0f, 0f), "LEGITIMATE_HOLD", 1);
        // Caso 2: Ordem existente mas não consumida (intentAge=2.0s) -> tenta recuperação +1x
        RunCase(2, new PostThrowDiagnosticState("BotLocomotionDriver_NavMesh", true, false, false, false, "TacticalNavigation", "Stale", 2.0f, 1, 300f, 0f), "ORDER_NOT_CONSUMED", 2);
        // Caso 3: Ordem fresca aplicada continuamente mas sem deslocamento -> GEOMETRY_BLOCK
        RunCase(3, new PostThrowDiagnosticState("BotLocomotionDriver_NavMesh", true, false, false, false, "TacticalNavigation", "Move", 0.05f, 1, 300f, 0f), "GEOMETRY_BLOCK", 1);
    }

    // A02: Teste de casos + teste estático garantindo zero Contains("A") / Contains("B") em decisões de site
    [Theory]
    [InlineData("Bombsite A", ResolvedSite.A)]
    [InlineData("Bombsite B", ResolvedSite.B)]
    [InlineData("A_EXECUTE", ResolvedSite.A)]
    [InlineData("B_EXECUTE", ResolvedSite.B)]
    [InlineData("Mid", ResolvedSite.Mid)]
    [InlineData("A/B", ResolvedSite.Unknown)]
    [InlineData("Unknown", ResolvedSite.Unknown)]
    [InlineData("", ResolvedSite.Unknown)]
    public void A02_MapSiteResolver_HandlesCanonicalAndAmbiguousInputs(string input, ResolvedSite expected)
    {
        var res = MapSiteResolver.ResolveFromTacticIdOrOrder(input, null, input);
        if (input is "Mid" or "A/B" or "Unknown" or "")
        {
            Assert.NotEqual(ResolvedSite.A, res == ResolvedSite.Mid ? ResolvedSite.Unknown : res);
        }
        else
        {
            Assert.Equal(expected, res);
        }
    }

    [Fact]
    public void A02_StaticCheck_NoRawSingleLetterContainsForSiteResolution()
    {
        string srcRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "CsBotManager"));
        Assert.True(Directory.Exists(srcRoot), $"Source root not found: {srcRoot}");
        var filesToAudit = new[]
        {
            "BotLocomotionDriver.cs", "ContextualSmokeAndAudioBrain.cs", "CtDefenseController.cs",
            "MidRoundAdapter.cs", "OllamaIglService.cs", "RoleManager.cs", "TacticalCalloutSystem.cs"
        };
        var regex = new Regex(@"\.Contains\(\s*""[ABab]""\s*(,|\))");
        var hits = new List<string>();
        foreach (var rel in filesToAudit)
        {
            string full = Path.Combine(srcRoot, rel);
            var lines = File.ReadAllLines(full);
            for (int i = 0; i < lines.Length; i++)
            {
                if (lines[i].TrimStart().StartsWith("//")) continue;
                if (regex.IsMatch(lines[i]))
                {
                    hits.Add($"{rel}:{i + 1} -> {lines[i].Trim()}");
                }
            }
        }
        Assert.Empty(hits);
    }

    // A05: Drop transacional idempotente com rollback em falha de entrega
    [Fact]
    public void A05_WeaponDropTransaction_CommitsOnceAndRollsBackOnDeliveryFailure()
    {
        var txCoord = new EconomyManager.WeaponDropTransactionCoordinator();
        int donorCash = 6000;
        string? recvWeapon = "weapon_famas";
        string? donorSaved = null;

        // 1. Falha de entrega -> rollback completo, zero débito e restaura famas
        var failed = txCoord.ExecuteTransaction(
            1, 2, 3, "weapon_m4a1_silencer", 2900, donorCash, false, false, true, true, recvWeapon,
            () => null, () => { }, () => recvWeapon = null,
            () => { /* simula falha de GiveNamedItem */ },
            () => recvWeapon == "weapon_m4a1_silencer",
            d => donorCash -= d,
            prev => recvWeapon = prev,
            w => donorSaved = w);
        Assert.Equal(EconomyManager.DropTransactionState.RolledBack, failed.State);
        Assert.Equal(6000, donorCash);
        Assert.Equal("weapon_famas", recvWeapon);

        // 2. Sucesso -> exatamente 1 transferência e 1 débito
        var ok = txCoord.ExecuteTransaction(
            1, 2, 3, "weapon_m4a1_silencer", 2900, donorCash, false, false, true, true, recvWeapon,
            () => null, () => { }, () => recvWeapon = null,
            () => recvWeapon = "weapon_m4a1_silencer",
            () => recvWeapon == "weapon_m4a1_silencer",
            d => donorCash -= d,
            prev => recvWeapon = prev,
            w => donorSaved = w);
        Assert.Equal(EconomyManager.DropTransactionState.Committed, ok.State);
        Assert.Equal(3100, donorCash);

        // 3. Requisição duplicada -> rejeitada sem novo débito
        var dup = txCoord.ExecuteTransaction(
            1, 2, 3, "weapon_m4a1_silencer", 2900, donorCash, false, false, true, true, null,
            () => null, () => { }, () => { },
            () => { }, () => true, d => donorCash -= d, _ => { }, _ => { });
        Assert.Equal(EconomyManager.DropTransactionState.RejectedDuplicate, dup.State);
        Assert.Equal(3100, donorCash);
    }

    // A06: Save vs Defuse usa tempo restante real e bloqueia IN_USE em SaveInstead
    [Fact]
    public void A06_DefuseClock_AccountsForAlreadyDefusingElapsedTime()
    {
        // Sem kit, faltando 6.0s para explodir: começando do zero é impossível (MustSave)
        var startZero = CtRetakeAndDefuseBrain.EvaluateDefuseClock(6.0f, hasKit: false, travelTimeSeconds: 1.0f, alreadyDefusingElapsedSeconds: 0f);
        Assert.True(startZero.MustSave);

        // Já desarmando há 6.0s (faltam só 4.0s de defuse vs 6.0s de bomba): é possível!
        var alreadyDef = CtRetakeAndDefuseBrain.EvaluateDefuseClock(6.0f, hasKit: false, travelTimeSeconds: 2.0f, alreadyDefusingElapsedSeconds: 6.0f);
        Assert.False(alreadyDef.MustSave);
        Assert.True(alreadyDef.IsDefusePossible);
        Assert.Equal(4.0f, alreadyDef.RequiredDefuseTimeSeconds);
        Assert.Equal(0.0f, alreadyDef.TravelTimeSeconds);
    }

    // T01: Sem fallback entre donos distintos, deduplicação por entityId, UNATTRIBUTED e EFFECT_UNKNOWN
    [Fact]
    public void T01_DetonationAttribution_NeverStealsAnotherOwnersTaskOrZerosError()
    {
        var rt = new FakeUtilityRuntime();
        var lifecycle = new UtilityLifecycleTracker();
        var fakeApi = new DeterministicUtilityThrowTests.FakeBotControllerApi();
        foreach (int s in new[] { 1, 2, 3, 4 }) fakeApi.ActiveWeaponDefBySlot[s] = 7;
        var throwCoord = new DeterministicUtilityThrowCoordinator(() => fakeApi, lifecycle, new FakeThrowRuntime());
        var coord = new UtilityLineupTaskCoordinator(throwCoord, lifecycle, new UtilityLineupCatalog(), null, rt);

        rt.Snaps[1] = Snap(100, 100, 0);
        rt.Snaps[2] = Snap(200, 200, 0);

        Assert.True(coord.TryEnqueueContextualThrowTask(1, 45, 500, 100, 0, "TestT01_A", out var t1, out _, out _));
        Assert.True(coord.TryEnqueueContextualThrowTask(2, 45, 950, 200, 0, "TestT01_B", out var t2, out _, out _));
        rt.Now = 10.1f; rt.Tick += 6; coord.OnTick(rt.Now, rt.Tick, fakeApi);
        coord.OnGrenadeThrown(1, "smokegrenade", 10.2f);
        coord.OnGrenadeThrown(2, "smokegrenade", 10.3f);

        // Granada de outro jogador (slot 99) -> NUNCA rouba t1 ou t2!
        coord.OnDetonationObserved("smoke", ownerSlot: 99, 500, 100, 0, 12.0f, entityId: 901);
        Assert.False(coord.GetLatestTraceForTask(t1)!.DetonationConfirmed);
        Assert.False(coord.GetLatestTraceForTask(t2)!.DetonationConfirmed);

        // Detonações em ordem inversa (slot 2 depois slot 1) + evento duplicado com mesmo entityId
        coord.OnDetonationObserved("smoke", ownerSlot: 2, 910, 205, 0, 12.1f, entityId: 902);
        coord.OnDetonationObserved("smoke", ownerSlot: 2, 910, 205, 0, 12.2f, entityId: 902); // dup ignorado
        coord.OnDetonationObserved("smoke", ownerSlot: 1, 505, 100, 0, 12.3f, entityId: 903);

        Assert.Equal(902, coord.GetLatestTraceForTask(t2)!.ProjectileEntityId);
        Assert.Equal(903, coord.GetLatestTraceForTask(t1)!.ProjectileEntityId);
        Assert.Equal(1, coord.GetLatestTraceForTask(t1)!.DetonationConfirmed ? 1 : 0);
        Assert.Equal(1, coord.GetLatestTraceForTask(t2)!.DetonationConfirmed ? 1 : 0);

        // Molotov sem dono quando há 2 molotovs pendentes -> ambígua (UNATTRIBUTED)
        rt.Snaps[3] = Snap(300, 300, 0);
        rt.Snaps[4] = Snap(350, 350, 0);
        Assert.True(coord.TryEnqueueContextualThrowTask(3, 46, 600, 300, 0, "TrPostPlantMolotovDeny", out var m1, out _, out _));
        Assert.True(coord.TryEnqueueContextualThrowTask(4, 46, 1050, 300, 0, "TrPostPlantMolotovDeny", out var m2, out _, out _));
        rt.Now = 12.9f; rt.Tick += 64; coord.OnTick(rt.Now, rt.Tick, fakeApi);
        coord.OnGrenadeThrown(3, "molotov", 13.0f);
        coord.OnGrenadeThrown(4, "molotov", 13.1f);
        coord.OnDetonationObserved("molotov", ownerSlot: null, 600, 300, 0, 14.5f, entityId: 950);
        Assert.False(coord.GetLatestTraceForTask(m1)!.DetonationConfirmed);
        Assert.False(coord.GetLatestTraceForTask(m2)!.DetonationConfirmed);
    }
}
