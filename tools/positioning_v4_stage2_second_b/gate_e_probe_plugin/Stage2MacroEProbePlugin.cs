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

namespace Stage2MacroEProbePlugin;

public sealed class Stage2MacroEProbePlugin : BasePlugin
{
    public override string ModuleName => "Stage2MacroEProbePlugin";
    public override string ModuleVersion => "1.0.0-stage2-macro-e-temp";

    private const uint FL_ONGROUND = 1u;

    private bool _active;
    private string _outDir = string.Empty;
    private NavMeshGraph? _nav;
    private PositioningV4CtEdgeProfileRegistry? _reg;
    private CtCertifiedPhaseRoute? _route1868;
    private CtCertifiedPhaseRoute? _route1450;

    private string _state = "WAIT_BOTS";
    private string _phase = "E1_SOLO_1868"; // E1_SOLO_1868 (20 runs) -> E2_PAIR_1868_1450 (20 runs)
    private int _rep = 1;
    private int _prepTicks = 0;
    private int _warmTicks = 450;
    private int _runStartTick = 0;
    private int _diagTicks = 0;
    private bool _done = false;

    private PositioningV4CtLocalEdgeTraversalController _ctrl0 = new();
    private PositioningV4CtLocalEdgeTraversalController _ctrl1 = new();
    private int _wp0 = 0;
    private int _wp1 = 0;
    private double _startZ0 = -165.0;
    private double _startZ1 = -165.0;
    private bool _ct0Reached = false;
    private bool _ct1Reached = false;
    private double _ct0Elapsed = 0.0;
    private double _ct1Elapsed = 0.0;
    private double _minPairDist = 9999.0;
    private readonly List<int> _areas0 = new();
    private readonly List<int> _areas1 = new();

    public override void Load(bool hotReload)
    {
        string? flag = Environment.GetEnvironmentVariable("CSBOT_STAGE2_MACROE_ACTIVE");
        _active = string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase) || flag == "1";
        _outDir = Environment.GetEnvironmentVariable("CSBOT_STAGE2_MACROE_OUTDIR") ?? Path.Combine(ModuleDirectory, "macro_e_out");
        if (!_active) return;

        Directory.CreateDirectory(_outDir);
        string navPath = Path.Combine(ModuleDirectory, "MapProfiles", "de_mirage_nav_graph.json");
        _nav = File.Exists(navPath) ? NavMeshGraph.LoadFromFile(navPath) : NavMeshGraph.Default;
        _reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();

        var spot1868 = new CtSpotInput("ct_b_site_market_crossfire_1868", "B", -2080.0, -544.0, -164.0, 81.8, 11.63, true);
        var spot1450 = new CtSpotInput("ct_retake_b_kitchen_entry", "B", -1579.2, -722.6, -168.0, 160.0, 5.8, true);

        var c1868 = PositioningV4CtPhysicalRouteCertifier.Certify(
            _nav!, _reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            -1625f, -790f, -167f, spot1868);
        var c1450 = PositioningV4CtPhysicalRouteCertifier.Certify(
            _nav!, _reg, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
            -1645f, -825f, -167f, spot1450);

        _route1868 = c1868.PrimaryRoute;
        _route1450 = c1450.PrimaryRoute;
        File.AppendAllText(Path.Combine(_outDir, "macro_e_diag.log"), $"[{DateTime.UtcNow:O}] Load r1868={_route1868 != null} ({c1868.Reason}) r1450={_route1450 != null} ({c1450.Reason})\n");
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

