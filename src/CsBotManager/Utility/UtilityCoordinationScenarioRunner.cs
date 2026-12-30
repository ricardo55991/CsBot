using System.Text.Json;
using BotControllerApi;
using CounterStrikeSharp.API;
using CounterStrikeSharp.API.Core;
using CounterStrikeSharp.API.Modules.Utils;
using CsBotManager.Domain;
using CsBotManager.Serialization;

namespace CsBotManager.Utility;

public sealed class ScenarioExecutionResult
{
    public string ScenarioId { get; set; } = string.Empty;
    public string Description { get; set; } = string.Empty;
    public bool Passed { get; set; }
    public string Summary { get; set; } = string.Empty;
    public string? LineupId { get; set; }
    public int ThrowerSlot { get; set; } = -1;
    public bool TaskEnqueued { get; set; }
    public bool ArrivedAtStandSpot { get; set; }
    public bool ThrowConfirmed { get; set; }
    public bool DetonationConfirmed { get; set; }
    public bool TacticalEffectVerified { get; set; }
    public string TacticalEffectDetail { get; set; } = string.Empty;
    public int AlliesBlindedCount { get; set; }
    public float MaxAllyBlindDuration { get; set; }
    public bool AuthorityRestored { get; set; }
    public bool WeaponRestored { get; set; }
    public bool IsReplayingAtEnd { get; set; }
    public float OriginDriftDuringThrow { get; set; }
    public float ContinuityMovedUnits { get; set; }
    public long MlMoveIntentsDeltaAfterThrow { get; set; }
    public string? CancelCategory { get; set; }
    public string? CancelDetail { get; set; }
    public bool? PreventiveUnsafeBlocked { get; set; }
    public string? PreventiveBlockReason { get; set; }
    public bool NonDefuserSelectedForC4Smoke { get; set; }
    public float DurationSeconds { get; set; }
    public string DataNature { get; set; } = "REAL";
}

/// <summary>
/// Executor automatizado dos 8 cenários integrados da Frente 4 no servidor CS2 real.
/// Ativado exclusivamente via flag E:\CS2_AI_Server\debug_logs\utility_scenarios_request.flag.
/// O setup inicial posiciona os atores uma única vez; toda a navegação, estabilização, arremesso,
/// detonação, segurança de flash, cancelamento por combate e retomada do MLMOVE rodam 100% pelo pipeline de produção.
/// </summary>
public sealed partial class UtilityCoordinationScenarioRunner
{
    public const string FlagPath = @"E:\CS2_AI_Server\debug_logs\utility_scenarios_request.flag";
    public const string DoneFlagPath = @"E:\CS2_AI_Server\debug_logs\utility_scenarios_done.flag";

    private sealed record ScenarioStep(string Id, string Description, string? PrimaryLineupId, CsTeam Side);

    private readonly CsBotManagerPlugin _plugin;
    private readonly MapProfileManager _mapProfileManager;
    private readonly BotLocomotionDriver _locomotionDriver;
    private readonly Queue<ScenarioStep> _queue = new();
    private readonly List<ScenarioExecutionResult> _results = new();

    private ScenarioStep? _current;
    private ScenarioExecutionResult? _currentResult;
    private string _activeTaskId = string.Empty;
    private int _actorSlot = -1;
    private int _secondarySlot = -1;
    private float _scenarioStartedAt;
    private float _phaseStartedAt;
    private bool _enqueued;
    private bool _started;
    private bool _finished;
    private bool _waitEnemyRevealDone;
    private long _mlMoveAppliedAtStart;
    private float _throwConfirmTime = -1f;
    private float _lastDetonateTime = -1f;

    public bool IsActive => _started && !_finished;

    public UtilityCoordinationScenarioRunner(
        CsBotManagerPlugin plugin,
        MapProfileManager mapProfileManager,
        BotLocomotionDriver locomotionDriver)
    {
        _plugin = plugin;
        _mapProfileManager = mapProfileManager;
        _locomotionDriver = locomotionDriver;
    }

    private bool _functionalGapsMode;
    private bool _defuseCtBMode;
    private readonly List<object> _functionalGapRecords = new();
    private readonly List<object> _defuseCtBRecords = new();
    private readonly HashSet<int> _parkedScenarioSlots = new();

    private void PublishParkedScenarioHolds(float now)
    {
        if (_parkedScenarioSlots.Count == 0) return;
        int tick = Server.TickCount;
        foreach (int slot in _parkedScenarioSlots)
        {
            var p = Utilities.GetPlayerFromSlot(slot);
            if (p == null || !p.IsValid || !p.PawnIsAlive) continue;
            var pawn = p.PlayerPawn.Value;
            if (pawn?.Bot != null) pawn.Bot.IsStopping = true;
            _locomotionDriver.Arbitrator.PublishIntent(new MovementIntent
            {
                BotSlot = slot,
                BotName = p.PlayerName ?? $"slot_{slot}",
                GameTick = tick,
                CurrentTime = now,
                Source = MovementIntentSource.RoundLifecycle,
                Kind = MovementCommandKind.HoldStop,
                Reason = "ScenarioHarnessParkedHold",
                ExpiresAtTime = now + 0.05f,
                UseUsercmdVelocity = true,
                ForwardMove = 0f,
                SideMove = 0f,
                Buttons = 0UL,
                IsStopping = true,
                IsHoldAuthorized = true,
                ExpectedMovement = false,
                WaitDurationSeconds = 0.05f
            });
        }
    }

