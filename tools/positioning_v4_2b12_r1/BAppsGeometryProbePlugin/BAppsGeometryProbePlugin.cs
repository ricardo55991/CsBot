using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Core.Capabilities;
using CounterStrikeSharp.API.Modules.Utils;

namespace BAppsGeometryProbe;

/// <summary>
/// Micro-plugin isolado e descartavel da Macrofase 2B.12-R1 (Opcao D-A).
/// Escopo estritamente de sonda geometrica no corredor B Apps (de_mirage).
/// - Posiciona 1 unico bot APENAS no ponto inicial anterior a cada passagem.
/// - Cruzamento ocorre 100% por movimento fisico real da engine (StartUsercmdMovement).
/// - Zero noclip, zero teleporte atraves da passagem, zero alteracao de colisao/NavMesh/cvars fisicas.
/// - Nenhuma alteracao na CsBotManager.dll baseline.
/// </summary>
public sealed class BAppsGeometryProbePlugin : BasePlugin
{
    public override string ModuleName => "BAppsGeometryProbePlugin";
    public override string ModuleVersion => "1.0.0-2b12-r1";
    public override string ModuleAuthor => "CsBot 2B.12-R1 Geometry Audit";

    private readonly PluginCapability<IBotControllerApi> _botApiCap = new("botcontroller:api");
    private IBotControllerApi? _api;

    private const float PlayerHullWidthUnits = 32.0f; // CS2 standing player hull [-16..+16] = 32u
    private const ulong IN_FORWARD = 1UL << 3;

    private sealed class FrontierSpec
    {
        public string Id { get; init; } = string.Empty;
        public string EdgesDesc { get; init; } = string.Empty;
        public float CenterX { get; init; }
        public float CenterY { get; init; }
        public float CenterZ { get; init; }
        public bool LongitudinalIsY { get; init; } // true: move along Y, offset along X; false: move along X, offset along Y
        public float ForwardSign { get; init; } // +1 or -1 along longitudinal axis
        public float StartDistBeforeCenter { get; init; }
        public float TargetDistPastCenter { get; init; }
        public float[] LateralOffsets { get; init; } = Array.Empty<float>();
        public float PortalCoordMin { get; init; }
        public float PortalCoordMax { get; init; }
    }

    private sealed class TrialTask
    {
        public int TrialIndex { get; init; }
        public string ProbeRunId { get; init; } = string.Empty;
        public FrontierSpec Frontier { get; init; } = null!;
        public string Direction { get; init; } = "FORWARD"; // FORWARD, REVERSE, LATERAL_SWEEP_NEG, LATERAL_SWEEP_POS
        public float OffsetU { get; init; }
        public int Repetition { get; init; }
        public float StartX { get; init; }
        public float StartY { get; init; }
        public float StartZ { get; init; }
        public float TargetX { get; init; }
        public float TargetY { get; init; }
        public float TargetZ { get; init; }
        public float FaceYaw { get; init; }
    }

    private readonly List<TrialTask> _queue = new();
    private readonly List<object> _trialResults = new();
    private readonly List<object> _lateralSweepResults = new();

    private bool _active;
    private bool _finished;
    private int _bootWaitTicks;
    private int _currentIdx = -1;
    private int _phase; // 0=setup_teleport_before_portal, 1=settle_ticks, 2=walking_physical
    private int _phaseTicks;
    private int _startTick;
    private int _portalCrossingTick = -1;
    private long _usercmdHandle;
    private float _prevX, _prevY, _prevZ;
    private double _traveledDist;
    private int _zeroProgressTicks;
    private int _collisionTicks;
    private double _maxSpeedObserved;
    private double _minSpeedMidCrossing = double.MaxValue;
    private double _maxLateralDrift;
    private double _maxSingleTickDeltaZ;
    private readonly List<double> _velSamples = new();
    private readonly List<float[]> _posSamples = new();
    private string _outputDir = string.Empty;

