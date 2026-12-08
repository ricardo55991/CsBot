using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;

namespace BApps611ProbePlugin;

/// <summary>
/// Micro-plugin descartavel da Macrofase 2B.12-R4 (Opcao D-A):
/// Mede fisicamente a passagem 524 -> 611 -> 693 -> 704 em 5 offsets laterais Y
/// (sem noclip, sem combate, sem teleporte atraves da passagem; movimento fisico real).
/// </summary>
public sealed class BApps611ProbePlugin : BasePlugin
{
    public override string ModuleName => "BApps611ProbePlugin";
    public override string ModuleVersion => "1.0.0";
    public override string ModuleAuthor => "CsBot 2B.12-R4";

    private readonly float[] _yOffsets = new[] { 545f, 558f, 570f, 582f, 595f };
    private const int RepsPerOffset = 3;
    private const float StartX = -820f;
    private const float GoalX = -1010f;
    private const float FloorZ = -78f;
    private const float DriveSpeed = 215f;

    private int _offsetIdx;
    private int _repIdx;
    private int _trialStartTick;
    private bool _trialActive;
    private bool _done;
    private bool _initSent;
    private float _minXReached;
    private float _maxSpeed;
    private int _stuckTicks;
    private float _lastX, _lastY;
    private readonly List<object> _trials = new();

    public override void Load(bool hotReload)
    {
        RegisterListener<Listeners.OnTick>(OnTick);
    }

    private void OnTick()
    {
        if (_done) return;
        int tick = Server.TickCount;

        if (!_initSent && tick > 120)
        {
            _initSent = true;
            Server.ExecuteCommand("mp_warmup_pausetimer 1; bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_autoteambalance 0; mp_limitteams 0; bot_kick; bot_add_t");
            return;
        }
        if (tick < 260) return;

        var bot = Utilities.GetPlayers().FirstOrDefault(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive);
        var pawn = bot?.PlayerPawn.Value;
        var pos = pawn?.AbsOrigin;
        if (bot == null || pawn == null || pos == null) return;

        if (!_trialActive)
        {
            if (_offsetIdx >= _yOffsets.Length)
            {
                WriteResultsAndComplete();
                return;
            }
            float y = _yOffsets[_offsetIdx];
            // Posiciona apenas no ponto inicial anterior a 524/611 (X = -820)
            pawn.Teleport(new Vector(StartX, y, FloorZ), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
            _trialStartTick = tick;
            _trialActive = true;
            _minXReached = StartX;
            _maxSpeed = 0f;
            _stuckTicks = 0;
            _lastX = StartX;
            _lastY = y;
            return;
        }

        int elapsed = tick - _trialStartTick;
        if (elapsed < 10) return;

        float targetY = _yOffsets[_offsetIdx];
        float dx = GoalX - pos.X;
        float dy = targetY - pos.Y;
        float dist = MathF.Sqrt(dx * dx + dy * dy);
        if (pos.X < _minXReached) _minXReached = pos.X;

        var vel = pawn.AbsVelocity;
        float spd = vel != null ? MathF.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0f;
        if (spd > _maxSpeed) _maxSpeed = spd;

        float stepDisp = MathF.Sqrt((pos.X - _lastX) * (pos.X - _lastX) + (pos.Y - _lastY) * (pos.Y - _lastY));
        _lastX = pos.X;
        _lastY = pos.Y;
        if (stepDisp < 0.8f && spd < 25f) _stuckTicks++; else _stuckTicks = 0;

        // Movimento fisico real (origin = null -> 100% colisao Source 2!)
        if (dist > 6f)
        {
            float nx = dx / dist;
            float ny = dy / dist;
            float yaw = MathF.Atan2(ny, nx) * (180f / MathF.PI);
            float curVz = vel?.Z ?? 0f;
            pawn.Teleport(null, new QAngle(0f, yaw, 0f), new Vector(nx * DriveSpeed, ny * DriveSpeed, curVz));
        }

        bool reached = pos.X <= -995f;
        bool timedOut = elapsed > 260; // ~4s
        bool blocked = _stuckTicks >= 48; // ~0.75s parado contra obstaculo

        if (reached || timedOut || blocked)
        {
            _trials.Add(new
            {
                y_offset = targetY,
                rep = _repIdx + 1,
                completed = reached,
                blocked = blocked,
                timed_out = timedOut && !reached && !blocked,
                elapsed_ticks = elapsed,
                end_pos = new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) },
                min_x_reached = MathF.Round(_minXReached, 1),
                max_speed_ups = MathF.Round(_maxSpeed, 1),
            });
            _trialActive = false;
            _repIdx++;
            if (_repIdx >= RepsPerOffset)
            {
                _repIdx = 0;
                _offsetIdx++;
            }
        }
    }

    private void WriteResultsAndComplete()
    {
        _done = true;
        string outDir = Environment.GetEnvironmentVariable("CSBOT_PROBE_611_OUT_DIR") ?? ModuleDirectory;
        Directory.CreateDirectory(outDir);
        string outPath = Path.Combine(outDir, "raw_probe_611_output.json");
        File.WriteAllText(outPath, JsonSerializer.Serialize(new
        {
            schema_version = "2b12_r4_b_apps_611_probe_raw_v1",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            start_x = StartX,
            goal_x = GoalX,
            trials = _trials,
        }, new JsonSerializerOptions { WriteIndented = true }) + "\n");
        File.WriteAllText(Path.Combine(outDir, "probe_611_completed.flag"), "OK\n");
    }
}
