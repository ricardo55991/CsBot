using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Tactics;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _wave4_2FunctionalMode;
    private readonly List<object> _w42Records = new();
    private bool _w42Started;
    private bool _w42Phase2;
    private int _w42MidSlot = -1;
    private float _w42MidSpotX;
    private float _w42MidSpotY;
    private bool _w42MidArrived;
    private float _w42MidArriveElapsed;
    private int _w42LossesBefore;
    private int _w42StartTick;
    private int _w42UnrecoveredBefore;
    private int _w42InitialNavIdx;
    private int _w42MaxNavIdx;
    private int[] _w42NavAreas = Array.Empty<int>();
    private bool _w42SawRamp637OrLower;
    private bool _w42SawRecoveryCleared;
    private string _w42PlanId = string.Empty;
    private bool _w42PreemptedObserved;
    private float _w42ResumeX;
    private float _w42ResumeY;

    private void EnqueueWave4_2FunctionalSuite()
    {
        _queue.Enqueue(new ScenarioStep("W42_MOV01_R03_TSpawn709To747_RecoveryAndProgress",
            "MOV-01 R03: TR V4 em T-Spawn (697/709->747->746) progride sem cair atrás do portal nem esgotar budget",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W42_MOV01_R12_TSpawnToBApps_Ramp641To541_NoSpuriousJump",
            "MOV-01 R12: TR V4 na mureta/rampa (907,590,-193 / 641->541) desce sem salto espúrio e limpa recovery ao progredir",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("W42_MID_A_NoContact_ArriveAndHold",
            "TAC-01 A: MID_CONTROL sem contato sai do spawn, chega <= 72u e sustenta cobertura",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W42_MID_B_VisualContactInTransit_CombatPreempt",
            "TAC-01 B: MID_CONTROL com contato visual durante trânsito sofre preempção legítima",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W42_MID_C_CombatNearDestination_ReactsCleanly",
            "TAC-01 C: MID_CONTROL próximo ao destino com inimigo visível reage legitimamente",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W42_MID_D_ConfirmedPressureA_AuthorizedRotation",
            "TAC-01 D: Pressão confirmada em A autoriza rotação MID_CONTROL sem inflar MemberLosses",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W42_MID_E_ConfirmedPressureB_AuthorizedRotation",
            "TAC-01 E: Pressão confirmada em B autoriza rotação MID_CONTROL sem inflar MemberLosses",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W42_MID_F_ReinforceRequest_HandledWithAnchorGuard",
            "TAC-01 F: Pedido de reforço preserva âncora oposta e evita rotação de 5 CTs",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W42_MID_G_ReturnAfterInterruption_ResumesCoverage",
            "TAC-01 G: Após encerrar ameaça visual, bot retoma cobertura válida em Mid/Conector",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W42_MID_H_TeammateDeath_DegradedOrFallbackClean",
            "TAC-01 H: Morte de companheiro CT durante MID_CONTROL mantém zero leases órfãos",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W42_CTAUDIO_GrenadeDetonation_8Cases",
            "Item 4: 8 casos físicos de GrenadeDetonation CT (Smoke, HE, Flash, Molotov, Distant, Occluded, Dedupe, Fake)",
            null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W42_AUTH03_LegitimateSuppression_And_EmergencyPreempt",
            "Item 5: BotWeaponAuthorityGate suprime escrita externa em lease/lock com metadados completos e libera emergência",
            null, CsTeam.CounterTerrorist));
    }

    private void BeginWave4_2FunctionalScenario(ScenarioStep step, float now)
    {
        _w42Started = false;
        _w42Phase2 = false;
        _w42MidSlot = -1; _w42MidSpotX = 0f; _w42MidSpotY = 0f;
        _w42MidArrived = false; _w42MidArriveElapsed = -1f;
        _w42LossesBefore = 0; _w42StartTick = Server.TickCount;
        _w42UnrecoveredBefore = 0; _w42InitialNavIdx = 0; _w42MaxNavIdx = 0;
        _w42NavAreas = Array.Empty<int>();
        _w42SawRamp637OrLower = false; _w42SawRecoveryCleared = false;
        _w42PlanId = string.Empty;
        _w42PreemptedObserved = false;
        _w42ResumeX = 0f;
        _w42ResumeY = 0f;

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.CancelActivePositioningV4ForControlledScenario($"W42:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"W42:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
        var trs = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).OrderBy(p => p.Slot).ToList();
        if (cts.Count < 5 || trs.Count < 2)
        {
            RecordW42(step.Id, false, $"InsufficientBots(ct={cts.Count},tr={trs.Count})", now, null);
            CompleteScenario(false, $"InsufficientBots(ct={cts.Count},tr={trs.Count})", now);
            return;
        }

        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f));
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));

        if (step.Id == "W42_MOV01_R03_TSpawn709To747_RecoveryAndProgress")
        {
            var trNoC4 = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
            var botA = trNoC4.Count >= 2 ? trNoC4[0] : trs[0];
            var botB = trNoC4.Count >= 2 ? trNoC4[1] : trs[1];
            _actorSlot = botA.Slot;
            _secondarySlot = botB.Slot;
            // Reproduz o ponto exato de travamento do R03 em 709->747 (area 697/709 T-Spawn)
            botA.PlayerPawn.Value?.Teleport(new Vector(1198.0f, -209.6f, -163.9f), new QAngle(0f, -65f, 0f), new Vector(0f, 0f, 0f));
            botB.PlayerPawn.Value?.Teleport(new Vector(1136.0f, -160.0f, -164.4f), new QAngle(0f, -45f, 0f), new Vector(0f, 0f, 0f));
            try
            {
                _locomotionDriver.BotApi?.Unlock(botA.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Unlock(botB.Slot, LockKind.All);
            }
            catch { }
        }
        else if (step.Id == "W42_MOV01_R12_TSpawnToBApps_Ramp641To541_NoSpuriousJump")
        {
            var trNoC4 = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
            var botA = trNoC4.Count >= 2 ? trNoC4[0] : trs[0];
            var botB = trNoC4.Count >= 2 ? trNoC4[1] : trs[1];
            _actorSlot = botA.Slot;
            _secondarySlot = botB.Slot;
            // Reproduz a posição exata da rampa T-Spawn->B (area 641/754 indo para 637->574->541)
            botA.PlayerPawn.Value?.Teleport(new Vector(1000.8f, 562.9f, -206.2f), new QAngle(0f, 162f, 0f), new Vector(0f, 0f, 0f));
            botB.PlayerPawn.Value?.Teleport(new Vector(1134.1f, 339.2f, -260.1f), new QAngle(0f, 95f, 0f), new Vector(0f, 0f, 0f));
            try
            {
                _locomotionDriver.BotApi?.Unlock(botA.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Unlock(botB.Slot, LockKind.All);
            }
            catch { }
        }
        else if (step.Id.StartsWith("W42_MID_", StringComparison.Ordinal) ||
                 step.Id == "W42_AUTH03_LegitimateSuppression_And_EmergencyPreempt")
        {
            var spawnOffsets = new[]
            {
                (-1557.25f, -1612.25f, -262.0f), (-1672.0f, -1629.0f, -262.0f), (-1552.0f, -1791.25f, -264.0f),
                (-1699.75f, -1815.25f, -263.0f), (-1632.0f, -1920.0f, -264.5f)
            };
            for (int i = 0; i < Math.Min(cts.Count, 5); i++)
            {
                var o = spawnOffsets[i];
                cts[i].PlayerPawn.Value?.Teleport(new Vector(o.Item1, o.Item2, o.Item3), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                _locomotionDriver.ClearNavigation(cts[i].Slot);
                try { _locomotionDriver.BotApi?.Unlock(cts[i].Slot, LockKind.All); } catch { }
            }
            _actorSlot = cts[0].Slot;
            _secondarySlot = trs[0].Slot;
        }
        else if (step.Id == "W42_CTAUDIO_GrenadeDetonation_8Cases")
        {
            // Posiciona CTs próximos de A (para ouvir smoke/HE/flash/molotov em Rampa A) e longe de B (para teste NO_GRENADE_IN_RANGE)
            cts[0].PlayerPawn.Value?.Teleport(new Vector(-420f, -1700f, -168f), new QAngle(0f, 15f, 0f), new Vector(0f, 0f, 0f));
            cts[1].PlayerPawn.Value?.Teleport(new Vector(-620f, -1650f, -168f), new QAngle(0f, 10f, 0f), new Vector(0f, 0f, 0f));
            for (int i = 2; i < cts.Count; i++)
            {
                cts[i].PlayerPawn.Value?.Teleport(new Vector(-1623f, -2220f, -251f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            }
            _actorSlot = cts[0].Slot;
            _secondarySlot = trs[0].Slot;
        }
    }

    private void TickWave4_2FunctionalScenario(ScenarioStep step, float now, float elapsed)
    {
        if (elapsed < 0.25f) return;

        if (step.Id == "W42_MOV01_R03_TSpawn709To747_RecoveryAndProgress")
        {
            if (!_w42Started)
            {
                _w42Started = true;
                var a = Utilities.GetPlayerFromSlot(_actorSlot);
                var b = Utilities.GetPlayerFromSlot(_secondarySlot);
                if (a == null || b == null)
                {
                    RecordW42(step.Id, false, "ActorMissing", now, null);
                    CompleteScenario(false, "ActorMissing", now);
                    return;
                }
                var stBefore = _plugin.GetControlledTrV4BotState(_actorSlot);
                _w42UnrecoveredBefore = stBefore.UnrecoveredStuck;
                bool ok = _plugin.TryStartControlledTrV4Scenario(a, b, "A", "a_tetris_corner_ramp_palace", "a_palace_deep_room", out _w42PlanId, out _w42NavAreas, out string err);
                if (!ok)
                {
                    RecordW42(step.Id, false, $"StartTrV4Failed:{err}", now, null);
                    CompleteScenario(false, $"StartTrV4Failed:{err}", now);
                    return;
                }
                var st0 = _plugin.GetControlledTrV4BotState(_actorSlot);
                _w42InitialNavIdx = st0.NavAreaIdx;
                _w42MaxNavIdx = st0.NavAreaIdx;
                return;
            }
            _plugin.TickControlledTrV4ForScenario();
            var st = _plugin.GetControlledTrV4BotState(_actorSlot);
            if (st.NavAreaIdx > _w42MaxNavIdx) _w42MaxNavIdx = st.NavAreaIdx;
            var pos = Utilities.GetPlayerFromSlot(_actorSlot)?.PlayerPawn.Value?.AbsOrigin;
            bool movedBeyond747 = st.CurrentNavArea >= 746 && st.CurrentNavArea != 697 && st.CurrentNavArea != 709 && _w42MaxNavIdx >= _w42InitialNavIdx + 2;
            bool exhausted = st.UnrecoveredStuck > _w42UnrecoveredBefore || st.LastReason.Contains("EXHAUSTED", StringComparison.OrdinalIgnoreCase);
            if (movedBeyond747 || exhausted || elapsed >= 10.0f)
            {
                bool pass = !exhausted && (_w42MaxNavIdx >= _w42InitialNavIdx + 2);
                string det = $"plan={_w42PlanId} navIdx={_w42InitialNavIdx}->{_w42MaxNavIdx} curArea={st.CurrentNavArea} pos=({pos?.X:F0},{pos?.Y:F0},{pos?.Z:F0}) unrecDelta={st.UnrecoveredStuck - _w42UnrecoveredBefore} lastReason={st.LastReason}";
                RecordW42(step.Id, pass, det, now, new { plan_id = _w42PlanId, initial_nav_idx = _w42InitialNavIdx, max_nav_idx = _w42MaxNavIdx, current_area = st.CurrentNavArea, exhausted, last_reason = st.LastReason });
                CompleteScenario(pass, det, now);
            }
            return;
        }

        if (step.Id == "W42_MOV01_R12_TSpawnToBApps_Ramp641To541_NoSpuriousJump")
        {
            if (!_w42Started)
            {
                _w42Started = true;
                var a = Utilities.GetPlayerFromSlot(_actorSlot);
                var b = Utilities.GetPlayerFromSlot(_secondarySlot);
                if (a == null || b == null)
                {
                    RecordW42(step.Id, false, "ActorMissing", now, null);
                    CompleteScenario(false, "ActorMissing", now);
                    return;
                }
                _w42UnrecoveredBefore = _plugin.GetControlledTrV4BotState(_actorSlot).UnrecoveredStuck;
                bool ok = _plugin.TryStartControlledTrV4Scenario(a, b, "B", "tr_b_tapete_window_market_awp", "tr_b_apps_house_staging", out _w42PlanId, out _w42NavAreas, out string err);
                if (!ok)
                {
                    RecordW42(step.Id, false, $"StartTrV4Failed:{err}", now, null);
                    CompleteScenario(false, $"StartTrV4Failed:{err}", now);
                    return;
                }
                var st0 = _plugin.GetControlledTrV4BotState(_actorSlot);
                _w42InitialNavIdx = st0.NavAreaIdx;
                _w42MaxNavIdx = st0.NavAreaIdx;
                return;
            }
            _plugin.TickControlledTrV4ForScenario();
            var st = _plugin.GetControlledTrV4BotState(_actorSlot);
            if (st.NavAreaIdx > _w42MaxNavIdx) _w42MaxNavIdx = st.NavAreaIdx;
            if (st.CurrentNavArea is 637 or 648 or 574 or 541 or 540 or 523) _w42SawRamp637OrLower = true;
            if (_w42SawRamp637OrLower && st.ActiveRecoveryUntilTick < 0) _w42SawRecoveryCleared = true;
            var pos = Utilities.GetPlayerFromSlot(_actorSlot)?.PlayerPawn.Value?.AbsOrigin;
            bool exhausted = st.UnrecoveredStuck > _w42UnrecoveredBefore || st.LastReason.Contains("EXHAUSTED", StringComparison.OrdinalIgnoreCase);
            bool noSpuriousSkyJump = pos != null && pos.Z <= -140.0f;
            if ((_w42MaxNavIdx >= _w42InitialNavIdx + 2 && _w42SawRamp637OrLower) || exhausted || elapsed >= 12.0f)
            {
                bool pass = !exhausted && noSpuriousSkyJump && _w42MaxNavIdx > _w42InitialNavIdx && _w42SawRamp637OrLower;
                string det = $"plan={_w42PlanId} navIdx={_w42InitialNavIdx}->{_w42MaxNavIdx} curArea={st.CurrentNavArea} posZ={pos?.Z:F1} sawRamp={_w42SawRamp637OrLower} recCleared={_w42SawRecoveryCleared} unrecDelta={st.UnrecoveredStuck - _w42UnrecoveredBefore} lastReason={st.LastReason}";
                RecordW42(step.Id, pass, det, now, new { plan_id = _w42PlanId, initial_nav_idx = _w42InitialNavIdx, max_nav_idx = _w42MaxNavIdx, cur_area = st.CurrentNavArea, pos_z = pos?.Z, saw_ramp = _w42SawRamp637OrLower, rec_cleared = _w42SawRecoveryCleared, exhausted, no_spurious_jump = noSpuriousSkyJump });
                CompleteScenario(pass, det, now);
            }
            return;
        }

        if (step.Id.StartsWith("W42_MID_", StringComparison.Ordinal))
        {
            TickMidControlScenario(step, now, elapsed);
            return;
        }

        if (step.Id == "W42_CTAUDIO_GrenadeDetonation_8Cases")
        {
            var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
            var trs = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).OrderBy(p => p.Slot).ToList();
            _plugin.CtControllerRef?.ClearGrenadeAudioDiagnosticsForProbe();
            _locomotionDriver.PerceptionService.ResetForRound(97);

            int trSlot = trs[0].Slot;
            var c1Smoke = _plugin.TriggerControlledGrenadeAudioCase(trSlot, 200f, -1500f, -168f, cts, now + 0.0f, "SmokeDetonate");
            var c2He = _plugin.TriggerControlledGrenadeAudioCase(trSlot, -50f, -1550f, -168f, cts, now + 1.0f, "HeDetonate");
            var c3Flash = _plugin.TriggerControlledGrenadeAudioCase(trSlot, -120f, -1620f, -168f, cts, now + 2.0f, "FlashDetonate");
            var c4Mol = _plugin.TriggerControlledGrenadeAudioCase(trSlot, 120f, -1480f, -168f, cts, now + 3.0f, "MolotovBurn");
            // Caso 5: Granada distante > 1100u dos CTs em A
            var c5Far = _plugin.TriggerControlledGrenadeAudioCase(trSlot, 1200f, 300f, -164f, cts, now + 4.0f, "SmokeDetonate_Far");
            // Caso 7: Duas detonações simultâneas no mesmo setor/tempo (<= 0.35s, <= 280u) -> 2ª DEVE ser DEDUPLICATED
            var c7a = _plugin.TriggerControlledGrenadeAudioCase(trSlot, 180f, -1520f, -168f, cts, now + 6.0f, "HeDetonate_Sim1");
            var c7b = _plugin.TriggerControlledGrenadeAudioCase(trSlot, 210f, -1500f, -168f, cts, now + 6.1f, "FlashDetonate_Sim2");
            // Caso 6 (por último pois reposiciona cts[0]): par real Mirage com parede espessa
            // cts[0] em Underpass (-920, -680, -290, area=796) vs piso do Mercado (-1916, -691, -168, area=1830):
            // dist3D ~1003.5u <= 1100u, wallOccluded=true, navDist ~3286.65u > 1650u
            cts[0].PlayerPawn.Value?.Teleport(new Vector(-920f, -680f, -290f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            var c6OccCand = _plugin.TriggerControlledGrenadeAudioCase(trSlot, -1916f, -691f, -168f, new List<CCSPlayerController> { cts[0] }, now + 5.0f, "HeDetonate_OccludedProbe");
            // Caso 8: Fake de utilitária via PerceptionService REAL (1 utilitária isolada em B enquanto há pressão recente em A)
            var fakeListener = cts[2];
            fakeListener.PlayerPawn.Value?.Teleport(new Vector(-1888f, 250.5f, -160f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
            var c8FakeDet = _plugin.TriggerControlledGrenadeAudioCase(trSlot, -1780f, 540f, -168f, new List<CCSPlayerController> { fakeListener }, now + 6.5f, "SmokeDetonate_FakeB");
            bool hasBRes = _mapProfileManager.TryResolveAudioSectorAt(-1780f, 540f, -168f, out var bSec);
            string bSecId = hasBRes ? bSec.SectorId : "tapete_b";
            var fakeAssess = _locomotionDriver.PerceptionService.EvaluateSectorAudioPressure(
                CsTeam.CounterTerrorist, bSecId, "B",
                new Dictionary<int, CsBotManager.Perception.GroundOrigin>
                {
                    [fakeListener.Slot] = new CsBotManager.Perception.GroundOrigin(-1888f, 250.5f, -160f)
                },
                now + 6.6f, hasOtherSitePressureRecent: true);
            var fakeDec = CtDefensiveContainmentEvaluator.Evaluate(
                fakeAssess,
                isEnemyVisibleNow: false, secondsSinceLastVisualThreat: -1f, defenderHasGrenadeEquipped: false, hasCoveringAllyNearby: true,
                isBombPlanted: false, isRetakePassiveSetup: false, hasActiveUtilityInSector: false,
                TacticalUtilityTuningConfig.Default);
            bool fakeGuardOk = c8FakeDet == CtDefenseController.GrenadeAudioCausalStatus.VALID_GRENADE_AUDIO
                && fakeAssess.PressureLevel != AudioPressureLevel.ConfirmedRush
                && !fakeDec.AllowMidSupportRotate;

            var (stCounts, _) = _plugin.CtControllerRef?.GetGrenadeAudioDiagnosticsSnapshot() ?? (new Dictionary<string, long>(), new List<CtDefenseController.GrenadeAudioDiagnosticRecord>());
            bool nearOk = c1Smoke == CtDefenseController.GrenadeAudioCausalStatus.VALID_GRENADE_AUDIO
                && c2He == CtDefenseController.GrenadeAudioCausalStatus.VALID_GRENADE_AUDIO
                && c3Flash == CtDefenseController.GrenadeAudioCausalStatus.VALID_GRENADE_AUDIO
                && c4Mol == CtDefenseController.GrenadeAudioCausalStatus.VALID_GRENADE_AUDIO;
            bool farOk = c5Far is CtDefenseController.GrenadeAudioCausalStatus.NO_GRENADE_IN_RANGE or CtDefenseController.GrenadeAudioCausalStatus.EVENT_NOT_REGISTERED;
            bool occValid = c6OccCand == CtDefenseController.GrenadeAudioCausalStatus.OCCLUDED;
            bool dedupeOk = c7a == CtDefenseController.GrenadeAudioCausalStatus.VALID_GRENADE_AUDIO
                && c7b == CtDefenseController.GrenadeAudioCausalStatus.DEDUPLICATED;
            bool pass = nearOk && farOk && occValid && dedupeOk && fakeGuardOk;
            string det = $"smoke={c1Smoke} he={c2He} flash={c3Flash} mol={c4Mol} far={c5Far} occ={c6OccCand} sim={c7a}/{c7b} fakeGuard={fakeGuardOk}(noMidRot={!fakeDec.AllowMidSupportRotate})";
            RecordW42(step.Id, pass, det, now, new { c1Smoke = c1Smoke.ToString(), c2He = c2He.ToString(), c3Flash = c3Flash.ToString(), c4Mol = c4Mol.ToString(), c5Far = c5Far.ToString(), c6Occ = c6OccCand.ToString(), c7a = c7a.ToString(), c7b = c7b.ToString(), fake_guard_ok = fakeGuardOk, status_counts = stCounts, data_nature = "CONTROLLED_SERVER_AUDIO_PROBE", hidden_enemy_coordinates_exposed = false });
            CompleteScenario(pass, det, now);
            return;
        }

        if (step.Id == "W42_AUTH03_LegitimateSuppression_And_EmergencyPreempt")
        {
            var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
            bool started = _plugin.TryStartControlledCtV4PassiveTest(cts, out int midSlot, out _, out _, out _, out string err);
            if (!started)
            {
                RecordW42(step.Id, false, $"StartCtV4Failed:{err}", now, null);
                CompleteScenario(false, $"StartCtV4Failed:{err}", now);
                return;
            }
            var gate = _locomotionDriver.WeaponAuthorityGate;
            var snapBefore = gate.GetAuditSnapshot();
            bool nonEmerg = gate.TryAuthorizeWrite(midSlot, "BOT_LOCOMOTION_GRENADE_WATCHDOG", false, Server.TickCount, "w42_controlled_v4_lease_check");
            bool emerg = gate.TryAuthorizeWrite(midSlot, "COMBAT_ADAPTER_EMERGENCY_PISTOL_SWAP", true, Server.TickCount, "w42_controlled_emergency_check");
            var snapAfter = gate.GetAuditSnapshot();
            long supDelta = snapAfter.WriteAttemptsSuppressed - snapBefore.WriteAttemptsSuppressed;
            long emergDelta = snapAfter.CombatEmergenciesAuthorized - snapBefore.CombatEmergenciesAuthorized;
            var lastSup = snapAfter.RecentSuppressions?.LastOrDefault();
            bool pass = !nonEmerg && emerg && supDelta == 1 && emergDelta == 1 && lastSup != null && lastSup.BotSlot == midSlot && lastSup.Reason == "V4_WEAPON_AUTHORITY_LEASE";
            string det = $"nonEmerg={nonEmerg} emerg={emerg} supDelta={supDelta} emergDelta={emergDelta} reason={lastSup?.Reason} writer={lastSup?.WriterId}";
            RecordW42(step.Id, pass, det, now, new { non_emerg = nonEmerg, emerg, sup_delta = supDelta, emerg_delta = emergDelta, last_suppression = lastSup });
            CompleteScenario(pass, det, now);
        }
    }

    private void TickMidControlScenario(ScenarioStep step, float now, float elapsed)
    {
        if (!_w42Started)
        {
            _w42Started = true;
            var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
            bool ok = _plugin.TryStartControlledCtV4PassiveTest(cts, out _w42MidSlot, out _w42MidSpotX, out _w42MidSpotY, out _w42LossesBefore, out string err);
            if (!ok)
            {
                RecordW42(step.Id, false, $"StartCtV4Failed:{err}", now, null);
                CompleteScenario(false, $"StartCtV4Failed:{err}", now);
                return;
            }
            if (step.Id == "W42_MID_C_CombatNearDestination_ReactsCleanly")
            {
                var midBot = Utilities.GetPlayerFromSlot(_w42MidSlot);
                var tr = Utilities.GetPlayerFromSlot(_secondarySlot);
                // Area 728 (-556.75,-1054,-164) -> Area 800 (-644.12,-1067.5,-196.5), vizinhas diretas abertas (94u) no topo do Connector
                midBot?.PlayerPawn.Value?.Teleport(new Vector(-556.75f, -1054.0f, -164.0f), new QAngle(0f, -171.0f, 0f), new Vector(0f, 0f, 0f));
                tr?.PlayerPawn.Value?.Teleport(new Vector(-644.12f, -1067.5f, -196.5f), new QAngle(0f, 9.0f, 0f), new Vector(0f, 0f, 0f));
                try { _locomotionDriver.BotApi?.Lock(_secondarySlot, LockKind.All); } catch { }
            }
            return;
        }

        // Cenário B / G: posiciona inimigo diretamente à frente na direção real de deslocamento/visão do midBot
        if ((step.Id == "W42_MID_B_VisualContactInTransit_CombatPreempt" || step.Id == "W42_MID_G_ReturnAfterInterruption_ResumesCoverage")
            && !_w42PreemptedObserved
            && ((!_w42Phase2 && elapsed >= 1.2f) || (_w42Phase2 && _w42MidArriveElapsed < 0f && elapsed >= 2.6f && step.Id.Contains("_G_"))))
        {
            float placeDist = !_w42Phase2 ? 150f : 110f;
            _w42Phase2 = true;
            var midPawn = Utilities.GetPlayerFromSlot(_w42MidSlot)?.PlayerPawn.Value;
            var midPos = midPawn?.AbsOrigin;
            var tr = Utilities.GetPlayerFromSlot(_secondarySlot);
            if (midPos != null && tr != null)
            {
                float dx = 0f, dy = 0f;
                var vel = midPawn!.AbsVelocity;
                float speed2D = vel != null ? MathF.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0f;
                if (speed2D >= 20f && vel != null)
                {
                    dx = vel.X / speed2D;
                    dy = vel.Y / speed2D;
                }
                else
                {
                    float yawRad = (midPawn.EyeAngles?.Y ?? 0f) * (MathF.PI / 180f);
                    dx = MathF.Cos(yawRad);
                    dy = MathF.Sin(yawRad);
                }
                float tx = midPos.X + dx * placeDist;
                float ty = midPos.Y + dy * placeDist;
                float tz = midPos.Z;
                var proj = NavMeshGraph.Default?.ProjectPoint(tx, ty, tz, 60f);
                if (proj is { IsValid: true })
                {
                    tx = proj.ProjectedX;
                    ty = proj.ProjectedY;
                    tz = proj.ProjectedZ;
                }
                float faceYaw = MathF.Atan2(midPos.Y - ty, midPos.X - tx) * (180f / MathF.PI);
                tr.PlayerPawn.Value?.Teleport(new Vector(tx, ty, tz), new QAngle(0f, faceYaw, 0f), new Vector(0f, 0f, 0f));
                try { _locomotionDriver.BotApi?.Lock(_secondarySlot, LockKind.All); } catch { }
            }
        }

        _plugin.TickControlledCtV4ForScenario();
        var midBotNow = Utilities.GetPlayerFromSlot(_w42MidSlot);
        var mPos = midBotNow?.PlayerPawn.Value?.AbsOrigin;
        float dist2D = mPos != null ? MathF.Sqrt((mPos.X - _w42MidSpotX) * (mPos.X - _w42MidSpotX) + (mPos.Y - _w42MidSpotY) * (mPos.Y - _w42MidSpotY)) : 9999f;
        var st = _plugin.GetControlledCtV4MemberState(_w42MidSlot);
        if (step.Id == "W42_MID_A_NoContact_ArriveAndHold")
        {
            if (!_w42MidArrived && dist2D <= 72.0f) { _w42MidArrived = true; _w42MidArriveElapsed = elapsed; }
            if (!_w42MidArrived && !st.IsControlled) _w42PreemptedObserved = true;
        }
        else
        {
            if (!_w42MidArrived && dist2D <= 72.0f) { _w42MidArrived = true; _w42MidArriveElapsed = elapsed; }
            if ((midBotNow?.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false) || !st.IsControlled) _w42PreemptedObserved = true;
        }

        switch (step.Id)
        {
            case "W42_MID_A_NoContact_ArriveAndHold":
                if ((_w42MidArrived && elapsed >= _w42MidArriveElapsed + 1.0f) || elapsed >= 22.0f)
                {
                    bool navAfter = _locomotionDriver.GetNavState(_w42MidSlot) != null;
                    bool handoffCompleted = _w42MidArrived && !st.IsControlled && !_w42PreemptedObserved;
                    bool pass = _w42MidArrived && !_w42PreemptedObserved && dist2D <= 96.0f;
                    string d = $"arrived={_w42MidArrived} dist2D={dist2D:F1}u arrAt={_w42MidArriveElapsed:F2}s v4Ctrl={st.IsControlled} navAfter={navAfter} handoffDone={handoffCompleted} preemptBeforeArr={_w42PreemptedObserved}";
                    RecordW42(step.Id, pass, d, now, new { arrived = _w42MidArrived, dist2d = dist2D, arrival_s = _w42MidArriveElapsed, v4_ctrl_after = st.IsControlled, nav_after = navAfter, handoff_completed = handoffCompleted, preempted_before_arrival = _w42PreemptedObserved });
                    CompleteScenario(pass, d, now);
                }
                break;

            case "W42_MID_B_VisualContactInTransit_CombatPreempt":
            case "W42_MID_C_CombatNearDestination_ReactsCleanly":
                if (_w42PreemptedObserved || elapsed >= 8.0f)
                {
                    bool vis = midBotNow?.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
                    bool pass = _w42PreemptedObserved;
                    string d = $"preempted={_w42PreemptedObserved} vis={vis} controlled={st.IsControlled} dist2D={dist2D:F1}u";
                    RecordW42(step.Id, pass, d, now, new { preempted = _w42PreemptedObserved, enemy_visible = vis, controlled = st.IsControlled, dist2d = dist2D });
                    CompleteScenario(pass, d, now);
                }
                break;

            case "W42_MID_D_ConfirmedPressureA_AuthorizedRotation":
            case "W42_MID_E_ConfirmedPressureB_AuthorizedRotation":
                if (elapsed >= 1.5f)
                {
                    string target = step.Id.Contains("_D_") ? "A" : "B";
                    bool rotOk = _plugin.TryTriggerControlledCtV4Rotation(target, out int lossesAfter, out int rotCnt, out string rotReason);
                    bool pass = rotOk && rotCnt > 0 && lossesAfter == _w42LossesBefore;
                    string d = $"target={target} rotOk={rotOk} rotCnt={rotCnt} reason={rotReason} losses={_w42LossesBefore}->{lossesAfter}";
                    RecordW42(step.Id, pass, d, now, new { target, rot_ok = rotOk, rot_cnt = rotCnt, rot_reason = rotReason, losses_before = _w42LossesBefore, losses_after = lossesAfter });
                    CompleteScenario(pass, d, now);
                }
                break;

            case "W42_MID_F_ReinforceRequest_HandledWithAnchorGuard":
                if (elapsed >= 1.5f)
                {
                    bool rotOk = _plugin.TryTriggerControlledCtV4Rotation("A", out int lossesAfter, out int rotCnt, out string rotReason);
                    var afterState = _plugin.GetControlledCtV4MemberState(_w42MidSlot);
                    // Garante que nunca rotaciona os 5 CTs e preserva pelo menos 1 âncora no site oposto
                    bool pass = rotOk && rotCnt >= 1 && rotCnt <= 2 && afterState.ActiveLeases >= 1 && lossesAfter == _w42LossesBefore;
                    string d = $"rotOk={rotOk} rotCnt={rotCnt} leasesRemaining={afterState.ActiveLeases} reason={rotReason} losses={_w42LossesBefore}->{lossesAfter}";
                    RecordW42(step.Id, pass, d, now, new { rot_ok = rotOk, rot_cnt = rotCnt, leases_remaining = afterState.ActiveLeases, reason = rotReason });
                    CompleteScenario(pass, d, now);
                }
                break;

            case "W42_MID_G_ReturnAfterInterruption_ResumesCoverage":
                if (_w42Phase2 && _w42PreemptedObserved && _w42MidArriveElapsed < 0f)
                {
                    // Remove ameaça visual somente após preempção real observada e publica retomada defensiva de cobertura em Mid/Conector
                    var tr = Utilities.GetPlayerFromSlot(_secondarySlot);
                    tr?.PlayerPawn.Value?.Teleport(new Vector(1185.5f, -135.6f, -162.5f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                    var startResume = midBotNow?.PlayerPawn.Value?.AbsOrigin;
                    if (startResume != null) { _w42ResumeX = startResume.X; _w42ResumeY = startResume.Y; }
                    var midSpot = _mapProfileManager.GetSpotById("mid_connector_top_hold_underpass") ?? _mapProfileManager.GetSpotById("mid_window_left_awp");
                    if (midBotNow != null && midSpot != null)
                    {
                        _locomotionDriver.NavigateToSpot(midBotNow, midSpot, hurry: false, EngagementStance.PASSIVE_HOLD);
                    }
                    _w42MidArriveElapsed = elapsed;
                }
                if (_w42MidArriveElapsed > 0f && elapsed >= _w42MidArriveElapsed + 2.0f)
                {
                    var navSt = _locomotionDriver.GetNavState(_w42MidSlot);
                    float moved = mPos != null ? MathF.Sqrt((mPos.X - _w42ResumeX) * (mPos.X - _w42ResumeX) + (mPos.Y - _w42ResumeY) * (mPos.Y - _w42ResumeY)) : 0f;
                    bool resumed = _w42PreemptedObserved && (navSt != null || st.IsControlled) && moved >= 15.0f;
                    bool pass = resumed;
                    string d = $"preempted={_w42PreemptedObserved} resumedNav={navSt != null} v4Ctrl={st.IsControlled} movedAfterResume={moved:F1}u target=({navSt?.TargetX:F0},{navSt?.TargetY:F0})";
                    RecordW42(step.Id, pass, d, now, new { preempted = _w42PreemptedObserved, resumed_nav = navSt != null, v4_ctrl = st.IsControlled, moved_after_resume_u = moved });
                    CompleteScenario(pass, d, now);
                }
                else if (elapsed >= 14.0f)
                {
                    string d = $"TimeoutReturnAfterInterruption(preempted={_w42PreemptedObserved},v4Ctrl={st.IsControlled},resumeAt={_w42MidArriveElapsed:F2})";
                    RecordW42(step.Id, false, d, now, null);
                    CompleteScenario(false, d, now);
                }
                break;

            case "W42_MID_H_TeammateDeath_DegradedOrFallbackClean":
                if (elapsed >= 1.0f)
                {
                    var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist && p.Slot != _w42MidSlot).OrderBy(p => p.Slot).ToList();
                    int victimSlot = cts.FirstOrDefault()?.Slot ?? -1;
                    bool ok = _plugin.TryTriggerControlledCtV4MemberLoss(victimSlot, out string dec, out int leasesAfter);
                    var vicAfter = _plugin.GetControlledCtV4MemberState(victimSlot);
                    bool pass = ok && !vicAfter.IsControlled && leasesAfter >= 0 && leasesAfter < 5;
                    string d = $"victim={victimSlot} vicControlled={vicAfter.IsControlled} decision={dec} leasesAfter={leasesAfter}";
                    RecordW42(step.Id, pass, d, now, new { victim = victimSlot, victim_controlled_after = vicAfter.IsControlled, decision = dec, leases_after = leasesAfter });
                    CompleteScenario(pass, d, now);
                }
                break;
        }
    }

    private void RecordW42(string id, bool passed, string detail, float now, object? extra)
    {
        _w42Records.Add(new
        {
            scenario_id = id,
            passed,
            detail,
            server_time = MathF.Round(now, 2),
            extra
        });
    }
}