    public override void Load(bool hotReload)
    {
        _outputDir = Environment.GetEnvironmentVariable("CSBOT_B_APPS_PROBE_OUT_DIR") ?? string.Empty;
        if (string.IsNullOrWhiteSpace(_outputDir))
        {
            Console.WriteLine("[BAppsGeometryProbe] CSBOT_B_APPS_PROBE_OUT_DIR not set; plugin idle.");
            return;
        }

        BuildTrialQueue();
        RegisterListener<Listeners.OnTick>(OnTick);
        _active = true;
        Console.WriteLine($"[BAppsGeometryProbe] Loaded with {_queue.Count} physical probe tasks -> {_outputDir}");
    }

    public override void Unload(bool hotReload)
    {
        StopActiveMovement();
        _active = false;
    }

    private void BuildTrialQueue()
    {
        // 2 fronteiras fisicas reais sem bypass >=24u em B Apps (348->395 ja provou bypass natural 106.45u via 239->240 e parede em X=-388)
        var frontiers = new[]
        {
            new FrontierSpec
            {
                Id = "TV_ROOM_DOOR_492_537",
                EdgesDesc = "492->516(16.5u)->527(10.5u)->535(10.5u)->537(14.78u)",
                CenterX = 587.8f, CenterY = 706.0f, CenterZ = -131.5f,
                LongitudinalIsY = true, ForwardSign = +1f,
                StartDistBeforeCenter = 70f, TargetDistPastCenter = 70f,
                LateralOffsets = new[] { -4f, -2f, 0f, +2f, +4f },
                PortalCoordMin = 690.5f, PortalCoordMax = 722.0f,
            },
            new FrontierSpec
            {
                Id = "B_APPS_TAPETE_DOOR_1139_1224",
                EdgesDesc = "1139->1219(5.99u)->1224(17.84u)",
                CenterX = -1412.5f, CenterY = 701.0f, CenterZ = -63.0f,
                LongitudinalIsY = false, ForwardSign = -1f,
                StartDistBeforeCenter = 58f, TargetDistPastCenter = 58f,
                LateralOffsets = new[] { -2f, -1f, 0f, +1f, +2f },
                PortalCoordMin = -1421.5f, PortalCoordMax = -1408.0f,
            },
        };

        int idx = 0;
        foreach (var fr in frontiers)
        {
            // 1) Sweep lateral parede-a-parede DENTRO do gargalo (empurra fisicamente ate bater na parede esquerda e direita)
            foreach (var dir in new[] { "LATERAL_SWEEP_NEG", "LATERAL_SWEEP_POS" })
            {
                float sign = dir == "LATERAL_SWEEP_NEG" ? -1f : +1f;
                float yaw = fr.LongitudinalIsY ? (sign > 0 ? 0f : 180f) : (sign > 0 ? 90f : -90f);
                float tx = fr.LongitudinalIsY ? fr.CenterX + sign * 80f : fr.CenterX;
                float ty = fr.LongitudinalIsY ? fr.CenterY : fr.CenterY + sign * 80f;
                _queue.Add(new TrialTask
                {
                    TrialIndex = idx++,
                    ProbeRunId = $"{fr.Id}_{dir}",
                    Frontier = fr,
                    Direction = dir,
                    OffsetU = 0f,
                    Repetition = 1,
                    StartX = fr.CenterX, StartY = fr.CenterY, StartZ = fr.CenterZ,
                    TargetX = tx, TargetY = ty, TargetZ = fr.CenterZ,
                    FaceYaw = yaw,
                });
            }

            // 2) 5 offsets x 2 sentidos x 3 repeticoes = 30 travessias fisicas por fronteira
            foreach (var dir in new[] { "FORWARD", "REVERSE" })
            {
                float dirSign = dir == "FORWARD" ? fr.ForwardSign : -fr.ForwardSign;
                float yaw = fr.LongitudinalIsY
                    ? (dirSign > 0 ? 90f : -90f)
                    : (dirSign > 0 ? 0f : 180f);

                foreach (float off in fr.LateralOffsets)
                {
                    for (int rep = 1; rep <= 3; rep++)
                    {
                        float sx, sy, sz, tx, ty, tz;
                        if (fr.LongitudinalIsY)
                        {
                            sx = fr.CenterX + off;
                            sy = fr.CenterY - dirSign * fr.StartDistBeforeCenter;
                            tx = fr.CenterX + off;
                            ty = fr.CenterY + dirSign * fr.TargetDistPastCenter;
                            sz = fr.CenterZ;
                            tz = fr.CenterZ;
                        }
                        else
                        {
                            sx = fr.CenterX - dirSign * fr.StartDistBeforeCenter;
                            sy = fr.CenterY + off;
                            tx = fr.CenterX + dirSign * fr.TargetDistPastCenter;
                            ty = fr.CenterY + off;
                            // Z seguro conforme lado da rampa/degrau
                            sz = fr.Id.Contains("HALL") ? (dir == "FORWARD" ? -94f : -80f)
                               : fr.Id.Contains("TAPETE") ? (dir == "FORWARD" ? -70f : -50f)
                               : fr.CenterZ;
                            tz = fr.Id.Contains("HALL") ? (dir == "FORWARD" ? -80f : -94f)
                               : fr.Id.Contains("TAPETE") ? (dir == "FORWARD" ? -50f : -70f)
                               : fr.CenterZ;
                        }

                        _queue.Add(new TrialTask
                        {
                            TrialIndex = idx++,
                            ProbeRunId = $"{fr.Id}_{dir}_off{off:+0;-0;0}_r{rep}",
                            Frontier = fr,
                            Direction = dir,
                            OffsetU = off,
                            Repetition = rep,
                            StartX = sx, StartY = sy, StartZ = sz,
                            TargetX = tx, TargetY = ty, TargetZ = tz,
                            FaceYaw = yaw,
                        });
                    }
                }
            }
        }
    }

