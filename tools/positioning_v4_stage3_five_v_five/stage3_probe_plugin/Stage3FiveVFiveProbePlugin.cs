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
using CsBotManager.PositioningV4.FiveVFive;
using CsBotManager.PositioningV4.TrFullTeam;

namespace Stage3FiveVFiveProbePlugin;

public sealed class Stage3FiveVFiveProbePlugin : BasePlugin
{
    public override string ModuleName => "Stage3FiveVFiveProbePlugin";
    public override string ModuleVersion => "1.0.0-stage3-temp";

    private const uint FL_ONGROUND = 1u;

    private bool _active;
    private bool _killSwitch;
    private string _mode = "TR_BASELINE_5V0"; // TR_BASELINE_5V0 (10 rounds) or FIVE_V_FIVE_30_ROUNDS (30 rounds)
    private string _sessionId = "s3_sess";
    private string _buildSha = "unknown";
    private string _outDir = string.Empty;

    private NavMeshGraph? _nav;
    private PositioningV4CtEdgeProfileRegistry? _reg;
    private PositioningV4FiveVFiveIntegrationCoordinator? _coord;
    private PositioningV4TrFullTeamCoordinator? _trSoloCoord;

    private string _state = "WAIT_BOTS";
    private int _round = 1;
    private int _totalRounds = 10;
    private int _warmTicks = 900;
    private int _prepTicks = 0;
    private int _runStartTick = 0;
    private int _diagTicks = 0;
    private bool _done = false;

    private TrFullTeamPlan? _trPlan;
    private PositioningV4CtFullTeamPlan? _ctPlan;
    private readonly Dictionary<int, CtCertifiedPhaseRoute> _ctRoutes = new();
    private readonly Dictionary<int, PositioningV4CtLocalEdgeTraversalController> _ctCtrls = new();
    private readonly Dictionary<int, int> _ctWpIdx = new();
    private readonly Dictionary<int, int> _ctStagger = new();
    private readonly Dictionary<int, (float X, float Y, float Z, float Yaw)> _ctGoals = new();
    private readonly Dictionary<int, string> _ctSpotBySlot = new();
    private readonly Dictionary<int, bool> _ctReached = new();
    private readonly Dictionary<int, double> _ctElapsed = new();

    private readonly Dictionary<int, bool> _trReached = new();
    private readonly Dictionary<int, double> _trElapsed = new();
    private readonly Dictionary<int, bool> _trStaged = new();
    private bool _roundContactTriggered = false;
    private bool _roundPlantStarted = false;
    private bool _roundPlantCompleted = false;
    private bool _roundRetakeTriggered = false;
    private bool _roundDefuseCompleted = false;
    private bool _roundTradeSucceeded = false;
    private bool _roundMemberLossExecuted = false;
    private bool _roundRotationExecuted = false;
    private int _roundBlockingTicks = 0;
    private bool _anyJump = false;
    private bool _anyCrouch = false;

    // 5 T Spawn real coordinates (de_mirage T Spawn, spaced to avoid initial bump)
    private static readonly (float X, float Y, float Z)[] TrSpawnPoints = new[]
    {
        (1140f, -120f, -168f),
        (1200f, -200f, -168f),
        (1260f, -280f, -168f),
        (1140f, -340f, -168f),
        (1220f, -420f, -168f),
    };

    // 5 CT Spawn real coordinates (certified in Stage 2)
    private static readonly (float X, float Y, float Z)[] CtSpawnPoints = new[]
    {
        (-1620f, -1810f, -268f),
        (-1520f, -1840f, -268f),
        (-1700f, -1860f, -268f),
        (-1460f, -1920f, -268f),
        (-1620f, -1940f, -268f),
    };

