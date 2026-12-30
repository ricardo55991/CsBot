using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Tactics;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    public static readonly string V3Block2ReportPath = @"E:\CS2_AI_Server\debug_logs\v3_block2_suite_results.json";

    private bool _v3Block2Mode;
    private readonly List<object> _v3Block2Records = new();
    private Vector? _b2StartPos;
    private Vector? _b2EntryStartPos;
    private bool _b2SubCheckDone;
    private bool _b2SubCheckPassed;
    private string _b2SubCheckDetail = string.Empty;
    private float _b2MaxMoved2D;
    private bool _b2FallbackCleared;

    private void EnqueueV3Block2Suite()
    {
        _queue.Enqueue(new ScenarioStep("B2_T1_Ct4BotsWithHumanSector", "T1: 4 bots CT + humano em Mid e A (zero duplicação, V4 + Materializer)", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("B2_T3_HumanEntryProgressionAndFallback", "T3: progressão Rampa A -> HUMAN_ENTRY_CONFIRMED -> ordem consumida -> recuo libera par", null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B2_T4_TradeRealNavMeshViableVsWallAndC4", "T4: Trade viável com NavMesh real + movimento físico vs parede/C4/sem alvo legítimo", null, CsTeam.Terrorist));
    }

    private void BeginV3Block2Scenario(ScenarioStep step, float now)
    {
        _b2StartPos = null;
        _b2EntryStartPos = null;
        _b2SubCheckDone = false;
        _b2SubCheckPassed = false;
        _b2SubCheckDetail = string.Empty;
        _b2MaxMoved2D = 0f;
        _b2FallbackCleared = false;

        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"V3B2:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.BuddyCoordinator.ResetForRound();

        if (step.Id == "B2_T1_Ct4BotsWithHumanSector")
        {
            var ctBots = Utilities.GetPlayers()
                .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist)
                .Take(4)
                .ToList();
            if (ctBots.Count < 4)
            {
                RecordV3Block2Result(step.Id, false, $"Need4CtBots(got={ctBots.Count})", now);
                _current = null;
                return;
            }

            var profile = _mapProfileManager.CurrentProfile;
            var nav = NavMeshGraph.Default;
            var freezeBots = new List<CtFreezeBotInput>();
            var compMembers = new List<TacticalOrderMaterializer.CtTeamCompositionMember>();
            for (int i = 0; i < ctBots.Count; i++)
            {
                var b = ctBots[i];
                var bp = b.PlayerPawn.Value?.AbsOrigin;
                freezeBots.Add(new CtFreezeBotInput(b.Slot, true, false, bp?.X ?? -1600f, bp?.Y ?? -2100f, bp?.Z ?? -168f));
                compMembers.Add(new TacticalOrderMaterializer.CtTeamCompositionMember(b.Slot, false, true, b.PlayerName, bp?.X ?? 0f, bp?.Y ?? 0f, bp?.Z ?? 0f));
            }
            compMembers.Add(new TacticalOrderMaterializer.CtTeamCompositionMember(99, true, true, "SimHumanCT", 0f, 0f, 0f));

            var midClaim = new[] { new HumanSeatClaim(99, 99UL, ResolvedSite.Mid, "Mid", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage") };
            var aClaim = new[] { new HumanSeatClaim(99, 99UL, ResolvedSite.A, "A", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage") };
            var compMid = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", compMembers, midClaim, "de_mirage");
            var compA = TacticalOrderMaterializer.ResolveCtTeamComposition("CT_STANDARD_2_1_2_BALANCED", "2-1-2", compMembers, aClaim, "de_mirage");

            var candidateSpots = new List<CtSpotInput>();
            if (profile != null)
            {
                foreach (var sp in profile.Spots)
                {
                    if (!PositioningV4CtFullTeamPlanner.CertifiedCtDefensiveSpots.TryGetValue(sp.Id, out string? sec)) continue;
                    candidateSpots.Add(new CtSpotInput(sp.Id, sec, sp.X, sp.Y, sp.Z, sp.Yaw));
                }
            }

            var v4Flags = new PositioningV4CtFeatureFlags
            {
                PositioningV4CtFullTeamEnabled = true,
                PositioningV4CtFiveBotEnabled = true,
                PositioningV4CtRotationEnabled = true,
                PositioningV4CtShadowOnlyEnabled = false
            };
            var planner = new PositioningV4CtFullTeamPlanner();
            var v4Mid = planner.BuildFreezeTimePlan(901, "de_mirage", "v3b2_mid", freezeBots, candidateSpots, v4Flags, targetParticipants: 4, nav: nav, enforceCertifiedActiveScope: true, humanOccupiedSector: "Mid");
            var v4A = planner.BuildFreezeTimePlan(902, "de_mirage", "v3b2_a", freezeBots, candidateSpots, v4Flags, targetParticipants: 4, nav: nav, enforceCertifiedActiveScope: true, humanOccupiedSector: "A");

            bool compMidOk = compMid.IsValid && compMid.BotAssignments.Count(a => a.AssignedSite == "A") == 2 && compMid.BotAssignments.Count(a => a.AssignedSite == "Mid") == 0 && compMid.BotAssignments.Count(a => a.AssignedSite == "B") == 2;
            bool compAOk = compA.IsValid && compA.BotAssignments.Count(a => a.AssignedSite == "A") == 1 && compA.BotAssignments.Count(a => a.AssignedSite == "Mid") == 1 && compA.BotAssignments.Count(a => a.AssignedSite == "B") == 2;
            bool v4MidOk = v4Mid != null && v4Mid.CountA == 2 && v4Mid.CountMid == 0 && v4Mid.CountB == 2 && v4Mid.Members.Select(m => m.TargetSpotId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 4;
            bool v4AOk = v4A != null && v4A.CountA == 1 && v4A.CountMid == 1 && v4A.CountB == 2 && v4A.Members.Select(m => m.TargetSpotId).Distinct(StringComparer.OrdinalIgnoreCase).Count() == 4;

            // Escolhe um bot cujo spot atribuído seja um corredor aberto certificado (b_short_pillar_hold_apps)
            var leadAssign = compMid.BotAssignments.FirstOrDefault(a => a.InitialSpot == "b_short_pillar_hold_apps")
                             ?? compMid.BotAssignments.First();
            var leadBot = ctBots.First(b => b.Slot == leadAssign.Slot);
            var leadSpot = _mapProfileManager.GetSpotById(leadAssign.InitialSpot);
            _actorSlot = leadBot.Slot;
            if (leadBot.PlayerPawn.Value?.AbsOrigin != null && leadSpot != null)
            {
                // Posição caminhável certificada (ct_retake_b_door_exit_right_short) para comprovar navegação real até o spot atribuído
                var startPos = new Vector(-1936f, -58f, -166f);
                leadBot.PlayerPawn.Value.Teleport(startPos, new QAngle(0, 0, 0), new Vector(0, 0, 0));
                _b2StartPos = new Vector(startPos.X, startPos.Y, startPos.Z);
                _locomotionDriver.NavigateToSpot(leadBot, leadSpot, hurry: true, EngagementStance.PASSIVE_HOLD, BotOrderPriority.High_CombatFallback);
            }

            _b2SubCheckDone = true;
            _b2SubCheckPassed = compMidOk && compAOk && v4MidOk && v4AOk;
            _b2SubCheckDetail = $"compMid={compMidOk}({compMid.ValidationDetail}) compA={compAOk}({compA.ValidationDetail}) v4Mid={v4MidOk}({v4Mid?.CountA}-{v4Mid?.CountMid}-{v4Mid?.CountB}) v4A={v4AOk}({v4A?.CountA}-{v4A?.CountMid}-{v4A?.CountB})";
            return;
        }

        if (step.Id == "B2_T3_HumanEntryProgressionAndFallback")
        {
            var trBots = Utilities.GetPlayers()
                .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist && !BotLocomotionDriver.HasC4(p))
                .ToList();
            if (trBots.Count < 2)
            {
                RecordV3Block2Result(step.Id, false, $"Need2TrBots(got={trBots.Count})", now);
                _current = null;
                return;
            }
            var simEntry = trBots[0];
            var trader = trBots[1];
            _actorSlot = trader.Slot;
            _secondarySlot = simEntry.Slot;

            // Posiciona Entry simulado e Trader na entrada da Rampa A (área navegável)
            var entryPos = new Vector(-120f, -1660f, -166f);
            var traderPos = new Vector(-320f, -1680f, -166f);
            simEntry.PlayerPawn.Value?.Teleport(entryPos, new QAngle(0, 180, 0), new Vector(0, 0, 0));
            trader.PlayerPawn.Value?.Teleport(traderPos, new QAngle(0, 0, 0), new Vector(0, 0, 0));
            _b2StartPos = new Vector(traderPos.X, traderPos.Y, traderPos.Z);
            _b2EntryStartPos = new Vector(entryPos.X, entryPos.Y, entryPos.Z);

            var clsAdvance = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
                HumanSlot: simEntry.Slot, PosX: entryPos.X, PosY: entryPos.Y, PosZ: entryPos.Z,
                VelX: -190f, VelY: -40f, EyeYawDeg: -165f,
                CurrentSector: "Rampa A", TargetSite: "A", ExecuteCorridorId: "a_entry",
                ProgressAlongCorridorUnits: 120f, DistanceToEntryObjectiveUnits: 420f, PreviousDistanceToEntryObjectiveUnits: 495f,
                HasExplicitHumanEntryOrder: false, IsExecuteActive: true, RecentHumanFirearmShot: false,
                HasLegitimateSectorContactOrAudio: false, HasC4: false, IsAlive: true, Now: now));

            if (clsAdvance.State == HumanEntryIntentState.HumanEntryConfirmed && clsAdvance.ShouldAssignTrader)
            {
                _locomotionDriver.BuddyCoordinator.RegisterPair(simEntry.Slot, trader.Slot, "a_entry", now);
                _b2SubCheckDone = true;
                _b2SubCheckPassed = true;
                _b2SubCheckDetail = $"adv={clsAdvance.CanonicalState} trader={trader.Slot}";
            }
            else
            {
                _b2SubCheckDone = true;
                _b2SubCheckPassed = false;
                _b2SubCheckDetail = $"advUnexpected={clsAdvance.CanonicalState}({clsAdvance.Reason})";
            }
            return;
        }

        if (step.Id == "B2_T4_TradeRealNavMeshViableVsWallAndC4")
        {
            var trBots = Utilities.GetPlayers()
                .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist && !BotLocomotionDriver.HasC4(p))
                .ToList();
            if (trBots.Count < 2)
            {
                RecordV3Block2Result(step.Id, false, $"Need2TrBots(got={trBots.Count})", now);
                _current = null;
                return;
            }
            var entryBot = trBots[0];
            var traderBot = trBots[1];
            _actorSlot = traderBot.Slot;
            _secondarySlot = entryBot.Slot;

            // (a) Par livre no mesmo corredor aberto (Bomb A / Rampa) com NavMesh real e alvo legítimo
            var entryPos = new Vector(-420f, -1990f, -168f);
            var traderPos = new Vector(-260f, -1990f, -168f);
            var legitTarget = new Vector(-620f, -2100f, -172f);
            entryBot.PlayerPawn.Value?.Teleport(entryPos, new QAngle(0, -155, 0), new Vector(0, 0, 0));
            traderBot.PlayerPawn.Value?.Teleport(traderPos, new QAngle(0, 180, 0), new Vector(0, 0, 0));
            _b2StartPos = new Vector(traderPos.X, traderPos.Y, traderPos.Z);

            float? realNavDist = null;
            float? wallNavDist = null;
            var nav = NavMeshGraph.Default;
            if (nav != null)
            {
                double? nd = nav.GetNavDistance(traderPos.X, traderPos.Y, traderPos.Z, entryPos.X, entryPos.Y, entryPos.Z);
                if (nd.HasValue) realNavDist = (float)nd.Value;
                // Parede/quina real da Mirage entre (-300, -1660) e (-120, -1660): 180u euclidianos, ~390u navegáveis!
                double? wd = nav.GetNavDistance(-300f, -1660f, -166f, -120f, -1660f, -166f);
                if (wd.HasValue) wallNavDist = (float)wd.Value;
            }

            // (a) Caso viável com NavMesh real e alvo legítimo -> abre janela e aciona BuddyTradeSwing
            var winViable = _locomotionDriver.BuddyCoordinator.TryOpenVerifiedTradeWindow(new TradeOpportunityInput(
                FallenEntrySlot: entryBot.Slot, CandidateTraderSlot: traderBot.Slot,
                EntryX: entryPos.X, EntryY: entryPos.Y, EntryZ: entryPos.Z,
                TraderX: traderPos.X, TraderY: traderPos.Y, TraderZ: traderPos.Z,
                NavPathDistanceToTradePointUnits: realNavDist,
                TargetX: legitTarget.X, TargetY: legitTarget.Y, TargetZ: legitTarget.Z,
                HasLegitimateTargetIntel: true, HasVerifiableSightlineOrOpening: false,
                TraderWeaponReady: true, TraderCarryingC4: false, TraderObjectiveLocked: false, TraderBlinded: false,
                WeaponReadyDelaySeconds: 0.12f, ElapsedSinceEntryDeathSeconds: 0f), now, out var evalViable);

            // (b) Rejeições honestas no mesmo ambiente: C4, sem alvo legítimo, parede REAL da Mirage
            var evalC4 = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(new TradeOpportunityInput(
                entryBot.Slot, traderBot.Slot, entryPos.X, entryPos.Y, entryPos.Z, traderPos.X, traderPos.Y, traderPos.Z,
                realNavDist, legitTarget.X, legitTarget.Y, legitTarget.Z, true, false, true, TraderCarryingC4: true, false, false, 0.12f, 0f));
            var evalNoTarget = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(new TradeOpportunityInput(
                entryBot.Slot, traderBot.Slot, entryPos.X, entryPos.Y, entryPos.Z, traderPos.X, traderPos.Y, traderPos.Z,
                realNavDist, null, null, null, HasLegitimateTargetIntel: false, false, true, false, false, false, 0.12f, 0f));
            var evalWall = BuddyEntryAndTradeCoordinator.EvaluateTradeOpportunity(new TradeOpportunityInput(
                entryBot.Slot, traderBot.Slot, -120f, -1660f, -166f, -300f, -1660f, -166f,
                NavPathDistanceToTradePointUnits: wallNavDist ?? 620f, legitTarget.X, legitTarget.Y, legitTarget.Z, true, false, true, false, false, false, 0.12f, 0f));

            _b2SubCheckDone = true;
            _b2SubCheckPassed = winViable != null && evalViable.IsViable &&
                                evalC4.Status == TradeViabilityStatus.TradeBlockedByObjective &&
                                evalNoTarget.Status == TradeViabilityStatus.TradeNoLegitimateTarget &&
                                evalWall.Status == TradeViabilityStatus.TradeNotReachable;
            _b2SubCheckDetail = $"navDist={(realNavDist.HasValue ? realNavDist.Value.ToString("F1") : "null")} wallNav={(wallNavDist.HasValue ? wallNavDist.Value.ToString("F1") : "null")} viable={evalViable.CanonicalStatus} c4={evalC4.CanonicalStatus} noTgt={evalNoTarget.CanonicalStatus} wall={evalWall.CanonicalStatus}";
            return;
        }
    }

    private void TickV3Block2Scenario(ScenarioStep step, float now, float elapsed)
    {
        var actor = Utilities.GetPlayerFromSlot(_actorSlot);
        var ap = actor?.PlayerPawn.Value?.AbsOrigin;
        if (ap != null && _b2StartPos != null)
        {
            float dx = ap.X - _b2StartPos.X;
            float dy = ap.Y - _b2StartPos.Y;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > _b2MaxMoved2D) _b2MaxMoved2D = d;
        }

        if (step.Id == "B2_T1_Ct4BotsWithHumanSector")
        {
            if (elapsed >= 1.5f)
            {
                bool pass = _b2SubCheckDone && _b2SubCheckPassed && _b2MaxMoved2D >= 10f;
                RecordV3Block2Result(step.Id, pass, $"{_b2SubCheckDetail} moved={_b2MaxMoved2D:F1}u", now);
                _current = null;
            }
            return;
        }

        if (step.Id == "B2_T3_HumanEntryProgressionAndFallback")
        {
            if (!_b2FallbackCleared && elapsed >= 0.8f)
            {
                var clsFallback = BuddyEntryAndTradeCoordinator.ClassifyHumanEntryIntent(new HumanEntryObservationInput(
                    HumanSlot: _secondarySlot, PosX: -120f, PosY: -1660f, PosZ: -166f,
                    VelX: 190f, VelY: 40f, EyeYawDeg: 10f,
                    CurrentSector: "Rampa A", TargetSite: "A", ExecuteCorridorId: "a_entry",
                    ProgressAlongCorridorUnits: 20f, DistanceToEntryObjectiveUnits: 610f, PreviousDistanceToEntryObjectiveUnits: 520f,
                    HasExplicitHumanEntryOrder: false, IsExecuteActive: true, RecentHumanFirearmShot: false,
                    HasLegitimateSectorContactOrAudio: false, HasC4: false, IsAlive: true, Now: now));
                if (clsFallback.State == HumanEntryIntentState.HumanFallingBack && !clsFallback.ShouldAssignTrader)
                {
                    _locomotionDriver.BuddyCoordinator.UnregisterPairForEntry(_secondarySlot);
                    _b2FallbackCleared = _locomotionDriver.BuddyCoordinator.GetPairForEntry(_secondarySlot) == null;
                }
            }
            if (elapsed >= 1.4f)
            {
                bool pass = _b2SubCheckDone && _b2SubCheckPassed && _b2FallbackCleared;
                RecordV3Block2Result(step.Id, pass, $"{_b2SubCheckDetail} fallbackCleared={_b2FallbackCleared} moved={_b2MaxMoved2D:F1}u", now);
                _current = null;
            }
            return;
        }

        if (step.Id == "B2_T4_TradeRealNavMeshViableVsWallAndC4")
        {
            if (elapsed >= 1.2f)
            {
                var snap = _locomotionDriver.BuddyCoordinator.GetTradeTelemetrySnapshot();
                bool honestZeroKills = snap.TradesConverted == 0;
                bool pass = _b2SubCheckDone && _b2SubCheckPassed && snap.ViableWindowsOpened >= 1 && snap.OrdersConsumed >= 1 && honestZeroKills && _b2MaxMoved2D >= 20f;
                RecordV3Block2Result(step.Id, pass,
                    $"{_b2SubCheckDetail} opened={snap.ViableWindowsOpened} pub={snap.OrdersPublished} cons={snap.OrdersConsumed} moved={_b2MaxMoved2D:F1}u conv={snap.TradesConverted}",
                    now);
                _current = null;
            }
        }
    }

    private void RecordV3Block2Result(string id, bool pass, string detail, float now)
    {
        float dur = MathF.Round(now - _scenarioStartedAt, 2);
        _v3Block2Records.Add(new
        {
            scenario_id = id,
            passed = pass,
            duration_s = dur,
            detail,
            data_nature = "CONTROLLED_SERVER_SCENARIO"
        });
        Server.PrintToConsole($"[V3_BLOCK2] {id} -> {(pass ? "PASS" : "FAIL")} | {detail}");
        if (_queue.Count == 0)
        {
            FinishV3Block2Suite();
        }
    }

    private void FinishV3Block2Suite()
    {
        _finished = true;
        _locomotionDriver.UtilityThrowCoordinator.CancelAll("V3Block2Finished");
        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }

        int total = _v3Block2Records.Count;
        int passed = _v3Block2Records.Count(r =>
        {
            var p = r.GetType().GetProperty("passed");
            return p != null && (bool)(p.GetValue(r) ?? false);
        });
        var payload = new
        {
            schema = "csbot.v3_block2_suite.v1",
            mode = "V3_BLOCK2_SUITE",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "CONTROLLED_SERVER_SCENARIO",
            total_scenarios = total,
            passed_scenarios = passed,
            failed_scenarios = total - passed,
            trade_telemetry = _locomotionDriver.BuddyCoordinator.GetTradeTelemetrySnapshot(),
            scenarios = _v3Block2Records
        };
        File.WriteAllText(V3Block2ReportPath, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        File.WriteAllText(DoneFlagPath, V3Block2ReportPath);
        Server.PrintToConsole($"[V3_BLOCK2] CONCLUIDO: {passed}/{total} PASS -> {V3Block2ReportPath}");
    }
}
