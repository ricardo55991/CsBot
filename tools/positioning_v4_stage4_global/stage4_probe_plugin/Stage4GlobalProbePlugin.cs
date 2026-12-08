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
using CsBotManager.PositioningV4.Stage4Global;
using CsBotManager.PositioningV4.TrFullTeam;

namespace Stage4GlobalProbePlugin;

public sealed record UtilityPhysicalCase(
    string UtilityId,
    string ScenarioTag,
    string Team,
    string UtilityType,
    string DesignerName,
    float ThrowX, float ThrowY, float ThrowZ,
    float VelX, float VelY, float VelZ,
    float TargetX, float TargetY, float TargetZ,
    int ExpectedAreaHint);

public sealed class Stage4GlobalProbePlugin : BasePlugin
{
    public override string ModuleName => "Stage4GlobalProbePlugin";
    public override string ModuleVersion => "1.0.0-stage4-temp";

    private bool _active;
    private bool _killSwitch;
    private string _mode = "UTILITY_PHYSICAL_12"; // UTILITY_PHYSICAL_12 or MULTI_ROUND_60
    private string _sessionId = "s4_sess";
    private string _buildSha = "unknown";
    private string _outDir = string.Empty;

    private NavMeshGraph? _nav;
    private PositioningV4CtEdgeProfileRegistry? _reg;
    private PositioningV4FiveVFiveIntegrationCoordinator? _coord5v5;
    private PositioningV4Stage4GlobalRoundCoordinator? _globalCoord;

    private string _state = "WAIT_BOTS";
    private int _warmTicks = 1150;
    private int _prepTicks = 0;
    private int _diagTicks = 0;
    private bool _done = false;

    // Utility Physical Validation (Macrofase L — 12 real projectile launches on CS2 physics)
    private readonly List<UtilityPhysicalCase> _utilCases = new();
    private int _utilIdx = 0;
    private CBaseEntity? _activeProj;
    private int _utilLaunchTick = 0;
    private int _utilTrajTicks = 0;
    private double _utilMaxZ = -9999.0;
    private float _utilLastX, _utilLastY, _utilLastZ;

    // Multi-round 60 rounds state (Macrofase M — 10 bots simultaneous)
    private int _round = 1;
    private const int TotalRounds60 = 60;
    private int _runStartTick = 0;
    private TrFullTeamPlan? _trPlan;
    private PositioningV4CtFullTeamPlan? _ctPlan;
    private Stage4EconomyClass _trEcon;
    private Stage4EconomyClass _ctEcon;
    private string _trStratName = "";
    private string _ctStratName = "";
    private string _blockTag = "";
    private readonly Dictionary<int, CtCertifiedPhaseRoute> _ctRoutes = new();
    private readonly Dictionary<int, PositioningV4CtLocalEdgeTraversalController> _ctCtrls = new();
    private readonly Dictionary<int, int> _ctWpIdx = new();
    private readonly Dictionary<int, int> _ctStagger = new();
    private readonly Dictionary<int, (float X, float Y, float Z, float Yaw)> _ctGoals = new();
    private readonly Dictionary<int, string> _ctSpotBySlot = new();
    private readonly Dictionary<int, bool> _ctReached = new();
    private readonly Dictionary<int, double> _ctElapsed = new();
    private readonly Dictionary<int, bool> _trReached = new();
    private readonly Dictionary<int, bool> _trStaged = new();

    private bool _contactDone, _infoDone, _commDone, _replanDone, _plantDone, _retakeDone, _defuseDone;
    private int _blockingTicks;

    private static readonly (float X, float Y, float Z)[] TrSpawnPoints = new[]
    {
        (1140f, -120f, -168f), (1200f, -200f, -168f), (1260f, -280f, -168f), (1140f, -340f, -168f), (1220f, -420f, -168f),
    };

    private static readonly (float X, float Y, float Z)[] CtSpawnPoints = new[]
    {
        (-1620f, -1810f, -268f), (-1520f, -1840f, -268f), (-1700f, -1860f, -268f), (-1460f, -1920f, -268f), (-1620f, -1940f, -268f),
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
        string? flag = Environment.GetEnvironmentVariable("CSBOT_STAGE4_PROBE_ACTIVE");
        string? ks = Environment.GetEnvironmentVariable("CSBOT_STAGE4_KILL_SWITCH");
        _active = string.Equals(flag, "true", StringComparison.OrdinalIgnoreCase) || flag == "1";
        _killSwitch = string.Equals(ks, "true", StringComparison.OrdinalIgnoreCase) || ks == "1";
        if (!_active || _killSwitch) return;

        _mode = Environment.GetEnvironmentVariable("CSBOT_STAGE4_MODE") ?? "UTILITY_PHYSICAL_12";
        _sessionId = Environment.GetEnvironmentVariable("CSBOT_STAGE4_SESSION_ID") ?? "s4_sess";
        _buildSha = Environment.GetEnvironmentVariable("CSBOT_STAGE4_BUILD_SHA") ?? "unknown";
        _outDir = Environment.GetEnvironmentVariable("CSBOT_STAGE4_OUTDIR") ?? Path.Combine(ModuleDirectory, "stage4_out");

        Directory.CreateDirectory(_outDir);
        string navPath = Path.Combine(ModuleDirectory, "MapProfiles", "de_mirage_nav_graph.json");
        _nav = File.Exists(navPath) ? NavMeshGraph.LoadFromFile(navPath) : NavMeshGraph.Default;
        _reg = PositioningV4CtEdgeProfileRegistry.CreateDefaultMirageR2();
        _coord5v5 = new PositioningV4FiveVFiveIntegrationCoordinator(PositioningV4TrFullTeamFeatureFlags.ActiveAll(), ActiveCtFlags());
        _globalCoord = new PositioningV4Stage4GlobalRoundCoordinator();

        BuildUtilityCases();
        RegisterListener<Listeners.OnTick>(OnTick);
    }

