using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;
using CsBotManager.PositioningV4.CtFullTeam;

namespace Stage2FullTeamProbePlugin;

public sealed class Stage2FullTeamProbePlugin : BasePlugin
{
    public override string ModuleName => "Stage2FullTeamProbePlugin";
    public override string ModuleVersion => "1.0.0-stage2-full-team-temp";

    private const uint FL_ONGROUND = 1u;

    private bool _active;
    private string _outDir = string.Empty;
    private NavMeshGraph? _nav;
    private PositioningV4CtEdgeProfileRegistry? _reg;
    private PositioningV4CtFullTeamExecutionCoordinator? _coord;

    private string _state = "WAIT_BOTS";
    private int _round = 1;
    private const int TotalRounds = 10;
    private int _prepTicks = 0;
    private int _warmTicks = 900;
    private int _runStartTick = 0;
    private int _diagTicks = 0;
    private bool _done = false;

    private PositioningV4CtFullTeamPlan? _plan;
    private readonly Dictionary<int, CtCertifiedPhaseRoute> _routes = new();
    private readonly Dictionary<int, PositioningV4CtLocalEdgeTraversalController> _ctrls = new();
    private readonly Dictionary<int, int> _wpIdx = new();
    private readonly Dictionary<int, bool> _reached = new();
    private readonly Dictionary<int, double> _elapsedBySlot = new();
    private readonly Dictionary<int, int> _staggerTicks = new();
    private readonly Dictionary<int, double> _startZ = new();
    private readonly Dictionary<int, string> _spotBySlot = new();
    private readonly Dictionary<int, string> _sectorBySlot = new();
    private readonly Dictionary<int, (float X, float Y, float Z, float Yaw)> _goalBySlot = new();
    private bool _anyJump = false;
    private bool _anyCrouch = false;
    private int _friendlyBlockingCount = 0;

    // 5 certified CT spawn staging points (well-spaced across CT Spawn to avoid initial bump)
    private static readonly (float X, float Y, float Z)[] SpawnPoints = new[]
    {
        (-1620f, -1810f, -268f),
        (-1520f, -1840f, -268f),
        (-1700f, -1860f, -268f),
        (-1460f, -1920f, -268f),
        (-1620f, -1940f, -268f),
    };

    private static List<CtSpotInput> ActiveCatalog() => new()
    {
        new("a_triple_box_hold", "A", -660.9, -2198.9, -180.0, 36.2, 9.5, true),
        new("ct_retake_a_ticket_hold_ramp", "A", -1020.9, -2489.1, -168.0, 37.2, 6.6, true),
        new("mid_connector_top_hold_underpass", "Mid", -520.1, -1034.8, -168.0, 130.5, 14.5, true),
        new("ct_b_site_market_crossfire_1868", "B", -2080.0, -544.0, -164.0, 81.8, 11.63, true),
        new("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -168.0, 160.0, 5.8, true),
    };

    private static PositioningV4CtFeatureFlags ActiveFlags() => new()
    {
        PositioningV4CtFullTeamEnabled = true,
        PositioningV4CtFiveBotEnabled = true,
        PositioningV4CtRotationEnabled = true,
        PositioningV4CtRetakeDefuseShadowEnabled = true,
        PositioningV4CtShadowOnlyEnabled = false,
    };

    public override void Load(bool hotReload)
    {
        string? flag = Environment.GetEnvironmentVariable("CSBOT_STAGE2_FULLTEAM_ACTIVE");
        _active = string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase) || flag == "1";
        _outDir = Environment.GetEnvironmentVariable("CSBOT_STAGE2_FULLTEAM_OUTDIR") ?? Path.Combine(ModuleDirectory, "full_team_out");
        if (!_active) return;

        Directory.CreateDirectory(_outDir);
        string navPath = Path.Combine(ModuleDirectory, "MapProfiles", "de_mirage_nav_graph.json");
        _nav = File.Exists(navPath) ? NavMeshGraph.LoadFromFile(navPath) : NavMeshGraph.Default;
        _reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        _coord = new PositioningV4CtFullTeamExecutionCoordinator(ActiveFlags());
        RegisterListener<Listeners.OnTick>(OnTick);
    }

    private static bool IsDucked(CCSPlayerPawn pawn)
    {
        var mv = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
        return mv != null && (mv.Ducked || mv.DuckAmount > 0.15f);
    }

