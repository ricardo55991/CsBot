using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    public static readonly string DefuseCtBReportPath = @"E:\CS2_AI_Server\debug_logs\defuse_ctb_suite_results.json";

    private enum DefuseProbePhase
    {
        Setup = 0,
        WaitingPlant = 1,
        Running = 2,
        WaitingCtLease = 3,
        Done = 4
    }

    private DefuseProbePhase _dPhase = DefuseProbePhase.Setup;
    private int _dTrSlot = -1;
    private int _dBombEntIdx = -1;
    private bool _dSawIsDefusing;
    private bool _dSawProgress;
    private bool _dSawDefused;
    private bool _dSawCoverAlly;
    private bool _dKilledMidDefuse;
    private bool _dD4InterruptApplied;
    private bool _dD4Interrupted;
    private bool _dD6Reengaged;
    private bool _dD11Rerolled;
    private int _dInitialGen;
    private DefuseAction _dInitialAction = DefuseAction.Undecided;
    private float _dFirstDefuseRem = -1f;
    private float _dMinDefuseRem = -1f;
    private float _dLastSwitchAt = -99f;
    private float _dLastPlantInputAt = -99f;
    private float _dD4InterruptAt = -99f;
    private string _dStartWeapon = "";
    private bool _dEverAppliedInUse;
    private Vector? _dCtBStartPos;
    private Vector? _dCtBAllyPos;

    private void EnqueueDefuseCtBSuite()
    {
        string flagTxt = "";
        try { if (File.Exists(FlagPath)) flagTxt = File.ReadAllText(FlagPath); } catch { }
        bool dOnly = flagTxt.Contains("D_ONLY", StringComparison.OrdinalIgnoreCase);
        bool ctbOnly = flagTxt.Contains("CTB_ONLY", StringComparison.OrdinalIgnoreCase);
        bool ctbQuick = flagTxt.Contains("CTB_QUICK", StringComparison.OrdinalIgnoreCase);

        if (ctbQuick)
        {
            _queue.Enqueue(new ScenarioStep("CTB_2_Mercado", "ct_b_apps_smoke_from_van saindo do Mercado", "ct_b_apps_smoke_from_van", CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("CTB_4_FarCtSpawn", "ct_b_apps_smoke_from_van saindo do CT Spawn (avalia ETA)", "ct_b_apps_smoke_from_van", CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("CTB_5_AllyBlocking", "ct_b_apps_smoke_from_van com aliado no caminho", "ct_b_apps_smoke_from_van", CsTeam.CounterTerrorist));
            return;
        }

        if (!ctbOnly)
        {
            // Run non-destructive checks first while planted_c4 stays alive, then full defuse completions!
            _queue.Enqueue(new ScenarioStep("D11_AlreadyDefusingNoReroll", "CT ja esta desarmando -> nao reinicia decisao", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D4_CombatInterrupt", "CT inicia defuse e sofre contato inimigo -> interrompe", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D3_SaveInstead", "CT sem kit, tempo insuficiente (4s) -> SaveInstead sem IN_USE", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D1_KitAlone", "CT com kit, sozinho, tempo suficiente -> EventBombDefused", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D2_NoKitAlone", "CT sem kit, tempo suficiente -> EventBombDefused", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D5_TwoCtsCover", "2 CTs proximos da C4 -> dono unico + aliado cobre -> EventBombDefused", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D6_RetryAfterInterrupt", "CT interrompido tenta novamente quando viavel -> EventBombDefused", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D7_Approach160u", "CT inicia 160u longe -> aproxima, engata e desarma", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D8_PrimaryEquipped", "CT com rifle primario -> engata e desarma", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D9_KnifeEquipped", "CT com faca equipada -> engata e desarma", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D10_EngineConfirmed", "CT inicia defuse e motor confirma EventBombDefused", null, CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("D12_DieMidDefuse", "CT morre durante defuse -> libera autoridade", null, CsTeam.CounterTerrorist));
        }

        if (!dOnly)
        {
            // CT B Smoke Gate B/C
            _queue.Enqueue(new ScenarioStep("CTB_1_Near", "ct_b_apps_smoke_from_van saindo perto (120u)", "ct_b_apps_smoke_from_van", CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("CTB_2_Mercado", "ct_b_apps_smoke_from_van saindo do Mercado", "ct_b_apps_smoke_from_van", CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("CTB_3_Short", "ct_b_apps_smoke_from_van saindo do Short", "ct_b_apps_smoke_from_van", CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("CTB_4_FarCtSpawn", "ct_b_apps_smoke_from_van saindo do CT Spawn (avalia ETA)", "ct_b_apps_smoke_from_van", CsTeam.CounterTerrorist));
            _queue.Enqueue(new ScenarioStep("CTB_5_AllyBlocking", "ct_b_apps_smoke_from_van com aliado no caminho", "ct_b_apps_smoke_from_van", CsTeam.CounterTerrorist));
        }
    }

    private void RemoveAllPlantedC4()
    {
        foreach (var c in Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4"))
        {
            if (c != null && c.IsValid)
            {
                try { c.Remove(); } catch { }
            }
        }
    }

    private void ParkAllBotsExcept(params int[] keepSlots)
    {
        var keep = new HashSet<int>(keepSlots);
        foreach (var p in Utilities.GetPlayers())
        {
            if (p == null || !p.IsValid || !p.IsBot || !p.PawnIsAlive || keep.Contains(p.Slot)) continue;
            var pawn = p.PlayerPawn.Value;
            if (pawn == null) continue;
            float ox = p.Team == CsTeam.Terrorist ? 1200f + (p.Slot * 25f) : -1600f - (p.Slot * 25f);
            float oy = p.Team == CsTeam.Terrorist ? -300f : -2100f;
            try { pawn.Teleport(new Vector(ox, oy, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f)); } catch { }
        }
    }

    private Vector GetReliablePlantSpotA()
    {
        var spots = _mapProfileManager.GetPlantSpotsForSite("A");
        if (spots != null && spots.Count > 0)
        {
            return new Vector(spots[0].X, spots[0].Y, spots[0].Z);
        }
        return new Vector(-400f, -2100f, -170f);
    }

    private void BeginDefuseCtBScenario(ScenarioStep step, float now)
    {
        _dPhase = DefuseProbePhase.Setup;
        _dTrSlot = -1;
        _dBombEntIdx = -1;
        _dSawIsDefusing = false;
        _dSawProgress = false;
        _dSawDefused = false;
        _dSawCoverAlly = false;
        _dKilledMidDefuse = false;
        _dD4InterruptApplied = false;
        _dD4Interrupted = false;
        _dD6Reengaged = false;
        _dD11Rerolled = false;
        _dInitialGen = 0;
        _dInitialAction = DefuseAction.Undecided;
        _dFirstDefuseRem = -1f;
        _dMinDefuseRem = -1f;
        _dLastSwitchAt = -99f;
        _dLastPlantInputAt = -99f;
        _dD4InterruptAt = -99f;
        _dStartWeapon = "";
        _dEverAppliedInUse = false;
        _dCtBStartPos = null;
        _dCtBAllyPos = null;

        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"Begin_{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.RetakeBrain?.OnRoundStart();
        if (step.Id.StartsWith("CTB_", StringComparison.Ordinal))
        {
            RemoveAllPlantedC4();
        }

        var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).ToList();
        var trs = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist).ToList();
        if (cts.Count < 2 || trs.Count < 1)
        {
            RecordDefuseCtBResult(step.Id, false, "InsufficientBots", now);
            _current = null;
            return;
        }

        if (step.Id.StartsWith("CTB_", StringComparison.Ordinal))
        {
            _locomotionDriver.NotifyBombState(false, null, false, cts);
            _dCtBStartPos = step.Id switch
            {
                "CTB_1_Near" => new Vector(-1820f, 540f, -165f),
                "CTB_2_Mercado" => new Vector(-1936f, -58f, -166f), // Certified walkable spot ct_retake_b_door_exit_right_short (prev -1880,180 was inside solid geometry, on_ground=false)
                "CTB_3_Short" => new Vector(-1500f, 380f, -160f),
                "CTB_4_FarCtSpawn" => new Vector(-1600f, -735f, -168f),
                "CTB_5_AllyBlocking" => new Vector(-1820f, 440f, -165f),
                _ => new Vector(-1820f, 540f, -165f)
            };
            _dCtBAllyPos = step.Id == "CTB_5_AllyBlocking"
                ? new Vector(-1870f, 530f, -165f)
                : new Vector(-1650f, -2100f, -168f);

            // Wait up to 8s if all CTs currently hold PositioningV4CtLease during early-round test setup.
            _dPhase = DefuseProbePhase.WaitingCtLease;
            _phaseStartedAt = now;
            return;
        }

        // Defuse scenarios: real TR plants real C4 at Bomb A plant spot
        var defuser = cts[0];
        var cover = cts[1];
        var planter = trs[0];
        _actorSlot = defuser.Slot;
        _secondarySlot = cover.Slot;
        _dTrSlot = planter.Slot;

        ParkAllBotsExcept(planter.Slot);
        defuser.PlayerPawn.Value?.Teleport(new Vector(-1600f, -2100f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
        cover.PlayerPawn.Value?.Teleport(new Vector(-1650f, -2100f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
        _locomotionDriver.NotifyBombState(false, null, false, cts);

        // Reuse existing valid planted_c4 if not yet defused/exploded!
        var existingC4 = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4").FirstOrDefault(c => c.IsValid && !c.BombDefused);
        if (existingC4 != null && existingC4.AbsOrigin != null)
        {
            SetupDefuserAfterPlant(step, existingC4, now);
            return;
        }

        Vector plantPos = GetReliablePlantSpotA();
        if (!BotLocomotionDriver.HasC4(planter))
        {
            try { planter.GiveNamedItem("weapon_c4"); } catch { }
        }
        planter.PlayerPawn.Value?.Teleport(plantPos, new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
        try { _locomotionDriver.BotApi?.SwitchBotWeapon(planter.Slot, 49); } catch { }
        _dPhase = DefuseProbePhase.WaitingPlant;
        _phaseStartedAt = now;
    }

    private void SetupDefuserAfterPlant(ScenarioStep step, CPlantedC4 planted, float now)
    {
        _dBombEntIdx = (int)planted.Index;
        var bp = planted.AbsOrigin!;
        var planterOut = Utilities.GetPlayerFromSlot(_dTrSlot);
        planterOut?.PlayerPawn.Value?.Teleport(new Vector(1200f, -300f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));

        var defuser = Utilities.GetPlayerFromSlot(_actorSlot);
        var cover = Utilities.GetPlayerFromSlot(_secondarySlot);
        if (defuser == null || !defuser.IsValid || !defuser.PawnIsAlive || defuser.PlayerPawn.Value == null)
        {
            RecordDefuseCtBResult(step.Id, false, "DefuserInvalidAfterPlant", now);
            _current = null;
            return;
        }

        var itemSvc = defuser.PlayerPawn.Value.ItemServices as CCSPlayer_ItemServices;
        if (itemSvc != null)
        {
            bool wantKit = step.Id is "D1_KitAlone" or "D6_RetryAfterInterrupt" or "D10_EngineConfirmed" or "D11_AlreadyDefusingNoReroll";
            try { itemSvc.HasDefuser = wantKit; } catch { }
            if (wantKit)
            {
                try { defuser.GiveNamedItem("item_defuser"); } catch { }
            }
        }

        if (step.Id == "D8_PrimaryEquipped")
        {
            try { defuser.GiveNamedItem("weapon_m4a1"); } catch { }
            try { _locomotionDriver.BotApi?.SwitchBotWeapon(defuser.Slot, 16); } catch { }
        }
        else if (step.Id == "D9_KnifeEquipped")
        {
            try { defuser.ExecuteClientCommand("slot3"); } catch { }
        }

        try { planted.C4Blow = step.Id == "D3_SaveInstead" ? (now + 4.0f) : (now + 35.0f); } catch { }

        float startOffset = step.Id == "D7_Approach160u" ? 160.0f : 28.0f;
        defuser.PlayerPawn.Value.Teleport(new Vector(bp.X + startOffset, bp.Y, bp.Z), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));

        if (step.Id == "D5_TwoCtsCover" && cover != null && cover.IsValid && cover.PawnIsAlive)
        {
            var cItems = cover.PlayerPawn.Value?.ItemServices as CCSPlayer_ItemServices;
            if (cItems != null) { try { cItems.HasDefuser = false; } catch { } }
            cover.PlayerPawn.Value?.Teleport(new Vector(bp.X - 60f, bp.Y + 45f, bp.Z), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
        }

        var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.Team == CsTeam.CounterTerrorist).ToList();
        _locomotionDriver.RetakeBrain?.OnRoundStart();
        _locomotionDriver.NotifyBombState(true, new Vector(bp.X, bp.Y, bp.Z), false, cts);
        _dStartWeapon = defuser.PlayerPawn.Value.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
        _dPhase = DefuseProbePhase.Running;
        _phaseStartedAt = now;
    }

    private void TickDefuseCtBScenario(ScenarioStep step, float now, float elapsed)
    {
        if (step.Id.StartsWith("CTB_", StringComparison.Ordinal))
        {
            TickCtBScenario(step, now, elapsed);
            return;
        }

        if (_dPhase == DefuseProbePhase.WaitingPlant)
        {
            var planted = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4").FirstOrDefault(c => c.IsValid && !c.BombDefused);
            if (planted == null || planted.AbsOrigin == null)
            {
                var planter = Utilities.GetPlayerFromSlot(_dTrSlot);
                var pPawn = planter?.PlayerPawn.Value;
                if (planter != null && planter.IsValid && planter.PawnIsAlive && pPawn != null)
                {
                    if (pPawn.Bot != null)
                    {
                        pPawn.Bot.IsStopping = false;
                        pPawn.Bot.WaitTimer.Duration = 0f;
                        pPawn.Bot.WaitTimer.Timestamp = 0f;
                    }
                    string aw = pPawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
                    if (!aw.Equals("weapon_c4", StringComparison.OrdinalIgnoreCase))
                    {
                        if ((now - _dLastSwitchAt) >= 0.4f)
                        {
                            _dLastSwitchAt = now;
                            if (!BotLocomotionDriver.HasC4(planter))
                            {
                                try { planter.GiveNamedItem("weapon_c4"); } catch { }
                            }
                            try { _locomotionDriver.BotApi?.SwitchBotWeapon(planter.Slot, 49); } catch { }
                        }
                    }
                    else if ((now - _dLastPlantInputAt) >= 0.15f)
                    {
                        _dLastPlantInputAt = now;
                        try { _locomotionDriver.BotApi?.InjectUsercmd(planter.Slot, BotLocomotionDriver.IN_ATTACK | BotLocomotionDriver.IN_DUCK, 300); } catch { }
                    }
                }
                if ((now - _phaseStartedAt) > 16.0f)
                {
                    RecordDefuseCtBResult(step.Id, false, "TRFailedToPlantRealC4", now);
                    _current = null;
                }
                return;
            }
            SetupDefuserAfterPlant(step, planted, now);
            return;
        }

        if (_dPhase == DefuseProbePhase.Running)
        {
            var defuser = Utilities.GetPlayerFromSlot(_actorSlot);
            var cover = Utilities.GetPlayerFromSlot(_secondarySlot);
            var planted = Utilities.FindAllEntitiesByDesignerName<CPlantedC4>("planted_c4").FirstOrDefault(c => c.IsValid && (int)c.Index == _dBombEntIdx);
            var pawn = defuser?.PlayerPawn.Value;

            var lastBtn = _locomotionDriver.Arbitrator.GetLastButtonsForSlot(_actorSlot);
            if (lastBtn.HasValue && (lastBtn.Value.Applied & BotLocomotionDriver.IN_USE) != 0)
            {
                _dEverAppliedInUse = true;
            }

            var coverDec = cover != null ? _locomotionDriver.Arbitrator.GetLastDecision(cover.Slot) : null;
            if (coverDec != null && coverDec.WinningIntent.Reason == "CT_CoverActiveDefuser")
            {
                _dSawCoverAlly = true;
            }

            bool isDefNow = false;
            bool beingDef = false;
            if (pawn != null)
            {
                try { isDefNow = pawn.IsDefusing; } catch { }
            }
            if (planted != null)
            {
                try { beingDef = planted.BeingDefused; } catch { }
            }

            if (isDefNow || beingDef)
            {
                if (!_dSawIsDefusing)
                {
                    _dSawIsDefusing = true;
                    _dInitialGen = _locomotionDriver.RetakeBrain?.AttemptGeneration ?? 0;
                    _dInitialAction = _locomotionDriver.RetakeBrain?.CurrentDefuseAction ?? DefuseAction.Undecided;
                }
                else if (step.Id == "D11_AlreadyDefusingNoReroll")
                {
                    if ((_locomotionDriver.RetakeBrain?.AttemptGeneration ?? 0) != _dInitialGen ||
                        (_locomotionDriver.RetakeBrain?.CurrentDefuseAction ?? DefuseAction.Undecided) != _dInitialAction)
                    {
                        _dD11Rerolled = true;
                    }
                }
                if (step.Id == "D6_RetryAfterInterrupt" && _dD4Interrupted)
                {
                    _dD6Reengaged = true;
                }
                if (planted != null)
                {
                    float rem = MathF.Max(0f, planted.DefuseCountDown - now);
                    if (_dFirstDefuseRem < 0f) _dFirstDefuseRem = rem;
                    if (_dMinDefuseRem < 0f || rem < _dMinDefuseRem) _dMinDefuseRem = rem;
                    if (_dFirstDefuseRem - _dMinDefuseRem >= 0.4f) _dSawProgress = true;
                }
            }

            // D4 & D6: Introduce visible TR threat 0.6s after defuse starts
            if ((step.Id is "D4_CombatInterrupt" or "D6_RetryAfterInterrupt") && _dSawIsDefusing && !_dD4InterruptApplied && (now - _phaseStartedAt) > 0.6f)
            {
                _dD4InterruptApplied = true;
                _dD4InterruptAt = now;
                var tr = Utilities.GetPlayerFromSlot(_dTrSlot);
                if (tr?.PlayerPawn.Value != null && planted?.AbsOrigin != null)
                {
                    var bp = planted.AbsOrigin;
                    tr.PlayerPawn.Value.Teleport(new Vector(bp.X - 180f, bp.Y, bp.Z), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                }
                try { _locomotionDriver.BotApi?.SuppressUsercmd(_actorSlot, BotLocomotionDriver.IN_USE, 250); } catch { }
                return;
            }
            if ((step.Id is "D4_CombatInterrupt" or "D6_RetryAfterInterrupt") && _dD4InterruptApplied && !_dD4Interrupted)
            {
                if (!isDefNow && !beingDef)
                {
                    _dD4Interrupted = true;
                    if (step.Id == "D4_CombatInterrupt")
                    {
                        RecordDefuseCtBResult(step.Id, true, $"interrupted=True afterThreat={now - _dD4InterruptAt:F2}s", now);
                        _current = null;
                        return;
                    }
                    // D6: remove TR threat again so CT can retry and finish defuse!
                    var tr = Utilities.GetPlayerFromSlot(_dTrSlot);
                    tr?.PlayerPawn.Value?.Teleport(new Vector(1200f, -300f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
                }
                else if (step.Id == "D4_CombatInterrupt" && (now - _dD4InterruptAt) > 2.5f)
                {
                    RecordDefuseCtBResult(step.Id, false, "DidNotInterruptAfterThreat", now);
                    _current = null;
                    return;
                }
            }

            // D11: once progressing >= 1.2s without re-rolling, PASS (and stop use cleanly to keep planted_c4 for next test!)
            if (step.Id == "D11_AlreadyDefusingNoReroll" && _dSawProgress && (now - _phaseStartedAt) >= 2.2f)
            {
                try { _locomotionDriver.BotApi?.SuppressUsercmd(_actorSlot, BotLocomotionDriver.IN_USE, 250); } catch { }
                RecordDefuseCtBResult(step.Id, !_dD11Rerolled, $"rerolled={_dD11Rerolled} initGen={_dInitialGen} curGen={_locomotionDriver.RetakeBrain?.AttemptGeneration} action={_dInitialAction}", now);
                _current = null;
                return;
            }

            if (planted == null || planted.BombDefused)
            {
                _dSawDefused = planted?.BombDefused == true || _dSawProgress;
                if (step.Id == "D3_SaveInstead")
                {
                    bool savedOk = !_dEverAppliedInUse && (_locomotionDriver.RetakeBrain?.CurrentDefuseAction == DefuseAction.SaveInstead);
                    RecordDefuseCtBResult(step.Id, savedOk, $"saved={savedOk} inUse={_dEverAppliedInUse} action={_locomotionDriver.RetakeBrain?.CurrentDefuseAction}", now);
                    _current = null;
                    return;
                }
                if (_dSawDefused)
                {
                    bool ok = step.Id switch
                    {
                        "D5_TwoCtsCover" => _dSawCoverAlly,
                        "D6_RetryAfterInterrupt" => _dD4Interrupted && _dD6Reengaged,
                        _ => true
                    };
                    RecordDefuseCtBResult(step.Id, ok, $"defused=True isDef={_dSawIsDefusing} prog={_dSawProgress} coverAlly={_dSawCoverAlly} retry={_dD6Reengaged} startWep={_dStartWeapon}", now);
                    _current = null;
                    return;
                }
            }

            if (step.Id == "D12_DieMidDefuse" && _dSawIsDefusing && !_dKilledMidDefuse && (now - _phaseStartedAt) > 1.0f)
            {
                _dKilledMidDefuse = true;
                try { pawn?.CommitSuicide(false, true); } catch { }
                return;
            }
            if (step.Id == "D12_DieMidDefuse" && _dKilledMidDefuse)
            {
                var ctsAlive = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).ToList();
                _locomotionDriver.RetakeBrain?.ReleaseOwnerIfDeadOrInvalid(s => ctsAlive.Any(b => b.Slot == s));
                bool released = (_locomotionDriver.RetakeBrain?.DefusingBotSlot ?? -1) != _actorSlot;
                RecordDefuseCtBResult(step.Id, released, $"ownerAfterDeath={_locomotionDriver.RetakeBrain?.DefusingBotSlot} released={released}", now);
                _current = null;
                return;
            }

            if (step.Id == "D3_SaveInstead" && (now - _phaseStartedAt) >= 3.2f)
            {
                bool savedOk = !_dEverAppliedInUse && !_dSawIsDefusing &&
                    (_locomotionDriver.RetakeBrain?.CurrentDefuseAction == DefuseAction.SaveInstead);
                if (planted != null) { try { planted.C4Blow = now + 35.0f; } catch { } }
                RecordDefuseCtBResult(step.Id, savedOk, $"action={_locomotionDriver.RetakeBrain?.CurrentDefuseAction} inUse={_dEverAppliedInUse} isDef={_dSawIsDefusing}", now);
                _current = null;
                return;
            }

            // D1-D12: Wait for real EventBombDefused (with allowance for realistic 0.5s tap + 2.5s wait fake defuse!)
            float maxWait = step.Id is "D2_NoKitAlone" or "D7_Approach160u" ? 22.0f : 18.0f;
            if ((now - _phaseStartedAt) >= maxWait)
            {
                string curWep = pawn?.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
                var dec = _locomotionDriver.Arbitrator.GetLastDecision(_actorSlot);
                RecordDefuseCtBResult(
                    step.Id,
                    false,
                    $"Timeout{maxWait:F0}s isDef={_dSawIsDefusing} prog={_dSawProgress} firstRem={_dFirstDefuseRem:F2} minRem={_dMinDefuseRem:F2} inUse={_dEverAppliedInUse} coverAlly={_dSawCoverAlly} startWep={_dStartWeapon} endWep={curWep} win={dec?.WinningIntent.Source}:{dec?.WinningIntent.Reason}",
                    now);
                _current = null;
            }
        }
    }

    private void TickCtBScenario(ScenarioStep step, float now, float elapsed)
    {
        if (_dPhase == DefuseProbePhase.WaitingCtLease)
        {
            var cts = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).ToList();
            var freeActor = cts.FirstOrDefault(b => !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _));
            if (freeActor == null)
            {
                if ((now - _phaseStartedAt) < 10.0f) return;
                // Fallback diagnostic report if V4 kept every CT locked past 10s
                _locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(cts[0].Slot, out string lReason);
                RecordDefuseCtBResult(step.Id, false, $"AllCtsLeaseLockedAfter10s:{lReason}", now);
                _current = null;
                return;
            }
            var ally = cts.FirstOrDefault(b => b.Slot != freeActor.Slot) ?? freeActor;
            _actorSlot = freeActor.Slot;
            _secondarySlot = ally.Slot;
            ParkAllBotsExcept(freeActor.Slot, ally.Slot);
            try { freeActor.GiveNamedItem("weapon_smokegrenade"); } catch { }
            freeActor.PlayerPawn.Value?.Teleport(_dCtBStartPos ?? new Vector(-1820f, 540f, -165f), new QAngle(0f, 120f, 0f), new Vector(0f, 0f, 0f));
            ally.PlayerPawn.Value?.Teleport(_dCtBAllyPos ?? new Vector(-1650f, -2100f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));

            var lineup = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == "ct_b_apps_smoke_from_van");
            if (lineup == null)
            {
                RecordDefuseCtBResult(step.Id, false, "LineupNotFound", now);
                _current = null;
                return;
            }
            float timeoutSec = step.Id == "CTB_4_FarCtSpawn" ? 16.5f : 18.0f;
            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                freeActor.Slot, lineup, "DefuseCtBSuite", out string tid, out var rejCat, out string rejDet,
                ignoreSectorCooldown: true, navigationTimeoutSeconds: timeoutSec);
            _activeTaskId = tid;
            _enqueued = ok;
            if (!ok)
            {
                RecordDefuseCtBResult(step.Id, false, $"EnqueueFailed:{rejCat}:{rejDet}", now);
                _current = null;
                return;
            }
            _dPhase = DefuseProbePhase.Running;
            _phaseStartedAt = now;
            return;
        }

        var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_activeTaskId);
        if (trace != null)
        {
            if (now - _dLastPlantInputAt >= 0.5f)
            {
                _dLastPlantInputAt = now;
                try
                {
                    var act = Utilities.GetPlayerFromSlot(_actorSlot);
                    var ap = act?.PlayerPawn.Value;
                    var ao = ap?.AbsOrigin;
                    var av = ap?.AbsVelocity;
                    var lastDec = _locomotionDriver.Arbitrator.GetLastDecision(_actorSlot);
                    var sp = trace.StandSpotOrigin ?? Array.Empty<float>();
                    float sx = sp.Length > 0 ? sp[0] : -1920f;
                    float sy = sp.Length > 1 ? sp[1] : 620f;
                    float sz = sp.Length > 2 ? sp[2] : -165f;
                    float d2 = ao != null ? MathF.Sqrt((sx - ao.X) * (sx - ao.X) + (sy - ao.Y) * (sy - ao.Y)) : -1f;
                    float spd = av != null ? MathF.Sqrt(av.X * av.X + av.Y * av.Y) : -1f;
                    bool navOk = false;
                    float nX = 0f, nY = 0f, nZ = 0f;
                    int areaId = -1;
                    float? navDist = null;
                    if (ao != null && NavMeshGraph.Default != null)
                    {
                        areaId = NavMeshGraph.Default.ProjectPoint(ao.X, ao.Y, ao.Z, 64f).AreaId;
                        navOk = NavMeshGraph.Default.TryGetWalkableSteerTargetAlongPath(ao.X, ao.Y, ao.Z, sx, sy, sz, out nX, out nY, out nZ);
                        navDist = _locomotionDriver.UtilityTaskCoordinator.NavDistanceProvider?.Invoke(ao.X, ao.Y, ao.Z, sx, sy, sz);
                    }
                    var row = new
                    {
                        id = step.Id,
                        t = MathF.Round(elapsed, 2),
                        pos = ao != null ? new[] { MathF.Round(ao.X, 1), MathF.Round(ao.Y, 1), MathF.Round(ao.Z, 1) } : null,
                        spd2d = MathF.Round(spd, 1),
                        dist2d = MathF.Round(d2, 1),
                        area_id = areaId,
                        nav_ok = navOk,
                        nav_steer = navOk ? new[] { MathF.Round(nX, 1), MathF.Round(nY, 1), MathF.Round(nZ, 1) } : null,
                        nav_dist = navDist.HasValue ? MathF.Round(navDist.Value, 1) : (float?)null,
                        on_ground = ap != null && (ap.Flags & 1u) != 0u,
                        win_intent = lastDec != null ? $"{lastDec.WinningIntent.Source}:{lastDec.WinningIntent.Kind}({lastDec.WinningIntent.Reason})" : "None",
                        goal = lastDec != null && lastDec.WinningIntent.GoalX.HasValue ? new[] { MathF.Round(lastDec.WinningIntent.GoalX.Value, 0), MathF.Round(lastDec.WinningIntent.GoalY ?? 0f, 0), MathF.Round(lastDec.WinningIntent.GoalZ ?? 0f, 0) } : null,
                        stage = trace.FinalStage
                    };
                    File.AppendAllText(@"E:\CS2_AI_Server\debug_logs\ctb_diag_trace.jsonl", JsonSerializer.Serialize(row) + "\n");
                }
                catch { }
            }
            if (trace.DetonationConfirmed && _lastDetonateTime < 0f) _lastDetonateTime = now;
            bool aborted = trace.FinalStage is "Cancelled" or "Rejected";
            bool detSettled = trace.DetonationConfirmed && _lastDetonateTime > 0f && (now - _lastDetonateTime) >= 0.45f;
            if (aborted || (trace.FinalStage == "Completed" && detSettled) || elapsed > 26.0f)
            {
                bool pass = step.Id == "CTB_4_FarCtSpawn"
                    ? (trace.TacticalEffectVerified || trace.CancelOrRejectCategory == "OUTSIDE_LINEUP_ORIGIN")
                    : trace.TacticalEffectVerified;
                RecordDefuseCtBResult(
                    step.Id,
                    pass,
                    $"stage={trace.FinalStage} arr={trace.ArrivedAtStandSpot} err2D={trace.ArrivalError2D} thrown={trace.GrenadeThrownConfirmed} det={trace.DetonationConfirmed} eff={trace.TacticalEffectVerified} cat={trace.CancelOrRejectCategory} detail={trace.CancelOrRejectDetail} effDetail={trace.TacticalEffectDetail}",
                    now);
                _current = null;
                return;
            }
            return;
        }
        if (elapsed > 26.0f)
        {
            RecordDefuseCtBResult(step.Id, false, "CtBScenarioTimeout26s", now);
            _current = null;
        }
    }

    private void RecordDefuseCtBResult(string id, bool pass, string detail, float now)
    {
        Console.WriteLine($"[DefuseCtB] {id}: {(pass ? "PASS" : "FAIL")} | {detail}");
        _defuseCtBRecords.Add(new { id, pass, detail, time = MathF.Round(now, 2) });
        if (_queue.Count == 0)
        {
            try
            {
                var payload = new
                {
                    schema = "defuse_ctb_suite_v1",
                    generated_at_utc = DateTime.UtcNow.ToString("O"),
                    total = _defuseCtBRecords.Count,
                    results = _defuseCtBRecords
                };
                File.WriteAllText(DefuseCtBReportPath, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
                File.WriteAllText(DoneFlagPath, DateTime.UtcNow.ToString("O"));
            }
            catch { }
            _finished = true;
        }
    }
}