    private IBotControllerApi? GetApi()
    {
        if (_api == null)
        {
            try { _api = _botApiCap.Get(); } catch { }
        }
        return _api;
    }

    private CCSPlayerController? FindSingleAliveBot()
    {
        foreach (var p in Utilities.GetPlayers())
        {
            if (p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.PlayerPawn.Value != null)
            {
                return p;
            }
        }
        return null;
    }

    private void ApplyDirectionalUsercmd(int slot, CCSPlayerPawn pawn, TrialTask task, IBotControllerApi api)
    {
        // Conducao fisica real identica ao NativeCcsBotLocomotionBridge (MovementAuthorityIsolation.cs:400):
        // - origin = null (ZERO teleporte de posicao — o cruzamento ocorre 100% pela integracao de fisica/colisao do Source 2)
        // - velocity = (wx * 215, wy * 215, curVz) preservando a gravidade/colisao vertical real da engine
        // - zero noclip, zero jump artificial, colisao de hull 32u 100% ativa
        double dx = task.TargetX - task.StartX;
        double dy = task.TargetY - task.StartY;
        double len = Math.Sqrt(dx * dx + dy * dy);
        if (len < 1e-3) return;
        float wx = (float)(dx / len);
        float wy = (float)(dy / len);
        float curVz = pawn.AbsVelocity?.Z ?? 0f;
        float speed = task.Direction.StartsWith("LATERAL_SWEEP", StringComparison.Ordinal) ? 140.0f : 215.0f;

        pawn.Teleport(null, new QAngle(0f, task.FaceYaw, 0f), new Vector(wx * speed, wy * speed, curVz));
    }

    private void StopActiveMovement(int? slot = null)
    {
        var api = GetApi();
        if (api != null && _usercmdHandle != 0 && slot.HasValue)
        {
            try { api.CancelUsercmdMovement(slot.Value, _usercmdHandle); } catch { }
        }
        _usercmdHandle = 0;
    }

