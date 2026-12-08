using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace CtEdgePhysicalProbePlugin;

public sealed record ProbeTrial(
    string EdgeId,
    string Direction,
    string OffsetName,
    int Repetition,
    float StartX, float StartY, float StartZ,
    float TargetX, float TargetY, float TargetZ,
    float CrossRadiusU);

public sealed class CtEdgePhysicalProbePlugin : BasePlugin
{
    public override string ModuleName => "CtEdgePhysicalProbePlugin";
    public override string ModuleVersion => "1.0.0-r2-temp";

    private bool _active;
    private string _outDir = string.Empty;
    private readonly List<ProbeTrial> _trials = new();
    private int _trialIdx = 0;
    private string _state = "WAIT_BOT";
    private int _stateTicks = 0;
    private bool _done = false;
    private readonly List<float[]> _posSeq = new();
    private readonly List<float> _spdSeq = new();
    private int _lowSpeedTicks = 0;
    private int _prepareTicks = 0;

    public override void Load(bool hotReload)
    {
        string? flag = Environment.GetEnvironmentVariable("CSBOT_CT_EDGE_PROBE_ACTIVE");
        _active = string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase) || flag == "1";
        _outDir = Environment.GetEnvironmentVariable("CSBOT_CT_EDGE_PROBE_OUTDIR") ?? Path.Combine(ModuleDirectory, "probe_out");
        if (!_active) return;

