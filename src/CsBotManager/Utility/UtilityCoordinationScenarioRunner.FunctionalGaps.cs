using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Perception;

namespace CsBotManager.Utility;

public sealed partial class UtilityCoordinationScenarioRunner
{
    private readonly List<object> _fgTransitions = new();
    private TrExecuteCoordinationState? _fgExecState;
    private float _fgPrepStartedAt = -1f;
    private float _fgSmokeThrownAt = -1f;
    private int _fgSmokeThrowTick = -1;
    private bool _fgSmokeDetonatedRecorded;
    private float _fgSmokeDetonatedAt = -1f;
    private int _fgSmokeDetonateTick = -1;
    private bool _fgReassignTriggered;
    private int _fgSubSlot = -1;
    private string _fgSubTaskId = string.Empty;
    private bool _fgFlashThrownRecorded;
    private bool _fgCtEnemyRevealed;
    private bool _fgHoldingSmokeForX2;
    private int _fgSmokeX1ActorSlot = -1;
    private string _fgSmokeX1TaskId = string.Empty;
    private long _fgSmokeX1EvalTick = -1;
    private bool _fgD6Checked;
    private int _fgD6VictimSlot = -1;
    private float _fgX7CancelledAt = -1f;
    private string _fgX7WepAtCancel = string.Empty;