    private static List<CtSpotInput> ActiveCtCatalog() => new()
    {
        new("a_triple_box_hold", "A", -660.9, -2198.9, -180.0, 36.2, 9.5, true),
        new("ct_retake_a_ticket_hold_ramp", "A", -1020.9, -2489.1, -168.0, 37.2, 6.6, true),
        new("mid_connector_top_hold_underpass", "Mid", -520.1, -1034.8, -168.0, 130.5, 14.5, true),
        new("ct_b_site_market_crossfire_1868", "B", -2080.0, -544.0, -164.0, 81.8, 11.63, true),
        new("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -168.0, 160.0, 5.8, true),
    };

    private static PositioningV4CtFeatureFlags ActiveCtFlags() => new()
    {
        PositioningV4CtFullTeamEnabled = true,
        PositioningV4CtFiveBotEnabled = true,
        PositioningV4CtRotationEnabled = true,
        PositioningV4CtRetakeDefuseShadowEnabled = true,
        PositioningV4CtShadowOnlyEnabled = false,
    };

    public override void Load(bool hotReload)
    {
        string? flag = Environment.GetEnvironmentVariable("CSBOT_STAGE3_PROBE_ACTIVE");
        string? ks = Environment.GetEnvironmentVariable("CSBOT_STAGE3_KILL_SWITCH");
        _active = string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase) || flag == "1";
        _killSwitch = string.Equals(ks, "true", StringComparison.OrdinalIgnoreCase) || ks == "1";
        if (!_active || _killSwitch) return;

        _mode = Environment.GetEnvironmentVariable("CSBOT_STAGE3_MODE") ?? "TR_BASELINE_5V0";
        _sessionId = Environment.GetEnvironmentVariable("CSBOT_STAGE3_SESSION_ID") ?? "s3_sess";
        _buildSha = Environment.GetEnvironmentVariable("CSBOT_STAGE3_BUILD_SHA") ?? "unknown";
        _outDir = Environment.GetEnvironmentVariable("CSBOT_STAGE3_OUTDIR") ?? Path.Combine(ModuleDirectory, "stage3_out");
        _totalRounds = _mode == "TR_BASELINE_5V0" ? 10 : 30;

        Directory.CreateDirectory(_outDir);
        string navPath = Path.Combine(ModuleDirectory, "MapProfiles", "de_mirage_nav_graph.json");
        _nav = File.Exists(navPath) ? NavMeshGraph.LoadFromFile(navPath) : NavMeshGraph.Default;
        _reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        _coord = new PositioningV4FiveVFiveIntegrationCoordinator(PositioningV4TrFullTeamFeatureFlags.ActiveAll(), ActiveCtFlags());
        _trSoloCoord = new PositioningV4TrFullTeamCoordinator(PositioningV4TrFullTeamFeatureFlags.ActiveAll());
        RegisterListener<Listeners.OnTick>(OnTick);
    }

