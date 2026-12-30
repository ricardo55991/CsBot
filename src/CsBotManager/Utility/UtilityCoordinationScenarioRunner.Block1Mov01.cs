using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.PositioningV4;

namespace CsBotManager.Utility;

public partial class UtilityCoordinationScenarioRunner
{
    private bool _block1Mov01Mode;
    private readonly List<object> _b1Records = new();
    private bool _b1Started;
    private int _b1UnrecoveredBefore;
    private int _b1InitialNavIdx;
    private int _b1MaxNavIdx;
    private string _b1PlanId = string.Empty;
    private int _b1BlockerSlot = -1;
    private float _b1StartX;
    private float _b1StartY;
    private float _b1StartZ;
    private float _b1MaxZ = -9999f;
    private bool _b1SawRecovery;
    private bool _b1Crossed;
    private int _b1DirReversals;
    private float _b1PrevVx;
    private float _b1PrevVy;
    private long _b1MlMoveStart;

    private void EnqueueBlock1Mov01Suite()
    {
        _queue.Enqueue(new ScenarioStep("B1_M1_M2_PORTAL_723_722",
            "Bloco 1 M1+M2: portal 723->722 sem retorno repetido ao mesmo bloqueio nem queima de janela durante recovery",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B1_M1_PORTAL_722_724",
            "Bloco 1 M1: portal 722->724 a partir de (1232.1,128.6,-166.7) com progressao real sem esgotar budget",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B1_RESIDUAL_723_722_724_SIDE_ALLY",
            "Pos-MR12 MOV-01: cadeia 723->722->724 com aliado lateral off-axis em (1206.9,106.9) sem esgotar recovery budget",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B1_M3_OVERSHOOT_1139_1219",
            "Bloco 1 M3: overshoot off-route em a=1227 (1139->1219) com reconexao segura sem oscilacao 180",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B1_M3_AIRBORNE_1139_1219_REAL",
            "Pos-MR12 MOV-01: travessia aerea 1139->1219 sobre trim elevado area=1204 (velZ=+27.5) sem OFF_ROUTE_UNRECOVERABLE + fail-closed em solo distante",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B1_M4_LOW_OBSTACLE_HULL_PROBE",
            "Bloco 1 M4: probe fisico F10/F19/F24 em 723->722, 960->962 e rampa saudavel 389->504",
            null, CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED",
            "Bloco 1 C6+C10: aliado bloqueador (>=38u) + cancelamento fail-closed com 0 leases e 0 dual-owner",
            null, CsTeam.Terrorist));
    }

    private void BeginBlock1Mov01Scenario(ScenarioStep step, float now)
    {
        _b1Started = false;
        _b1UnrecoveredBefore = 0;
        _b1InitialNavIdx = 0;
        _b1MaxNavIdx = 0;
        _b1PlanId = string.Empty;
        _b1BlockerSlot = -1;
        _b1StartX = _b1StartY = _b1StartZ = 0f;
        _b1MaxZ = -9999f;
        _b1SawRecovery = false;
        _b1Crossed = false;
        _b1DirReversals = 0;
        _b1PrevVx = _b1PrevVy = 0f;
        _b1MlMoveStart = GetMlMoveAppliedCount();

        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _plugin.CancelActivePositioningV4ForControlledScenario($"B1:{step.Id}");
        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"B1:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.ResetRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1;");

