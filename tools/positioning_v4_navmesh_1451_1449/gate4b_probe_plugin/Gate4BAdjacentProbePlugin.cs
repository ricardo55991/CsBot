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

namespace Gate4BAdjacentProbePlugin;

public sealed record Gate4BTrial(
    string TransitionId,
    bool IsCritical,
    int Repetition,
    float StartX, float StartY, float StartZ,
    float TargetX, float TargetY, float TargetZ,
    float NominalSpeed,
    int[] RouteAreas,
    int GoalArea,
    bool UsePortalChain,
    int ProfileSrc, int ProfileDst,
    float ArrivalRadiusU);

public sealed class Gate4BAdjacentProbePlugin : BasePlugin
{
    public override string ModuleName => "Gate4BAdjacentProbePlugin";
    public override string ModuleVersion => "1.0.0-gate4b-temp";

    private const uint FL_ONGROUND = 1u;

    private bool _active;
    private string _outDir = string.Empty;
    private NavMeshGraph? _nav;
    private PositioningV4CtEdgeProfileRegistry? _reg;
    private PositioningV4CtPortalChainProfile? _chain;
    private readonly List<Gate4BTrial> _trials = new();
    private int _idx = 0;
    private string _state = "WAIT_BOT";
    private int _prepTicks = 0;
    private int _runStartTick = 0;
    private int _wpIdx = 0;
    private double _startZ = -168.0;
    private bool _done = false;
    private int _diagTicks = 0;
    private PositioningV4CtLocalEdgeTraversalController _ctrl = new();
    private CtCertifiedPhaseRoute? _activeRoute;
    private readonly List<int> _obsAreas = new();

    public override void Load(bool hotReload)
    {
        string? flag = Environment.GetEnvironmentVariable("CSBOT_GATE4B_PROBE_ACTIVE");
        _active = string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase) || flag == "1";
        _outDir = Environment.GetEnvironmentVariable("CSBOT_GATE4B_PROBE_OUTDIR") ?? Path.Combine(ModuleDirectory, "gate4b_out");
        if (!_active) return;