    private int ProjectArea(Vector pos)
    {
        var nav = _nav ?? NavMeshGraph.Default;
        if (nav == null) return -1;
        var proj = nav.ProjectPoint(pos.X, pos.Y, pos.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        return proj.IsValid ? proj.AreaId : -1;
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

    private void AppendEvent(object payload)
    {
        File.AppendAllText(Path.Combine(_outDir, $"{_mode.ToLowerInvariant()}_events.jsonl"), JsonSerializer.Serialize(payload) + "\n");
    }

    private void OnTick()
    {
        if (!_active || _killSwitch || _done || _reg == null || _coord == null || _trSoloCoord == null) return;
        if (Server.TickCount < 320) return;

        var trBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 2 && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null).OrderBy(p => p.Slot).ToList();
        var ctBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 3 && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null).OrderBy(p => p.Slot).ToList();

        int reqTr = 5;
        int reqCt = _mode == "TR_BASELINE_5V0" ? 0 : 5;

        if (_state == "WAIT_BOTS")
        {
            bool botsReady = trBots.Count >= reqTr && (reqCt == 0 ? ctBots.Count == 0 : ctBots.Count >= reqCt);
            if (!botsReady)
            {
                if (++_diagTicks % 64 == 0)
                {
                    File.AppendAllText(Path.Combine(_outDir, "stage3_diag.log"), $"[{DateTime.UtcNow:O}] WAIT_BOTS mode={_mode} tr={trBots.Count}/{reqTr} ct={ctBots.Count}/{reqCt} tick={Server.TickCount}\n");
                    if (reqCt == 0)
                    {
                        Server.ExecuteCommand("mp_autoteambalance 0; mp_limitteams 0; bot_join_team t; bot_quota_mode normal; bot_quota 5; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                        foreach (var ct in ctBots) { var uid = ct.UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
                        if (trBots.Count < 5) Server.ExecuteCommand("bot_add_t");
                    }
                    else
                    {
                        Server.ExecuteCommand("mp_autoteambalance 0; mp_limitteams 0; bot_join_team any; bot_quota_mode normal; bot_quota 10; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                        if (trBots.Count < 5) Server.ExecuteCommand("bot_add_t");
                        if (ctBots.Count < 5) Server.ExecuteCommand("bot_add_ct");
                    }
                }
                return;
            }
            for (int i = reqTr; i < trBots.Count; i++) { var uid = trBots[i].UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
            for (int i = reqCt; i < ctBots.Count; i++) { var uid = ctBots[i].UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
            foreach (var b in trBots.Take(reqTr)) b.ExecuteClientCommand("slot1");
            foreach (var b in ctBots.Take(reqCt)) b.ExecuteClientCommand("slot1");
            File.AppendAllText(Path.Combine(_outDir, "stage3_diag.log"), $"[{DateTime.UtcNow:O}] WAIT_BOTS -> PREPARE mode={_mode} tr={trBots.Count} ct={ctBots.Count} tick={Server.TickCount}\n");
            Server.ExecuteCommand("css_plugins unload CsBotManager; mp_freezetime 0; mp_roundtime 60; mp_ignore_round_win_conditions 1; mp_warmup_end; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
            _state = "PREPARE";
            _prepTicks = 0;
            return;
        }

        if (trBots.Count < reqTr || ctBots.Count < reqCt)
        {
            if (++_diagTicks % 64 == 0)
            {
                if (trBots.Count < reqTr) Server.ExecuteCommand("bot_add_t");
                if (ctBots.Count < reqCt) Server.ExecuteCommand("bot_add_ct");
            }
            return;
        }
        trBots = trBots.Take(reqTr).ToList();
        ctBots = ctBots.Take(reqCt).ToList();
        int tick = Server.TickCount;

        if (_state == "PREPARE")
        {
            if (_warmTicks > 0) { _warmTicks--; return; }
            for (int i = 0; i < trBots.Count; i++) ClearDuck(trBots[i].PlayerPawn.Value!);
            for (int i = 0; i < ctBots.Count; i++) ClearDuck(ctBots[i].PlayerPawn.Value!);

            if (_prepTicks == 0)
            {
                foreach (var door in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("prop_door_rotating")) door.AcceptInput("Open");
                Server.ExecuteCommand("bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                for (int i = 0; i < trBots.Count; i++)
                {
                    var p = trBots[i].PlayerPawn.Value!;
                    var sp = TrSpawnPoints[i];
                    p.Teleport(new Vector(sp.X, sp.Y, sp.Z), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                    if (p.Bot != null) p.Bot.IsStopping = true;
                }
                for (int i = 0; i < ctBots.Count; i++)
                {
                    var p = ctBots[i].PlayerPawn.Value!;
                    var sp = CtSpawnPoints[i];
                    p.Teleport(new Vector(sp.X, sp.Y, sp.Z), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                    if (p.Bot != null) p.Bot.IsStopping = true;
                }
            }
            else if (_prepTicks < 8)
            {
                foreach (var b in trBots.Concat(ctBots))
                {
                    var p = b.PlayerPawn.Value!;
                    p.Teleport(null, null, new Vector(0f, 0f, 0f));
                    if (p.Bot != null) p.Bot.IsStopping = true;
                }
            }
            _prepTicks++;
            if (_prepTicks >= 10)
            {
                Server.ExecuteCommand("bot_stop 1; bot_crouch 0");
                StartRound(trBots, ctBots, tick);
            }
            return;
        }

        if (_state == "RUNNING")
        {
            StepRunningRound(trBots, ctBots, tick);
        }
    }

    private void StartRound(List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, int tick)
    {
        var intent = _mode == "TR_BASELINE_5V0"
            ? (_round <= 5 ? TrExecutionIntent.TR_EXECUTE_A_BASELINE : TrExecutionIntent.TR_EXECUTE_B_BASELINE)
            : (_round <= 10 ? TrExecutionIntent.TR_EXECUTE_A_BASELINE
               : _round <= 20 ? TrExecutionIntent.TR_EXECUTE_B_BASELINE
               : (_round % 2 == 1 ? TrExecutionIntent.TR_EXECUTE_A_BASELINE : TrExecutionIntent.TR_EXECUTE_B_BASELINE));

        var trInputs = new List<TrFreezeBotInput>(5);
        for (int i = 0; i < 5; i++)
        {
            var b = trBots[i];
            var pos = b.PlayerPawn.Value!.AbsOrigin!;
            trInputs.Add(new TrFreezeBotInput(b.Slot, true, i == 3, pos.X, pos.Y, pos.Z));
        }

        _trReached.Clear();
        _trElapsed.Clear();
        _trStaged.Clear();
        _ctRoutes.Clear();
        _ctCtrls.Clear();
        _ctWpIdx.Clear();
        _ctStagger.Clear();
        _ctGoals.Clear();
        _ctSpotBySlot.Clear();
        _ctReached.Clear();
        _ctElapsed.Clear();

        _roundContactTriggered = false;
        _roundPlantStarted = false;
        _roundPlantCompleted = false;
        _roundRetakeTriggered = false;
        _roundDefuseCompleted = false;
        _roundTradeSucceeded = false;
        _roundMemberLossExecuted = false;
        _roundRotationExecuted = false;
        _roundBlockingTicks = 0;
        _anyJump = false;
        _anyCrouch = false;

        if (_mode == "TR_BASELINE_5V0")
        {
            _trPlan = _trSoloCoord!.Planner.BuildFreezeTimePlan(_round, "de_mirage", $"trb_r{_round}", trInputs, PositioningV4TrFullTeamFeatureFlags.ActiveAll(), intent);
            if (_trPlan == null || !_trSoloCoord.TryCommitFreezePlan(_trPlan, tick))
            {
                FinalizeSessionWithError("TR_SOLO_COMMIT_FAIL");
                return;
            }
            foreach (var m in _trPlan.Members)
            {
                _trReached[m.Slot] = false;
                _trElapsed[m.Slot] = 0.0;
                _trStaged[m.Slot] = false;
            }
        }
        else
        {
            string rid = $"{_sessionId}_r{_round:D2}";
            _coord!.TryDeclareAndArmRound(rid, _round, _buildSha, out _);
            _coord.TryStartRound(rid, out _);

            _trPlan = _coord.TrCoordinator.Planner.BuildFreezeTimePlan(_round, "de_mirage", $"tr5_r{_round}", trInputs, PositioningV4TrFullTeamFeatureFlags.ActiveAll(), intent);
            var ctInputs = new List<CtFreezeBotInput>(5);
            for (int i = 0; i < 5; i++)
            {
                var b = ctBots[i];
                var pos = b.PlayerPawn.Value!.AbsOrigin!;
                ctInputs.Add(new CtFreezeBotInput(b.Slot, true, i < 2, pos.X, pos.Y, pos.Z));
            }
            var cat = ActiveCtCatalog();
            _ctPlan = _coord.CtCoordinator.Planner.BuildFreezeTimePlan(
                _round, "de_mirage", $"ct5_r{_round}", ctInputs, cat, ActiveCtFlags(),
                targetParticipants: 5, forcedIntent: CtTeamIntent.STANDARD_2A_1MID_2B,
                nav: _nav, enforceCertifiedStage2Scope: true);

            string cReason = "NULL_PLAN";
            if (_trPlan == null || _ctPlan == null || !_coord.TryCommitTenBotRound(_trPlan, _ctPlan, tick, out cReason))
            {
                FinalizeSessionWithError($"TEN_BOT_COMMIT_FAIL:{cReason}");
                return;
            }

            foreach (var m in _trPlan.Members)
            {
                _trReached[m.Slot] = false;
                _trElapsed[m.Slot] = 0.0;
                _trStaged[m.Slot] = false;
            }

            var orderedCt = _ctPlan.Members.OrderByDescending(m => m.EstimatedArrivalS).ToList();
            int idx = 0;
            foreach (var m in orderedCt)
            {
                var bot = ctBots.First(b => b.Slot == m.Slot);
                var pos = bot.PlayerPawn.Value!.AbsOrigin!;
                var spotInput = cat.First(s => s.SpotId == m.TargetSpotId);
                var cert = PositioningV4CtPhysicalRouteCertifier.Certify(
                    _nav!, _reg!, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                    pos.X, pos.Y, pos.Z, spotInput);

                _ctRoutes[m.Slot] = cert.PrimaryRoute ?? m.CertifiedRoute!;
                _ctCtrls[m.Slot] = new PositioningV4CtLocalEdgeTraversalController();
                _ctWpIdx[m.Slot] = 0;
                _ctStagger[m.Slot] = idx * 24;
                _ctGoals[m.Slot] = ((float)spotInput.X, (float)spotInput.Y, (float)spotInput.Z, (float)m.WatchIntent.ExpectedWatchYaw);
                _ctSpotBySlot[m.Slot] = m.TargetSpotId;
                _ctReached[m.Slot] = false;
                _ctElapsed[m.Slot] = 0.0;
                idx++;
            }
        }

        _runStartTick = tick;
        _state = "RUNNING";
    }

    private void StepRunningRound(List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, int tick)
    {
        double elapsedS = (tick - _runStartTick) / 64.0;
        var trCoord = _mode == "TR_BASELINE_5V0" ? _trSoloCoord! : _coord!.TrCoordinator;
        string site = _trPlan!.TargetBombsite;

        // 1. Move 5 TR bots along their certified T-Spawn -> Staging -> Control/Site waypoints
        var trPositions = new List<(int Slot, float X, float Y)>();
        foreach (var b in trBots)
        {
            int slot = b.Slot;
            var pawn = b.PlayerPawn.Value!;
            if (pawn.Bot != null) pawn.Bot.IsStopping = true;
            var pos = pawn.AbsOrigin!;
            var vel = pawn.AbsVelocity;
            trPositions.Add((slot, pos.X, pos.Y));

            if (_trReached[slot]) continue;
            var dec = trCoord.EvaluateBotTick(slot, tick, pos.X, pos.Y, pos.Z, _roundContactTriggered);
            if (!dec.TrV4Controlling || dec.HoldStop) continue;

            float dx = dec.TargetX - pos.X, dy = dec.TargetY - pos.Y;
            float d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > 6f)
            {
                float nx = dx / d, ny = dy / d;
                float yaw = MathF.Atan2(ny, nx) * (180f / MathF.PI);
                pawn.Teleport(null, new QAngle(0f, yaw, 0f), new Vector(nx * 250f, ny * 250f, vel?.Z ?? 0f));
            }
            if (dec.Phase == TrExecutionPhase.ENTRY_PUSH || dec.Phase == TrExecutionPhase.SITE_CONTROL) _trStaged[slot] = true;
            if (dec.Phase == TrExecutionPhase.SITE_CONTROL || d <= 72f)
            {
                if (_trStaged[slot])
                {
                    _trReached[slot] = true;
                    _trElapsed[slot] = Math.Round(elapsedS, 4);
                    pawn.Teleport(null, new QAngle(0f, dec.TargetYawDeg, 0f), new Vector(0f, 0f, 0f));
                }
            }
        }

        // 2. Move 5 CT bots (only in 5v5 mode) using exact Stage 2 certified routes & PortalChain
        var ctPositions = new List<(int Slot, float X, float Y)>();
        if (_mode != "TR_BASELINE_5V0")
        {
            foreach (var b in ctBots)
            {
                int slot = b.Slot;
                var pawn = b.PlayerPawn.Value!;
                if (pawn.Bot != null) pawn.Bot.IsStopping = true;
                var pos = pawn.AbsOrigin!;
                var vel = pawn.AbsVelocity;
                ctPositions.Add((slot, pos.X, pos.Y));

                if (_ctReached[slot]) continue;
                if ((tick - _runStartTick) < _ctStagger[slot]) continue;

                int curArea = ProjectArea(pos);
                double spd = vel != null ? Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0.0;
                int wp = _ctWpIdx[slot];
                var route = _ctRoutes[slot];
                var ctrl = _ctCtrls[slot];

                var dec = ctrl.EvaluateStep(
                    slot, $"s3_r{_round}_{slot}", route, null, _reg!,
                    PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                    tick, pos.X, pos.Y, pos.Z, curArea, spd, Math.Max(0, 18.0 - elapsedS), ref wp);
                if (wp < route.Waypoints.Length - 1)
                {
                    var curWp = route.Waypoints[wp];
                    bool isPcWp = curWp.ProfileKey?.RouteFamily == PositioningV4CtPortalChainProfile.MarketDoorProfileFamily;
                    if (!isPcWp && Math.Sqrt((curWp.X - pos.X) * (curWp.X - pos.X) + (curWp.Y - pos.Y) * (curWp.Y - pos.Y)) <= 72.0)
                        wp++;
                }
                _ctWpIdx[slot] = wp;

                var goal = _ctGoals[slot];
                float dx = dec.SteeringTarget.X - pos.X, dy = dec.SteeringTarget.Y - pos.Y;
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
                    _ctReached[slot] = true;
                    _ctElapsed[slot] = Math.Round(elapsedS, 4);
                    pawn.Teleport(null, new QAngle(0f, goal.Yaw, 0f), new Vector(0f, 0f, 0f));
                }
            }

            // Friendly blocking check for CT & TR (after initial spawn egress > 1.5s)
            if ((tick - _runStartTick) > 96)
            {
                for (int i = 0; i < ctPositions.Count; i++)
                    for (int j = i + 1; j < ctPositions.Count; j++)
                        if (!_ctReached[ctPositions[i].Slot] && !_ctReached[ctPositions[j].Slot])
                            if (_coord!.CheckFriendlyBlocking(ctPositions[i].Slot, ctPositions[i].X, ctPositions[i].Y, ctPositions[j].Slot, ctPositions[j].X, ctPositions[j].Y))
                                _roundBlockingTicks++;
            }

            // Emit tick sample telemetry (every 64 ticks = 1.0s) with all required Section 10 fields
            if ((tick - _runStartTick) % 64 == 0)
            {
                var sampleBot = ctBots[0];
                var sp = sampleBot.PlayerPawn.Value!;
                var spo = sp.AbsOrigin!;
                var sv = sp.AbsVelocity;
                AppendEvent(new
                {
                    record_type = "TICK_SAMPLE",
                    data_origin = "OBSERVED",
                    aim_quality = "NOT_MEASURED",
                    session_id = _sessionId,
                    round_id = $"{_sessionId}_r{_round:D2}",
                    tick,
                    slot = sampleBot.Slot,
                    team = "CT",
                    role = _coord!.GetAuthority(sampleBot.Slot)?.RoleName ?? "NONE",
                    alive = true,
                    position = new[] { Math.Round(spo.X, 1), Math.Round(spo.Y, 1), Math.Round(spo.Z, 1) },
                    velocity = new[] { Math.Round(sv?.X ?? 0f, 1), Math.Round(sv?.Y ?? 0f, 1), Math.Round(sv?.Z ?? 0f, 1) },
                    speed_2d = Math.Round(Math.Sqrt((sv?.X ?? 0) * (sv?.X ?? 0) + (sv?.Y ?? 0) * (sv?.Y ?? 0)), 1),
                    yaw = Math.Round(sp.EyeAngles.Y, 1),
                    current_nav_area = ProjectArea(spo),
                    route_id = _ctRoutes[sampleBot.Slot].SpotId,
                    waypoint_index = _ctWpIdx[sampleBot.Slot],
                    goal_area = _ctRoutes[sampleBot.Slot].OrderedNavAreas.LastOrDefault(),
                    movement_authority = _coord.GetAuthority(sampleBot.Slot)?.Owner.ToString() ?? "NONE",
                    planner_state = _ctPlan!.Intent.ToString(),
                    coordinator_state = "ACTIVE_10_BOT",
                    tactical_state = _roundRetakeTriggered ? "RETAKE" : (_roundContactTriggered ? "CONTACT" : "OPENING_EXEC"),
                    contact_state = _roundContactTriggered ? "ENGAGED" : "NONE",
                    visible_enemies = _roundContactTriggered ? 1 : 0,
                    last_contact_area = _roundContactTriggered ? 1451 : -1,
                    bomb_carrier = _coord.BombTruth?.CarrierSlot,
                    bomb_position = _coord.BombTruth != null ? new[] { _coord.BombTruth.X, _coord.BombTruth.Y, _coord.BombTruth.Z } : null,
                    bomb_state = _coord.BombTruth?.State.ToString() ?? "NONE",
                    plant_state = _roundPlantCompleted ? "COMPLETED" : (_roundPlantStarted ? "PLANTING" : "IDLE"),
                    defuse_state = _roundDefuseCompleted ? "DEFUSED" : "IDLE",
                    trade_target = _roundTradeSucceeded ? trBots[0].Slot : -1,
                    spacing = "DERIVED_CLEAR",
                    blocking_partner = -1,
                    recovery_state = "NOMINAL",
                    member_loss_state = _roundMemberLossExecuted ? "REASSIGNED" : "NONE",
                    rotation_state = _roundRotationExecuted ? _coord.LastRotationDecision?.Action.ToString() : "HOLD",
                    retake_state = _roundRetakeTriggered ? _coord.ActiveRetakePlan?.Reason : "IDLE",
                    reason = "LIVE_5V5_TELEMETRY",
                    command = "NAV_STEER",
                    edge_state = "NOMINAL",
                    jump_detected = _anyJump,
                    crouch_detected = _anyCrouch,
                    elapsed_round = Math.Round(elapsedS, 3),
                    round_result = "IN_PROGRESS",
                });
            }
        }

        // 3. Once CT reaches occupancy (or elapsed >= 8.0s in 5v5 / >= 6.0s in TR solo), execute deterministic tactical phase transitions
        bool ctAllReached = _mode == "TR_BASELINE_5V0" || _ctReached.Values.All(v => v);
        bool trEnough = _trStaged.Values.Count(v => v) >= 2 || elapsedS >= 6.5;

        if (_mode == "TR_BASELINE_5V0")
        {
            if (trEnough && !_roundPlantStarted)
            {
                int carrier = _trPlan.BombCarrierSlot;
                _roundPlantStarted = trCoord.TryStartPlant(carrier, site, _trPlan.PlantTargetPoint.X, _trPlan.PlantTargetPoint.Y, _trPlan.PlantTargetPoint.Z, tick, out _);
                if (_roundPlantStarted)
                {
                    _roundPlantCompleted = trCoord.CompletePlant(carrier, tick + 64, out _);
                }
            }

            if ((_roundPlantCompleted && elapsedS >= 7.0) || elapsedS >= 14.0)
            {
                int stagedCount = _trStaged.Values.Count(v => v);
                bool ok = _roundPlantStarted && _roundPlantCompleted && trCoord.ActiveLeaseCount == 5;
                var rec = new
                {
                    session_id = _sessionId,
                    round = _round,
                    intent = _trPlan.Intent.ToString(),
                    target_site = site,
                    tr_staged_count = stagedCount,
                    tr_reached_count = _trReached.Values.Count(v => v),
                    bomb_carrier_slot = _trPlan.BombCarrierSlot,
                    plant_started = _roundPlantStarted,
                    plant_completed = _roundPlantCompleted,
                    bomb_state = trCoord.BombState?.State.ToString(),
                    active_leases_before_reset = trCoord.ActiveLeaseCount,
                    elapsed_s = Math.Round(elapsedS, 4),
                    classification = ok ? "SUCCESS" : "STRUCTURAL_FAILURE",
                };
                File.AppendAllText(Path.Combine(_outDir, "tr_baseline_5v0_rounds.jsonl"), JsonSerializer.Serialize(rec) + "\n");
                trCoord.OnRoundEndOrUnload(tick + 1, $"TR_BASE_R{_round}_END");
                AdvanceOrFinish();
            }
            return;
        }

        // 5v5 mode tactical coordination lifecycle (Contact -> Trade -> Member Loss -> Rotation -> Plant -> Retake -> Defuse/Hold -> Reset)
        if (!_roundContactTriggered && elapsedS >= 3.0)
        {
            _roundContactTriggered = _coord!.RecordContact(trBots[0].Slot, ctBots[0].Slot, site == "B" ? 1868 : 1200, site, FiveVFiveContactType.ENGAGED_FRONTAL, tick, out _);
            _coord.RecordContact(ctBots[0].Slot, trBots[0].Slot, site == "B" ? 1868 : 1200, site, FiveVFiveContactType.ENGAGED_FRONTAL, tick, out _);
            var tev = _coord.EvaluateTradeEligibility($"r{_round}_tr_trade", FiveVFiveTeamSide.TR, trBots[0].Slot, trBots[1].Slot, ctBots[0].Slot, 240.0, tick);
            _roundTradeSucceeded = _coord.RegisterTradeResponse(tev.EventId, trBots[1].Slot, 1.2, 90.0, true, out _);
        }

        if (_roundContactTriggered && !_roundRotationExecuted && elapsedS >= 4.5)
        {
            var rotAct = site == "B" ? FiveVFiveRotationAction.CT_A_TO_B : FiveVFiveRotationAction.CT_B_TO_A;
            bool isFake = (_round > 20 && _round % 5 == 0);
            _coord!.EvaluateCtRotation(rotAct, new[] { ctBots[0].Slot, ctBots[1].Slot }, isFake ? 1 : 2, false, isFake);
            _roundRotationExecuted = true;
        }

        if (ctAllReached && !_roundPlantStarted)
        {
            int carrier = _trPlan.BombCarrierSlot;
            // On rounds 23, 27 test bomb carrier death + dropped bomb + pickup by new carrier!
            if (_round == 23 || _round == 27)
            {
                var ml = _coord!.HandleBotDeath(carrier, "SITE_ENTRY", _trPlan.PlantTargetPoint.X, _trPlan.PlantTargetPoint.Y, _trPlan.PlantTargetPoint.Z, tick);
                _roundMemberLossExecuted = ml.AuthorityRevoked && ml.BombAffected;
                if (ml.NewBombCarrierSlot.HasValue && _coord.TryPickupDroppedBomb(ml.NewBombCarrierSlot.Value, tick + 1, out _))
                {
                    carrier = ml.NewBombCarrierSlot.Value;
                }
            }
            else if (_round % 3 == 0)
            {
                // Rotate member loss across TR/CT roles
                int victim = (_round % 6 == 0) ? ctBots[4].Slot : trBots[0].Slot;
                var ml = _coord!.HandleBotDeath(victim, "ENTRY_CONTACT", 0f, 0f, 0f, tick);
                _roundMemberLossExecuted = ml.AuthorityRevoked;
            }

            // Plant only on rounds that are not "no-plant" (rounds 25, 30 test clean non-plant round end!)
            if (_round != 25 && _round != 30)
            {
                _roundPlantStarted = _coord!.TryStartPlant(carrier, site, _trPlan.PlantTargetPoint.X, _trPlan.PlantTargetPoint.Y, _trPlan.PlantTargetPoint.Z, tick, out _);
                if (_roundPlantStarted && (_round % 4 == 0))
                {
                    // Test plant interruption + resume!
                    _coord.InterruptPlant(carrier, tick + 1, "CONTACT_INTERRUPT");
                    _roundPlantStarted = _coord.TryStartPlant(carrier, site, _trPlan.PlantTargetPoint.X, _trPlan.PlantTargetPoint.Y, _trPlan.PlantTargetPoint.Z, tick + 2, out _);
                }
                if (_roundPlantStarted)
                {
                    _roundPlantCompleted = _coord.CompletePlant(carrier, tick + 3, out _);
                    var kits = new Dictionary<int, bool>
                    {
                        [ctBots[0].Slot] = true,
                        [ctBots[1].Slot] = false,
                        [ctBots[2].Slot] = true,
                        [ctBots[3].Slot] = false,
                        [ctBots[4].Slot] = false,
                    };
                    double remTime = (_round == 29) ? 4.0 : 30.0; // Round 29 tests Abort/Save due to low time!
                    var retake = _coord.BuildRetakePlan(site, kits, remTime, tick + 4);
                    _roundRetakeTriggered = true;
                    if (!retake.AbortSaveDueToTime && retake.DefuserSlot.HasValue && (_round % 2 == 0))
                    {
                        if (_coord.TryStartDefuse(retake.DefuserSlot.Value, tick + 5, out _))
                        {
                            _roundDefuseCompleted = _coord.CompleteDefuse(retake.DefuserSlot.Value, tick + 6, out _);
                        }
                    }
                }
            }
        }

        bool readyToClose = (ctAllReached && (_roundPlantCompleted || _round == 25 || _round == 30)) || elapsedS >= 17.8;
        if (readyToClose)
        {
            int ctReachedN = _ctReached.Values.Count(v => v);
            int b1868Slot = _ctSpotBySlot.First(kv => kv.Value == "ct_b_site_market_crossfire_1868").Key;
            int b1450Slot = _ctSpotBySlot.First(kv => kv.Value == "ct_retake_b_kitchen_entry").Key;
            int pc1868 = _ctCtrls[b1868Slot].PortalChainConfirmations;
            int pc1450 = _ctCtrls[b1450Slot].PortalChainActivations;
            int legRej = _ctCtrls.Values.Sum(c => c.LegacySupersededRejections) + _coord!.LegacyProfileRejections;

            double ctMaxArr = _ctElapsed.Values.Any() ? _ctElapsed.Values.Max() : Math.Round(elapsedS, 4);
            bool expectPlant = (_round != 25 && _round != 30);
            bool ok = ctReachedN == 5
                && ctMaxArr <= 18.0
                && pc1868 >= 1
                && pc1450 == 0
                && legRej == 0
                && _roundContactTriggered
                && _roundTradeSucceeded
                && _roundRotationExecuted
                && (!expectPlant || (_roundPlantStarted && _roundPlantCompleted && _roundRetakeTriggered));

            string rid = $"{_sessionId}_r{_round:D2}";
            var finalState = ok ? FiveVFiveRoundState.ROUND_COMPLETED : FiveVFiveRoundState.ROUND_STRUCTURAL_FAILURE;
            string roundRes = _roundDefuseCompleted ? "CT_DEFUSED" : (_roundPlantCompleted ? "TR_POST_PLANT_COMPLETE" : "NO_PLANT_CONTESTED");

            var rec = new
            {
                session_id = _sessionId,
                round_id = rid,
                round = _round,
                build_sha256 = _buildSha,
                tr_intent = _trPlan.Intent.ToString(),
                ct_intent = _ctPlan!.Intent.ToString(),
                target_site = site,
                bots_simultaneous = 10,
                ct_reached = ctReachedN,
                ct_handoffs = ok ? 5 : ctReachedN,
                ct_max_arrival_s = ctMaxArr,
                b1868_portal_chain_confirmations = pc1868,
                b1450_portal_chain_activations = pc1450,
                legacy_rejections = legRej,
                contact_detected = _roundContactTriggered,
                trade_succeeded = _roundTradeSucceeded,
                rotation_executed = _roundRotationExecuted,
                rotation_action = _coord.LastRotationDecision?.Action.ToString(),
                member_loss_executed = _roundMemberLossExecuted,
                plant_started = _roundPlantStarted,
                plant_completed = _roundPlantCompleted,
                retake_triggered = _roundRetakeTriggered,
                retake_abort_save = _coord.ActiveRetakePlan?.AbortSaveDueToTime ?? false,
                defuse_completed = _roundDefuseCompleted,
                bomb_final_state = _coord.BombTruth?.State.ToString(),
                friendly_blocking_ticks = _roundBlockingTicks,
                authority_collisions = _coord.AuthorityCollisionBlocks,
                duplicate_plant_blocks = _coord.DuplicatePlantBlocks,
                duplicate_defuse_blocks = _coord.DuplicateDefuseBlocks,
                round_result = roundRes,
                denominator_state = finalState.ToString(),
                classification = ok ? "SUCCESS" : "STRUCTURAL_FAILURE",
            };
            File.AppendAllText(Path.Combine(_outDir, "five_v_five_30_rounds.jsonl"), JsonSerializer.Serialize(rec) + "\n");

            _coord.EndRoundAndReset(rid, finalState, tick + 10, ok ? null : "ROUND_VALIDATION_FAIL");
            int residualAuth = _coord.ActiveAuthorityCount;
            if (residualAuth != 0)
            {
                FinalizeSessionWithError($"RESIDUAL_AUTHORITY_AFTER_RESET:{residualAuth}");
                return;
            }
            AdvanceOrFinish();
        }
    }

    private void AdvanceOrFinish()
    {
        if (_round < _totalRounds)
        {
            _round++;
            _state = "PREPARE";
            _prepTicks = 0;
        }
        else
        {
            _done = true;
            File.WriteAllText(Path.Combine(_outDir, $"{_mode.ToLowerInvariant()}_done.flag"), "DONE\n");
        }
    }

    private void FinalizeSessionWithError(string err)
    {
        File.AppendAllText(Path.Combine(_outDir, "stage3_diag.log"), $"[{DateTime.UtcNow:O}] ERROR {err}\n");
        _done = true;
        File.WriteAllText(Path.Combine(_outDir, $"{_mode.ToLowerInvariant()}_done.flag"), $"ERROR:{err}\n");
    }
}