    private void OnTick()
    {
        if (!_active || _finished) return;

        var bot = FindSingleAliveBot();
        if (bot == null)
        {
            _bootWaitTicks++;
            return;
        }

        // Aguardar 6s (inclui fim imediato do warmup para zero respawn durante os 60 trials)
        if (_bootWaitTicks < 384)
        {
            _bootWaitTicks++;
            if (_bootWaitTicks == 64)
            {
                Server.ExecuteCommand("mp_warmup_pausetimer 1; bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1");
            }
            if (_bootWaitTicks == 256)
            {
                Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1");
                try
                {
                    bot.GiveNamedItem("weapon_ak47");
                    GetApi()?.SwitchBotWeapon(bot.Slot, 7); // 7 = weapon_ak47
                    bot.ExecuteClientCommand("slot1");
                }
                catch { }
            }
            return;
        }

        var pawn = bot.PlayerPawn.Value!;
        var pos = pawn.AbsOrigin!;
        var vel = pawn.AbsVelocity!;
        var api = GetApi();

        if (_currentIdx < 0)
        {
            _currentIdx = 0;
            _phase = 0;
            _phaseTicks = 0;
        }

        if (_currentIdx >= _queue.Count)
        {
            FinalizeAndWriteArtifacts(bot.Slot);
            return;
        }

        var task = _queue[_currentIdx];
        int tick = Server.TickCount;

        if (_phase == 0)
        {
            // Posicionar APENAS no ponto inicial anterior a passagem (nunca atraves dela)
            StopActiveMovement(bot.Slot);
            try
            {
                string curW = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "";
                if (!curW.Contains("ak47", StringComparison.OrdinalIgnoreCase))
                {
                    bot.GiveNamedItem("weapon_ak47");
                    api?.SwitchBotWeapon(bot.Slot, 7);
                    bot.ExecuteClientCommand("slot1");
                }
            }
            catch { }
            var nb0 = pawn.Bot;
            if (nb0 != null)
            {
                nb0.IsStopping = true;
                nb0.WaitTimer.Duration = 2.0f;
                nb0.WaitTimer.Timestamp = Server.CurrentTime;
            }
            pawn.Teleport(
                new Vector(task.StartX, task.StartY, task.StartZ + 2.0f),
                new QAngle(0f, task.FaceYaw, 0f),
                new Vector(0f, 0f, 0f));
            _phase = 1;
            _phaseTicks = 0;
            return;
        }

        if (_phase == 1)
        {
            // Aguardar 8 ticks (~125ms) para assentamento fisico no chao com velocidade zero
            _phaseTicks++;
            if (_phaseTicks >= 8)
            {
                _phase = 2;
                _phaseTicks = 0;
                _startTick = tick;
                _portalCrossingTick = -1;
                _prevX = pos.X; _prevY = pos.Y; _prevZ = pos.Z;
                _traveledDist = 0.0;
                _zeroProgressTicks = 0;
                _collisionTicks = 0;
                _maxSpeedObserved = 0.0;
                _minSpeedMidCrossing = double.MaxValue;
                _maxLateralDrift = 0.0;
                _maxSingleTickDeltaZ = 0.0;
                _velSamples.Clear();
                _posSamples.Clear();

                if (api != null)
                {
                    ApplyDirectionalUsercmd(bot.Slot, pawn, task, api);
                }
            }
            return;
        }

        // Fase 2: Caminhada fisica real pela engine
        _phaseTicks++;
        var nb2 = pawn.Bot;
        if (nb2 != null)
        {
            nb2.IsStopping = true;
            nb2.WaitTimer.Duration = 2.0f;
            nb2.WaitTimer.Timestamp = Server.CurrentTime;
        }
        if (api != null)
        {
            ApplyDirectionalUsercmd(bot.Slot, pawn, task, api);
        }

        double stepDist = Math.Sqrt(
            (pos.X - _prevX) * (pos.X - _prevX) +
            (pos.Y - _prevY) * (pos.Y - _prevY) +
            (pos.Z - _prevZ) * (pos.Z - _prevZ));
        double tickDz = Math.Abs(pos.Z - _prevZ);
        if (tickDz > _maxSingleTickDeltaZ) _maxSingleTickDeltaZ = tickDz;
        _traveledDist += stepDist;
        _prevX = pos.X; _prevY = pos.Y; _prevZ = pos.Z;

        double speed2D = Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y);
        if (speed2D > _maxSpeedObserved) _maxSpeedObserved = speed2D;
        if (_phaseTicks % 4 == 0)
        {
            _velSamples.Add(Math.Round(speed2D, 1));
            _posSamples.Add(new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) });
        }

        if (_phaseTicks > 8 && stepDist < 0.35 && speed2D < 15.0)
        {
            _zeroProgressTicks++;
            _collisionTicks++;
        }
        else if (speed2D >= 40.0)
        {
            _zeroProgressTicks = 0;
        }

        bool isLateralSweep = task.Direction.StartsWith("LATERAL_SWEEP", StringComparison.Ordinal);
        if (isLateralSweep)
        {
            // Para sweep lateral: anda ate colidir com a parede (zeroProgress >= 12 ticks) ou 96 ticks (1.5s)
            if (_zeroProgressTicks >= 12 || _phaseTicks >= 96)
            {
                StopActiveMovement(bot.Slot);
                float wallStopCoord = task.Frontier.LongitudinalIsY ? pos.X : pos.Y;
                float centerCoord = task.Frontier.LongitudinalIsY ? task.Frontier.CenterX : task.Frontier.CenterY;
                double freeCenterTravel = Math.Abs(wallStopCoord - centerCoord);
                _lateralSweepResults.Add(new
                {
                    probe_run_id = task.ProbeRunId,
                    frontier_id = task.Frontier.Id,
                    direction = task.Direction,
                    start_pos = new[] { MathF.Round(task.StartX, 1), MathF.Round(task.StartY, 1), MathF.Round(task.StartZ, 1) },
                    wall_contact_pos = new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) },
                    center_coord = Math.Round(centerCoord, 2),
                    wall_stop_coord = Math.Round(wallStopCoord, 2),
                    free_center_travel_u = Math.Round(freeCenterTravel, 2),
                    traveled_dist_u = Math.Round(_traveledDist, 2),
                    max_speed_ups = Math.Round(_maxSpeedObserved, 1),
                    collision_ticks = _collisionTicks,
                    elapsed_ms = Math.Round(_phaseTicks * (1000.0 / 64.0), 1),
                });
                _currentIdx++;
                _phase = 0;
            }
            return;
        }

        // Travessia longitudinal (FORWARD ou REVERSE)
        float longCoord = task.Frontier.LongitudinalIsY ? pos.Y : pos.X;
        float targetLong = task.Frontier.LongitudinalIsY ? task.TargetY : task.TargetX;
        float centerLong = task.Frontier.LongitudinalIsY ? task.Frontier.CenterY : task.Frontier.CenterX;
        float latCoord = task.Frontier.LongitudinalIsY ? pos.X : pos.Y;
        float startLat = task.Frontier.LongitudinalIsY ? task.StartX : task.StartY;
        double latDrift = Math.Abs(latCoord - startLat);
        if (latDrift > _maxLateralDrift) _maxLateralDrift = latDrift;

        bool movingPositive = targetLong > centerLong;
        if (_portalCrossingTick < 0)
        {
            if ((movingPositive && longCoord >= centerLong) || (!movingPositive && longCoord <= centerLong))
                _portalCrossingTick = tick;
        }
        if (longCoord >= task.Frontier.PortalCoordMin && longCoord <= task.Frontier.PortalCoordMax && speed2D < _minSpeedMidCrossing)
        {
            _minSpeedMidCrossing = speed2D;
        }

        bool reachedTarget = movingPositive ? (longCoord >= targetLong - 6.0f) : (longCoord <= targetLong + 6.0f);
        bool stuckOrBlocked = _zeroProgressTicks >= 24;
        bool timedOut = _phaseTicks >= 160; // 2.5s max para ~140u

        if (reachedTarget || stuckOrBlocked || timedOut)
        {
            StopActiveMovement(bot.Slot);
            string activeWeapon = pawn.WeaponServices?.ActiveWeapon.Value?.DesignerName ?? "UNKNOWN";
            // Clipping real no motor fisico: salto/queda descontinua de Z > 24u num unico tick ou fora dos limites jogaveis do mapa
            bool clipping = _maxSingleTickDeltaZ > 24.0 || pos.Z < -350.0f || pos.Z > 150.0f;
            bool wrongSide = !reachedTarget;
            string result = reachedTarget && !clipping ? "COMPLETED"
                : clipping ? "CLIPPING_DETECTED"
                : stuckOrBlocked ? "COLLISION_BLOCKED"
                : "TIMEOUT";

            _trialResults.Add(new
            {
                probe_run_id = task.ProbeRunId,
                frontier_id = task.Frontier.Id,
                edges = task.Frontier.EdgesDesc,
                direction = task.Direction,
                offset_u = task.OffsetU,
                repetition = task.Repetition,
                start_position = new[] { MathF.Round(task.StartX, 1), MathF.Round(task.StartY, 1), MathF.Round(task.StartZ, 1) },
                end_position = new[] { MathF.Round(pos.X, 1), MathF.Round(pos.Y, 1), MathF.Round(pos.Z, 1) },
                target_position = new[] { MathF.Round(task.TargetX, 1), MathF.Round(task.TargetY, 1), MathF.Round(task.TargetZ, 1) },
                start_tick = _startTick,
                end_tick = tick,
                portal_crossing_tick = _portalCrossingTick,
                elapsed_ms = Math.Round(_phaseTicks * (1000.0 / 64.0), 1),
                traveled_distance_u = Math.Round(_traveledDist, 2),
                max_speed_ups = Math.Round(_maxSpeedObserved, 1),
                min_speed_mid_crossing_ups = _minSpeedMidCrossing == double.MaxValue ? -1.0 : Math.Round(_minSpeedMidCrossing, 1),
                max_lateral_drift_u = Math.Round(_maxLateralDrift, 2),
                collision_ticks = _collisionTicks,
                weapon_state = activeWeapon,
                stuck_classification = stuckOrBlocked ? "STUCK_AT_PORTAL" : "NOT_STUCK",
                recovery_count = 0,
                clipping_detected = clipping,
                wrong_side_arrival = wrongSide,
                completion_result = result,
                velocity_trace_sample = _velSamples.ToArray(),
                position_trace_sample = _posSamples.ToArray(),
            });

            _currentIdx++;
            _phase = 0;
        }
    }

    private void FinalizeAndWriteArtifacts(int botSlot)
    {
        _finished = true;
        StopActiveMovement(botSlot);
        Directory.CreateDirectory(_outputDir);
        var opts = new JsonSerializerOptions { WriteIndented = true };

        var payload = new
        {
            schema_version = "2b12_r1_phase_d_raw_probe_output_v1",
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = "REAL",
            map = "de_mirage",
            player_hull_width_u = PlayerHullWidthUnits,
            noclip_used = false,
            teleport_across_portal_used = false,
            combat_disabled = true,
            total_longitudinal_trials = _trialResults.Count,
            total_lateral_sweeps = _lateralSweepResults.Count,
            lateral_sweeps = _lateralSweepResults,
            trials = _trialResults,
        };

        string rawOut = Path.Combine(_outputDir, "raw_probe_engine_output.json");
        File.WriteAllText(rawOut, JsonSerializer.Serialize(payload, opts));
        File.WriteAllText(Path.Combine(_outputDir, "probe_completed.flag"), "OK\n");
        Console.WriteLine($"[BAppsGeometryProbe] COMPLETED {_trialResults.Count} trials + {_lateralSweepResults.Count} sweeps -> {rawOut}");
        Server.ExecuteCommand("quit");
    }
}
