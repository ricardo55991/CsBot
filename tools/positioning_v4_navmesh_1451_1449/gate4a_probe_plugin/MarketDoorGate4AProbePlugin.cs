using System;
using System.IO;
using System.Linq;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager;

namespace MarketDoorGate4AProbePlugin;

/// <summary>
/// Thin CounterStrikeSharp plugin wrapper for Gate 4A Market Door physical probe.
/// Default OFF (CSBOT_GATE4A_PROBE_ACTIVE must be "true").
/// Never alters CsBotManager production code, never teleports after RUN_STARTED,
/// and delegates all traversal decisions strictly to MarketDoorGate4AProbeCore -> CsBotManager.dll.
/// </summary>
public sealed class MarketDoorGate4AProbePlugin : BasePlugin
{
    public override string ModuleName => "MarketDoorGate4AProbePlugin";
    public override string ModuleVersion => "1.0.0-gate4a-temp";

    private const uint FL_ONGROUND = 1u;
    private const uint FL_DUCKING = 2u;

    private bool _envEnabled;
    private string _outDir = string.Empty;
    private MarketDoorGate4AProbeCore? _core;
    private NavMeshGraph? _nav;
    private int _prepareTicks = 0;
    private bool _done = false;
    private bool _weaponEquipped = false;
    private int _diagTicks = 0;

    public override void Load(bool hotReload)
    {
        string? flag = Environment.GetEnvironmentVariable("CSBOT_GATE4A_PROBE_ACTIVE");
        _envEnabled = string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase) || flag == "1";
        _outDir = Environment.GetEnvironmentVariable("CSBOT_GATE4A_PROBE_OUTDIR") ?? Path.Combine(ModuleDirectory, "gate4a_out");
        if (!_envEnabled) return; // Default OFF!

        Directory.CreateDirectory(_outDir);
        string navPath = Path.Combine(ModuleDirectory, "MapProfiles", "de_mirage_nav_graph.json");
        if (File.Exists(navPath))
            _nav = NavMeshGraph.LoadFromFile(navPath);
        else
            _nav = NavMeshGraph.Default;