        Directory.CreateDirectory(_outDir);
        BuildTrialMatrix();
        RegisterListener<Listeners.OnTick>(OnTick);
    }

    private void BuildTrialMatrix()
    {
        // 1. B Kitchen Window (1737->1733->1708): caminhada pura SEM jump/crouch, 5 offsets laterais x 3 reps = 15
        float[] winX = { -1932f, -1926f, -1920f, -1914f, -1908f };
        for (int r = 1; r <= 3; r++)
            for (int o = 0; o < winX.Length; o++)
                _trials.Add(new("1737->1733->1708", "FWD_WINDOW", $"x_{o}", r, winX[o], -335f, -164f, winX[o], -215f, -164f, 42f));

        // 2. Market Door (1535->1451->1449): 2 direcoes x 5 offsets laterais x 3 reps = 30
        float[] doorX = { -1626f, -1620f, -1614f, -1608f, -1602f };
        for (int r = 1; r <= 3; r++)
            for (int o = 0; o < doorX.Length; o++)
            {
                _trials.Add(new("1535->1451->1449", "FWD_TO_B", $"x_{o}", r, doorX[o], -860f, -164f, doorX[o], -620f, -164f, 44f));
                _trials.Add(new("1535->1451->1449", "REV_TO_CT", $"x_{o}", r, doorX[o], -620f, -164f, doorX[o], -860f, -164f, 44f));
            }

        // 3. Jungle / Sniper's Nest (1325->1387): 5 offsets Y x 3 reps = 15
        float[] jngY = { -1452f, -1442f, -1432f, -1422f, -1412f };
        for (int r = 1; r <= 3; r++)
            for (int o = 0; o < jngY.Length; o++)
                _trials.Add(new("1325->1387", "FWD_JUNGLE", $"y_{o}", r, -935f, jngY[o], -163f, -1085f, jngY[o], -163f, 44f));

        // 4a. Ticket Booth / CT Spawn (2480->2441->2442): 5 offsets Y x 3 reps = 15
        float[] tktY = { -2470f, -2450f, -2430f, -2410f, -2390f };
        for (int r = 1; r <= 3; r++)
            for (int o = 0; o < tktY.Length; o++)
                _trials.Add(new("2480->2441->2442", "FWD_TICKET", $"y_{o}", r, -1160f, tktY[o], -170f, -990f, -2320f, -164f, 48f));

        // 4b. Ticket Booth -> A Site (2272->2179): 5 offsets Y x 3 reps = 15
        float[] tkt2Y = { -2275f, -2260f, -2245f, -2230f, -2215f };
        for (int r = 1; r <= 3; r++)
            for (int o = 0; o < tkt2Y.Length; o++)
                _trials.Add(new("2272->2179", "FWD_SITE_A", $"y_{o}", r, -790f, tkt2Y[o], -176f, -660f, -2195f, -176f, 48f));
    }

    private void OnTick()
    {
        if (!_active || _done) return;

        var ctBot = Utilities.GetPlayers().FirstOrDefault(p =>
            p != null && p.IsValid && p.IsBot && p.TeamNum == 3 && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null);
        if (ctBot == null) return;

        var pawn = ctBot.PlayerPawn.Value!;
        var pos = pawn.AbsOrigin!;
        var vel = pawn.AbsVelocity;
        float speed2D = vel != null ? MathF.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0f;

        if (_trialIdx >= _trials.Count)
        {
            _done = true;
            File.WriteAllText(Path.Combine(_outDir, "ct_r2_probe_done.flag"), "DONE\n");
            return;
        }

        var tr = _trials[_trialIdx];

        if (_state == "WAIT_BOT")
        {
            ctBot.ExecuteClientCommand("slot1");
            _state = "PREPARE";
            _prepareTicks = 0;
            return;
        }

        if (_state == "PREPARE")
        {
            // Preparação inicial fora da travessia física (documentada, separada de TRAVERSING)
            float dx = tr.TargetX - tr.StartX;
            float dy = tr.TargetY - tr.StartY;
            float yaw = MathF.Atan2(dy, dx) * (180f / MathF.PI);
            if (_prepareTicks == 0)
            {
                pawn.Teleport(new Vector(tr.StartX, tr.StartY, tr.StartZ + 2f), new QAngle(0f, yaw, 0f), new Vector(0f, 0f, 0f));
                if (pawn.Bot != null) pawn.Bot.IsStopping = true;
            }
            _prepareTicks++;
            if (_prepareTicks >= 16)
            {
                _posSeq.Clear();
                _spdSeq.Clear();
                _lowSpeedTicks = 0;
                _stateTicks = 0;
                _state = "TRAVERSING";
                if (pawn.Bot != null) pawn.Bot.IsStopping = false;
            }
            return;
        }

        if (_state == "TRAVERSING")
        {
            _stateTicks++;
            float dx = tr.TargetX - pos.X;
            float dy = tr.TargetY - pos.Y;
            float dist2D = MathF.Sqrt(dx * dx + dy * dy);

            if (_stateTicks % 4 == 1)
            {
                _posSeq.Add(new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) });
                _spdSeq.Add(MathF.Round(speed2D, 1));
            }
            if (speed2D < 25f) _lowSpeedTicks++;

            // Caminhada horizontal pura (sem jump, sem crouch, sem teleporte de posição)
            if (dist2D > 6f)
            {
                float inv = 1f / dist2D;
                float nx = dx * inv;
                float ny = dy * inv;
                float yaw = MathF.Atan2(ny, nx) * (180f / MathF.PI);
                float curVz = vel?.Z ?? 0f;
                pawn.Teleport(null, new QAngle(0f, yaw, 0f), new Vector(nx * 220f, ny * 220f, curVz));
            }

            bool crossed = dist2D <= tr.CrossRadiusU;
            bool timedOut = _stateTicks >= 160; // 2.5s @ 64Hz
            bool hardStalled = _stateTicks >= 64 && _lowSpeedTicks >= 48;

            if (crossed || timedOut || hardStalled)
            {
                var rec = new
                {
                    evidence_origin = "PHYSICAL_PROBE_REAL",
                    edge_id = tr.EdgeId,
                    direction = tr.Direction,
                    offset = tr.OffsetName,
                    repetition = tr.Repetition,
                    start_pos = new[] { tr.StartX, tr.StartY, tr.StartZ },
                    target_pos = new[] { tr.TargetX, tr.TargetY, tr.TargetZ },
                    end_pos = new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) },
                    end_dist_to_target_u = MathF.Round(dist2D, 1),
                    elapsed_s = Math.Round(_stateTicks / 64.0, 3),
                    low_speed_ticks = _lowSpeedTicks,
                    crossing_result = crossed ? "CROSSED" : (hardStalled ? "STALLED" : "TIMEOUT"),
                    pos_samples = _posSeq.Count,
                    max_speed_2d = _spdSeq.Count > 0 ? _spdSeq.Max() : 0f,
                    min_z = _posSeq.Count > 0 ? _posSeq.Min(p => p[2]) : pos.Z,
                    max_z = _posSeq.Count > 0 ? _posSeq.Max(p => p[2]) : pos.Z,
                };
                File.AppendAllText(Path.Combine(_outDir, "ct_r2_probe_raw.jsonl"), JsonSerializer.Serialize(rec) + "\n");
                _trialIdx++;
                _state = "PREPARE";
                _prepareTicks = 0;
            }
        }
    }
}