    private static void ClearDuck(CCSPlayerPawn pawn)
    {
        var mv = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
        if (mv != null) { mv.Ducked = false; mv.Ducking = false; mv.DuckAmount = 0f; }
    }

    private int ProjectArea(Vector pos)
    {
        var nav = _nav ?? NavMeshGraph.Default;
        if (nav == null) return -1;
        var proj = nav.ProjectPoint(pos.X, pos.Y, pos.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        return proj.IsValid ? proj.AreaId : -1;
    }

    private void OnTick()
    {
        if (!_active || _done || _reg == null || _coord == null) return;
        if (Server.TickCount < 320) return;

        var ctBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 3 && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null).OrderBy(p => p.Slot).ToList();
        var trBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 2 && p.PawnIsAlive).ToList();

        if (_state == "WAIT_BOTS")
        {
            if (ctBots.Count < 5 || trBots.Count > 0)
            {
                if (++_diagTicks % 64 == 0)
                {
                    File.AppendAllText(Path.Combine(_outDir, "full_team_diag.log"), $"[{DateTime.UtcNow:O}] WAIT_BOTS ct={ctBots.Count} tr={trBots.Count} tick={Server.TickCount}\n");
                    Server.ExecuteCommand("mp_autoteambalance 0; mp_limitteams 0; bot_join_team ct; bot_quota_mode normal; bot_quota 5; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                    foreach (var tr in trBots) { var uid = tr.UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
                    if (ctBots.Count < 5) Server.ExecuteCommand("bot_add_ct");
                }
                return;
            }
            for (int i = 5; i < ctBots.Count; i++) { var uid = ctBots[i].UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
            File.AppendAllText(Path.Combine(_outDir, "full_team_diag.log"), $"[{DateTime.UtcNow:O}] WAIT_BOTS -> PREPARE ct={ctBots.Count} tick={Server.TickCount}\n");
            foreach (var b in ctBots.Take(5)) b.ExecuteClientCommand("slot1");
            Server.ExecuteCommand("css_plugins unload CsBotManager; mp_freezetime 0; mp_roundtime 60; mp_ignore_round_win_conditions 1; mp_warmup_end; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
            _state = "PREPARE";
            _prepTicks = 0;
            return;
        }

        if (ctBots.Count < 5)
        {
            if (++_diagTicks % 64 == 0)
            {
                File.AppendAllText(Path.Combine(_outDir, "full_team_diag.log"), $"[{DateTime.UtcNow:O}] RECOVER ct={ctBots.Count} tr={trBots.Count} state={_state} tick={Server.TickCount}\n");
                Server.ExecuteCommand("mp_autoteambalance 0; mp_limitteams 0; bot_join_team ct; bot_quota_mode normal; bot_quota 5; bot_add_ct");
            }
            return;
        }
        ctBots = ctBots.Take(5).ToList();
        int tick = Server.TickCount;

        if (_state == "PREPARE")
        {
            if (_warmTicks > 0) { _warmTicks--; return; }
            for (int i = 0; i < 5; i++) ClearDuck(ctBots[i].PlayerPawn.Value!);
            if (_prepTicks == 0)
            {
                foreach (var door in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("prop_door_rotating")) door.AcceptInput("Open");
                Server.ExecuteCommand("bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                for (int i = 0; i < 5; i++)
                {
                    var p = ctBots[i].PlayerPawn.Value!;
                    var sp = SpawnPoints[i];
                    p.Teleport(new Vector(sp.X, sp.Y, sp.Z), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                    if (p.Bot != null) p.Bot.IsStopping = true;
                }
            }
            else if (_prepTicks < 8)
            {
                for (int i = 0; i < 5; i++)
                {
                    var p = ctBots[i].PlayerPawn.Value!;
                    p.Teleport(null, null, new Vector(0f, 0f, 0f));
                    if (p.Bot != null) p.Bot.IsStopping = true;
                }
            }
            _prepTicks++;
            if (_prepTicks >= 10)
            {
                Server.ExecuteCommand("bot_stop 1; bot_crouch 0");
                _coord.OnRoundEndOrUnload(tick - 1, $"ROUND_{_round}_RESET");
                var freezeBots = new List<CtFreezeBotInput>();
                for (int i = 0; i < 5; i++)
                {
                    var b = ctBots[i];
                    var pos = b.PlayerPawn.Value!.AbsOrigin!;
                    freezeBots.Add(new CtFreezeBotInput(b.Slot, true, i < 2, pos.X, pos.Y, pos.Z));
                }

                var cat = ActiveCatalog();
                _plan = _coord.Planner.BuildFreezeTimePlan(
                    _round, "de_mirage", $"s2_r{_round}", freezeBots, cat, ActiveFlags(),
                    targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
                    nav: _nav, enforceCertifiedStage2Scope: true);

                if (_plan == null || !_coord.TryCommitFreezePlan(_plan, tick))
                {
                    File.AppendAllText(Path.Combine(_outDir, "full_team_rounds.jsonl"), JsonSerializer.Serialize(new { round = _round, classification = "STRUCTURAL_FAILURE", reason = "PLAN_OR_COMMIT_FAIL" }) + "\n");
                    _done = true;
                    File.WriteAllText(Path.Combine(_outDir, "full_team_done.flag"), "DONE\n");
                    return;
                }

                _routes.Clear();
                _ctrls.Clear();
                _wpIdx.Clear();
                _reached.Clear();
                _elapsedBySlot.Clear();
                _staggerTicks.Clear();
                _startZ.Clear();
                _spotBySlot.Clear();
                _sectorBySlot.Clear();
                _goalBySlot.Clear();
                _anyJump = false;
                _anyCrouch = false;
                _friendlyBlockingCount = 0;

                // Schedule longest route first with real 24-tick (0.375s) queue spacing so A-Ticket & B-1450 never block Mid/A-Triple/B-1868
                var orderedMembers = _plan.Members.OrderByDescending(m => m.EstimatedArrivalS).ToList();
                int idx = 0;
                foreach (var m in orderedMembers)
                {
                    var bot = ctBots.First(b => b.Slot == m.Slot);
                    var pos = bot.PlayerPawn.Value!.AbsOrigin!;
                    var spotInput = cat.First(s => s.SpotId == m.TargetSpotId);
                    var cert = PositioningV4CtPhysicalRouteCertifier.Certify(
                        _nav!, _reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                        pos.X, pos.Y, pos.Z, spotInput);

                    _routes[m.Slot] = cert.PrimaryRoute ?? m.CertifiedRoute!;
                    _ctrls[m.Slot] = new PositioningV4CtLocalEdgeTraversalController();
                    _wpIdx[m.Slot] = 0;
                    _reached[m.Slot] = false;
                    _elapsedBySlot[m.Slot] = 0.0;
                    _staggerTicks[m.Slot] = idx * 24;
                    _startZ[m.Slot] = pos.Z;
                    _spotBySlot[m.Slot] = m.TargetSpotId;
                    _sectorBySlot[m.Slot] = m.TargetSector;
                    _goalBySlot[m.Slot] = ((float)spotInput.X, (float)spotInput.Y, (float)spotInput.Z, (float)m.WatchIntent.ExpectedWatchYaw);
                    idx++;
                }

                _runStartTick = tick;
                _state = "RUNNING";
            }
            return;
        }

        if (_state == "RUNNING" && _plan != null)
        {
            double elapsedS = (tick - _runStartTick) / 64.0;
            var activePositions = new List<(int Slot, float X, float Y)>();

            foreach (var b in ctBots)
            {
                int slot = b.Slot;
                var pawn = b.PlayerPawn.Value!;
                if (pawn.Bot != null) pawn.Bot.IsStopping = true;
                var pos = pawn.AbsOrigin!;
                var vel = pawn.AbsVelocity;
                activePositions.Add((slot, pos.X, pos.Y));

                if (_reached[slot]) continue;
                if ((tick - _runStartTick) < _staggerTicks[slot]) continue;

                if (IsDucked(pawn)) _anyCrouch = true;
                if ((pawn.Flags & FL_ONGROUND) == 0 && (vel?.Z ?? 0f) > 85f) _anyJump = true;

                int curArea = ProjectArea(pos);
                double spd = vel != null ? Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0.0;
                int wp = _wpIdx[slot];
                var route = _routes[slot];
                var ctrl = _ctrls[slot];

                var dec = ctrl.EvaluateStep(
                    slot, $"ft_r{_round}_{slot}", route, null, _reg,
                    PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                    tick, pos.X, pos.Y, pos.Z, curArea, spd, Math.Max(0, 18.0 - elapsedS), ref wp);
                if (wp < route.Waypoints.Length - 1)
                {
                    var curWp = route.Waypoints[wp];
                    bool isPcWp = curWp.ProfileKey?.RouteFamily == PositioningV4CtPortalChainProfile.MarketDoorProfileFamily;
                    if (!isPcWp && Math.Sqrt((curWp.X - pos.X) * (curWp.X - pos.X) + (curWp.Y - pos.Y) * (curWp.Y - pos.Y)) <= 72.0)
                        wp++;
                }
                _wpIdx[slot] = wp;

                var goal = _goalBySlot[slot];
                float tx = dec.SteeringTarget.X, ty = dec.SteeringTarget.Y;
                float dx = tx - pos.X, dy = ty - pos.Y;
                float d = MathF.Sqrt(dx * dx + dy * dy);
                if (d > 4f)
                {
                    float nx = dx / d, ny = dy / d;
                    float yaw = MathF.Atan2(ny, nx) * (180f / MathF.PI);
                    pawn.Teleport(null, new QAngle(0f, yaw, 0f), new Vector(nx * 250f, ny * 250f, vel?.Z ?? 0f));
                }

                double dGoal = Math.Sqrt((goal.X - pos.X) * (goal.X - pos.X) + (goal.Y - pos.Y) * (goal.Y - pos.Y));
                if (dGoal <= 68.0)
                {
                    _reached[slot] = true;
                    _elapsedBySlot[slot] = Math.Round(elapsedS, 4);
                    pawn.Teleport(null, new QAngle(0f, goal.Yaw, 0f), new Vector(0f, 0f, 0f));
                }
            }

            // Friendly blocking check (two moving bots within 28u)
            for (int i = 0; i < activePositions.Count; i++)
            {
                for (int j = i + 1; j < activePositions.Count; j++)
                {
                    if (_reached[activePositions[i].Slot] && _reached[activePositions[j].Slot]) continue;
                    double dd = Math.Sqrt(Math.Pow(activePositions[i].X - activePositions[j].X, 2) + Math.Pow(activePositions[i].Y - activePositions[j].Y, 2));
                    if (dd < 26.0 && (tick - _runStartTick) > 64) _friendlyBlockingCount++;
                }
            }

            bool allReached = _reached.Values.All(v => v);
            bool timedOut = elapsedS >= 17.8;

            if (allReached || timedOut)
            {
                int reachedCount = _reached.Values.Count(v => v);
                int b1868Slot = _spotBySlot.First(kv => kv.Value == "ct_b_site_market_crossfire_1868").Key;
                int b1450Slot = _spotBySlot.First(kv => kv.Value == "ct_retake_b_kitchen_entry").Key;
                int pcConf1868 = _ctrls[b1868Slot].PortalChainConfirmations;
                int pcAct1450 = _ctrls[b1450Slot].PortalChainActivations;
                int legacyRej = _ctrls.Values.Sum(c => c.LegacySupersededRejections);

                bool ok = allReached && reachedCount == 5 && legacyRej == 0 && pcAct1450 == 0 && _elapsedBySlot.Values.All(t => t <= 18.0);
                var rec = new
                {
                    round = _round,
                    intent = _plan.Intent.ToString(),
                    count_a = _plan.CountA,
                    count_mid = _plan.CountMid,
                    count_b = _plan.CountB,
                    reached_count = reachedCount,
                    handoff_success_count = ok ? 5 : reachedCount,
                    max_arrival_s = _elapsedBySlot.Values.Any() ? _elapsedBySlot.Values.Max() : Math.Round(elapsedS, 4),
                    arrivals_by_spot = _spotBySlot.ToDictionary(kv => kv.Value, kv => _elapsedBySlot[kv.Key]),
                    b1868_portal_chain_confirmations = pcConf1868,
                    b1450_portal_chain_activations = pcAct1450,
                    legacy_superseded_rejections = legacyRej,
                    friendly_blocking_ticks = _friendlyBlockingCount,
                    jump_detected = _anyJump,
                    crouch_detected = _anyCrouch,
                    active_leases_before_reset = _coord.ActiveLeaseCount,
                    classification = ok ? "SUCCESS" : "STRUCTURAL_FAILURE",
                };
                File.AppendAllText(Path.Combine(_outDir, "full_team_rounds.jsonl"), JsonSerializer.Serialize(rec) + "\n");

                _coord.OnRoundEndOrUnload(tick + 1, $"ROUND_{_round}_END");

                if (_round < TotalRounds)
                {
                    _round++;
                    _state = "PREPARE";
                    _prepTicks = 0;
                }
                else
                {
                    _done = true;
                    File.WriteAllText(Path.Combine(_outDir, "full_team_done.flag"), "DONE\n");
                }
            }
        }
    }
}