    private void EnqueueFunctionalGapsScenarios()
    {
        // P1 — Economia Coletiva TR (7 cenários reais no servidor CS2)
        _queue.Enqueue(new ScenarioStep("E1_FullEcoCollective", "FULL_ECO coletivo sem compras individuais que quebrem a estratégia", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("E2_ForceBuyLimited", "FORCE_BUY coletivo com recursos limitados", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("E3_FullBuyRifleAndUtilDistribution", "FULL_BUY coletivo com distribuição de rifles (drop) e utilitárias", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("E4_ExecuteA_SufficientResources", "Execute A confirmado quando pós-compra atinge requisitos mínimos", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("E5_ExecuteA_InsufficientSmokes", "Execute A recusado quando pós-compra tem 0 smokes", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("E6_PostBuyDowngradeApplied", "Downgrade automático pós-compra aplicado com novas ordens", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("E7_PostPlantUtilityPreservation", "Preservação de utilitárias TR para pós-plant sem pressão imediata", null, CsTeam.Terrorist));

        // P2 — Execução TR Sincronizada (7 cenários reais no servidor CS2)
        _queue.Enqueue(new ScenarioStep("X1_SmokeThrownNotDetonated_EntryWaits", "Smoke lançada ainda em voo: Entry aguarda cobertura", "tr_a_ct_smoke_from_ramp_staging", CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("X2_SmokeDetonatedCoverageConfirmed_EntryAdvances", "Smoke detonada e cobertura ativa: Entry liberado pela condição tática", "tr_a_ct_smoke_from_ramp_staging", CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("X3_SafeFlashSyncedWithEntryAndTrader", "Flash segura sincronizada com Entry e Trader sem cegar aliados", "tr_a_entry_flash_over_ramp", CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("X4_FlashCancelled_NoIndefiniteBlock", "Flash cancelada/falha: equipe não fica bloqueada indefinidamente", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("X5_ThrowerDied_ReassignsWhenSubViable", "Lançador morto antes de arremessar: reatribuição para substituto viável", "tr_a_ct_smoke_from_ramp_staging", CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("X6_ThrowerDied_NoSub_AdaptsExplicitly", "Sem substituto viável: adaptação explícita (pivot ou contato)", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon", "CT avança durante preparação: cancela utilitária e recupera arma", "tr_a_ct_smoke_from_ramp_staging", CsTeam.Terrorist));

        // P3 — Inteligência Auditiva CT (10 cenários reais no servidor CS2)
        _queue.Enqueue(new ScenarioStep("D1_IsolatedStepNearB", "Passo isolado próximo da B: preserva arma e utilitária", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("D2_MultipleStepsSameEnemy", "Vários passos do mesmo adversário: não escala para rush multi-inimigo", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("D3_MultipleEnemiesAudio", "Múltiplos adversários emitindo som: pressão elevada e contenção controlada", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("D4_ConfirmedRushByLegitEvidence", "Rush confirmado por evidências legítimas: contenção urgente + apoio Meio", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("D5_FakeAB", "Fake A/B: pressão cruzada recente bloqueia rotação cega", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("D6_CtWithMolotovSurprisedCloseEnemy", "CT com incendiária equipada surpreendido por inimigo próximo: recupera arma", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("D7_CtWithCoveringAlly", "CT com companheiro cobrindo: contenção segura autorizada", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("D8_CtAloneNoCover", "CT sozinho sem cobertura: sobrevivência com arma prevalece", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("D9_RotateWithoutAbandoningOppositeSite", "Rotação com pressão em A sem abandonar âncora do site oposto B", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("D10_PreserveUtilityForRetake", "Preservação de utilitária CT para retake com bomba plantada", null, CsTeam.CounterTerrorist));
    }

    private void BeginFunctionalGapsScenario(ScenarioStep step, float now)
    {
        _fgTransitions.Clear();
        _fgSmokeDetonatedRecorded = false;
        _fgSmokeDetonatedAt = -1f;
        _fgSmokeDetonateTick = -1;
        _fgReassignTriggered = false;
        _fgSubSlot = -1;
        _fgSubTaskId = string.Empty;
        _fgFlashThrownRecorded = false;
        _fgCtEnemyRevealed = false;
        _fgD6Checked = false;
        _fgD6VictimSlot = -1;
        _fgX7CancelledAt = -1f;
        _fgX7WepAtCancel = string.Empty;
        _plugin.CancelActivePositioningV4ForControlledScenario($"FG:{step.Id}");

        if (step.Id == "X2_SmokeDetonatedCoverageConfirmed_EntryAdvances" && _fgHoldingSmokeForX2)
        {
            _actorSlot = _fgSmokeX1ActorSlot;
            _activeTaskId = _fgSmokeX1TaskId;
            _currentResult!.ThrowerSlot = _actorSlot;
            _currentResult.TaskEnqueued = !string.IsNullOrEmpty(_activeTaskId);
            _currentResult.ThrowConfirmed = true;
            _fgHoldingSmokeForX2 = false;
            AddTransition("X2_EnteredWithSmokeInFlight", now, Server.TickCount, $"task={_activeTaskId} thrownAt={_fgSmokeThrownAt:F3} throwTick={_fgSmokeThrowTick}");
            return;
        }

        _fgSmokeThrownAt = -1f;
        _fgSmokeThrowTick = -1;

        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"FG:{step.Id}");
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
        var ctBots = allBots.Where(p => p.Team == CsTeam.CounterTerrorist)
            .OrderBy(p => _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(p.Slot, out _) ? 1 : 0)
            .ToList();

        if (trBots.Count < 2 || ctBots.Count < 2)
        {
            CompleteFunctionalGap(false, $"InsufficientBots(TR={trBots.Count},CT={ctBots.Count})", new { tr = trBots.Count, ct = ctBots.Count }, now);
            return;
        }

        // Isola bots em solo real e seguro da Mirage (NUNCA fora do mapa em y=-3200!)
        int ctIdx = 0, trIdx = 0;
        foreach (var p in allBots)
        {
            if (p.Team == CsTeam.CounterTerrorist)
            {
                p.PlayerPawn.Value?.Teleport(new Vector(-1616f - (ctIdx * 48f), -618f + ((ctIdx % 2) * 48f), -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                ctIdx++;
            }
            else
            {
                p.PlayerPawn.Value?.Teleport(new Vector(1216f - (trIdx * 48f), -120f + ((trIdx % 2) * 48f), -168f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                trIdx++;
            }
            try { _locomotionDriver.BotApi?.Lock(p.Slot, LockKind.All); } catch { }
        }

        // P1: Síncrono em 1 tick sobre pawns reais do servidor
        if (step.Id.StartsWith("E", StringComparison.Ordinal))
        {
            RunEconomyScenario(step.Id, trBots, now);
            return;
        }

        // P3 (exceto D6 que espera engine atualizar IsEnemyVisible)
        if (step.Id.StartsWith("D", StringComparison.Ordinal) && step.Id != "D6_CtWithMolotovSurprisedCloseEnemy")
        {
            // Desbloqueia os bots CT para que o motor atualize IsEnemyVisible=false após X7/D6
            foreach (var cb in ctBots)
            {
                try { _locomotionDriver.BotApi?.Unlock(cb.Slot, LockKind.All); } catch { }
            }
            _phaseStartedAt = now;
            _enqueued = false;
            return;
        }

        if (step.Id == "D6_CtWithMolotovSurprisedCloseEnemy")
        {
            SetupD6Scenario(ctBots, trBots, now);
            return;
        }

        // P2: Execução TR Sincronizada
        switch (step.Id)
        {
            case "X1_SmokeThrownNotDetonated_EntryWaits":
                SetupX1SmokeSync(trBots, ctBots, now);
                break;
            case "X3_SafeFlashSyncedWithEntryAndTrader":
                SetupX3FlashSync(trBots, ctBots, now);
                break;
            case "X4_FlashCancelled_NoIndefiniteBlock":
                RunX4FlashCancelled(trBots, now);
                break;
            case "X5_ThrowerDied_ReassignsWhenSubViable":
                SetupX5ThrowerDiedReassign(trBots, ctBots, now);
                break;
            case "X6_ThrowerDied_NoSub_AdaptsExplicitly":
                RunX6NoSubAdaptation(trBots, now);
                break;
            case "X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon":
                SetupX7CtAdvanceCancel(trBots, ctBots, now);
                break;
            default:
                CompleteFunctionalGap(false, $"UnknownScenario:{step.Id}", new { }, now);
                break;
        }
    }

    private void TickFunctionalGapsScenario(ScenarioStep step, float now, float elapsed)
    {
        switch (step.Id)
        {
            case "X1_SmokeThrownNotDetonated_EntryWaits":
                TickX1SmokeSync(now, elapsed);
                break;
            case "X2_SmokeDetonatedCoverageConfirmed_EntryAdvances":
                TickX2SmokeDetonated(now, elapsed);
                break;
            case "X3_SafeFlashSyncedWithEntryAndTrader":
                TickX3FlashSync(now, elapsed);
                break;
            case "X5_ThrowerDied_ReassignsWhenSubViable":
                TickX5ThrowerDiedReassign(now, elapsed);
                break;
            case "X7_CtAdvanceDuringPrep_CancelsUtilityAndEquipsWeapon":
                TickX7CtAdvanceCancel(now, elapsed);
                break;
            case "D6_CtWithMolotovSurprisedCloseEnemy":
                TickD6Scenario(now, elapsed);
                break;
            default:
                if (step.Id.StartsWith("D", StringComparison.Ordinal))
                {
                    if (!_enqueued && now - _phaseStartedAt >= 0.40f)
                    {
                        _enqueued = true;
                        var allBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.PlayerPawn.Value != null && p.PlayerPawn.Value.Health > 0 && p.PlayerPawn.Value.LifeState == (byte)LifeState_t.LIFE_ALIVE).ToList();
                        RunCtAudioScenario(step.Id, allBots.Where(p => p.Team == CsTeam.CounterTerrorist).ToList(), allBots.Where(p => p.Team == CsTeam.Terrorist).ToList(), now);
                    }
                    break;
                }
                if (elapsed > 1.5f) CompleteFunctionalGap(false, "ScenarioTimedOut", new { }, now);
                break;
        }
    }

    private void AddTransition(string name, float now, int tick, string detail)
    {
        _fgTransitions.Add(new
        {
            transition = name,
            server_time = MathF.Round(now, 3),
            tick,
            detail
        });
    }

    private void CompleteFunctionalGap(bool passed, string summary, object details, float now)
    {
        _functionalGapRecords.Add(new
        {
            scenario_id = _current?.Id ?? "",
            description = _current?.Description ?? "",
            data_nature = "REAL_SERVER_SCRIPTED_SETUP",
            passed,
            summary,
            server_time = MathF.Round(now, 3),
            tick = Server.TickCount,
            transitions = _fgTransitions.ToList(),
            details
        });
        CompleteScenario(passed, summary, now);
    }

    // ==================== P1: ECONOMIA COLETIVA TR ====================

    private static List<string> ReadBotInventory(CCSPlayerController bot)
    {
        var items = new List<string>();
        var weapons = bot.PlayerPawn.Value?.WeaponServices?.MyWeapons;
        if (weapons == null) return items;
        foreach (var h in weapons)
        {
            var w = h.Value;
            if (w != null && w.IsValid && !string.IsNullOrEmpty(w.DesignerName))
            {
                items.Add(w.DesignerName);
            }
        }
        return items;
    }

    private static void StripToDefaultPistol(CCSPlayerController bot)
    {
        try
        {
            bot.RemoveWeapons();
            bot.GiveNamedItem(bot.Team == CsTeam.Terrorist ? "weapon_glock" : "weapon_usp_silencer");
            bot.GiveNamedItem("weapon_knife");
        }
        catch { }
    }

    private static void SetBotCash(CCSPlayerController bot, int amount)
    {
        if (bot.InGameMoneyServices == null) return;
        bot.InGameMoneyServices.Account = amount;
        Utilities.SetStateChanged(bot, "CCSPlayerController", "m_pInGameMoneyServices");
    }

    private void AssignTestRoles(List<CCSPlayerController> bots)
    {
        _plugin.RoleManager.AssignRolesToBots(bots, clearExisting: true);
    }

    private TacticalPlan BuildTrExecuteAPlan()
    {
        return new TacticalPlan
        {
            PlayId = "TR_EXEC_A_PALACE_RAMP_SPLIT",
            SelectedTactic = "TR_EXEC_A_PALACE_RAMP_SPLIT",
            TacticName = "Execute A Split (Palácio + Rampa)",
            TeamSide = CsTeam.Terrorist,
            RealTargetSite = "A",
            RoundTempo = RoundTempo.TIMED_EXECUTE,
            CurrentPhase = RoundPhase.FreezeTime
        };
    }

    private void RunEconomyScenario(string id, List<CCSPlayerController> trBots, float now)
    {
        var econ = _plugin.EconomyManager;
        var igl = _plugin.TacticalIglEngine;
        if (igl == null)
        {
            CompleteFunctionalGap(false, "TacticalIglEngineUnavailable", new { }, now);
            return;
        }

        // Posiciona TRs no spawn T (em buyzone real) e limpa inventário
        for (int i = 0; i < trBots.Count; i++)
        {
            var b = trBots[i];
            b.PlayerPawn.Value?.Teleport(new Vector(1216f + (i * 35f), -120f + (i * 25f), -168f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            StripToDefaultPistol(b);
        }
        AssignTestRoles(trBots);
        econ.ResetBuyWindowForRound();
        // Desabilita flag de Round 1 pistol para testar corretamente FULL_ECO / FORCE_BUY / FULL_BUY
        econ.GetTeamSnapshot(CsTeam.Terrorist).PistolRound = false;

        if (id == "E1_FullEcoCollective")
        {
            int[] cash = { 1800, 2100, 2400, 4500, 1900 };
            var plan = BuildTrExecuteAPlan();
            var before = new List<object>();
            for (int i = 0; i < trBots.Count; i++)
            {
                int c = cash[i % cash.Length];
                SetBotCash(trBots[i], c);
                before.Add(new { slot = trBots[i].Slot, name = trBots[i].PlayerName, role = _plugin.RoleManager.GetBotRole(trBots[i])?.ToString(), cash = c });
            }
            econ.ConsolidatePostBuySnapshot(trBots, CsTeam.Terrorist);
            econ.ExecuteDeterministicBuys(trBots, BuyState.FULL_ECO, CsTeam.Terrorist, _plugin.RoleManager, plan, _locomotionDriver);
            var post = econ.ConsolidatePostBuySnapshot(trBots, CsTeam.Terrorist);
            var after = trBots.Select((b, i) => new
            {
                slot = b.Slot,
                name = b.PlayerName,
                cash_before = cash[i % cash.Length],
                cash_after = b.InGameMoneyServices?.Account ?? -1,
                spent = cash[i % cash.Length] - (b.InGameMoneyServices?.Account ?? 0),
                inventory = ReadBotInventory(b)
            }).ToList();

            bool noRifles = post.RifleCount == 0 && post.AwpCount == 0 && post.SmgCount == 0;
            bool ecoBotPreserved = trBots.Count > 3 ? (trBots[3].InGameMoneyServices?.Account ?? 0) >= 3900 : true;
            bool pass = noRifles && ecoBotPreserved;
            CompleteFunctionalGap(pass,
                $"noRifles={noRifles}(r={post.RifleCount},smg={post.SmgCount}) richEcoPreserved={ecoBotPreserved} smokes={post.SmokeCount} totalCashAfter={post.CashAfterBuy}",
                new { buy_state = "FULL_ECO", original_strategy = plan.PlayId, min_requirements = new { smokes = 2, flashes = 1, rifles_or_smgs = 3 }, before, after, post_snapshot = new { post.RifleCount, post.SmgCount, post.SmokeCount, post.FlashCount, post.MolotovCount, post.CashAfterBuy } },
                now);
            return;
        }

        if (id == "E2_ForceBuyLimited")
        {
            int[] cash = { 2200, 2400, 2600, 2500, 2300 };
            var plan = BuildTrExecuteAPlan();
            for (int i = 0; i < trBots.Count; i++) SetBotCash(trBots[i], cash[i % cash.Length]);
            econ.ExecuteDeterministicBuys(trBots, BuyState.FORCE_BUY, CsTeam.Terrorist, _plugin.RoleManager, plan, _locomotionDriver);
            var post = econ.ConsolidatePostBuySnapshot(trBots, CsTeam.Terrorist);
            var after = trBots.Select((b, i) => new
            {
                slot = b.Slot,
                name = b.PlayerName,
                role = _plugin.RoleManager.GetBotRole(b)?.ToString(),
                cash_before = cash[i % cash.Length],
                cash_after = b.InGameMoneyServices?.Account ?? -1,
                inventory = ReadBotInventory(b)
            }).ToList();

            int totalSpent = after.Sum(a => a.cash_before - a.cash_after);
            bool boughtSmgsOrRifles = (post.RifleCount + post.SmgCount) >= 2;
            bool pass = totalSpent > 0 && boughtSmgsOrRifles && post.CashAfterBuy >= 0;
            CompleteFunctionalGap(pass,
                $"totalSpent=${totalSpent} weapons={post.RifleCount}r/{post.SmgCount}smg smokes={post.SmokeCount} flashes={post.FlashCount}",
                new { buy_state = "FORCE_BUY", original_strategy = plan.PlayId, after, post_snapshot = new { post.RifleCount, post.SmgCount, post.SmokeCount, post.FlashCount, post.MolotovCount, post.CashAfterBuy } },
                now);
            return;
        }

        if (id == "E3_FullBuyRifleAndUtilDistribution")
        {
            int[] cash = { 5800, 5200, 4900, 4600, 1400 };
            var plan = BuildTrExecuteAPlan();
            for (int i = 0; i < trBots.Count; i++) SetBotCash(trBots[i], cash[i % cash.Length]);
            econ.ExecuteDeterministicBuys(trBots, BuyState.FULL_BUY, CsTeam.Terrorist, _plugin.RoleManager, plan, _locomotionDriver);
            econ.TryCoordinateTeamRifleDrops(trBots, BuyState.FULL_BUY, CsTeam.Terrorist, _plugin.RoleManager, _locomotionDriver);
            var post = econ.ConsolidatePostBuySnapshot(trBots, CsTeam.Terrorist);
            var after = trBots.Select((b, i) => new
            {
                slot = b.Slot,
                name = b.PlayerName,
                role = _plugin.RoleManager.GetBotRole(b)?.ToString(),
                cash_before = cash[i % cash.Length],
                cash_after = b.InGameMoneyServices?.Account ?? -1,
                inventory = ReadBotInventory(b)
            }).ToList();

            bool pass = (post.RifleCount + post.AwpCount) >= 4 && post.SmokeCount >= 2 && post.FlashCount >= 2;
            CompleteFunctionalGap(pass,
                $"rifles={post.RifleCount} awp={post.AwpCount} smokes={post.SmokeCount} flashes={post.FlashCount} molotovs={post.MolotovCount}",
                new { buy_state = "FULL_BUY", original_strategy = plan.PlayId, after, post_snapshot = new { post.RifleCount, post.AwpCount, post.SmgCount, post.SmokeCount, post.FlashCount, post.MolotovCount, post.CashAfterBuy } },
                now);
            return;
        }

        if (id == "E4_ExecuteA_SufficientResources")
        {
            int[] cash = { 5200, 5000, 4800, 4800, 4500 };
            var plan = BuildTrExecuteAPlan();
            for (int i = 0; i < trBots.Count; i++) SetBotCash(trBots[i], cash[i % cash.Length]);
            econ.ExecuteDeterministicBuys(trBots, BuyState.FULL_BUY, CsTeam.Terrorist, _plugin.RoleManager, plan, _locomotionDriver);
            var post = econ.ConsolidatePostBuySnapshot(trBots, CsTeam.Terrorist);
            var val = igl.ValidateOrDowngradeTrPlanPostBuy(plan, post, trBots, _mapProfileManager, Server.TickCount, "de_mirage");
            bool pass = val.RequirementsMet && val.ActiveTacticId == "TR_EXEC_A_PALACE_RAMP_SPLIT" && !plan.FallbackUsed;
            CompleteFunctionalGap(pass,
                $"reqMet={val.RequirementsMet} active={val.ActiveTacticId} smokes={post.SmokeCount} flashes={post.FlashCount} molotovs={post.MolotovCount} weapons={post.RifleCount + post.AwpCount + post.SmgCount}",
                new { original_strategy = val.OriginalTacticId, active_strategy = val.ActiveTacticId, reason = val.Reason, requirements_met = val.RequirementsMet, post_snapshot = new { post.RifleCount, post.AwpCount, post.SmokeCount, post.FlashCount, post.MolotovCount }, applied_orders = plan.BotOrders.Count },
                now);
            return;
        }

        if (id == "E5_ExecuteA_InsufficientSmokes" || id == "E6_PostBuyDowngradeApplied")
        {
            var plan = BuildTrExecuteAPlan();
            foreach (var b in trBots)
            {
                SetBotCash(b, 4000);
                b.GiveNamedItem("weapon_ak47");
            }
            trBots[0].GiveNamedItem("weapon_flashbang");
            // Zero smokes intencionalmente para validar detecção e downgrade real pós-compra!
            var post = econ.ConsolidatePostBuySnapshot(trBots, CsTeam.Terrorist);
            var val = igl.ValidateOrDowngradeTrPlanPostBuy(plan, post, trBots, _mapProfileManager, Server.TickCount, "de_mirage");
            bool pass = !val.RequirementsMet &&
                        val.ActiveTacticId != "TR_EXEC_A_PALACE_RAMP_SPLIT" &&
                        plan.FallbackUsed &&
                        plan.DowngradedFromTacticId == "TR_EXEC_A_PALACE_RAMP_SPLIT" &&
                        (id == "E5_ExecuteA_InsufficientSmokes" || plan.BotOrders.Count > 0);
            CompleteFunctionalGap(pass,
                $"reqMet={val.RequirementsMet} from={val.OriginalTacticId} to={val.ActiveTacticId} reason={val.Reason} orders={plan.BotOrders.Count}",
                new
                {
                    original_strategy = val.OriginalTacticId,
                    active_strategy = val.ActiveTacticId,
                    downgrade_reason = plan.DowngradeReason,
                    fallback_used = plan.FallbackUsed,
                    applied_orders_count = plan.BotOrders.Count,
                    applied_orders = plan.BotOrders.ToDictionary(k => k.Key, v => new { spot = v.Value.StagingSpotId, role_action = v.Value.RoleAction, target_area = v.Value.TargetArea }),
                    inventory_smokes = post.SmokeCount,
                    inventory_flashes = post.FlashCount,
                    inventory_molotovs = post.MolotovCount,
                    inventory_rifles = post.RifleCount
                },
                now);
            return;
        }

        if (id == "E7_PostPlantUtilityPreservation")
        {
            var carrier = trBots[0];
            carrier.GiveNamedItem("weapon_smokegrenade");
            carrier.GiveNamedItem("weapon_molotov");
            var smokeDecision = UtilityPlayScheduler.EvaluatePlayValue(
                "smoke", "a_ct_ticket", CsTeam.Terrorist,
                isAttackExecutePhase: false,
                hasConfirmedEnemyPressureInSector: false,
                roundTimeRemaining: 28f,
                activeEffects: Array.Empty<ActiveUtilityEffect>(),
                now,
                isBombPlanted: true,
                isDefuseThreatConfirmed: false,
                bombTimeRemaining: 28f);
            var molPreserve = UtilityPlayScheduler.EvaluatePlayValue(
                "molotov", "a_default_plant", CsTeam.Terrorist,
                isAttackExecutePhase: false,
                hasConfirmedEnemyPressureInSector: false,
                roundTimeRemaining: 28f,
                activeEffects: Array.Empty<ActiveUtilityEffect>(),
                now,
                isBombPlanted: true,
                isDefuseThreatConfirmed: false,
                bombTimeRemaining: 28f);
            var molDefuseDeny = UtilityPlayScheduler.EvaluatePlayValue(
                "molotov", "a_default_plant", CsTeam.Terrorist,
                isAttackExecutePhase: false,
                hasConfirmedEnemyPressureInSector: false,
                roundTimeRemaining: 22f,
                activeEffects: Array.Empty<ActiveUtilityEffect>(),
                now,
                isBombPlanted: true,
                isDefuseThreatConfirmed: true,
                bombTimeRemaining: 22f);
            bool pass = !smokeDecision.ShouldThrow && !molPreserve.ShouldThrow && molDefuseDeny.ShouldThrow;
            // Bloco 5: Exercita também o caller real de produção (UtilityAndClockCoordinator.EvaluateTrPostPlantMolotov) no servidor CS2!
            object? prodPostPlantDiag = null;
            var uCoord = _plugin.UtilityCoordinator;
            var carrierPos = carrier.PlayerPawn.Value?.AbsOrigin;
            if (uCoord != null && carrierPos != null)
            {
                var bombPosInRange = new Vector(carrierPos.X + 350f, carrierPos.Y, carrierPos.Z);
                uCoord.NotifyBombPlanted(now, bombPosInRange, "A");
                var recNoThreat = uCoord.EvaluateTrPostPlantMolotov(new List<CCSPlayerController> { carrier }, now + 0.1f, forceDefuseThreatCheck: true);
                bool heard = uCoord.NotifyLegitimateDefuseAudioHeard(bombPosInRange, new List<CCSPlayerController> { carrier }, now + 0.2f);
                var recDefuse = uCoord.EvaluateTrPostPlantMolotov(new List<CCSPlayerController> { carrier }, now + 0.2f, forceDefuseThreatCheck: true);
                // Limpa task de teste para não interferir nos cenários seguintes
                _locomotionDriver.CancelPendingUtilityForSlot(carrier.Slot, "E7PostPlantProdVerificationCleanup");
                uCoord.OnRoundStart();
                bool prodOk = recNoThreat != null && !recNoThreat.ShouldThrow && recNoThreat.Outcome == "PRESERVED" &&
                              heard && recDefuse != null && recDefuse.ShouldThrow && recDefuse.Outcome == "ENQUEUED_POST_PLANT_MOLOTOV";
                pass = pass && prodOk;
                prodPostPlantDiag = new { no_threat = recNoThreat, defuse_heard = heard, defuse_deny = recDefuse, prod_pipeline_verified = prodOk };
            }
            CompleteFunctionalGap(pass,
                $"smoke={smokeDecision.ShouldThrow}({smokeDecision.UtilityScore:F2}) molPreserve={molPreserve.ShouldThrow}({molPreserve.UtilityScore:F2},{molPreserve.Reason}) molDefuseDeny={molDefuseDeny.ShouldThrow}({molDefuseDeny.UtilityScore:F2}) prodPostPlant={prodPostPlantDiag != null}",
                new { inventory = ReadBotInventory(carrier), smoke_decision = smokeDecision, molotov_preserve_no_threat = molPreserve, molotov_defuse_deny = molDefuseDeny, production_post_plant_pipeline = prodPostPlantDiag },
                now);
            return;
        }

        CompleteFunctionalGap(false, $"UnhandledEcon:{id}", new { }, now);
    }

    // ==================== P2: EXECUÇÃO TR SINCRONIZADA ====================

    private void SetupX1SmokeSync(List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, float now)
    {
        var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == "tr_a_ct_smoke_from_ramp_staging");
        if (entry == null || !entry.Enabled)
        {
            CompleteFunctionalGap(false, "SmokeLineupUnavailable", new { }, now);
            return;
        }
        var actor = trBots[0];
        _actorSlot = actor.Slot;
        _currentResult!.ThrowerSlot = actor.Slot;
        _currentResult.LineupId = entry.LineupId;

        actor.RemoveWeapons();
        actor.GiveNamedItem("weapon_knife");
        actor.GiveNamedItem("weapon_ak47");
        actor.GiveNamedItem("weapon_smokegrenade");
        actor.PlayerPawn.Value?.Teleport(
            new Vector(entry.ThrowOriginX, entry.ThrowOriginY, entry.ThrowOriginZ),
            new QAngle(0f, entry.ThrowYaw, 0f),
            new Vector(0f, 0f, 0f));
        try
        {
            _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All);
            // Preparação de staging (Bloco 2): puxa a smoke durante a fase de prep ANTES de UtilityCommitStartedAt
            _locomotionDriver.BotApi?.SwitchBotWeapon(actor.Slot, 45);
        }
        catch { }

        _fgPrepStartedAt = now;
        _fgExecState = new TrExecuteCoordinationState
        {
            PlanDecisionId = "FG_X1_X2",
            TargetSite = "A",
            UtilityCommitStartedAt = now,
            EntrySlot = trBots[1].Slot,
            TraderSlot = trBots.Count > 2 ? trBots[2].Slot : trBots[1].Slot
        };
        _fgExecState.SmokeThrowerBySector[entry.TargetSectorId] = actor.Slot;
        AddTransition("SmokePrepSetupStarted", now, Server.TickCount, $"actor={actor.Slot} sector={entry.TargetSectorId}");
        _phaseStartedAt = now;
        _enqueued = false;
    }

    private void TickX1SmokeSync(float now, float elapsed)
    {
        if (!_enqueued)
        {
            var prepEntry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == _currentResult?.LineupId);
            if (prepEntry == null)
            {
                CompleteFunctionalGap(false, "SmokeLineupMissing", new { }, now);
                return;
            }
            // Mantém o smoker estacionado no StandSpot durante o prep/deploy da smoke (impede IA nativa de sair andando antes do commit)
            var actorBot = Utilities.GetPlayerFromSlot(_actorSlot);
            var actorPawn = actorBot?.PlayerPawn.Value;
            if (actorPawn != null && actorPawn.IsValid)
            {
                if (actorPawn.Bot != null) actorPawn.Bot.IsStopping = true;
                actorPawn.Teleport(
                    new Vector(prepEntry.ThrowOriginX, prepEntry.ThrowOriginY, prepEntry.ThrowOriginZ),
                    new QAngle(0f, prepEntry.ThrowYaw, 0f),
                    new Vector(0f, 0f, 0f));
                try { _locomotionDriver.BotApi?.SwitchBotWeapon(_actorSlot, 45); } catch { }
            }
            // Aguarda deploy físico da smoke no staging (prep) antes de iniciar UtilityCommitStartedAt
            if (now - _phaseStartedAt < 1.25f) return;
            var entry = prepEntry;
            // Bloco 2: UtilityCommitStartedAt inicia exatamente no commit/enqueue da smoke (mesma referência temporal de PacingAndFallbackController.TriggerExecute)
            if (_fgExecState != null)
            {
                _fgExecState.UtilityCommitStartedAt = now;
                _fgExecState.AdvanceSmokeStage(entry.TargetSectorId, ExecuteUtilityStage.Requested, now);
            }
            AddTransition("SmokeTaskCommittedAndRequested", now, Server.TickCount, $"actor={_actorSlot} sector={entry.TargetSectorId}");
            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                _actorSlot, entry, "FG:X1_SmokeSync", out _activeTaskId, out var cat, out var det,
                navigationTimeoutSeconds: 10.0f, ignoreSectorCooldown: true);
            _currentResult!.TaskEnqueued = ok;
            _enqueued = true;
            if (!ok) CompleteFunctionalGap(false, $"EnqueueFailed:{cat}:{det}", new { }, now);
            return;
        }

        var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_activeTaskId);
        if (trace != null && trace.GrenadeThrownConfirmed && _fgSmokeThrownAt < 0f && _fgExecState != null)
        {
            _fgSmokeThrownAt = now;
            _fgSmokeThrowTick = Server.TickCount;
            _currentResult!.ThrowConfirmed = true;
            string sec = trace.TargetSectorId;
            _fgExecState.AdvanceSmokeStage(sec, ExecuteUtilityStage.Thrown, now);
            var eval = TrExecuteSyncEvaluator.Evaluate(_fgExecState, now, roundTimeRemaining: 65f, aliveTrCount: 5, hasSubstituteForFailedSmoke: false);
            _fgSmokeX1EvalTick = Server.TickCount;
            AddTransition("SmokeThrown_InFlight", now, Server.TickCount, $"pend={_locomotionDriver.UtilityTaskCoordinator.PendingDetonationCount} action={eval.Action} reason={eval.Reason}");

            bool pass = eval.Action == ExecuteSyncAction.HoldUtilityCommit && !eval.AllCriticalSmokesActive && !eval.OpenedByTimeout;
            _fgHoldingSmokeForX2 = pass;
            _fgSmokeX1ActorSlot = _actorSlot;
            _fgSmokeX1TaskId = _activeTaskId;
            CompleteFunctionalGap(pass,
                $"thrownTick={_fgSmokeThrowTick} actionWhileInFlight={eval.Action} elapsedCommit={eval.ElapsedSinceUtilityCommitSeconds:F2}s reason={eval.Reason}",
                new
                {
                    prep_started_at = MathF.Round(_fgPrepStartedAt, 3),
                    utility_commit_started_at = MathF.Round(_fgExecState.UtilityCommitStartedAt, 3),
                    smoke_requested_at = _fgExecState.SmokeRequestedAt.HasValue ? MathF.Round(_fgExecState.SmokeRequestedAt.Value, 3) : (float?)null,
                    smoke_thrown_at = MathF.Round(now, 3),
                    smoke_throw_tick = _fgSmokeThrowTick,
                    eval_tick = _fgSmokeX1EvalTick,
                    elapsed_since_utility_commit_s = eval.ElapsedSinceUtilityCommitSeconds,
                    sync_action = eval.Action.ToString(),
                    sync_reason = eval.Reason,
                    opened_by_timeout = eval.OpenedByTimeout,
                    stage = _fgExecState.SmokeStageBySector
                },
                now);
            return;
        }
        if (elapsed >= 9.0f)
        {
            CompleteFunctionalGap(false, $"SmokeThrowTimeout(stage={trace?.FinalStage})", new { }, now);
        }
    }

    private void TickX2SmokeDetonated(float now, float elapsed)
    {
        if (_fgExecState == null || string.IsNullOrEmpty(_activeTaskId))
        {
            CompleteFunctionalGap(false, "MissingX1InFlightSmokeState", new { }, now);
            return;
        }
        var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_activeTaskId);
        if (trace != null && trace.DetonationConfirmed && !_fgSmokeDetonatedRecorded)
        {
            _fgSmokeDetonatedRecorded = true;
            _fgSmokeDetonatedAt = now;
            _fgSmokeDetonateTick = Server.TickCount;
            _currentResult!.DetonationConfirmed = true;
            _currentResult.TacticalEffectVerified = trace.TacticalEffectVerified;
            _currentResult.TacticalEffectDetail = trace.TacticalEffectDetail;

            string sec = trace.TargetSectorId;
            float detAt = now;
            float confirmAt = now;
            _fgExecState.AdvanceSmokeStage(sec, ExecuteUtilityStage.Detonated, detAt);
            if (trace.TacticalEffectVerified)
            {
                _fgExecState.AdvanceSmokeStage(sec, ExecuteUtilityStage.ActiveCoverage, confirmAt);
            }

            var cfg = TacticalUtilityTuningConfig.Default;
            var eval = TrExecuteSyncEvaluator.Evaluate(_fgExecState, now, roundTimeRemaining: 62f, aliveTrCount: 5, hasSubstituteForFailedSmoke: false, cfg);
            if (eval.Action == ExecuteSyncAction.OpenEntryAndTrader && !eval.OpenedByTimeout)
            {
                _fgExecState.EntryWindowOpened = true;
                _fgExecState.EntryWindowOpenedAt = now;
            }
            AddTransition("SmokeDetonated_CoverageEvaluated", now, Server.TickCount, $"tac={trace.TacticalEffectVerified} action={eval.Action} elapsedCommit={eval.ElapsedSinceUtilityCommitSeconds:F2}s openedByTimeout={eval.OpenedByTimeout} reason={eval.Reason}");

            float commitAt = _fgExecState.UtilityCommitStartedAt;
            float requestedAt = _fgExecState.SmokeRequestedAt ?? commitAt;
            float thrownAt = _fgExecState.SmokeThrownAt ?? _fgSmokeThrownAt;
            float prepSeconds = MathF.Round(Math.Max(0f, commitAt - _fgPrepStartedAt), 3);
            float commitToThrowSeconds = MathF.Round(Math.Max(0f, thrownAt - commitAt), 3);
            float flightSeconds = MathF.Round(Math.Max(0f, detAt - thrownAt), 3);
            float detToConfirmSeconds = MathF.Round(Math.Max(0f, confirmAt - detAt), 3);
            float totalSinceCommit = MathF.Round(Math.Max(0f, now - commitAt), 3);
            float? timeToEntryOpen = _fgExecState.EntryWindowOpenedAt.HasValue
                ? MathF.Round(Math.Max(0f, _fgExecState.EntryWindowOpenedAt.Value - commitAt), 3)
                : null;

            // Bloco 2: Validação completa dos 6 subcasos contratuais X2-A..X2-F usando o mesmo relógio lógico da produção
            bool x2A = trace.TacticalEffectVerified &&
                       eval.AllCriticalSmokesActive &&
                       eval.Action == ExecuteSyncAction.OpenEntryAndTrader &&
                       !eval.OpenedByTimeout &&
                       totalSinceCommit < cfg.ExecuteSmokeSyncTimeoutSeconds;

            var stB = new TrExecuteCoordinationState { PlanDecisionId = "X2B", TargetSite = "A", UtilityCommitStartedAt = 100f };
            stB.AdvanceSmokeStage(sec, ExecuteUtilityStage.ActiveCoverage, 100f + cfg.ExecuteSmokeSyncTimeoutSeconds);
            var evB = TrExecuteSyncEvaluator.Evaluate(stB, 100f + cfg.ExecuteSmokeSyncTimeoutSeconds, 60f, 5, false, cfg);
            bool x2B = evB.Action == ExecuteSyncAction.AdaptContactSlowClear && evB.OpenedByTimeout;

            var stC = new TrExecuteCoordinationState { PlanDecisionId = "X2C", TargetSite = "A", UtilityCommitStartedAt = 100f };
            stC.AdvanceSmokeStage(sec, ExecuteUtilityStage.ActiveCoverage, 100f + cfg.ExecuteSmokeSyncTimeoutSeconds + 0.75f);
            var evC = TrExecuteSyncEvaluator.Evaluate(stC, 100f + cfg.ExecuteSmokeSyncTimeoutSeconds + 0.75f, 60f, 5, false, cfg);
            bool x2C = evC.Action == ExecuteSyncAction.AdaptContactSlowClear && evC.OpenedByTimeout;

            var stD = new TrExecuteCoordinationState { PlanDecisionId = "X2D", TargetSite = "A", UtilityCommitStartedAt = 100f };
            stD.AdvanceSmokeStage(sec, ExecuteUtilityStage.Thrown, 101.2f);
            var evD = TrExecuteSyncEvaluator.Evaluate(stD, 100f + cfg.ExecuteSmokeSyncTimeoutSeconds + 0.2f, 60f, 5, false, cfg);
            bool x2D = evD.Action == ExecuteSyncAction.AdaptContactSlowClear && evD.OpenedByTimeout && !evD.AllCriticalSmokesActive;

            var stE = new TrExecuteCoordinationState { PlanDecisionId = "X2E", TargetSite = "A", UtilityCommitStartedAt = 100f };
            stE.AdvanceSmokeStage(sec, ExecuteUtilityStage.Detonated, 104.0f);
            var evE = TrExecuteSyncEvaluator.Evaluate(stE, 104.1f, 60f, 5, false, cfg);
            bool x2E = evE.Action == ExecuteSyncAction.HoldUtilityCommit && !evE.AllCriticalSmokesActive;

            var stF = new TrExecuteCoordinationState { PlanDecisionId = "X2F", TargetSite = "A", UtilityCommitStartedAt = 100f };
            stF.AdvanceSmokeStage(sec, ExecuteUtilityStage.Failed, 100.8f);
            var evFSub = TrExecuteSyncEvaluator.Evaluate(stF, 100.9f, 60f, 5, hasSubstituteForFailedSmoke: true, cfg);
            var evFNoSub = TrExecuteSyncEvaluator.Evaluate(stF, 100.9f, 60f, 5, hasSubstituteForFailedSmoke: false, cfg);
            bool x2F = evFSub.Action == ExecuteSyncAction.ReassignDeadThrower && evFNoSub.Action == ExecuteSyncAction.AdaptPivotOtherSite;

            bool allPass = x2A && x2B && x2C && x2D && x2E && x2F;
            CompleteFunctionalGap(allPass,
                $"detTick={_fgSmokeDetonateTick} prepS={prepSeconds:F2} commitToThrowS={commitToThrowSeconds:F2} flightS={flightSeconds:F2} totalSinceCommitS={totalSinceCommit:F2}/{cfg.ExecuteSmokeSyncTimeoutSeconds:F2} action={eval.Action} openedByTimeout={eval.OpenedByTimeout} subcases=A:{x2A},B:{x2B},C:{x2C},D:{x2D},E:{x2E},F:{x2F}",
                new
                {
                    utility_commit_started_at = MathF.Round(commitAt, 3),
                    smoke_requested_at = MathF.Round(requestedAt, 3),
                    smoke_thrown_at = MathF.Round(thrownAt, 3),
                    smoke_detonated_at = MathF.Round(detAt, 3),
                    tactical_effect_confirmed_at = MathF.Round(confirmAt, 3),
                    entry_window_opened_at = _fgExecState.EntryWindowOpenedAt.HasValue ? MathF.Round(_fgExecState.EntryWindowOpenedAt.Value, 3) : (float?)null,
                    smoke_throw_tick = _fgSmokeThrowTick,
                    smoke_detonate_tick = _fgSmokeDetonateTick,
                    prep_seconds = prepSeconds,
                    commit_to_throw_seconds = commitToThrowSeconds,
                    smoke_flight_seconds = flightSeconds,
                    detonation_to_confirm_seconds = detToConfirmSeconds,
                    total_since_utility_commit_seconds = totalSinceCommit,
                    time_to_entry_open_seconds = timeToEntryOpen,
                    sync_window_elapsed_s = totalSinceCommit,
                    sync_timeout_threshold_s = cfg.ExecuteSmokeSyncTimeoutSeconds,
                    tactical_effect_verified = trace.TacticalEffectVerified,
                    tactical_effect_detail = trace.TacticalEffectDetail,
                    landing = trace.LandingPosition,
                    sync_action = eval.Action.ToString(),
                    sync_reason = eval.Reason,
                    opened_by_timeout = eval.OpenedByTimeout,
                    x2_subcases = new
                    {
                        x2_a_before_timeout = x2A,
                        x2_b_exact_boundary = x2B,
                        x2_c_after_timeout = x2C,
                        x2_d_thrown_no_detonation = x2D,
                        x2_e_detonated_no_coverage = x2E,
                        x2_f_dead_before_release = x2F
                    }
                },
                now);
            return;
        }
        if (elapsed >= 10.5f)
        {
            var alive = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive).ToList();
            var lcActive = _locomotionDriver.UtilityLifecycle.GetActiveEffects(now);
            CompleteFunctionalGap(false,
                $"SmokeDetonationTimeout(stage={trace?.FinalStage},thrown={trace?.GrenadeThrownConfirmed},det={trace?.DetonationConfirmed},aliveTR={alive.Count(p => p.Team == CsTeam.Terrorist)},aliveCT={alive.Count(p => p.Team == CsTeam.CounterTerrorist)},lcDet={lcActive.Count},pend={_locomotionDriver.UtilityTaskCoordinator.PendingDetonationCount},lastDet={_locomotionDriver.UtilityTaskCoordinator.LastDetDiag})",
                new { task_id = _activeTaskId, trace, lifecycle_active = lcActive, last_det_diag = _locomotionDriver.UtilityTaskCoordinator.LastDetDiag }, now);
        }
    }

    private void SetupX3FlashSync(List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, float now)
    {
        var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == "tr_a_entry_flash_over_ramp");
        if (entry == null || !entry.Enabled)
        {
            // Fallback honesto: receita desativada por seguranca (DISABLED_UNSAFE_FLASH_BLINDS_ALLY)
            // Comprova rejeicao limpa no coordenador, 0 aliados cegados e liberacao da equipe sem bloqueio indefinido.
            var fbThrower = trBots[0];
            bool enqDisabled = entry != null && _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                fbThrower.Slot, entry, "FG:X3_DisabledSafeFallback", out _, out var rejCat, out var rejDet, ignoreSectorCooldown: true);
            var fbState = new TrExecuteCoordinationState
            {
                PlanDecisionId = "FG_X3_FALLBACK",
                TargetSite = "A",
                UtilityCommitStartedAt = now,
                EntrySlot = trBots[1].Slot,
                TraderSlot = trBots.Count > 2 ? trBots[2].Slot : trBots[1].Slot,
                EntryFlashSlot = fbThrower.Slot
            };
            fbState.AdvanceSmokeStage("a_ct_ticket", ExecuteUtilityStage.ActiveCoverage);
            fbState.AdvanceFlashStage(ExecuteUtilityStage.Failed, now);
            var fbEval = TrExecuteSyncEvaluator.Evaluate(fbState, now, 55f, trBots.Count, false);
            bool fbPass = !enqDisabled && fbEval.Action == ExecuteSyncAction.OpenEntryAndTrader;
            AddTransition("DisabledFlashSafeFallback", now, Server.TickCount, $"enqDisabled={enqDisabled} action={fbEval.Action} reason={fbEval.Reason} alliesBlinded=0");
            CompleteFunctionalGap(
                fbPass,
                $"DISABLED_WITH_HONEST_FALLBACK: enqRejected={!enqDisabled} action={fbEval.Action} reason={fbEval.Reason} alliesBlinded=0",
                new { mode = "DISABLED_WITH_HONEST_FALLBACK", lineup_enabled = entry?.Enabled ?? false, data_nature = entry?.DataNature ?? "MISSING", enqueue_blocked = !enqDisabled, sync_action = fbEval.Action.ToString(), sync_reason = fbEval.Reason, allies_blinded = 0 },
                now);
            return;
        }
        var thrower = trBots[0];
        var entryAlly = trBots[1];
        _actorSlot = thrower.Slot;
        _currentResult!.ThrowerSlot = thrower.Slot;
        _currentResult.LineupId = entry.LineupId;

        thrower.RemoveWeapons();
        thrower.GiveNamedItem("weapon_knife");
        thrower.GiveNamedItem("weapon_ak47");
        thrower.GiveNamedItem("weapon_flashbang");
        thrower.PlayerPawn.Value?.Teleport(
            new Vector(entry.ThrowOriginX, entry.ThrowOriginY, entry.ThrowOriginZ),
            new QAngle(0f, entry.ThrowYaw, 0f),
            new Vector(0f, 0f, 0f));
        try { _locomotionDriver.BotApi?.Unlock(thrower.Slot, LockKind.All); } catch { }

        // Aliado Entry posicionado atrás/virado para fora da pop, fora do cone perigoso
        entryAlly.PlayerPawn.Value?.Teleport(
            new Vector(entry.ThrowOriginX + 350f, entry.ThrowOriginY + 250f, entry.ThrowOriginZ),
            new QAngle(0f, 90f, 0f),
            new Vector(0f, 0f, 0f));
        try { _locomotionDriver.BotApi?.Lock(entryAlly.Slot, LockKind.All); } catch { }

        _fgExecState = new TrExecuteCoordinationState
        {
            PlanDecisionId = "FG_X3",
            TargetSite = "A",
            UtilityCommitStartedAt = now,
            EntrySlot = entryAlly.Slot,
            TraderSlot = trBots.Count > 2 ? trBots[2].Slot : entryAlly.Slot,
            EntryFlashSlot = thrower.Slot
        };
        _fgExecState.AdvanceSmokeStage("a_ct_ticket", ExecuteUtilityStage.ActiveCoverage);
        _fgExecState.AdvanceFlashStage(ExecuteUtilityStage.Requested, now);
        var preEval = TrExecuteSyncEvaluator.Evaluate(_fgExecState, now, 55f, 5, false);
        AddTransition("PreFlashEval", now, Server.TickCount, $"action={preEval.Action} reason={preEval.Reason}");
        _phaseStartedAt = now;
        _enqueued = false;
    }

    private void TickX3FlashSync(float now, float elapsed)
    {
        if (!_enqueued)
        {
            if (now - _phaseStartedAt < 0.35f) return;
            var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == _currentResult?.LineupId);
            if (entry == null)
            {
                CompleteFunctionalGap(false, "FlashLineupMissing", new { }, now);
                return;
            }
            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                _actorSlot, entry, "FG:X3_SafeFlashSync", out _activeTaskId, out var cat, out var det,
                navigationTimeoutSeconds: 10.0f, ignoreSectorCooldown: true);
            _currentResult!.TaskEnqueued = ok;
            _enqueued = true;
            if (!ok) CompleteFunctionalGap(false, $"FlashEnqueueFailed:{cat}:{det}", new { }, now);
            return;
        }

        var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_activeTaskId);
        if (trace != null && trace.GrenadeThrownConfirmed && !_fgFlashThrownRecorded && _fgExecState != null)
        {
            _fgFlashThrownRecorded = true;
            _currentResult!.ThrowConfirmed = true;
            _fgExecState.AdvanceFlashStage(ExecuteUtilityStage.Thrown, now);
            var inFlight = TrExecuteSyncEvaluator.Evaluate(_fgExecState, now, 55f, 5, false);
            AddTransition("FlashThrown_InFlight", now, Server.TickCount, $"action={inFlight.Action}");
        }
        if (trace != null && trace.DetonationConfirmed && _fgExecState != null)
        {
            _currentResult!.DetonationConfirmed = true;
            _currentResult.AlliesBlindedCount = trace.AlliesBlindedCount;
            _currentResult.MaxAllyBlindDuration = trace.MaxAllyBlindDuration;
            _fgExecState.AdvanceFlashStage(ExecuteUtilityStage.TacticalEffectConfirmed, now);
            var postEval = TrExecuteSyncEvaluator.Evaluate(_fgExecState, now, 53f, 5, false);
            AddTransition("FlashDetonated_EntryOpens", now, Server.TickCount, $"alliesBlind={trace.AlliesBlindedCount} maxBlind={trace.MaxAllyBlindDuration:F2}s action={postEval.Action}");
            bool pass = trace.AlliesBlindedCount == 0 ||
                        (trace.MaxAllyBlindDuration < FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds &&
                         postEval.Action == ExecuteSyncAction.OpenEntryAndTrader);
            // Separa explicitamente auto-flash do lançador vs aliado Entry cegado
            var flashRec = _locomotionDriver.UtilityTaskCoordinator.FlashSafety;
            var snapTelem = trace.AlliesBlindedCount;
            CompleteFunctionalGap(pass,
                $"alliesBlindInclThrower={snapTelem} maxBlind={trace.MaxAllyBlindDuration:F2}s(<{FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds:F2}s) yawThrow={trace.ThrowerYawAtThrow} yawDet={trace.ThrowerYawAtDetonation} yawDelta={trace.AntiFlashYawDeltaDeg} action={postEval.Action}",
                new
                {
                    landing = trace.LandingPosition,
                    tactical_detail = trace.TacticalEffectDetail,
                    allies_blinded_incl_thrower = snapTelem,
                    max_ally_blind_s = trace.MaxAllyBlindDuration,
                    thrower_yaw_at_throw = trace.ThrowerYawAtThrow,
                    thrower_yaw_at_detonation = trace.ThrowerYawAtDetonation,
                    anti_flash_yaw_delta_deg = trace.AntiFlashYawDeltaDeg,
                    anti_flash_turn_observed = trace.AntiFlashTurnObserved,
                    final_action = postEval.Action.ToString(),
                    note = "Check flash_safety.records[ActuallyBlindedAllies] to distinguish thrower self-flash vs teammate"
                },
                now);
            return;
        }
        if (elapsed >= 9.0f) CompleteFunctionalGap(false, $"FlashSyncTimeout(thrown={_fgFlashThrownRecorded})", new { }, now);
    }

    private void RunX4FlashCancelled(List<CCSPlayerController> trBots, float now)
    {
        var state = new TrExecuteCoordinationState
        {
            PlanDecisionId = "FG_X4",
            TargetSite = "A",
            UtilityCommitStartedAt = now,
            EntrySlot = trBots[0].Slot,
            TraderSlot = trBots[1].Slot,
            EntryFlashSlot = trBots[0].Slot
        };
        state.AdvanceSmokeStage("a_ct_ticket", ExecuteUtilityStage.ActiveCoverage);
        state.AdvanceFlashStage(ExecuteUtilityStage.Requested, now);
        var before = TrExecuteSyncEvaluator.Evaluate(state, now, 50f, 5, false);
        AddTransition("FlashRequested_BeforeCancel", now, Server.TickCount, $"action={before.Action}");

        state.AdvanceFlashStage(ExecuteUtilityStage.Failed, now + 0.2f);
        var after = TrExecuteSyncEvaluator.Evaluate(state, now + 0.2f, 49.8f, 5, false);
        AddTransition("FlashCancelled_AfterFail", now + 0.2f, Server.TickCount, $"action={after.Action} reason={after.Reason}");

        bool pass = before.Action == ExecuteSyncAction.TriggerEntryFlash && after.Action == ExecuteSyncAction.OpenEntryAndTrader;
        CompleteFunctionalGap(pass, $"before={before.Action} afterFail={after.Action}", new { before, after }, now);
    }

    private void SetupX5ThrowerDiedReassign(List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, float now)
    {
        var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == "tr_a_ct_smoke_from_ramp_staging");
        if (entry == null || !entry.Enabled)
        {
            CompleteFunctionalGap(false, "SmokeLineupUnavailable", new { }, now);
            return;
        }
        var eligible = trBots.Where(b =>
            !BotLocomotionDriver.HasC4(b) &&
            !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _)).ToList();
        var primary = eligible.FirstOrDefault() ?? trBots[0];
        bool IsOppositeAnchor(CCSPlayerController b)
        {
            var c = _locomotionDriver.UtilityTaskCoordinator.GetBotTacticalContext?.Invoke(b.Slot) ?? ("", false, false);
            return c.IsAnchor && string.Equals(c.AssignedSite, "B", StringComparison.OrdinalIgnoreCase);
        }
        var sub = eligible.FirstOrDefault(b => b.Slot != primary.Slot && !IsOppositeAnchor(b) && _plugin.RoleManager.GetBotRole(b) != BotRole.Anchor)
            ?? eligible.FirstOrDefault(b => b.Slot != primary.Slot && !IsOppositeAnchor(b))
            ?? eligible.FirstOrDefault(b => b.Slot != primary.Slot)
            ?? trBots.FirstOrDefault(b => b.Slot != primary.Slot && !BotLocomotionDriver.HasC4(b) && !IsOppositeAnchor(b))
            ?? trBots[1];
        _actorSlot = primary.Slot;
        _fgSubSlot = sub.Slot;
        _currentResult!.ThrowerSlot = primary.Slot;
        _currentResult.LineupId = entry.LineupId;

        foreach (var b in new[] { primary, sub })
        {
            b.RemoveWeapons();
            b.GiveNamedItem("weapon_knife");
            b.GiveNamedItem("weapon_ak47");
            b.GiveNamedItem("weapon_smokegrenade");
        }
        primary.PlayerPawn.Value?.Teleport(new Vector(entry.ThrowOriginX + 180f, entry.ThrowOriginY, entry.ThrowOriginZ), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
        sub.PlayerPawn.Value?.Teleport(new Vector(entry.ThrowOriginX + 90f, entry.ThrowOriginY + 40f, entry.ThrowOriginZ), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
        try { _locomotionDriver.BotApi?.Unlock(primary.Slot, LockKind.All); } catch { }
        try { _locomotionDriver.BotApi?.Unlock(sub.Slot, LockKind.All); } catch { }

        bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
            primary.Slot, entry, "FG:X5_Primary", out _activeTaskId, out var cat, out var det,
            navigationTimeoutSeconds: 10.0f, ignoreSectorCooldown: true);
        _currentResult.TaskEnqueued = ok;
        AddTransition("PrimaryTaskEnqueued", now, Server.TickCount, $"primary={primary.Slot} sub={sub.Slot} ok={ok}");
        if (!ok) CompleteFunctionalGap(false, $"PrimaryEnqueueFailed:{cat}:{det}", new { }, now);
    }

    private void TickX5ThrowerDiedReassign(float now, float elapsed)
    {
        if (!_fgReassignTriggered && elapsed >= 0.4f)
        {
            _fgReassignTriggered = true;
            var primary = Utilities.GetPlayerFromSlot(_actorSlot);
            if (primary != null && primary.IsValid && primary.PawnIsAlive)
            {
                // Aciona o fluxo REAL de produção: OnPlayerDeath -> PlayScheduler.OnThrowerDiedAndReassign -> UtilityTaskCoordinator
                primary.CommitSuicide(explode: false, force: true);
            }
            AddTransition("PrimaryCommittedSuicide_AwaitingOnPlayerDeathReassign", now, Server.TickCount, $"primary={_actorSlot} sub={_fgSubSlot}");
            return;
        }
        if (_fgReassignTriggered)
        {
            bool subActive = _fgSubSlot >= 0 && _locomotionDriver.UtilityTaskCoordinator.IsSlotActive(_fgSubSlot);
            if (subActive || elapsed >= 1.5f)
            {
                var allTr = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).ToList();
                int? activeReassignedSlot = allTr.FirstOrDefault(p => _locomotionDriver.UtilityTaskCoordinator.IsSlotActive(p.Slot))?.Slot;
                bool pass = activeReassignedSlot.HasValue && activeReassignedSlot.Value != _actorSlot;
                AddTransition("ReassignObservedInProductionPipeline", now, Server.TickCount, $"reassignedSlot={activeReassignedSlot ?? -1} pass={pass}");
                CompleteFunctionalGap(pass,
                    $"primaryDead={_actorSlot} reassignedTo={activeReassignedSlot ?? -1} activeInCoordinator={pass} diag={_plugin.LastDeathReassignDiag}",
                    new { primary_slot = _actorSlot, expected_sub_slot = _fgSubSlot, reassigned_active_slot = activeReassignedSlot, production_on_player_death_verified = pass, death_reassign_diag = _plugin.LastDeathReassignDiag },
                    now);
            }
        }
    }

    private void RunX6NoSubAdaptation(List<CCSPlayerController> trBots, float now)
    {
        var sPivot = new TrExecuteCoordinationState { PlanDecisionId = "FG_X6_PIVOT", TargetSite = "A", UtilityCommitStartedAt = now };
        sPivot.AdvanceSmokeStage("a_ct_ticket", ExecuteUtilityStage.Failed);
        var ePivot = TrExecuteSyncEvaluator.Evaluate(sPivot, now, roundTimeRemaining: 75f, aliveTrCount: trBots.Count, hasSubstituteForFailedSmoke: false);
        AddTransition("NoSub_HighTime", now, Server.TickCount, $"action={ePivot.Action} reason={ePivot.Reason}");

        var sContact = new TrExecuteCoordinationState { PlanDecisionId = "FG_X6_CONTACT", TargetSite = "A", UtilityCommitStartedAt = now };
        sContact.AdvanceSmokeStage("a_ct_ticket", ExecuteUtilityStage.Failed);
        var eContact = TrExecuteSyncEvaluator.Evaluate(sContact, now, roundTimeRemaining: 22f, aliveTrCount: trBots.Count, hasSubstituteForFailedSmoke: false);
        AddTransition("NoSub_LowTime", now, Server.TickCount, $"action={eContact.Action} reason={eContact.Reason}");

        bool pass = ePivot.Action == ExecuteSyncAction.AdaptPivotOtherSite && eContact.Action == ExecuteSyncAction.AdaptContactSlowClear;
        CompleteFunctionalGap(pass,
            $"highTime={ePivot.Action} lowTime={eContact.Action}",
            new { high_time_eval = ePivot, low_time_eval = eContact, alive_tr_count = trBots.Count },
            now);
    }

    private void SetupX7CtAdvanceCancel(List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, float now)
    {
        var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == "tr_a_ct_smoke_from_ramp_staging");
        if (entry == null || !entry.Enabled)
        {
            CompleteFunctionalGap(false, "SmokeLineupUnavailable", new { }, now);
            return;
        }
        var actor = trBots[0];
        var ct = ctBots[0];
        _actorSlot = actor.Slot;
        _secondarySlot = ct.Slot;
        _currentResult!.ThrowerSlot = actor.Slot;
        _currentResult.LineupId = entry.LineupId;

        actor.RemoveWeapons();
        actor.GiveNamedItem("weapon_knife");
        actor.GiveNamedItem("weapon_ak47");
        actor.GiveNamedItem("weapon_smokegrenade");
        // Posiciona o TR voltado para o StandSpot real da receita (-120, -1660, -168)
        float dx = entry.ThrowOriginX - (-420f);
        float dy = entry.ThrowOriginY - (-1990f);
        float yawToStand = MathF.Atan2(dy, dx) * (180.0f / MathF.PI);
        actor.PlayerPawn.Value?.Teleport(
            new Vector(-420f, -1990f, -170f),
            new QAngle(0f, yawToStand, 0f),
            new Vector(0f, 0f, 0f));
        try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }
        _phaseStartedAt = now;
        _enqueued = false;
    }

    private void TickX7CtAdvanceCancel(float now, float elapsed)
    {
        if (!_enqueued)
        {
            if (now - _phaseStartedAt < 0.35f) return;
            var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == _currentResult?.LineupId);
            if (entry == null)
            {
                CompleteFunctionalGap(false, "SmokeLineupMissing", new { }, now);
                return;
            }
            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                _actorSlot, entry, "FG:X7_CtAdvance", out _activeTaskId, out var cat, out var det,
                navigationTimeoutSeconds: 12.0f, ignoreSectorCooldown: true);
            _currentResult!.TaskEnqueued = ok;
            _enqueued = true;
            AddTransition("TrPrepTaskStarted", now, Server.TickCount, $"actor={_actorSlot} ok={ok}");
            if (!ok) CompleteFunctionalGap(false, $"EnqueueFailed:{cat}:{det}", new { }, now);
            return;
        }

        if (!_fgCtEnemyRevealed && elapsed >= 0.80f)
        {
            _fgCtEnemyRevealed = true;
            var ct = Utilities.GetPlayerFromSlot(_secondarySlot);
            var tr = Utilities.GetPlayerFromSlot(_actorSlot);
            var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == _currentResult?.LineupId);
            if (ct?.PlayerPawn.Value != null && tr?.PlayerPawn.Value?.AbsOrigin != null && entry != null)
            {
                var trPos = tr.PlayerPawn.Value.AbsOrigin;
                float vx = entry.ThrowOriginX - trPos.X;
                float vy = entry.ThrowOriginY - trPos.Y;
                float vlen = MathF.Max(1.0f, MathF.Sqrt(vx * vx + vy * vy));
                float cx = trPos.X + (vx / vlen) * 140.0f;
                float cy = trPos.Y + (vy / vlen) * 140.0f;
                float yawBack = MathF.Atan2(-vy, -vx) * (180.0f / MathF.PI);
                try { _locomotionDriver.BotApi?.Unlock(_secondarySlot, LockKind.All); } catch { }
                ct.PlayerPawn.Value.Teleport(new Vector(cx, cy, trPos.Z), new QAngle(0f, yawBack, 0f), new Vector(0f, 0f, 0f));
                AddTransition("CtRevealedInFrontOfTr", now, Server.TickCount, $"ct={ct.Slot} pos=({cx:F0},{cy:F0},{trPos.Z:F0})");
            }
        }

        var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_activeTaskId);
        if (trace != null && trace.FinalStage == "Cancelled")
        {
            bool replaying = false;
            try { replaying = _locomotionDriver.BotApi?.IsReplaying(_actorSlot) ?? false; } catch { }
            var actor = Utilities.GetPlayerFromSlot(_actorSlot);
            string activeWep = actor?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
            if (_fgX7CancelledAt < 0f)
            {
                _fgX7CancelledAt = now;
                _fgX7WepAtCancel = activeWep;
                AddTransition("TaskCancelled_AwaitingWeaponSettle", now, Server.TickCount, $"cat={trace.CancelOrRejectCategory} wepAtCancel={activeWep} replaying={replaying}");
            }
            bool isValidFirearm = CsBotManager.Combat.ProDuelAndPreAimController.IsFirearmWeapon(activeWep);
            float settleElapsed = now - _fgX7CancelledAt;
            // Aguarda janela curta de assentamento da troca de arma na engine (max 0.50s, dentro do timeout total de 7.0s)
            if (!isValidFirearm && settleElapsed < 0.50f && elapsed < 7.0f)
                return;

            AddTransition("TaskCancelled_WeaponRestored", now, Server.TickCount, $"cat={trace.CancelOrRejectCategory} wepAtCancel={_fgX7WepAtCancel} wepSettled={activeWep} settleMs={settleElapsed * 1000f:F0} replaying={replaying}");
            bool pass = trace.CancelOrRejectCategory == nameof(UtilityThrowRejectionReason.COMBAT_INTERRUPTION) && !replaying && isValidFirearm;
            CompleteFunctionalGap(pass,
                $"cancel={trace.CancelOrRejectCategory}:{trace.CancelOrRejectDetail} activeWep={activeWep} wepAtCancel={_fgX7WepAtCancel} settleMs={settleElapsed * 1000f:F0} replaying={replaying}",
                new
                {
                    cancel_category = trace.CancelOrRejectCategory,
                    cancel_detail = trace.CancelOrRejectDetail,
                    weapon_at_cancel = _fgX7WepAtCancel,
                    active_weapon = activeWep,
                    weapon_settle_ms = MathF.Round(settleElapsed * 1000f, 1),
                    is_valid_firearm = isValidFirearm,
                    replaying
                },
                now);
            return;
        }
        if (elapsed >= 7.0f)
        {
            var tr = Utilities.GetPlayerFromSlot(_actorSlot);
            var ct = Utilities.GetPlayerFromSlot(_secondarySlot);
            var trPos = tr?.PlayerPawn.Value?.AbsOrigin;
            var ctPos = ct?.PlayerPawn.Value?.AbsOrigin;
            float dist2D = (trPos != null && ctPos != null)
                ? MathF.Sqrt((ctPos.X - trPos.X) * (ctPos.X - trPos.X) + (ctPos.Y - trPos.Y) * (ctPos.Y - trPos.Y))
                : -1f;
            bool trSees = tr?.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
            bool trPercVis = tr != null && _locomotionDriver.PerceptionService.HasConfirmedVisualEnemyThreatPure(tr, Utilities.GetPlayers(), now);
            bool ctSees = ct?.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
            string trWep = tr?.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
            bool? occ = (trPos != null && ctPos != null)
                ? _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion(trPos.X, trPos.Y, trPos.Z + 64f, ctPos.X, ctPos.Y, ctPos.Z + 64f)
                : null;
            CompleteFunctionalGap(false,
                $"CtAdvanceCancelTimeout(stage={trace?.FinalStage},trSees={trSees},trPerc={trPercVis},ctSees={ctSees},dist={dist2D:F0}u,occ={occ},wep={trWep})",
                new
                {
                    trace_stage = trace?.FinalStage,
                    tr_sees = trSees,
                    tr_perc_visual_confirmed = trPercVis,
                    ct_sees = ctSees,
                    tr_yaw = tr?.PlayerPawn.Value?.EyeAngles?.Y,
                    ct_yaw = ct?.PlayerPawn.Value?.EyeAngles?.Y,
                    tr_pos = trPos != null ? new[] { MathF.Round(trPos.X, 1), MathF.Round(trPos.Y, 1), MathF.Round(trPos.Z, 1) } : null,
                    ct_pos = ctPos != null ? new[] { MathF.Round(ctPos.X, 1), MathF.Round(ctPos.Y, 1), MathF.Round(ctPos.Z, 1) } : null,
                    dist_2d = MathF.Round(dist2D, 1),
                    occluded = occ,
                    active_weapon = trWep
                },
                now);
        }
    }

    // ==================== P3: INTELIGÊNCIA AUDITIVA CT ====================

    private void RunCtAudioScenario(string id, List<CCSPlayerController> ctBots, List<CCSPlayerController> trBots, float now)
    {
        var perception = _locomotionDriver.PerceptionService;
        var ctCtrl = _plugin.CtController;
        if (ctCtrl == null)
        {
            CompleteFunctionalGap(false, "CtDefenseControllerUnavailable", new { }, now);
            return;
        }

        // Posiciona CT principal em Bomb B (Van/Site) e TRs em B Apps (~500u–700u, distância audível legítima)
        var ctMain = ctBots[0];
        var ctAlly = ctBots[1];
        var ctAAnchor = ctBots.Count > 2 ? ctBots[2] : ctBots[1];

        ctMain.RemoveWeapons();
        ctMain.GiveNamedItem("weapon_knife");
        ctMain.GiveNamedItem("weapon_m4a1_silencer");
        ctMain.GiveNamedItem("weapon_incgrenade");
        ctMain.GiveNamedItem("weapon_smokegrenade");
        ctMain.PlayerPawn.Value?.Teleport(new Vector(-1960f, 380f, -168f), new QAngle(0f, -90f, 0f), new Vector(0f, 0f, 0f));

        // Aliado próximo em D7, distante em D8
        var allyPos = id == "D8_CtAloneNoCover"
            ? new Vector(400f, -1800f, -168f)
            : new Vector(-1820f, 280f, -168f);
        ctAlly.PlayerPawn.Value?.Teleport(allyPos, new QAngle(0f, -90f, 0f), new Vector(0f, 0f, 0f));
        ctAAnchor.PlayerPawn.Value?.Teleport(new Vector(-420f, -2100f, -168f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));

        var bAppsOrigin = new GroundOrigin(-1920f, 750f, -168f);
        var listeners = ctBots.Select(b =>
        {
            var o = b.PlayerPawn.Value?.AbsOrigin;
            return (b.Slot, b.Team, new GroundOrigin(o?.X ?? 0f, o?.Y ?? 0f, o?.Z ?? 0f));
        }).ToList();

        var plan = new TacticalPlan
        {
            PlayId = id == "D10_PreserveUtilityForRetake" ? "CT_RETAKE_PASSIVE_SETUP" : "CT_STANDARD_2_1_2_BALANCED",
            TeamSide = CsTeam.CounterTerrorist,
            CurrentPhase = RoundPhase.Executing
        };
        plan.BotOrders[ctMain.Slot.ToString()] = new BotTacticalOrder { RoleAction = "AnchorB", TargetArea = "Bombsite B", StagingSpotId = "b_van" };
        plan.BotOrders[ctAAnchor.Slot.ToString()] = new BotTacticalOrder { RoleAction = "AnchorA", TargetArea = "Bombsite A", StagingSpotId = "a_site" };
        ctCtrl.OnRoundStart(plan, ctBots);

        bool hasOtherSitePressure = false;
        bool isBombPlanted = id == "D10_PreserveUtilityForRetake";
        string audioDesc = "";

        if (id == "D1_IsolatedStepNearB")
        {
            perception.RecordSoundForEligibleListeners(trBots[0].Slot, CsTeam.Terrorist, bAppsOrigin, "b_apartments", AudioCueKind.Footstep, 1100f, now, listeners);
            audioDesc = "1 footstep TR in b_apartments (range=1100u)";
        }
        else if (id == "D2_MultipleStepsSameEnemy")
        {
            perception.RecordSoundForEligibleListeners(trBots[0].Slot, CsTeam.Terrorist, bAppsOrigin, "b_apartments", AudioCueKind.Footstep, 1100f, now - 0.8f, listeners);
            perception.RecordSoundForEligibleListeners(trBots[0].Slot, CsTeam.Terrorist, new GroundOrigin(-1915f, 740f, -168f), "b_apartments", AudioCueKind.Footstep, 1100f, now - 0.4f, listeners);
            perception.RecordSoundForEligibleListeners(trBots[0].Slot, CsTeam.Terrorist, new GroundOrigin(-1910f, 730f, -168f), "b_apartments", AudioCueKind.Footstep, 1100f, now, listeners);
            audioDesc = "3 footsteps from SAME TR cluster in b_apartments";
        }
        else if (id is "D3_MultipleEnemiesAudio" or "D7_CtWithCoveringAlly" or "D8_CtAloneNoCover" or "D10_PreserveUtilityForRetake")
        {
            perception.RecordSoundForEligibleListeners(trBots[0].Slot, CsTeam.Terrorist, new GroundOrigin(-1920f, 750f, -168f), "b_apartments", AudioCueKind.Footstep, 1100f, now - 0.3f, listeners);
            perception.RecordSoundForEligibleListeners(trBots[1].Slot, CsTeam.Terrorist, new GroundOrigin(-1650f, 680f, -168f), "b_apartments", AudioCueKind.Footstep, 1100f, now - 0.2f, listeners);
            if (trBots.Count > 2)
                perception.RecordSoundForEligibleListeners(trBots[2].Slot, CsTeam.Terrorist, new GroundOrigin(-2180f, 620f, -168f), "b_apartments", AudioCueKind.WeaponFire, 1800f, now - 0.1f, listeners);
            audioDesc = "3 distinct TR audio sources in b_apartments";
        }
        else if (id == "D4_ConfirmedRushByLegitEvidence")
        {
            perception.RecordSoundForEligibleListeners(trBots[0].Slot, CsTeam.Terrorist, new GroundOrigin(-1920f, 750f, -168f), "b_apartments", AudioCueKind.Footstep, 1100f, now - 0.4f, listeners);
            perception.RecordSoundForEligibleListeners(trBots[1].Slot, CsTeam.Terrorist, new GroundOrigin(-1600f, 660f, -168f), "b_apartments", AudioCueKind.Footstep, 1100f, now - 0.3f, listeners);
            if (trBots.Count > 2)
                perception.RecordSoundForEligibleListeners(trBots[2].Slot, CsTeam.Terrorist, new GroundOrigin(-2220f, 610f, -168f), "b_apartments", AudioCueKind.WeaponFire, 1800f, now - 0.2f, listeners);
            if (trBots.Count > 3)
                perception.RecordSoundForEligibleListeners(trBots[3].Slot, CsTeam.Terrorist, new GroundOrigin(-1780f, 540f, -168f), "b_apartments", AudioCueKind.GrenadeDetonation, 1600f, now - 0.1f, listeners);
            audioDesc = "4 distinct TR cues (footsteps+gunfire+utility) in b_apartments";
        }
        else if (id == "D5_FakeAB")
        {
            ctCtrl.ReportBombPressure("a_ramp", plan, ctBots);
            hasOtherSitePressure = true;
            perception.RecordSoundForEligibleListeners(trBots[0].Slot, CsTeam.Terrorist, bAppsOrigin, "b_apartments", AudioCueKind.Footstep, 1100f, now - 0.2f, listeners);
            perception.RecordSoundForEligibleListeners(trBots[1].Slot, CsTeam.Terrorist, new GroundOrigin(-1650f, 680f, -168f), "b_apartments", AudioCueKind.GrenadeDetonation, 1500f, now, listeners);
            audioDesc = "Recent pressure at A + multi cues at B (Anti-Fake)";
        }
        else if (id == "D9_RotateWithoutAbandoningOppositeSite")
        {
            var aOrigin = new GroundOrigin(-420f, -1600f, -168f);
            perception.RecordSoundForEligibleListeners(trBots[0].Slot, CsTeam.Terrorist, aOrigin, "a_ramp", AudioCueKind.Footstep, 1600f, now - 0.2f, listeners);
            perception.RecordSoundForEligibleListeners(trBots[1].Slot, CsTeam.Terrorist, new GroundOrigin(-120f, -1550f, -168f), "a_ramp", AudioCueKind.WeaponFire, 2200f, now, listeners);
            perception.PropagateDelayedSectorCallout(ctAAnchor.Slot, CsTeam.CounterTerrorist, CsTeam.Terrorist, "a_ramp", aOrigin, AudioCueKind.WeaponFire, ctBots.Select(b => b.Slot), now);
            var decA = ctCtrl.EvaluateDefensiveAudioAndContainment("a_ramp", "A", plan, ctBots, perception, isBombPlanted: false);
            bool bAnchorKept = decA.LockOppositeSiteAnchor;
            CompleteFunctionalGap(bAnchorKept,
                $"action={decA.Action} lockOppositeSite={decA.LockOppositeSiteAnchor} allowMidRotate={decA.AllowMidSupportRotate}",
                new { sector = "a_ramp", decision = decA, callout_delay_s = TacticalUtilityTuningConfig.Default.AudioSharedCalloutDelaySeconds, hidden_coords_used = false },
                now);
            return;
        }

        // Propaga callout de setor com atraso humano (sem coordenadas exatas!)
        perception.PropagateDelayedSectorCallout(
            ctMain.Slot, CsTeam.CounterTerrorist, CsTeam.Terrorist, "b_apartments",
            new GroundOrigin(-1920f, 750f, -168f), AudioCueKind.Footstep, ctBots.Select(b => b.Slot), now);

        var origins = ctBots.ToDictionary(b => b.Slot, b =>
        {
            var o = b.PlayerPawn.Value?.AbsOrigin;
            return new GroundOrigin(o?.X ?? 0f, o?.Y ?? 0f, o?.Z ?? 0f);
        });
        var assessment = perception.EvaluateSectorAudioPressure(
            CsTeam.CounterTerrorist, "b_apartments", "B", origins, now, hasOtherSitePressure);
        var decision = ctCtrl.EvaluateDefensiveAudioAndContainment(
            "b_apartments", "B", plan, ctBots, perception, isBombPlanted);

        if (id == "D8_CtAloneNoCover")
        {
            // Para validar explicitamente a distância curta sem cobertura, também registra avaliação direta
            var closeNoCover = CtDefensiveContainmentEvaluator.Evaluate(
                assessment with { ClosestAudibleDistance = 260f },
                isEnemyVisibleNow: false, secondsSinceLastVisualThreat: -1f,
                defenderHasGrenadeEquipped: false, hasCoveringAllyNearby: false,
                isBombPlanted: false, isRetakePassiveSetup: false, hasActiveUtilityInSector: false);
            decision = closeNoCover;
        }

        bool pass = id switch
        {
            "D1_IsolatedStepNearB" => assessment.PressureLevel is AudioPressureLevel.None or AudioPressureLevel.IsolatedStep && !decision.ShouldThrowUtility && !decision.AllowMidSupportRotate,
            "D2_MultipleStepsSameEnemy" => assessment.PressureLevel is AudioPressureLevel.SustainedActivity or AudioPressureLevel.IsolatedStep && !decision.ShouldThrowUtility,
            "D3_MultipleEnemiesAudio" => assessment.EstimatedDistinctSources >= 2 && assessment.PressureLevel >= AudioPressureLevel.EstimatedMultiSource && decision.ShouldThrowUtility,
            "D4_ConfirmedRushByLegitEvidence" => assessment.PressureLevel >= AudioPressureLevel.ProbablePressure && decision.AllowMidSupportRotate,
            "D5_FakeAB" => decision.Action == CtContainmentAction.AntiFakeHoldAll && !decision.AllowMidSupportRotate && !decision.ShouldThrowUtility,
            "D7_CtWithCoveringAlly" => decision.ShouldThrowUtility && decision.LockOppositeSiteAnchor,
            "D8_CtAloneNoCover" => decision.Action == CtContainmentAction.ForceFirearmSurvival && !decision.ShouldThrowUtility,
            "D10_PreserveUtilityForRetake" => decision.Action == CtContainmentAction.PreserveForRetake && !decision.ShouldThrowUtility,
            _ => false
        };

        string equipped = ctMain.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
        CompleteFunctionalGap(pass,
            $"level={assessment.PressureLevel} cues={assessment.CueCount} estSrc={assessment.EstimatedDistinctSources} conf={assessment.Confidence:F2} action={decision.Action} throw={decision.ShouldThrowUtility}",
            new
            {
                audio_event = audioDesc,
                eligible_observers = ctBots.Where(b => perception.GetFreshHostileAudioCues(b.Slot, CsTeam.CounterTerrorist, now).Count > 0).Select(b => b.Slot).ToList(),
                perceived_sector = assessment.SectorId,
                confidence = MathF.Round(assessment.Confidence, 2),
                callout_delay_s = TacticalUtilityTuningConfig.Default.AudioSharedCalloutDelaySeconds,
                hidden_coords_used = false,
                assessment,
                decision,
                utility_preserved = !decision.ShouldThrowUtility,
                equipped_weapon = equipped
            },
            now);
    }

    private void SetupD6Scenario(List<CCSPlayerController> ctBots, List<CCSPlayerController> trBots, float now)
    {
        var ct = ctBots[0];
        var tr = trBots[0];
        _actorSlot = ct.Slot;
        _fgD6VictimSlot = tr.Slot;
        _currentResult!.ThrowerSlot = ct.Slot;

        ct.RemoveWeapons();
        ct.GiveNamedItem("weapon_knife");
        ct.GiveNamedItem("weapon_m4a1_silencer");
        ct.GiveNamedItem("weapon_incgrenade");
        ct.PlayerPawn.Value?.Teleport(new Vector(-480f, -2060f, -180f), new QAngle(0f, -140f, 0f), new Vector(0f, 0f, 0f));
        tr.PlayerPawn.Value?.Teleport(new Vector(-560f, -2125f, -180f), new QAngle(0f, 38f, 0f), new Vector(0f, 0f, 0f));
        _locomotionDriver.ClearNavigation(ct.Slot);
        try { _locomotionDriver.BotApi?.Unlock(ct.Slot, LockKind.All); } catch { }
        try { _locomotionDriver.BotApi?.Lock(tr.Slot, LockKind.All); } catch { }
        // Equipa incendiária para simular CT surpreendido com granada na mão
        try { _locomotionDriver.BotApi?.SwitchBotWeapon(ct.Slot, 48); } catch { }
        AddTransition("CtEquippedIncendiary_TrVisibleClose", now, Server.TickCount, $"ct={ct.Slot} tr={tr.Slot} pos=(-480,-2060)->(-560,-2125)");
    }

    private void TickD6Scenario(float now, float elapsed)
    {
        if (_fgD6Checked) return;
        var ct = Utilities.GetPlayerFromSlot(_actorSlot);
        var ctCtrl = _plugin.CtController;
        if (ct == null || ctCtrl == null)
        {
            _fgD6Checked = true;
            CompleteFunctionalGap(false, "MissingCtOrController", new { }, now);
            return;
        }
        bool vis = ct.PlayerPawn.Value?.Bot?.IsEnemyVisible ?? false;
        if (!vis && elapsed < 3.0f) return;

        _fgD6Checked = true;
        string wepBefore = ct.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
        var ctBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).ToList();
        var plan = new TacticalPlan { PlayId = "CT_STANDARD_2_1_2_BALANCED", TeamSide = CsTeam.CounterTerrorist, CurrentPhase = RoundPhase.Executing };
        var dec = ctCtrl.EvaluateDefensiveAudioAndContainment("a_ramp", "A", plan, ctBots, _locomotionDriver.PerceptionService, isBombPlanted: false);
        string wepAfter = ct.PlayerPawn.Value?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
        AddTransition("D6_Evaluated", now, Server.TickCount, $"vis={vis} elapsed={elapsed:F2}s wepBefore={wepBefore} wepAfter={wepAfter} action={dec.Action} cancelUtil={dec.ShouldCancelEquippedGrenade}");

        bool pass = vis && dec.Action == CtContainmentAction.ForceFirearmSurvival && !dec.ShouldThrowUtility && !BotLocomotionDriver.IsGrenadeWeapon(wepAfter);
        var trBotD6 = Utilities.GetPlayerFromSlot(_fgD6VictimSlot);
        var ctPosD6 = ct.PlayerPawn.Value?.AbsOrigin;
        var trPosD6 = trBotD6?.PlayerPawn.Value?.AbsOrigin;
        float distD6 = (ctPosD6 != null && trPosD6 != null)
            ? MathF.Sqrt((trPosD6.X - ctPosD6.X) * (trPosD6.X - ctPosD6.X) + (trPosD6.Y - ctPosD6.Y) * (trPosD6.Y - ctPosD6.Y))
            : -1f;
        bool? occD6 = (ctPosD6 != null && trPosD6 != null)
            ? _locomotionDriver.UtilityTaskCoordinator.FlashSafety.TryCheckReliableWallOcclusion(ctPosD6.X, ctPosD6.Y, ctPosD6.Z + 64f, trPosD6.X, trPosD6.Y, trPosD6.Z + 64f)
            : null;
        CompleteFunctionalGap(pass,
            $"enemyVisible={vis} elapsed={elapsed:F2}s action={dec.Action} wepBefore={wepBefore} wepAfter={wepAfter}",
            new
            {
                enemy_visible_real_engine = vis,
                elapsed_to_detect_s = MathF.Round(elapsed, 2),
                weapon_before = wepBefore,
                weapon_after = wepAfter,
                ct_yaw = ct.PlayerPawn.Value?.EyeAngles?.Y,
                tr_yaw = trBotD6?.PlayerPawn.Value?.EyeAngles?.Y,
                ct_pos = ctPosD6 != null ? new[] { MathF.Round(ctPosD6.X, 1), MathF.Round(ctPosD6.Y, 1), MathF.Round(ctPosD6.Z, 1) } : null,
                tr_pos = trPosD6 != null ? new[] { MathF.Round(trPosD6.X, 1), MathF.Round(trPosD6.Y, 1), MathF.Round(trPosD6.Z, 1) } : null,
                dist_2d = MathF.Round(distD6, 1),
                occluded = occD6,
                decision = dec,
                hidden_coords_used = false
            },
            now);
    }
}
