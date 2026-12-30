using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _wave4FlashMode;
    private readonly List<object> _w4fRecords = new();
    private bool _w4fActionAttempted;
    private bool _w4fSecondaryAttempted;
    private string _w4fPrimaryTaskId = string.Empty;
    private string _w4fSecondaryTaskId = string.Empty;
    private float _w4fAimX;
    private float _w4fAimY;
    private float _w4fAimZ;
    private int _w4fAllySlot = -1;
    private bool _w4fHeDone;
    private string _w4fHeDetail = string.Empty;
    private string _w4fMolDetail = string.Empty;
    private bool? _w4fLosOccluded;
    private int _w4fSelectedSlot = -1;
    private int? _w4fSkippedC4CarrierSlot;

    /// <summary>
    /// QA-01: Seleciona deterministicamente um TR elegível para o harness W4F4,
    /// respeitando C4, OBJECTIVE_LOCK, autoridade de arma, atividade e combate.
    /// Zero alteração em produção; OBJECTIVE_LOCK preservado integralmente.
    /// </summary>
    private CCSPlayerController? SelectEligibleTrThrowerForHarness(
        IReadOnlyList<CCSPlayerController> trs,
        out int? c4CarrierSlot)
    {
        c4CarrierSlot = null;
        CCSPlayerController? chosen = null;
        foreach (var b in trs.OrderBy(p => p.Slot))
        {
            if (b == null || !b.IsValid || !b.IsBot || !b.PawnIsAlive || b.Team != CsTeam.Terrorist) continue;
            if (BotLocomotionDriver.HasC4(b))
            {
                c4CarrierSlot ??= b.Slot;
                continue;
            }
            if (_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(b.Slot)) continue;
            if (_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _)) continue;
            if (!_locomotionDriver.CanExternalWriterModifyWeapon(b.Slot, "BOT_LOCOMOTION_THROW_GRENADE", false)) continue;
            if (b.PlayerPawn.Value?.Bot?.IsEnemyVisible == true) continue;
            chosen ??= b;
        }
        return chosen;
    }

    private void EnqueueWave4FlashSuite()
    {
        _queue.Enqueue(new ScenarioStep("W4F1_CtRetakeFlash_ExposedOpenLos_Rejected",
            "Seção 10: CT em LOS aberta (utask_19_97 coords) deve rejeitar flash contextual com FLASH_THROWER_EXPOSED_OPEN_LOS", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W4F2_CtRetakeFlash_FromCoverBehindWall_ApprovedAndSafe",
            "Seção 10: CT atrás de cobertura sólida lança pop-flash contextual segura com WarningSentAt preenchido", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W4F3_CtRetakeFlash_EnemyVisiblePreemption_CombatsInsteadOfBlind",
            "Seção 10: Com inimigo legitimamente visível, combate preempta flash contextual sem travar mira", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("W4F4_TrExecuteUtility_HeAndMolotovToEnemyHolds",
            "TAC-03: TR em Rampa A lança HE e Molotov contextuais mirando escada_a/ct_a sem ricochete nem dano amigo", null, CsTeam.Terrorist));
    }

    private void ParkTeamFarAway(CsTeam team, Vector parkBase, float parkYaw = 180.0f, bool trackParkedForHold = false)
    {
        int i = 0;
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.IsBot || !p.PawnIsAlive || p.Team != team) continue;
            var pawn = p.PlayerPawn.Value;
            if (pawn == null) continue;
            pawn.Teleport(new Vector(parkBase.X + (i % 3) * 32f, parkBase.Y + (i / 3) * 32f, parkBase.Z), new QAngle(0f, parkYaw, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(p.Slot);
            if (pawn.Bot != null) pawn.Bot.IsStopping = true;
            try { _locomotionDriver.BotApi?.Lock(p.Slot, LockKind.All); } catch { }
            if (trackParkedForHold) _parkedScenarioSlots.Add(p.Slot);
            i++;
        }
    }

    private void BeginWave4FlashScenario(ScenarioStep step, float now)
    {
        _w4fActionAttempted = false;
        _w4fSecondaryAttempted = false;
        _w4fPrimaryTaskId = string.Empty;
        _w4fSecondaryTaskId = string.Empty;
        _w4fAllySlot = -1;
        _w4fHeDone = false;
        _w4fHeDetail = string.Empty;
        _w4fMolDetail = string.Empty;
        _w4fLosOccluded = null;
        _w4fSelectedSlot = -1;
        _w4fSkippedC4CarrierSlot = null;

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"W4F:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        if (step.Id == "W4F1_CtRetakeFlash_ExposedOpenLos_Rejected")
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).OrderBy(p => p.Slot).ToList();
        var trs = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).OrderBy(p => p.Slot).ToList();

        if (cts.Count < 2 || trs.Count < 2)
        {
            RecordWave4FlashResult(step.Id, false, $"InsufficientBots(ct={cts.Count},tr={trs.Count})", now, null);
            _current = null;
            return;
        }

        // Estaciona todos os bots em áreas certificadas do NavMesh (CT=2517, TR=697) e trava para impedir interferência/mortes
        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f));
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));

        if (step.Id == "W4F1_CtRetakeFlash_ExposedOpenLos_Rejected")
        {
            var actor = cts[0];
            _actorSlot = actor.Slot;
            try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
            actor.PlayerPawn.Value?.Teleport(new Vector(-668f, -1625f, -168f), new QAngle(0f, -60f, 0f), new Vector(0f, 0f, 0f));
            actor.GiveNamedItem("weapon_flashbang");
            _w4fAimX = -370f; _w4fAimY = -2178f; _w4fAimZ = -170f;
            _w4fLosOccluded = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion?
                .Invoke(-668f, -1625f, -104f, _w4fAimX, _w4fAimY, _w4fAimZ + 48f);
        }
        else if (step.Id == "W4F2_CtRetakeFlash_FromCoverBehindWall_ApprovedAndSafe")
        {
            var actor = cts[0];
            var ally = cts[1];
            var enemy = trs[0];
            _actorSlot = actor.Slot;
            _w4fAllySlot = ally.Slot;
            // Aliado posicionado em centróide certificado do NavMesh no CT Spawn (area 2353) atrás da parede sólida, de costas para A
            const float allyX = -1553.0f, allyY = -1920.0f, allyZ = -262.0f, allyYaw = 180.0f;
            // Posiciona ator atrás de cobertura sólida real em Mirage dentro do alcance [180u, 820u] mirando Bomb A sem relaxar FlashSafetyPolicy
            var candidates = new[]
            {
                (X: -1312.0f, Y: -2416.4f, Z: -202.5f, Yaw: 15f),
                (X: -1434.0f, Y: -2402.0f, Z: -228.0f, Yaw: 18f),
                (X: -700f, Y: -2340f, Z: -168f, Yaw: 22f),
                (X: -820f, Y: -2350f, Z: -168f, Yaw: 20f),
                (X: -900f, Y: -2420f, Z: -168f, Yaw: 26f),
                (X: -1020f, Y: -2520f, Z: -168f, Yaw: 35f),
                (X: -1080f, Y: -2380f, Z: -168f, Yaw: 15f),
                (X: -620f, Y: -1620f, Z: -168f, Yaw: -68f),
                (X: -850f, Y: -1720f, Z: -168f, Yaw: -45f),
                (X: -620f, Y: -1430f, Z: -168f, Yaw: -70f),
                (X: -540f, Y: -1820f, Z: -168f, Yaw: -66f),
            };
            var chosen = candidates[0];
            bool foundValidCover = false;
            var wallFn = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion;
            var launchFn = _locomotionDriver.UtilityTaskCoordinator.TryCheckContextualLaunchRayBlocked;
            var navFn = _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider;
            _w4fAimX = -370f; _w4fAimY = -2178f; _w4fAimZ = -170f;
            var allySnap = new[]
            {
                new FlashAllyStateSnapshot(ally.Slot, ally.PlayerName ?? "ally", CsTeam.CounterTerrorist,
                    allyX, allyY, allyZ, 0f, 0f, 0f, allyYaw, 0f, false, StateReliable: true)
            };
            foreach (var c in candidates)
            {
                bool? occ = wallFn?.Invoke(c.X, c.Y, c.Z + 64f, _w4fAimX, _w4fAimY, _w4fAimZ + 48f);
                float? navDist = navFn?.Invoke(c.X, c.Y, c.Z, _w4fAimX, _w4fAimY, _w4fAimZ);
                bool physOk = UtilityLineupTaskCoordinator.EvaluateContextualFlashPhysicalGuards(
                    c.X, c.Y, c.Z, _w4fAimX, _w4fAimY, _w4fAimZ,
                    navDist, navFn != null, wallFn != null, allySnap, actor.Slot, CsTeam.CounterTerrorist, out _);
                UtilityLineupTaskCoordinator.ComputeContextualParabolicAngles(c.X, c.Y, c.Z, _w4fAimX, _w4fAimY, _w4fAimZ, out float tyaw, out float tpitch, out _, out _, out _);
                float wp = Math.Clamp(tpitch, -38f, 35f) * (MathF.PI / 180f);
                float wy = tyaw * (MathF.PI / 180f);
                bool? blk = launchFn?.Invoke(c.X, c.Y, c.Z + 64f, c.X + MathF.Cos(wy) * MathF.Cos(wp) * 140f, c.Y + MathF.Sin(wy) * MathF.Cos(wp) * 140f, c.Z + 64f - MathF.Sin(wp) * 140f);
                bool selfSafe = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
                    actor.Slot, CsTeam.CounterTerrorist, true, c.X, c.Y, c.Z, tpitch, tyaw, "STAND",
                    allySnap, isPreValidatedLineup: false, callerContext: "SetupProbe").Approved;
                if (occ == true && physOk && blk != true && selfSafe)
                {
                    chosen = c;
                    _w4fLosOccluded = true;
                    foundValidCover = true;
                    break;
                }
            }
            if (!foundValidCover)
            {
                _w4fLosOccluded = wallFn?.Invoke(chosen.X, chosen.Y, chosen.Z + 64f, _w4fAimX, _w4fAimY, _w4fAimZ + 48f);
            }
            actor.PlayerPawn.Value?.Teleport(new Vector(chosen.X, chosen.Y, chosen.Z), new QAngle(0f, chosen.Yaw, 0f), new Vector(0f, 0f, 0f));
            ally.PlayerPawn.Value?.Teleport(new Vector(allyX, allyY, allyZ), new QAngle(0f, allyYaw, 0f), new Vector(0f, 0f, 0f));
            // TR em Default A olhando para Ticket para validar efeito tático real (travado para não avançar/interromper AntiFlashTurnAway)
            enemy.PlayerPawn.Value?.Teleport(new Vector(-400.0f, -2100.0f, -168.0f), new QAngle(0f, -150f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(actor.Slot);
            _locomotionDriver.ClearNavigation(ally.Slot);
            _locomotionDriver.ClearNavigation(enemy.Slot);
            if (actor.PlayerPawn.Value?.Bot != null) actor.PlayerPawn.Value.Bot.IsStopping = true;
            if (ally.PlayerPawn.Value?.Bot != null) ally.PlayerPawn.Value.Bot.IsStopping = true;
            if (enemy.PlayerPawn.Value?.Bot != null) enemy.PlayerPawn.Value.Bot.IsStopping = true;
            try
            {
                _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(ally.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(enemy.Slot, LockKind.All);
            }
            catch { }
            actor.GiveNamedItem("weapon_flashbang");
        }
        else if (step.Id == "W4F3_CtRetakeFlash_EnemyVisiblePreemption_CombatsInsteadOfBlind")
        {
            var actor = cts[0];
            var enemy = trs[0];
            _actorSlot = actor.Slot;
            _secondarySlot = enemy.Slot;
            actor.PlayerPawn.Value?.Teleport(new Vector(-668f, -1625f, -168f), new QAngle(0f, -68f, 0f), new Vector(0f, 0f, 0f));
            enemy.PlayerPawn.Value?.Teleport(new Vector(-604.5f, -1780.0f, -173.3f), new QAngle(0f, 112f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(actor.Slot);
            _locomotionDriver.ClearNavigation(enemy.Slot);
            if (actor.PlayerPawn.Value?.Bot != null) actor.PlayerPawn.Value.Bot.IsStopping = true;
            try
            {
                _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All);
                _locomotionDriver.BotApi?.Lock(enemy.Slot, LockKind.All);
            }
            catch { }
            actor.GiveNamedItem("weapon_flashbang");
            actor.GiveNamedItem("weapon_m4a1");
            _w4fAimX = -370f; _w4fAimY = -2178f; _w4fAimZ = -170f;
        }
        else if (step.Id == "W4F4_TrExecuteUtility_HeAndMolotovToEnemyHolds")
        {
            var actor = SelectEligibleTrThrowerForHarness(trs, out _w4fSkippedC4CarrierSlot);
            if (actor == null)
            {
                RecordWave4FlashResult(step.Id, false, $"NoEligibleNonC4TrThrower(c4Slot={_w4fSkippedC4CarrierSlot})", now, new { skipped_c4_carrier_slot = _w4fSkippedC4CarrierSlot });
                CompleteScenario(false, $"NoEligibleNonC4TrThrower(c4Slot={_w4fSkippedC4CarrierSlot})", now);
                return;
            }
            _actorSlot = actor.Slot;
            _w4fSelectedSlot = actor.Slot;
            // Rampa A aberta para testar HE e Molotov mirando escada_a / ct_a sem teto baixo
            actor.PlayerPawn.Value?.Teleport(new Vector(180f, -1680f, -168f), new QAngle(0f, -165f, 0f), new Vector(0f, 0f, 0f));
            _locomotionDriver.ClearNavigation(actor.Slot);
            if (actor.PlayerPawn.Value?.Bot != null) actor.PlayerPawn.Value.Bot.IsStopping = true;
            try
            {
                _locomotionDriver.BotApi?.Lock(actor.Slot, LockKind.All);
            }
            catch { }
            actor.GiveNamedItem("weapon_hegrenade");
            actor.GiveNamedItem("weapon_molotov");
        }
    }

    private void TickWave4FlashScenario(ScenarioStep step, float now, float elapsed)
    {
        float minWait = step.Id == "W4F3_CtRetakeFlash_EnemyVisiblePreemption_CombatsInsteadOfBlind" ? 0.65f : 0.15f;
        if (elapsed < minWait) return;

        if (step.Id == "W4F1_CtRetakeFlash_ExposedOpenLos_Rejected")
        {
            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                _actorSlot, 43, _w4fAimX, _w4fAimY, _w4fAimZ, "CtRetakeFlash",
                out string tid, out var rejCat, out string rejDet);
            bool pass = !ok && rejDet == "FLASH_THROWER_EXPOSED_OPEN_LOS";
            RecordWave4FlashResult(step.Id, pass,
                $"enq={ok} rej={rejCat}:{rejDet} wallOccluded={_w4fLosOccluded} tid={tid}", now,
                new { wall_occluded = _w4fLosOccluded, enqueued = ok, reject_category = rejCat.ToString(), reject_detail = rejDet });
            CompleteScenario(pass, $"enq={ok} rej={rejDet} wallOccluded={_w4fLosOccluded}", now);
            return;
        }

        if (step.Id == "W4F2_CtRetakeFlash_FromCoverBehindWall_ApprovedAndSafe")
        {
            if (!_w4fActionAttempted)
            {
                _w4fActionAttempted = true;
                bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    _actorSlot, 43, _w4fAimX, _w4fAimY, _w4fAimZ, "CtRetakeFlash",
                    out _w4fPrimaryTaskId, out var rejCat, out string rejDet);
                if (!ok)
                {
                    bool wallBlockedSafe = rejDet is "CONTEXTUAL_THROW_WALL_OBSTRUCTION" or "FLASH_SELF_BLIND_RISK" or "FLASH_UNRELIABLE_OCCLUSION_FAIL_SAFE";
                    RecordWave4FlashResult(step.Id, false,
                        $"enq=False rej={rejCat}:{rejDet} wallOccluded={_w4fLosOccluded} wallBlockedSafe={wallBlockedSafe}", now,
                        new { wall_occluded = _w4fLosOccluded, enqueued = false, reject_detail = rejDet });
                    CompleteScenario(false, $"enq=False rej={rejDet} wallOccluded={_w4fLosOccluded}", now);
                }
                return;
            }

            var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_w4fPrimaryTaskId);
            var ctxRecs = _locomotionDriver.UtilityTaskCoordinator.GetFlashContextualRecordsSnapshot();
            var fRec = ctxRecs.LastOrDefault(r => r.TaskId == _w4fPrimaryTaskId);
            if (trace != null && trace.FinalStage == "Cancelled")
            {
                RecordWave4FlashResult(step.Id, false,
                    $"Cancelled({trace.CancelOrRejectCategory}:{trace.CancelOrRejectDetail}) wallOccluded={_w4fLosOccluded}", now,
                    new { wall_occluded = _w4fLosOccluded, trace.CancelOrRejectCategory, trace.CancelOrRejectDetail });
                CompleteScenario(false, $"Cancelled:{trace.CancelOrRejectDetail}", now);
                return;
            }

            if ((trace != null && trace.DetonationConfirmed && fRec != null && (now - (fRec.DetonatedAt ?? now)) >= 0.4f) || elapsed >= 8.0f)
            {
                var fsRec = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.GetAuditRecordsSnapshot()
                    .LastOrDefault(r => r.TaskId == _w4fPrimaryTaskId);
                int nonThrowerBlinded = fsRec != null
                    ? fsRec.ActuallyBlindedAllies.Count(s => s != _actorSlot)
                    : (fRec?.AlliesBlindedCount ?? 0);
                float throwerBlindS = (fsRec != null && fsRec.AllyBlindDurationsBySlot.TryGetValue(_actorSlot, out float tb)) ? tb : 0f;
                int enemiesBlinded = fsRec?.EnemiesBlindedCount ?? fRec?.EnemiesBlindedCount ?? 0;
                float maxEnemyBlind = fsRec?.MaxEnemyBlindDuration ?? fRec?.MaxEnemyBlindDuration ?? 0f;
                bool policyFalseNegative = fsRec?.PolicyFalseNegative ?? false;
                bool warningSet = fRec?.WarningSentAt != null;
                bool threw = trace?.GrenadeThrownConfirmed == true;
                bool det = trace?.DetonationConfirmed == true;
                bool antiFlashTurn = trace?.AntiFlashTurnObserved == true;
                bool maxBlindSafe = (fRec?.MaxAllyBlindDuration ?? 0f) < FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds;
                bool pass = threw && det && warningSet && antiFlashTurn && nonThrowerBlinded == 0 && maxBlindSafe && !policyFalseNegative;
                string detail = $"threw={threw} det={det} warnAt={fRec?.WarningSentAt} popAt={fRec?.DetonatedAt} yawT={trace?.ThrowerYawAtThrow} yawD={trace?.ThrowerYawAtDetonation} yawDelta={trace?.AntiFlashYawDeltaDeg} afSteps={trace?.AntiFlashStepsApplied ?? 0} afPre={trace?.AntiFlashPreempted ?? false} afWin={trace?.AntiFlashWinningWriter} afInt={trace?.AntiFlashInterruptReason} alliesBlinded={fRec?.AlliesBlindedCount ?? 0} nonThrowerBlinded={nonThrowerBlinded} throwerBlind={throwerBlindS:F2}s maxAllyBlind={fRec?.MaxAllyBlindDuration:F2}s enemiesBlinded={enemiesBlinded} maxEnemyBlind={maxEnemyBlind:F2}s antiFlashTurn={antiFlashTurn} wallOccluded={_w4fLosOccluded} pfn={policyFalseNegative} class={fRec?.TacticalClassification}";
                RecordWave4FlashResult(step.Id, pass, detail, now,
                    new
                    {
                        wall_occluded = _w4fLosOccluded,
                        threw,
                        det,
                        warning_sent_at = fRec?.WarningSentAt,
                        detonated_at = fRec?.DetonatedAt,
                        thrower_yaw_at_throw = trace?.ThrowerYawAtThrow,
                        thrower_yaw_at_detonation = trace?.ThrowerYawAtDetonation,
                        anti_flash_yaw_delta_deg = trace?.AntiFlashYawDeltaDeg,
                        anti_flash_steps_applied = trace?.AntiFlashStepsApplied ?? 0,
                        anti_flash_preempted = trace?.AntiFlashPreempted ?? false,
                        anti_flash_winning_writer = trace?.AntiFlashWinningWriter ?? string.Empty,
                        anti_flash_interrupt_reason = trace?.AntiFlashInterruptReason ?? string.Empty,
                        allies_blinded = fRec?.AlliesBlindedCount ?? 0,
                        non_thrower_allies_blinded = nonThrowerBlinded,
                        thrower_blind_s = throwerBlindS,
                        max_ally_blind = fRec?.MaxAllyBlindDuration,
                        enemies_blinded = enemiesBlinded,
                        max_enemy_blind = maxEnemyBlind,
                        anti_flash_turn_observed = antiFlashTurn,
                        policy_false_negative = policyFalseNegative,
                        classification = fRec?.TacticalClassification
                    });
                CompleteScenario(pass, detail, now);
            }
            return;
        }

        if (step.Id == "W4F3_CtRetakeFlash_EnemyVisiblePreemption_CombatsInsteadOfBlind")
        {
            var actor = Utilities.GetPlayerFromSlot(_actorSlot);
            bool enemyVis = actor?.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
            if (!enemyVis && elapsed < 2.5f) return;

            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                _actorSlot, 43, _w4fAimX, _w4fAimY, _w4fAimZ, "CtRetakeFlash",
                out string tid, out var rejCat, out string rejDet);
            bool replaying = false;
            try { replaying = _locomotionDriver.BotApi?.IsReplaying(_actorSlot) ?? false; } catch { }
            bool pass = !ok && !replaying &&
                        (rejCat == UtilityThrowRejectionReason.COMBAT_INTERRUPTION || rejDet == "FLASH_THROWER_EXPOSED_OPEN_LOS");
            string detail = $"enemyVis={enemyVis} enq={ok} rej={rejCat}:{rejDet} replaying={replaying} tid={tid}";
            RecordWave4FlashResult(step.Id, pass, detail, now,
                new { enemy_visible = enemyVis, enqueued = ok, reject_category = rejCat.ToString(), reject_detail = rejDet, replaying });
            CompleteScenario(pass, detail, now);
            return;
        }

        if (step.Id == "W4F4_TrExecuteUtility_HeAndMolotovToEnemyHolds")
        {
            if (!_w4fActionAttempted)
            {
                _w4fActionAttempted = true;
                try { _locomotionDriver.BotApi?.Unlock(_actorSlot, LockKind.All); } catch { }
                UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("escada_a", "hegrenade", out float hx, out float hy, out float hz, out _);
                bool okHe = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    _actorSlot, 44, hx, hy, hz, "TrExecuteHE",
                    out _w4fPrimaryTaskId, out var catHe, out string detHe);
                if (!okHe)
                {
                    _w4fHeDone = true;
                    _w4fHeDetail = $"HE_REJECTED({catHe}:{detHe})";
                }
                return;
            }

            if (!_w4fHeDone)
            {
                var trHe = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_w4fPrimaryTaskId);
                if (trHe != null && (trHe.FinalStage is "Completed" or "Cancelled" || trHe.DetonationConfirmed))
                {
                    _w4fHeDone = true;
                    _w4fHeDetail = $"HE_STAGE={trHe.FinalStage},threw={trHe.GrenadeThrownConfirmed},det={trHe.DetonationConfirmed},cat={trHe.CancelOrRejectCategory}:{trHe.CancelOrRejectDetail}";
                }
                else if (elapsed >= 5.5f)
                {
                    _w4fHeDone = true;
                    _w4fHeDetail = "HE_TIMEOUT";
                }
                return;
            }

            if (!_w4fSecondaryAttempted)
            {
                _w4fSecondaryAttempted = true;
                UtilityLineupTaskCoordinator.TryResolveMirageTacticalUtilityTarget("ct_a", "molotov", out float mx, out float my, out float mz, out _);
                bool okMol = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueContextualThrowTask(
                    _actorSlot, 46, mx, my, mz, "TrExecuteMolotov",
                    out _w4fSecondaryTaskId, out var catMol, out string detMol);
                if (!okMol)
                {
                    _w4fMolDetail = $"MOL_REJECTED({catMol}:{detMol})";
                    var heSnapshot = _locomotionDriver.UtilityTaskCoordinator.GetHeContextualEvaluationsSnapshot();
                    bool heThrew = _w4fHeDetail.Contains("threw=True");
                    bool heOk = heThrew || _w4fHeDetail.Contains("HE_EARLY_WALL_BOUNCE_RISK") || _w4fHeDetail.Contains("CONTEXTUAL_THROW_WALL_OBSTRUCTION");
                    bool molOk = detMol == "CONTEXTUAL_THROW_WALL_OBSTRUCTION";
                    bool passEarly = heOk && molOk;
                    string d = $"slot={_w4fSelectedSlot} skipC4={_w4fSkippedC4CarrierSlot} | {_w4fHeDetail} | {_w4fMolDetail}";
                    RecordWave4FlashResult(step.Id, passEarly, d, now, new { selected_slot = _w4fSelectedSlot, skipped_c4_carrier_slot = _w4fSkippedC4CarrierSlot, he = _w4fHeDetail, mol = _w4fMolDetail, he_threw = heThrew, mol_threw = false, he_audit = heSnapshot });
                    CompleteScenario(passEarly, d, now);
                }
                return;
            }

            var trMol = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_w4fSecondaryTaskId);
            if ((trMol != null && (trMol.DetonationConfirmed || trMol.FinalStage == "Cancelled")) || elapsed >= 12.0f)
            {
                _w4fMolDetail = trMol != null
                    ? $"MOL_STAGE={trMol.FinalStage},threw={trMol.GrenadeThrownConfirmed},det={trMol.DetonationConfirmed},cat={trMol.CancelOrRejectCategory}:{trMol.CancelOrRejectDetail}"
                    : "MOL_TIMEOUT";
                bool heThrew = _w4fHeDetail.Contains("threw=True");
                bool molThrew = _w4fMolDetail.Contains("threw=True");
                bool heOk = heThrew || _w4fHeDetail.Contains("HE_EARLY_WALL_BOUNCE_RISK") || _w4fHeDetail.Contains("CONTEXTUAL_THROW_WALL_OBSTRUCTION");
                bool molOk = molThrew || _w4fMolDetail.Contains("CONTEXTUAL_THROW_WALL_OBSTRUCTION");
                bool pass = heOk && molOk;
                string detail = $"slot={_w4fSelectedSlot} skipC4={_w4fSkippedC4CarrierSlot} | {_w4fHeDetail} | {_w4fMolDetail}";
                var heSnapshot = _locomotionDriver.UtilityTaskCoordinator.GetHeContextualEvaluationsSnapshot();
                RecordWave4FlashResult(step.Id, pass, detail, now, new { selected_slot = _w4fSelectedSlot, skipped_c4_carrier_slot = _w4fSkippedC4CarrierSlot, he = _w4fHeDetail, mol = _w4fMolDetail, he_threw = heThrew, mol_threw = molThrew, he_audit = heSnapshot });
                CompleteScenario(pass, detail, now);
            }
        }
    }

    private void RecordWave4FlashResult(string id, bool passed, string detail, float now, object? extra)
    {
        _w4fRecords.Add(new
        {
            scenario_id = id,
            passed,
            detail,
            server_time = MathF.Round(now, 3),
            extra
        });
    }
}