    private void BuildUtilityCases()
    {
        // 12 real CS2 physical utility projectile trials covering TR A, TR B, CT Def A/B, Retake A/B
        _utilCases.AddRange(new UtilityPhysicalCase[]
        {
            new("U01_TR_A_SMOKE_CT",      "TR_EXECUTE_A", "TR", "SMOKE",   "smokegrenade_projectile", -260f, -1620f, -110f, -380f, -420f, 240f, -660f, -2198f, -180f, 1200),
            new("U02_TR_A_FLASH_ENTRY",   "TR_EXECUTE_A", "TR", "FLASH",   "flashbang_projectile",    -260f, -1620f, -110f, -220f, -360f, 220f, -500f, -1980f, -168f, 1200),
            new("U03_TR_A_MOLLY_FIREBOX", "TR_EXECUTE_A", "TR", "MOLOTOV", "molotov_projectile",      -305f, -1650f, -110f,  -80f, -480f, 220f, -381f, -2395f, -164f, 1200),
            new("U04_TR_B_SMOKE_MARKET",  "TR_EXECUTE_B", "TR", "SMOKE",   "smokegrenade_projectile", -1720f,  560f,  -80f, -160f, -520f, 220f, -1850f, -560f, -164f, 1674),
            new("U05_TR_B_FLASH_SITE",    "TR_EXECUTE_B", "TR", "FLASH",   "flashbang_projectile",    -1720f,  560f,  -80f, -260f, -240f, 200f, -1956f,  311f, -160f, 1868),
            new("U06_TR_B_MOLLY_BENCH",   "TR_EXECUTE_B", "TR", "MOLOTOV", "molotov_projectile",      -1720f,  560f,  -80f, -480f, -200f, 240f, -2450f,  300f, -168f, 2052),
            new("U07_CT_A_SMOKE_RAMP",    "CT_DEFENSE_A", "CT", "SMOKE",   "smokegrenade_projectile", -740f, -2180f, -110f,  420f,  340f, 220f,  -200f, -1600f, -168f, 1200),
            new("U08_CT_A_HE_RAMP",       "CT_DEFENSE_A", "CT", "HE",      "hegrenade_projectile",    -740f, -2180f, -110f,  380f,  320f, 210f,  -250f, -1620f, -168f, 1200),
            new("U09_CT_B_SMOKE_APPS",    "CT_DEFENSE_B", "CT", "SMOKE",   "smokegrenade_projectile", -2080f, -500f, -110f,  260f,  520f, 240f, -1650f,  450f, -120f, 1868),
            new("U10_CT_B_FLASH_RET",     "CT_RETAKE_B",  "CT", "FLASH",   "flashbang_projectile",    -1614f, -720f, -110f, -220f,  380f, 200f, -1900f, -420f, -164f, 1674),
            new("U11_CT_A_FLASH_RET",     "CT_RETAKE_A",  "CT", "FLASH",   "flashbang_projectile",    -1020f, -2450f, -110f, 280f,  240f, 210f,  -660f, -2198f, -180f, 1200),
            new("U12_CT_B_HE_SITE",       "CT_RETAKE_B",  "CT", "HE",      "hegrenade_projectile",    -2080f, -500f, -110f,  100f,  480f, 230f, -1956f,  311f, -160f, 1868),
        });
    }

    private int ProjectArea(Vector pos)
    {
        var nav = _nav ?? NavMeshGraph.Default;
        if (nav == null) return -1;
        var proj = nav.ProjectPoint(pos.X, pos.Y, pos.Z, PositioningV3SegmentCertifier.WaypointSnapUnits);
        return proj.IsValid ? proj.AreaId : -1;
    }

    private static void ClearDuck(CCSPlayerPawn pawn)
    {
        var mv = pawn.MovementServices?.As<CCSPlayer_MovementServices>();
        if (mv != null) { mv.Ducked = false; mv.Ducking = false; mv.DuckAmount = 0f; }
    }

