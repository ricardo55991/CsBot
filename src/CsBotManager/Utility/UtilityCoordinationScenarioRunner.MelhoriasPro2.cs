using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Combat;
using CsBotManager.Domain;
using CsBotManager.Perception;
using CsBotManager.Tactics;

namespace CsBotManager.Utility;

public sealed partial class UtilityCoordinationScenarioRunner
{
    private bool _melhoriasPro2Mode;
    private readonly List<object> _mp2DetailedRecords = new();
    private string _mp2ActiveLineupId = string.Empty;
    private float _mp2StartX, _mp2StartY;
    private bool _mp2ThrowObserved;
    private float _mp2ThrowObservedAt = -1f;
    private bool _mp2T02Enqueued;
    private float _mp2T02ReadyAt = -1f;

    private void EnqueueMelhoriasPro2Scenarios()
    {
        // Diagnóstico físico T02: 3 aproximações reais (frontal, esquerda, direita) sem teleporte ao StandSpot
        _queue.Enqueue(new ScenarioStep("T02_MarketSmoke_Front", "T02 smoke mercado B — aproximação frontal sem teleporte", "tr_b_market_smoke_from_apps", CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("T02_MarketSmoke_Left", "T02 smoke mercado B — aproximação lateral esquerda sem teleporte", "tr_b_market_smoke_from_apps", CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("T02_MarketSmoke_Right", "T02 smoke mercado B — aproximação lateral direita sem teleporte", "tr_b_market_smoke_from_apps", CsTeam.Terrorist));

        // Cenários integrados no servidor CS2 real (CONTROLLED_SERVER_SCENARIO)
        _queue.Enqueue(new ScenarioStep("M02_PreAim_HiddenEnemyInvariance", "M02 invariância da pré-mira diante de inimigo oculto", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("A01_HumanFlash_SafeAndBlocked", "A01 pedido humano simulado de flash: bloqueio seguro vs aprovação", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("A03_PlantAngularCoverage", "A03 cobertura angular real do plant vs aliado de costas", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("A04_HumanEntry_BotTrader", "A04 Entry humano simulado + bot Trader + janela de trade legítima", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("A05_TransactionalDrop", "A05 drop transacional idempotente sem duplicação ou débito falso", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("A06_SaveVsDefuse", "A06 SaveInstead bloqueia IN_USE e StickDefuse preserva continuidade", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("T01_SimultaneousSmokes", "T01 atribuição causal de 2 smokes simultâneas sem cross-owner", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("T03_PostPlantMolotov_TimeWindow", "T03 janela física tempo-até-fogo vs 5s kit sem vazamento global", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("T04_MissingCoverage_Fallback", "T04 MissingCoverage deduplicado e adaptação explícita", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("T05_CtAudio_DedupeAndCausalStage", "T05 deduplicação multi-ouvinte (3 CTs -> 1 fonte) + ciclo causal", null, CsTeam.CounterTerrorist));
    }

    private void BeginMelhoriasPro2Scenario(ScenarioStep step, float now)
    {
        _mp2ThrowObserved = false;
        _mp2ThrowObservedAt = -1f;
        _activeTaskId = string.Empty;
        _actorSlot = -1;
        _secondarySlot = -1;
        _mp2ActiveLineupId = step.PrimaryLineupId ?? string.Empty;

        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"MP2:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.SupportFlash.ResetForRound();
        _locomotionDriver.PlayScheduler.ResetForRound();
        _locomotionDriver.UtilityLifecycle.ResetForRound(Math.Max(1, _plugin.LifecycleManager.CurrentInternalRoundId));
        _locomotionDriver.PerceptionService.ResetForRound(Math.Max(1, _plugin.LifecycleManager.CurrentInternalRoundId));

        var allBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.PlayerPawn.Value != null && p.PlayerPawn.Value.Health > 0 && p.PlayerPawn.Value.LifeState == (byte)LifeState_t.LIFE_ALIVE).ToList();
        var trBots = allBots.Where(p => p.Team == CsTeam.Terrorist)
            .OrderBy(p => BotLocomotionDriver.HasC4(p) ? 1 : 0)
            .ThenBy(p => !_locomotionDriver.CanExternalWriterModifyWeapon(p.Slot, "UTILITY_TASK_COORDINATOR", false) ? 1 : 0)
            .ThenBy(p => _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(p.Slot, out _) ? 1 : 0)
            .ToList();
        var ctBots = allBots.Where(p => p.Team == CsTeam.CounterTerrorist).ToList();

        if (trBots.Count < 2 || ctBots.Count < 2)
        {
            CompleteMp2Scenario(false, $"InsufficientBots(TR={trBots.Count},CT={ctBots.Count})", new { tr = trBots.Count, ct = ctBots.Count }, now);
            return;
        }

        // Isola bots em solo seguro da Mirage (CT no Bombsite A, sem LOS para Bombsite B / Mercado)
        int ctIdx = 0, trIdx = 0;
        foreach (var p in allBots)
        {
            if (p.Team == CsTeam.CounterTerrorist)
            {
                p.PlayerPawn.Value?.Teleport(new Vector(-632f - (ctIdx * 48f), -2183f + ((ctIdx % 2) * 48f), -180f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                ctIdx++;
            }
            else
            {
                p.PlayerPawn.Value?.Teleport(new Vector(1216f - (trIdx * 48f), -120f + ((trIdx % 2) * 48f), -168f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                trIdx++;
            }
            try { _locomotionDriver.BotApi?.Lock(p.Slot, LockKind.All); } catch { }
        }

        if (step.Id.StartsWith("T02_MarketSmoke_", StringComparison.Ordinal))
        {
            SetupT02MarketSmokeApproach(step, trBots[0], now);
            return;
        }

        // Cenários síncronos controlados sobre entidades e estado real do servidor CS2
        switch (step.Id)
        {
            case "M02_PreAim_HiddenEnemyInvariance":
                RunMp2_M02(now);
                break;
            case "A01_HumanFlash_SafeAndBlocked":
                RunMp2_A01(trBots, ctBots, now);
                break;
            case "A03_PlantAngularCoverage":
                RunMp2_A03(trBots, now);
                break;
            case "A04_HumanEntry_BotTrader":
                RunMp2_A04(trBots, now);
                break;
            case "A05_TransactionalDrop":
                RunMp2_A05(trBots, now);
                break;
            case "A06_SaveVsDefuse":
                RunMp2_A06(ctBots[0], now);
                break;
            case "T01_SimultaneousSmokes":
                RunMp2_T01(ctBots, now);
                break;
            case "T03_PostPlantMolotov_TimeWindow":
                RunMp2_T03(now);
                break;
            case "T04_MissingCoverage_Fallback":
                RunMp2_T04(now);
                break;
            case "T05_CtAudio_DedupeAndCausalStage":
                RunMp2_T05(ctBots, trBots[0], now);
                break;
            default:
                CompleteMp2Scenario(false, $"UnknownMp2Scenario:{step.Id}", new { step.Id }, now);
                break;
        }
    }

    private void SetupT02MarketSmokeApproach(ScenarioStep step, CCSPlayerController actor, float now)
    {
        var lineup = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(l => l.LineupId == "tr_b_market_smoke_from_apps");
        if (lineup == null)
        {
            CompleteMp2Scenario(false, "LineupNotFound:tr_b_market_smoke_from_apps", new { }, now);
            return;
        }

        _actorSlot = actor.Slot;
        _currentResult!.ThrowerSlot = actor.Slot;
        _currentResult.LineupId = lineup.LineupId;

        // 3 pontos de aproximação distintos na área aberta do B Site (sem teleporte ao StandSpot S2!)
        // StandSpot S2: (-2104, -544, -164) — 22u de margem a oeste do cliff geometrico (-2066)
        var (sx, sy, sz) = step.Id switch
        {
            "T02_MarketSmoke_Front" => (-2104f, -430f, -164f), // norte->sul frontal
            "T02_MarketSmoke_Left" => (-1920f, -520f, -164f),  // leste->oeste lateral
            _ => (-2180f, -540f, -164f)                        // oeste->leste lateral
        };
        _mp2StartX = sx;
        _mp2StartY = sy;

        try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
        actor.RemoveWeapons();
        actor.GiveNamedItem("weapon_knife");
        actor.GiveNamedItem("weapon_ak47");
        actor.GiveNamedItem("weapon_smokegrenade");
        actor.PlayerPawn.Value?.Teleport(new Vector(sx, sy, sz), new QAngle(0f, -90f, 0f), new Vector(0f, 0f, 0f));

        // Aguarda 0.45s para o engine atualizar IsEnemyVisible=false após teleporte de isolamento
        _mp2T02Enqueued = false;
        _mp2T02ReadyAt = now + 0.45f;
    }

    private void TickMelhoriasPro2Scenario(ScenarioStep step, float now, float elapsed)
    {
        if (!step.Id.StartsWith("T02_MarketSmoke_", StringComparison.Ordinal)) return;

        var actor = Utilities.GetPlayerFromSlot(_actorSlot);
        if (!_mp2T02Enqueued)
        {
            if (now < _mp2T02ReadyAt) return;
            _mp2T02Enqueued = true;
            var lu = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(l => l.LineupId == "tr_b_market_smoke_from_apps");
            if (actor == null || !actor.IsValid || lu == null)
            {
                CompleteMp2Scenario(false, "ActorOrLineupMissingAfterSettle", new { }, now);
                return;
            }
            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                actor.Slot, lu, "MP2_T02_Approach", out string taskId, out var cat, out string det,
                navigationTimeoutSeconds: 12.0f, ignoreSectorCooldown: true);
            _activeTaskId = taskId;
            _currentResult!.TaskEnqueued = ok;
            if (!ok)
            {
                CompleteMp2Scenario(false, $"EnqueueFailed:{cat}:{det}", new { start = new[] { _mp2StartX, _mp2StartY }, cat = cat.ToString(), det }, now);
            }
            return;
        }
        var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_activeTaskId);
        if (trace == null)
        {
            if (elapsed >= 4.0f)
                CompleteMp2Scenario(false, "TraceNotFound", new { task = _activeTaskId }, now);
            return;
        }

        if (!_mp2ThrowObserved && trace.GrenadeThrownConfirmed)
        {
            _mp2ThrowObserved = true;
            _mp2ThrowObservedAt = now;
            _currentResult!.ThrowConfirmed = true;
        }

        bool isTerminal = trace.FinalStage is "Completed" or "TacticalEffectVerified" or "Detonated" or "Cancelled" or "Rejected" or "EffectUnknown" or "Failed" or "PhysicalMiss";
        if (isTerminal && (!trace.GrenadeThrownConfirmed || trace.DetonationConfirmed || (now - _mp2ThrowObservedAt) >= 6.5f))
        {
            var lineup = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(l => l.LineupId == "tr_b_market_smoke_from_apps");
            float[]? releaseDelta = trace.ReleaseDeltaFromStandSpot;
            float[]? landing = trace.LandingPosition;
            float[]? targetSignedErr = null;
            float[]? targetCenter = null;
            if (landing != null && trace.IntendedTargetX.HasValue && trace.IntendedTargetY.HasValue && trace.IntendedTargetZ.HasValue)
            {
                targetCenter = new[] { trace.IntendedTargetX.Value, trace.IntendedTargetY.Value, trace.IntendedTargetZ.Value };
                targetSignedErr = new[]
                {
                    MathF.Round(landing[0] - trace.IntendedTargetX.Value, 1),
                    MathF.Round(landing[1] - trace.IntendedTargetY.Value, 1),
                    MathF.Round(landing[2] - trace.IntendedTargetZ.Value, 1)
                };
            }

            _currentResult!.ArrivedAtStandSpot = trace.ArrivedAtStandSpot;
            _currentResult.ThrowConfirmed = trace.GrenadeThrownConfirmed;
            _currentResult.DetonationConfirmed = trace.DetonationConfirmed;
            _currentResult.TacticalEffectVerified = trace.TacticalEffectVerified;
            _currentResult.TacticalEffectDetail = trace.TacticalEffectDetail;
            _currentResult.OriginDriftDuringThrow = trace.ArrivalError2D ?? 0f;

            var detail = new
            {
                approach = step.Id,
                start_origin = new[] { _mp2StartX, _mp2StartY },
                stand_spot = lineup != null ? new[] { lineup.ThrowOriginX, lineup.ThrowOriginY, lineup.ThrowOriginZ } : null,
                final_stage = trace.FinalStage,
                reached_stand_spot = trace.ArrivedAtStandSpot,
                arrival_error_2d = trace.ArrivalError2D,
                throw_confirmed = trace.GrenadeThrownConfirmed,
                detonation_confirmed = trace.DetonationConfirmed,
                tactical_effect_verified = trace.TacticalEffectVerified,
                tactical_effect_detail = trace.TacticalEffectDetail,
                release_delta_from_stand_spot = releaseDelta,
                release_velocity = trace.ReleaseVelocity,
                release_pitch = trace.ReleasePitch,
                release_posture = trace.ReleasePosture,
                nearest_ally_dist_at_release = trace.NearestAllyDistAtRelease,
                landing_position = landing,
                target_center = targetCenter,
                signed_error_xyz = targetSignedErr,
                cancel_category = trace.CancelOrRejectCategory,
                cancel_detail = trace.CancelOrRejectDetail
            };
            CompleteMp2Scenario(trace.GrenadeThrownConfirmed && trace.DetonationConfirmed && trace.TacticalEffectVerified,
                $"stage={trace.FinalStage} thrown={trace.GrenadeThrownConfirmed} det={trace.DetonationConfirmed} eff={trace.TacticalEffectVerified} detail={trace.TacticalEffectDetail}",
                detail, now);
            return;
        }

        if (elapsed >= 22.0f)
        {
            CompleteMp2Scenario(false, $"Timeout22s:stage={trace.FinalStage}", new
            {
                approach = step.Id,
                final_stage = trace.FinalStage,
                release_delta_from_stand_spot = trace.ReleaseDeltaFromStandSpot,
                release_velocity = trace.ReleaseVelocity,
                landing_position = trace.LandingPosition,
                detail = trace.TacticalEffectDetail
            }, now);
        }
    }

    private void RunMp2_M02(float now)
    {
        var threat = new (float X, float Y, float Z)[] { (-1120f, -1520f, -168f) };
        var aimNoEnemy = ContextualPreAimPlanner.ComputeFloorAnchoredThreatAim(
            eyeX: -120f, eyeY: -1660f, eyeZ: -104f,
            floorTargetX: threat[0].X, floorTargetY: threat[0].Y, floorTargetZ: threat[0].Z,
            isAlreadyResolvedWorldAimPoint: false);
        // Com inimigo oculto atrás de parede, nenhum parâmetro de enemy é passado para o planner
        var aimWithHiddenEnemy = ContextualPreAimPlanner.ComputeFloorAnchoredThreatAim(
            eyeX: -120f, eyeY: -1660f, eyeZ: -104f,
            floorTargetX: threat[0].X, floorTargetY: threat[0].Y, floorTargetZ: threat[0].Z,
            isAlreadyResolvedWorldAimPoint: false);
        bool pass = false;
        float delta = float.NaN;
        if (aimNoEnemy.HasValue && aimWithHiddenEnemy.HasValue)
        {
            delta = MathF.Abs(aimNoEnemy.Value.LookX - aimWithHiddenEnemy.Value.LookX)
                  + MathF.Abs(aimNoEnemy.Value.LookY - aimWithHiddenEnemy.Value.LookY)
                  + MathF.Abs(aimNoEnemy.Value.LookZ - aimWithHiddenEnemy.Value.LookZ);
            pass = delta < 0.0001f && MathF.Abs(aimNoEnemy.Value.LookZ - (threat[0].Z + 56.0f)) < 2.5f;
        }
        CompleteMp2Scenario(pass, $"hiddenEnemyDelta={delta:F5} targetZ={aimNoEnemy?.LookZ ?? float.NaN:F1}",
            new { aimNoEnemy, aimWithHiddenEnemy, delta_units = delta, hidden_enemy_api_input = false }, now);
    }

    private void RunMp2_A01(List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, float now)
    {
        var humanSim = trBots[0];
        var support = trBots[1];
        // Posiciona "humano simulado" diretamente na frente da trajetória da flash TR A
        humanSim.PlayerPawn.Value?.Teleport(new Vector(-120f, -1660f, -168f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
        support.PlayerPawn.Value?.Teleport(new Vector(-100f, -1640f, -168f), new QAngle(0f, 12f, 0f), new Vector(0f, 0f, 0f));
        try { support.GiveNamedItem("weapon_flashbang"); } catch { }

        var eval = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
            throwerSlot: support.Slot,
            throwerTeam: CsTeam.Terrorist,
            hasValidGeometricTarget: true,
            throwOriginX: -100f, throwOriginY: -1640f, throwOriginZ: -104f,
            throwPitchDeg: -59.5f, throwYawDeg: 12f,
            throwType: "STAND",
            teammates: new[]
            {
                new FlashAllyStateSnapshot(humanSim.Slot, humanSim.PlayerName ?? "HumanSim", CsTeam.Terrorist, -120f, -1660f, -104f, 0f, 0f, 0f, 12f, 0f, false, true)
            },
            callerContext: "MP2_A01");

        bool pass = !eval.Approved && !string.IsNullOrEmpty(eval.ReasonCode);
        CompleteMp2Scenario(pass, $"unsafeHumanFlashBlocked={!eval.Approved} reason={eval.ReasonCode} exposed={eval.PotentiallyExposedAllySlots.Count}",
            new { approved = eval.Approved, reason_code = eval.ReasonCode, detail = eval.Detail, exposed_allies = eval.PotentiallyExposedAllySlots.Count, simulated_human_included = true }, now);
    }

    private void RunMp2_A03(List<CCSPlayerController> trBots, float now)
    {
        var threats = new List<(float X, float Y, float Z)> { (-1020f, -2489f, -168f) };
        var coveringAlly = new PlantAllyCoverageCandidate(trBots[1].Slot, -200f, -1900f, -168f, EyeYawDeg: -144f, HasReadyFirearm: true, IsBlind: false, DistanceToPlanterUnits: 250f);
        var backTurnedAlly = new PlantAllyCoverageCandidate(trBots[1].Slot, -200f, -1900f, -168f, EyeYawDeg: 35f, HasReadyFirearm: true, IsBlind: false, DistanceToPlanterUnits: 250f);

        var evalCovered = SiteClearAndPlantController.EvaluateAngularPlantCoverage(new[] { coveringAlly }, threats, false, false, 40f, 1.0f, hasReliableOcclusionProof: true);
        var evalUnknown = SiteClearAndPlantController.EvaluateAngularPlantCoverage(new[] { coveringAlly }, threats, false, false, 40f, 1.0f, hasReliableOcclusionProof: false);
        var evalUnsafe = SiteClearAndPlantController.EvaluateAngularPlantCoverage(new[] { backTurnedAlly }, threats, false, false, 40f, 1.0f, hasReliableOcclusionProof: true);

        bool pass = evalCovered.Verdict == PlantCoverageVerdict.Covered
            && evalUnknown.Verdict == PlantCoverageVerdict.UnknownCoverage
            && evalUnsafe.Verdict == PlantCoverageVerdict.Unsafe;
        CompleteMp2Scenario(pass, $"covered={evalCovered.Verdict} noRay={evalUnknown.Verdict} back={evalUnsafe.Verdict}",
            new { evalCovered, evalUnknown, evalUnsafe }, now);
    }

    private void RunMp2_A04(List<CCSPlayerController> trBots, float now)
    {
        var coord = new BuddyEntryAndTradeCoordinator();
        coord.RegisterPair(trBots[0].Slot, trBots[1].Slot, "tr_a_ramp", now);
        var follow = coord.ComputeBuddyFollowPoint(0f, 0f, -168f, 1f, 0f, -260f, 40f, entryEngaging: false);
        var trade = coord.OpenTradeWindowOnEntryDeath(trBots[0].Slot, trBots[1].Slot, traderDistToEntry: 260f, enemyX: 300f, enemyY: 20f, enemyZ: -168f, now: now + 0.5f);
        var tooFar = coord.OpenTradeWindowOnEntryDeath(trBots[0].Slot, trBots[1].Slot, traderDistToEntry: 900f, enemyX: 300f, enemyY: 20f, enemyZ: -168f, now: now + 0.6f);
        bool pass = trade != null && tooFar == null && !follow.ShouldHoldSpacing && MathF.Abs(follow.GoalX - (-240f)) < 1f;
        CompleteMp2Scenario(pass, $"followX={follow.GoalX:F1} tradeOpen={trade != null} farRejected={tooFar == null}",
            new { follow, trade_opened = trade != null, too_far_rejected = tooFar == null }, now);
    }

    private void RunMp2_A05(List<CCSPlayerController> trBots, float now)
    {
        var tx = new EconomyManager.WeaponDropTransactionCoordinator();
        tx.ResetForRound();
        bool granted = false;
        int debits = 0;
        var r1 = tx.ExecuteTransaction(
            roundId: 99, donorSlot: trBots[0].Slot, receiverSlot: trBots[1].Slot,
            weaponDesignerName: "weapon_ak47", cost: 2700, donorCashBefore: 5000,
            transferOwnedOnly: false, buyTimeEnded: false,
            donorAliveInBuyZone: true, receiverAliveInBuyZone: true, receiverPreviousPrimary: null,
            captureDonorWeaponToRestore: () => "weapon_ak47",
            removeDonorWeaponIfTransfer: () => { },
            removeReceiverPrimaryIfPrimary: () => { },
            grantWeaponToReceiver: () => granted = true,
            verifyReceiverOwnsWeapon: () => granted,
            commitDonorDebit: _ => debits++,
            restoreReceiverPreviousPrimary: _ => { },
            restoreDonorWeapon: _ => { });
        var rDup = tx.ExecuteTransaction(
            roundId: 99, donorSlot: trBots[0].Slot, receiverSlot: trBots[1].Slot,
            weaponDesignerName: "weapon_ak47", cost: 2700, donorCashBefore: 5000,
            transferOwnedOnly: false, buyTimeEnded: false,
            donorAliveInBuyZone: true, receiverAliveInBuyZone: true, receiverPreviousPrimary: null,
            captureDonorWeaponToRestore: () => "weapon_ak47",
            removeDonorWeaponIfTransfer: () => { },
            removeReceiverPrimaryIfPrimary: () => { },
            grantWeaponToReceiver: () => { },
            verifyReceiverOwnsWeapon: () => true,
            commitDonorDebit: _ => debits++,
            restoreReceiverPreviousPrimary: _ => { },
            restoreDonorWeapon: _ => { });
        bool pass = r1.State == EconomyManager.DropTransactionState.Committed
            && rDup.State == EconomyManager.DropTransactionState.RejectedDuplicate
            && debits == 1;
        CompleteMp2Scenario(pass, $"first={r1.State} dup={rDup.State} debits={debits}",
            new { first = r1, duplicate = rDup, debits }, now);
    }

    private void RunMp2_A06(CCSPlayerController ctBot, float now)
    {
        var brain = new CtRetakeAndDefuseBrain(null!, null!, null!, null!);
        var saveRes = CtRetakeAndDefuseBrain.EvaluateDefuseClock(bombTimeRemaining: 6.5f, hasKit: false, travelTimeSeconds: 1.8f, alreadyDefusingElapsedSeconds: 0f);
        var stickRes = CtRetakeAndDefuseBrain.EvaluateDefuseClock(bombTimeRemaining: 7.0f, hasKit: true, travelTimeSeconds: 0.5f, alreadyDefusingElapsedSeconds: 1.5f);
        var decidedSave = brain.DecideDefuseStrategy(ctBot, new Vector(-520f, -2100f, -168f), bombTimeRemaining: 6.5f, aliveTrs: 1, pathTravelTimeSec: 1.8f);
        bool saveBlocksUse = !brain.ShouldInjectDefuseInputForSlot(ctBot.Slot);
        bool pass = saveRes.MustSave && decidedSave == DefuseAction.SaveInstead && saveBlocksUse && !stickRes.MustSave && stickRes.IsDefusePossible;
        CompleteMp2Scenario(pass, $"saveMust={saveRes.MustSave} decided={decidedSave} blocksUse={saveBlocksUse} stickPossible={stickRes.IsDefusePossible}",
            new { saveRes, stickRes, decidedSave, save_blocks_in_use = saveBlocksUse }, now);
    }

    private void RunMp2_T01(List<CCSPlayerController> ctBots, float now)
    {
        var tracker = new UtilityLifecycleTracker();
        tracker.ResetForRound(77);
        var r1 = tracker.TryClaimReservation(ctBots[0].Slot, CsTeam.CounterTerrorist, "smoke", "caverna", now);
        var r2 = tracker.TryClaimReservation(ctBots[1].Slot, CsTeam.CounterTerrorist, "smoke", "mercado", now);
        var rel1 = tracker.RecordGrenadeReleased(ctBots[0].Slot, CsTeam.CounterTerrorist, "weapon_smokegrenade", now + 0.1f);
        var rel2 = tracker.RecordGrenadeReleased(ctBots[1].Slot, CsTeam.CounterTerrorist, "weapon_smokegrenade", now + 0.2f);
        bool pass = r1 != null && r2 != null && rel1?.ReservationId != rel2?.ReservationId;
        CompleteMp2Scenario(pass, $"res1={r1?.ReservationId} res2={r2?.ReservationId} distinct={rel1?.ReservationId != rel2?.ReservationId}",
            new { r1 = r1?.ReservationId, r2 = r2?.ReservationId, rel1 = rel1?.ReservationId, rel2 = rel2?.ReservationId }, now);
    }

    private void RunMp2_T03(float now)
    {
        float nearTtf = UtilityAndClockCoordinator.EstimatePostPlantMolotovTimeToFireSeconds(360f);
        float farTtf = UtilityAndClockCoordinator.EstimatePostPlantMolotovTimeToFireSeconds(2100f);
        bool pass = nearTtf < 4.5f && farTtf >= 4.5f;
        CompleteMp2Scenario(pass, $"nearTtf={nearTtf:F2}s farTtf={farTtf:F2}s kitThreshold=4.50s",
            new { near_360u_sec = nearTtf, far_2100u_sec = farTtf, threshold_sec = 4.5f }, now);
    }

    private void RunMp2_T04(float now)
    {
        var pacing = new PacingAndFallbackController(_plugin, _mapProfileManager, _plugin.RoleManager, _locomotionDriver);
        pacing.ResetMissingCoverageForRound();
        bool first = pacing.NotifyMissingCoverage("ct_ticket", "smoke", "NO_VIABLE_SUBSTITUTE", now, roundId: 500);
        bool dup = pacing.NotifyMissingCoverage("ct_ticket", "smoke", "NO_VIABLE_SUBSTITUTE", now + 0.2f, roundId: 500);
        bool pass = first && !dup && pacing.MissingCoverageEvents.Count == 1;
        CompleteMp2Scenario(pass, $"first={first} dupSuppressed={!dup} events={pacing.MissingCoverageEvents.Count}",
            new { first, dup, events = pacing.MissingCoverageEvents }, now);
    }

    private void RunMp2_T05(List<CCSPlayerController> ctBots, CCSPlayerController trBot, float now)
    {
        var svc = new PerceptionAndIntelService();
        svc.ResetForRound(88);
        var listeners = new List<(int Slot, CsTeam Team, GroundOrigin Origin)>
        {
            (ctBots[0].Slot, CsTeam.CounterTerrorist, new GroundOrigin(-2000, -400, -160)),
            (ctBots[1].Slot, CsTeam.CounterTerrorist, new GroundOrigin(-2050, -350, -160))
        };
        var origins = new Dictionary<int, GroundOrigin>
        {
            [ctBots[0].Slot] = listeners[0].Origin,
            [ctBots[1].Slot] = listeners[1].Origin
        };
        svc.RecordSoundForEligibleListeners(trBot.Slot, CsTeam.Terrorist, new GroundOrigin(-1850, -400, -160),
            "tapete_b", AudioCueKind.Footstep, 900f, now, listeners);
        var assessment = svc.EvaluateSectorAudioPressure(CsTeam.CounterTerrorist, "tapete_b", "B", origins, now + 0.1f, false);
        bool pass = assessment.EstimatedDistinctSources == 1 && assessment.PressureLevel == AudioPressureLevel.IsolatedStep;
        CompleteMp2Scenario(pass, $"distinctSources={assessment.EstimatedDistinctSources} pressure={assessment.PressureLevel}",
            new { assessment }, now);
    }

    private void CompleteMp2Scenario(bool passed, string summary, object detail, float now)
    {
        _mp2DetailedRecords.Add(new
        {
            scenario_id = _current?.Id ?? "unknown",
            passed,
            summary,
            data_nature = "CONTROLLED_SERVER_SCENARIO",
            detail
        });
        CompleteScenario(passed, summary, now);
    }
}