    private void ApplyOnlyScenarioFilterIfRequested(string flagContent)
    {
        const string marker = ":ONLY=";
        int idx = flagContent.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0) return;
        string targetId = flagContent[(idx + marker.Length)..].Trim();
        if (string.IsNullOrEmpty(targetId)) return;
        var filtered = _queue.Where(s => string.Equals(s.Id, targetId, StringComparison.OrdinalIgnoreCase)).ToList();
        _queue.Clear();
        foreach (var s in filtered) _queue.Enqueue(s);
    }

    public bool TryStartIfFlagPresent()
    {
        if (_started || !File.Exists(FlagPath)) return false;

        string flagContent = string.Empty;
        try { flagContent = File.ReadAllText(FlagPath).Trim(); } catch { }
        _functionalGapsMode = flagContent.Contains("FUNCTIONAL_GAPS", StringComparison.OrdinalIgnoreCase);
        _melhoriasPro2Mode = flagContent.Contains("MELHORIASPRO2_SCENARIOS", StringComparison.OrdinalIgnoreCase);
        _residualClosureMode = flagContent.Contains("RESIDUAL_CLOSURE_PROBE", StringComparison.OrdinalIgnoreCase);
        _defuseCtBMode = flagContent.Contains("DEFUSE_CTB_SUITE", StringComparison.OrdinalIgnoreCase);
        _v3Block2Mode = flagContent.Contains("V3_BLOCK2_SUITE", StringComparison.OrdinalIgnoreCase);
        _v3Block3Mode = flagContent.Contains("V3_BLOCK3_SUITE", StringComparison.OrdinalIgnoreCase);
        _postLoopClosureMode = flagContent.Contains("POST_LOOP_CLOSURE_SUITE", StringComparison.OrdinalIgnoreCase);
        _aimAbMode = flagContent.Contains("AIM_AB_SUITE", StringComparison.OrdinalIgnoreCase);
        _utilCatwalkMode = flagContent.Contains("UTILITY_AND_CATWALK_SUITE", StringComparison.OrdinalIgnoreCase);
        _wave4FlashMode = flagContent.Contains("WAVE4_FLASH_SUITE", StringComparison.OrdinalIgnoreCase);
        _wave4_1ResidualMode = flagContent.Contains("WAVE4_1_RESIDUAL_SUITE", StringComparison.OrdinalIgnoreCase);
        _wave4_2FunctionalMode = flagContent.Contains("WAVE4_2_FUNCTIONAL_SUITE", StringComparison.OrdinalIgnoreCase);
        _wave4_3NavigationMode = flagContent.Contains("WAVE4_3_NAVIGATION_SUITE", StringComparison.OrdinalIgnoreCase);
        _wave4_4PortalMode = flagContent.Contains("WAVE4_4_PORTAL_SUITE", StringComparison.OrdinalIgnoreCase);
        _postWave5TrV4Mode = flagContent.Contains("POST_WAVE5_TR_V4_SUITE", StringComparison.OrdinalIgnoreCase);
        _block1Mov01Mode = flagContent.Contains("BLOCK1_MOV01_SUITE", StringComparison.OrdinalIgnoreCase);
        _block2Tr02Mode = flagContent.Contains("BLOCK2_TR02_SUITE", StringComparison.OrdinalIgnoreCase);
        _block3Ct01Mode = flagContent.Contains("BLOCK3_CT01_SUITE", StringComparison.OrdinalIgnoreCase);
        _block4UtilityMode = flagContent.Contains("BLOCK4_UTILITY_SUITE", StringComparison.OrdinalIgnoreCase);
        _p1Tr04Mov01Mode = flagContent.Contains("P1_TR04_MOV01_SUITE", StringComparison.OrdinalIgnoreCase);
        _preHomologationMode = flagContent.Contains("PREHOMOLOGATION_RESIDUAL_SUITE", StringComparison.OrdinalIgnoreCase);

        _started = true;
        _finished = false;
        _results.Clear();
        _functionalGapRecords.Clear();
        _mp2DetailedRecords.Clear();
        _rcDetailedRecords.Clear();
        _defuseCtBRecords.Clear();
        _v3Block2Records.Clear();
        _v3Block3Records.Clear();
        _plcRecords.Clear();
        _cauRecords.Clear();
        _w4fRecords.Clear();
        _w41Records.Clear();
        _w42Records.Clear();
        _w43Records.Clear();
        _w44Records.Clear();
        _b1Records.Clear();
        _queue.Clear();

        _locomotionDriver.LineupCatalog.LoadFromJsonFile(
            Path.Combine(_plugin.ModuleDirectory, "MapProfiles", "de_mirage_lineups.json"));

        if (_preHomologationMode)
        {
            _phRecords.Clear();
            EnqueuePreHomologationResidualSuite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartPreHomologationResidualSuite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite PREHOMOLOGATION_RESIDUAL_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_p1Tr04Mov01Mode)
        {
            _p1Records.Clear();
            EnqueueP1Tr04Mov01Suite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartP1Tr04Mov01Suite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite P1_TR04_MOV01_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_block4UtilityMode)
        {
            _b4Records.Clear();
            EnqueueBlock4UtilitySuite();
            ApplyOnlyScenarioFilterIfRequested(flagContent);
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartBlock4UtilitySuite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite BLOCK4_UTILITY_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_block3Ct01Mode)
        {
            _b3Records.Clear();
            EnqueueBlock3Ct01Suite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartBlock3Ct01Suite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite BLOCK3_CT01_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_block2Tr02Mode)
        {
            _b2Records.Clear();
            EnqueueBlock2Tr02Suite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartBlock2Tr02Suite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite BLOCK2_TR02_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_block1Mov01Mode)
        {
            EnqueueBlock1Mov01Suite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartBlock1Mov01Suite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite BLOCK1_MOV01_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_postWave5TrV4Mode)
        {
            EnqueuePostWave5TrV4Suite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartPostWave5TrV4Suite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite POST_WAVE5_TR_V4_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_wave4_4PortalMode)
        {
            EnqueueWave4_4PortalSuite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartWave4_4PortalSuite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite WAVE4_4_PORTAL_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_wave4_3NavigationMode)
        {
            EnqueueWave4_3NavigationSuite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartWave4_3NavigationSuite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite WAVE4_3_NAVIGATION_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_wave4_2FunctionalMode)
        {
            EnqueueWave4_2FunctionalSuite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartWave4_2FunctionalSuite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite WAVE4_2_FUNCTIONAL_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_wave4_1ResidualMode)
        {
            EnqueueWave4_1ResidualSuite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartWave4_1ResidualSuite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite WAVE4_1_RESIDUAL_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_wave4FlashMode)
        {
            EnqueueWave4FlashSuite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartWave4FlashSuite");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite WAVE4_FLASH_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_aimAbMode || _utilCatwalkMode)
        {
            if (_aimAbMode) EnqueueAimAbSuite();
            else EnqueueUtilityAndCatwalkSuite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartCompetitiveAimUtility");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ResetMetrics();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_crouch 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite {(_aimAbMode ? "AIM_AB_SUITE" : "UTILITY_AND_CATWALK_SUITE")} ({_queue.Count} cenarios).");
            return true;
        }

        if (_postLoopClosureMode)
        {
            EnqueuePostLoopClosureSuite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartPostLoopClosure");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite POST_LOOP_CLOSURE_SUITE ({_queue.Count} cenarios fisicos CS2).");
            return true;
        }

        if (_v3Block3Mode)
        {
            EnqueueV3Block3Suite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartV3Block3");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite V3_BLOCK3_SUITE ({_queue.Count} cenarios reais CS2).");
            return true;
        }

        if (_v3Block2Mode)
        {
            EnqueueV3Block2Suite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartV3Block2");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite V3_BLOCK2_SUITE ({_queue.Count} cenarios reais CS2).");
            return true;
        }

        if (_defuseCtBMode)
        {
            EnqueueDefuseCtBSuite();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartDefuseCtB");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite DEFUSE_CTB_SUITE ({_queue.Count} cenarios reais CS2, MLMOVE ON).");
            return true;
        }

        if (_residualClosureMode)
        {
            EnqueueResidualClosureProbe();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartResidualClosure");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado RESIDUAL_CLOSURE_PROBE ({_queue.Count} testes fisicos Gate A/B, MLMOVE ON).");
            return true;
        }

        if (_melhoriasPro2Mode)
        {
            EnqueueMelhoriasPro2Scenarios();
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartMelhoriasPro2");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite MELHORIASPRO2_SCENARIOS ({_queue.Count} cenarios controlados reais CS2, MLMOVE ON).");
            return true;
        }

        if (_functionalGapsMode)
        {
            EnqueueFunctionalGapsScenarios();
            ApplyOnlyScenarioFilterIfRequested(flagContent);
            try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
            try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
            _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartFunctionalGaps");
            _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
            Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 0; mp_buy_anywhere 1; mp_buytime 9999;");
            Server.PrintToConsole($"[UtilityScenarios] Iniciado suite FUNCTIONAL_GAPS ({_queue.Count} cenarios reais CS2, MLMOVE ON).");
            return true;
        }

        _queue.Enqueue(new ScenarioStep("1_ExecuteTR_A", "Execução TR A (smoke CT/Ticket validada)", "tr_a_ct_smoke_from_ramp_staging", CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("2_ExecuteTR_B", "Execução TR B (smoke Mercado / utilitária B validada)", "tr_b_market_smoke_from_apps", CsTeam.Terrorist));
        _queue.Enqueue(new ScenarioStep("3_DefenseCT_A", "Defesa CT A (smoke Caverna ou molotov Caverna validada)", "ct_a_caverna_smoke_from_site", CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("4_DefenseCT_B", "Defesa CT B (molotov/smoke Apps B validada)", "ct_b_apps_molotov_from_short", CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("5_Retake_SmokeC4", "Retake CT com smoke na C4 sem interromper defuser", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("6_SimulatedHumanEntry_FlashSync", "Humano Entry simulado: bloqueio preventivo inseguro + aprovação segura", null, CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("7_CombatCancellation", "Cancelamento legítimo de utilitária por combate real", "ct_a_caverna_smoke_from_site", CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("8_MlMoveResumptionPostThrow", "Retomada física do MLMOVE após arremesso real", "ct_a_caverna_smoke_from_site", CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("9_DefenseCT_A_Molotov", "Defesa CT A (molotov Caverna pitch=+6 corrigido sem teleporte)", "ct_a_caverna_molotov_from_underpalace", CsTeam.CounterTerrorist));
        _queue.Enqueue(new ScenarioStep("10_DefenseCT_B_Smoke", "Defesa CT B (smoke Tapete B sem Van e sem teleporte)", "ct_b_apps_smoke_from_van", CsTeam.CounterTerrorist));

        try { if (File.Exists(DoneFlagPath)) File.Delete(DoneFlagPath); } catch { }
        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }
        _locomotionDriver.UtilityThrowCoordinator.CancelAll("StartScenarios");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        Server.ExecuteCommand("bot_stop 0; bot_zombie 0; bot_dont_shoot 1; mp_ignore_round_win_conditions 1; sv_infinite_ammo 1;");
        Server.PrintToConsole("[UtilityScenarios] Iniciado suite de 8 cenarios (MLMOVE ON, zero teleporte em execucao).");
        return true;
    }

    public void OnTick(float now)
    {
        if (!IsActive) return;

        if (_current == null)
        {
            if (_queue.Count == 0)
            {
                FinishAndExport();
                return;
            }
            BeginNextScenario(_queue.Dequeue(), now);
            return;
        }

        if (_currentResult == null) return;
        PublishParkedScenarioHolds(now);
        float elapsed = now - _scenarioStartedAt;

        if (_preHomologationMode)
        {
            TickPreHomologationScenario(_current, now, elapsed);
            return;
        }
        if (_p1Tr04Mov01Mode)
        {
            TickP1Tr04Mov01Scenario(_current, now, elapsed);
            return;
        }
        if (_block4UtilityMode)
        {
            TickBlock4UtilityScenario(_current, now, elapsed);
            return;
        }
        if (_block3Ct01Mode)
        {
            TickBlock3Ct01Scenario(_current, now, elapsed);
            return;
        }
        if (_block2Tr02Mode)
        {
            TickBlock2Tr02Scenario(_current, now, elapsed);
            return;
        }
        if (_block1Mov01Mode)
        {
            TickBlock1Mov01Scenario(_current, now, elapsed);
            return;
        }
        if (_postWave5TrV4Mode)
        {
            TickPostWave5TrV4Scenario(_current, now, elapsed);
            return;
        }
        if (_wave4_4PortalMode)
        {
            TickWave4_4PortalScenario(_current, now, elapsed);
            return;
        }
        if (_wave4_3NavigationMode)
        {
            TickWave4_3NavigationScenario(_current, now, elapsed);
            return;
        }
        if (_wave4_2FunctionalMode)
        {
            TickWave4_2FunctionalScenario(_current, now, elapsed);
            return;
        }

        if (_wave4_1ResidualMode)
        {
            TickWave4_1ResidualScenario(_current, now, elapsed);
            return;
        }

        if (_wave4FlashMode)
        {
            TickWave4FlashScenario(_current, now, elapsed);
            return;
        }

        if (_aimAbMode || _utilCatwalkMode)
        {
            TickCompetitiveAimUtilityScenario(_current, now, elapsed);
            return;
        }

        if (_postLoopClosureMode)
        {
            TickPostLoopClosureScenario(_current, now, elapsed);
            return;
        }

        if (_v3Block3Mode)
        {
            TickV3Block3Scenario(_current, now, elapsed);
            return;
        }

        if (_v3Block2Mode)
        {
            TickV3Block2Scenario(_current, now, elapsed);
            return;
        }

        if (_defuseCtBMode)
        {
            TickDefuseCtBScenario(_current, now, elapsed);
            return;
        }

        if (_residualClosureMode)
        {
            TickResidualClosureScenario(_current, now, elapsed);
            return;
        }

        if (_melhoriasPro2Mode)
        {
            TickMelhoriasPro2Scenario(_current, now, elapsed);
            return;
        }

        if (_functionalGapsMode)
        {
            TickFunctionalGapsScenario(_current, now, elapsed);
            return;
        }

        if (_current.Id == "6_SimulatedHumanEntry_FlashSync")
        {
            TickFlashSyncScenario(now, elapsed);
            return;
        }

        if (_current.Id == "5_Retake_SmokeC4")
        {
            TickRetakeSmokeC4Scenario(now, elapsed);
            return;
        }

        if (_current.Id == "7_CombatCancellation")
        {
            TickCombatCancelScenario(now, elapsed);
            return;
        }

        // Cenários baseados em tarefa de lineup real (1, 2, 3, 4, 8)
        TickLineupScenario(now, elapsed);
    }

    private void BeginNextScenario(ScenarioStep step, float now)
    {
        _current = step;
        _currentResult = new ScenarioExecutionResult
        {
            ScenarioId = step.Id,
            Description = step.Description,
            LineupId = step.PrimaryLineupId
        };
        _activeTaskId = string.Empty;
        _actorSlot = -1;
        _secondarySlot = -1;
        _scenarioStartedAt = now;
        _phaseStartedAt = now;
        _enqueued = false;
        _waitEnemyRevealDone = false;
        _throwConfirmTime = -1f;
        _lastDetonateTime = -1f;
        _mlMoveAppliedAtStart = 0;

        if (_preHomologationMode)
        {
            BeginPreHomologationScenario(step, now);
            return;
        }
        if (_p1Tr04Mov01Mode)
        {
            BeginP1Tr04Mov01Scenario(step, now);
            return;
        }
        if (_block4UtilityMode)
        {
            BeginBlock4UtilityScenario(step, now);
            return;
        }
        if (_block3Ct01Mode)
        {
            BeginBlock3Ct01Scenario(step, now);
            return;
        }
        if (_block2Tr02Mode)
        {
            BeginBlock2Tr02Scenario(step, now);
            return;
        }
        if (_block1Mov01Mode)
        {
            BeginBlock1Mov01Scenario(step, now);
            return;
        }
        if (_postWave5TrV4Mode)
        {
            BeginPostWave5TrV4Scenario(step, now);
            return;
        }
        if (_wave4_4PortalMode)
        {
            BeginWave4_4PortalScenario(step, now);
            return;
        }
        if (_wave4_3NavigationMode)
        {
            BeginWave4_3NavigationScenario(step, now);
            return;
        }
        if (_wave4_2FunctionalMode)
        {
            BeginWave4_2FunctionalScenario(step, now);
            return;
        }

        if (_wave4_1ResidualMode)
        {
            BeginWave4_1ResidualScenario(step, now);
            return;
        }

        if (_wave4FlashMode)
        {
            BeginWave4FlashScenario(step, now);
            return;
        }

        if (_aimAbMode || _utilCatwalkMode)
        {
            BeginCompetitiveAimUtilityScenario(step, now);
            return;
        }

        if (_postLoopClosureMode)
        {
            BeginPostLoopClosureScenario(step, now);
            return;
        }

        if (_v3Block3Mode)
        {
            BeginV3Block3Scenario(step, now);
            return;
        }

        if (_v3Block2Mode)
        {
            BeginV3Block2Scenario(step, now);
            return;
        }

        if (_defuseCtBMode)
        {
            BeginDefuseCtBScenario(step, now);
            return;
        }

        if (_residualClosureMode)
        {
            BeginResidualClosureScenario(step, now);
            return;
        }

        if (_melhoriasPro2Mode)
        {
            BeginMelhoriasPro2Scenario(step, now);
            return;
        }

        if (_functionalGapsMode)
        {
            BeginFunctionalGapsScenario(step, now);
            return;
        }

        _locomotionDriver.UtilityThrowCoordinator.CancelAll($"NextScenario:{step.Id}");
        _locomotionDriver.UtilityTaskCoordinator.ResetForRound();
        _locomotionDriver.SupportFlash.ResetForRound();

        var players = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive).ToList();
        var teamBots = players.Where(p => p.Team == step.Side).ToList();
        var enemyBots = players.Where(p => p.Team != step.Side).ToList();

        if (teamBots.Count == 0)
        {
            CompleteScenario(false, $"NoAliveBotsForTeam({step.Side})", now);
            return;
        }

        // Seleciona ator elegível: nunca o portador da C4 em cenários TR e sem NavPriority crítica residual
        var actor = teamBots.FirstOrDefault(b =>
            (step.Side != CsTeam.Terrorist || !BotLocomotionDriver.HasC4(b)) &&
            !_locomotionDriver.UtilityTaskCoordinator.IsSlotObjectiveOrLeaseLocked(b.Slot, out _))
            ?? teamBots.FirstOrDefault(b => step.Side != CsTeam.Terrorist || !BotLocomotionDriver.HasC4(b))
            ?? teamBots[0];
        _actorSlot = actor.Slot;
        _currentResult.ThrowerSlot = actor.Slot;

        // Mantém outros bots em área isolada durante cenários de execução única para evitar interferência aleatória
        foreach (var p in players)
        {
            if (p.Slot == actor.Slot) continue;
            var pp = p.PlayerPawn.Value;
            if (pp == null) continue;
            try { _locomotionDriver.BotApi?.Unlock(p.Slot, LockKind.All); } catch { }
            pp.Teleport(new Vector(1200f, -3200f, -168f), new QAngle(0f, 0f, 0f), new Vector(0f, 0f, 0f));
            try { _locomotionDriver.BotApi?.Lock(p.Slot, LockKind.All); } catch { }
        }
        try { _locomotionDriver.BotApi?.Unlock(actor.Slot, LockKind.All); } catch { }

        if (step.Id == "6_SimulatedHumanEntry_FlashSync")
        {
            SetupFlashSyncScenario(actor, teamBots, now);
            return;
        }

        if (step.Id == "5_Retake_SmokeC4")
        {
            SetupRetakeSmokeC4Scenario(actor, teamBots, now);
            return;
        }

        if (step.Id == "7_CombatCancellation")
        {
            if (enemyBots.Count > 0) _secondarySlot = enemyBots[0].Slot;
            SetupLineupScenario(actor, step.PrimaryLineupId, distanceOffset: 0f, now);
            // Coloca o ator em área totalmente aberta do Bomb A (sem parede entre ator e inimigo)
            actor.PlayerPawn.Value?.Teleport(new Vector(-480f, -2060f, -180f), new QAngle(0f, 125f, 0f), new Vector(0f, 0f, 0f));
            return;
        }

        // Seleciona lineup habilitado REAL_VALIDATED preferencial ou fallback do mesmo lado/site
        string? resolvedLineupId = ResolveBestEnabledLineupId(step);
        _currentResult.LineupId = resolvedLineupId;
        if (string.IsNullOrEmpty(resolvedLineupId))
        {
            CompleteScenario(false, $"NoEnabledRealValidatedLineupFor({step.Id})", now);
            return;
        }

        SetupLineupScenario(actor, resolvedLineupId, distanceOffset: step.Id == "8_MlMoveResumptionPostThrow" ? 110f : 150f, now);
    }

    private string? ResolveBestEnabledLineupId(ScenarioStep step)
    {
        var entries = _locomotionDriver.LineupCatalog.Entries;
        if (!string.IsNullOrEmpty(step.PrimaryLineupId))
        {
            var exact = entries.FirstOrDefault(e => e.LineupId == step.PrimaryLineupId && e.Enabled && e.DataNature == "REAL_VALIDATED");
            if (exact != null) return exact.LineupId;
        }
        string wantSide = step.Side == CsTeam.CounterTerrorist ? "CT" : "TR";
        string wantSite = step.Id.Contains("_B", StringComparison.OrdinalIgnoreCase) ? "B" : "A";
        var alt = entries.FirstOrDefault(e =>
            e.Enabled &&
            e.DataNature == "REAL_VALIDATED" &&
            e.Side.Equals(wantSide, StringComparison.OrdinalIgnoreCase) &&
            e.TargetSite.Equals(wantSite, StringComparison.OrdinalIgnoreCase));
        return alt?.LineupId;
    }

    private void SetupLineupScenario(CCSPlayerController actor, string? lineupId, float distanceOffset, float now)
    {
        var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == lineupId);
        var pawn = actor.PlayerPawn.Value;
        if (entry == null || pawn == null)
        {
            CompleteScenario(false, $"LineupNotFound({lineupId})", now);
            return;
        }

        int expectedDef = UtilityLineupTaskCoordinator.ResolveDefIndex(entry.UtilityKind, actor.Team);
        string giveWeapon = expectedDef switch
        {
            45 => "weapon_smokegrenade",
            43 => "weapon_flashbang",
            48 => "weapon_incgrenade",
            46 => "weapon_molotov",
            _ => "weapon_hegrenade"
        };
        if (!BotLocomotionDriver.HasUtilityDefIndexInInventory(actor, expectedDef))
        {
            try { actor.GiveNamedItem(giveWeapon); } catch { }
        }

        // Posiciona o bot fora do StandSpot (caminhada real pelo pipeline de produção, sem teleporte após este setup!)
        float startX = entry.ThrowOriginX - MathF.Cos(entry.ThrowYaw * MathF.PI / 180f) * distanceOffset;
        float startY = entry.ThrowOriginY - MathF.Sin(entry.ThrowYaw * MathF.PI / 180f) * distanceOffset;
        pawn.Teleport(new Vector(startX, startY, entry.ThrowOriginZ), new QAngle(0f, entry.ThrowYaw, 0f), new Vector(0f, 0f, 0f));

        // Dá 0.25s para assentar no chão e inventário antes de enfileirar
        _phaseStartedAt = now;
        _enqueued = false;
    }

    private void TickLineupScenario(float now, float elapsed)
    {
        if (_current == null || _currentResult == null) return;
        if (!_enqueued)
        {
            if (now - _phaseStartedAt < 0.35f) return;
            var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == _currentResult.LineupId);
            if (entry == null)
            {
                CompleteScenario(false, "LineupMissingAtEnqueue", now);
                return;
            }
            float? contX = null, contY = null, contZ = null;
            if (_current.Id == "8_MlMoveResumptionPostThrow")
            {
                contX = entry.ThrowOriginX + 180f;
                contY = entry.ThrowOriginY;
                contZ = entry.ThrowOriginZ;
                _mlMoveAppliedAtStart = GetMlMoveAppliedCount();
            }

            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                _actorSlot, entry, $"Scenario:{_current.Id}",
                out _activeTaskId, out var rejCat, out var rejDet,
                contX, contY, contZ,
                navigationTimeoutSeconds: 14.0f,
                ignoreSectorCooldown: true);
            _enqueued = true;
            _currentResult.TaskEnqueued = ok;
            if (!ok)
            {
                _currentResult.CancelCategory = rejCat.ToString();
                _currentResult.CancelDetail = rejDet;
                CompleteScenario(false, $"EnqueueRejected:{rejCat}:{rejDet}", now);
            }
            return;
        }

        var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_activeTaskId);
        if (trace != null)
        {
            _currentResult.ArrivedAtStandSpot = trace.ArrivedAtStandSpot;
            _currentResult.ThrowConfirmed = trace.GrenadeThrownConfirmed;
            _currentResult.DetonationConfirmed = trace.DetonationConfirmed;
            _currentResult.TacticalEffectVerified = trace.TacticalEffectVerified;
            _currentResult.TacticalEffectDetail = trace.TacticalEffectDetail;
            _currentResult.AlliesBlindedCount = trace.AlliesBlindedCount;
            _currentResult.MaxAllyBlindDuration = trace.MaxAllyBlindDuration;
            _currentResult.AuthorityRestored = trace.AuthorityRestored;
            _currentResult.WeaponRestored = trace.WeaponRestored;
            _currentResult.ContinuityMovedUnits = trace.ContinuityMovedUnits;
            _currentResult.CancelCategory = trace.CancelOrRejectCategory;
            _currentResult.CancelDetail = trace.CancelOrRejectDetail;

            if (trace.GrenadeThrownConfirmed && _throwConfirmTime < 0f) _throwConfirmTime = now;
            if (trace.DetonationConfirmed && _lastDetonateTime < 0f) _lastDetonateTime = now;

            bool isFinished = trace.FinalStage is "Completed" or "Cancelled";
            bool detSettled = trace.DetonationConfirmed && (_lastDetonateTime > 0f && (now - _lastDetonateTime) >= 0.45f);
            bool aborted = trace.FinalStage == "Cancelled";

            if (aborted || (isFinished && detSettled) || elapsed >= 18.0f)
            {
                try { _currentResult.IsReplayingAtEnd = _locomotionDriver.BotApi?.IsReplaying(_actorSlot) ?? false; } catch { }
                if (_current.Id == "8_MlMoveResumptionPostThrow")
                {
                    _currentResult.MlMoveIntentsDeltaAfterThrow =
                        GetMlMoveAppliedCount() - _mlMoveAppliedAtStart;
                    bool pass8 = trace.GrenadeThrownConfirmed && trace.AuthorityRestored && trace.WeaponRestored &&
                                 !_currentResult.IsReplayingAtEnd && trace.ContinuityMovedUnits >= 80f;
                    CompleteScenario(pass8, $"throw={trace.GrenadeThrownConfirmed} auth={trace.AuthorityRestored} weap={trace.WeaponRestored} moved={trace.ContinuityMovedUnits:F0}u mlDelta={_currentResult.MlMoveIntentsDeltaAfterThrow}", now);
                    return;
                }

                bool pass = trace.ArrivedAtStandSpot && trace.GrenadeThrownConfirmed && trace.DetonationConfirmed &&
                            trace.TacticalEffectVerified && trace.AuthorityRestored && trace.WeaponRestored &&
                            !_currentResult.IsReplayingAtEnd && trace.MaxAllyBlindDuration < FlashSafetyPolicy.MaxSafeAllyBlindDurationSeconds;
                CompleteScenario(pass, $"arr={trace.ArrivedAtStandSpot} throw={trace.GrenadeThrownConfirmed} det={trace.DetonationConfirmed} tac={trace.TacticalEffectVerified} blind={trace.MaxAllyBlindDuration:F2}s cancel={trace.CancelOrRejectDetail}", now);
            }
        }
        else if (elapsed >= 12.0f)
        {
            CompleteScenario(false, "TraceNotFoundTimeout", now);
        }
    }

    private void SetupRetakeSmokeC4Scenario(CCSPlayerController defuser, List<CCSPlayerController> ctBots, float now)
    {
        if (ctBots.Count < 2)
        {
            CompleteScenario(false, "RequiresAtLeast2CtBots", now);
            return;
        }
        var cover = ctBots[1];
        _secondarySlot = cover.Slot;
        try { _locomotionDriver.BotApi?.Unlock(cover.Slot, LockKind.All); } catch { }
        var bombPos = new Vector(-520f, -2120f, -168f);
        defuser.PlayerPawn.Value?.Teleport(new Vector(-510f, -2120f, -168f), new QAngle(0f, 180f, 0f), new Vector(0f, 0f, 0f));
        cover.PlayerPawn.Value?.Teleport(new Vector(-640f, -2060f, -168f), new QAngle(0f, -25f, 0f), new Vector(0f, 0f, 0f));
        if (!BotLocomotionDriver.HasUtilityDefIndexInInventory(cover, 45))
        {
            try { cover.GiveNamedItem("weapon_smokegrenade"); } catch { }
        }
        // Marca um bot separado (defuser) com prioridade máxima de objetivo para simular Absolute_PlantOrDefuse
        _locomotionDriver.NavigateToPosition(defuser, bombPos.X, bombPos.Y, bombPos.Z, null, null, null, hurry: true, EngagementStance.PASSIVE_HOLD, BotOrderPriority.Absolute_PlantOrDefuse);
        _phaseStartedAt = now;
    }

    private void TickRetakeSmokeC4Scenario(float now, float elapsed)
    {
        if (_currentResult == null) return;
        if (!_enqueued)
        {
            if (now - _phaseStartedAt < 0.4f) return;
            var defuser = Utilities.GetPlayerFromSlot(_actorSlot);
            var ctBots = Utilities.GetPlayers().Where(p => p != null && p.IsValid && p.IsBot && p.PawnIsAlive && p.Team == CsTeam.CounterTerrorist).ToList();
            if (defuser == null)
            {
                CompleteScenario(false, "DefuserMissing", now);
                return;
            }
            _locomotionDriver.RetakeBrain.OnRoundStart();
            bool deployed = _locomotionDriver.RetakeBrain.TryDeploySmokeOnC4(defuser, new Vector(-520f, -2120f, -168f), 25f, ctBots);
            _enqueued = true;
            _currentResult.TaskEnqueued = deployed;
            _currentResult.NonDefuserSelectedForC4Smoke = deployed && _locomotionDriver.UtilityTaskCoordinator.IsSlotActive(_secondarySlot) && !_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(_actorSlot);
            _currentResult.ThrowerSlot = _secondarySlot;
            if (!deployed || !_currentResult.NonDefuserSelectedForC4Smoke)
            {
                CompleteScenario(false, $"deployed={deployed} nonDefuserSelected={_currentResult.NonDefuserSelectedForC4Smoke}", now);
            }
            return;
        }

        if (elapsed >= 4.5f)
        {
            bool defuserUninterrupted = !_locomotionDriver.UtilityTaskCoordinator.IsSlotActive(_actorSlot);
            bool smokeActiveOrDone = !_locomotionDriver.UtilityThrowCoordinator.IsSlotActive(_secondarySlot);
            bool pass = _currentResult.NonDefuserSelectedForC4Smoke && defuserUninterrupted && smokeActiveOrDone;
            // Limpa prioridade residual de objetivo do defuser para não contaminar os cenários subsequentes
            var defBot = Utilities.GetPlayerFromSlot(_actorSlot);
            if (defBot?.PlayerPawn.Value?.AbsOrigin != null)
            {
                var o = defBot.PlayerPawn.Value.AbsOrigin;
                _locomotionDriver.NavigateToPosition(defBot, o.X, o.Y, o.Z, null, null, null, hurry: false, EngagementStance.PASSIVE_HOLD, BotOrderPriority.Medium_Tactical);
            }
            CompleteScenario(pass, $"nonDefuser={_currentResult.NonDefuserSelectedForC4Smoke} defuserUninterrupted={defuserUninterrupted}", now);
        }
    }

    private void SetupFlashSyncScenario(CCSPlayerController thrower, List<CCSPlayerController> ctBots, float now)
    {
        if (ctBots.Count < 2)
        {
            CompleteScenario(false, "RequiresAtLeast2CtBots", now);
            return;
        }
        var ally = ctBots[1];
        _secondarySlot = ally.Slot;
        var origin = new Vector(-660f, -1540f, -168f);
        thrower.PlayerPawn.Value?.Teleport(origin, new QAngle(-25f, 0f, 0f), new Vector(0f, 0f, 0f));
        // Subteste 6A: aliado olhando DIRETAMENTE para o pop previsto -> política preventiva DEVE bloquear!
        var pop = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.PredictFlashPop(origin.X, origin.Y, origin.Z, -25f, 0f, "STAND");
        var unsafeTeammates = new[]
        {
            new FlashAllyStateSnapshot(ally.Slot, ally.PlayerName ?? "Ally", CsTeam.CounterTerrorist,
                pop.X - 350f, pop.Y, origin.Z, 0f, 0f, 0f, 0f, 0f, false, StateReliable: true)
        };
        var unsafeEval = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
            thrower.Slot, CsTeam.CounterTerrorist, hasValidGeometricTarget: true,
            origin.X, origin.Y, origin.Z, -25f, 0f, "STAND", unsafeTeammates);
        _currentResult!.PreventiveUnsafeBlocked = !unsafeEval.Approved;
        _currentResult.PreventiveBlockReason = unsafeEval.ReasonCode;

        // Subteste 6B: aliado de costas -> política preventiva DEVE aprovar!
        var safeTeammates = new[]
        {
            new FlashAllyStateSnapshot(ally.Slot, ally.PlayerName ?? "Ally", CsTeam.CounterTerrorist,
                pop.X - 380f, pop.Y, origin.Z, 0f, 0f, 0f, 180f, 0f, false, StateReliable: true)
        };
        var safeEval = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.Evaluate(
            thrower.Slot, CsTeam.CounterTerrorist, hasValidGeometricTarget: true,
            origin.X, origin.Y, origin.Z, -25f, 0f, "STAND", safeTeammates);

        bool pass = !unsafeEval.Approved && safeEval.Approved;
        CompleteScenario(pass, $"unsafeBlocked={!unsafeEval.Approved}({unsafeEval.ReasonCode}) safeApproved={safeEval.Approved}({safeEval.ReasonCode})", now);
    }

    private void TickFlashSyncScenario(float now, float elapsed)
    {
        if (elapsed > 2.0f) CompleteScenario(false, "FlashSyncTimeout", now);
    }

    private void TickCombatCancelScenario(float now, float elapsed)
    {
        if (_currentResult == null) return;
        if (!_enqueued)
        {
            if (now - _phaseStartedAt < 0.35f) return;
            var entry = _locomotionDriver.LineupCatalog.Entries.FirstOrDefault(e => e.LineupId == _currentResult.LineupId);
            if (entry == null)
            {
                CompleteScenario(false, "LineupMissing", now);
                return;
            }
            bool ok = _locomotionDriver.UtilityTaskCoordinator.TryEnqueueLineupTask(
                _actorSlot, entry, "Scenario:7_CombatCancellation",
                out _activeTaskId, out var cat, out var det,
                navigationTimeoutSeconds: 14.0f, ignoreSectorCooldown: true);
            _enqueued = true;
            _currentResult.TaskEnqueued = ok;
            if (!ok)
            {
                _currentResult.CancelCategory = cat.ToString();
                _currentResult.CancelDetail = det;
                CompleteScenario(cat == UtilityThrowRejectionReason.COMBAT_INTERRUPTION, $"PreEnqueueCombatBlock:{cat}:{det}", now);
            }
            return;
        }

        if (!_waitEnemyRevealDone && elapsed >= 0.45f && _secondarySlot >= 0)
        {
            _waitEnemyRevealDone = true;
            var enemy = Utilities.GetPlayerFromSlot(_secondarySlot);
            var ep = enemy?.PlayerPawn.Value;
            if (ep != null)
            {
                try { _locomotionDriver.BotApi?.Unlock(_secondarySlot, LockKind.All); } catch { }
                // Posiciona o inimigo diretamente entre o ator (-480,-2060) e o StandSpot (-632,-2183) no campo de visão real
                ep.Teleport(
                    new Vector(-560f, -2125f, -180f),
                    new QAngle(0f, 38f, 0f),
                    new Vector(0f, 0f, 0f));
            }
        }

        var trace = _locomotionDriver.UtilityTaskCoordinator.GetLatestTraceForTask(_activeTaskId);
        if (trace != null && trace.FinalStage == "Cancelled")
        {
            _currentResult.CancelCategory = trace.CancelOrRejectCategory;
            _currentResult.CancelDetail = trace.CancelOrRejectDetail;
            try { _currentResult.IsReplayingAtEnd = _locomotionDriver.BotApi?.IsReplaying(_actorSlot) ?? false; } catch { }
            bool pass = trace.CancelOrRejectCategory == nameof(UtilityThrowRejectionReason.COMBAT_INTERRUPTION) && !_currentResult.IsReplayingAtEnd;
            CompleteScenario(pass, $"cancel={trace.CancelOrRejectCategory}:{trace.CancelOrRejectDetail} replaying={_currentResult.IsReplayingAtEnd}", now);
            return;
        }

        if (elapsed >= 7.0f)
        {
            CompleteScenario(false, "CombatCancelNotTriggeredWithin7s", now);
        }
    }

    private long GetMlMoveAppliedCount()
    {
        var snap = _locomotionDriver.Arbitrator.GetAuditSnapshot();
        return snap.AppliedBySource.TryGetValue(nameof(MovementIntentSource.MicroMove), out long c) ? c : 0L;
    }

    private void CompleteScenario(bool passed, string summary, float now)
    {
        if (_currentResult == null) return;
        _currentResult.Passed = passed;
        _currentResult.Summary = summary;
        _currentResult.DurationSeconds = MathF.Round(now - _scenarioStartedAt, 2);
        _results.Add(_currentResult);
        Server.PrintToConsole($"[UtilityScenarios] {_currentResult.ScenarioId} -> {(passed ? "PASS" : "FAIL")} | {summary}");
        _current = null;
        _currentResult = null;
    }

    private void FinishAndExport()
    {
        _finished = true;
        _parkedScenarioSlots.Clear();
        _plugin.ScenarioFreezeTimeOverride = null;
        NativeCcsBotLocomotionBridge.IsFreezeTimeActive = false;
        _locomotionDriver.UtilityThrowCoordinator.CancelAll("ScenariosFinished");
        try { _locomotionDriver.BotApi?.UnlockAll(LockKind.All); } catch { }

        string dir = @"E:\CS2_AI_Server\debug_logs";
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"utility_scenarios_report_{DateTime.UtcNow:yyyyMMdd_HHmmss}.json");
        var payload = new
        {
            schema = _p1Tr04Mov01Mode ? "csbot.p1_tr04_mov01_suite.v1" : (_block4UtilityMode ? "csbot.block4_utility_suite.v1" : (_block3Ct01Mode ? "csbot.block3_ct01_suite.v1" : (_block2Tr02Mode ? "csbot.block2_tr02_suite.v1" : (_block1Mov01Mode ? "csbot.block1_mov01_suite.v1" : (_postWave5TrV4Mode ? "csbot.post_wave5_tr_v4_suite.v1" : (_wave4_4PortalMode ? "csbot.wave4_4_portal_suite.v1" : (_wave4_3NavigationMode ? "csbot.wave4_3_navigation_suite.v1" : (_wave4_2FunctionalMode ? "csbot.wave4_2_functional_suite.v1" : (_wave4_1ResidualMode ? "csbot.wave4_1_residual_suite.v1" : (_wave4FlashMode ? "csbot.wave4_contextual_flash_suite.v1" : _aimAbMode
                ? "csbot.aim_ab_suite.v1"
                : (_utilCatwalkMode
                    ? "csbot.utility_and_catwalk_suite.v1"
                    : (_postLoopClosureMode
                        ? "csbot.post_loop_closure_suite.v1"
                        : (_residualClosureMode
                            ? "csbot.residual_closure_probe.v1"
                            : (_melhoriasPro2Mode ? "csbot.melhoriaspro2_scenarios.v1" : (_functionalGapsMode ? "csbot.functional_gaps_validation.v1" : "csbot.utility_scenarios_report.v1"))))))))))))))),
            mode = _preHomologationMode ? "PREHOMOLOGATION_RESIDUAL_SUITE" : (_p1Tr04Mov01Mode ? "P1_TR04_MOV01_SUITE" : (_block4UtilityMode ? "BLOCK4_UTILITY_SUITE" : (_block3Ct01Mode ? "BLOCK3_CT01_SUITE" : (_block2Tr02Mode ? "BLOCK2_TR02_SUITE" : (_block1Mov01Mode ? "BLOCK1_MOV01_SUITE" : (_postWave5TrV4Mode ? "POST_WAVE5_TR_V4_SUITE" : (_wave4_4PortalMode ? "WAVE4_4_PORTAL_SUITE" : (_wave4_3NavigationMode ? "WAVE4_3_NAVIGATION_SUITE" : (_wave4_2FunctionalMode ? "WAVE4_2_FUNCTIONAL_SUITE" : (_wave4_1ResidualMode ? "WAVE4_1_RESIDUAL_SUITE" : (_wave4FlashMode ? "WAVE4_FLASH_SUITE" : _aimAbMode
                ? "AIM_AB_SUITE"
                : (_utilCatwalkMode
                    ? "UTILITY_AND_CATWALK_SUITE"
                    : (_postLoopClosureMode
                        ? "POST_LOOP_CLOSURE_SUITE"
                        : (_residualClosureMode
                            ? "RESIDUAL_CLOSURE_PROBE"
                            : (_melhoriasPro2Mode ? "MELHORIASPRO2_SCENARIOS" : (_functionalGapsMode ? "FUNCTIONAL_GAPS" : "STANDARD_UTILITY_SCENARIOS")))))))))))))))),
            generated_at_utc = DateTime.UtcNow.ToString("O"),
            data_nature = (_preHomologationMode || _p1Tr04Mov01Mode || _block4UtilityMode || _block3Ct01Mode || _block2Tr02Mode || _block1Mov01Mode || _postWave5TrV4Mode || _wave4_4PortalMode || _wave4_3NavigationMode || _wave4_2FunctionalMode || _wave4_1ResidualMode || _wave4FlashMode || _aimAbMode || _utilCatwalkMode || _postLoopClosureMode || _residualClosureMode || _melhoriasPro2Mode)
                ? "CONTROLLED_SERVER_SCENARIO"
                : (_functionalGapsMode ? "REAL_SERVER_SCRIPTED_SETUP" : "REAL"),
            total_scenarios = _results.Count,
            passed_scenarios = _results.Count(r => r.Passed),
            failed_scenarios = _results.Count(r => !r.Passed),
            flash_safety = _locomotionDriver.UtilityTaskCoordinator.FlashSafety.ExportTelemetrySnapshot(),
            scenarios = _results,
            detailed_records = _p1Tr04Mov01Mode ? _p1Records : (_block4UtilityMode ? _b4Records : (_block3Ct01Mode ? _b3Records : (_block2Tr02Mode ? _b2Records : (_block1Mov01Mode ? _b1Records : (_postWave5TrV4Mode ? _pw5Records : (_wave4_4PortalMode ? _w44Records : (_wave4_3NavigationMode ? _w43Records : (_wave4_2FunctionalMode ? _w42Records : (_wave4_1ResidualMode ? _w41Records : (_wave4FlashMode ? _w4fRecords : ((_aimAbMode || _utilCatwalkMode) ? _cauRecords : (_postLoopClosureMode ? _plcRecords : (_residualClosureMode ? _rcDetailedRecords : (_melhoriasPro2Mode ? _mp2DetailedRecords : _functionalGapRecords))))))))))))))
        };
        if (_p1Tr04Mov01Mode || _block1Mov01Mode || _block2Tr02Mode || _block3Ct01Mode || _block4UtilityMode)
        {
            _plugin.ExportControlledLatencyAuditJson(dir);
        }
        File.WriteAllText(path, JsonSerializer.Serialize(payload, CsBotJsonOptions.Indented));
        File.WriteAllText(DoneFlagPath, path);
        Server.PrintToConsole($"[UtilityScenarios] CONCLUIDO: {payload.passed_scenarios}/{payload.total_scenarios} PASS -> {path}");
    }
}