        Directory.CreateDirectory(_outDir);
        string navPath = Path.Combine(ModuleDirectory, "MapProfiles", "de_mirage_nav_graph.json");
        _nav = File.Exists(navPath) ? NavMeshGraph.LoadFromFile(navPath) : NavMeshGraph.Default;
        _reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        _chain = PositioningV4CtPortalChainProfile.CreateMarketDoorMirageR1();
        BuildMatrix();
        RegisterListener<Listeners.OnTick>(OnTick);
    }

    private void BuildMatrix()
    {
        void Add(string id, bool crit, int count, float sx, float sy, float sz, float tx, float ty, float tz, int[] areas, int goal, bool usePc, int pSrc, int pDst, float rad = 46f)
        {
            for (int r = 1; r <= count; r++)
            {
                float latJitter = ((r % 3) - 1) * 2.5f;
                float spd = (r % 4 == 0) ? 165f : 225f;
                _trials.Add(new(id, crit, r, sx + latJitter, sy, sz, tx, ty, tz, spd, areas, goal, usePc, pSrc, pDst, rad));
            }
        }

        // 5 Critical transitions x 20 = 100 runs
        Add("01_1557_to_1556_ramp", true, 20, -1664f, -855f, -165f, -1649f, -809f, -167f, new[] { 1557, 1556 }, 1556, false, 1557, 1556, 48f);
        Add("02_1535_to_1451_approach", true, 20, -1614f, -810f, -167f, -1614f, -715f, -167f, new[] { 1535, 1451 }, 1451, false, 1535, 1451, 48f);
        Add("03_1451_to_1446_portal_chain", true, 20, -1614f, -735f, -167f, -1652f, -650f, -167f, new[] { 1535, 1451, 1449, 1448, 1445, 1446, 1531 }, 1446, true, 1451, 1446, 48f);
        Add("04_1451_to_1450_kitchen_direct", true, 20, -1614f, -745f, -167f, -1586f, -735f, -167f, new[] { 1451, 1450 }, 1450, false, 0, 0, 48f);
        Add("05_ct_retake_b_kitchen_entry_1450", true, 20, -1614f, -810f, -167f, -1586f, -735f, -167f, new[] { 1535, 1451, 1450 }, 1450, false, 1535, 1451, 48f);

        // 5 Adjacent transitions x 15 = 75 runs
        Add("06_1446_to_1531_continuity", false, 15, -1652f, -650f, -167f, -1720f, -640f, -167f, new[] { 1446, 1531 }, 1531, false, 0, 0, 52f);
        Add("07_1449_to_1451_reverse", false, 15, -1640f, -655f, -167f, -1614f, -755f, -167f, new[] { 1449, 1451 }, 1451, false, 1449, 1451, 50f);
        Add("08_1556_to_1557_market_to_ct", false, 15, -1649f, -809f, -167f, -1664f, -855f, -165f, new[] { 1556, 1557 }, 1557, false, 0, 0, 50f);
        Add("09_1446_to_1627_market_window", false, 15, -1652f, -650f, -167f, -1776f, -622f, -167f, new[] { 1446, 1531, 1627 }, 1627, false, 0, 0, 56f);
        Add("10_1557_to_1450_full_kitchen", false, 15, -1664f, -855f, -165f, -1586f, -735f, -167f, new[] { 1557, 1556, 1535, 1451, 1450 }, 1450, false, 1557, 1556, 50f);
    }

    private CtCertifiedPhaseRoute BuildRouteForTrial(Gate4BTrial tr)
    {
        if (tr.UsePortalChain && _chain != null)
        {
            return new("g4b_pc", "B", $"h_{tr.TransitionId}_{tr.Repetition}", tr.RouteAreas, new[] { "1451->1446" },
                new[]
                {
                    new CtRouteWaypoint(_chain.ExitTarget.X, _chain.ExitTarget.Y, _chain.ExitTarget.Z, 1446, true, false, 1451, _chain.ProfileKey, true),
                    new CtRouteWaypoint(-1720f, -640f, -164f, 1531, false, true, 1446, null, false),
                }, 1, 220, 2.5, 18.0);
        }

        var wps = new List<CtRouteWaypoint>();
        if (tr.ProfileSrc > 0 && tr.ProfileDst > 0 && _reg != null &&
            _reg.TryGetProfile(PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, tr.ProfileSrc, tr.ProfileDst, out var prof, out _) && prof != null)
        {
            wps.Add(new CtRouteWaypoint(prof.CrossingTarget.X, prof.CrossingTarget.Y, prof.CrossingTarget.Z, tr.ProfileDst, true, false, tr.ProfileSrc, prof.Key, true));
        }
        wps.Add(new CtRouteWaypoint(tr.TargetX, tr.TargetY, tr.TargetZ, tr.GoalArea, false, true, tr.RouteAreas[0], null, false));
        return new($"g4b_{tr.TransitionId}", "B", $"h_{tr.TransitionId}_{tr.Repetition}", tr.RouteAreas, new[] { tr.TransitionId }, wps.ToArray(), wps.Count > 1 ? 1 : 0, 180, 2.0, 18.0);
    }

    private void OnTick()
    {
        if (!_active || _done || _reg == null) return;
        if (Server.TickCount < 320) return;

        var ctBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 3 && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null).ToList();
        var trBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 2 && p.PawnIsAlive).ToList();

        if (_state == "WAIT_BOT" && (ctBots.Count != 1 || trBots.Count > 0))
        {
            if (++_diagTicks % 64 == 0)
            {
                Server.ExecuteCommand("bot_quota_mode normal; bot_quota 1; bot_join_team ct; mp_autoteambalance 0; mp_limitteams 0; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                foreach (var tr in trBots) { var uid = tr.UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
                for (int i = 1; i < ctBots.Count; i++) { var uid = ctBots[i].UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
                if (ctBots.Count == 0 && !Utilities.GetPlayers().Any(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 3))
                    Server.ExecuteCommand("bot_add_ct");
            }
            return;
        }
        if (ctBots.Count == 0)
        {
            if (++_diagTicks % 64 == 0)
            {
                bool anyCt = Utilities.GetPlayers().Any(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 3);
                File.AppendAllText(Path.Combine(_outDir, "gate4b_diag.log"), $"[{DateTime.UtcNow:O}] ct=0 state={_state} anyCt={anyCt} tick={Server.TickCount}\n");
                if (!anyCt) Server.ExecuteCommand("bot_quota 1; bot_add_ct");
            }
            return;
        }
        if (_state == "PREPARE" && (ctBots.Count > 1 || trBots.Count > 0))
        {
            foreach (var tr in trBots) { var uid = tr.UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
            for (int i = 1; i < ctBots.Count; i++) { var uid = ctBots[i].UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
            Server.ExecuteCommand("bot_quota 1");
            _prepTicks = 0;
            return;
        }

        var ctBot = ctBots[0];
        var pawn = ctBot.PlayerPawn.Value!;
        var pos = pawn.AbsOrigin!;
        var vel = pawn.AbsVelocity;
        int tick = Server.TickCount;

        if (_idx >= _trials.Count)
        {
            _done = true;
            File.WriteAllText(Path.Combine(_outDir, "gate4b_probe_done.flag"), "DONE\n");
            return;
        }

        var trial = _trials[_idx];

        if (_state == "WAIT_BOT")
        {
            ctBot.ExecuteClientCommand("slot1");
            Server.ExecuteCommand("css_plugins unload CsBotManager; mp_warmuptime 600; mp_roundtime 60; mp_freezetime 0; mp_ignore_round_win_conditions 1; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
            _state = "PREPARE";
            _prepTicks = 0;
            return;
        }

        if (_state == "PREPARE")
        {
            var mvPrep = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
            if (mvPrep != null) { mvPrep.Ducked = false; mvPrep.Ducking = false; mvPrep.DuckAmount = 0f; }
            if (_prepTicks == 0)
            {
                Server.ExecuteCommand("bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                float yaw = MathF.Atan2(trial.TargetY - trial.StartY, trial.TargetX - trial.StartX) * (180f / MathF.PI);
                pawn.Teleport(new Vector(trial.StartX, trial.StartY, trial.StartZ), new QAngle(0f, yaw, 0f), new Vector(0f, 0f, 0f));
                if (pawn.Bot != null) pawn.Bot.IsStopping = true;
            }
            else if (_prepTicks < 8)
            {
                pawn.Teleport(null, null, new Vector(0f, 0f, 0f));
                if (pawn.Bot != null) pawn.Bot.IsStopping = true;
            }
            _prepTicks++;
            if (_prepTicks >= 10)
            {
                double sd = Math.Sqrt((pos.X - trial.StartX) * (pos.X - trial.StartX) + (pos.Y - trial.StartY) * (pos.Y - trial.StartY));
                bool duckedPre = mvPrep != null && (mvPrep.Ducked || mvPrep.DuckAmount > 0.10f);
                bool onGroundPre = (pawn.Flags & FL_ONGROUND) != 0 && Math.Abs(vel?.Z ?? 0f) < 5.0f;
                if (sd > 50.0 || duckedPre || !onGroundPre) { _prepTicks = 0; return; }
                // Manter bot_stop 1 ativo para que a IA nativa do CS2 nao agache/pule durante o run
                Server.ExecuteCommand("bot_stop 1; bot_crouch 0");
                _ctrl = new PositioningV4CtLocalEdgeTraversalController();
                _activeRoute = BuildRouteForTrial(trial);
                _wpIdx = 0;
                _runStartTick = tick;
                _startZ = pos.Z;
                _obsAreas.Clear();
                _state = "RUNNING";
            }
            return;
        }

        if (_state == "RUNNING" && _activeRoute != null)
        {
            if (pawn.Bot != null) pawn.Bot.IsStopping = true;
            int curArea = -1;
            var nav = _nav ?? NavMeshGraph.Default;
            if (nav != null)
            {
                var proj = nav.ProjectPoint(pos.X, pos.Y, pos.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (proj.IsValid) curArea = proj.AreaId;
            }
            if (curArea > 0 && (_obsAreas.Count == 0 || _obsAreas[^1] != curArea)) _obsAreas.Add(curArea);

            double speed2D = vel != null ? Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0.0;
            double elapsedS = (tick - _runStartTick) / 64.0;
            var dec = _ctrl.EvaluateStep(
                ctBot.Slot, $"g4b_{_idx}", _activeRoute, null, _reg,
                PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest,
                tick, pos.X, pos.Y, pos.Z, curArea, speed2D, Math.Max(0, 18.0 - elapsedS), ref _wpIdx);

            uint flags = pawn.Flags;
            bool jump = ((flags & FL_ONGROUND) == 0 && (vel?.Z ?? 0f) > 65f) || (pos.Z - _startZ > 18.0);
            var mv = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
            bool crouch = mv != null && (mv.Ducked || mv.DuckAmount > 0.15f);

            float dx = dec.SteeringTarget.X - pos.X;
            float dy = dec.SteeringTarget.Y - pos.Y;
            float dStep = MathF.Sqrt(dx * dx + dy * dy);
            if (dStep > 4f)
            {
                float nx = dx / dStep, ny = dy / dStep;
                float yaw = MathF.Atan2(ny, nx) * (180f / MathF.PI);
                pawn.Teleport(null, new QAngle(0f, yaw, 0f), new Vector(nx * trial.NominalSpeed, ny * trial.NominalSpeed, vel?.Z ?? 0f));
            }

            double distGoal = Math.Sqrt((trial.TargetX - pos.X) * (trial.TargetX - pos.X) + (trial.TargetY - pos.Y) * (trial.TargetY - pos.Y));
            bool reached = trial.UsePortalChain
                ? (_ctrl.PortalChainConfirmations >= 1 && curArea == 1446)
                : (distGoal <= trial.ArrivalRadiusU || (curArea == trial.GoalArea && distGoal <= 88.0));
            bool timedOut = (tick - _runStartTick) >= 260;
            bool failed = dec.EdgeFailed || jump || crouch || (!trial.UsePortalChain && _ctrl.PortalChainActivations > 0) || _ctrl.LegacySupersededRejections > 0;

            if (reached || timedOut || failed)
            {
                string cls = (reached && !failed) ? "SUCCESS" : "STRUCTURAL_FAILURE";
                string rsn = reached && !failed ? "OK" : (jump ? "JUMP" : crouch ? "CROUCH" : dec.EdgeFailed ? dec.Reason : timedOut ? "TIMEOUT" : "CONTRACT_VIOLATION");
                var rec = new
                {
                    transition_id = trial.TransitionId,
                    is_critical = trial.IsCritical,
                    repetition = trial.Repetition,
                    elapsed_s = Math.Round(elapsedS, 4),
                    observed_areas = _obsAreas.ToArray(),
                    portal_chain_activations = _ctrl.PortalChainActivations,
                    legacy_superseded_rejections = _ctrl.LegacySupersededRejections,
                    jump_detected = jump,
                    crouch_detected = crouch,
                    classification = cls,
                    reason = rsn,
                };
                File.AppendAllText(Path.Combine(_outDir, "adjacent_runs.jsonl"), JsonSerializer.Serialize(rec) + "\n");
                _idx++;
                _state = "PREPARE";
                _prepTicks = 0;
            }
        }
    }
}