        File.AppendAllText(Path.Combine(_outDir, "probe_diag.log"), $"[{DateTime.UtcNow:O}] Loaded MarketDoorGate4AProbePlugin navLoaded={_nav != null}\n");
        _core = new MarketDoorGate4AProbeCore(_outDir);
        RegisterListener<Listeners.OnTick>(OnTick);
    }

    private void OnTick()
    {
        if (!_envEnabled || _core == null || _done) return;

        // Kill switch via file
        if (File.Exists(Path.Combine(_outDir, "kill_switch.flag")))
        {
            _core.TriggerKillSwitch("EXTERNAL_KILL_SWITCH_FILE");
            _core.FinalizeSession(out _);
            _done = true;
            File.WriteAllText(Path.Combine(_outDir, "gate4a_probe_done.flag"), "KILLED\n");
            return;
        }

        if (Server.TickCount < 320) return; // Aguardar estabilização pós-warmup (5s)

        var ctBots = Utilities.GetPlayers().Where(p =>
            p != null && p.IsValid && p.IsBot && p.TeamNum == 3 && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null).ToList();
        var trBots = Utilities.GetPlayers().Where(p =>
            p != null && p.IsValid && p.IsBot && p.TeamNum == 2 && p.PawnIsAlive).ToList();

        if (_core.State == Gate4ASessionState.OFF && (ctBots.Count != 1 || trBots.Count > 0))
        {
            _diagTicks++;
            if (_diagTicks % 64 == 0)
            {
                File.AppendAllText(Path.Combine(_outDir, "probe_diag.log"), $"[{DateTime.UtcNow:O}] Enforcing 1 CT (seen ct={ctBots.Count}, tr={trBots.Count}, map={Server.MapName}, tick={Server.TickCount})\n");
                Server.ExecuteCommand("bot_quota_mode normal; bot_quota 1; bot_join_team ct; mp_autoteambalance 0; mp_limitteams 0");
                foreach (var tr in trBots)
                {
                    if (tr.UserId.HasValue) Server.ExecuteCommand($"kickid {tr.UserId.Value}");
                }
                if (ctBots.Count > 1)
                {
                    for (int i = 1; i < ctBots.Count; i++)
                    {
                        var uid = ctBots[i].UserId;
                        if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}");
                    }
                }
                else if (ctBots.Count == 0)
                {
                    Server.ExecuteCommand("bot_add_ct");
                }
            }
            return;
        }
        if (ctBots.Count == 0)
        {
            if (++_diagTicks % 128 == 0)
            {
                bool anyCtConnected = Utilities.GetPlayers().Any(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 3);
                File.AppendAllText(Path.Combine(_outDir, "probe_diag.log"), $"[{DateTime.UtcNow:O}] Waiting for alive CT (state={_core.State}, anyCt={anyCtConnected}, tick={Server.TickCount})\n");
                if (!anyCtConnected) Server.ExecuteCommand("bot_quota 1; bot_add_ct");
            }
            return;
        }

        if (_core.State == Gate4ASessionState.PREPARING && (ctBots.Count > 1 || trBots.Count > 0))
        {
            foreach (var tr in trBots) { var uid = tr.UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
            for (int i = 1; i < ctBots.Count; i++) { var uid = ctBots[i].UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
            Server.ExecuteCommand("bot_quota 1");
            _prepareTicks = 0;
            return;
        }

        var ctBot = ctBots[0];
        var pawn = ctBot.PlayerPawn.Value!;
        var pos = pawn.AbsOrigin!;
        var vel = pawn.AbsVelocity;
        var ang = pawn.EyeAngles;
        string mapId = Server.MapName ?? "de_mirage";
        int tick = Server.TickCount;

        if (!_weaponEquipped)
        {
            ctBot.ExecuteClientCommand("slot1");
            _weaponEquipped = true;
        }

        if (_core.State == Gate4ASessionState.OFF)
        {
            if (!_core.Arm(mapId, ctBots.Count, out string armReason))
            {
                if (_diagTicks++ % 128 == 0)
                    File.AppendAllText(Path.Combine(_outDir, "probe_diag.log"), $"[{DateTime.UtcNow:O}] Arm rejected: {armReason} (map={mapId}, ct={ctBots.Count})\n");
                return;
            }
            File.AppendAllText(Path.Combine(_outDir, "probe_diag.log"), $"[{DateTime.UtcNow:O}] Armed OK (map={mapId}, ct={ctBots.Count}, tick={tick})\n");
            Server.ExecuteCommand("bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
            _core.BeginPrepare(out _);
            _prepareTicks = 0;
            return;
        }

        if (_core.State == Gate4ASessionState.PREPARING)
        {
            var prof = _core.CurrentProfile;
            if (prof == null)
            {
                _core.FinalizeSession(out _);
                _done = true;
                File.WriteAllText(Path.Combine(_outDir, "gate4a_probe_done.flag"), "DONE\n");
                return;
            }
            // Posicionamento controlado EXCLUSIVAMENTE antes de RUN_STARTED (TeleportAllowedNow == true)
            if (_prepareTicks == 0 && _core.TeleportAllowedNow)
            {
                Server.ExecuteCommand("bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                var mvPrep = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
                if (mvPrep != null)
                {
                    mvPrep.Ducked = false;
                    mvPrep.Ducking = false;
                    mvPrep.DuckAmount = 0f;
                }
                pawn.Teleport(new Vector(prof.StartX, prof.StartY, -167.0f), new QAngle(0f, prof.StartYawDeg, 0f), new Vector(0f, 0f, 0f));
                if (pawn.Bot != null) pawn.Bot.IsStopping = true;
            }
            _prepareTicks++;
            if (_prepareTicks >= 16)
            {
                double startDist = Math.Sqrt((pos.X - prof.StartX) * (pos.X - prof.StartX) + (pos.Y - prof.StartY) * (pos.Y - prof.StartY));
                var mvCheck = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
                bool duckedPreRun = mvCheck != null && (mvCheck.Ducked || mvCheck.DuckAmount > 0.10f);
                if (startDist > 36.0 || duckedPreRun)
                {
                    // Re-establish clean standing pre-run posture BEFORE RUN_STARTED
                    _prepareTicks = 0;
                    return;
                }
                if (pawn.Bot != null) pawn.Bot.IsStopping = false;
                bool started = _core.StartRun(tick, pos.Z, mapId, ctBots.Count, out string startReason);
                File.AppendAllText(Path.Combine(_outDir, "probe_diag.log"), $"[{DateTime.UtcNow:O}] StartRun idx={_core.CurrentProfileIndex} ok={started} reason={startReason} tick={tick} pos=({pos.X:F1},{pos.Y:F1},{pos.Z:F1})\n");
                if (!started) _prepareTicks = 0;
            }
            return;
        }

        if (_core.State == Gate4ASessionState.RUN_STARTED)
        {
            int curArea = -1;
            var nav = _nav ?? NavMeshGraph.Default;
            if (nav != null)
            {
                var proj = nav.ProjectPoint(pos.X, pos.Y, pos.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
                if (proj.IsValid) curArea = proj.AreaId;
            }

            uint flags = pawn.Flags;
            bool onGround = (flags & FL_ONGROUND) != 0;
            var mv = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
            bool isDucking = (mv != null && (mv.Ducked || mv.DuckAmount > 0.15f));

            var sample = new Gate4APawnSample(
                Tick: tick,
                Slot: ctBot.Slot,
                MapId: mapId,
                ActiveCtCount: ctBots.Count,
                PosX: pos.X, PosY: pos.Y, PosZ: pos.Z,
                VelX: vel?.X ?? 0.0, VelY: vel?.Y ?? 0.0, VelZ: vel?.Z ?? 0.0,
                YawDeg: ang?.Y ?? 0.0,
                OnGround: onGround,
                IsDucking: isDucking,
                CurrentNavAreaId: curArea);

            var outCmd = _core.Tick(sample);

            if (outCmd.ApplySteering)
            {
                // Aplicar EXCLUSIVAMENTE o SteeringTarget retornado pelo controlador real (ZERO teleporte de posição!)
                float dx = (float)(outCmd.SteeringTargetX - pos.X);
                float dy = (float)(outCmd.SteeringTargetY - pos.Y);
                float dist2D = MathF.Sqrt(dx * dx + dy * dy);
                if (dist2D > 4f)
                {
                    float inv = 1f / dist2D;
                    float nx = dx * inv;
                    float ny = dy * inv;
                    float yaw = MathF.Atan2(ny, nx) * (180f / MathF.PI);
                    float curVz = vel?.Z ?? 0f;
                    float spd = (float)outCmd.TargetSpeedU;
                    pawn.Teleport(null, new QAngle(0f, yaw, 0f), new Vector(nx * spd, ny * spd, curVz));
                }
            }

            if (outCmd.RunFinished)
            {
                if (_core.NextProfile(out _))
                {
                    _core.BeginPrepare(out _);
                    _prepareTicks = 0;
                }
                else
                {
                    _core.FinalizeSession(out _);
                    _done = true;
                    File.WriteAllText(Path.Combine(_outDir, "gate4a_probe_done.flag"), "DONE\n");
                }
            }
        }
    }
}