        var trs = Utilities.GetPlayers()
            .Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.Terrorist)
            .OrderBy(p => p.Slot)
            .ToList();
        if (trs.Count < 3)
        {
            RecordB1(step.Id, false, $"InsufficientTrBots(tr={trs.Count})", "BLOCKED", now, null);
            CompleteScenario(false, $"InsufficientTrBots(tr={trs.Count})", now);
            return;
        }

        ParkTeamFarAway(CsTeam.CounterTerrorist, new Vector(-1623.0f, -2220.5f, -251.0f));
        ParkTeamFarAway(CsTeam.Terrorist, new Vector(1185.5f, -135.6f, -162.5f));

        var trNoC4 = trs.Where(b => !BotLocomotionDriver.HasC4(b)).ToList();
        var botA = trNoC4.Count >= 3 ? trNoC4[0] : trs[0];
        var botB = trNoC4.Count >= 3 ? trNoC4[1] : trs[1];
        var blocker = trNoC4.Count >= 3 ? trNoC4[2] : trs[2];
        _actorSlot = botA.Slot;
        _secondarySlot = botB.Slot;

        switch (step.Id)
        {
            case "B1_M1_M2_PORTAL_723_722":
                // Ancora exata dos 5 esgotamentos MR12 no portal 723->722; parceiro botB aterrado em TR Spawn (mesma ancora de B1_C6)
                botA.PlayerPawn.Value?.Teleport(new Vector(1190.3f, 119.9f, -163.9f), new QAngle(0f, 152f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -211.0f, -164.0f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "B1_M1_PORTAL_722_724":
                botA.PlayerPawn.Value?.Teleport(new Vector(1232.1f, 128.6f, -166.7f), new QAngle(0f, 173f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -211.0f, -164.0f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "B1_RESIDUAL_723_722_724_SIDE_ALLY":
                // Reproduz geometria nao-sobreposta (dist=41.3u, dx=+33.7u > 32u hull) de aliado lateral off-axis ao sul-leste
                botA.PlayerPawn.Value?.Teleport(new Vector(1190.3f, 119.9f, -163.9f), new QAngle(0f, 152f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -211.0f, -164.0f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                blocker.PlayerPawn.Value?.Teleport(new Vector(1224.0f, 96.0f, -164.0f), new QAngle(0f, 152f, 0f), new Vector(0f, 0f, 0f));
                if (blocker.PlayerPawn.Value?.Bot != null) blocker.PlayerPawn.Value.Bot.IsStopping = true;
                _b1BlockerSlot = blocker.Slot;
                break;
            case "B1_M3_OVERSHOOT_1139_1219":
                botA.PlayerPawn.Value?.Teleport(new Vector(-1436.2f, 689.7f, -48.0f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -211.0f, -164.0f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "B1_M3_AIRBORNE_1139_1219_REAL":
                botA.PlayerPawn.Value?.Teleport(new Vector(-1361.5f, 701.0f, -80.0f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -211.0f, -164.0f), new QAngle(0f, 160f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "B1_M4_LOW_OBSTACLE_HULL_PROBE":
                botA.PlayerPawn.Value?.Teleport(new Vector(1190.3f, 119.9f, -163.9f), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                break;
            case "B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED":
                botA.PlayerPawn.Value?.Teleport(new Vector(750.1f, -1146.8f, -258.2f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                botB.PlayerPawn.Value?.Teleport(new Vector(1216.0f, -211.0f, -164.0f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                blocker.PlayerPawn.Value?.Teleport(new Vector(765.0f, -1110.0f, -255.5f), new QAngle(0f, -135f, 0f), new Vector(0f, 0f, 0f));
                if (blocker.PlayerPawn.Value?.Bot != null) blocker.PlayerPawn.Value.Bot.IsStopping = true;
                _b1BlockerSlot = blocker.Slot;
                break;
        }
    }

    private void TickBlock1Mov01Scenario(ScenarioStep step, float now, float elapsed)
    {
        if (_b1BlockerSlot >= 0)
        {
            var blkPawn = Utilities.GetPlayerFromSlot(_b1BlockerSlot)?.PlayerPawn.Value;
            if (blkPawn != null && blkPawn.IsValid)
            {
                if (blkPawn.Bot != null) blkPawn.Bot.IsStopping = true;
                blkPawn.Teleport(null, null, new Vector(0f, 0f, blkPawn.AbsVelocity?.Z ?? 0f));
            }
        }

        if (elapsed < 0.25f) return;

        // Cenario M4: Probe fisico real no servidor CS2 (zero chamadas em partida normal)
        if (step.Id == "B1_M4_LOW_OBSTACLE_HULL_PROBE")
        {
            var p723 = CsBotManagerPlugin.ProbeNavigationHullFractions(1190.3f, 119.9f, -163.9f, 1190.3f, 145.0f, -163.9f);
            var p960 = CsBotManagerPlugin.ProbeNavigationHullFractions(750.1f, -1146.8f, -258.2f, 723.8f, -1172.8f, -256.5f);
            var p389 = CsBotManagerPlugin.ProbeNavigationHullFractions(-690.5f, 546.1f, -94.0f, -690.5f, 520.0f, -82.1f);
            bool? b723 = CsBotManagerPlugin.TryTraceNavigationHullBetween(1190.3f, 119.9f, -163.9f, 1190.3f, 145.0f, -163.9f);
            bool? b960 = CsBotManagerPlugin.TryTraceNavigationHullBetween(750.1f, -1146.8f, -258.2f, 723.8f, -1172.8f, -256.5f);
            bool? b389 = CsBotManagerPlugin.TryTraceNavigationHullBetween(-690.5f, 546.1f, -94.0f, -690.5f, 520.0f, -82.1f);
            bool allProbesValid = (p723.F10.HasValue && p723.F19.HasValue && p723.F24.HasValue)
                && (p960.F10.HasValue && p960.F19.HasValue && p960.F24.HasValue)
                && (p389.F10.HasValue && p389.F19.HasValue && p389.F24.HasValue)
                && b723.HasValue && b960.HasValue && b389.HasValue;
            // Invariante fisico obrigatorio: degrau/rampa caminhavel 389->504 NAO pode sofrer falso positivo (b389 == false).
            bool pass = allProbesValid && b389 == false;
            string det = $"p723=(F10={p723.F10:F3},F19={p723.F19:F3},F24={p723.F24:F3},blk={b723}) " +
                         $"p960=(F10={p960.F10:F3},F19={p960.F19:F3},F24={p960.F24:F3},blk={b960}) " +
                         $"p389=(F10={p389.F10:F3},F19={p389.F19:F3},F24={p389.F24:F3},blk={b389})";
            RecordB1(step.Id, pass, det, pass ? "HULL_PROBE_CAPTURED_NO_STEP_FP" : "HULL_PROBE_ERROR_OR_STEP_FP", now, new
            {
                portal_723_722 = new { f10 = p723.F10, f19 = p723.F19, f24 = p723.F24, hull_blocked = b723 },
                portal_960_962 = new { f10 = p960.F10, f19 = p960.F19, f24 = p960.F24, hull_blocked = b960 },
                ramp_389_504 = new { f10 = p389.F10, f19 = p389.F19, f24 = p389.F24, hull_blocked = b389 },
                mlmove_delta = GetMlMoveAppliedCount() - _b1MlMoveStart,
            });
            CompleteScenario(pass, det, now);
            return;
        }

        // Cenario M3: avaliacao controlada de overshoot em a=1227 (1139->1219->1224->1232) + verificacao fisica do vetor rejoin
        if (step.Id == "B1_M3_OVERSHOOT_1139_1219")
        {
            var nav = NavMeshGraph.Default;
            if (nav == null)
            {
                RecordB1(step.Id, false, "NavMeshMissing", "BLOCKED", now, null);
                CompleteScenario(false, "NavMeshMissing", now);
                return;
            }
            var actor = Utilities.GetPlayerFromSlot(_actorSlot);
            var orig = actor?.PlayerPawn.Value?.AbsOrigin;
            if (orig == null)
            {
                RecordB1(step.Id, false, "ActorOriginMissing", "BLOCKED", now, null);
                CompleteScenario(false, "ActorOriginMissing", now);
                return;
            }
            var trav = new PositioningV4CertifiedPortalTraversalController();
            int[] areas = { 1139, 1219, 1224, 1232 };
            var route = new PositioningV4PhaseRoute("FINAL_APPROACH_V3_ROUTE", "b1_m3", "h_b1_m3", areas,
                new[] { new PositioningV4Waypoint(-1454.5f, 700.0f, -48.7f, 1232, "FINAL_APPROACH_V3_ROUTE") }, 200, 1000, 1500, 18000);
            int curArea = nav.ProjectPoint(orig.X, orig.Y, orig.Z, 32.0f).AreaId;
            var res = trav.EvaluateTraversal(nav, route, 0, orig.X, orig.Y, orig.Z, curArea);
            bool? rejoinHullBlocked = CsBotManagerPlugin.TryTraceNavigationHullBetween(
                orig.X, orig.Y, orig.Z, res.TargetX, res.TargetY, res.TargetZ);
            // Verificar tambem fail-closed C10 em area desconexa genuinamente a frente do plano 1139->1219 (signedDist >= 8.0)
            var failClosed = trav.EvaluateTraversal(nav, route, 0, -1800.0f, 200.0f, -164.0f, 723);
            bool pass = res.State != PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED
                && res.OffRouteOvershootRejoin
                && res.NextAreaIndex == 0
                && res.AdvancementReason == "OFF_ROUTE_OVERSHOOT_REJOIN"
                && res.TargetX < orig.X
                && rejoinHullBlocked == false
                && failClosed.State == PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED
                && failClosed.AdvancementReason == "OFF_ROUTE_UNRECOVERABLE"
                && !failClosed.CertifiedPortalConditionsValid;
            string det = $"curArea={curArea} state={res.State} reason={res.AdvancementReason} nextIdx={res.NextAreaIndex} rejoin={res.OffRouteOvershootRejoin} hullBlk={rejoinHullBlocked} failClosed={failClosed.AdvancementReason} tgt=({res.TargetX:F1},{res.TargetY:F1},{res.TargetZ:F1})";
            RecordB1(step.Id, pass, det, pass ? "OFF_ROUTE_REJOIN_VERIFIED" : "OVERSHOOT_FAILED", now, new
            {
                cur_area = curArea,
                state = res.State.ToString(),
                reason = res.AdvancementReason,
                next_idx = res.NextAreaIndex,
                off_route_rejoin = res.OffRouteOvershootRejoin,
                rejoin_hull_blocked = rejoinHullBlocked,
                fail_closed_reason = failClosed.AdvancementReason,
                target = new[] { MathF.Round(res.TargetX, 1), MathF.Round(res.TargetY, 1), MathF.Round(res.TargetZ, 1) },
            });
            CompleteScenario(pass, det, now);
            return;
        }

        // Cenario Pos-MR12: travessia aerea 1139->1219 sobre trim elevado area=1204 (sem OFF_ROUTE_UNRECOVERABLE)
        if (step.Id == "B1_M3_AIRBORNE_1139_1219_REAL")
        {
            var nav = NavMeshGraph.Default;
            if (nav == null)
            {
                RecordB1(step.Id, false, "NavMeshMissing", "BLOCKED", now, null);
                CompleteScenario(false, "NavMeshMissing", now);
                return;
            }
            var trav = new PositioningV4CertifiedPortalTraversalController();
            int[] areas = { 1024, 1138, 1139, 1219, 1224 };
            var route = new PositioningV4PhaseRoute("FINAL_APPROACH_V3_ROUTE", "b1_m3_air", "h_b1_m3_air", areas,
                new[] { new PositioningV4Waypoint(-1454.5f, 700.0f, -48.7f, 1224, "FINAL_APPROACH_V3_ROUTE") }, 200, 1000, 1500, 18000);
            var airRes = trav.EvaluateTraversal(nav, route, 2, -1416.4f, 694.8f, -12.3f, 1204, botVelZ: 27.5f);
            bool? wallClear = CsBotManagerPlugin.TryTraceSolidWallBetween(-1412.0f, 675.0f, -20.0f, -1412.5f, 700.0f, -40.7f);
            bool? hullBlocked = CsBotManagerPlugin.TryTraceNavigationHullBetween(-1412.0f, 675.0f, -44.0f, -1412.5f, 700.0f, -64.7f);
            var dropRes = trav.EvaluateTraversal(nav, route, 2, -1412.0f, 675.0f, -44.0f, 1204,
                tryTraceWall: (ax, ay, az, bx, by, bz) => CsBotManagerPlugin.TryTraceSolidWallBetween(ax, ay, az, bx, by, bz),
                tryTraceNavHull: (ax, ay, az, bx, by, bz) => CsBotManagerPlugin.TryTraceNavigationHullBetween(ax, ay, az, bx, by, bz),
                botVelZ: 0f);
            var failClosed = trav.EvaluateTraversal(nav, route, 2, -1800.0f, 200.0f, -164.0f, 723, botVelZ: 0f);
            bool pass = airRes.State == PositioningV4PortalTraversalState.PORTAL_CROSSING
                && airRes.AdvancementReason == "AIRBORNE_PORTAL_CROSSING"
                && airRes.CertifiedPortalConditionsValid
                && wallClear == false
                && dropRes.State != PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED
                && dropRes.AdvancementReason == "OFF_ROUTE_OVERSHOOT_REJOIN"
                && failClosed.State == PositioningV4PortalTraversalState.PORTAL_TRAVERSAL_FAILED
                && failClosed.AdvancementReason == "OFF_ROUTE_UNRECOVERABLE";
            string det = $"airState={airRes.State} airReason={airRes.AdvancementReason} dropState={dropRes.State} dropReason={dropRes.AdvancementReason} wallDropBlk={wallClear} hullDropBlk={hullBlocked} failClosed={failClosed.AdvancementReason}";
            RecordB1(step.Id, pass, det, pass ? "AIRBORNE_AND_DROP_REJOIN_VERIFIED" : "AIRBORNE_OR_DROP_FAILED", now, new
            {
                air_state = airRes.State.ToString(),
                air_reason = airRes.AdvancementReason,
                drop_state = dropRes.State.ToString(),
                drop_reason = dropRes.AdvancementReason,
                wall_drop_blocked = wallClear,
                hull_drop_blocked = hullBlocked,
                fail_closed_reason = failClosed.AdvancementReason,
            });
            CompleteScenario(pass, det, now);
            return;
        }

        var a = Utilities.GetPlayerFromSlot(_actorSlot);
        var b = Utilities.GetPlayerFromSlot(_secondarySlot);
        if (a == null || b == null)
        {
            ReleaseB1Blocker();
            RecordB1(step.Id, false, "ActorMissing", "BLOCKED", now, null);
            CompleteScenario(false, "ActorMissing", now);
            return;
        }

        if (!_b1Started)
        {
            _b1Started = true;
            var (site, spotA, spotB) = step.Id == "B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED"
                ? ("A", "a_tetris_corner_ramp_palace", "tr_a_ramp_staging_wait")
                : ("B", "tr_b_apps_house_staging", "tr_b_tapete_window_market_awp");
            _b1UnrecoveredBefore = _plugin.GetControlledTrV4BotState(_actorSlot).UnrecoveredStuck;
            bool ok = _plugin.TryStartControlledTrV4Scenario(a, b, site, spotA, spotB, out _b1PlanId, out _, out string err);
            if (!ok)
            {
                ReleaseB1Blocker();
                RecordB1(step.Id, false, $"StartTrV4Failed:{err}", "BLOCKED", now, null);
                CompleteScenario(false, $"StartTrV4Failed:{err}", now);
                return;
            }
            var st0 = _plugin.GetControlledTrV4BotState(_actorSlot);
            _b1InitialNavIdx = st0.NavAreaIdx;
            _b1MaxNavIdx = st0.NavAreaIdx;
            var p0 = a.PlayerPawn.Value?.AbsOrigin;
            _b1StartX = p0?.X ?? 0f;
            _b1StartY = p0?.Y ?? 0f;
            _b1StartZ = p0?.Z ?? 0f;
            _b1MaxZ = _b1StartZ;
            return;
        }

        _plugin.TickControlledTrV4ForScenario();
        var st = _plugin.GetControlledTrV4BotState(_actorSlot);
        if (st.NavAreaIdx > _b1MaxNavIdx) _b1MaxNavIdx = st.NavAreaIdx;
        if (st.ActiveRecoveryUntilTick >= Server.TickCount) _b1SawRecovery = true;
        var pos = a.PlayerPawn.Value?.AbsOrigin;
        var vel = a.PlayerPawn.Value?.AbsVelocity;
        if (pos != null && pos.Z > _b1MaxZ) _b1MaxZ = pos.Z;
        if (vel != null)
        {
            float spd = MathF.Sqrt(vel.X * vel.X + vel.Y * vel.Y);
            if (spd >= 40.0f)
            {
                if (_b1PrevVx != 0f || _b1PrevVy != 0f)
                {
                    float prevLen = MathF.Sqrt(_b1PrevVx * _b1PrevVx + _b1PrevVy * _b1PrevVy);
                    if (prevLen > 1f && ((vel.X / spd) * (_b1PrevVx / prevLen) + (vel.Y / spd) * (_b1PrevVy / prevLen)) < -0.7f)
                        _b1DirReversals++;
                }
                _b1PrevVx = vel.X;
                _b1PrevVy = vel.Y;
            }
        }

        bool exhausted = st.UnrecoveredStuck > _b1UnrecoveredBefore
            || st.LastReason.Contains("EXHAUSTED", StringComparison.OrdinalIgnoreCase);

        bool crossed = step.Id switch
        {
            "B1_M1_M2_PORTAL_723_722" => st.CurrentNavArea == 722 || st.CurrentNavArea == 724 || st.CurrentNavArea == 743 || (pos != null && pos.Y >= 132.0f),
            "B1_M1_PORTAL_722_724" => st.CurrentNavArea == 724 || st.CurrentNavArea == 743 || st.CurrentNavArea == 783 || (pos != null && pos.X <= 1165.0f),
            "B1_RESIDUAL_723_722_724_SIDE_ALLY" => st.CurrentNavArea == 724 || st.CurrentNavArea == 743 || st.CurrentNavArea == 783,
            "B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED" => st.CurrentNavArea == 962 || st.CurrentNavArea == 1068 || st.CurrentNavArea == 2534 || (pos != null && pos.Y <= _b1StartY - 24.0f),
            _ => false,
        };
        if (crossed) _b1Crossed = true;
        float maxDzAllowed = step.Id == "B1_M1_PORTAL_722_724" ? 68.0f : 45.0f;
        bool noSkyLoop = (_b1MaxZ - _b1StartZ) <= maxDzAllowed;

        if (_b1Crossed || exhausted || elapsed >= 12.0f)
        {
            ReleaseB1Blocker();
            var coord = _plugin.GetControlledTrV4Coordinator();
            float moved = pos != null ? MathF.Sqrt((pos.X - _b1StartX) * (pos.X - _b1StartX) + (pos.Y - _b1StartY) * (pos.Y - _b1StartY)) : 0f;

            bool pass;
            int leasesAfter = 0;
            if (step.Id == "B1_C6_ALLY_BLOCK_AND_C10_FAILCLOSED")
            {
                _plugin.CancelActivePositioningV4ForControlledScenario("B1_C10_VERIFY_CLEANUP");
                leasesAfter = coord?.NativeSuppressionLease.ActiveLeaseCount ?? 0;
                int wpLeasesAfter = coord?.WeaponAuthority.ActiveLeaseCount ?? 0;
                pass = !exhausted && _b1Crossed && noSkyLoop && leasesAfter == 0 && wpLeasesAfter == 0;
                string detC6 = $"plan={_b1PlanId} crossed={_b1Crossed} moved={moved:F1}u curArea={st.CurrentNavArea} maxDz={_b1MaxZ - _b1StartZ:F1} sawRec={_b1SawRecovery} reversals={_b1DirReversals} leasesAfter={leasesAfter} wpLeasesAfter={wpLeasesAfter} exhausted={exhausted}";
                RecordB1(step.Id, pass, detC6, pass ? "ALLY_BLOCK_AND_CLEANUP_PASS" : "ALLY_BLOCK_OR_CLEANUP_FAIL", now, new { moved_2d = MathF.Round(moved, 1), current_area = st.CurrentNavArea, saw_recovery = _b1SawRecovery, reversals = _b1DirReversals, leases_after = leasesAfter, wp_leases_after = wpLeasesAfter, exhausted });
                CompleteScenario(pass, detC6, now);
                return;
            }

            pass = !exhausted && _b1Crossed && noSkyLoop;
            string cls = pass ? "CROSSING_CONFIRMED" : (exhausted ? "V4_RECOVERY_BUDGET_EXHAUSTED" : (_b1Crossed && !noSkyLoop ? "SKY_LOOP_EXCEEDED" : "TIMEOUT_NOT_CROSSED"));
            string det = $"class={cls} plan={_b1PlanId} crossed={_b1Crossed} moved={moved:F1}u navIdx={_b1InitialNavIdx}->{_b1MaxNavIdx} curArea={st.CurrentNavArea} pos=({pos?.X:F1},{pos?.Y:F1},{pos?.Z:F1}) maxDz={_b1MaxZ - _b1StartZ:F1} sawRec={_b1SawRecovery} reversals={_b1DirReversals} unrecDelta={st.UnrecoveredStuck - _b1UnrecoveredBefore} lastReason={st.LastReason}";
            RecordB1(step.Id, pass, det, cls, now, new
            {
                classification = cls,
                plan_id = _b1PlanId,
                moved_2d = MathF.Round(moved, 1),
                initial_nav_idx = _b1InitialNavIdx,
                max_nav_idx = _b1MaxNavIdx,
                current_area = st.CurrentNavArea,
                saw_recovery = _b1SawRecovery,
                reversals = _b1DirReversals,
                exhausted,
                unrec_delta = st.UnrecoveredStuck - _b1UnrecoveredBefore,
                last_reason = st.LastReason,
                mlmove_delta = GetMlMoveAppliedCount() - _b1MlMoveStart,
            });
            CompleteScenario(pass, det, now);
        }
    }

    private void ReleaseB1Blocker()
    {
        if (_b1BlockerSlot >= 0)
        {
            var blkDone = Utilities.GetPlayerFromSlot(_b1BlockerSlot)?.PlayerPawn.Value?.Bot;
            if (blkDone != null) blkDone.IsStopping = false;
            _b1BlockerSlot = -1;
        }
    }

    private void RecordB1(string id, bool pass, string detail, string classification, float now, object? extra)
    {
        _b1Records.Add(new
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