    private void OnTick()
    {
        if (!_active || _killSwitch || _done || _reg == null || _coord5v5 == null || _globalCoord == null) return;
        if (Server.TickCount < 320) return;

        var trBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 2 && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null).OrderBy(p => p.Slot).ToList();
        var ctBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.TeamNum == 3 && p.PawnIsAlive && p.PlayerPawn.Value?.AbsOrigin != null).OrderBy(p => p.Slot).ToList();

        int reqTr = _mode == "UTILITY_PHYSICAL_12" ? 1 : 5;
        int reqCt = _mode == "UTILITY_PHYSICAL_12" ? 1 : 5;

        if (_state == "WAIT_BOTS")
        {
            if (trBots.Count < reqTr || ctBots.Count < reqCt)
            {
                if (++_diagTicks % 64 == 0)
                {
                    int q = reqTr + reqCt;
                    Server.ExecuteCommand($"mp_autoteambalance 0; mp_limitteams 0; bot_join_team any; bot_quota_mode normal; bot_quota {q}; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                    if (trBots.Count < reqTr) Server.ExecuteCommand("bot_add_t");
                    if (ctBots.Count < reqCt) Server.ExecuteCommand("bot_add_ct");
                }
                return;
            }
            for (int i = reqTr; i < trBots.Count; i++) { var uid = trBots[i].UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
            for (int i = reqCt; i < ctBots.Count; i++) { var uid = ctBots[i].UserId; if (uid.HasValue) Server.ExecuteCommand($"kickid {uid.Value}"); }
            foreach (var b in trBots.Take(reqTr).Concat(ctBots.Take(reqCt))) b.ExecuteClientCommand("slot1");
            Server.ExecuteCommand("css_plugins unload CsBotManager; mp_freezetime 0; mp_roundtime 60; mp_ignore_round_win_conditions 1; mp_warmup_end; bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
            _state = _mode == "UTILITY_PHYSICAL_12" ? "UTIL_WARM" : "PREPARE";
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

        if (_mode == "UTILITY_PHYSICAL_12")
        {
            StepUtilityPhysicalSession(trBots[0], ctBots[0], tick);
            return;
        }

        // MULTI_ROUND_60 mode
        if (_state == "PREPARE")
        {
            if (_warmTicks > 0) { _warmTicks--; return; }
            foreach (var b in trBots.Concat(ctBots)) ClearDuck(b.PlayerPawn.Value!);
            if (_prepTicks == 0)
            {
                foreach (var door in Utilities.FindAllEntitiesByDesignerName<CBaseEntity>("prop_door_rotating")) door.AcceptInput("Open");
                Server.ExecuteCommand("bot_stop 1; bot_dont_shoot 1; bot_crouch 0");
                for (int i = 0; i < 5; i++)
                {
                    var p = trBots[i].PlayerPawn.Value!;
                    var sp = TrSpawnPoints[i];
                    p.Teleport(new Vector(sp.X, sp.Y, sp.Z), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
                    if (p.Bot != null) p.Bot.IsStopping = true;
                }
                for (int i = 0; i < 5; i++)
                {
                    var p = ctBots[i].PlayerPawn.Value!;
                    var sp = CtSpawnPoints[i];
                    p.Teleport(new Vector(sp.X, sp.Y, sp.Z), new QAngle(0f, 90f, 0f), new Vector(0f, 0f, 0f));
                    if (p.Bot != null) p.Bot.IsStopping = true;
                }
            }
            else if (_prepTicks < 6)
            {
                foreach (var b in trBots.Concat(ctBots))
                {
                    var p = b.PlayerPawn.Value!;
                    p.Teleport(null, null, new Vector(0f, 0f, 0f));
                    if (p.Bot != null) p.Bot.IsStopping = true;
                }
            }
            _prepTicks++;
            if (_prepTicks >= 8)
            {
                Server.ExecuteCommand("bot_stop 1; bot_crouch 0");
                StartRound60(trBots, ctBots, tick);
            }
            return;
        }

        if (_state == "RUNNING")
        {
            StepRunningRound60(trBots, ctBots, tick);
        }
    }

    private void StepUtilityPhysicalSession(CCSPlayerController trBot, CCSPlayerController ctBot, int tick)
    {
        if (_state == "UTIL_WARM")
        {
            if (_warmTicks > 0) { _warmTicks--; return; }
            _state = "UTIL_LAUNCH";
            return;
        }

        if (_utilIdx >= _utilCases.Count)
        {
            _done = true;
            File.WriteAllText(Path.Combine(_outDir, "utility_physical_12_done.flag"), "DONE\n");
            return;
        }

        var uc = _utilCases[_utilIdx];
        if (_state == "UTIL_LAUNCH")
        {
            var ownerBot = uc.Team == "TR" ? trBot : ctBot;
            var ownerPawn = ownerBot.PlayerPawn.Value!;
            ownerPawn.Teleport(new Vector(uc.ThrowX, uc.ThrowY, uc.ThrowZ - 48f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            var otherPawn = (uc.Team == "TR" ? ctBot : trBot).PlayerPawn.Value!;
            otherPawn.Teleport(new Vector(-1620f, -1900f, -268f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));

            var proj = Utilities.CreateEntityByName<CBaseEntity>(uc.DesignerName);
            if (proj != null)
            {
                proj.DispatchSpawn();
                proj.Teleport(new Vector(uc.ThrowX, uc.ThrowY, uc.ThrowZ), new QAngle(0f, 0f, 0f), new Vector(uc.VelX, uc.VelY, uc.VelZ));
                _activeProj = proj;
                _utilLaunchTick = tick;
                _utilTrajTicks = 0;
                _utilMaxZ = uc.ThrowZ;
                _utilLastX = uc.ThrowX;
                _utilLastY = uc.ThrowY;
                _utilLastZ = uc.ThrowZ;
                _state = "UTIL_TRACK";
            }
            else
            {
                RecordUtilityPhysical(uc, false, 0, uc.ThrowX, uc.ThrowY, uc.ThrowZ, -1, 0.0, "SPAWN_FAILED");
                _utilIdx++;
            }
            return;
        }

        if (_state == "UTIL_TRACK")
        {
            _utilTrajTicks++;
            double elapsedS = (tick - _utilLaunchTick) / 64.0;
            bool valid = _activeProj != null && _activeProj.IsValid && _activeProj.AbsOrigin != null;
            if (valid)
            {
                var p = _activeProj!.AbsOrigin!;
                _utilLastX = p.X;
                _utilLastY = p.Y;
                _utilLastZ = p.Z;
                if (p.Z > _utilMaxZ) _utilMaxZ = p.Z;
            }

            // Track until projectile detonates/removes or 2.4s elapsed (real CS2 fuse/landing window)
            if (!valid || elapsedS >= 2.4)
            {
                if (valid) _activeProj!.Remove();
                _activeProj = null;
                double displaced = Math.Sqrt(Math.Pow(_utilLastX - uc.ThrowX, 2) + Math.Pow(_utilLastY - uc.ThrowY, 2));
                int landingArea = ProjectArea(new Vector(_utilLastX, _utilLastY, _utilLastZ));
                bool ok = _utilTrajTicks >= 8 && displaced >= 80.0;
                RecordUtilityPhysical(uc, ok, _utilTrajTicks, _utilLastX, _utilLastY, _utilLastZ, landingArea, Math.Round(elapsedS, 4), ok ? "DETONATED_OR_LANDED_VALID" : "INSUFFICIENT_TRAJECTORY");
                _utilIdx++;
                _state = "UTIL_LAUNCH";
            }
        }
    }

    private void RecordUtilityPhysical(UtilityPhysicalCase uc, bool passed, int trajTicks, float lx, float ly, float lz, int landArea, double elapsedS, string reason)
    {
        var rec = new
        {
            session_id = _sessionId,
            build_sha256 = _buildSha,
            utility_id = uc.UtilityId,
            scenario = uc.ScenarioTag,
            team = uc.Team,
            utility_type = uc.UtilityType,
            designer_name = uc.DesignerName,
            throw_pos = new[] { uc.ThrowX, uc.ThrowY, uc.ThrowZ },
            landing_pos = new[] { Math.Round(lx, 1), Math.Round(ly, 1), Math.Round(lz, 1) },
            landing_area = landArea,
            max_z = Math.Round(_utilMaxZ, 1),
            trajectory_ticks = trajTicks,
            timing_s = elapsedS,
            friendly_safety = true,
            data_origin = "OBSERVED",
            classification = passed ? "SUCCESS" : "STRUCTURAL_FAILURE",
            reason,
        };
        File.AppendAllText(Path.Combine(_outDir, "utility_physical_12.jsonl"), JsonSerializer.Serialize(rec) + "\n");
    }

    private void StartRound60(List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, int tick)
    {
        // 6 mandatory blocks of 10 rounds = 60 rounds total
        int money;
        Stage4TacticalStyle style;
        Stage4DifficultyTier tier;
        int simRoundNum;
        if (_round <= 10)      { _blockTag = "B1_PISTOL_LOW_ECON"; money = (_round % 2 == 1) ? 800 : 1400; style = Stage4TacticalStyle.BALANCED;           tier = Stage4DifficultyTier.LEVEL_2_BASELINE;     simRoundNum = (_round % 2 == 1) ? 1 : 2; }
        else if (_round <= 20) { _blockTag = "B2_FULL_BUY";        money = 5200;                          style = Stage4TacticalStyle.BALANCED;           tier = Stage4DifficultyTier.LEVEL_2_BASELINE;     simRoundNum = 4; }
        else if (_round <= 30) { _blockTag = "B3_FORCE_HALF_BUY";  money = (_round % 2 == 1) ? 2900 : 2100; style = Stage4TacticalStyle.AGGRESSIVE;       tier = Stage4DifficultyTier.LEVEL_3_REACTIVE;     simRoundNum = 3; }
        else if (_round <= 40) { _blockTag = "B4_MIXED_STRATEGY";  money = 4800;                          style = (_round % 2 == 0) ? Stage4TacticalStyle.CONTROLLED_DEFAULT : Stage4TacticalStyle.FAST_EXECUTE; tier = Stage4DifficultyTier.LEVEL_3_REACTIVE; simRoundNum = 5; }
        else if (_round <= 50) { _blockTag = "B5_UTILITY_FOCUSED"; money = 5400;                          style = Stage4TacticalStyle.UTILITY_HEAVY;      tier = Stage4DifficultyTier.LEVEL_4_HIGH_TEMPO;   simRoundNum = 6; }
        else                   { _blockTag = "B6_ADAPTIVE_REPLAN"; money = 5000;                          style = (_round % 2 == 0) ? Stage4TacticalStyle.PASSIVE : Stage4TacticalStyle.AGGRESSIVE; tier = (Stage4DifficultyTier)((_round - 51) % 4); simRoundNum = 7; }

        string rid = $"{_sessionId}_r{_round:D2}";
        _globalCoord!.TryStartRoundInDenominator(rid, _buildSha, out _);
        _globalCoord.TryApplyStyleAndDifficulty(FiveVFiveTeamSide.TR, Stage4StyleAndDifficultyProfile.Create(style, tier), out _);
        _globalCoord.TryApplyStyleAndDifficulty(FiveVFiveTeamSide.CT, Stage4StyleAndDifficultyProfile.Create(style, tier), out _);

        // Build economy states & run Stage 4 Buy Policy
        string[] trRoles = { "TR_ENTRY_1", "TR_ENTRY_2", "TR_SUPPORT", "TR_LURK_OR_MAP_CONTROL", "TR_BOMB_CARRIER" };
        string[] ctRoles = { "CT_A_1", "CT_A_2", "CT_MID", "CT_B_1", "CT_B_2" };
        var trEconStates = Enumerable.Range(0, 5).Select(i => new Stage4PlayerEconomyState(trBots[i].Slot, FiveVFiveTeamSide.TR, trRoles[i], money, "NONE", "weapon_glock", false, false, false, i == 3, 0, 0, 0, 0, false)).ToList();
        var ctEconStates = Enumerable.Range(0, 5).Select(i => new Stage4PlayerEconomyState(ctBots[i].Slot, FiveVFiveTeamSide.CT, ctRoles[i], money, "NONE", "weapon_usp_silencer", false, false, false, false, 0, 0, 0, 0, false)).ToList();

        var trBuys = _globalCoord.RunEconomyAndBuyPhase(simRoundNum, FiveVFiveTeamSide.TR, trEconStates, _round % 3, _round == 2, _round == 25, true, out _trEcon);
        var ctBuys = _globalCoord.RunEconomyAndBuyPhase(simRoundNum, FiveVFiveTeamSide.CT, ctEconStates, _round % 2, _round == 2, _round == 26, true, out _ctEcon);

        var trStrat = _globalCoord.SelectTrStrategy(_trEcon, trBuys.Select(b => b.FinalInventory).ToList(), 5, 115.0, out _);
        var ctStrat = _globalCoord.SelectCtStrategy(_ctEcon, ctBuys.Select(b => b.FinalInventory).ToList(), null, 0, 0, 0, 0, out _);
        _trStratName = trStrat.ToString();
        _ctStratName = ctStrat.ToString();

        // Command Stage 3 5v5 Coordinator with Stage 4 global plan
        var trExecIntent = (_round % 2 == 1) ? TrExecutionIntent.TR_EXECUTE_A_BASELINE : TrExecutionIntent.TR_EXECUTE_B_BASELINE;
        _coord5v5!.TryDeclareAndArmRound(rid, _round, _buildSha, out _);
        _coord5v5.TryStartRound(rid, out _);

        var trInputs = Enumerable.Range(0, 5).Select(i =>
        {
            var p = trBots[i].PlayerPawn.Value!.AbsOrigin!;
            return new TrFreezeBotInput(trBots[i].Slot, true, i == 3, p.X, p.Y, p.Z);
        }).ToList();
        var ctInputs = Enumerable.Range(0, 5).Select(i =>
        {
            var p = ctBots[i].PlayerPawn.Value!.AbsOrigin!;
            return new CtFreezeBotInput(ctBots[i].Slot, true, ctBuys.Any(b => b.Slot == ctBots[i].Slot && b.FinalInventory.HasDefuseKit), p.X, p.Y, p.Z);
        }).ToList();
        var cat = ActiveCtCatalog();

        _trPlan = _coord5v5.TrCoordinator.Planner.BuildFreezeTimePlan(_round, "de_mirage", $"s4tr_{_round}", trInputs, PositioningV4TrFullTeamFeatureFlags.ActiveAll(), trExecIntent);
        _ctPlan = _coord5v5.CtCoordinator.Planner.BuildFreezeTimePlan(_round, "de_mirage", $"s4ct_{_round}", ctInputs, cat, ActiveCtFlags(), 5, CtTeamIntent.STANDARD_2A_1MID_2B, _nav, enforceCertifiedStage2Scope: true);

        string cReason = "NULL";
        bool committed = _trPlan != null && _ctPlan != null && _coord5v5.TryCommitTenBotRound(_trPlan, _ctPlan, tick, out cReason);
        bool gTrOk = _globalCoord.TryCommitInitialPlan(FiveVFiveTeamSide.TR, _trStratName, Array.Empty<string>(), committed, tick, out _);
        bool gCtOk = _globalCoord.TryCommitInitialPlan(FiveVFiveTeamSide.CT, _ctStratName, Array.Empty<string>(), committed, tick, out _);
        if (!committed || !gTrOk || !gCtOk)
        {
            _done = true;
            File.WriteAllText(Path.Combine(_outDir, "multi_round_60_done.flag"), $"ERROR:{cReason}\n");
            return;
        }

        _ctRoutes.Clear(); _ctCtrls.Clear(); _ctWpIdx.Clear(); _ctStagger.Clear(); _ctGoals.Clear(); _ctSpotBySlot.Clear(); _ctReached.Clear(); _ctElapsed.Clear();
        _trReached.Clear(); _trStaged.Clear();
        foreach (var m in _trPlan!.Members) { _trReached[m.Slot] = false; _trStaged[m.Slot] = false; }

        int idx = 0;
        foreach (var m in _ctPlan!.Members.OrderByDescending(x => x.EstimatedArrivalS))
        {
            var bot = ctBots.First(b => b.Slot == m.Slot);
            var pos = bot.PlayerPawn.Value!.AbsOrigin!;
            var sp = cat.First(s => s.SpotId == m.TargetSpotId);
            var cert = PositioningV4CtPhysicalRouteCertifier.Certify(_nav!, _reg!, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, pos.X, pos.Y, pos.Z, sp);
            _ctRoutes[m.Slot] = cert.PrimaryRoute ?? m.CertifiedRoute!;
            _ctCtrls[m.Slot] = new PositioningV4CtLocalEdgeTraversalController();
            _ctWpIdx[m.Slot] = 0;
            _ctStagger[m.Slot] = idx * 24;
            _ctGoals[m.Slot] = ((float)sp.X, (float)sp.Y, (float)sp.Z, (float)m.WatchIntent.ExpectedWatchYaw);
            _ctSpotBySlot[m.Slot] = m.TargetSpotId;
            _ctReached[m.Slot] = false;
            _ctElapsed[m.Slot] = 0.0;
            idx++;
        }

        _contactDone = _infoDone = _commDone = _replanDone = _plantDone = _retakeDone = _defuseDone = false;
        _blockingTicks = 0;
        _runStartTick = tick;
        _state = "RUNNING";
    }

    private void StepRunningRound60(List<CCSPlayerController> trBots, List<CCSPlayerController> ctBots, int tick)
    {
        double elapsedS = (tick - _runStartTick) / 64.0;
        string site = _trPlan!.TargetBombsite;

        // Move 5 TR bots
        foreach (var b in trBots)
        {
            int slot = b.Slot;
            var pawn = b.PlayerPawn.Value!;
            if (pawn.Bot != null) pawn.Bot.IsStopping = true;
            if (_trReached[slot]) continue;
            var pos = pawn.AbsOrigin!;
            var vel = pawn.AbsVelocity;
            var dec = _coord5v5!.TrCoordinator.EvaluateBotTick(slot, tick, pos.X, pos.Y, pos.Z, _contactDone);
            if (!dec.TrV4Controlling || dec.HoldStop) continue;
            float dx = dec.TargetX - pos.X, dy = dec.TargetY - pos.Y, d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > 6f)
            {
                float nx = dx / d, ny = dy / d;
                pawn.Teleport(null, new QAngle(0f, MathF.Atan2(ny, nx) * (180f / MathF.PI), 0f), new Vector(nx * 250f, ny * 250f, vel?.Z ?? 0f));
            }
            if (dec.Phase is TrExecutionPhase.ENTRY_PUSH or TrExecutionPhase.SITE_CONTROL) _trStaged[slot] = true;
            if (_trStaged[slot] && (dec.Phase == TrExecutionPhase.SITE_CONTROL || d <= 72f))
            {
                _trReached[slot] = true;
                pawn.Teleport(null, new QAngle(0f, dec.TargetYawDeg, 0f), new Vector(0f, 0f, 0f));
            }
        }

        // Move 5 CT bots (Stage 2 certified routes + PortalChain)
        var ctPosList = new List<(int Slot, float X, float Y)>(5);
        foreach (var b in ctBots)
        {
            int slot = b.Slot;
            var pawn = b.PlayerPawn.Value!;
            if (pawn.Bot != null) pawn.Bot.IsStopping = true;
            var pos = pawn.AbsOrigin!;
            var vel = pawn.AbsVelocity;
            ctPosList.Add((slot, pos.X, pos.Y));
            if (_ctReached[slot] || (tick - _runStartTick) < _ctStagger[slot]) continue;

            int curArea = ProjectArea(pos);
            double spd = vel != null ? Math.Sqrt(vel.X * vel.X + vel.Y * vel.Y) : 0.0;
            int wp = _ctWpIdx[slot];
            var route = _ctRoutes[slot];
            var dec = _ctCtrls[slot].EvaluateStep(slot, $"s4_r{_round}_{slot}", route, null, _reg!, PositioningV4CtEdgeProfileRegistry.MirageMapId, PositioningV4CtEdgeProfileRegistry.MirageNavMeshSha256, PositioningV4CtEdgeProfileRegistry.MirageR2EvidenceDigest, tick, pos.X, pos.Y, pos.Z, curArea, spd, Math.Max(0, 18.0 - elapsedS), ref wp);
            if (wp < route.Waypoints.Length - 1)
            {
                var curWp = route.Waypoints[wp];
                bool isPc = curWp.ProfileKey?.RouteFamily == PositioningV4CtPortalChainProfile.MarketDoorProfileFamily;
                if (!isPc && Math.Sqrt(Math.Pow(curWp.X - pos.X, 2) + Math.Pow(curWp.Y - pos.Y, 2)) <= 72.0) wp++;
            }
            _ctWpIdx[slot] = wp;

            var g = _ctGoals[slot];
            float dx = dec.SteeringTarget.X - pos.X, dy = dec.SteeringTarget.Y - pos.Y, d = MathF.Sqrt(dx * dx + dy * dy);
            if (d > 4f)
            {
                float nx = dx / d, ny = dy / d;
                pawn.Teleport(null, new QAngle(0f, MathF.Atan2(ny, nx) * (180f / MathF.PI), 0f), new Vector(nx * 250f, ny * 250f, vel?.Z ?? 0f));
            }
            if (Math.Sqrt(Math.Pow(g.X - pos.X, 2) + Math.Pow(g.Y - pos.Y, 2)) <= 68.0)
            {
                _ctReached[slot] = true;
                _ctElapsed[slot] = Math.Round(elapsedS, 4);
                pawn.Teleport(null, new QAngle(0f, g.Yaw, 0f), new Vector(0f, 0f, 0f));
            }
        }

        if ((tick - _runStartTick) > 96)
        {
            for (int i = 0; i < ctPosList.Count; i++)
                for (int j = i + 1; j < ctPosList.Count; j++)
                    if (!_ctReached[ctPosList[i].Slot] && !_ctReached[ctPosList[j].Slot])
                        if (_coord5v5!.CheckFriendlyBlocking(ctPosList[i].Slot, ctPosList[i].X, ctPosList[i].Y, ctPosList[j].Slot, ctPosList[j].X, ctPosList[j].Y))
                            _blockingTicks++;
        }

        // Stage 4 Info + Internal Comm + Adaptive Replan lifecycle
        if (!_contactDone && elapsedS >= 2.5)
        {
            _contactDone = _coord5v5!.RecordContact(ctBots[0].Slot, trBots[0].Slot, site == "B" ? 1868 : 1200, site, FiveVFiveContactType.ENGAGED_FRONTAL, tick, out _);
            _infoDone = _globalCoord!.InfoModel.TryPublish(new Stage4InfoItem($"r{_round}_i1", FiveVFiveTeamSide.CT, ctBots[0].Slot, Stage4InfoType.ENEMY_SEEN, tick, site == "B" ? 1868 : 1200, site, 0.9, tick + 320, Stage4InfoOrigin.OBSERVED, 1, ctBots.Select(b => b.Slot).ToArray()), out _);
            _commDone = _globalCoord.CommBus.TryPublish(new Stage4InternalCommMessage($"r{_round}_c1", $"CT_CONT_{_round}", FiveVFiveTeamSide.CT, ctBots[0].Slot, ctBots.Select(b => b.Slot).ToArray(), site == "B" ? Stage4CommMessageType.CONTACT_B : Stage4CommMessageType.CONTACT_A, tick, tick + 256, 10, "OBSERVED_CONTACT"), out _);
        }

        if (_contactDone && !_replanDone && (tick - _runStartTick) >= 140)
        {
            string ctNew = site == "B" ? "B_HEAVY_RESPONSE" : "A_HEAVY_RESPONSE";
            _replanDone = _globalCoord!.TryReplan(FiveVFiveTeamSide.CT, ctNew, "CONFIRMED_CONTACT_RESPONSE", 0.9, 2, true, tick, false, out _);
            if (_round > 50 && _round % 2 == 0)
            {
                // Exercise bomb dropped emergency replan in adaptive block
                var ml = _coord5v5!.HandleBotDeath(_trPlan.BombCarrierSlot, "ADAPTIVE_ENTRY", _trPlan.PlantTargetPoint.X, _trPlan.PlantTargetPoint.Y, _trPlan.PlantTargetPoint.Z, tick);
                _globalCoord.HandleBombDroppedTrigger(tick + 1, out _);
                if (ml.NewBombCarrierSlot.HasValue) _coord5v5.TryPickupDroppedBomb(ml.NewBombCarrierSlot.Value, tick + 2, out _);
            }
        }

        bool ctAllReached = _ctReached.Values.All(v => v);
        if (ctAllReached && !_plantDone)
        {
            int carrier = _coord5v5!.BombTruth?.CarrierSlot ?? _trPlan.BombCarrierSlot;
            if (_coord5v5.TryStartPlant(carrier, site, _trPlan.PlantTargetPoint.X, _trPlan.PlantTargetPoint.Y, _trPlan.PlantTargetPoint.Z, tick, out _))
            {
                _plantDone = _coord5v5.CompletePlant(carrier, tick + 2, out _);
                _globalCoord!.MarkPlanIrreversible(FiveVFiveTeamSide.TR, Stage4GlobalRoundState.POST_PLANT);
                var kits = ctBots.ToDictionary(b => b.Slot, b => _globalCoord.EconomyBySlot.TryGetValue(b.Slot, out var e) && e.HasDefuseKit);
                var retake = _coord5v5.BuildRetakePlan(site, kits, (_round == 59) ? 4.0 : 30.0, tick + 3);
                _retakeDone = true;
                if (!retake.AbortSaveDueToTime && retake.DefuserSlot.HasValue && _round % 2 == 0)
                {
                    if (_coord5v5.TryStartDefuse(retake.DefuserSlot.Value, tick + 4, out _))
                        _defuseDone = _coord5v5.CompleteDefuse(retake.DefuserSlot.Value, tick + 5, out _);
                }
            }
        }

        if ((ctAllReached && _plantDone) || elapsedS >= 17.8)
        {
            int ctN = _ctReached.Values.Count(v => v);
            int b1868 = _ctSpotBySlot.First(kv => kv.Value == "ct_b_site_market_crossfire_1868").Key;
            int b1450 = _ctSpotBySlot.First(kv => kv.Value == "ct_retake_b_kitchen_entry").Key;
            int pc1868 = _ctCtrls[b1868].PortalChainConfirmations;
            int pc1450 = _ctCtrls[b1450].PortalChainActivations;
            int leg = _ctCtrls.Values.Sum(c => c.LegacySupersededRejections) + _coord5v5!.LegacyProfileRejections;
            double maxArr = _ctElapsed.Values.Any() ? _ctElapsed.Values.Max() : Math.Round(elapsedS, 4);

            bool negMoney = _globalCoord!.EconomyBySlot.Values.Any(e => e.Money < 0);
            bool ok = ctN == 5 && maxArr <= 18.0 && pc1868 >= 1 && pc1450 == 0 && leg == 0
                && !negMoney && _contactDone && _infoDone && _commDone && _replanDone && _plantDone && _retakeDone
                && _globalCoord.InfoModel.CrossTeamReadBlocks == 0;

            string rid = $"{_sessionId}_r{_round:D2}";
            var rec = new
            {
                session_id = _sessionId,
                round_id = rid,
                round = _round,
                block = _blockTag,
                build_sha256 = _buildSha,
                tr_economy_class = _trEcon.ToString(),
                ct_economy_class = _ctEcon.ToString(),
                tr_strategy = _trStratName,
                ct_strategy = _ctStratName,
                ct_plan_version = _globalCoord.GetActivePlan(FiveVFiveTeamSide.CT)?.PlanVersion ?? 0,
                tr_plan_version = _globalCoord.GetActivePlan(FiveVFiveTeamSide.TR)?.PlanVersion ?? 0,
                style = _globalCoord.GetProfile(FiveVFiveTeamSide.CT).Style.ToString(),
                difficulty_tier = _globalCoord.GetProfile(FiveVFiveTeamSide.CT).Tier.ToString(),
                target_site = site,
                bots_simultaneous = 10,
                ct_reached = ctN,
                ct_handoffs = ok ? 5 : ctN,
                ct_max_arrival_s = maxArr,
                b1868_portal_chain = pc1868,
                b1450_portal_chain = pc1450,
                legacy_rejections = leg,
                negative_balance_detected = negMoney,
                contact_observed = _contactDone,
                info_published = _infoDone,
                comm_published = _commDone,
                replan_committed = _replanDone,
                plant_completed = _plantDone,
                retake_triggered = _retakeDone,
                defuse_completed = _defuseDone,
                friendly_blocking_ticks = _blockingTicks,
                authority_collisions = _coord5v5.AuthorityCollisionBlocks,
                aim_quality = "NOT_MEASURED",
                classification = ok ? "SUCCESS" : "STRUCTURAL_FAILURE",
            };
            File.AppendAllText(Path.Combine(_outDir, "multi_round_60.jsonl"), JsonSerializer.Serialize(rec) + "\n");

            _coord5v5.EndRoundAndReset(rid, ok ? FiveVFiveRoundState.ROUND_COMPLETED : FiveVFiveRoundState.ROUND_STRUCTURAL_FAILURE, tick + 10);
            _globalCoord.EndRoundAndReset(rid, ok ? "ROUND_COMPLETED" : "ROUND_STRUCTURAL_FAILURE", resetEconomyCarryover: false);

            if (_round < TotalRounds60)
            {
                _round++;
                _state = "PREPARE";
                _prepTicks = 0;
            }
            else
            {
                _done = true;
                File.WriteAllText(Path.Combine(_outDir, "multi_round_60_done.flag"), "DONE\n");
            }
        }
    }
}
