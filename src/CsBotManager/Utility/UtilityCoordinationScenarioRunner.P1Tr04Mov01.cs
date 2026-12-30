using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _p1Tr04Mov01Mode;
    private readonly List<object> _p1Records = new();
    private bool _p1Started;
    private int _p1UnrecoveredBefore;
    private int _p1InitialNavIdx;
    private int _p1MaxNavIdx;
    private string _p1PlanId = string.Empty;
    private float _p1StartX;
    private float _p1StartY;
    private float _p1StartZ;
    private float _p1MaxZ = -9999f;
    private bool _p1SawRecovery;
    private bool _p1Crossed;
    private long _p1MlMoveStart;

    // TR-04 freeze tracking
    private int _p1C4Slot = -1;
    private int _p1TrNoC4Slot = -1;
    private int _p1CtSlot = -1;
    private float _p1C4X0, _p1C4Y0, _p1TrX0, _p1TrY0, _p1CtX0, _p1CtY0;
    private float _p1C4MaxDispFreeze, _p1TrMaxDispFreeze, _p1CtMaxDispFreeze;
    private float _p1C4DispAfterFreeze, _p1TrDispAfterFreeze, _p1CtDispAfterFreeze;
    private long _p1FreezeSuppressedBefore;
    private int _p1FreezePhase;
    private float _p1PhaseStartedAt;
    private bool _p1Freeze2Anchored;

    private void EnqueueP1Tr04Mov01Suite()
    {
        _queue.Enqueue(new ScenarioStep("P1_TR04_FreezeTime_C4Carrier_TrNoC4_Ct_ZeroEarlyMovement",
            "TR-04: durante freeze time, portador C4, TR sem C4 e CT tem disp<=1u e zero teleport; apos FreezeEnd movem legitimamente",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("P1_TR04_FreezeTime_Restart_And_HalftimeSync",
            "TR-04: ciclo duplo freeze->release->restart->freeze->release garante rearmamento sem movimento antecipado",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("P1_MOV01_Chain_723_722_724_RealProgress",
            "MOV-01: cadeia real 723->722->724->743 com progresso fisico >= 100u e zero esgotamento",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("P1_MOV01_Corner_722_724_Direct_1237_129",
            "MOV-01: aproximacao exata de 722->724 em (1237.4,129.1,-166.6) cruzando fisicamente para >=724",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("P1_MOV01_Portal_748_746_747_709",
            "MOV-01: ancora (1240,-305,-164) em 748 cruzando fisicamente para >=747/709 com zero esgotamento",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("P1_MOV01_Portal_205_230",
            "MOV-01: ancora (442.3,445.2,-261.7) em 205 cruzando fisicamente para >=230 com zero esgotamento",
            null, CsTeam.Terrorist));
    }

    private void BeginP1Tr04Mov01Scenario(ScenarioStep step, float now)
    {
        _p1Started = false;
        _p1UnrecoveredBefore = 0;
        _p1InitialNavIdx = 0;
        _p1MaxNavIdx = 0;
        _p1PlanId = string.Empty;
        _p1StartX = _p1StartY = _p1StartZ = 0f;
        _p1MaxZ = -9999f;
        _p1SawRecovery = false;
        _p1Crossed = false;
        _p1MlMoveStart = GetMlMoveAppliedCount();
        _p1C4Slot = _p1TrNoC4Slot = _p1CtSlot = -1;
        _p1C4MaxDispFreeze = _p1TrMaxDispFreeze = _p1CtMaxDispFreeze = 0f;
        _p1C4DispAfterFreeze = _p1TrDispAfterFreeze = _p1CtDispAfterFreeze = 0f;
        _p1FreezeSuppressedBefore = _locomotionDriver.Arbitrator.FreezeTimeMovementSuppressedCount;
        _p1FreezePhase = 0;
        _p1PhaseStartedAt = now;
        _p1Freeze2Anchored = false;
        _plugin.ScenarioFreezeTimeOverride = null;
        NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.CancelActivePositioningV4ForControlledScenario($"P1:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"P1:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var trs = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist)
            .OrderBy(p => p.Slot)
            .ToList();
        var cts = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist)
            .OrderBy(p => p.Slot)
            .ToList();

        if (trs.Count < 2 || cts.Count < 1)
        {
            RecordP1(step.Id, false, $"InsufficientBots(tr={trs.Count},ct={cts.Count})", "BLOCKED", now, null);
            CompleteScenario(false, $"InsufficientBots(tr={trs.Count},ct={cts.Count})", now);
            return;
        }

        if (step.Id.StartsWith("P1_TR04_", StringComparison.Ordinal))
        {
            var c4Bot = trs.FirstOrDefault(BotLocomotionDriver.HasC4) ?? trs[0];
            var trNoC4 = trs.FirstOrDefault(b => b.Slot != c4Bot.Slot) ?? trs[1];
            var ctBot = cts[0];
            _p1C4Slot = c4Bot.Slot;
            _p1TrNoC4Slot = trNoC4.Slot;
            _p1CtSlot = ctBot.Slot;

            // Isola os 3 bots do cenario para evitar BuddyBlock com bots extras parados no spawn
            foreach (var extraTr in trs)
            {
                if (extraTr.Slot == c4Bot.Slot || extraTr.Slot == trNoC4.Slot) continue;
                extraTr.PlayerPawn.Value?.Teleport(new Vector(442.3f, 445.2f, -261.7f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            }
            foreach (var extraCt in cts)
            {
                if (extraCt.Slot == ctBot.Slot) continue;
                extraCt.PlayerPawn.Value?.Teleport(new Vector(-1350.0f, 243.0f, -168.0f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            }

            c4Bot.PlayerPawn.Value?.Teleport(new Vector(1136.0f, 32.0f, -164.0f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            trNoC4.PlayerPawn.Value?.Teleport(new Vector(1240.0f, -305.0f, -164.0f), new QAngle(0f, 175f, 0f), new Vector(0f, 0f, 0f));
            ctBot.PlayerPawn.Value?.Teleport(new Vector(-1623.0f, -2220.5f, -251.0f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));

            // Planejamento preservado no freeze: registra ordens de navegacao para os 3 bots.
            _locomotionDriver.NavigateToPoint(c4Bot, new Vector(-1815.0f, 243.0f, -168.0f), hurry: true);
            _locomotionDriver.NavigateToPoint(trNoC4, new Vector(900.0f, -260.0f, -164.0f), hurry: true);
            _locomotionDriver.NavigateToPoint(ctBot, new Vector(-1350.0f, -2100.0f, -168.0f), hurry: true);

            // Ativa guarda de freeze time no plugin e bridge para exercitar o mesmo caminho de producao.
            // Espelha o congelamento nativo do CS2 em m_bFreezePeriod==true via WaitTimer (sem mascarar Teleport(vel)).
            SetScenarioNativeBotWait(c4Bot, true, now);
            SetScenarioNativeBotWait(trNoC4, true, now);
            SetScenarioNativeBotWait(ctBot, true, now);
            _plugin.ScenarioFreezeTimeOverride = true;
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = true;
            return;
        }

        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f));
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));

        var trFree = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
        var botA = trFree.Count >= 2 ? trFree[0] : trs[0];
        var botB = trFree.Count >= 2 ? trFree[1] : trs[1];
        _actorSlot = botA.Slot;
        _secondarySlot = botB.Slot;

        switch (step.Id)
        {
            case "P1_MOV01_Chain_723_722_724_RealProgress":
                botA.PlayerPawn.Value?.Teleport(new Vector(1190.3f, 119.9f, -163.9f), new QAngle(0f, 152f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "P1_MOV01_Corner_722_724_Direct_1237_129":
                botA.PlayerPawn.Value?.Teleport(new Vector(1237.4f, 129.1f, -166.6f), new QAngle(0f, 173f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "P1_MOV01_Portal_748_746_747_709":
                botA.PlayerPawn.Value?.Teleport(new Vector(1240.0f, -305.0f, -164.0f), new QAngle(0f, -20f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "P1_MOV01_Portal_205_230":
                botA.PlayerPawn.Value?.Teleport(new Vector(442.3f, 445.2f, -261.7f), new QAngle(0f, 36f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(887.3f, 576.1f, -189.5f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
        }
    }

    private void TickP1Tr04Mov01Scenario(ScenarioStep step, float now, float elapsed)
    {
        if (step.Id.StartsWith("P1_TR04_", StringComparison.Ordinal))
        {
            TickP1Tr04FreezeScenario(step, now, elapsed);
            return;
        }

        if (elapsed < 0.25f) return;

        var a = Utilities.GetPlayerFromSlot(_actorSlot);
        var b = Utilities.GetPlayerFromSlot(_secondarySlot);
        if (a == null || b == null)
        {
            RecordP1(step.Id, false, "ActorMissing", "BLOCKED", now, null);
            CompleteScenario(false, "ActorMissing", now);
            return;
        }

        if (!_p1Started)
        {
            _p1Started = true;
            _p1UnrecoveredBefore = _plugin.GetControlledTrV4BotState(_actorSlot).UnrecoveredStuck;
            bool ok = _plugin.TryStartControlledTrV4Scenario(a, b, "B", "tr_b_apps_house_staging", "tr_b_tapete_window_market_awp", out _p1PlanId, out _, out string err);
            if (!ok)
            {
                RecordP1(step.Id, false, $"StartTrV4Failed:{err}", "BLOCKED", now, null);
                CompleteScenario(false, $"StartTrV4Failed:{err}", now);
                return;
            }
            var st0 = _plugin.GetControlledTrV4BotState(_actorSlot);
            _p1InitialNavIdx = st0.NavAreaIdx;
            _p1MaxNavIdx = st0.NavAreaIdx;
            var p0 = a.PlayerPawn.Value?.AbsOrigin;
            _p1StartX = p0?.X ?? 0f;
            _p1StartY = p0?.Y ?? 0f;
            _p1StartZ = p0?.Z ?? 0f;
            _p1MaxZ = _p1StartZ;
            return;
        }

        _plugin.TickControlledTrV4ForScenario();
        var st = _plugin.GetControlledTrV4BotState(_actorSlot);
        if (st.NavAreaIdx > _p1MaxNavIdx) _p1MaxNavIdx = st.NavAreaIdx;
        if (st.ActiveRecoveryUntilTick >= Server.TickCount) _p1SawRecovery = true;
        var pos = a.PlayerPawn.Value?.AbsOrigin;
        if (pos != null && pos.Z > _p1MaxZ) _p1MaxZ = pos.Z;

        float moved = pos != null ? MathF.Sqrt((pos.X - _p1StartX) * (pos.X - _p1StartX) + (pos.Y - _p1StartY) * (pos.Y - _p1StartY)) : 0f;
        bool exhausted = st.UnrecoveredStuck > _p1UnrecoveredBefore
            || st.LastReason.Contains("EXHAUSTED", StringComparison.OrdinalIgnoreCase);

        bool crossed = step.Id switch
        {
            "P1_MOV01_Chain_723_722_724_RealProgress" => (st.CurrentNavArea is 724 or 743 or 783 or 789) && moved >= 100.0f,
            "P1_MOV01_Corner_722_724_Direct_1237_129" => (st.CurrentNavArea is 724 or 743 or 783 or 789 || (pos != null && pos.X <= 1165.0f)) && moved >= 60.0f,
            "P1_MOV01_Portal_748_746_747_709" => (st.CurrentNavArea is 747 or 709 or 697 or 696 or 718) && moved >= 60.0f,
            "P1_MOV01_Portal_205_230" => ((st.CurrentNavArea is 230 or 277 or 289) || (pos != null && pos.X >= 492.0f)) && moved >= 50.0f,
            _ => false,
        };
        if (crossed) _p1Crossed = true;

        if (_p1Crossed || exhausted || elapsed >= 14.0f)
        {
            bool noSkyLoop = (_p1MaxZ - _p1StartZ) <= 72.0f;
            bool pass = !exhausted && _p1Crossed && noSkyLoop;
            string cls = pass ? "CROSSING_CONFIRMED" : (exhausted ? "V4_RECOVERY_BUDGET_EXHAUSTED" : (crossed && !noSkyLoop ? "SKY_LOOP_EXCEEDED" : "TIMEOUT_NOT_CROSSED"));
            string det = $"class={cls} plan={_p1PlanId} crossed={_p1Crossed} moved={moved:F1}u navIdx={_p1InitialNavIdx}->{_p1MaxNavIdx} curArea={st.CurrentNavArea} pos=({pos?.X:F1},{pos?.Y:F1},{pos?.Z:F1}) maxDz={_p1MaxZ - _p1StartZ:F1} sawRec={_p1SawRecovery} unrecDelta={st.UnrecoveredStuck - _p1UnrecoveredBefore} lastReason={st.LastReason}";
            RecordP1(step.Id, pass, det, cls, now, new
            {
                classification = cls,
                plan_id = _p1PlanId,
                moved_2d = MathF.Round(moved, 1),
                initial_nav_idx = _p1InitialNavIdx,
                max_nav_idx = _p1MaxNavIdx,
                current_area = st.CurrentNavArea,
                saw_recovery = _p1SawRecovery,
                exhausted,
                unrec_delta = st.UnrecoveredStuck - _p1UnrecoveredBefore,
                last_reason = st.LastReason,
                mlmove_delta = GetMlMoveAppliedCount() - _p1MlMoveStart,
            });
            CompleteScenario(pass, det, now);
        }
    }

    private void TickP1Tr04FreezeScenario(ScenarioStep step, float now, float elapsed)
    {
        var c4Bot = Utilities.GetPlayerFromSlot(_p1C4Slot);
        var trBot = Utilities.GetPlayerFromSlot(_p1TrNoC4Slot);
        var ctBot = Utilities.GetPlayerFromSlot(_p1CtSlot);
        var c4Pos = c4Bot?.PlayerPawn.Value?.AbsOrigin;
        var trPos = trBot?.PlayerPawn.Value?.AbsOrigin;
        var ctPos = ctBot?.PlayerPawn.Value?.AbsOrigin;
        if (c4Pos == null || trPos == null || ctPos == null)
        {
            SetScenarioNativeBotWait(c4Bot, false, now);
            SetScenarioNativeBotWait(trBot, false, now);
            SetScenarioNativeBotWait(ctBot, false, now);
            _plugin.ScenarioFreezeTimeOverride = null;
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
            RecordP1(step.Id, false, "OriginsMissing", "BLOCKED", now, null);
            CompleteScenario(false, "OriginsMissing", now);
            return;
        }

        if (!_p1Started)
        {
            if (elapsed < 0.15f) return;
            _p1Started = true;
            _p1C4X0 = c4Pos.X; _p1C4Y0 = c4Pos.Y;
            _p1TrX0 = trPos.X; _p1TrY0 = trPos.Y;
            _p1CtX0 = ctPos.X; _p1CtY0 = ctPos.Y;
            _p1PhaseStartedAt = now;
            _p1FreezePhase = 0; // Freeze 1
        }

        static float D2(float x1, float y1, float x2, float y2) => MathF.Sqrt((x1 - x2) * (x1 - x2) + (y1 - y2) * (y1 - y2));

        float phaseElapsed = now - _p1PhaseStartedAt;

        if (_p1FreezePhase == 0)
        {
            // Exercita explicitamente produtor + consumidor + bridge durante freeze!
            _plugin.ScenarioFreezeTimeOverride = true;
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = true;
            _locomotionDriver.Arbitrator.BeginTick(Server.TickCount, now, isFreezeTime: true);
            _locomotionDriver.Arbitrator.PublishIntent(new MovementIntent
            {
                BotSlot = _p1C4Slot, BotName = c4Bot!.PlayerName, GameTick = Server.TickCount, CurrentTime = now,
                Source = MovementIntentSource.BombObjective, Kind = MovementCommandKind.NavigateNavMesh,
                Reason = "C4Carrier_AdvanceToSite_B", ExpiresAtTime = now + 0.15f, GoalX = -1815f, GoalY = 243f, GoalZ = -168f,
                Hurry = true, ExpectedMovement = true
            });
            _locomotionDriver.UpdateTick(now, null, isFreezeTime: true);
            // Tenta tambem chamadas diretas aos 3 metodos do bridge nativo (todas devem retornar false fail-closed!)
            bool isoBlocked = !NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                c4Bot, c4Bot.PlayerPawn.Value?.Bot, _p1C4Slot, Server.TickCount, -1815f, 243f, -168f, false);
            bool tacBlocked = !NativeCcsBotLocomotionBridge.ApplyTacticalNavMeshMoveTo(
                c4Bot, c4Bot.PlayerPawn.Value?.Bot, _p1C4Slot, Server.TickCount, -1815f, 243f, -168f, true, false, false, false, out _, out _, out _, now);
            bool utilBlocked = !NativeCcsBotLocomotionBridge.ApplyWalkableUtilityPortalDrive(
                c4Bot, c4Bot.PlayerPawn.Value?.Bot, _p1C4Slot, Server.TickCount, now, -1815f, 243f, -168f, false);
            if (!isoBlocked || !tacBlocked || !utilBlocked)
            {
                SetScenarioNativeBotWait(c4Bot, false, now);
                SetScenarioNativeBotWait(trBot, false, now);
                SetScenarioNativeBotWait(ctBot, false, now);
                _plugin.ScenarioFreezeTimeOverride = null;
                NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
                string failDet = $"BridgeDidNotBlockDuringFreeze(iso={isoBlocked},tac={tacBlocked},util={utilBlocked})";
                RecordP1(step.Id, false, failDet, "TR04_BRIDGE_LEAK", now, null);
                CompleteScenario(false, failDet, now);
                return;
            }

            _p1C4MaxDispFreeze = MathF.Max(_p1C4MaxDispFreeze, D2(c4Pos.X, c4Pos.Y, _p1C4X0, _p1C4Y0));
            _p1TrMaxDispFreeze = MathF.Max(_p1TrMaxDispFreeze, D2(trPos.X, trPos.Y, _p1TrX0, _p1TrY0));
            _p1CtMaxDispFreeze = MathF.Max(_p1CtMaxDispFreeze, D2(ctPos.X, ctPos.Y, _p1CtX0, _p1CtY0));

            if (phaseElapsed >= 1.8f)
            {
                _p1FreezePhase = 1; // Release 1
                _p1PhaseStartedAt = now;
                SetScenarioNativeBotWait(c4Bot, false, now);
                SetScenarioNativeBotWait(trBot, false, now);
                SetScenarioNativeBotWait(ctBot, false, now);
                _plugin.ScenarioFreezeTimeOverride = false;
                NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
                // Reafirma ordens legitimas pos-FreezeEnd
                _locomotionDriver.NavigateToPoint(c4Bot, new Vector(-1815.0f, 243.0f, -168.0f), hurry: true);
                _locomotionDriver.NavigateToPoint(trBot!, new Vector(900.0f, -260.0f, -164.0f), hurry: true);
                _locomotionDriver.NavigateToPoint(ctBot!, new Vector(-1350.0f, -2100.0f, -168.0f), hurry: true);
            }
            return;
        }

        if (_p1FreezePhase == 1)
        {
            _p1C4DispAfterFreeze = MathF.Max(_p1C4DispAfterFreeze, D2(c4Pos.X, c4Pos.Y, _p1C4X0, _p1C4Y0));
            _p1TrDispAfterFreeze = MathF.Max(_p1TrDispAfterFreeze, D2(trPos.X, trPos.Y, _p1TrX0, _p1TrY0));
            _p1CtDispAfterFreeze = MathF.Max(_p1CtDispAfterFreeze, D2(ctPos.X, ctPos.Y, _p1CtX0, _p1CtY0));

            if (step.Id == "P1_TR04_FreezeTime_Restart_And_HalftimeSync" && phaseElapsed >= 1.0f)
            {
                // Simula restart / halftime re-entrando em freeze (WaitTimer espelha o congelamento nativo
                // do CS2 em m_bFreezePeriod==true sob sv_cheats 0, mesmo padrao de ChatCommands.cs:940-943,
                // sem mascarar pawn.Teleport(vel) caso o plugin vazasse).
                _p1FreezePhase = 2;
                _p1PhaseStartedAt = now;
                _p1Freeze2Anchored = false;
                _plugin.ScenarioFreezeTimeOverride = true;
                NativeCcsBotLocomotionBridge.IsFreezeTimeActive = true;
                _locomotionDriver.ResetRound();
                _locomotionDriver.Arbitrator.ClearPendingIntentsForFreeze(_locomotionDriver.BotApi);
                ResetBotForSimulatedRestart(c4Bot!, 1136.0f, 32.0f, -164.0f, 180f);
                ResetBotForSimulatedRestart(trBot!, 1240.0f, -305.0f, -164.0f, 175f);
                ResetBotForSimulatedRestart(ctBot!, -1623.0f, -2220.5f, -251.0f, 0f);
                SetScenarioNativeBotWait(c4Bot, true, now);
                SetScenarioNativeBotWait(trBot, true, now);
                SetScenarioNativeBotWait(ctBot, true, now);
                _p1C4X0 = 1136.0f; _p1C4Y0 = 32.0f;
                _p1TrX0 = 1240.0f; _p1TrY0 = -305.0f;
                _p1CtX0 = -1623.0f; _p1CtY0 = -2220.5f;
                _p1C4MaxDispFreeze = _p1TrMaxDispFreeze = _p1CtMaxDispFreeze = 0f;
                return;
            }

            if (step.Id == "P1_TR04_FreezeTime_C4Carrier_TrNoC4_Ct_ZeroEarlyMovement" &&
                ((_p1C4DispAfterFreeze >= 40f && _p1TrDispAfterFreeze >= 40f && _p1CtDispAfterFreeze >= 40f) || phaseElapsed >= 4.0f))
            {
                _plugin.ScenarioFreezeTimeOverride = null;
                NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
                long supDelta = _locomotionDriver.Arbitrator.FreezeTimeMovementSuppressedCount - _p1FreezeSuppressedBefore;
                bool pass = _p1C4MaxDispFreeze <= 1.0f && _p1TrMaxDispFreeze <= 1.0f && _p1CtMaxDispFreeze <= 1.0f
                    && _p1C4DispAfterFreeze >= 40.0f && _p1TrDispAfterFreeze >= 40.0f && _p1CtDispAfterFreeze >= 40.0f
                    && supDelta > 0;
                string det = $"freezeDisp=(c4={_p1C4MaxDispFreeze:F2}u,tr={_p1TrMaxDispFreeze:F2}u,ct={_p1CtMaxDispFreeze:F2}u) afterDisp=(c4={_p1C4DispAfterFreeze:F1}u,tr={_p1TrDispAfterFreeze:F1}u,ct={_p1CtDispAfterFreeze:F1}u) suppressed={supDelta}";
                RecordP1(step.Id, pass, det, pass ? "FREEZE_GUARD_AND_POST_RELEASE_VERIFIED" : "FREEZE_GUARD_FAILED", now, new
                {
                    freeze_disp_c4 = MathF.Round(_p1C4MaxDispFreeze, 2),
                    freeze_disp_tr = MathF.Round(_p1TrMaxDispFreeze, 2),
                    freeze_disp_ct = MathF.Round(_p1CtMaxDispFreeze, 2),
                    after_disp_c4 = MathF.Round(_p1C4DispAfterFreeze, 1),
                    after_disp_tr = MathF.Round(_p1TrDispAfterFreeze, 1),
                    after_disp_ct = MathF.Round(_p1CtDispAfterFreeze, 1),
                    suppressed_delta = supDelta,
                });
                CompleteScenario(pass, det, now);
            }
            return;
        }

        if (_p1FreezePhase == 2)
        {
            _plugin.ScenarioFreezeTimeOverride = true;
            NativeCcsBotLocomotionBridge.IsFreezeTimeActive = true;
            _locomotionDriver.Arbitrator.BeginTick(Server.TickCount, now, isFreezeTime: true);
            _locomotionDriver.Arbitrator.PublishIntent(new MovementIntent
            {
                BotSlot = _p1C4Slot, BotName = c4Bot!.PlayerName, GameTick = Server.TickCount, CurrentTime = now,
                Source = MovementIntentSource.BombObjective, Kind = MovementCommandKind.NavigateNavMesh,
                Reason = "C4Carrier_AdvanceToSite_B", ExpiresAtTime = now + 0.15f, GoalX = -1815f, GoalY = 243f, GoalZ = -168f,
                Hurry = true, ExpectedMovement = true
            });
            _locomotionDriver.Arbitrator.PublishIntent(new MovementIntent
            {
                BotSlot = _p1TrNoC4Slot, BotName = trBot!.PlayerName, GameTick = Server.TickCount, CurrentTime = now,
                Source = MovementIntentSource.TacticalNavigation, Kind = MovementCommandKind.NavigateNavMesh,
                Reason = "TR_NoC4_Advance_FreezeTest", ExpiresAtTime = now + 0.15f, GoalX = 900f, GoalY = -260f, GoalZ = -164f,
                Hurry = true, ExpectedMovement = true
            });
            _locomotionDriver.Arbitrator.PublishIntent(new MovementIntent
            {
                BotSlot = _p1CtSlot, BotName = ctBot!.PlayerName, GameTick = Server.TickCount, CurrentTime = now,
                Source = MovementIntentSource.TacticalNavigation, Kind = MovementCommandKind.NavigateNavMesh,
                Reason = "CT_Advance_FreezeTest", ExpiresAtTime = now + 0.15f, GoalX = -1350f, GoalY = -2100f, GoalZ = -168f,
                Hurry = true, ExpectedMovement = true
            });
            _locomotionDriver.UpdateTick(now, null, isFreezeTime: true);
            bool iso2 = !NativeCcsBotLocomotionBridge.ApplyIsolatedMoveTo(
                c4Bot, c4Bot.PlayerPawn.Value?.Bot, _p1C4Slot, Server.TickCount, -1815f, 243f, -168f, false);
            bool tac2 = !NativeCcsBotLocomotionBridge.ApplyTacticalNavMeshMoveTo(
                c4Bot, c4Bot.PlayerPawn.Value?.Bot, _p1C4Slot, Server.TickCount, -1815f, 243f, -168f, true, false, false, false, out _, out _, out _, now);
            bool util2 = !NativeCcsBotLocomotionBridge.ApplyWalkableUtilityPortalDrive(
                c4Bot, c4Bot.PlayerPawn.Value?.Bot, _p1C4Slot, Server.TickCount, now, -1815f, 243f, -168f, false);
            if (!iso2 || !tac2 || !util2)
            {
                SetScenarioNativeBotWait(c4Bot, false, now);
                SetScenarioNativeBotWait(trBot, false, now);
                SetScenarioNativeBotWait(ctBot, false, now);
                _plugin.ScenarioFreezeTimeOverride = null;
                NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
                string failDet = $"BridgeDidNotBlockDuringRestartFreeze(iso={iso2},tac={tac2},util={util2})";
                RecordP1(step.Id, false, failDet, "TR04_RESTART_BRIDGE_LEAK", now, null);
                CompleteScenario(false, failDet, now);
                return;
            }
            if (phaseElapsed < 0.20f) return;
            if (!_p1Freeze2Anchored)
            {
                _p1Freeze2Anchored = true;
                _p1C4X0 = c4Pos.X; _p1C4Y0 = c4Pos.Y;
                _p1TrX0 = trPos.X; _p1TrY0 = trPos.Y;
                _p1CtX0 = ctPos.X; _p1CtY0 = ctPos.Y;
                return;
            }
            _p1C4MaxDispFreeze = MathF.Max(_p1C4MaxDispFreeze, D2(c4Pos.X, c4Pos.Y, _p1C4X0, _p1C4Y0));
            _p1TrMaxDispFreeze = MathF.Max(_p1TrMaxDispFreeze, D2(trPos.X, trPos.Y, _p1TrX0, _p1TrY0));
            _p1CtMaxDispFreeze = MathF.Max(_p1CtMaxDispFreeze, D2(ctPos.X, ctPos.Y, _p1CtX0, _p1CtY0));
            if (phaseElapsed >= 1.70f)
            {
                _p1FreezePhase = 3; // Release 2
                _p1PhaseStartedAt = now;
                _p1C4DispAfterFreeze = _p1TrDispAfterFreeze = _p1CtDispAfterFreeze = 0f;
                SetScenarioNativeBotWait(c4Bot, false, now);
                SetScenarioNativeBotWait(trBot, false, now);
                SetScenarioNativeBotWait(ctBot, false, now);
                _plugin.ScenarioFreezeTimeOverride = false;
                NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
                _locomotionDriver.NavigateToPoint(c4Bot!, new Vector(-1815.0f, 243.0f, -168.0f), hurry: true);
                _locomotionDriver.NavigateToPoint(trBot!, new Vector(900.0f, -260.0f, -164.0f), hurry: true);
                _locomotionDriver.NavigateToPoint(ctBot!, new Vector(-1350.0f, -2100.0f, -168.0f), hurry: true);
            }
            return;
        }

        if (_p1FreezePhase == 3)
        {
            _p1C4DispAfterFreeze = MathF.Max(_p1C4DispAfterFreeze, D2(c4Pos.X, c4Pos.Y, _p1C4X0, _p1C4Y0));
            _p1TrDispAfterFreeze = MathF.Max(_p1TrDispAfterFreeze, D2(trPos.X, trPos.Y, _p1TrX0, _p1TrY0));
            _p1CtDispAfterFreeze = MathF.Max(_p1CtDispAfterFreeze, D2(ctPos.X, ctPos.Y, _p1CtX0, _p1CtY0));
            if ((_p1C4DispAfterFreeze >= 40f && _p1TrDispAfterFreeze >= 40f && _p1CtDispAfterFreeze >= 40f) || phaseElapsed >= 3.5f)
            {
                SetScenarioNativeBotWait(c4Bot, false, now);
                SetScenarioNativeBotWait(trBot, false, now);
                SetScenarioNativeBotWait(ctBot, false, now);
                _plugin.ScenarioFreezeTimeOverride = null;
                NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
                long supDelta = _locomotionDriver.Arbitrator.FreezeTimeMovementSuppressedCount - _p1FreezeSuppressedBefore;
                bool pass = _p1C4MaxDispFreeze <= 1.0f && _p1TrMaxDispFreeze <= 1.0f && _p1CtMaxDispFreeze <= 1.0f
                    && _p1C4DispAfterFreeze >= 40.0f && _p1TrDispAfterFreeze >= 40.0f && _p1CtDispAfterFreeze >= 40.0f
                    && supDelta > 0;
                string det = $"restartFreezeDisp=(c4={_p1C4MaxDispFreeze:F2}u,tr={_p1TrMaxDispFreeze:F2}u,ct={_p1CtMaxDispFreeze:F2}u) release2Disp=(c4={_p1C4DispAfterFreeze:F1}u,tr={_p1TrDispAfterFreeze:F1}u,ct={_p1CtDispAfterFreeze:F1}u) suppressed={supDelta}";
                RecordP1(step.Id, pass, det, pass ? "RESTART_HALFTIME_FREEZE_VERIFIED" : "RESTART_HALFTIME_FREEZE_FAILED", now, new
                {
                    freeze_disp_c4 = MathF.Round(_p1C4MaxDispFreeze, 2),
                    freeze_disp_tr = MathF.Round(_p1TrMaxDispFreeze, 2),
                    freeze_disp_ct = MathF.Round(_p1CtMaxDispFreeze, 2),
                    release2_disp_c4 = MathF.Round(_p1C4DispAfterFreeze, 1),
                    release2_disp_tr = MathF.Round(_p1TrDispAfterFreeze, 1),
                    release2_disp_ct = MathF.Round(_p1CtDispAfterFreeze, 1),
                    suppressed_delta = supDelta,
                });
                CompleteScenario(pass, det, now);
            }
        }
    }

    private static void SetScenarioNativeBotWait(CCSPlayerController? botCtrl, bool wait, float now)
    {
        try
        {
            var bot = botCtrl?.PlayerPawn.Value?.Bot;
            if (bot == null) return;
            bot.IsStopping = wait;
            bot.WaitTimer.Duration = wait ? 2.0f : 0f;
            bot.WaitTimer.Timestamp = wait ? (now + 2.0f) : 0f;
        }
        catch { }
    }

    private static void ResetBotForSimulatedRestart(CCSPlayerController botCtrl, float x, float y, float z, float yaw)
    {
        var pawn = botCtrl.PlayerPawn.Value;
        if (pawn == null || !pawn.IsValid) return;
        pawn.Teleport(new Vector(x, y, z), new QAngle(0f, yaw, 0f), new Vector(0f, 0f, 0f));
        var bot = pawn.Bot;
        if (bot != null)
        {
            bot.IsStopping = true;
            bot.GoalPosition[0] = x;
            bot.GoalPosition[1] = y;
            bot.GoalPosition[2] = z;
        }
    }

    private void RecordP1(string id, bool pass, string detail, string classification, float now, object? extra)
    {
        _p1Records.Add(new
        {
            id,
            passed = pass,
            classification,
            detail,
            timestamp = now,
            data_nature = "CONTROLLED_SERVER_SCENARIO",
            extra,
        });
    }
}
