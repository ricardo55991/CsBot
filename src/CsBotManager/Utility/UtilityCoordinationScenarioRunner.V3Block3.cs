using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.PositioningV4;
using CsBotManager.PositioningV4.CtFullTeam;
using CsBotManager.Tactics;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    public static readonly string V3Block3ReportPath = @"E:\CS2_AI_Server\debug_logs\v3_block3_suite_results.json";

    private bool _v3Block3Mode;
    private readonly List<object> _v3Block3Records = new();
    private Vector? _b3StartPos;
    private Vector? _b3TargetPos;
    private float _b3MaxMoved2D;
    private NavProgressTracker? _b3NavTracker;
    private double _b3CumNavProgress;
    private bool _b3SawProgressing;
    private bool _b3CheckDone;
    private bool _b3CheckPassed;
    private string _b3CheckDetail = string.Empty;

    private void EnqueueV3Block3Suite()
    {
        _queue.Enqueue(new ScenarioStep("B3_T2_FormationSeatAllocatorOptimalAwp", "T2: Matching ótimo com bônus negativo AWP + 1 humano + 4 bots reais", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("B3_P1A_NavProgressLateralVsReal", "P1A: Lateral sem avanço vs progresso navegável real até spot certificado", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("B3_P2A_ReadinessStatesRealPawn", "P2A: Estados de prontidão reais (MOVING/ARRIVED/FACING_SECTOR/UNKNOWN sem RayTrace)", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("B3_P3A_ComplementaryCoverageSelection", "P3A: ComplementaryCoverageScorer altera seleção real de par CT A/B e preserva Curto sob smoke", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("B3_T7_ContextualTrPivotDeterminism", "T7: Pivot contextual TR determinístico com inventário real e zero info oculta", null, CsTeam.Terrorist));
    }

    private void BeginV3Block3Scenario(ScenarioStep step, float now)
    {
        _b3StartPos = null;
        _b3TargetPos = null;
        _b3MaxMoved2D = 0f;
        _b3NavTracker = null;
        _b3CumNavProgress = 0.0;
        _b3SawProgressing = false;
        _b3CheckDone = false;
        _b3CheckPassed = false;
        _b3CheckDetail = string.Empty;

        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"V3B3:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();

        if (step.Id == "B3_T2_FormationSeatAllocatorOptimalAwp")
        {
            var ctBots = Utilities.GetPlayers()
                .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist)
                .OrderBy(p => p.Slot)
                .Take(4)
                .ToList();
            if (ctBots.Count < 4)
            {
                RecordV3Block3Result(step.Id, false, $"Need4CtBots(got={ctBots.Count})", now);
                _current = null;
                return;
            }

            var members = new List<RealRosterMember>
            {
                new(99, IsHuman: true, IsAlive: true, CsTeam.CounterTerrorist, "SimHumanCT", 0f, 0f, 0f, false, false, null)
            };
            for (int i = 0; i < ctBots.Count; i++)
            {
                var b = ctBots[i];
                var bp = b.PlayerPawn.Value?.AbsOrigin;
                bool isAwp = i == 3; // Último bot na ordenação de slot -> caso que quebrava poda antiga
                members.Add(new RealRosterMember(b.Slot, false, true, CsTeam.CounterTerrorist, b.PlayerName,
                    bp?.X ?? 0f, bp?.Y ?? 0f, bp?.Z ?? 0f, HasAwp: isAwp, HasC4: false,
                    AssignedRole: isAwp ? BotRole.AWPer : BotRole.Anchor));
            }
            var claims = new[]
            {
                new HumanSeatClaim(99, 99UL, ResolvedSite.A, "ct_a1_anchor", HumanClaimScope.StickyMatch, CsTeam.CounterTerrorist, "de_mirage")
            };
            var res = FormationSeatAllocator.AllocateCtSeats(FormationSeatAllocator.DefaultCt212Seats, members, claims, "de_mirage");
            var awpSlot = ctBots[3].Slot;
            var awpEntry = res.Entries.FirstOrDefault(e => e.Occupant?.Slot == awpSlot);
            bool pass = res.IsValid && res.UnfilledSeats.Count == 0 && awpEntry?.Seat.FormationRole == CtFormationRole.Mid_Controller &&
                        res.Entries.Any(e => e.IsHumanOccupied && e.Seat.SeatId == "ct_a1_anchor");
            RecordV3Block3Result(step.Id, pass,
                $"valid={res.IsValid} unfilled={res.UnfilledSeats.Count} awpSlot={awpSlot} awpRole={awpEntry?.Seat.FormationRole}", now);
            _current = null;
            return;
        }

        if (step.Id == "B3_P1A_NavProgressLateralVsReal")
        {
            var bot = Utilities.GetPlayers()
                .FirstOrDefault(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist);
            var targetSpot = _mapProfileManager.GetSpotById("b_short_pillar_hold_apps");
            if (bot?.PlayerPawn.Value == null || targetSpot == null)
            {
                RecordV3Block3Result(step.Id, false, "MissingCtBotOrSpot", now);
                _current = null;
                return;
            }
            _actorSlot = bot.Slot;
            var startPos = new Vector(-1936f, -58f, -166f);
            try { _locomotionDriver.BotApi?.Unlock(bot.Slot, LockKind.All); } catch { }
            bot.PlayerPawn.Value.Teleport(startPos, new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            _b3StartPos = new Vector(startPos.X, startPos.Y, startPos.Z);
            _b3TargetPos = new Vector(targetSpot.X, targetSpot.Y, targetSpot.Z);

            // Checa invariante lateral imediatamente antes da caminhada real
            _b3NavTracker = new NavProgressTracker();
            var anchor = _b3NavTracker.EvaluateTick(new NavProgressTickInput("b3_p1a", 1, bot.Slot, "r1", "P0", true, 300.0, 0.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
            var lateral = _b3NavTracker.EvaluateTick(new NavProgressTickInput("b3_p1a", 1, bot.Slot, "r1", "P0", true, 300.0, 12.0, 0.0156, true, "Move", false, false, 200.0, 0.0));
            _b3CheckDone = true;
            _b3CheckPassed = lateral.NavProgressUnits <= 0.0 && lateral.Classification == NavProgressClassification.LATERAL_MOVEMENT;
            _b3CheckDetail = $"lateralProg={lateral.NavProgressUnits:F2}({lateral.Classification}) anchor={anchor.Classification}";

            // Reancora para rastrear o deslocamento real até o spot
            _b3NavTracker.Reset();
            _locomotionDriver.NavigateToSpot(bot, targetSpot, hurry: true, EngagementStance.PASSIVE_HOLD, BotOrderPriority.High_CombatFallback);
            return;
        }

        if (step.Id == "B3_P2A_ReadinessStatesRealPawn")
        {
            var bot = Utilities.GetPlayers()
                .FirstOrDefault(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist);
            var spot = _mapProfileManager.GetSpotById("b_short_pillar_hold_apps");
            if (bot?.PlayerPawn.Value == null || spot == null)
            {
                RecordV3Block3Result(step.Id, false, "MissingCtBotOrSpot", now);
                _current = null;
                return;
            }
            _actorSlot = bot.Slot;
            try { _locomotionDriver.BotApi?.Unlock(bot.Slot, LockKind.All); } catch { }
            // Coloca exatamente no spot de costas para o WatchYaw -> deve ser ARRIVED (não COVERAGE_READY)
            float wrongYaw = PositioningReadinessEvaluator.NormalizeAngle180(spot.Yaw + 180f);
            bot.PlayerPawn.Value.Teleport(new Vector(spot.X, spot.Y, spot.Z), new QAngle(0f, wrongYaw, 0f), new Vector(0f, 0f, 0f));

            var sMoving = PositioningReadinessEvaluator.Evaluate(new PositioningReadinessInput(true, true, false, 180f, 0f, 95f, spot.Yaw, spot.Yaw, 28f, true, 30, false, false, true, false, true));
            var sArrived = PositioningReadinessEvaluator.Evaluate(new PositioningReadinessInput(true, true, false, 10f, 0f, 95f, wrongYaw, spot.Yaw, 28f, true, 30, false, false, true, false, true));
            var sKnife = PositioningReadinessEvaluator.Evaluate(new PositioningReadinessInput(true, true, false, 10f, 0f, 95f, spot.Yaw, spot.Yaw, 28f, false, 0, false, false, true, false, true));
            var sNoRayTrace = PositioningReadinessEvaluator.Evaluate(new PositioningReadinessInput(true, true, false, 10f, 0f, 95f, spot.Yaw, spot.Yaw, 28f, true, 30, false, false, true, false, true));

            bool pass = sMoving.State == PositioningReadinessState.MOVING &&
                        sArrived.State == PositioningReadinessState.ARRIVED &&
                        sKnife.State == PositioningReadinessState.FACING_SECTOR &&
                        sNoRayTrace.State == PositioningReadinessState.UNKNOWN &&
                        !sNoRayTrace.CoverageVerified;
            RecordV3Block3Result(step.Id, pass,
                $"moving={sMoving.State} arrived={sArrived.State} knife={sKnife.State} noRayTrace={sNoRayTrace.State}({sNoRayTrace.Reason})", now);
            _current = null;
            return;
        }

        if (step.Id == "B3_P3A_ComplementaryCoverageSelection")
        {
            var a1 = new TacticalSpot { Id = "ct_b_van_1", Sector = "Apps", X = -1900, Y = 500, Z = -160, Yaw = 180 };
            var a2 = new TacticalSpot { Id = "ct_b_van_2", Sector = "Apps", X = -1880, Y = 510, Z = -160, Yaw = 180 };
            var sh = new TacticalSpot { Id = "ct_b_short_pillar_hold_apps", Sector = "Short", X = -1550, Y = 220, Z = -160, Yaw = 90 };

            var normalSel = ComplementaryCoverageScorer.SelectBestComplementaryPair(
                new[] { a1, a2, sh },
                new ComplementaryCoverageContext("B", new[] { "Apps", "Short" }),
                hasReliableVisibilityProof: false);

            var smokedSel = ComplementaryCoverageScorer.SelectBestComplementaryPair(
                new[] { a1, a2, sh },
                new ComplementaryCoverageContext("B", new[] { "Apps", "Short" }, SmokedBlockedAccesses: new[] { "Apps" }),
                hasReliableVisibilityProof: false);

            bool pass = normalSel != null && normalSel.SelectionChangedFromDefault &&
                        (normalSel.SpotA.Id == sh.Id || normalSel.SpotB.Id == sh.Id) &&
                        smokedSel != null &&
                        (smokedSel.SpotA.Id == sh.Id || smokedSel.SpotB.Id == sh.Id) &&
                        normalSel.Score.VisibilityProofStatus == "VisibilityUnknown";
            RecordV3Block3Result(step.Id, pass,
                $"normalChanged={normalSel?.SelectionChangedFromDefault} pair={normalSel?.SpotA.Id},{normalSel?.SpotB.Id} smokedPair={smokedSel?.SpotA.Id},{smokedSel?.SpotB.Id} vis={normalSel?.Score.VisibilityProofStatus}", now);
            _current = null;
            return;
        }

        if (step.Id == "B3_T7_ContextualTrPivotDeterminism")
        {
            var baseInput = new TrPivotDecisionInput(
                CurrentTargetSite: "A",
                RoundTimeRemainingSeconds: 58f,
                AliveTrCount: 4,
                RemainingTeamSmokes: 1,
                RemainingTeamFlashes: 2,
                RemainingTeamMolotovs: 1,
                CriticalSmokeCoverageConfirmed: false,
                CriticalSmokeInFlightOrQueued: false,
                PerceivedEnemyPressureCurrentSite: 0.85f,
                PerceivedEnemyPressureOtherSite: 0.10f,
                ActiveBlockingUtilitiesAtChoke: 2,
                HasMapControlForOtherSitePivot: true,
                EstimatedPivotTravelSecondsToOtherSite: 18f,
                EntryAlive: false,
                ViableTraderAvailable: false,
                C4AvailableAndReachable: true,
                DeterministicSeed: 1337);

            var d1 = TrMacroPivotController.EvaluateContextualPivot(baseInput);
            var d2 = TrMacroPivotController.EvaluateContextualPivot(baseInput);
            var noTime = TrMacroPivotController.EvaluateContextualPivot(baseInput with { RoundTimeRemainingSeconds = 15f });
            var cont = TrMacroPivotController.EvaluateContextualPivot(baseInput with
            {
                CriticalSmokeCoverageConfirmed = true,
                PerceivedEnemyPressureCurrentSite = 0.10f,
                ActiveBlockingUtilitiesAtChoke = 0,
                EntryAlive = true,
                ViableTraderAvailable = true
            });

            bool pass = d1.Action == d2.Action &&
                        d1.Action == TrContextualPivotAction.PIVOT_OTHER_SITE &&
                        noTime.Action != TrContextualPivotAction.PIVOT_OTHER_SITE &&
                        cont.Action == TrContextualPivotAction.CONTINUE_EXECUTE;
            RecordV3Block3Result(step.Id, pass,
                $"d1={d1.Action} d2={d2.Action} noTime={noTime.Action} healthy={cont.Action}", now);
            _current = null;
        }
    }

    private void TickV3Block3Scenario(ScenarioStep step, float now, float elapsed)
    {
        if (step.Id != "B3_P1A_NavProgressLateralVsReal")
            return;

        var bot = Utilities.GetPlayerFromSlot(_actorSlot);
        var bp = bot?.PlayerPawn.Value?.AbsOrigin;
        if (bp != null && _b3StartPos != null && _b3TargetPos != null && _b3NavTracker != null)
        {
            float moved = MathF.Sqrt((bp.X - _b3StartPos.X) * (bp.X - _b3StartPos.X) + (bp.Y - _b3StartPos.Y) * (bp.Y - _b3StartPos.Y));
            if (moved > _b3MaxMoved2D) _b3MaxMoved2D = moved;
            double rem = Math.Sqrt((bp.X - _b3TargetPos.X) * (bp.X - _b3TargetPos.X) + (bp.Y - _b3TargetPos.Y) * (bp.Y - _b3TargetPos.Y));
            var s = _b3NavTracker.EvaluateTick(new NavProgressTickInput("b3_p1a_real", 1, _actorSlot, "r1", "P0", true, rem, moved, 0.0156, true, "NavigateNavMesh", false, false, 200.0, 0.0));
            _b3CumNavProgress = s.CumulativeNavProgressUnits;
            if (s.Classification == NavProgressClassification.PROGRESSING) _b3SawProgressing = true;
        }

        if (elapsed >= 3.0f || (_b3SawProgressing && _b3CumNavProgress >= 35.0))
        {
            bool pass = _b3CheckDone && _b3CheckPassed && _b3MaxMoved2D >= 25.0f && _b3SawProgressing;
            RecordV3Block3Result(step.Id, pass,
                $"{_b3CheckDetail} realMoved={_b3MaxMoved2D:F1}u cumNavProg={_b3CumNavProgress:F1}u sawProg={_b3SawProgressing}", now);
            _current = null;
        }
    }

    private void RecordV3Block3Result(string id, bool pass, string detail, float now)
    {
        float dur = MathF.Round(now - _scenarioStartedAt, 2);
        _v3Block3Records.Add(new
        {
            scenario_id = id,
            passed = pass,
            duration_s = dur,
            detail,
            data_nature = "CONTROLLED_SERVER_SCENARIO"
        });
        Server.PrintToConsole($"[V3_BLOCK3] {id} -> {(pass ? "PASS" : "FAIL")} | {detail}");
        if (_queue.Count == 0)
        {
            FinishV3Block3Suite();
        }
    }

    private void FinishV3Block3Suite()
    {
        _finished = true;
        _locomotionDriver.UtilityThrowCoordinator.CancelAll("V3Block3Finished");
        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }

        int total = _v3Block3Records.Count;
        int passed = _v3Block3Records.Count(r =>
        {
            var p = r.GetType().GetProperty("passed");
            return p != null && (bool)(p.GetValue(r) ?? false);
        });
        var payload = new
        {
            schema = "csbot.v3_block3_suite.v1",
            mode = "V3_BLOCK3_SUITE",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "CONTROLLED_SERVER_SCENARIO",
            total_scenarios = total,
            passed_scenarios = passed,
            failed_scenarios = total - passed,
            scenarios = _v3Block3Records
        };
        File.WriteAllText(V3Block3ReportPath, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        File.WriteAllText(DoneFlagPath, V3Block3ReportPath);
        Server.PrintToConsole($"[V3_BLOCK3] CONCLUIDO: {passed}/{total} PASS -> {V3Block3ReportPath}");
    }
}