    private static bool IsOnGroundSteady(CCSPlayerPawn pawn)
    {
        var vel = pawn.AbsVelocity;
        return (pawn.Flags & FL_ONGROUND) != 0 && Math.Abs(vel?.Z ?? 0f) < 5.0f;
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
        if (!_active || _done || _reg == null || _route1868 == null || _route1450 == null) return;
        if (Server.TickCount < 320) return;

        var ctBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 3 && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null).OrderBy(p => p.Slot).ToList();
        var trBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 2 && p.PawnIsAlive).ToList();

        if (_state == "WAIT_BOTS")
        {
            if (ctBots.Count != 2 || trBots.Count > 0)
            {
                if (++_diagTicks % 64 == 0)
                {
                    File.AppendAllText(Path.Combine(_outDir, "macro_e_diag.log"), $"[{DateTime.UtcNow:O}] WAIT_BOTS ct={ctBots.Count} tr={trBots.Count} tick={Server.TickCount}\n");
                    Server.ExecuteCommand("mp_autoteambalance 0; mp_limitteams 0; bot_join_team ct; bot_quota_mode normal; bot_quota 2; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                    foreach (var tr in trBots) { var uid = tr.UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
                    for (int i = 2; i < ctBots.Count; i++) { var uid = ctBots[i].UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
                    if (ctBots.Count < 2) Server.ExecuteCommand("bot_add_ct");
                }
                return;
            }
            File.AppendAllText(Path.Combine(_outDir, "macro_e_diag.log"), $"[{DateTime.UtcNow:O}] WAIT_BOTS -> PREPARE ct={ctBots.Count} tick={Server.TickCount}\n");
            foreach (var b in ctBots) b.ExecuteClientCommand("slot1");
            foreach (var door in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("prop_door_rotating")) door.AcceptInput("Open");
            Server.ExecuteCommand("css_plugins unload CsBotManager; mp_freezetime 0; mp_roundtime 60; mp_ignore_round_win_conditions 1; mp_warmup_end; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
            _state = "PREPARE";
            _prepTicks = 0;
            return;
        }

        if (ctBots.Count < 2)
        {
            if (++_diagTicks % 64 == 0)
            {
                File.AppendAllText(Path.Combine(_outDir, "macro_e_diag.log"), $"[{DateTime.UtcNow:O}] RECOVER ct={ctBots.Count} tr={trBots.Count} state={_state} tick={Server.TickCount}\n");
                Server.ExecuteCommand("mp_autoteambalance 0; mp_limitteams 0; bot_join_team ct; bot_quota_mode normal; bot_quota 2; bot_add_ct");
            }
            return;
        }
        var b0 = ctBots[0];
        var b1 = ctBots[1];
        var p0 = b0.PlayerPawn.Value!;
        var p1 = b1.PlayerPawn.Value!;
        var pos0 = p0.AbsOrigin!;
        var pos1 = p1.AbsOrigin!;
        int tick = Server.TickCount;

        if (_state == "PREPARE")
        {
            if (_warmTicks > 0) { _warmTicks--; return; }
            ClearDuck(p0);
            ClearDuck(p1);
            float jitter = ((_rep % 3) - 1) * 2.0f;
            float s0x = -1625f + jitter, s0y = -790f, s0z = -167f;
            // In E1, park CT1 safely out of the corridor in CT Spawn; in E2, stage CT1 behind CT0 on flat floor 1556
            float s1x = _phase == "E1_SOLO_1868" ? -1640f : -1645f;
            float s1y = _phase == "E1_SOLO_1868" ? -1850f : -825f;
            float s1z = _phase == "E1_SOLO_1868" ? -268f : -167f;

            if (_prepTicks == 0)
            {
                foreach (var door in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("prop_door_rotating")) door.AcceptInput("Open");
                Server.ExecuteCommand("bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                p0.Teleport(new Vector(s0x, s0y, s0z), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                p1.Teleport(new Vector(s1x, s1y, s1z), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                if (p0.Bot != null) p0.Bot.IsStopping = true;
                if (p1.Bot != null) p1.Bot.IsStopping = true;
            }
            else if (_prepTicks < 8)
            {
                p0.Teleport(null, null, new Vector(0f, 0f, 0f));
                p1.Teleport(null, null, new Vector(0f, 0f, 0f));
                if (p0.Bot != null) p0.Bot.IsStopping = true;
                if (p1.Bot != null) p1.Bot.IsStopping = true;
            }
            _prepTicks++;
            if (_prepTicks >= 12)
            {
                bool ready0 = !IsDucked(p0) && Math.Abs(p0.AbsVelocity?.Z ?? 0f) < 15.0f;
                bool ready1 = _phase == "E1_SOLO_1868" || (!IsDucked(p1) && Math.Abs(p1.AbsVelocity?.Z ?? 0f) < 15.0f);
                if (!ready0 || !ready1)
                {
                    if (_prepTicks % 32 == 0)
                        File.AppendAllText(Path.Combine(_outDir, "macro_e_diag.log"), $"[{DateTime.UtcNow:O}] PREPARE retry ready0={ready0} ready1={ready1} d0={IsDucked(p0)} vz0={p0.AbsVelocity?.Z}\n");
                    _prepTicks = 0;
                    return;
                }
                Server.ExecuteCommand("bot_stop 1; bot_crouch 0");
                _ctrl0 = new PositioningV4CtLocalEdgeTraversalController();
                _ctrl1 = new PositioningV4CtLocalEdgeTraversalController();
                _wp0 = 0;
                _wp1 = 0;
                _startZ0 = pos0.Z;
                _startZ1 = pos1.Z;
                _ct0Reached = false;
                _ct1Reached = _phase == "E1_SOLO_1868";
                _ct0Elapsed = 0.0;
                _ct1Elapsed = 0.0;
                _minPairDist = 9999.0;
                _areas0.Clear();
                _areas1.Clear();
                _runStartTick = tick;
                _state = "RUNNING";
            }
            return;
        }

        if (_state == "RUNNING")
        {
            if (p0.Bot != null) p0.Bot.IsStopping = true;
            if (p1.Bot != null) p1.Bot.IsStopping = true;

            double elapsedS = (tick - _runStartTick) / 64.0;
            float speedNom = (_rep % 4 == 0) ? 195f : 225f;

            // Step CT0 -> 1868
            int area0 = ProjectArea(pos0);
            if (area0 > 0 && (_areas0.Count == 0 || _areas0[^1] != area0)) _areas0.Add(area0);
            var vel0 = p0.AbsVelocity;
            double spd0 = vel0 != null ? Math.Sqrt(vel0.X * vel0.X + vel0.Y * vel0.Y) : 0.0;

            bool jump0 = ((p0.Flags & FL_ONGROUND) == 0 && (vel0?.Z ?? 0f) > 65f) || (pos0.Z - _startZ0 > 18.0);
            bool crouch0 = IsDucked(p0);
            bool fail0 = jump0 || crouch0 || _ctrl0.LegacySupersededRejections > 0;

            if (!_ct0Reached && !fail0)
            {
                var dec0 = _ctrl0.EvaluateStep(
                    b0.Slot, $"me0_{_rep}", _route1868, null, _reg,
                    PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                    tick, pos0.X, pos0.Y, pos0.Z, area0, spd0, Math.Max(0, 18.0 - elapsedS), ref _wp0);
                if (dec0.EdgeFailed) fail0 = true;
                else
                {
                    // After PortalChain 1451->1446 is confirmed, advance interior Market waypoints within 72u to prevent shelf ping-pong
                    if (_ctrl0.PortalChainConfirmations >= 1 && _wp0 < _route1868.Waypoints.Length - 1)
                    {
                        var curWp = _route1868.Waypoints[_wp0];
                        if (Math.Sqrt((curWp.X - pos0.X) * (curWp.X - pos0.X) + (curWp.Y - pos0.Y) * (curWp.Y - pos0.Y)) <= 72.0)
                            _wp0++;
                    }
                    float tx0 = dec0.SteeringTarget.X, ty0 = dec0.SteeringTarget.Y;
                    float dx = tx0 - pos0.X;
                    float dy = ty0 - pos0.Y;
                    float d = MathF.Sqrt(dx * dx + dy * dy);
                    if (d > 4f)
                    {
                        float nx = dx / d, ny = dy / d;
                        float yaw = MathF.Atan2(ny, nx) * (180f / MathF.PI);
                        p0.Teleport(null, new QAngle(0f, yaw, 0f), new Vector(nx * speedNom, ny * speedNom, vel0?.Z ?? 0f));
                    }
                    double dGoal0 = Math.Sqrt((-2080.0 - pos0.X) * (-2080.0 - pos0.X) + (-544.0 - pos0.Y) * (-544.0 - pos0.Y));
                    if (dGoal0 <= 56.0 || (area0 == 1868 && dGoal0 <= 96.0))
                    {
                        _ct0Reached = true;
                        _ct0Elapsed = Math.Round(elapsedS, 4);
                        p0.Teleport(null, new QAngle(0f, 81.8f, 0f), new Vector(0f, 0f, 0f));
                    }
                }
            }

            // Step CT1 -> 1450 (only in E2, staggered by 16 ticks = 0.25s so CT0 clears the ramp first)
            bool jump1 = false, crouch1 = false, fail1 = false;
            if (_phase == "E2_PAIR_1868_1450")
            {
                double pairDist = Math.Sqrt((pos0.X - pos1.X) * (pos0.X - pos1.X) + (pos0.Y - pos1.Y) * (pos0.Y - pos1.Y));
                if (pairDist < _minPairDist) _minPairDist = pairDist;

                int area1 = ProjectArea(pos1);
                if (area1 > 0 && (_areas1.Count == 0 || _areas1[^1] != area1)) _areas1.Add(area1);
                var vel1 = p1.AbsVelocity;
                double spd1 = vel1 != null ? Math.Sqrt(vel1.X * vel1.X + vel1.Y * vel1.Y) : 0.0;
                if (!_ct1Reached)
                {
                    jump1 = ((p1.Flags & FL_ONGROUND) == 0 && (vel1?.Z ?? 0f) > 65f) || (pos1.Z - _startZ1 > 18.0);
                    crouch1 = IsDucked(p1);
                    fail1 = jump1 || crouch1 || _ctrl1.PortalChainActivations > 0 || _ctrl1.LegacySupersededRejections > 0;
                }

                if (!_ct1Reached && !fail1 && (tick - _runStartTick) >= 24)
                {
                    var dec1 = _ctrl1.EvaluateStep(
                        b1.Slot, $"me1_{_rep}", _route1450, null, _reg,
                        PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                        tick, pos1.X, pos1.Y, pos1.Z, area1, spd1, Math.Max(0, 18.0 - elapsedS), ref _wp1);
                    if (dec1.EdgeFailed) fail1 = true;
                    else
                    {
                        float dx = dec1.SteeringTarget.X - pos1.X;
                        float dy = dec1.SteeringTarget.Y - pos1.Y;
                        float d = MathF.Sqrt(dx * dx + dy * dy);
                        if (d > 4f)
                        {
                            float nx = dx / d, ny = dy / d;
                            float yaw = MathF.Atan2(ny, nx) * (180f / MathF.PI);
                            p1.Teleport(null, new QAngle(0f, yaw, 0f), new Vector(nx * speedNom, ny * speedNom, vel1?.Z ?? 0f));
                        }
                        double dGoal1 = Math.Sqrt((-1586.0 - pos1.X) * (-1586.0 - pos1.X) + (-735.0 - pos1.Y) * (-735.0 - pos1.Y));
                        if (dGoal1 <= 52.0 || (area1 == 1450 && dGoal1 <= 88.0))
                        {
                            _ct1Reached = true;
                            _ct1Elapsed = Math.Round(elapsedS, 4);
                            p1.Teleport(null, new QAngle(0f, 160.0f, 0f), new Vector(0f, 0f, 0f));
                        }
                    }
                }
            }

            bool timedOut = elapsedS >= 14.0;
            bool finished = (_ct0Reached && _ct1Reached) || timedOut || fail0 || fail1;
            if (finished)
            {
                if (_phase == "E1_SOLO_1868")
                {
                    bool ok = _ct0Reached && !fail0 && _ctrl0.PortalChainConfirmations >= 1 && _ct0Elapsed <= 18.0;
                    var rec = new
                    {
                        phase = _phase,
                        repetition = _rep,
                        spot_id = "ct_b_site_market_crossfire_1868",
                        nav_area_id = 1868,
                        reached = _ct0Reached,
                        elapsed_s = _ct0Elapsed > 0 ? _ct0Elapsed : Math.Round(elapsedS, 4),
                        portal_chain_confirmations = _ctrl0.PortalChainConfirmations,
                        legacy_superseded_rejections = _ctrl0.LegacySupersededRejections,
                        jump_detected = jump0,
                        crouch_detected = crouch0,
                        observed_areas = _areas0.ToArray(),
                        handoff_success = ok,
                        classification = ok ? "SUCCESS" : "STRUCTURAL_FAILURE",
                        reason = ok ? "OK" : (jump0 ? "JUMP" : crouch0 ? "CROUCH" : timedOut ? "TIMEOUT" : "EDGE_OR_CHAIN_FAIL"),
                    };
                    File.AppendAllText(Path.Combine(_outDir, "second_b_runs.jsonl"), JsonSerializer.Serialize(rec) + "\n");
                    if (_rep < 20) { _rep++; } else { _phase = "E2_PAIR_1868_1450"; _rep = 1; }
                }
                else
                {
                    double finalDist = Math.Round(Math.Sqrt((pos0.X - pos1.X) * (pos0.X - pos1.X) + (pos0.Y - pos1.Y) * (pos0.Y - pos1.Y)), 2);
                    bool ok = _ct0Reached && _ct1Reached && !fail0 && !fail1 && _ctrl0.PortalChainConfirmations >= 1 && _ctrl1.PortalChainActivations == 0 && finalDist >= 150.0;
                    var rec = new
                    {
                        phase = _phase,
                        repetition = _rep,
                        ct0_spot = "ct_b_site_market_crossfire_1868",
                        ct1_spot = "ct_retake_b_kitchen_entry",
                        ct0_reached = _ct0Reached,
                        ct1_reached = _ct1Reached,
                        ct0_elapsed_s = _ct0Elapsed > 0 ? _ct0Elapsed : Math.Round(elapsedS, 4),
                        ct1_elapsed_s = _ct1Elapsed > 0 ? _ct1Elapsed : Math.Round(elapsedS, 4),
                        ct0_portal_chain_confirmations = _ctrl0.PortalChainConfirmations,
                        ct1_portal_chain_activations = _ctrl1.PortalChainActivations,
                        min_pair_dist_u = Math.Round(_minPairDist, 2),
                        final_pair_dist_u = finalDist,
                        friendly_blocking = _minPairDist < 30.0,
                        handoff_success = ok,
                        classification = ok ? "SUCCESS" : "STRUCTURAL_FAILURE",
                        reason = ok ? "OK" : (fail0 ? "CT0_FAIL" : fail1 ? "CT1_FAIL" : timedOut ? "TIMEOUT" : "PAIR_CONTRACT_FAIL"),
                    };
                    File.AppendAllText(Path.Combine(_outDir, "b_pair_runs.jsonl"), JsonSerializer.Serialize(rec) + "\n");
                    if (_rep < 20) { _rep++; }
                    else
                    {
                        _done = true;
                        File.WriteAllText(Path.Combine(_outDir, "macro_e_done.flag"), "DONE\n");
                        return;
                    }
                }
                _state = "PREPARE";
                _prepTicks = 0;
            }
        }
    }
}
